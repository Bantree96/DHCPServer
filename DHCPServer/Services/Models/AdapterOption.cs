using System.Net;

namespace DHCPServer.Services.Models;

public sealed class AdapterOption
{
    public required string AdapterName { get; init; }

    public required string DisplayName { get; init; }

    public IPAddress? Address { get; init; }

    public IPAddress? Mask { get; init; }

    public required string Status { get; init; }

    public string? MacAddress { get; init; }
}
