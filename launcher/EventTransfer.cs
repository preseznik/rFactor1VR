using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace RFactor1VR;

internal sealed record EventOffer(long Bytes, string Sha256, string Certificate)
{
    internal bool Valid => Bytes > 0 && Bytes <= EventPack.Limits.MaxTotalBytes &&
        Hash(Sha256) && Hash(Certificate);
    private static bool Hash(string value) => value is {Length:64} && value.All(char.IsAsciiHexDigit);
}

// One read-only ZIP and an optional waiting lobby on a single listener.
// Pin the per-event TLS certificate advertised by the selected server.
internal sealed class EventTransfer : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly TcpListener listener;
    private readonly X509Certificate2 certificate;
    private sealed record Pack(string Path, EventOffer Offer, byte[] Proof);
    private volatile Pack? pack;
    private readonly byte[]? lobbyProof;
    private readonly LobbyBoard? board;
    private readonly bool internet;
    private readonly Task serving;
    internal EventOffer? Offer => pack?.Offer;
    internal string Pin { get; }
    internal int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    private static byte[] Proof(EventOffer offer, string password) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"rf1vr-pack/1\n{offer.Certificate}\n{offer.Sha256}\n{password}"));

    private static byte[] ChatProof(string pin, string password) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"rf1vr-chat/1\n{pin}\n{password}"));

    internal sealed record Prepared(string Path, EventOffer Offer);
    internal Prepared Prepare(string zip)
    {
        var offer = new EventOffer(new FileInfo(zip).Length,SafeFiles.Sha256(zip),Pin);
        if (!offer.Valid) throw new IOException("Event ZIP exceeds the sharing limit.");
        return new(zip,offer);
    }

    internal void Attach(string zip, string password) => Replace(Prepare(zip),password);

    // Hash the new ZIP off the UI thread, then swap only after the host confirms
    // and the selection is committed. Downloads already open keep their file handle.
    internal void Replace(Prepared? next, string password)
    {
        Pack? old;
        lock (stop)
        {
            stop.Token.ThrowIfCancellationRequested();
            old = pack;
            pack = next == null ? null : new(next.Path,next.Offer,Proof(next.Offer,password));
        }
        Retire(old);
    }

    private static void Retire(Pack? old)
    {
        if (old == null) return;
        CryptographicOperations.ZeroMemory(old.Proof);
        try { File.Delete(old.Path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal EventTransfer(string? zip, int port, string password, bool internet, IPAddress? bind = null, LobbyBoard? lobby = null)
    {
        board = lobby;
        this.internet = internet;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=rFactor1VR",key,HashAlgorithmName.SHA256);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        // Windows Schannel needs a key container for a server certificate.
        var pfx = generated.Export(X509ContentType.Pfx);
        try { certificate = X509CertificateLoader.LoadPkcs12(pfx,null,X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
        listener = new TcpListener(bind ?? IPAddress.Any,port);
        try
        {
            Pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
            if (lobby != null) lobbyProof = ChatProof(Pin,password);
            if (zip != null) Attach(zip,password);
            listener.Start(4);
            serving = Serve(stop.Token);
        }
        catch { certificate.Dispose(); listener.Stop(); throw; }
    }

    private static bool TransferError(Exception e) => e is IOException or SocketException or AuthenticationException
        or OperationCanceledException or ObjectDisposedException or CryptographicException or System.Text.Json.JsonException;

    private async Task Serve(CancellationToken cancel)
    {
        // Bound concurrent handshakes, and keep chat available during the two downloads.
        using var downloads = new SemaphoreSlim(2);
        async Task StreamOne()
        {
            while (!cancel.IsCancellationRequested)
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync(cancel).ConfigureAwait(false);
                    if (client.Client.RemoteEndPoint is not IPEndPoint peer || !internet && !LanLobby.Local(peer.Address)) continue;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    timeout.CancelAfter(TimeSpan.FromSeconds(8));
                    using var tls = new SslStream(client.GetStream());
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate=certificate },
                        timeout.Token).ConfigureAwait(false);
                    var supplied = new byte[32];
                    await tls.ReadExactlyAsync(supplied,timeout.Token).ConfigureAwait(false);
                    if (board != null && CryptographicOperations.FixedTimeEquals(lobbyProof!,supplied))
                    {
                        var poll = await LobbyBoard.Read<LobbyPoll>(tls,1536,timeout.Token).ConfigureAwait(false);
                        var view = board.Apply(poll,peer.Address,Environment.TickCount64);
                        await LobbyBoard.Write(tls,view,timeout.Token).ConfigureAwait(false);
                        continue;
                    }
                    if (!downloads.Wait(0)) continue;
                    try
                    {
                        FileStream file;
                        lock (stop)
                        {
                            if (pack is not { } current || !CryptographicOperations.FixedTimeEquals(current.Proof,supplied)) continue;
                            file = File.Open(current.Path,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete);
                        }
                        using var input = file;
                        timeout.CancelAfter(TimeSpan.FromMinutes(20));
                        await input.CopyToAsync(tls,timeout.Token).ConfigureAwait(false);
                    }
                    finally { downloads.Release(); }
                }
                catch (Exception e) when (TransferError(e)) { if (cancel.IsCancellationRequested) break; }
            }
        }
        try { await Task.WhenAll(Enumerable.Range(0,board == null ? 2 : 8).Select(_ => StreamOne())).ConfigureAwait(false); }
        finally
        {
            certificate.Dispose();
            if (lobbyProof != null) CryptographicOperations.ZeroMemory(lobbyProof);
            Retire(pack);
        }
    }

    internal static async Task<LobbyView> Chat(string pin, IPAddress host, int port, string password, LobbyPoll poll, CancellationToken cancel)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(host,port,timeout.Token).ConfigureAwait(false);
        using var tls = new SslStream(client.GetStream(),false,(_,cert,_,_) =>
            cert?.GetCertHashString(HashAlgorithmName.SHA256) == pin);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost="rFactor1VR" },timeout.Token).ConfigureAwait(false);
        await tls.WriteAsync(ChatProof(pin,password),timeout.Token).ConfigureAwait(false);
        await LobbyBoard.Write(tls,poll,timeout.Token).ConfigureAwait(false);
        var view = await LobbyBoard.Read<LobbyView>(tls,32768,timeout.Token).ConfigureAwait(false);
        if (!view.Valid) throw new IOException("Invalid lobby response.");
        return view;
    }

    internal static async Task Receive(EventOffer offer, IPAddress host, int port, string password, string zip, CancellationToken cancel)
    {
        if (!offer.Valid) throw new IOException("Invalid event package.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(host,port,timeout.Token).ConfigureAwait(false);
        using var tls = new SslStream(client.GetStream(),false,(_,cert,_,_) =>
            cert?.GetCertHashString(HashAlgorithmName.SHA256) == offer.Certificate);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost="rFactor1VR" },timeout.Token).ConfigureAwait(false);
        await tls.WriteAsync(Proof(offer,password),timeout.Token).ConfigureAwait(false);
        timeout.CancelAfter(TimeSpan.FromMinutes(20));
        using var output = new FileStream(zip,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long left = offer.Bytes;
        while (left > 0)
        {
            int read = await tls.ReadAsync(buffer.AsMemory(0,(int)Math.Min(left,buffer.Length)),timeout.Token).ConfigureAwait(false);
            if (read == 0) throw new IOException("Transfer stopped. Check the server password and try again.");
            hash.AppendData(buffer,0,read);
            await output.WriteAsync(buffer.AsMemory(0,read),timeout.Token).ConfigureAwait(false);
            left -= read;
        }
        if (Convert.ToHexString(hash.GetHashAndReset()) != offer.Sha256)
            throw new IOException("ZIP checksum mismatch. No files installed.");
    }

    public void Dispose()
    {
        lock (stop) stop.Cancel();
        listener.Stop();
    }
}
