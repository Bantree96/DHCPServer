using DHCPServer.Services.Models;
using System.Buffers.Binary;
using System.IO;
using System.Net;

namespace DHCPServer.Services;

public sealed class DhcpPacket
{
    private static readonly byte[] MagicCookie = [99, 130, 83, 99];

    public byte Op { get; private set; }

    public byte HardwareAddressLength { get; private set; }

    public uint TransactionId { get; private set; }

    public ushort Flags { get; private set; }

    public IPAddress ClientIpAddress { get; private set; } = IPAddress.Any;

    public IPAddress YourIpAddress { get; private set; } = IPAddress.Any;

    public byte[] ClientHardwareAddress { get; private set; } = Array.Empty<byte>();

    public Dictionary<byte, byte[]> Options { get; } = [];

    public DhcpMessageType? MessageType =>
        Options.TryGetValue(53, out var value) && value.Length > 0
            ? (DhcpMessageType)value[0]
            : null;

    public IPAddress? RequestedIpAddress => TryGetIpOption(50);

    public IPAddress? ServerIdentifier => TryGetIpOption(54);

    public static DhcpPacket Parse(byte[] buffer, int length)
    {
        if (length < 240)
        {
            throw new InvalidOperationException("DHCP packet is too short.");
        }

        var packet = new DhcpPacket
        {
            Op = buffer[0],
            HardwareAddressLength = buffer[2],
            TransactionId = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(4, 4)),
            Flags = BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(10, 2)),
            ClientIpAddress = new IPAddress(buffer.AsSpan(12, 4)),
            YourIpAddress = new IPAddress(buffer.AsSpan(16, 4)),
            ClientHardwareAddress = buffer.AsSpan(28, Math.Min(buffer[2], (byte)16)).ToArray()
        };

        if (!buffer.AsSpan(236, 4).SequenceEqual(MagicCookie))
        {
            throw new InvalidOperationException("Invalid DHCP magic cookie.");
        }

        var index = 240;
        while (index < length)
        {
            var optionCode = buffer[index++];
            if (optionCode == 255)
            {
                break;
            }

            if (optionCode == 0)
            {
                continue;
            }

            if (index >= length)
            {
                break;
            }

            var optionLength = buffer[index++];
            if (index + optionLength > length)
            {
                break;
            }

            packet.Options[optionCode] = buffer.AsSpan(index, optionLength).ToArray();
            index += optionLength;
        }

        return packet;
    }

    public static byte[] BuildReply(
        DhcpPacket request,
        DhcpMessageType messageType,
        IPAddress offeredAddress,
        DhcpServerOptions options)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);

        bw.Write((byte)2);
        bw.Write((byte)1);
        bw.Write((byte)6);
        bw.Write((byte)0);
        WriteUInt32BE(bw, request.TransactionId);
        WriteUInt16BE(bw, 0);
        WriteUInt16BE(bw, request.Flags);
        bw.Write(new byte[4]);
        bw.Write(offeredAddress.GetAddressBytes());
        bw.Write(options.ServerAddress.GetAddressBytes());
        bw.Write(new byte[4]);

        var chaddr = new byte[16];
        Array.Copy(request.ClientHardwareAddress, chaddr, Math.Min(request.ClientHardwareAddress.Length, chaddr.Length));
        bw.Write(chaddr);
        bw.Write(new byte[64]);
        bw.Write(new byte[128]);
        bw.Write(MagicCookie);

        WriteOption(bw, 53, [(byte)messageType]);
        WriteOption(bw, 54, options.ServerAddress.GetAddressBytes());
        WriteOption(bw, 51, GetLeaseBytes(options.LeaseDuration));
        WriteOption(bw, 1, options.SubnetMask.GetAddressBytes());

        if (options.Gateway is not null)
        {
            WriteOption(bw, 3, options.Gateway.GetAddressBytes());
        }

        if (options.PreferredDns is not null)
        {
            WriteOption(bw, 6, options.PreferredDns.GetAddressBytes());
        }

        WriteOption(bw, 28, GetBroadcastAddress(options.ServerAddress, options.SubnetMask).GetAddressBytes());
        WriteOption(bw, 58, GetLeaseBytes(TimeSpan.FromSeconds(options.LeaseDuration.TotalSeconds * 0.5)));
        WriteOption(bw, 59, GetLeaseBytes(TimeSpan.FromSeconds(options.LeaseDuration.TotalSeconds * 0.875)));
        bw.Write((byte)255);

        return ms.ToArray();
    }

    public string GetMacAddress()
    {
        return string.Join(":", ClientHardwareAddress.Select(static b => b.ToString("X2")));
    }

    public IPAddress? TryGetIpOption(byte optionCode)
    {
        if (!Options.TryGetValue(optionCode, out var value) || value.Length != 4)
        {
            return null;
        }

        return new IPAddress(value);
    }

    private static void WriteOption(BinaryWriter writer, byte code, byte[] value)
    {
        writer.Write(code);
        writer.Write((byte)value.Length);
        writer.Write(value);
    }

    private static void WriteUInt16BE(BinaryWriter writer, ushort value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
        writer.Write(buffer);
    }

    private static void WriteUInt32BE(BinaryWriter writer, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
        writer.Write(buffer);
    }

    private static byte[] GetLeaseBytes(TimeSpan value)
    {
        var seconds = Convert.ToUInt32(Math.Max(60, value.TotalSeconds));
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, seconds);
        return buffer.ToArray();
    }

    private static IPAddress GetBroadcastAddress(IPAddress address, IPAddress mask)
    {
        var addressBytes = address.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();
        var output = new byte[4];

        for (var i = 0; i < 4; i++)
        {
            output[i] = (byte)(addressBytes[i] | ~maskBytes[i]);
        }

        return new IPAddress(output);
    }
}
