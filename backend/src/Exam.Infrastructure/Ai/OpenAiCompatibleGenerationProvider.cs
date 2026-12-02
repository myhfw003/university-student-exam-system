using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Exam.Application.Catalog.Services;
using Exam.Application.Common.Exceptions;
using Exam.Domain.Catalog;

namespace Exam.Infrastructure.Ai;

/// <summary>
/// 按 OpenAI 兼容协议调用大模型。
/// <para>
/// MiniMax、DeepSeek、通义千问等多家厂商都提供这套协议：
/// <c>POST {BaseUrl}/chat/completions</c>，<c>Authorization: Bearer &lt;key&gt;</c>，
/// 取 <c>choices[0].message.content</c>。换厂商只是换一份配置。
/// </para>
/// <para>
/// 支持两种取结果的方式：整段取（<c>GenerateAsync</c>）与流式取
/// （<c>GenerateStreamAsync</c>）。流式是出题场景要用的那种——
/// 题目一道道解析、一道道落库，老师不用干等。
/// </para>
/// </summary>
public sealed class OpenAiCompatibleGenerationProvider : IQuestionGenerationProvider
{
    /// <summary>HttpClient 名字。</summary>
    public const string HttpClientName = "ai-generation";

    private readonly string _name;
    private readonly AiProviderOptions _options;
    private readonly HttpClient _client;

    /// <summary>
    /// 这次请求的输出预算。
    /// <para>
    /// 随题量长：题越多，模型的思考越长、答案也越长。
    /// </para>
    /// </summary>
    private int ResolveMaxTokens(int count) =>
        AiTokenBudget.Resolve(
            _options.MaxTokens,
            _options.MaxTokensPerQuestion,
            _options.MaxTokensCap,
            count);

    public OpenAiCompatibleGenerationProvider(
        string name,
        AiProviderOptions options,
        IHttpClientFactory httpClientFactory)
    {
        _name = name;
        _options = options;
        _client = httpClientFactory.CreateClient(HttpClientName);
    }

    public string Name => _name;

    public string DisplayName =>
        string.IsNullOrWhiteSpace(_options.DisplayName) ? _name : _options.DisplayName;

    public IReadOnlyList<string> Models => _options.Models;

    public string DefaultModel => !string.IsNullOrWhiteSpace(_options.DefaultModel)
        ? _options.DefaultModel
        : _options.Models.FirstOrDefault() ?? string.Empty;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_options.ApiKey)
        && !string.IsNullOrWhiteSpace(_options.BaseUrl)
        && _options.Models.Count > 0;

    public async Task<AiGenerationResult> GenerateAsync(
        AiGenerationRequest request,
        string model,
        CancellationToken cancellationToken)
    {
        using var message = BuildRequest(request, model, stream: false);

        var body = await SendAsync(message, cancellationToken);

        var parsed = ExtractContent(body, DisplayName);
        var maxTokens = ResolveMaxTokens(request.Count);

        if (string.IsNullOrWhiteSpace(parsed.Content))
        {
            // 空正文但收尾原因是 length = 输出被长度上限掐断：
            // 推理模型把预算全花在思考上，答案一个字都没写。
            if (string.Equals(parsed.FinishReason, "length", StringComparison.Ordinal))
            {
                throw new AiGenerationFailedException(TruncationMessage(maxTokens, parsed.ReasoningTokens));
            }

            throw new AiGenerationFailedException($"{DisplayName} 没有返回内容。");
        }

        if (string.Equals(parsed.FinishReason, "length", StringComparison.Ordinal))
        {
            throw new AiGenerationFailedException(TruncationMessage(maxTokens, parsed.ReasoningTokens));
        }

        return new AiGenerationResult(parsed.Content, model, _name);
    }

    /// <summary>
    /// 流式生成：逐段吐出模型输出的文本片段。
    /// <para>
    /// 服务端回的是 SSE：每行 <c>data: {…}</c>，正文在
    /// <c>choices[0].delta.content</c>，<c>data: [DONE]</c> 收尾。
    /// </para>
    /// </summary>
    public async IAsyncEnumerable<string> GenerateStreamAsync(
        AiGenerationRequest request,
        string model,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            throw new AiProviderNotConfiguredException(
                $"{DisplayName} 尚未配置 API Key，无法生成试题。");
        }

        using var message = BuildRequest(request, model, stream: true);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, _options.TimeoutSeconds)));

        // 模型的收尾原因：length = 被长度上限截断（输出没出全）。
        string? lastFinishReason = null;

        HttpResponseMessage response;
        try
        {
            // 流式不能等整个响应体到齐：只要响应头就先开始读。
            response = await _client.SendAsync(
                message,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new AiGenerationFailedException(
                $"调用 {DisplayName}（{model}）超时（{_options.TimeoutSeconds} 秒）。");
        }
        catch (HttpRequestException ex)
        {
            throw new AiGenerationFailedException($"无法连接 {DisplayName}：{ex.Message}");
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new AiGenerationFailedException(
                    $"{DisplayName} 返回 {(int)response.StatusCode}：{Truncate(body)}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream);

            while (true)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    break;
                }

                if (line.Length == 0 || !line.StartsWith("data:", StringComparison.Ordinal))
                {
                    continue;
                }

                var data = line[5..].Trim();
                if (data.Length == 0)
                {
                    continue;
                }

                if (data == "[DONE]")
                {
                    break;
                }

                var (delta, finishReason) = ExtractDelta(data, DisplayName);
                if (finishReason is not null)
                {
                    lastFinishReason = finishReason;
                }

                if (!string.IsNullOrEmpty(delta))
                {
                    yield return delta;
                }
            }
        }

        // 收尾：模型是被长度上限掐断的，题目没出全。
        // 不说出来的话，老师只看到「没出题」或几道残缺的题，
        // 根本不知道是**输出上限**的问题（2026-12-02 公测机实测：
        // 8192 的预算被推理过程吃光，一题都没出来，报的却是「没有可用题目」）。
        if (string.Equals(lastFinishReason, "length", StringComparison.Ordinal))
        {
            throw new AiGenerationFailedException(
                TruncationMessage(ResolveMaxTokens(request.Count), null));
        }
    }

    /// <summary>拼请求（两种模式只差一个 stream 标志）。</summary>
    private HttpRequestMessage BuildRequest(AiGenerationRequest request, string model, bool stream)
    {
        var payload = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["messages"] = new[]
            {
                new Dictionary<string, string>
                {
                    ["role"] = "system",
                    ["content"] = AiQuestionPrompt.SystemPrompt,
                },
                new Dictionary<string, string>
                {
                    ["role"] = "user",
                    ["content"] = AiQuestionPrompt.BuildUserPrompt(request),
                },
            },
            ["temperature"] = _options.Temperature,
            // 预算随题量长：推理模型的思考也要吃预算，
            // 预算给小了正文就写不出来（见 AiTokenBudget）。
            ["max_tokens"] = ResolveMaxTokens(request.Count),
        };

        if (_options.JsonMode)
        {
            payload["response_format"] = new Dictionary<string, string> { ["type"] = "json_object" };
        }

        if (stream)
        {
            payload["stream"] = true;
        }

        var message = new HttpRequestMessage(
            HttpMethod.Post,
            $"{_options.BaseUrl.TrimEnd('/')}/chat/completions");

        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
        message.Content = JsonContent.Create(payload);

        return message;
    }

    private async Task<string> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(5, _options.TimeoutSeconds)));

        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(message, timeout.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new AiGenerationFailedException(
                $"调用 {DisplayName} 超时（{_options.TimeoutSeconds} 秒）。");
        }
        catch (HttpRequestException ex)
        {
            throw new AiGenerationFailedException($"无法连接 {DisplayName}：{ex.Message}");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                throw new AiGenerationFailedException(
                    $"{DisplayName} 返回 {(int)response.StatusCode}：{Truncate(body)}");
            }

            return body;
        }
    }

    /// <summary>
    /// 从响应里取正文。
    /// <para>
    /// 取的是 <c>choices[0].message.content</c>。顺带认两家厂商的错误体：
    /// MiniMax 的 <c>base_resp</c> 与 OpenAI 风格的 <c>error</c>——
    /// 它们有时会带着 200 回来，不单独看就只会读到一句空内容。
    /// </para>
    /// </summary>
    private static AiResponseBody ExtractContent(string body, string displayName)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new AiGenerationFailedException($"{displayName} 返回的不是 JSON：{ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;

            ThrowIfProviderError(root, displayName);

            if (root.TryGetProperty("choices", out var choices)
                && choices.ValueKind == JsonValueKind.Array
                && choices.GetArrayLength() > 0)
            {
                var first = choices[0];

                // 收尾原因与思考开销：length = 被长度上限截断（输出没出全）。
                string? finishReason = null;
                if (first.TryGetProperty("finish_reason", out var reason)
                    && reason.ValueKind == JsonValueKind.String)
                {
                    finishReason = reason.GetString();
                }

                var reasoningTokens = ReadReasoningTokens(root);

                if (first.TryGetProperty("message", out var messageElement)
                    && messageElement.ValueKind == JsonValueKind.Object
                    && messageElement.TryGetProperty("content", out var content)
                    && content.ValueKind == JsonValueKind.String)
                {
                    return new AiResponseBody(
                        content.GetString() ?? string.Empty, finishReason, reasoningTokens);
                }

                // 老式补全接口的字段名。
                if (first.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    return new AiResponseBody(
                        text.GetString() ?? string.Empty, finishReason, reasoningTokens);
                }

                return new AiResponseBody(string.Empty, finishReason, reasoningTokens);
            }

            return new AiResponseBody(string.Empty, null, null);
        }
    }

    /// <summary>
    /// 读思考过程用掉的 token（<c>usage.completion_tokens_details.reasoning_tokens</c>）。
    /// <para>
    /// 推理模型把思考也算进输出预算：这个数一大，就说明预算被思考吃光了，
    /// 答案没写出来。说不出来的话，老师只看到「一道题都没有」。
    /// </para>
    /// </summary>
    private static int? ReadReasoningTokens(JsonElement root)
    {
        if (root.TryGetProperty("usage", out var usage)
            && usage.ValueKind == JsonValueKind.Object
            && usage.TryGetProperty("completion_tokens_details", out var details)
            && details.ValueKind == JsonValueKind.Object
            && details.TryGetProperty("reasoning_tokens", out var tokens)
            && tokens.TryGetInt32(out var value))
        {
            return value;
        }

        return null;
    }

    /// <summary>供应商的一次响应（正文 + 收尾原因 + 思考开销）。</summary>
    private sealed record AiResponseBody(string Content, string? FinishReason, int? ReasoningTokens);

    /// <summary>从流式的一行里取增量正文与收尾原因。</summary>
    private static (string Content, string? FinishReason) ExtractDelta(string data, string displayName)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data);
        }
        catch (JsonException)
        {
            // 厂商偶尔会发来 keep-alive 之类不是 JSON 的行，忽略即可。
            return (string.Empty, null);
        }

        using (document)
        {
            var root = document.RootElement;

            ThrowIfProviderError(root, displayName);

            if (root.TryGetProperty("choices", out var choices)
                && choices.ValueKind == JsonValueKind.Array
                && choices.GetArrayLength() > 0)
            {
                var first = choices[0];

                // 收尾原因：length = 被长度上限截断（输出没出全）。
                string? finishReason = null;
                if (first.TryGetProperty("finish_reason", out var reason)
                    && reason.ValueKind == JsonValueKind.String)
                {
                    finishReason = reason.GetString();
                }

                if (first.TryGetProperty("delta", out var delta)
                    && delta.ValueKind == JsonValueKind.Object
                    && delta.TryGetProperty("content", out var content)
                    && content.ValueKind == JsonValueKind.String)
                {
                    return (content.GetString() ?? string.Empty, finishReason);
                }

                if (first.TryGetProperty("message", out var messageElement)
                    && messageElement.ValueKind == JsonValueKind.Object
                    && messageElement.TryGetProperty("content", out var messageContent)
                    && messageContent.ValueKind == JsonValueKind.String)
                {
                    return (messageContent.GetString() ?? string.Empty, finishReason);
                }

                return (string.Empty, finishReason);
            }

            return (string.Empty, null);
        }
    }

    /// <summary>厂商的错误体：MiniMax 的 base_resp 与 OpenAI 风格的 error。</summary>
    private static void ThrowIfProviderError(JsonElement root, string displayName)
    {
        if (root.TryGetProperty("base_resp", out var baseResp)
            && baseResp.ValueKind == JsonValueKind.Object
            && baseResp.TryGetProperty("status_code", out var statusCode)
            && statusCode.TryGetInt32(out var code)
            && code != 0)
        {
            var message = baseResp.TryGetProperty("status_msg", out var statusMessage)
                ? statusMessage.GetString()
                : null;
            throw new AiGenerationFailedException(
                $"{displayName} 报错：{message ?? $"错误码 {code}"}");
        }

        if (root.TryGetProperty("error", out var error))
        {
            var message = error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out var errorMessage)
                    ? errorMessage.GetString()
                    : error.GetRawText();
            throw new AiGenerationFailedException($"{displayName} 报错：{message}");
        }
    }

    private static string Truncate(string text, int max = 300) =>
        text.Length <= max ? text : text[..max] + "…";

    /// <summary>
    /// 输出被长度上限截断时的说明。
    /// <para>
    /// 要说清三件事：**被截断了**、**预算多大**、**老师接下来怎么办**。
    /// 只说「没有可用题目」的话，老师会以为是自己出题要求写歪了，
    /// 一遍遍改出题要求，题还是出不来。
    /// </para>
    /// </summary>
    private static string TruncationMessage(int maxTokens, int? reasoningTokens)
    {
        var detail = reasoningTokens is { } tokens && tokens > 0
            ? $"（其中思考过程约 {tokens} token）"
            : string.Empty;

        return $"模型输出被长度上限截断（max_tokens={maxTokens}）{detail}，题目没出全。"
            + "请减少一次生成的题量（比如先出 5 道），再试一次。";
    }
}
