using Exam.Domain.Catalog;
using Shouldly;

namespace Exam.Domain.UnitTests.Catalog;

/// <summary>
/// 给模型的输出预算（max_tokens）怎么算。
/// <para>
/// **推理模型先把预算花在思考上**：MiniMax M3.1-Flash 出 10 道综合题，
/// 思考过程本身就要一万八千 token（2026-12-02 公测机实测），
/// 预算给 8192 的话，正文一个字都吐不出来——一道题都出不来，
/// 而服务端还看不出「被截断」，只报一句「没有可用题目」。
/// </para>
/// </summary>
public sealed class AiTokenBudgetTests
{
    [Fact]
    public void 一道题只给基础预算()
    {
        AiTokenBudget.Resolve(32768, 4096, 131072, 1).ShouldBe(32768);
    }

    [Fact]
    public void 题越多预算越多()
    {
        // 十道题：基础预算 + 九道题的加成。
        AiTokenBudget.Resolve(32768, 4096, 131072, 10)
            .ShouldBe(32768 + 9 * 4096);
    }

    [Fact]
    public void 预算不超过上限()
    {
        // 题很多时不能一路涨上去：供应商对 max_tokens 有自己的上限，
        // 越过会被拒（MiniMax M3.1-Flash 是 524288）。
        AiTokenBudget.Resolve(32768, 4096, 65536, 1000).ShouldBe(65536);
    }

    [Fact]
    public void 上限本身也不能超过硬顶()
    {
        // 配置把上限写大了也不越过硬顶。
        AiTokenBudget.Resolve(32768, 4096, 999999, 1000).ShouldBe(AiTokenBudget.HardCap);
    }

    [Fact]
    public void 加成关掉就退回固定预算()
    {
        AiTokenBudget.Resolve(32768, 0, 131072, 10).ShouldBe(32768);
    }

    [Fact]
    public void 配置离谱时也不会算出零或负数()
    {
        AiTokenBudget.Resolve(0, 0, 0, 0).ShouldBe(1);
        AiTokenBudget.Resolve(-100, -100, -100, 5).ShouldBe(1);
    }

    [Fact]
    public void 题量很大时乘法不溢出()
    {
        // int 乘法会溢出：结果得是上限，不能变成负数或乱数。
        var budget = AiTokenBudget.Resolve(32768, 4096, 131072, int.MaxValue);

        budget.ShouldBe(131072);
    }
}
