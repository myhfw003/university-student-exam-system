using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Exam.Web.Security;

/// <summary>
/// 客户端地址（来源 IP）的取法。
/// <para>
/// 限流的分区键与审计记的 IP 都取自这里，两处必须一致：
/// 同一台机器经代理与直连两条路进来时，如果一个记成 <c>a.b.c.d</c>、另一个记成
/// <c>::ffff:a.b.c.d</c>，它就落进两个不同的限流桶，额度凭空翻倍，审计里也是两条记录。
/// </para>
/// </summary>
public static class ClientAddress
{
    /// <summary>
    /// 把地址归一成字符串：IPv4 映射的 IPv6（<c>::ffff:a.b.c.d</c>）取回 <c>a.b.c.d</c>。
    /// <para>
    /// 直连进来的对端地址在 .NET 里是 IPv4 映射的 IPv6，经反向代理转发头处理过的
    /// 是干净的 IPv4。归一之后两条路给出同一个键。
    /// </para>
    /// </summary>
    public static string? Normalize(IPAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return address.ToString();
    }

    /// <summary>当前进程是否跑在容器里。</summary>
    public static bool IsContainer()
    {
        if (File.Exists("/.dockerenv"))
        {
            return true;
        }

        try
        {
            var cgroup = File.ReadAllText("/proc/1/cgroup");
            return cgroup.Contains("docker", StringComparison.Ordinal)
                || cgroup.Contains("containerd", StringComparison.Ordinal)
                || cgroup.Contains("kubepods", StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// 本机自身的 IPv4 网段。
    /// <para>
    /// 跑在容器里时，这就是 compose 的网桥段——反向代理（nginx）与 API 之间那段。
    /// 它是**容器网络**，不是考场局域网：局域网里的机器地址不在这里，
    /// 所以它们的 <c>X-Forwarded-For</c> 不会被采信。
    /// </para>
    /// </summary>
    public static IReadOnlyList<IPNetwork> LocalNetworks()
        => NetworksOf(NetworkInterface.GetAllNetworkInterfaces());

    /// <summary>
    /// 容器网桥相关接口的名头前缀。
    /// <para>
    /// Docker 的网桥叫 <c>docker0</c>（默认网桥）与 <c>br-&lt;hash&gt;</c>（compose 自建网桥），
    /// 容器与网桥之间是 <c>veth*</c>。
    /// </para>
    /// </summary>
    private static readonly string[] ContainerBridgeInterfacePrefixes = ["docker", "br-", "veth"];

    /// <summary>接口名是不是容器网桥/虚拟网卡。</summary>
    public static bool IsContainerBridgeInterface(string name)
        => ContainerBridgeInterfacePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>
    /// 进程是否与宿主机共用网络（宿主网络形态的容器，或直接在宿主机上跑）。
    /// <para>
    /// 判据是**能不能看到容器的网桥接口**：普通网桥形态的容器只看得到自己的 eth0 与 lo，
    /// 宿主网络形态的容器与宿主机共用网络命名空间，能看到 docker0 / br-*。
    /// </para>
    /// </summary>
    public static bool SharesHostNetwork()
        => NetworkInterface.GetAllNetworkInterfaces().Any(nic => IsContainerBridgeInterface(nic.Name));

    /// <summary>
    /// 宿主机上的容器网桥网段（docker0 / br-* / veth* 所在的网段）。
    /// <para>
    /// 宿主网络形态下用它当「受信任反向代理网段」的兜底：反向代理在 compose 网桥上，
    /// 而**考场局域网不在网桥网段里**，所以局域网里伪造的 <c>X-Forwarded-For</c> 不会被采信
    /// （否则就能改掉审计记的地址与限流的分桶键）。
    /// </para>
    /// </summary>
    public static IReadOnlyList<IPNetwork> ContainerBridgeNetworks()
        => NetworksOf(
            NetworkInterface.GetAllNetworkInterfaces().Where(nic => IsContainerBridgeInterface(nic.Name)));

    /// <summary>取这些接口上的 IPv4 网段（去重）。</summary>
    private static IReadOnlyList<IPNetwork> NetworksOf(IEnumerable<NetworkInterface> interfaces)
    {
        var networks = new List<IPNetwork>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var nic in interfaces)
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }

                var mask = unicast.IPv4Mask;
                if (mask is null)
                {
                    continue;
                }

                var prefix = PrefixLength(mask);
                if (prefix is < 0 or > 32)
                {
                    continue;
                }

                // 取网络地址（不是接口地址）：日志里看到 172.21.0.0/16 比 172.21.0.5/16 清楚。
                var network = new IPNetwork(MaskAddress(unicast.Address, mask), prefix);
                if (seen.Add($"{network}/{prefix}"))
                {
                    networks.Add(network);
                }
            }
        }

        return networks;
    }

    /// <summary>按掩码取网络地址（172.21.0.5/16 → 172.21.0.0）。</summary>
    private static IPAddress MaskAddress(IPAddress address, IPAddress mask)
    {
        var addressBytes = address.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();
        var result = new byte[addressBytes.Length];

        for (var i = 0; i < addressBytes.Length; i++)
        {
            result[i] = (byte)(addressBytes[i] & maskBytes[i]);
        }

        return new IPAddress(result);
    }

    /// <summary>掩码的前缀长度（255.255.255.0 → 24）。</summary>
    private static int PrefixLength(IPAddress mask)
    {
        var length = 0;

        foreach (var b in mask.GetAddressBytes())
        {
            for (var bit = 7; bit >= 0; bit--)
            {
                if ((b & (1 << bit)) == 0)
                {
                    return length;
                }

                length++;
            }
        }

        return length;
    }
}
