using Exam.Application.Catalog.Contracts;
using Exam.Application.Common.Attributes;
using Exam.Application.Common.Interfaces;
using Exam.Application.Common.Markers;
using Exam.Domain.Identity;
using MediatR;

namespace Exam.Application.Catalog.Queries;

/// <summary>
/// 取题目池统计：按状态与题型拆分。
/// <para>
/// 题库 ID 为空时统计**全部题目**（含没挂到任何题库上的题），
/// 给了题库 ID 就只统计该题库里的题。
/// </para>
/// <para>
/// 与题库详情里的统计同一口径（同一个 <see cref="QuestionPoolStatistics"/>）：
/// 题量三态统计范围内全部题目，客观 / 主观只统计已发布题。
/// </para>
/// </summary>
public sealed record GetQuestionStatisticsQuery(long? BankId)
    : IAppQuery<QuestionPoolStatistics>, IAuthorizableRequest
{
    public IReadOnlyCollection<string> RequiredPermissions { get; init; } = [PermissionCatalog.QuestionRead];
}

public sealed class GetQuestionStatisticsHandler
    : IRequestHandler<GetQuestionStatisticsQuery, QuestionPoolStatistics>
{
    private readonly IQuestionRepository _questions;

    public GetQuestionStatisticsHandler(IQuestionRepository questions) => _questions = questions;

    public async Task<QuestionPoolStatistics> Handle(
        GetQuestionStatisticsQuery request,
        CancellationToken cancellationToken) =>
        await _questions.GetStatisticsAsync(request.BankId, cancellationToken);
}
