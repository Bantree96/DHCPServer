using CommunityToolkit.Mvvm.DependencyInjection;
using DHCPServer.Services;
using DHCPServer.UtilServices;
using DHCPServer.ViewModels;
using DHCPServer.Views;
using Microsoft.Extensions.DependencyInjection;
using System.Windows;

namespace DHCPServer;

public partial class App : System.Windows.Application
{
    private ServiceProvider? serviceProvider;

    /// <summary>
    /// 애플리케이션의 IoC 컨테이너를 구성하고 주 창을 표시합니다.
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var services = new ServiceCollection();
        services.AddSingleton<ActivityLogService>();
        services.AddSingleton<IDialogService, MessageBoxDialogService>();
        services.AddSingleton<IWindowService, WindowService>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();

        serviceProvider = services.BuildServiceProvider();
        Ioc.Default.ConfigureServices(serviceProvider);

        var mainWindow = Ioc.Default.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    /// <summary>
    /// 애플리케이션 종료 시 IoC 컨테이너의 리소스를 해제합니다.
    /// </summary>
    protected override void OnExit(ExitEventArgs e)
    {
        serviceProvider?.Dispose();
        base.OnExit(e);
    }
}
