using System.Diagnostics;
using System.Globalization;

namespace RFactor1VR;

// Replays tab: the replays rFactor saved in the install's replay folder (Replays.cs), with their
// track, series, cars and length read from each file's header; Keep gives an auto-named replay a
// name rFactor does not replace. Also the profile's replay options (ReplaySettings), which, like
// the Drive tab's race settings, go into the profile only when changed here and on launch.
internal sealed partial class MainForm
{
    private readonly TextBox replaysFilter = new() { Name = "ReplaysFilter", AccessibleName = "Filter replays", PlaceholderText = "Filter by name, track, series, car or driver" };
    private readonly Label replaysSummary = TextLabel("");
    private readonly ListView replaysList = SortableList("ReplaysList", ("Replay", 210), ("Track", 170), ("Series", 120), ("Car", 170), ("Cars", 45),
        ("Length", 65), ("Saved", 125), ("Size", 70));
    private readonly Button keepReplay = Button("Keep", "KeepReplay");
    private readonly Button renameReplay = Button("Rename…", "RenameReplay");
    private readonly Button deleteReplay = Button("Delete", "DeleteReplay");
    private readonly Button importReplay = Button("Import…", "ImportReplay");
    private readonly Button exportReplay = Button("Export…", "ExportReplay");
    private readonly Button showReplay = Button("Show in folder", "ShowReplay");
    private readonly Label leftoversText = TextLabel("");
    private readonly Button deleteLeftovers = Button("Delete leftovers", "DeleteReplayLeftovers");
    private FlowLayoutPanel? leftoversRow;
    private readonly Label replayTitle = TextLabel("Select a replay to see its cars.");
    private readonly ListView replayDrivers = SortableList("ReplayDrivers", ("Driver", 190), ("Car", 260), ("Skin", 170), ("File", 150));

    private readonly CheckBox replayRecord = Check("ReplayRecord", "Record replays");
    private readonly CheckBox replayEverySession = Check("ReplayEverySession", "Save the replay of each session");
    private readonly CheckBox replayHotlaps = Check("ReplayHotlaps", "Record hotlaps");
    private readonly ComboBox replayQuality = Combo("ReplayQuality");
    private readonly NumericUpDown replayPerTrack = Number("ReplayPerTrack", 1, 99);
    private readonly CheckBox replayCompress = Check("ReplayCompress", "Compress replays (smaller files, a little slower to save)");
    private readonly CheckBox replayPlayerDetail = Check("ReplayPlayerDetail", "Record your own car in more detail");
    private readonly NumericUpDown replayInstant = Number("ReplayInstant", 5, 120);
    private readonly CheckBox replayAutoPlay = Check("ReplayAutoPlay", "Play the replay when you return to the monitor");
    private ReplaySettings replayProfile = new(); // as the profile has them

    private List<ReplayFile> replays = [];
    private List<FileInfo> replayLeftovers = [];
    private int replaysUnreadable, replaysVersion;
    private string? replaysGame, replaysFolder, replayToSelect;

    private void BuildReplaysPage()
    {
        var page = Page(Tabs, "Replays");
        Section(page, "Saved replays");
        Field(page, "Filter", replaysFilter);
        page.Controls.Add(replaysSummary);
        replaysList.Height = 300;
        page.Controls.Add(replaysList);
        page.Controls.Add(Row(keepReplay, renameReplay, deleteReplay, importReplay, exportReplay, showReplay));
        leftoversRow = Row(leftoversText, deleteLeftovers);
        leftoversText.Margin = new Padding(0, 8, 10, 0);
        leftoversRow.Visible = false;
        page.Controls.Add(leftoversRow);
        page.Controls.Add(Hint("The replays rFactor saved in this install. Watch them in rFactor (Replay on its main menu). rFactor names its replays after the track " +
                               "(Toban Raceway Park 1, 2, …) and replaces the oldest of those once a track has as many as the profile keeps; Keep renames one " +
                               "after its date so it stays. Deleted replays go to the Recycle Bin."));

        Section(page, "Replay cars");
        page.Controls.Add(replayTitle);
        replayDrivers.Height = 220;
        replayDrivers.ShowItemToolTips = true;
        page.Controls.Add(replayDrivers);

        Section(page, "Recording");
        foreach (var (value, text) in ReplaySettings.QualityLabels.Select((t, i) => (i, t))) replayQuality.Items.Add(new Option(value.ToString(CultureInfo.InvariantCulture), text));
        page.Controls.Add(replayRecord);
        page.Controls.Add(replayEverySession);
        page.Controls.Add(replayHotlaps);
        Field(page, "Replay quality", replayQuality);
        Field(page, "Replays kept per track", replayPerTrack);
        Field(page, "Instant replay (seconds)", replayInstant);
        page.Controls.Add(replayPlayerDetail);
        page.Controls.Add(replayCompress);
        page.Controls.Add(replayAutoPlay);
        page.Controls.Add(Hint("rFactor's replay options of the profile chosen on the Drive tab. A higher quality records the other cars more often, which makes bigger " +
                               "files. What you change here is written into the profile when you launch, as rFactor's own Options would; the rest stays as rFactor has it."));
        BuildScreenshotsSection(page);

        replaysFilter.TextChanged += (_, _) => { if (!WindowClosing) FillReplays(); };
        replaysList.SelectedIndexChanged += (_, _) => { if (!WindowClosing) ShowReplay(); };
        replayRecord.CheckedChanged += (_, _) => { if (!WindowClosing) EnableReplayOptions(); };
        keepReplay.Click += (_, _) => _ = KeepReplay();
        renameReplay.Click += (_, _) => RenameReplay();
        deleteReplay.Click += (_, _) => _ = DeleteReplay();
        importReplay.Click += (_, _) => ImportReplays();
        exportReplay.Click += (_, _) => ExportReplay();
        deleteLeftovers.Click += (_, _) => _ = DeleteReplayLeftovers();
        showReplay.Click += (_, _) =>
        {
            var replay = SelectedReplay();
            if (replay is null && replaysFolder is null) return;
            try
            {
                var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                // A folder without its closing "\": Explorer opens Documents for a quoted one that ends in it.
                start.ArgumentList.Add(replay is not null ? "/select," + replay.Path : Path.TrimEndingDirectorySeparator(replaysFolder!));
                Process.Start(start)?.Dispose();
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { notice.Text = error.Message; }
        };
        // rFactor saves replays while it runs: read them again whenever the tab is opened.
        Tabs.SelectedIndexChanged += (_, _) => { if (!WindowClosing && Tabs.SelectedTab?.Text == "Replays") { LoadReplays(); LoadScreenshots(); } };
        EnableReplayButtons();
    }

    private void LoadReplays() => _ = LoadReplaysAsync();

    private Task LoadReplaysSelecting(string? path)
    {
        replayToSelect = path;
        return LoadReplaysAsync();
    }

    // Reads the install's replays off the window's thread (each header is decompressed).
    private async Task LoadReplaysAsync()
    {
        var version = ++replaysVersion;
        var game = SelectedInstall();
        var folder = game is null || Installations.Problem(game) is not null ? null : Replays.Folder(game);
        (List<ReplayFile> Replays, int Unreadable, List<FileInfo> Leftovers) loaded = ([], 0, []);
        if (folder is not null)
        {
            try { loaded = await Task.Run(() => Replays.Load(folder)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        if (WindowClosing || version != replaysVersion) return;
        replays = loaded.Replays;
        replaysUnreadable = loaded.Unreadable;
        replayLeftovers = loaded.Leftovers;
        replaysGame = folder is null ? null : game;
        replaysFolder = folder;
        FillReplays();
        replayToSelect = null;
    }

    private string ReplayTrackLabel(ReplayFile replay) => content?.ReplayTrack(replay.Scene)?.Label ?? Path.GetFileNameWithoutExtension(replay.Scene);
    private string ReplayCarLabel(string vehicle) => content?.ReplayCar(vehicle) ?? Path.GetFileNameWithoutExtension(vehicle);
    private bool ReplayAutoNamed(ReplayFile replay) => Replays.AutoNamed(replay.Name, content?.ReplayTrack(replay.Scene)?.TrackName);

    private void FillReplays()
    {
        var keep = replayToSelect ?? SelectedReplay()?.Path;
        var filter = replaysFilter.Text.Trim();
        var words = filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var rows = replays.Select(r => (Replay: r, Track: ReplayTrackLabel(r), Mod: content?.ReplayMod(r.Mod) ?? Path.GetFileNameWithoutExtension(r.Mod),
                Car: r.Focus is { } focus ? ReplayCarLabel(focus.Vehicle) : ""))
            .Where(row => words.All(word => new[] { row.Replay.Name, row.Track, row.Mod, row.Car }.Concat(row.Replay.Drivers.Where(d => !d.SafetyCar).Select(d => d.Name))
                .Any(f => f.Contains(word, StringComparison.CurrentCultureIgnoreCase))))
            .OrderByDescending(row => row.Replay.Modified).ToList();
        replaysList.BeginUpdate();
        try
        {
            replaysList.Items.Clear();
            foreach (var (replay, trackLabel, modLabel, carLabel) in rows)
            {
                var item = TimesRow(replay, (replay.Name, null), (trackLabel, null), (modLabel, null), (carLabel, null),
                    (replay.Cars.ToString(CultureInfo.CurrentCulture), replay.Cars),
                    (Replays.LengthText(replay.Length), replay.Length?.Ticks), (replay.Modified.ToLocalTime().ToString("g"), replay.Modified.Ticks),
                    (Replays.SizeText(replay.Size), replay.Size));
                if (ReplayAutoNamed(replay)) item.ToolTipText = "Named by rFactor: replaced once newer replays of this track come in. Keep renames it.";
                replaysList.Items.Add(item);
                if (keep is not null && replay.Path.Equals(keep, StringComparison.OrdinalIgnoreCase)) item.Selected = true;
            }
        }
        finally { replaysList.EndUpdate(); }
        replaysList.ShowItemToolTips = true;
        if (replaysList.SelectedItems.Count > 0) replaysList.SelectedItems[0].EnsureVisible();
        var total = replays.Sum(r => r.Size);
        var autoNamed = replays.Count(ReplayAutoNamed);
        replaysSummary.Text = replaysGame is null ? "Choose an rFactor folder on the Drive tab."
            : replays.Count == 0 ? $"No saved replays yet in {replaysFolder}."
            : (rows.Count == replays.Count ? $"{replays.Count} replay(s)" : $"{rows.Count} of {replays.Count} replay(s) shown") + $", {Replays.SizeText(total)}" +
              (autoNamed > 0 ? $"; {autoNamed} named by rFactor, which it replaces in time" : "") +
              (replaysUnreadable > 0 ? $"; {replaysUnreadable} file(s) could not be read" : "") + ".";
        var leftoverBytes = replayLeftovers.Sum(f => f.Length);
        leftoversText.Text = replayLeftovers.Count == 0 ? "" :
            $"{replayLeftovers.Count} unfinished recording(s) ({Replays.SizeText(leftoverBytes)}) that rFactor left behind when it did not close normally.";
        if (leftoversRow is not null && leftoversRow.Visible != replayLeftovers.Count > 0)
        {
            leftoversRow.Visible = replayLeftovers.Count > 0;
            leftoversRow.Parent?.PerformLayout();
        }
        if (SelectedReplay() is null) ShowReplay();
        EnableReplayButtons();
    }

    private ReplayFile? SelectedReplay() => !WindowClosing && replaysList.SelectedItems.Count > 0 ? replaysList.SelectedItems[0].Tag as ReplayFile : null;

    private void EnableReplayButtons()
    {
        if (WindowClosing) return;
        var replay = SelectedReplay();
        var running = supervisor is not null;
        importReplay.Enabled = replaysGame is not null;
        exportReplay.Enabled = replay is not null;
        showReplay.Enabled = replay is not null || replaysFolder is not null && Directory.Exists(replaysFolder);
        // rFactor may be writing a replay or playing one: leave renames and deletes until it has closed.
        renameReplay.Enabled = deleteReplay.Enabled = replay is not null && !running;
        keepReplay.Enabled = replay is not null && !running && ReplayAutoNamed(replay);
        deleteLeftovers.Enabled = !running && replayLeftovers.Count > 0;
    }

    private void ShowReplay()
    {
        var replay = SelectedReplay();
        replayDrivers.BeginUpdate();
        try
        {
            replayDrivers.Items.Clear();
            if (replay is null)
            {
                replayTitle.Text = "Select a replay to see its cars.";
                return;
            }
            var length = replay.Length is { } l ? $", {Replays.LengthText(l)} of session time" : "";
            var safetyCars = replay.Drivers.Count - replay.Cars;
            replayTitle.Text = $"{replay.Name}: {ReplayTrackLabel(replay)}, {replay.Cars} car(s){(safetyCars > 0 ? " and the safety car" : "")}{length}" +
                               $" ({Path.GetFileName(replay.Scene)}, {replay.Mod}{(replay.Compressed ? ", compressed" : "")}).";
            // The car it starts on first, the safety car last.
            foreach (var driver in replay.Drivers.OrderBy(d => d.Slot == replay.FocusSlot ? 0 : d.SafetyCar ? 2 : 1).ThenBy(d => d.Slot))
            {
                var item = TimesRow(driver, (driver.SafetyCar ? "Safety car" : driver.Name, null), (ReplayCarLabel(driver.Vehicle), null),
                    (Path.GetFileNameWithoutExtension(driver.Skin), null), (driver.Vehicle, null));
                if (driver.SafetyCar) item.ToolTipText = "rFactor's safety car. When the mod's own safety car is not one of the cars it allows, rFactor uses one of its race cars.";
                if (driver.Slot == replay.FocusSlot && replay.Cars > 1) item.Font = playerRowFont ??= new Font(replayDrivers.Font, FontStyle.Bold);
                replayDrivers.Items.Add(item);
            }
        }
        finally { replayDrivers.EndUpdate(); }
        EnableReplayButtons();
    }

    // ---- actions ----

    private Task KeepReplay()
    {
        if (SelectedReplay() is not { } replay || replaysFolder is null) return Task.CompletedTask;
        var name = Replays.KeepName(replay, content?.ReplayTrack(replay.Scene)?.TrackName, replaysFolder);
        return RenameReplay(replay, name, kept: true);
    }

    private void RenameReplay()
    {
        if (SelectedReplay() is not { } replay) return;
        using var prompt = new NamePrompt("Rename replay", $"New name for {replay.Name}:", replay.Name, Replays.NameLimit, "Rename");
        if (prompt.ShowDialog(this) != DialogResult.OK) return;
        _ = RenameReplay(replay, prompt.Value, kept: false);
    }

    private Task RenameReplay(ReplayFile replay, string name, bool kept)
    {
        if (Replays.NameProblem(name) is { } problem) { notice.Text = problem; return Task.CompletedTask; }
        try
        {
            var target = Replays.Rename(replay, name);
            notice.Text = kept ? $"Kept {replay.Name} as {name}: rFactor will not replace it." : $"Renamed {replay.Name} to {name}.";
            return LoadReplaysSelecting(target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { notice.Text = "The replay could not be renamed: " + error.Message; }
        return Task.CompletedTask;
    }

    // From the window, to the Recycle Bin after asking; self-tests delete for good, without asking.
    private Task DeleteReplay(bool confirm = true)
    {
        if (SelectedReplay() is not { } replay) return Task.CompletedTask;
        if (confirm && MessageBox.Show(this, $"Move the replay {replay.Name} ({Replays.SizeText(replay.Size)}) to the Recycle Bin?", "Delete replay",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return Task.CompletedTask;
        try
        {
            Replays.Delete(replay.Path, recycle: confirm);
            notice.Text = confirm ? $"Moved {replay.Name} to the Recycle Bin." : $"Deleted {replay.Name}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException) { notice.Text = "The replay could not be deleted: " + error.Message; }
        return LoadReplaysSelecting(null);
    }

    private Task DeleteReplayLeftovers(bool confirm = true)
    {
        if (replaysGame is not { } game || replayLeftovers.Count == 0) return Task.CompletedTask;
        if (Installations.IsRunning(game)) { notice.Text = "rFactor is running from this folder and may be recording: close it first."; return Task.CompletedTask; }
        var files = replayLeftovers.ToList();
        if (confirm && MessageBox.Show(this, $"Move {files.Count} unfinished recording(s) ({Replays.SizeText(files.Sum(f => f.Length))}) to the Recycle Bin? " +
                "rFactor cannot play them.", "Delete leftovers", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return Task.CompletedTask;
        var deleted = 0;
        try
        {
            foreach (var file in files)
            {
                Replays.Delete(file.FullName, recycle: confirm);
                deleted++;
            }
            notice.Text = $"Removed {deleted} unfinished recording(s).";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            notice.Text = $"Removed {deleted} unfinished recording(s); then: " + error.Message;
        }
        return LoadReplaysSelecting(SelectedReplay()?.Path);
    }

    private void ImportReplays()
    {
        if (replaysFolder is null) return;
        using var dialog = new OpenFileDialog { Title = "Import replays", Filter = "rFactor replays (*.vcr)|*.vcr", Multiselect = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _ = ImportReplays(dialog.FileNames, confirm: true);
    }

    private Task ImportReplays(IEnumerable<string> files, bool confirm)
    {
        if (replaysFolder is not { } folder) return Task.CompletedTask;
        var done = new List<string>();
        try
        {
            foreach (var file in files)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var replace = false;
                if (File.Exists(Replays.PathFor(folder, name)))
                {
                    if (!confirm) continue;
                    var answer = MessageBox.Show(this, $"There is already a replay called {name}. Replace it?", "Import replay", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (answer == DialogResult.Cancel) break;
                    if (answer == DialogResult.No) continue;
                    replace = true;
                }
                Replays.Import(file, folder, replace);
                done.Add(name);
            }
            notice.Text = done.Count == 0 ? "No replays were imported." : $"Imported {string.Join(", ", done)}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            notice.Text = (done.Count > 0 ? $"Imported {string.Join(", ", done)}; then: " : "The replay could not be imported: ") + error.Message;
        }
        return LoadReplaysSelecting(done.Count > 0 ? Replays.PathFor(folder, done[^1]) : null);
    }

    private void ExportReplay()
    {
        if (SelectedReplay() is not { } replay) return;
        using var dialog = new SaveFileDialog { Title = "Export replay", Filter = "rFactor replays (*.vcr)|*.vcr", FileName = Path.GetFileName(replay.Path), OverwritePrompt = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            Replays.Export(replay, dialog.FileName);
            notice.Text = $"Exported {replay.Name} to {dialog.FileName}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { notice.Text = "The replay could not be exported: " + error.Message; }
    }

    // ---- recording options ----

    private void LoadReplaySettings()
    {
        replayProfile = SelectedInstall() is { } game && Selected(profile) is { } driver
            ? ReplaySettings.FromPlayer(Installations.PlayerFilePath(game, driver)) : new ReplaySettings();
        var p = replayProfile;
        static void Box(CheckBox box, int? value) { box.Enabled = value is not null; box.Checked = value is 1; }
        static void Set(NumericUpDown box, int? value) { box.Enabled = value is not null; if (value is { } v) box.Value = Math.Clamp(v, (int)box.Minimum, (int)box.Maximum); }
        Box(replayRecord, p.Record);
        Box(replayEverySession, p.EverySession);
        Box(replayHotlaps, p.Hotlaps);
        replayQuality.Enabled = p.Quality is not null;
        if (p.Quality is not { } quality || !SelectValue(replayQuality, quality.ToString(CultureInfo.InvariantCulture))) replayQuality.SelectedIndex = -1;
        Set(replayPerTrack, p.PerTrack);
        Box(replayCompress, p.Compress);
        Box(replayPlayerDetail, p.PlayerDetail);
        Set(replayInstant, p.Instant);
        Box(replayAutoPlay, p.AutoPlay);
        EnableReplayOptions();
    }

    // With recording off, the rest has nothing to do (the boxes keep their values).
    private void EnableReplayOptions()
    {
        var p = replayProfile;
        var recording = p.Record is null || replayRecord.Checked;
        replayEverySession.Enabled = recording && p.EverySession is not null;
        replayHotlaps.Enabled = recording && p.Hotlaps is not null;
        replayQuality.Enabled = recording && p.Quality is not null;
        replayPerTrack.Enabled = recording && p.PerTrack is not null;
        replayCompress.Enabled = recording && p.Compress is not null;
        replayPlayerDetail.Enabled = recording && p.PlayerDetail is not null;
        replayAutoPlay.Enabled = recording && p.AutoPlay is not null;
    }

    private ReplaySettings CurrentReplaySettings()
    {
        var p = replayProfile;
        static int? Box(CheckBox box, int? profile) => profile is null ? null : box.Checked ? 1 : 0;
        static int? Number(NumericUpDown box, int? profile) => profile is null ? null : (int)box.Value;
        int? quality = p.Quality is null || !int.TryParse(Selected(replayQuality), out var q) ? null : q;
        return new ReplaySettings(Box(replayRecord, p.Record), Box(replayEverySession, p.EverySession), Box(replayHotlaps, p.Hotlaps), quality,
            Number(replayPerTrack, p.PerTrack), Box(replayCompress, p.Compress), Box(replayPlayerDetail, p.PlayerDetail), Number(replayInstant, p.Instant),
            Box(replayAutoPlay, p.AutoPlay));
    }

    // What a launch writes into the profile: the race settings, replay options and screenshot format changed here.
    private Dictionary<string, string> ProfileChanges()
    {
        var keys = RaceChanges();
        foreach (var (key, value) in CurrentReplaySettings().Changes(replayProfile)) keys[key] = value;
        foreach (var (key, value) in ScreenshotChanges()) keys[key] = value;
        return keys;
    }

    // Self-tests: the same paths as the buttons, without the dialogs.
    internal async Task<int> LoadReplaysForTest()
    {
        await LoadReplaysAsync();
        return replays.Count;
    }

    internal (int Shown, string Summary, string Leftovers) ReplaysViewForTest(string filter)
    {
        replaysFilter.Text = filter;
        FillReplays();
        return (replaysList.Items.Count, replaysSummary.Text, leftoversText.Text);
    }

    internal (int Cars, string Title, bool CanKeep) SelectReplayForTest(string name)
    {
        foreach (ListViewItem item in replaysList.Items)
            if (item.Tag is ReplayFile r && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { item.Selected = true; break; }
        ShowReplay();
        return (replayDrivers.Items.Count, replayTitle.Text, keepReplay.Enabled);
    }

    internal string? SelectedReplayRowForTest(int column) =>
        replaysList.SelectedItems.Count > 0 && column < replaysList.SelectedItems[0].SubItems.Count ? replaysList.SelectedItems[0].SubItems[column].Text : null;

    internal Task KeepReplayForTest() => KeepReplay();
    internal Task RenameReplayForTest(string name) => SelectedReplay() is { } r ? RenameReplay(r, name, kept: false) : Task.CompletedTask;
    internal Task DeleteReplayForTest() => DeleteReplay(confirm: false);
    internal Task ImportReplayForTest(string file) => ImportReplays([file], confirm: false);
    internal Dictionary<string, string> ProfileChangesForTest() => ProfileChanges();
}
