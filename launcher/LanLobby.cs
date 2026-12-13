using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RFactor1VR;

// LAN rendezvous and native Open-rFactor discovery. No account, password, file path or command is exchanged.
// Addresses always come from the UDP sender. The game performs its own authentication and content checks.
internal sealed record LanRoom(Guid Id, string Engine, string Name, int Port, string Series, string Track, string Weekend,
    int Seats, bool Locked, bool Started, int Ready = 0, string Mode = "Weekend", int Weather = 0,
    int? Connected = null, string? Region = null, int? EdgePing = null, string? CarFilter = null, EventOffer? Offer = null,
    string? LobbyCertificate = null)
{
    internal static string ContentId(string path) => Path.GetFileNameWithoutExtension(path.Replace('\\', '/')).ToUpperInvariant();
    internal bool Vulkan => Engine.StartsWith("Vulkan/", StringComparison.Ordinal);
    internal int? Occupied => Started ? Connected : Ready;
    internal string Slots => $"{Occupied?.ToString() ?? "—"}/{Seats}";
    internal string Drivers => !Started ? $"{Slots} ready" : Connected.HasValue ? $"{Slots} connected" : $"{Seats} slots · count unavailable";
    internal string Version => Vulkan ? $"64-bit · net {Engine.Split('/')[1]}" : "32-bit · 1.255";
    internal bool Valid => Port is >= 1125 and <= 65526 && ValidSummary;
    internal bool ValidSummary => Id != Guid.Empty && Seats is >= 2 and <= 104 && Ready >= 0 && Ready <= Seats &&
        (CarFilter == null || Multiplayer.ValidFilter(CarFilter)) &&
        (LobbyCertificate == null || LobbyCertificate.Length == 64 && LobbyCertificate.All(char.IsAsciiHexDigitUpper)) &&
        (Offer == null || Started && CarFilter != null && Offer.Valid) &&
        (Connected == null || Connected >= 0 && Connected <= Seats) && EdgePing is null or (>= 1 and <= 9999) &&
        Region is null or "US" or "EU" or "NA" or "SA" or "AS" or "AF" or "OC" or "AN" &&
        new[] { Engine, Name, Series, Track, Weekend }.All(x => x is { Length: >0 and <=96 } && !x.Any(char.IsControl)) &&
        (Engine == "D3D9/1.255" || Regex.IsMatch(Engine, @"\AVulkan/[0-9]{1,3}/[a-f0-9]{64}\z")) &&
        Mode is "Weekend" or "Track day" or "Co-op" && Weather is >= 0 and <= 4;

    internal string? Problem(string engine, IEnumerable<(string Series,string Track)> available)
    {
        if (Engine != engine) return Engine.StartsWith("Vulkan/") == engine.StartsWith("Vulkan/")
            ? "Different network build. Use the same engine build as the host." : "Choose the host’s engine on Multiplayer.";
        if (!available.Any(item => ContentId(item.Series) == Series && ContentId(item.Track) == Track))
            return "Missing series or layout. Install the matching content and refresh Quick drive.";
        return null;
    }
}

internal sealed record LanEntry(LanRoom Room, IPAddress? Source, int Ping, bool Native = false)
{
    internal bool Internet => Source == null;
    internal string Address => Internet ? "" : $"{Source}:{Room.Port}";
    public override string ToString() => $"{Room.Name}  ·  {Room.Version}  ·  {(Native ? Room.Weekend : Room.Mode)}  ·  {Room.Track}" +
        (Room.Locked ? "  ·  Locked" : "") + (Internet ? "" : $"  ·  {Ping} ms");
}

internal sealed class LanLobby : IDisposable
{
    internal const int DiscoveryPort = 34498;
    private const string Protocol = "rf1vr-lan/1";
    private sealed record Packet(string Tag, Guid Query, Guid ReadyFor, LanRoom? Room);
    private readonly Socket socket;
    internal int Port { get; }
    private readonly Dictionary<IPEndPoint, long> ready = [];
    private readonly Dictionary<Guid, (LanEntry Entry, long Seen)> rooms = [];
    private Guid query;
    private byte[] openQuery = [];
    private long sent;
    internal LanRoom? Host { get; set; }
    internal int Ready => Math.Min((Host?.Seats ?? 1) - 1, ready.Count + (Board?.Ready ?? 0));
    internal LobbyBoard? Board { get; set; }
    internal void UpdateEvent(LanRoom next)
    {
        Host = next;
        ready.Clear();
    }
    internal static bool MatchesHost(LanEntry item, LanRoom listing, InternetRooms.Target target) =>
        !item.Internet && !item.Native && item.Room.Started == listing.Started && item.Room.Id == target.LanId &&
        item.Room.LobbyCertificate == listing.LobbyCertificate &&
        item.Room.Port == target.Port && item.Room.Engine == listing.Engine && item.Room.Name == listing.Name &&
        item.Room.Series == listing.Series && item.Room.Track == listing.Track && item.Room.Locked == listing.Locked &&
        item.Room.CarFilter == listing.CarFilter && item.Room.Offer == listing.Offer;

    // The directory confirms the shared public IP on Join. Discover the private
    // address from the responding socket only, never from a directory field.
    internal static async Task<LanEntry?> FindHost(LanRoom listing, InternetRooms.Target target, CancellationToken cancel)
    {
        if (target.LanId is not Guid id || id == Guid.Empty) return null;
        try
        {
            using var search = new LanLobby();
            for (int n = 0; n < 20; n++)
            {
                if (n % 10 == 0) search.Search(launcherOnly:true);
                await Task.Delay(50,cancel);
                search.Poll();
                if (search.Entries.FirstOrDefault(e => MatchesHost(e,listing,target)) is { } local)
                    return local;
            }
        }
        catch (SocketException) { } // Public routing may still work.
        return null;
    }
    // A launcher host can answer both queries. Keep its extra lobby and event information.
    internal IEnumerable<LanEntry> Entries => rooms.Values.Select(x => x.Entry)
        .OrderBy(x => x.Native).DistinctBy(x => (x.Source, x.Room.Port, x.Room.Engine)).OrderBy(x => x.Room.Name);

    internal LanLobby(LanRoom? host = null, int port = DiscoveryPort)
    {
        Host = host;
        socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
            { Blocking = false, EnableBroadcast = true, ExclusiveAddressUse = true };
        try
        {
            socket.Bind(new IPEndPoint(port == DiscoveryPort ? IPAddress.Any : IPAddress.Loopback, host == null ? 0 : port));
            Port = host == null ? port : ((IPEndPoint)socket.LocalEndPoint!).Port;
        }
        catch { socket.Dispose(); throw; }
    }

    internal void Search(LanEntry? selected = null, IPAddress? target = null, bool launcherOnly = false)
    {
        query = Guid.NewGuid();
        sent = Environment.TickCount64;
        var packet = new Packet(Protocol, query, selected?.Room.Id ?? Guid.Empty, null);
        socket.SendTo(JsonSerializer.SerializeToUtf8Bytes(packet), new IPEndPoint(selected?.Source ?? target ?? IPAddress.Broadcast, Port));
        if (launcherOnly || Host != null || selected != null || Port != DiscoveryPort) return;
        // Same ten local query ports as Open-rFactor's own Refresh LAN.
        openQuery = RoomOccupancy.OpenQuery();
        for (int i = 0; i < 10; i++)
            socket.SendTo(openQuery, new IPEndPoint(target ?? IPAddress.Broadcast, Multiplayer.DefaultPort - 100 + i));
    }

    internal static bool Local(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return b[0] is 10 or 127 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 169 && b[1] == 254;
    }

    // Called on the UI timer. Bound both traffic and storage even on a noisy network.
    internal void Poll()
    {
        long now = Environment.TickCount64;
        foreach (var key in ready.Where(p => now - p.Value > 7500).Select(p => p.Key).ToArray()) ready.Remove(key);
        foreach (var key in rooms.Where(p => now - p.Value.Seen > 7500).Select(p => p.Key).ToArray()) rooms.Remove(key);
        Span<byte> data = stackalloc byte[1400];
        for (int i = 0; i < 16 && socket.Poll(0, SelectMode.SelectRead); i++)
        {
            EndPoint source = new IPEndPoint(IPAddress.Any, 0);
            try
            {
                int n = socket.ReceiveFrom(data, ref source);
                if (source is not IPEndPoint peer || !Local(peer.Address)) continue;
                if (Host == null && peer.Port != Port)
                {
                    if (peer.Port is >= Multiplayer.DefaultPort - 100 and < Multiplayer.DefaultPort - 90 &&
                        RoomOccupancy.OpenServer(peer, openQuery, data[..n]) is { } native &&
                        (rooms.Count < 64 || rooms.ContainsKey(native.Id)))
                        rooms[native.Id] = (new LanEntry(native, peer.Address, (int)Math.Clamp(now - sent, 0, 9999), Native:true), now);
                    continue;
                }
                var packet = JsonSerializer.Deserialize<Packet>(data[..n]);
                if (packet is not { Tag: Protocol } || packet.Query == Guid.Empty) continue;
                if (Host is { } host && packet.Room == null)
                {
                    if (packet.ReadyFor == host.Id && (ready.Count < host.Seats - 1 || ready.ContainsKey(peer))) ready[peer] = now;
                    var reply = new Packet(Protocol, packet.Query, Guid.Empty, host with { Ready = Ready + 1 });
                    socket.SendTo(JsonSerializer.SerializeToUtf8Bytes(reply), peer);
                }
                else if (Host == null && peer.Port == Port && packet.Query == query && packet.Room is { Valid: true } room &&
                    (rooms.Count < 64 || rooms.ContainsKey(room.Id)))
                    rooms[room.Id] = (new LanEntry(room, peer.Address, (int)Math.Clamp(now - sent, 0, 9999)), now);
            }
            catch (JsonException) { }
            catch (SocketException e) when (e.SocketErrorCode is SocketError.WouldBlock or SocketError.MessageSize or SocketError.ConnectionReset) { }
        }
    }

    public void Dispose() => socket.Dispose();
}
