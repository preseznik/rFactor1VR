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

// One read-only ZIP for this event. No file names, URLs or commands on the wire.
// Pin the per-event TLS certificate advertised by the selected server.
internal sealed class EventTransfer : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly TcpListener listener;
    private readonly X509Certificate2 certificate;
    private readonly string zip;
    private readonly byte[] proof;
    private readonly bool internet;
    private readonly Task serving;
    internal EventOffer Offer { get; }
    internal int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    private static byte[] Proof(EventOffer offer, string password) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"rf1vr-pack/1\n{offer.Certificate}\n{offer.Sha256}\n{password}"));

    internal EventTransfer(string zip, int port, string password, bool internet, IPAddress? bind = null)
    {
        this.zip = zip;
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
            Offer = new(new FileInfo(zip).Length,SafeFiles.Sha256(zip),certificate.GetCertHashString(HashAlgorithmName.SHA256));
            if (!Offer.Valid) throw new IOException("Event ZIP exceeds the sharing limit.");
            proof = Proof(Offer,password);
            listener.Start(4);
            serving = Serve(stop.Token);
        }
        catch { certificate.Dispose(); listener.Stop(); throw; }
    }

    private static bool TransferError(Exception e) => e is IOException or SocketException or AuthenticationException
        or OperationCanceledException or ObjectDisposedException or CryptographicException;

    private async Task Serve(CancellationToken cancel)
    {
        // Two independent streams, including their handshake, bound the host's I/O.
        async Task StreamOne()
        {
            while (!cancel.IsCancellationRequested)
            {
                try
                {
                    using var client = await listener.AcceptTcpClientAsync(cancel).ConfigureAwait(false);
                    if (!internet && (client.Client.RemoteEndPoint is not IPEndPoint peer || !LanLobby.Local(peer.Address))) continue;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    timeout.CancelAfter(TimeSpan.FromSeconds(8));
                    using var tls = new SslStream(client.GetStream());
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate=certificate },
                        timeout.Token).ConfigureAwait(false);
                    var supplied = new byte[32];
                    await tls.ReadExactlyAsync(supplied,timeout.Token).ConfigureAwait(false);
                    if (!CryptographicOperations.FixedTimeEquals(proof,supplied)) continue;
                    timeout.CancelAfter(TimeSpan.FromMinutes(20));
                    using var input = File.OpenRead(zip);
                    await input.CopyToAsync(tls,timeout.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (TransferError(e)) { if (cancel.IsCancellationRequested) break; }
            }
        }
        try { await Task.WhenAll(StreamOne(),StreamOne()).ConfigureAwait(false); }
        finally
        {
            certificate.Dispose();
            CryptographicOperations.ZeroMemory(proof);
            try { File.Delete(zip); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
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
        stop.Cancel();
        listener.Stop();
    }
}
