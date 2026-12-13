namespace RFactor1VR.Modern;

using System.Net.Http;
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
    private LanEntry[] publicList = [];
    private bool internet;
    private InternetRooms? publisher;
    private CancellationTokenSource? browsing, joining;
    private LanRoom? pendingRoom, publicRoom;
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

    private void BuildBrowser(TextButton browse)
    {
        var columns = ((GridView)lanRooms.View).Columns;
        var widths = columns.Select(c => c.Width).ToArray();
        double[] compactWidths = [128,105,72,76,108,70,78,78,66,70];
        var compact = false;
        lanRooms.SizeChanged += (_, e) => {
            var narrow = e.NewSize.Width < widths.Sum() + 20;
            if (narrow == compact) return;
            compact = narrow;
            for (int i = 0; i < columns.Count; i++)
                columns[i].Width = compact ? compactWidths[i] : widths[i];
        };
        ((GridViewColumnHeader)columns[5].Header).ToolTip = "Human drivers / capacity. Before a LAN launch this shows ready drivers. A dash means the count is unavailable.";
        ((GridViewColumnHeader)columns[^2].Header).ToolTip = RegionTip;
        ((GridViewColumnHeader)columns[^1].Header).ToolTip = EdgeTip + "\n" + LanTip;
        var online = Ui.Button("Refresh Internet", "SearchInternet");
        online.Click += async (_, _) => await RefreshInternet();
        joinPanel.Add(Ui.Row(online, browse));
        var filters = Ui.Row(engineFilter, modeFilter, accessFilter, weatherFilter);
        void Filter(ComboBox box, params string[] choices)
        {
            box.ItemsSource = choices;
            box.SelectedIndex = 0;
            box.MinWidth = 128;
            box.Margin = new Thickness(0,0,8,4);
            box.SelectionChanged += (_, _) => LobbyAction(RefreshRows);
        }
        Filter(engineFilter, "Both engines", "32-bit", "64-bit");
        Filter(modeFilter, "All events", "Weekend", "Track day", "Co-op");
        Filter(accessFilter, "Any access", "Open", "Password");
        Filter(weatherFilter, "All weather", "Sunny", "Overcast", "Rain", "Monsoon", "Variable");
        search.TextChanged += (_, _) => LobbyAction(RefreshRows);
        compatible.CheckedChanged += (_, _) => LobbyAction(RefreshRows);
        Field(joinPanel, "Room, series or track", Ui.Row(search, compatible));
        Field(joinPanel, "Filters", filters);
    }

    private ListRow ServerRow(LanEntry item)
    {
        var r = item.Room;
        int? ping = item.Internet ? r.EdgePing : item.Ping;
        var row = ListRow.Of(item,(r.Name,null),(r.Version,null),(!r.Started ? "Lobby" : item.Native ? r.Weekend : r.Mode,null),(r.Series,null),(r.Track,null),
            (r.Slots,r.Occupied),(item.Native ? "—" : roomWeather.Items[r.Weather].ToString()!,null),(r.Locked ? "Password" : "Open",null),
            (item.Internet ? r.Region ?? "—" : "LAN",null),(ping.HasValue ? $"{ping} ms" : "—",ping));
        row.Tip = (item.Internet ? $"{EdgeTip}\n{RegionTip}" : $"{LanTip}\n{item.Address}") +
            $"\n{r.Name} · {r.Version} · {r.Drivers}\n{r.Series} · {r.Track} · {r.Weekend}";
        return row;
    }

    private bool Matches(LanEntry item)
    {
        var r = item.Room;
        if (engineFilter.SelectedIndex > 0 && r.Vulkan != (engineFilter.SelectedIndex == 2) ||
            modeFilter.SelectedIndex > 0 && (item.Native || (string)modeFilter.SelectedItem != r.Mode) ||
            accessFilter.SelectedIndex > 0 && r.Locked != (accessFilter.SelectedIndex == 2) ||
            weatherFilter.SelectedIndex > 0 && (item.Native || r.Weather != weatherFilter.SelectedIndex - 1) ||
            !$"{r.Name} {r.Series} {r.Track}".Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)) return false;
        if (!compatible.Checked) return true;
        if (r.Vulkan != OpenSelected) return false;
        try { CheckRoom(item); return true; }
        catch (IOException) { return false; }
    }

    private async Task RefreshInternet(bool waiting = false)
    {
        if (!waiting)
        {
            EndLobby();
            internet = true;
            roomInfo.Text = "Reading Internet servers…";
        }
        using var request = new CancellationTokenSource();
        browsing = request;
        try
        {
            var entries = await InternetRooms.Browse(request.Token);
            if (request.IsCancellationRequested) return;
            publicList = entries;
            LobbyAction(RefreshRows);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (!request.IsCancellationRequested) roomInfo.Text = "Internet list unavailable. LAN and direct IP still work. " + e.Message;
        }
        finally { if (browsing == request) browsing = null; }
    }

    private async Task JoinInternet(LanEntry entry, bool vr)
    {
        if (joining != null) return;
        using var request = new CancellationTokenSource();
        joining = request;
        roomInfo.Text = "Connecting to the selected room…";
        try
        {
            var target = await InternetRooms.Resolve(entry.Room.Id,request.Token);
            var local = await LanLobby.FindHost(entry.Room,target,request.Token);
            var endpoint = local?.Address ?? target.Endpoint;
            Trace(local != null ? "Internet join via LAN" : "Internet join via public address");
            if (!entry.Room.Vulkan || entry.Room.Engine.StartsWith("Vulkan/24/",StringComparison.Ordinal))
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
                        "On the same network, try Refresh LAN or enter the host’s LAN IP and game port." :
                        "Ask the host to allow and forward both UDP ports.";
                    if (MessageBox.Show($"No reply to the server query on UDP {target.Port - 100}. The game also needs UDP {target.Port}.\n\n{hint}\n\nTry joining anyway?",
                        "Server reachability",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes)
                    {
                        roomInfo.Text = hint;
                        return;
                    }
                }
                else Trace("Server query replied");
            }
            if (!request.IsCancellationRequested && chosenRoom == entry && !hosting && !InSession && downloading == null)
                StartLobby(vr,endpoint);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException)
        {
            if (!request.IsCancellationRequested)
                roomInfo.Text = e is HttpRequestException { StatusCode:System.Net.HttpStatusCode.NotFound }
                    ? "This room has closed. Refresh the Internet list."
                    : "Could not connect to this room. " + e.Message;
        }
        finally { if (joining == request) joining = null; }
    }
}
