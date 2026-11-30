using Exam.Application.Common.Exceptions;
using Exam.Application.Common.Interfaces;

namespace Exam.Application.Common.Security;

/// <summary>
/// 强制改密期间的拦截规则。
///
/// <para>
/// 管理员重置密码或导入名单后，用户必须先改密才能继续用系统。
/// 这条规则只有一处定义，因为**两条入口都要拦**：
/// 走 MediatR 管道的请求由 <c>AuthorizationBehavior</c> 拦，
/// 而**绕开管道**的流式端点（AI 生成试题）要自己拦——
/// 不然同一个用户在「生成试题」上能过、在别的接口上被拦，
/// 两个入口对同一个用户给出不同的结论。
/// </para>
/// </summary>
public static class PasswordChangeGuard
{
    /// <summary>
    /// 强制改密期间不放行，就抛 <see cref="ForbiddenException"/>。
    /// </summary>
    /// <param name="currentUser">当前用户。</param>
    /// <param name="exempt">该请求是否属于「强制改密期间仍放行」的例外。</param>
    public static void EnsureCanProceed(ICurrentUser currentUser, bool exempt = false)
    {
        if (exempt)
        {
            return;
        }

        if (currentUser.MustChangePassword)
        {
            throw new ForbiddenException("请先修改初始密码，再继续使用。");
        }
    }
}
