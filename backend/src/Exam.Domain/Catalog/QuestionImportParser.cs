using Exam.Domain.SharedKernel.Exceptions;

namespace Exam.Domain.Catalog;

/// <summary>导入解析出的选项。</summary>
public sealed record ParsedOption(string Key, string Text, bool IsCorrect);

/// <summary>导入解析出的评分要点。</summary>
public sealed record ParsedKeypoint(string Text, IReadOnlyList<string> Keywords);

/// <summary>
/// 导入解析出的评分步骤。
/// <para>
/// 参考答案是第四段（可选）：「编码|提示|分值|参考答案」。
/// 没有它时题目能导入，但发布校验过不去（每个步骤都要有参考答案）。
/// </para>
/// </summary>
public sealed record ParsedStep(string Code, string Prompt, decimal Score, string? ReferenceAnswer = null);

/// <summary>
/// 模型那条路给过来的**结构化**内容。
/// <para>
/// 文件导入走的是「一行单元格」：选项用竖线拼、评分步骤也用竖线拼。
/// 模型的提示里常带竖线（<c>ps -ef | grep java | head -n 5</c>）与换行，
/// 拼成文本再解析，字段就错位了——「分值」读到的是提示里的一段，
/// 整批题被判「步骤格式不正确」而一道都进不了库
/// （2026-12-02 公测机实测：十道综合题全部未通过验证）。
/// </para>
/// <para>
/// 所以模型这条路直接把选项与步骤按结构给过来，
/// **校验规则与文件导入那条路仍是同一份**（同一个 <see cref="QuestionImportParser"/>）。
/// </para>
/// </summary>
/// <param name="Options">选项（每个元素一个选项，形如「A. 甲」）；为 null 时按行里的文本解析。</param>
/// <param name="Steps">评分步骤；为 null 时按行里的文本解析。</param>
public sealed record StructuredQuestionParts(
    IReadOnlyList<string>? Options = null,
    IReadOnlyList<AiQuestionDraftStep>? Steps = null);

/// <summary>导入解析出的一道题（尚未落库）。</summary>
public sealed record ParsedQuestion(
    string? Code,
    QuestionType Type,
    string Stem,
    decimal Score,
    string? Analysis,
    string? ReferenceAnswer,
    IReadOnlyList<ParsedOption> Options,
    IReadOnlyList<ParsedKeypoint> Keypoints,
    IReadOnlyList<ParsedStep> Steps,
    IReadOnlyList<string> TagNames,
    string? DifficultyName);

/// <summary>
/// 导入行的解析器。
/// <para>
/// 纯领域逻辑：不碰数据库、不碰文件格式，只把「一行单元格」翻译成「一道题」，
/// 并给出字段级错误。文件格式（CSV / XLSX）与列映射在基础设施与应用层。
/// </para>
/// </summary>
public static class QuestionImportParser
{
    /// <summary>导入支持的列（目标字段名）。</summary>
    public static IReadOnlyList<string> SupportedFields { get; } =
    [
        "code",
        "type",
        "stem",
        "options",
        "answer",
        "steps",
        "analysis",
        "referenceAnswer",
        "score",
        "difficulty",
        "tags",
    ];

    /// <summary>列名别名 → 标准字段名。</summary>
    public static IReadOnlyDictionary<string, string> FieldAliases { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["题号"] = "code",
            ["编号"] = "code",
            ["code"] = "code",
            ["题型"] = "type",
            ["类型"] = "type",
            ["题目类型"] = "type",
            ["type"] = "type",
            ["题干"] = "stem",
            ["题目"] = "stem",
            ["试题题干"] = "stem",
            ["stem"] = "stem",
            ["选项"] = "options",
            ["options"] = "options",
            ["答案"] = "answer",
            ["正确答案"] = "answer",
            ["answer"] = "answer",
            ["步骤"] = "steps",
            ["评分步骤"] = "steps",
            ["steps"] = "steps",
            ["解析"] = "analysis",
            ["答案解析"] = "analysis",
            ["analysis"] = "analysis",
            ["参考答案"] = "referenceAnswer",
            ["referenceAnswer"] = "referenceAnswer",
            ["分值"] = "score",
            ["分数"] = "score",
            ["score"] = "score",
            ["难度"] = "difficulty",
            ["difficulty"] = "difficulty",
            ["知识点"] = "tags",
            ["知识点标签"] = "tags",
            ["标签"] = "tags",
            ["tags"] = "tags",
        };

    /// <summary>难度名称 → 等级。</summary>
    private static readonly Dictionary<string, int> DifficultyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["基础"] = 1,
        ["简单"] = 1,
        ["容易"] = 1,
        ["中等"] = 2,
        ["一般"] = 2,
        ["较难"] = 3,
        ["困难"] = 4,
        ["难"] = 3,
        ["极难"] = 5,
    };

    /// <summary>解析一行。返回解析结果与字段级错误。</summary>
    /// <param name="row">一行单元格。</param>
    /// <param name="parts">
    /// 结构化的选项与步骤（模型那条路）。为 null 时按行里的文本解析——
    /// 文件导入就是这条。给了就用结构化的值：竖线分隔的文本装不下
    /// 模型给的提示（提示里常有管道与换行，解析时字段会错位）。
    /// </param>
    public static (ParsedQuestion? Question, IReadOnlyList<ImportRowError> Errors) Parse(
        IReadOnlyDictionary<string, string?> row,
        StructuredQuestionParts? parts = null)
    {
        var errors = new List<ImportRowError>();

        var code = Trim(row.GetValueOrDefault("code"));
        var stem = Trim(row.GetValueOrDefault("stem"));
        var typeText = Trim(row.GetValueOrDefault("type"));
        var optionsText = Trim(row.GetValueOrDefault("options"));
        var answerText = Trim(row.GetValueOrDefault("answer"));
        var analysis = Trim(row.GetValueOrDefault("analysis"));
        var referenceAnswer = Trim(row.GetValueOrDefault("referenceAnswer"));
        var stepsText = Trim(row.GetValueOrDefault("steps"));
        var scoreText = Trim(row.GetValueOrDefault("score"));
        var difficultyText = Trim(row.GetValueOrDefault("difficulty"));
        var tagsText = Trim(row.GetValueOrDefault("tags"));

        if (string.IsNullOrEmpty(stem))
        {
            errors.Add(new ImportRowError("stem", "题干不能为空。"));
        }

        var type = QuestionTypes.FromName(typeText) ?? QuestionTypes.FromStorage(typeText);
        if (type is null)
        {
            errors.Add(new ImportRowError("type", $"无法识别的题型「{typeText}」。"));
        }

        var score = 5m;
        if (!string.IsNullOrEmpty(scoreText))
        {
            if (!decimal.TryParse(scoreText, out var parsedScore) || parsedScore <= 0 || parsedScore > Score.MaxQuestionScore)
            {
                errors.Add(new ImportRowError("score", $"分值「{scoreText}」不合法。"));
            }
            else
            {
                score = parsedScore;
            }
        }

        var options = (parts?.Options is { } givenOptions
            ? ParseOptions(givenOptions)
            : ParseOptions(optionsText)).ToList();
        var keypoints = new List<ParsedKeypoint>();
        var steps = new List<ParsedStep>();

        switch (type)
        {
            case QuestionType.Single:
            case QuestionType.Multi:
            case QuestionType.Judge:
                if (options.Count == 0)
                {
                    errors.Add(new ImportRowError("options", "客观题必须填写选项。"));
                }
                else
                {
                    options = ApplyAnswer(options, answerText, errors);
                }

                break;

            case QuestionType.Short:
                if (string.IsNullOrEmpty(answerText))
                {
                    errors.Add(new ImportRowError("answer", "简答题必须填写参考答案。"));
                }
                else
                {
                    keypoints.Add(new ParsedKeypoint(answerText, []));
                }

                break;

            case QuestionType.Comprehensive:
                steps = (parts?.Steps is { } givenSteps
                    ? ParseSteps(givenSteps, errors)
                    : ParseSteps(stepsText, errors)).ToList();
                if (steps.Count == 0)
                {
                    errors.Add(new ImportRowError("steps", "综合题必须填写评分步骤。"));
                }

                break;
        }

        // 综合题的分值必须等于步骤分值之和（发布校验就是这么判的）：
        // 没填分值时按步骤之和算，填了却不一致算这一行的错。
        if (type == QuestionType.Comprehensive && steps.Count > 0)
        {
            var stepTotal = steps.Sum(s => s.Score);
            if (string.IsNullOrEmpty(scoreText))
            {
                score = stepTotal;
            }
            else if (score != stepTotal)
            {
                errors.Add(new ImportRowError(
                    "score",
                    $"综合题的分值（{score}）必须等于步骤分值之和（{stepTotal}）。"));
            }
        }

        var tagNames = (tagsText ?? string.Empty)
            .Split(['，', ',', '、', '；', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (tagNames.Count > Question.MaxTagCount)
        {
            errors.Add(new ImportRowError("tags", $"标签数量不能超过 {Question.MaxTagCount} 个。"));
        }

        string? difficultyName = null;
        if (!string.IsNullOrEmpty(difficultyText))
        {
            if (!DifficultyNames.ContainsKey(difficultyText) && !int.TryParse(difficultyText, out _))
            {
                errors.Add(new ImportRowError("difficulty", $"无法识别的难度「{difficultyText}」。"));
            }
            else
            {
                difficultyName = difficultyText;
            }
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        return (
            new ParsedQuestion(
                code,
                type!.Value,
                stem!,
                score,
                analysis,
                referenceAnswer,
                options,
                keypoints,
                steps,
                tagNames,
                difficultyName),
            errors);
    }

    /// <summary>
    /// 解析选项。两种写法都支持：
    /// <c>A. 甲|B. 乙</c> 与多行每行一个。
    /// </summary>
    public static IReadOnlyList<ParsedOption> ParseOptions(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var options = new List<ParsedOption>();

        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var part in line.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = part.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                options.Add(ParseOption(trimmed));
            }
        }

        return options;
    }

    /// <summary>
    /// 解析**结构化**的选项（模型那条路）。
    /// <para>
    /// 每个元素就是**一个**选项（形如「A. 甲」），不再按竖线拆——
    /// 选项正文里出现竖线时（<c>ps -ef | grep java</c>），
    /// 按竖线拆会把一个选项劈成两个，题目里就多出一个莫名其妙的选项。
    /// </para>
    /// </summary>
    public static IReadOnlyList<ParsedOption> ParseOptions(IReadOnlyList<string> options)
    {
        var parsed = new List<ParsedOption>();

        foreach (var option in options)
        {
            var trimmed = option?.Trim() ?? string.Empty;
            if (trimmed.Length == 0)
            {
                continue;
            }

            parsed.Add(ParseOption(trimmed));
        }

        return parsed;
    }

    /// <summary>一个选项的文本 → 键 + 正文。</summary>
    private static ParsedOption ParseOption(string trimmed)
    {
        var separator = trimmed.IndexOfAny(['.', '．', '、']);
        if (separator <= 0)
        {
            return new ParsedOption(string.Empty, trimmed, false);
        }

        var key = trimmed[..separator].Trim().TrimEnd('.', '．').Trim();
        var content = trimmed[(separator + 1)..].Trim();
        return new ParsedOption(key.ToUpperInvariant(), content, false);
    }

    /// <summary>
    /// 解析**结构化**的评分步骤（模型那条路）。
    /// <para>
    /// 模型的步骤提示里常带竖线（<c>ps -ef | grep java | head -n 5</c>）
    /// 与换行，拼成「编码|提示|分值|参考答案」的文本再解析，
    /// 字段会错位——「分值」读到的是提示里的一段，
    /// 整批题被判「步骤格式不正确」而一道都进不了库
    /// （2026-12-02 公测机实测）。
    /// </para>
    /// <para>
    /// 校验规则与文本那条路**同一份**（分值范围、步骤序号、错误说法都一样）。
    /// </para>
    /// </summary>
    public static IReadOnlyList<ParsedStep> ParseSteps(
        IReadOnlyList<AiQuestionDraftStep> steps,
        ICollection<ImportRowError> errors)
    {
        var parsed = new List<ParsedStep>();
        var index = 1;

        foreach (var step in steps)
        {
            // 模型没给分值时按 5 分算（模型那条路的约定；文件导入那边缺分值算错）。
            var score = step.Score ?? DefaultStepScore;

            if (!IsValidStepScore(score))
            {
                errors.Add(new ImportRowError(
                    "steps",
                    $"第 {index} 个步骤的分值「{step.Score?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "空"}」不合法。"));
                index++;
                continue;
            }

            // 步骤编码为空时按序号补上（与文本那条路一致）。
            var code = string.IsNullOrWhiteSpace(step.Code) ? $"s{index}" : step.Code.Trim();

            parsed.Add(new ParsedStep(code, step.Prompt, score, step.ReferenceAnswer));
            index++;
        }

        return parsed;
    }

    /// <summary>模型没给步骤分值时按多少分算。</summary>
    private const decimal DefaultStepScore = 5m;

    /// <summary>步骤分值是否在允许范围内。</summary>
    private static bool IsValidStepScore(decimal score) =>
        score > 0 && score <= Score.MaxQuestionScore;

    /// <summary>
    /// 解析评分步骤。格式：<c>s1|提示|分值</c>，多步用换行分隔。
    /// <para>第四段是参考答案（可选）：<c>s1|提示|分值|参考答案</c>。</para>
    /// </summary>
    public static IReadOnlyList<ParsedStep> ParseSteps(
        string? text,
        ICollection<ImportRowError> errors)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var steps = new List<ParsedStep>();
        var index = 1;

        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length < 3)
            {
                errors.Add(new ImportRowError("steps", $"第 {index} 个步骤格式不正确，应为「编码|提示|分值」。"));
                index++;
                continue;
            }

            if (!decimal.TryParse(parts[2], out var score) || !IsValidStepScore(score))
            {
                errors.Add(new ImportRowError("steps", $"第 {index} 个步骤的分值「{parts[2]}」不合法。"));
                index++;
                continue;
            }

            // 第四段是参考答案（可选）：没有它题目能导入，但发布校验过不去
            // （每个评分步骤都要有参考答案），老师得再手工补一遍。
            var reference = parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[3])
                ? parts[3].Trim()
                : null;

            steps.Add(new ParsedStep(parts[0], parts[1], score, reference));
            index++;
        }

        return steps;
    }

    /// <summary>把答案列应用到选项上。答案引用了不存在的选项时报错。</summary>
    private static List<ParsedOption> ApplyAnswer(
        List<ParsedOption> options,
        string? answerText,
        ICollection<ImportRowError> errors)
    {
        if (string.IsNullOrWhiteSpace(answerText))
        {
            errors.Add(new ImportRowError("answer", "客观题必须填写答案。"));
            return options;
        }

        var keys = answerText
            .Split(['，', ',', '；', ';', ' ', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(k => k.ToUpperInvariant())
            .Where(k => k.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (keys.Count == 0)
        {
            errors.Add(new ImportRowError("answer", "答案不能为空。"));
            return options;
        }

        var existing = options.Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (!existing.Contains(key))
            {
                errors.Add(new ImportRowError("answer", $"答案 {key} 不在选项范围内。"));
                return options;
            }
        }

        return options
            .Select(o => o with { IsCorrect = keys.Contains(o.Key) })
            .ToList();
    }

    private static string? Trim(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
