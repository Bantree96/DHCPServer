using DHCPServer.Services.Models;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DHCPServer.Services;

public static class NetworkProfileDetector
{
    private static readonly IPAddress DefaultServerAddress = IPAddress.Parse("192.168.0.100");
    private static readonly IPAddress DefaultSubnetMask = IPAddress.Parse("255.255.255.0");
    private static readonly IPAddress DefaultPoolStart = IPAddress.Parse("192.168.0.101");
    private static readonly IPAddress DefaultPoolEnd = IPAddress.Parse("192.168.0.235");

    public static IReadOnlyList<AdapterOption> GetAvailableAdapters()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(static nic =>
                nic.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                nic.Supports(NetworkInterfaceComponent.IPv4))
            .Select(nic => new
            {
                Adapter = nic,
                DhcpEnabled = nic.GetIPProperties().GetIPv4Properties()?.IsDhcpEnabled ?? false,
                IPv4 = nic.GetIPProperties().UnicastAddresses
                    .Where(static ip => ip.Address.AddressFamily == AddressFamily.InterNetwork && ip.IPv4Mask is not null)
                    .OrderBy(static ip => ip.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal) ? 1 : 0)
                    .FirstOrDefault()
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
                    x.IPv4?.Address,
                    x.DhcpEnabled),
                Address = x.IPv4?.Address,
                Mask = x.IPv4?.IPv4Mask,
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
        var address = chosen.Address ?? DefaultServerAddress;
        var mask = chosen.Mask ?? DefaultSubnetMask;
        var network = GetNetwork(address, mask);
        var broadcast = GetBroadcast(network, mask);
        var firstHost = Increment(network, 1);
        var lastHost = Decrement(broadcast, 1);
        var poolStart = firstHost;
        var poolEnd = lastHost;

        if (Compare(firstHost, lastHost) < 0)
        {
            var leftCount = Math.Max(0, Compare(address, firstHost) >= 0
                ? ToUInt32(address) - ToUInt32(firstHost)
                : 0);
            var rightCount = Math.Max(0, Compare(lastHost, address) >= 0
                ? ToUInt32(lastHost) - ToUInt32(address)
                : 0);

            if (leftCount >= rightCount && Compare(firstHost, address) < 0)
            {
                poolEnd = Decrement(address, 1);
            }
            else if (Compare(address, lastHost) < 0)
            {
                poolStart = Increment(address, 1);
            }
        }

        if (Compare(poolStart, poolEnd) > 0)
        {
            poolStart = DefaultPoolStart;
            poolEnd = DefaultPoolEnd;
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
            AdapterName = "기본 어댑터",
            Address = DefaultServerAddress,
            Mask = DefaultSubnetMask,
            PoolStart = DefaultPoolStart,
            PoolEnd = DefaultPoolEnd,
            Gateway = DefaultServerAddress
        };
    }

    private static string BuildDisplayName(string name, OperationalStatus status, IPAddress? address, bool dhcpEnabled)
    {
        var ipText = address is null ? "IPv4 없음" : address.ToString();
        var statusText = status switch
        {
            OperationalStatus.Up => "연결됨",
            OperationalStatus.Down => "연결 안 됨",
            OperationalStatus.Dormant => "대기 중",
            OperationalStatus.NotPresent => "장치 없음",
            OperationalStatus.LowerLayerDown => "하위 연결 끊김",
            OperationalStatus.Testing => "테스트 중",
            _ => status.ToString()
        };
        var configLabel = dhcpEnabled ? "DHCP" : "고정 IP";
        return $"{name} [{statusText}] ({ipText}, {configLabel})";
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

    private static uint ToUInt32(IPAddress address)
    {
        return BitConverter.ToUInt32(address.GetAddressBytes().Reverse().ToArray(), 0);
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
