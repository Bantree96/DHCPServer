namespace DHCPServer.UtilServices;

public interface IDialogService
{
    /// <summary>
    /// 경고 메시지를 표시합니다.
    /// </summary>
    void ShowWarning(string message, string title);

    /// <summary>
    /// 예 또는 아니요로 응답하는 확인 메시지를 표시합니다.
    /// </summary>
    bool ShowConfirmation(string message, string title);
}
