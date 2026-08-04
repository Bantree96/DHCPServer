using System.Net;

namespace DHCPServer.Services.Models;

public sealed class NetworkProfile
{
    /// <summary>
    /// DHCP 서버를 실행할 네트워크 어댑터 이름입니다.
    /// </summary>
    public required string AdapterName { get; init; }

    /// <summary>
    /// DHCP 요청을 구분할 Windows IPv4 인터페이스 번호입니다.
    /// </summary>
    public int InterfaceIndex { get; init; }

    /// <summary>
    /// DHCP 서버가 사용할 IPv4 주소입니다.
    /// </summary>
    public required IPAddress Address { get; init; }

    /// <summary>
    /// DHCP 서버가 사용할 IPv4 서브넷 마스크입니다.
    /// </summary>
    public required IPAddress Mask { get; init; }

    /// <summary>
    /// DHCP 할당 시작 IPv4 주소입니다.
    /// </summary>
    public required IPAddress PoolStart { get; init; }

    /// <summary>
    /// DHCP 할당 끝 IPv4 주소입니다.
    /// </summary>
    public required IPAddress PoolEnd { get; init; }

    /// <summary>
    /// DHCP 클라이언트에 전달할 IPv4 기본 게이트웨이입니다.
    /// </summary>
    public IPAddress? Gateway { get; init; }
}
