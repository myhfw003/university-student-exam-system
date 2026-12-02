using System.Runtime.CompilerServices;
using Exam.Application.Catalog.Contracts;
using Exam.Application.Common.Exceptions;
using Exam.Application.Common.Interfaces;
using Exam.Domain.Catalog;
using Exam.Domain.Identity;
using Microsoft.Extensions.Logging;
using Exam.Domain.SharedKernel.Abstractions;
using Exam.Domain.SharedKernel.Exceptions;

namespace Exam.Application.Catalog.Services;

/// <summary>
/// AI 生成试题的引擎。
/// <para>
/// **流式**：模型的输出边到边解析，凑齐一道题就落一次库、抛一个事件——
/// 老师能看着题目一道道进候选题队列，不用等整批出完
/// （8 道题实测要 25–60 秒，等整批很熬人）。
/// </para>
/// <para>
/// 校验与文件导入**共用同一套规则**：模型产的题要过同一道关，
/// 通不过的题不落库、逐条说明原因。
/// </para>
/// </summary>
public sealed class AiQuestionGenerationService
{
    private readonly IEnumerable<IQuestionGenerationProvider> _providers;
    private readonly IQuestionRepository _questions;
    private readonly IQuestionBankRepository _banks;
    private readonly ITagRepository _tags;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditRecorder _audit;
    private readonly IClock _clock;
    private readonly ICurrentUser _currentUser;
    private readonly ILogger<AiQuestionGenerationService> _logger;

    public AiQuestionGenerationService(
        IEnumerable<IQuestionGenerationProvider> providers,
        IQuestionRepository questions,
        IQuestionBankRepository banks,
        ITagRepository tags,
        IUnitOfWork unitOfWork,
        IAuditRecorder audit,
        IClock clock,
        ICurrentUser currentUser,
        ILogger<AiQuestionGenerationService> logger)
    {
        _providers = providers;
        _questions = questions;
        _banks = banks;
        _tags = tags;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _clock = clock;
        _currentUser = currentUser;
        _logger = logger;
    }

    /// <summary>
    /// 生成试题，逐题产出事件。
    /// <para>配置类错误（没配 Key、供应商不对）在第一个事件之前抛出，
    /// 调用方还能按普通错误响应回去；生成过程中的问题则走事件。</para>
    /// </summary>
    public async IAsyncEnumerable<AiGenerationEvent> GenerateAsync(
        AiGenerationParameters parameters,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var provider = ResolveProvider(parameters.Provider);
        var model = ResolveModel(provider, parameters.Model);

        var difficulty = await _tags.GetByIdAsync(parameters.DifficultyTagId, cancellationToken);
        if (difficulty is null || difficulty.Group != TagGroup.Difficulty)
        {
            throw new BusinessRuleException("难度标签不存在或不是难度维度，请重新选择。");
        }

        // 生成到哪个题库：题要挂上去，候选题队列（按题库筛）才看得到。
        // 不挂的话，老师明明生成了，队列里却是 0 道待审核。
        QuestionBank? bank = null;
        if (parameters.BankId is { } targetBankId)
        {
            // 挂题库是题库的写操作：没有这个权限就别挂，
            // 别让「能出题」变成「能改题库」。
            if (!_currentUser.HasPermission(PermissionCatalog.BankWrite))
            {
                throw new ForbiddenException("没有题库写权限，不能把生成的题挂到题库上。");
            }

            bank = await _banks.GetByIdAsync(targetBankId, cancellationToken)
                ?? throw new NotFoundException("题库不存在。");
        }

        var knowledgePoints = await ResolveKnowledgePointsAsync(
            parameters.TagIds,
            parameters.DifficultyTagId,
            cancellationToken);

        var request = new AiGenerationRequest(
            parameters.Prompt.Trim(),
            parameters.Type,
            parameters.Count,
            difficulty.Name,
            knowledgePoints);

        var now = _clock.UtcNow;
        var outcome = new GenerationOutcome();

        try
        {
            await foreach (var evt in GenerateEventsAsync(
                parameters,
                provider,
                model,
                request,
                difficulty,
                bank,
                now,
                outcome,
                cancellationToken))
            {
                yield return evt;
            }
        }
        finally
        {
            // 审计放在 finally 里：**出到一半失败也要留痕**。
            // 题目是一道道落库的，中途失败时前面那几道已经在库里了——
            // 不记这条审计，就成了「有几道题没人知道从哪来的」。
            //
            // 用 CancellationToken.None：请求被取消（客户端断开）时
            // 审计仍要写完，否则正是最该留痕的情况反而没记录。
            var summary = new Dictionary<string, object?>
            {
                ["provider"] = provider.Name,
                ["model"] = model,
                ["type"] = parameters.Type.ToStorage(),
                ["requested"] = parameters.Count,
                ["succeeded"] = outcome.Succeeded,
                ["failed"] = outcome.Failed,
            };

            if (outcome.Failure is not null)
            {
                summary["error"] = outcome.Failure;
            }

            await _audit.RecordAsync(
                "ai.generate",
                "question",
                (outcome.FirstQuestionId ?? 0).ToString(),
                summary,
                CancellationToken.None);

            // 审计记录要自己落库：流式端点绕过了 MediatR 的工作单元管道，
            // 没人替它提交——不显式提交，这条「谁在什么时候生成了题」就丢了。
            await _unitOfWork.SaveChangesAsync(CancellationToken.None);
        }

        yield return new AiGenerationCompletedEvent(
            parameters.Count,
            outcome.Succeeded,
            outcome.Failed,
            provider.Name,
            provider.DisplayName,
            model);
    }

    /// <summary>
    /// 生成过程中的事件流：题目一道道来。
    /// <para>
    /// **自己拉枚举器**：为了把「模型服务报错」单独接住——
    /// 迭代器里 try 带 catch 就不能 yield（CS1626），
    /// 所以只把 <c>MoveNextAsync</c> 裹在 catch 里，yield 留在外面。
    /// </para>
    /// </summary>
    private async IAsyncEnumerable<AiGenerationEvent> GenerateEventsAsync(
        AiGenerationParameters parameters,
        IQuestionGenerationProvider provider,
        string model,
        AiGenerationRequest request,
        Tag difficulty,
        QuestionBank? bank,
        DateTimeOffset now,
        GenerationOutcome outcome,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var scanner = new AiQuestionStreamScanner();
        var index = 0;

        var providerEnumerator = provider
            .GenerateStreamAsync(request, model, cancellationToken)
            .GetAsyncEnumerator(cancellationToken);

        try
        {
            while (true)
            {
                string chunk;

                try
                {
                    if (!await providerEnumerator.MoveNextAsync())
                    {
                        break;
                    }

                    chunk = providerEnumerator.Current;
                }
                catch (DomainException ex)
                {
                    // 失败原因要进审计：只看「出了 0 道题」是看不出所以然的，
                    // 得知道是被长度上限截断、超时，还是模型服务报错。
                    outcome.Failure = ex.Message;
                    throw;
                }

                foreach (var json in scanner.Feed(chunk))
                {
                    var (evt, ok) = await HandleQuestionAsync(
                        json,
                        ++index,
                        difficulty.Id,
                        parameters.TagIds,
                        bank,
                        now,
                        cancellationToken);

                    outcome.Count(ok, evt);
                    yield return evt;
                }
            }

            // 收尾：模型被截断时最后一道可能没凑完，能解析就算。
            var tail = scanner.Flush();
            if (tail is not null)
            {
                var (evt, ok) = await HandleQuestionAsync(
                    tail,
                    ++index,
                    difficulty.Id,
                    parameters.TagIds,
                    bank,
                    now,
                    cancellationToken);

                outcome.Count(ok, evt);
                yield return evt;
            }
        }
        finally
        {
            await providerEnumerator.DisposeAsync();
        }
    }

    /// <summary>日志里记模型原文时的截断长度。</summary>
    private const int MaxLoggedRawLength = 600;

    /// <summary>截断：模型原文可能很长，日志只留前面一段。</summary>
    private static string Truncate(string text) =>
        text.Length <= MaxLoggedRawLength ? text : text[..MaxLoggedRawLength] + "…";

    /// <summary>一道题：解析 → 校验 → 落库 → 产出事件。</summary>
    private async Task<(AiGenerationEvent Event, bool Ok)> HandleQuestionAsync(
        string json,
        int index,
        long difficultyTagId,
        IReadOnlyList<long> tagIds,
        QuestionBank? bank,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var draft = AiQuestionDraftParser.ParseQuestion(json);
        if (!draft.Succeeded || draft.Draft is null)
        {
            // 把模型原文记下来：只报「缺少题干」，支持的人无从下手——
            // 得看得到模型到底吐了什么，才知道是格式变了还是流被截断了。
            _logger.LogWarning(
                "AI 产出的第 {Index} 题解析失败（{Error}）。模型原文：{Raw}",
                index,
                draft.Error ?? "未知原因",
                Truncate(json));

            return (new AiQuestionFailedEvent(index, draft.Error ?? "模型没有给出这一题。"), false);
        }

        // 题干里的出题痕迹（「答案 B」「4 个选项」）要去掉或拦下来：
        // 这样的题进了题库就是泄题。
        var (stem, stemProblems) = AiStemQuality.Check(draft.Draft.Stem);
        if (stemProblems.Count > 0)
        {
            _logger.LogWarning(
                "AI 产出的第 {Index} 题题干有问题：{Problems}",
                index,
                string.Join("；", stemProblems));

            return (new AiQuestionFailedEvent(index, string.Join("；", stemProblems)), false);
        }

        // 模型产的题走导入那套规则：不合法就不落库，并说清哪里不合法。
        // 选项与评分步骤走**结构化**那条路：模型的提示里常有管道与换行，
        // 拼成竖线分隔的文本再解析会把字段读错位（2026-12-02 公测机实测：
        // 十道综合题全被判「步骤格式不正确」）。校验规则仍是同一份。
        var (parsed, errors) = QuestionImportParser.Parse(
            AiDraftRowMapper.ToRow(draft.Draft with { Stem = stem }),
            AiDraftRowMapper.ToParts(draft.Draft));

        if (parsed is null)
        {
            // 校验没过也要留痕：只看「10 道未通过验证」是看不出所以然的。
            // 2026-12-02 公测机上十道综合题全败，服务端日志里却什么也没有，
            // 只能靠界面上的报错反推。
            var reasons = string.Join("；", errors.Select(e => $"{e.Field}：{e.Reason}"));

            _logger.LogWarning(
                "AI 产出的第 {Index} 题没通过校验：{Reasons}。题干：{Stem}",
                index,
                reasons,
                Truncate(draft.Draft.Stem));

            return (new AiQuestionFailedEvent(index, reasons), false);
        }

        var code = await NextCodeAsync(now, index, cancellationToken);
        var question = QuestionComposer.Compose(
            parsed,
            code,
            difficultyTagId,
            tagIds,
            QuestionSource.Generated,
            batchId: null,
            now,
            _currentUser.UserId);

        try
        {
            // 发布校验：过了这一关，这道题才是能发布的候选题。
            question.EnsureValid();
        }
        catch (QuestionValidationException ex)
        {
            _logger.LogWarning(
                "AI 产出的第 {Index} 题过不了发布校验：{Reason}",
                index,
                Describe(ex));

            return (new AiQuestionFailedEvent(index, Describe(ex)), false);
        }

        await _questions.AddAsync(question, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        // 挂到目标题库上：题目主键是入库后才有的，所以得先存再挂。
        // 每道题都单独挂一次：一道题落库就能在候选题队列里看见，
        // 不用等整批生成完。
        if (bank is not null)
        {
            bank.AddQuestion(question.Id, now, _currentUser.UserId);
            _banks.Update(bank);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return (
            new AiQuestionReadyEvent(
                index,
                question.Id,
                question.Code,
                parsed.Type.ToStorage(),
                parsed.Stem,
                parsed.Score),
            true);
    }

    private IQuestionGenerationProvider ResolveProvider(string name)
    {
        var providers = _providers.ToList();
        if (providers.Count == 0)
        {
            throw new AiProviderNotConfiguredException(
                "服务端没有配置任何 AI 服务。请先配置供应商与 API Key。");
        }

        var provider = providers.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        if (provider is null)
        {
            throw new AiProviderNotConfiguredException(
                $"没有名为「{name}」的 AI 服务。可用：{string.Join("、", providers.Select(p => p.DisplayName))}。");
        }

        if (!provider.IsConfigured)
        {
            throw new AiProviderNotConfiguredException(
                $"{provider.DisplayName} 尚未配置 API Key，无法生成试题。请让管理员在服务端配置后再试。");
        }

        return provider;
    }

    private static string ResolveModel(IQuestionGenerationProvider provider, string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return provider.DefaultModel;
        }

        var trimmed = model.Trim();
        if (!provider.Models.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException($"供应商 {provider.DisplayName} 不支持模型「{trimmed}」。");
        }

        return trimmed;
    }

    private async Task<IReadOnlyList<string>> ResolveKnowledgePointsAsync(
        IReadOnlyList<long> tagIds,
        long difficultyTagId,
        CancellationToken cancellationToken)
    {
        if (tagIds.Count == 0)
        {
            return [];
        }

        var tags = await _tags.GetByIdsAsync(tagIds.Distinct().ToList(), cancellationToken);
        var byId = tags.ToDictionary(t => t.Id);
        var names = new List<string>();

        foreach (var id in tagIds.Distinct())
        {
            if (id == difficultyTagId)
            {
                throw new BusinessRuleException("难度标签不能同时作为知识点标签。");
            }

            if (!byId.TryGetValue(id, out var tag))
            {
                throw new BusinessRuleException($"知识点标签不存在（{id}），请重新选择。");
            }

            if (tag.Group == TagGroup.Organization)
            {
                throw new BusinessRuleException($"组织维度的标签「{tag.Name}」不能挂到题目上。");
            }

            names.Add(tag.Name);
        }

        return names;
    }

    /// <summary>题号：AI-时间戳-序号。重了就往后排。</summary>
    private async Task<string> NextCodeAsync(
        DateTimeOffset now,
        int index,
        CancellationToken cancellationToken)
    {
        var baseCode = $"AI-{now:yyyyMMddHHmmss}-{index:D2}";
        var code = baseCode;
        var suffix = 1;

        while (await _questions.CodeExistsAsync(code, null, cancellationToken))
        {
            suffix++;
            code = $"{baseCode}-{suffix}";
        }

        return code;
    }

    private static string Describe(QuestionValidationException ex)
    {
        if (ex.Errors.Count == 0)
        {
            return ex.Message;
        }

        return string.Join(
            "；",
            ex.Errors.SelectMany(e => e.Value.Select(reason => $"{e.Key}：{reason}")));
    }
    /// <summary>这一轮生成的账：出了几道、失败几道、为什么失败。</summary>
    private sealed class GenerationOutcome
    {
        /// <summary>落库成功几道。</summary>
        public int Succeeded { get; private set; }

        /// <summary>没过校验几道。</summary>
        public int Failed { get; private set; }

        /// <summary>第一道落库的题的主键（审计用它当目标）。</summary>
        public long? FirstQuestionId { get; private set; }

        /// <summary>失败原因（模型服务报错、被长度上限截断、超时……）。</summary>
        public string? Failure { get; set; }

        /// <summary>记一道题的结果。</summary>
        public void Count(bool ok, AiGenerationEvent evt)
        {
            if (ok)
            {
                Succeeded++;
                FirstQuestionId ??= (evt as AiQuestionReadyEvent)?.QuestionId;
            }
            else
            {
                Failed++;
            }
        }
    }

}
