namespace Exam.Domain.Catalog;

/// <summary>
/// 给模型的**输出预算**（<c>max_tokens</c>）怎么算。
/// <para>
/// **推理模型会先把预算花在思考上**：MiniMax M3.1-Flash 出 10 道综合题，
/// 思考过程本身就要一万八千 token（2026-12-02 公测机实测），
/// 正文才开始写就已经把 8192 的预算吃光了——一道题都出不来，
/// 而且服务端看不出「被截断」，只报一句「没有可用题目」。
/// </para>
/// <para>
/// 所以预算要**随题量长**：题越多，思考越长、答案也越长。
/// </para>
/// </summary>
public static class AiTokenBudget
{
    /// <summary>
    /// 预算的硬上限。
    /// <para>
    /// 再大也没有意义（模型写不了那么多），而部分供应商对 <c>max_tokens</c>
    /// 有自己的上限（MiniMax M3.1-Flash 是 524288）——越过上限会被拒。
    /// </para>
    /// </summary>
    public const int HardCap = 131072;

    /// <summary>
    /// 算出这一次请求该给的预算。
    /// </summary>
    /// <param name="baseTokens">基础预算（一道题也要用的那部分）。</param>
    /// <param name="perQuestionTokens">每多一道题追加的预算。</param>
    /// <param name="capTokens">上限。</param>
    /// <param name="count">这次要出几道题。</param>
    public static int Resolve(int baseTokens, int perQuestionTokens, int capTokens, int count)
    {
        var baseBudget = baseTokens > 0 ? baseTokens : 0;
        var perQuestion = perQuestionTokens > 0 ? perQuestionTokens : 0;

        // 一道题不加成——加的是「多出来的那些题」。
        // 用 long 算：int 乘法会溢出（题量很大或配置写大的时候）。
        long extra = count > 1 ? (long)(count - 1) * perQuestion : 0;

        long total = (long)baseBudget + extra;

        var cap = capTokens > 0 ? capTokens : HardCap;
        if (cap > HardCap)
        {
            cap = HardCap;
        }

        if (total > cap)
        {
            total = cap;
        }

        if (total < 1)
        {
            return 1;
        }

        return (int)total;
    }
}
