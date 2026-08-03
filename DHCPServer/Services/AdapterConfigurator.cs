using DHCPServer.Services.Models;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DHCPServer.Services;

public static class AdapterConfigurator
{
    public static bool AdapterHasExpectedConfiguration(NetworkProfile profile)
    {
        var adapter = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(nic => string.Equals(nic.Name, profile.AdapterName, StringComparison.OrdinalIgnoreCase));

        if (adapter is null)
        {
            return false;
        }

        return adapter.GetIPProperties().UnicastAddresses.Any(ip =>
            ip.Address.AddressFamily == AddressFamily.InterNetwork &&
            ip.IPv4Mask is not null &&
            ip.Address.Equals(profile.Address) &&
            ip.IPv4Mask.Equals(profile.Mask));
    }

    public static async Task EnsureAdapterIpConfigurationAsync(NetworkProfile profile, CancellationToken cancellationToken = default)
    {
        var gateway = profile.Gateway.Equals(profile.Address)
            ? "none"
            : profile.Gateway.ToString();

        var arguments =
            $"interface ipv4 set address name=\"{profile.AdapterName}\" static {profile.Address} {profile.Mask} {gateway}";

        var startInfo = new ProcessStartInfo
        {
            FileName = "netsh",
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var stdOutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stdErrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken);

        var stdOut = await stdOutTask;
        var stdErr = await stdErrTask;

        if (process.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(stdErr) ? stdOut : stdErr;
            throw new InvalidOperationException(
                $"어댑터 '{profile.AdapterName}'에 IP {profile.Address}를 설정하지 못했습니다. {detail}".Trim());
        }

        // Windows may accept the netsh command before the adapter reports the new IPv4.
        // If we bind immediately, Socket.Bind can fail with:
        // "The requested address is not valid in its context."
        // Wait until the target NIC actually owns the configured IPv4/mask.
        await WaitForAdapterConfigurationAsync(profile, cancellationToken);
    }

    private static async Task WaitForAdapterConfigurationAsync(NetworkProfile profile, CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromSeconds(2);
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (AdapterHasExpectedConfiguration(profile))
            {
                return;
            }

            await Task.Delay(100, cancellationToken);
        }

        throw new InvalidOperationException(
            $"어댑터 '{profile.AdapterName}'에 {timeout.TotalSeconds:0}초 안에 IP {profile.Address}/{profile.Mask}가 적용되지 않았습니다.");
    }
}
