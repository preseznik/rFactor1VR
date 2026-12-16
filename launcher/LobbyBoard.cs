using System.Buffers.Binary;
using System.Net;
using System.Text.Json;

namespace RFactor1VR;

// Short, authenticated polls over the same pinned TLS listener as event downloads.
// The random membership key stays between one client and the host, never in the roster.
internal sealed record LobbyPoll(Guid Member, string Name, bool Ready, string Text = "", Guid Message = default,
    bool Leave = false, bool? QueryReply = null, int Revision = 0);

// Only content identifiers cross the chat connection. The server address, port and
// certificate always come from the lobby the driver originally joined.
internal sealed record LobbySetup(int Revision, string Series, string Car, string Track, string Classes, EventOffer? Offer,
    string? CarLabel=null, string? TrackLabel=null)
{
    internal static string? Label(string? text) => LobbyBoard.Plain(text,96) &&
        !text!.Contains('\\') && !text.Contains('/') ? text : null;
    internal bool Valid => Revision >= 0 && Multiplayer.ValidFilter(Classes) &&
        Label(CarLabel) == CarLabel && Label(TrackLabel) == TrackLabel &&
        new[] { Series, Car, Track }.All(s => LobbyBoard.Plain(s,96) && s.IndexOfAny(['/', '\\', ':']) < 0 && s is not "." and not "..") &&
        (Offer == null || Offer.Valid);
    internal LanRoom Apply(LanRoom room)
    {
        if (!Valid || Offer != null && Offer.Certificate != room.LobbyCertificate)
            throw new IOException("Invalid lobby event or download certificate.");
        return room with { Series=Series, Track=Track, CarFilter=Classes };
    }
}

internal sealed record LobbyView(string[] Players, string[] Messages, bool Started, string? Error = null, LobbySetup? Setup = null,
    int? Countdown = null, int? Connected = null, int? Ready = null)
{
    internal bool Valid => Players is { Length: <= 104 } && Messages is { Length: <= 24 } &&
        (Countdown == null || Countdown is >= 0 and <= 60 && Started == (Countdown == 0)) &&
        (Connected == null || Started && Connected is >= 0 and <= 104) &&
        (Ready == null || !Started && Ready >= 1 && Ready <= Players.Length) &&
        Players.All(p => LobbyBoard.Plain(p,32)) && Messages.All(m => LobbyBoard.Plain(m,184)) &&
        (Error == null || LobbyBoard.Plain(Error,96)) && Setup is not { Valid:false };
}

internal sealed class LobbyBoard(string host, int seats)
{
    private sealed record Guest(string Name, IPAddress Source, bool Ready, long Seen, long Sent, Guid Last);
    private readonly Dictionary<Guid,Guest> guests = [];
    private readonly Queue<string> messages = [];
    private readonly Lock gate = new();
    internal const int CountdownSeconds = 5;
    private long? deadline;
    private int? countdown, connected;
    private bool launching;
    private bool Started => countdown == 0;
    private LobbySetup? setup;
    private bool? remote;
    internal bool? Remote { get { lock (gate) return remote; } }
    internal int Ready { get { lock (gate) { Expire(Environment.TickCount64); return guests.Values.Count(g => g.Ready); } } }
    internal static bool Plain(string? text, int limit) => text is { Length:>0 } && text.Length <= limit &&
        !text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029' or >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069');

    private void Expire(long now)
    {
        foreach (var id in guests.Where(g => now - g.Value.Seen > 12000).Select(g => g.Key).ToArray()) guests.Remove(id);
    }

    private void Add(string name, string text)
    {
        if (messages.Count == 24) messages.Dequeue();
        messages.Enqueue(name + "   " + text);
    }

    internal LobbyView HostView(string text = "")
    {
        lock (gate)
        {
            Expire(Environment.TickCount64);
            if (Plain(text,160)) Add(host,text);
            return View();
        }
    }

    internal void Launching()
    {
        lock (gate)
        {
            launching = true;
            Add("•","The host is starting the server…");
        }
    }

    // Only the host's local game checks can advance the countdown. Reading chat,
    // including sending a host message, must never change the starting lights.
    internal LobbyView Server(bool available, int? drivers, long now, bool ended = false)
    {
        lock (gate)
        {
            if (!available)
            {
                if (deadline != null || ended && launching) Add("•",Started ? "Server stopped. The lobby is still open." :
                    "Start cancelled. Waiting for the host.");
                if (ended || deadline != null) launching = false;
                deadline = null;
                countdown = connected = null;
                remote = null;
                return View();
            }
            deadline ??= now + CountdownSeconds * 1000;
            int seconds = (int)Math.Max(0,(deadline.Value - now + 999) / 1000);
            // A delayed query can cross two second boundaries. Keep the whole
            // countdown in chat without moving the deadline or repeating a tick.
            for (int tick = (countdown ?? (CountdownSeconds + 1)) - 1; tick >= seconds; tick--)
                Add("•",tick == 0 ? "Server open. Ready drivers are joining." : $"Ready drivers join in {tick}…");
            countdown = seconds;
            connected = Started ? drivers : null;
            return View();
        }
    }

    internal void SetEvent(LobbySetup next)
    {
        lock (gate)
        {
            if (deadline != null || !next.Valid) throw new IOException("Invalid event change.");
            if (setup != null)
            {
                foreach (var (id,guest) in guests) guests[id] = guest with { Ready=false };
                if (next.Series != setup.Series) Add("•","Series changed to " + next.Series);
                if (next.Car != setup.Car || next.CarLabel != setup.CarLabel) Add("•","Car changed to " + (next.CarLabel ?? next.Car));
                if (next.Track != setup.Track || next.TrackLabel != setup.TrackLabel) Add("•","Track changed to " + (next.TrackLabel ?? next.Track));
                if (next.Classes != setup.Classes) Add("•","Allowed classes changed to " + next.Classes);
                if (next.Offer != setup.Offer) Add("•",next.Offer == null ? "File sharing stopped." : "New event files available.");
                Add("•","Event changed. Check the car and track, then mark yourself ready again.");
            }
            setup = next with { Revision = (setup?.Revision ?? -1) + 1 };
        }
    }

    private LobbyView View() => new([host + "   · Host", .. guests.Values.Select(g => g.Name + (g.Ready ? "   · Ready" : ""))],
        messages.ToArray(),Started,Setup:setup,Countdown:countdown,Connected:connected,
        Ready:Started ? null : 1 + guests.Values.Count(g => g.Ready));

    internal LobbyView Apply(LobbyPoll poll, IPAddress source, long now)
    {
        lock (gate)
        {
            Expire(now);
            LobbyView Reject(string reason) => new([],[],Started,reason);
            if (poll.Member == Guid.Empty || !Multiplayer.ValidName(poll.Name) ||
                poll.Text != "" && (!Plain(poll.Text,160) || poll.Message == Guid.Empty))
                return Reject("Check your name and message.");
            guests.TryGetValue(poll.Member,out var previous);
            if (previous != null && (previous.Name != poll.Name || !previous.Source.Equals(source)))
                return Reject("Rejoin the lobby.");
            if (poll.Leave) { guests.Remove(poll.Member); return new([],[],Started); }
            if (previous == null)
            {
                if (guests.Count >= seats - 1) return Reject("The lobby is full.");
                if (host.Equals(poll.Name,StringComparison.OrdinalIgnoreCase) ||
                    guests.Values.Any(g => g.Name.Equals(poll.Name,StringComparison.OrdinalIgnoreCase)))
                    return Reject("That player name is in use. Choose another.");
            }
            // A poll sent before the change cannot make a driver ready for a new event.
            var ready = !Started && poll.Ready && poll.Revision == (setup?.Revision ?? 0);
            var guest = new Guest(poll.Name,source,ready,now,previous?.Sent ?? 0,previous?.Last ?? Guid.Empty);
            if (poll.Text != "" && guest.Last != poll.Message)
            {
                if (guest.Last != Guid.Empty && now - guest.Sent < 1000) return Reject("Please wait a moment before sending again.");
                Add(guest.Name,poll.Text);
                guest = guest with { Sent=now, Last=poll.Message };
            }
            if (Started && poll.QueryReply.HasValue && !LanLobby.Local(source) && remote != true) remote = poll.QueryReply;
            guests[poll.Member] = guest;
            return View();
        }
    }

    internal static async Task Write<T>(Stream stream, T value, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        var header = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(header,checked((ushort)bytes.Length));
        await stream.WriteAsync(header,token).ConfigureAwait(false);
        await stream.WriteAsync(bytes,token).ConfigureAwait(false);
    }

    internal static async Task<T> Read<T>(Stream stream, int limit, CancellationToken token) where T:class
    {
        var header = new byte[2];
        await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadUInt16BigEndian(header);
        if (size == 0 || size > limit) throw new IOException("Invalid lobby data.");
        var payload = new byte[size];
        await stream.ReadExactlyAsync(payload,token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(payload) ?? throw new IOException("Empty lobby data.");
    }
}
