using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace RFactor1VR;

// Only the launcher talks to the directory. All game packets go directly between players.
internal sealed class InternetRooms
{
    internal const string Endpoint = "https://rfactor1vr-directory.preseznik.workers.dev";
    private const string Rooms = "/v1/rooms";
    private static readonly HttpClient Client = new(new SocketsHttpHandler {
        AllowAutoRedirect = false, UseCookies = false,
        // Both games take IPv4 endpoints. The directory uses the request's source address.
        ConnectCallback = async (context, token) => {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try {
                await socket.ConnectAsync(context.DnsEndPoint, token);
                return new NetworkStream(socket, ownsSocket:true);
            } catch { socket.Dispose(); throw; }
        }
    }) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 512 * 1024 };

    private static readonly DirectorySession Shared = new(Client);
    internal sealed record Target(string Address, int Port, Guid? LanId = null)
    {
        internal string Endpoint => $"{Address}:{Port}";
    }
    private readonly string key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    private readonly int port;
    private readonly DirectorySession session;
    private readonly CancellationTokenSource stop = new();
    private Task? running;
    private LanRoom? latest;

    internal InternetRooms(int port, DirectorySession? client = null) { this.port = port; session = client ?? Shared; }

    internal static async Task<LanEntry[]> Browse(CancellationToken cancel, DirectorySession? client = null)
    {
        var data = await (client ?? Shared).Send(HttpMethod.Get,Rooms,cancel);
        var rows = JsonSerializer.Deserialize<LanRoom[]>(data) ?? [];
        return rows.Take(128).Where(r => r is { ValidSummary:true, Port:0 } &&
                (r.Started || r is { Ready:>0, Connected:null }))
            .Select(r => new LanEntry(r,null,0)).ToArray();
    }

    internal static async Task<Target> Resolve(Guid id, CancellationToken cancel, DirectorySession? client = null, bool waiting = false)
    {
        var data = await (client ?? Shared).Send(HttpMethod.Get,$"{Rooms}/{id:D}" + (waiting ? "/lobby" : ""),cancel);
        var target = JsonSerializer.Deserialize<Target>(data);
        if (target is not { Port: >=1125 and <=65526 } || !IPAddress.TryParse(target.Address,out var ip) ||
            ip.AddressFamily != AddressFamily.InterNetwork || ip.ToString() != target.Address || LanLobby.Local(ip) ||
            ip.GetAddressBytes()[0] is 0 or >=224 || ip.GetAddressBytes() is [100, >=64 and <=127, _, _])
            throw new HttpRequestException("Invalid Internet server address.");
        return target;
    }

    private Task Send(HttpMethod method, object data, CancellationToken token) =>
        session.Send(method, Rooms, token, JsonSerializer.Serialize(data), key);

    internal void Publish(LanRoom room, Action<string> status)
    {
        if (!room.Valid || room.Port != port || !room.Started && (room.Ready == 0 || room.Connected != null))
            throw new IOException("Invalid Internet listing.");
        latest = room;
        running ??= Maintain(status);
    }

    private async Task Maintain(Action<string> status)
    {
        while (!stop.IsCancellationRequested)
        {
            var room = latest!;
            var sent = false;
            try {
                await Send(HttpMethod.Put,room,stop.Token);
                sent = true;
                if (!stop.IsCancellationRequested && latest!.Started == room.Started) status(room.Started ?
                    "Server listed on the Internet." :
                    "Lobby listed on the Internet.");
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) {
                if (!stop.IsCancellationRequested) status("Internet listing failed. Retrying in ten seconds. " + e.Message);
            }
            // A stopped server or a new event must replace the old listing promptly.
            try {
                for (int i = 1; i <= 60; i++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1),stop.Token);
                    if (latest!.Started != room.Started || latest.Series != room.Series || latest.Track != room.Track ||
                        latest.CarFilter != room.CarFilter ||
                        i >= 10 && (!sent || latest.Connected != room.Connected || latest.Ready != room.Ready)) break;
                }
            }
            catch (OperationCanceledException) { break; }
        }
    }

    internal async Task Close()
    {
        stop.Cancel();
        if (running == null) return;
        await running;
        try { await Send(HttpMethod.Delete, new { Port = port },CancellationToken.None); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { } // Expires within three minutes.
    }
}
