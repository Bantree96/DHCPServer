using DHCPServer.Services.Models;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DHCPServer.Services;

public static class NetworkProfileDetector
{
    /// <summary>
    /// Windows에서 사용할 수 있는 IPv4 네트워크 어댑터 목록을 읽습니다.
    /// </summary>
    public static IReadOnlyList<AdapterOption> GetAvailableAdapters()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(static nic =>
                nic.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                nic.Supports(NetworkInterfaceComponent.IPv4))
            .Select(nic => new
            {
                Adapter = nic,
                Properties = nic.GetIPProperties()
            })
            .Select(nic => new
            {
                nic.Adapter,
                DhcpEnabled = nic.Properties.GetIPv4Properties()?.IsDhcpEnabled ?? false,
                InterfaceIndex = nic.Properties.GetIPv4Properties()?.Index ?? 0,
                IPv4 = nic.Properties.UnicastAddresses
                    .Where(static ip => ip.Address.AddressFamily == AddressFamily.InterNetwork && ip.IPv4Mask is not null)
                    .OrderBy(static ip => ip.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal) ? 1 : 0)
                    .FirstOrDefault(),
                Gateway = nic.Properties.GatewayAddresses
                    .Select(static gateway => gateway.Address)
                    .FirstOrDefault(static address =>
                        address.AddressFamily == AddressFamily.InterNetwork &&
                        !address.Equals(IPAddress.Any))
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
                Gateway = x.Gateway,
                IsStaticIp = !x.DhcpEnabled,
                InterfaceIndex = x.InterfaceIndex,
                Status = x.Adapter.OperationalStatus.ToString(),
                MacAddress = FormatMacAddress(x.Adapter.GetPhysicalAddress())
            })
            .ToList();
    }

    /// <summary>
    /// 현재 IP 다음 주소부터 서브넷의 마지막 사용 가능 주소까지 DHCP 범위를 계산합니다.
    /// </summary>
    public static bool TryCreateAutomaticPool(
        IPAddress address,
        IPAddress mask,
        out IPAddress poolStart,
        out IPAddress poolEnd)
    {
        var network = GetNetwork(address, mask);
        var broadcast = GetBroadcast(network, mask);
        var lastHost = Decrement(broadcast, 1);
        if (Compare(address, lastHost) >= 0)
        {
            poolStart = IPAddress.None;
            poolEnd = IPAddress.None;
            return false;
        }

        poolStart = Increment(address, 1);
        poolEnd = lastHost;
        return Compare(poolStart, poolEnd) <= 0;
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
