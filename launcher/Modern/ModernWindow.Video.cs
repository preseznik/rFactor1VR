namespace RFactor1VR.Modern;

using System.Windows.Controls;

// Settings -> Video (as the Classic Video tab, MainForm.Video.cs): rFactor's display settings, saved
// per game folder with the selection and written into its Config.ini on launch.
internal sealed partial class ModernWindow
{
    private readonly ComboBox videoAdapter = Ui.Combo("VideoAdapter");
    private readonly ComboBox videoMode = Ui.Combo("VideoResolution");
    private readonly ComboBox videoShader = Ui.Combo("VideoShader");
    private readonly ComboBox videoAa = Ui.Combo("VideoAntialiasing");
    private readonly ComboBox videoLanguage = Ui.Combo("VideoLanguage");
    private readonly ComboBox desktopFilter = Ui.Combo("DesktopFilter");
    private readonly ComboBox vrFilter = Ui.Combo("VrFilter");
    private readonly Tick videoWindowed = Ui.Check("VideoWindowed", "Windowed");
    private readonly Tick videoSync = Ui.Check("VideoVSync", "Vertical sync");
    private readonly Tick videoWidescreen = Ui.Check("VideoWidescreen", "Widescreen UI");
    private readonly Tick videoMultiView = Ui.Check("VideoMultiView", "Multiview");
    private readonly TextBlock videoHint = Ui.Hint("");
    private readonly TextBlock neuralHint = Ui.Hint("");
    private NeuralSettings? neural;
    private readonly Tick liveFilters = Ui.Check("LiveFilters", "Switch filters while driving");
    private readonly TextBlock depthHint = Ui.Hint("");
    private DepthSettings? desktopDepth, vrDepth;
    private VideoAdapter[]? videoDisplays;
    private bool fillingVideo;
    private DisplayMode? lastWindowMode, lastFullscreenMode;

    internal static void FillLanguages(ComboBox box, string? game, string? language, bool allowConfig = false)
    {
        box.Items.Clear();
        if (allowConfig) box.Items.Add(new Option("", "Use game configuration"));
        box.Items.Add(new Option("GAME.DIC", "Game default"));
        if (game != null && Directory.Exists(Path.Combine(game, "Support", "Languages")))
            foreach (var file in Directory.EnumerateFiles(Path.Combine(game, "Support", "Languages"), "*.dic").Order(StringComparer.OrdinalIgnoreCase))
                if (!Path.GetFileName(file).Equals("GAME.DIC", StringComparison.OrdinalIgnoreCase))
                    box.Items.Add(new Option(Path.GetFileName(file), Path.GetFileNameWithoutExtension(file)));
        if (!Ui.SelectValue(box, language ?? "") && language != null)
        {
            box.Items.Add(new Option(language, Path.GetFileNameWithoutExtension(language)));
            Ui.SelectValue(box, language);
        }
    }

    private void BuildVideoPage()
    {
        var page = Page("Video", "Settings", "Video", 980);
        var profiles = Ui.Button("Graphics profiles…", "GraphicsProfiles");
        profiles.Click += (_, _) =>
        {
            using var dialog = new MainForm.GraphicsProfiles(CurrentVideo(), CurrentChoices());
            if (dialog.ShowDialog(Owner32) == System.Windows.Forms.DialogResult.OK)
                ApplyGraphicsProfile(dialog.Selected, dialog.Restored);
        };
        page.Add(Ui.Row(profiles));
        page.Add(Ui.Hint("Save and load display settings, filters, weather, materials, DLSS 5 and VR graphics together."));
        Section(page, "Display");
        Field(page, "Graphics adapter", videoAdapter);
        Field(page, "Resolution", videoMode);
        page.Add(Ui.Row(videoWindowed, videoSync));
        page.Add(videoHint);

        Section(page, "Rendering");
        Field(page, "Shader level", videoShader);
        foreach (var option in new[] { new Option("3", "Quality (DX9)"), new Option("2", "Balanced (DX8)"), new Option("1", "Performance (DX7)") }) videoShader.Items.Add(option);
        Field(page, "Desktop anti-aliasing", videoAa);
        foreach (var option in new[] { new Option("0", "None"), new Option("2", "2× MSAA"), new Option("4", "4× MSAA"), new Option("8", "8× MSAA") }) videoAa.Items.Add(option);
        page.Add(Ui.Row(videoWidescreen, videoMultiView));
        Field(page, "Game language", videoLanguage);
        page.Add(Ui.Hint("Video settings are saved per game folder. VR and showroom capture open in a window."));

        Section(page, "Filters");
        Field(page, "Desktop filter", desktopFilter);
        Field(page, "VR filter", vrFilter);
        var manage = Ui.Button("Manage filters…", "ManageFilters");
        manage.Click += (_, _) =>
        {
            var video = CurrentVideo();
            using var editor = new MainForm.FilterEditor(SelectedInstall(), video, choices);
            editor.ShowDialog(Owner32);
            LoadFilters(editor.Desktop, editor.Vr);
        };
        page.Add(Ui.Row(manage));
        page.Add(Ui.Hint("Applies to the 3D scene on the next launch. Original turns off this filter."));
        page.Add(liveFilters);
        page.Add(Ui.Hint("Ctrl+Shift+F cycles looks. Ctrl+Shift+C compares with Original. Changes last for this drive."));

        Section(page, "Materials, lighting and shadows");
        var desktopEffects = Ui.Button("Desktop effects…", "DesktopDepth");
        var vrEffects = Ui.Button("VR effects…", "VrDepth");
        desktopEffects.Click += (_, _) => EditDepth(false);
        vrEffects.Click += (_, _) => EditDepth(true);
        page.Add(Ui.Row(desktopEffects, vrEffects));
        page.Add(depthHint);

        Section(page, "DLSS 5 Neural Rendering · Desktop");
        var configure = Ui.Button("Configure DLSS 5…", "ConfigureNeural");
        configure.Click += (_, _) => EditNeural();
        page.Add(Ui.Row(configure));
        page.Add(neuralHint);

        videoWindowed.CheckedChanged += (_, _) => { if (!fillingVideo) FillVideoModes(videoWindowed.Checked ? lastWindowMode : lastFullscreenMode); };
        videoAdapter.SelectionChanged += (_, _) => { if (!fillingVideo) FillVideoModes(videoMode.SelectedItem as DisplayMode); };
        videoMode.SelectionChanged += (_, _) =>
        {
            if (fillingVideo || videoMode.SelectedItem is not DisplayMode current) return;
            if (videoWindowed.Checked) lastWindowMode = current;
            else lastFullscreenMode = current;
        };
        // The displays' modes are read once, when the page is first opened.
        PageShown += key =>
        {
            if (key != "Video" || videoDisplays is not null) return;
            var pending = CurrentVideo();
            videoDisplays = VideoDisplays.Read();
            if (SelectedInstall() is { } game) LoadVideo(game, pending);
        };
    }

    internal void ApplyGraphicsProfile(GraphicsProfile profile, VideoSettings video)
    {
        LoadVideo(SelectedInstall(), video);
        vrResolution.Value = profile.EyeScale;
        cockpitNear.Value = profile.NearCm;
        Ui.SelectValue(mirrors, profile.Mirrors.ToString());
        mirrorsOnce.Checked = profile.MirrorsOnce;
        shadowsOnce.Checked = profile.ShadowsOnce;
        desktopMirror.Checked = profile.DesktopMirror;
        comfort.Checked = profile.Comfort;
        appsEnabled.Checked = profile.Apps;
        floatingApps.Checked = profile.FloatingApps;
        Ui.SelectValue(appsEdge, profile.AppsEdge.ToString());
        videoHint.Text = $"Loaded {profile.Name}. " + videoHint.Text;
    }

    private void UpdateDepthHint() =>
        depthHint.Text = DepthSettings.Summary(desktopDepth, vrDepth);

    private void EditDepth(bool vr)
    {
        using var editor = new MainForm.DepthEditor(vr, vr ? vrDepth : desktopDepth);
        if (editor.ShowDialog(Owner32) != System.Windows.Forms.DialogResult.OK) return;
        if (vr) vrDepth = editor.Settings;
        else desktopDepth = editor.Settings;
        UpdateDepthHint();
    }

    private string? EditNeural(string? input = null)
    {
        if (OpenSelected) return openPages!.EditNeural(input);
        using var editor = new MainForm.NeuralEditor(neural, input);
        if (editor.ShowDialog(Owner32) != System.Windows.Forms.DialogResult.OK) return null;
        neural = editor.Settings;
        neuralHint.Text = NeuralSettings.Summary(neural);
        return editor.Output;
    }

    private void LoadFilters(string desktop, string vr)
    {
        var library = Filters.Library(out _);
        foreach (var (box, id) in new[] { (desktopFilter, desktop), (vrFilter, vr) })
        {
            box.Items.Clear();
            foreach (var preset in library) box.Items.Add(new Option(preset.Id, preset.Name));
            if (!Ui.SelectValue(box, id ?? Filters.Original))
            {
                box.Items.Add(new Option(id ?? Filters.Original, "Unavailable — choose another filter"));
                box.SelectedIndex = box.Items.Count - 1;
            }
        }
    }

    private void LoadVideo(string? game, VideoSettings? pending = null)
    {
        var settings = pending ?? (game is null ? new() : choices.For(game).Video ?? VideoSettings.Read(game));
        lastWindowMode = new(settings.Width, settings.Height, 0, 32);
        lastFullscreenMode = new(settings.Width, settings.Height, settings.Refresh, settings.Bits);
        fillingVideo = true;
        try
        {
            videoAdapter.Items.Clear();
            var displays = videoDisplays ?? [];
            foreach (var adapter in displays) videoAdapter.Items.Add(new Option(adapter.Index.ToString(), adapter.Name));
            if (displays.Length == 0) videoAdapter.Items.Add(new Option(settings.Adapter.ToString(), "Default display adapter"));
            if (!Ui.SelectValue(videoAdapter, settings.Adapter.ToString())) videoAdapter.SelectedIndex = 0;
            videoWindowed.Checked = settings.Windowed;
            videoSync.Checked = settings.VSync;
            videoWidescreen.Checked = settings.Widescreen;
            videoMultiView.Checked = settings.MultiView;
            LoadFilters(settings.DesktopFilter, settings.VrFilter);
            liveFilters.Checked = settings.LiveFilters;
            desktopDepth = settings.DesktopDepth;
            vrDepth = settings.VrDepth;
            UpdateDepthHint();
            neural = settings.Neural;
            neuralHint.Text = NeuralSettings.Summary(neural);
            Ui.SelectValue(videoShader, settings.Shader.ToString());
            Ui.SelectValue(videoAa, settings.Samples.ToString());
            FillLanguages(videoLanguage, game, settings.Language);
        }
        finally { fillingVideo = false; }
        FillVideoModes(videoWindowed.Checked ? lastWindowMode : lastFullscreenMode);
    }

    private void FillVideoModes(DisplayMode? preferred)
    {
        var adapter = VideoAdapterIndex();
        var fullscreen = videoDisplays?.FirstOrDefault(x => x.Index == adapter)?.FullscreenModes ?? [];
        if (!videoWindowed.Checked && videoDisplays is not null && fullscreen.Length == 0)
        {
            videoWindowed.Checked = true;
            videoHint.Text = "This display exposes no usable fullscreen modes. rFactor will open in a window.";
            return;
        }
        DisplayMode[] modes = videoWindowed.Checked
            ? [new(640, 480, 0, 32), new(960, 540, 0, 32), new(1280, 720, 0, 32), new(1600, 900, 0, 32),
               new(1920, 1080, 0, 32), new(2560, 1440, 0, 32), new(3840, 2160, 0, 32)]
            : fullscreen;
        if (preferred is not null && (videoWindowed.Checked || videoDisplays is null) && !modes.Contains(preferred))
            modes = [.. modes, preferred];
        var wasFilling = fillingVideo;
        fillingVideo = true;
        try
        {
            videoMode.Items.Clear();
            foreach (var mode in modes) videoMode.Items.Add(mode);
        }
        finally { fillingVideo = wasFilling; }
        if (preferred is not null) videoMode.SelectedItem = modes.FirstOrDefault(m => m == preferred);
        if (videoMode.SelectedIndex < 0 && modes.Length > 0) videoMode.SelectedIndex = 0;
        videoHint.Text = videoWindowed.Checked
            ? "Sets the size of the game window and VR desktop mirror." : "Fullscreen modes come from the selected display adapter.";
    }

    private int VideoAdapterIndex() => int.TryParse(Ui.Selected(videoAdapter), out var adapter) ? adapter : 0;

    private VideoSettings CurrentVideo()
    {
        var mode = videoMode.SelectedItem as DisplayMode ?? new DisplayMode(640, 480, 0, 32);
        return new(VideoAdapterIndex(), mode.Width, mode.Height, mode.Refresh, mode.Bits, videoWindowed.Checked,
            int.TryParse(Ui.Selected(videoShader), out var shader) ? shader : 3,
            int.TryParse(Ui.Selected(videoAa), out var samples) ? samples : 0, videoSync.Checked,
            videoWidescreen.Checked, videoMultiView.Checked, Ui.Selected(videoLanguage) ?? "GAME.DIC",
            Ui.Selected(desktopFilter) ?? Filters.Original, Ui.Selected(vrFilter) ?? Filters.Original, neural,
            liveFilters.Checked, desktopDepth, vrDepth);
    }
}
