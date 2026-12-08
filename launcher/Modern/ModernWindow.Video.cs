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
    private readonly Tick videoWindowed = Ui.Check("VideoWindowed", "Windowed");
    private readonly Tick videoSync = Ui.Check("VideoVSync", "Vertical sync");
    private readonly Tick videoWidescreen = Ui.Check("VideoWidescreen", "Widescreen UI");
    private readonly Tick videoMultiView = Ui.Check("VideoMultiView", "Multiview");
    private readonly TextBlock videoHint = Ui.Hint("");
    private VideoAdapter[]? videoDisplays;
    private bool fillingVideo;
    private DisplayMode? lastWindowMode, lastFullscreenMode;

    private void BuildVideoPage()
    {
        var page = Page("Video", "Settings", "Video", 980);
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
            Ui.SelectValue(videoShader, settings.Shader.ToString());
            Ui.SelectValue(videoAa, settings.Samples.ToString());
            videoLanguage.Items.Clear();
            videoLanguage.Items.Add(new Option("GAME.DIC", "Game default"));
            if (game is not null && Directory.Exists(Path.Combine(game, "Support", "Languages")))
                foreach (var file in Directory.EnumerateFiles(Path.Combine(game, "Support", "Languages"), "*.dic").Order(StringComparer.OrdinalIgnoreCase))
                    videoLanguage.Items.Add(new Option(Path.GetFileName(file), Path.GetFileNameWithoutExtension(file)));
            if (!Ui.SelectValue(videoLanguage, settings.Language))
            {
                videoLanguage.Items.Add(new Option(settings.Language, Path.GetFileNameWithoutExtension(settings.Language)));
                Ui.SelectValue(videoLanguage, settings.Language);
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
            videoWidescreen.Checked, videoMultiView.Checked, Ui.Selected(videoLanguage) ?? "GAME.DIC");
    }
}
