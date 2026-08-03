using System.Windows;

namespace DHCPServer.UtilServices;

public sealed class MessageBoxDialogService : IDialogService
{
    /// <summary>
    /// 경고 메시지를 표시합니다.
    /// </summary>
    public void ShowWarning(string message, string title)
    {
        System.Windows.MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>
    /// 예 또는 아니요로 응답하는 확인 메시지를 표시합니다.
    /// </summary>
    public bool ShowConfirmation(string message, string title)
    {
        return System.Windows.MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    }
}
