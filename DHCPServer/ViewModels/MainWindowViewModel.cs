using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DHCPServer.Services;
using DHCPServer.Services.Models;
using DHCPServer.UtilServices;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;
using MediaSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace DHCPServer.ViewModels;

public sealed class MainWindowViewModel : ObservableObject
{
    private const string StartupRunKeyPath = $@"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = $"IndustrialCameraDhcpServer";
    private readonly IDialogService dialogService;
    private readonly IWindowService windowService;
    private readonly ActivityLogService activityLogService;
    private readonly Dictionary<string, DhcpServerEngine> servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AdapterRunSelection> adapterSelectionMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AdapterSettingsFile> adapterSettings = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<AdapterOption> adapters = [];
    private AdapterOption? selectedAdapter;
    private string serverIp = string.Empty;
    private string subnetMask = string.Empty;
    private string gateway = string.Empty;
    private string poolStart = string.Empty;
    private string poolEnd = string.Empty;
    private string statusText = $"준비됨";
    private MediaBrush statusForeground = MediaBrushes.SlateGray;
    private string runStopContent = $"DHCP 서버 실행";
    private MediaBrush runStopBackground = CreateGreenBrush();
    private bool isRunStopEnabled = true;
    private bool isAdapterSelectionEnabled = true;
    private bool isConfigurationReadOnly;
    private bool isSettingsEnabled = true;
    private bool isAutoRunEnabled;
    private string adapterListSignature = string.Empty;
    private bool shouldBeRunning;
    private bool isApplyingState;
    private bool suppressAdapterSelectionChanged;
    private bool networkChangeRefreshPending;
    private string? pendingNetworkChangeAdapterName;
    private IPAddress? pendingNetworkChangeAddress;
    private IPAddress? pendingNetworkChangeMask;
    private IPAddress? pendingNetworkChangeGateway;
    private int networkChangeMonitorVersion;
    private bool allowClose;
    private bool exitCleanupCompleted;

    /// <summary>
    /// MainWindow에서 사용하는 상태와 명령을 초기화합니다.
    /// </summary>
    public MainWindowViewModel(
        IDialogService dialogService,
        IWindowService windowService,
        ActivityLogService activityLogService)
    {
        this.dialogService = dialogService;
        this.windowService = windowService;
        this.activityLogService = activityLogService;
        LoadedCommand = new AsyncRelayCommand(LoadAsync);
        ClosingCommand = new RelayCommand<CancelEventArgs>(OnWindowClosing);
        RunStopCommand = new AsyncRelayCommand(RunStopAsync);
        OpenAdapterPropertiesCommand = new RelayCommand(OpenAdapterProperties);
        AutoConfigurePoolCommand = new RelayCommand(AutoConfigurePool);
        SaveSettingsCommand = new RelayCommand(SaveSettings);
        LoadSettingsCommand = new RelayCommand(LoadSettings);
        OpenSettingsPathCommand = new RelayCommand(OpenSettingsPath);
        OpenActivityLogPathCommand = new RelayCommand(OpenActivityLogPath);
        AdapterSelectionChangedCommand = new AsyncRelayCommand<AdapterRunSelection>(AdapterSelectionChangedAsync);
        NetworkChange.NetworkAddressChanged += OnNetworkConfigurationChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
    }

    /// <summary>
    /// 화면에 표시할 네트워크 어댑터 목록입니다.
    /// </summary>
    public IReadOnlyList<AdapterOption> Adapters
    {
        get => adapters;
        private set => SetProperty(ref adapters, value);
    }

    /// <summary>
    /// DHCP 서버를 실행할 어댑터 선택 목록입니다.
    /// </summary>
    public ObservableCollection<AdapterRunSelection> AdapterSelections { get; } = [];

    /// <summary>
    /// 화면에 표시할 자동 로그 목록입니다.
    /// </summary>
    public ObservableCollection<string> Logs { get; } = [];

    /// <summary>
    /// 서버 설정을 편집할 현재 어댑터입니다.
    /// </summary>
    public AdapterOption? SelectedAdapter
    {
        get => selectedAdapter;
        set
        {
            if (ReferenceEquals(selectedAdapter, value))
            {
                return;
            }

            if (!suppressAdapterSelectionChanged)
            {
                CaptureCurrentEditorSettings();
            }

            if (!SetProperty(ref selectedAdapter, value) || suppressAdapterSelectionChanged || value is null)
            {
                return;
            }

            RenderAdapterNetworkInfo(value);
            ApplyDefaultPoolToAdapter(value);
            ApplyStoredSettingsToAdapter(value.AdapterName);
        }
    }

    /// <summary>
    /// 선택한 어댑터의 현재 IPv4 주소입니다.
    /// </summary>
    public string ServerIp
    {
        get => serverIp;
        private set => SetProperty(ref serverIp, value);
    }

    /// <summary>
    /// 선택한 어댑터의 서브넷 마스크입니다.
    /// </summary>
    public string SubnetMask
    {
        get => subnetMask;
        private set => SetProperty(ref subnetMask, value);
    }

    /// <summary>
    /// 선택한 어댑터의 현재 IPv4 기본 게이트웨이입니다.
    /// </summary>
    public string Gateway
    {
        get => gateway;
        private set => SetProperty(ref gateway, value);
    }

    /// <summary>
    /// DHCP 할당 시작 IPv4 주소입니다.
    /// </summary>
    public string PoolStart
    {
        get => poolStart;
        set => SetProperty(ref poolStart, value);
    }

    /// <summary>
    /// DHCP 할당 끝 IPv4 주소입니다.
    /// </summary>
    public string PoolEnd
    {
        get => poolEnd;
        set => SetProperty(ref poolEnd, value);
    }

    /// <summary>
    /// 현재 DHCP 서버 상태 문구입니다.
    /// </summary>
    public string StatusText
    {
        get => statusText;
        private set => SetProperty(ref statusText, value);
    }

    /// <summary>
    /// 현재 DHCP 서버 상태 문구의 색상입니다.
    /// </summary>
    public MediaBrush StatusForeground
    {
        get => statusForeground;
        private set => SetProperty(ref statusForeground, value);
    }

    /// <summary>
    /// 실행 또는 중지 버튼에 표시할 문구입니다.
    /// </summary>
    public string RunStopContent
    {
        get => runStopContent;
        private set => SetProperty(ref runStopContent, value);
    }

    /// <summary>
    /// 실행 또는 중지 버튼의 배경색입니다.
    /// </summary>
    public MediaBrush RunStopBackground
    {
        get => runStopBackground;
        private set => SetProperty(ref runStopBackground, value);
    }

    /// <summary>
    /// 실행 또는 중지 버튼의 활성화 상태입니다.
    /// </summary>
    public bool IsRunStopEnabled
    {
        get => isRunStopEnabled;
        private set => SetProperty(ref isRunStopEnabled, value);
    }

    /// <summary>
    /// 실행 어댑터 선택 영역의 활성화 상태입니다.
    /// </summary>
    public bool IsAdapterSelectionEnabled
    {
        get => isAdapterSelectionEnabled;
        private set => SetProperty(ref isAdapterSelectionEnabled, value);
    }

    /// <summary>
    /// DHCP 할당 범위 입력란의 읽기 전용 상태입니다.
    /// </summary>
    public bool IsConfigurationReadOnly
    {
        get => isConfigurationReadOnly;
        private set => SetProperty(ref isConfigurationReadOnly, value);
    }

    /// <summary>
    /// 설정 저장 및 불러오기 버튼의 활성화 상태입니다.
    /// </summary>
    public bool IsSettingsEnabled
    {
        get => isSettingsEnabled;
        private set => SetProperty(ref isSettingsEnabled, value);
    }

    /// <summary>
    /// 프로그램 시작 시 DHCP 서버를 자동으로 실행할지 여부입니다.
    /// </summary>
    public bool IsAutoRunEnabled
    {
        get => isAutoRunEnabled;
        set => SetProperty(ref isAutoRunEnabled, value);
    }

    /// <summary>
    /// 창이 로드될 때 초기화 작업을 실행하는 명령입니다.
    /// </summary>
    public IAsyncRelayCommand LoadedCommand { get; }

    /// <summary>
    /// 창이 닫힐 때 트레이 최소화 또는 종료 작업을 실행하는 명령입니다.
    /// </summary>
    public IRelayCommand<CancelEventArgs> ClosingCommand { get; }

    /// <summary>
    /// DHCP 서버를 실행하거나 중지하는 명령입니다.
    /// </summary>
    public IAsyncRelayCommand RunStopCommand { get; }

    /// <summary>
    /// 선택한 어댑터의 Windows 속성 창을 여는 명령입니다.
    /// </summary>
    public IRelayCommand OpenAdapterPropertiesCommand { get; }

    /// <summary>
    /// 현재 IP와 서브넷 마스크로 DHCP 할당 범위를 자동 계산하는 명령입니다.
    /// </summary>
    public IRelayCommand AutoConfigurePoolCommand { get; }

    /// <summary>
    /// 현재 설정을 파일에 저장하는 명령입니다.
    /// </summary>
    public IRelayCommand SaveSettingsCommand { get; }

    /// <summary>
    /// 저장된 설정을 파일에서 불러오는 명령입니다.
    /// </summary>
    public IRelayCommand LoadSettingsCommand { get; }

    /// <summary>
    /// 설정 파일 경로를 Windows 탐색기로 여는 명령입니다.
    /// </summary>
    public IRelayCommand OpenSettingsPathCommand { get; }

    /// <summary>
    /// 활동 로그 경로를 Windows 탐색기로 여는 명령입니다.
    /// </summary>
    public IRelayCommand OpenActivityLogPathCommand { get; }

    /// <summary>
    /// DHCP 서버 실행 대상 어댑터 선택 변경을 처리하는 명령입니다.
    /// </summary>
    public IAsyncRelayCommand<AdapterRunSelection> AdapterSelectionChangedCommand { get; }

    /// <summary>
    /// 창과 저장 설정을 초기화하고 자동 실행 상태를 반영합니다.
    /// </summary>
    private async Task LoadAsync()
    {
        windowService.Initialize(windowService.RestoreFromTray, ExitFromTrayAsync);
        PromptForStartupRegistrationIfNeeded();
        LoadAdapters(forceRefresh: true);
        TryLoadSettingsFromDisk();

        if (SelectedAdapter is null && Adapters.Count > 0)
        {
            SelectedAdapter = Adapters[0];
        }

        if (SelectedAdapter is not null)
        {
            RenderAdapterNetworkInfo(SelectedAdapter);
            ApplyDefaultPoolToAdapter(SelectedAdapter);
            ApplyStoredSettingsToAdapter(SelectedAdapter.AdapterName);
        }

        SetConfigurationEditable(true);
        UpdateStatusVisual();

        if (IsAutoRunEnabled)
        {
            shouldBeRunning = true;
            await ApplyDesiredServerStateAsync();
        }
    }

    /// <summary>
    /// 실행 상태에 따라 DHCP 서버를 실행하거나 중지합니다.
    /// </summary>
    private async Task RunStopAsync()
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
            AddLog($"실행할 어댑터를 하나 이상 선택해야 합니다.");
            return;
        }

        shouldBeRunning = true;
        await ApplyDesiredServerStateAsync();
    }

    /// <summary>
    /// 선택한 어댑터의 Windows 네트워크 속성 창을 엽니다.
    /// </summary>
    private void OpenAdapterProperties()
    {
        if (SelectedAdapter is null)
        {
            dialogService.ShowWarning($"IP를 변경할 어댑터를 선택해야 합니다.", $"어댑터 선택 필요");
            return;
        }

        try
        {
            CapturePendingNetworkChange(SelectedAdapter);
            var monitorVersion = ++networkChangeMonitorVersion;
            NetworkAdapterPropertiesLauncher.Open(SelectedAdapter.AdapterName);
            AddLog($"Windows 네트워크 속성을 열었습니다: {SelectedAdapter.AdapterName}");
            _ = MonitorPendingNetworkChangeAsync(monitorVersion);
        }
        catch (Exception ex)
        {
            ClearPendingNetworkChange();
            dialogService.ShowWarning(ex.Message, $"네트워크 속성 열기 실패");
            AddLog($"Windows 네트워크 속성을 열지 못했습니다: {ex.Message}");
        }
    }

    /// <summary>
    /// 실행 폴더 아래의 활동 로그 경로를 생성하고 Windows 탐색기로 엽니다.
    /// </summary>
    private void OpenActivityLogPath()
    {
        var activityLogPath = activityLogService.LogDirectoryPath;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = activityLogPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            dialogService.ShowWarning(ex.Message, $"활동 로그 경로 열기 실패");
            AddLog($"활동 로그 경로를 열지 못했습니다: {ex.Message}");
        }
    }

    /// <summary>
    /// DHCP 서버 설정 파일이 있는 폴더를 Windows 탐색기로 엽니다.
    /// </summary>
    private void OpenSettingsPath()
    {
        var settingsPath = SettingsStore.GetSettingsPath();
        var settingsDirectoryPath = Path.GetDirectoryName(settingsPath) ?? AppContext.BaseDirectory;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = settingsDirectoryPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            dialogService.ShowWarning(ex.Message, $"설정 경로 열기 실패");
            AddLog($"설정 경로를 열지 못했습니다: {ex.Message}");
        }
    }

    /// <summary>
    /// 현재 IP 다음 주소부터 서브넷의 마지막 사용 가능 주소까지 DHCP 범위를 설정합니다.
    /// </summary>
    private void AutoConfigurePool()
    {
        if (SelectedAdapter is null)
        {
            dialogService.ShowWarning($"할당 범위를 계산할 어댑터를 선택해야 합니다.", $"어댑터 선택 필요");
            return;
        }

        CaptureCurrentEditorSettings();
        LoadAdapters(preserveSelection: true, forceRefresh: true);
        RefreshReadonlyAdapterFields();

        if (SelectedAdapter?.Address is null || SelectedAdapter.Mask is null)
        {
            dialogService.ShowWarning(
                $"선택한 어댑터에 IPv4 주소와 서브넷 마스크가 필요합니다.",
                $"자동 할당 범위 설정 불가");
            return;
        }

        if (!NetworkProfileDetector.TryCreateAutomaticPool(
                SelectedAdapter.Address,
                SelectedAdapter.Mask,
                out var automaticPoolStart,
                out var automaticPoolEnd))
        {
            dialogService.ShowWarning(
                $"현재 IP 이후에 할당 가능한 주소가 없습니다.",
                $"자동 할당 범위 설정 불가");
            return;
        }

        PoolStart = automaticPoolStart.ToString();
        PoolEnd = automaticPoolEnd.ToString();
        CaptureCurrentEditorSettings();
        AddLog($"DHCP 할당 범위를 자동 설정했습니다: {PoolStart} ~ {PoolEnd}");
    }

    /// <summary>
    /// 현재 어댑터별 DHCP 설정을 파일에 저장합니다.
    /// </summary>
    private void SaveSettings()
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

    /// <summary>
    /// 파일에 저장된 어댑터별 DHCP 설정을 불러옵니다.
    /// </summary>
    private void LoadSettings()
    {
        try
        {
            if (!TryLoadSettingsFromDisk())
            {
                AddLog($"설정 파일을 찾을 수 없습니다.");
                return;
            }

            if (SelectedAdapter is not null)
            {
                RenderAdapterNetworkInfo(SelectedAdapter);
                ApplyDefaultPoolToAdapter(SelectedAdapter);
                ApplyStoredSettingsToAdapter(SelectedAdapter.AdapterName);
            }

            AddLog($"설정을 불러왔습니다: {SettingsStore.GetSettingsPath()}");
        }
        catch (Exception ex)
        {
            AddLog($"설정 불러오기 실패: {ex.Message}");
        }
    }

    /// <summary>
    /// 실행 대상 어댑터 선택 변경을 저장하고 서버 상태에 반영합니다.
    /// </summary>
    private async Task AdapterSelectionChangedAsync(AdapterRunSelection? selection)
    {
        if (selection is null)
        {
            return;
        }

        adapterSelectionMap[selection.AdapterName] = selection;
        if (adapterSettings.TryGetValue(selection.AdapterName, out var settings))
        {
            settings.AutoRun = selection.IsSelected;
        }
        else
        {
            adapterSettings[selection.AdapterName] = new AdapterSettingsFile
            {
                AdapterName = selection.AdapterName,
                AutoRun = selection.IsSelected
            };
        }

        if (shouldBeRunning && !isApplyingState)
        {
            await ApplyDesiredServerStateAsync();
        }

        UpdateStatusVisual();
    }

    /// <summary>
    /// 창 닫기 요청을 트레이 최소화 또는 실제 종료로 처리합니다.
    /// </summary>
    private void OnWindowClosing(CancelEventArgs? e)
    {
        if (e is null)
        {
            return;
        }

        if (!allowClose)
        {
            e.Cancel = true;
            windowService.HideToTray();
            return;
        }

        UnsubscribeNetworkEvents();
        windowService.Dispose();
    }

    /// <summary>
    /// 네트워크 구성 변경 시 화면과 DHCP 서버 상태 갱신을 예약합니다.
    /// </summary>
    private void OnNetworkConfigurationChanged(object? sender, EventArgs e)
    {
        _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(RefreshStateFromNetworkEventAsync);
    }

    /// <summary>
    /// 네트워크 연결 가능 상태 변경 시 화면과 DHCP 서버 상태 갱신을 예약합니다.
    /// </summary>
    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(RefreshStateFromNetworkEventAsync);
    }

    /// <summary>
    /// 네트워크 변경 내용을 현재 어댑터 목록과 서버 실행 상태에 반영합니다.
    /// </summary>
    private async Task RefreshStateFromNetworkEventAsync()
    {
        if (networkChangeRefreshPending)
        {
            return;
        }

        networkChangeRefreshPending = true;
        try
        {
            if (!string.IsNullOrWhiteSpace(pendingNetworkChangeAdapterName))
            {
                AddLog($"Windows 네트워크 변경 이벤트를 수신했습니다: {pendingNetworkChangeAdapterName}");
            }

            await Task.Delay(500);
            CaptureCurrentEditorSettings();
            LoadAdapters(preserveSelection: true, forceRefresh: true);
            RefreshReadonlyAdapterFields();
            CompletePendingNetworkChangeIfNeeded();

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

    /// <summary>
    /// Windows 네트워크 이벤트가 누락되어도 선택 어댑터의 실제 변경 상태를 주기적으로 확인합니다.
    /// </summary>
    private async Task MonitorPendingNetworkChangeAsync(int monitorVersion)
    {
        const int maximumAttempts = 240;
        try
        {
            for (var attempt = 0; attempt < maximumAttempts; attempt++)
            {
                await Task.Delay(500);
                if (monitorVersion != networkChangeMonitorVersion ||
                    string.IsNullOrWhiteSpace(pendingNetworkChangeAdapterName))
                {
                    return;
                }

                var currentAdapter = NetworkProfileDetector.GetAvailableAdapters()
                    .FirstOrDefault(adapter => string.Equals(
                        adapter.AdapterName,
                        pendingNetworkChangeAdapterName,
                        StringComparison.OrdinalIgnoreCase));
                if (!HasPendingNetworkConfigurationChanged(currentAdapter))
                {
                    continue;
                }

                await Task.Delay(500);
                if (monitorVersion != networkChangeMonitorVersion ||
                    string.IsNullOrWhiteSpace(pendingNetworkChangeAdapterName))
                {
                    return;
                }

                CaptureCurrentEditorSettings();
                LoadAdapters(preserveSelection: true, forceRefresh: true);
                RefreshReadonlyAdapterFields();
                CompletePendingNetworkChangeIfNeeded();

                if (shouldBeRunning)
                {
                    await ApplyDesiredServerStateAsync();
                }
                else
                {
                    UpdateStatusVisual();
                }

                return;
            }

            if (monitorVersion == networkChangeMonitorVersion)
            {
                ClearPendingNetworkChange();
            }
        }
        catch (Exception ex)
        {
            if (monitorVersion == networkChangeMonitorVersion)
            {
                ClearPendingNetworkChange();
                AddLog($"네트워크 설정 변경 확인 중 오류가 발생했습니다: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Windows 속성 창을 열기 전 선택 어댑터의 네트워크 상태를 저장합니다.
    /// </summary>
    private void CapturePendingNetworkChange(AdapterOption adapter)
    {
        pendingNetworkChangeAdapterName = adapter.AdapterName;
        pendingNetworkChangeAddress = adapter.Address;
        pendingNetworkChangeMask = adapter.Mask;
        pendingNetworkChangeGateway = adapter.Gateway;
    }

    /// <summary>
    /// 선택 어댑터의 실제 네트워크 변경을 확인하고 최신 상태를 로그에 반영합니다.
    /// </summary>
    private void CompletePendingNetworkChangeIfNeeded()
    {
        if (string.IsNullOrWhiteSpace(pendingNetworkChangeAdapterName))
        {
            return;
        }

        var currentAdapter = Adapters.FirstOrDefault(adapter =>
            string.Equals(adapter.AdapterName, pendingNetworkChangeAdapterName, StringComparison.OrdinalIgnoreCase));
        if (currentAdapter is null || !HasPendingNetworkConfigurationChanged(currentAdapter))
        {
            return;
        }

        AddLog(
            $"네트워크 설정 변경 완료: {currentAdapter.AdapterName}, " +
            $"IP={currentAdapter.Address?.ToString() ?? $"없음"}, " +
            $"서브넷 마스크={currentAdapter.Mask?.ToString() ?? $"없음"}, " +
            $"게이트웨이={currentAdapter.Gateway?.ToString() ?? $"없음"}");
        ClearPendingNetworkChange();
    }

    /// <summary>
    /// 저장한 네트워크 상태와 현재 어댑터 상태가 다른지 확인합니다.
    /// </summary>
    private bool HasPendingNetworkConfigurationChanged(AdapterOption? currentAdapter)
    {
        return currentAdapter is not null &&
               (!Equals(currentAdapter.Address, pendingNetworkChangeAddress) ||
                !Equals(currentAdapter.Mask, pendingNetworkChangeMask) ||
                !Equals(currentAdapter.Gateway, pendingNetworkChangeGateway));
    }

    /// <summary>
    /// 네트워크 설정 변경 확인을 위해 저장한 상태를 초기화합니다.
    /// </summary>
    private void ClearPendingNetworkChange()
    {
        pendingNetworkChangeAdapterName = null;
        pendingNetworkChangeAddress = null;
        pendingNetworkChangeMask = null;
        pendingNetworkChangeGateway = null;
    }

    /// <summary>
    /// 선택한 어댑터 목록에 맞춰 DHCP 서버 실행 상태를 동기화합니다.
    /// </summary>
    private async Task ApplyDesiredServerStateAsync()
    {
        if (isApplyingState)
        {
            return;
        }

        isApplyingState = true;
        try
        {
            IsRunStopEnabled = false;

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
                StatusText = $"어댑터 선택 필요";
                StatusForeground = MediaBrushes.OrangeRed;
                RunStopContent = $"DHCP 서버 실행";
                RunStopBackground = CreateGreenBrush();
                return;
            }

            RefreshReadonlyAdapterFields();
            var profilesToStart = new Dictionary<string, NetworkProfile>(StringComparer.OrdinalIgnoreCase);
            foreach (var adapterName in selectedNames)
            {
                var adapter = Adapters.FirstOrDefault(x => string.Equals(x.AdapterName, adapterName, StringComparison.OrdinalIgnoreCase));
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
                var adapter = Adapters.FirstOrDefault(x => string.Equals(x.AdapterName, adapterName, StringComparison.OrdinalIgnoreCase));
                if (adapter is null)
                {
                    await StopServerForAdapterAsync(adapterName);
                    continue;
                }

                if (!adapter.IsStaticIp)
                {
                    await StopServerForAdapterAsync(adapterName);
                    AddLog($"어댑터가 고정 IP(Static)로 설정되지 않아 DHCP 서버를 시작하지 않습니다: {adapter.AdapterName}");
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
                    InterfaceIndex = targetProfile.InterfaceIndex,
                    ServerAddress = targetProfile.Address,
                    SubnetMask = targetProfile.Mask,
                    PoolStart = targetProfile.PoolStart,
                    PoolEnd = targetProfile.PoolEnd,
                    Gateway = targetProfile.Gateway,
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
            dialogService.ShowWarning(ex.Message, $"DHCP 서버 실행 불가");
            UpdateStatusFailed(ex.Message);
        }
        finally
        {
            IsRunStopEnabled = true;
            isApplyingState = false;
        }
    }

    /// <summary>
    /// 실행 중인 모든 DHCP 서버를 중지합니다.
    /// </summary>
    private async Task StopAllServersAsync(bool stoppedByUser)
    {
        foreach (var adapterName in servers.Keys.ToArray())
        {
            await StopServerForAdapterAsync(adapterName);
        }

        UpdateStatusVisual();
        if (stoppedByUser)
        {
            AddLog($"사용자가 DHCP 서버를 중지했습니다.");
        }
    }

    /// <summary>
    /// 지정한 어댑터에서 실행 중인 DHCP 서버를 중지합니다.
    /// </summary>
    private async Task StopServerForAdapterAsync(string adapterName)
    {
        if (servers.TryGetValue(adapterName, out var server) && server.IsRunning)
        {
            await server.StopAsync();
        }
    }

    /// <summary>
    /// 지정한 어댑터의 DHCP 서버 인스턴스를 반환하거나 새로 생성합니다.
    /// </summary>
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

    /// <summary>
    /// DHCP 서버 실행 대상으로 선택한 어댑터 이름을 반환합니다.
    /// </summary>
    private HashSet<string> GetSelectedAdapterNames()
    {
        return adapterSelectionMap.Values
            .Where(static x => x.IsSelected)
            .Select(static x => x.AdapterName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 현재 편집 중인 할당 범위를 어댑터 설정에 반영합니다.
    /// </summary>
    private void CaptureCurrentEditorSettings()
    {
        if (SelectedAdapter is null)
        {
            return;
        }

        adapterSettings[SelectedAdapter.AdapterName] = new AdapterSettingsFile
        {
            AdapterName = SelectedAdapter.AdapterName,
            PoolStart = PoolStart,
            PoolEnd = PoolEnd,
            AutoRun = adapterSelectionMap.TryGetValue(SelectedAdapter.AdapterName, out var selection) && selection.IsSelected
        };
    }

    /// <summary>
    /// 어댑터 정보와 저장 설정으로 DHCP 네트워크 프로필을 생성합니다.
    /// </summary>
    private NetworkProfile BuildProfileForAdapter(AdapterOption adapter)
    {
        if (adapter.Address is null || adapter.Mask is null)
        {
            throw new InvalidOperationException($"어댑터 '{adapter.AdapterName}'에 IPv4 주소와 서브넷 마스크가 필요합니다.");
        }

        var saved = adapterSettings.GetValueOrDefault(adapter.AdapterName);
        var defaultPool = GetDefaultPoolSettings(adapter);
        return new NetworkProfile
        {
            AdapterName = adapter.AdapterName,
            InterfaceIndex = adapter.InterfaceIndex,
            Address = adapter.Address,
            Mask = adapter.Mask,
            PoolStart = ParseIPv4(saved?.PoolStart ?? defaultPool.PoolStart, $"할당 시작 IP"),
            PoolEnd = ParseIPv4(saved?.PoolEnd ?? defaultPool.PoolEnd, $"할당 끝 IP"),
            Gateway = adapter.Gateway
        };
    }

    /// <summary>
    /// 어댑터의 실제 IP, 서브넷 마스크와 게이트웨이를 화면에 표시합니다.
    /// </summary>
    private void RenderAdapterNetworkInfo(AdapterOption adapter)
    {
        ServerIp = adapter.Address?.ToString() ?? string.Empty;
        SubnetMask = adapter.Mask?.ToString() ?? string.Empty;
        Gateway = adapter.Gateway?.ToString() ?? string.Empty;
    }

    /// <summary>
    /// 저장 설정이 없는 어댑터에 자동 계산한 기본 DHCP 범위를 표시합니다.
    /// </summary>
    private void ApplyDefaultPoolToAdapter(AdapterOption adapter)
    {
        if (adapter.Address is null ||
            adapter.Mask is null ||
            !NetworkProfileDetector.TryCreateAutomaticPool(
                adapter.Address,
                adapter.Mask,
                out var defaultPoolStart,
                out var defaultPoolEnd))
        {
            PoolStart = string.Empty;
            PoolEnd = string.Empty;
            return;
        }

        PoolStart = defaultPoolStart.ToString();
        PoolEnd = defaultPoolEnd.ToString();
    }

    /// <summary>
    /// 저장된 DHCP 할당 범위를 현재 편집 속성에 적용합니다.
    /// </summary>
    private void ApplyStoredSettingsToAdapter(string adapterName)
    {
        if (!adapterSettings.TryGetValue(adapterName, out var settings))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(settings.PoolStart))
        {
            PoolStart = settings.PoolStart;
        }

        if (!string.IsNullOrWhiteSpace(settings.PoolEnd))
        {
            PoolEnd = settings.PoolEnd;
        }
    }

    /// <summary>
    /// 선택한 어댑터의 현재 IP, 서브넷 마스크와 게이트웨이를 다시 읽습니다.
    /// </summary>
    private void RefreshReadonlyAdapterFields()
    {
        if (SelectedAdapter is null)
        {
            ServerIp = string.Empty;
            SubnetMask = string.Empty;
            Gateway = string.Empty;
            return;
        }

        RenderAdapterNetworkInfo(SelectedAdapter);
    }

    /// <summary>
    /// DHCP 서버 로그를 UI 스레드의 로그 목록에 추가합니다.
    /// </summary>
    private void OnLogReceived(string message)
    {
        System.Windows.Application.Current.Dispatcher.Invoke(() => AddLog(message));
    }

    /// <summary>
    /// DHCP 연결 완료 시 화면 상태를 갱신합니다.
    /// </summary>
    private void OnConnectionCompleted(string macAddress, IPAddress address)
    {
        _ = System.Windows.Application.Current.Dispatcher.InvokeAsync(UpdateStatusVisual);
    }

    /// <summary>
    /// 최신 로그를 목록 앞에 추가하고 최대 보관 개수를 유지합니다.
    /// </summary>
    private void AddLog(string message)
    {
        activityLogService.Write(message);
        Logs.Insert(0, message);
        while (Logs.Count > 300)
        {
            Logs.RemoveAt(Logs.Count - 1);
        }
    }

    /// <summary>
    /// DHCP 설정 입력과 설정 버튼의 편집 가능 상태를 변경합니다.
    /// </summary>
    private void SetConfigurationEditable(bool editable)
    {
        IsConfigurationReadOnly = !editable;
        IsSettingsEnabled = editable;
    }

    /// <summary>
    /// 서버 실행 수와 선택 어댑터 수에 맞춰 화면 상태를 갱신합니다.
    /// </summary>
    private void UpdateStatusVisual()
    {
        var runningCount = servers.Values.Count(static x => x.IsRunning);
        var selectedCount = GetSelectedAdapterNames().Count;
        IsAdapterSelectionEnabled = !shouldBeRunning;
        SetConfigurationEditable(!shouldBeRunning);

        if (runningCount > 0)
        {
            StatusText = $"실행 중 ({runningCount})";
            StatusForeground = MediaBrushes.LightGreen;
            RunStopContent = $"DHCP 서버 중지";
            RunStopBackground = MediaBrushes.IndianRed;
            return;
        }

        if (shouldBeRunning && selectedCount > 0)
        {
            StatusText = $"시작 대기";
            StatusForeground = MediaBrushes.Goldenrod;
            RunStopContent = $"DHCP 서버 중지";
            RunStopBackground = MediaBrushes.IndianRed;
            return;
        }

        StatusText = selectedCount == 0 ? $"어댑터 선택 필요" : $"준비됨";
        StatusForeground = selectedCount == 0 ? MediaBrushes.OrangeRed : MediaBrushes.SlateGray;
        RunStopContent = $"DHCP 서버 실행";
        RunStopBackground = CreateGreenBrush();
    }

    /// <summary>
    /// DHCP 서버 시작 실패 상태와 로그를 화면에 반영합니다.
    /// </summary>
    private void UpdateStatusFailed(string message)
    {
        SetConfigurationEditable(true);
        StatusText = $"실패";
        StatusForeground = MediaBrushes.OrangeRed;
        RunStopContent = $"DHCP 서버 실행";
        RunStopBackground = CreateGreenBrush();
        AddLog($"서버 시작 실패: {message}");
    }

    /// <summary>
    /// 사용 가능한 어댑터 목록을 읽고 선택 상태를 보존하여 갱신합니다.
    /// </summary>
    private void LoadAdapters(bool preserveSelection = false, bool preferSavedSelections = false, bool forceRefresh = false)
    {
        var previousAdapterName = preserveSelection ? SelectedAdapter?.AdapterName : null;
        var latestAdapters = NetworkProfileDetector.GetAvailableAdapters();
        var latestSignature = BuildAdapterListSignature(latestAdapters);
        var adaptersChanged = forceRefresh || !string.Equals(adapterListSignature, latestSignature, StringComparison.Ordinal);
        Adapters = latestAdapters;

        if (!adaptersChanged)
        {
            return;
        }

        adapterListSignature = latestSignature;
        suppressAdapterSelectionChanged = true;
        RefreshAdapterSelectionList(preferSavedSelections);

        if (Adapters.Count == 0)
        {
            SelectedAdapter = null;
            suppressAdapterSelectionChanged = false;
            return;
        }

        if (!string.IsNullOrWhiteSpace(previousAdapterName))
        {
            var previousAdapter = Adapters.FirstOrDefault(x =>
                string.Equals(x.AdapterName, previousAdapterName, StringComparison.OrdinalIgnoreCase));
            if (previousAdapter is not null)
            {
                SelectedAdapter = previousAdapter;
                suppressAdapterSelectionChanged = false;
                return;
            }
        }

        SelectedAdapter = Adapters[0];
        suppressAdapterSelectionChanged = false;
    }

    /// <summary>
    /// 어댑터 목록 변경 여부를 비교할 서명을 생성합니다.
    /// </summary>
    private static string BuildAdapterListSignature(IReadOnlyList<AdapterOption> items)
    {
        return string.Join($"||", items.Select(static x =>
            $"{x.AdapterName}|{x.DisplayName}|{x.Address}|{x.Mask}|{x.Gateway}|{x.IsStaticIp}|{x.InterfaceIndex}|{x.Status}|{x.MacAddress}"));
    }

    /// <summary>
    /// 저장 값과 이전 선택 값을 기준으로 실행 대상 어댑터 목록을 갱신합니다.
    /// </summary>
    private void RefreshAdapterSelectionList(bool preferSavedSelections = false)
    {
        var previousSelections = adapterSelectionMap.ToDictionary(
            static x => x.Key,
            static x => x.Value.IsSelected,
            StringComparer.OrdinalIgnoreCase);
        adapterSelectionMap.Clear();
        AdapterSelections.Clear();

        foreach (var adapter in Adapters)
        {
            var autoRun = adapterSettings.TryGetValue(adapter.AdapterName, out var saved) && saved.AutoRun;
            var selection = new AdapterRunSelection
            {
                AdapterName = adapter.AdapterName,
                DisplayName = adapter.DisplayName,
                IsSelected = preferSavedSelections
                    ? autoRun
                    : previousSelections.TryGetValue(adapter.AdapterName, out var isSelected) ? isSelected : autoRun
            };
            adapterSelectionMap[adapter.AdapterName] = selection;
            AdapterSelections.Add(selection);
        }
    }

    /// <summary>
    /// 현재 화면과 어댑터 선택 상태를 설정 파일로 저장합니다.
    /// </summary>
    private void SaveCurrentSettings()
    {
        CaptureCurrentEditorSettings();
        var settingsFile = new ServerSettingsFile
        {
            AutoRun = IsAutoRunEnabled,
            Adapters = Adapters.Select(adapter =>
            {
                var saved = adapterSettings.GetValueOrDefault(adapter.AdapterName);
                var defaultPool = GetDefaultPoolSettings(adapter);
                var isSelected = adapterSelectionMap.TryGetValue(adapter.AdapterName, out var selection) && selection.IsSelected;
                return new AdapterSettingsFile
                {
                    AdapterName = adapter.AdapterName,
                    PoolStart = saved?.PoolStart ?? defaultPool.PoolStart,
                    PoolEnd = saved?.PoolEnd ?? defaultPool.PoolEnd,
                    AutoRun = isSelected
                };
            }).ToList()
        };
        SettingsStore.Save(settingsFile);
    }

    /// <summary>
    /// 어댑터의 실제 네트워크 정보로 저장할 기본 DHCP 범위를 반환합니다.
    /// </summary>
    private static (string PoolStart, string PoolEnd) GetDefaultPoolSettings(AdapterOption adapter)
    {
        if (adapter.Address is null ||
            adapter.Mask is null ||
            !NetworkProfileDetector.TryCreateAutomaticPool(
                adapter.Address,
                adapter.Mask,
                out var defaultPoolStart,
                out var defaultPoolEnd))
        {
            return (string.Empty, string.Empty);
        }

        return (defaultPoolStart.ToString(), defaultPoolEnd.ToString());
    }

    /// <summary>
    /// 설정 파일을 읽어 어댑터별 DHCP 설정과 자동 실행 상태에 반영합니다.
    /// </summary>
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
            if (!string.IsNullOrWhiteSpace(adapter.AdapterName))
            {
                adapterSettings[adapter.AdapterName] = adapter;
            }
        }

        IsAutoRunEnabled = settings.AutoRun;
        RefreshAdapterSelectionList(preferSavedSelections: true);
        var firstAutoRun = settings.Adapters.FirstOrDefault(static x => x.AutoRun)?.AdapterName;
        var targetAdapterName = firstAutoRun ?? settings.Adapters.FirstOrDefault()?.AdapterName;
        if (!string.IsNullOrWhiteSpace(targetAdapterName))
        {
            suppressAdapterSelectionChanged = true;
            SelectedAdapter = Adapters.FirstOrDefault(x =>
                string.Equals(x.AdapterName, targetAdapterName, StringComparison.OrdinalIgnoreCase));
            suppressAdapterSelectionChanged = false;
        }

        return true;
    }

    /// <summary>
    /// 입력 문자열을 IPv4 주소로 변환합니다.
    /// </summary>
    private static IPAddress ParseIPv4(string? value, string fieldName)
    {
        if (!IPAddress.TryParse(value, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new InvalidOperationException($"{fieldName} 항목에는 올바른 IPv4 주소를 입력해야 합니다.");
        }

        return address;
    }

    /// <summary>
    /// DHCP 네트워크 프로필의 할당 범위와 서브넷을 검증합니다.
    /// </summary>
    private static void ValidateProfile(NetworkProfile networkProfile)
    {
        if (NetworkProfileDetector.Compare(networkProfile.PoolStart, networkProfile.PoolEnd) > 0)
        {
            throw new InvalidOperationException($"할당 시작 IP는 할당 끝 IP보다 작거나 같아야 합니다.");
        }

        if (networkProfile.Address.Equals(networkProfile.PoolStart) || networkProfile.Address.Equals(networkProfile.PoolEnd))
        {
            throw new InvalidOperationException($"서버 IP는 DHCP 할당 범위에 포함되면 안 됩니다.");
        }

        if (NetworkProfileDetector.Compare(networkProfile.Address, networkProfile.PoolStart) >= 0 &&
            NetworkProfileDetector.Compare(networkProfile.Address, networkProfile.PoolEnd) <= 0)
        {
            throw new InvalidOperationException($"서버 IP는 DHCP 할당 범위 밖에 있어야 합니다.");
        }

        if (!IsInSameSubnet(networkProfile.Address, networkProfile.PoolStart, networkProfile.Mask) ||
            !IsInSameSubnet(networkProfile.Address, networkProfile.PoolEnd, networkProfile.Mask))
        {
            throw new InvalidOperationException($"할당 시작 IP와 할당 끝 IP는 설정 대상 어댑터와 같은 IP 대역이어야 합니다.");
        }
    }

    /// <summary>
    /// 두 IPv4 주소가 동일한 서브넷에 포함되는지 확인합니다.
    /// </summary>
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

    /// <summary>
    /// DHCP 서버 실행 버튼에 사용할 녹색 브러시를 생성합니다.
    /// </summary>
    private static MediaSolidColorBrush CreateGreenBrush()
    {
        return new MediaSolidColorBrush((MediaColor)MediaColorConverter.ConvertFromString($"#FF1B7F5A"));
    }

    /// <summary>
    /// 애플리케이션을 종료하기 전에 서버와 네트워크 이벤트를 정리합니다.
    /// </summary>
    private async Task ExitFromTrayAsync()
    {
        allowClose = true;
        shouldBeRunning = false;
        if (!exitCleanupCompleted)
        {
            UnsubscribeNetworkEvents();
            await StopAllServersAsync(false);
            exitCleanupCompleted = true;
        }

        windowService.Close();
    }

    /// <summary>
    /// 현재 사용자 시작 프로그램 등록 여부를 확인하고 등록을 요청합니다.
    /// </summary>
    private void PromptForStartupRegistrationIfNeeded()
    {
        if (IsRegisteredForStartup())
        {
            return;
        }

        var shouldRegister = dialogService.ShowConfirmation(
            $"이 프로그램이 시작 프로그램에 등록되어 있지 않습니다.\nWindows 시작 시 자동으로 실행되도록 등록하시겠습니까?",
            $"시작 프로그램 등록");
        if (!shouldRegister)
        {
            return;
        }

        RegisterForStartup();
        AddLog($"현재 사용자에 대한 시작 프로그램 등록이 완료되었습니다.");
    }

    /// <summary>
    /// 현재 실행 파일이 시작 프로그램에 등록되어 있는지 확인합니다.
    /// </summary>
    private static bool IsRegisteredForStartup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupRunKeyPath, writable: false);
        var value = key?.GetValue(StartupValueName) as string;
        return string.Equals(value, BuildStartupCommand(), StringComparison.Ordinal);
    }

    /// <summary>
    /// 현재 실행 파일을 사용자 시작 프로그램에 등록합니다.
    /// </summary>
    private static void RegisterForStartup()
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartupRunKeyPath);
        key.SetValue(StartupValueName, BuildStartupCommand());
    }

    /// <summary>
    /// 시작 프로그램에 저장할 실행 명령을 생성합니다.
    /// </summary>
    private static string BuildStartupCommand()
    {
        var executablePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new InvalidOperationException($"애플리케이션 실행 파일 경로를 확인할 수 없습니다.");
        }

        return $"\"{executablePath}\"";
    }

    /// <summary>
    /// 네트워크 변경 이벤트 구독을 해제합니다.
    /// </summary>
    private void UnsubscribeNetworkEvents()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkConfigurationChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
    }
}
