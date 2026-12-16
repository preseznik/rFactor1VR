namespace RFactor1VR.Modern;

using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

// Both launcher interfaces supply the current Quick drive selection and their existing session supervisor.
internal sealed partial class MultiplayerPage
{
    internal sealed record Drive(string? Profile, string? Series, string? Track, string CarName, string TrackName, RaceSettings? Rules, string? Car = null);
    internal ScrollViewer Content { get; } = new ScrollViewer {
        Padding = new Thickness(30,18,30,24), Focusable = false,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    }.Named("MultiplayerPage");
    internal bool InSession => multiplayerSession;
    internal LanRoom? WaitingForTest => lan?.Host;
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
        ? new(o.ActiveProfile, o.CurrentSelection?.Mod, o.LobbyLayout?.Id, o.LobbyCar ?? "", o.LobbyTrack ?? "", o.CurrentSelection?.Race, o.LobbyVehicle?.Id)
        : original();
    private static void Field(PageStack page, string label, UIElement element) => page.Add(new FieldRow(label,element));
    private readonly PageStack multiplayerPanel = new(), hostPanel = new(), joinPanel = new(), weekendPanel = new();
    private readonly PageStack schedule = new();
    private readonly TextBox roomName = new TextBox { Text = "Weekend race", MaxLength = 26 }.Named("RoomName");
    private readonly TextBox playerName = new TextBox { MaxLength = Multiplayer.NameLimit, ToolTip = Multiplayer.NameHint }.Named("MultiplayerPlayerName");
    private readonly Tick internetHost = Ui.Check("InternetHost", "Internet");
    private readonly Tick diagnostics = Ui.Check("NetworkDiagnostics","Multiplayer diagnostics");
    private void Trace(string text) => MultiplayerLog.Write(diagnostics.Checked,text);
    private string? lastNetwork;
    private string? lastListing;
    private static string NamePath => Path.Combine(LauncherSettings.DataDirectory, "multiplayer-name.txt");
    private string? savedName;
    private readonly TextBox roomAddress = new TextBox { MaxLength = 32 }.Named("RoomAddress");
    private readonly Tick joinWithCar = Ui.Check("JoinWithCar", "Load my Quick drive car when it’s available");
    private readonly PasswordBox roomPassword = new PasswordBox { MaxLength = 15, MinHeight = 32 }.Named("RoomPassword");
    private readonly NumberBox gamePort = Ui.Number("GamePort", 1125, 65526), seats = Ui.Number("RoomSeats", 2, 104);
    private readonly NumberBox practiceLength = Ui.Number("PracticeLength", 1, 165), qualifyLength = Ui.Number("QualifyLength", 1, 165);
    private readonly Tick practiceOn = Ui.Check("PracticeOn", "Practice"), qualifyOn = Ui.Check("QualifyOn", "Qualifying");
    private readonly ComboBox favourites = Ui.Combo("FavouriteServers"), roomWeather = Ui.Combo("RoomWeather");
    private readonly SortableList lanRooms = new("LanRooms", ("Server",205), ("Track",188), ("Engine",108),
        ("Event",120), ("Drivers",80), ("Status",100), ("Ping",72)) { Height = 400 };
    private readonly RaceFields roomRace = new("Room", 32);
    private readonly ValueSlider roomClock = new ValueSlider(0, 1439, 1, 120, format: n => $"{n / 60:00}:{n % 60:00}").Named("RoomClock");
    private readonly NumberBox roomScale = Ui.Number("RoomScale", 0, 60);
    private readonly TextBlock roomInfo = Ui.Hint(""), roomContent = Ui.TextLabel(""), weekendInfo = Ui.Hint(""), secretHint = Ui.Hint("");
    private readonly TextButton listRoom = Ui.Button("Open lobby", "OpenLobby"), readyButton = Ui.Button("Ready", "LobbyReady");
    private readonly TextBlock portHint = Ui.Hint(""), lobbyHint = Ui.Hint("");
    private readonly DispatcherTimer lobbyTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private LanLobby? lan;
    private LanEntry? chosenRoom;
    private bool compatibleRoom;
    private bool hosting, readyForRoom, updatingRooms, multiplayerSession;
    private long nextSearch;
    private int missedQueries;
    private string? networkBuild;
    private string MultiplayerAction => hosting ? "Host" : "Join";
    private bool HostReady => lan?.Host is { Started:false } && board != null && !Ui.IsShown(picker) &&
        transfer != null && (!share.Checked || transfer.Offer != null);
    internal bool CanLaunch => !InSession && joining == null && packing == null && downloading == null && Multiplayer.ValidName(playerName.Text) &&
        (hosting ? HostReady : board == null && (chosenRoom is { } entry
            ? compatibleRoom && entry.Room.Started && entry.Room.Connected != entry.Room.Seats && (!entry.Room.Locked || roomPassword.Password.Length > 0) &&
              (entry.Room.CarFilter == null || joinCar.SelectedItem != null)
            : Ui.IsShown(directPanel) && !string.IsNullOrWhiteSpace(roomAddress.Text)));
    private static string FavouritesPath(bool vulkan) =>
        Path.Combine(LauncherSettings.DataDirectory, vulkan ? "servers-vulkan.txt" : "servers-d3d9.txt");
    private sealed record Favourite(bool Vulkan,string Address)
    {
        public override string ToString() => $"{Address}   ·   {(Vulkan ? "64-bit" : "32-bit")}";
    }

    internal MultiplayerPage(Func<OpenRFactorPages?> open, Func<Drive> original, Func<DriveContent?> catalog,
        Func<bool, Multiplayer, string, bool> startClassic, Action<string,string,string> changeDrive, Action<bool> switchEngine, Func<string?> game, Action rescan)
    {
        this.open = open;
        this.original = original;
        this.catalog = catalog;
        this.game = game;
        this.rescan = rescan;
        this.switchEngine = switchEngine;
        this.startClassic = startClassic;
        const double headerHeight = 36;
        BuildHeading();
        internetHost.Margin = new Thickness(12,0,0,0);
        internetHost.VerticalAlignment = VerticalAlignment.Center;
        internetHost.ToolTip = "List this host on the Internet";
        internetHost.CheckedChanged += (_, _) => publish.Checked = internetHost.Checked;
        publish.CheckedChanged += (_, _) => { internetHost.Checked = publish.Checked; DescribeLobby(); };
        HostActions.Children.Add(internetHost);
        HostActions.Children.Add(listRoom);
        listRoom.Margin = new Thickness(12,0,0,0);
        playerName.TextChanged += (_,_) => { UpdatePreview(); ActionChanged?.Invoke(MultiplayerAction); };
        roomPassword.PasswordChanged += (_,_) => { UpdatePreview(); ActionChanged?.Invoke(MultiplayerAction); };
        change.ToolTip = "Choose a series, car and track here. Confirm to update Quick drive too.";
        change.HorizontalAlignment = HorizontalAlignment.Right;
        change.MinHeight = engine.MinHeight = playerName.MinHeight = headerHeight;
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
        roomContent.TextWrapping = TextWrapping.Wrap;
        roomContent.Margin = new Thickness(0);
        carWarning.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
        carWarning.TextWrapping = TextWrapping.Wrap;
        BuildPicker(driveBox,changeDrive);
        diagnostics.ToolTip = "Log multiplayer events locally without passwords, addresses, chat or player names. Off by default.";
        var logs = Ui.Button("Open log folder","MultiplayerLogs");
        logs.Click += (_,_) => LobbyAction(() => {
            Directory.CreateDirectory(Installations.LogDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Installations.LogDirectory) { UseShellExecute=true });
        });
        troubleshooting.Children.Add(diagnostics);
        troubleshooting.Children.Add(logs);
        diagnostics.CheckedChanged += (_,_) => {
            Trace($"Multiplayer diagnostics enabled · {BuildInfo.Version}");
            lastNetwork = lastListing = null;
            if (diagnostics.Checked) roomInfo.Text = "Recording local connection events in multiplayer.log.";
        };
        multiplayerPanel.Add(publicStatus);
        Ui.Shown(publicStatus,false);
        BuildWaitingPanel();
        multiplayerPanel.Add(carWarning);
        Ui.Shown(carWarning,false);
        multiplayerPanel.Add(roomInfo);
        BuildLobbyLayout();
        mainPanel.Add(joinPanel);
        mainPanel.Add(hostPanel);
        mainPanel.Add(weekendPanel);
        mainPanel.Add(HostActions);
        BuildPreview();
        readyButton.Click += (_, _) => LobbyAction(() => {
            if (chosenRoom == null || downloading != null || discovery == null && !inChat) return;
            if (readyForRoom) ResetReady();
            else
            {
                CheckRoom(chosenRoom);
                readyForRoom = true;
                readyButton.Text = "Cancel ready";
                readyVr.IsEnabled = false;
            }
            if (!inChat) nextLan = 0;
        });
        BuildBrowser();
        Field(assignment,"Your car",joinCar);
        joinCar.MaxWidth = double.PositiveInfinity;
        joinCar.MinWidth = 0;
        joinCar.HorizontalAlignment = HorizontalAlignment.Stretch;
        joinCar.SelectionChanged += (_,_) => {
            if (!hosting) CheckSelectedCar();
            UpdatePreview();
            ActionChanged?.Invoke(MultiplayerAction);
        };
        joinCar.ToolTip = "Only installed cars in the server’s classes are listed. Your offline selection is kept.";
        sidePanel.Add(assignment);
        Ui.Shown(assignment,false);
        BuildDownloads();
        lanRooms.SelectionChanged += (_, _) => {
            if (updatingRooms) return;
            if (BrowsingWhileHosting) { UpdatePreview(); return; }
            SelectRoom(lanRooms.SelectedRow?.Tag as LanEntry);
        };
        directPanel.Add(directEngine);
        Field(directPanel, "Game IP and port", roomAddress);
        roomAddress.TextChanged += (_, _) => {
            roomPassword.Clear();
            if (favourites.SelectedItem is Favourite saved && saved.Address != roomAddress.Text) favourites.SelectedIndex = -1;
            if (chosenRoom != null && roomAddress.Text != chosenRoom.Address) lanRooms.SelectedIndex = -1;
            UpdatePreview();
            ActionChanged?.Invoke(MultiplayerAction);
        };
        Field(directPanel, "Favourites", favourites);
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
        directPanel.Add(favouriteActions);
        sidePanel.Add(joinWithCar);
        directPanel.Add(Ui.Hint("Use the host’s IPv4 address and game port. The default game port is 34397."));
        directPanel.Add(directDrive);
        driveBox.Children.Insert(0,new Columns(roomContent,change,600,.66,10));
        BuildHostEditor();
        gamePort.ValueChanged += (_, _) => DescribeLobby();
        share.CheckedChanged += (_,_) => DescribeLobby();
        roomName.TextChanged += (_,_) => UpdatePreview();
        roomWeather.SelectionChanged += (_,_) => UpdatePreview();
        seats.ValueChanged += (_,_) => UpdatePreview();
        roomRace.Opponents.ValueChanged += (_,_) => UpdatePreview();
        roomClock.ValueChanged += (_,_) => UpdatePreview();
        gamePort.Value = Multiplayer.DefaultPort;
        seats.Value = 12;
        practiceOn.Checked = qualifyOn.Checked = true;
        practiceLength.Value = 15; qualifyLength.Value = 10;
        roomClock.Value = 840; roomScale.Value = 1;
        roomWeather.ItemsSource = new[] { "Sunny", "Overcast", "Rain", "Monsoon", "Variable" };
        roomWeather.SelectedIndex = 0;
        weekendPanel.Add(new Columns(Input("Weather",roomWeather),Input("Time of day",roomClock),600,.5,16));
        weekendPanel.Add(new SectionHeading("Race weekend") { Collapsed=true });
        var conditions = new PageStack();
        Field(schedule, "Practice (min)", Ui.Row(practiceOn, practiceLength));
        Field(schedule, "Qualifying (min)", Ui.Row(qualifyOn, qualifyLength));
        Field(conditions, "Time multiplier", roomScale);
        weekendPanel.Add(new Columns(schedule, conditions, 760, .55, 16));
        weekendPanel.Add(weekendInfo);
        practiceOn.CheckedChanged += (_, _) => WeekendChanged();
        qualifyOn.CheckedChanged += (_, _) => WeekendChanged();
        WeekendChanged();
        var copy = Ui.Button("Use Quick drive’s race settings", "CopyWeekend");
        copy.Click += (_, _) => FillWeekend(Selection.Rules ?? new());
        weekendPanel.Add(Ui.Row(copy));
        weekendPanel.Add(new SectionHeading("Multiplayer race settings") { Collapsed=true });
        roomRace.AddTo(weekendPanel,includeOpponents:false);
        roomRace.End.Items.RemoveAt(3); // Percentage of distance has no shared multiplayer editor.
        roomRace.End.SelectionChanged += (_, _) => {
            roomRace.Laps.IsEnabled = Ui.Selected(roomRace.End) is "1" or "3";
            roomRace.Minutes.IsEnabled = Ui.Selected(roomRace.End) is "2" or "3";
        };
        FillWeekend(new());
        listRoom.Click += async (_, _) => {
            if (lan?.Host != null) { EndLobby(); ShowMultiplayer(); return; }
            if (Ui.IsShown(picker)) { pickInfo.Text = "Confirm or cancel the selection before opening the lobby."; return; }
            await OpenLobby();
        };
        lobbyTimer.Tick += (_, _) => LobbyAction(PollLobby);
    }

    private readonly WrapPanel favouriteActions = Ui.Row();

    private void DescribeLobby()
    {
        lobbyHint.Text = "Open lobby lists the event on your LAN" + (publish.Checked ? " and the Internet" : "") +
            (share.Checked ? " after preparing the event ZIP." : ".") +
            " Drivers can chat and mark themselves ready before you choose Host or Host in VR.";
        portHint.ToolTip = ForwardingHint(gamePort.Value,share.Checked);
        UpdatePreview();
    }

    internal static string ForwardingHint(int port, bool downloads) =>
        $"For Internet hosting, forward UDP {port} (game) and UDP {port-100} (server queries) to this PC." +
        (downloads ? $" Also forward TCP {port+1} for event downloads and lobby chat." : $" For lobby chat, forward TCP {port+1}.") +
        "\nLAN play needs no port forwarding. Keep UDP 34498 (lobby discovery) on the LAN only.";

    private void PublishLobby(LanRoom host, int ready)
    {
        var current = publisher ??= new(host.Port);
        current.Publish(host with { Ready = ready }, s => {
            if (publisher != current) return;
            publicStatus.Text = s;
            string stage = s.StartsWith("Internet listing failed",StringComparison.Ordinal) ? "listing failed" :
                s.StartsWith("Server listed",StringComparison.Ordinal) ? "server listed" : "lobby listed";
            if (stage != lastListing) Trace(stage);
            lastListing = stage;
        });
    }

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
        Ui.Shown(picker,false);
        change.IsEnabled = !Coop;
        networkBuild = null;
        engine.SelectedIndex = OpenSelected ? 1 : 0;
        ShowLayout();
        DescribeLobby();
        internetHost.IsEnabled = hosting && hostPanel.IsEnabled && !InSession;
        seats.Maximum = OpenSelected ? 104 : 32;
        if (chosenRoom == null) readyButton.IsEnabled = false;
        ActionChanged?.Invoke(MultiplayerAction);
        var profileName = Selection.Profile;
        if (savedName == null)
        {
            savedName = Multiplayer.ValidName(profileName) ? profileName! : "Player";
            LobbyAction(() => {
                var name = File.Exists(NamePath) ? File.ReadAllText(NamePath) : null;
                if (Multiplayer.ValidName(name)) savedName = name!;
            });
            playerName.Text = savedName;
        }
        ShowSelection();
        roomInfo.Text = hosting ? "Choose Open lobby first, then Host or Host in VR." :
            "Select a server to choose its engine automatically, or use Direct IP.";
        if (hosting && OpenSelected) roomInfo.Text += " Use matching builds and series. Folder mods inside Mods are offline only.";
        if (OpenSelected && openPages!.Install.Engine.Equals(OpenRFactor.Bundled, StringComparison.OrdinalIgnoreCase))
            roomInfo.Text += hosting ? " Stock Open-rFactor 0.8.1 drivers can join by IP." :
                " For stock Open-rFactor 0.8.1, choose LAN and Refresh or use Direct IP.";
        secretHint.Text = "Use a unique game password." +
            (OpenSelected ? "" : " Local processes can read it on rFactor’s command line.");
        roomPassword.ToolTip = (hosting ? "Leave blank for open access. " : "") + secretHint.Text;
        if (!SwitchingEngine) LobbyAction(LoadFavourites);
        if (hosting && !InSession) LobbyAction(LoadSeasons);
        if (hosting && !InSession) UpdateCars();
        UpdatePreview();
    }

    private void ShowSelection()
    {
        CheckSelectedCar();
        var selection = Selection;
        roomContent.Text = selection.Profile ?? "Choose a profile on Quick drive.";
        if (!Coop && !string.IsNullOrEmpty(selection.Series))
            roomContent.Text = $"{selection.CarName}\n{selection.Series}    ·    {selection.TrackName}    ·    {roomContent.Text}";
        UpdatePreview();
    }

    private Multiplayer ReadLobby(string? endpoint = null)
    {
        var f = roomRace;
        var (ip, port) = hosting ? ("", gamePort.Value) : Multiplayer.ParseAddress(endpoint ?? roomAddress.Text);
        int Choice(ComboBox box) => int.Parse(Ui.Selected(box) ?? "0");
        var rules = new RaceSettings(f.Opponents.Value, Choice(f.End), f.Laps.Value, f.Minutes.Value, f.Strength.Value,
            roomClock.Value, Choice(f.Formation), Choice(f.Flags), f.Damage.Value, Choice(f.Failures), f.Fuel.Value, f.Tires.Value, roomClock.Value);
        var weather = hosting ? roomWeather.SelectedIndex : chosenRoom is { Native:false } server ? server.Room.Weather : -1;
        var lobby = new Multiplayer(ip, port, roomName.Text.Trim(), seats.Value, TrackDay ? 165 : practiceOn.Checked ? practiceLength.Value : 0,
            !TrackDay && qualifyOn.Checked ? qualifyLength.Value : 0, weather, roomScale.Value, rules,
            OpenSelected && joinWithCar.Checked, TrackDay, PlayerName:playerName.Text, Diagnostics:diagnostics.Checked);
        if (Coop) lobby = PrepareRound(lobby);
        if (hosting)
        {
            if (openPages is { } open) Multiplayer.OpenIdentity(open.Install.Engine,requireClasses:true);
            if (SelectedClass(lobby.Round?.Series ?? Selection.Series,lobby.Round?.Car ?? Selection.Car) is not { } primary)
                throw new IOException("Choose a car with a valid class on Quick drive.");
            lobby = lobby with { CarFilter = Coop ? "|" + primary : Filter(primary) };
        }
        else if (chosenRoom?.Room.CarFilter != null)
            lobby = lobby with { CarFilter = chosenRoom.Room.CarFilter, Assigned=Assignment(chosenRoom.Room) };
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
        if (!OpenSelected && game() is { } root && catalog()?.FindTrack(layout) is { } track)
            EventPack.CheckTerrain(root,track);
        var race = lobby.Rules;
        var length = race.RaceEnd switch { 2 => $"{race.Minutes} min", 3 => $"{race.Laps} laps or {race.Minutes} min", _ => $"{race.Laps} laps" };
        var weekend = (lobby.Practice > 0 ? $"Practice {lobby.Practice} min · " : "") +
            (lobby.Qualify > 0 ? $"Qualifying {lobby.Qualify} min · " : "") + $"Race {length} · {race.Opponents} AI";
        if (lobby.TrackDay) weekend = $"Open practice · {race.Opponents} AI";
        if (lobby.Round is { } stage) weekend = $"R{stage.Index+1}/{stage.Total} · {weekend}";
        var ad = new LanRoom(Guid.NewGuid(), NetworkBuild, lobby.Room, lobby.Port, LanRoom.ContentId(series), LanRoom.ContentId(layout),
            weekend, lobby.Players, roomPassword.Password.Length > 0, false, Mode: (string)mode.SelectedItem, Weather: lobby.Weather,
            CarFilter:lobby.CarFilter);
        if (!ad.Valid) throw new IOException("Check the room settings and the lengths of the series and track names.");
        return ad;
    }

    private void CheckRoom(LanEntry entry)
    {
        var content = catalog();
        var available = OpenSelected ? openPages!.OnlineLayouts() :
            content?.Mods.Where(m => m.File != DriveContent.QuickDrive).SelectMany(m => content.Tracks(m.File, null).Select(t => (m.File, t.Path))) ?? [];
        if (entry.Room.Problem(NetworkBuild, available) is { } problem) throw new IOException(problem);
        if (entry.Room.CarFilter is { } classes)
        {
            if (!OpenSelected && game() is { } root && content?.FindMod(entry.Room.Series+".rfm")?.Tracks
                .FirstOrDefault(t => LanRoom.ContentId(t.ScnPath) == entry.Room.Track) is { } track)
                EventPack.CheckTerrain(root,track);
            if (!Eligible(entry.Room.Series + ".rfm",classes).Any())
                throw new IOException("No cars installed for this server’s classes. Check your mods or download the offered content.");
        }
    }

    // A rescan completes asynchronously after a guest installs a shared event.
    // Keep the lobby connection and the current password while refreshing the car list.
    internal void CatalogChanged()
    {
        if (SwitchingEngine || InSession || chosenRoom is not { } entry) return;
        lastMap = default;
        OfferCars(entry);
        ShowRoom(entry);
    }

    private void SelectRoom(LanEntry? entry)
    {
        downloading?.Cancel();
        joining?.Cancel();
        joining = null;
        if (chosenRoom?.Room.Id != entry?.Room.Id || !Equals(chosenRoom?.Source,entry?.Source) ||
            chosenRoom?.Room.LobbyCertificate != entry?.Room.LobbyCertificate) { LeaveChat(); roomPassword.Clear(); }
        chosenRoom = entry;
        compatibleRoom = false;
        Ui.Shown(contentState,false);
        ActionChanged?.Invoke(MultiplayerAction);
        UpdateOffer(entry);
        ResetReady();
        readyButton.IsEnabled = false;
        if (entry == null) { OfferCars(null); UpdatePreview(); return; }
        Ui.Shown(picker,false);
        Ui.Shown(directPanel,false);
        favourites.SelectedIndex = -1;
        ChangeEngine(entry.Room.Vulkan);
        roomAddress.Text = entry.Address;
        OfferCars(entry);
        UpdatePreview();
        DisplayLobby(entry);
        if (!entry.Room.Started && !entry.Native) FocusLobby();
        readyButton.IsEnabled = ShowRoom(entry) == null && !entry.Internet && !entry.Native && !entry.Room.Started &&
            entry.Room.LobbyCertificate == null;
    }

    private string? ShowRoom(LanEntry entry)
    {
        string? issue = null;
        try { CheckRoom(entry); }
        catch (Exception e) when (ContentError(e)) { issue = e.Message; }
        compatibleRoom = issue == null;
        UpdatePreview();
        ActionChanged?.Invoke(MultiplayerAction);
        var room = entry.Room;
        contentState.Text = issue ?? "✓  Event content installed";
        contentState.SetResourceReference(TextBlock.ForegroundProperty,compatibleRoom ? "Good" : "Accent");
        Ui.Shown(contentState,true);
        roomInfo.Text = $"{room.Version}   ·   {room.Weekend}";
        if (room.CarFilter != null) roomInfo.Text += "   ·   Classes " + room.CarFilter[1..].Replace("|",", ");
        return issue;
    }

    private async Task UpdateHost(LanRoom host, bool bound)
    {
        int? connected = bound ? await RoomOccupancy.Read(host with { Started=true }) : null;
        // A retry reuses the room ID, but never the previous session's advertisement.
        if (!InSession || !ReferenceEquals(lan?.Host,host) || board == null) return;
        var answered = connected.HasValue || !RoomOccupancy.Supported(host);
        missedQueries = answered || !bound ? 0 : missedQueries + 1;
        var available = bound && (answered || host.Started && missedQueries < 2);
        var view = board.Server(available,connected,Environment.TickCount64);
        // The countdown starts on the first reply, not when we sent the query.
        if (view.Countdown == LobbyBoard.CountdownSeconds) nextSearch = Environment.TickCount64 + 1000;
        ShowChat(view);
        host = host with { Started=view.Started, Connected=view.Connected, Offer=view.Started ? transfer?.Offer : null };
        string state = $"Bound={bound} local query={connected.HasValue} drivers={connected?.ToString() ?? "unknown"} outside query={board.Remote?.ToString() ?? "unknown"}";
        if (state != lastNetwork) Trace(state);
        lastNetwork = state;
        lan!.Host = host;
        Signal(host.Started,view.Countdown);
        chatInfo.Text = host.Started ? "Server open. Chat stays connected." :
            bound && !answered ? $"Waiting for a local reply on UDP {host.Port-100}." : "Starting the server…";
        if (host.Started)
        {
            var local = connected.HasValue ? $"Local server replied on UDP {host.Port-100}." :
                $"UDP {host.Port} and {host.Port-100} are bound. Waiting for a local query reply.";
            var remote = board?.Remote switch {
                true => "An outside lobby driver reported a server query reply. Game connections are checked separately.",
                false => "An outside lobby driver reported no query reply. Check UDP forwarding.",
                _ => "No outside lobby driver has reported a query result."
            };
            networkInfo.Text = local + (publicRoom == null ? "" : " " + remote);
        }
        if (publicRoom == null) return;
        publicRoom = host;
        if (host.Started) PublishLobby(host,0);
        else PublishLobby(host,lan.Ready + 1);
    }

    private void PollLobby()
    {
        lan?.Poll();
        if (!hosting && !InSession) PollBrowser();
        if (lan?.Host is { } host)
        {
            if (board != null) ShowChat(board.HostView());
            // Both ports must be bound and supported builds must answer a local game query.
            if (multiplayerSession && Environment.TickCount64 >= nextSearch)
            {
                nextSearch = Environment.TickCount64 + 1000;
                var ports = Multiplayer.UdpPorts();
                _ = UpdateHost(host,ports.Contains(host.Port) && ports.Contains(host.Port - 100));
            }
            else if (!multiplayerSession && publicRoom != null && Environment.TickCount64 >= nextSearch)
            {
                nextSearch = Environment.TickCount64 + 1500;
                PublishLobby(host,(lan?.Ready ?? 0) + 1);
            }
            var drivers = host.Started ? host.Drivers : $"{(lan?.Ready ?? 0) + 1}/{host.Seats} ready";
            if (hosting) roomInfo.Text = $"{host.Weekend}\n{drivers}   ·   " +
                (host.Started ? "Server open" : multiplayerSession ? "Waiting for server…" : "Lobby open. Choose Host when ready.");
            return;
        }
    }

    private void RefreshRows()
    {
        if (hosting) return;
        // Internet listings use opaque IDs. Do not fetch addresses just to combine
        // results or merge unrelated servers by display name.
        var sourceRows = source switch {
            Source.Internet => publicList,
            Source.LAN => localList,
            _ => publicList.Concat(localList)
        };
        var selected = BrowsingWhileHosting ? lanRooms.SelectedRow?.Tag as LanEntry : chosenRoom;
        bool Same(LanEntry e) => e.Room.Id == selected?.Room.Id && Equals(e.Source,selected.Source);
        // Keep the authenticated lobby pinned even while filters or the host's event change.
        if (chatting != null && selected != null)
            sourceRows = sourceRows.Where(e => !Same(e)).Prepend(selected);
        var entries = sourceRows.Where(e => chatting != null && Same(e) || Matches(e)).ToArray();
        var match = entries.FirstOrDefault(Same);
        found.Text = $"{entries.Length} {(entries.Length == 1 ? "server" : "servers")}  ·  " +
            (source == Source.Both ? "Internet and LAN" : source.ToString());
        emptyList.Text = searched ? "No matching servers. Try different filters or Direct IP." : "Choose Refresh to find servers.";
        Ui.Shown(emptyList,entries.Length==0);
        updatingRooms = true;
        lanRooms.Fill(entries.Select(ServerRow));
        lanRooms.SelectedItem = lanRooms.Rows.FirstOrDefault(row => ReferenceEquals(row.Tag,match));
        updatingRooms = false;
        if (BrowsingWhileHosting) { UpdatePreview(); return; }
        if (match != null)
        {
            var changed = chosenRoom?.Room != match.Room;
            var transition = chosenRoom?.Room.Started != match.Room.Started;
            chosenRoom = match;
            if (transition)
            {
                if (!match.Room.Started) joining?.Cancel();
                ResetReady();
                readyButton.IsEnabled = false;
                DisplayLobby(match);
                ActionChanged?.Invoke(MultiplayerAction);
            }
            if (changed)
            {
                UpdateOffer(match);
                OfferCars(match);
                ShowRoom(match);
            }
        }
        else
        {
            if (chosenRoom != null) { SelectRoom(null); roomAddress.Clear(); }
            if (chatting == null && downloading == null && !Ui.IsShown(directPanel))
                roomInfo.Text = "Select a server to choose its engine automatically, or use Direct IP.";
        }
    }

    internal void EndLobby()
    {
        Ui.Shown(picker,false);
        lobbyTimer.Stop();
        if (board != null || multiplayerSession) Trace("Session closed");
        lastNetwork = lastListing = null;
        LeaveChat();
        board = null;
        packing?.Cancel();
        downloading?.Cancel();
        transfer?.Dispose();
        transfer = null;
        share.Checked = false;
        engine.IsEnabled = playerName.IsEnabled = publish.IsEnabled = true;
        internetHost.IsEnabled = hosting;
        StopBrowsing();
        publicRoom = null;
        if (publisher != null) { _ = publisher.Close(); publisher = null; }
        publicStatus.Text = "";
        Ui.Shown(publicStatus,false);
        lan?.Dispose();
        lan = null;
        SetSession(false);
        roomPassword.Clear();
        roomAddress.Clear();
        publish.Checked = false;
        SelectRoom(null);
        Ui.Shown(directPanel,false);
        listRoom.Text = "Open lobby";
        hostPanel.IsEnabled = weekendPanel.IsEnabled = roomPassword.IsEnabled = true;
    }

    private void LobbyAction(Action action)
    {
        try { action(); }
        catch (SocketException e) { roomInfo.Text = "LAN unavailable. " + e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { roomInfo.Text = e.Message; }
    }

    internal void LaunchMultiplayer(bool vr, bool automatic = false)
    {
        if (packing != null || downloading != null || InSession || BrowsingWhileHosting) return;
        if (Ui.IsShown(picker)) { pickInfo.Text = "Confirm or cancel the selection first."; return; }
        if (hosting && !CanLaunch)
        {
            roomInfo.Text = "Open the lobby and finish preparing the event before hosting.";
            return;
        }
        if (!hosting && chosenRoom is { } waiting && !waiting.Room.Started)
        {
            FocusLobby();
            roomInfo.Text = "The lobby is waiting for the host to start the server. Keep it selected for updates.";
            return;
        }
        if (!hosting && chosenRoom is { Internet:true } entry)
        {
            LobbyAction(() => { CheckJoin(entry); _ = JoinInternet(entry,vr,automatic); });
            return;
        }
        StartLobby(vr,null,automatic);
    }

    private void CheckJoin(LanEntry entry)
    {
        if (!Multiplayer.ValidName(playerName.Text)) throw new IOException("Invalid player name. " + Multiplayer.NameHint);
        CheckRoom(entry);
        if (!entry.Room.Started) throw new IOException("Wait for the host to launch before joining.");
        if (entry.Room.Connected == entry.Room.Seats) throw new IOException("This server is full.");
        if (entry.Room.Locked && roomPassword.Password.Length == 0) throw new IOException("Enter the room password.");
    }

    private void StartLobby(bool vr, string? endpoint, bool automatic)
    {
        LobbyAction(() => {
            var lobby = ReadLobby(endpoint);
            if (hosting)
            {
                var current = Advertisement(lobby);
                var ports = Multiplayer.UdpPorts();
                if (ports.Contains(current.Port) || ports.Contains(current.Port - 100))
                    throw new IOException("The game or query port is in use. Choose another game port.");
                if (lan?.Host is not { } listed || (current with { Id = listed.Id, LobbyCertificate=listed.LobbyCertificate }) != listed)
                    throw new IOException("The selection changed. Close the lobby and open it again.");
            }
            else if (chosenRoom is { } entry) CheckJoin(entry);
            Trace($"{(hosting ? "Host" : "Join")} {(OpenSelected ? "64-bit" : "32-bit")} VR={vr} UDP={lobby.Port}/{lobby.Port-100} classes={lobby.CarFilter ?? "native"} assigned={lobby.Assigned != null}");
            BeginRound(lobby);
            if (OpenSelected)
            {
                if (openPages!.ActiveProfile == null) throw new IOException("Choose a profile on Quick drive first.");
                _ = PlayOpenLobby(vr, lobby);
                return;
            }
            if (automatic && !hosting && lobby.Assigned != null) lobby = lobby with { AutoLoadCircuit=true };
            if (startClassic(vr, lobby, roomPassword.Password)) LobbyLaunched();
        });
    }

    private void SetSession(bool running)
    {
        multiplayerSession = running;
        mainPanel.IsEnabled = sidePanel.IsEnabled = joinTab.IsEnabled = hostTab.IsEnabled = !running;
        HostActions.IsEnabled = !running;
        ActionChanged?.Invoke(MultiplayerAction);
    }

    private void LobbyLaunched()
    {
        SetSession(true);
        playerName.IsEnabled = internetHost.IsEnabled = publish.IsEnabled = false;
        if (hosting)
        {
            board!.Launching();
            ShowChat(board.HostView());
            Ui.Shown(waitingPanel,true);
            Signal(false);
            FocusLobby();
            nextSearch = 0;
            lobbyTimer.Start();
        }
        else if (chatting == null) roomPassword.Clear();
        else Signal(live);
    }

    private async Task PlayOpenLobby(bool vr, Multiplayer lobby)
    {
        var password = roomPassword.Password;
        LobbyLaunched();
        try { await openPages!.RunMultiplayer(vr, lobby, password); }
        finally { FinishSession(); }
    }
}
