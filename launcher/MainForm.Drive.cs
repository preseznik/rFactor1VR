namespace RFactor1VR;

internal sealed partial class MainForm
{
    private DrivePreviewCard? driveCarCard, driveTrackCard;
    private SectionHeader? driveInstallSection;
    private ContextMenuStrip? drivePreviewMenu;
    private (string? Game, string? Car, string? Track) drivePreviewSelection;
    private int drivePreviewVersion;
    private readonly Button generatePreviews = Button("Generate missing car previews…", "GenerateMissingCarPreviews");
    private bool findingPreviews;
    private bool closeAfterPreview;
    private PreviewBatch? previewBatch;

    private CancellationTokenSource? previewScan;
    private string GenerationLabel => previewBatch is { Stop: true } || previewScan?.IsCancellationRequested == true
        ? "Cancelling…" : previewBatch is not null || findingPreviews ? "Cancel generation" : "Generate missing car previews…";

    private void BuildDrivePage()
    {
        var page = Page(Tabs, "Drive");
        engine.Items.AddRange([Modern.OpenRFactorPages.Original, Modern.OpenRFactorPages.Vulkan]);
        engine.SelectedIndex = 0;
        engine.SelectedIndexChanged += (_, _) => SwitchEngine(engine.SelectedIndex == 1);
        Field(page, "Engine", engine);
        foreach (var selector in new[] { car, track, mod, profile, install })
        {
            selector.Tag = "drive-selection";
            selector.DrawItem += DrawDriveSelection;
        }
        state.Margin = new Padding(0, 0, 0, 8);
        page.Controls.Add(state);
        driveCarCard = new DrivePreviewCard("Car", car, isTrack: false);
        driveTrackCard = new DrivePreviewCard("Track", track, isTrack: true);
        page.Controls.Add(new DriveColumns(driveCarCard, driveTrackCard, 650));
        // In a panel of its own: a row hidden while the window is created would move to the end of the page.
        var bestRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty };
        bestRow.Controls.Add(driveBest);
        bestRow.SizeChanged += (_, _) => driveBest.MaximumSize = new Size(Math.Max(1, bestRow.Width), 0);
        driveBest.Visible = false;
        page.Controls.Add(bestRow);
        BindCard(driveCarCard, car, false);
        BindCard(driveTrackCard, track, true);

        var modes = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty, Tag = "drive-surface" };
        foreach (var (value, text) in new[] { (StartModes.Practice, "Practice"), (StartModes.Race, "Race"), (StartModes.Menu, "Main menu") })
        {
            start.Items.Add(new Option(value, text));
            var mode = new RadioButton { Name = "Start-" + value, Text = text, AutoSize = true, Appearance = Appearance.Button,
                FlatStyle = FlatStyle.Flat, Tag = "drive-mode", Padding = new Padding(8, 2, 8, 2), Margin = new Padding(0, 0, 2, 0) };
            mode.CheckedChanged += (_, _) =>
            {
                LauncherAppearance.StyleDriveMode(mode);
                if (mode.Checked) SelectValue(start, value);
            };
            modes.Controls.Add(mode);
            start.SelectedIndexChanged += (_, _) => mode.Checked = Selected(start) == value;
        }
        var session = new VerticalStack { Tag = "drive-surface" };
        Field(session, "Session", modes);
        BindStartTime();
        Field(session, "Time of day", startClock);
        Field(session, "Preset", BuildPresetRow());
        var series = new VerticalStack { Tag = "drive-surface" };
        Field(series, "Series", mod);
        Field(series, "Time mode", timeMode);
        page.Controls.Add(new DriveColumns(session, series, 680) { Tag = "drive-surface", Padding = new Padding(11, 6, 11, 6) });
        start.Visible = false; // The radio buttons share the same saved startup choice.
        session.Controls[0].Controls.Add(start);

        page.Controls.Add(Row(generatePreviews));
        generatePreviews.Click += async (_, _) => await GenerateMissingPreviews();
        tips.SetToolTip(generatePreviews, "Captures only cars without artwork in this installation, across all series.");

        BuildRaceSection(page);

        driveInstallSection = Section(page, "Installation and profile");
        Field(page, "Game folder", install);
        page.Controls.Add(Row(addInstall, removeInstall, refreshContent));
        Field(page, "Profile", profile);
        var copyDrive = Button("Use Open-rFactor selection", "CopyOpenDrive");
        copyDrive.Click += (_, _) => CopyOpenDrive();
        page.Controls.Add(Row(copyDrive));
        page.Controls.Add(skipIntro);
        tips.SetToolTip(modes, "Practice starts alone on track. Race uses the profile’s quick-race opponents and laps.");
        tips.SetToolTip(profile, "The selected rFactor driver profile supplies its settings, controls and career.");

        install.SelectedIndexChanged += (_, _) => { if (!filling) InstallChanged(); };
        profile.SelectedIndexChanged += (_, _) => { if (!filling) { LoadRaceSettings(); RememberSelection(); } };
        mod.SelectedIndexChanged += (_, _) => { if (!filling) ModChanged(); };
        car.SelectedIndexChanged += (_, _) => { if (!filling) { CarChanged(); RememberSelection(); } };
        track.SelectedIndexChanged += (_, _) => { if (!filling) RememberSelection(); };
        addInstall.Click += (_, _) => AddInstall();
        removeInstall.Click += (_, _) => RemoveInstall();
    }

    private static void DrawDriveSelection(object? sender, DrawItemEventArgs e)
    {
        if (sender is not ComboBox list) return;
        var highlight = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
        var back = highlight ? SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(25, 70, 105) : list.BackColor;
        using var fill = new SolidBrush(back);
        e.Graphics.FillRectangle(fill, e.Bounds);
        if (e.Index >= 0)
        {
            var bounds = Rectangle.Inflate(e.Bounds, -LauncherAppearance.Px(list, 5), 0);
            var foreground = !list.Enabled ? SystemColors.GrayText
                : highlight && SystemInformation.HighContrast ? SystemColors.HighlightText : list.ForeColor;
            TextRenderer.DrawText(e.Graphics, list.GetItemText(list.Items[e.Index]), list.Font, bounds, foreground,
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
        }
        if (list.Focused) e.DrawFocusRectangle();
    }

    private void BindCard(DrivePreviewCard card, ComboBox box, bool isTrack)
    {
        card.Browse.Click += (_, _) =>
        {
            using var picker = new DriveContentPicker(isTrack ? "tracks" : "cars", box.Items.OfType<Option>().ToArray(), Selected(box),
                value => content?.SearchText(value, isTrack) ?? "", isTrack);
            if (picker.ShowDialog(this) == DialogResult.OK && picker.Selection is { } path) SelectValue(box, path);
        };
        card.Rating.Rated += (_, _) =>
        {
            if (Selected(box) is not { } value) return;
            try { Ratings.Set(value, isTrack, card.Rating.Value); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { notice.Text = "The rating could not be saved. " + error.Message; }
        };
        tips.SetToolTip(card.Browse, isTrack ? "Find a track by its name, venue, location or layout." : "Find a car by its name, team, driver, number or class.");
        card.PreviewMenu.Click += (_, _) => ShowPreviewMenu(card, box, isTrack);
        if (!isTrack) card.CaptureButton.Click += (_, _) => CaptureSelectedCar();
    }

    private void ShowPreviewMenu(DrivePreviewCard card, ComboBox box, bool isTrack)
    {
        if (SelectedInstall() is not { } game || content?.Preview(Selected(box), isTrack) is not { } source) return;
        drivePreviewMenu?.Dispose();
        var menu = drivePreviewMenu = new ContextMenuStrip();
        if (!isTrack)
        {
            var capture = menu.Items.Add("Capture from rFactor showroom", null, (_, _) => CaptureSelectedCar());
            capture.Enabled = launchDesktop.Enabled;
            capture.ToolTipText = "Opens rFactor for the selected car, saves its preview, then closes the showroom.";
        }
        menu.Items.Add("Choose preview image…", null, (_, _) =>
        {
            using var dialog = new OpenFileDialog { Title = "Choose a " + (isTrack ? "track" : "car") + " preview",
                Filter = "Preview images|*.png;*.jpg;*.jpeg;*.bmp;*.tga", CheckFileExists = true };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try { source.Import(game, dialog.FileName); RefreshDrivePreviews(true); }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.ExternalException)
            { notice.Text = "The preview could not be saved. " + error.Message; }
        });
        if (File.Exists(source.OverridePath(game))) menu.Items.Add("Use installed preview", null, (_, _) =>
        {
            try { File.Delete(source.OverridePath(game)); RefreshDrivePreviews(true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { notice.Text = error.Message; }
        });
        menu.Show(card.PreviewMenu, new Point(0, card.PreviewMenu.Height));
    }

    private void CaptureSelectedCar()
    {
        if (car.SelectedItem is Option selected && content?.Preview(selected.Value, false) is { } source)
            BeginPreviewBatch([new PreviewCar(selected.Value, selected.Label, source)], false);
    }

    private async Task GenerateMissingPreviews()
    {
        if (previewBatch is not null || findingPreviews) { StopPreviewBatch(); return; }
        if (!generatePreviews.Enabled || SelectedInstall() is not { } game || content is not { } catalog) return;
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
            if (!IsDisposed) notice.Text = "Could not check installed previews. " + error.Message;
            return;
        }
        finally
        {
            previewScan = null;
            findingPreviews = false;
            if (!IsDisposed) EnableActions();
        }
        if (IsDisposed || SelectedInstall() != game) return;
        if (missing.Length == 0) { notice.Text = "Every drivable car in this installation has a preview."; return; }
        if (MessageBox.Show(this, $"Generate previews for {missing.Length} cars? rFactor runs in the background once per car. " +
            "You can cancel at any time and resume later.", "Generate missing car previews",
            MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK)
            BeginPreviewBatch(missing, true);
        else notice.Text = $"{missing.Length} cars are missing previews.";
    }

    private void BeginPreviewBatch(PreviewCar[] cars, bool missingOnly)
    {
        if (!launchDesktop.Enabled || SelectedInstall() is not { } game || content is not { } catalog ||
            Selected(profile) is not { } driver || Selected(track) is not { } layout) return;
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
                if (Selected(car) == entry.Path) RefreshDrivePreviews(true);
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
        if (closeAfterPreview) BeginInvoke(Close);
    }

    private async void RefreshDrivePreviews(bool force = false)
    {
        if (driveCarCard is not { } carCard || driveTrackCard is not { } trackCard) return;
        carCard.Browse.Enabled = car.Items.Count > 0;
        trackCard.Browse.Enabled = track.Items.Count > 0;
        carCard.PreviewMenu.Enabled = car.SelectedItem is not null;
        trackCard.PreviewMenu.Enabled = track.SelectedItem is not null;
        var selection = (Game: SelectedInstall(), Car: Selected(car), Track: Selected(track));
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
        Image? Load(PreviewSource? source)
        {
            try { return source?.Load(game); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }
        var previews = await Task.WhenAll(Task.Run(() => Load(carSource)), Task.Run(() => Load(trackSource)));
        if (version != drivePreviewVersion || IsDisposed)
        {
            foreach (var preview in previews) preview?.Dispose();
            return;
        }
        carCard.ShowPreview(previews[0], carSource is null ? "Select a car" : "No car preview", carSource is not null);
        trackCard.ShowPreview(previews[1], trackSource is null ? "Select a track" : "No track preview. Add one from ⋯.");
    }
}
