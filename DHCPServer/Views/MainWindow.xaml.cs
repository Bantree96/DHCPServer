using DHCPServer.Services;
using DHCPServer.Services.Models;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace DHCPServer.Views;

public partial class MainWindow : Window
{
    private const string StartupRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "IndustrialCameraDhcpServer";
    private readonly ObservableCollection<string> logs = [];
    private readonly Dictionary<string, DhcpServerEngine> servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AdapterRunSelection> adapterSelections = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AdapterSettingsFile> adapterSettings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Forms.NotifyIcon trayIcon;
    private IReadOnlyList<AdapterOption> adapters = [];
    private string adapterListSignature = string.Empty;
    private bool shouldBeRunning;
    private bool isApplyingState;
    private bool suppressAdapterSelectionChanged;
    private bool networkChangeRefreshPending;
    private bool allowClose;
    private bool exitCleanupCompleted;

    public MainWindow()
    {
        InitializeComponent();
        LogListBox.ItemsSource = logs;
        NetworkChange.NetworkAddressChanged += OnNetworkConfigurationChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        trayIcon = CreateTrayIcon();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        PromptForStartupRegistrationIfNeeded();
        LoadAdapters(forceRefresh: true);
        TryLoadSettingsFromDisk();
        if (AdapterComboBox.SelectedItem is null && adapters.Count > 0)
        {
            AdapterComboBox.SelectedIndex = 0;
        }

        if (AdapterComboBox.SelectedItem is AdapterOption selectedAdapter)
        {
            RenderProfile(BuildProfileForAdapter(selectedAdapter));
            ApplyStoredSettingsToAdapter(selectedAdapter.AdapterName);
        }

        SetConfigurationEditable(true);
        UpdateStatusVisual();

        if (shouldBeRunning)
        {
            await ApplyDesiredServerStateAsync();
        }
    }

    private async void RunStopButton_Click(object sender, RoutedEventArgs e)
    {
        CaptureCurrentEditorSettings();

        if (shouldBeRunning)
        {
            shouldBeRunning = false;
            await StopAllServersAsync(true);
            return;
        }

        if (GetSelectedAdapterNames().Count == 0)
        {
            AddLog("실행할 어댑터를 하나 이상 선택해야 합니다.");
            return;
        }

        shouldBeRunning = true;
        await ApplyDesiredServerStateAsync();
    }

    private void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SaveCurrentSettings();
            AddLog($"설정을 저장했습니다: {SettingsStore.GetSettingsPath()}");
        }
        catch (Exception ex)
        {
            AddLog($"설정 저장 실패: {ex.Message}");
        }
    }

    private void LoadSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryLoadSettingsFromDisk())
            {
                AddLog("설정 파일을 찾을 수 없습니다.");
                return;
            }

            if (AdapterComboBox.SelectedItem is AdapterOption selectedAdapter)
            {
                RenderProfile(BuildProfileForAdapter(selectedAdapter));
                ApplyStoredSettingsToAdapter(selectedAdapter.AdapterName);
            }

            AddLog($"설정을 불러왔습니다: {SettingsStore.GetSettingsPath()}");
        }
        catch (Exception ex)
        {
            AddLog($"설정 불러오기 실패: {ex.Message}");
        }
    }

    private async void AdapterSelectionCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.CheckBox checkBox || checkBox.Tag is not string adapterName)
        {
            return;
        }

        if (adapterSelections.TryGetValue(adapterName, out var selection))
        {
            selection.IsSelected = checkBox.IsChecked == true;
        }

        if (adapterSettings.TryGetValue(adapterName, out var settings))
        {
            settings.AutoRun = checkBox.IsChecked == true;
        }
        else
        {
            adapterSettings[adapterName] = new AdapterSettingsFile
            {
                AdapterName = adapterName,
                AutoRun = checkBox.IsChecked == true
            };
        }

        if (shouldBeRunning && !isApplyingState)
        {
            await ApplyDesiredServerStateAsync();
        }

        UpdateStatusVisual();
    }

    private void AdapterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressAdapterSelectionChanged)
        {
            return;
        }

        CaptureCurrentEditorSettings();

        if (AdapterComboBox.SelectedItem is not AdapterOption adapter)
        {
            return;
        }

        RenderProfile(BuildProfileForAdapter(adapter));
        ApplyStoredSettingsToAdapter(adapter.AdapterName);
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!allowClose)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        NetworkChange.NetworkAddressChanged -= OnNetworkConfigurationChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        DisposeTrayIcon();

        if (!exitCleanupCompleted)
        {
            shouldBeRunning = false;
            await StopAllServersAsync(false);
            exitCleanupCompleted = true;
        }
    }

    private void OnNetworkConfigurationChanged(object? sender, EventArgs e)
    {
        _ = Dispatcher.InvokeAsync(RefreshStateFromNetworkEventAsync);
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        _ = Dispatcher.InvokeAsync(RefreshStateFromNetworkEventAsync);
    }

    private async Task RefreshStateFromNetworkEventAsync()
    {
        if (networkChangeRefreshPending)
        {
            return;
        }

        networkChangeRefreshPending = true;
        try
        {
            CaptureCurrentEditorSettings();
            LoadAdapters(preserveSelection: true);
            RefreshReadonlyAdapterFields();

            if (shouldBeRunning)
            {
                await ApplyDesiredServerStateAsync();
            }
            else
            {
                UpdateStatusVisual();
            }
        }
        finally
        {
            networkChangeRefreshPending = false;
        }
    }

    private async Task ApplyDesiredServerStateAsync()
    {
        if (isApplyingState)
        {
            return;
        }

        isApplyingState = true;
        try
        {
            RunStopButton.IsEnabled = false;

            if (!shouldBeRunning)
            {
                await StopAllServersAsync(true);
                return;
            }

            CaptureCurrentEditorSettings();
            var selectedNames = GetSelectedAdapterNames();
            if (selectedNames.Count == 0)
            {
                await StopAllServersAsync(false);
                StatusTextBlock.Text = "어댑터 선택 필요";
                StatusTextBlock.Foreground = System.Windows.Media.Brushes.OrangeRed;
                RunStopButton.Content = "DHCP 서버 실행";
                RunStopButton.Background = CreateGreenBrush();
                return;
            }

            RefreshReadonlyAdapterFields();

            var profilesToStart = new Dictionary<string, NetworkProfile>(StringComparer.OrdinalIgnoreCase);
            foreach (var adapterName in selectedNames)
            {
                var adapter = adapters.FirstOrDefault(x => string.Equals(x.AdapterName, adapterName, StringComparison.OrdinalIgnoreCase));
                if (adapter is null)
                {
                    continue;
                }

                var profile = BuildProfileForAdapter(adapter);
                ValidateProfile(profile);
                profilesToStart[adapterName] = profile;
            }

            foreach (var serverEntry in servers.ToArray())
            {
                if (!selectedNames.Contains(serverEntry.Key))
                {
                    await StopServerForAdapterAsync(serverEntry.Key);
                }
            }

            foreach (var adapterName in selectedNames)
            {
                var adapter = adapters.FirstOrDefault(x => string.Equals(x.AdapterName, adapterName, StringComparison.OrdinalIgnoreCase));
                if (adapter is null)
                {
                    await StopServerForAdapterAsync(adapterName);
                    continue;
                }

                if (!string.Equals(adapter.Status, "Up", StringComparison.OrdinalIgnoreCase))
                {
                    await StopServerForAdapterAsync(adapterName);
                    AddLog($"어댑터 연결이 끊어져 DHCP 서버를 시작하지 않았습니다: {adapter.AdapterName}");
                    continue;
                }

                if (!profilesToStart.TryGetValue(adapterName, out var targetProfile))
                {
                    continue;
                }

                var engine = GetOrCreateServer(adapterName);
                if (engine.IsRunning)
                {
                    continue;
                }

                await engine.StartAsync(new DhcpServerOptions
                {
                    AdapterName = targetProfile.AdapterName,
                    ServerAddress = targetProfile.Address,
                    SubnetMask = targetProfile.Mask,
                    PoolStart = targetProfile.PoolStart,
                    PoolEnd = targetProfile.PoolEnd,
                    Gateway = targetProfile.Address,
                    PreferredDns = targetProfile.Address,
                    LeaseDuration = TimeSpan.FromHours(12)
                });
            }

            UpdateStatusVisual();
        }
        catch (Exception ex)
        {
            shouldBeRunning = false;
            await StopAllServersAsync(false);
            System.Windows.MessageBox.Show(
                ex.Message,
                "DHCP 서버 실행 불가",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            UpdateStatusFailed(ex.Message);
        }
        finally
        {
            RunStopButton.IsEnabled = true;
            isApplyingState = false;
        }
    }

    private async Task StopAllServersAsync(bool stoppedByUser)
    {
        foreach (var adapterName in servers.Keys.ToArray())
        {
            await StopServerForAdapterAsync(adapterName);
        }

        UpdateStatusVisual();

        if (stoppedByUser)
        {
            AddLog("사용자가 DHCP 서버를 중지했습니다.");
        }
    }

    private async Task StopServerForAdapterAsync(string adapterName)
    {
        if (!servers.TryGetValue(adapterName, out var server))
        {
            return;
        }

        if (server.IsRunning)
        {
            await server.StopAsync();
        }
    }

    private DhcpServerEngine GetOrCreateServer(string adapterName)
    {
        if (servers.TryGetValue(adapterName, out var existing))
        {
            return existing;
        }

        var server = new DhcpServerEngine();
        server.LogReceived += OnLogReceived;
        server.ConnectionCompleted += OnConnectionCompleted;
        servers[adapterName] = server;
        return server;
    }

    private HashSet<string> GetSelectedAdapterNames()
    {
        return adapterSelections.Values
            .Where(static x => x.IsSelected)
            .Select(static x => x.AdapterName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private void CaptureCurrentEditorSettings()
    {
        if (AdapterComboBox.SelectedItem is not AdapterOption adapter)
        {
            return;
        }

        adapterSettings[adapter.AdapterName] = new AdapterSettingsFile
        {
            AdapterName = adapter.AdapterName,
            PoolStart = PoolStartTextBox.Text,
            PoolEnd = PoolEndTextBox.Text,
            AutoRun = adapterSelections.TryGetValue(adapter.AdapterName, out var selection) && selection.IsSelected
        };
    }

    private NetworkProfile BuildProfileForAdapter(AdapterOption adapter)
    {
        var defaultProfile = NetworkProfileDetector.CreateFromAdapter(adapter);
        var saved = adapterSettings.GetValueOrDefault(adapter.AdapterName);

        return new NetworkProfile
        {
            AdapterName = adapter.AdapterName,
            Address = defaultProfile.Address,
            Mask = defaultProfile.Mask,
            PoolStart = ParseIPv4(saved?.PoolStart ?? defaultProfile.PoolStart.ToString(), "할당 시작 IP"),
            PoolEnd = ParseIPv4(saved?.PoolEnd ?? defaultProfile.PoolEnd.ToString(), "할당 끝 IP"),
            Gateway = defaultProfile.Address
        };
    }

    private void RenderProfile(NetworkProfile networkProfile)
    {
        if (AdapterComboBox.SelectedItem is not AdapterOption selected ||
            !string.Equals(selected.AdapterName, networkProfile.AdapterName, StringComparison.OrdinalIgnoreCase))
        {
            var matching = adapters.FirstOrDefault(x =>
                string.Equals(x.AdapterName, networkProfile.AdapterName, StringComparison.OrdinalIgnoreCase));
            if (matching is not null)
            {
                AdapterComboBox.SelectedItem = matching;
            }
        }

        ServerIpTextBox.Text = networkProfile.Address.ToString();
        SubnetMaskTextBox.Text = networkProfile.Mask.ToString();
        PoolStartTextBox.Text = networkProfile.PoolStart.ToString();
        PoolEndTextBox.Text = networkProfile.PoolEnd.ToString();
    }

    private void ApplyStoredSettingsToAdapter(string adapterName)
    {
        if (!adapterSettings.TryGetValue(adapterName, out var settings))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(settings.PoolStart))
        {
            PoolStartTextBox.Text = settings.PoolStart;
        }

        if (!string.IsNullOrWhiteSpace(settings.PoolEnd))
        {
            PoolEndTextBox.Text = settings.PoolEnd;
        }
    }

    private void RefreshReadonlyAdapterFields()
    {
        if (AdapterComboBox.SelectedItem is not AdapterOption adapter)
        {
            ServerIpTextBox.Text = string.Empty;
            SubnetMaskTextBox.Text = string.Empty;
            return;
        }

        var currentProfile = NetworkProfileDetector.CreateFromAdapter(adapter);
        ServerIpTextBox.Text = currentProfile.Address.ToString();
        SubnetMaskTextBox.Text = currentProfile.Mask.ToString();
    }

    private void OnLogReceived(string message)
    {
        Dispatcher.Invoke(() => AddLog(message));
    }

    private void OnConnectionCompleted(string macAddress, IPAddress address)
    {
        _ = Dispatcher.InvokeAsync(UpdateStatusVisual);
    }

    private void AddLog(string message)
    {
        logs.Insert(0, message);
        while (logs.Count > 300)
        {
            logs.RemoveAt(logs.Count - 1);
        }
    }

    private void SetConfigurationEditable(bool editable)
    {
        AdapterComboBox.IsEnabled = true;
        ServerIpTextBox.IsReadOnly = true;
        SubnetMaskTextBox.IsReadOnly = true;
        PoolStartTextBox.IsReadOnly = !editable;
        PoolEndTextBox.IsReadOnly = !editable;
        SaveSettingsButton.IsEnabled = editable;
        LoadSettingsButton.IsEnabled = editable;
    }

    private void UpdateStatusVisual()
    {
        var runningCount = servers.Values.Count(static x => x.IsRunning);
        var selectedCount = GetSelectedAdapterNames().Count;
        AdapterSelectionPanel.IsEnabled = !shouldBeRunning;
        SetConfigurationEditable(!shouldBeRunning);

        if (runningCount > 0)
        {
            StatusTextBlock.Text = $"실행 중 ({runningCount})";
            StatusTextBlock.Foreground = System.Windows.Media.Brushes.LightGreen;
            RunStopButton.Content = "DHCP 서버 중지";
            RunStopButton.Background = System.Windows.Media.Brushes.IndianRed;
            return;
        }

        if (shouldBeRunning && selectedCount > 0)
        {
            StatusTextBlock.Text = "시작 대기";
            StatusTextBlock.Foreground = System.Windows.Media.Brushes.Goldenrod;
            RunStopButton.Content = "DHCP 서버 중지";
            RunStopButton.Background = System.Windows.Media.Brushes.IndianRed;
            return;
        }

        StatusTextBlock.Text = selectedCount == 0 ? "어댑터 선택 필요" : "준비됨";
        StatusTextBlock.Foreground = selectedCount == 0
            ? System.Windows.Media.Brushes.OrangeRed
            : System.Windows.Media.Brushes.SlateGray;
        RunStopButton.Content = "DHCP 서버 실행";
        RunStopButton.Background = CreateGreenBrush();
    }

    private void UpdateStatusFailed(string message)
    {
        SetConfigurationEditable(true);
        StatusTextBlock.Text = "실패";
        StatusTextBlock.Foreground = System.Windows.Media.Brushes.OrangeRed;
        RunStopButton.Content = "DHCP 서버 실행";
        RunStopButton.Background = CreateGreenBrush();
        AddLog($"서버 시작 실패: {message}");
    }

    private void LoadAdapters(bool preserveSelection = false, bool preferSavedSelections = false, bool forceRefresh = false)
    {
        var previousAdapterName = preserveSelection && AdapterComboBox.SelectedItem is AdapterOption previous
            ? previous.AdapterName
            : null;

        var latestAdapters = NetworkProfileDetector.GetAvailableAdapters();
        var latestSignature = BuildAdapterListSignature(latestAdapters);
        var adaptersChanged = forceRefresh || !string.Equals(adapterListSignature, latestSignature, StringComparison.Ordinal);

        adapters = latestAdapters;

        if (!adaptersChanged)
        {
            return;
        }

        adapterListSignature = latestSignature;
        suppressAdapterSelectionChanged = true;
        AdapterComboBox.ItemsSource = adapters;
        RefreshAdapterSelectionPanel(preferSavedSelections);

        if (adapters.Count == 0)
        {
            AdapterComboBox.SelectedItem = null;
            suppressAdapterSelectionChanged = false;
            return;
        }

        if (!string.IsNullOrWhiteSpace(previousAdapterName))
        {
            var selected = adapters.FirstOrDefault(x => string.Equals(x.AdapterName, previousAdapterName, StringComparison.OrdinalIgnoreCase));
            if (selected is not null)
            {
                AdapterComboBox.SelectedItem = selected;
                suppressAdapterSelectionChanged = false;
                return;
            }
        }

        AdapterComboBox.SelectedIndex = 0;
        suppressAdapterSelectionChanged = false;
    }

    private static string BuildAdapterListSignature(IReadOnlyList<AdapterOption> items)
    {
        return string.Join("||", items.Select(static x =>
            $"{x.AdapterName}|{x.DisplayName}|{x.Address}|{x.Mask}|{x.Status}|{x.MacAddress}"));
    }

    private void RefreshAdapterSelectionPanel(bool preferSavedSelections = false)
    {
        var previousSelections = adapterSelections.ToDictionary(static x => x.Key, static x => x.Value.IsSelected, StringComparer.OrdinalIgnoreCase);
        adapterSelections.Clear();
        AdapterSelectionPanel.Children.Clear();

        foreach (var adapter in adapters)
        {
            var autoRun = adapterSettings.TryGetValue(adapter.AdapterName, out var saved) && saved.AutoRun;
            var selection = new AdapterRunSelection
            {
                AdapterName = adapter.AdapterName,
                IsSelected = preferSavedSelections
                    ? autoRun
                    : previousSelections.TryGetValue(adapter.AdapterName, out var isSelected) ? isSelected : autoRun
            };
            adapterSelections[adapter.AdapterName] = selection;

            var checkBox = new System.Windows.Controls.CheckBox
            {
                Content = adapter.DisplayName,
                Tag = adapter.AdapterName,
                IsChecked = selection.IsSelected,
                Margin = new Thickness(0, 0, 0, 8)
            };
            checkBox.Checked += AdapterSelectionCheckBox_Changed;
            checkBox.Unchecked += AdapterSelectionCheckBox_Changed;
            AdapterSelectionPanel.Children.Add(checkBox);
        }
    }

    private NetworkProfile BuildProfileFromSelectedAdapter()
    {
        if (AdapterComboBox.SelectedItem is AdapterOption adapter)
        {
            return BuildProfileForAdapter(adapter);
        }

        return NetworkProfileDetector.Detect();
    }

    private void SaveCurrentSettings()
    {
        CaptureCurrentEditorSettings();

        var settingsFile = new ServerSettingsFile
        {
            Adapters = adapters.Select(adapter =>
            {
                var saved = adapterSettings.GetValueOrDefault(adapter.AdapterName);
                var defaultProfile = NetworkProfileDetector.CreateFromAdapter(adapter);
                var isSelected = adapterSelections.TryGetValue(adapter.AdapterName, out var selection) && selection.IsSelected;

                return new AdapterSettingsFile
                {
                    AdapterName = adapter.AdapterName,
                    PoolStart = saved?.PoolStart ?? defaultProfile.PoolStart.ToString(),
                    PoolEnd = saved?.PoolEnd ?? defaultProfile.PoolEnd.ToString(),
                    AutoRun = isSelected
                };
            }).ToList()
        };

        SettingsStore.Save(settingsFile);
    }

    private bool TryLoadSettingsFromDisk()
    {
        var settings = SettingsStore.Load();
        if (settings is null)
        {
            return false;
        }

        adapterSettings.Clear();
        foreach (var adapter in settings.Adapters)
        {
            if (string.IsNullOrWhiteSpace(adapter.AdapterName))
            {
                continue;
            }

            adapterSettings[adapter.AdapterName] = adapter;
        }

        shouldBeRunning = settings.Adapters.Any(static x => x.AutoRun);
        RefreshAdapterSelectionPanel(preferSavedSelections: true);

        var firstAutoRun = settings.Adapters.FirstOrDefault(static x => x.AutoRun)?.AdapterName;
        var targetAdapter = firstAutoRun ?? settings.Adapters.FirstOrDefault()?.AdapterName;
        if (!string.IsNullOrWhiteSpace(targetAdapter))
        {
            suppressAdapterSelectionChanged = true;
            AdapterComboBox.SelectedItem = adapters.FirstOrDefault(x =>
                string.Equals(x.AdapterName, targetAdapter, StringComparison.OrdinalIgnoreCase));
            suppressAdapterSelectionChanged = false;
        }

        return true;
    }

    private static IPAddress ParseIPv4(string? value, string fieldName)
    {
        if (!IPAddress.TryParse(value, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new InvalidOperationException($"{fieldName} 항목에는 올바른 IPv4 주소를 입력해야 합니다.");
        }

        return address;
    }

    private static void ValidateProfile(NetworkProfile networkProfile)
    {
        if (NetworkProfileDetector.Compare(networkProfile.PoolStart, networkProfile.PoolEnd) > 0)
        {
            throw new InvalidOperationException("할당 시작 IP는 할당 끝 IP보다 작거나 같아야 합니다.");
        }

        if (networkProfile.Address.Equals(networkProfile.PoolStart) || networkProfile.Address.Equals(networkProfile.PoolEnd))
        {
            throw new InvalidOperationException("서버 IP는 DHCP 할당 범위에 포함되면 안 됩니다.");
        }

        if (NetworkProfileDetector.Compare(networkProfile.Address, networkProfile.PoolStart) >= 0 &&
            NetworkProfileDetector.Compare(networkProfile.Address, networkProfile.PoolEnd) <= 0)
        {
            throw new InvalidOperationException("서버 IP는 DHCP 할당 범위 밖에 있어야 합니다.");
        }
        if (!IsInSameSubnet(networkProfile.Address, networkProfile.PoolStart, networkProfile.Mask) ||
            !IsInSameSubnet(networkProfile.Address, networkProfile.PoolEnd, networkProfile.Mask))
        {
            throw new InvalidOperationException("할당 시작 IP와 할당 끝 IP는 설정 대상 어댑터와 같은 IP 대역이어야 합니다.");
        }
    }

    private static bool IsInSameSubnet(IPAddress adapterAddress, IPAddress targetAddress, IPAddress mask)
    {
        var adapterBytes = adapterAddress.GetAddressBytes();
        var targetBytes = targetAddress.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();

        for (var index = 0; index < adapterBytes.Length; index++)
        {
            if ((adapterBytes[index] & maskBytes[index]) != (targetBytes[index] & maskBytes[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static System.Windows.Media.SolidColorBrush CreateGreenBrush()
    {
        return new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FF1B7F5A"));
    }

    private Forms.NotifyIcon CreateTrayIcon()
    {
        var contextMenu = new Forms.ContextMenuStrip();
        contextMenu.Items.Add("열기", null, (_, _) => RestoreFromTray());
        contextMenu.Items.Add("종료", null, async (_, _) => await ExitFromTrayAsync());

        var iconPath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
        var icon = !string.IsNullOrWhiteSpace(iconPath)
            ? System.Drawing.Icon.ExtractAssociatedIcon(iconPath) ?? System.Drawing.SystemIcons.Application
            : System.Drawing.SystemIcons.Application;

        var notifyIcon = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = "산업용 카메라 DHCP 서버",
            Visible = true,
            ContextMenuStrip = contextMenu
        };

        notifyIcon.DoubleClick += (_, _) => RestoreFromTray();
        return notifyIcon;
    }

    private void HideToTray()
    {
        Hide();
        ShowInTaskbar = false;
        trayIcon.BalloonTipTitle = "산업용 카메라 DHCP 서버";
        trayIcon.BalloonTipText = "프로그램을 종료하지 않고 트레이로 최소화했습니다.";
        trayIcon.ShowBalloonTip(2000);
    }

    private void RestoreFromTray()
    {
        Show();
        ShowInTaskbar = true;
        WindowState = WindowState.Normal;
        Activate();
    }

    private async Task ExitFromTrayAsync()
    {
        allowClose = true;
        shouldBeRunning = false;

        if (!exitCleanupCompleted)
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkConfigurationChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            await StopAllServersAsync(false);
            exitCleanupCompleted = true;
        }

        Close();
    }

    private void DisposeTrayIcon()
    {
        trayIcon.Visible = false;
        trayIcon.Dispose();
    }

    private void PromptForStartupRegistrationIfNeeded()
    {
        if (IsRegisteredForStartup())
        {
            return;
        }

        var result = System.Windows.MessageBox.Show(
            "이 프로그램이 시작 프로그램에 등록되어 있지 않습니다.\nWindows 시작 시 자동으로 실행되도록 등록하시겠습니까?",
            "시작 프로그램 등록",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        RegisterForStartup();
        AddLog("현재 사용자에 대해 시작 프로그램 등록을 완료했습니다.");
    }

    private static bool IsRegisteredForStartup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupRunKeyPath, writable: false);
        var value = key?.GetValue(StartupValueName) as string;
        return string.Equals(value, BuildStartupCommand(), StringComparison.Ordinal);
    }

    private static void RegisterForStartup()
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartupRunKeyPath);
        key.SetValue(StartupValueName, BuildStartupCommand());
    }

    private static string BuildStartupCommand()
    {
        var executablePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new InvalidOperationException("애플리케이션 실행 파일 경로를 확인할 수 없습니다.");
        }

        return $"\"{executablePath}\"";
    }
}
