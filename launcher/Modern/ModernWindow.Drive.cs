namespace RFactor1VR.Modern;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Drive -> Quick drive: the car and the track as large pictures (from the content, or captured in the
// showroom: ContentPreviews.cs), the session, series and preset, the race settings, and the install and
// profile. Change… opens the Cars or Tracks page to pick by picture; the lists below the pictures pick
// by name, and the find box beside each list picks from what its words match (DriveSearch). As the
// Classic Drive tab (MainForm.Drive.cs), with the same preview batch.
internal sealed partial class ModernWindow
{
    private DriveCard? driveCarCard, driveTrackCard;
    private SectionHeading? driveInstallSection;
    private (string? Game, string? Car, string? Track) drivePreviewSelection;
    private int drivePreviewVersion;
    private readonly TextButton generatePreviews = Ui.Button("Generate missing car previews…", "GenerateMissingCarPreviews");
    private TextButton captureCar = new();
    private bool findingPreviews;
    private bool closeAfterPreview;
    private PreviewBatch? previewBatch;

    private CancellationTokenSource? previewScan;
    private string GenerationLabel => previewBatch is { Stop: true } || previewScan?.IsCancellationRequested == true
        ? "Cancelling…" : previewBatch is not null || findingPreviews ? "Cancel generation" : "Generate missing car previews…";

    private void BuildDrivePage()
    {
        var page = Page("Drive", "Drive", "Quick drive", 1400);
        engine.ItemsSource = new[] { OpenRFactorPages.Original, OpenRFactorPages.Vulkan };
        engine.SelectedIndex = 0;
        engine.SelectionChanged += (_, _) => SwitchEngine(engine.SelectedIndex == 1);
        Field(page, "Engine", engine);
        driveCarCard = new DriveCard("Car", car, isTrack: false, keepTop: true);
        driveTrackCard = new DriveCard("Track", track, isTrack: true);
        captureCar = driveCarCard.CaptureButton;
        page.Add(new Columns(driveCarCard, driveTrackCard, 760) { Margin = new Thickness(0, 10, 0, 4) });
        page.Add(driveBest);
        Ui.Shown(driveBest, false);
        BindCard(driveCarCard, car, false);
        BindCard(driveTrackCard, track, true);

        var modes = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (value, text) in new[] { (StartModes.Practice, "Practice"), (StartModes.Race, "Race"), (StartModes.Menu, "Main menu") })
        {
            start.Items.Add(new Option(value, text));
            var mode = new RadioButton { Content = Ui.Text(text), GroupName = "StartMode" }.Named("Start-" + value);
            mode.SetResourceReference(StyleProperty, "Segment");
            mode.Checked += (_, _) => Ui.SelectValue(start, value);
            modes.Children.Add(mode);
            start.SelectionChanged += (_, _) => mode.IsChecked = Ui.Selected(start) == value;
        }
        Ui.Tip(modes, "Practice starts alone on track. Race uses the profile’s quick-race opponents and laps.");
        var session = new PageStack();
        Field(session, "Session", modes);
        BindStartTime();
        Field(session, "Time of day", startClock);
        Field(session, "Preset", BuildPresetRow());
        var series = new PageStack();
        Field(series, "Series", mod);
        Field(series, "Time mode", timeMode);
        series.Add(Ui.Row(generatePreviews));
        page.Add(Ui.Card(new Columns(session, series, 980, 0.52, 26), new Thickness(16, 10, 16, 6)));
        generatePreviews.Click += async (_, _) => await GenerateMissingPreviews();
        Ui.Tip(generatePreviews, "Captures only cars without artwork in this installation, across all series.");

        BuildRaceSection(page);

        driveInstallSection = Section(page, "Installation and profile");
        Field(page, "Game folder", install);
        page.Add(Ui.Row(addInstall, removeInstall));
        Field(page, "Profile", profile);
        var copyDrive = Ui.Button("Use Open-rFactor selection", "CopyOpenDrive");
        copyDrive.Click += (_, _) => CopyOpenDrive();
        page.Add(Ui.Row(copyDrive));
        page.Add(skipIntro);
        Ui.Tip(profile, "The selected rFactor driver profile supplies its settings, controls and career.");

        install.SelectionChanged += (_, _) => { if (!filling) InstallChanged(); };
        profile.SelectionChanged += (_, _) => { if (!filling) { LoadRaceSettings(); RememberSelection(); } };
        mod.SelectionChanged += (_, _) => { if (!filling) ModChanged(); };
        car.SelectionChanged += (_, _) => { if (!filling) { CarChanged(); RememberSelection(); } };
        track.SelectionChanged += (_, _) => { if (!filling) RememberSelection(); };
        addInstall.Click += (_, _) => AddInstall();
        removeInstall.Click += (_, _) => RemoveInstall();
    }

    private void BindCard(DriveCard card, ComboBox box, bool isTrack)
    {
        card.SearchText = value => content?.SearchText(value, isTrack) ?? "";
        card.Rating.Rated += (_, _) => { if (Ui.Selected(box) is { } value) RatingChanged(value, isTrack, card.Rating.Value); };
        card.Browse.Click += (_, _) => ShowPage(isTrack ? "Tracks" : "Cars");
        card.PreviewMenu.Click += (_, _) => ShowPreviewMenu(card, box, isTrack);
        if (!isTrack) card.CaptureButton.Click += (_, _) => CaptureSelectedCar();
    }

    private void ShowPreviewMenu(DriveCard card, ComboBox box, bool isTrack)
    {
        if (SelectedInstall() is not { } game || content?.Preview(Ui.Selected(box), isTrack) is not { } source) return;
        var menu = new ContextMenu { PlacementTarget = card.PreviewMenu, Placement = PlacementMode.Bottom };
        MenuItem Item(string text, Action action, bool enabled = true, string? tip = null)
        {
            var item = new MenuItem { Header = Ui.Text(text), IsEnabled = enabled, ToolTip = tip };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
        if (!isTrack)
            Item("Capture from rFactor showroom", CaptureSelectedCar, launchDesktop.IsEnabled, "Opens rFactor for the selected car, saves its preview, then closes the showroom.");
        Item("Choose preview image…", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose a " + (isTrack ? "track" : "car") + " preview",
                Filter = "Preview images|*.png;*.jpg;*.jpeg;*.bmp;*.tga", CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return;
            try { source.Import(game, dialog.FileName); PreviewsChanged(source); }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.ExternalException)
            { notice.Text = "The preview could not be saved. " + error.Message; }
        });
        if (File.Exists(source.OverridePath(game))) Item("Use installed preview", () =>
        {
            try { File.Delete(source.OverridePath(game)); PreviewsChanged(source); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { notice.Text = error.Message; }
        });
        menu.IsOpen = true;
    }

    // A preview was imported, captured or removed: the cards and the browsers show it.
    private void PreviewsChanged(PreviewSource source)
    {
        ForgetPicture(source);
        if (!OpenSelected) RefreshDrivePreviews(true);
    }

    private void CaptureSelectedCar()
    {
        if (car.SelectedItem is Option selected && content?.Preview(selected.Value, false) is { } source)
            BeginPreviewBatch([new PreviewCar(selected.Value, selected.Label, source)], false);
    }

    private async Task GenerateMissingPreviews()
    {
        if (previewBatch is not null || findingPreviews) { StopPreviewBatch(); return; }
        if (!generatePreviews.IsEnabled || SelectedInstall() is not { } game || content is not { } catalog) return;
        using var scan = previewScan = new CancellationTokenSource();
        findingPreviews = true;
        EnableActions();
        notice.Text = "Checking installed car previews…";
        PreviewCar[] missing;
        try
        {
            missing = await Task.Run(() => PreviewBatch.Missing(catalog, game, scan.Token));
            scan.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (!closed) notice.Text = "Could not check installed previews. " + error.Message;
            return;
        }
        finally
        {
            previewScan = null;
            findingPreviews = false;
            if (!closed) EnableActions();
        }
        if (closed || SelectedInstall() != game) return;
        if (missing.Length == 0) { notice.Text = "Every drivable car in this installation has a preview."; return; }
        if (ModernDialog.Confirm(this, $"Generate previews for {missing.Length} cars? rFactor runs in the background once per car. " +
            "You can cancel at any time and resume later.", "Generate missing car previews"))
            BeginPreviewBatch(missing, true);
        else notice.Text = $"{missing.Length} cars are missing previews.";
    }

    private void BeginPreviewBatch(PreviewCar[] cars, bool missingOnly)
    {
        if (!launchDesktop.IsEnabled || SelectedInstall() is not { } game || content is not { } catalog ||
            Ui.Selected(profile) is not { } driver || Ui.Selected(track) is not { } layout) return;
        previewBatch = new PreviewBatch(game, driver, layout, catalog,
            CurrentChoices() with { Start = StartModes.Menu, SkipIntro = true }, cars, missingOnly);
        StartNextPreview();
    }

    private void StartNextPreview()
    {
        if (previewBatch is not { } batch) return;
        try
        {
            while (!batch.Stop && batch.Index < batch.Cars.Length)
            {
                var entry = batch.Cars[batch.Index];
                if (batch.MissingOnly && entry.Source.HasPreview(batch.Game))
                {
                    batch.Skipped++;
                    batch.Index++;
                    continue;
                }
                // Stock showroom with the correct asset folders even when the series has custom menus.
                var request = LaunchPlan.Request(batch.Game, batch.Profile, false, batch.Content, DriveContent.QuickDrive,
                    entry.Path, batch.Track, batch.Choices, [], new Dictionary<string, string> { ["RF1VR_SHOWROOM_PREVIEW"] = "1" }, controls)
                    with { Driving = null, PadRumble = 0 };
                batch.Started = DateTime.UtcNow;
                StartSession(batch.Prepare(request));
                notice.Text = batch.Progress;
                EnableActions();
                return;
            }
            FinishPreviewBatch();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            FinishPreviewBatch(error.Message);
        }
    }

    private void CompletePreview(SessionStatus? status, int exitCode)
    {
        var batch = previewBatch!;
        if (status is not { LogFolder: { } log } || status.UpdatedUtc < batch.Started || exitCode != 0 || status.State != SessionStatus.Finished)
        {
            FinishPreviewBatch(status is not null && status.UpdatedUtc >= batch.Started
                ? status.Message : "The showroom session ended before reporting its result.");
            return;
        }
        if (batch.Stop) { FinishPreviewBatch(); return; }
        var entry = batch.Cars[batch.Index];
        var frame = Path.Combine(log, GameSession.ShowroomFrame);
        try
        {
            if (!File.Exists(frame)) batch.Failures.Add(entry.Label + " · no showroom image");
            else if (batch.MissingOnly && entry.Source.HasPreview(batch.Game)) batch.Skipped++;
            else
            {
                entry.Source.Import(batch.Game, frame, showroom: true, replace: !batch.MissingOnly);
                batch.Saved++;
                ForgetPicture(entry.Source);
                if (Ui.Selected(car) == entry.Path) RefreshDrivePreviews(true);
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.ExternalException)
        {
            batch.Failures.Add(entry.Label + " · " + error.Message);
        }
        batch.Index++;
        StartNextPreview();
    }

    private void StopPreviewBatch()
    {
        if (previewScan is not null)
        {
            previewScan.Cancel();
            notice.Text = "Preview scan cancelled.";
            EnableActions();
            return;
        }
        if (previewBatch is not { } batch) return;
        batch.Cancel();
        notice.Text = batch.Progress;
        EnableActions();
    }

    private void FinishPreviewBatch(string? error = null)
    {
        var batch = previewBatch!;
        previewBatch = null;
        var cancelled = batch.Stop;
        batch.Dispose();
        if (cancelled && error is null) notice.Text = $"Generation cancelled. Saved {batch.Saved} preview(s).";
        else if (!batch.MissingOnly)
            notice.Text = error ?? (batch.Saved > 0 ? "Car preview saved." :
                batch.Failures.FirstOrDefault() ?? "No showroom preview was captured.");
        else
        {
            var result = $"Saved {batch.Saved} of {batch.Cars.Length} missing car previews.";
            if (batch.Skipped > 0) result += $" {batch.Skipped} already had artwork.";
            if (batch.Failures.Count > 0) result += $" {batch.Failures.Count} failed. First failure: {batch.Failures[0]}";
            notice.Text = error is not null ? result + " " + error : result;
        }
        EnableActions();
        if (closeAfterPreview) Dispatcher.BeginInvoke(Close);
    }

    private async void RefreshDrivePreviews(bool force = false)
    {
        if (driveCarCard is not { } carCard || driveTrackCard is not { } trackCard) return;
        carCard.Browse.IsEnabled = car.Items.Count > 0;
        trackCard.Browse.IsEnabled = track.Items.Count > 0;
        carCard.PreviewMenu.IsEnabled = car.SelectedItem is not null;
        trackCard.PreviewMenu.IsEnabled = track.SelectedItem is not null;
        carCard.ShowName();
        trackCard.ShowName();
        var selection = (Game: SelectedInstall(), Car: Ui.Selected(car), Track: Ui.Selected(track));
        if (!force && drivePreviewSelection == selection) return;
        var previous = drivePreviewSelection;
        drivePreviewSelection = selection;
        var version = ++drivePreviewVersion;
        var carSource = content?.Preview(selection.Car, false);
        var trackSource = content?.Preview(selection.Track, true);
        if (force || selection.Game != previous.Game || selection.Car != previous.Car)
            carCard.ShowPreview(null, carSource is null ? "Select a car" : "Loading car preview…");
        if (force || selection.Game != previous.Game || selection.Track != previous.Track)
            trackCard.ShowPreview(null, trackSource is null ? "Select a track" : "Loading track preview…");
        if (selection.Game is not { } game) return;
        BitmapSource? Load(PreviewSource? source)
        {
            try
            {
                using var image = source?.Load(game);
                return Pictures.From(image, 1280);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return null; }
        }
        var previews = await Task.WhenAll(Task.Run(() => Load(carSource)), Task.Run(() => Load(trackSource)));
        if (version != drivePreviewVersion || closed) return;
        carCard.ShowPreview(previews[0], carSource is null ? "Select a car" : "No car preview", carSource is not null);
        trackCard.ShowPreview(previews[1], trackSource is null ? "Select a track" : "No track preview. Add one from ⋯.");
    }

    // Self-tests: what a card shows.
    internal DriveCard? DriveCardControlForTest(bool isTrack) => isTrack ? driveTrackCard : driveCarCard;

    internal (bool Picture, string Name, string Empty) DriveCardForTest(bool isTrack) =>
        (isTrack ? driveTrackCard : driveCarCard) is { } card ? (card.HasPicture, card.NameText, card.EmptyText) : (false, "", "");
}

// A Quick drive picture card: the car or track picture filling the card, its name over the bottom,
// with Change… (the picture browser), ⋯ (preview options) and the list to pick by name below.
internal sealed class DriveCard : Border
{
    private readonly Image picture = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly TextBlock name = new();
    private readonly Grid frame = new() { ClipToBounds = true };
    private readonly ComboBox selector;
    private readonly TextBox find = new();
    private readonly ComboBox ratingFilter = new() { Width = 128, ItemsSource = Ratings.Filters, SelectedIndex = 0 };
    private readonly ComboBox ratedOptions = new();
    private readonly TextBlock ratingHint = new() { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(22, 10, 40, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ListBox matches = new() { MaxHeight = 340, Focusable = false };
    private readonly Popup results = new() { StaysOpen = false, Placement = PlacementMode.Bottom, AllowsTransparency = true };
    private readonly DockPanel bottom = new();
    private readonly bool isTrack;
    public RatingDots Rating { get; } = new(15, editable: true);
    public Func<string, string>? SearchText { get; set; }
    public TextBox Find => find;
    public ListBox Matches => matches;
    public bool MatchesShown => results.IsOpen;
    internal FrameworkElement FindRow => bottom;
    public TextButton Browse { get; }
    public TextButton PreviewMenu { get; }
    public TextButton CaptureButton { get; }

    public DriveCard(string title, ComboBox selector, bool isTrack, bool keepTop = false)
    {
        this.selector = selector;
        this.isTrack = isTrack;
        this.Named(Ui.Id(selector) + "Card");
        // A car picture is cut at the bottom when the card is wider than the picture: under the car is
        // only the showroom floor, which the name covers anyway.
        if (keepTop) picture.VerticalAlignment = VerticalAlignment.Top;
        Shapes.Card(this);
        SetResourceReference(BackgroundProperty, "Panel");
        Margin = new Thickness(0, 0, 0, 8);
        picture.Named(Ui.Id(selector) + "Preview");
        System.Windows.Automation.AutomationProperties.SetName(picture, title + " preview");
        empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        CaptureButton = Ui.Button("Capture car preview", Ui.Id(selector) + "CapturePreview");
        CaptureButton.HorizontalAlignment = HorizontalAlignment.Center;
        CaptureButton.Visibility = Visibility.Collapsed;
        var emptyStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        emptyStack.Children.Add(empty);
        emptyStack.Children.Add(CaptureButton);
        CaptureButton.Margin = new Thickness(0, 12, 0, 0);

        var shade = new Border { VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(16, 26, 16, 12), IsHitTestVisible = false };
        shade.SetResourceReference(Border.BackgroundProperty, "CaptionShade");
        var caption = new StackPanel();
        var overline = new TextBlock { Text = title.ToUpperInvariant() };
        overline.SetResourceReference(StyleProperty, "Overline");
        name.SetResourceReference(StyleProperty, "CardTitle");
        caption.Children.Add(overline);
        caption.Children.Add(name);
        caption.Margin = new Thickness(0, 0, Rating.Width + 18, 0); // the rating sits beside the name
        shade.Child = caption;
        Rating.Named(Ui.Id(selector) + "Rating");
        // On a backing of its own, so its circles read on any picture.
        var ratingBack = new Border { Padding = new Thickness(7, 5, 7, 5), Margin = new Thickness(0, 0, 10, 12), Child = Rating,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        ratingBack.SetResourceReference(Border.CornerRadiusProperty, "Radius");
        ratingBack.SetResourceReference(Border.BackgroundProperty, "PictureShade");
        ratingBack.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Visibility)) { Source = Rating });
        System.Windows.Automation.AutomationProperties.SetName(Rating, "Your rating of this " + title.ToLowerInvariant());

        Browse = Ui.Button("Change…", Ui.Id(selector) + "Browse");
        System.Windows.Automation.AutomationProperties.SetName(Browse, "Browse " + title.ToLowerInvariant() + "s");
        PreviewMenu = Ui.Button("⋯", Ui.Id(selector) + "PreviewMenu");
        System.Windows.Automation.AutomationProperties.SetName(PreviewMenu, title + " preview options");
        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 10, 0) };
        Browse.Margin = new Thickness(0, 0, 6, 0);
        tools.Children.Add(Browse);
        tools.Children.Add(PreviewMenu);

        var canvas = new Border();
        canvas.SetResourceReference(Border.CornerRadiusProperty, "RadiusCardTop");
        canvas.SetResourceReference(Border.BackgroundProperty, "Base");
        frame.Children.Add(canvas);
        frame.Children.Add(picture);
        frame.Children.Add(emptyStack);
        frame.Children.Add(shade);
        frame.Children.Add(ratingBack);
        frame.Children.Add(tools);
        frame.SizeChanged += (_, e) => { if (e.WidthChanged) frame.Height = Math.Clamp(e.NewSize.Width * 0.5, 150, 390); };
        frame.Height = 260;

        ratedOptions.Margin = selector.Margin = new Thickness(12, 10, 12, 0);
        System.Windows.Automation.AutomationProperties.SetName(selector, title);
        BuildFind(title.ToLowerInvariant());
        selector.SelectionChanged += (_, _) => ShowRating();
        ShowRating();
        var layout = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        layout.Children.Add(bottom);
        layout.Children.Add(frame);
        Child = layout;
    }

    // The find box: what its words match in the list drops down under the row (Up and Down move,
    // Enter or a click picks, Esc clears); the list keeps everything, so its selection only changes
    // when the player picks.
    private void BuildFind(string noun)
    {
        find.Named(Ui.Id(selector) + "Find");
        find.Tag = $"Find a {noun} or #tag…";
        find.Margin = new Thickness(12, 8, 8, 12);
        ratingFilter.Margin = new Thickness(0, 8, 12, 12);
        ratingFilter.Named(Ui.Id(selector) + "RatingFilter");
        ratedOptions.Named(Ui.Id(selector) + "RatedOptions");
        System.Windows.Automation.AutomationProperties.SetName(ratingFilter, $"Filter by exact {noun} rating");
        System.Windows.Automation.AutomationProperties.SetName(ratedOptions, $"Matching {noun}s");
        ratingFilter.SelectionChanged += (_, _) =>
        {
            FilterRatings();
            if (find.Text.Length > 0) ShowMatches();
        };
        ratedOptions.SelectionChanged += (_, _) =>
        {
            if (ratedOptions.SelectedItem is Option item && !ReferenceEquals(selector.SelectedItem, item)) Pick(item);
        };
        FilterRatings();
        System.Windows.Automation.AutomationProperties.SetName(find, $"Find a {noun}");
        Ui.Tip(find, noun == "car" ? "Type part of a car's name, team, driver, number or class." : "Type part of a track's name, venue, location or layout.");
        matches.Named(Ui.Id(selector) + "Matches");
        matches.SetResourceReference(BackgroundProperty, "PanelHigh");
        results.Child = matches;
        results.PlacementTarget = bottom;
        var search = new DockPanel();
        DockPanel.SetDock(ratingFilter, Dock.Right);
        search.Children.Add(ratingFilter);
        search.Children.Add(find);
        DockPanel.SetDock(search, Dock.Bottom);
        bottom.Children.Add(search);
        bottom.Children.Add(results); // in the card's tree: the window's styles reach the list
        var choices = new Grid();
        choices.Children.Add(selector);
        choices.Children.Add(ratedOptions);
        ratingHint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        choices.Children.Add(ratingHint);
        bottom.Children.Add(choices);
        find.TextChanged += (_, _) => ShowMatches();
        find.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up && results.IsOpen && matches.Items.Count > 0 && matches.Items[0] is Option)
            {
                matches.SelectedIndex = Math.Clamp(matches.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, matches.Items.Count - 1);
                matches.ScrollIntoView(matches.SelectedItem);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && results.IsOpen) { Pick(matches.SelectedItem as Option); e.Handled = true; }
            else if (e.Key == Key.Escape && find.Text.Length > 0) { find.Text = ""; e.Handled = true; }
        };
        find.GotKeyboardFocus += (_, _) => { if (find.Text.Length > 0) ShowMatches(); };
        matches.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(matches, e.OriginalSource as DependencyObject) is ListBoxItem { Content: Option option }) Pick(option);
        };
    }

    // Filtering must not change the active car/track, its dependent lists or the saved drive.
    // Show a filtered list until the user picks an entry, keeping the source selection intact.
    private void FilterRatings()
    {
        var filtering = ratingFilter.SelectedIndex > 0;
        Ui.Shown(selector, !filtering);
        Ui.Shown(ratedOptions, filtering);
        Ui.Shown(ratingHint, false);
        if (!filtering) { ratedOptions.ItemsSource = null; return; }
        var include = Ratings.Filter(ratingFilter.SelectedIndex, isTrack);
        var items = selector.Items.OfType<Option>().Where(o => include(o.Value)).ToList();
        ratedOptions.ItemsSource = items;
        ratedOptions.SelectedItem = items.FirstOrDefault(o => ReferenceEquals(o, selector.SelectedItem));
        ratedOptions.IsEnabled = items.Count > 0;
        ratingHint.Text = items.Count == 0 ? "Nothing matches this rating" : $"Choose from {items.Count} matches";
        Ui.Shown(ratingHint, ratedOptions.SelectedItem is null);
    }

    private void ShowMatches()
    {
        var options = ratingFilter.SelectedIndex > 0 ? ratedOptions : selector;
        var found = DriveSearch.Find(options.Items.OfType<Option>(), find.Text, SearchText);
        matches.Items.Clear();
        if (DriveSearch.Words(find.Text).Length == 0) { results.IsOpen = false; return; }
        foreach (var option in found) matches.Items.Add(option);
        if (found.Count == 0) matches.Items.Add(new ListBoxItem { Content = Ui.Text("Nothing matches"), IsEnabled = false });
        else matches.SelectedItem = found.FirstOrDefault(o => ReferenceEquals(o, selector.SelectedItem)) ?? found[0];
        results.Width = Math.Max(bottom.ActualWidth - 24, 260);
        results.HorizontalOffset = 12;
        results.IsOpen = true;
        if (matches.SelectedItem is { } shown) matches.ScrollIntoView(shown);
    }

    // Selects the option in the list (its SelectionChanged does the rest) and empties the find box.
    public void Pick(Option? option)
    {
        if (option is null) return;
        selector.SelectedItem = option;
        find.Text = "";
        results.IsOpen = false;
    }

    public bool HasPicture => picture.Source is not null;
    public string NameText => name.Text;
    public string EmptyText => empty.Text;

    public void ShowName() => name.Text = (selector.SelectedItem as Option)?.Label ?? "";

    // The selected car's or track's rating (none shown without a selection).
    public void ShowRating()
    {
        if (ratingFilter.SelectedIndex > 0) FilterRatings();
        var value = (selector.SelectedItem as Option)?.Value;
        Rating.Value = Ratings.Get(value, isTrack);
        Rating.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
    }

    public void ShowPreview(ImageSource? next, string fallback, bool canCapture = false)
    {
        picture.Source = next;
        empty.Text = fallback;
        empty.Visibility = next is null ? Visibility.Visible : Visibility.Collapsed;
        CaptureButton.Visibility = next is null && canCapture ? Visibility.Visible : Visibility.Collapsed;
        ShowName();
    }
}
