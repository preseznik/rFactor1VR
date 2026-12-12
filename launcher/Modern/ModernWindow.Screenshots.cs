namespace RFactor1VR.Modern;

using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Media -> Screenshots (ProJict ccf5b048): the pictures rFactor's Screenshot control saved
// (Screenshots.cs), newest first as tiles, the selected one large beside them with the car and track it
// was taken with (from the session's results, Screenshots.Session), which it can become the picture of;
// and the profile's screenshot format, which goes into the profile only when changed here and on launch
// (as the replay options do).
internal sealed partial class ModernWindow
{
    private const int ShotThumbnailPixels = 400, ShotDetailPixels = 1280;
    private readonly ListBox shotTiles = new ListBox { SelectionMode = SelectionMode.Single }.Named("ScreenshotTiles");
    private readonly TextBlock shotsSummary = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock shotsHowTo = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock shotsEmpty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(30, 40, 30, 0),
        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460, FontSize = 13 };
    private readonly ComboBox shotFormat = Ui.Combo("ScreenshotFormat");
    private readonly Image shotPicture = new Image { Stretch = Stretch.Uniform, MaxHeight = 300 }.Named("ScreenshotPicture");
    private readonly TextBlock shotPictureEmpty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
    private readonly TextBlock shotOverline = new();
    private readonly TextBlock shotTitle = new TextBlock { TextWrapping = TextWrapping.Wrap }.Named("ScreenshotTitle");
    private readonly Grid shotFacts = new Grid { Margin = new Thickness(0, 10, 0, 4) }.Named("ScreenshotFacts");
    private readonly TextButton openShot = Ui.Button("Open", "OpenScreenshot");
    private readonly TextButton showShot = Ui.Button("Show in folder", "ShowScreenshot");
    private readonly TextButton copyShot = Ui.Button("Copy", "CopyScreenshot");
    private readonly TextButton neuralShot = Ui.Button("DLSS 5 copy…", "NeuralScreenshot");
    private readonly TextButton deleteShot = Ui.Button("Delete", "DeleteScreenshot");
    private readonly TextButton openShotsFolder = Ui.Button("Open folder", "OpenScreenshotFolder");
    private readonly TextButton shotAsCar = Ui.Button("Use as car preview", "ScreenshotAsCarPreview");
    private readonly TextButton shotAsTrack = Ui.Button("Use as track preview", "ScreenshotAsTrackPreview");
    private FrameworkElement? shotDetails, shotNone, shotPreviews;
    private Dictionary<string, ScreenshotSession> shotSessions = new(StringComparer.OrdinalIgnoreCase);
    private List<ScreenshotFile> screenshots = [];
    private string? screenshotsFolder;
    private (int Width, int Height)? shotSize;
    private int screenshotsVersion, shotDetailVersion;
    private int? shotFormatProfile; // as the profile has it
    private CancellationTokenSource? shotLoads;
    private readonly Dictionary<string, BitmapSource?> shotThumbnails = new(StringComparer.OrdinalIgnoreCase);

    private void BuildScreenshotsPage()
    {
        // Left: the title, what takes them, the format, and the tiles.
        var top = new StackPanel { Margin = new Thickness(30, 18, 18, 8) };
        top.Children.Add(Shapes.Title(new TextBlock { Text = "Screenshots" }));
        shotsSummary.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var bar = Ui.Row(shotsSummary.Named("ScreenshotsSummary"), openShotsFolder);
        bar.Margin = new Thickness(0, 6, 0, 0);
        top.Children.Add(bar);
        shotsHowTo.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        top.Children.Add(shotsHowTo.Named("ScreenshotsHowTo"));
        foreach (var (value, label) in Screenshots.Formats) shotFormat.Items.Add(new Option(value.ToString(CultureInfo.InvariantCulture), label));
        shotFormat.Width = 220;
        var formatLabel = new TextBlock { Text = "Save them as", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        formatLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        System.Windows.Automation.AutomationProperties.SetName(shotFormat, "Save screenshots as");
        Ui.Tip(shotFormat, "The profile's screenshot format (rFactor's \"Screenshot File Type\"). It is written into the profile when you launch, only if you changed it here.");
        var formatRow = Ui.Row(formatLabel, shotFormat);
        formatRow.Margin = new Thickness(0, 8, 0, 0);
        top.Children.Add(formatRow);

        shotTiles.SetResourceReference(FrameworkElement.StyleProperty, "Tiles");
        shotTiles.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "Tile");
        shotTiles.SetResourceReference(Control.ForegroundProperty, "Ink");
        shotTiles.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        System.Windows.Automation.AutomationProperties.SetName(shotTiles, "Screenshots");
        shotsEmpty.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
        var tilesHost = new Grid { Margin = new Thickness(30, 0, 8, 12) };
        tilesHost.Children.Add(shotTiles);
        tilesHost.Children.Add(shotsEmpty.Named("ScreenshotsEmpty"));
        var left = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        left.Children.Add(top);
        left.Children.Add(tilesHost);

        // Right: the selected one.
        var detailStack = new StackPanel();
        var pictureFrame = new Grid { MinHeight = 150, Margin = new Thickness(0, 0, 0, 12) };
        pictureFrame.SetResourceReference(Panel.BackgroundProperty, "Field");
        shotPictureEmpty.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
        pictureFrame.Children.Add(shotPictureEmpty);
        pictureFrame.Children.Add(shotPicture);
        detailStack.Children.Add(pictureFrame);
        shotOverline.SetResourceReference(FrameworkElement.StyleProperty, "Overline");
        detailStack.Children.Add(shotOverline);
        shotTitle.SetResourceReference(FrameworkElement.StyleProperty, "CardTitle");
        detailStack.Children.Add(shotTitle);
        shotFacts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        shotFacts.ColumnDefinitions.Add(new ColumnDefinition());
        detailStack.Children.Add(shotFacts);
        openShot.SetResourceReference(FrameworkElement.StyleProperty, "Primary");
        var actions = Ui.Row(openShot, showShot);
        actions.Margin = new Thickness(0, 10, 0, 2);
        detailStack.Children.Add(actions);
        detailStack.Children.Add(Ui.Row(copyShot, deleteShot));
        detailStack.Children.Add(Ui.Row(neuralShot));
        Ui.Tip(neuralShot, "Process this screenshot with your DLSS 5 runtime and save a separate PNG.");
        shotPreviews = Ui.Row(shotAsCar, shotAsTrack);
        shotPreviews.Margin = new Thickness(0, 8, 0, 0);
        foreach (var button in new[] { shotAsCar, shotAsTrack }) ToolTipService.SetShowOnDisabled(button, true);
        detailStack.Children.Add(shotPreviews);
        Ui.Tip(openShot, "Opens it in Windows' picture viewer.");
        Ui.Tip(copyShot, "Copies the picture, to paste into a message or an image editor.");
        Ui.Tip(deleteShot, "Moves it to the Recycle Bin.");
        shotDetails = detailStack;
        shotNone = Ui.Hint("Select a screenshot to see it here. Double-click one to open it.");
        var detailHost = new Grid();
        detailHost.Children.Add(shotNone);
        detailHost.Children.Add(shotDetails);
        var scroll = new ScrollViewer { Content = detailHost, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(18, 18, 22, 18), Focusable = false };
        var side = new Border { Child = scroll, BorderThickness = new Thickness(1, 0, 0, 0), Width = 400 }.Named("ScreenshotDetails");
        side.SetResourceReference(Border.BackgroundProperty, "Panel");
        side.SetResourceReference(Border.BorderBrushProperty, "LineSoft");

        var root = new DockPanel().Named("ScreenshotsPage");
        DockPanel.SetDock(side, Dock.Right);
        root.Children.Add(side);
        root.Children.Add(left);
        AddPage("Screenshots", "Media", "Screenshots", root);

        shotTiles.SelectionChanged += (_, _) => { if (!WindowClosing) ShowScreenshot(); };
        shotTiles.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(shotTiles, source) is ListBoxItem) OpenScreenshot();
        };
        shotTiles.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { OpenScreenshot(); e.Handled = true; }
            else if (e.Key == Key.Delete) { _ = DeleteScreenshot(); e.Handled = true; }
        };
        openShot.Click += (_, _) => OpenScreenshot();
        showShot.Click += (_, _) => { if (SelectedScreenshot() is { } shot) ShowInExplorer("/select," + shot.Path); };
        openShotsFolder.Click += (_, _) =>
        {
            if (screenshotsFolder is not { } folder) return;
            try { Directory.CreateDirectory(folder); } // rFactor makes it with the first screenshot
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { notice.Text = error.Message; return; }
            ShowInExplorer(folder);
        };
        copyShot.Click += (_, _) => CopyScreenshot();
        neuralShot.Click += async (_, _) =>
        {
            if (SelectedScreenshot() is not { CanShow: true } shot || EditNeural(shot.Path) is not { } copy) return;
            notice.Text = "Saved " + copy;
            await LoadScreenshotsAsync(copy);
        };
        shotAsCar.Click += (_, _) => UseScreenshotAsPreview(isTrack: false);
        shotAsTrack.Click += (_, _) => UseScreenshotAsPreview(isTrack: true);
        deleteShot.Click += (_, _) => _ = DeleteScreenshot();
        // rFactor saves them while it runs: read them again whenever the page is opened.
        PageShown += key => { if (!WindowClosing && key == "Screenshots") LoadScreenshots(); };
        ShowScreenshot();
    }

    private void ShowInExplorer(string argument)
    {
        try
        {
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            // A folder without its closing "\": Explorer opens Documents for a quoted one that ends in it.
            start.ArgumentList.Add(argument.StartsWith("/select,", StringComparison.Ordinal) ? argument : Path.TrimEndingDirectorySeparator(argument));
            Process.Start(start)?.Dispose();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { notice.Text = error.Message; }
    }

    private ScreenshotFile? SelectedScreenshot() => (shotTiles.SelectedItem as ScreenshotTile)?.Shot;

    private void LoadScreenshots() => _ = LoadScreenshotsAsync();

    // Lists the install's screenshots off the window's thread; their pictures load when the page shows.
    private async Task LoadScreenshotsAsync(string? select = null)
    {
        var version = ++screenshotsVersion;
        var open = OpenSelected ? openPages : null;
        var game = open == null ? SelectedInstall() : open.MediaRoot;
        var folder = game == null ? null : open != null ? open.PictureDirectory :
            Installations.Problem(game) is not null ? null : Screenshots.Folder(game);
        if (folder != screenshotsFolder) shotTiles.Items.Clear();
        var found = new List<ScreenshotFile>();
        var sessions = new Dictionary<string, ScreenshotSession>(StringComparer.OrdinalIgnoreCase);
        if (folder is not null)
        {
            var known = timesGame == game ? times : null;
            try
            {
                found = await Task.Run(() => Screenshots.Load(folder));
                if (open != null)
                {
                    var captures = Path.Combine(game!, "captures");
                    if (!folder.Equals(captures, StringComparison.OrdinalIgnoreCase))
                        found = found.Concat(await Task.Run(() => Screenshots.Load(captures))).OrderByDescending(f => f.Taken).ToList();
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            try
            {
                if (open == null) sessions = await Task.Run(() => ShotSessions(game!, found, known));
                else
                {
                    var written = Screenshots.Written(open.Results);
                    foreach (var shot in found)
                        if (Screenshots.Session(shot.Taken, written) is { } session) sessions[shot.Path] = session;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        if (WindowClosing || version != screenshotsVersion) return;
        var keep = select ?? SelectedScreenshot()?.Path;
        screenshots = found;
        shotSessions = sessions;
        screenshotsFolder = folder;
        shotLoads?.Cancel();
        shotLoads = null;
        shotTiles.Items.Clear();
        foreach (var shot in found) shotTiles.Items.Add(new ScreenshotTile(shot, sessions.GetValueOrDefault(shot.Path)));
        shotTiles.SelectedItem = shotTiles.Items.OfType<ScreenshotTile>().FirstOrDefault(t => t.Shot.Path.Equals(keep, StringComparison.OrdinalIgnoreCase))
                                 ?? shotTiles.Items.OfType<ScreenshotTile>().FirstOrDefault();
        var control = Screenshots.Control(game, open == null ? Ui.Selected(profile) : open.ActiveProfile);
        shotsSummary.Text = folder is null ? "Choose an rFactor install on Quick drive." : Screenshots.Summary(found.Count, found.Sum(s => s.Size)) + "  In " + folder;
        shotsHowTo.Text = Screenshots.HowTo(control) + (shotFormatProfile is null ? " rFactor saves them as JPG." : "");
        shotsEmpty.Text = folder is null ? "" : control.Bound ? $"No screenshots yet. Press {control.Text} in rFactor and they show here." : "No screenshots yet.";
        Ui.Shown(shotsEmpty, found.Count == 0);
        openShotsFolder.IsEnabled = folder is not null;
        ShowScreenshot();
        if (currentPage == "Screenshots") await LoadScreenshotThumbnailsAsync();
    }

    // Each screenshot's session (Screenshots.Session), from the results files the launcher keeps: new ones
    // archived first, and the Times page's when it has read all of them already.
    private static Dictionary<string, ScreenshotSession> ShotSessions(string game, List<ScreenshotFile> shots, ResultsLibrary? known)
    {
        var sessions = new Dictionary<string, ScreenshotSession>(StringComparer.OrdinalIgnoreCase);
        if (shots.Count == 0) return sessions;
        try { ResultsArchive.Import(game); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        var archive = ResultsArchive.Folder(game);
        var count = Directory.Exists(archive) ? Directory.EnumerateFiles(archive, "*.xml").Count() : 0;
        var results = known is not null && known.Files.Count + known.Unreadable == count ? known : ResultsLibrary.Load(archive);
        var written = Screenshots.Written(results);
        foreach (var shot in shots)
            if (Screenshots.Session(shot.Taken, written) is { } session) sessions[shot.Path] = session;
        return sessions;
    }

    // The installed car and track a screenshot was taken with, when they are known and installed.
    private (BrowserEntry? Car, BrowserEntry? Track) ShotContent(ScreenshotSession? session)
    {
        if (session == null) return (null, null);
        if (OpenSelected) return (openPages!.ShotEntry(session, false), openPages.ShotEntry(session, true));
        if (content is not { } catalog) return (null, null);
        var car = catalog.ResultsCarEntry(session.VehFile, session.CarName);
        var track = catalog.ResultsTrackEntry(session.Track, session.Venue);
        return (car == null ? null : BrowserEntry.Car(car, catalog), track == null ? null : BrowserEntry.Track(track, catalog));
    }

    private static string ShotKey(ScreenshotFile shot) => shot.Path + "|" + shot.Taken.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + shot.Size.ToString(CultureInfo.InvariantCulture);

    // The tiles' pictures, in order, off the window's thread (kept while the window is open).
    private async Task LoadScreenshotThumbnailsAsync()
    {
        var wanted = shotTiles.Items.OfType<ScreenshotTile>().Where(t => !t.PictureLoaded).ToList();
        if (wanted.Count == 0) return;
        shotLoads?.Cancel();
        var cancel = new CancellationTokenSource();
        shotLoads = cancel;
        foreach (var tile in wanted)
        {
            if (cancel.IsCancellationRequested || WindowClosing) return;
            if (!tile.Shot.CanShow) { tile.Show(null); continue; }
            var key = ShotKey(tile.Shot);
            if (!shotThumbnails.TryGetValue(key, out var image))
            {
                var path = tile.Shot.Path;
                image = (await Task.Run(() => LoadShotPicture(path, ShotThumbnailPixels))).Image;
                if (cancel.IsCancellationRequested || WindowClosing) return;
                shotThumbnails[key] = image;
            }
            tile.Show(image);
        }
        if (shotLoads == cancel) shotLoads = null;
    }

    // A screenshot at most pixels wide (0: as it is), and its own size; no picture when it cannot be read.
    private static (BitmapSource? Image, int Width, int Height) LoadShotPicture(string path, int pixels)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (pixels > 0 && width > pixels) image.DecodePixelWidth = pixels;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return (image, width, height);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or
                                          FileFormatException or OutOfMemoryException or System.Runtime.InteropServices.COMException)
        {
            return (null, 0, 0);
        }
    }

    private async void ShowScreenshot()
    {
        var shot = SelectedScreenshot();
        var version = ++shotDetailVersion;
        if (shotDetails is null || shotNone is null) return;
        Ui.Shown(shotDetails, shot is not null);
        Ui.Shown(shotNone, shot is null && screenshots.Count > 0);
        openShot.IsEnabled = showShot.IsEnabled = deleteShot.IsEnabled = shot is not null;
        copyShot.IsEnabled = neuralShot.IsEnabled = shot?.CanShow == true;
        shotSize = null;
        if (shot is null) return;
        ShowShotPreviews(shot);
        shotOverline.Text = "SCREENSHOT  ·  " + shot.Format;
        shotTitle.Text = shot.Taken.ToString("f", CultureInfo.CurrentCulture);
        ShowShotFacts(shot);
        shotPicture.Source = null;
        shotPictureEmpty.Text = shot.CanShow ? "Loading…" : "Windows cannot show DDS pictures. Open shows it in a program that can.";
        if (!shot.CanShow) return;
        var loaded = await Task.Run(() => LoadShotPicture(shot.Path, ShotDetailPixels));
        if (version != shotDetailVersion || WindowClosing) return;
        shotPicture.Source = loaded.Image;
        shotPictureEmpty.Text = loaded.Image is null ? "This picture could not be read." : "";
        if (loaded.Image is not null) { shotSize = (loaded.Width, loaded.Height); ShowShotFacts(shot); }
    }

    private void ShowShotFacts(ScreenshotFile shot)
    {
        shotFacts.Children.Clear();
        shotFacts.RowDefinitions.Clear();
        List<(string, string)> facts = [];
        var session = shotSessions.GetValueOrDefault(shot.Path);
        if (session is not null)
        {
            var (car, track) = ShotContent(session);
            facts.Add(("Car", car?.Label ?? session.CarName));
            facts.Add(("Track", track?.Label ?? session.Track));
            facts.Add(("Session", session.Label));
        }
        else facts.Add(("Car, track", "Not known: rFactor wrote no results for when it was taken (in the menus, or a session left without them)."));
        facts.Add(("Taken", shot.Taken.ToString("G", CultureInfo.CurrentCulture)));
        if (shotSize is { } size) facts.Add(("Picture", $"{size.Width} × {size.Height} pixels"));
        facts.Add(("Size", Replays.SizeText(shot.Size)));
        facts.Add(("File", screenshotsFolder is { } folder && shot.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ? Path.GetRelativePath(folder, shot.Path) : shot.Path));
        foreach (var (caption, value) in facts)
        {
            shotFacts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = shotFacts.RowDefinitions.Count - 1;
            var name = new TextBlock { Text = caption, Margin = new Thickness(0, 3, 10, 3), FontSize = 13 };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3), FontSize = 13 };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            Grid.SetRow(name, row); Grid.SetRow(text, row); Grid.SetColumn(text, 1);
            shotFacts.Children.Add(name); shotFacts.Children.Add(text);
        }
    }

    // Use as car / track preview: shown when the car and track are known; on when they are installed and
    // the picture can be read.
    private void ShowShotPreviews(ScreenshotFile shot)
    {
        if (shotPreviews is null) return;
        var session = shotSessions.GetValueOrDefault(shot.Path);
        Ui.Shown(shotPreviews, session is not null);
        if (session is null) return;
        var (car, track) = ShotContent(session);
        var game = BrowserFolder;
        shotAsCar.IsEnabled = shot.CanShow && car is not null && game is not null;
        shotAsTrack.IsEnabled = shot.CanShow && track is not null && game is not null;
        string Tip(string? label, string name, string noun, string page) =>
            !shot.CanShow ? "Windows cannot read DDS pictures, so this one cannot be a preview." :
            label is null ? $"{name} is not in this install, or more than one {noun} in it has that name." :
            $"Shows this screenshot as {label}'s picture in the launcher: on Quick drive and in Content → {page}. The mod's files are not changed.";
        Ui.Tip(shotAsCar, Tip(car?.Label, session.CarName, "car", "Cars"));
        Ui.Tip(shotAsTrack, Tip(track?.Label, session.Track, "track", "Tracks"));
    }

    // The screenshot becomes the car's or the track's picture in the launcher (as Picture... on the Cars
    // and Tracks pages does). One you chose or captured before is replaced after asking.
    private void UseScreenshotAsPreview(bool isTrack, bool confirm = true)
    {
        if (SelectedScreenshot() is not { CanShow: true } shot || BrowserFolder is not { } game ||
            shotSessions.GetValueOrDefault(shot.Path) is not { } session) return;
        var (car, track) = ShotContent(session);
        if ((isTrack ? track : car) is not { Source: { } source, Label: var label }) return;
        var noun = isTrack ? "track" : "car";
        if (confirm && File.Exists(source.OverridePath(game)) &&
            !ModernDialog.Confirm(this, $"{label} already shows a picture you chose or captured. Show this screenshot instead?", $"Use as {noun} preview", "Use this one"))
            return;
        try
        {
            source.Import(game, shot.Path);
            PreviewsChanged(source);
            notice.Text = $"{label}: its picture is now the screenshot of {shot.Taken.ToString("g", CultureInfo.CurrentCulture)}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or System.Runtime.InteropServices.ExternalException)
        {
            notice.Text = "The screenshot could not be used as a preview: " + error.Message;
        }
    }

    private void OpenScreenshot()
    {
        if (SelectedScreenshot() is not { } shot) return;
        try { Process.Start(new ProcessStartInfo(shot.Path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { notice.Text = "The screenshot could not be opened: " + error.Message; }
    }

    private void CopyScreenshot()
    {
        if (SelectedScreenshot() is not { CanShow: true } shot) return;
        if (LoadShotPicture(shot.Path, 0).Image is not { } image) { notice.Text = "The screenshot could not be read."; return; }
        try
        {
            Clipboard.SetImage(image);
            notice.Text = $"Copied the screenshot of {shot.Taken.ToString("g", CultureInfo.CurrentCulture)}.";
        }
        catch (System.Runtime.InteropServices.COMException error) { notice.Text = "The screenshot could not be copied: " + error.Message; }
    }

    // From the window, to the Recycle Bin after asking; self-tests delete for good, without asking.
    private Task DeleteScreenshot(bool confirm = true)
    {
        if (SelectedScreenshot() is not { } shot) return Task.CompletedTask;
        if (confirm && !ModernDialog.Confirm(this, $"Move the screenshot {shot.Name} ({Replays.SizeText(shot.Size)}) to the Recycle Bin?", "Delete screenshot"))
            return Task.CompletedTask;
        var index = screenshots.IndexOf(shot);
        var next = screenshots.Where(s => s != shot).ElementAtOrDefault(Math.Max(0, index)) ?? screenshots.Where(s => s != shot).LastOrDefault();
        try
        {
            Screenshots.Delete(shot.Path, recycle: confirm);
            notice.Text = confirm ? $"Moved {shot.Name} to the Recycle Bin." : $"Deleted {shot.Name}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException) { notice.Text = "The screenshot could not be deleted: " + error.Message; }
        return LoadScreenshotsAsync(next?.Path ?? "");
    }

    // ---- the profile's format ----
    private void LoadScreenshotSettings()
    {
        if (openMediaPath != null) return;
        shotFormatProfile = SelectedInstall() is { } game && Ui.Selected(profile) is { } driver ? Screenshots.FileType(Installations.PlayerFilePath(game, driver)) : null;
        ShowShotFormat(shotFormatProfile);
    }

    private void ShowShotFormat(int? format)
    {
        shotFormat.IsEnabled = format is not null;
        if (format is not { } value || !Ui.SelectValue(shotFormat, Screenshots.Same(value).ToString(CultureInfo.InvariantCulture))) shotFormat.SelectedIndex = -1;
    }

    private Dictionary<string, string> ScreenshotChanges() =>
        Screenshots.Changes(int.TryParse(Ui.Selected(shotFormat), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null, shotFormatProfile);

    // Self-tests: the same paths as the page, without the dialogs.
    internal async Task<(int Count, string Summary, string HowTo, string Empty)> LoadScreenshotsForTest()
    {
        await LoadScreenshotsAsync();
        return (screenshots.Count, shotsSummary.Text, shotsHowTo.Text, shotsEmpty.Visibility == Visibility.Visible ? shotsEmpty.Text : "");
    }

    internal async Task<int> LoadScreenshotThumbnailsForTest()
    {
        await LoadScreenshotThumbnailsAsync();
        return shotTiles.Items.OfType<ScreenshotTile>().Count(t => t.HasPicture);
    }

    internal async Task<(string Name, string Title, string Facts, bool Picture)> SelectScreenshotForTest(int index)
    {
        shotTiles.SelectedIndex = index;
        var version = shotDetailVersion;
        for (var i = 0; i < 200 && shotPicture.Source is null && SelectedScreenshot()?.CanShow == true && version == shotDetailVersion; ++i) await Task.Delay(10);
        var lines = shotFacts.Children.OfType<TextBlock>().Select(t => t.Text).Chunk(2).Select(p => string.Join(": ", p));
        return (SelectedScreenshot()?.Name ?? "", shotTitle.Text, string.Join("\n", lines), shotPicture.Source is not null);
    }

    internal async Task<int> DeleteScreenshotForTest()
    {
        await DeleteScreenshot(confirm: false);
        return screenshots.Count;
    }

    internal DriveContent? ContentForTest => content;

    internal (bool Shown, bool Car, bool Track) ScreenshotPreviewsForTest() =>
        (shotPreviews?.Visibility == Visibility.Visible, shotAsCar.IsEnabled, shotAsTrack.IsEnabled);

    internal void UseScreenshotAsPreviewForTest(bool isTrack) => UseScreenshotAsPreview(isTrack, confirm: false);

    internal void ChooseScreenshotFormatForTest(int value) => Ui.SelectValue(shotFormat, value.ToString(CultureInfo.InvariantCulture));

    internal (bool Enabled, string? Selected) ScreenshotFormatForTest() => (shotFormat.IsEnabled, Ui.Selected(shotFormat));

    // A screenshot as a tile: its picture, when it was taken, and the track and car when known (else its
    // format and size).
    private sealed class ScreenshotTile : Grid
    {
        private readonly Image picture = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock placeholder = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        public ScreenshotFile Shot { get; }
        public bool PictureLoaded { get; private set; }
        public bool HasPicture => picture.Source is not null;

        public ScreenshotTile(ScreenshotFile shot, ScreenshotSession? session)
        {
            Shot = shot;
            Width = BrowserTile.TileWidth;
            System.Windows.Automation.AutomationProperties.SetName(this, shot.Name);
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(BrowserTile.PictureHeight) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var frame = new Grid { ClipToBounds = true };
            frame.SetResourceReference(BackgroundProperty, "Field");
            placeholder.Text = shot.CanShow ? "" : "DDS";
            placeholder.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
            frame.Children.Add(placeholder);
            frame.Children.Add(picture);
            Children.Add(frame);
            var words = new StackPanel { Margin = new Thickness(9, 6, 9, 8) };
            var when = new TextBlock { Text = shot.Taken.ToString("g", CultureInfo.CurrentCulture), TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold };
            when.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            var detail = new TextBlock { Text = session is null ? shot.Format + "  ·  " + Replays.SizeText(shot.Size) : session.Track + "  ·  " + session.CarName, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, Margin = new Thickness(0, 1, 0, 0) };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            words.Children.Add(when);
            words.Children.Add(detail);
            SetRow(words, 1);
            Children.Add(words);
            ToolTip = session is null ? shot.Name : $"{shot.Name}\n{session.CarName} at {session.Track}, {session.Label}";
        }

        public void Show(BitmapSource? image)
        {
            PictureLoaded = true;
            picture.Source = image;
            placeholder.Text = image is null ? (Shot.CanShow ? "No preview" : "DDS") : "";
        }
    }
}
