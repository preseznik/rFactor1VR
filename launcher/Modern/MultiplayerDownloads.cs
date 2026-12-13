namespace RFactor1VR.Modern;

using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Windows;

internal sealed partial class MultiplayerPage
{
    private readonly Tick share = Ui.Check("ShareEvent","Share this event’s cars and track with joining drivers");
    private readonly TextButton download = Ui.Button("Download event content…","DownloadEvent");
    private CancellationTokenSource? packing, downloading;
    private EventTransfer? transfer;

    private void BuildDownloads()
    {
        share.ToolTip = "Build a ZIP when hosting. Share only content you’re allowed to redistribute.";
        download.Click += async (_,_) => await DownloadEvent();
        joinPanel.Add(Ui.Row(download));
        UpdateOffer(null);
    }

    private void UpdateOffer(LanEntry? entry)
    {
        Ui.Shown(download,entry?.Room.Offer != null);
        if (entry?.Room.Offer is { } offer)
            download.Text = $"Download event content ({offer.Bytes/1048576d:0.0} MB)…";
    }

    private static bool ContentError(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException
        or ArgumentException or HttpRequestException or SocketException or AuthenticationException
        or CryptographicException or System.Text.Json.JsonException or OperationCanceledException;

    private static bool Confirm(string message) => MessageBox.Show(message,"Multiplayer content",
        MessageBoxButton.YesNo, MessageBoxImage.Question,MessageBoxResult.No) == MessageBoxResult.Yes;

    private async Task HostWithContent(bool vr)
    {
        using var request = new CancellationTokenSource();
        packing = request;
        var zip = Path.Combine(Path.GetTempPath(),$"rf1vr-{Guid.NewGuid():N}.zip");
        bool owned = false;
        try
        {
            var lobby = ReadLobby();
            var ad = Advertisement(lobby);
            var drive = Selection;
            var series = lobby.Round?.Series ?? drive.Series;
            var layout = lobby.Round?.Track ?? drive.Track;
            if (EventRoot is not { } root || series == null || layout == null || ad.CarFilter == null)
                throw new IOException("Choose a series, track and car on Quick drive.");
            var cars = Eligible(series,ad.CarFilter).ToArray();
            var password = roomPassword.Password;
            bool online = publish.Checked;
            roomInfo.Text = "Checking the event files…";
            var token = request.Token;
            using var mounts = new EventMounts(root);
            string[] paths;
            if (openPages is { } open)
            {
                var group = open.LobbySeries(series);
                var track = group?.Tracks.FirstOrDefault(t => t.Id == layout && t.Mount == (lobby.Round?.Mount ?? open.LobbyLayout?.Mount));
                if (group == null || track == null) throw new IOException("Read content to locate the selected Open-rFactor layout.");
                paths = await Task.Run(() => EventPack.SelectOpen(root,group,track,cars,mounts,token),token);
            }
            else
            {
                var db = catalog();
                if (db?.FindMod(series) is not { } mod || db.FindTrack(layout) is not { } track)
                    throw new IOException("Read content to locate the selected series and layout.");
                paths = await Task.Run(() => EventPack.SelectFiles(root,mod.Path,track.ScnPath,track.GdbPath,cars.Select(c=>c.Id),null),token);
            }
            token.ThrowIfCancellationRequested();
            var audience = online ? "Internet and LAN" : "LAN";
            if (!Confirm($"Share {paths.Length} files for {series}, {ad.Track} and {cars.Length} cars on the {audience}?\n\n" +
                $"Drivers can download the ZIP on TCP {ad.Port+1} while you host. " +
                (ad.Locked ? "The server password is required." : "Any driver who can see this event can request the ZIP.") +
                "\n\nOnly share content you have permission to redistribute.")) return;
            roomInfo.Text = "Building the event ZIP…";
            await Task.Run(() => EventPack.Write(root,ad.Series,paths,zip,token,mounts),token);
            token.ThrowIfCancellationRequested();
            var existing = transfer;
            var service = await Task.Run(() => {
                if (existing == null) return new EventTransfer(zip,ad.Port+1,password,online);
                existing.Attach(zip,password);
                return existing;
            },token);
            owned = true;
            if (token.IsCancellationRequested || EventRoot != root || roomPassword.Password != password || online != publish.Checked || !share.Checked)
            {
                service.Dispose();
                if (existing != null && existing == transfer) EndLobby();
                if (!token.IsCancellationRequested) roomInfo.Text = "Sharing settings changed. Start hosting again.";
                return;
            }
            transfer = service;
            StartLobby(vr,null,ad);
            if (!InSession) { service.Dispose(); transfer = null; if (existing != null) EndLobby(); }
        }
        catch (Exception e) when (ContentError(e))
        {
            if (!request.IsCancellationRequested) roomInfo.Text = $"Could not share the event. {e.Message}";
        }
        finally
        {
            packing = null;
            if (!owned) DeleteZip(zip);
        }
    }

    private static void DeleteZip(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private async Task DownloadEvent()
    {
        if (downloading != null || joining != null || InSession || hosting ||
            chosenRoom is not { Room.Offer: { } offer } entry || EventRoot is not { } root) return;
        var room = entry.Room;
        if (room.Vulkan != OpenSelected) { roomInfo.Text = "Choose the server’s engine before downloading."; return; }
        if (room.Locked && roomPassword.Password.Length == 0) { roomInfo.Text = "Enter the server password first."; return; }
        if (!Confirm($"Download {offer.Bytes/1048576d:0.0} MB directly from “{room.Name}”?\n\n" +
            $"{room.Series} · {room.Track} · {room.CarFilter}\nOnly download mods from a host you trust. You’ll be asked again before installation.")) return;
        using var request = new CancellationTokenSource();
        downloading = request;
        var token = request.Token;
        download.IsEnabled = false;
        var zip = Path.Combine(Path.GetTempPath(),$"event-{Guid.NewGuid():N}.zip");
        ModArchivePlan? plan = null;
        try
        {
            var password = roomPassword.Password;
            var address = entry.Source;
            int port = room.Port;
            if (entry.Internet)
            {
                var target = await InternetRooms.Resolve(room.Id,token);
                var local = await LanLobby.FindHost(room,target,token);
                address = local?.Source ?? IPAddress.Parse(target.Address);
                port = target.Port;
            }
            token.ThrowIfCancellationRequested();
            roomInfo.Text = $"Downloading event content on TCP {port+1}…";
            await EventTransfer.Receive(offer,address!,port+1,password,zip,token);
            roomInfo.Text = "Checking the ZIP and comparing installed files…";
            plan = await Task.Run(() => ModArchiveInstaller.Inspect(zip,Path.GetTempPath(),EventPack.Limits),token);
            var preview = await Task.Run(() => EventPack.Review(plan,root,room),token);
            token.ThrowIfCancellationRequested();
            if (room.Vulkan ? File.Exists(EventPack.OpenPackage(root,plan)) : preview.NewCount == 0)
            { roomInfo.Text = "Already installed. Check the package is enabled in Mods and refresh content."; return; }
            var paths = string.Join("\n",preview.Files.Where(f => room.Vulkan || f.Change == ModFileChange.New).Select(f => f.TargetPath).Take(6));
            var question = room.Vulkan
                ? $"Install {plan.Files.Count} files as an Open-rFactor mod?\n{EventPack.OpenPackage(root,plan)}\n\n{paths}\n\nYou can disable this ZIP in Mods."
                : $"Install {preview.NewCount} new files into {root}?\n\n{paths}\n\nExisting files will be left alone. You can uninstall this package from Mods.";
            if (!Confirm(question)) return;
            token.ThrowIfCancellationRequested();
            if (EventRoot != root || room.Vulkan != OpenSelected || InSession || openPages?.Busy == true || Installations.IsRunning(root) || GameSession.Pending(root))
                throw new IOException("Return to the same installation and close rFactor before installing.");
            roomInfo.Text = "Installing event files…";
            if (room.Vulkan)
                await Task.Run(() => EventPack.InstallOpen(plan,root,room,token),token);
            else
                await Task.Run(() => ModArchiveInstaller.Install(plan,root,ModSites.ReceiptsFolder(root),newFilesOnly:true),token);
            if (EventRoot == root && room.Vulkan == OpenSelected)
            {
                if (openPages is { } open) { open.Install.ForgetCatalog(); open.Refresh(); }
                else rescan();
                roomInfo.Text = "Event files installed. Wait for the content scan, then select the server and join.";
            }
        }
        catch (Exception e) when (ContentError(e))
        {
            if (!token.IsCancellationRequested) roomInfo.Text = "Event download or install failed. " + e.Message;
        }
        finally
        {
            downloading = null;
            download.IsEnabled = true;
            DeleteZip(zip);
            if (plan != null) try { ModArchiveInstaller.DeleteStaging(plan); } catch (Exception e) when (ContentError(e)) { }
        }
    }
}
