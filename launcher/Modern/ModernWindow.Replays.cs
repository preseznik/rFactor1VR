namespace RFactor1VR.Modern;

using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

// Media -> Replays (as the Classic Replays tab, MainForm.Replays.cs): the replays rFactor saved in the
// install's replay folder (Replays.cs), with their track, series, cars and length read from each file's
// header; Keep gives an auto-named replay a name rFactor does not replace. Also the profile's replay
// options (ReplaySettings), which go into the profile only when changed here and on launch.
internal sealed partial class ModernWindow
{
    private readonly TextBox replaysFilter = new TextBox { Tag = "Filter by name, track, series, car or driver", MaxWidth = 520 }.Named("ReplaysFilter");
    private readonly TextBlock replaysSummary = Ui.TextLabel("");
    private readonly SortableList replaysList = new("ReplaysList", ("Replay", 210), ("Track", 170), ("Series", 120), ("Car", 170), ("Cars", 50),
        ("Length", 70), ("Saved", 130), ("Size", 75));
    private readonly TextButton keepReplay = Ui.Button("Keep", "KeepReplay");
    private readonly TextButton renameReplay = Ui.Button("Rename…", "RenameReplay");
    private readonly TextButton deleteReplay = Ui.Button("Delete", "DeleteReplay");
    private readonly TextButton importReplay = Ui.Button("Import…", "ImportReplay");
    private readonly TextButton exportReplay = Ui.Button("Export…", "ExportReplay");
    private readonly TextButton showReplay = Ui.Button("Show in folder", "ShowReplay");
    private readonly TextBlock leftoversText = Ui.TextLabel("");
    private readonly TextButton deleteLeftovers = Ui.Button("Delete leftovers", "DeleteReplayLeftovers");
    private WrapPanel? leftoversRow;
    private readonly TextBlock replayTitle = Ui.TextLabel("Select a replay to see its cars.");
    private readonly SortableList replayDrivers = new("ReplayDrivers", ("Driver", 190), ("Car", 260), ("Skin", 170), ("File", 150));

    private readonly Tick replayRecord = Ui.Check("ReplayRecord", "Record replays");
    private readonly Tick replayEverySession = Ui.Check("ReplayEverySession", "Save the replay of each session");
    private readonly Tick replayHotlaps = Ui.Check("ReplayHotlaps", "Record hotlaps");
    private readonly ComboBox replayQuality = Ui.Combo("ReplayQuality");
    private readonly NumberBox replayPerTrack = Ui.Number("ReplayPerTrack", 1, 99);
    private readonly Tick replayCompress = Ui.Check("ReplayCompress", "Compress replays (smaller files, a little slower to save)");
    private readonly Tick replayPlayerDetail = Ui.Check("ReplayPlayerDetail", "Record your own car in more detail");
    private readonly NumberBox replayInstant = Ui.Number("ReplayInstant", 5, 120);
    private readonly Tick replayAutoPlay = Ui.Check("ReplayAutoPlay", "Play the replay when you return to the monitor");
    private ReplaySettings replayProfile = new(); // as the profile has them

    private List<ReplayFile> replays = [];
    private List<FileInfo> replayLeftovers = [];
    private int replaysUnreadable, replaysVersion;
    private string? replaysGame, replaysFolder, replayToSelect;

    private readonly TextButton openPlay = Ui.Button("Play", "OpenPlayReplay");
    private readonly TextButton openPlayVr = Ui.Button("Play in VR", "OpenPlayReplayVr");

    private void BuildReplaysPage()
    {
        var page = Page("Replays", "Media", "Replays", 1300);
        Section(page, "Saved replays");
        Field(page, "Filter", replaysFilter);
        page.Add(replaysSummary);
        replaysList.Height = 320;
        page.Add(replaysList);
        var play = Ui.Row(openPlay, openPlayVr, Ui.Hint("F10 switches between the track and replay studio in VR."));
        page.Add(play);
        play.Loaded += (_, _) => Ui.Shown(play, OpenSelected);
        openPlay.Click += async (_, _) => { if (OpenSelected && SelectedReplay() is { } replay) await openPages!.Play(replay.Path, false); };
        openPlayVr.Click += async (_, _) => { if (OpenSelected && SelectedReplay() is { } replay) await openPages!.Play(replay.Path, true); };
        page.Add(Ui.Row(keepReplay, renameReplay, deleteReplay, importReplay, exportReplay, showReplay));
        leftoversRow = Ui.Row(leftoversText, deleteLeftovers);
        leftoversText.VerticalAlignment = VerticalAlignment.Center;
        leftoversText.TextWrapping = TextWrapping.Wrap;
        leftoversText.MaxWidth = 640;
        page.Add(leftoversRow);
        Ui.Shown(leftoversRow, false);
        page.Add(Ui.Hint("The replays rFactor saved in this install. Watch them in rFactor (Replay on its main menu). rFactor names its replays after the track " +
                         "(Toban Raceway Park 1, 2, …) and replaces the oldest of those once a track has as many as the profile keeps; Keep renames one " +
                         "after its date so it stays. Deleted replays go to the Recycle Bin."));

        Section(page, "Replay cars");
        page.Add(replayTitle);
        replayDrivers.Height = 230;
        page.Add(replayDrivers);

        Section(page, "Recording");
        foreach (var (value, text) in ReplaySettings.QualityLabels.Select((t, i) => (i, t))) replayQuality.Items.Add(new Option(value.ToString(CultureInfo.InvariantCulture), text));
        page.Add(replayRecord);
        page.Add(replayEverySession);
        page.Add(replayHotlaps);
        Field(page, "Replay quality", replayQuality);
        Field(page, "Replays kept per track", replayPerTrack);
        Field(page, "Instant replay (seconds)", replayInstant);
        page.Add(replayPlayerDetail);
        page.Add(replayCompress);
        page.Add(replayAutoPlay);
        page.Add(Ui.Hint("rFactor's replay options of the profile chosen on Quick drive. A higher quality records the other cars more often, which makes bigger " +
                         "files. What you change here is written into the profile when you launch, as rFactor's own Options would; the rest stays as rFactor has it."));

        replaysFilter.TextChanged += (_, _) => { if (!WindowClosing) FillReplays(); };
        replaysList.SelectionChanged += (_, _) => { if (!WindowClosing) ShowReplay(); };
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
        // rFactor saves replays while it runs: read them again whenever the page is opened.
        PageShown += key => { if (!WindowClosing && key == "Replays") LoadReplays(); };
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
        var game = OpenSelected ? openPages?.MediaRoot : SelectedInstall();
        var folder = game is null ? null : OpenSelected ? openPages!.ReplayDirectory :
            Installations.Problem(game) is not null ? null : Replays.Folder(game);
        if (replaysFolder != folder)
        {
            replays = []; replayLeftovers = []; replaysFolder = null; replaysGame = null;
            FillReplays();
        }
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

    private (string Label, string TrackName)? ReplayTrack(string scene) => OpenSelected ? openPages!.ReplayTrack(scene) : content?.ReplayTrack(scene);
    private string ReplayTrackLabel(ReplayFile replay) => ReplayTrack(replay.Scene)?.Label ?? Path.GetFileNameWithoutExtension(replay.Scene);
    private string ReplayCarLabel(string vehicle) => (OpenSelected ? openPages!.ReplayCar(vehicle) : content?.ReplayCar(vehicle)) ?? Path.GetFileNameWithoutExtension(vehicle);
    private bool ReplayAutoNamed(ReplayFile replay) => Replays.AutoNamed(replay.Name, ReplayTrack(replay.Scene)?.TrackName);

    private void FillReplays()
    {
        var keep = replayToSelect ?? SelectedReplay()?.Path;
        var words = replaysFilter.Text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var rows = replays.Select(r => (Replay: r, Track: ReplayTrackLabel(r), Mod: (OpenSelected ? openPages!.ReplayMod(r.Mod) : content?.ReplayMod(r.Mod)) ?? Path.GetFileNameWithoutExtension(r.Mod),
                Car: r.Focus is { } focus ? ReplayCarLabel(focus.Vehicle) : ""))
            .Where(row => words.All(word => new[] { row.Replay.Name, row.Track, row.Mod, row.Car }.Concat(row.Replay.Drivers.Where(d => !d.SafetyCar).Select(d => d.Name))
                .Any(f => f.Contains(word, StringComparison.CurrentCultureIgnoreCase))))
            .OrderByDescending(row => row.Replay.Modified).ToList();
        replaysList.Fill(rows.Select(row =>
        {
            var replay = row.Replay;
            var item = ListRow.Of(replay, (replay.Name, null), (row.Track, null), (row.Mod, null), (row.Car, null),
                (replay.Cars.ToString(CultureInfo.CurrentCulture), replay.Cars),
                (Replays.LengthText(replay.Length), replay.Length?.Ticks), (replay.Modified.ToLocalTime().ToString("g"), replay.Modified.Ticks),
                (Replays.SizeText(replay.Size), replay.Size));
            if (ReplayAutoNamed(replay)) item.Tip = "Named by rFactor: replaced once newer replays of this track come in. Keep renames it.";
            return item;
        }));
        if (keep is not null) replaysList.SelectTag(t => t is ReplayFile r && r.Path.Equals(keep, StringComparison.OrdinalIgnoreCase));
        var total = replays.Sum(r => r.Size);
        var autoNamed = replays.Count(ReplayAutoNamed);
        replaysSummary.Text = replaysGame is null ? "Choose an rFactor folder on Quick drive."
            : replays.Count == 0 ? $"No saved replays yet in {replaysFolder}."
            : (rows.Count == replays.Count ? $"{replays.Count} replay(s)" : $"{rows.Count} of {replays.Count} replay(s) shown") + $", {Replays.SizeText(total)}" +
              (autoNamed > 0 ? $"; {autoNamed} named by rFactor, which it replaces in time" : "") +
              (replaysUnreadable > 0 ? $"; {replaysUnreadable} file(s) could not be read" : "") + ".";
        var leftoverBytes = replayLeftovers.Sum(f => f.Length);
        leftoversText.Text = replayLeftovers.Count == 0 ? "" :
            $"{replayLeftovers.Count} unfinished recording(s) ({Replays.SizeText(leftoverBytes)}) that rFactor left behind when it did not close normally.";
        if (leftoversRow is not null) Ui.Shown(leftoversRow, replayLeftovers.Count > 0);
        if (SelectedReplay() is null) ShowReplay();
        EnableReplayButtons();
    }

    private ReplayFile? SelectedReplay() => !WindowClosing ? replaysList.SelectedRow?.Tag as ReplayFile : null;

    private void EnableReplayButtons()
    {
        if (WindowClosing) return;
        var replay = SelectedReplay();
        var running = supervisor is not null || OpenSelected && openPages?.Busy == true;
        openPlay.IsEnabled = replay != null && openPages?.CanPlay(false) == true;
        openPlayVr.IsEnabled = replay != null && openPages?.CanPlay(true) == true;
        importReplay.IsEnabled = replaysGame is not null;
        exportReplay.IsEnabled = replay is not null;
        showReplay.IsEnabled = replay is not null || replaysFolder is not null && Directory.Exists(replaysFolder);
        // rFactor may be writing a replay or playing one: leave renames and deletes until it has closed.
        renameReplay.IsEnabled = deleteReplay.IsEnabled = replay is not null && !running;
        keepReplay.IsEnabled = replay is not null && !running && ReplayAutoNamed(replay);
        deleteLeftovers.IsEnabled = !running && replayLeftovers.Count > 0;
    }

    private void ShowReplay()
    {
        var replay = SelectedReplay();
        if (replay is null)
        {
            replayDrivers.Fill([]);
            replayTitle.Text = "Select a replay to see its cars.";
            EnableReplayButtons();
            return;
        }
        var length = replay.Length is { } l ? $", {Replays.LengthText(l)} of session time" : "";
        var safetyCars = replay.Drivers.Count - replay.Cars;
        replayTitle.Text = $"{replay.Name}: {ReplayTrackLabel(replay)}, {replay.Cars} car(s){(safetyCars > 0 ? " and the safety car" : "")}{length}" +
                           $" ({Path.GetFileName(replay.Scene)}, {replay.Mod}{(replay.Compressed ? ", compressed" : "")}).";
        // The car it starts on first, the safety car last.
        replayDrivers.Fill(replay.Drivers.OrderBy(d => d.Slot == replay.FocusSlot ? 0 : d.SafetyCar ? 2 : 1).ThenBy(d => d.Slot).Select(driver =>
        {
            var item = ListRow.Of(driver, (driver.SafetyCar ? "Safety car" : driver.Name, null), (ReplayCarLabel(driver.Vehicle), null),
                (Path.GetFileNameWithoutExtension(driver.Skin), null), (driver.Vehicle, null));
            if (driver.SafetyCar) item.Tip = "rFactor's safety car. When the mod's own safety car is not one of the cars it allows, rFactor uses one of its race cars.";
            item.Bold = driver.Slot == replay.FocusSlot && replay.Cars > 1;
            return item;
        }));
        EnableReplayButtons();
    }

    // ---- actions ----

    private Task KeepReplay()
    {
        if (SelectedReplay() is not { } replay || replaysFolder is null) return Task.CompletedTask;
        var name = Replays.KeepName(replay, ReplayTrack(replay.Scene)?.TrackName, replaysFolder);
        return RenameReplay(replay, name, kept: true);
    }

    private void RenameReplay()
    {
        if (SelectedReplay() is not { } replay) return;
        if (ModernDialog.AskName(this, "Rename replay", $"New name for {replay.Name}:", replay.Name, Replays.NameLimit, "Rename") is not { } name) return;
        _ = RenameReplay(replay, name, kept: false);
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
        if (confirm && !ModernDialog.Confirm(this, $"Move the replay {replay.Name} ({Replays.SizeText(replay.Size)}) to the Recycle Bin?", "Delete replay")) return Task.CompletedTask;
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
        if (confirm && !ModernDialog.Confirm(this, $"Move {files.Count} unfinished recording(s) ({Replays.SizeText(files.Sum(f => f.Length))}) to the Recycle Bin? " +
                "rFactor cannot play them.", "Delete leftovers")) return Task.CompletedTask;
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
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Import replays", Filter = "rFactor replays (*.vcr)|*.vcr", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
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
                    var answer = ModernDialog.YesNoCancel(this, $"There is already a replay called {name}. Replace it?", "Import replay");
                    if (answer is null) break;
                    if (answer == false) continue;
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
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Export replay", Filter = "rFactor replays (*.vcr)|*.vcr", FileName = Path.GetFileName(replay.Path), OverwritePrompt = true };
        if (dialog.ShowDialog(this) != true) return;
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
        if (openMediaPath != null) return;
        replayProfile = SelectedInstall() is { } game && Ui.Selected(profile) is { } driver
            ? ReplaySettings.FromPlayer(Installations.PlayerFilePath(game, driver)) : new ReplaySettings();
        ShowReplaySettings(replayProfile);
    }

    private void ShowReplaySettings(ReplaySettings p)
    {
        static void Box(Tick box, int? value) { box.IsEnabled = value is not null; box.Checked = value is 1; }
        static void Set(NumberBox box, int? value) { box.IsEnabled = value is not null; if (value is { } v) box.Value = Math.Clamp(v, box.Minimum, box.Maximum); }
        Box(replayRecord, p.Record);
        Box(replayEverySession, p.EverySession);
        Box(replayHotlaps, p.Hotlaps);
        replayQuality.IsEnabled = p.Quality is not null;
        if (p.Quality is not { } quality || !Ui.SelectValue(replayQuality, quality.ToString(CultureInfo.InvariantCulture))) replayQuality.SelectedIndex = -1;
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
        replayEverySession.IsEnabled = recording && p.EverySession is not null;
        replayHotlaps.IsEnabled = recording && p.Hotlaps is not null;
        replayQuality.IsEnabled = recording && p.Quality is not null;
        replayPerTrack.IsEnabled = recording && p.PerTrack is not null;
        replayCompress.IsEnabled = recording && p.Compress is not null;
        replayPlayerDetail.IsEnabled = recording && p.PlayerDetail is not null;
        replayAutoPlay.IsEnabled = recording && p.AutoPlay is not null;
    }

    private ReplaySettings CurrentReplaySettings()
    {
        var p = replayProfile;
        static int? Box(Tick box, int? profile) => profile is null ? null : box.Checked ? 1 : 0;
        static int? Number(NumberBox box, int? profile) => profile is null ? null : box.Value;
        int? quality = p.Quality is null || !int.TryParse(Ui.Selected(replayQuality), out var q) ? null : q;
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
        replaysList.SelectTag(t => t is ReplayFile r && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        ShowReplay();
        return (replayDrivers.Items.Count, replayTitle.Text, keepReplay.IsEnabled);
    }

    internal string? SelectedReplayRowForTest(int column) =>
        replaysList.SelectedRow is { } row && column < row.Cells.Length ? row.Cells[column] : null;

    internal Task KeepReplayForTest() => KeepReplay();
    internal Task RenameReplayForTest(string name) => SelectedReplay() is { } r ? RenameReplay(r, name, kept: false) : Task.CompletedTask;
    internal Task DeleteReplayForTest() => DeleteReplay(confirm: false);
    internal Task ImportReplayForTest(string file) => ImportReplays([file], confirm: false);
    internal Dictionary<string, string> ProfileChangesForTest() => ProfileChanges();
}
