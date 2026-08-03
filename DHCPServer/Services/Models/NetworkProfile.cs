using System.Net;

namespace DHCPServer.Services.Models;

public sealed class NetworkProfile
{
    public required string AdapterName { get; init; }

    public required IPAddress Address { get; init; }

    public required IPAddress Mask { get; init; }

    public required IPAddress PoolStart { get; init; }

    public required IPAddress PoolEnd { get; init; }

    public required IPAddress Gateway { get; init; }
}
