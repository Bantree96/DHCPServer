using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DHCPServer;

public static class NetworkProfileDetector
{
    private static readonly IPAddress DefaultServerAddress = IPAddress.Parse("192.168.0.100");
    private static readonly IPAddress DefaultSubnetMask = IPAddress.Parse("255.255.255.0");
    private static readonly IPAddress DefaultPoolStart = IPAddress.Parse("192.168.0.101");
    private static readonly IPAddress DefaultPoolEnd = IPAddress.Parse("192.168.0.235");

    /// <summary>
    /// Returns the adapter list shown in the UI.
    ///
    /// Important behavior:
    /// 1. We still inspect the real NICs from Windows so the user can choose a physical port.
    /// 2. If a saved JSON setting exists for a specific adapter, we treat that saved IP/mask as the
    ///    adapter's preferred working address inside this app.
    /// 3. That means a NIC currently sitting on a fallback LLA address such as 169.254.x.x will no longer
    ///    force the UI back to that range when the user already saved a manual DHCP server address.
    ///
    /// In other words:
    /// - "system IPv4" tells us what Windows currently has
    /// - "saved IPv4" tells us what this app wants to use
    /// - saved IPv4 wins when it is valid and belongs to the same adapter
    /// </summary>
    public static IReadOnlyList<AdapterOption> GetAvailableAdapters()
    {
        var savedSettings = SettingsStore.Load();

        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(static nic =>
                nic.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                nic.Supports(NetworkInterfaceComponent.IPv4))
            .Select(nic => new
            {
                Adapter = nic,
                IPv4 = nic.GetIPProperties().UnicastAddresses
                    .Where(static ip => ip.Address.AddressFamily == AddressFamily.InterNetwork && ip.IPv4Mask is not null)
                    .OrderBy(static ip => ip.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal) ? 1 : 0)
                    .FirstOrDefault(),
                PreferredAddress = GetConfiguredAddressForAdapter(savedSettings, nic.Name),
                PreferredMask = GetConfiguredMaskForAdapter(savedSettings, nic.Name)
            })
            .OrderByDescending(static x => x.Adapter.Description.Contains("I210", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(static x => x.Adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
            .ThenBy(static x => x.Adapter.Name)
            .Select(x => new AdapterOption
            {
                AdapterName = x.Adapter.Name,
                DisplayName = BuildDisplayName(
                    x.Adapter.Name,
                    x.Adapter.OperationalStatus,
                    x.PreferredAddress ?? x.IPv4?.Address,
                    x.PreferredAddress is not null),
                Address = x.PreferredAddress ?? x.IPv4?.Address,
                Mask = x.PreferredMask ?? x.IPv4?.IPv4Mask,
                Status = x.Adapter.OperationalStatus.ToString(),
                MacAddress = FormatMacAddress(x.Adapter.GetPhysicalAddress())
            })
            .ToList();
    }

    public static NetworkProfile Detect()
    {
        var chosen = GetAvailableAdapters().FirstOrDefault(static x => x.Address is not null && x.Mask is not null)
            ?? GetAvailableAdapters().FirstOrDefault();
        if (chosen is null)
        {
            return CreateFallback();
        }

        return CreateFromAdapter(chosen);
    }

    public static NetworkProfile CreateFromAdapter(AdapterOption chosen)
    {
        var address = ShouldUseFixedCameraDefaults(chosen.Address)
            ? DefaultServerAddress
            : chosen.Address!;
        var mask = ShouldUseFixedCameraDefaults(chosen.Address) || chosen.Mask is null
            ? DefaultSubnetMask
            : chosen.Mask;
        var network = GetNetwork(address, mask);
        var broadcast = GetBroadcast(network, mask);
        var firstHost = Increment(network, 1);
        var poolStart = Increment(network, 100);
        var poolEnd = Decrement(broadcast, 20);

        if (Compare(poolStart, poolEnd) >= 0)
        {
            poolStart = Increment(firstHost, 1);
            poolEnd = Decrement(broadcast, 1);
        }

        if (address.Equals(poolStart))
        {
            poolStart = Increment(poolStart, 1);
        }

        if (address.Equals(poolEnd))
        {
            poolEnd = Decrement(poolEnd, 1);
        }

        return new NetworkProfile
        {
            AdapterName = chosen.AdapterName,
            Address = address,
            Mask = mask,
            PoolStart = poolStart,
            PoolEnd = poolEnd,
            Gateway = address
        };
    }

    private static NetworkProfile CreateFallback()
    {
        return new NetworkProfile
        {
            AdapterName = "Fallback",
            Address = DefaultServerAddress,
            Mask = DefaultSubnetMask,
            PoolStart = DefaultPoolStart,
            PoolEnd = DefaultPoolEnd,
            Gateway = DefaultServerAddress
        };
    }

    private static bool ShouldUseFixedCameraDefaults(IPAddress? address)
    {
        if (address is null)
        {
            return true;
        }

        return address.ToString().StartsWith("169.254.", StringComparison.Ordinal);
    }

    private static string BuildDisplayName(string name, OperationalStatus status, IPAddress? address, bool isConfigured)
    {
        var ipText = address is null ? "No IPv4" : address.ToString();
        var sourceLabel = isConfigured ? "Configured" : "Detected";
        return $"{name} [{status}] ({ipText}, {sourceLabel})";
    }

    private static IPAddress? GetConfiguredAddressForAdapter(ServerSettingsFile? settings, string adapterName)
    {
        if (settings is null ||
            !string.Equals(settings.AdapterName, adapterName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return TryParseIPv4(settings.ServerIp);
    }

    private static IPAddress? GetConfiguredMaskForAdapter(ServerSettingsFile? settings, string adapterName)
    {
        if (settings is null ||
            !string.Equals(settings.AdapterName, adapterName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return TryParseIPv4(settings.SubnetMask);
    }

    private static IPAddress? TryParseIPv4(string? value)
    {
        if (!IPAddress.TryParse(value, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
        {
            return null;
        }

        return address;
    }

    private static string? FormatMacAddress(PhysicalAddress address)
    {
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 0)
        {
            return null;
        }

        return string.Join("-", bytes.Select(static b => b.ToString("X2")));
    }

    public static int Compare(IPAddress left, IPAddress right)
    {
        var leftBytes = left.GetAddressBytes();
        var rightBytes = right.GetAddressBytes();
        for (var i = 0; i < leftBytes.Length; i++)
        {
            var result = leftBytes[i].CompareTo(rightBytes[i]);
            if (result != 0)
            {
                return result;
            }
        }

        return 0;
    }

    public static IPAddress Increment(IPAddress address, int value)
    {
        var bytes = address.GetAddressBytes();
        var number = BitConverter.ToUInt32(bytes.Reverse().ToArray(), 0);
        number += (uint)value;
        return new IPAddress(BitConverter.GetBytes(number).Reverse().ToArray());
    }

    public static IPAddress Decrement(IPAddress address, int value)
    {
        var bytes = address.GetAddressBytes();
        var number = BitConverter.ToUInt32(bytes.Reverse().ToArray(), 0);
        number -= (uint)value;
        return new IPAddress(BitConverter.GetBytes(number).Reverse().ToArray());
    }

    private static IPAddress GetNetwork(IPAddress address, IPAddress mask)
    {
        var addressBytes = address.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();
        var output = new byte[4];

        for (var i = 0; i < 4; i++)
        {
            output[i] = (byte)(addressBytes[i] & maskBytes[i]);
        }

        return new IPAddress(output);
    }

    private static IPAddress GetBroadcast(IPAddress network, IPAddress mask)
    {
        var networkBytes = network.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();
        var output = new byte[4];

        for (var i = 0; i < 4; i++)
        {
            output[i] = (byte)(networkBytes[i] | ~maskBytes[i]);
        }

        return new IPAddress(output);
    }
}
