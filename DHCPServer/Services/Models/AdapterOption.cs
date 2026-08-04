using System.Net;

namespace DHCPServer.Services.Models;

public sealed class AdapterOption
{
    /// <summary>
    /// Windows에 등록된 네트워크 어댑터 이름입니다.
    /// </summary>
    public required string AdapterName { get; init; }

    /// <summary>
    /// 화면에 표시할 네트워크 어댑터 정보입니다.
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>
    /// 어댑터에 설정된 현재 IPv4 주소입니다.
    /// </summary>
    public IPAddress? Address { get; init; }

    /// <summary>
    /// 어댑터에 설정된 현재 IPv4 서브넷 마스크입니다.
    /// </summary>
    public IPAddress? Mask { get; init; }

    /// <summary>
    /// 어댑터에 설정된 현재 IPv4 기본 게이트웨이입니다.
    /// </summary>
    public IPAddress? Gateway { get; init; }

    /// <summary>
    /// 네트워크 어댑터의 IPv4 주소가 고정 IP로 설정되어 있는지 여부입니다.
    /// </summary>
    public bool IsStaticIp { get; init; }

    /// <summary>
    /// Windows가 네트워크 어댑터에 할당한 IPv4 인터페이스 번호입니다.
    /// </summary>
    public int InterfaceIndex { get; init; }

    /// <summary>
    /// 네트워크 어댑터의 연결 상태입니다.
    /// </summary>
    public required string Status { get; init; }

    /// <summary>
    /// 네트워크 어댑터의 MAC 주소입니다.
    /// </summary>
    public string? MacAddress { get; init; }
}
