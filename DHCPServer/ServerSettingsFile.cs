namespace DHCPServer;

public sealed class ServerSettingsFile
{
    public string? AdapterName { get; set; }

    public string? ServerIp { get; set; }

    public string? SubnetMask { get; set; }

    public string? PoolStart { get; set; }

    public string? PoolEnd { get; set; }

    public string? Gateway { get; set; }
}
