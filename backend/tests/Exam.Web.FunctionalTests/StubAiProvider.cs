using System.Runtime.CompilerServices;
using Exam.Application.Catalog.Services;
using Exam.Domain.Catalog;

namespace Exam.Web.FunctionalTests;

/// <summary>
/// 测试用的 AI 供应商。
/// <para>
/// 真实实现要发 HTTP 到模型服务，功能测试里不能真调（慢、贵、还不稳）。
/// 这里换成可控的假供应商：模型返回什么由测试自己写，返回的请求也留着可查。
/// </para>
/// </summary>
internal sealed class StubAiProvider : IQuestionGenerationProvider
{
    /// <summary>模型返回的原文。</summary>
    public string Content { get; set; } = "[]";

    /// <summary>是否已配置（缺 API Key 的情形用 false）。</summary>
    public bool IsConfigured { get; set; } = true;

    /// <summary>
    /// 吐出第一段内容之前要等多久。
    /// <para>
    /// 用来模拟「模型还在想」：真实模型出一道综合题，思考过程能有一两分钟，
    /// 这期间一道题都出不来。服务端要在这段时间里推心跳，
    /// 否则界面上的空闲超时会先掐断，老师看着像卡死。
    /// </para>
    /// </summary>
    public TimeSpan DelayBeforeContent { get; set; } = TimeSpan.Zero;

    /// <summary>
    /// 流开始时要抛的异常（模拟模型服务报错、输出被截断等）。
    /// <para>
    /// 为 null 时不抛。用来验证「出错也要推一条 error 事件」——
    /// 流一开始 HTTP 状态码已经发出去了，改不了。
    /// </para>
    /// </summary>
    public Func<Exception>? ThrowOnStream { get; set; }

    /// <summary>最近一次收到的请求。</summary>
    public AiGenerationRequest? LastRequest { get; private set; }

    public string Name => "stub";

    public string DisplayName => "测试模型";

    public IReadOnlyList<string> Models { get; set; } = ["stub-model", "stub-model-fast"];

    public string DefaultModel => Models[0];

    public Task<AiGenerationResult> GenerateAsync(
        AiGenerationRequest request,
        string model,
        CancellationToken cancellationToken)
    {
        LastRequest = request;

        EnsureConfigured();

        return Task.FromResult(new AiGenerationResult(Content, model, Name));
    }

    /// <summary>
    /// 流式：把内容切成几段吐。
    /// <para>
    /// 刻意切成小段：这样「边到边解析、一道道落库」那条路径在测试里真的被跑到，
    /// 而不是整段一次给完、恰好也能过。
    /// </para>
    /// </summary>
    public async IAsyncEnumerable<string> GenerateStreamAsync(
        AiGenerationRequest request,
        string model,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        LastRequest = request;

        EnsureConfigured();

        if (ThrowOnStream is not null)
        {
            throw ThrowOnStream();
        }

        if (DelayBeforeContent > TimeSpan.Zero)
        {
            await Task.Delay(DelayBeforeContent, cancellationToken);
        }

        const int chunkSize = 24;
        for (var i = 0; i < Content.Length; i += chunkSize)
        {
            yield return Content.Substring(i, Math.Min(chunkSize, Content.Length - i));
            await Task.Yield();
        }
    }

    private void EnsureConfigured()
    {
        if (!IsConfigured)
        {
            throw new Application.Common.Exceptions.AiProviderNotConfiguredException(
                "测试模型尚未配置 API Key，无法生成试题。");
        }
    }
}
