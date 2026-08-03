using DHCPServer.Services.Models;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace DHCPServer.Services;

public sealed class DhcpServerEngine : IAsyncDisposable
{
    private static readonly object listenerRegistryLock = new();
    private static int activeListenerCount;
    private readonly ConcurrentDictionary<string, LeaseRecord> leases = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ConnectionState> connectionStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly object poolLock = new();
    private CancellationTokenSource? cts;
    private Task? serverTask;
    private UdpClient? listener;
    private bool isListenerRegistered;

    public bool IsRunning => serverTask is { IsCompleted: false };

    public event Action<string>? LogReceived;
    public event Action<string, IPAddress>? ConnectionCompleted;

    public async Task StartAsync(DhcpServerOptions options, CancellationToken cancellationToken = default)
    {
        if (IsRunning)
        {
            return;
        }

        cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (!HasActiveApplicationListener())
        {
            SocketBindDiagnostics.ThrowIfUdpPortAlreadyInUse(options.ServerAddress, 67);
        }

        var isWildcardBinding = false;
        try
        {
            listener = CreateListener();
            try
            {
                listener.Client.Bind(new IPEndPoint(options.ServerAddress, 67));
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressNotAvailable)
            {
                listener.Dispose();
                if (!HasActiveApplicationListener())
                {
                    SocketBindDiagnostics.ThrowIfUdpPortAlreadyInUse(IPAddress.Any, 67);
                }

                listener = CreateListener();
                listener.Client.Bind(new IPEndPoint(IPAddress.Any, 67));
                isWildcardBinding = true;
            }
        }
        catch (Exception ex)
        {
            listener?.Dispose();
            listener = null;
            cts.Dispose();
            cts = null;
            throw new InvalidOperationException(
                SocketBindDiagnostics.BuildBindFailureMessage(options.ServerAddress, 67, ex),
                ex);
        }

        RegisterApplicationListener();

        if (isWildcardBinding)
        {
            Log($"어댑터 연결 해제 상태이므로 모든 IPv4 주소에서 DHCP 요청을 대기합니다. 어댑터={options.AdapterName}, 설정 IP={options.ServerAddress}");
        }

        Log($"DHCP 서버가 시작되었습니다. 어댑터={options.AdapterName}, 서버={options.ServerAddress}");
        serverTask = RunAsync(listener, options, cts.Token);
        await Task.CompletedTask;
    }

    /// <summary>
    /// 현재 프로세스에서 UDP 67 포트를 사용하는 DHCP 수신기가 있는지 확인합니다.
    /// </summary>
    private static bool HasActiveApplicationListener()
    {
        lock (listenerRegistryLock)
        {
            return activeListenerCount > 0;
        }
    }

    /// <summary>
    /// 현재 DHCP 수신기를 애플리케이션 내부 수신기 목록에 등록합니다.
    /// </summary>
    private void RegisterApplicationListener()
    {
        lock (listenerRegistryLock)
        {
            if (isListenerRegistered)
            {
                return;
            }

            activeListenerCount++;
            isListenerRegistered = true;
        }
    }

    /// <summary>
    /// 현재 DHCP 수신기를 애플리케이션 내부 수신기 목록에서 해제합니다.
    /// </summary>
    private void UnregisterApplicationListener()
    {
        lock (listenerRegistryLock)
        {
            if (!isListenerRegistered)
            {
                return;
            }

            activeListenerCount--;
            isListenerRegistered = false;
        }
    }

    /// <summary>
    /// DHCP 요청을 수신하고 브로드캐스트 응답을 전송할 IPv4 UDP 소켓을 생성합니다.
    /// </summary>
    private static UdpClient CreateListener()
    {
        var udpClient = new UdpClient(AddressFamily.InterNetwork);
        udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udpClient.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
        udpClient.EnableBroadcast = true;
        return udpClient;
    }

    public async Task StopAsync()
    {
        if (cts is null)
        {
            return;
        }

        cts.Cancel();
        listener?.Dispose();
        UnregisterApplicationListener();

        if (serverTask is not null)
        {
            try
            {
                await serverTask;
            }
            catch (OperationCanceledException)
            {
            }
        }

        serverTask = null;
        listener = null;
        cts.Dispose();
        cts = null;
        Log("DHCP 서버가 종료되었습니다.");
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }

    /// <summary>
    /// 지정한 어댑터로 수신된 DHCP 요청만 처리합니다.
    /// </summary>
    private async Task RunAsync(
        UdpClient udpClient,
        DhcpServerOptions options,
        CancellationToken cancellationToken)
    {
        var receiveBuffer = new byte[ushort.MaxValue];
        EndPoint remoteEndPoint = new IPEndPoint(IPAddress.Any, 0);
        while (!cancellationToken.IsCancellationRequested)
        {
            SocketReceiveMessageFromResult result;
            try
            {
                result = await udpClient.Client.ReceiveMessageFromAsync(
                    receiveBuffer,
                    SocketFlags.None,
                    remoteEndPoint,
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (result.PacketInformation.Interface != options.InterfaceIndex)
            {
                continue;
            }

            DhcpPacket packet;
            try
            {
                packet = DhcpPacket.Parse(receiveBuffer, result.ReceivedBytes);
            }
            catch (Exception)
            {
                continue;
            }

            var macAddress = packet.GetMacAddress();
            var messageType = packet.MessageType;

            if (messageType is null)
            {
                continue;
            }

            switch (messageType.Value)
            {
                case DhcpMessageType.Discover:
                    ResetConnectionStateForNewTransaction(macAddress, packet.TransactionId);
                    var offeredLease = GetOrCreateLease(packet, options);
                    await ReplyAsync(udpClient, packet, DhcpMessageType.Offer, offeredLease.Address, options, cancellationToken);
                    LogConnectionAttempt(macAddress, offeredLease.Address, packet.TransactionId);
                    break;

                case DhcpMessageType.Request:
                    ResetConnectionStateForNewTransaction(macAddress, packet.TransactionId);
                    var requestedAddress = packet.RequestedIpAddress ?? GetOrCreateLease(packet, options).Address;
                    var lease = GetOrCreateLease(packet, options, requestedAddress);
                    await ReplyAsync(udpClient, packet, DhcpMessageType.Ack, lease.Address, options, cancellationToken);
                    LogConnectionCompleted(macAddress, lease.Address, packet.TransactionId);
                    break;

                case DhcpMessageType.Release:
                    leases.TryRemove(macAddress, out _);
                    connectionStates.TryRemove(macAddress, out _);
                    break;
            }
        }
    }

    private async Task ReplyAsync(
        UdpClient udpClient,
        DhcpPacket request,
        DhcpMessageType replyType,
        IPAddress address,
        DhcpServerOptions options,
        CancellationToken cancellationToken)
    {
        var packet = DhcpPacket.BuildReply(request, replyType, address, options);
        var target = new IPEndPoint(IPAddress.Broadcast, 68);
        await udpClient.SendAsync(packet, target, cancellationToken);
    }

    private LeaseRecord GetOrCreateLease(DhcpPacket request, DhcpServerOptions options, IPAddress? requestedAddress = null)
    {
        CleanupExpiredLeases();

        var macAddress = request.GetMacAddress();
        if (leases.TryGetValue(macAddress, out var existing) && existing.ExpiresAt > DateTimeOffset.UtcNow)
        {
            return existing;
        }

        lock (poolLock)
        {
            if (leases.TryGetValue(macAddress, out existing) && existing.ExpiresAt > DateTimeOffset.UtcNow)
            {
                return existing;
            }

            IPAddress address;
            if (requestedAddress is not null &&
                NetworkProfileDetector.Compare(requestedAddress, options.PoolStart) >= 0 &&
                NetworkProfileDetector.Compare(requestedAddress, options.PoolEnd) <= 0 &&
                leases.Values.All(x => !x.Address.Equals(requestedAddress)))
            {
                address = requestedAddress;
            }
            else
            {
                address = FindAvailableAddress(options);
            }

            var lease = new LeaseRecord
            {
                Address = address,
                MacAddress = macAddress,
                ExpiresAt = DateTimeOffset.UtcNow.Add(options.LeaseDuration)
            };

            leases[macAddress] = lease;
            return lease;
        }
    }

    private IPAddress FindAvailableAddress(DhcpServerOptions options)
    {
        for (var candidate = options.PoolStart;
             NetworkProfileDetector.Compare(candidate, options.PoolEnd) <= 0;
             candidate = NetworkProfileDetector.Increment(candidate, 1))
        {
            if (candidate.Equals(options.ServerAddress))
            {
                continue;
            }

            if (leases.Values.All(x => !x.Address.Equals(candidate) || x.ExpiresAt <= DateTimeOffset.UtcNow))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("설정된 DHCP 할당 범위에서 사용할 수 있는 주소가 없습니다.");
    }

    private void CleanupExpiredLeases()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var item in leases)
        {
            if (item.Value.ExpiresAt <= now)
            {
                leases.TryRemove(item.Key, out _);
            }
        }
    }

    private void Log(string message)
    {
        LogReceived?.Invoke($"[{DateTime.Now:HH:mm:ss}] {message}");
    }

    private void ResetConnectionStateForNewTransaction(string macAddress, uint transactionId)
    {
        connectionStates.AddOrUpdate(
            macAddress,
            static (_, xid) => new ConnectionState
            {
                LastTransactionId = xid
            },
            static (_, existing, xid) =>
            {
                if (existing.LastTransactionId == xid)
                {
                    return existing;
                }

                return new ConnectionState
                {
                    LastTransactionId = xid
                };
            },
            transactionId);
    }

    private void LogConnectionAttempt(string macAddress, IPAddress address, uint transactionId)
    {
        var state = connectionStates.GetOrAdd(macAddress, static _ => new ConnectionState());
        if (state.AttemptLogged)
        {
            return;
        }

        state.LastTransactionId = transactionId;
        state.AttemptLogged = true;
        state.LastAddress = address;
        Log($"연결 시도: {macAddress} -> {address}");
    }

    private void LogConnectionCompleted(string macAddress, IPAddress address, uint transactionId)
    {
        var state = connectionStates.GetOrAdd(macAddress, static _ => new ConnectionState());
        state.LastTransactionId = transactionId;
        state.LastAddress = address;
        state.AttemptLogged = true;

        if (state.CompletedLogged)
        {
            return;
        }

        state.CompletedLogged = true;
        Log($"연결 완료: {macAddress} -> {address}");
        ConnectionCompleted?.Invoke(macAddress, address);
    }

    private sealed class ConnectionState
    {
        public uint LastTransactionId { get; set; }

        public bool AttemptLogged { get; set; }

        public bool CompletedLogged { get; set; }

        public IPAddress? LastAddress { get; set; }
    }
}
