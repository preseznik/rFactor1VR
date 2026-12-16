namespace RFactor1VR;

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RFactor1VR.Modern;

// The Modern interface (Modern/): the window builds every page under its group, keeps the shared
// settings, collapsed sections and window size, and with an install fills Quick drive, the Cars and
// Tracks browsers and the other pages from the same data as the Classic window. Each page is rendered
// into <output>\modern\<page>.png to look at. Nothing here starts rFactor or another process.
internal static class ModernTests
{
    private static readonly string[] Pages =
        ["Drive", "Championships", "Multiplayer", "Times", "Statistics", "Cars", "Tracks", "Mods", "GetMods", "Setups", "Replays", "Screenshots", "Video", "VR", "Controls", "Apps", "Advanced", "Logs"];

    public static void Run(string output, string? game, Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        // As at a real start (Program.RunModern): no synchronization context until the window installs its own.
        SynchronizationContext.SetSynchronizationContext(null);
        var shots = Directory.CreateDirectory(Path.Combine(output, "modern")).FullName;
        try
        {
            Interface(check);
            Empty(shots, check);
            if (game is not null)
            {
                WithInstall(shots, game, check);
                RoundRacedWhileClosed(game, check);
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void MultiplayerPage(ModernWindow window, string shots, bool open, Action<bool,string> check)
    {
        var host = window.FindForTest<System.Windows.Controls.RadioButton>("HostMode")!;
        var join = window.FindForTest<System.Windows.Controls.RadioButton>("JoinMode")!;
        var practice = window.FindForTest<Tick>("PracticeOn")!;
        var qualify = window.FindForTest<Tick>("QualifyOn")!;
        var online = window.FindForTest<Tick>("InternetHost")!;
        var publish = window.FindForTest<Tick>("PublishRoom")!;
        var alias = window.FindForTest<System.Windows.Controls.TextBox>("MultiplayerPlayerName")!;
        var refresh = window.FindForTest<TextButton>("RefreshServers")!;
        Pump(()=>refresh.IsVisible,1500);
        check(join.IsChecked==true && window.FindForTest<RadioButton>("SourceBoth")!.IsChecked==true &&
            refresh.IsVisible && !online.IsVisible, $"Multiplayer opens on Join with one Refresh for both sources (Vulkan={open})");
        check(window.FindForTest<Tick>("NetworkDiagnostics") is {Checked:false},"Multiplayer diagnostics start off");
        check(alias.MaxLength == Multiplayer.NameLimit && Multiplayer.ValidName(alias.Text) &&
            window.FindForTest<TextButton>("LobbyDrive")!.Text == "Choose car and track…",
            "Multiplayer shows the player name and explains the Quick drive shortcut");
        host.IsChecked = true;
        Pump(() => false, 50);
        check(window.FindForTest<TextButton>("Launch")?.Text == "Host" &&
            window.FindForTest<Modern.ValueSlider>("RoomClock") != null && window.FindForTest<NumberBox>("RoomSeats")?.Maximum == (open ? 104 : 32),
            "Multiplayer host uses this engine’s driver limit and shared time slider");
        check(online.IsEnabled && !online.Checked && !publish.Checked, "Internet hosting requires opt-in");
        var share = window.FindForTest<Tick>("ShareEvent")!;
        var classes = window.FindForTest<Tick>("MixedClasses")!;
        check(!share.Checked && !classes.Checked && window.FindForTest<TextButton>("OpenLobby")?.Text=="Open lobby",
            "Optional event ZIP sharing and additional vehicle classes start off");
        check(!window.FindForTest<TextButton>("Launch")!.IsEnabled && !window.FindForTest<TextButton>("LaunchVR")!.IsEnabled &&
            window.FindForTest<TextButton>("OpenLobby")!.IsEnabled, $"Both Host buttons wait for Open lobby (Vulkan={open})");
        online.Checked = true;
        check(publish.Checked, "Header Internet checkbox enables listing");
        publish.Checked = false;
        check(!online.Checked, "Host setting clears header Internet checkbox");
        publish.Checked = true;
        check(online.Checked, "Host setting enables header Internet checkbox");
        alias.Text = "Racer42";
        alias.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
        var savedName = Path.Combine(LauncherSettings.DataDirectory, "multiplayer-name.txt");
        check(File.Exists(savedName) && File.ReadAllText(savedName) == "Racer42", "Player name remembered locally");
        var paste = new DataObjectPastingEventArgs(new System.Windows.DataObject(DataFormats.UnicodeText,"A +host"),false,DataFormats.UnicodeText);
        alias.RaiseEvent(paste);
        check(paste.CommandCancelled, "Reject pasted commands in player names");
        alias.Text = "";
        alias.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
        check(File.ReadAllText(savedName) == "Racer42", "An empty player name cannot replace a saved name");
        alias.Text = "Racer42";
        Render(window, Path.Combine(shots, (open ? "Open-" : "") + "Host.png"));
        var mode = window.FindForTest<ComboBox>("MultiplayerEvent")!;
        mode.SelectedIndex = 1;
        check(!practice.IsEnabled && !qualify.IsEnabled, "Track Day locks the weekend schedule");
        mode.SelectedIndex = 2;
        check(window.FindForTest<ComboBox>("CoopSeason") != null && practice.IsEnabled && qualify.IsEnabled,
            "Co-op has a separate calendar and a configurable race weekend");
        mode.SelectedIndex = 0;
        practice.Checked = qualify.Checked = false;
        check(!window.FindForTest<NumberBox>("PracticeLength")!.IsEnabled && !window.FindForTest<NumberBox>("QualifyLength")!.IsEnabled,
            "Race-only disables both durations");
        practice.Checked = qualify.Checked = true;
        join.IsChecked = true;
        check(!online.IsEnabled && !online.Checked && !publish.Checked, "Leaving Host clears both Internet controls");
        check(window.FindForTest<TextButton>("LaunchVR")?.Text == "Join in VR" && window.FindForTest<SortableList>("LanRooms") != null,
            "Join uses the standard VR launch and LAN browser");
        if (open)
        {
            var selector = window.FindForTest<ComboBox>("MultiplayerEngine")!;
            var rooms = window.FindForTest<SortableList>("LanRooms")!;
            var item = new LanRoom(Guid.NewGuid(),"D3D9/1.255","Test room",34397,"SERIES","TRACK","5 laps",12,false,true);
            var board = new LobbyBoard("Host",8);
            using var chat = new EventTransfer(null,0,"",false,System.Net.IPAddress.Loopback,board);
            var waiting = item with {Id=Guid.NewGuid(),Started=false,LobbyCertificate=chat.Pin,Port=chat.Port-1};
            rooms.Fill([ListRow.Of(new LanEntry(waiting,System.Net.IPAddress.Loopback,4),("LAN",null))]);
            rooms.SelectedIndex = 0;
            var enter = window.FindForTest<TextButton>("JoinLobby")!;
            var roster = window.FindForTest<System.Windows.Controls.TextBox>("LobbyPlayers")!;
            var message = window.FindForTest<System.Windows.Controls.TextBox>("LobbyMessage")!;
            var history = window.FindForTest<System.Windows.Controls.TextBox>("LobbyHistory")!;
            enter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(()=>roster.Text.Contains("Racer42"),3000);
            check(enter.Text=="Leave lobby" && roster.Text.Contains("Host") && roster.Text.Contains("Racer42"),
                "Joining a waiting server displays the host and driver");
            message.Text = "Ready for practice!";
            window.FindForTest<TextButton>("LobbySend")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(()=>history.Text.Contains("Ready for practice!"),3000);
            check(history.Text.Contains("Ready for practice!"),"The launcher sends and displays chat before the game starts");
            Render(window,Path.Combine(shots,"Lobby.png"));
            var signal = window.FindForTest<TextBlock>("LobbySignal")!;
            check(signal.Text.Contains("Waiting") && message.IsEnabled,"Lobby waits before server startup");
            board.Server(true,1,0);
            board.Server(true,1,5000);
            Pump(()=>signal.Text.Contains("Server open"),6000);
            check(signal.Text.Contains("Server open") && message.IsEnabled && history.Text.Contains("Ready for practice!"),
                "Server launch keeps chat available and changes the starting lights");
            rooms.SelectedIndex = -1;
            check(roster.Text=="" && history.Text=="","Leaving clears the private lobby history");
            selector.SelectedIndex=1;
            rooms.Fill([ListRow.Of(new LanEntry(item,System.Net.IPAddress.Loopback,4),("LAN",null)),
                ListRow.Of(new LanEntry(item with { Engine = "Vulkan/22/" + new string('a',64), Port = 0 },null,0),("Internet",null))]);
            rooms.SelectedIndex = 0;
            check(selector.SelectedIndex == 0 && rooms.SelectedIndex == 0 && window.FindForTest<Modern.ValueSlider>("OpenClock") == null,
                "Choosing a 32-bit room changes the main engine and keeps the selected server");
            rooms.SelectedIndex = 1;
            check(alias.Text == "Racer42", "Switching engines keeps the multiplayer player name");
            check(selector.SelectedIndex == 1 && window.FindForTest<Modern.ValueSlider>("OpenClock") != null &&
                window.FindForTest<System.Windows.Controls.TextBox>("RoomAddress")!.Text.Length == 0,
                "Choosing an Internet room selects Vulkan without revealing an address");
            selector.SelectedIndex = 0;
            check(rooms.SelectedIndex < 0 && window.FindForTest<System.Windows.Controls.TextBox>("RoomAddress")!.Text.Length == 0,
                "Manual engine change clears the old target");
            var address = window.FindForTest<System.Windows.Controls.TextBox>("RoomAddress")!;
            Click(window,"DirectConnect");
            var saved = window.FindForTest<ComboBox>("FavouriteServers")!;
            address.Text = "192.0.2.1:34397";
            window.FindForTest<TextButton>("SaveFavourite")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            selector.SelectedIndex = 1;
            saved.SelectedIndex = 0;
            check(selector.SelectedIndex == 0 && address.Text == "192.0.2.1:34397", "A favourite restores the saved engine before direct join");
            window.FindForTest<TextButton>("RemoveFavourite")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            selector.SelectedIndex = 1;
        }
    }

    // Which interface opens: the Modern one, unless the Classic one was chosen.
    private static void Interface(Action<bool, string> check)
    {
        check(!new Choices().ClassicInterface, "the Modern interface is the default");
        LauncherSettings.Save(new Choices(ClassicInterface: true, ModernInterface: false));
        check(LauncherSettings.Load() is { ClassicInterface: true, ModernInterface: false }, "the interface choice and the Classic style are saved");
        File.Delete(LauncherSettings.SettingsPath);
        check(!LauncherSettings.Load().ClassicInterface, "settings from before the Modern interface open it");

        // Themes: Dark blue unless another was chosen; one the launcher does not know shows Dark blue and keeps the other settings.
        check(new Choices().Theme == Themes.DarkBlue && Themes.Current == Themes.DarkBlue, "the Modern interface opens in the Dark blue theme");
        check(Themes.Normalize("bohloney") == Themes.Bohloney && Themes.Normalize("RFACTOR") == Themes.RFactor && Themes.Normalize("Neon") == Themes.DarkBlue && Themes.Normalize(null) == Themes.DarkBlue,
            "theme names are matched without case, and an unknown one is Dark blue");
        File.WriteAllText(LauncherSettings.SettingsPath, "{ \"Mirrors\": 3, \"Theme\": \"Neon\" }");
        check(LauncherSettings.Load() is { Mirrors: 3, Theme: "Neon" }, "a theme from a later version does not reset the other settings");
        File.Delete(LauncherSettings.SettingsPath);
    }

    private static ModernWindow Open()
    {
        var window = new ModernWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        Pump(() => false, 300);
        return window;
    }

    // No install: every page is there, under its group, with collapsible sections that are remembered.
    private static void Empty(string shots, Action<bool, string> check)
    {
        LauncherSettings.Save(new Choices(Runtime: OpenXrRuntimes.SteamVr, Mirrors: 2, PadRumble: 150, Start: StartModes.Race, VrResolutionPercent: 80));
        File.Delete(LauncherSettings.WindowPath);
        var window = Open();
        try
        {
            check(SynchronizationContext.Current is DispatcherSynchronizationContext, "the Modern window brings its own synchronization context, so its awaits come back to its thread");
            check(window.PageKeys.SequenceEqual(Pages), "the Modern window has every page: " + string.Join(", ", window.PageKeys));
            check(window.CurrentPage == "Drive", "it opens on Quick drive");
            check(window.SectionHeadings.Count >= 20 && window.SectionHeadings.Select(h => h.Title).Distinct().Count() == window.SectionHeadings.Count,
                $"its pages have collapsible sections with unique titles ({window.SectionHeadings.Count})");
            foreach (var key in Pages)
            {
                window.ShowPage(key);
                check(window.CurrentPage == key && window.Content is Grid, $"page {key} opens");
                if (key == "Multiplayer") MultiplayerPage(window, shots, false, check);
            }
            var current = window.CurrentChoicesForTest();
            check(current is { Runtime: OpenXrRuntimes.SteamVr, Mirrors: 2, PadRumble: 150, Start: StartModes.Race, ClassicInterface: false, VrResolutionPercent: 80 },
                "the window shows the saved settings and keeps them");
            var resolution = window.FindForTest<Modern.ValueSlider>("VrResolution");
            var resolutionShown = resolution is { Value: 80 };
            if (resolution is not null)
            {
                resolution.Value = 83;
                var snapped = resolution.Value;
                resolution.Editor.Value = 121; // a drag between steps
                var dragged = resolution.Value;
                resolution.Value = 400;
                var top = resolution.Value;
                resolution.Value = 80;
                check(resolutionShown && snapped == 85 && dragged == 120 && top == Choices.MaxVrResolution && resolution.Editor.TickPlacement == System.Windows.Controls.Primitives.TickPlacement.BottomRight,
                    $"VR resolution is a slider in 5% steps from 50% to 150%, with ticks (80, 83 → {snapped}, drag 121 → {dragged}, 400 → {top})");
            }
            else check(false, "VR resolution is a slider");
            foreach (var name in new[] { "Install", "Profile", "Mod", "Car", "Track", "LaunchVR", "Launch", "Runtime", "ReplayRecord", "SetupsList", "ModList", "RecenterShortcut",
                         "PanelKey0", "VideoResolution", "DesktopFilter", "VrFilter", "ManageFilters", "ConfigureNeural", "NeuralScreenshot",
                         "LiveFilters", "GraphicsProfiles", "DesktopDepth", "VrDepth", "Apps", "AppsEdge", "FloatingApps",
                         "Championship", "CarsTiles", "TracksTiles", "LogText" })
                check(window.FindForTest<FrameworkElement>(name) is not null, $"the control {name} is there under its Classic name");
            check(window.FindForTest<Button>("LaunchVR") is { IsEnabled: false }, "without an install nothing can be launched");

            window.ShowPage("Drive");
            var engine = window.FindForTest<ComboBox>("Engine")!;
            engine.SelectedIndex = 1;
            check(window.PageKeys.SequenceEqual(Pages) &&
                  window.FindForTest<Modern.ValueSlider>("OpenClock") != null, "Open-rFactor uses the main window and time slider");
            foreach (var page in window.PageKeys.ToArray())
            {
                window.ShowPage(page);
                Pump(() => false, 50);
                Render(window, Path.Combine(shots, "Open-" + page + ".png"));
                if (page == "Multiplayer") MultiplayerPage(window, shots, true, check);
            }
            foreach (var name in new[] { "OpenCopyDrive", "OpenBundled", "OpenLiveFilters", "OpenPresetMirrors", "OpenRefresh", "OpenShader",
                         "OpenLanguage", "OpenWidescreen", "OpenMultiView", "PanelKey0", "PanelPad9", "PanelWheel12",
                         "OpenWet", "OpenAmbient", "OpenShadows", "OpenDirectNeural", "OpenFrameTrace",
                         "OpenExposure", "OpenAppsEdge", "OpenMirrorControls", "OpenMirrorEye", "OpenTimeMode", "OpenNearClip",
                         "OpenLoose", "OpenSpeed", "OpenWeather", "OpenDesktopMirrors", "OpenVrMirrors", "OpenHudWidth",
                         "OpenHudDistance", "OpenHudHeight", "OpenRuntime", "OpenAdapter", "OpenResolution", "OpenSamples" })
                check(window.FindForTest<FrameworkElement>(name) != null, $"The Open-rFactor setting {name} is still available");
            var vulkanWet = window.FindForTest<Modern.Tick>("OpenWet")!;
            var edge = window.FindForTest<ComboBox>("OpenAppsEdge")!;
            var floating = window.FindForTest<Modern.Tick>("OpenFloatingApps")!;
            check(floating.Checked, "Movable windows default on for Open-rFactor");
            floating.Checked = false;
            vulkanWet.Checked = false;
            edge.SelectedIndex = 3;
            var narrow = window.Width;
            foreach (var (theme, _) in Themes.All.Reverse())
            {
                window.FindForTest<RadioButton>("Theme-" + theme)!.IsChecked = true;
                foreach (var width in new[] { narrow, 1480d })
                {
                    window.Width = width;
                    foreach (var key in new[] { "Drive", "Video" })
                    {
                        window.ShowPage(key);
                        Pump(() => false, 40);
                        Render(window, Path.Combine(shots, $"Open-{key}-{theme}-{width:0}.png"));
                    }
                }
            }
            window.Width = narrow;
            window.ShowPage("Drive");
            window.FindForTest<ComboBox>("Engine")!.SelectedIndex = 0;
            check(window.PageKeys.SequenceEqual(Pages) && engine.SelectedIndex == 0, "Switching back restores all rFactor pages");
            engine.SelectedIndex = 1;
            check(!window.FindForTest<Modern.Tick>("OpenWet")!.Checked && !window.FindForTest<Modern.Tick>("OpenFloatingApps")!.Checked &&
                window.FindForTest<ComboBox>("OpenAppsEdge")!.SelectedIndex == 3,
                "Switching engines keeps unsaved Vulkan graphics and app choices");
            engine.SelectedIndex = 0;
            var installs = window.FindForTest<ComboBox>("Install")!;
            var other = Path.Combine(shots, "second install");
            Directory.CreateDirectory(Path.Combine(other, "GameData"));
            Directory.CreateDirectory(Path.Combine(other, "UIData"));
            File.WriteAllText(Path.Combine(other, "UIData", "UI.OSC"), "");
            installs.SelectedIndex = installs.Items.Add(new Option(other, other));
            engine.SelectedIndex = 1;
            check(window.FindForTest<System.Windows.Controls.TextBox>("OpenGameData")?.Text == other,
                "Modern refreshes the Open-rFactor folder after changing Direct3D installations");
            var group = new OpenSeries(new("Test.rfm","Sprint"));
            group.Cars.AddRange([new("A.veh","Alpha",Classes:"RC2"),new("B.veh","Beta",Classes:"RC3")]);
            group.Tracks.AddRange([new("Circuit.gdb","Short"),new("Circuit.gdb","Tour",Mount:"zip2")]);
            var any = new OpenSeries(new("ANY_DEV_ONLY.rfm","All Tracks and Vehicles"));
            any.Cars.AddRange(group.Cars);
            any.Tracks.AddRange(group.Tracks);
            var library = new OpenCatalog { Series={any,group}, Profiles={"Driver"} };
            window.OpenCatalogForTest(library);
            var openSeries = window.FindForTest<ComboBox>("OpenSeries")!;
            var openCar = window.FindForTest<ComboBox>("OpenCar")!;
            var openTrack = window.FindForTest<ComboBox>("OpenTrack")!;
            openSeries.SelectedItem=any;
            Ui.SelectValue(openTrack,@"ZIP2\CIRCUIT.SCN");
            Ui.SelectValue(openCar,"B.VEH");
            check(ReferenceEquals(openSeries.SelectedItem,group) && Ui.Selected(openCar)=="B.VEH" && Ui.Selected(openTrack)==@"ZIP2\CIRCUIT.SCN",
                "Vulkan Quick drive chooses the car's series and preserves the exact mounted layout");
            check(library.SeriesForCar(any,any.Cars[1] with {Mount="another"},any.Tracks[0])==null,
                "A different mounted copy of a vehicle cannot select a series");
            var otherGroup = new OpenSeries(new("Second.rfm","Second")) { Cars={any.Cars[1]}, Tracks={any.Tracks[0]} };
            library.Series.Add(otherGroup);
            check(library.SeriesForCar(any,any.Cars[1],any.Tracks[0])==null,"Ambiguous series are left for the driver to choose");
            library.Series.Remove(otherGroup);
            openSeries.SelectedItem=any;
            window.ShowPage("Multiplayer");
            Click(window,"DirectConnect");
            Click(window,"LobbyDrive");
            window.FindForTest<ComboBox>("LobbyCar")!.SelectedIndex=1;
            check(Ui.Selected(window.FindForTest<ComboBox>("LobbySeries")!)=="Test.rfm" && ReferenceEquals(openSeries.SelectedItem,any),
                "Vulkan lobby picker proposes the car's series without changing Quick drive before Apply");
            window.FindForTest<ComboBox>("LobbyTrack")!.SelectedIndex=1;
            Click(window,"LobbyApply");
            check(window.CurrentPage=="Multiplayer" && Ui.Selected(window.FindForTest<ComboBox>("OpenCar")!)=="B.VEH" &&
                Ui.Selected(window.FindForTest<ComboBox>("OpenTrack")!)==@"ZIP2\CIRCUIT.SCN",
                "Vulkan lobby choice syncs Quick drive including the selected track mount");
            engine.SelectedIndex = 0;
            installs.Items.Clear();
            var recording = window.SectionHeadings.Single(h => h.Title == "Recording");
            recording.Collapsed = true;
            check(window.WindowPreferences.Collapsed().Contains("Recording"), "a collapsed section is remembered");
            window.Width = 1300;
            Pump(() => false, 100);
        }
        finally { window.Close(); }
        check(LauncherSettings.LoadWindow() is { Width: 1300 } saved && saved.Collapsed().Contains("Recording"), "the window size and collapsed sections are saved");
        var reopened = Open();
        try
        {
            check(reopened.SectionHeadings.Single(h => h.Title == "Recording").Collapsed && Math.Abs(reopened.Width - 1300) < 1,
                "reopened, the window has its size and the section stays collapsed");
            reopened.ApplyCollapsedSections(null);
            check(!reopened.SectionHeadings.Any(h => h.Collapsed), "sections open again");
            Render(reopened, Path.Combine(shots, "empty-drive.png"));
        }
        finally { reopened.Close(); }
    }

    // Quick drive's find boxes (ProJict ce872eed): the words typed drop down the matching cars, by name or
    // what else is known of them; a pick selects it in the list, which itself keeps every car.
    private static void FindOnQuickDrive(string shots, ModernWindow window, DriveContent content, ComboBox car, ComboBox track, Action<bool, string> check)
    {
        var series = window.FindForTest<ComboBox>("Mod")!;
        var original = Ui.Selected(series);
        var card = window.DriveCardControlForTest(false)!;
        var all = car.Items.Count;
        var before = car.SelectedItem as Option;
        var target = car.Items.OfType<Option>().LastOrDefault(o => !ReferenceEquals(o, before));
        if (target is null) { check(false, "Quick drive lists at least two cars to find"); return; }
        var words = content.SearchText(target.Value, false);
        var team = content.CarEntries.FirstOrDefault(e => e.Path.Equals(target.Value, StringComparison.OrdinalIgnoreCase))?.Car.Team ?? "";
        card.Find.Text = target.Label.ToUpperInvariant();
        Pump(() => false, 50);
        var found = card.Matches.Items.OfType<Option>().ToList();
        check(card.MatchesShown && found.Contains(target) && found.All(o => DriveSearch.Matches(o, DriveSearch.Words(target.Label), content.SearchText(o.Value, false))) &&
              car.Items.Count == all && ReferenceEquals(car.SelectedItem, before),
            $"typing a car's name drops down what matches, in any case ({found.Count} for '{target.Label}'), and leaves the list and its selection alone");
        if (team.Length > 0 && !target.Label.Contains(team, StringComparison.CurrentCultureIgnoreCase))
        {
            card.Find.Text = team;
            Pump(() => false, 50);
            check(card.Matches.Items.OfType<Option>().Contains(target), $"a car is found by its team too ({team})");
        }
        var word = target.Label.Split(' ', StringSplitOptions.RemoveEmptyEntries).OrderByDescending(w => w.Length).First();
        card.Find.Text = word.Length > 4 ? word[..4].ToLowerInvariant() : word;
        Pump(() => false, 100);
        RenderFind(window, card, Path.Combine(shots, "drive-find.png"));
        card.Find.Text = target.Label;
        card.Pick(target);
        Pump(() => false, 50);
        check(Ui.Selected(car) == target.Value && card.Find.Text.Length == 0 && !card.MatchesShown && track.Items.Count > 0,
            $"picking a match selects that car on Quick drive and empties the find box ({target.Label})");
        card.Find.Text = "zzqx-nothing-matches";
        Pump(() => false, 50);
        check(card.MatchesShown && !card.Matches.Items.OfType<Option>().Any() && Ui.Selected(car) == target.Value, "a search that matches nothing says so");
        card.Find.Text = "";
        check(!card.MatchesShown && words.Length > 0, "an empty find box shows nothing");
        if (original != null) Ui.SelectValue(series,original);
        if (before is not null) Ui.SelectValue(car,before.Value);
        Pump(() => false, 50);
    }

    // Ratings (ProJict fbf9c292): Quick drive's card rates the car; its tile in Cars shows it, and its details
    // there change it too.
    private static void RateOnQuickDrive(ModernWindow window, ComboBox car, Action<bool, string> check)
    {
        var card = window.DriveCardControlForTest(false)!;
        if (Ui.Selected(car) is not { } value) { check(false, "Quick drive has a car to rate"); return; }
        var first = card.Rating.Value;
        card.Rating.Rate(4);
        var saved = Ratings.Get(value, false);
        var inBrowser = window.BrowserRatingForTest(false, value).Tile;
        window.SelectInBrowserForTest(false, value);
        window.RateInBrowserForTest(false, 3);
        var afterDetails = (Ratings.Get(value, false), card.Rating.Value, window.BrowserRatingForTest(false, value));
        window.RateInBrowserForTest(false, 4);
        check(first == 0 && saved == 4 && inBrowser == 4 && afterDetails is (3, 3, (3, 3)) && card.Rating.Value == 4 && Ratings.Get(value, false) == 4,
            $"the car card rates Quick drive's car (4 → saved {saved}, its tile {inBrowser}); its details in Cars change it everywhere ({afterDetails})");
    }

    private static void Click(ModernWindow window,string name) =>
        window.FindForTest<TextButton>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void ResizeLobby(ModernWindow window, string shots, string mode, Action<bool,string> check)
    {
        var saved = (window.Width,window.Height);
        var preview = window.FindForTest<TextBlock>("ServerSignal")!;
        var history = window.FindForTest<TextBox>("LobbyHistory")!;
        var players = window.FindForTest<TextBox>("LobbyPlayers")!;
        var input = window.FindForTest<TextBox>("LobbyMessage")!;
        var lobby = window.FindForTest<Border>("LobbyCard")!;
        var server = window.FindForTest<Border>("ServerPreviewCard")!;
        var page = window.FindForTest<ScrollViewer>("MultiplayerPage")!;
        double Bottom(FrameworkElement element) => element.TranslatePoint(new Point(0,element.ActualHeight),window).Y;
        bool FillsPage() => Math.Abs(Bottom(lobby)-Bottom(server)) < 2 && Bottom(page)-Bottom(lobby) is >= 0 and < 44 &&
            Bottom(lobby)-Bottom(input) is >= 0 and < 75 && Math.Abs(Bottom(history)-Bottom(players)) < 2 &&
            Bottom(input)-Bottom(history) is >= 30 and < 60;
        input.Text = "Ready for practice?";
        // 4K at 150% display scaling, then a smaller desktop window.
        (window.Width,window.Height) = (2520,1360);
        Pump(()=>false,200);
        Render(window,Path.Combine(shots,mode+"LobbyWide.png"));
        var edge = preview.TranslatePoint(new Point(preview.ActualWidth,0),window).X;
        check(history.TranslatePoint(new Point(),window).X > edge && players.TranslatePoint(new Point(),window).X > edge &&
            players.TranslatePoint(new Point(players.ActualWidth,0),window).X > window.ActualWidth-120 &&
            history.ActualHeight > 250, mode+" uses the right side for lobby chat and players on a wide display");
        check(FillsPage(),mode+" extends chat, player list and server preview down to the footer");
        var tall = history.ActualHeight;
        window.Height = 900;
        Pump(()=>false,150);
        check(FillsPage() && tall-history.ActualHeight > 400,mode+" keeps both cards aligned after a height-only resize");
        (window.Width,window.Height) = (1440,900);
        Pump(()=>false,150);
        check(input.TranslatePoint(new Point(0,input.ActualHeight),window).Y < preview.TranslatePoint(new Point(),window).Y &&
            history.ActualHeight < 150 && input.Text=="Ready for practice?", mode+" stacks the lobby above the event and keeps the unsent message");
        input.Clear();
        (window.Width,window.Height) = saved;
    }

    private static void ReceiveWaitingEvent(ModernWindow window, string shots, LanRoom server, Action<bool,string> check)
    {
        var board = new LobbyBoard("Host",8);
        using var service = new EventTransfer(null,0,"",false,System.Net.IPAddress.Loopback,board);
        var lobby = server with { Id=Guid.NewGuid(), Port=service.Port-1, LobbyCertificate=service.Pin, Started=false };
        var initial = new LobbySetup(0,server.Series,"KODI_60",server.Track,"|RC2",null);
        board.SetEvent(initial);
        var rooms = window.FindForTest<SortableList>("LanRooms")!;
        rooms.Fill([ListRow.Of(new LanEntry(lobby,System.Net.IPAddress.Loopback,4),("LAN",null))]);
        rooms.SelectedIndex = 0;
        var join = window.FindForTest<TextButton>("Launch")!;
        var joinVr = window.FindForTest<TextButton>("LaunchVR")!;
        check(!join.IsEnabled && !joinVr.IsEnabled,"A waiting server disables both game launch buttons");
        var ready = window.FindForTest<TextButton>("LobbyReady")!;
        var status = window.FindForTest<TextBlock>("LobbyEvent")!;
        var download = window.FindForTest<TextButton>("LobbyDownload")!;
        check(!join.IsEnabled && !joinVr.IsEnabled && window.FindForTest<TextButton>("JoinLobby")!.IsEnabled,
            "Join lobby remains available while the server is waiting");
        Click(window,"JoinLobby");
        Pump(()=>ready.IsEnabled && status.Text.Contains("KODI_60"),4000);
        check(ready.IsEnabled && !Ui.IsShown(download),"Installed event enables Ready without a lobby download");
        Click(window,"LobbyReady");
        Pump(()=>board.Ready==1,4000);
        check(board.Ready==1,"Host receives readiness for the current event");
        ResizeLobby(window,shots,"Join",check);
        check(board.Ready==1 && ready.Text=="Cancel ready","Resizing keeps the guest ready");
        var zip = Path.Combine(shots,"fixture-event.zip");
        File.WriteAllText(zip,"fixture");
        service.Attach(zip,"");
        board.SetEvent(initial with { Track="NEW_LAYOUT",Offer=service.Offer });
        Pump(()=>Ui.IsShown(download),4000);
        check(status.Text.Contains("NEW_LAYOUT") && !ready.IsEnabled && ready.Text=="Ready" && Ui.IsShown(download) &&
            window.FindForTest<TextButton>("JoinLobby")!.Text=="Leave lobby",
            "Missing content appears as an opt-in download in the connected lobby");
        Render(window,Path.Combine(shots,"LobbyDownload.png"));
        board.SetEvent(initial);
        Pump(()=>ready.IsEnabled && !Ui.IsShown(download),4000);
        check(ready.IsEnabled && !Ui.IsShown(download) && board.Ready==0,"Returning to installed content drops the old offer and requires fresh readiness");
        check(!join.IsEnabled && !joinVr.IsEnabled,"Being ready does not start the server");
        board.Server(true,1,0);
        board.Server(true,1,5000);
        Pump(()=>join.IsEnabled && joinVr.IsEnabled,4000);
        check(join.IsEnabled && joinVr.IsEnabled,"A started LAN lobby enables both game launch buttons");
        board.Server(false,null,6000,ended:true);
        Pump(()=>!join.IsEnabled && !joinVr.IsEnabled,4000);
        check(!join.IsEnabled && !joinVr.IsEnabled && ready.IsEnabled &&
            window.FindForTest<TextButton>("JoinLobby")!.Text=="Leave lobby",
            "A stopped game removes both Join actions without dropping the guest");
        rooms.SelectedIndex = -1;
    }

    private static void ChangeWaitingEvent(ModernWindow window, string shots, LanRoom server, Action<bool,string> check)
    {
        var quickSeries = window.FindForTest<ComboBox>("Mod")!;
        var quickCar = window.FindForTest<ComboBox>("Car")!;
        var quickTrack = window.FindForTest<ComboBox>("Track")!;
        var before = (Ui.Selected(quickSeries),Ui.Selected(quickCar),Ui.Selected(quickTrack));
        window.FindForTest<RadioButton>("HostMode")!.IsChecked = true;
        var series = window.FindForTest<ComboBox>("LobbySeries")!;
        var car = window.FindForTest<ComboBox>("LobbyCar")!;
        var track = window.FindForTest<ComboBox>("LobbyTrack")!;
        Click(window,"LobbyDrive");
        Ui.SelectValue(series,server.Series+".rfm");
        car.SelectedItem = car.Items.OfType<OpenItem>().First(i=>LanRoom.ContentId(i.Id)=="KODI_60");
        Click(window,"LobbyApply");
        check(window.CurrentPage=="Multiplayer" && Ui.Selected(quickCar)!.EndsWith("KODI_60.VEH"),"Picker applies directly to Quick drive");
        var host = window.FindForTest<TextButton>("Launch")!;
        var hostVr = window.FindForTest<TextButton>("LaunchVR")!;
        var share = window.FindForTest<Tick>("ShareEvent")!;
        var gamePort = window.FindForTest<NumberBox>("GamePort")!;
        check(!host.IsEnabled && !hostVr.IsEnabled,"A valid event still needs an open lobby before hosting");
        share.Checked = true;
        gamePort.Value = LanLobby.DiscoveryPort;
        Click(window,"OpenLobby");
        check(window.WaitingForTest == null && !host.IsEnabled && !hostVr.IsEnabled &&
            window.FindForTest<TextButton>("OpenLobby") is { IsEnabled:true, Text:"Open lobby" },
            "Failed lobby preparation keeps both Host buttons disabled and allows retry");
        share.Checked = false;
        var socket = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
        socket.Start();
        int port = ((System.Net.IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        gamePort.Value = port-1;
        Click(window,"OpenLobby");
        var ad = window.WaitingForTest!;
        check(ad?.LobbyCertificate != null,"Host opens a loopback waiting lobby");
        check(host.IsEnabled && hostVr.IsEnabled,"Opening a lobby without sharing enables both Host buttons");
        window.FindForTest<RadioButton>("JoinMode")!.IsChecked=true;
        check(window.WaitingForTest?.Id == ad!.Id && !window.FindForTest<TextButton>("Launch")!.IsEnabled &&
            !window.FindForTest<TextButton>("LaunchVR")!.IsEnabled, "Browsing does not close or join the host's own waiting event");
        window.FindForTest<RadioButton>("HostMode")!.IsChecked=true;
        check(window.WaitingForTest?.Id == ad.Id && window.FindForTest<TextButton>("OpenLobby")!.Text=="Close lobby" &&
            host.IsEnabled && hostVr.IsEnabled,
            "Returning to Host preserves the open lobby");
        var poll = new LobbyPoll(Guid.NewGuid(),"Friend",true,"Hello",Guid.NewGuid());
        LobbyView Read() => EventTransfer.Chat(ad!.LobbyCertificate!,System.Net.IPAddress.Loopback,port,"",poll,CancellationToken.None).GetAwaiter().GetResult();
        check(Read().Setup is { Car:"KODI_60",Revision:0 },"Host advertises the confirmed car over TLS");
        ResizeLobby(window,shots,"Host",check);
        check(window.WaitingForTest?.Id==ad.Id && host.IsEnabled && hostVr.IsEnabled,"Resizing preserves the open lobby and both Host actions");
        Click(window,"LobbyEdit");
        check(!host.IsEnabled && !hostVr.IsEnabled,"An unconfirmed event change blocks hosting");
        car.SelectedIndex=0;
        Click(window,"LobbyCancel");
        check(host.IsEnabled && hostVr.IsEnabled,"Cancelling an edit restores hosting for the prepared event");
        check(Read().Setup?.Revision==0 && Ui.Selected(quickCar)!.EndsWith("KODI_60.VEH"),"Cancel keeps the current lobby and offline selection");
        Click(window,"LobbyEdit");
        car.SelectedItem = car.Items.OfType<OpenItem>().First(c=>Multiplayer.PrimaryClass(c.Classes) is { } primary && primary!="RC2");
        track.SelectedIndex = track.Items.Count-1;
        var nextCar = (OpenItem)car.SelectedItem;
        var nextTrack = (OpenItem)track.SelectedItem;
        Pump(()=>false,200);
        Render(window,Path.Combine(shots,"LobbyPicker.png"));
        Click(window,"LobbyApply");
        var update = Read();
        check(window.CurrentPage=="Multiplayer" && window.WaitingForTest?.Id==ad!.Id && update.Setup?.Revision==1 &&
            update.Setup.Track==LanRoom.ContentId(nextTrack.Id) && update.Setup.Car==LanRoom.ContentId(nextCar.Id) &&
            Ui.Selected(quickCar)==nextCar.Id && Ui.Selected(quickTrack)==nextTrack.Id &&
            update.Messages[0].Contains("Hello") && update.Players.Length==2 && !update.Players[1].Contains("Ready"),
            "Changing an open event preserves the connection, lobby ID and chat while resetting readiness");
        check(host.IsEnabled && hostVr.IsEnabled,"Confirming the updated event restores hosting");
        Click(window,"OpenLobby");
        check(!host.IsEnabled && !hostVr.IsEnabled,"Closing the lobby requires opening it again before hosting");
        window.FindForTest<RadioButton>("JoinMode")!.IsChecked=true;
        Ui.SelectValue(quickSeries,before.Item1!);
        Ui.SelectValue(quickCar,before.Item2!);
        Ui.SelectValue(quickTrack,before.Item3!);
    }

    // Two launcher pages, their real TLS lobby and a local game-query responder.
    // Capture launch requests instead of starting either game.
    private static void RetryLobby(string game, DriveContent content, Modern.MultiplayerPage.Drive drive, Action<bool,string> check)
    {
        List<(bool Vr,Multiplayer Game,string Password)> launches = [];
        Modern.MultiplayerPage Page(string name)
        {
            var page = new Modern.MultiplayerPage(() => null,() => drive,() => content,
                (vr,room,password) => { launches.Add((vr,room,password)); return true; },
                (_,_,_) => { },_ => { },() => game,() => { });
            page.ShowMultiplayer();
            Ui.Find<TextBox>(page.Content,"MultiplayerPlayerName")!.Text = name;
            return page;
        }
        var host = Page("Host");
        var guest = Page("Guest");
        void Press(Modern.MultiplayerPage page,string name) =>
            Ui.Find<TextButton>(page.Content,name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        using var stop = new CancellationTokenSource();
        try
        {
            Ui.Find<RadioButton>(host.Content,"HostMode")!.IsChecked = true;
            using var socket = new TcpListener(IPAddress.Loopback,0);
            socket.Start();
            int port = ((IPEndPoint)socket.LocalEndpoint).Port-1;
            socket.Stop();
            Ui.Find<NumberBox>(host.Content,"GamePort")!.Value = port;
            Ui.Find<PasswordBox>(host.Content,"RoomPassword")!.Password = "Pass";
            Press(host,"OpenLobby");
            var ad = host.WaitingForTest!;
            guest.ServersForTest(new LanEntry(ad,IPAddress.Loopback,2));
            Ui.Find<SortableList>(guest.Content,"LanRooms")!.SelectedIndex = 0;
            Ui.Find<PasswordBox>(guest.Content,"RoomPassword")!.Password = "Pass";
            var ready = Ui.Find<TextButton>(guest.Content,"LobbyReady")!;
            var feed = Ui.Find<TextBox>(guest.Content,"LobbyHistory")!;
            Press(guest,"JoinLobby");
            Pump(()=>ready.IsEnabled,4000);
            host.LaunchMultiplayer(false);
            host.FinishSession();
            Pump(()=>feed.Text.Contains("cancelled"),4000);
            check(launches.Count==1 && host.CanLaunch && host.WaitingForTest==ad && feed.Text.Contains("cancelled") &&
                Ui.Find<TextButton>(guest.Content,"JoinLobby")!.Text=="Leave lobby",
                "Failed host start keeps the same room, certificate, password and guest");

            Ui.Find<Tick>(guest.Content,"LobbyReadyVR")!.Checked = true;
            Press(guest,"LobbyReady");
            host.LaunchMultiplayer(false);
            using var gamePort = new UdpClient(new IPEndPoint(IPAddress.Loopback,port));
            using var query = new UdpClient(new IPEndPoint(IPAddress.Loopback,port-100));
            var status = new byte[623];
            "rFactor\0"u8.CopyTo(status);
            BitConverter.GetBytes((ushort)port).CopyTo(status,21);
            BitConverter.GetBytes((ushort)(port-100)).CopyTo(status,23);
            status[207]=1;
            status[208]=(byte)ad.Seats;
            var replies = Task.Run(async () => {
                try
                {
                    while (true)
                    {
                        var request = await query.ReceiveAsync(stop.Token);
                        await query.SendAsync(status,request.RemoteEndPoint,stop.Token);
                    }
                }
                catch (OperationCanceledException) { }
            });
            Pump(()=>feed.Text.Contains("join in"),4500);
            check(feed.Text.Contains("join in") && !guest.CanLaunch && launches.Count==2,
                "A responsive server starts the chat countdown with Join still disabled");
            Pump(()=>guest.InSession,8000);
            var input = Ui.Find<TextBox>(host.Content,"LobbyMessage")!;
            input.Text = "Welcome back";
            Press(host,"LobbySend");
            Pump(()=>feed.Text.Contains("Welcome back"),4000);
            check(guest.InSession && launches is [_,{Password:"Pass",Game.AutoLoadCircuit:false},
                {Vr:true,Game.Host:false,Game.AutoLoadCircuit:true,Password:"Pass"}] &&
                input.IsEnabled && feed.Text.Contains("Welcome back") && Ui.Find<TextBox>(guest.Content,"LobbyMessage")!.IsEnabled,
                "Ready auto-joins once in the chosen mode and both pages retain live chat");
            stop.Cancel();
            replies.GetAwaiter().GetResult();
            host.FinishSession();
            guest.FinishSession();
            Pump(()=>!guest.CanLaunch,4000);
            check(!guest.CanLaunch && host.CanLaunch && host.WaitingForTest==ad && launches.Count==3 &&
                feed.Text.Contains("stopped") && ready.Text=="Ready","Ending a hosted race disarms auto-join and restores the lobby");
        }
        finally { stop.Cancel(); host.EndLobby(); guest.EndLobby(); }
    }

    private static void WithInstall(string shots, string game, Action<bool, string> check)
    {
        var content = DriveContent.Load(game);
        LauncherSettings.Save(new Choices(AddedInstalls: [game], SelectedInstall: game));
        File.Delete(LauncherSettings.WindowPath);
        var window = Open();
        List<string> testShots = [];
        try
        {
            var launch = window.FindForTest<Button>("LaunchVR")!;
            Pump(() => launch.IsEnabled, 60000);
            var mod = window.FindForTest<ComboBox>("Mod")!;
            var car = window.FindForTest<ComboBox>("Car")!;
            var track = window.FindForTest<ComboBox>("Track")!;
            check(launch.IsEnabled && mod.Items.Count == content.Mods.Count() && car.Items.Count > 0 && track.Items.Count > 0,
                "with an install Quick drive fills in and Launch VR is enabled");
            if (content.FindMod("ANY_DEV_ONLY.rfm") is { } eventSeries &&
                eventSeries.Cars.FirstOrDefault(c=>c.FileName.Equals("Kodi_60.veh",StringComparison.OrdinalIgnoreCase)) is { } kodi &&
                eventSeries.Tracks.FirstOrDefault() is { } eventTrack)
            {
                window.ShowPage("Multiplayer");
                var server = new LanRoom(Guid.NewGuid(),"D3D9/1.255","Weekend",34397,"ANY_DEV_ONLY",
                    LanRoom.ContentId(eventTrack.ScnPath),"Race",12,false,true,CarFilter:"|RC2");
                var rooms = window.FindForTest<SortableList>("LanRooms")!;
                // Optional real-mod regression. Only expect a warning on installations
                // where the catch-all series actually lacks the texture.
                if (eventSeries.Cars.FirstOrDefault(c=>c.Drivable && c.Classes=="Impreza_2000") is { } subaru &&
                    CarDependencies.Warning(eventSeries.VehiclesDir,subaru.Path)?.Contains("undershadow",StringComparison.OrdinalIgnoreCase)==true)
                {
                    if (content.FindMod("WRC_SUBARU.rfm") is { } wrc && CarDependencies.SeriesWarning(game,wrc)==null &&
                        wrc.Tracks.Contains(eventTrack) && wrc.Cars.Contains(subaru))
                    {
                        var vehicle = Path.GetRelativePath(game,subaru.Path).ToUpperInvariant();
                        var eventLayout = Path.GetRelativePath(game,eventTrack.ScnPath).ToUpperInvariant();
                        Ui.SelectValue(mod,eventSeries.FileName);
                        Ui.SelectValue(track,eventLayout);
                        Ui.SelectValue(car,vehicle);
                        check(Ui.Selected(mod)==wrc.FileName && Ui.Selected(car)==vehicle && Ui.Selected(track)==eventLayout,
                            "Quick drive selects the Subaru series and preserves car and track");
                        Ui.SelectValue(mod,eventSeries.FileName);
                        Ui.SelectValue(car,Path.GetRelativePath(game,kodi.Path));
                        Ui.SelectValue(mod,eventSeries.FileName);
                        Click(window,"DirectConnect");
                        Click(window,"LobbyDrive");
                        var picker = window.FindForTest<ComboBox>("LobbyCar")!;
                        picker.SelectedItem = picker.Items.OfType<OpenItem>().First(i=>i.Id==vehicle);
                        check(Ui.Selected(window.FindForTest<ComboBox>("LobbySeries")!)==wrc.FileName && Ui.Selected(mod)==eventSeries.FileName,
                            "A staged Subaru selection changes only the lobby picker");
                        Click(window,"LobbyApply");
                        check(Ui.Selected(mod)==wrc.FileName && Ui.Selected(car)==vehicle && Ui.Selected(track)==eventLayout,
                            "Confirming the Subaru event also applies its series to Quick drive");
                    }
                    var rally = server with { Id=Guid.NewGuid(), CarFilter="|Impreza_2000" };
                    rooms.Fill([ListRow.Of(new LanEntry(rally,System.Net.IPAddress.Loopback,2),("LAN",null))]);
                    rooms.SelectedIndex = 0;
                    var warning = window.FindForTest<TextBlock>("MultiplayerCarWarning")!;
                    Pump(()=>Ui.IsShown(warning),3000);
                    check(Ui.IsShown(warning) && warning.Text.Contains("undershadow",StringComparison.OrdinalIgnoreCase),
                        "A guest sees the selected Subaru's missing shadow before launching rFactor");
                    Render(window,Path.Combine(shots,"MultiplayerCarWarning.png"));
                    rooms.SelectedIndex = -1;
                }
                var browserServer = server;
                if (content.FindMod("WRC_SUBARU.rfm") is { } rallySeries &&
                    rallySeries.Cars.FirstOrDefault(c=>c.FileName.Equals("07SRTI16.veh",StringComparison.OrdinalIgnoreCase)) is { } impreza &&
                    rallySeries.Tracks.FirstOrDefault(t=>LanRoom.ContentId(t.ScnPath)=="SUZUKA-2005_WEST") is { } suzuka &&
                    Multiplayer.PrimaryClass(impreza.Classes) is { } vehicleClass)
                {
                    Ui.SelectValue(mod,rallySeries.FileName);
                    Ui.SelectValue(track,Path.GetRelativePath(game,suzuka.ScnPath));
                    Ui.SelectValue(car,Path.GetRelativePath(game,impreza.Path));
                    browserServer = server with { Series="WRC_SUBARU",Track=LanRoom.ContentId(suzuka.ScnPath),CarFilter="|"+vehicleClass };
                }
                ServerBrowser(window,browserServer,shots,check);
                rooms.Fill([ListRow.Of(new LanEntry(server,System.Net.IPAddress.Loopback,2),("LAN",null))]);
                rooms.SelectedIndex = 0;
                var eligibleCars = window.FindForTest<ComboBox>("AssignedCar")!;
                check(eligibleCars.SelectedItem is OpenItem && eligibleCars.Items.OfType<OpenItem>().Any(c=>c.Id==kodi.Path) &&
                    eligibleCars.Items.OfType<OpenItem>().All(c=>RfFilter.Words(c.Classes).Contains("RC2")),
                    "Restricted server automatically selects an eligible installed car and lists only RC2");
                var lobby = new Multiplayer("127.0.0.1",34397,"",12,0,0,0,0,new(),CarFilter:"|RC2",
                    Assigned:new(eventSeries.FileName,kodi.Path,eventTrack.ScnPath));
                var plan = LaunchPlan.Network(lobby,game,"Player",false,content,DriveContent.QuickDrive,null,null,new(),[],new());
                check(plan.Lobby == lobby && plan.ProxyEnvironment?.GetValueOrDefault("RF1VR_RACE_SKY")=="1" &&
                    !plan.ProxyEnvironment.ContainsKey("RF1VR_VISUAL_TIME"),"32-bit multiplayer follows the server clock");
                check(plan.QuickRfm == null && plan.Selection["Vehicle File"].EndsWith("KODI_60.VEH") &&
                    plan.Selection["Game Description"]==eventSeries.FileName && plan.CareerVehicle==plan.Selection["Vehicle File"],
                    "32-bit guest stages the server series and assigned car even without a Quick drive selection");
                var readyPlan = LaunchPlan.Network(lobby with { AutoLoadCircuit=true },game,"Player",false,content,
                    DriveContent.QuickDrive,null,null,new(),[],new());
                check(plan.ProxyEnvironment?.ContainsKey("RF1VR_READY_VEHICLE")==false &&
                    readyPlan.ProxyEnvironment?.GetValueOrDefault("RF1VR_READY_VEHICLE")==plan.Selection["Vehicle File"],
                    "Only a Ready auto-join requests Load Circuit for the locally assigned vehicle");
                rooms.SelectedIndex = -1;
                ReceiveWaitingEvent(window,shots,server,check);
                ChangeWaitingEvent(window,shots,server,check);
                RetryLobby(game,content,new("Player",eventSeries.FileName,Path.GetRelativePath(game,eventTrack.ScnPath),
                    kodi.Description,eventTrack.TrackName,null,Path.GetRelativePath(game,kodi.Path)),check);
                window.ShowPage("Drive");
            }
            check(window.FindForTest<ListView>("ModList")?.Items.Count == content.ModRows.Count(), "the Mods page lists the install's mods");
            Ui.SelectValue(window.FindForTest<ComboBox>("DesktopFilter")!, "natural");
            Ui.SelectValue(window.FindForTest<ComboBox>("VrFilter")!, "vivid");
            window.FindForTest<Tick>("LiveFilters")!.Checked = true;
            check(window.CurrentChoicesForTest().For(game).Video is { DesktopFilter: "natural", VrFilter: "vivid", LiveFilters: true },
                "Modern saves both Video filter selections and live switching");
            DepthTests.CheckProfileUi(game,window.CurrentChoicesForTest,window.ApplyGraphicsProfile,check);
            check(window.DriveCardForTest(false).Name.Length > 0 && window.DriveCardForTest(true).Name.Length > 0, "the car and track cards name the selection");
            var clock = window.FindForTest<RFactor1VR.Modern.ValueSlider>("RaceStartTime")!;
            var timeMode = window.FindForTest<ComboBox>("TimeMode")!;
            var original = clock.Value;
            var mode = timeMode.SelectedIndex;
            if (clock.IsEnabled)
            {
                clock.Value = original == 845 ? 846 : 845;
                var oldSize = (window.Width, window.Height);
                window.Width = 1400; window.Height = 900;
                Pump(() => false, 180);
                Render(window, Path.Combine(shots, "drive-time.png"));
                (window.Width, window.Height) = oldSize;
                check(timeMode.SelectedIndex == 0 && window.RaceChangesForTest().Single().Key == "Practice1StartingTime",
                    "dragging the practice clock selects a fixed time and changes just practice");
                window.FindForTest<RadioButton>("Start-race")!.IsChecked = true;
                var race = clock.Value;
                var raceMode = timeMode.SelectedIndex;
                clock.Value = race == 0 ? 1439 : 0;
                check(window.RaceChangesForTest().Count == 2 && window.RaceChangesForTest().ContainsKey("QUICK RaceStartingTime"),
                    "the race clock keeps a separate start time");
                clock.Value = race;
                timeMode.SelectedIndex = raceMode;
                window.FindForTest<RadioButton>("Start-practice")!.IsChecked = true;
                clock.Value = original;
                timeMode.SelectedIndex = mode;
                check(window.RaceChangesForTest().Count == 0, "restoring both clocks leaves the profile unchanged");
            }
            FindOnQuickDrive(shots, window, content, car, track, check);
            RateOnQuickDrive(window, car, check);
            foreach (var isTrack in new[] { false, true })
            {
                var key = isTrack ? "Track" : "Car";
                var selector = isTrack ? track : car;
                var selected = Ui.Selected(selector)!;
                var card = window.DriveCardControlForTest(isTrack)!;
                if (isTrack) card.Rating.Rate(4);
                var quickFilter = window.FindForTest<ComboBox>(key + "RatingFilter")!;
                var filteredList = window.FindForTest<ComboBox>(key + "RatedOptions")!;
                quickFilter.SelectedIndex = 4; // three, not at least three
                check(filteredList.Items.Count == 0 && Ui.Selected(selector) == selected, $"{key}: no matches leave Quick drive unchanged");
                quickFilter.SelectedIndex = 5;
                check(filteredList.Items.Count == 1 && Ui.Selected(filteredList) == selected, $"{key}: Quick drive lists only exact ratings");
                window.ShowPage(key + "s");
                var browserFilter = window.FindForTest<ComboBox>(key + "sRatingFilter")!;
                browserFilter.SelectedIndex = 4;
                check(window.BrowserForTest(isTrack, "").Shown == 0, $"{key}: Content excludes higher ratings");
                browserFilter.SelectedIndex = 5;
                window.SelectInBrowserForTest(isTrack, selected);
                var tags = window.FindForTest<TextBox>(key + "sTags")!;
                tags.Text = "#Weekend #hot-laps";
                window.FindForTest<Button>(key + "sSaveTags")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                check(window.BrowserForTest(isTrack, "#WEEKEND").Shown == 1 && window.BrowserForTest(isTrack, "#week").Shown == 0,
                    $"{key}: saved personal tags and rating combine in Content");
                window.BrowserForTest(isTrack, "#weekend");
                window.SelectInBrowserForTest(isTrack, selected);
                if (!isTrack)
                {
                    check(window.FindForTest<Button>("CarsCapturePreview")!.IsEnabled && window.FindForTest<Button>("CarsGeneratePreviews")!.IsEnabled,
                        "Content Cars offers a selected preview and a missing previews batch");
                    Pump(() => false, 250);
                    Render(window, Path.Combine(shots, "cars-tags.png"));
                }
                browserFilter.SelectedIndex = 0;
                window.BrowserForTest(isTrack, "");
                window.ShowPage("Drive");
                card.Find.Text = "#hot-laps";
                check(card.Matches.Items.OfType<Option>().SingleOrDefault()?.Value == selected, $"{key}: saved tags immediately filter the Quick drive list");
                card.Find.Text = "";
                quickFilter.SelectedIndex = 0;
                ContentTags.Save(selected, "");
            }

            // The browsers: every car and layout, by name and series, and Select for Quick drive.
            window.ShowPage("Cars");
            var cars = window.BrowserForTest(false, "");
            check(cars.Total == content.CarEntries.Count && cars.Shown == cars.Total && cars.Count.StartsWith(cars.Total.ToString()),
                $"the Cars page shows every drivable car ({cars.Count})");
            var tracks = window.BrowserForTest(true, "");
            check(tracks.Total == content.TrackEntries.Count && tracks.Shown == tracks.Total, $"the Tracks page shows every layout ({tracks.Count})");
            var sample = content.CarEntries[content.CarEntries.Count / 2];
            var word = sample.Label.Split(' ', StringSplitOptions.RemoveEmptyEntries).OrderByDescending(w => w.Length).First();
            var filtered = window.BrowserForTest(false, word);
            check(filtered.Shown >= 1 && filtered.Shown <= cars.Total, $"the car filter narrows the tiles ({word}: {filtered.Count})");
            if (sample.Series.FirstOrDefault() is { } series)
            {
                var bySeries = window.BrowserForTest(false, "", series.File);
                check(bySeries.Shown == content.CarEntries.Count(e => e.Series.Any(s => s.File.Equals(series.File, StringComparison.OrdinalIgnoreCase))),
                    $"the series filter shows its cars ({series.Label}: {bySeries.Count})");
            }
            window.BrowserForTest(false, "");
            var pictures = Wait(window.LoadBrowserPicturesForTest(false));
            Console.WriteLine($"  Modern Cars page: {pictures} of {cars.Total} cars have a picture");

            // A car of another series than Quick drive's, when there is one.
            var currentMod = Ui.Selected(mod);
            var other = content.CarEntries.FirstOrDefault(e => e.Series.Count > 0 && !e.Series.Any(s => s.File.Equals(currentMod, StringComparison.OrdinalIgnoreCase)))
                        ?? content.CarEntries.First(e => !e.Path.Equals(Ui.Selected(car), StringComparison.OrdinalIgnoreCase));
            var shown = window.SelectInBrowserForTest(false, other.Path);
            check(shown.Title == other.Label && shown.Facts.Contains("File: "), $"selecting a car shows its details ({shown.Title})");
            check(window.DriveFromBrowserForTest(false) && Ui.Selected(car) == other.Path && content.Cars(Ui.Selected(mod)!).Any(i => i.Path == other.Path),
                $"Select for Quick drive puts the car on Quick drive, in a series that has it ({other.Label}, {(mod.SelectedItem as Option)?.Label})");
            var layout = content.TrackEntries.FirstOrDefault(e => !e.Path.Equals(Ui.Selected(track), StringComparison.OrdinalIgnoreCase)) ?? content.TrackEntries[0];
            window.SelectInBrowserForTest(true, layout.Path);
            check(window.DriveFromBrowserForTest(true) && Ui.Selected(track) == layout.Path, $"Select for Quick drive sets the track ({layout.Label})");
            check(launch.IsEnabled, "after picking from the browsers Quick drive can launch");

            // The other pages, from the same data as the Classic window.
            window.ShowPage("Mods");
            var contentBefore = window.ContentForTest;
            var rescanned = Wait(window.RescanContentForTest());
            check(rescanned == "No cars, tracks or mods were added or removed." && ReferenceEquals(window.ContentForTest, contentBefore),
                $"Refresh reads the install again and keeps the lists when nothing changed ({rescanned})");
            var checkedContent = Wait(window.CheckContentForTest());
            check(checkedContent.Summary.Length > 0 && !checkedContent.Summary.Contains("could not"), $"the content check runs ({checkedContent.Summary})");
            var replays = Wait(window.LoadReplaysForTest());
            var onDisk = Replays.Load(Replays.Folder(game)).Replays.Count;
            check(replays == onDisk && window.ReplaysViewForTest("").Shown == onDisk, $"the Replays page lists the install's replays ({replays})");
            var setups = Wait(window.LoadSetupsForTest());
            check(setups >= 0, $"the Setups page reads the profile's setups ({setups})");
            testShots = MakeTestScreenshots(Screenshots.Folder(game));
            ScreenshotsPage(window, game, testShots, check, shots);
            window.SaveDrivePresetForTest("Modern self-test preset");
            check(DrivePresets.Load().Any(p => p.Name == "Modern self-test preset"), "a drive preset is saved from the Modern window");
            window.DeleteDrivePresetForTest();
            check(!DrivePresets.Load().Any(p => p.Name == "Modern self-test preset"), "and deleted");
            var created = window.NewChampionshipForTest("Modern self-test");
            check(created is { Rounds.Count: 1 } && window.ChampionshipViewForTest().Rounds == 1 && window.StartRoundEnabledForTest,
                "a championship starts with Quick drive's track as round 1, ready to race");
            window.RenameChampionshipForTest("Modern self-test renamed");
            check(window.SelectedChampionshipForTest()?.Name == "Modern self-test renamed", "a championship is renamed");
            if (window.SelectedChampionshipForTest() is { } season && content.ResultsTrack(season.Rounds[0].Track) is { } raceTrack)
            {
                // The round's session over: the race found in the results goes into round 1.
                var launched = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) - TimeSpan.FromMinutes(30);
                var raced = ChampionshipTests.Race("modern-round.xml", launched + TimeSpan.FromMinutes(4), track: raceTrack,
                    drivers: [ChampionshipTests.Driver("Modern driver", 2, player: true, car: DriveContent.ResultsCar(season.Car)), ChampionshipTests.Driver("Rival", 1)]);
                var finished = window.FinishRoundForTest(launched, new ResultsLibrary([raced]));
                window.SelectRoundForTest(0);
                Pump(() => false, 200);
                var roundView = window.ChampionshipViewForTest();
                check(finished?.Rounds[0].Result is { ResultFile: "modern-round.xml" } && Championships.Find(Championships.Load(), season.Name)?.Rounds[0].Result is not null &&
                      roundView is { Standings: 2, ResultRows: 2 } && window.ChampionshipCellForTest("standings", 0, 1) == "Rival",
                    $"when a round's session ends, the Modern window puts its race's result into the round and counts the standings " +
                    $"({finished?.Rounds[0].Result?.ResultFile ?? "no result"}; {roundView.Standings} standings, {roundView.ResultRows} result rows)");
            }
            else check(false, "the championship has a round on a track with a name in the results files");
            window.DeleteChampionshipForTest();
            check(window.SelectedChampionshipForTest() is null && !Championships.Load().Any(c => c.Name.StartsWith("Modern self-test")), "and deleted");
            check(window.RaceChangesForTest().Count == 0, "unchanged race settings write nothing into the profile");

            // Every page, to look at: wide, and Quick drive narrow too. Quick drive's car and track rated, to show the circles.
            foreach (var (isTrack, stars) in new[] { (false, 4), (true, 2) })
                if (window.DriveCardControlForTest(isTrack)!.Rating is { } dots && dots.Value != stars) dots.Rate(stars);
            window.Width = 1400; window.Height = 900;
            foreach (var key in Pages)
            {
                window.ShowPage(key);
                if (key is "Cars" or "Tracks") Wait(window.LoadBrowserPicturesForTest(key == "Tracks"));
                if (key == "Screenshots") { Wait(window.LoadScreenshotsForTest()); Wait(window.LoadScreenshotThumbnailsForTest()); Wait(window.SelectScreenshotForTest(0)); }
                Pump(() => false, 250);
                var colours = Render(window, Path.Combine(shots, key.ToLowerInvariant() + ".png"));
                check(colours > 12, $"page {key} draws ({colours} colours)");
            }
            window.Width = 900;
            window.ShowPage("Drive");
            Pump(() => false, 250);
            Render(window, Path.Combine(shots, "drive-narrow.png"));
            window.Width = 1400;
            ThemesInWindow(window, shots, check);
        }
        finally
        {
            window.Close();
            foreach (var path in testShots) File.Delete(path);
        }
    }

    private static void ServerBrowser(ModernWindow window,LanRoom server,string shots,Action<bool,string> check)
    {
        var saved = (window.Width,window.Height);
        window.FindForTest<RadioButton>("Theme-"+Themes.RFactor)!.IsChecked=true;
        window.Width=1440; window.Height=900;
        var list = window.FindForTest<SortableList>("LanRooms")!;
        var launch = window.FindForTest<TextButton>("Launch")!;
        var vr = window.FindForTest<TextButton>("LaunchVR")!;
        var password = window.FindForTest<PasswordBox>("RoomPassword")!;
        void Filter(string source) => window.FindForTest<RadioButton>("Source"+source)!.IsChecked = true;
        LanEntry Internet(string title,string track,bool locked=false,bool full=false) =>
            new(server with { Id=Guid.NewGuid(),Name=title,Port=0,Track=track,Locked=locked,Connected=full ? server.Seats : 2,
                EdgePing=18,Region="EU" },null,0);
        var online = Internet("Weekend race",server.Track);
        var local = new LanEntry(server with {Name="Club race",Started=false,Ready=2},System.Net.IPAddress.Loopback,2);
        window.ServersForTest(online,local,Internet("Endurance",server.Track,full:true),Internet("Private race",server.Track,true));
        check(list.Items.Count==4,"Both shows LAN and Internet entries together");
        Filter("LAN");
        check(list.Items.Count==1 && Equals(list.Rows[0].Tag,local),"LAN only");
        list.SelectedIndex=0;
        check(!launch.IsEnabled && !vr.IsEnabled,"Waiting LAN driver cannot launch");
        Filter("Internet");
        check(list.Items.Count==3 && list.SelectedIndex<0 && !launch.IsEnabled,"Source switch clears an excluded server");
        list.SelectedIndex=1;
        check(!launch.IsEnabled && !vr.IsEnabled,"Full server blocks both launch buttons");
        list.SelectedIndex=2;
        check(!launch.IsEnabled && !vr.IsEnabled && password.IsVisible,"A locked server requires the password first");
        password.Password="Guest";
        check(launch.IsEnabled && vr.IsEnabled,"Both buttons unlock for a started server with its password");
        Filter("Both");
        list.SelectedIndex=0;
        check(password.Password.Length==0 && launch.IsEnabled && vr.IsEnabled,"Changing servers clears the previous password");
        window.ServersForTest(online with { Room=online.Room with { Started=false,Ready=1,Connected=null } });
        check(list.SelectedIndex==0 && !launch.IsEnabled && !vr.IsEnabled,"An Internet server returning to the lobby revokes both Join actions");
        window.ServersForTest();
        check(list.SelectedIndex<0 && !launch.IsEnabled && !vr.IsEnabled,"An expired Internet listing leaves no stale Join action");
        window.ServersForTest(online,local,Internet("Endurance",server.Track,full:true),Internet("Private race",server.Track,true));
        list.SelectedIndex=0;
        var search = window.FindForTest<TextBox>("ServerSearch")!;
        search.Text="weekend";
        check(list.Items.Count==1 && list.SelectedIndex==0,"Search retains a matching server");
        search.Text=list.Rows[0].Cells[1];
        check(list.Items.Count==4 && list.SelectedIndex==0,"Search matches the displayed layout name");
        search.Clear();
        Click(window,"MoreServerFilters");
        var access = window.FindForTest<ComboBox>("ServerAccess")!;
        access.SelectedIndex=2;
        check(list.Items.Count==1 && ((LanEntry)list.Rows[0].Tag!).Room.Locked,"Additional access filter");
        Click(window,"ResetServerFilters");
        Click(window,"MoreServerFilters");
        window.ServersForTest(Internet("Missing circuit","NOT_INSTALLED_132"));
        list.SelectedIndex=0;
        check(!launch.IsEnabled && !vr.IsEnabled && window.FindForTest<TextBlock>("EventContentState")!.Text.Contains("Missing"),
            "An open server with a missing layout does not report installed content or allow joining");
        var day = online with { Room=online.Room with {Mode="Track day",Weekend="Open practice · 0 AI",Name="Track day"} };
        window.ServersForTest(day,local,Internet("Endurance",server.Track,full:true),Internet("Private race",server.Track,true));
        list.SelectedIndex=0;
        Pump(()=>false,250);
        Render(window,Path.Combine(shots,"JoinList.png"));
        Click(window,"DirectConnect");
        var address = window.FindForTest<TextBox>("RoomAddress")!;
        check(list.SelectedIndex<0 && address.IsVisible && password.IsVisible &&
            window.FindForTest<ComboBox>("MultiplayerEngine")!.IsVisible,"Direct IP exposes the manual engine, password and address");
        address.Text="192.0.2.1:34397";
        check(launch.IsEnabled && vr.IsEnabled,"Direct IP joins do not require a listing");
        Click(window,"CloseDirect");
        check(!launch.IsEnabled && !vr.IsEnabled && !password.IsVisible,"A closed direct connection leaves no hidden join target");
        window.FindForTest<RadioButton>("HostMode")!.IsChecked=true;
        window.FindForTest<ComboBox>("MultiplayerEvent")!.SelectedIndex=1;
        window.FindForTest<TextBox>("RoomName")!.Text=day.Room.Name;
        window.FindForTest<Tick>("PublishRoom")!.Checked=true;
        Pump(()=>false,250);
        Render(window,Path.Combine(shots,"HostSetup.png"));
        window.Width=900;
        Pump(()=>false,150);
        Render(window,Path.Combine(shots,"HostNarrow.png"));
        window.FindForTest<ComboBox>("MultiplayerEvent")!.SelectedIndex=0;
        window.FindForTest<RadioButton>("JoinMode")!.IsChecked=true;
        window.ServersForTest(online,local);
        list.SelectedIndex=0;
        Pump(()=>false,150);
        Render(window,Path.Combine(shots,"JoinNarrow.png"));
        window.ServersForTest();
        window.FindForTest<RadioButton>("Theme-"+Themes.DarkBlue)!.IsChecked=true;
        (window.Width,window.Height)=saved;
    }

    // The themes (Advanced -> Appearance): choosing one changes this window, the dialogs and windows opened
    // after it, the shapes as well as the colours, and is saved; Dark blue brings everything back. Some of
    // the pages are pictured in each, as <page>-<theme>.png.
    private static void ThemesInWindow(ModernWindow window, string shots, Action<bool, string> check)
    {
        Color AccentOf(FrameworkElement element) => element.TryFindResource("Accent") is SolidColorBrush brush ? brush.Color : default;
        window.ShowPage("Advanced");
        Pump(() => false, 150);
        var heading = window.SectionHeadings.First(h => h.Title == "Appearance");
        string HeadingText() => ((TextBlock)heading.Content).Text;
        var blue = AccentOf(window);
        check(blue == Color.FromRgb(0x52, 0xB5, 0xFA) && HeadingText() == "Appearance", $"Dark blue: the accent is blue and headings are as written ({blue}, {HeadingText()})");
        var choices = Themes.All.Select(theme => window.FindForTest<RadioButton>("Theme-" + theme.Key)).ToList();
        check(choices.Count == 3 && choices.All(choice => choice is not null) && choices[0]!.IsChecked == true, "Advanced -> Appearance offers the three themes, Dark blue chosen");
        if (choices.Any(choice => choice is null)) return;
        var accents = new Dictionary<string, Color>();
        foreach (var (key, name) in Themes.All.Skip(1))
        {
            window.ShowPage("Advanced"); // where the choice is
            window.FindForTest<RadioButton>("Theme-" + key)!.IsChecked = true;
            Pump(() => false, 150);
            var accent = AccentOf(window);
            accents[key] = accent;
            void CheckPopup(string tool, LauncherForm popup)
            {
                using var form = popup;
                form.ShowInactive = true;
                form.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                form.Location = new System.Drawing.Point(-20000, -20000);
                form.Show();
                Pump(() => false, 70);
                var surface = ((SolidColorBrush)window.FindResource("Surface")).Color;
                check(form.BackColor == System.Drawing.Color.FromArgb(surface.R, surface.G, surface.B) &&
                      LauncherAppearance.Accent == System.Drawing.Color.FromArgb(accent.R, accent.G, accent.B),
                    $"{name}: {tool} uses the launcher's surface and accent");
                using var image = new System.Drawing.Bitmap(form.Width, form.Height);
                form.DrawToBitmap(image, new System.Drawing.Rectangle(System.Drawing.Point.Empty, form.Size));
                image.Save(Path.Combine(shots, $"{tool}-{key.ToLowerInvariant()}.png"));
            }
            CheckPopup("about", new AboutForm(null, false, checkNow: false));
            CheckPopup("bindings", new DrivingControlsForm(new(), new ControlsContext(null, null, null, [])));
            CheckPopup("filters", new MainForm.FilterEditor(null, new(), new()));
            CheckPopup("dlss", new MainForm.NeuralEditor(null));
            CheckPopup("depth", new MainForm.DepthEditor(false, null));
            var later = new Theme(); // as a dialog or the Get mods window opened now would have it
            var square = window.TryFindResource("Radius") is CornerRadius { TopLeft: 0, BottomRight: 0 };
            check(Themes.Current == key && accent != blue && (later["Accent"] as SolidColorBrush)?.Color == accent && square,
                $"{name}: the window takes its colours and square corners at once, and a window opened now does too ({accent})");
            check(LauncherSettings.Load().Theme == key && window.CurrentChoicesForTest().Theme == key, $"{name}: the choice is saved");
            check(HeadingText() == "APPEARANCE", $"{name}: section headings are in capitals ({HeadingText()})");
            var stripes = window.FindForTest<FrameworkElement>("SpeedStripes");
            check(stripes?.Visibility == (key == Themes.Bohloney ? Visibility.Visible : Visibility.Collapsed), $"{name}: the title bar's stripes are {(key == Themes.Bohloney ? "shown" : "hidden")}");
            foreach (var page in new[] { "Drive", "Cars", "Mods", "VR", "Advanced", "Screenshots" })
            {
                window.ShowPage(page);
                Pump(() => false, 200);
                var colours = Render(window, Path.Combine(shots, $"{page.ToLowerInvariant()}-{key.ToLowerInvariant()}.png"));
                check(colours > 12, $"{name}: page {page} draws ({colours} colours)");
            }
        }
        check(accents.Values.Distinct().Count() == 2, "the rFactor and Bohloney accents differ");
        window.ShowPage("Advanced");
        window.FindForTest<RadioButton>("Theme-" + Themes.DarkBlue)!.IsChecked = true;
        Pump(() => false, 150);
        check(Themes.Current == Themes.DarkBlue && AccentOf(window) == blue && window.TryFindResource("Radius") is CornerRadius { TopLeft: 4 } && HeadingText() == "Appearance" &&
              LauncherSettings.Load().Theme == Themes.DarkBlue, "Dark blue again: its colours, corners and headings are back, and saved");
    }

    // Keep the synthetic session and its screenshots clear of recently imported race results.
    private static readonly DateTimeOffset ScreenshotClock = DateTimeOffset.Now.AddDays(1);

    // A screenshot taken during the session shows its car, track and session and can be a preview.
    private static void ScreenshotSessions(ModernWindow window, string game, Action<bool, string> check, string pictures)
    {
        static string TrackName(DriveContent.TrackEntry e) => ModCatalog.FirstNonEmpty(e.Track.TrackName, e.Track.EventName, e.Track.VenueName);
        var catalog = window.ContentForTest;
        var car = catalog?.CarEntries.FirstOrDefault(e => catalog.ResultsCarEntry(Path.GetFileName(e.Path), "") == e);
        var track = catalog?.TrackEntries.FirstOrDefault(e => catalog.ResultsTrackEntry(TrackName(e), "") == e);
        if (catalog is null || car is null || track is null) { check(false, "the test install has a car and a track with names of their own"); return; }
        var results = Path.Combine(Directory.CreateDirectory(ResultsArchive.Folder(game)).FullName, "rF1VR-selftest-screenshots.xml");
        var source = catalog.Preview(car.Path, false)!;
        var picture = source.OverridePath(game);
        var kept = File.Exists(picture) ? File.ReadAllBytes(picture) : null;
        try
        {
            File.WriteAllBytes(results, ResultsTests.Fixture(started: ScreenshotClock.AddMinutes(-20).ToUnixTimeSeconds(), car: Path.GetFileName(car.Path),
                carName: car.Car.Description, track: TrackName(track)));
            File.SetLastWriteTime(results, ScreenshotClock.AddMinutes(-6).LocalDateTime);
            Wait(window.LoadScreenshotsForTest());
            var shots = Screenshots.Load(Screenshots.Folder(game));
            int Index(string name) => shots.FindIndex(s => s.Path.EndsWith(name, StringComparison.OrdinalIgnoreCase));
            var during = Wait(window.SelectScreenshotForTest(Index("rF1VR-selftest-2.jpg")));
            var buttons = window.ScreenshotPreviewsForTest();
            Pump(() => false, 250);
            Render(window, Path.Combine(pictures, "screenshots-session.png"));
            check(during.Facts.Contains("Car: " + car.Label) && during.Facts.Contains("Track: " + track.Label) && during.Facts.Contains("Session: Practice 1") &&
                  buttons is { Shown: true, Car: true, Track: true },
                $"a screenshot taken during a session shows its car, track and session, and can be their preview ({during.Facts.Replace('\n', ';')})");
            var later = Wait(window.SelectScreenshotForTest(Index("rF1VR-selftest-1.png")));
            check(later.Facts.Contains("Car, track: Not known") && !window.ScreenshotPreviewsForTest().Shown,
                $"one taken after the session has none, and no preview buttons ({later.Facts.Replace('\n', ';')})");
            Wait(window.SelectScreenshotForTest(Index("rF1VR-selftest-2.jpg")));
            window.UseScreenshotAsPreviewForTest(isTrack: false);
            var width = 0;
            if (File.Exists(picture))
                using (var stream = File.OpenRead(picture)) width = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0].PixelWidth;
            check(width == 1500, $"Use as car preview makes the screenshot (1920 wide, made at most 1500) the car's picture ({width})");
        }
        finally
        {
            File.Delete(results);
            // Quick drive's card may still be reading the new picture: let it finish.
            for (var attempt = 0; ; ++attempt)
            {
                try
                {
                    if (kept is null) File.Delete(picture);
                    else File.WriteAllBytes(picture, kept);
                    break;
                }
                catch (IOException) when (attempt < 20) { Pump(() => false, 100); }
            }
        }
        Wait(window.LoadScreenshotsForTest());
    }

    // Screenshots (ProJict ccf5b048): pictures in the install's screenshot folder, as rFactor's Screenshot
    // control saves them. Named so they cannot be anyone's, and removed when the window's tests end.
    private static List<string> MakeTestScreenshots(string folder)
    {
        Directory.CreateDirectory(folder);
        var now = ScreenshotClock.LocalDateTime;
        string Make(string name, int width, int height, Color from, Color to, BitmapEncoder encoder, TimeSpan age)
        {
            var visual = new DrawingVisual();
            using (var draw = visual.RenderOpen())
            {
                draw.DrawRectangle(new LinearGradientBrush(from, to, 25), null, new Rect(0, 0, width, height));
                draw.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromRgb(0xF2, 0x8A, 0x2E)), height / 36.0), new Point(width * 0.55, height * 0.56), width * 0.28, height * 0.24);
                draw.DrawText(new FormattedText("rFactor 1 VR self-test", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"),
                    height / 14.0, Brushes.White, 1.0), new Point(width * 0.05, height * 0.06));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0)));
            var path = Path.Combine(folder, name);
            using (var stream = File.Create(path)) encoder.Save(stream);
            File.SetLastWriteTime(path, now - age);
            return path;
        }
        var dds = Path.Combine(folder, "rF1VR-selftest-3.dds");
        File.WriteAllBytes(dds, [.. "DDS "u8, .. new byte[124]]);
        File.SetLastWriteTime(dds, now.AddMinutes(-30));
        return
        [
            Make("rF1VR-selftest-1.png", 1280, 720, Color.FromRgb(0x14, 0x2C, 0x4A), Color.FromRgb(0x5A, 0x8F, 0xC8), new PngBitmapEncoder(), TimeSpan.FromMinutes(1)),
            Make("rF1VR-selftest-2.jpg", 1920, 1080, Color.FromRgb(0x3B, 0x4A, 0x1C), Color.FromRgb(0xC9, 0xB8, 0x6A), new JpegBitmapEncoder { QualityLevel = 90 }, TimeSpan.FromMinutes(10)),
            dds,
            Make("rF1VR-selftest-4.jpg", 1600, 900, Color.FromRgb(0x4A, 0x14, 0x1C), Color.FromRgb(0xE5, 0x9A, 0x4D), new JpegBitmapEncoder { QualityLevel = 90 }, TimeSpan.FromHours(2)),
        ];
    }

    private static void ScreenshotsPage(ModernWindow window, string game, List<string> testShots, Action<bool, string> check, string shotsFolder)
    {
        var onDisk = Screenshots.Load(Screenshots.Folder(game));
        window.ShowPage("Screenshots");
        var listed = Wait(window.LoadScreenshotsForTest());
        check(listed.Count == onDisk.Count && listed.Count >= testShots.Count && listed.Summary.StartsWith($"{onDisk.Count} screenshots") && listed.Empty.Length == 0 &&
              listed.HowTo.Contains(" in rFactor", StringComparison.Ordinal),
            $"the Screenshots page lists the install's screenshots and says what takes them ({listed.Summary} {listed.HowTo})");
        var pictures = Wait(window.LoadScreenshotThumbnailsForTest());
        check(pictures >= testShots.Count - 1, $"their tiles show the pictures, the DDS one without ({pictures})");
        var newest = Wait(window.SelectScreenshotForTest(0));
        check(newest.Name == Path.GetFileName(onDisk[0].Path) && (newest.Name != "rF1VR-selftest-1.png" || newest.Facts.Contains("1280 × 720")) && newest.Picture,
            $"the newest comes first, shown large with its size ({newest.Name}: {newest.Facts.Replace('\n', ';')})");

        var format = window.ScreenshotFormatForTest();
        if (format.Enabled && format.Selected is { } kept)
        {
            window.ChooseScreenshotFormatForTest(3);
            var png = window.ProfileChangesForTest();
            window.ChooseScreenshotFormatForTest(int.Parse(kept, System.Globalization.CultureInfo.InvariantCulture));
            var back = window.ProfileChangesForTest();
            check(kept == "3" || png.GetValueOrDefault(Screenshots.FileTypeKey) == "3" && !back.ContainsKey(Screenshots.FileTypeKey),
                $"Save them as PNG goes into the launch's profile changes, and back to the profile's format nothing does (profile {kept})");
        }
        else check(!format.Enabled, "without the profile's screenshot format, Save them as is off");

        ScreenshotSessions(window, game, check, shotsFolder);

        var ddsIndex = onDisk.FindIndex(s => s.Path.EndsWith("rF1VR-selftest-3.dds", StringComparison.OrdinalIgnoreCase));
        var dds = Wait(window.SelectScreenshotForTest(ddsIndex));
        var left = Wait(window.DeleteScreenshotForTest());
        check(dds.Name == "rF1VR-selftest-3.dds" && !dds.Picture && left == onDisk.Count - 1 && !File.Exists(testShots[2]),
            $"a DDS one is listed without a picture, and Delete removes it ({left} left)");
    }

    // A round raced while the launcher was closed (the window closed during the session): its result is
    // added when the Modern window next opens, from the results file rFactor wrote meanwhile.
    private static void RoundRacedWhileClosed(string game, Action<bool, string> check)
    {
        var content = DriveContent.Load(game);
        // A series of the install with a car, and a track of it that results files name.
        var pick = content.Mods.Where(m => !m.File.Equals(DriveContent.QuickDrive, StringComparison.OrdinalIgnoreCase))
            .Select(m => (Mod: m.File, Car: content.Cars(m.File).Select(c => c.Path).FirstOrDefault()))
            .Select(p => (p.Mod, p.Car, Track: p.Car is null ? null : content.Tracks(p.Mod, p.Car).Select(t => t.Path).FirstOrDefault(t => content.ResultsTrack(t) is not null)))
            .FirstOrDefault(p => p.Track is not null);
        if (pick is not { Mod: var mod, Car: { } car, Track: { } track } || content.ResultsTrack(track) is not { } trackName)
        {
            check(false, "the install has a series with a car and a track to race a round with");
            return;
        }
        var launched = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) - TimeSpan.FromMinutes(30);
        var name = "Modern self-test round";
        var championship = new Championship(name, mod, car, [.. PointsSystem.All[0].Points], null, [new ChampionshipRound(track, launched)], launched);
        var file = Path.Combine(Directory.CreateDirectory(ResultsArchive.Folder(game)).FullName, "modern-self-test-round.xml");
        Championships.Save(Championships.Replace(Championships.Load(), championship));
        // The fixture's race starts 2000 s after its file: a minute after the launch.
        File.WriteAllBytes(file, ResultsTests.Fixture(started: launched.ToUnixTimeSeconds() + 60 - 2000, car: DriveContent.ResultsCar(car)!, track: trackName));
        ModernWindow? window = null;
        try
        {
            window = Open();
            RoundResult? Attached() => Championships.Find(Championships.Load(), name)?.Rounds[0].Result;
            Pump(() => Attached() is not null, 30000);
            check(Attached() is { ResultFile: "modern-self-test-round.xml" } result && result.Player is { Position: 2 } && result.Entries.Count == 2,
                $"a round raced while the launcher was closed gets its result when the Modern window opens ({Attached()?.ResultFile ?? "none"})");
        }
        finally
        {
            window?.Close();
            File.Delete(file);
            Championships.Save(Championships.Remove(Championships.Load(), name));
        }
    }

    // Draws the window with a Quick drive card's open find list (a popup, outside the window's visuals) under its row.
    private static void RenderFind(Window window, DriveCard card, string path)
    {
        window.UpdateLayout();
        var root = (FrameworkElement)window.Content;
        var width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight));
        var page = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        page.Render(root);
        var list = card.Matches;
        var listBitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(list.ActualWidth)), Math.Max(1, (int)Math.Ceiling(list.ActualHeight)), 96, 96, PixelFormats.Pbgra32);
        listBitmap.Render(list);
        var at = card.FindRow.TransformToAncestor(root).Transform(new Point(12, card.FindRow.ActualHeight));
        var picture = new DrawingVisual();
        using (var context = picture.RenderOpen())
        {
            context.DrawRectangle((Brush?)window.Background ?? Brushes.Black, null, new Rect(0, 0, width, height));
            context.DrawImage(page, new Rect(0, 0, width, height));
            context.DrawImage(listBitmap, new Rect(at, new Size(listBitmap.PixelWidth, listBitmap.PixelHeight)));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(picture);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    // Draws the window into a PNG; returns how many colours it has (a blank page has one or two).
    private static int Render(Window window, string path)
    {
        window.UpdateLayout();
        var root = (FrameworkElement)window.Content;
        var width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var context = background.RenderOpen())
            context.DrawRectangle((Brush?)window.Background ?? Brushes.Black, null, new Rect(0, 0, width, height));
        bitmap.Render(background);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(path)) encoder.Save(file);
        var pixels = new int[width * height];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return pixels.Where((_, i) => i % 7 == 0).Distinct().Take(1000).Count();
    }

    // Runs the window's dispatcher until done (or for the time given, when done never is).
    private static void Pump(Func<bool> done, int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.ElapsedMilliseconds < milliseconds)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
    }

    private static T Wait<T>(Task<T> task)
    {
        Pump(() => task.IsCompleted, 60000);
        return task.IsCompleted ? task.GetAwaiter().GetResult() : throw new TimeoutException("A Modern window action did not finish.");
    }
}
