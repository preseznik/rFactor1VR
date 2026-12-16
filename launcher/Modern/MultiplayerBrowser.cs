namespace RFactor1VR.Modern;

using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

internal sealed partial class MultiplayerPage
{
    private readonly Tick publish = Ui.Check("PublishRoom", "List this host on the Internet");
    private readonly TextBlock publicStatus = Ui.Hint("");
    private readonly TextBox search = new TextBox { Width = 235, MaxLength = 96 }.Named("ServerSearch");
    private readonly ComboBox engineFilter = Ui.Combo("ServerEngine"), modeFilter = Ui.Combo("ServerMode"),
        accessFilter = Ui.Combo("ServerAccess"), weatherFilter = Ui.Combo("ServerWeather");
    private readonly Tick compatible = Ui.Check("InstalledContent", "Installed on selected engine");
    private LanEntry[] publicList = [], localList = [];
    private InternetRooms? publisher;
    private CancellationTokenSource? browsing, joining;
    private LanRoom? publicRoom;
    private const string EdgeTip = "Internet ping measures the host’s round trip to Cloudflare. Your ping to the game server may be very different.";
    private const string LanTip = "LAN ping measures the round trip from your launcher to the host’s launcher.";
    private const string RegionTip = "Approximate host region based on the Internet connection. A VPN can change it.";

    private void ChangeEngine(bool vulkan)
    {
        if (OpenSelected == vulkan || SwitchingEngine || InSession) return;
        SwitchingEngine = true;
        try
        {
            roomPassword.Clear();
            switchEngine(vulkan);
            ShowMultiplayer();
        }
        finally { SwitchingEngine = false; }
    }

    private enum Source { Both, Internet, LAN }
    private Source source;
    private readonly TextBlock found = Ui.Hint("").Named("ServerCount");
    private readonly TextBlock browserError = Ui.Hint("");
    private readonly TextBlock emptyList = Ui.Hint("Choose Refresh to find servers.");
    private LanLobby? discovery;
    private long nextLan, nextBrowse, followChangeUntil;
    private bool searched;

    private void BuildBrowser()
    {
        // Keep the sortable list's existing selection and keyboard handling.
        var columns = ((GridView)lanRooms.View).Columns;
        var widths = columns.Select(c => c.Width).ToArray();
        lanRooms.Loaded += (_,_) => {
            foreach (var i in new[]{0,1,2,3,5})
            {
                if (columns[i].CellTemplate != null || lanRooms.TryFindResource("ServerCell"+i) is not DataTemplate cell) continue;
                columns[i].DisplayMemberBinding = null;
                columns[i].CellTemplate = cell;
            }
        };
        lanRooms.SizeChanged += (_, e) => {
            var available = Math.Max(660,e.NewSize.Width - 20);
            var fixedWidth = widths.Skip(4).Sum();
            for (int i=0;i<4;i++) columns[i].Width = Math.Floor((available-fixedWidth)*widths[i]/widths.Take(4).Sum());
        };
        ((GridViewColumnHeader)columns[4].Header).ToolTip = "Human drivers / capacity. A waiting lobby shows ready drivers.";
        ((GridViewColumnHeader)columns[^1].Header).ToolTip = EdgeTip + "\n" + LanTip;
        var toolbar = Ui.Row();
        foreach (var filter in Enum.GetValues<Source>())
        {
            var choice = new RadioButton { Content=Ui.Text(filter.ToString()),GroupName="MultiplayerSource",
                IsChecked=filter==source }.Named("Source"+filter);
            choice.SetResourceReference(FrameworkElement.StyleProperty,"Segment");
            choice.Checked += (_,_) => {
                source = filter;
                if (source == Source.LAN && chatting == null) { browsing?.Cancel(); browsing=null; }
                if (source == Source.Internet) { discovery?.Dispose(); discovery=null; }
                LobbyAction(RefreshRows);
                if (searched) RefreshBrowser();
            };
            toolbar.Children.Add(choice);
        }
        var refresh = Ui.Button("Refresh","RefreshServers");
        refresh.Click += (_,_) => RefreshBrowser();
        refresh.Margin = new Thickness(5,0,10,5);
        toolbar.Children.Add(refresh);
        var prompt = Ui.Hint("Server, series or track");
        prompt.Margin = new Thickness(10,0,0,0);
        prompt.IsHitTestVisible = false;
        prompt.VerticalAlignment = VerticalAlignment.Center;
        var box = new Grid { Margin=new Thickness(0,0,10,5) };
        box.Children.Add(search);
        box.Children.Add(prompt);
        search.ToolTip = prompt.Text;
        toolbar.Children.Add(box);
        var sort = Ui.Combo("ServerSort");
        sort.ItemsSource = new[] { "Sort by…", "Series", "Weather", "Access", "Region" };
        sort.SelectedIndex = 0;
        sort.MinWidth = 115;
        var filters = Ui.Row(modeFilter,accessFilter,weatherFilter,sort,compatible);
        sort.SelectionChanged += (_,_) => {
            if (sort.SelectedIndex <= 0) return;
            lanRooms.SortBy(sort.SelectedIndex+6,false);
            sort.SelectedIndex=0;
        };
        void Filter(ComboBox box, params string[] choices)
        {
            box.ItemsSource = choices;
            box.SelectedIndex = 0;
            box.MinWidth = 120;
            box.Margin = new Thickness(0,0,8,5);
            box.SelectionChanged += (_,_) => LobbyAction(RefreshRows);
        }
        Filter(engineFilter, "Both engines", "32-bit", "64-bit");
        Filter(modeFilter, "All events", "Weekend", "Track day", "Co-op");
        Filter(accessFilter, "Any access", "Open", "Password");
        Filter(weatherFilter, "All weather", "Sunny", "Overcast", "Rain", "Monsoon", "Variable");
        search.TextChanged += (_, _) => { Ui.Shown(prompt,search.Text.Length == 0); LobbyAction(RefreshRows); };
        compatible.CheckedChanged += (_, _) => LobbyAction(RefreshRows);
        toolbar.Children.Add(engineFilter);
        var toggle = Ui.Button("Filters","MoreServerFilters");
        toggle.Click += (_,_) => Ui.Shown(filters,!Ui.IsShown(filters));
        toolbar.Children.Add(toggle);
        toolbar.SizeChanged += (_,e) => {
            double fixedWidth = toolbar.Children.OfType<FrameworkElement>().Where(c=>c!=box).Sum(c=>c.DesiredSize.Width);
            search.Width = Math.Max(165,Math.Floor(e.NewSize.Width-fixedWidth-box.Margin.Right-1));
        };
        var reset = Link("Reset","ResetServerFilters");
        reset.Click += (_,_) => {
            search.Clear();
            engineFilter.SelectedIndex = modeFilter.SelectedIndex = accessFilter.SelectedIndex = weatherFilter.SelectedIndex = 0;
            compatible.Checked=false;
        };
        filters.Children.Add(reset);
        joinPanel.Add(toolbar);
        joinPanel.Add(filters);
        Ui.Shown(filters,false);
        joinPanel.Add(browserError);
        Ui.Shown(browserError,false);
        var results = new Grid();
        results.Children.Add(lanRooms);
        emptyList.VerticalAlignment=VerticalAlignment.Center;
        emptyList.HorizontalAlignment=HorizontalAlignment.Center;
        emptyList.IsHitTestVisible=false;
        results.Children.Add(emptyList);
        lanRooms.SelectionChanged += (_,_) => Ui.Shown(emptyList,lanRooms.Items.Count==0);
        joinPanel.Add(results);
        var direct = Link("Direct IP…","DirectConnect");
        var saved = Link("Favourites…","ShowFavourites");
        var links = new DockPanel { Margin=new Thickness(0,8,0,6) };
        foreach (var link in new[] {saved,direct})
        {
            DockPanel.SetDock(link,Dock.Right);
            links.Children.Add(link);
            link.Click += (_,_) => {
                if (BrowsingWhileHosting || chatting != null || downloading != null)
                {
                    roomInfo.Text = downloading != null ? "Wait for the download to finish." : "Close or leave the lobby first.";
                    return;
                }
                Ui.Shown(directPanel,true);
                lanRooms.SelectedIndex=-1;
                UpdatePreview();
                ActionChanged?.Invoke(MultiplayerAction);
                if (link==saved) favourites.Focus(); else roomAddress.Focus();
                directPanel.BringIntoView();
            };
        }
        found.VerticalAlignment = VerticalAlignment.Center;
        links.Children.Add(found);
        joinPanel.Add(links);
        joinPanel.Add(directPanel);
        var close = Link("Back to servers","CloseDirect");
        close.Click += (_,_) => {
            roomAddress.Clear();
            roomPassword.Clear();
            Ui.Shown(picker,false);
            Ui.Shown(directPanel,false);
            UpdatePreview();
        };
        directPanel.Add(close);
        directPanel.Add(Ui.Hint("Engine"));
        Ui.Shown(directPanel,false);
    }

    // Display local names where available, keeping the advertised IDs for
    // compatibility checks, searching and copied server information.
    private (string Series, string Track) ServerLabels(LanRoom room)
    {
        string series = room.Series+".rfm";
        if (room.Vulkan && openPages?.LobbySeries(series) is { } group)
            return (group.ToString(),group.Tracks.FirstOrDefault(t=>LanRoom.ContentId(t.Id)==room.Track)?.ToString() ?? room.Track);
        if (!room.Vulkan && catalog()?.FindMod(series) is { } mod)
        {
            var track = mod.Tracks.FirstOrDefault(t=>LanRoom.ContentId(t.ScnPath)==room.Track);
            return (mod.Name,track == null ? room.Track : ModCatalog.FirstNonEmpty(track.TrackName,track.EventName,room.Track));
        }
        return (room.Series,room.Track);
    }

    private ListRow ServerRow(LanEntry item)
    {
        var r = item.Room;
        var labels = ServerLabels(r);
        int? ping = item.Internet ? r.EdgePing : item.Ping;
        string origin = item.Internet ? "Internet" + (r.Region == null ? "" : " · "+r.Region) : "LAN";
        var state = !r.Started ? "Lobby" : r.Connected==r.Seats ? "Full" : "Open";
        var row = ListRow.Of(item,(r.Name,null),(labels.Track,null),(r.Vulkan ? "64-bit" : "32-bit",r.Version),
            (item.Native ? r.Weekend : r.Mode,null),(r.Slots,r.Occupied),(state,null),(ping.HasValue ? $"{ping} ms" : "—",ping),
            (labels.Series,null),(item.Native ? "—" : roomWeather.Items[r.Weather].ToString()!,null),(r.Locked ? "Password" : "Open",null),
            (origin+(r.Locked ? " · Password" : ""),origin),(r.Vulkan ? "Vulkan" : "Direct3D 9",null));
        row.Tip = (item.Internet ? $"{EdgeTip}\n{RegionTip}" : $"{LanTip}\n{item.Address}") +
            $"\n{r.Name} · {r.Version} · {r.Drivers}\n{r.Series} · {r.Track} · {r.Weekend}";
        return row;
    }

    private void StopBrowsing()
    {
        browsing?.Cancel();
        browsing = null;
        discovery?.Dispose();
        discovery = null;
        publicList = localList = [];
        searched = false;
        Ui.Shown(browserError,false);
        found.Text = "";
        emptyList.Text = "Choose Refresh to find servers.";
        Ui.Shown(emptyList,true);
        updatingRooms = true;
        lanRooms.Fill([]);
        updatingRooms = false;
    }

    private void SearchLan()
    {
        try
        {
            discovery ??= new LanLobby();
            discovery.Search(readyForRoom && !inChat && chosenRoom is {Internet:false} ? chosenRoom : null);
            nextLan = Environment.TickCount64 + 2000;
        }
        catch (SocketException e)
        {
            discovery?.Dispose();
            discovery = null;
            localList = [];
            RefreshRows();
            BrowserWarning("LAN unavailable. "+e.Message);
        }
    }

    private void BrowserWarning(string message)
    {
        browserError.Text = message;
        Ui.Shown(browserError,true);
    }

    private void RefreshBrowser()
    {
        searched=true;
        lobbyTimer.Start();
        Ui.Shown(browserError,false);
        if (source!=Source.Internet) SearchLan();
        if (source!=Source.LAN) _=RefreshInternet();
        else LobbyAction(RefreshRows);
    }

    private void FollowListingChange()
    {
        // The TLS poll can beat the host's directory update. Recheck briefly
        // without resolving an address or spending a second join request.
        nextBrowse = 0;
        followChangeUntil = Environment.TickCount64 + 6000;
    }

    private void PollBrowser()
    {
        if (discovery != null)
        {
            try { discovery.Poll(); }
            catch (SocketException e)
            {
                discovery.Dispose();
                discovery=null;
                localList = [];
                RefreshRows();
                BrowserWarning("LAN unavailable. "+e.Message);
            }
            if (discovery != null && Environment.TickCount64 >= nextLan)
            {
                localList = discovery.Entries.ToArray();
                SearchLan();
                RefreshRows();
            }
        }
        if (searched && (source != Source.LAN || inChat && chosenRoom is { Internet:true }) &&
            Environment.TickCount64 >= nextBrowse && browsing == null)
            _ = RefreshInternet(waiting:true);
    }

    internal void ServersForTest(params LanEntry[] entries)
    {
        localList = entries.Where(e=>!e.Internet).ToArray();
        UpdateInternet(entries.Where(e=>e.Internet).ToArray());
    }

    private bool Matches(LanEntry item)
    {
        var r = item.Room;
        if (engineFilter.SelectedIndex > 0 && r.Vulkan != (engineFilter.SelectedIndex == 2) ||
            modeFilter.SelectedIndex > 0 && (item.Native || (string)modeFilter.SelectedItem != r.Mode) ||
            accessFilter.SelectedIndex > 0 && r.Locked != (accessFilter.SelectedIndex == 2) ||
            weatherFilter.SelectedIndex > 0 && (item.Native || r.Weather != weatherFilter.SelectedIndex - 1)) return false;
        var query = search.Text.Trim();
        if (query.Length > 0 && !$"{r.Name} {r.Series} {r.Track}".Contains(query,StringComparison.OrdinalIgnoreCase))
        {
            var labels = ServerLabels(r);
            if (!$"{labels.Series} {labels.Track}".Contains(query,StringComparison.OrdinalIgnoreCase)) return false;
        }
        if (!compatible.Checked) return true;
        if (r.Vulkan != OpenSelected) return false;
        try { CheckRoom(item); return true; }
        catch (IOException) { return false; }
    }

    private async Task RefreshInternet(bool waiting = false)
    {
        if (!waiting)
        {
            browsing?.Cancel();
            found.Text = "Reading Internet servers…";
        }
        using var request = new CancellationTokenSource();
        browsing = request;
        try
        {
            var entries = await InternetRooms.Browse(request.Token);
            if (request.IsCancellationRequested) return;
            LobbyAction(() => UpdateInternet(entries));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (!request.IsCancellationRequested)
            {
                LobbyAction(() => UpdateInternet([]));
                BrowserWarning("Internet list unavailable. LAN and Direct IP still work. " + e.Message);
            }
        }
        finally
        {
            if (browsing == request)
            {
                browsing = null;
                var now = Environment.TickCount64;
                nextBrowse = now + (now < followChangeUntil ? 2000 : 10000);
            }
        }
    }

    private void UpdateInternet(LanEntry[] entries)
    {
        publicList = entries;
        if (inChat && chosenRoom is { Internet:true, Room.Started:true } guest && ListedServer(guest) == null)
        {
            GuestServer(false);
            Signal(false);
        }
        else RefreshRows();
    }

    private LanRoom? ListedServer(LanEntry entry) => publicList.FirstOrDefault(e => e.Room.Id == entry.Room.Id &&
        e.Room.Started && e.Room.Engine == entry.Room.Engine && e.Room.Series == entry.Room.Series &&
        e.Room.Track == entry.Room.Track && e.Room.CarFilter == entry.Room.CarFilter &&
        (e.Room.LobbyCertificate == null || e.Room.LobbyCertificate == entry.Room.LobbyCertificate))?.Room;

    private void InvalidateInternet(LanEntry entry)
    {
        UpdateInternet(publicList.Where(e => e.Room.Id != entry.Room.Id).ToArray());
        _ = RefreshInternet();
    }

    private async Task JoinInternet(LanEntry entry, bool vr, bool automatic)
    {
        if (joining != null) return;
        using var request = new CancellationTokenSource();
        joining = request;
        ActionChanged?.Invoke(MultiplayerAction);
        roomInfo.Text = "Connecting to the selected room…";
        try
        {
            var target = await InternetRooms.Resolve(entry.Room.Id,request.Token);
            var local = await LanLobby.FindHost(entry.Room,target,request.Token);
            var endpoint = local?.Address ?? target.Endpoint;
            Trace(local != null ? "Internet join via LAN" : "Internet join via public address");
            if (RoomOccupancy.Supported(entry.Room))
            {
                var server = entry.Room with { Port=target.Port };
                var address = local?.Source ?? System.Net.IPAddress.Parse(target.Address);
                var token = request.Token;
                if (await RoomOccupancy.Read(server,address,token) == null &&
                    await RoomOccupancy.Read(server,address,token) == null)
                {
                    if (token.IsCancellationRequested) return;
                    Trace("Server query timed out twice");
                    string hint = target.LanId != null ?
                        "On the same network, choose LAN and Refresh or enter the host’s LAN IP and game port." :
                        "Ask the host to allow and forward both UDP ports.";
                    if (automatic || MessageBox.Show($"No reply to the server query on UDP {target.Port - 100}. The game also needs UDP {target.Port}.\n\n{hint}\n\nTry joining anyway?",
                        "Server reachability",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes)
                    {
                        if (request.IsCancellationRequested) return;
                        InvalidateInternet(entry);
                        roomInfo.Text = hint;
                        return;
                    }
                }
                else Trace("Server query replied");
            }
            if (!request.IsCancellationRequested && chosenRoom is { Internet:true, Room.Started:true } current &&
                current.Room.Id == entry.Room.Id && ListedServer(entry) is { } listed && listed.Connected != listed.Seats &&
                !hosting && !InSession && downloading == null)
                StartLobby(vr,endpoint,automatic);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (!request.IsCancellationRequested)
            {
                InvalidateInternet(entry);
                roomInfo.Text = e is HttpRequestException { StatusCode:System.Net.HttpStatusCode.NotFound }
                    ? "This server has stopped. Refreshing the list…"
                    : "Could not connect to this room. " + e.Message;
            }
        }
        finally
        {
            if (joining == request) { joining = null; ActionChanged?.Invoke(MultiplayerAction); }
        }
    }
}
