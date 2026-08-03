using System.Diagnostics;
using System.Windows;
using Forms = System.Windows.Forms;

namespace DHCPServer.UtilServices;

public sealed class WindowService : IWindowService
{
    private Forms.NotifyIcon? trayIcon;
    private Action? restoreAction;
    private Func<Task>? exitAction;

    /// <summary>
    /// 트레이 아이콘과 창 제어 동작을 초기화합니다.
    /// </summary>
    public void Initialize(Action restoreAction, Func<Task> exitAction)
    {
        this.restoreAction = restoreAction;
        this.exitAction = exitAction;
        trayIcon ??= CreateTrayIcon();
    }

    /// <summary>
    /// 주 창을 트레이로 숨깁니다.
    /// </summary>
    public void HideToTray()
    {
        var window = System.Windows.Application.Current.MainWindow;
        if (window is null || trayIcon is null)
        {
            return;
        }

        window.Hide();
        window.ShowInTaskbar = false;
        trayIcon.BalloonTipTitle = $"산업용 카메라 DHCP 서버";
        trayIcon.BalloonTipText = $"프로그램을 종료하지 않고 트레이로 최소화했습니다.";
        trayIcon.ShowBalloonTip(2000);
    }

    /// <summary>
    /// 트레이에 숨겨진 주 창을 복원합니다.
    /// </summary>
    public void RestoreFromTray()
    {
        var window = System.Windows.Application.Current.MainWindow;
        if (window is null)
        {
            return;
        }

        window.Show();
        window.ShowInTaskbar = true;
        window.WindowState = WindowState.Normal;
        window.Activate();
    }

    /// <summary>
    /// 주 창을 닫습니다.
    /// </summary>
    public void Close()
    {
        System.Windows.Application.Current.MainWindow?.Close();
    }

    /// <summary>
    /// 트레이 아이콘에서 사용하는 리소스를 해제합니다.
    /// </summary>
    public void Dispose()
    {
        if (trayIcon is null)
        {
            return;
        }

        trayIcon.Visible = false;
        trayIcon.Dispose();
        trayIcon = null;
    }

    /// <summary>
    /// 트레이 아이콘을 생성합니다.
    /// </summary>
    private Forms.NotifyIcon CreateTrayIcon()
    {
        var contextMenu = new Forms.ContextMenuStrip();
        contextMenu.Items.Add($"열기", null, OnOpenMenuItemClick);
        contextMenu.Items.Add($"종료", null, OnExitMenuItemClick);

        var iconPath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
        var icon = !string.IsNullOrWhiteSpace(iconPath)
            ? System.Drawing.Icon.ExtractAssociatedIcon(iconPath) ?? System.Drawing.SystemIcons.Application
            : System.Drawing.SystemIcons.Application;

        var notifyIcon = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = $"산업용 카메라 DHCP 서버",
            Visible = true,
            ContextMenuStrip = contextMenu
        };
        notifyIcon.DoubleClick += OnTrayIconDoubleClick;
        return notifyIcon;
    }

    /// <summary>
    /// 트레이 메뉴에서 창을 복원합니다.
    /// </summary>
    private void OnOpenMenuItemClick(object? sender, EventArgs e)
    {
        restoreAction?.Invoke();
    }

    /// <summary>
    /// 트레이 메뉴에서 애플리케이션 종료를 요청합니다.
    /// </summary>
    private async void OnExitMenuItemClick(object? sender, EventArgs e)
    {
        if (exitAction is not null)
        {
            await exitAction();
        }
    }

    /// <summary>
    /// 트레이 아이콘을 두 번 클릭하면 창을 복원합니다.
    /// </summary>
    private void OnTrayIconDoubleClick(object? sender, EventArgs e)
    {
        restoreAction?.Invoke();
    }
}
