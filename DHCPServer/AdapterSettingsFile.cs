namespace DHCPServer;

public sealed class AdapterSettingsFile
{
    public string? AdapterName { get; set; }

    public string? PoolStart { get; set; }

    public string? PoolEnd { get; set; }

    public bool AutoRun { get; set; }
}
