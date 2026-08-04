using DHCPServer.ViewModels;
using System.Windows;

namespace DHCPServer.Views;

public partial class MainWindow : Window
{
    /// <summary>
    /// 주 창을 초기화하고 주입된 ViewModel을 데이터 컨텍스트로 설정합니다.
    /// </summary>
    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
