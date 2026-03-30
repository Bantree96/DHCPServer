using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Threading;

namespace DHCPServer;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<string> logs = [];
    private readonly DhcpServerEngine server = new();
    private readonly DispatcherTimer adapterMonitor;
    private IReadOnlyList<AdapterOption> adapters = [];
    private NetworkProfile profile = null!;
    private bool isServerRunning;
    private bool shouldBeRunning;
    private bool isApplyingState;
    private bool suppressAdapterSelectionChanged;
    private bool networkChangeRefreshPending;
    private string? configuredProfileKey;
    private string? runningServerKey;

    public MainWindow()
    {
        InitializeComponent();
        LogListBox.ItemsSource = logs;
        server.LogReceived += OnLogReceived;
        server.ConnectionCompleted += OnConnectionCompleted;
        adapterMonitor = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        adapterMonitor.Tick += AdapterMonitor_Tick;
        NetworkChange.NetworkAddressChanged += OnNetworkConfigurationChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        LoadAdapters();
        profile = BuildProfileFromSelectedAdapter();
        RenderProfile(profile);
        TryLoadSettingsFromDisk();
        SetConfigurationEditable(false);
        shouldBeRunning = true;
        adapterMonitor.Start();
        await ApplyDesiredServerStateAsync();
    }

    private async void RunStopButton_Click(object sender, RoutedEventArgs e)
    {
        if (shouldBeRunning)
        {
            shouldBeRunning = false;
            await StopServerAsync(true);
            return;
        }

        shouldBeRunning = true;
        profile = BuildProfileFromInputs();
        await ApplyDesiredServerStateAsync();
    }

    private void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SaveCurrentSettings();
            AddLog($"Settings saved to {SettingsStore.GetSettingsPath()}");
        }
        catch (Exception ex)
        {
            AddLog($"Settings save failed: {ex.Message}");
        }
    }

    private void LoadSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryLoadSettingsFromDisk())
            {
                AddLog("Settings file not found.");
            }
        }
        catch (Exception ex)
        {
            AddLog($"Settings load failed: {ex.Message}");
        }
    }

    private void AdapterComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (suppressAdapterSelectionChanged || isServerRunning || AdapterComboBox.SelectedItem is not AdapterOption adapter)
        {
            return;
        }

        profile = NetworkProfileDetector.CreateFromAdapter(adapter);
        RenderProfile(profile);
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        adapterMonitor.Stop();
        NetworkChange.NetworkAddressChanged -= OnNetworkConfigurationChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        shouldBeRunning = false;
        await server.StopAsync();
    }

    private async void AdapterMonitor_Tick(object? sender, EventArgs e)
    {
        if (!shouldBeRunning || isApplyingState)
        {
            return;
        }

        LoadAdapters(preserveSelection: true);
        await ApplyDesiredServerStateAsync();
    }

    private void OnNetworkConfigurationChanged(object? sender, EventArgs e)
    {
        _ = Dispatcher.InvokeAsync(ScheduleImmediateStateRefresh);
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        _ = Dispatcher.InvokeAsync(ScheduleImmediateStateRefresh);
    }

    private void ScheduleImmediateStateRefresh()
    {
        if (!shouldBeRunning || networkChangeRefreshPending)
        {
            return;
        }

        networkChangeRefreshPending = true;
        _ = Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (!shouldBeRunning)
                {
                    return;
                }

                LoadAdapters(preserveSelection: true);
                await ApplyDesiredServerStateAsync();
            }
            finally
            {
                networkChangeRefreshPending = false;
            }
        }, DispatcherPriority.Background);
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
                await StopServerAsync(true);
                return;
            }

            var selectedAdapter = AdapterComboBox.SelectedItem as AdapterOption;
            if (selectedAdapter is null)
            {
                StatusTextBlock.Text = "No Adapter";
                StatusTextBlock.Foreground = System.Windows.Media.Brushes.OrangeRed;
                RunStopButton.Content = "Run DHCP Server";
                RunStopButton.Background = CreateGreenBrush();
                SetConfigurationEditable(true);
                return;
            }

            profile = BuildProfileFromInputs();
            var profileKey = GetProfileKey(profile);
            if (!string.Equals(configuredProfileKey, profileKey, StringComparison.Ordinal))
            {
                if (!AdapterConfigurator.AdapterHasExpectedConfiguration(profile))
                {
                    await AdapterConfigurator.EnsureAdapterIpConfigurationAsync(profile);
                    AddLog($"Adapter {profile.AdapterName} configured to {profile.Address}/{profile.Mask}.");
                }

                configuredProfileKey = profileKey;
                LoadAdapters(preserveSelection: true);
            }

            var desiredServerKey = GetServerKey(profile);
            var mustRestartServer = isServerRunning && !string.Equals(runningServerKey, desiredServerKey, StringComparison.Ordinal);
            if (mustRestartServer)
            {
                await server.StopAsync();
                isServerRunning = false;
                runningServerKey = null;
                AddLog("Server configuration changed. Restarting listener.");
            }

            if (!isServerRunning)
            {
                StatusTextBlock.Text = "Starting...";
                StatusTextBlock.Foreground = System.Windows.Media.Brushes.Goldenrod;
                SetConfigurationEditable(false);

                await server.StopAsync();
                await server.StartAsync(new DhcpServerOptions
                {
                    AdapterName = profile.AdapterName,
                    ServerAddress = profile.Address,
                    SubnetMask = profile.Mask,
                    PoolStart = profile.PoolStart,
                    PoolEnd = profile.PoolEnd,
                    Gateway = profile.Gateway,
                    PreferredDns = profile.Gateway,
                    LeaseDuration = TimeSpan.FromHours(12)
                });

                isServerRunning = true;
                runningServerKey = desiredServerKey;
                AddLog($"Server started. Pool={profile.PoolStart} - {profile.PoolEnd}");
            }

            selectedAdapter = AdapterComboBox.SelectedItem as AdapterOption;
            var adapterIsUp = string.Equals(selectedAdapter?.Status, "Up", StringComparison.OrdinalIgnoreCase);
            StatusTextBlock.Text = adapterIsUp ? "Running" : "Waiting For Link";
            StatusTextBlock.Foreground = adapterIsUp
                ? System.Windows.Media.Brushes.LightGreen
                : System.Windows.Media.Brushes.Goldenrod;
            RunStopButton.Content = "Stop DHCP Server";
            RunStopButton.Background = System.Windows.Media.Brushes.IndianRed;
            SetConfigurationEditable(false);
        }
        catch (Exception ex)
        {
            isServerRunning = false;
            runningServerKey = null;
            StatusTextBlock.Text = "Failed";
            StatusTextBlock.Foreground = System.Windows.Media.Brushes.OrangeRed;
            RunStopButton.Content = "Run DHCP Server";
            RunStopButton.Background = CreateGreenBrush();
            SetConfigurationEditable(true);
            AddLog($"Server state update failed: {ex.Message}");
        }
        finally
        {
            RunStopButton.IsEnabled = true;
            isApplyingState = false;
        }
    }

    private async Task StopServerAsync(bool stoppedByUser)
    {
        try
        {
            await server.StopAsync();
            isServerRunning = false;
            runningServerKey = null;
            StatusTextBlock.Text = "Stopped";
            StatusTextBlock.Foreground = System.Windows.Media.Brushes.SlateGray;
            RunStopButton.Content = "Run DHCP Server";
            RunStopButton.Background = CreateGreenBrush();
            SetConfigurationEditable(true);

            if (stoppedByUser)
            {
                AddLog("Server stopped by user.");
            }
        }
        catch (Exception ex)
        {
            AddLog($"Stop failed: {ex.Message}");
        }
    }

    private void RenderProfile(NetworkProfile networkProfile)
    {
        if (AdapterComboBox.SelectedItem is not AdapterOption selected ||
            !string.Equals(selected.AdapterName, networkProfile.AdapterName, StringComparison.OrdinalIgnoreCase) ||
            (selected.Address is not null && !selected.Address.Equals(networkProfile.Address)))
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
        GatewayTextBox.Text = networkProfile.Gateway.ToString();
    }

    private void OnLogReceived(string message)
    {
        Dispatcher.Invoke(() => AddLog(message));
    }

    private void OnConnectionCompleted(string macAddress, IPAddress address)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            StatusTextBlock.Text = "Running";
            StatusTextBlock.Foreground = System.Windows.Media.Brushes.LightGreen;
            RunStopButton.Content = "Stop DHCP Server";
            RunStopButton.Background = System.Windows.Media.Brushes.IndianRed;
            SetConfigurationEditable(false);
            AddLog($"IP assignment completed for {macAddress} ({address}). DHCP server remains active.");
        });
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
        AdapterComboBox.IsEnabled = editable;
        ServerIpTextBox.IsReadOnly = !editable;
        SubnetMaskTextBox.IsReadOnly = !editable;
        PoolStartTextBox.IsReadOnly = !editable;
        PoolEndTextBox.IsReadOnly = !editable;
        GatewayTextBox.IsReadOnly = !editable;
        SaveSettingsButton.IsEnabled = editable;
        LoadSettingsButton.IsEnabled = editable;
    }

    private NetworkProfile BuildProfileFromInputs()
    {
        var adapter = AdapterComboBox.SelectedItem as AdapterOption;
        var networkProfile = new NetworkProfile
        {
            AdapterName = adapter?.AdapterName ?? GetRequiredText(AdapterComboBox.Text, "Adapter"),
            Address = ParseIPv4(ServerIpTextBox.Text, "Server IP"),
            Mask = ParseIPv4(SubnetMaskTextBox.Text, "Subnet Mask"),
            PoolStart = ParseIPv4(PoolStartTextBox.Text, "Lease Pool Start"),
            PoolEnd = ParseIPv4(PoolEndTextBox.Text, "Lease Pool End"),
            Gateway = ParseIPv4(GatewayTextBox.Text, "Gateway")
        };

        ValidateProfile(networkProfile);
        return networkProfile;
    }

    private void LoadAdapters(bool preserveSelection = false)
    {
        var previousAdapterName = preserveSelection && AdapterComboBox.SelectedItem is AdapterOption previous
            ? previous.AdapterName
            : null;

        suppressAdapterSelectionChanged = true;
        adapters = NetworkProfileDetector.GetAvailableAdapters();
        AdapterComboBox.ItemsSource = adapters;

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

    private NetworkProfile BuildProfileFromSelectedAdapter()
    {
        if (AdapterComboBox.SelectedItem is AdapterOption adapter)
        {
            return NetworkProfileDetector.CreateFromAdapter(adapter);
        }

        return NetworkProfileDetector.Detect();
    }

    private void SaveCurrentSettings()
    {
        var profileToSave = BuildProfileFromInputs();
        SettingsStore.Save(new ServerSettingsFile
        {
            AdapterName = profileToSave.AdapterName,
            ServerIp = profileToSave.Address.ToString(),
            SubnetMask = profileToSave.Mask.ToString(),
            PoolStart = profileToSave.PoolStart.ToString(),
            PoolEnd = profileToSave.PoolEnd.ToString(),
            Gateway = profileToSave.Gateway.ToString()
        });
    }

    private bool TryLoadSettingsFromDisk()
    {
        var settings = SettingsStore.Load();
        if (settings is null)
        {
            return false;
        }

        suppressAdapterSelectionChanged = true;
        if (!string.IsNullOrWhiteSpace(settings.AdapterName))
        {
            var matchingAdapter = adapters.FirstOrDefault(x =>
                string.Equals(x.AdapterName, settings.AdapterName, StringComparison.OrdinalIgnoreCase));
            if (matchingAdapter is not null)
            {
                AdapterComboBox.SelectedItem = matchingAdapter;
            }
        }

        if (!string.IsNullOrWhiteSpace(settings.ServerIp))
        {
            ServerIpTextBox.Text = settings.ServerIp;
        }

        if (!string.IsNullOrWhiteSpace(settings.SubnetMask))
        {
            SubnetMaskTextBox.Text = settings.SubnetMask;
        }

        if (!string.IsNullOrWhiteSpace(settings.PoolStart))
        {
            PoolStartTextBox.Text = settings.PoolStart;
        }

        if (!string.IsNullOrWhiteSpace(settings.PoolEnd))
        {
            PoolEndTextBox.Text = settings.PoolEnd;
        }

        if (!string.IsNullOrWhiteSpace(settings.Gateway))
        {
            GatewayTextBox.Text = settings.Gateway;
        }
        suppressAdapterSelectionChanged = false;

        profile = BuildProfileFromInputs();
        AddLog($"Settings loaded from {SettingsStore.GetSettingsPath()}");
        return true;
    }

    private static string GetRequiredText(string? value, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"{fieldName} is required.");
        }

        return value.Trim();
    }

    private static IPAddress ParseIPv4(string? value, string fieldName)
    {
        if (!IPAddress.TryParse(value, out var address) || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            throw new InvalidOperationException($"{fieldName} must be a valid IPv4 address.");
        }

        return address;
    }

    private static System.Windows.Media.SolidColorBrush CreateGreenBrush()
    {
        return new System.Windows.Media.SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FF1B7F5A"));
    }

    private static void ValidateProfile(NetworkProfile networkProfile)
    {
        if (NetworkProfileDetector.Compare(networkProfile.PoolStart, networkProfile.PoolEnd) > 0)
        {
            throw new InvalidOperationException("Lease Pool Start must be less than or equal to Lease Pool End.");
        }

        if (networkProfile.Address.Equals(networkProfile.PoolStart) || networkProfile.Address.Equals(networkProfile.PoolEnd))
        {
            throw new InvalidOperationException("Server IP must not be included in the DHCP lease pool.");
        }

        if (NetworkProfileDetector.Compare(networkProfile.Address, networkProfile.PoolStart) >= 0 &&
            NetworkProfileDetector.Compare(networkProfile.Address, networkProfile.PoolEnd) <= 0)
        {
            throw new InvalidOperationException("Server IP must be outside the DHCP lease pool range.");
        }
    }

    private static string GetProfileKey(NetworkProfile networkProfile)
    {
        return string.Join("|",
            networkProfile.AdapterName,
            networkProfile.Address,
            networkProfile.Mask,
            networkProfile.PoolStart,
            networkProfile.PoolEnd,
            networkProfile.Gateway);
    }

    private static string GetServerKey(NetworkProfile networkProfile)
    {
        return GetProfileKey(networkProfile);
    }
}
