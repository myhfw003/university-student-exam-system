using System.Net;
using System.Text;
using System.Text.Json;
using Exam.Application.Catalog.Services;
using Exam.Application.Common.Exceptions;
using Exam.Domain.Catalog;
using Exam.Infrastructure.Ai;
using Shouldly;

namespace Exam.Infrastructure.IntegrationTests.Ai;

/// <summary>
/// 供应商这一层：**输出预算怎么给**、**被上限截断时怎么报**。
/// <para>
/// 这两件事是「AI 出题几乎没成功过」的直接原因：
/// 推理模型的思考 token 也算在 <c>max_tokens</c> 里，
/// 预算给小了正文一个字都吐不出来（2026-12-02 公测机实测：
/// 8192 的预算出 10 道综合题，一题都没出来，还只报一句「没有可用题目」）。
/// </para>
/// </summary>
public sealed class OpenAiCompatibleGenerationProviderTests
{
    private static readonly AiGenerationRequest Request = new(
        "围绕 TCP 出题",
        QuestionType.Comprehensive,
        10,
        "较难",
        []);

    [Fact]
    public async Task 预算随题量长_推理模型的思考也要算在预算里()
    {
        var handler = new RecordingHandler(SseBody(finishReason: "stop", content: "{}"));
        var provider = CreateProvider(handler);

        await foreach (var _ in provider.GenerateStreamAsync(Request, "stub-model", CancellationToken.None))
        {
        }

        // 10 道题：基础 32768 + 每多一道题 4096。
        handler.LastRequestBody.ShouldNotBeNull();
        handler.LastRequestBody!.Value.GetProperty("max_tokens").GetInt32()
            .ShouldBe(32768 + 9 * 4096);
    }

    [Fact]
    public async Task 输出被上限截断时要说清是截断_不能只报没有内容()
    {
        // finish_reason=length：模型是被长度上限掐断的，题目没出全。
        var handler = new RecordingHandler(
            SseBody(finishReason: "length", content: "{\"questions\":[{\"stem\":\"半截"));
        var provider = CreateProvider(handler);

        var error = await Should.ThrowAsync<AiGenerationFailedException>(async () =>
        {
            await foreach (var _ in provider.GenerateStreamAsync(Request, "stub-model", CancellationToken.None))
            {
            }
        });

        error.Message.ShouldContain("截断");
        error.Message.ShouldContain("题目没出全");
    }

    [Fact]
    public async Task 一次性接口也要认截断()
    {
        var handler = new RecordingHandler(
            JsonBody(finishReason: "length", content: "{\"questions\":["));
        var provider = CreateProvider(handler);

        var error = await Should.ThrowAsync<AiGenerationFailedException>(() =>
            provider.GenerateAsync(Request, "stub-model", CancellationToken.None));

        error.Message.ShouldContain("截断");
    }

    [Fact]
    public async Task 正常收尾时不报错()
    {
        var handler = new RecordingHandler(SseBody(finishReason: "stop", content: "{\"questions\":[]}"));
        var provider = CreateProvider(handler);

        var chunks = new List<string>();
        await foreach (var chunk in provider.GenerateStreamAsync(Request, "stub-model", CancellationToken.None))
        {
            chunks.Add(chunk);
        }

        chunks.ShouldNotBeEmpty();
    }

    private static OpenAiCompatibleGenerationProvider CreateProvider(RecordingHandler handler) =>
        new(
            "stub",
            new AiProviderOptions
            {
                BaseUrl = "https://example.invalid/v1",
                ApiKey = "test-key",
                DefaultModel = "stub-model",
                Models = ["stub-model"],
            },
            new StubHttpClientFactory(handler));

    /// <summary>SSE 响应体：一段内容 + 收尾原因。</summary>
    private static string SseBody(string finishReason, string content) =>
        "data: {\"choices\":[{\"delta\":{\"content\":"
        + JsonSerializer.Serialize(content)
        + "}}]}\n\n"
        + "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"" + finishReason + "\"}]}\n\n"
        + "data: [DONE]\n\n";

    /// <summary>一次性接口的响应体。</summary>
    private static string JsonBody(string finishReason, string content) =>
        "{\"choices\":[{\"message\":{\"content\":"
        + JsonSerializer.Serialize(content)
        + "},\"finish_reason\":\"" + finishReason + "\"}]}";

    /// <summary>把请求记下来的假 HTTP 处理器。</summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly string _body;

        public RecordingHandler(string body) => _body = body;

        public JsonElement? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var json = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(json);
            LastRequestBody = document.RootElement.Clone();

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_body, Encoding.UTF8, "text/event-stream"),
            };
        }
    }

    /// <summary>只给一个处理器的 HttpClient 工厂。</summary>
    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public StubHttpClientFactory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }
}
