namespace RFactor1VR.Modern;

using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

// Both launcher interfaces supply the current Quick drive selection and their existing session supervisor.
internal sealed partial class MultiplayerPage
{
    internal sealed record Drive(string? Profile, string? Series, string? Track, string CarName, string TrackName, RaceSettings? Rules);
    internal PageStack Content => multiplayerPanel;
    internal bool InSession => multiplayerSession;
    internal event Action<string>? ActionChanged;
    private readonly Func<OpenRFactorPages?> open;
    private readonly Func<Drive> original;
    private readonly Func<DriveContent?> catalog;
    private readonly Func<string?> game;
    private readonly Action<bool> switchEngine;
    private readonly ComboBox engine = Ui.Combo("MultiplayerEngine");
    internal bool SwitchingEngine { get; private set; }
    private readonly Func<bool, Multiplayer, string, bool> startClassic;
    private OpenRFactorPages? openPages => open();
    private bool OpenSelected => openPages != null;
    private Drive Selection => openPages is { } o
        ? new(o.ActiveProfile, o.CurrentSelection?.Mod, o.CurrentSelection?.Track, o.LobbyCar ?? "", o.LobbyTrack ?? "", o.CurrentSelection?.Race)
        : original();
    private static void Field(PageStack page, string label, UIElement element) => page.Add(new FieldRow(label,element));
    private readonly PageStack multiplayerPanel = new(), hostPanel = new(), joinPanel = new(), weekendPanel = new();
    private readonly PageStack schedule = new();
    private readonly TextBox roomName = new TextBox { Text = "Weekend race", MaxLength = 26 }.Named("RoomName");
    private readonly TextBox playerName = new TextBox { MaxLength = Multiplayer.NameLimit, ToolTip = Multiplayer.NameHint }.Named("MultiplayerPlayerName");
    private readonly Tick internetHost = Ui.Check("InternetHost", "Internet");
    private static string NamePath => Path.Combine(LauncherSettings.DataDirectory, "multiplayer-name.txt");
    private string? savedName;
    private readonly TextBox roomAddress = new TextBox { MaxLength = 32 }.Named("RoomAddress");
    private readonly Tick joinWithCar = Ui.Check("JoinWithCar", "Load my Quick drive car when it’s available");
    private readonly PasswordBox roomPassword = new PasswordBox { MaxLength = 15, MinHeight = 32 }.Named("RoomPassword");
    private readonly NumberBox gamePort = Ui.Number("GamePort", 1125, 65526), seats = Ui.Number("RoomSeats", 2, 104);
    private readonly NumberBox practiceLength = Ui.Number("PracticeLength", 1, 165), qualifyLength = Ui.Number("QualifyLength", 1, 165);
    private readonly Tick practiceOn = Ui.Check("PracticeOn", "Practice"), qualifyOn = Ui.Check("QualifyOn", "Qualifying");
    private readonly ComboBox favourites = Ui.Combo("FavouriteServers"), roomWeather = Ui.Combo("RoomWeather");
    private readonly SortableList lanRooms = new("LanRooms", ("Server",150), ("Engine",116), ("Event",86),
        ("Series",111), ("Track",133), ("Slots",76), ("Weather",88), ("Access",86), ("Region",74), ("Ping",80)) { Height = 183 };
    private readonly RaceFields roomRace = new("Room", 32);
    private readonly ValueSlider roomClock = new ValueSlider(0, 1439, 1, 120, format: n => $"{n / 60:00}:{n % 60:00}").Named("RoomClock");
    private readonly NumberBox roomScale = Ui.Number("RoomScale", 0, 60);
    private readonly TextBlock roomInfo = Ui.Hint(""), roomContent = Ui.TextLabel(""), weekendInfo = Ui.Hint(""), secretHint = Ui.Hint("");
    private readonly TextButton listRoom = Ui.Button("Open LAN lobby", "OpenLobby"), readyButton = Ui.Button("Ready", "LobbyReady");
    private readonly DispatcherTimer lobbyTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private LanLobby? lan;
    private LanEntry? chosenRoom;
    private bool hosting, readyForRoom, updatingRooms, multiplayerSession;
    private long nextSearch;
    private string? networkBuild;
    private string MultiplayerAction => hosting ? "Host" : "Join";
    private static string FavouritesPath(bool vulkan) =>
        Path.Combine(LauncherSettings.DataDirectory, vulkan ? "servers-vulkan.txt" : "servers-d3d9.txt");
    private sealed record Favourite(bool Vulkan,string Address)
    {
        public override string ToString() => $"{Address}   ·   {(Vulkan ? "64-bit" : "32-bit")}";
    }

    internal MultiplayerPage(Func<OpenRFactorPages?> open, Func<Drive> original, Func<DriveContent?> catalog,
        Func<bool, Multiplayer, string, bool> startClassic, Action changeDrive, Action<bool> switchEngine, Func<string?> game)
    {
        this.open = open;
        this.original = original;
        this.catalog = catalog;
        this.game = game;
        this.switchEngine = switchEngine;
        this.startClassic = startClassic;
        const double headerHeight = 36;
        var tabs = new WrapPanel();
        foreach (var host in new[] { false, true })
        {
            var tab = new RadioButton { GroupName = "MultiplayerMode", Content = Ui.Text(host ? "Host" : "Browse and join"),
                IsChecked = !host, MinHeight = headerHeight }.Named(host ? "HostMode" : "JoinMode");
            tab.SetResourceReference(FrameworkElement.StyleProperty, "Segment");
            tab.Checked += (_, _) => { EndLobby(); hosting = host; roomPassword.Clear(); ShowMultiplayer(); };
            tabs.Children.Add(tab);
        }
        internetHost.Margin = new Thickness(12,0,0,0);
        internetHost.VerticalAlignment = VerticalAlignment.Center;
        internetHost.ToolTip = "List this host on the Internet";
        internetHost.CheckedChanged += (_, _) => publish.Checked = internetHost.Checked;
        publish.CheckedChanged += (_, _) => internetHost.Checked = publish.Checked;
        tabs.Children.Add(internetHost);
        var change = Ui.Button("Choose car and track…", "LobbyDrive");
        change.ToolTip = "Open Quick drive to choose your profile, series, car and track.";
        change.HorizontalAlignment = HorizontalAlignment.Left;
        change.MinHeight = engine.MinHeight = playerName.MinHeight = headerHeight;
        change.Click += (_, _) => { EndLobby(); changeDrive(); };
        var top = new PageStack();
        engine.ItemsSource = new[] { OpenRFactorPages.Original + " 32-bit", OpenRFactorPages.Vulkan };
        engine.SelectionChanged += (_, _) => {
            if (engine.SelectedIndex < 0 || SwitchingEngine || OpenSelected == (engine.SelectedIndex == 1)) return;
            SelectRoom(null);
            lanRooms.SelectedIndex = -1;
            favourites.SelectedIndex = -1;
            roomAddress.Clear();
            ChangeEngine(engine.SelectedIndex == 1);
        };
        playerName.PreviewTextInput += (_, e) => {
            if (e.Text.All(char.IsAsciiLetterOrDigit)) return;
            e.Handled = true;
            roomInfo.Text = Multiplayer.NameHint;
        };
        DataObject.AddPastingHandler(playerName, (_, e) => {
            if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text || !Multiplayer.ValidName(text) ||
                playerName.Text.Length - playerName.SelectionLength + text.Length > Multiplayer.NameLimit)
            {
                e.CancelCommand();
                roomInfo.Text = Multiplayer.NameHint;
            }
        });
        playerName.LostFocus += (_, _) => LobbyAction(SaveName);
        var session = new PageStack();
        Field(session, "Engine", engine);
        Field(session, "Mode", tabs);
        var driver = new PageStack();
        Field(driver, "Player name", playerName);
        Field(driver, "Quick drive", change);
        top.Add(new Columns(session, driver, 1150, .50, 12));
        roomContent.TextWrapping = TextWrapping.Wrap;
        roomContent.Margin = new Thickness(0);
        Field(top, "Profile", roomContent);
        top.Add(roomInfo);
        multiplayerPanel.Add(Ui.Card(top));
        multiplayerPanel.Add(joinPanel);
        multiplayerPanel.Add(hostPanel);

        var browse = Ui.Button("Refresh LAN", "SearchLan");
        browse.Click += (_, _) => LobbyAction(() => {
            EndLobby();
            internet = false;
            lan = new LanLobby();
            lan.Search();
            nextSearch = Environment.TickCount64 + 2000;
            lobbyTimer.Start();
            roomInfo.Text = "Searching for launcher and compatible Open-rFactor servers on this LAN…";
        });
        readyButton.Click += (_, _) => LobbyAction(() => {
            if (chosenRoom == null || lan == null) return;
            CheckRoom(chosenRoom);
            readyForRoom = !readyForRoom;
            readyButton.Text = readyForRoom ? "Cancel ready" : "Ready";
            nextSearch = 0;
        });
        BuildBrowser(browse);
        joinPanel.Add(lanRooms);
        lanRooms.SelectionChanged += (_, _) => {
            if (updatingRooms) return;
            SelectRoom(lanRooms.SelectedRow?.Tag as LanEntry);
        };
        joinPanel.Add(new SectionHeading("Direct connection"));
        Field(joinPanel, "Game IP and port", roomAddress);
        roomAddress.TextChanged += (_, _) => {
            roomPassword.Clear();
            if (favourites.SelectedItem is Favourite saved && saved.Address != roomAddress.Text) favourites.SelectedIndex = -1;
            if (chosenRoom != null && roomAddress.Text != chosenRoom.Address) lanRooms.SelectedIndex = -1;
        };
        Field(joinPanel, "Favourites", favourites);
        favourites.SelectionChanged += (_, _) => {
            if (favourites.SelectedItem is not Favourite saved) return;
            lanRooms.SelectedIndex = -1;
            ChangeEngine(saved.Vulkan);
            roomAddress.Text = saved.Address;
        };
        foreach (bool remove in new[] { false, true })
        {
            var action = Ui.Button(remove ? "Remove favourite" : "Save address", remove ? "RemoveFavourite" : "SaveFavourite");
            action.Click += (_, _) => LobbyAction(() => {
                var values = favourites.Items.Cast<Favourite>().Where(s => s.Vulkan == OpenSelected).Select(s => s.Address).ToList();
                var (ip, port) = Multiplayer.ParseAddress(roomAddress.Text);
                var value = $"{ip}:{port}";
                values.Remove(value);
                if (!remove) values.Insert(0, value);
                SafeFiles.WriteAtomically(FavouritesPath(OpenSelected), string.Join(Environment.NewLine, values.Take(60)));
                LoadFavourites();
                roomInfo.Text = remove ? "Favourite removed." : "Address saved.";
            });
            action.Margin = new Thickness(0,0,8,0);
            favouriteActions.Children.Add(action);
        }
        joinPanel.Add(favouriteActions);
        joinPanel.Add(joinWithCar);
        joinPanel.Add(Ui.Hint("Use the host’s IPv4 address and game port. The default port is 34397. The game checks content and assigns your car after connecting."));

        var left = new PageStack();
        var right = new PageStack();
        Field(left, "Room name", roomName);
        Field(right, "Driver slots", seats);
        Field(left, "Game port", gamePort);
        hostPanel.Add(new Columns(left, right, 1000, .52, 28));
        hostPanel.Add(publish);
        hostPanel.Add(Ui.Hint("Internet hosting lists the room, series, track, driver count, approximate region and ping to Cloudflare. Joining clients receive your public IPv4 address and game port. Allow the game and query ports on your network."));
        hostPanel.Add(publicStatus);
        BuildModes();
        hostPanel.Add(Ui.Hint("Open a LAN lobby to collect ready drivers before hosting. You can also host directly and share your address. The game uses the selected port and a query port 100 lower."));
        Field(multiplayerPanel, "Room password", roomPassword);
        multiplayerPanel.Add(secretHint);
        multiplayerPanel.Add(weekendPanel);
        gamePort.Value = Multiplayer.DefaultPort;
        seats.Value = 12;
        practiceOn.Checked = qualifyOn.Checked = true;
        practiceLength.Value = 15; qualifyLength.Value = 10;
        roomClock.Value = 840; roomScale.Value = 1;
        roomWeather.ItemsSource = new[] { "Sunny", "Overcast", "Rain", "Monsoon", "Variable" };
        roomWeather.SelectedIndex = 0;
        weekendPanel.Add(new SectionHeading("Race weekend"));
        var conditions = new PageStack();
        Field(schedule, "Practice (min)", Ui.Row(practiceOn, practiceLength));
        Field(schedule, "Qualifying (min)", Ui.Row(qualifyOn, qualifyLength));
        Field(conditions, "Time of day", roomClock);
        Field(conditions, "Weather", roomWeather);
        Field(conditions, "Time multiplier", roomScale);
        weekendPanel.Add(new Columns(schedule, conditions, 1000, .5, 28));
        weekendPanel.Add(weekendInfo);
        practiceOn.CheckedChanged += (_, _) => WeekendChanged();
        qualifyOn.CheckedChanged += (_, _) => WeekendChanged();
        WeekendChanged();
        var copy = Ui.Button("Use Quick drive’s race settings", "CopyWeekend");
        copy.Click += (_, _) => FillWeekend(Selection.Rules ?? new());
        weekendPanel.Add(Ui.Row(copy));
        weekendPanel.Add(new SectionHeading("Multiplayer race settings"));
        roomRace.AddTo(weekendPanel);
        roomRace.End.Items.RemoveAt(3); // Percentage of distance has no shared multiplayer editor.
        roomRace.End.SelectionChanged += (_, _) => {
            roomRace.Laps.IsEnabled = Ui.Selected(roomRace.End) is "1" or "3";
            roomRace.Minutes.IsEnabled = Ui.Selected(roomRace.End) is "2" or "3";
        };
        FillWeekend(new());
        multiplayerPanel.Children.Insert(1, Ui.Row(listRoom));
        listRoom.Click += (_, _) => LobbyAction(() => {
            if (lan?.Host != null) { EndLobby(); ShowMultiplayer(); return; }
            var room = ReadLobby();
            if (room.Port == LanLobby.DiscoveryPort || room.Port - 100 == LanLobby.DiscoveryPort)
                throw new IOException("The game or query port conflicts with LAN discovery. Choose another game port.");
            var ad = Advertisement(room);
            lan = new LanLobby(ad);
            engine.IsEnabled = internetHost.IsEnabled = playerName.IsEnabled = false;
            lobbyTimer.Start();
            listRoom.Text = "Close LAN lobby";
            hostPanel.IsEnabled = weekendPanel.IsEnabled = roomPassword.IsEnabled = false;
        });
        lobbyTimer.Tick += (_, _) => LobbyAction(PollLobby);
    }

    private readonly WrapPanel favouriteActions = Ui.Row();

    private void WeekendChanged()
    {
        Ui.Shown(schedule,!TrackDay);
        practiceOn.IsEnabled = qualifyOn.IsEnabled = !TrackDay;
        if (TrackDay)
        {
            practiceLength.IsEnabled = qualifyLength.IsEnabled = false;
            weekendInfo.Text = OpenSelected ? "Untimed practice. Drivers can join and leave until the host exits." :
                "Open practice with a weekend restart every 150 minutes. Drivers return to the garage at each restart.";
            return;
        }
        practiceLength.IsEnabled = practiceOn.Checked;
        qualifyLength.IsEnabled = qualifyOn.Checked;
        weekendInfo.Text = practiceOn.Checked || qualifyOn.Checked
            ? "Race follows the selected sessions. The host can advance from the in-game monitor."
            : "Race only. Drivers have a two-minute warm-up to take their grid slots.";
    }

    private void FillWeekend(RaceSettings r)
    {
        var f = roomRace;
        f.Opponents.Value = Math.Min(32, r.Opponents ?? 0);
        f.Laps.Value = r.Laps ?? 5;
        f.Minutes.Value = r.Minutes ?? 20;
        f.Strength.Value = r.AiStrength ?? 95;
        f.Damage.Value = r.Damage ?? 50;
        f.Fuel.Value = r.Fuel ?? 1;
        f.Tires.Value = r.Tires ?? 1;
        if (r.StartTime is >= 0) roomClock.Value = r.StartTime.Value;
        Ui.SelectValue(f.End, (r.RaceEnd is 2 or 3 ? r.RaceEnd : 1).ToString()!);
        Ui.SelectValue(f.Formation, (r.Formation ?? 0).ToString());
        Ui.SelectValue(f.Flags, (r.Flags ?? 1).ToString());
        Ui.SelectValue(f.Failures, (r.Failures ?? 0).ToString());
    }

    private void LoadFavourites()
    {
        favourites.Items.Clear();
        foreach (bool vulkan in new[] { false, true })
        {
            var path = FavouritesPath(vulkan);
            if (!File.Exists(path)) continue;
            foreach (var value in File.ReadLines(path).Take(60))
                if (value.Length is > 0 and < 32) favourites.Items.Add(new Favourite(vulkan,value));
        }
    }

    private void SaveName()
    {
        if (savedName == playerName.Text || !Multiplayer.ValidName(playerName.Text)) return;
        SafeFiles.WriteAtomically(NamePath, playerName.Text);
        savedName = playerName.Text;
    }

    internal void ShowMultiplayer()
    {
        networkBuild = null;
        engine.SelectedIndex = OpenSelected ? 1 : 0;
        Ui.Shown(joinPanel, !hosting);
        Ui.Shown(hostPanel, hosting);
        Ui.Shown(weekendPanel, hosting);
        Ui.Shown(listRoom, hosting);
        internetHost.IsEnabled = hosting && hostPanel.IsEnabled && !InSession;
        Ui.Shown(joinWithCar, OpenSelected);
        seats.Maximum = OpenSelected ? 104 : 32;
        if (chosenRoom == null) readyButton.IsEnabled = false;
        ActionChanged?.Invoke(MultiplayerAction);
        var selection = Selection;
        var profileName = selection.Profile;
        if (savedName == null)
        {
            savedName = Multiplayer.ValidName(profileName) ? profileName! : "Player";
            LobbyAction(() => {
                var name = File.Exists(NamePath) ? File.ReadAllText(NamePath) : null;
                if (Multiplayer.ValidName(name)) savedName = name!;
            });
            playerName.Text = savedName;
        }
        roomContent.Text = profileName ?? "Choose a profile on Quick drive.";
        if (hosting && !Coop && !string.IsNullOrEmpty(selection.Series))
        {
            roomContent.Text += $"    ·    {selection.Series}    ·    {selection.CarName}    ·    {selection.TrackName}";
        }
        roomInfo.Text = hosting ? OpenSelected ? "Use matching builds and series. Folder mods inside Mods are offline only." :
            "The launcher starts rFactor Dedicated with your event and joins it locally. Use its window for race control." : "Select a listed server to switch engines automatically, or enter an address below.";
        if (OpenSelected && openPages!.Install.Engine.Equals(OpenRFactor.Bundled, StringComparison.OrdinalIgnoreCase))
            roomInfo.Text += hosting ? " Stock Open-rFactor 0.8.1 drivers can join by IP." :
                " For stock Open-rFactor 0.8.1, use Refresh LAN or direct IP.";
        secretHint.Text = "Leave blank for an open room. Use a unique game password." +
            (OpenSelected ? "" : " Original rFactor receives it on its command line, visible to local processes.");
        if (!SwitchingEngine) LobbyAction(LoadFavourites);
        if (hosting && !InSession) LobbyAction(LoadSeasons);
    }

    private Multiplayer ReadLobby(string? endpoint = null)
    {
        var f = roomRace;
        var (ip, port) = hosting ? ("", gamePort.Value) : Multiplayer.ParseAddress(endpoint ?? roomAddress.Text);
        int Choice(ComboBox box) => int.Parse(Ui.Selected(box) ?? "0");
        var rules = new RaceSettings(f.Opponents.Value, Choice(f.End), f.Laps.Value, f.Minutes.Value, f.Strength.Value,
            roomClock.Value, Choice(f.Formation), Choice(f.Flags), f.Damage.Value, Choice(f.Failures), f.Fuel.Value, f.Tires.Value, roomClock.Value);
        var lobby = new Multiplayer(ip, port, roomName.Text.Trim(), seats.Value, TrackDay ? 165 : practiceOn.Checked ? practiceLength.Value : 0,
            !TrackDay && qualifyOn.Checked ? qualifyLength.Value : 0, roomWeather.SelectedIndex, roomScale.Value, rules,
            OpenSelected && joinWithCar.Checked, TrackDay, PlayerName:playerName.Text);
        if (Coop) lobby = PrepareRound(lobby);
        lobby.Validate(roomPassword.Password);
        SaveName();
        return lobby;
    }

    private string NetworkBuild => networkBuild ??= OpenSelected ? Multiplayer.OpenIdentity(openPages!.Install.Engine) : "D3D9/1.255";

    private LanRoom Advertisement(Multiplayer lobby)
    {
        var selection = Selection;
        var series = lobby.Round?.Series ?? selection.Series;
        var layout = lobby.Round?.Track ?? selection.Track;
        if (string.IsNullOrEmpty(series) || string.IsNullOrEmpty(layout) || series == DriveContent.QuickDrive)
            throw new IOException("Choose an installed series, car and track on Quick drive first.");
        var race = lobby.Rules;
        var length = race.RaceEnd switch { 2 => $"{race.Minutes} min", 3 => $"{race.Laps} laps or {race.Minutes} min", _ => $"{race.Laps} laps" };
        var weekend = (lobby.Practice > 0 ? $"Practice {lobby.Practice} min · " : "") +
            (lobby.Qualify > 0 ? $"Qualifying {lobby.Qualify} min · " : "") + $"Race {length} · {race.Opponents} AI";
        if (lobby.TrackDay) weekend = $"Open practice · {race.Opponents} AI";
        if (lobby.Round is { } stage) weekend = $"R{stage.Index+1}/{stage.Total} · {weekend}";
        var ad = new LanRoom(Guid.NewGuid(), NetworkBuild, lobby.Room, lobby.Port, LanRoom.ContentId(series), LanRoom.ContentId(layout),
            weekend, lobby.Players, roomPassword.Password.Length > 0, false, Mode: (string)mode.SelectedItem, Weather: lobby.Weather);
        if (!ad.Valid) throw new IOException("Check the room settings and the lengths of the series and track names.");
        return ad;
    }

    private void CheckRoom(LanEntry entry)
    {
        var content = catalog();
        var available = OpenSelected ? openPages!.OnlineLayouts() :
            content?.Mods.Where(m => m.File != DriveContent.QuickDrive).SelectMany(m => content.Tracks(m.File, null).Select(t => (m.File, t.Path))) ?? [];
        if (entry.Room.Problem(NetworkBuild, available) is { } problem) throw new IOException(problem);
    }

    private void SelectRoom(LanEntry? entry)
    {
        joining?.Cancel();
        joining = null;
        if (chosenRoom?.Room.Id != entry?.Room.Id) roomPassword.Clear();
        chosenRoom = entry;
        readyForRoom = false;
        readyButton.Text = "Ready";
        readyButton.IsEnabled = false;
        if (entry == null) return;
        favourites.SelectedIndex = -1;
        ChangeEngine(entry.Room.Vulkan);
        roomAddress.Text = entry.Address;
        LobbyAction(() => { CheckRoom(entry); readyButton.IsEnabled = !entry.Internet && !entry.Native; ShowRoom(entry); });
    }

    private void ShowRoom(LanEntry entry)
    {
        var room = entry.Room;
        var detail = entry.Native ? "Open-rFactor 0.8.1" : roomWeather.Items[room.Weather];
        roomInfo.Text = $"{room.Series} · {room.Track} · {room.Weekend} · {detail}\n{room.Drivers}   ·   " +
            (room.Locked ? "Password required" : "Open server") + (room.Started ? "   ·   Host launched" : "   ·   Waiting for host");
    }

    private async Task UpdateHost(LanRoom host)
    {
        int? connected = await RoomOccupancy.Read(host);
        // The driver can end the session while the local query is in flight.
        if (!multiplayerSession || (lan?.Host ?? publicRoom)?.Id != host.Id) return;
        host = host with { Connected = connected };
        if (lan != null) lan.Host = host;
        if (publicRoom == null) return;
        publicRoom = host;
        if (host.Started) (publisher ??= new(host.Port)).Publish(host, s => publicStatus.Text = s);
        else if (publisher != null) { _ = publisher.Close(); publisher = null; publicStatus.Text = "Waiting for server…"; }
    }

    private void PollLobby()
    {
        lan?.Poll();
        if ((lan?.Host ?? publicRoom) is { } host)
        {
            // VR startup and track loading can take a while. Announce only when both native ports are bound.
            if (multiplayerSession && Environment.TickCount64 >= nextSearch)
            {
                nextSearch = Environment.TickCount64 + 1500;
                var ports = Multiplayer.UdpPorts();
                _ = UpdateHost(host with { Started = ports.Contains(host.Port) && ports.Contains(host.Port - 100) });
            }
            var drivers = host.Started ? host.Drivers : $"{(lan?.Ready ?? 0) + 1}/{host.Seats} ready";
            roomInfo.Text = $"{host.Weekend}\n{drivers}   ·   " +
                (host.Started ? "Server open" : multiplayerSession ? "Waiting for server…" : "Lobby open. Choose Host when ready.");
            return;
        }
        if (lan == null || Environment.TickCount64 < nextSearch) return;
        nextSearch = Environment.TickCount64 + 2000;
        lan.Search(readyForRoom ? chosenRoom : null);
        RefreshRows();
    }

    private void RefreshRows()
    {
        var entries = (internet ? publicList : lan?.Entries ?? []).Where(Matches).ToArray();
        var match = entries.FirstOrDefault(e => e.Room.Id == chosenRoom?.Room.Id && Equals(e.Source,chosenRoom.Source));
        updatingRooms = true;
        lanRooms.Fill(entries.Select(ServerRow));
        lanRooms.SelectedItem = lanRooms.Rows.FirstOrDefault(row => ReferenceEquals(row.Tag,match));
        updatingRooms = false;
        if (match != null)
        {
            if (chosenRoom?.Room != match.Room) { CheckRoom(match); ShowRoom(match); }
            chosenRoom = match;
        }
        else
        {
            if (chosenRoom != null) { SelectRoom(null); roomAddress.Clear(); }
            var source = internet ? "Internet" : "LAN";
            roomInfo.Text = entries.Length == 0 ? $"No matching {source} rooms. You can join by address." :
                $"{entries.Length} {source} {(entries.Length == 1 ? "room" : "rooms")}. Select a room to check compatibility.";
        }
    }

    internal void EndLobby()
    {
        lobbyTimer.Stop();
        engine.IsEnabled = playerName.IsEnabled = publish.IsEnabled = true;
        internetHost.IsEnabled = hosting;
        browsing?.Cancel();
        browsing = null;
        publicList = [];
        publicRoom = null;
        if (publisher != null) { _ = publisher.Close(); publisher = null; }
        publicStatus.Text = "";
        lan?.Dispose();
        lan = null;
        multiplayerSession = false;
        roomPassword.Clear();
        if (chosenRoom != null) roomAddress.Clear();
        publish.Checked = false;
        lanRooms.Fill([]);
        SelectRoom(null);
        listRoom.Text = "Open LAN lobby";
        hostPanel.IsEnabled = weekendPanel.IsEnabled = roomPassword.IsEnabled = true;
    }

    private void LobbyAction(Action action)
    {
        try { action(); }
        catch (SocketException e) { EndLobby(); roomInfo.Text = "LAN unavailable. " + e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { roomInfo.Text = e.Message; }
    }

    internal void LaunchMultiplayer(bool vr)
    {
        if (!hosting && chosenRoom is { Internet:true } entry)
        {
            LobbyAction(() => { CheckJoin(entry); _ = JoinInternet(entry,vr); });
            return;
        }
        StartLobby(vr,null);
    }

    private void CheckJoin(LanEntry entry)
    {
        if (!Multiplayer.ValidName(playerName.Text)) throw new IOException("Invalid player name. " + Multiplayer.NameHint);
        CheckRoom(entry);
        if (!entry.Room.Started) throw new IOException("Wait for the host to launch before joining.");
        if (entry.Room.Locked && roomPassword.Password.Length == 0) throw new IOException("Enter the room password.");
    }

    private void StartLobby(bool vr, string? endpoint)
    {
        LobbyAction(() => {
            var lobby = ReadLobby(endpoint);
            if (hosting)
            {
                var current = Advertisement(lobby);
                var ports = Multiplayer.UdpPorts();
                if (ports.Contains(current.Port) || ports.Contains(current.Port - 100))
                    throw new IOException("The game or query port is in use. Choose another game port.");
                pendingRoom = current;
                if (lan?.Host is { } listed && (current with { Id = listed.Id }) != listed)
                    throw new IOException("The selection changed. Close the LAN lobby and open it again.");
            }
            else if (chosenRoom is { } entry) CheckJoin(entry);
            BeginRound(lobby);
            if (OpenSelected)
            {
                if (openPages!.ActiveProfile == null) throw new IOException("Choose a profile on Quick drive first.");
                _ = PlayOpenLobby(vr, lobby);
                return;
            }
            if (startClassic(vr, lobby, roomPassword.Password)) LobbyLaunched();
        });
    }

    private void LobbyLaunched()
    {
        multiplayerSession = true;
        playerName.IsEnabled = internetHost.IsEnabled = publish.IsEnabled = false;
        if (hosting && publish.Checked)
        {
            publicRoom = lan?.Host ?? pendingRoom!;
            publicStatus.Text = "Waiting for server…";
            nextSearch = 0;
            lobbyTimer.Start();
        }
        roomPassword.Clear();
    }

    private async Task PlayOpenLobby(bool vr, Multiplayer lobby)
    {
        var password = roomPassword.Password;
        LobbyLaunched();
        try { await openPages!.RunMultiplayer(vr, lobby, password); }
        finally { FinishSession(); }
    }
}
