namespace RFactor1VR.Modern;

using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Windows;

internal sealed partial class MultiplayerPage
{
    private readonly Tick share = Ui.Check("ShareEvent","Share event files with guests");
    private readonly TextButton download = Ui.Button("Download event content…","DownloadEvent");
    private CancellationTokenSource? packing, downloading;
    private EventTransfer? transfer;

    private void BuildDownloads()
    {
        share.ToolTip = "Build a ZIP when opening the lobby or hosting. Share only content you’re allowed to redistribute.";
        download.Click += async (_,_) => await DownloadEvent();
        sidePanel.Add(download);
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

    // Build privately. The old event remains downloadable until every check and
    // both the host's selection and sharing confirmations have succeeded.
    private async Task<string?> BuildZip(string series, string layout, string? mount, LanRoom ad, CancellationToken token)
    {
        if (EventRoot is not { } root || ad.CarFilter == null) throw new IOException("Choose a series, car and track first.");
        var cars = Eligible(series,ad.CarFilter).ToArray();
        var online = publish.Checked;
        var password = roomPassword.Password;
        roomInfo.Text = "Checking the event files…";
        using var mounts = new EventMounts(root);
        string[] paths;
        if (openPages is { } open)
        {
            var group = open.LobbySeries(series);
            var track = group?.Tracks.FirstOrDefault(t => t.Id == layout && t.Mount == mount);
            if (group == null || track == null) throw new IOException("Read content to locate the selected Open-rFactor layout.");
            paths = await Task.Run(() => EventPack.SelectOpen(root,group,track,cars,mounts,token),token);
        }
        else
        {
            var db = catalog();
            if (db?.FindMod(series) is not { } mod || db.FindTrack(layout) is not { } track)
                throw new IOException("Read content to locate the selected series and layout.");
            paths = await Task.Run(() => EventPack.SelectFiles(root,mod.Path,track.ScnPath,track.GdbPath,cars.Select(c=>c.Id),null,token),token);
        }
        var bytes = await Task.Run(() => EventPack.Measure(root,paths,mounts,token),token);
        token.ThrowIfCancellationRequested();
        var audience = online ? "Internet and LAN" : "LAN";
        var menus = paths.Any(p=>p.StartsWith(@"UIData\",StringComparison.OrdinalIgnoreCase));
        if (!Confirm($"Share {paths.Length:N0} files ({bytes/1048576.0:N1} MB uncompressed) for {series}, {ad.Track} and {cars.Length} cars on the {audience}?\n\n" +
            (menus ? "The ZIP includes this series’ custom menus.\n\n" : "") +
            $"Drivers can download the ZIP on TCP {ad.Port+1} while you host. " +
            (ad.Locked ? "The server password is required." : "Any driver who can see this event can request the ZIP.") +
            "\n\nOnly share content you have permission to redistribute.")) return null;
        token.ThrowIfCancellationRequested();
        var zip = Path.Combine(Path.GetTempPath(),$"rf1vr-{Guid.NewGuid():N}.zip");
        try
        {
            roomInfo.Text = "Building the event ZIP…";
            await Task.Run(() => EventPack.Write(root,ad.Series,paths,zip,token,mounts),token);
            token.ThrowIfCancellationRequested();
            if (EventRoot != root || roomPassword.Password != password || online != publish.Checked)
                throw new IOException("Sharing settings changed. Confirm the event again.");
            return zip;
        }
        catch { DeleteZip(zip); throw; }
    }

    private async Task PrepareHost(bool openLobby, bool vr = false)
    {
        if (packing != null || InSession) return;
        using var request = new CancellationTokenSource();
        packing = request;
        ActionChanged?.Invoke(MultiplayerAction);
        string? zip = null;
        try
        {
            var lobby = ReadLobby();
            var ad = Advertisement(lobby);
            var drive = Selection;
            if (openLobby && (lobby.Port == LanLobby.DiscoveryPort || lobby.Port - 100 == LanLobby.DiscoveryPort))
                throw new IOException("The game or query port conflicts with LAN discovery. Choose another game port.");
            if (share.Checked)
            {
                zip = await BuildZip(lobby.Round?.Series ?? drive.Series!,lobby.Round?.Track ?? drive.Track!,
                    lobby.Round?.Mount ?? openPages?.LobbyLayout?.Mount,ad,request.Token);
                if (zip == null) { roomInfo.Text = "Sharing cancelled."; return; }
                request.Token.ThrowIfCancellationRequested();
            }
            var waiting = openLobby ? new LobbyBoard(lobby.PlayerName,lobby.Players) : null;
            var password = roomPassword.Password;
            var online = publish.Checked;
            var bind = MainForm.SelfTesting ? IPAddress.Loopback : null;
            var service = zip == null ? new EventTransfer(null,ad.Port+1,password,online,bind,waiting) :
                await Task.Run(() => new EventTransfer(zip,ad.Port+1,password,online,bind,waiting),request.Token);
            zip = null;
            if (request.IsCancellationRequested) { service.Dispose(); return; }
            if (service.Offer != null)
            {
                try
                {
                    if (!share.Checked || password != roomPassword.Password || online != publish.Checked || Selection != drive || ReadLobby() != lobby)
                        throw new IOException("Event settings changed. Confirm the event again.");
                }
                catch { service.Dispose(); throw; }
            }
            transfer = service;
            if (!openLobby)
            {
                StartLobby(vr,null,ad);
                if (!InSession) { service.Dispose(); transfer = null; }
                return;
            }
            board = waiting;
            var setup = EventDetails(ad,lobby.Round?.Car ?? drive.Car!,service.Offer);
            board!.SetEvent(setup);
            ad = ad with { LobbyCertificate=service.Pin };
            lan = new LanLobby(ad,MainForm.SelfTesting ? 0 : LanLobby.DiscoveryPort) { Board=board };
            Ui.Shown(waitingPanel,true);
            Signal(false);
            FocusLobby();
            chatInfo.Text = "Choose Host or Host in VR when everyone is ready.";
            Trace($"Lobby open {ad.Version} internet={online} chat TCP={ad.Port+1} classes={ad.CarFilter}");
            engine.IsEnabled = internetHost.IsEnabled = playerName.IsEnabled = false;
            lobbyTimer.Start();
            listRoom.Text = "Close lobby";
            hostPanel.IsEnabled = weekendPanel.IsEnabled = roomPassword.IsEnabled = false;
            if (online)
            {
                publicRoom = ad;
                Ui.Shown(publicStatus,true);
                publicStatus.Text = "Listing the waiting lobby…";
                PublishLobby(ad,1);
            }
            PollLobby();
        }
        catch (Exception e) when (ContentError(e))
        {
            if (request.IsCancellationRequested) return;
            if (board != null) EndLobby();
            roomInfo.Text = "Cannot prepare this event. " + e.Message;
        }
        finally
        {
            packing = null;
            ActionChanged?.Invoke(MultiplayerAction);
            if (zip != null) DeleteZip(zip);
        }
    }

    private static void DeleteZip(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private async Task DownloadEvent(bool waiting = false)
    {
        if (downloading != null || joining != null || InSession || hosting ||
            chosenRoom is not { } entry || EventRoot is not { } root) return;
        var setup = waiting ? joinedSetup : null;
        var peer = waiting ? lobbyPeer : null;
        if (waiting && (peer == null || !inChat || entry.Room.Started)) return;
        var room = waiting ? entry.Room with { Offer=setup?.Offer } : entry.Room;
        if (room.Offer is not { } offer) return;
        if (room.Vulkan != OpenSelected) { roomInfo.Text = "Choose the server’s engine before downloading."; return; }
        if (room.Locked && roomPassword.Password.Length == 0) { roomInfo.Text = "Enter the server password first."; return; }
        if (!Confirm($"Download {offer.Bytes/1048576d:0.0} MB directly from “{room.Name}”?\n\n" +
            $"{room.Series} · {room.Track} · {room.CarFilter}\nOnly download mods from a host you trust. You’ll be asked again before installation.")) return;
        if (waiting && (setup != joinedSetup || peer != lobbyPeer) || chosenRoom?.Room.Id != room.Id) return;
        using var request = new CancellationTokenSource();
        downloading = request;
        ActionChanged?.Invoke(MultiplayerAction);
        var token = request.Token;
        lobbyDownload.IsEnabled = download.IsEnabled = false;
        var zip = Path.Combine(Path.GetTempPath(),$"event-{Guid.NewGuid():N}.zip");
        ModArchivePlan? plan = null;
        try
        {
            var password = roomPassword.Password;
            var address = entry.Source;
            int port = room.Port;
            if (peer != null)
            {
                address = peer.Address;
                port = peer.Port-1;
            }
            else if (entry.Internet)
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
            if (plan.Files.Any(f=>f.TargetPath.StartsWith(@"UIData\",StringComparison.OrdinalIgnoreCase)))
                question += "\n\nIncludes custom menus for this series. The base game menus stay unchanged.";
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
                roomInfo.Text = waiting ? "Event installed. Waiting for the content scan…" :
                    "Event files installed. Wait for the content scan, then select the server and join.";
            }
        }
        catch (Exception e) when (ContentError(e))
        {
            if (!token.IsCancellationRequested) roomInfo.Text = "Event download or install failed. " + e.Message;
        }
        finally
        {
            downloading = null;
            ActionChanged?.Invoke(MultiplayerAction);
            lobbyDownload.IsEnabled = download.IsEnabled = true;
            DeleteZip(zip);
            if (plan != null) try { ModArchiveInstaller.DeleteStaging(plan); } catch (Exception e) when (ContentError(e)) { }
        }
    }
}
