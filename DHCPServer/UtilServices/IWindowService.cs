namespace DHCPServer.UtilServices;

public interface IWindowService : IDisposable
{
    /// <summary>
    /// 트레이 아이콘과 창 제어 동작을 초기화합니다.
    /// </summary>
    void Initialize(Action restoreAction, Func<Task> exitAction);

    /// <summary>
    /// 주 창을 트레이로 숨깁니다.
    /// </summary>
    void HideToTray();

    /// <summary>
    /// 트레이에 숨겨진 주 창을 복원합니다.
    /// </summary>
    void RestoreFromTray();

    /// <summary>
    /// 주 창을 닫습니다.
    /// </summary>
    void Close();
}
