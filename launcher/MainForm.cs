using System.Diagnostics;

namespace RFactor1VR;

// A choice in a combo box: the stored value and what the player sees.
internal sealed record Option(string Value, string Label)
{
    public override string ToString() => Label;
}

// The launcher window. Tabs: Drive (install, profile, mod, car, track), Times (personal bests and
// sessions from rFactor's results: MainForm.Times.cs), Setups (the garage's saved setups:
// MainForm.Setups.cs), Replays (saved replays and the profile's replay options: MainForm.Replays.cs),
// Championships (custom championships of quick races: MainForm.Championships.cs), Mods (library,
// archives, content check),
// VR (headset, cockpit, mirrors, per-mod seat and HUD), Controls (recentre, bindings, steering and
// force feedback: MainForm.Controls.cs), Advanced, Logs. Every section heading is
// collapsible and remembered (launcher-window.json). Launch and Launch VR start the session
// supervisor (rFactor1VR.exe --play, GameSession.cs) and follow its status file.
internal sealed partial class MainForm : LauncherForm
{
    internal static bool SelfTesting { get; set; }

    private LauncherWindow window = new();
    private bool windowLoaded;
    private readonly List<SectionHeader> sectionHeaders = [];
    private Choices choices = LauncherSettings.Load();
    private List<ModPreset> presets = ModPresets.Load();
    private readonly string? steamFolder = SelfTesting ? null : Installations.FindSteam();
    private readonly string? homeFolder = SelfTesting ? null : Installations.Home();

    private readonly SelectableStatusText state = new() { Name = "State" };
    private readonly SelectableStatusText notice = new() { Name = "Notice" };
    private readonly ToolTip tips = new();

    // Drive
    private readonly ComboBox install = Combo("Install");
    private readonly Button addInstall = Button("Add folder…", "AddInstall");
    private readonly Button refreshContent = Button("Refresh content", "RefreshContent");
    private DateTime contentCheckedAt;
    private bool contentChecking;
    private readonly Button removeInstall = Button("Remove", "RemoveInstall");
    private readonly ComboBox profile = Combo("Profile");
    private readonly ComboBox mod = Combo("Mod");
    private readonly ComboBox car = Combo("Car");
    private readonly ComboBox track = Combo("Track");
    private readonly CheckBox skipIntro = Check("SkipIntro", "Skip the intro videos");
    private readonly ComboBox start = Combo("Start");

    // VR
    private readonly ComboBox runtime = Combo("Runtime");
    private readonly Label runtimeSummary = TextLabel("");
    private readonly CheckBox comfort = Check("VrComfort", "Turn off head movement, look-ahead and vibration (recommended)");
    private readonly CheckBox desktopMirror = Check("DesktopMirror", "Show the left eye in the game window");
    private readonly CheckBox appsEnabled = Check("Apps", "Show in-game apps while driving");
    private readonly CheckBox floatingApps = Check("FloatingApps", "Use high-resolution, movable app windows");
    private readonly ComboBox appsEdge = Combo("AppsEdge");
    private readonly ComboBox mirrors = Combo("Mirrors");
    private readonly CheckBox mirrorsOnce = Check("MirrorsOnce", "Draw the mirrors once per frame (faster; no depth between the eyes)");
    private readonly CheckBox shadowsOnce = Check("ShadowsOnce", "Draw the shadows once per frame (faster)");
    private readonly CheckBox diagnosticLogging = Check("DiagnosticLogging", "Diagnostic logging, for bug reports");
    private readonly CheckBox traceRFactor = SubCheck("TraceRFactor", "Trace rFactor: its own detailed log (+trace=5), trace.txt copied into the session's log folder");
    private readonly CheckBox crashDump = SubCheck("CrashDump", "Full-memory crash dump into the session's log folder when rFactor crashes");
    private readonly CheckBox fileOpenLog = SubCheck("FileOpenLog", "Log the last 64 files rFactor opened when it crashes");
    private readonly ComboBox presetScope = Combo("PresetScope");
    private readonly NumericUpDown seatRight = Number("SeatRight", -ModPreset.SeatLimit, ModPreset.SeatLimit);
    private readonly NumericUpDown seatUp = Number("SeatUp", -ModPreset.SeatLimit, ModPreset.SeatLimit);
    private readonly NumericUpDown seatForward = Number("SeatForward", -ModPreset.SeatLimit, ModPreset.SeatLimit);
    private readonly NumericUpDown hudDistance = Number("HudDistance", 40, 400);
    private readonly NumericUpDown hudDrop = Number("HudDrop", -100, 100);
    private readonly NumericUpDown hudWidth = Number("HudWidth", 20, 400);
    private readonly NumericUpDown hudRight = Number("HudRight", -100, 100);
    private readonly ComboBox presetMirrors = Combo("PresetMirrors");
    private readonly Button resetPreset = Button("Reset to defaults", "ResetPreset");
    private bool loadingPreset;
    private readonly HashSet<string> presetEdits = new(StringComparer.OrdinalIgnoreCase); // keys changed here since the last save
    private DateTime presetsWritten = PresetsWriteTime();

    // Logs
    private readonly TextBox logText = new() { Name = "LogText", Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Height = 320, Font = new Font(FontFamily.GenericMonospace, 9) };

    // Footer
    private readonly ComboBox engine = Combo("Engine");
    private TabPage[]? originalTabs, openTabs;
    private Modern.OpenRFactorPages? openPages;
    private readonly Modern.MultiplayerPage multiplayer;
    private readonly TabPage multiplayerTab = new("Multiplayer") { Name = "MultiplayerPage" };
    private bool OpenSelected => engine.SelectedIndex == 1;

    private readonly Button launchDesktop = Button("Launch", "Launch");
    private readonly Button launchVr = Button("Launch VR", "LaunchVR");
    private readonly Button save = Button("Save settings", "SaveSettings");
    private readonly Button updateButton = new() { Name = "UpdateAvailable", AutoSize = true, Visible = false, Anchor = AnchorStyles.Right, Margin = new Padding(8, 0, 8, 0), Padding = new Padding(5, 2, 5, 2), UseMnemonic = false };
    private readonly Button restore = Button("Restore original files", "RestoreFiles");
    private readonly Button openLogs = Button("Open logs", "OpenLogs");
    private readonly Button endSession = Button("End session", "EndSession");

    private readonly System.Windows.Forms.Timer sessionTimer = new() { Interval = 500 };
    private Process? supervisor;
    private string? sessionGame;
    private DriveContent? content;
    private int contentVersion;
    private bool filling;

    internal ModernTabs Tabs { get; }
    private bool closingWindow;
    internal IReadOnlyList<SectionHeader> SectionHeaders => sectionHeaders;
    internal Choices CurrentChoicesForTest() => CurrentChoices();
    internal LauncherWindow WindowPreferences => window;

    public MainForm()
    {
        Text = Branding.Title + " — " + BuildInfo.Channel; Font = new Font("Segoe UI", 10);
        KeyPreview = true; AutoScaleMode = AutoScaleMode.Dpi; MinimumSize = new Size(560, 540);
        ClientSize = new Size(1080, 720); StartPosition = FormStartPosition.CenterScreen;
        LauncherAppearance.Modern = choices.ModernInterface;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 10, 16, 12), ColumnCount = 1, RowCount = 3 };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        foreach (var size in new[] { SizeType.AutoSize, SizeType.Percent, SizeType.AutoSize })
            layout.RowStyles.Add(new(size, size == SizeType.Percent ? 100 : 0));
        var title = TextLabel(Branding.Title); title.Font = new Font(Font.FontFamily, 20, FontStyle.Bold);
        var channel = TextLabel(BuildInfo.Channel + " " + BuildInfo.Version); channel.Name = "Channel"; channel.Tag = "hint";
        var help = new Button { Text = "?", Name = "HelpAbout", AccessibleName = "Help / About", Size = new Size(36, 36), Anchor = AnchorStyles.Right };
        help.Click += (_, _) => ShowAbout();
        HelpRequested += (_, e) => { e.Handled = true; ShowAbout(); }; // F1
        KeyDown += (_, e) => { if (e.KeyCode == Keys.F5 && e.Modifiers == Keys.None) { e.Handled = true; if (refreshContent.Enabled) RescanContent(asked: true); } };
        // Cars, tracks and mods copied into the game folder (or deleted) by hand show up when the
        // launcher comes back to the front.
        Activated += (_, _) => RescanContent(asked: false);
        refreshContent.Click += (_, _) => RescanContent(asked: true);
        tips.SetToolTip(refreshContent, "Reads the install's cars, tracks and mods again (F5), for ones you copied into the game folder or deleted yourself. " +
                                        "The launcher also does this whenever you switch back to it.");
        tips.SetToolTip(help, "Help / About, with updates. You can also press F1.");
        updateButton.Click += (_, _) => ShowAbout(); // as in GRID2VR and DIRT3VR: beside ?, while a newer release exists
        Shown += async (_, _) =>
        {
            if (SelfTesting) return;
            _ = Task.Run(() => Updates.CleanDownloads(DateTime.UtcNow, BuildInfo.Version)); // installers already installed
            await CheckUpdatesAtStartup();
        };
        layout.Controls.Add(new LauncherHeader(Branding.Logo(44), title, channel, updateButton, help));
        Tabs = new ModernTabs { Name = "LauncherTabs", Dock = DockStyle.Fill };
        layout.Controls.Add(Tabs, 0, 1);

        BuildDrivePage();
        BuildTimesPage();
        BuildSetupsPage();
        BuildReplaysPage();
        BuildChampionshipsPage();
        multiplayer = new(() => OpenSelected ? openPages : null,
            () => new(Selected(profile), Selected(mod), Selected(track), car.Text, track.Text, CurrentRace(), Selected(car)),
            () => content, StartMultiplayer, (series,vehicle,layout) => {
                SelectValue(mod,series);
                SetSeriesCar(vehicle);
                SelectValue(track,layout);
            },
            useOpen => engine.SelectedIndex = useOpen ? 1 : 0, SelectedInstall, () => RescanContent(asked:true));
        multiplayer.ActionChanged += text => {
            if (Tabs.SelectedTab != multiplayerTab) return;
            launchDesktop.Text = text;
            launchVr.Text = text + " in VR";
            EnableActions();
        };
        var lobby = new System.Windows.Controls.ScrollViewer {
            Content = multiplayer.Content, Padding = new System.Windows.Thickness(22,16,22,18),
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto
        };
        lobby.Resources.MergedDictionaries.Add(new Modern.Theme());
        lobby.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "Surface");
        multiplayerTab.Controls.Add(new System.Windows.Forms.Integration.ElementHost { Dock = DockStyle.Fill, Child = lobby });
        Tabs.TabPages.Add(multiplayerTab);
        BuildModsPage();
        BuildVideoPage();
        BuildVrPage();
        BuildControlsPage();
        BuildAppsPage();
        BuildAdvancedPage();
        BuildLogsPage();

        notice.Margin = new Padding(0, 0, 0, 6);
        endSession.Visible = false;
        var actionArea = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
        actionArea.ColumnStyles.Add(new(SizeType.Percent, 100));
        actionArea.RowStyles.Add(new(SizeType.AutoSize));
        actionArea.RowStyles.Add(new(SizeType.AutoSize));
        actionArea.Controls.Add(notice, 0, 0);
        actionArea.Controls.Add(new LauncherFooter(launchDesktop, launchVr, save, restore, openLogs, endSession), 0, 1);
        layout.Controls.Add(actionArea, 0, 2);
        Controls.Add(layout);
        void FitStatusLabels()
        {
            var width = Math.Max(1, layout.ClientSize.Width - layout.Padding.Horizontal);
            notice.FitWidth(width);
        }
        layout.SizeChanged += (_, _) => FitStatusLabels(); FitStatusLabels();

        launchDesktop.Click += (_, _) => Launch(false);
        launchVr.Click += (_, _) => Launch(true);
        save.Click += (_, _) => { if (OpenSelected) openPages!.Save(); else if (SaveChoices()) notice.Text = "Settings saved."; };
        restore.Click += (_, _) => RestoreFiles();
        openLogs.Click += (_, _) => { if (OpenSelected) openPages!.OpenData(); else OpenFolder(Installations.LogDirectory); };
        endSession.Click += async (_, _) =>
        {
            if (OpenSelected && openPages is { Running: true }) { openPages.EndSession(); return; }
            if (OpenSelected && openPages is { Generating: true }) { openPages.StopGeneration(); endSession.Enabled = false; return; }
            if (previewBatch is not null) { StopPreviewBatch(); return; }
            if (sessionGame is not { } game) return;
            endSession.Enabled = false;
            notice.Text = "Asking rFactor to close…";
            var closed = await Task.Run(() => GameSession.EndSession(game, GameSession.EndGrace));
            if (!closed) notice.Text = "No rFactor started by rFactor 1 VR is running from that folder.";
        };
        sessionTimer.Tick += (_, _) => PollSession();
        LoadChoices();
    }

    // ---- pages ----
    private readonly NumericUpDown cockpitNear = Number("CockpitNear", 1, 10);
    private readonly ValueSlider vrResolution = new("VrResolution", "VR resolution", Choices.MinVrResolution, Choices.MaxVrResolution, step: 5, tickEvery: 10, suffix: "%");

    private void BuildVrPage()
    {
        var page = Page(Tabs, "VR");
        Section(page, "Headset");
        foreach (var choice in OpenXrRuntimes.Choices) runtime.Items.Add(new Option(choice, OpenXrRuntimes.Label(choice)));
        Field(page, "VR runtime", runtime);
        page.Controls.Add(runtimeSummary);
        runtime.SelectedIndexChanged += (_, _) => runtimeSummary.Text = OpenXrRuntimes.Describe(Selected(runtime) ?? OpenXrRuntimes.Default);
        Field(page, "VR resolution", vrResolution);
        tips.SetToolTip(vrResolution.Track, "The size of the eye images, as a share of what your VR runtime asks for (per side: 80% is about two thirds of the pixels). Lower it when rFactor cannot keep up with the headset. 100% uses the runtime's own size, which already follows its resolution setting (SteamVR's, for one).");

        Section(page, "In the cockpit");
        Field(page, "Cockpit near clip (cm)", cockpitNear);
        tips.SetToolTip(cockpitNear, "Lower values keep the dashboard and wheel visible closer to your eyes. Applies in VR.");
        page.Controls.Add(Hint("Recentring happens each time you get into the car, and with the shortcut or controller button set on the Controls tab (Ctrl+Delete unless changed there)."));
        page.Controls.Add(comfort);
        page.Controls.Add(desktopMirror);

        Section(page, "Mirrors and shadows");
        for (var i = 0; i < Choices.MirrorLabels.Length; ++i) mirrors.Items.Add(new Option(i.ToString(), Choices.MirrorLabels[i]));
        Field(page, "Mirrors", mirrors);
        page.Controls.Add(Hint("Sets the game's Rearview option and its Quality preset to Custom for VR sessions (the Normal preset turns mirrors off). Both are put back afterwards."));
        page.Controls.Add(mirrorsOnce);
        page.Controls.Add(shadowsOnce);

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
        page.Controls.Add(resetPreset);
        page.Controls.Add(Hint("Saved for the mod picked on the Drive tab, or only for its car. A car's values win over its mod's. " +
                               "The in-game seat and HUD panel (keys on the Controls tab) changes the same values from the cockpit."));
        presetScope.SelectedIndexChanged += (_, _) => { if (!loadingPreset) LoadPreset(); };
        foreach (var number in new[] { seatRight, seatUp, seatForward, hudDistance, hudDrop, hudWidth, hudRight }) number.ValueChanged += (_, _) => StorePreset();
        presetMirrors.SelectedIndexChanged += (_, _) => StorePreset();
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
        var page = Page(Tabs, "Apps");
        Section(page, "In-game menu");
        page.Controls.Add(appsEnabled);
        page.Controls.Add(floatingApps);
        for (var i = 0; i < Choices.Edges.Length; i++) appsEdge.Items.Add(new Option(i.ToString(), Choices.Edges[i]));
        Field(page, "Reveal edge", appsEdge);
        page.Controls.Add(Hint("Drag the title bar to move an app or its lower-right corner to resize it. Each app remembers its layout for this drive. Turn off movable windows for the original layout."));
        page.Controls.Add(Hint("Pause the pointer at the selected edge. The app bar runs vertically on the sides and horizontally at the top or bottom. Click an app to open it. The bar and apps stay open until you click × or press Esc. In VR, use the mouse in the game window."));
        Section(page, "Available apps");
        page.Controls.Add(Hint("Filters    Browse your library and compare a look with Original."));
        page.Controls.Add(Hint("Seat & HUD    Adjust your view and instruments. Save to the active car or mod preset, or cancel to undo."));
        page.Controls.Add(Hint("Graphics    Tune materials, wetness and lights. To adjust DLSS 5, enable live rendering in Video before starting a desktop drive."));
        page.Controls.Add(Hint("Weather    Change the sky, cloud shadows and visual time for this drive. The race clock and grip stay unchanged."));
        page.Controls.Add(Hint("Controls    Reassign a keyboard control to a free key. Use the launcher for wheel, controller and permanent bindings."));
        page.Controls.Add(Hint("Apps use D3D9On12. Use Save as or Use on track to keep filter edits. Graphics and keyboard changes last for one drive."));
    }

    private void BuildAdvancedPage()
    {
        var page = Page(Tabs, "Advanced");
        Section(page, "Game files");
        page.Controls.Add(Hint("Each session puts the VR renderer (d3d9.dll) and its settings into the game folder and takes them out again when rFactor closes. If the PC or the launcher stopped during a session, restore them here."));
        var restoreHere = Button("Restore original files", "RestoreFilesAdvanced");
        restoreHere.Click += (_, _) => RestoreFiles();
        var openGame = Button("Open game folder", "OpenGameFolder");
        openGame.Click += (_, _) => { if (SelectedInstall() is { } game) OpenFolder(game); };
        var openData = Button("Open data folder", "OpenDataFolder");
        openData.Click += (_, _) => OpenFolder(LauncherSettings.DataDirectory);
        page.Controls.Add(Row(restoreHere, openGame, openData));

        Section(page, "Appearance");
        var switchInterface = Button("Switch to the Modern interface", "SwitchInterface");
        switchInterface.Click += (_, _) => SwitchInterface();
        Field(page, "Interface", switchInterface);
        page.Controls.Add(Hint("The Modern interface is the newer window, with picture browsers for cars and tracks, on the same settings, presets and records. " +
                               "The launcher saves your settings and opens it at once; switch back from its Advanced page. Command line: rFactor1VR.exe --classic or --modern for one launch."));
        var modern = new AppearanceSwitch { Checked = choices.ModernInterface };
        modern.CheckedChanged += (_, _) =>
        {
            choices = choices with { ModernInterface = modern.Checked };
            LauncherAppearance.Modern = modern.Checked;
            LauncherAppearance.Apply(this);
        };
        Field(page, "Dark blue style", modern);

        Section(page, "About");
        page.Controls.Add(TextLabel($"{Branding.Title} {BuildInfo.Version} ({BuildInfo.Channel}), {BuildInfo.Built}, {BuildInfo.Revision}."));
        page.Controls.Add(TextLabel($"Supported rFactor builds: {string.Join(", ", Installations.SupportedBuilds.Select(b => b.Name))}."));
    }

    private void BuildLogsPage()
    {
        var page = Page(Tabs, "Logs");
        Section(page, "Diagnostic logging");
        page.Controls.Add(diagnosticLogging);
        page.Controls.Add(traceRFactor);
        page.Controls.Add(crashDump);
        page.Controls.Add(fileOpenLog);
        page.Controls.Add(Hint("For tracking down a crash or a problem with a mod; leave it off otherwise. The trace slows loading a little. " +
                               $"A crash dump is about as large as rFactor's memory, often over 1 GB: the newest {GameSession.CrashDumpsKept} are kept. " +
                               "Everything goes into the session's folder under Open logs folder."));
        diagnosticLogging.CheckedChanged += (_, _) => UpdateDiagnosticLogging();

        Section(page, "Last session");
        var refresh = Button("Refresh", "RefreshLog");
        refresh.Click += (_, _) => ShowLastLog();
        var folder = Button("Open logs folder", "OpenLogsFolder");
        folder.Click += (_, _) => OpenFolder(Installations.LogDirectory);
        page.Controls.Add(Row(refresh, folder));
        page.Controls.Add(logText);
        Tabs.SelectedIndexChanged += (_, _) => {
            if (multiplayer.SwitchingEngine) return;
            if (Tabs.SelectedTab == multiplayerTab) { multiplayer.ShowMultiplayer(); return; }
            if (!multiplayer.InSession) multiplayer.EndLobby();
            launchDesktop.Text = "Launch"; launchVr.Text = "Launch VR";
            EnableActions();
            if (OpenSelected && Tabs.SelectedTab is {} tab) openPages?.PageShown(tab.Text);
            else if (Tabs.SelectedTab?.Text == "Logs") ShowLastLog();
        };
    }

    // ---- choices ----
    private void LoadChoices()
    {
        filling = true;
        try
        {
            FillInstalls();
            SelectValue(runtime, choices.Runtime);
            SelectValue(mirrors, choices.Mirrors.ToString());
            appsEnabled.Checked = choices.Apps;
            floatingApps.Checked = choices.FloatingApps;
            SelectValue(appsEdge, choices.AppsEdge.ToString());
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
            SelectValue(start, choices.Start);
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
            Runtime = Selected(runtime) ?? OpenXrRuntimes.Default,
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
            Mirrors = int.TryParse(Selected(mirrors), out var mirror) ? mirror : 1,
            VrComfort = comfort.Checked,
            CockpitNearCm = (int)cockpitNear.Value,
            VrResolutionPercent = (int)vrResolution.Value,
            DesktopMirror = desktopMirror.Checked,
            MirrorsOnce = mirrorsOnce.Checked,
            ShadowsOnce = shadowsOnce.Checked,
            SkipIntro = skipIntro.Checked,
            DiagnosticLogging = diagnosticLogging.Checked,
            TraceRFactor = traceRFactor.Checked,
            CrashDump = crashDump.Checked,
            FileOpenLog = fileOpenLog.Checked,
            Start = Selected(start) ?? StartModes.Practice,
            SelectedInstall = SelectedInstall(),
        };
        if (SelectedInstall() is { } game)
            current = current.With(new InstallChoice(game, Selected(profile), Selected(mod), Selected(car), Selected(track), CurrentVideo()));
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
            choices = choices.With(new InstallChoice(game, Selected(profile), Selected(mod), Selected(car), Selected(track), choices.For(game).Video));
        LoadPreset();
        RefreshDrivePreviews();
        FollowDriveSelection();
        UpdateDriveBest();
    }

    // ---- installs ----
    private string? SelectedInstall() => Selected(install);

    private void FillInstalls()
    {
        install.Items.Clear();
        foreach (var folder in Installations.Listed(steamFolder, homeFolder, choices.Added)) install.Items.Add(new Option(folder, Installations.Label(folder, steamFolder)));
        if (!SelectValue(install, choices.SelectedInstall ?? "") && install.Items.Count > 0) install.SelectedIndex = 0;
        removeInstall.Enabled = SelectedInstall() is { } selected && !AlwaysListed(selected);
    }

    // Steam's copy and the launcher's own rFactor folder are listed without being added, and stay.
    private bool AlwaysListed(string folder) =>
        folder.Equals(steamFolder, StringComparison.OrdinalIgnoreCase) || folder.Equals(homeFolder, StringComparison.OrdinalIgnoreCase);

    private void AddInstall()
    {
        using var dialog = new FolderBrowserDialog { Description = "Choose an rFactor folder (it contains rFactor.exe)", UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var folder = Installations.Normalize(dialog.SelectedPath);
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
        removeInstall.Enabled = game is not null && !AlwaysListed(game);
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
            if (!SelectValue(profile, saved.Profile ?? "") && profile.Items.Count > 0) profile.SelectedIndex = SelectDefaultProfile();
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
        if (IsDisposed || version != contentVersion) return;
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
        if (OpenSelected) { openPages?.Refresh(); return; }
        if (IsDisposed || SelfTesting && !asked || SelectedInstall() is not { } game || content is not { } before) return;
        if (contentChecking || !asked && (supervisor is { HasExited: false } || DateTime.UtcNow - contentCheckedAt < TimeSpan.FromSeconds(5))) return;
        contentChecking = true;
        contentCheckedAt = DateTime.UtcNow;
        var version = contentVersion;
        if (asked) notice.Text = "Reading the installed cars, tracks and mods…";
        DriveContent? loaded = null;
        string? error = null;
        try { loaded = await Task.Run(() => DriveContent.Load(game)); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { error = failure.Message; }
        finally { contentChecking = false; }
        if (IsDisposed) return;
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
        if (Tabs.SelectedTab?.Text == "Mods") _ = CheckContent(); // otherwise when the tab is opened
        FillMods(choices.For(game));
        LoadSetups(); // track folders come from the content
        LoadReplays(); // track and car names too
        LoadScreenshots();
        ShowChampionship(); // and the championships' tracks
        AttachChampionshipResults(); // rounds raced while the launcher was closed
        UpdateDriveBest();
        state.Text = $"rFactor {Installations.BuildName(game)}  ·  {loaded.DriveSummary}";
        if (!OpenSelected) multiplayer.CatalogChanged();
        tips.SetToolTip(state, game);
        RefreshModList();
        EnableActions();
    }

    private void FillMods(InstallChoice saved)
    {
        if (content is null) return;
        // First visit to this install: start from what the player last picked in the game.
        if (saved.Mod is null && SelectedInstall() is { } game && Selected(profile) is { } player) saved = content.FromPlayer(game, player);
        filling = true;
        try
        {
            mod.Items.Clear();
            foreach (var item in content.Mods) mod.Items.Add(new Option(item.File, item.Label));
            var series = content.SeriesForCar(saved.Mod,saved.Car,saved.Track) ?? saved.Mod;
            if (!SelectValue(mod, series ?? "") && mod.Items.Count > 0) mod.SelectedIndex = 0;
        }
        finally { filling = false; }
        ModChanged(saved);
    }

    private void ModChanged(InstallChoice? saved = null)
    {
        if (content is null || Selected(mod) is not { } file) return;
        saved ??= choices.For(SelectedInstall() ?? "");
        tips.SetToolTip(mod, content.Describe(file));
        filling = true;
        try
        {
            car.Items.Clear();
            foreach (var item in content.Cars(file)) car.Items.Add(new Option(item.Path, item.Label));
            if (!SelectValue(car, saved.Car ?? "") && car.Items.Count > 0) car.SelectedIndex = 0;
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
        try { return SelectValue(car,vehicle); }
        finally { keepSeries = false; }
    }

    private void CarChanged(InstallChoice? saved = null)
    {
        if (content is null || Selected(mod) is not { } file) return;
        if (saved == null && !keepSeries && content.SeriesForCar(file,Selected(car),Selected(track)) is { } target)
        {
            var choice = choices.For(SelectedInstall() ?? "") with { Mod=target, Car=Selected(car), Track=Selected(track) };
            filling = true;
            try { SelectValue(mod,target); } finally { filling = false; }
            ModChanged(choice);
            return;
        }
        saved ??= choices.For(SelectedInstall() ?? "");
        var keep = Selected(track) ?? saved.Track;
        filling = true;
        try
        {
            track.Items.Clear();
            foreach (var item in content.Tracks(file, Selected(car))) track.Items.Add(new Option(item.Path, item.Label));
            if (!SelectValue(track, keep ?? "") && track.Items.Count > 0) track.SelectedIndex = 0;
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
        if (Tabs.SelectedTab == multiplayerTab) { multiplayer.LaunchMultiplayer(vr); return; }
        if (OpenSelected) { _ = openPages!.Launch(vr); return; }
        if (SelectedInstall() is not { } game || content is null || Selected(profile) is not { } profileName) return;
        if (!SaveChoices()) return;
        try
        {
            var request = LaunchPlan.Request(game, profileName, vr, content, Selected(mod)!, Selected(car), Selected(track), choices, presets, driving: controls,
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
        if (SelectedInstall() is not { } game || content == null || Selected(profile) is not { } driver || !SaveChoices()) return false;
        StartSession(LaunchPlan.Network(lobby, game, driver, vr, content, Selected(mod)!, Selected(car), Selected(track),
            choices, presets, controls), password);
        EnableActions();
        return true;
    }

    private void StartSession(SessionRequest request, string password = "")
    {
        if (GameSession.Problem(request, GameSession.ProxySource()) is { } problem) throw new IOException(problem);
        GameSession.WriteRequest(request);
        var start = new ProcessStartInfo(Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "rFactor1VR.exe")) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--play");
        start.ArgumentList.Add(GameSession.RequestPath(request.Game));
        if (request.Lobby != null) start.Environment[Multiplayer.Secret] = password;
        supervisor = Process.Start(start) ?? throw new IOException("The session could not start.");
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

    private void SwitchEngine(bool useOpen)
    {
        if (!multiplayer.SwitchingEngine) multiplayer.EndLobby();
        if (useOpen && openPages is null)
        {
            openPages = new(this, SelectedInstall(), () => content);
            openPages.SeatBindings.Content = seatBindingsHost;
            openPages.Navigate += key => { if (openTabs?.FirstOrDefault(t => t.Text == key) is { } tab) Tabs.SelectedTab = tab; };
            openPages.ReturnToOriginal += () => engine.SelectedIndex = 0;
            openPages.OriginalSelection = () => new("Direct3D 9", Selected(mod), Selected(car), Selected(track), Selected(start), CurrentRace());
            openPages.Saving += () => {
                var current = LauncherSettings.Load();
                var updated = current with { SeatPanelKeys = PanelKeysChoice, SeatPanelPad = PanelPadChoice, SeatPanelWheel = PanelWheelChoice };
                if (updated != current) LauncherSettings.Save(updated);
            };
            openPages.Changed += EnableActions;
            openPages.CatalogChanged += () => { if (OpenSelected) multiplayer.CatalogChanged(); };
        }
        else if (useOpen) openPages!.UseInstallation(SelectedInstall());
        originalTabs ??= Tabs.TabPages.Cast<TabPage>().ToArray();
        if (openPages != null)
        {
            var parent = originalTabs.Single(t => t.Text == "Controls").Controls[0];
            if (useOpen)
            {
                seatBindings.Tag = parent.Controls.GetChildIndex(seatBindings);
                parent.Controls.Remove(seatBindings);
                seatBindingsHost.Child = seatBindings;
            }
            else if (seatBindingsHost.Child != null)
            {
                seatBindingsHost.Child = null;
                parent.Controls.Add(seatBindings);
                parent.Controls.SetChildIndex(seatBindings, (int)seatBindings.Tag!);
            }
        }
        if (useOpen && openTabs == null)
        {
            var modern = Modern.Ui.Button("Switch to the Modern interface", "OpenSwitchInterface");
            modern.Click += (_, _) => SwitchInterface();
            ((Modern.PageStack)openPages!.Pages["Advanced"].Content).Add(modern);
            var browser = Modern.Ui.Button("Get mods…", "OpenGetMods");
            browser.Click += (_, _) => OpenGetMods();
            ((Modern.PageStack)openPages.Pages["Mods"].Content).Add(browser);
            string[] order = ["Drive","Times","Setups","Replays","Championships","Mods","Video","VR","Controls","Apps","Advanced","Logs",
                "Statistics","Screenshots","Cars","Tracks"];
            var tabs = openPages.Pages.OrderBy(item => Array.IndexOf(order, item.Key)).Select(item =>
            {
                var tab = new TabPage(item.Key) { Name = "Open" + item.Key + "Page" };
                item.Value.Resources.MergedDictionaries.Add(new Modern.Theme());
                tab.Controls.Add(new System.Windows.Forms.Integration.ElementHost { Dock = DockStyle.Fill, Child = item.Value });
                return tab;
            }).ToList();
            tabs.Insert(tabs.FindIndex(t => t.Text == "Championships") + 1, multiplayerTab);
            openTabs = tabs.ToArray();
        }
        if (!useOpen) { drivePresets = DrivePresets.Load(); FillDrivePresets(null); }
        restore.Visible = !useOpen;
        Tabs.SuspendLayout();
        Tabs.TabPages.Clear();
        Tabs.TabPages.AddRange(useOpen ? openTabs! : originalTabs);
        if (multiplayer.SwitchingEngine) Tabs.SelectedTab = multiplayerTab;
        else Tabs.SelectedIndex = 0;
        Tabs.ResumeLayout();
        notice.Text = "";
        EnableActions();
    }

    private void EnableActions()
    {
        if (WindowClosing) return;
        var running = supervisor is not null || findingPreviews || previewBatch is not null;
        var canLaunch = Tabs.SelectedTab != multiplayerTab || multiplayer.CanLaunch;
        multiplayer.Content.IsEnabled = !running && !(OpenSelected && openPages?.Busy == true);
        engine.Enabled = !running;
        if (OpenSelected && openPages is { } open)
        {
            launchDesktop.Enabled = canLaunch && !running && open.Ready;
            launchVr.Enabled = canLaunch && !running && open.VrReady;
            save.Enabled = open.CanSave;
            engine.Enabled = !running && !open.Busy;
            endSession.Visible = endSession.Enabled = open.Generating || open.Running;
            endSession.Text = open.Generating ? "Cancel generation" : "End session";
            refreshContent.Enabled = open.CanRefresh;
            restore.Enabled = false;
            notice.Text = open.Message;
            return;
        }
        save.Enabled = true;
        var game = SelectedInstall();
        var ready = !running && game is not null && content is not null && profile.SelectedItem is not null && mod.SelectedItem is not null &&
                    car.SelectedItem is not null && track.SelectedItem is not null;
        launchDesktop.Enabled = canLaunch && ready;
        launchVr.Enabled = canLaunch && ready;
        if (driveCarCard is not null) driveCarCard.CaptureButton.Enabled = ready;
        generatePreviews.Text = GenerationLabel;
        generatePreviews.Enabled = ready || previewBatch is { Stop: false } || previewScan is { IsCancellationRequested: false };
        restore.Enabled = !running && game is not null;
        var endText = previewBatch is null ? "End session" : "Cancel generation";
        if (endSession.Text != endText)
        {
            endSession.Text = endText;
            endSession.Parent?.PerformLayout();
        }
        endSession.Visible = supervisor is not null || previewBatch is not null;
        endSession.Enabled = previewBatch is { Stop: false } ||
            (previewBatch is null && supervisor is not null && GameSession.ReadStatus(sessionGame ?? "") is { State: SessionStatus.Running });
        install.Enabled = addInstall.Enabled = refreshContent.Enabled = !running;
        EnablePresetButtons();
        EnableSetupButtons();
        EnableReplayButtons();
        EnableContentCheckButtons();
        EnableChampionshipButtons();
        installArchive.Enabled = !running && game is not null;
        uninstallArchive.Enabled = !running && receipts.SelectedItems.Count > 0;
    }

    // ---- presets ----
    private string? PresetKey()
    {
        if (Selected(mod) is not { } rfm) return null;
        return Selected(presetScope) == "car" && Selected(car) is { } vehicle ? ModPresets.CarKey(rfm, vehicle) : ModPresets.ModKey(rfm);
    }

    private void LoadPreset()
    {
        var scope = Selected(presetScope) ?? "mod";
        loadingPreset = true;
        try
        {
            presetScope.Items.Clear();
            var modLabel = mod.SelectedItem is Option m ? m.Label : "this mod";
            var carLabel = car.SelectedItem is Option c ? c.Label : "this car";
            presetScope.Items.Add(new Option("mod", "All cars of " + modLabel));
            presetScope.Items.Add(new Option("car", "Only " + carLabel));
            SelectValue(presetScope, scope);
            var key = PresetKey();
            var preset = key is null ? new ModPreset("") : presets.LastOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? new ModPreset(key);
            seatRight.Value = preset.SeatRight ?? 0;
            seatUp.Value = preset.SeatUp ?? 0;
            seatForward.Value = preset.SeatForward ?? 0;
            hudDistance.Value = preset.HudDistance ?? ModPreset.DefaultHudDistance;
            hudDrop.Value = preset.HudDrop ?? ModPreset.DefaultHudDrop;
            hudWidth.Value = preset.HudWidth ?? ModPreset.DefaultHudWidth;
            hudRight.Value = preset.HudRight ?? 0;
            SelectValue(presetMirrors, preset.Mirrors?.ToString() ?? "");
            var enabled = key is not null;
            foreach (Control control in new Control[] { presetScope, seatRight, seatUp, seatForward, hudDistance, hudDrop, hudWidth, hudRight, presetMirrors, resetPreset }) control.Enabled = enabled;
        }
        finally { loadingPreset = false; }
    }

    private void StorePreset()
    {
        if (loadingPreset || PresetKey() is not { } key) return;
        static int? Changed(NumericUpDown box, int fallback) => (int)box.Value == fallback ? null : (int)box.Value;
        var preset = new ModPreset(key, Changed(seatRight, 0), Changed(seatUp, 0), Changed(seatForward, 0),
            Changed(hudDistance, ModPreset.DefaultHudDistance), Changed(hudDrop, ModPreset.DefaultHudDrop), Changed(hudWidth, ModPreset.DefaultHudWidth),
            int.TryParse(Selected(presetMirrors), out var mirror) ? mirror : null, Changed(hudRight, 0));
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
        foreach (var part in new[] { traceRFactor, crashDump, fileOpenLog }) part.Enabled = diagnosticLogging.Checked;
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
    protected override void OnLoad(EventArgs e)
    {
        RestoreWindow();
        base.OnLoad(e);
    }

    private void RestoreWindow()
    {
        window = LauncherSettings.LoadWindow();
        if (window.OpenEngine || !SelfTesting && OpenRFactor.DataOnlyHome != null) engine.SelectedIndex = 1;
        var work = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(LauncherAppearance.Px(this, 560), work.Width), Math.Min(LauncherAppearance.Px(this, 540), work.Height));
        var available = new Size(work.Width - (Width - ClientSize.Width), work.Height - (Height - ClientSize.Height));
        ClientSize = window.ClientSizeAtDpi(DeviceDpi, available);
        if (StartPosition != FormStartPosition.Manual) Location = new Point(work.Left + (work.Width - Width) / 2, work.Top + (work.Height - Height) / 2);
        var collapsed = window.CollapsedSections;
        window = LauncherWindow.FromClientSize(ClientSize, DeviceDpi) with { Maximized = window.Maximized, CollapsedSections = collapsed };
        ApplyCollapsedSections(collapsed);
        if (window.Maximized) WindowState = FormWindowState.Maximized;
        windowLoaded = true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && openPages?.Busy == true) { e.Cancel = true; notice.Text = "Wait for Open-rFactor to close first."; return; }
        if (e.CloseReason == CloseReason.UserClosing && previewBatch is not null)
        {
            e.Cancel = true;
            closeAfterPreview = true;
            StopPreviewBatch();
            return;
        }
        if (windowLoaded)
        {
            var maximized = WindowState == FormWindowState.Maximized;
            var size = maximized || WindowState == FormWindowState.Minimized ? RestoreBounds.Size - (Size - ClientSize) : ClientSize;
            window = LauncherWindow.FromClientSize(size, DeviceDpi) with { Maximized = maximized, CollapsedSections = window.CollapsedSections, OpenEngine = OpenSelected };
            try { LauncherSettings.SaveWindow(window); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        // A running session's supervisor carries on and restores the files when rFactor closes.
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        // From here on, the handlers that tearing down the lists sets off fill nothing again.
        if (disposing) closingWindow = true;
        if (disposing) multiplayer?.EndLobby();
        if (disposing && originalTabs != null)
            foreach (var tab in (OpenSelected ? originalTabs : openTabs!)) if (tab != multiplayerTab) tab.Dispose();
        if (disposing) { sessionTimer.Dispose(); supervisor?.Dispose(); tips.Dispose(); drivePreviewMenu?.Dispose(); playerRowFont?.Dispose(); differsFont?.Dispose(); }
        base.Dispose(disposing);
    }

    internal void ApplyCollapsedSections(string? collapsedTitles)
    {
        var collapsed = (window with { CollapsedSections = collapsedTitles }).Collapsed();
        foreach (var header in sectionHeaders)
            header.Collapsed = collapsed.Contains(header.Title) && (header != driveInstallSection || SelectedInstall() is not null);
    }

    // Help / About (? or F1): version, links, updates and the README (Updates.cs).
    private void ShowAbout()
    {
        using var about = new AboutForm(SelectedInstall(), supervisor is not { HasExited: false } && !SelfTesting);
        about.UpdateAvailable += ShowUpdate; // each check there: a newer release, or none
        about.ShowDialog(this);
        if (about.InstallerStarted) Close(); // the installer waits for the launcher to end
    }

    // The header's update button, beside Help / About: shown while a newer release is known.
    internal void ShowUpdate(AppRelease? release)
    {
        if (IsDisposed) return;
        updateButton.Visible = release is not null;
        updateButton.Text = release is null ? "" : "Update available: " + release.Tag;
        updateButton.AccessibleDescription = release is null ? "" : $"{Branding.Title} {release.Tag} is available. Click to download and install it.";
        tips.SetToolTip(updateButton, updateButton.AccessibleDescription);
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

    // Advanced -> Interface: save, start the Modern window and close this one.
    private void SwitchInterface()
    {
        if (supervisor is not null || previewBatch is not null) { notice.Text = "Wait for the session to end before switching the interface."; return; }
        if (OpenSelected ? openPages!.CanSave && !openPages.SaveSettings() : !SaveChoices()) return;
        try
        {
            Program.StartInterface(classic: false);
            Close();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            notice.Text = "The Modern interface could not start: " + error.Message;
        }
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

    // ---- control helpers ----
    private static string? Selected(ComboBox box) => (box.SelectedItem as Option)?.Value;

    private static bool SelectValue(ComboBox box, string value)
    {
        for (var i = 0; i < box.Items.Count; ++i)
            if (box.Items[i] is Option option && option.Value.Equals(value, StringComparison.OrdinalIgnoreCase)) { box.SelectedIndex = i; return true; }
        return false;
    }

    private static ComboBox Combo(string name) => new() { Name = name, DropDownStyle = ComboBoxStyle.DropDownList, MaxDropDownItems = 20 };
    private static CheckBox Check(string name, string text) => new() { Name = name, Text = text, AutoSize = true, Margin = new Padding(0, 4, 0, 6), UseMnemonic = false };
    private static CheckBox SubCheck(string name, string text) { var box = Check(name, text); box.Margin = new Padding(24, 2, 0, 4); return box; }
    private static NumericUpDown Number(string name, int minimum, int maximum) => new() { Name = name, Minimum = minimum, Maximum = maximum, Width = 90 };
    private static Button Button(string text, string name) => new() { Text = text, Name = name, AutoSize = true, Padding = new Padding(5, 2, 5, 2), UseMnemonic = false };
    private static Label TextLabel(string text) => new() { Text = text, AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 4, 0, 10) };
    private static Label Hint(string text) { var label = TextLabel(text); label.Tag = "hint"; return label; }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 2, 0, 8) };
        foreach (var control in controls) { control.Margin = new Padding(0, 0, 8, 0); row.Controls.Add(control); }
        return row;
    }

    private static VerticalStack Page(TabControl tabs, string title)
    {
        var page = new TabPage(title) { Name = title + "Page", Padding = new Padding(16), AutoScroll = true, BackColor = SystemColors.Control };
        var stack = new VerticalStack { Name = title + "Content" };
        page.Controls.Add(stack); tabs.TabPages.Add(page);
        return stack;
    }

    private SectionHeader Section(Control parent, string title)
    {
        var header = new SectionHeader(title) { Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 12, 0, 8) };
        header.CollapsedChanged += (_, _) => window = window.WithCollapsed(sectionHeaders.Where(h => h.Collapsed).Select(h => h.Title).Distinct());
        sectionHeaders.Add(header); parent.Controls.Add(header);
        return header;
    }

    private static void Field(Control parent, string title, Control control) => parent.Controls.Add(new SettingRow(title, control));
}
