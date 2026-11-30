using Exam.Domain.SharedKernel.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Exam.Web.Middleware;

/// <summary>
/// 统一的 ProblemDetails 输出（作为 <see cref="IActionResult"/>）。
///
/// <para>
/// <see cref="ProblemDetailsWriter"/> 是直接往响应里写的，异常处理中间件用得上；
/// 但模型绑定失败的自动 400 由 MVC 在**动作执行之前**就要给出响应，
/// 那条路上只能给一个 <see cref="IActionResult"/>。两者落到同一个出口，
/// 错误响应就都带 <c>errorCode</c> 与 <c>traceId</c>（05-api.md §1.2）。
/// </para>
/// </summary>
internal sealed class ProblemDetailsResult : IActionResult
{
    private readonly int _errorCode;
    private readonly string _detail;
    private readonly int _statusCode;
    private readonly IReadOnlyDictionary<string, string[]>? _errors;

    public ProblemDetailsResult(
        int errorCode,
        string detail,
        int statusCode,
        IReadOnlyDictionary<string, string[]>? errors = null)
    {
        _errorCode = errorCode;
        _detail = detail;
        _statusCode = statusCode;
        _errors = errors;
    }

    public Task ExecuteResultAsync(ActionContext context)
        => ProblemDetailsWriter.WriteAsync(context.HttpContext, _errorCode, _detail, _statusCode, _errors);
}

/// <summary>
/// 模型绑定失败（缺必填字段、类型不对）的错误出口。
///
/// <para>
/// 默认行为是 ASP.NET Core 的自动 400：响应体是英文的
/// <c>ValidationProblemDetails</c>，既没有 <c>errorCode</c> 也没有 <c>traceId</c>，
/// 与本服务的错误契约对不上，界面上也只能显示一句
/// 「One or more validation errors occurred.」。这里改成走统一出口，
/// 并把默认的英文提示换成中文。
/// </para>
/// </summary>
internal static class ModelStateProblemFactory
{
    /// <summary>
    /// 把 ModelState 变成统一出口要的「字段 → 错误文案」。
    /// </summary>
    public static IActionResult Create(ActionContext context)
    {
        var errors = context.ModelState
            .Where(entry => entry.Value is { Errors.Count: > 0 })
            .ToDictionary(
                entry => NormalizeKey(entry.Key),
                entry => entry.Value!.Errors.Select(Describe).ToArray(),
                StringComparer.Ordinal);

        return new ProblemDetailsResult(
            ErrorCodes.ValidationFailed,
            "请求参数校验失败。",
            StatusCodes.Status400BadRequest,
            errors);
    }

    /// <summary>
    /// 字段名归一化：去掉 JSON 路径前缀（<c>$.</c>），保留数组下标。
    /// <para>
    /// 绑定到 body 时 ModelState 的键是属性名（<c>Code</c>），
    /// 绑定到查询串时是参数名；两种都要能对上前端那张字段名词表。
    /// </para>
    /// </summary>
    private static string NormalizeKey(string key)
    {
        var trimmed = key.Trim();
        if (trimmed.StartsWith("$.", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..];
        }

        return trimmed.Length == 0 ? "请求体" : trimmed;
    }

    /// <summary>
    /// 把 ASP.NET Core 的默认英文提示换成中文。
    /// <para>
    /// 只认得几种固定句式；认不出来的原样带出（不猜），
    /// 免得把真正的错误信息改坏。
    /// </para>
    /// </summary>
    private static string Describe(ModelError error)
    {
        var message = error.ErrorMessage;
        if (string.IsNullOrWhiteSpace(message))
        {
            return "取值不合法。";
        }

        if (message.Contains("field is required", StringComparison.OrdinalIgnoreCase))
        {
            return "不能为空。";
        }

        if (message.Contains("must be a string with a maximum length", StringComparison.OrdinalIgnoreCase)
            || message.Contains("must be a string with a minimum length", StringComparison.OrdinalIgnoreCase))
        {
            return "长度超出限制。";
        }

        if (message.Contains("could not be converted to", StringComparison.OrdinalIgnoreCase))
        {
            return "格式不正确。";
        }

        if (message.Contains("must be between", StringComparison.OrdinalIgnoreCase))
        {
            return "取值超出允许范围。";
        }

        if (message.Contains("must match the regular expression", StringComparison.OrdinalIgnoreCase))
        {
            return "格式不正确。";
        }

        return message;
    }
}
