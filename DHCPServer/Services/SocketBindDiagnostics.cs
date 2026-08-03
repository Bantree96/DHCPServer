using System.Net;
using System.Net.NetworkInformation;

namespace DHCPServer.Services;

internal static class SocketBindDiagnostics
{
    public static string BuildBindFailureMessage(IPAddress address, int port, Exception exception)
    {
        var details = GetUdpPortConflictDetails(address, port);
        if (details is null)
        {
            return exception.Message;
        }

        return $"{exception.Message} {details}";
    }

    public static void ThrowIfUdpPortAlreadyInUse(IPAddress address, int port)
    {
        var details = GetUdpPortConflictDetails(address, port);
        if (details is null)
        {
            return;
        }

        throw new InvalidOperationException(details);
    }

    private static string? GetUdpPortConflictDetails(IPAddress address, int port)
    {
        var listeners = IPGlobalProperties.GetIPGlobalProperties()
            .GetActiveUdpListeners()
            .Where(endpoint => endpoint.Port == port)
            .Where(endpoint => endpoint.Address.Equals(address) || endpoint.Address.Equals(IPAddress.Any))
            .Select(endpoint => endpoint.Address.Equals(IPAddress.Any)
                ? $"0.0.0.0:{endpoint.Port}"
                : endpoint.ToString())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(endpoint => endpoint, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (listeners.Length == 0)
        {
            return null;
        }

        return $"UDP {port} 포트가 이미 사용 중입니다: {string.Join(", ", listeners)}. 다른 DHCP 서버 또는 UDP 67을 사용하는 서비스를 중지한 뒤 다시 시도하세요.";
    }
}
