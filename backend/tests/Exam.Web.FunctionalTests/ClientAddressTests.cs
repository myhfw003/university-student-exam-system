using Exam.Web.Security;
using Shouldly;

namespace Exam.Web.FunctionalTests;

/// <summary>
/// 客户端地址（来源 IP）的取法。
/// <para>
/// 重点是**受信任反向代理网段的兜底**：宿主网络形态（API 与宿主机共用网络命名空间）下，
/// 不能把考场局域网也算成受信任代理——否则局域网里伪造的 <c>X-Forwarded-For</c>
/// 就能改掉审计记的地址与限流的分桶键。
/// </para>
/// </summary>
public sealed class ClientAddressTests
{
    [Theory]
    [InlineData("docker0", true)]
    [InlineData("br-8bf3ee6415a0", true)]
    [InlineData("veth0e561d2", true)]
    [InlineData("ens192", false)]
    [InlineData("eth0", false)]
    [InlineData("lo", false)]
    public void 容器网桥接口名认得出(string name, bool expected)
    {
        ClientAddress.IsContainerBridgeInterface(name).ShouldBe(expected);
    }
}
