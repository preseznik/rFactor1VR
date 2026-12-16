using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace RFactor1VR;

// The host polls its own game. LAN searches also understand Open-rFactor's native INFO.
// A loading or unsupported server must not look like an empty race.
internal static class RoomOccupancy
{
    internal static bool Supported(LanRoom room) => !room.Vulkan || room.Engine.StartsWith("Vulkan/24/",StringComparison.Ordinal);

    internal static async Task<int?> Read(LanRoom room, IPAddress? host = null, CancellationToken cancel = default)
    {
        if (!room.Valid || !room.Started || !Supported(room)) return null;
        byte[] query;
        if (room.Vulkan)
        {
            query = OpenQuery();
        }
        else query = "rF_S\0"u8.ToArray();

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(1000);
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Connect(host ?? IPAddress.Loopback, room.Port - 100);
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

        var info = OpenInfo(query, data, out _);
        if (info.IsEmpty || BinaryPrimitives.ReadUInt16LittleEndian(info) != room.Port || info[4] != room.Seats) return null;
        return info[5];
    }

    internal static byte[] OpenQuery()
    {
        // Protocol 24 QUERY, four-byte nonce and ASK_INFO.
        var query = new byte[29];
        "ORFN"u8.CopyTo(query);
        query[4] = 24;
        query[6] = 1;
        query[22] = 5;
        RandomNumberGenerator.Fill(query.AsSpan(24,4));
        return query;
    }

    private static ReadOnlySpan<byte> OpenInfo(ReadOnlySpan<byte> query, ReadOnlySpan<byte> data, out string[] text)
    {
        text = [];
        if (query.Length != 29 || data.Length < 28 || !data.StartsWith("ORFN\x18\0\x02"u8) ||
            BinaryPrimitives.ReadUInt16LittleEndian(data[22..]) != data.Length - 24 ||
            !data.Slice(24,4).SequenceEqual(query.Slice(24,4))) return default;
        text = new string[4];
        int offset = 28;
        for (int i = 0; i < text.Length; i++)
        {
            if (offset >= data.Length) return default;
            int length = data[offset++];
            if (length > (i == 1 ? 19 : 31) || offset + length > data.Length) return default;
            text[i] = Encoding.UTF8.GetString(data.Slice(offset, length));
            offset += length;
        }
        offset += 32; // Network identity, followed by game port, session, phase, capacity and humans.
        if (offset + 6 > data.Length || data[offset + 4] is < 2 or > 104 || data[offset + 5] > data[offset + 4]) return default;
        return data[offset..];
    }

    internal const string Stock081 = "Vulkan/24/64ca8a7fa8d194e73e0aea7094a630fa877ad6f2ce4bfc9ad96654d84392be3c";
    private static readonly byte[] Identity081 = SHA256.HashData(Encoding.ASCII.GetBytes(
        "Open-rFactor network identity|protocol 24|unofficial build|" + Stock081.Split('/')[2]));

    internal static LanRoom? OpenServer(IPEndPoint source, ReadOnlySpan<byte> query, ReadOnlySpan<byte> data)
    {
        var info = OpenInfo(query, data, out var text);
        // Native INFO carries a network digest, not the raw hash in a launcher advertisement.
        // Only map the stock build we actually support. The game still performs the full handshake.
        if (info.Length < 43 || !data.Slice(data.Length - info.Length - 32, 32).SequenceEqual(Identity081)) return null;
        int port = BinaryPrimitives.ReadUInt16LittleEndian(info);
        if (port != source.Port + 100 || info[2] > 7 || info[3] > 8) return null;
        var id = new Guid(SHA256.HashData(Encoding.ASCII.GetBytes("Open-rFactor/" + source)).AsSpan(0,16));
        var session = info[2] switch { 0 => "Test day", 5 => "Qualifying", 6 => "Warm-up", 7 => "Race", _ => "Practice" };
        // wr_si in netproto.c, through the 13 aid settings, view, fade and update rate.
        bool locked = (BinaryPrimitives.ReadUInt16LittleEndian(info[41..]) & 512) != 0;
        var room = new LanRoom(id, Stock081, text[0], port, LanRoom.ContentId(text[1]), text[2].ToUpperInvariant(),
            session, info[4], locked, true, Connected: info[5]);
        return room.Valid ? room : null;
    }
}
