namespace RFactor1VR.Modern;

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

// Shared in-place pages. Classic hosts the same controls in its existing tab strip.
internal sealed partial class OpenRFactorPages
{
    internal const string Original = "rFactor · Direct3D 9";
    internal const string Vulkan = "Open-rFactor · Vulkan 64-bit";
    internal readonly Dictionary<string,ScrollViewer> Pages = [];
    private readonly ComboBox engine = Ui.Combo("Engine");
    private readonly TextBox root = new TextBox { IsReadOnly = true }.Named("OpenGameData"), exe = new() { IsReadOnly = true };
    private readonly ComboBox mode = Ui.Combo("OpenMode"), profile = Ui.Combo("OpenProfile"), series = Ui.Combo("OpenSeries"),
        car = Ui.Combo("OpenCar"), track = Ui.Combo("OpenTrack"), weather = Ui.Combo("OpenWeather"), filter = Ui.Combo("OpenFilter"),
        size = Ui.Combo("OpenResolution"), samples = Ui.Combo("OpenSamples");
    private readonly ComboBox vrFilter = Ui.Combo("OpenVrFilter"), appEdge = Ui.Combo("OpenAppsEdge");
    private readonly Tick liveFilters = Ui.Check("OpenLiveFilters", "Switch filters while driving");
    private readonly Tick apps = Ui.Check("OpenApps", "Show in-game apps while driving");
    private readonly Tick floatingApps = Ui.Check("OpenFloatingApps", "Use high-resolution, movable app windows");
    private readonly Tick mirrorControls = Ui.Check("OpenMirrorControls", "Mirror Direct3D 9 controls");
    private readonly Tick loose = Ui.Check("OpenLoose", "Include loose mods outside Mods"), windowed = Ui.Check("OpenWindowed", "Windowed"),
        vsync = Ui.Check("OpenVSync", "Vertical sync"), shadows = Ui.Check("OpenShadows", "Dynamic shadows"),
        ambient = Ui.Check("OpenAmbient", "Ambient occlusion"), wet = Ui.Check("OpenWet", "Wet track and reflections");
    private readonly ValueSlider time = new ValueSlider(0, 1439, 1, 120, format: n => $"{n / 60:00}:{n % 60:00}").Named("OpenClock");
    private readonly ValueSlider exposure = new ValueSlider(-200, 200, 1, 50,
        format: n => $"{n / 100.0:+0.00;-0.00;0.00} EV").Named("OpenExposure");
    private readonly ComboBox desktopMirrors = Ui.Combo("OpenDesktopMirrors"), vrMirrors = Ui.Combo("OpenVrMirrors");
    private readonly Tick vrHud = Ui.Check("OpenHud", "Show driving HUD");
    private readonly ValueSlider hudWidth = new ValueSlider(60, 220, 1, 20, " cm").Named("OpenHudWidth"),
        hudDistance = new ValueSlider(60, 250, 1, 20, " cm").Named("OpenHudDistance"),
        hudHeight = new ValueSlider(-60, 60, 1, 10, " cm").Named("OpenHudHeight");
    private readonly ValueSlider eyeScale = new ValueSlider(50, 150, 1, 25, "%").Named("OpenEyeScale");
    private readonly NumberBox speed = Ui.Number("OpenSpeed", 0, 60);
    private readonly RaceFields race = new("Open", 103, 1500);
    private NumberBox laps => race.Laps;
    private NumberBox opponents => race.Opponents;
    private readonly ComboBox timeMode = Ui.Combo("OpenTimeMode");
    private bool supportsRules;
    private readonly TextButton scan = Ui.Button("Read content", "OpenScan");
    private readonly TextButton useBundled = Ui.Button("Use bundled engine", "OpenBundled");
    private readonly Tick directNeural = Ui.Check("OpenDirectNeural","Share matching-frame textures directly (experimental)");
    private readonly TextButton liveNeural = Ui.Button("Configure DLSS 5…", "OpenDesktopNeural");
    private readonly TextBlock appsHelp = Ui.Hint("");
    private readonly ComboBox shader = Ui.Combo("OpenShader"), language = Ui.Combo("OpenLanguage"), refresh = Ui.Combo("OpenRefresh");
    private readonly Tick widescreen = Ui.Check("OpenWidescreen", "Widescreen UI"), multiview = Ui.Check("OpenMultiView", "Multiview");
    private readonly List<DisplayMode> modes = [];
    private readonly ComboBox adapter = Ui.Combo("OpenAdapter");
    private readonly NumberBox nearClip = Ui.Number("OpenNearClip", 1, 10);
    private readonly TextBlock depthSummary = Ui.Hint("");
    private readonly ComboBox runtime = Ui.Combo("OpenRuntime");
    private readonly TextBlock runtimeSummary = Ui.Hint("");
    private readonly ChaseCameraFields chase = new("Open");
    private readonly PageStack chaseFields = new();
    private OpenDrive selection = new();
    private readonly SectionHeading setup = new("Installation and profile");
    private string? selectedGame, dataOverrideFor;
    internal OpenRFactor Install => new(root.Text, exe.Text, dataOverrideFor);
    private bool valid, integrated, loaded, supportsVr, supportsHud, supportsFilters, supportsParity, supportsStereoReplay;
    internal string? PackageGame => valid ? Install.Game : null;
    private string catalogSummary = "";
    internal string Summary => library == null ? "Open-rFactor · Vulkan 64-bit" : "Open-rFactor · " + catalogSummary;
    internal bool CanRefresh => integrated && !Busy;
    internal void Refresh() { if (CanRefresh) _ = Run(true); }

    private System.Diagnostics.Process? session;
    internal bool Running => session != null;
    internal void EndSession()
    {
        if (session is not { } game) return;
        try
        {
            game.Refresh();
            if (!game.HasExited) Report(game.CloseMainWindow() ? "Closing Open-rFactor…" :
                "The game window is not ready. Try again once it opens.");
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        { Report(e.Message); }
    }

    internal bool Busy { get; private set; }
    internal bool Ready { get; private set; }
    internal bool VrReady => Ready && supportsVr;
    internal bool CanSave => valid && !Busy;
    internal string Message { get; private set; } = "";
    internal event Action? Changed;
    internal event Action? Saving;
    internal event Action? ReturnToOriginal;

    private void Report(string message)
    {
        Message = message;
        Changed?.Invoke();
    }

    private PageStack Page(string key, string title)
    {
        var stack = new PageStack { MaxWidth = key switch { "Drive" or "Times" => 1400, "VR" or "Video" or "Apps" or "Advanced" => 980, "Controls" => 1100, "Logs" => 1240, _ => 1300 }, HorizontalAlignment = HorizontalAlignment.Left };
        stack.Add(Shapes.Title(new TextBlock { Text = title }));
        var page = new ScrollViewer
        {
            Content = stack, Padding = new Thickness(30,18,30,24), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        }.Named("Open" + key + "Page");
        page.SetResourceReference(Control.BackgroundProperty, "Surface");
        page.SetResourceReference(Control.ForegroundProperty, "Ink");
        Pages.Add(key, page);
        return stack;
    }

    private readonly Forms.IWin32Window owner;
    private readonly Func<DriveContent?>? originalContent;
    internal OpenRFactorPages(Forms.IWin32Window owner, string? game, Func<DriveContent?>? originalContent = null)
    {
        this.originalContent = originalContent;
        this.owner = owner;
        var drive = Page("Drive", "Quick drive");
        BuildBrowser(false); BuildBrowser(true);
        var video = Page("Video", "Video");
        var vr = Page("VR", "VR");
        engine.ItemsSource = new[] { Original, Vulkan };
        engine.SelectedIndex = 1;
        engine.SelectionChanged += (_, _) =>
        {
            if (engine.SelectedIndex != 0) return;
            engine.SelectedIndex = 1;
            ReturnToOriginal?.Invoke();
        };
        Add(drive, "Engine", engine);
        var browseRoot = Ui.Button("Choose game data…", "OpenRoot");
        var browseExe = Ui.Button("Choose rfpc.exe…", "OpenExe");
        BuildDriveCards(drive, owner);
        drive.Add(new SectionHeading("Race settings") { Collapsed = true });
        mode.ItemsSource = new[] { new Option("menu","Main menu"), new Option("practice","Practice · private test day"), new Option("race","Race") };
        weather.ItemsSource = new[] { "Sunny", "Overcast", "Rain", "Monsoon", "Variable" };
        samples.ItemsSource = new[] { "None", "2× MSAA", "4× MSAA" };
        size.Items.Add("Desktop / default window");
        foreach (var resolution in new[] { "1280×720", "1600×900", "1920×1080", "1920×1200", "2560×1080", "2560×1440", "3440×1440", "3840×2160", "5120×1440" })
            size.Items.Add(resolution);
        FillFilters("", "");

        race.AddTo(drive);
        race.End.SelectionChanged += (_, _) => Sync();
        Add(drive, "Time multiplier", speed);
        Add(drive, "Weather", weather);
        drive.Add(Ui.Hint("Weather can affect grip."));
        drive.Add(setup);
        Add(drive, "Game folder", root);
        Add(drive, "Profile", profile);
        Add(drive, "Open-rFactor engine", exe);
        drive.Add(Ui.Row(browseRoot, browseExe, useBundled));
        drive.Add(Ui.Hint("Choose the folder containing GameData and UIData. The first scan copies UserData into a separate folder. The engine reads ZIP, 7z and unpacked folders in Mods."));
        drive.Add(Ui.Hint("Use the bundled engine for Quick Drive, VR, filters and launcher multiplayer. Your existing Open-rFactor engine stays unchanged."));
        var link = Ui.Button("Open-rFactor by retromodding90 ↗", "OpenUpstream");
        link.Click += (_, _) => Try(() => Process.Start(new ProcessStartInfo("https://github.com/retromodding90/Open-rFactor") { UseShellExecute = true }));
        drive.Add(Ui.Row(link));
        drive.Add(Ui.Hint(OpenRFactor.Marker + " · Bundled engine based on 0.8.1 · MPL-2.0 · See NOTICE for attribution."));
        var copyDrive = Ui.Button("Use Direct3D 9 selection", "OpenCopyDrive");
        copyDrive.Click += (_, _) => Try(ImportSelection);
        drive.Add(Ui.Row(scan, copyDrive));
        drive.Add(Ui.Row(loose));
        drive.Add(Ui.Hint("Include loose mods to find series installed directly in rFactor. Read content again after changing this setting."));
        adapter.Items.Add("Automatic");
        adapter.SelectedIndex = 0;
        Pages["Video"].Loaded += (_, _) => ReadDisplays();
        string[] mirrorChoices = ["Use player profile", "Off", "Cockpit mirrors", "Cockpit + centre virtual mirror",
            "Cockpit + side virtual mirrors", "Cockpit + all virtual mirrors"];
        desktopMirrors.ItemsSource = vrMirrors.ItemsSource = mirrorChoices;
        var edit = Ui.Button("Manage filters…", "OpenEditFilters");
        edit.Click += (_, _) => Try(() => {
            var before = Values();
            using var dialog = new MainForm.FilterEditor(root.Text, FilterVideo(), new());
            dialog.ShowDialog(owner);
            FillFilters(dialog.Desktop == Filters.Original && before.Filter == "" ? "" : dialog.Desktop,
                dialog.Vr == Filters.Original && before.VrFilter == "" ? "" : dialog.Vr);
        });
        var graphics = Ui.Button("Graphics profiles…", "OpenGraphicsProfiles");
        graphics.Click += (_, _) => Try(() => {
            using var dialog = new MainForm.GraphicsProfiles(FilterVideo(), new Choices(Apps: apps.Checked, AppsEdge: appEdge.SelectedIndex, FloatingApps: floatingApps.Checked, VrResolutionPercent: eyeScale.Value, CockpitNearCm: nearClip.Value, VrComfort: comfort.Checked, DesktopMirror: mirrorEye.Checked), VulkanGraphics.Capture(Values()));
            if (dialog.ShowDialog(owner) != Forms.DialogResult.OK) return;
            var video = dialog.Restored;
            selection = selection with { DesktopMaterials = video.DesktopDepth, VrMaterials = video.VrDepth, Neural = video.Neural };
            var extras = dialog.Selected.Vulkan;
            FillFilters(extras?.EngineFilter == true ? "" : video.DesktopFilter, extras?.EngineVrFilter == true ? "" : video.VrFilter);
            if (extras != null)
            {
                shadows.Checked = extras.Shadows;
                wet.Checked = extras.Wet;
                ambient.Checked = extras.Ambient;
                exposure.Value = extras.Exposure;
                desktopMirrors.SelectedIndex = extras.DesktopMirrors + 1;
                vrMirrors.SelectedIndex = extras.VrMirrors + 1;
                vrHud.Checked = extras.Hud;
                hudWidth.Value = extras.HudWidth;
                hudDistance.Value = extras.HudDistance;
                hudHeight.Value = extras.HudHeight;
                directNeural.Checked = extras.DirectNeural;
            }
            liveFilters.Checked = extras?.LiveFilters ?? video.LiveFilters;
            SetDisplay(extras?.InheritShader == true ? 0 : video.Shader, video.Widescreen, video.MultiView,
                extras?.InheritLanguage == true ? null : video.Language, video.Refresh);
            eyeScale.Value = dialog.Selected.EyeScale; apps.Checked = dialog.Selected.Apps; appEdge.SelectedIndex = dialog.Selected.AppsEdge;
            floatingApps.Checked = dialog.Selected.FloatingApps;
            nearClip.Value = dialog.Selected.NearCm;
            comfort.Checked = dialog.Selected.Comfort;
            mirrorEye.Checked = dialog.Selected.DesktopMirror;
            UpdateDepth();
            windowed.Checked = video.Windowed; vsync.Checked = video.VSync;
            samples.SelectedIndex = video.Samples >= 4 ? 2 : video.Samples == 2 ? 1 : 0;
            ChooseResolution(extras?.Width ?? video.Width, extras?.Height ?? video.Height);
        });
        video.Add(Ui.Row(graphics));
        video.Add(Ui.Hint("Save and load display settings, filters, weather, materials, DLSS 5 and VR graphics together."));
        video.Add(new SectionHeading("Display"));
        Add(video, "Graphics adapter", adapter);
        Add(video, "Resolution", size);
        video.Add(Ui.Row(windowed, vsync));
        Add(video, "Refresh rate", refresh);
        windowed.CheckedChanged += (_, _) => FillRates(SelectedRate());
        size.SelectionChanged += (_, _) => FillRates(SelectedRate());
        video.Add(new SectionHeading("Rendering"));
        shader.ItemsSource = new[] { "Use game configuration", "Performance (DX7)", "Balanced (DX8)", "Quality (DX9)" };
        Add(video, "Shader level", shader);
        Add(video, "Desktop anti-aliasing", samples);
        video.Add(Ui.Row(widescreen, multiview));
        Add(video, "Game language", language);
        video.Add(Ui.Hint("Shader level selects the game’s material quality. VR and showroom capture use a single window without multiview."));
        video.Add(new SectionHeading("Vulkan rendering"));
        Add(video, "Desktop mirrors", desktopMirrors);
        video.Add(Ui.Row(shadows, ambient, wet));
        video.Add(new SectionHeading("Filters"));
        Add(video, "Desktop filter", filter);
        Add(video, "VR filter", vrFilter);
        video.Add(Ui.Row(edit));
        Add(video, "Exposure adjustment", exposure);
        video.Add(Ui.Hint("Engine settings uses Open-rFactor’s built-in look. Original disables the selected filter."));
        video.Add(liveFilters);
        video.Add(Ui.Hint("Ctrl+Shift+F cycles looks. Ctrl+Shift+C compares with Original. Changes last for this drive."));
        video.Add(new SectionHeading("Materials, lighting and shadows"));
        var flatEffects = Ui.Button("Desktop effects…", "OpenDesktopDepth");
        var vrEffects = Ui.Button("VR effects…", "OpenVrDepth");
        void Effects(bool headset)
        {
            var current = FilterVideo();
            using var editor = new MainForm.DepthEditor(headset, headset ? current.VrDepth : current.DesktopDepth);
            if (editor.ShowDialog(owner) != Forms.DialogResult.OK) return;
            selection = headset ? selection with { VrMaterials = editor.Settings } : selection with { DesktopMaterials = editor.Settings };
            UpdateDepth();
        }
        flatEffects.Click += (_, _) => Try(() => Effects(false));
        vrEffects.Click += (_, _) => Try(() => Effects(true));
        video.Add(Ui.Row(flatEffects, vrEffects));
        video.Add(depthSummary);
        video.Add(new SectionHeading("DLSS 5 Neural Rendering · Desktop"));
        var neuralCopy = Ui.Button("DLSS 5 screenshot copy…", "OpenNeuralScreenshot");
        neuralCopy.Click += (_, _) => Try(() => {
            var shots = PictureDirectory;
            using var picker = new Forms.OpenFileDialog { Title = "Choose an Open-rFactor screenshot",
                InitialDirectory = Directory.Exists(shots) ? shots : Install.Run, RestoreDirectory = true,
                Filter = "Screenshots|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff" };
            if (picker.ShowDialog(owner) != Forms.DialogResult.OK) return;
            if (EditNeural(picker.FileName) is { } copy) Report("Saved " + copy);
        });
        liveNeural.Click += (_, _) => Try(() => EditNeural());
        video.Add(Ui.Row(liveNeural, neuralCopy));
        video.Add(directNeural);
        var appPage = Page("Apps", "Apps");
        appPage.Add(new SectionHeading("In-game menu"));
        appPage.Add(apps);
        appPage.Add(floatingApps);
        appEdge.ItemsSource = Choices.Edges;
        Add(appPage, "Reveal edge", appEdge);
        ModernWindow.AddAppDescriptions(appPage);
        appPage.Add(appsHelp);
        vr.Add(new SectionHeading("Headset"));
        foreach (var choice in OpenXrRuntimes.Choices) runtime.Items.Add(new Option(choice, OpenXrRuntimes.Label(choice)));
        Add(vr, "VR runtime", runtime);
        vr.Add(runtimeSummary);
        runtime.SelectionChanged += (_, _) => UpdateRuntime();
        Add(vr, "VR resolution", eyeScale);
        vr.Add(Ui.Hint("100% uses the headset’s recommended resolution, subject to the runtime’s image limits. Reduce it if the game misses frames."));
        vr.Add(Ui.Hint("The runtime applies only to this 64-bit game session. Connect the headset before Launch VR. SteamVR starts automatically when selected. Set the recenter shortcut on Controls."));
        vr.Add(new SectionHeading("In the cockpit"));
        Add(vr, "Cockpit near clip (cm)", nearClip);
        vr.Add(comfort);
        vr.Add(mirrorEye);
        vr.Add(new SectionHeading("Mirrors and shadows"));
        Add(vr, "VR mirrors", vrMirrors);
        vr.Add(Ui.Hint("Vulkan renders the rear view and shadow maps once per frame and shares them between both eyes."));
        vr.Add(new SectionHeading("Vulkan HUD panel"));
        vr.Add(Ui.Row(vrHud));
        Add(vr, "Panel width", hudWidth);
        Add(vr, "Distance ahead", hudDistance);
        Add(vr, "Height above eye level", hudHeight);
        vr.Add(Ui.Hint("The HUD and virtual mirrors share a transparent panel in front of your seated position. Negative height lowers it. Recentring moves the panel with the cockpit. Virtual mirrors also work with the HUD hidden."));
        AddPlacement(vr);
        browseRoot.Click += (_, _) => {
            using var picker = new Forms.FolderBrowserDialog { InitialDirectory = root.Text, Description = "Choose the folder containing GameData and UIData" };
            if (picker.ShowDialog(owner) != Forms.DialogResult.OK) return;
            root.Text = picker.SelectedPath;
            dataOverrideFor = string.Equals(selectedGame, root.Text, StringComparison.OrdinalIgnoreCase) ? null : selectedGame;
            exe.Text = OpenRFactor.Detect(root.Text) ?? exe.Text;
            Reload();
        };
        browseExe.Click += (_, _) => {
            using var picker = new Forms.OpenFileDialog { Filter = "Open-rFactor engine|rfpc.exe", Title = "Choose a trusted Open-rFactor engine" };
            if (picker.ShowDialog(owner) != Forms.DialogResult.OK) return;
            exe.Text = picker.FileName;
            InvalidateCatalog();
        };
        useBundled.Click += (_, _) => {
            exe.Text = OpenRFactor.Bundled;
            InvalidateCatalog();
        };
        loose.CheckedChanged += (_, _) => { if (!reloading) { selection = Values(); InvalidateCatalog(); } };
        mode.SelectionChanged += (_, _) => Sync();
        filter.SelectionChanged += (_, _) => Sync();
        vrFilter.SelectionChanged += (_, _) => Sync();
        profile.SelectionChanged += (_, _) =>
        {
            if (selection.Rules == null && PlayerPath is { } path)
                LoadRules(RaceSettings.FromPlayer(path) with { RaceEnd = 1, StartTime = null });
        };
        series.SelectionChanged += (_, _) => SelectSeries();
        car.SelectionChanged += (_, _) => { if (!keepSeries) MatchCarSeries(); };
        scan.Click += async (_, _) => await Run(true);
        foreach (var box in new[] { profile, car, track }) box.SelectionChanged += (_, _) => Sync();
        BuildLibrary(owner);
        UseInstallation(game, OpenRFactor.Previous());
        Pages["Drive"].Loaded += (_, _) => QueueBundledScan();
    }

    internal void UseInstallation(string? game) => UseInstallation(game, Install);

    private void UseInstallation(string? game, OpenRFactor? last)
    {
        if (!MainForm.SelfTesting) game = OpenRFactor.DataOnlyHome ?? game;
        selectedGame = game;
        var folder = OpenRFactor.GameFolder(game, last);
        if (!string.Equals(folder, last?.Game, StringComparison.OrdinalIgnoreCase)) last = null;
        dataOverrideFor = last?.DataOverrideFor;
        if (reloaded && string.Equals(root.Text, folder, StringComparison.OrdinalIgnoreCase))
        {
            if (valid && File.Exists(exe.Text)) return;
            exe.Text = OpenRFactor.Detect(folder, last?.Engine) ?? "";
            selection = Values();
            InvalidateCatalog();
            return;
        }
        root.Text = folder;
        exe.Text = OpenRFactor.Detect(folder, last?.Engine) ?? "";
        Reload();
        setup.Collapsed = integrated && (!loaded || profile.Items.Count > 0);
    }

    private void QueueBundledScan()
    {
        var page = Pages["Drive"];
        if (MainForm.SelfTesting || !page.IsLoaded || !integrated || Busy || autoScanned || !BundledEngine()) return;
        autoScanned = true;
        page.Dispatcher.InvokeAsync(async () => { if (!Busy && integrated && BundledEngine()) await Run(true, background: true); });
    }

    private void FillFilters(string desktop, string vr)
    {
        var library = Filters.Library(out _);
        foreach (var (box, id) in new[] { (filter, desktop), (vrFilter, vr) })
        {
            box.Items.Clear(); box.Items.Add("Engine settings");
            foreach (var preset in library) box.Items.Add(preset);
            box.SelectedItem = (object?)library.Find(p => p.Id == id) ?? box.Items[0];
        }
    }

    private VideoSettings FilterVideo()
    {
        var value = Values();
        return new VideoSettings(Width: value.Width > 0 ? Math.Min(7680, value.Width) : 1280,
            Height: value.Height > 0 ? Math.Min(4320, value.Height) : 720, Neural: NeuralDraft(),
            Refresh: value.Refresh, Shader: value.Shader == 0 ? 3 : value.Shader,
            Widescreen: widescreen.Checked, MultiView: multiview.Checked, Language: value.Language ?? "GAME.DIC",
            LiveFilters: value.LiveFilters, Windowed: !value.Fullscreen, Samples: value.Samples, VSync: value.VSync,
            DesktopFilter: value.Filter.Length > 0 ? value.Filter : Filters.Original,
            VrFilter: value.VrFilter is { Length: > 0 } id ? id : Filters.Original,
            DesktopDepth: value.DesktopMaterials ?? LauncherSettings.Load().For(root.Text).Video?.DesktopDepth,
            VrDepth: value.VrMaterials ?? LauncherSettings.Load().For(root.Text).Video?.VrDepth);
    }

    internal string? EditNeural(string? input = null)
    {
        using var editor = new MainForm.NeuralEditor(NeuralDraft(), input, matchingOnly: !supportsParity);
        if (editor.ShowDialog(owner) != Forms.DialogResult.OK || input != null && editor.Output == null) return null;
        selection = selection with { Neural = editor.Settings };
        return editor.Output;
    }

    private NeuralSettings? NeuralDraft() => selection.Neural ??
        (LauncherSettings.Load().For(root.Text).Video?.Neural is { } source ? source with { Live = false, Pipelined = false } : null);

    internal void Save() => SaveSettings();

    internal bool SaveSettings()
    {
        bool saved = false;
        Try(() => {
            Install.CheckEngine();
            Saving?.Invoke();
            selection = Values();
            Install.Save(selection);
            saved = true;
            Report("Open-rFactor settings saved.");
        });
        return saved;
    }

    internal void OpenData() => Try(() => {
        Directory.CreateDirectory(Install.Run);
        Process.Start(new ProcessStartInfo(Install.Run) { UseShellExecute = true });
    });

    internal Task Launch(bool vr) => Run(false, vr);

    private static void Add(PageStack page, string caption, UIElement value) => page.Add(new FieldRow(caption, value));
    private void Try(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException or InvalidDataException or System.Runtime.InteropServices.ExternalException)
        { Report(e.Message); }
    }

    private void UpdateRuntime()
    {
        runtime.IsEnabled = supportsVr;
        runtimeSummary.Text = supportsVr
            ? OpenXrRuntimes.Describe(Ui.Selected(runtime) ?? OpenXrRuntimes.Default, x64: true)
            : "Choose the rFactor1VR OpenXR build of rfpc.exe with its 64-bit openxr_loader.dll on Drive.";
    }

    private void UpdateDepth()
    {
        var video = LauncherSettings.Load().For(root.Text).Video;
        depthSummary.Text = DepthSettings.Summary(selection.DesktopMaterials ?? video?.DesktopDepth, selection.VrMaterials ?? video?.VrDepth);
    }

    private int SelectedRate() => int.TryParse(Ui.Selected(refresh), out int hz) ? hz : 0;
    private void FillRates(int selected)
    {
        refresh.Items.Clear();
        refresh.Items.Add(new Option("0", "Display default"));
        var rates = modes.Where(m => $"{m.Width}×{m.Height}" == size.SelectedItem as string).Select(m => m.Refresh);
        foreach (var hz in rates.Append(selected).Where(h => h > 0).Distinct().Order())
            refresh.Items.Add(new Option(hz.ToString(), $"{hz} Hz"));
        Ui.SelectValue(refresh, selected.ToString());
        refresh.IsEnabled = !windowed.Checked && size.SelectedIndex > 0;
    }

    private void SetDisplay(int level, bool? wide, bool? multi, string? dictionary, int hz)
    {
        shader.SelectedIndex = Math.Clamp(level, 0, 3);
        widescreen.Checked = wide ?? true;
        multiview.Checked = multi ?? false;
        Try(() => {
            if (wide == null || multi == null)
            {
                var defaults = VideoSettings.Read(Install.Game);
                widescreen.Checked = wide ?? defaults.Widescreen;
                multiview.Checked = multi ?? defaults.MultiView;
            }
            ModernWindow.FillLanguages(language, Install.Game, dictionary, true);
        });
        FillRates(hz);
    }

    private bool readDisplays;
    private void ReadDisplays()
    {
        if (readDisplays || MainForm.SelfTesting) return;
        readDisplays = true;
        foreach (var display in VideoDisplays.Read())
        {
            if (!adapter.Items.Contains(display.Name)) adapter.Items.Add(display.Name);
            modes.AddRange(display.FullscreenModes);
            foreach (var resolution in display.FullscreenModes)
            {
                string label = $"{resolution.Width}×{resolution.Height}";
                if (!size.Items.Contains(label)) size.Items.Add(label);
            }
        }
        FillRates(SelectedRate());
    }

    private void SelectAdapter(string? name)
    {
        if (string.IsNullOrEmpty(name)) { adapter.SelectedIndex = 0; return; }
        if (!adapter.Items.Contains(name)) adapter.Items.Add(name);
        adapter.SelectedItem = name;
    }

    private void ChooseResolution(int width, int height)
    {
        if (width <= 0 || height <= 0) { size.SelectedIndex = 0; return; }
        var label = $"{width}×{height}";
        if (!size.Items.Contains(label)) size.Items.Add(label);
        size.SelectedItem = label;
    }

    private bool reloading, reloaded;
    private void Reload()
    {
        reloading = true;
        var defaults = LauncherSettings.Load();
        var original = defaults.For(root.Text);
        selection = root.Text.Length == 0 ? new() : Install.HasSavedDrive ? Install.Load() :
            new(Mode: "practice", Profile: original.Profile ?? "", Series: original.Mod ?? "",
                Car: original.Car ?? "", Track: original.Track ?? "");
        Ui.SelectValue(runtime, selection.Runtime ?? defaults.Runtime);
        if (runtime.SelectedIndex < 0) runtime.SelectedIndex = 0;
        chase.Load(selection.ChaseCamera ?? defaults.ChaseCamera);
        liveFilters.Checked = selection.LiveFilters;
        mirrorControls.Checked = selection.MirrorControls;
        loose.Checked = selection.Loose;
        directNeural.Checked=selection.DirectNeural;
        tracePresents.Checked=selection.FrameTrace;
        mode.SelectedIndex = selection.Mode switch { "practice" => 1, "race" => 2, _ => 0 };
        time.Value = selection.Minutes;
        LoadRules(selection.Rules);
        weather.SelectedIndex = Math.Clamp(selection.Weather, 0, 4);
        speed.Value = Math.Clamp(selection.Scale, 0, 60);
        laps.Value = Math.Clamp(selection.Laps, 1, 1500);
        opponents.Value = Math.Clamp(selection.Opponents, 0, 103);
        samples.SelectedIndex = selection.Samples switch { 2 => 1, 4 => 2, _ => 0 };
        ChooseResolution(selection.Width, selection.Height);
        SetDisplay(selection.Shader, selection.Widescreen, selection.MultiView, selection.Language, selection.Refresh);
        vsync.Checked = selection.VSync;
        windowed.Checked = !selection.Fullscreen;
        LoadOpenControls(defaults);
        recenter.SetShortcut(selection.RecenterKey ?? defaults.RecenterKey, selection.RecenterModifiers ?? defaults.RecenterModifiers);
        nearClip.Value = selection.NearCm ?? defaults.CockpitNearCm;
        SelectAdapter(selection.Adapter);
        UpdateDepth();
        shadows.Checked = selection.Shadows;
        ambient.Checked = selection.Ambient;
        wet.Checked = selection.Wet;
        FillFilters(selection.Filter, selection.VrFilter ?? selection.Filter);
        apps.Checked = selection.Apps; appEdge.SelectedIndex = Math.Clamp(selection.AppsEdge,0,3);
        floatingApps.Checked = selection.FloatingApps;
        exposure.Value = selection.Exposure;
        eyeScale.Value = Math.Clamp(selection.EyeScale, 50, 150);
        desktopMirrors.SelectedIndex = 1 + Math.Clamp(selection.DesktopMirrors, -1, 4);
        vrMirrors.SelectedIndex = 1 + Math.Clamp(selection.VrMirrors, -1, 4);
        vrHud.Checked = selection.VrHud;
        hudWidth.Value = selection.HudWidth;
        hudDistance.Value = selection.HudDistance;
        hudHeight.Value = selection.HudHeight;
        reloading = false;
        reloaded = true;
        InvalidateCatalog();
    }

    private void InvalidateCatalog()
    {
        Ui.Shown(useBundled, !BundledEngine() && File.Exists(OpenRFactor.Bundled));
        library = null;
        resultTrackNames.Clear();
        CatalogChanged?.Invoke();
        autoScanned = false;
        chaseFields.IsEnabled = false;
        supportsRules = false;
        bool extended = false;
        valid = loaded = integrated = supportsVr = supportsHud = supportsFilters = supportsParity = supportsStereoReplay = liveNeural.IsEnabled = false;
        profile.Items.Clear();
        series.Items.Clear();
        car.Items.Clear();
        track.Items.Clear();
        Try(() => {
            integrated = Install.CheckEngine(out supportsVr, out supportsHud, out supportsFilters, out var driveApps, out var weatherApp, out var neuralBuild, out supportsParity, out supportsStereoReplay, out var mirrorBuild, out var chaseBuild, out supportsRules, out extended);
            chaseFields.IsEnabled = chaseBuild;
            mirrorControls.IsEnabled = mirrorBuild || mirrorControls.Checked;
            liveNeural.IsEnabled = neuralBuild;
            appsHelp.Text = weatherApp ? "Save a copy or use the filter on this track to keep your edits. Graphics and keyboard changes last for one drive." :
                driveApps ? "This engine provides Filters, Seat/HUD, Materials and Controls. Select the current bundled engine to add Weather." :
                supportsFilters ? "This engine provides Filters. Select the current bundled engine for the other driving apps." :
                "Choose the current bundled engine to use driving apps.";
            valid = true;
            if (!integrated) mode.SelectedIndex = 0;
            Report(integrated ? "Read content to choose a car and track. The first scan copies UserData." :
                File.Exists(Path.Combine(Install.Game, "OpenRFactor.install")) ? "This data folder requires the bundled engine. Select “Use bundled engine”." :
                "Stock engine · Desktop main menu only. Switch to the bundled engine for full launcher features.");
            if (integrated && Install.CachedCatalog(loose.Checked) is { } cached) ShowCatalog(cached);
        });
        UpdateRuntime();
        Try(ReadResults);
        QueueBundledScan();
        liveFilters.IsEnabled = SeatBindings.IsEnabled = language.IsEnabled = extended;
        floatingApps.IsEnabled = appEdge.IsEnabled = apps.IsEnabled = supportsFilters;
        tracePresents.IsEnabled=directNeural.IsEnabled=supportsParity;
        eyeScale.IsEnabled = supportsVr;
        adapter.IsEnabled = supportsRules;
        steeringRows.IsEnabled = supportsRules;
        recentreRows.IsEnabled = comfort.IsEnabled = mirrorEye.IsEnabled = nearClip.IsEnabled = supportsVr && supportsRules;
        desktopMirrors.IsEnabled = supportsHud;
        vrMirrors.IsEnabled = vrHud.IsEnabled = hudWidth.IsEnabled = hudDistance.IsEnabled = hudHeight.IsEnabled = supportsVr && supportsHud;
        Sync();
    }

    private void Sync()
    {
        mode.IsEnabled = integrated;
        scan.IsEnabled = integrated;
        bool quick = integrated && mode.SelectedIndex > 0;
        profile.IsEnabled = loaded;
        foreach (var field in new[] { series, car, track }) field.IsEnabled = quick && loaded;
        time.IsEnabled = weather.IsEnabled = speed.IsEnabled = quick;
        bool raceSession = quick && mode.SelectedIndex == 2;
        opponents.IsEnabled = raceSession;
        laps.IsEnabled = raceSession && (!supportsRules || Ui.Selected(race.End) is "1" or "3");
        race.Minutes.IsEnabled = supportsRules && raceSession && Ui.Selected(race.End) is "2" or "3";
        race.End.IsEnabled = race.Strength.IsEnabled = race.Formation.IsEnabled = race.Flags.IsEnabled = raceSession && supportsRules;
        timeMode.IsEnabled = race.Damage.IsEnabled = race.Failures.IsEnabled = race.Fuel.IsEnabled = race.Tires.IsEnabled = quick && supportsRules;
        exposure.IsEnabled = new[] { filter, vrFilter }.Any(box => box.SelectedItem is FilterPreset p && p.Id != Filters.Original);
        Ready = !Busy && valid &&
            (!quick || loaded && profile.SelectedItem != null && car.SelectedItem != null && track.SelectedItem != null);
        Changed?.Invoke();
    }

    private void SelectSeries()
    {
        catalogItems.Clear();
        car.Items.Clear();
        track.Items.Clear();
        if (series.SelectedItem is OpenSeries current)
        {
            foreach (var (box, items, id) in new[] { (car, current.Cars, selection.Car), (track, current.Tracks, selection.Track) })
            {
                var repeated = items.GroupBy(i => i.ToString(), StringComparer.CurrentCultureIgnoreCase)
                    .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
                foreach (var item in items.OrderBy(i => i.ToString(), StringComparer.CurrentCultureIgnoreCase))
                {
                    var key = OpenRFactor.ContentKey(root.Text, item.Id, box == track, item.Mount);
                    catalogItems[(box == track, key)] = item;
                    var label = item.ToString();
                    if (repeated.Contains(label))
                    {
                        var relative = Path.GetRelativePath(root.Text, Path.GetFullPath(item.Id, root.Text));
                        label += $"  [{relative}]";
                    }
                    box.Items.Add(new Option(key, label));
                }
                int index = items.FindIndex(i => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && (box != track || selection.TrackMount.Length == 0 || i.Mount == selection.TrackMount));
                if (index >= 0) Ui.SelectValue(box, OpenRFactor.ContentKey(root.Text, items[index].Id, box == track, items[index].Mount));
                if (box.SelectedIndex < 0 && !Ui.SelectValue(box, id) && box.Items.Count > 0) box.SelectedIndex = 0;
            }
        }
        Sync();
    }

    private OpenDrive Values()
    {
        var resolution = size.SelectedIndex > 0 ? ((string)size.SelectedItem!).Split('×').Select(int.Parse).ToArray() : [0, 0];
        return selection with {
            Mode = Ui.Selected(mode) ?? selection.Mode, Profile = ActiveProfile ?? selection.Profile,
            Series = (series.SelectedItem as OpenSeries)?.Item.Id ?? selection.Series,
            Car = ContentItem(car)?.Id ?? selection.Car, Track = ContentItem(track)?.Id ?? selection.Track,
            TrackMount = ContentItem(track)?.Mount ?? selection.TrackMount,
            Loose = loose.Checked, Minutes = time.Value, Weather = weather.SelectedIndex,
            Scale = speed.Value, Opponents = opponents.Value, Laps = laps.Value,
            Width = resolution[0], Height = resolution[1], VSync = vsync.Checked,
            Refresh = SelectedRate(), Shader = Math.Max(0, shader.SelectedIndex),
            Widescreen = widescreen.Checked, MultiView = multiview.Checked,
            Language = Ui.Selected(language) is { Length: > 0 } file ? file : null,
            Samples = new[] { 0, 2, 4 }[samples.SelectedIndex], Shadows = shadows.Checked,
            Ambient = ambient.Checked, Wet = wet.Checked, Exposure = exposure.Value,
            Filter = (filter.SelectedItem as FilterPreset)?.Id ?? "",
            VrFilter = (vrFilter.SelectedItem as FilterPreset)?.Id ?? "",
            Fullscreen = !windowed.Checked, EyeScale = eyeScale.Value,
            DesktopMirrors = desktopMirrors.SelectedIndex - 1, VrMirrors = vrMirrors.SelectedIndex - 1,
            VrHud = vrHud.Checked, HudWidth = hudWidth.Value, HudDistance = hudDistance.Value, HudHeight = hudHeight.Value,
            LiveFilters = liveFilters.Checked, Apps = apps.Checked, AppsEdge = appEdge.SelectedIndex, DirectNeural = directNeural.Checked,
            FloatingApps = floatingApps.Checked,
            FrameTrace = tracePresents.Checked, MirrorControls = mirrorControls.Checked,
            Runtime = Ui.Selected(runtime) ?? OpenXrRuntimes.Default, ChaseCamera = chase.Value, Rules = Rules(), NearCm = nearClip.Value,
            Comfort = comfort.Checked, MirrorLeftEye = mirrorEye.Checked, RecenterButton = recenterButton,
            UseSteering = useSteering.Checked, Steering = SteeringChoice(),
            PadRumble = rumble.Value, PadEngine = engineRumble.Value, PadBraking = brakeRumble.Value,
            RecenterKey = recenter.Key, RecenterModifiers = recenter.Modifiers,
            Adapter = adapter.SelectedIndex > 0 ? adapter.SelectedItem as string : null
        };
    }

    internal Task RunMultiplayer(bool vr, Multiplayer lobby, string password) => Run(false, vr, lobby: lobby, password: password);
    internal string? LobbyCar => ContentItem(car)?.ToString();
    internal string? LobbyTrack => ContentItem(track)?.ToString();
    internal OpenItem? LobbyVehicle => ContentItem(car);
    internal OpenItem? LobbyLayout => ContentItem(track);
    internal IEnumerable<OpenSeries> LobbySeriesList => library?.Series ?? [];

    internal OpenSeries? SeriesForCar(string file, OpenItem vehicle, OpenItem layout) =>
        library?.SeriesForCar(LobbySeries(file),vehicle,layout);

    private void MatchCarSeries()
    {
        if (ContentItem(car) is { } vehicle && ContentItem(track) is { } layout &&
            library?.SeriesForCar(series.SelectedItem as OpenSeries,vehicle,layout) is { } target)
            SetLobbyDrive(target.Item.Id,vehicle,layout);
    }

    private bool keepSeries;
    private void SetSeriesCar(string key)
    {
        keepSeries = true;
        try { Ui.SelectValue(car,key); }
        finally { keepSeries = false; }
    }

    internal void SetLobbyDrive(string file, OpenItem vehicle, OpenItem layout)
    {
        series.SelectedItem = LobbySeries(file);
        SetSeriesCar(OpenRFactor.ContentKey(root.Text, vehicle.Id, false, vehicle.Mount));
        Ui.SelectValue(track, OpenRFactor.ContentKey(root.Text, layout.Id, true, layout.Mount));
    }
    internal OpenSeries? LobbySeries(string file) =>
        library?.Series.FirstOrDefault(s => s.Item.Id.Equals(file,StringComparison.OrdinalIgnoreCase));
    internal IEnumerable<(string Series, string Track)> OnlineLayouts() =>
        library?.Series.SelectMany(s => s.Tracks.Select(t => (s.Item.Id, t.Id))) ?? [];

    private async Task Run(bool catalog, bool vr = false, bool background = false, string? replay = null, string? preview = null, OpenDrive? previewDrive = null,
        Multiplayer? lobby = null, string password = "")
    {
        if (vr && replay != null && !(supportsVr && supportsStereoReplay)) return;
        if (Busy || !catalog && !(replay != null || preview != null ? supportsParity && valid : vr ? VrReady : Ready)) return;
        Busy = true;
        bool browseWhileScanning = background && loaded;
        if (!browseWhileScanning) foreach (var page in Pages.Values) page.IsEnabled = false;
        Sync();
        try
        {
            selection = Values();
            var install = Install;
            bool looseAtStart = selection.Loose;
            if (catalog) { if (!browseWhileScanning) loaded = false; }
            else if (preview == null) { Saving?.Invoke(); install.Save(selection); }
            if (await install.Start(preview != null ? (previewDrive ?? selection) with { Mode="preview", Width=1280, Height=720, Fullscreen=false, Neural=null } : selection, catalog, Report, vr, replay, preview,
                catalog || preview != null ? null : process => { session = process; Changed?.Invoke(); }, lobby, password) is { } result)
            {
                if (install != Install || looseAtStart != loose.Checked) return;
                if (browseWhileScanning) selection = Values();
                ShowCatalog(result);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException)
        { Report(e.Message); }
        finally
        {
            Busy = false;
            Try(ReadResults);
            foreach (var page in Pages.Values) page.IsEnabled = true;
            Sync();
            if (preview == null) QueueBundledScan();
        }
    }

    internal void ShowCatalog(OpenCatalog result)
    {
        if (string.Equals(selectedGame, root.Text, StringComparison.OrdinalIgnoreCase) && originalContent?.Invoke() is { } source)
            result.UseNames(root.Text, source);
        library = result;
        profile.Items.Clear();
        series.Items.Clear();
        car.Items.Clear();
        track.Items.Clear();
        foreach (var player in result.Profiles) profile.Items.Add(player);
        profile.SelectedItem = result.Profiles.FirstOrDefault(p => p == selection.Profile) ?? result.Profiles.FirstOrDefault();
        foreach (var s in result.Series) series.Items.Add(s);
        series.SelectedItem = result.Series.Find(s => s.Item.Id.Equals(selection.Series, StringComparison.OrdinalIgnoreCase)) ?? result.Series.FirstOrDefault();
        if (selection.Car.Length > 0 && selection.Track.Length > 0) MatchCarSeries();
        catalogSummary = $"{result.Series.Count} series · {result.Series.SelectMany(s => s.Cars).Select(i => ContentKey(i, false)).Distinct().Count()} cars · " +
            $"{result.Series.SelectMany(s => s.Tracks).Select(i => ContentKey(i, true)).Distinct().Count()} layouts";
        loaded = true;
        CatalogChanged?.Invoke();
        if (result.Profiles.Count == 0 && Directory.Exists(Path.Combine(Install.Run, "UserData.part")) &&
            !Directory.Exists(Path.Combine(Install.Run, "UserData")))
        {
            setup.Collapsed = false;
            Report("Found the rFactor folder, but the first profile copy was interrupted. Choose Read content to retry.");
            return;
        }
        Report(result.Profiles.Count == 0 ? "Launch Main menu to create a profile, then read content again." : catalogSummary);
        string ContentKey(OpenItem item, bool layout) => OpenRFactor.ContentKey(root.Text, item.Id, layout, item.Mount);
    }
}
