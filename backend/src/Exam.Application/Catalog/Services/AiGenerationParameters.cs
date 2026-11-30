using Exam.Domain.Catalog;

namespace Exam.Application.Catalog.Services;

/// <summary>一次生成请求的参数（命令与服务共用）。</summary>
public sealed record AiGenerationParameters(
    string Provider,
    string? Model,
    int Count,
    QuestionType Type,
    long DifficultyTagId,
    IReadOnlyList<long> TagIds,
    string Prompt,
    // 生成到哪个题库（题库主键）。给了就把生成的题挂到这个题库上：
    // 不挂题库的话，候选题队列（按题库筛）里看不到这些题——
    // 老师明明生成了，队列却显示 0 道待审核。
    long? BankId);
