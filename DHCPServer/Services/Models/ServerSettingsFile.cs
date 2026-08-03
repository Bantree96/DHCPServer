namespace DHCPServer.Services.Models;

public sealed class ServerSettingsFile
{
    public List<AdapterSettingsFile> Adapters { get; set; } = [];
}
