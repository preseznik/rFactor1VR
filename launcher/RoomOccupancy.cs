using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace RFactor1VR;

// Only the host asks its own game for the number of human drivers.
// A loading or unsupported server must not look like an empty race.
internal static class RoomOccupancy
{
    internal static async Task<int?> Read(LanRoom room)
    {
        if (!room.Valid || !room.Started) return null;
        byte[] query;
        if (room.Vulkan)
        {
            if (!room.Engine.StartsWith("Vulkan/22/", StringComparison.Ordinal)) return null;
            // Open-rFactor protocol 22: QUERY header, four-byte nonce and ASK_INFO.
            query = new byte[29];
            "ORFN"u8.CopyTo(query);
            query[4] = 22;
            query[6] = 1;
            query[22] = 5;
            RandomNumberGenerator.Fill(query.AsSpan(24,4));
        }
        else query = "rF_S\0"u8.ToArray();

        try
        {
            using var timeout = new CancellationTokenSource(1000);
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Connect(IPAddress.Loopback, room.Port - 100);
            await udp.SendAsync(query, timeout.Token).ConfigureAwait(false);
            var reply = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            return Parse(room, query, reply.Buffer);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException) { return null; }
    }

    internal static int? Parse(LanRoom room, ReadOnlySpan<byte> query, ReadOnlySpan<byte> data)
    {
        if (!room.Vulkan)
        {
            // 1.255 dedicated status: game/query ports, then humans, capacity and AI at 207..209.
            if (data.Length != 623 || !data.StartsWith("rFactor\0"u8) ||
                BinaryPrimitives.ReadUInt16LittleEndian(data[21..]) != room.Port ||
                BinaryPrimitives.ReadUInt16LittleEndian(data[23..]) != room.Port - 100 ||
                data[208] != room.Seats || data[207] > room.Seats) return null;
            return data[207];
        }

        // net_read_info_head: INFO echoes our nonce before four length-prefixed strings.
        if (query.Length != 29 || data.Length < 28 || !data.StartsWith("ORFN\x16\0\x02"u8) ||
            BinaryPrimitives.ReadUInt16LittleEndian(data[22..]) != data.Length - 24 ||
            !data.Slice(24,4).SequenceEqual(query.Slice(24,4))) return null;
        int offset = 28;
        for (int i = 0; i < 4; i++)
        {
            if (offset >= data.Length) return null;
            offset += 1 + data[offset];
        }
        offset += 32; // Simulation identity, then game port, session, phase, capacity and humans.
        if (offset + 6 > data.Length || BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]) != room.Port ||
            data[offset + 4] != room.Seats || data[offset + 5] > room.Seats) return null;
        return data[offset + 5];
    }
}
