namespace RFactor1VR.Modern;

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

// The Modern interface (WPF): the same launcher as the Classic window (MainForm), on the same settings,
// presets and data files, with pages grouped under a top row as in a content manager:
//   Drive: Quick drive (install, profile, series, car and track with their pictures, session, race
//     settings: ModernWindow.Drive.cs, .Presets.cs) and Championships (.Championships.cs).
//   Results: Lap times and Statistics (.Times.cs).
//   Content: Cars and Tracks (picture browsers with details: .Content.cs), Mods (library, archives,
//     content check: .Mods.cs) and Setups (.Setups.cs).
//   Media: Replays (.Replays.cs).
//   Settings: Graphics (.Video.cs), VR, Controls (.Controls.cs), Advanced and Logs.
// Pages are built in code, row by row like the Classic tabs, and keep the Classic control names as
// their AutomationId (Ui.Named) for the self-tests. Section headings are collapsible and remembered
// with the Classic ones (launcher-window.json). Launch and Launch VR start the same session supervisor
// (rFactor1VR.exe --play, GameSession.cs) and follow its status file. Windows Forms dialogs that both
// interfaces share (controller bindings, live input, Help / About) open over it in the dark blue style.
internal sealed partial class ModernWindow : Window
{
    private static bool SelfTesting => MainForm.SelfTesting;

    private LauncherWindow windowPrefs = new();
    private bool windowLoaded, closing, closed;
    private readonly List<SectionHeading> sectionHeadings = [];
    private Choices choices = LauncherSettings.Load();
    private List<ModPreset> presets = ModPresets.Load();
    private readonly string? steamFolder = SelfTesting ? null : Installations.FindSteam();
    private readonly string? homeFolder = SelfTesting ? null : Installations.Home();

    private readonly TextBox state = Status("State");
    private readonly TextBox notice = Status("Notice");

    // Drive
    private readonly ComboBox install = Ui.Combo("Install");
    private readonly TextButton addInstall = Ui.Button("Add folder…", "AddInstall");
    private readonly TextButton removeInstall = Ui.Button("Remove", "RemoveInstall");
    private readonly ComboBox profile = Ui.Combo("Profile");
    private readonly ComboBox mod = Ui.Combo("Mod");
    private readonly ComboBox car = Ui.Combo("Car");
    private readonly ComboBox track = Ui.Combo("Track");
    private readonly Tick skipIntro = Ui.Check("SkipIntro", "Skip the intro videos");
    private readonly ComboBox start = Ui.Combo("Start");

    // VR
    private readonly ComboBox runtime = Ui.Combo("Runtime");
    private readonly TextBlock runtimeSummary = Ui.TextLabel("");
    private readonly Tick comfort = Ui.Check("VrComfort", "Turn off head movement, look-ahead and vibration (recommended)");
    private readonly Tick desktopMirror = Ui.Check("DesktopMirror", "Show the left eye in the game window");
    private readonly Tick appsEnabled = Ui.Check("Apps", "Show in-game apps while driving");
    private readonly Tick floatingApps = Ui.Check("FloatingApps", "Use high-resolution, movable app windows");
    private readonly ComboBox appsEdge = Ui.Combo("AppsEdge");
    private readonly ComboBox mirrors = Ui.Combo("Mirrors");
    private readonly Tick mirrorsOnce = Ui.Check("MirrorsOnce", "Draw the mirrors once per frame (faster; no depth between the eyes)");
    private readonly Tick shadowsOnce = Ui.Check("ShadowsOnce", "Draw the shadows once per frame (faster)");
    private readonly Tick diagnosticLogging = Ui.Check("DiagnosticLogging", "Diagnostic logging, for bug reports");
    private readonly Tick traceRFactor = Ui.SubCheck("TraceRFactor", "Trace rFactor: its own detailed log (+trace=5), trace.txt copied into the session's log folder");
    private readonly Tick crashDump = Ui.SubCheck("CrashDump", "Full-memory crash dump into the session's log folder when rFactor crashes");
    private readonly Tick fileOpenLog = Ui.SubCheck("FileOpenLog", "Log the last 64 files rFactor opened when it crashes");
    private readonly ComboBox presetScope = Ui.Combo("PresetScope");
    private readonly NumberBox seatRight = Ui.Number("SeatRight", -ModPreset.SeatLimit, ModPreset.SeatLimit);
    private readonly NumberBox seatUp = Ui.Number("SeatUp", -ModPreset.SeatLimit, ModPreset.SeatLimit);
    private readonly NumberBox seatForward = Ui.Number("SeatForward", -ModPreset.SeatLimit, ModPreset.SeatLimit);
    private readonly NumberBox hudDistance = Ui.Number("HudDistance", 40, 400);
    private readonly NumberBox hudDrop = Ui.Number("HudDrop", -100, 100);
    private readonly NumberBox hudWidth = Ui.Number("HudWidth", 20, 400);
    private readonly NumberBox hudRight = Ui.Number("HudRight", -100, 100);
    private readonly ComboBox presetMirrors = Ui.Combo("PresetMirrors");
    private readonly TextButton resetPreset = Ui.Button("Reset to defaults", "ResetPreset");
    private readonly NumberBox cockpitNear = Ui.Number("CockpitNear", 1, 10);
    private readonly ValueSlider vrResolution = new ValueSlider(Choices.MinVrResolution, Choices.MaxVrResolution, step: 5, tickEvery: 10, suffix: "%").Named("VrResolution");
    private bool loadingPreset;
    private readonly HashSet<string> presetEdits = new(StringComparer.OrdinalIgnoreCase); // keys changed here since the last save
    private DateTime presetsWritten = PresetsWriteTime();

    // Logs
    private readonly TextBox logText = new TextBox { Height = 380, TextWrapping = TextWrapping.NoWrap }.Named("LogText");

    // Footer and title bar
    private readonly ComboBox engine = Ui.Combo("Engine");
    private PageInfo[]? originalPages;
    private OpenRFactorPages? openPages;
    private readonly MultiplayerPage multiplayer;
    private bool OpenSelected => engine.SelectedIndex == 1;

    private readonly TextButton launchDesktop = Ui.Button("Launch", "Launch");
    private readonly TextButton launchVr = Ui.Button("Launch VR", "LaunchVR");
    private readonly TextButton save = Ui.Button("Save settings", "SaveSettings");
    private readonly TextButton restore = Ui.Button("Restore original files", "RestoreFiles");
    private readonly TextButton openLogs = Ui.Button("Open logs", "OpenLogs");
    private readonly TextButton endSession = Ui.Button("End session", "EndSession");
    private readonly TextButton refreshContent = Ui.Button("Refresh", "RefreshContent");
    private DateTime contentCheckedAt;
    private bool contentChecking;
    private readonly TextButton updateButton = Ui.Button("", "UpdateAvailable");
    private readonly TextButton maximize = new TextButton().Named("Maximize");

    private readonly DispatcherTimer sessionTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Process? supervisor;
    private string? sessionGame;
    private DriveContent? content;
    private int contentVersion;
    private bool filling;

    // Pages: the Classic tab name each stands for (Drive, Times, ...), its group in the top row and title.
    private sealed record PageInfo(string Key, string Group, string Title, FrameworkElement Element);
    private static readonly string[] Groups = ["Drive", "Results", "Content", "Media", "Settings"];
    private readonly List<PageInfo> pages = [];
    private readonly Dictionary<string, RadioButton> groupButtons = [];
    private readonly StackPanel subNav = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl pageHost = new() { Focusable = false };
    private string currentPage = "";
    private string currentGroup = "";
    private readonly Dictionary<string, string> lastPageOfGroup = [];
    private event Action<string>? PageShown;

    internal string CurrentPage => currentPage;
    internal IReadOnlyList<SectionHeading> SectionHeadings => sectionHeadings;
    internal Choices CurrentChoicesForTest() => CurrentChoices();
    internal LanRoom? WaitingForTest => multiplayer.WaitingForTest;
    internal void ServersForTest(params LanEntry[] entries) => multiplayer.ServersForTest(entries);
    internal void OpenCatalogForTest(OpenCatalog catalog) => openPages!.ShowCatalog(catalog);
    internal LauncherWindow WindowPreferences => windowPrefs;
    internal IEnumerable<string> PageKeys => pages.Select(p => p.Key);

    // Self-tests: a control by its Classic name, on any page (only the page shown is in the window's tree).
    internal T? FindForTest<T>(string name) where T : DependencyObject =>
        Ui.Find<T>(this, name) ?? pages.Select(p => Ui.Find<T>(p.Element, name)).FirstOrDefault(found => found is not null);

    public ModernWindow()
    {
        // The window starts loading pictures and lists before Application.Run starts the dispatcher, and
        // WPF installs no synchronization context of its own until then: without this, the code after an
        // await would run on a pool thread and fail on the first control it touches.
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher));
        Resources.MergedDictionaries.Add(new Theme());
        LauncherAppearance.Modern = true; // use the current theme in Windows Forms tools too
        Title = Branding.Title + " — " + BuildInfo.Channel;
        Icon = Pictures.Icon();
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        SetResourceReference(BackgroundProperty, "Base");
        SetResourceReference(ForegroundProperty, "Ink");
        MinWidth = 860; MinHeight = 580;
        Width = 1180; Height = 780;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 46, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false,
        });

        var root = new Grid();
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            root.RowDefinitions.Add(new RowDefinition { Height = height });
        root.Children.Add(BuildTitleBar());
        var pageRow = BuildPageRow();
        Grid.SetRow(pageRow, 1);
        root.Children.Add(pageRow);
        var body = new Border { Child = pageHost, BorderThickness = new Thickness(0, 1, 0, 1) };
        body.SetResourceReference(Border.BackgroundProperty, "Surface");
        body.SetResourceReference(Border.BorderBrushProperty, "LineSoft");
        Grid.SetRow(body, 2);
        root.Children.Add(body);
        var footer = BuildFooter();
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);
        Content = root;
        StateChanged += (_, _) =>
        {
            // A maximized custom-frame window reaches past the screen by its resize border.
            var border = SystemParameters.WindowResizeBorderThickness;
            root.Margin = WindowState == WindowState.Maximized ? new Thickness(Math.Max(7, border.Left + 3)) : new Thickness(0);
            Ui.SetText(maximize, WindowState == WindowState.Maximized ? "" : "");
            AutomationPropertiesName(maximize, WindowState == WindowState.Maximized ? "Restore" : "Maximize");
        };

        BuildDrivePage();
        BuildChampionshipsPage();
        multiplayer = new(() => OpenSelected ? openPages : null,
            () => new(Ui.Selected(profile), Ui.Selected(mod), Ui.Selected(track), car.Text, track.Text, CurrentRace(), Ui.Selected(car)),
            () => content, StartMultiplayer, (series,vehicle,layout) => {
                Ui.SelectValue(mod,series);
                SetSeriesCar(vehicle);
                Ui.SelectValue(track,layout);
            },
            useOpen => engine.SelectedIndex = useOpen ? 1 : 0, SelectedInstall, () => RescanContent(asked:true));
        multiplayer.ActionChanged += text => {
            if (currentPage != "Multiplayer") return;
            launchDesktop.Text = text;
            launchVr.Text = text + " in VR";
            EnableActions();
        };
        Page("Multiplayer", "Drive", "Multiplayer", double.PositiveInfinity).Add(multiplayer.Content);
        multiplayer.AttachFooter(multiplayerFooter);
        foreach (var panel in multiplayer.SettingsPanels) RegisterOpenSections(panel);
        BuildTimesPage();
        BuildStatisticsPage();
        BuildCarsPage();
        BuildTracksPage();
        BuildModsPage();
        BuildGetModsPage();
        BuildSetupsPage();
        BuildReplaysPage();
        BuildScreenshotsPage();
        BuildVideoPage();
        BuildVrPage();
        BuildControlsPage();
        BuildAppsPage();
        BuildAdvancedPage();
        BuildLogsPage();

        endSession.Visibility = Visibility.Collapsed;
        launchDesktop.Click += (_, _) => Launch(false);
        launchVr.Click += (_, _) => Launch(true);
        save.Click += (_, _) => { if (OpenSelected) openPages!.Save(); else if (SaveChoices()) notice.Text = "Settings saved."; };
        restore.Click += (_, _) => RestoreFiles();
        openLogs.Click += (_, _) => { if (OpenSelected) openPages!.OpenData(); else OpenFolder(Installations.LogDirectory); };
        endSession.Click += async (_, _) =>
        {
            if (OpenSelected && openPages is { Running: true }) { openPages.EndSession(); return; }
            if (OpenSelected && openPages is { Generating: true }) { openPages.StopGeneration(); endSession.IsEnabled = false; return; }
            if (previewBatch is not null) { StopPreviewBatch(); return; }
            if (sessionGame is not { } game) return;
            endSession.IsEnabled = false;
            notice.Text = "Asking rFactor to close…";
            var ended = await Task.Run(() => GameSession.EndSession(game, GameSession.EndGrace));
            if (!ended) notice.Text = "No rFactor started by rFactor 1 VR is running from that folder.";
        };
        sessionTimer.Tick += (_, _) => PollSession();
        // Cars, tracks and mods copied into the game folder (or deleted) by hand show up when the
        // launcher comes back to the front.
        Activated += (_, _) => RescanContent(asked: false);
        refreshContent.Click += (_, _) => RescanContent(asked: true);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F1) { e.Handled = true; ShowAbout(); }
            else if (e.Key == Key.F5) { e.Handled = true; if (refreshContent.IsEnabled) RescanContent(asked: true); }
            else if (capturingPanelKey >= 0) CapturePanelKey(e);
        };
        ContentRendered += async (_, _) =>
        {
            if (SelfTesting) return;
            _ = Task.Run(() => Updates.CleanDownloads(DateTime.UtcNow, BuildInfo.Version)); // installers already installed
            await CheckUpdatesAtStartup();
        };
        ShowPage("Drive");
        LoadChoices();
        RestoreWindow();
        if (windowPrefs.OpenEngine || !SelfTesting && OpenRFactor.DataOnlyHome != null) engine.SelectedIndex = 1;
    }

    private static void AutomationPropertiesName(FrameworkElement element, string name) => System.Windows.Automation.AutomationProperties.SetName(element, name);

    private static TextBox Status(string name)
    {
        var box = new TextBox().Named(name);
        box.SetResourceReference(StyleProperty, "Selectable");
        return box;
    }

    // ---- shell ----
    private FrameworkElement BuildTitleBar()
    {
        var bar = new DockPanel { Height = 46, LastChildFill = true };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 18, 0) };
        brand.Children.Add(new Image { Source = Pictures.Logo(26), Width = 26, Height = 26, Margin = new Thickness(0, 0, 10, 0) }.Named("LauncherLogo"));
        var title = new TextBlock { Text = Branding.Title, FontSize = 17, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        title.RenderTransformOrigin = new Point(0.5, 0.5);
        title.SetResourceReference(RenderTransformProperty, "Slant");
        brand.Children.Add(title);
        var channel = new TextBlock { Text = BuildInfo.Channel + " " + BuildInfo.Version, FontSize = 12, Margin = new Thickness(9, 3, 0, 0), VerticalAlignment = VerticalAlignment.Center }.Named("Channel");
        channel.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
        brand.Children.Add(channel);
        DockPanel.SetDock(brand, Dock.Left);
        bar.Children.Add(brand);

        var captions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        updateButton.SetResourceReference(StyleProperty, "Badge");
        updateButton.Visibility = Visibility.Collapsed;
        updateButton.Margin = new Thickness(0, 10, 10, 0);
        updateButton.Click += (_, _) => ShowAbout(); // as in the Classic window: beside ?, while a newer release exists
        captions.Children.Add(updateButton);
        var help = Caption("?", "HelpAbout", "Help / About", ShowAbout);
        help.FontFamily = new FontFamily("Segoe UI");
        help.FontSize = 15;
        Ui.Tip(help, "Help / About, with updates. You can also press F1.");
        captions.Children.Add(help);
        captions.Children.Add(Caption("", "Minimize", "Minimize", () => WindowState = WindowState.Minimized));
        maximize.SetResourceReference(StyleProperty, "Caption");
        Ui.SetText(maximize, "");
        AutomationPropertiesName(maximize, "Maximize");
        WindowChrome.SetIsHitTestVisibleInChrome(maximize, true);
        maximize.Click += (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        captions.Children.Add(maximize);
        var close = Caption("", "CloseWindow", "Close", Close);
        close.SetResourceReference(StyleProperty, "CloseCaption");
        captions.Children.Add(close);
        foreach (FrameworkElement element in captions.Children) WindowChrome.SetIsHitTestVisibleInChrome(element, true);
        DockPanel.SetDock(captions, Dock.Right);
        bar.Children.Add(captions);
        var stripes = SpeedStripes();
        DockPanel.SetDock(stripes, Dock.Right);
        bar.Children.Add(stripes);

        var nav = new StackPanel { Orientation = Orientation.Horizontal, Height = 46 };
        foreach (var group in Groups)
        {
            var button = new RadioButton { Content = Ui.Text(group.ToUpperInvariant()), GroupName = "Groups" }.Named("Group" + group);
            button.SetResourceReference(StyleProperty, "Nav");
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            button.Checked += (_, _) => { if (currentGroup != group) ShowGroup(group); };
            groupButtons[group] = button;
            nav.Children.Add(button);
        }
        bar.Children.Add(nav);
        return bar;
    }

    // The Bohloney theme's three slanted stripes, red, orange and dark red, beside the window's buttons.
    private static FrameworkElement SpeedStripes()
    {
        var stripes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 22, 0), ClipToBounds = true, IsHitTestVisible = false }.Named("SpeedStripes");
        stripes.SetResourceReference(VisibilityProperty, "SpeedStripes");
        foreach (var (width, colour) in new[] { (26.0, "AccentFill"), (12.0, "Accent"), (7.0, "AccentDim") })
        {
            var stripe = new Border { Width = width, Margin = new Thickness(0, 0, 7, 0), RenderTransform = new SkewTransform(-24, 0), RenderTransformOrigin = new Point(0.5, 0.5) };
            stripe.SetResourceReference(Border.BackgroundProperty, colour);
            stripes.Children.Add(stripe);
        }
        return stripes;
    }

    private TextButton Caption(string glyph, string name, string accessible, Action click)
    {
        var button = new TextButton().Named(name);
        button.SetResourceReference(StyleProperty, "Caption");
        button.Text = glyph;
        AutomationPropertiesName(button, accessible);
        button.Click += (_, _) => click();
        return button;
    }

    private FrameworkElement BuildPageRow()
    {
        var row = new DockPanel { Height = 40, Margin = new Thickness(10, 0, 18, 4) };
        state.TextWrapping = TextWrapping.NoWrap;
        state.VerticalAlignment = VerticalAlignment.Center;
        state.FontSize = 12.5;
        state.MaxWidth = 560;
        state.SetResourceReference(ForegroundProperty, "Muted");
        refreshContent.SetResourceReference(StyleProperty, "Quiet");
        refreshContent.VerticalAlignment = VerticalAlignment.Center;
        refreshContent.Margin = new Thickness(6, 0, 0, 0);
        refreshContent.FontSize = 12.5;
        Ui.Tip(refreshContent, "Reads the install's cars, tracks and mods again (F5), for ones you copied into the game folder or deleted yourself. " +
                               "The launcher also does this whenever you switch back to it.");
        DockPanel.SetDock(refreshContent, Dock.Right);
        row.Children.Add(refreshContent);
        DockPanel.SetDock(state, Dock.Right);
        row.Children.Add(state);
        row.Children.Add(subNav);
        return row;
    }

    private readonly StackPanel multiplayerFooter = new() { VerticalAlignment=VerticalAlignment.Center };

    private FrameworkElement BuildFooter()
    {
        var footer = new Grid { Margin = new Thickness(20, 10, 20, 14) };
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        notice.Margin = new Thickness(0, 0, 0, 8);
        notice.MaxHeight = 92;
        footer.Children.Add(notice);
        var actions = new DockPanel();
        var tools = new WrapPanel();
        Grid.SetRow(actions, 1);
        foreach (var button in new[] { save, restore, openLogs })
        {
            button.Margin = new Thickness(0, 0, 8, 0);
            button.VerticalAlignment = VerticalAlignment.Center;
            tools.Children.Add(button);
        }
        launchVr.SetResourceReference(StyleProperty, "LaunchPrimary");
        launchDesktop.SetResourceReference(StyleProperty, "Launch");
        foreach (var button in new[] { launchVr, launchDesktop, endSession })
        {
            button.Margin = new Thickness(8, 0, 0, 0);
            button.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(button, Dock.Right);
            actions.Children.Add(button);
        }
        DockPanel.SetDock(multiplayerFooter,Dock.Right);
        actions.Children.Add(multiplayerFooter);
        actions.Children.Add(tools);
        footer.Children.Add(actions);
        return footer;
    }

    // A page: a scrolling column of rows (Section, Field, Add) under the given group of the top row.
    private PageStack Page(string key, string group, string title, double maxWidth = 1080)
    {
        var stack = new PageStack { MaxWidth = maxWidth, HorizontalAlignment = HorizontalAlignment.Left }.Named(key + "Content");
        if (key != "Multiplayer") stack.Add(Shapes.Title(new TextBlock { Text = title }));
        var scroll = new ScrollViewer
        {
            Content = stack, Padding = new Thickness(30, 18, 30, 24), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false,
        }.Named(key + "Page");
        AddPage(key, group, title, scroll);
        return stack;
    }

    private void AddPage(string key, string group, string title, FrameworkElement element) => pages.Add(new PageInfo(key, group, title, element));

    private void ShowGroup(string group)
    {
        var target = lastPageOfGroup.TryGetValue(group, out var last) ? last : pages.First(p => p.Group == group).Key;
        ShowPage(target);
    }

    internal void ShowPage(string key)
    {
        var page = pages.FirstOrDefault(p => p.Key == key) ?? pages[0];
        if (page.Group != currentGroup)
        {
            currentGroup = page.Group;
            groupButtons[page.Group].IsChecked = true;
            subNav.Children.Clear();
            foreach (var entry in pages.Where(p => p.Group == page.Group))
            {
                var button = new RadioButton { Content = Ui.Text(entry.Title), GroupName = "Pages", Tag = entry.Key }.Named("Page" + entry.Key);
                button.SetResourceReference(StyleProperty, "SubNav");
                button.Checked += (_, _) => { if (currentPage != entry.Key) ShowPage(entry.Key); };
                subNav.Children.Add(button);
            }
        }
        foreach (RadioButton button in subNav.Children) if (Equals(button.Tag, page.Key)) button.IsChecked = true;
        lastPageOfGroup[page.Group] = page.Key;
        if (currentPage == page.Key) return;
        currentPage = page.Key;
        Ui.Shown(multiplayerFooter,currentPage == "Multiplayer");
        pageHost.Content = page.Element;
        if (page.Key == "Multiplayer") multiplayer.ShowMultiplayer();
        else
        {
            if (!multiplayer.InSession) multiplayer.EndLobby();
            launchDesktop.Text = "Launch"; launchVr.Text = "Launch VR";
            EnableActions();
        }
        if (OpenSelected && openPages is { } open)
        {
            if (page.Key is "Times" or "Statistics") { open.RefreshResults(); FillTimes(); }
            else if (page.Key is "Cars" or "Tracks") PageShown?.Invoke(page.Key);
            else if (page.Key is "Replays" or "Screenshots" or "Setups")
            {
                if (page.Key != "Setups") PrepareOpenMedia(open);
                PageShown?.Invoke(page.Key);
            }
            else if (page.Key == "GetMods") { if (!SelfTesting) _ = modBrowser!.Start(); }
            else open.PageShown(page.Key);
        }
        else PageShown?.Invoke(page.Key);
    }

    // A collapsible section heading on a page; collapsed titles are remembered (launcher-window.json).
    private SectionHeading Section(PageStack page, string title)
    {
        var heading = new SectionHeading(title);
        RegisterHeading(heading);
        page.Add(heading);
        return heading;
    }

    private void RegisterHeading(SectionHeading heading)
    {
        if (sectionHeadings.FirstOrDefault(other => other.Title == heading.Title) is { } shared)
        {
            heading.SetBinding(SectionHeading.IsCheckedProperty, new System.Windows.Data.Binding("IsChecked") {
                Source = shared, Mode = System.Windows.Data.BindingMode.TwoWay });
            return;
        }
        heading.CollapsedChanged += (_, _) =>
        {
            if (!applyingSections) windowPrefs = windowPrefs.WithCollapsed(sectionHeadings.Where(h => h.Collapsed).Select(h => h.Title));
        };
        sectionHeadings.Add(heading);
    }

    private bool applyingSections;

    private static FieldRow Field(PageStack page, string title, UIElement control)
    {
        var row = new FieldRow(title, control);
        page.Add(row);
        return row;
    }

    // ---- pages ----
    private void BuildVrPage()
    {
        var page = Page("VR", "Settings", "VR", 980);
        Section(page, "Headset");
        foreach (var choice in OpenXrRuntimes.Choices) runtime.Items.Add(new Option(choice, OpenXrRuntimes.Label(choice)));
        Field(page, "VR runtime", runtime);
        page.Add(runtimeSummary);
        runtime.SelectionChanged += (_, _) => runtimeSummary.Text = OpenXrRuntimes.Describe(Ui.Selected(runtime) ?? OpenXrRuntimes.Default);
        Field(page, "VR resolution", vrResolution);
        Ui.Tip(vrResolution, "The size of the eye images, as a share of what your VR runtime asks for (per side: 80% is about two thirds of the pixels). Lower it when rFactor cannot keep up with the headset. 100% uses the runtime's own size, which already follows its resolution setting (SteamVR's, for one).");

        Section(page, "In the cockpit");
        Field(page, "Cockpit near clip (cm)", cockpitNear);
        Ui.Tip(cockpitNear, "Lower values keep the dashboard and wheel visible closer to your eyes. Applies in VR.");
        page.Add(Ui.Hint("Recentring happens each time you get into the car, and with the shortcut or controller button set on the Controls page (Ctrl+Delete unless changed there)."));
        page.Add(comfort);
        page.Add(desktopMirror);

        Section(page, "Mirrors and shadows");
        for (var i = 0; i < Choices.MirrorLabels.Length; ++i) mirrors.Items.Add(new Option(i.ToString(), Choices.MirrorLabels[i]));
        Field(page, "Mirrors", mirrors);
        page.Add(Ui.Hint("Sets the game's Rearview option and its Quality preset to Custom for VR sessions (the Normal preset turns mirrors off). Both are put back afterwards."));
        page.Add(mirrorsOnce);
        page.Add(shadowsOnce);

        Section(page, "Seat and HUD for this mod");
        Field(page, "Applies to", presetScope);
        Field(page, "Seat right (cm)", seatRight);
        Field(page, "Seat up (cm)", seatUp);
        Field(page, "Seat forward (cm)", seatForward);
        Field(page, "HUD distance (cm)", hudDistance);
        Field(page, "HUD below eye level (cm)", hudDrop);
        Field(page, "HUD width (cm)", hudWidth);
        Field(page, "HUD right (cm)", hudRight);
        presetMirrors.Items.Add(new Option("", "Same as above"));
        for (var i = 0; i < Choices.MirrorLabels.Length; ++i) presetMirrors.Items.Add(new Option(i.ToString(), Choices.MirrorLabels[i]));
        Field(page, "Mirrors", presetMirrors);
        page.Add(Ui.Row(resetPreset));
        page.Add(Ui.Hint("Saved for the mod picked on Quick drive, or only for its car. A car's values win over its mod's. " +
                         "The in-game seat and HUD panel (keys on the Controls page) changes the same values from the cockpit."));
        presetScope.SelectionChanged += (_, _) => { if (!loadingPreset) LoadPreset(); };
        foreach (var number in new[] { seatRight, seatUp, seatForward, hudDistance, hudDrop, hudWidth, hudRight }) number.ValueChanged += (_, _) => StorePreset();
        presetMirrors.SelectionChanged += (_, _) => StorePreset();
        resetPreset.Click += (_, _) =>
        {
            if (PresetKey() is not { } key) return;
            presets = ModPresets.Replace(presets, new ModPreset(key));
            presetEdits.Add(key);
            LoadPreset();
        };
    }

    private void BuildAppsPage()
    {
        var page = Page("Apps", "Settings", "Apps", 980);
        Section(page, "In-game menu");
        page.Add(appsEnabled);
        page.Add(floatingApps);
        for (var i = 0; i < Choices.Edges.Length; i++) appsEdge.Items.Add(new Option(i.ToString(), Choices.Edges[i]));
        Field(page, "Reveal edge", appsEdge);
        AddAppDescriptions(page);
        page.Add(Ui.Hint("Apps use D3D9On12. Use Save as or Use on track to keep filter edits. Graphics and keyboard changes last for one drive."));
    }

    internal static void AddAppDescriptions(PageStack page)
    {
        page.Add(Ui.Hint("Drag the title bar to move an app or its lower-right corner to resize it. Each app remembers its layout for this drive. Turn off movable windows for the original layout."));
        page.Add(Ui.Hint("Pause the pointer at the selected edge. The app bar runs vertically on the sides and horizontally at the top or bottom. Click an app to open it. The bar and apps stay open until you click × or press Esc. In VR, use the mouse in the game window."));
        page.Add(new SectionHeading("Available apps"));
        page.Add(Ui.Hint("Filters    Browse your library and compare a look with Original."));
        page.Add(Ui.Hint("Seat & HUD    Adjust your view and instruments. Save to the active car or mod preset, or cancel to undo."));
        page.Add(Ui.Hint("Graphics    Tune materials, wetness and lights. To adjust DLSS 5, enable live rendering in Video before starting a desktop drive."));
        page.Add(Ui.Hint("Weather    Change the sky, cloud shadows and visual time for this drive. The race clock and grip stay unchanged."));
        page.Add(Ui.Hint("Controls    Reassign a keyboard control to a free key. Use the launcher for wheel, controller and permanent bindings."));
    }

    private void BuildAdvancedPage()
    {
        var page = Page("Advanced", "Settings", "Advanced", 980);
        Section(page, "Game files");
        page.Add(Ui.Hint("Each session puts the VR renderer (d3d9.dll) and its settings into the game folder and takes them out again when rFactor closes. If the PC or the launcher stopped during a session, restore them here."));
        var restoreHere = Ui.Button("Restore original files", "RestoreFilesAdvanced");
        restoreHere.Click += (_, _) => RestoreFiles();
        var openGame = Ui.Button("Open game folder", "OpenGameFolder");
        openGame.Click += (_, _) => { if (SelectedInstall() is { } game) OpenFolder(game); };
        var openData = Ui.Button("Open data folder", "OpenDataFolder");
        openData.Click += (_, _) => OpenFolder(LauncherSettings.DataDirectory);
        page.Add(Ui.Row(restoreHere, openGame, openData));

        AddAppearance(page);
    }

    private void AddAppearance(PageStack page)
    {
        Section(page, "Appearance");
        var themes = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (key, name) in Themes.All)
        {
            var choice = new RadioButton { Content = Ui.Text(name), GroupName = OpenSelected ? "OpenTheme" : "Theme", IsChecked = key == Themes.Current }.Named("Theme-" + key);
            choice.SetResourceReference(StyleProperty, "Segment");
            choice.Loaded += (_, _) => choice.IsChecked = Themes.Current == key;
            choice.Checked += (_, _) => ChooseTheme(key);
            themes.Children.Add(choice);
        }
        Field(page, "Theme", themes);
        page.Add(Ui.Hint("Dark blue is the launcher's own look. rFactor takes the game's black, white and orange-red, with square corners. " +
                         "Bohloney is black, red and orange, with slanted buttons and cut corners. The change shows at once, in every window, and is saved."));
        var classic = Ui.Button("Switch to the Classic interface", "SwitchInterface");
        classic.Click += (_, _) => SwitchInterface();
        Field(page, "Interface", classic);
        page.Add(Ui.Hint("The Classic interface is the earlier Windows Forms window, with the same settings, presets and records. " +
                         "The launcher saves your settings and opens it at once; switch back from its Advanced tab. Command line: rFactor1VR.exe --classic or --modern for one launch."));

        Section(page, "About");
        page.Add(Ui.TextLabel($"{Branding.Title} {BuildInfo.Version} ({BuildInfo.Channel}), {BuildInfo.Built}, {BuildInfo.Revision}."));
        page.Add(Ui.TextLabel($"Supported rFactor builds: {string.Join(", ", Installations.SupportedBuilds.Select(b => b.Name))}."));
    }

    // Advanced -> Theme: every window takes it at once, and it is saved straight away (only the theme).
    private void ChooseTheme(string key)
    {
        if (key == Themes.Current) return;
        Themes.Set(key);
        choices = choices with { Theme = Themes.Current };
        try { LauncherSettings.Save(LauncherSettings.Load() with { Theme = Themes.Current }); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { notice.Text = "The theme could not be saved: " + error.Message; }
    }

    // Advanced -> Interface: save, start the Classic window and close this one.
    private void SwitchInterface()
    {
        if (supervisor is not null || previewBatch is not null) { notice.Text = "Wait for the session to end before switching the interface."; return; }
        if (OpenSelected)
        {
            if (openPages is not { Busy: false } open || open.CanSave && !open.SaveSettings()) return;
        }
        else if (!SaveChoices()) return;
        try
        {
            Program.StartInterface(classic: true);
            Close();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            notice.Text = "The Classic interface could not start: " + error.Message;
        }
    }

    private void BuildLogsPage()
    {
        var page = Page("Logs", "Settings", "Logs", 1240);
        Section(page, "Diagnostic logging");
        page.Add(diagnosticLogging);
        page.Add(traceRFactor);
        page.Add(crashDump);
        page.Add(fileOpenLog);
        page.Add(Ui.Hint("For tracking down a crash or a problem with a mod; leave it off otherwise. The trace slows loading a little. " +
                         $"A crash dump is about as large as rFactor's memory, often over 1 GB: the newest {GameSession.CrashDumpsKept} are kept. " +
                         "Everything goes into the session's folder under Open logs folder."));
        diagnosticLogging.CheckedChanged += (_, _) => UpdateDiagnosticLogging();

        Section(page, "Last session");
        var refresh = Ui.Button("Refresh", "RefreshLog");
        refresh.Click += (_, _) => ShowLastLog();
        var folder = Ui.Button("Open logs folder", "OpenLogsFolder");
        folder.Click += (_, _) => OpenFolder(Installations.LogDirectory);
        page.Add(Ui.Row(refresh, folder));
        logText.SetResourceReference(StyleProperty, "Log");
        page.Add(logText);
        PageShown += key => { if (key == "Logs") ShowLastLog(); };
    }

    // ---- choices ----
    private void LoadChoices()
    {
        filling = true;
        try
        {
            FillInstalls();
            Ui.SelectValue(runtime, choices.Runtime);
            Ui.SelectValue(mirrors, choices.Mirrors.ToString());
            appsEnabled.Checked = choices.Apps;
            floatingApps.Checked = choices.FloatingApps;
            Ui.SelectValue(appsEdge, choices.AppsEdge.ToString());
            comfort.Checked = choices.VrComfort;
            cockpitNear.Value = choices.CockpitNearCm;
            vrResolution.Value = choices.VrResolutionPercent;
            desktopMirror.Checked = choices.DesktopMirror;
            mirrorsOnce.Checked = choices.MirrorsOnce;
            shadowsOnce.Checked = choices.ShadowsOnce;
            skipIntro.Checked = choices.SkipIntro;
            diagnosticLogging.Checked = choices.DiagnosticLogging;
            traceRFactor.Checked = choices.TraceRFactor;
            crashDump.Checked = choices.CrashDump;
            fileOpenLog.Checked = choices.FileOpenLog;
            Ui.SelectValue(start, choices.Start);
        }
        finally { filling = false; }
        runtimeSummary.Text = OpenXrRuntimes.Describe(choices.Runtime);
        UpdateDiagnosticLogging();
        InstallChanged();
        LoadControls();
    }

    private Choices CurrentChoices()
    {
        var current = choices with
        {
            Runtime = Ui.Selected(runtime) ?? OpenXrRuntimes.Default,
            Apps = appsEnabled.Checked,
            FloatingApps = floatingApps.Checked,
            AppsEdge = Math.Clamp(appsEdge.SelectedIndex, 0, 3),
            RecenterKey = recenterKey.Key,
            RecenterModifiers = recenterKey.Modifiers,
            RecenterButton = recenterDevice,
            SeatPanelKeys = PanelKeysChoice,
            SeatPanelPad = PanelPadChoice,
            SeatPanelWheel = PanelWheelChoice,
            ChaseCamera = ChaseCameraChoice,
            PadRumble = PadRumbleChoice,
            PadEngine = PadEngineChoice,
            PadBraking = PadBrakingChoice,
            Mirrors = int.TryParse(Ui.Selected(mirrors), out var mirror) ? mirror : 1,
            VrComfort = comfort.Checked,
            CockpitNearCm = cockpitNear.Value,
            VrResolutionPercent = vrResolution.Value,
            DesktopMirror = desktopMirror.Checked,
            MirrorsOnce = mirrorsOnce.Checked,
            ShadowsOnce = shadowsOnce.Checked,
            SkipIntro = skipIntro.Checked,
            DiagnosticLogging = diagnosticLogging.Checked,
            TraceRFactor = traceRFactor.Checked,
            CrashDump = crashDump.Checked,
            FileOpenLog = fileOpenLog.Checked,
            Start = Ui.Selected(start) ?? StartModes.Practice,
            SelectedInstall = SelectedInstall(),
            Theme = Themes.Current,
        };
        if (SelectedInstall() is { } game)
            current = current.With(new InstallChoice(game, Ui.Selected(profile), Ui.Selected(mod), Ui.Selected(car), Ui.Selected(track), CurrentVideo()));
        return current;
    }

    private bool SaveChoices()
    {
        try
        {
            choices = CurrentChoices();
            LauncherSettings.Save(choices);
            SavePresets();
            return SaveControls();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            notice.Text = "Settings could not be saved: " + error.Message;
            return false;
        }
    }

    private void RememberSelection()
    {
        if (SelectedInstall() is { } game)
            choices = choices.With(new InstallChoice(game, Ui.Selected(profile), Ui.Selected(mod), Ui.Selected(car), Ui.Selected(track), choices.For(game).Video));
        LoadPreset();
        RefreshDrivePreviews();
        FollowDriveSelection();
        UpdateDriveBest();
        ShowDriveSelectionInBrowsers();
    }

    // ---- installs ----
    private string? SelectedInstall() => Ui.Selected(install);

    private void FillInstalls()
    {
        install.Items.Clear();
        foreach (var folder in Installations.Listed(steamFolder, homeFolder, choices.Added)) install.Items.Add(new Option(folder, Installations.Label(folder, steamFolder)));
        if (!Ui.SelectValue(install, choices.SelectedInstall ?? "") && install.Items.Count > 0) install.SelectedIndex = 0;
        removeInstall.IsEnabled = SelectedInstall() is { } selected && !AlwaysListed(selected);
    }

    // Steam's copy and the launcher's own rFactor folder are listed without being added, and stay.
    private bool AlwaysListed(string folder) =>
        folder.Equals(steamFolder, StringComparison.OrdinalIgnoreCase) || folder.Equals(homeFolder, StringComparison.OrdinalIgnoreCase);

    private void AddInstall()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose an rFactor folder (it contains rFactor.exe)" };
        if (dialog.ShowDialog(this) != true) return;
        var folder = Installations.Normalize(dialog.FolderName);
        if (Installations.Problem(folder) is { } problem) { notice.Text = problem; return; }
        if (!choices.Added.Contains(folder, StringComparer.OrdinalIgnoreCase) && !AlwaysListed(folder))
            choices = choices with { AddedInstalls = [.. choices.Added, folder] };
        choices = choices with { SelectedInstall = folder };
        filling = true;
        try { FillInstalls(); } finally { filling = false; }
        InstallChanged();
    }

    private void RemoveInstall()
    {
        if (SelectedInstall() is not { } folder || AlwaysListed(folder)) return;
        if (GameSession.Pending(folder)) { notice.Text = "Restore the original files of that folder first (a session is active or was interrupted)."; return; }
        choices = choices with
        {
            AddedInstalls = [.. choices.Added.Where(f => !f.Equals(folder, StringComparison.OrdinalIgnoreCase))],
            Selections = [.. (choices.Selections ?? []).Where(s => !s.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase))],
            SelectedInstall = null,
        };
        filling = true;
        try { FillInstalls(); } finally { filling = false; }
        InstallChanged();
        notice.Text = $"Removed {folder} from the list (nothing was deleted).";
    }

    private void InstallChanged()
    {
        ++contentVersion;
        var game = SelectedInstall();
        try { LoadVideo(game); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { LoadVideo(null); }
        removeInstall.IsEnabled = game is not null && !AlwaysListed(game);
        content = null;
        ResetContentCheck();
        ShowChampionship(); // track and car names come with the content
        filling = true;
        try
        {
            profile.Items.Clear(); mod.Items.Clear(); car.Items.Clear(); track.Items.Clear();
        }
        finally { filling = false; }
        RefreshDrivePreviews();
        FillBrowsers();
        if (game is null)
        {
            LoadTimes(null);
            LoadSetups();
            LoadReplays();
            LoadScreenshots();
            LoadRaceSettings();
            if (driveInstallSection is not null) driveInstallSection.Collapsed = false;
            state.Text = "rFactor was not found. Use Add folder… to choose the folder that contains rFactor.exe.";
            EnableActions();
            return;
        }
        if (Installations.Problem(game) is { } problem)
        {
            state.Text = problem;
            EnableActions();
            return;
        }
        RecoverIfIdle(game);
        var saved = choices.For(game);
        filling = true;
        try
        {
            foreach (var name in Installations.Profiles(game)) profile.Items.Add(new Option(name, name));
            if (!Ui.SelectValue(profile, saved.Profile ?? "") && profile.Items.Count > 0) profile.SelectedIndex = SelectDefaultProfile();
        }
        finally { filling = false; }
        LoadRaceSettings();
        state.Text = profile.Items.Count == 0
            ? "No rFactor profile yet: start rFactor once from Steam and create your driver, then come back."
            : $"rFactor {Installations.BuildName(game)}  ·  Reading installed content…";
        LoadContent(game);
        LoadTimes(game);
        RefreshArchiveList();
        EnableActions();
    }

    private int SelectDefaultProfile()
    {
        for (var i = 0; i < profile.Items.Count; ++i)
            if (profile.Items[i] is Option { Value: "Player" }) return i;
        return 0;
    }

    private async void LoadContent(string game)
    {
        var version = ++contentVersion;
        DriveContent? loaded = null;
        string? error = null;
        try { loaded = await Task.Run(() => DriveContent.Load(game)); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { error = failure.Message; }
        if (closed || version != contentVersion) return;
        if (loaded is null)
        {
            state.Text = "The mods could not be read: " + error;
            return;
        }
        contentCheckedAt = DateTime.UtcNow;
        ShowContent(game, loaded);
    }

    // Reads the install again, off the window's thread, and shows what changed; nothing on screen moves
    // when nothing did. When the window comes back to the front: at most every 5 seconds, and not while
    // rFactor runs (it reads the same files) or the content is being read anyway. Refresh and F5 always.
    private async void RescanContent(bool asked)
    {
        if (OpenSelected)
        {
            if (asked) openPages?.Refresh();
            return;
        }
        if (closed || SelfTesting && !asked || SelectedInstall() is not { } game || content is not { } before) return;
        if (contentChecking || !asked && (supervisor is not null || DateTime.UtcNow - contentCheckedAt < TimeSpan.FromSeconds(5))) return;
        contentChecking = true;
        contentCheckedAt = DateTime.UtcNow;
        var version = contentVersion;
        if (asked) notice.Text = "Reading the installed cars, tracks and mods…";
        DriveContent? loaded = null;
        string? error = null;
        try { loaded = await Task.Run(() => DriveContent.Load(game)); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { error = failure.Message; }
        finally { contentChecking = false; }
        if (closed) return;
        if (version != contentVersion || SelectedInstall() != game || content != before)
        {
            if (asked && notice.Text == "Reading the installed cars, tracks and mods…") notice.Text = ""; // read in full meanwhile
            return;
        }
        if (loaded is null)
        {
            if (asked) notice.Text = "The mods could not be read: " + error;
            return;
        }
        if (loaded.ChangesSince(before) is not { } changes)
        {
            if (asked) notice.Text = "No cars, tracks or mods were added or removed.";
            return;
        }
        ++contentVersion;
        ShowContent(game, loaded);
        notice.Text = changes;
    }

    internal async Task<string> RescanContentForTest()
    {
        RescanContent(asked: true);
        for (var i = 0; i < 500 && contentChecking; ++i) await Task.Delay(10);
        return notice.Text;
    }

    private void ShowContent(string game, DriveContent loaded)
    {
        content = loaded;
        if (currentPage == "Mods") _ = CheckContent(); // otherwise when the page is opened
        FillMods(choices.For(game));
        LoadSetups(); // track folders come from the content
        LoadReplays(); // track and car names too
        LoadScreenshots();
        ShowChampionship(); // and the championships' tracks
        AttachChampionshipResults(); // rounds raced while the launcher was closed
        UpdateDriveBest();
        FillBrowsers();
        state.Text = $"rFactor {Installations.BuildName(game)}  ·  {loaded.DriveSummary}";
        if (!OpenSelected) multiplayer.CatalogChanged();
        Ui.Tip(state, game);
        RefreshModList();
        EnableActions();
    }

    private void FillMods(InstallChoice saved)
    {
        if (content is null) return;
        // First visit to this install: start from what the player last picked in the game.
        if (saved.Mod is null && SelectedInstall() is { } game && Ui.Selected(profile) is { } player) saved = content.FromPlayer(game, player);
        filling = true;
        try
        {
            mod.Items.Clear();
            foreach (var item in content.Mods) mod.Items.Add(new Option(item.File, item.Label));
            var series = content.SeriesForCar(saved.Mod,saved.Car,saved.Track) ?? saved.Mod;
            if (!Ui.SelectValue(mod, series ?? "") && mod.Items.Count > 0) mod.SelectedIndex = 0;
        }
        finally { filling = false; }
        ModChanged(saved);
    }

    private void ModChanged(InstallChoice? saved = null)
    {
        if (content is null || Ui.Selected(mod) is not { } file) return;
        saved ??= choices.For(SelectedInstall() ?? "");
        Ui.Tip(mod, content.Describe(file));
        filling = true;
        try
        {
            car.Items.Clear();
            foreach (var item in content.Cars(file)) car.Items.Add(new Option(item.Path, item.Label));
            if (!Ui.SelectValue(car, saved.Car ?? "") && car.Items.Count > 0) car.SelectedIndex = 0;
        }
        finally { filling = false; }
        CarChanged(saved);
        RememberSelection();
    }

    // Presets, championship rounds and confirmed lobby events specify their own series.
    private bool keepSeries;
    private bool SetSeriesCar(string vehicle)
    {
        keepSeries = true;
        try { return Ui.SelectValue(car,vehicle); }
        finally { keepSeries = false; }
    }

    private void CarChanged(InstallChoice? saved = null)
    {
        if (content is null || Ui.Selected(mod) is not { } file) return;
        if (saved == null && !keepSeries && content.SeriesForCar(file,Ui.Selected(car),Ui.Selected(track)) is { } target)
        {
            var choice = choices.For(SelectedInstall() ?? "") with { Mod=target, Car=Ui.Selected(car), Track=Ui.Selected(track) };
            filling = true;
            try { Ui.SelectValue(mod,target); } finally { filling = false; }
            ModChanged(choice);
            return;
        }
        saved ??= choices.For(SelectedInstall() ?? "");
        var keep = Ui.Selected(track) ?? saved.Track;
        filling = true;
        try
        {
            track.Items.Clear();
            foreach (var item in content.Tracks(file, Ui.Selected(car))) track.Items.Add(new Option(item.Path, item.Label));
            if (!Ui.SelectValue(track, keep ?? "") && track.Items.Count > 0) track.SelectedIndex = 0;
        }
        finally { filling = false; }
        LoadPreset();
    }

    private void RecoverIfIdle(string game)
    {
        if (SelfTesting || !GameSession.Pending(game) || supervisor is { HasExited: false } || Installations.IsRunning(game)) return;
        if (GameSession.ReadStatus(game) is { State: SessionStatus.Preparing or SessionStatus.Running or SessionStatus.Restoring } status &&
            DateTime.UtcNow - status.UpdatedUtc < TimeSpan.FromSeconds(30)) return; // a supervisor may still be at work
        try
        {
            if (GameSession.Recover(game, out var kept))
                notice.Text = "An earlier session had not finished; its files are restored." + (kept.Count > 0 ? " " + string.Join(" ", kept) : "");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            notice.Text = "An earlier session's files could not be restored yet: " + error.Message;
        }
    }

    private void RestoreFiles()
    {
        if (SelectedInstall() is not { } game) return;
        if (supervisor is { HasExited: false }) { notice.Text = "A session is running; it restores the files itself when rFactor closes."; return; }
        try
        {
            notice.Text = GameSession.Recover(game, out var kept)
                ? "Restored the original files." + (kept.Count > 0 ? " " + string.Join(" ", kept) : "")
                : "Nothing to restore: no rFactor 1 VR files are in that folder.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            notice.Text = error.Message;
        }
        EnableActions();
    }

    // ---- launch ----
    private void Launch(bool vr)
    {
        if (currentPage == "Multiplayer") { multiplayer.LaunchMultiplayer(vr); return; }
        if (OpenSelected) { _ = openPages!.Launch(vr); return; }
        if (SelectedInstall() is not { } game || content is null || Ui.Selected(profile) is not { } profileName) return;
        if (!SaveChoices()) return;
        try
        {
            var request = LaunchPlan.Request(game, profileName, vr, content, Ui.Selected(mod)!, Ui.Selected(car), Ui.Selected(track), choices, presets, driving: controls,
                raceKeys: ProfileChanges());
            StartSession(request);
            notice.Text = vr ? "Starting rFactor in VR…" : "Starting rFactor…";
            EnableActions();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            notice.Text = error.Message;
        }
    }

    private bool StartMultiplayer(bool vr, Multiplayer lobby, string password)
    {
        if (SelectedInstall() is not { } game || content == null || Ui.Selected(profile) is not { } driver || !SaveChoices()) return false;
        StartSession(LaunchPlan.Network(lobby, game, driver, vr, content, Ui.Selected(mod)!, Ui.Selected(car), Ui.Selected(track),
            choices, presets, controls), password);
        EnableActions();
        return true;
    }

    private void StartSession(SessionRequest request, string password = "")
    {
        if (GameSession.Problem(request, GameSession.ProxySource()) is { } problem) throw new IOException(problem);
        GameSession.WriteRequest(request);
        var startInfo = new ProcessStartInfo(Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "rFactor1VR.exe")) { UseShellExecute = false, CreateNoWindow = true };
        startInfo.ArgumentList.Add("--play");
        startInfo.ArgumentList.Add(GameSession.RequestPath(request.Game));
        if (request.Lobby != null) startInfo.Environment[Multiplayer.Secret] = password;
        supervisor = Process.Start(startInfo) ?? throw new IOException("The session could not start.");
        sessionGame = request.Game;
        sessionTimer.Start();
    }

    private void PollSession()
    {
        if (sessionGame is not { } game) { sessionTimer.Stop(); return; }
        var status = GameSession.ReadStatus(game);
        if (previewBatch is { } batch) notice.Text = batch.Progress;
        else if (status is not null) notice.Text = status.Message;
        if (PresetsWriteTime() != presetsWritten) ReloadPresets(); // the in-game seat panel saved
        if (supervisor is { HasExited: true })
        {
            sessionTimer.Stop();
            var last = GameSession.ReadStatus(game);
            var exitCode = supervisor.ExitCode;
            supervisor.Dispose();
            supervisor = null;
            if (multiplayer.InSession) multiplayer.FinishSession();
            sessionGame = null;
            ShowLastLog();
            if (roundSession is not null) roundSessionEnded = true; // its results come with LoadTimes
            if (previewBatch is null && game == SelectedInstall())
            {
                LoadTimes(game); // the session's results
                LoadSetups(); // setups saved in the garage
                LoadReplays(); // and the session's replay
                LoadScreenshots(); // and its screenshots
                LoadRaceSettings(); // as the session left them (the game's menus may have changed them)
            }
            if (previewBatch is not null) CompletePreview(last, exitCode);
            else if (last is not null) notice.Text = last.Message;
        }
        EnableActions();
    }

    private void RegisterOpenSections(PageStack stack)
    {
        foreach (var child in stack.Children)
        {
            if (child is PageStack nested) RegisterOpenSections(nested);
            // The folder picker must stay visible while the engine or its data is missing.
            if (child is not SectionHeading heading || heading.Title == "Installation and profile") continue;
            heading.Collapsed = windowPrefs.Collapsed().Contains(heading.Title);
            RegisterHeading(heading);
        }
    }

    private string originalStatus = "";
    private void SwitchEngine(bool useOpen)
    {
        if (!multiplayer.SwitchingEngine) multiplayer.EndLobby();
        if (useOpen && openPages is null)
        {
            openPages = new(Owner32, SelectedInstall(), () => content);
            foreach (var stack in openPages.Pages.Values.Select(p => (PageStack)p.Content))
                RegisterOpenSections(stack);
            AddAppearance((PageStack)openPages.Pages["Advanced"].Content);
            openPages.Saving += SaveOpenMedia;
            openPages.CatalogChanged += () => { if (OpenSelected) FillBrowsers(); };
            openPages.CatalogChanged += () => { if (OpenSelected) multiplayer.CatalogChanged(); };
            openPages.Captured += ForgetPicture;
            openPages.Navigate += ShowPage;
            openPages.ReturnToOriginal += () => engine.SelectedIndex = 0;
            openPages.OriginalSelection = () => new("Direct3D 9", Ui.Selected(mod), Ui.Selected(car), Ui.Selected(track), Ui.Selected(start), CurrentRace());
            openPages.Saving += () => {
                var current = LauncherSettings.Load();
                var updated = current with { SeatPanelKeys = PanelKeysChoice, SeatPanelPad = PanelPadChoice, SeatPanelWheel = PanelWheelChoice };
                if (updated != current) LauncherSettings.Save(updated);
            };
            openPages.Changed += EnableActions;
        }
        else if (useOpen) openPages!.UseInstallation(SelectedInstall());
        if (openPages != null)
        {
            (useOpen ? seatBindingsHost : openPages.SeatBindings).Content = null;
            (useOpen ? openPages.SeatBindings : seatBindingsHost).Content = seatBindings;
        }
        originalPages ??= pages.ToArray();
        pages.Clear();
        foreach (var page in originalPages)
        {
            // Keep one route table and one tab order. Only replace engine-specific content.
            pages.Add(useOpen && page.Key is not ("Multiplayer" or "Times" or "Statistics" or "GetMods" or "Replays" or "Screenshots" or "Setups" or "Cars" or "Tracks")
                ? page with { Element = openPages!.Pages[page.Key] } : page);
        }
        ++replaysVersion;
        ++screenshotsVersion;
        ++setupsVersion;
        FillBrowsers();
        Ui.Shown(restore, !useOpen);
        if (!useOpen)
        {
            drivePresets = DrivePresets.Load();
            FillDrivePresets(null);
            RestoreClassicMedia();
            state.Text = originalStatus;
            FillTimes();
        }
        else { originalStatus = state.Text; FillTimes(); }
        currentGroup = currentPage = "";
        ShowPage(multiplayer.SwitchingEngine ? "Multiplayer" : "Drive");
        notice.Text = "";
        EnableActions();
    }

    private void EnableActions()
    {
        if (closing) return;
        var running = supervisor is not null || findingPreviews || previewBatch is not null;
        var canLaunch = currentPage != "Multiplayer" || multiplayer.CanLaunch;
        multiplayer.Content.IsEnabled = !running && !(OpenSelected && openPages?.Busy == true);
        multiplayerFooter.IsEnabled = multiplayer.Content.IsEnabled;
        engine.IsEnabled = !running;
        if (OpenSelected && openPages is { } open)
        {
            engine.IsEnabled = !running && !open.Busy;
            endSession.Text = open.Generating ? "Cancel generation" : "End session";
            endSession.Visibility = open.Generating || open.Running ? Visibility.Visible : Visibility.Collapsed;
            endSession.IsEnabled = open.Generating || open.Running;
            launchDesktop.IsEnabled = canLaunch && !running && open.Ready;
            launchVr.IsEnabled = canLaunch && !running && open.VrReady;
            save.IsEnabled = open.CanSave;
            foreach (var page in pages)
                if (page.Key is "Setups" or "Replays" or "Screenshots" or "GetMods" or "Cars" or "Tracks") page.Element.IsEnabled = !open.Busy;
            state.Text = open.Summary;
            refreshContent.IsEnabled = open.CanRefresh;
            restore.IsEnabled = false;
            notice.Text = open.Message;
            return;
        }
        save.IsEnabled = true;
        var game = SelectedInstall();
        var ready = !running && game is not null && content is not null && profile.SelectedItem is not null && mod.SelectedItem is not null &&
                    car.SelectedItem is not null && track.SelectedItem is not null;
        launchDesktop.IsEnabled = canLaunch && ready;
        launchVr.IsEnabled = canLaunch && ready;
        captureCar.IsEnabled = ready;
        generatePreviews.Text = GenerationLabel;
        generatePreviews.IsEnabled = ready || previewBatch is { Stop: false } || previewScan is { IsCancellationRequested: false };
        restore.IsEnabled = !running && game is not null;
        endSession.Text = previewBatch is null ? "End session" : "Cancel generation";
        endSession.Visibility = supervisor is not null || previewBatch is not null ? Visibility.Visible : Visibility.Collapsed;
        endSession.IsEnabled = previewBatch is { Stop: false } ||
            (previewBatch is null && supervisor is not null && GameSession.ReadStatus(sessionGame ?? "") is { State: SessionStatus.Running });
        install.IsEnabled = addInstall.IsEnabled = refreshContent.IsEnabled = !running;
        EnablePresetButtons();
        EnableSetupButtons();
        EnableReplayButtons();
        EnableContentCheckButtons();
        EnableChampionshipButtons();
        EnableBrowserButtons();
        installArchive.IsEnabled = !running && game is not null;
        uninstallArchive.IsEnabled = !running && receipts.SelectedItems.Count > 0;
    }

    // ---- presets ----
    private string? PresetKey()
    {
        if (Ui.Selected(mod) is not { } rfm) return null;
        return Ui.Selected(presetScope) == "car" && Ui.Selected(car) is { } vehicle ? ModPresets.CarKey(rfm, vehicle) : ModPresets.ModKey(rfm);
    }

    private void LoadPreset()
    {
        var scope = Ui.Selected(presetScope) ?? "mod";
        loadingPreset = true;
        try
        {
            presetScope.Items.Clear();
            var modLabel = mod.SelectedItem is Option m ? m.Label : "this mod";
            var carLabel = car.SelectedItem is Option c ? c.Label : "this car";
            presetScope.Items.Add(new Option("mod", "All cars of " + modLabel));
            presetScope.Items.Add(new Option("car", "Only " + carLabel));
            Ui.SelectValue(presetScope, scope);
            var key = PresetKey();
            var preset = key is null ? new ModPreset("") : presets.LastOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? new ModPreset(key);
            seatRight.Value = preset.SeatRight ?? 0;
            seatUp.Value = preset.SeatUp ?? 0;
            seatForward.Value = preset.SeatForward ?? 0;
            hudDistance.Value = preset.HudDistance ?? ModPreset.DefaultHudDistance;
            hudDrop.Value = preset.HudDrop ?? ModPreset.DefaultHudDrop;
            hudWidth.Value = preset.HudWidth ?? ModPreset.DefaultHudWidth;
            hudRight.Value = preset.HudRight ?? 0;
            Ui.SelectValue(presetMirrors, preset.Mirrors?.ToString() ?? "");
            var enabled = key is not null;
            foreach (UIElement control in new UIElement[] { presetScope, seatRight, seatUp, seatForward, hudDistance, hudDrop, hudWidth, hudRight, presetMirrors, resetPreset }) control.IsEnabled = enabled;
        }
        finally { loadingPreset = false; }
    }

    private void StorePreset()
    {
        if (loadingPreset || PresetKey() is not { } key) return;
        static int? Changed(NumberBox box, int fallback) => box.Value == fallback ? null : box.Value;
        var preset = new ModPreset(key, Changed(seatRight, 0), Changed(seatUp, 0), Changed(seatForward, 0),
            Changed(hudDistance, ModPreset.DefaultHudDistance), Changed(hudDrop, ModPreset.DefaultHudDrop), Changed(hudWidth, ModPreset.DefaultHudWidth),
            int.TryParse(Ui.Selected(presetMirrors), out var mirror) ? mirror : null, Changed(hudRight, 0));
        presets = ModPresets.Replace(presets, preset);
        presetEdits.Add(key);
    }

    // presets.json is shared with the session supervisor, which saves the in-game seat panel's values
    // there: the window writes back only the presets changed here, over what is on disk now.
    private static DateTime PresetsWriteTime()
    {
        try { return File.Exists(ModPresets.PathFor) ? File.GetLastWriteTimeUtc(ModPresets.PathFor) : DateTime.MinValue; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return DateTime.MinValue; }
    }

    private List<ModPreset> MergedPresets()
    {
        var merged = ModPresets.Load();
        foreach (var key in presetEdits)
            merged = ModPresets.Replace(merged, presets.LastOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? new ModPreset(key));
        return merged;
    }

    private void ReloadPresets()
    {
        presetsWritten = PresetsWriteTime();
        presets = MergedPresets();
        LoadPreset();
    }

    private void SavePresets()
    {
        presets = MergedPresets();
        ModPresets.Save(presets);
        presetEdits.Clear();
        presetsWritten = PresetsWriteTime();
    }

    // ---- logs ----
    // The diagnostic parts apply only with Diagnostic logging on.
    private void UpdateDiagnosticLogging()
    {
        foreach (var part in new[] { traceRFactor, crashDump, fileOpenLog }) part.IsEnabled = diagnosticLogging.Checked;
    }

    private void ShowLastLog()
    {
        try
        {
            var folder = Directory.Exists(Installations.LogDirectory)
                ? new DirectoryInfo(Installations.LogDirectory).GetDirectories().OrderByDescending(d => d.Name, StringComparer.Ordinal).FirstOrDefault()
                : null;
            if (folder is null) { logText.Text = "No sessions yet."; return; }
            var text = new System.Text.StringBuilder($"{folder.FullName}{Environment.NewLine}{Environment.NewLine}");
            foreach (var name in new[] { "launcher.log", "proxy.log" })
            {
                var path = Path.Combine(folder.FullName, name);
                if (!File.Exists(path)) continue;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                var lines = reader.ReadToEnd().Split('\n');
                text.AppendLine($"== {name} ({lines.Length} lines{(lines.Length > 400 ? ", last 400" : "")})");
                foreach (var line in lines.TakeLast(400)) text.AppendLine(line.TrimEnd('\r'));
            }
            logText.Text = text.ToString();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { logText.Text = error.Message; }
    }

    // ---- window ----
    private void RestoreWindow()
    {
        windowPrefs = LauncherSettings.LoadWindow();
        var work = SystemParameters.WorkArea;
        Width = Math.Clamp(windowPrefs.Width, MinWidth, Math.Max(MinWidth, work.Width));
        Height = Math.Clamp(windowPrefs.Height, MinHeight, Math.Max(MinHeight, work.Height));
        ApplyCollapsedSections(windowPrefs.CollapsedSections);
        if (windowPrefs.Maximized) WindowState = WindowState.Maximized;
        windowLoaded = true;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (openPages?.Busy == true) { e.Cancel = true; notice.Text = "Wait for Open-rFactor to close first."; return; }
        if (previewBatch is not null)
        {
            e.Cancel = true;
            closeAfterPreview = true;
            StopPreviewBatch();
            return;
        }
        closing = true;
        if (windowLoaded)
        {
            var maximized = WindowState == WindowState.Maximized;
            var size = maximized || WindowState == WindowState.Minimized ? RestoreBounds.Size : new Size(ActualWidth, ActualHeight);
            if (size.Width > 0 && size.Height > 0)
            {
                windowPrefs = new LauncherWindow((int)Math.Round(size.Width), (int)Math.Round(size.Height)) with { Maximized = maximized, CollapsedSections = windowPrefs.CollapsedSections, OpenEngine = OpenSelected };
                try { LauncherSettings.SaveWindow(windowPrefs); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
        // A running session's supervisor carries on and restores the files when rFactor closes.
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        multiplayer.EndLobby();
        closed = true;
        sessionTimer.Stop();
        supervisor?.Dispose();
        StopBrowserLoads();
        base.OnClosed(e);
    }

    internal void ApplyCollapsedSections(string? collapsedTitles)
    {
        var collapsed = (windowPrefs with { CollapsedSections = collapsedTitles }).Collapsed();
        applyingSections = true;
        try
        {
            foreach (var heading in sectionHeadings)
                heading.Collapsed = collapsed.Contains(heading.Title) && (heading != driveInstallSection || SelectedInstall() is not null);
        }
        finally { applyingSections = false; }
        windowPrefs = windowPrefs with { CollapsedSections = collapsedTitles };
    }

    // Help / About (? or F1): version, links, updates and the README (Updates.cs).
    private void ShowAbout()
    {
        using var about = new AboutForm(SelectedInstall(), supervisor is not { HasExited: false } && !SelfTesting);
        about.UpdateAvailable += ShowUpdate; // each check there: a newer release, or none
        about.ShowDialog(new FormsOwner(this));
        if (about.InstallerStarted) Close(); // the installer waits for the launcher to end
    }

    // The title bar's update button, beside Help / About: shown while a newer release is known.
    internal void ShowUpdate(AppRelease? release)
    {
        if (closed) return;
        updateButton.Visibility = release is null ? Visibility.Collapsed : Visibility.Visible;
        updateButton.Text = release is null ? "" : "Update available: " + release.Tag;
        Ui.Tip(updateButton, release is null ? null : $"{Branding.Title} {release.Tag} is available. Click to download and install it.");
    }

    // At startup (Help / About → Check for updates at startup): a quiet check that only reports a
    // newer release. Failures, such as no network, are not shown.
    private async Task CheckUpdatesAtStartup()
    {
        try
        {
            var prefs = UpdatePreferences.Load();
            if (!prefs.CheckAtStartup) return;
            using var http = Updates.CreateClient();
            var release = await new Updates(http).Check(prefs.Experimental, CancellationToken.None);
            if (release is not null) ShowUpdate(release);
        }
        catch (Exception error) when (error is IOException or System.Net.Http.HttpRequestException or System.Text.Json.JsonException or TaskCanceledException
                                          or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException) { }
    }

    private void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            // Without a closing "\": Explorer opens Documents for a quoted folder that ends in one.
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Path.TrimEndingDirectorySeparator(folder) }, UseShellExecute = false })?.Dispose();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { notice.Text = error.Message; }
    }

    private System.Windows.Forms.IWin32Window Owner32 => new FormsOwner(this);
}
