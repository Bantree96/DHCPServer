namespace DHCPServer.Services.Models;

public sealed class AdapterRunSelection
{
    public required string AdapterName { get; init; }

    public bool IsSelected { get; set; }
}
