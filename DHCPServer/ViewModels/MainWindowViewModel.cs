using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DHCPServer.Services;
using DHCPServer.Services.Models;
using DHCPServer.UtilServices;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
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
    private readonly Dictionary<string, DhcpServerEngine> servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AdapterRunSelection> adapterSelectionMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AdapterSettingsFile> adapterSettings = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<AdapterOption> adapters = [];
    private AdapterOption? selectedAdapter;
    private string serverIp = string.Empty;
    private string subnetMask = string.Empty;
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
    private string adapterListSignature = string.Empty;
    private bool shouldBeRunning;
    private bool isApplyingState;
    private bool suppressAdapterSelectionChanged;
    private bool networkChangeRefreshPending;
    private bool allowClose;
    private bool exitCleanupCompleted;

    /// <summary>
    /// MainWindow에서 사용하는 상태와 명령을 초기화합니다.
    /// </summary>
    public MainWindowViewModel(IDialogService dialogService, IWindowService windowService)
    {
        this.dialogService = dialogService;
        this.windowService = windowService;
        LoadedCommand = new AsyncRelayCommand(LoadAsync);
        ClosingCommand = new RelayCommand<CancelEventArgs>(OnWindowClosing);
        RunStopCommand = new AsyncRelayCommand(RunStopAsync);
        SaveSettingsCommand = new RelayCommand(SaveSettings);
        LoadSettingsCommand = new RelayCommand(LoadSettings);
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

            RenderProfile(BuildProfileForAdapter(value));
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
    /// 현재 설정을 파일에 저장하는 명령입니다.
    /// </summary>
    public IRelayCommand SaveSettingsCommand { get; }

    /// <summary>
    /// 저장된 설정을 파일에서 불러오는 명령입니다.
    /// </summary>
    public IRelayCommand LoadSettingsCommand { get; }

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
            RenderProfile(BuildProfileForAdapter(SelectedAdapter));
            ApplyStoredSettingsToAdapter(SelectedAdapter.AdapterName);
        }

        SetConfigurationEditable(true);
        UpdateStatusVisual();

        if (shouldBeRunning)
        {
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
                RenderProfile(BuildProfileForAdapter(SelectedAdapter));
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

                if (!string.Equals(adapter.Status, $"Up", StringComparison.OrdinalIgnoreCase))
                {
                    await StopServerForAdapterAsync(adapterName);
                    AddLog($"어댑터가 연결되지 않아 DHCP 서버를 시작하지 않습니다: {adapter.AdapterName}");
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
        var defaultProfile = NetworkProfileDetector.CreateFromAdapter(adapter);
        var saved = adapterSettings.GetValueOrDefault(adapter.AdapterName);
        return new NetworkProfile
        {
            AdapterName = adapter.AdapterName,
            Address = defaultProfile.Address,
            Mask = defaultProfile.Mask,
            PoolStart = ParseIPv4(saved?.PoolStart ?? defaultProfile.PoolStart.ToString(), $"할당 시작 IP"),
            PoolEnd = ParseIPv4(saved?.PoolEnd ?? defaultProfile.PoolEnd.ToString(), $"할당 끝 IP"),
            Gateway = defaultProfile.Address
        };
    }

    /// <summary>
    /// 네트워크 프로필 값을 화면 바인딩 속성에 반영합니다.
    /// </summary>
    private void RenderProfile(NetworkProfile networkProfile)
    {
        if (SelectedAdapter is null || !string.Equals(SelectedAdapter.AdapterName, networkProfile.AdapterName, StringComparison.OrdinalIgnoreCase))
        {
            var matching = Adapters.FirstOrDefault(x =>
                string.Equals(x.AdapterName, networkProfile.AdapterName, StringComparison.OrdinalIgnoreCase));
            if (matching is not null)
            {
                SelectedAdapter = matching;
            }
        }

        ServerIp = networkProfile.Address.ToString();
        SubnetMask = networkProfile.Mask.ToString();
        PoolStart = networkProfile.PoolStart.ToString();
        PoolEnd = networkProfile.PoolEnd.ToString();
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
    /// 선택한 어댑터의 현재 IP와 서브넷 마스크를 다시 읽습니다.
    /// </summary>
    private void RefreshReadonlyAdapterFields()
    {
        if (SelectedAdapter is null)
        {
            ServerIp = string.Empty;
            SubnetMask = string.Empty;
            return;
        }

        var currentProfile = NetworkProfileDetector.CreateFromAdapter(SelectedAdapter);
        ServerIp = currentProfile.Address.ToString();
        SubnetMask = currentProfile.Mask.ToString();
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
            $"{x.AdapterName}|{x.DisplayName}|{x.Address}|{x.Mask}|{x.Status}|{x.MacAddress}"));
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
            Adapters = Adapters.Select(adapter =>
            {
                var saved = adapterSettings.GetValueOrDefault(adapter.AdapterName);
                var defaultProfile = NetworkProfileDetector.CreateFromAdapter(adapter);
                var isSelected = adapterSelectionMap.TryGetValue(adapter.AdapterName, out var selection) && selection.IsSelected;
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

        shouldBeRunning = settings.Adapters.Any(static x => x.AutoRun);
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
