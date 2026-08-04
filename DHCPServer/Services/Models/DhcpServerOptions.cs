using System.Net;

namespace DHCPServer.Services.Models;

public sealed class DhcpServerOptions
{
    public required string AdapterName { get; init; }

    /// <summary>
    /// DHCP 요청을 수신할 Windows IPv4 인터페이스 번호입니다.
    /// </summary>
    public int InterfaceIndex { get; init; }

    public required IPAddress ServerAddress { get; init; }

    public required IPAddress SubnetMask { get; init; }

    public required IPAddress PoolStart { get; init; }

    public required IPAddress PoolEnd { get; init; }

    public IPAddress? Gateway { get; init; }

    public IPAddress? PreferredDns { get; init; }

    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromHours(12);
}
