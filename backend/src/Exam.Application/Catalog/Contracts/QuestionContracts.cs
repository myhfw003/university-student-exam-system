using Exam.Domain.Catalog;

namespace Exam.Application.Catalog.Contracts;

/// <summary>客观题选项。</summary>
public sealed record QuestionOptionDto(string Key, string Text, bool IsCorrect);

/// <summary>简答评分要点。</summary>
public sealed record QuestionKeypointDto(string Text, IReadOnlyList<string> Keywords);

/// <summary>综合题评分步骤。</summary>
public sealed record QuestionStepDto(
    string Code,
    string Prompt,
    string? ReferenceAnswer,
    IReadOnlyList<string> Keywords,
    decimal Score);

/// <summary>题目附件。</summary>
public sealed record QuestionAttachmentDto(long Id, string FileName, string ContentType, long SizeBytes);

/// <summary>题目摘要。</summary>
public sealed record QuestionSummaryDto(
    long Id,
    string Code,
    string Type,
    string TypeLabel,
    string Stem,
    decimal DefaultScore,
    string Status,
    string StatusLabel,
    string Source,
    long DifficultyTagId,
    IReadOnlyList<long> TagIds,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt);

/// <summary>题目详情。</summary>
public sealed record QuestionDetailDto(
    QuestionSummaryDto Question,
    IReadOnlyList<QuestionOptionDto> Options,
    IReadOnlyList<QuestionKeypointDto> Keypoints,
    IReadOnlyList<QuestionStepDto> Steps,
    IReadOnlyList<QuestionAttachmentDto> Attachments,
    string? Analysis,
    string? ReferenceAnswer);

/// <summary>分页的题目列表。</summary>
public sealed record QuestionListResponse(
    IReadOnlyList<QuestionSummaryDto> Items,
    int Total,
    int Page,
    int Size);

/// <summary>批量状态变更的单条结果。</summary>
public sealed record BatchStatusItem(long QuestionId, bool Succeeded, string? Reason);

/// <summary>批量状态变更的结果。</summary>
public sealed record BatchStatusResult(int Total, int Succeeded, IReadOnlyList<BatchStatusItem> Items);

/// <summary>题库摘要。</summary>
public sealed record QuestionBankSummaryDto(long Id, string Name, string? Description, int QuestionCount);

/// <summary>题库详情，含题目清单与三态统计。</summary>
public sealed record QuestionBankDetailDto(
    QuestionBankSummaryDto Bank,
    IReadOnlyList<QuestionSummaryDto> Questions,
    QuestionPoolStatistics Statistics);

/// <summary>
/// 题目池统计：按状态与题型拆分。
/// <para>
/// 范围可以是某个题库，也可以是全部题目（不带题库 ID 时）——
/// 两个范围用的是同一套口径，所以题库详情里的统计与题目池统计永远对得上。
/// </para>
/// <para>
/// 题量三态统计的是范围内的全部题目；
/// 客观 / 主观的**题量与分值只统计已发布题**——它们回答的是
/// 「这些题现在能组进卷里多少分」，草稿题还不算数。
/// </para>
/// </summary>
public sealed record QuestionPoolStatistics(
    int Total,
    int Draft,
    int Published,
    int Disabled,
    int ObjectiveCount,
    decimal ObjectiveScore,
    int SubjectiveCount,
    decimal SubjectiveScore);
