namespace DHCPServer.Services.Models;

public sealed class ServerSettingsFile
{
    /// <summary>
    /// 프로그램 시작 시 DHCP 서버를 자동으로 실행할지 여부입니다.
    /// </summary>
    public bool AutoRun { get; set; }

    /// <summary>
    /// 어댑터별 DHCP 서버 설정 목록입니다.
    /// </summary>
    public List<AdapterSettingsFile> Adapters { get; set; } = [];
}
