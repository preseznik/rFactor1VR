namespace RFactor1VR.Modern;

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

// Shared in-place pages. Classic hosts the same controls in its existing tab strip.
internal sealed class OpenRFactorPages
{
    internal const string Original = "rFactor · Direct3D 9";
    internal const string Vulkan = "Open-rFactor · Vulkan 64-bit";
    internal readonly Dictionary<string,ScrollViewer> Pages = [];
    private readonly ComboBox engine = Ui.Combo("Engine");
    private readonly TextBox root = new() { IsReadOnly = true }, exe = new() { IsReadOnly = true };
    private readonly ComboBox mode = Ui.Combo("OpenMode"), profile = Ui.Combo("OpenProfile"), series = Ui.Combo("OpenSeries"),
        car = Ui.Combo("OpenCar"), track = Ui.Combo("OpenTrack"), weather = Ui.Combo("OpenWeather"), filter = Ui.Combo("OpenFilter"),
        size = Ui.Combo("OpenResolution"), samples = Ui.Combo("OpenSamples");
    private readonly Tick loose = Ui.Check("OpenLoose", "Include loose mods outside Mods"), fullscreen = Ui.Check("OpenFullscreen", "Fullscreen"),
        vsync = Ui.Check("OpenVSync", "VSync"), shadows = Ui.Check("OpenShadows", "Dynamic shadows"),
        ambient = Ui.Check("OpenAmbient", "Ambient occlusion"), wet = Ui.Check("OpenWet", "Wet track and reflections");
    private readonly ValueSlider time = new ValueSlider(0, 1435, 5, 120, format: n => $"{n / 60:00}:{n % 60:00}").Named("OpenClock");
    private readonly ValueSlider exposure = new ValueSlider(-200, 200, 5, 50,
        format: n => $"{n / 100.0:+0.00;-0.00;0.00} EV").Named("OpenExposure");
    private readonly ComboBox desktopMirrors = Ui.Combo("OpenDesktopMirrors"), vrMirrors = Ui.Combo("OpenVrMirrors");
    private readonly Tick vrHud = Ui.Check("OpenHud", "Show driving HUD");
    private readonly ValueSlider hudWidth = new ValueSlider(60, 220, 5, 20, " cm").Named("OpenHudWidth"),
        hudDistance = new ValueSlider(60, 250, 5, 20, " cm").Named("OpenHudDistance"),
        hudHeight = new ValueSlider(-60, 60, 1, 10, " cm").Named("OpenHudHeight");
    private readonly ValueSlider eyeScale = new ValueSlider(50, 150, 5, 25, "%").Named("OpenEyeScale");
    private readonly NumberBox speed = Ui.Number("OpenSpeed", 0, 60), laps = Ui.Number("OpenLaps", 1, 1500),
        opponents = Ui.Number("OpenOpponents", 0, 103);
    private readonly TextButton scan = Ui.Button("Read content", "OpenScan");
    private readonly TextBlock runtime = Ui.Hint("");
    private OpenDrive selection = new();
    private OpenRFactor Install => new(root.Text, exe.Text);
    private bool valid, integrated, loaded, supportsVr, supportsHud;
    internal bool Busy { get; private set; }
    internal bool Ready { get; private set; }
    internal bool VrReady => Ready && supportsVr;
    internal bool CanSave => valid && !Busy;
    internal string Message { get; private set; } = "";
    internal event Action? Changed;
    internal event Action? ReturnToOriginal;

    private void Report(string message)
    {
        Message = message;
        Changed?.Invoke();
    }

    private PageStack Page(string key, string title)
    {
        var stack = new PageStack { MaxWidth = 1080, HorizontalAlignment = HorizontalAlignment.Left };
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

    internal OpenRFactorPages(Forms.IWin32Window owner, string? game)
    {
        var drive = Page("Drive", "Quick drive");
        var video = Page("Video", "Video · Open-rFactor");
        var vr = Page("VR", "VR · Open-rFactor");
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
        var setup = new SectionHeading("Installation");
        drive.Add(setup);
        Add(drive, "rFactor data", root);
        Add(drive, "Open-rFactor engine", exe);
        drive.Add(Ui.Row(browseRoot, browseExe));
        drive.Add(Ui.Hint("Use your own rFactor 1.255 data. The first scan copies UserData into a separate folder. The engine reads ZIP, 7z and unpacked folders in Mods."));
        var link = Ui.Button("Open-rFactor by retromodding90 ↗", "OpenUpstream");
        link.Click += (_, _) => Try(() => Process.Start(new ProcessStartInfo("https://github.com/retromodding90/Open-rFactor") { UseShellExecute = true }));
        drive.Add(Ui.Row(link));
        drive.Add(Ui.Hint("rFactor1VR OpenXR integration 3 · GPL-3.0-or-later with the additional terms in NOTICE."));
        drive.Add(new SectionHeading("Session"));
        mode.ItemsSource = new[] { new Option("menu","Main menu"), new Option("practice","Practice · private test day"), new Option("race","Race") };
        weather.ItemsSource = new[] { "Sunny", "Overcast", "Rain", "Monsoon", "Variable" };
        samples.ItemsSource = new[] { "Off", "2× MSAA", "4× MSAA" };
        size.Items.Add("Desktop / default window");
        foreach (var resolution in new[] { "1280×720", "1600×900", "1920×1080", "1920×1200", "2560×1080", "2560×1440", "3440×1440", "3840×2160", "5120×1440" })
            size.Items.Add(resolution);
        filter.Items.Add("Engine settings");
        foreach (var preset in Filters.Library(out _)) filter.Items.Add(preset);
        drive.Add(Ui.Row(scan, loose));
        Add(drive, "Session", mode);
        Add(drive, "Profile", profile);
        Add(drive, "Series", series);
        Add(drive, "Car", car);
        Add(drive, "Layout", track);
        Add(drive, "Time of day", time);
        Add(drive, "Time multiplier", speed);
        Add(drive, "Weather", weather);
        Add(drive, "Opponents", opponents);
        Add(drive, "Laps", laps);
        drive.Add(Ui.Hint("Weather can affect grip. Read content again after adding or removing mods."));
        Add(video, "Resolution", size);
        Add(video, "Anti-aliasing", samples);
        string[] mirrorChoices = ["Use player profile", "Off", "Cockpit mirrors", "Cockpit + centre virtual mirror",
            "Cockpit + side virtual mirrors", "Cockpit + all virtual mirrors"];
        desktopMirrors.ItemsSource = vrMirrors.ItemsSource = mirrorChoices;
        Add(video, "Desktop mirrors", desktopMirrors);
        video.Add(Ui.Hint("The launcher can turn on rearview for this session even if the player profile has mirrors switched off."));
        video.Add(Ui.Row(fullscreen, vsync));
        video.Add(Ui.Row(shadows, ambient, wet));
        Add(video, "PP filter", filter);
        Add(video, "Exposure adjustment", exposure);
        video.Add(Ui.Hint("Filters adapt colour, tone mapping, exposure, bloom, glare, light shafts and sky options to Vulkan. The starting time picks the day or night look. Custom LUTs and Classic shaders are unavailable."));
        vr.Add(new SectionHeading("Native OpenXR · experimental"));
        vr.Add(runtime);
        Add(vr, "Resolution per eye", eyeScale);
        vr.Add(Ui.Hint("100% uses the headset’s recommended resolution, subject to the runtime’s image limits. Reduce it if the game misses frames."));
        vr.Add(Ui.Hint("Start your 64-bit OpenXR runtime and connect the headset before Launch VR. Press Ctrl+Delete to recenter your seated position and direction."));
        vr.Add(new SectionHeading("Driving HUD and mirrors"));
        Add(vr, "VR mirrors", vrMirrors);
        vr.Add(Ui.Row(vrHud));
        Add(vr, "Panel width", hudWidth);
        Add(vr, "Distance ahead", hudDistance);
        Add(vr, "Height above eye level", hudHeight);
        vr.Add(Ui.Hint("The HUD and virtual mirrors share a transparent panel in front of your seated position. Negative height lowers it. Ctrl+Delete recenters the panel with the cockpit. Virtual mirrors also work with the HUD hidden."));
        browseRoot.Click += (_, _) => {
            using var picker = new Forms.FolderBrowserDialog { InitialDirectory = root.Text, Description = "Choose the folder containing GameData and UIData" };
            if (picker.ShowDialog(owner) != Forms.DialogResult.OK) return;
            root.Text = picker.SelectedPath;
            exe.Text = OpenRFactor.Detect(root.Text) ?? exe.Text;
            Reload();
        };
        browseExe.Click += (_, _) => {
            using var picker = new Forms.OpenFileDialog { Filter = "Open-rFactor engine|rfpc.exe", Title = "Choose a trusted Open-rFactor engine" };
            if (picker.ShowDialog(owner) != Forms.DialogResult.OK) return;
            exe.Text = picker.FileName;
            InvalidateCatalog();
        };
        loose.CheckedChanged += (_, _) => InvalidateCatalog();
        mode.SelectionChanged += (_, _) => Sync();
        filter.SelectionChanged += (_, _) => Sync();
        series.SelectionChanged += (_, _) => SelectSeries();
        scan.Click += async (_, _) => await Run(true);
        foreach (var box in new[] { profile, car, track }) box.SelectionChanged += (_, _) => Sync();
        var last = OpenRFactor.Previous();
        root.Text = last?.Game ?? game ?? Installations.FindSteam() ?? "";
        exe.Text = last != null && File.Exists(last.Engine) ? last.Engine : OpenRFactor.Detect(root.Text) ?? last?.Engine ?? "";
        Reload();
        setup.Collapsed = valid;
    }

    internal void Save() => Try(() => {
        Install.CheckEngine();
        Install.Save(Values());
        Report("Open-rFactor settings saved.");
    });

    internal void OpenData() => Try(() => {
        Directory.CreateDirectory(Install.Run);
        Process.Start(new ProcessStartInfo(Install.Run) { UseShellExecute = true });
    });

    internal Task Launch(bool vr) => Run(false, vr);

    private static void Add(PageStack page, string caption, UIElement value) => page.Add(new FieldRow(caption, value));
    private void Try(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException)
        { Report(e.Message); }
    }

    private void Reload()
    {
        selection = root.Text.Length == 0 ? new() : Install.Load();
        loose.Checked = selection.Loose;
        mode.SelectedIndex = selection.Mode switch { "practice" => 1, "race" => 2, _ => 0 };
        time.Value = selection.Minutes;
        weather.SelectedIndex = Math.Clamp(selection.Weather, 0, 4);
        speed.Value = Math.Clamp(selection.Scale, 0, 60);
        laps.Value = Math.Clamp(selection.Laps, 1, 1500);
        opponents.Value = Math.Clamp(selection.Opponents, 0, 103);
        samples.SelectedIndex = selection.Samples switch { 2 => 1, 4 => 2, _ => 0 };
        size.SelectedIndex = Math.Max(0, size.Items.IndexOf($"{selection.Width}×{selection.Height}"));
        vsync.Checked = selection.VSync;
        fullscreen.Checked = selection.Fullscreen;
        shadows.Checked = selection.Shadows;
        ambient.Checked = selection.Ambient;
        wet.Checked = selection.Wet;
        filter.SelectedIndex = 0;
        foreach (var preset in filter.Items.OfType<FilterPreset>())
            if (preset.Id == selection.Filter) filter.SelectedItem = preset;
        exposure.Value = selection.Exposure;
        eyeScale.Value = Math.Clamp(selection.EyeScale, 50, 150);
        desktopMirrors.SelectedIndex = 1 + Math.Clamp(selection.DesktopMirrors, -1, 4);
        vrMirrors.SelectedIndex = 1 + Math.Clamp(selection.VrMirrors, -1, 4);
        vrHud.Checked = selection.VrHud;
        hudWidth.Value = selection.HudWidth;
        hudDistance.Value = selection.HudDistance;
        hudHeight.Value = selection.HudHeight;
        InvalidateCatalog();
    }

    private void InvalidateCatalog()
    {
        valid = loaded = integrated = supportsVr = supportsHud = false;
        profile.Items.Clear();
        series.Items.Clear();
        car.Items.Clear();
        track.Items.Clear();
        Try(() => {
            integrated = Install.CheckEngine(out supportsVr, out supportsHud);
            valid = true;
            if (!integrated) mode.SelectedIndex = 0;
            Report(integrated ? "Read content to choose a car and track. The first scan copies UserData." :
                "Standard engine · Desktop main menu only.");
        });
        runtime.Text = supportsVr && !supportsHud ? "Earlier stereo build detected. Choose the updated engine for the driving HUD and mirror controls." : supportsVr ? "OpenXR engine detected · Uses the active Windows runtime." :
            "Choose the rFactor1VR OpenXR build of rfpc.exe with its 64-bit openxr_loader.dll on Drive.";
        eyeScale.IsEnabled = supportsVr;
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
        laps.IsEnabled = opponents.IsEnabled = quick && mode.SelectedIndex == 2;
        exposure.IsEnabled = filter.SelectedItem is FilterPreset p && p.Id != Filters.Original;
        Ready = !Busy && valid &&
            (!quick || loaded && profile.SelectedItem != null && car.SelectedItem != null && track.SelectedItem != null);
        Changed?.Invoke();
    }

    private void SelectSeries()
    {
        car.Items.Clear();
        track.Items.Clear();
        if (series.SelectedItem is OpenSeries current)
        {
            foreach (var (box, items, id) in new[] { (car, current.Cars, selection.Car), (track, current.Tracks, selection.Track) })
            {
                foreach (var item in items.OrderBy(i => i.ToString(), StringComparer.CurrentCultureIgnoreCase)) box.Items.Add(item);
                box.SelectedItem = items.Find(i => i.Id == id) ?? box.Items.OfType<OpenItem>().FirstOrDefault();
            }
        }
        Sync();
    }

    private OpenDrive Values()
    {
        var resolution = size.SelectedIndex > 0 ? ((string)size.SelectedItem!).Split('×').Select(int.Parse).ToArray() : [0, 0];
        return new(((Option)mode.SelectedItem!).Value, profile.SelectedItem as string ?? selection.Profile,
            (series.SelectedItem as OpenSeries)?.Item.Id ?? selection.Series, (car.SelectedItem as OpenItem)?.Id ?? selection.Car,
            (track.SelectedItem as OpenItem)?.Id ?? selection.Track, loose.Checked, time.Value, weather.SelectedIndex,
            (int)speed.Value, (int)opponents.Value, (int)laps.Value, resolution[0], resolution[1], vsync.Checked,
            new[] { 0, 2, 4 }[samples.SelectedIndex], shadows.Checked, ambient.Checked, wet.Checked,
            (filter.SelectedItem as FilterPreset)?.Id ?? "", exposure.Value, fullscreen.Checked, eyeScale.Value,
            desktopMirrors.SelectedIndex - 1, vrMirrors.SelectedIndex - 1, vrHud.Checked, hudWidth.Value, hudDistance.Value, hudHeight.Value);
    }

    private async Task Run(bool catalog, bool vr = false)
    {
        if (Busy || !catalog && !(vr ? VrReady : Ready)) return;
        Busy = true;
        foreach (var page in Pages.Values) page.IsEnabled = false;
        Sync();
        try
        {
            selection = Values();
            var install = Install;
            if (catalog) loaded = false;
            else install.Save(selection);
            if (await install.Start(selection, catalog, Report, vr) is { } result)
            {
                profile.Items.Clear();
                series.Items.Clear();
                car.Items.Clear();
                track.Items.Clear();
                foreach (var player in result.Profiles) profile.Items.Add(player);
                profile.SelectedItem = result.Profiles.FirstOrDefault(p => p == selection.Profile) ?? result.Profiles.FirstOrDefault();
                foreach (var s in result.Series) series.Items.Add(s);
                series.SelectedItem = result.Series.Find(s => s.Item.Id == selection.Series) ?? result.Series.FirstOrDefault();
                loaded = true;
                Report(result.Profiles.Count == 0 ? "Launch Main menu to create a profile, then read content again." :
                    $"{result.Series.Count} series · {result.Series.SelectMany(s => s.Cars).Select(i => i.Id).Distinct().Count()} cars · " +
                    $"{result.Series.SelectMany(s => s.Tracks).Select(i => i.Id).Distinct().Count()} layouts");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException)
        { Report(e.Message); }
        finally
        {
            Busy = false;
            foreach (var page in Pages.Values) page.IsEnabled = true;
            Sync();
        }
    }
}
