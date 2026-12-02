using Exam.Domain.Catalog;

namespace Exam.Infrastructure.Ai;

/// <summary>
/// AI 生成的配置。
/// <para>
/// <b>API Key 不进仓库</b>：配置里只留空的 <c>ApiKey</c>，
/// 真值由环境变量给（<c>AiGeneration__Providers__&lt;厂商&gt;__ApiKey</c>）。
/// </para>
/// </summary>
public sealed class AiGenerationOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "AiGeneration";

    /// <summary>是否启用 AI 生成。关掉后界面直接看不到入口。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>默认供应商（界面上默认选中哪个）。</summary>
    public string DefaultProvider { get; set; } = "minimax";

    /// <summary>供应商配置：名字 → 配置。</summary>
    public Dictionary<string, AiProviderOptions> Providers { get; set; } = [];

    /// <summary>
    /// 流式生成的**心跳间隔**（秒）。
    /// <para>
    /// 模型思考期间一道题都出不来，流是「哑」的——界面上的空闲超时
    /// （前端 120 秒）会先一步掐断，老师看到的就是「没反应」。
    /// 每隔这么久推一条心跳，告诉界面「还在算」。
    /// </para>
    /// </summary>
    public int HeartbeatSeconds { get; set; } = 15;
}

/// <summary>单个供应商的配置。</summary>
public sealed class AiProviderOptions
{
    /// <summary>界面上显示的名字。</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>OpenAI 兼容接口的根地址（如 https://api.minimaxi.com/v1）。</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>API Key。留空即视为未配置。</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>默认模型。</summary>
    public string DefaultModel { get; set; } = string.Empty;

    /// <summary>可切换的模型清单。</summary>
    public List<string> Models { get; set; } = [];

    /// <summary>采样温度。</summary>
    public double Temperature { get; set; } = 0.7;

    /// <summary>
    /// 单次生成的**基础** token 预算（<c>max_tokens</c>）。
    /// <para>
    /// **别把它当成「答案能写多少」**：推理模型（MiniMax M3.1-Flash）
    /// 先写一长段思考才开始写答案，思考也算在这个预算里。
    /// 实测出 10 道综合题，思考就要一万八千 token——
    /// 预算给 8192 的话，答案一个字都吐不出来（2026-12-02 公测机实测）。
    /// </para>
    /// </summary>
    public int MaxTokens { get; set; } = 32768;

    /// <summary>
    /// 每**多一道题**追加的 token 预算。
    /// <para>
    /// 题越多，模型的思考越长、答案也越长，所以预算要随题量长。
    /// 设成 0 就退回「不管出几道题都用同一个预算」。
    /// </para>
    /// </summary>
    public int MaxTokensPerQuestion { get; set; } = 4096;

    /// <summary>
    /// 预算上限。
    /// <para>
    /// 供应商对 <c>max_tokens</c> 有自己的上限（MiniMax M3.1-Flash 是 524288），
    /// 越过会被拒；这里再压一道，别去顶人家的天花板。
    /// </para>
    /// </summary>
    public int MaxTokensCap { get; set; } = AiTokenBudget.HardCap;

    /// <summary>
    /// 调用超时（秒）。
    /// <para>
    /// 实测 8 道题要 25–60 秒，慢模型更久；给足余量，
    /// 否则用户会看到「生成失败」，而模型其实还在算。
    /// </para>
    /// </summary>
    public int TimeoutSeconds { get; set; } = 300;

    /// <summary>是否要求模型输出 JSON 对象（response_format=json_object）。</summary>
    public bool JsonMode { get; set; } = true;
}
