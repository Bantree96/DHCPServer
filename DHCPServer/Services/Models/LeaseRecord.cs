using System.Net;

namespace DHCPServer.Services.Models;

public sealed class LeaseRecord
{
    public required IPAddress Address { get; init; }

    public required string MacAddress { get; init; }

    public required DateTimeOffset ExpiresAt { get; set; }
}
