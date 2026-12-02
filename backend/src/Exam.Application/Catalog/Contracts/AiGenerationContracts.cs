namespace Exam.Application.Catalog.Contracts;

/// <summary>可用的 AI 供应商（界面上据此选模型）。</summary>
public sealed record AiProviderDto(
    string Name,
    string DisplayName,
    bool Configured,
    string DefaultModel,
    IReadOnlyList<string> Models);

/// <summary>供应商清单。</summary>
public sealed record AiProviderListDto(IReadOnlyList<AiProviderDto> Providers);

/// <summary>生成结果里的每一道题。</summary>
/// <param name="Index">第几道（从 1 开始）。</param>
/// <param name="Succeeded">是否已落库成候选题。</param>
/// <param name="QuestionId">落库的题目主键（成功时）。</param>
/// <param name="Code">题号（成功时）。</param>
/// <param name="Stem">题干（成功时）。</param>
/// <param name="Errors">失败原因（失败时）。</param>
public sealed record AiGenerationItemDto(
    int Index,
    bool Succeeded,
    long? QuestionId,
    string? Code,
    string? Stem,
    IReadOnlyList<string> Errors)
{
    public static AiGenerationItemDto Ok(int index, Domain.Catalog.Question question) => new(
        index,
        true,
        question.Id,
        question.Code,
        question.Stem,
        []);

    public static AiGenerationItemDto Failed(int index, string reason) => new(
        index,
        false,
        null,
        null,
        null,
        [reason]);

    public static AiGenerationItemDto Failed(int index, IReadOnlyList<string> reasons) => new(
        index,
        false,
        null,
        null,
        null,
        reasons);
}

/// <summary>一次生成的整体结果。</summary>
public sealed record AiGenerationResultDto(
    string Provider,
    string ProviderName,
    string Model,
    int Requested,
    int Succeeded,
    int Failed,
    IReadOnlyList<AiGenerationItemDto> Items);

/// <summary>生成过程中的一个事件。流式接口按顺序发出这些事件。</summary>
public abstract record AiGenerationEvent;

/// <summary>一道题已经落成候选题（草稿）。</summary>
/// <param name="Index">第几道（从 1 开始）。</param>
/// <param name="QuestionId">题目主键。</param>
/// <param name="Code">题号。</param>
/// <param name="Type">题型（存储值）。</param>
/// <param name="Stem">题干。</param>
/// <param name="Score">分值。</param>
public sealed record AiQuestionReadyEvent(
    int Index,
    long QuestionId,
    string Code,
    string Type,
    string Stem,
    decimal Score) : AiGenerationEvent;

/// <summary>一道题没通过校验（没落库），带原因。</summary>
public sealed record AiQuestionFailedEvent(int Index, string Error) : AiGenerationEvent;

/// <summary>整批生成结束。</summary>
public sealed record AiGenerationCompletedEvent(
    int Requested,
    int Succeeded,
    int Failed,
    string Provider,
    string ProviderName,
    string Model) : AiGenerationEvent;

/// <summary>流式接口里的一道题（一条 SSE 事件的载荷）。</summary>
public sealed record AiGenerationStreamItemDto(
    int Index,
    bool Succeeded,
    long? QuestionId,
    string? Code,
    string? Type,
    string? Stem,
    decimal? Score,
    IReadOnlyList<string> Errors);

/// <summary>
/// 流式接口里的错误事件载荷。
/// <para>
/// 流一开始就没法再改 HTTP 状态码（响应头早已发出），
/// 所以出错只能当作一条事件推给前端——否则前端看着像「生成完了」。
/// </para>
/// </summary>
/// <param name="ErrorCode">领域错误码（稳定契约）。</param>
/// <param name="Message">面向用户的中文说明。</param>
public sealed record AiGenerationStreamErrorDto(int ErrorCode, string Message);

/// <summary>
/// 流式接口的**心跳事件**载荷。
/// <para>
/// 推理模型（MiniMax M3.1-Flash）出一道综合题，思考过程要一两分钟，
/// 这期间模型一个字正文都没吐——流就是「哑」的。
/// 不发心跳，界面上的空闲超时（前端 120 秒）会先一步掐断，
/// 老师看到的就是「生成到一半没反应」；其实模型还在算。
/// </para>
/// </summary>
/// <param name="ElapsedSeconds">这一轮已经等了多久（秒）。</param>
/// <param name="Delivered">已经推给老师几道题。</param>
/// <param name="Requested">这一轮要出几道题。</param>
public sealed record AiGenerationStreamProgressDto(
    int ElapsedSeconds,
    int Delivered,
    int Requested);

/// <summary>流式接口的结束事件载荷。</summary>
public sealed record AiGenerationStreamDoneDto(
    int Requested,
    int Succeeded,
    int Failed,
    string Provider,
    string ProviderName,
    string Model);

/// <summary>
/// 流式生成接口的**事件名**（前后端共用的词表）。
/// <para>
/// 后端按这些名字推 SSE 事件，前端按同一批名字分派。
/// 两边各写一套时漂移几乎不可见：后端推了一个前端不认的事件，
/// 前端会**静默忽略**它——题目出完了、界面却像什么都没发生；
/// 反过来前端等一个后端不推的事件，就会一直等到「连接中断」。
/// </para>
/// </summary>
public static class AiStreamEvents
{
    /// <summary>一道题落库了。</summary>
    public const string Question = "question";

    /// <summary>一道题没过校验（没落库）。</summary>
    public const string Failed = "failed";

    /// <summary>心跳：模型还在算。</summary>
    public const string Progress = "progress";

    /// <summary>整批结束。</summary>
    public const string Done = "done";

    /// <summary>生成过程出错。</summary>
    public const string Error = "error";
}
