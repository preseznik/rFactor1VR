namespace RFactor1VR;

internal sealed partial class MainForm
{
    private readonly ComboBox videoAdapter = Combo("VideoAdapter");
    private readonly ComboBox videoMode = Combo("VideoResolution");
    private readonly ComboBox videoShader = Combo("VideoShader");
    private readonly ComboBox videoAa = Combo("VideoAntialiasing");
    private readonly ComboBox videoLanguage = Combo("VideoLanguage");
    private readonly ComboBox desktopFilter = Combo("DesktopFilter");
    private readonly ComboBox vrFilter = Combo("VrFilter");
    private readonly CheckBox videoWindowed = Check("VideoWindowed", "Windowed");
    private readonly CheckBox videoSync = Check("VideoVSync", "Vertical sync");
    private readonly CheckBox videoWidescreen = Check("VideoWidescreen", "Widescreen UI");
    private readonly CheckBox videoMultiView = Check("VideoMultiView", "Multiview");
    private readonly Label videoHint = Hint("");
    private readonly Label neuralHint = Hint("");
    private NeuralSettings? neural;
    private readonly CheckBox liveFilters = Check("LiveFilters", "Switch filters while driving");
    private readonly Label depthHint = Hint("");
    private DepthSettings? desktopDepth, vrDepth;
    private VideoAdapter[]? videoDisplays;
    private bool fillingVideo;
    private DisplayMode? lastWindowMode, lastFullscreenMode;

    private void BuildVideoPage()
    {
        var page = Page(Tabs, "Video");
        var profiles = Button("Graphics profiles…", "GraphicsProfiles");
        profiles.Click += (_, _) =>
        {
            using var dialog = new MainForm.GraphicsProfiles(CurrentVideo(), CurrentChoices());
            if (dialog.ShowDialog(this) == System.Windows.Forms.DialogResult.OK)
                ApplyGraphicsProfile(dialog.Selected, dialog.Restored);
        };
        page.Controls.Add(Row(profiles));
        page.Controls.Add(Hint("Save and load display settings, filters, weather, materials, DLSS 5 and VR graphics together."));
        Section(page, "Display");
        Field(page, "Graphics adapter", videoAdapter);
        Field(page, "Resolution", videoMode);
        page.Controls.Add(Row(videoWindowed, videoSync));
        page.Controls.Add(videoHint);

        Section(page, "Rendering");
        Field(page, "Shader level", videoShader);
        videoShader.Items.AddRange([new Option("3", "Quality (DX9)"), new Option("2", "Balanced (DX8)"), new Option("1", "Performance (DX7)")]);
        Field(page, "Desktop anti-aliasing", videoAa);
        videoAa.Items.AddRange([new Option("0", "None"), new Option("2", "2× MSAA"), new Option("4", "4× MSAA"), new Option("8", "8× MSAA")]);
        page.Controls.Add(Row(videoWidescreen, videoMultiView));
        Field(page, "Game language", videoLanguage);
        page.Controls.Add(Hint("Video settings are saved per game folder. VR and showroom capture open in a window."));

        Section(page, "Filters");
        Field(page, "Desktop filter", desktopFilter);
        Field(page, "VR filter", vrFilter);
        var manage = Button("Manage filters…", "ManageFilters");
        manage.Click += (_, _) =>
        {
            var video = CurrentVideo();
            using var editor = new MainForm.FilterEditor(SelectedInstall(), video, choices);
            editor.ShowDialog(this);
            LoadFilters(editor.Desktop, editor.Vr);
        };
        page.Controls.Add(Row(manage));
        page.Controls.Add(Hint("Applies to the 3D scene on the next launch. Original turns off this filter."));
        page.Controls.Add(liveFilters);
        page.Controls.Add(Hint("Ctrl+Shift+F cycles looks. Ctrl+Shift+C compares with Original. Changes last for this drive."));

        Section(page, "Materials, lighting and shadows");
        var desktopEffects = Button("Desktop effects…", "DesktopDepth");
        var vrEffects = Button("VR effects…", "VrDepth");
        desktopEffects.Click += (_, _) => EditDepth(false);
        vrEffects.Click += (_, _) => EditDepth(true);
        page.Controls.Add(Row(desktopEffects, vrEffects));
        page.Controls.Add(depthHint);

        Section(page, "DLSS 5 Neural Rendering · Desktop");
        var configure = Button("Configure DLSS 5…", "ConfigureNeural");
        configure.Click += (_, _) => EditNeural();
        page.Controls.Add(Row(configure));
        page.Controls.Add(neuralHint);

        videoWindowed.CheckedChanged += (_, _) => { if (!fillingVideo) FillVideoModes(videoWindowed.Checked ? lastWindowMode : lastFullscreenMode); };
        videoAdapter.SelectedIndexChanged += (_, _) => { if (!fillingVideo) FillVideoModes(videoMode.SelectedItem as DisplayMode); };
        videoMode.SelectedIndexChanged += (_, _) =>
        {
            if (fillingVideo || videoMode.SelectedItem is not DisplayMode current) return;
            if (videoWindowed.Checked) lastWindowMode = current;
            else lastFullscreenMode = current;
        };
        Tabs.SelectedIndexChanged += (_, _) =>
        {
            if (OpenSelected || Tabs.SelectedTab?.Text != "Video" || videoDisplays is not null) return;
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
        SelectValue(mirrors, profile.Mirrors.ToString());
        mirrorsOnce.Checked = profile.MirrorsOnce;
        shadowsOnce.Checked = profile.ShadowsOnce;
        desktopMirror.Checked = profile.DesktopMirror;
        comfort.Checked = profile.Comfort;
        appsEnabled.Checked = profile.Apps;
        floatingApps.Checked = profile.FloatingApps;
        SelectValue(appsEdge, profile.AppsEdge.ToString());
        videoHint.Text = $"Loaded {profile.Name}. " + videoHint.Text;
    }

    private void UpdateDepthHint() =>
        depthHint.Text = DepthSettings.Summary(desktopDepth, vrDepth);

    private void EditDepth(bool vr)
    {
        using var editor = new MainForm.DepthEditor(vr, vr ? vrDepth : desktopDepth);
        if (editor.ShowDialog(this) != System.Windows.Forms.DialogResult.OK) return;
        if (vr) vrDepth = editor.Settings;
        else desktopDepth = editor.Settings;
        UpdateDepthHint();
    }

    private string? EditNeural(string? input = null)
    {
        using var editor = new MainForm.NeuralEditor(neural, input);
        if (editor.ShowDialog(this) != System.Windows.Forms.DialogResult.OK) return null;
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
            if (!SelectValue(box, id ?? Filters.Original))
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
            if (!SelectValue(videoAdapter, settings.Adapter.ToString())) videoAdapter.SelectedIndex = 0;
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
            SelectValue(videoShader, settings.Shader.ToString());
            SelectValue(videoAa, settings.Samples.ToString());
            videoLanguage.Items.Clear();
            videoLanguage.Items.Add(new Option("GAME.DIC", "Game default"));
            if (game is not null && Directory.Exists(Path.Combine(game, "Support", "Languages")))
                foreach (var file in Directory.EnumerateFiles(Path.Combine(game, "Support", "Languages"), "*.dic").Order(StringComparer.OrdinalIgnoreCase))
                    videoLanguage.Items.Add(new Option(Path.GetFileName(file), Path.GetFileNameWithoutExtension(file)));
            if (!SelectValue(videoLanguage, settings.Language))
            {
                videoLanguage.Items.Add(new Option(settings.Language, Path.GetFileNameWithoutExtension(settings.Language)));
                SelectValue(videoLanguage, settings.Language);
            }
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
        videoMode.Items.Clear();
        videoMode.Items.AddRange(modes);
        if (preferred is not null) videoMode.SelectedItem = preferred;
        if (videoMode.SelectedIndex < 0 && modes.Length > 0) videoMode.SelectedIndex = 0;
        videoHint.Text = videoWindowed.Checked
            ? "Sets the size of the game window and VR desktop mirror." : "Fullscreen modes come from the selected display adapter.";
    }

    private int VideoAdapterIndex() => int.TryParse(Selected(videoAdapter), out var adapter) ? adapter : 0;

    private VideoSettings CurrentVideo()
    {
        var mode = videoMode.SelectedItem as DisplayMode ?? new DisplayMode(640, 480, 0, 32);
        return new(VideoAdapterIndex(), mode.Width, mode.Height, mode.Refresh, mode.Bits, videoWindowed.Checked,
            int.TryParse(Selected(videoShader), out var shader) ? shader : 3,
            int.TryParse(Selected(videoAa), out var samples) ? samples : 0, videoSync.Checked,
            videoWidescreen.Checked, videoMultiView.Checked, Selected(videoLanguage) ?? "GAME.DIC",
            Selected(desktopFilter) ?? Filters.Original, Selected(vrFilter) ?? Filters.Original, neural,
            liveFilters.Checked, desktopDepth, vrDepth);
    }
}
