namespace RFactor1VR.Modern;

using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

// Content -> Cars and Tracks: every drivable car and every track layout of the install as pictures
// (the previews Quick drive shows: ContentPreviews.cs), filtered by name and series, with what the
// catalog knows of the one selected, the series that have it and your best laps with it. Select for
// Quick drive (or a double click) puts it on Quick drive, in a series that has it: the one chosen
// there when suitable, preferring the car's own series over a catch-all.
internal sealed partial class ModernWindow
{
    private ContentBrowser? carsBrowser, tracksBrowser;
    // Thumbnails by install and content file, kept while the window is open (ForgetPicture drops one).
    private readonly Dictionary<string, BitmapSource?> thumbnails = new(StringComparer.OrdinalIgnoreCase);
    private const int ThumbnailPixels = 400;

    private void BuildCarsPage()
    {
        carsBrowser = new ContentBrowser(this, false);
        AddPage("Cars", "Content", "Cars", carsBrowser.Root);
        PageShown += key => { if (key == "Cars" && !WindowClosing) { carsBrowser.ShowDriveSelection(scroll: true); carsBrowser.LoadPictures(); } };
    }

    private void BuildTracksPage()
    {
        tracksBrowser = new ContentBrowser(this, true);
        AddPage("Tracks", "Content", "Tracks", tracksBrowser.Root);
        PageShown += key => { if (key == "Tracks" && !WindowClosing) { tracksBrowser.ShowDriveSelection(scroll: true); tracksBrowser.LoadPictures(); } };
    }

    // The install's content was read (again), or another install was chosen.
    private string? BrowserFolder => OpenSelected ? openPages?.BrowserFolder : SelectedInstall();

    private void FillBrowsers()
    {
        if (WindowClosing) return;
        StopBrowserLoads();
        if (OpenSelected && openPages is { } open)
        {
            carsBrowser?.Fill(open.BrowserFolder, open.Entries(false));
            tracksBrowser?.Fill(open.BrowserFolder, open.Entries(true));
            ShowDriveSelectionInBrowsers();
            return;
        }
        var game = SelectedInstall();
        carsBrowser?.Fill(game, content?.CarEntries.Select(e => BrowserEntry.Car(e, content)) ?? []);
        tracksBrowser?.Fill(game, content?.TrackEntries.Select(e => BrowserEntry.Track(e, content)) ?? []);
        ShowDriveSelectionInBrowsers();
        if (currentPage == "Cars") carsBrowser?.LoadPictures();
        if (currentPage == "Tracks") tracksBrowser?.LoadPictures();
    }

    // A rating set on a Quick drive card or in a browser's details: saved, and shown everywhere.
    private void RatingChanged(string value, bool isTrack, int rating)
    {
        try { Ratings.Set(value, isTrack, rating); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { notice.Text = "The rating could not be saved. " + error.Message; }
        if (OpenSelected) openPages?.PictureChanged();
        driveCarCard?.ShowRating();
        driveTrackCard?.ShowRating();
        carsBrowser?.ShowRatings();
        tracksBrowser?.ShowRatings();
    }

    // Quick drive's car and track, marked in the browsers.
    private void ShowDriveSelectionInBrowsers()
    {
        if (WindowClosing) return;
        carsBrowser?.ShowDriveSelection(scroll: false);
        tracksBrowser?.ShowDriveSelection(scroll: false);
    }

    private void EnableBrowserButtons()
    {
        if (WindowClosing) return;
        carsBrowser?.EnableButtons();
        tracksBrowser?.EnableButtons();
    }

    private void ShowBrowserDetails()
    {
        if (WindowClosing) return;
        carsBrowser?.ShowDetails();
        tracksBrowser?.ShowDetails();
    }

    private void StopBrowserLoads()
    {
        carsBrowser?.StopLoads();
        tracksBrowser?.StopLoads();
    }

    private static string PictureKey(string game, PreviewSource source) => game + "|" + source.ContentPath;

    // A picture was imported, removed or captured: read it again where it is shown.
    private void ForgetPicture(PreviewSource source)
    {
        if (BrowserFolder is not { } game) return;
        if (OpenSelected) openPages?.PictureChanged();
        thumbnails.Remove(PictureKey(game, source));
        (source.IsTrack ? tracksBrowser : carsBrowser)?.PictureChanged(source);
    }

    private static BitmapSource? LoadPicture(string game, PreviewSource source, int pixels)
    {
        try
        {
            using var image = source.Load(game);
            return Pictures.From(image, pixels);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or OutOfMemoryException) { return null; }
    }

    // ---- putting a car or track on Quick drive ----
    private static bool SamePath(string a, string? b) => b is not null && a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private bool SelectForDrive(BrowserEntry entry)
    {
        if (OpenSelected) return openPages!.SelectEntry(entry);
        if (content is null || SelectedInstall() is not { } game || supervisor is not null || previewBatch is not null) return false;
        var currentMod = Ui.Selected(mod);
        var currentCar = Ui.Selected(car);
        var currentTrack = Ui.Selected(track);
        bool HasCar(string rfm, string? vehicle) => vehicle is not null && content.Cars(rfm).Any(i => SamePath(i.Path, vehicle));
        bool HasTrack(string rfm, string? layout) => layout is not null && content.Tracks(rfm, null).Any(i => SamePath(i.Path, layout));
        string target;
        if (!entry.IsTrack)
        {
            target = content.SeriesForCar(currentMod,entry.Path,currentTrack) ??
                (currentMod is not null && HasCar(currentMod, entry.Path) ? currentMod
                : entry.Series.FirstOrDefault(s => HasTrack(s.File, currentTrack))?.File ?? entry.Series.FirstOrDefault()?.File ?? DriveContent.QuickDrive);
        }
        else
        {
            target = currentMod is not null && HasTrack(currentMod, entry.Path) ? currentMod
                : entry.Series.FirstOrDefault(s => HasCar(s.File, currentCar))?.File ?? entry.Series.FirstOrDefault()?.File ?? DriveContent.QuickDrive;
        }
        var saved = choices.For(game) with { Mod = target, Car = entry.IsTrack ? currentCar : entry.Path, Track = entry.IsTrack ? entry.Path : currentTrack };
        if (!SamePath(target, currentMod))
        {
            filling = true;
            try { Ui.SelectValue(mod, target); } finally { filling = false; }
            ModChanged(saved);
        }
        else if (!entry.IsTrack)
        {
            filling = true;
            try { Ui.SelectValue(car, entry.Path); } finally { filling = false; }
            CarChanged(saved);
            RememberSelection();
        }
        if (entry.IsTrack && !SamePath(entry.Path, Ui.Selected(track)))
        {
            filling = true;
            try { Ui.SelectValue(track, entry.Path); } finally { filling = false; }
            RememberSelection();
        }
        else if (entry.IsTrack) RememberSelection();
        var picked = entry.IsTrack ? SamePath(entry.Path, Ui.Selected(track)) : SamePath(entry.Path, Ui.Selected(car));
        var series = (mod.SelectedItem as Option)?.Label ?? target;
        notice.Text = picked ? $"On Quick drive: {entry.Label}, in {series}." : $"{entry.Label} could not be put on Quick drive.";
        EnableActions();
        return picked;
    }

    // The detail lines of a car or track, as the browser shows them.
    private IEnumerable<(string Caption, string Value)> BrowserFacts(BrowserEntry entry, string? game)
    {
        if (ContentTags.BuiltIn(entry.Path) is { Length: > 0 } builtIn) yield return ("Tags", builtIn);
        string Relative(string path) => game is not null ? Path.GetRelativePath(game, path) : path;
        var series = entry.Series.Count == 0 ? "None: in no series, so it is driven with Series: None (any car on any track)."
            : string.Join(", ", entry.Series.Select(s => s.Label));
        if (entry.Native is { } item)
        {
            if (item.Metadata.Length > 0) yield return ("Details", item.Metadata);
            yield return ("Series", series);
            if (item.Mount.Length > 0) yield return ("Mount", item.Mount);
            yield return ("File", item.Id);
        }
        else if (entry.CarInfo is { } c)
        {
            if (c.Team.Length > 0) yield return ("Team", c.Team);
            if (c.Number.Length > 0) yield return ("Number", c.Number);
            if (c.Driver.Length > 0) yield return ("Driver", c.Driver);
            if (c.Classes.Length > 0) yield return ("Classes", c.Classes);
            if (c.Category.Length > 0) yield return ("Category", string.Join(" / ", c.Category.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
            yield return (entry.Series.Count == 1 ? "Series" : $"Series ({entry.Series.Count})", series);
            yield return ("File", Relative(c.Path));
        }
        else if (entry.TrackInfo is { } t)
        {
            if (t.TrackName.Length > 0) yield return ("Track", t.TrackName);
            if (t.EventName.Length > 0 && t.EventName != t.TrackName) yield return ("Event", t.EventName);
            if (t.VenueName.Length > 0 && t.VenueName != t.TrackName) yield return ("Venue", t.VenueName);
            if (t.Location.Length > 0) yield return ("Location", t.Location);
            yield return ("AI path", t.AiwPath is null ? "None: no opponents and no AI driving here" : Path.GetFileName(t.AiwPath));
            if (t.SettingsFolder.Length > 0) yield return ("Setups folder", t.SettingsFolder);
            yield return (entry.Series.Count == 1 ? "Series" : $"Series ({entry.Series.Count})", series);
            yield return ("File", Relative(t.ScnPath));
        }
    }

    // Your best laps with the car (by track) or on the layout (by car), fastest first.
    private string BrowserBests(BrowserEntry entry)
    {
        if (!OpenSelected && (timesGame is null || timesGame != SelectedInstall() || bests.Count == 0)) return "";
        List<PersonalBest> mine;
        if (entry.Native is { } item) mine = openPages!.BestsFor(item, entry.IsTrack);
        else if (entry.CarInfo is { } c) mine = [.. bests.Where(b => b.VehFile.Equals(c.FileName, StringComparison.OrdinalIgnoreCase)).OrderBy(b => b.Track, StringComparer.CurrentCultureIgnoreCase)];
        else if (content?.ResultsTrack(entry.Path) is { } layout) mine = [.. bests.Where(b => b.Track.Equals(layout, StringComparison.OrdinalIgnoreCase)).OrderBy(b => b.Time)];
        else return "";
        if (mine.Count == 0) return entry.IsTrack ? "No timed laps here yet." : "No timed laps with this car yet.";
        var lines = mine.Take(8).Select(b => (entry.IsTrack ? CarName(b.VehName, b.VehFile) : b.Track) + "   " + RaceResults.FormatTime(b.Time) +
                                             $"   {b.When.LocalDateTime:d}");
        return string.Join(Environment.NewLine, lines) + (mine.Count > 8 ? $"{Environment.NewLine}… and {mine.Count - 8} more in Lap times." : "");
    }

    private void SetBrowserPicture(BrowserEntry entry)
    {
        if (BrowserFolder is not { } game || entry.Source is not { } source) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = entry.IsTrack ? "Track preview image" : "Car preview image",
            Filter = "Preview images|*.png;*.jpg;*.jpeg;*.bmp;*.tga", CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        try { source.Import(game, dialog.FileName); PreviewsChanged(source); notice.Text = $"{entry.Label}: the picture is {Path.GetFileName(dialog.FileName)}."; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException) { notice.Text = "The picture could not be used: " + error.Message; }
    }

    private void RemoveBrowserPicture(BrowserEntry entry)
    {
        if (BrowserFolder is not { } game || entry.Source is not { } source) return;
        try { File.Delete(source.OverridePath(game)); PreviewsChanged(source); notice.Text = $"{entry.Label}: back to the mod's own picture."; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { notice.Text = error.Message; }
    }

    // Self-tests: a browser's tiles, and what Select for Quick drive does.
    internal (int Shown, int Total, string Count) BrowserForTest(bool isTrack, string filter, string? series = null)
    {
        var browser = (isTrack ? tracksBrowser : carsBrowser)!;
        return browser.ViewForTest(filter, series);
    }

    internal (string Title, string Facts) SelectInBrowserForTest(bool isTrack, string path) => (isTrack ? tracksBrowser : carsBrowser)!.SelectForTest(path);
    internal (int Tile, int Details) BrowserRatingForTest(bool isTrack, string path) => (isTrack ? tracksBrowser : carsBrowser)!.RatingForTest(path);
    internal void RateInBrowserForTest(bool isTrack, int value) => (isTrack ? tracksBrowser : carsBrowser)!.RateForTest(value);

    internal bool DriveFromBrowserForTest(bool isTrack) => (isTrack ? tracksBrowser : carsBrowser)!.SelectedEntry is { } entry && SelectForDrive(entry);

    internal async Task<int> LoadBrowserPicturesForTest(bool isTrack) => await (isTrack ? tracksBrowser : carsBrowser)!.LoadPicturesForTest();

    // ---- a browser ----

    internal sealed class BrowserEntry
    {
        public required string Path { get; init; }
        public required string Label { get; init; }
        public required string Detail { get; init; }
        public required bool IsTrack { get; init; }
        public required bool Loose { get; init; }
        public required IReadOnlyList<DriveContent.ModItem> Series { get; init; }
        public required string Search { get; init; }
        public OpenItem? Native { get; init; }
        public PreviewSource? Source { get; init; }
        public CarInfo? CarInfo { get; init; }
        public TrackInfo? TrackInfo { get; init; }

        public static BrowserEntry Car(DriveContent.CarEntry e, DriveContent content) => new()
        {
            Path = e.Path, Label = e.Label, IsTrack = false, Loose = e.Loose, Series = e.Series, CarInfo = e.Car,
            Detail = string.Join("  ·  ", new[] { e.Car.Classes.Split(',')[0].Trim(), e.Series.FirstOrDefault()?.Label ?? "in no series" }.Where(s => s.Length > 0)),
            Search = DriveContent.CarSearch(e),
            Source = content.Preview(e.Path, false),
        };

        public static BrowserEntry Track(DriveContent.TrackEntry e, DriveContent content) => new()
        {
            Path = e.Path, Label = e.Label, IsTrack = true, Loose = e.Loose, Series = e.Series, TrackInfo = e.Track,
            // Most series run on every track: the place says more.
            Detail = string.Join("  ·  ", new[] { ModCatalog.FirstNonEmpty(e.Track.Location, e.Track.VenueName), e.Track.AiwPath is null ? "no AI" : "",
                e.Series.Count == 0 ? "in no series" : "" }.Where(s => s.Length > 0)),
            Search = DriveContent.TrackSearch(e),
            Source = content.Preview(e.Path, true),
        };
    }

    // One picture tile: the preview, the name and a line under it; marked while it is on Quick drive.
    internal sealed class BrowserTile : Grid
    {
        private readonly Image picture = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock placeholder = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        private readonly Border badge;
        private readonly RatingDots rating = new(9, editable: false) { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        public BrowserEntry Entry { get; }
        public bool PictureLoaded { get; private set; }
        public const double TileWidth = 220, PictureHeight = 124;

        public BrowserTile(BrowserEntry entry)
        {
            Entry = entry;
            Width = TileWidth;
            System.Windows.Automation.AutomationProperties.SetName(this, entry.Label);
            System.Windows.Automation.AutomationProperties.SetAutomationId(this, "Tile:" + entry.Path);
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(PictureHeight) });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var frame = new Grid { ClipToBounds = true };
            frame.SetResourceReference(BackgroundProperty, "Field");
            placeholder.Text = entry.Source is null ? "No preview" : "";
            placeholder.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
            frame.Children.Add(placeholder);
            frame.Children.Add(picture);
            badge = new Border { Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, Child = new TextBlock { Text = "QUICK DRIVE", FontSize = 10.5, FontWeight = FontWeights.SemiBold } };
            badge.SetResourceReference(Border.BackgroundProperty, "AccentFill");
            badge.SetResourceReference(Border.CornerRadiusProperty, "RadiusInner");
            ((TextBlock)badge.Child).SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
            frame.Children.Add(badge);
            // A rated one shows its circles in the picture's corner, on a shade the outlines show on.
            var ratingShade = new Border { Padding = new Thickness(5, 3, 5, 3), Margin = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Child = rating };
            ratingShade.SetResourceReference(Border.CornerRadiusProperty, "RadiusInner");
            ratingShade.SetResourceReference(Border.BackgroundProperty, "PictureShade");
            ratingShade.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Visibility)) { Source = rating });
            frame.Children.Add(ratingShade);
            Children.Add(frame);
            var words = new StackPanel { Margin = new Thickness(9, 6, 9, 8) };
            var name = new TextBlock { Text = entry.Label, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            var detail = new TextBlock { Text = entry.Detail, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, Margin = new Thickness(0, 1, 0, 0) };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            words.Children.Add(name);
            words.Children.Add(detail);
            SetRow(words, 1);
            Children.Add(words);
            ToolTip = entry.Label + (entry.Loose ? "  (in no series)" : "");
            ShowRating();
        }

        public void ShowRating()
        {
            rating.Value = Ratings.Get(Entry.Path, Entry.IsTrack);
            rating.Visibility = rating.Value > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        public int RatingValue => rating.Value;

        public void Show(BitmapSource? image)
        {
            PictureLoaded = true;
            picture.Source = image;
            placeholder.Text = image is null ? "No preview" : "";
        }

        public void Forget() { PictureLoaded = false; }

        public bool Driving { set => badge.Visibility = value ? Visibility.Visible : Visibility.Collapsed; }
        public bool HasPicture => picture.Source is not null;
    }

    private sealed class ContentBrowser
    {
        private readonly ModernWindow window;
        private readonly bool isTrack;
        private readonly string key;
        private readonly TextBox filter;
        private readonly ComboBox series, ratingFilter;
        private readonly TextBox tags = new() { Tag = "Your #tags", Width = 200, MaxLength = 1600 };
        private string? editingPath;
        private readonly TextBlock count;
        private readonly ListBox tiles;
        private readonly Image picture = new() { Stretch = Stretch.Uniform, MaxHeight = 260 };
        private readonly TextBlock pictureEmpty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(24, 0, 24, 0) };
        private readonly TextBlock title = new() { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock overline = new();
        private readonly Grid facts = new() { Margin = new Thickness(0, 10, 0, 4) };
        private readonly TextBlock bestsHeading = new() { Text = "YOUR BEST LAPS", Margin = new Thickness(0, 12, 0, 4) };
        private readonly TextBlock bestsText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        private readonly RatingDots rating = new(17, editable: true) { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 2) };
        private readonly TextButton select, show, setPicture, removePicture;
        private readonly TextButton? generate, capture;
        private readonly FrameworkElement details, empty;
        private List<BrowserTile> all = [];
        private string? game;
        private CancellationTokenSource? loads;
        private int detailVersion;
        private bool filling;

        public FrameworkElement Root { get; }
        public BrowserEntry? SelectedEntry => (tiles.SelectedItem as BrowserTile)?.Entry;

        public ContentBrowser(ModernWindow window, bool isTrack)
        {
            this.window = window;
            this.isTrack = isTrack;
            key = isTrack ? "Tracks" : "Cars";
            var noun = isTrack ? "track" : "car";
            filter = new TextBox { Tag = isTrack ? "Name, venue, series or #tag" : "Name, team, driver, class or #tag", Width = 275 }.Named(key + "Filter");
            System.Windows.Automation.AutomationProperties.SetName(filter, "Filter " + key.ToLowerInvariant());
            ratingFilter = new ComboBox { Width = 130, ItemsSource = Ratings.Filters, SelectedIndex = 0 }.Named(key + "RatingFilter");
            System.Windows.Automation.AutomationProperties.SetName(ratingFilter, "Filter " + key.ToLowerInvariant() + " by exact rating");
            series = new ComboBox { Width = 210 }.Named(key + "Series");
            System.Windows.Automation.AutomationProperties.SetName(series, "Series");
            count = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            count.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            tiles = new ListBox { SelectionMode = SelectionMode.Single }.Named(key + "Tiles");
            tiles.SetResourceReference(FrameworkElement.StyleProperty, "Tiles");
            tiles.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "Tile");
            tiles.SetResourceReference(Control.ForegroundProperty, "Ink"); // the tiles' own text inherits from the list
            var wrap = new FrameworkElementFactory(typeof(WrapPanel));
            tiles.ItemsPanel = new ItemsPanelTemplate(wrap);
            System.Windows.Automation.AutomationProperties.SetName(tiles, key);

            select = Ui.Button("Select for Quick drive", key + "Select");
            select.SetResourceReference(FrameworkElement.StyleProperty, "Primary");
            show = Ui.Button("Show in folder", key + "Show");
            setPicture = Ui.Button("Picture…", key + "SetPicture");
            removePicture = Ui.Button("Use the mod's picture", key + "RemovePicture");
            Ui.Tip(setPicture, $"Choose an image to show for this {noun} in the launcher. The mod's files are not changed.");

            // Left: the title, the filters and the tiles.
            var top = new StackPanel { Margin = new Thickness(30, 18, 18, 8) };
            top.Children.Add(Shapes.Title(new TextBlock { Text = key }));
            var bar = Ui.Row(filter, series, ratingFilter, count);
            bar.Margin = new Thickness(0, 6, 0, 0);
            top.Children.Add(bar);
            if (!isTrack)
            {
                generate = Ui.Button(window.GenerationLabel, "CarsGeneratePreviews");
                generate.Click += async (_, _) => {
                    if (window.OpenSelected) await window.openPages!.CapturePreviews();
                    else await window.GenerateMissingPreviews();
                };
                top.Children.Add(Ui.Row(generate));
            }
            var left = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            left.Children.Add(top);
            tiles.Margin = new Thickness(30, 0, 8, 12);
            left.Children.Add(tiles);

            // Right: the selected one.
            var detailStack = new StackPanel();
            var pictureFrame = new Grid { MinHeight = 150, Margin = new Thickness(0, 0, 0, 12) };
            pictureFrame.SetResourceReference(Panel.BackgroundProperty, "Field");
            pictureEmpty.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
            pictureFrame.Children.Add(pictureEmpty);
            pictureFrame.Children.Add(picture.Named(key + "DetailPicture"));
            detailStack.Children.Add(pictureFrame);
            overline.SetResourceReference(FrameworkElement.StyleProperty, "Overline");
            detailStack.Children.Add(overline);
            title.SetResourceReference(FrameworkElement.StyleProperty, "CardTitle");
            title.Named(key + "DetailTitle");
            detailStack.Children.Add(title);
            detailStack.Children.Add(rating.Named(key + "DetailRating"));
            System.Windows.Automation.AutomationProperties.SetName(rating, $"Your rating of this {noun}");
            rating.Rated += (_, _) => { if (SelectedEntry is { } entry) window.RatingChanged(entry.Path, isTrack, rating.Value); };
            facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
            facts.ColumnDefinitions.Add(new ColumnDefinition());
            facts.Named(key + "DetailFacts");
            var saveTags = Ui.Button("Save tags", key + "SaveTags");
            tags.Named(key + "Tags");
            System.Windows.Automation.AutomationProperties.SetName(tags, "Your tags");
            Ui.Tip(tags, "Separate tags with spaces or commas. Clear this field and save to remove your tags.");
            saveTags.Click += (_, _) => SaveTags();
            tags.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; SaveTags(); } };
            detailStack.Children.Add(Ui.Row(tags, saveTags));
            var actions = Ui.Row(select, show);
            actions.Margin = new Thickness(0, 10, 0, 2);
            detailStack.Children.Add(actions);
            if (!isTrack)
            {
                capture = Ui.Button("Generate preview", "CarsCapturePreview");
                capture.Click += async (_, _) =>
                {
                    if (window.OpenSelected && SelectedEntry is { } selected)
                    {
                        await window.openPages!.CapturePreviews(selected);
                        return;
                    }
                    if (SelectedEntry is { Source: { } source } entry)
                        window.BeginPreviewBatch([new PreviewCar(entry.Path, entry.Label, source)], false);
                };
                detailStack.Children.Add(Ui.Row(capture, setPicture, removePicture));
            }
            else detailStack.Children.Add(Ui.Row(setPicture, removePicture));
            detailStack.Children.Add(facts);
            bestsHeading.SetResourceReference(FrameworkElement.StyleProperty, "Overline");
            detailStack.Children.Add(bestsHeading);
            bestsText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            detailStack.Children.Add(bestsText.Named(key + "DetailBests"));
            details = detailStack;
            var emptyText = Ui.Hint($"Select a {noun} to see it here. Double-click one to put it on Quick drive.");
            empty = emptyText;
            var detailHost = new Grid();
            detailHost.Children.Add(empty);
            detailHost.Children.Add(details);
            var scroll = new ScrollViewer { Content = detailHost, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(18, 18, 22, 18), Focusable = false };
            var side = new Border { Child = scroll, BorderThickness = new Thickness(1, 0, 0, 0), Width = 400 }.Named(key + "Details");
            side.SetResourceReference(Border.BackgroundProperty, "Panel");
            side.SetResourceReference(Border.BorderBrushProperty, "LineSoft");

            var root = new DockPanel().Named(key + "Page");
            DockPanel.SetDock(side, Dock.Right);
            root.Children.Add(side);
            root.Children.Add(left);
            Root = root;

            filter.TextChanged += (_, _) => Refill();
            ratingFilter.SelectionChanged += (_, _) => Refill();
            series.SelectionChanged += (_, _) => { if (!filling) Refill(); };
            tiles.SelectionChanged += (_, _) => { if (!filling) ShowDetails(); };
            tiles.MouseDoubleClick += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(tiles, source) is ListBoxItem && SelectedEntry is { } entry && window.SelectForDrive(entry))
                    window.ShowPage("Drive");
            };
            tiles.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter && SelectedEntry is { } entry && window.SelectForDrive(entry)) { e.Handled = true; window.ShowPage("Drive"); }
            };
            select.Click += (_, _) => { if (SelectedEntry is { } entry && window.SelectForDrive(entry)) window.ShowPage("Drive"); };
            show.Click += (_, _) =>
            {
                var file = SelectedEntry is { } entry ? (entry.CarInfo?.Path ?? entry.TrackInfo?.GdbPath ?? entry.Source?.ContentPath) : null;
                if (file is null) return;
                try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + file }, UseShellExecute = false })?.Dispose(); }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { window.notice.Text = error.Message; }
            };
            setPicture.Click += (_, _) => { if (SelectedEntry is { } entry) window.SetBrowserPicture(entry); };
            removePicture.Click += (_, _) => { if (SelectedEntry is { } entry) window.RemoveBrowserPicture(entry); };
            ShowDetails();
        }

        public void Fill(string? game, IEnumerable<BrowserEntry> entries)
        {
            this.game = game;
            var keep = SelectedEntry?.Path;
            all = [.. entries.Select(e => new BrowserTile(e))];
            filling = true;
            try
            {
                var keepSeries = Ui.Selected(series);
                series.Items.Clear();
                series.Items.Add(new Option("", "All series"));
                foreach (var s in all.SelectMany(t => t.Entry.Series).DistinctBy(s => s.File, StringComparer.OrdinalIgnoreCase).OrderBy(s => s.Label, StringComparer.InvariantCultureIgnoreCase))
                    series.Items.Add(new Option(s.File, s.Label));
                if (all.Any(t => t.Entry.Series.Count == 0)) series.Items.Add(new Option("*none", "In no series"));
                if (keepSeries is null || !Ui.SelectValue(series, keepSeries)) series.SelectedIndex = 0;
            }
            finally { filling = false; }
            Refill(keep);
        }

        private void SaveTags()
        {
            if (SelectedEntry is not { } entry) return;
            try
            {
                ContentTags.Save(entry.Path, tags.Text);
                tags.Text = ContentTags.Personal(entry.Path);
                window.notice.Text = "Tags saved for " + entry.Label + ".";
                Refill();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
            {
                window.notice.Text = "Could not save tags. " + error.Message;
            }
        }

        private static bool Matches(BrowserTile tile, string[] words, string? seriesFile)
        {
            var entry = tile.Entry;
            if (seriesFile is { Length: > 0 } wanted)
            {
                if (wanted == "*none" ? entry.Series.Count > 0 : !entry.Series.Any(s => s.File.Equals(wanted, StringComparison.OrdinalIgnoreCase))) return false;
            }
            return DriveSearch.Matches(new Option(entry.Path, entry.Label), words, entry.Search);
        }

        private void Refill(string? keep = null)
        {
            keep ??= SelectedEntry?.Path;
            var words = DriveSearch.Words(filter.Text);
            var rated = Ratings.Filter(ratingFilter.SelectedIndex, isTrack);
            var seriesFile = Ui.Selected(series);
            var shown = all.Where(t => rated(t.Entry.Path) && Matches(t, words, seriesFile)).ToList();
            filling = true;
            try
            {
                tiles.Items.Clear();
                foreach (var tile in shown) tiles.Items.Add(tile);
                tiles.SelectedItem = keep is null ? null : shown.FirstOrDefault(t => SamePath(t.Entry.Path, keep));
            }
            finally { filling = false; }
            count.Text = game is null ? "Choose an rFactor folder on Quick drive."
                : all.Count == 0 ? (window.content is null ? "Reading the installed content…" : $"No {key.ToLowerInvariant()} in this install.")
                : shown.Count == all.Count ? $"{all.Count} {key.ToLowerInvariant()}" : $"{shown.Count} of {all.Count} {key.ToLowerInvariant()}";
            MarkDriving();
            ShowDetails();
            if (window.currentPage == key) LoadPictures();
        }

        private string? DrivePath => window.OpenSelected ? window.openPages?.SelectedKey(isTrack) : isTrack ? Ui.Selected(window.track) : Ui.Selected(window.car);

        private void MarkDriving()
        {
            var driving = DrivePath;
            foreach (var tile in all) tile.Driving = SamePath(tile.Entry.Path, driving);
        }

        // Marks Quick drive's car or track; on opening the page, selects it too.
        public void ShowDriveSelection(bool scroll)
        {
            MarkDriving();
            if (!scroll || DrivePath is not { } path) return;
            if (tiles.Items.OfType<BrowserTile>().FirstOrDefault(t => SamePath(t.Entry.Path, path)) is { } tile)
            {
                tiles.SelectedItem = tile;
                tiles.ScrollIntoView(tile);
            }
        }

        public void EnableButtons()
        {
            var entry = SelectedEntry;
            var running = window.supervisor is not null || window.previewBatch is not null || window.findingPreviews;
            if (generate is not null)
            {
                generate.Text = window.GenerationLabel;
                generate.IsEnabled = window.OpenSelected ? window.openPages?.CanCapture == true : window.generatePreviews.IsEnabled;
            }
            if (capture is not null) capture.IsEnabled = entry?.Source is not null && (window.OpenSelected ? window.openPages?.CanCapture == true : window.launchDesktop.IsEnabled);
            select.IsEnabled = entry is not null && !running && (window.OpenSelected || window.content is not null);
            show.IsEnabled = entry != null && (entry.Native == null || File.Exists(entry.Source?.ContentPath));
            setPicture.IsEnabled = !running && entry?.Source is not null && game is not null;
            removePicture.IsEnabled = entry?.Source is { } source && game is not null && File.Exists(source.OverridePath(game));
            Ui.Shown(removePicture, removePicture.IsEnabled);
            select.Text = entry is not null && SamePath(entry.Path, DrivePath) ? "On Quick drive: open it" : "Select for Quick drive";
        }

        public async void ShowDetails()
        {
            var entry = SelectedEntry;
            if (editingPath != entry?.Path)
            {
                editingPath = entry?.Path;
                tags.Text = entry is null ? "" : ContentTags.Personal(entry.Path);
            }
            var version = ++detailVersion;
            details.Visibility = entry is null ? Visibility.Collapsed : Visibility.Visible;
            empty.Visibility = entry is null ? Visibility.Visible : Visibility.Collapsed;
            EnableButtons();
            if (entry is null) return;
            overline.Text = (isTrack ? "TRACK" : "CAR") + (entry.Series.Count > 0 ? "  ·  " + entry.Series[0].Label.ToUpperInvariant() : "  ·  IN NO SERIES");
            title.Text = entry.Label;
            rating.Value = Ratings.Get(entry.Path, isTrack);
            facts.Children.Clear();
            facts.RowDefinitions.Clear();
            foreach (var (caption, value) in window.BrowserFacts(entry, game))
            {
                facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var row = facts.RowDefinitions.Count - 1;
                var name = new TextBlock { Text = caption, Margin = new Thickness(0, 3, 10, 3), FontSize = 13 };
                name.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3), FontSize = 13 };
                Grid.SetRow(name, row); Grid.SetRow(text, row); Grid.SetColumn(text, 1);
                facts.Children.Add(name); facts.Children.Add(text);
            }
            var bests = window.BrowserBests(entry);
            bestsHeading.Visibility = bestsText.Visibility = bests.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            bestsText.Text = bests;
            picture.Source = null;
            pictureEmpty.Text = entry.Source is null ? "No preview" : "Loading…";
            if (game is not { } folder || entry.Source is not { } source) return;
            var image = await Task.Run(() => LoadPicture(folder, source, 1280));
            if (version != detailVersion || window.WindowClosing) return;
            picture.Source = image;
            pictureEmpty.Text = image is null ? (isTrack ? "No preview. Picture… adds one." : "No preview. Generate one or choose a picture.") : "";
        }

        // The tiles' and the details' ratings, after one changed.
        public void ShowRatings()
        {
            foreach (var tile in all) tile.ShowRating();
            if (ratingFilter.SelectedIndex > 0) Refill();
            if (SelectedEntry is { } entry) rating.Value = Ratings.Get(entry.Path, isTrack);
        }

        public (int Tile, int Details) RatingForTest(string path) =>
            (all.FirstOrDefault(t => SamePath(t.Entry.Path, path))?.RatingValue ?? -1, SelectedEntry is { } entry && SamePath(entry.Path, path) ? rating.Value : -1);

        public void RateForTest(int value) => rating.Rate(value);

        public void StopLoads()
        {
            loads?.Cancel();
            loads = null;
        }

        // Loads the shown tiles' pictures that are not loaded yet, off the window's thread, in order.
        public void LoadPictures() => _ = LoadPicturesAsync();

        private async Task LoadPicturesAsync()
        {
            if (game is not { } folder) return;
            var wanted = tiles.Items.OfType<BrowserTile>().Where(t => !t.PictureLoaded).ToList();
            if (wanted.Count == 0) return;
            StopLoads();
            var cancel = new CancellationTokenSource();
            loads = cancel;
            foreach (var tile in wanted)
            {
                if (cancel.IsCancellationRequested || window.WindowClosing) return;
                if (tile.Entry.Source is not { } source) { tile.Show(null); continue; }
                var pictureKey = PictureKey(folder, source);
                if (!window.thumbnails.TryGetValue(pictureKey, out var image))
                {
                    image = await Task.Run(() => LoadPicture(folder, source, ThumbnailPixels));
                    if (cancel.IsCancellationRequested || window.WindowClosing) return;
                    window.thumbnails[pictureKey] = image;
                }
                tile.Show(image);
            }
            if (loads == cancel) loads = null;
        }

        public void PictureChanged(PreviewSource source)
        {
            foreach (var tile in all.Where(t => t.Entry.Source is { } s && s.ContentPath.Equals(source.ContentPath, StringComparison.OrdinalIgnoreCase))) tile.Forget();
            if (window.currentPage == key) LoadPictures();
            if (SelectedEntry?.Source is { } shown && shown.ContentPath.Equals(source.ContentPath, StringComparison.OrdinalIgnoreCase)) ShowDetails();
        }

        public (int Shown, int Total, string Count) ViewForTest(string text, string? seriesFile)
        {
            filter.Text = text;
            if (seriesFile is not null) Ui.SelectValue(series, seriesFile);
            else series.SelectedIndex = 0;
            Refill();
            return (tiles.Items.Count, all.Count, count.Text);
        }

        public (string Title, string Facts) SelectForTest(string path)
        {
            tiles.SelectedItem = tiles.Items.OfType<BrowserTile>().FirstOrDefault(t => SamePath(t.Entry.Path, path));
            ShowDetails();
            var lines = facts.Children.OfType<TextBlock>().Select(t => t.Text).Chunk(2).Select(p => string.Join(": ", p));
            return (SelectedEntry is null ? "" : title.Text, string.Join("\n", lines));
        }

        public async Task<int> LoadPicturesForTest()
        {
            await LoadPicturesAsync();
            return tiles.Items.OfType<BrowserTile>().Count(t => t.HasPicture);
        }
    }
}
