namespace DHCPServer.Services.Models;

public sealed class AdapterRunSelection
{
    /// <summary>
    /// 네트워크 어댑터의 내부 이름입니다.
    /// </summary>
    public required string AdapterName { get; init; }

    /// <summary>
    /// 화면에 표시할 네트워크 어댑터 이름입니다.
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>
    /// DHCP 서버 실행 대상 선택 여부입니다.
    /// </summary>
    public bool IsSelected { get; set; }
}
