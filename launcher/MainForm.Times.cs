using System.Diagnostics;
using System.Globalization;

namespace RFactor1VR;

// Times tab: driving statistics (DrivingStats.cs), personal bests per car and layout, every session
// with its standings and the player's laps, from the results files rFactor writes and the launcher
// archives (ResultsArchive.cs). The
// Drive tab shows the best for the selected car and track (and how many saved setups fit it).
internal sealed partial class MainForm
{
    private readonly Label statsSummary = TextLabel("");
    private readonly ComboBox statsGroup = Combo("StatsGroup");
    private readonly ListView statsList = SortableList("DrivingStats", ("Car", 230), ("Sessions", 70), ("Races", 60), ("Wins", 50), ("Podiums", 65),
        ("Laps", 60), ("Distance", 90), ("Lap time", 95), ("Last driven", 130));
    private readonly TextBox timesFilter = new() { Name = "TimesFilter", AccessibleName = "Filter times", PlaceholderText = "Filter by track, car, class or mod" };
    private readonly Label timesSummary = TextLabel("");
    private readonly ListView bestsList = SortableList("PersonalBests", ("Track", 190), ("Car", 190), ("Class", 80), ("Best lap", 80), ("Optimal", 80),
        ("S1", 64), ("S2", 64), ("S3", 64), ("Laps", 50), ("Set", 130), ("Mod", 140));
    private readonly ListView sessionsList = SortableList("Sessions", ("Date", 130), ("Session", 95), ("Track", 200), ("Car", 200), ("Result", 110),
        ("Laps", 60), ("Best lap", 85), ("Mod", 140));
    private readonly Label sessionTitle = TextLabel("Select a session to see its results and your laps.");
    private readonly ListView standingsList = SortableList("Standings", ("Pos", 45), ("Driver", 170), ("Car", 200), ("Class", 90), ("Laps", 60),
        ("Best lap", 85), ("Finish", 120));
    private readonly ListView lapsList = SortableList("YourLaps", ("Lap", 45), ("Pos", 45), ("S1", 70), ("S2", 70), ("S3", 70), ("Time", 85),
        ("To best", 80), ("Fuel", 60), ("Note", 120));
    private readonly Button openResultsFile = Button("Show results file", "ShowResultsFile");
    private readonly Button openResultsFolder = Button("Open results folder", "OpenResultsFolder");
    private readonly Label driveBest = new() { Name = "DriveBest", AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 0, 0, 10), Tag = "hint" };
    private ResultsLibrary times = ResultsLibrary.Empty;
    private List<PersonalBest> bests = [];
    private string? timesGame;
    private int timesVersion;
    private Font? playerRowFont;

    private void BuildTimesPage()
    {
        var page = Page(Tabs, "Times");
        Section(page, "Driving statistics");
        page.Controls.Add(statsSummary);
        Field(page, "Group by", statsGroup);
        statsList.Height = 200;
        page.Controls.Add(statsList);
        page.Controls.Add(Hint("Laps, distance and lap time count the laps you drove yourself; lap time adds up their times (a lap without a time, " +
                               "such as the first one out of the pits, adds only distance). Distance uses each track's length from its results."));
        foreach (var (value, label) in new[] { (DrivingStats.ByCar, "Car"), (DrivingStats.ByTrack, "Track"), (DrivingStats.ByClass, "Class"), (DrivingStats.BySeries, "Series") })
            statsGroup.Items.Add(new Option(value, label));
        statsGroup.SelectedIndex = 0;
        statsGroup.SelectedIndexChanged += (_, _) => { if (!WindowClosing) FillStats(); };

        Section(page, "Personal bests");
        Field(page, "Filter", timesFilter);
        page.Controls.Add(timesSummary);
        bestsList.Height = 260;
        page.Controls.Add(bestsList);
        page.Controls.Add(Hint("Only laps you drove yourself count: laps the AI drove for you are left out. Optimal adds up your best three sectors. " +
                               "Times are kept per rFactor folder and profile (the profile chosen on the Drive tab)."));

        Section(page, "Sessions");
        sessionsList.Height = 240;
        page.Controls.Add(sessionsList);
        page.Controls.Add(sessionTitle);
        standingsList.Height = 200;
        page.Controls.Add(standingsList);
        lapsList.Height = 220;
        page.Controls.Add(lapsList);
        page.Controls.Add(Row(openResultsFile, openResultsFolder));
        page.Controls.Add(Hint("rFactor writes a results file each time you leave the track, and keeps only its newest few. rFactor 1 VR keeps a copy of each, " +
                               "including races driven without the launcher, as long as it sees them before rFactor removes them."));

        timesFilter.TextChanged += (_, _) => { if (!WindowClosing) FillTimes(); };
        sessionsList.SelectedIndexChanged += (_, _) => { if (!WindowClosing) ShowSession(); };
        bestsList.DoubleClick += (_, _) =>
        {
            if (bestsList.SelectedItems.Count == 0 || bestsList.SelectedItems[0].Tag is not PersonalBest best) return;
            foreach (ListViewItem item in sessionsList.Items)
                if (item.Tag is PlayerSession s && s.File.Path == best.ResultPath && s.Session.Label == best.Session)
                {
                    item.Selected = true;
                    item.EnsureVisible();
                    sessionsList.Focus();
                    break;
                }
        };
        openResultsFile.Click += (_, _) =>
        {
            if (SelectedSession() is not { } session) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + session.File.Path }, UseShellExecute = false })?.Dispose(); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { notice.Text = error.Message; }
        };
        openResultsFolder.Click += (_, _) => { if (SelectedInstall() is { } game) OpenFolder(ResultsArchive.Folder(game)); };
        profile.SelectedIndexChanged += (_, _) => { if (!filling) FillTimes(); };
        openResultsFile.Enabled = false;
    }

    // Archives new results files and reads every archived one, off the window's thread.
    private async void LoadTimes(string? game)
    {
        var version = ++timesVersion;
        if (game is null) { times = ResultsLibrary.Empty; timesGame = null; FillTimes(); return; }
        ResultsLibrary loaded;
        try
        {
            loaded = await Task.Run(() =>
            {
                try { ResultsArchive.Import(game); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                return ResultsLibrary.Load(ResultsArchive.Folder(game));
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { loaded = ResultsLibrary.Empty; }
        if (WindowClosing || version != timesVersion) return;
        times = loaded;
        timesGame = game;
        FillTimes();
        AttachChampionshipResults(); // a championship round's race
    }

    private bool MatchesFilter(params string[] fields)
    {
        var filter = timesFilter.Text.Trim();
        return filter.Length == 0 || filter.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => fields.Any(f => f.Contains(word, StringComparison.CurrentCultureIgnoreCase)));
    }

    private void FillTimes()
    {
        var driver = Selected(profile);
        bests = times.Bests(driver);
        var sessions = times.Sessions(driver).ToList();
        bestsList.BeginUpdate();
        sessionsList.BeginUpdate();
        try
        {
            bestsList.Items.Clear();
            foreach (var best in bests.Where(b => MatchesFilter(b.Track, b.VehName, b.VehFile, b.CarClass, b.Mod)))
            {
                var sectors = best.Lap.Sectors;
                bestsList.Items.Add(TimesRow(best,
                    (best.Track, null), (CarName(best.VehName, best.VehFile), null), (best.CarClass, null),
                    (RaceResults.FormatTime(best.Time), best.Time), (RaceResults.FormatTime(best.Optimal), best.Optimal ?? double.MaxValue),
                    (RaceResults.FormatTime(sectors?.S1), sectors?.S1), (RaceResults.FormatTime(sectors?.S2), sectors?.S2), (RaceResults.FormatTime(sectors?.S3), sectors?.S3),
                    (best.TimedLaps.ToString(CultureInfo.CurrentCulture), best.TimedLaps), (best.When.LocalDateTime.ToString("g"), best.When.UtcTicks), (best.Mod, null)));
            }
            var selected = SelectedSession();
            sessionsList.Items.Clear();
            foreach (var session in sessions.Where(s => MatchesFilter(s.File.Track, s.Driver.VehName, s.Driver.VehFile, s.Driver.CarClass, s.File.Mod, s.Session.Label)))
            {
                var fastest = session.Driver.FastestLap?.Time;
                var item = TimesRow(session,
                    (session.When.LocalDateTime.ToString("g"), session.When.UtcTicks), (session.Session.Label, null), (session.File.Track, null),
                    (CarName(session.Driver.VehName, session.Driver.VehFile), null), (session.Result, session.Session.IsRace ? session.Driver.Position : int.MaxValue),
                    (session.Driver.LapsDone.ToString(CultureInfo.CurrentCulture), session.Driver.LapsDone), (RaceResults.FormatTime(fastest), fastest), (session.File.Mod, null));
                sessionsList.Items.Add(item);
                if (selected is not null && selected.File.Path == session.File.Path && selected.Session.Kind == session.Session.Kind) item.Selected = true;
            }
        }
        finally
        {
            bestsList.EndUpdate();
            sessionsList.EndUpdate();
        }
        timesSummary.Text = timesGame is null ? "Choose an rFactor folder on the Drive tab."
            : times.Files.Count == 0 ? "No results yet. rFactor writes them when you leave the track."
            : $"{bests.Count} car and track combination(s), {sessions.Count} session(s)" + (driver is null ? "" : $" for {driver}") +
              (times.Unreadable > 0 ? $"; {times.Unreadable} results file(s) could not be read" : "") + ".";
        ShowSession();
        FillStats();
        UpdateDriveBest();
    }

    private void FillStats()
    {
        var sessions = times.Sessions(Selected(profile)).ToList();
        statsSummary.Text = timesGame is null ? "" : DrivingTotals.Of(sessions).Summary;
        var by = Selected(statsGroup) ?? DrivingStats.ByCar;
        if (statsList.Columns.Count > 0) statsList.Columns[0].Text = (statsGroup.SelectedItem as Option)?.Label ?? "Car";
        statsList.BeginUpdate();
        try
        {
            statsList.Items.Clear();
            foreach (var group in DrivingStats.Groups(sessions, by))
            {
                var t = group.Totals;
                string N(int n) => n.ToString("N0", CultureInfo.CurrentCulture);
                statsList.Items.Add(TimesRow(group, (group.Detail.Length > 0 && by == DrivingStats.ByCar ? $"{group.Name} ({group.Detail})" : group.Name, null),
                    (N(t.Sessions), t.Sessions), (N(t.Races), t.Races), (N(t.Wins), t.Wins), (N(t.Podiums), t.Podiums), (N(t.Laps), t.Laps),
                    (DrivingTotals.Distance(t.Kilometres), t.Kilometres), (DrivingTotals.Duration(t.Seconds), t.Seconds),
                    (t.Last?.LocalDateTime.ToString("g") ?? "", t.Last?.UtcTicks ?? 0)));
            }
        }
        finally { statsList.EndUpdate(); }
    }

    // Self-test: the statistics rows shown for a grouping.
    internal (int Rows, string Summary) StatsForTest(string by)
    {
        SelectValue(statsGroup, by);
        FillStats();
        return (statsList.Items.Count, statsSummary.Text);
    }

    // Self-test: the tab filled from a library, its first session selected; the rows shown.
    internal (int Bests, int Sessions, int Standings, int Laps) ShowTimesForTest(ResultsLibrary library)
    {
        times = library;
        timesGame = "self-test";
        FillTimes();
        if (sessionsList.Items.Count > 0) sessionsList.Items[0].Selected = true;
        ShowSession();
        return (bestsList.Items.Count, sessionsList.Items.Count, standingsList.Items.Count, lapsList.Items.Count);
    }

    private PlayerSession? SelectedSession() => sessionsList.SelectedItems.Count > 0 ? sessionsList.SelectedItems[0].Tag as PlayerSession : null;

    private void ShowSession()
    {
        var session = SelectedSession();
        openResultsFile.Enabled = session is not null;
        standingsList.BeginUpdate();
        lapsList.BeginUpdate();
        try
        {
            standingsList.Items.Clear();
            lapsList.Items.Clear();
            if (session is null)
            {
                sessionTitle.Text = "Select a session to see its results and your laps.";
                return;
            }
            var driven = session.Driver.AiDrove ? " The AI drove some of your laps; those are marked and do not count as bests." : "";
            sessionTitle.Text = $"{session.Session.Label} at {session.File.Track}, {session.When.LocalDateTime:g}" +
                (session.File.Mod.Length > 0 ? $" ({session.File.Mod})" : "") + "." + driven;
            var order = session.Session.IsRace ? session.Session.Drivers.OrderBy(d => d.Position <= 0 ? int.MaxValue : d.Position)
                : session.Session.Drivers.OrderBy(d => d.FastestLap?.Time ?? d.BestLap ?? double.MaxValue);
            var place = 0;
            foreach (var driver in order)
            {
                ++place;
                var best = driver.BestLap ?? driver.FastestLap?.Time;
                var finish = session.Session.IsRace
                    ? driver.FinishStatus is "Finished Normally" ? RaceResults.FormatTime(driver.FinishTime) : driver.FinishStatus is "" or "None" ? "—" : driver.FinishStatus
                    : driver.FinishStatus is "" or "None" or "Finished Normally" ? "" : driver.FinishStatus;
                var position = session.Session.IsRace && driver.Position > 0 ? driver.Position : place;
                var item = TimesRow(driver, (position.ToString(CultureInfo.CurrentCulture), position), (driver.Name + (driver.IsPlayer ? " (you)" : ""), null),
                    (CarName(driver.VehName, driver.VehFile), null), (driver.CarClass, null), (driver.LapsDone.ToString(CultureInfo.CurrentCulture), driver.LapsDone),
                    (RaceResults.FormatTime(best), best), (finish, driver.FinishTime));
                if (driver.IsPlayer) item.Font = playerRowFont ??= new Font(standingsList.Font, FontStyle.Bold);
                standingsList.Items.Add(item);
            }
            var player = session.Driver;
            var personal = ResultsLibrary.Best(bests, session.File.Track, player.VehFile)?.Time;
            foreach (var lap in player.Laps.OrderBy(l => l.Number))
            {
                var sectors = lap.Sectors;
                var ai = !player.DroveLap(lap.Number);
                var note = string.Join(", ", new[] { ai ? "AI drove" : "", lap.Pit ? "pit" : "", lap.Time is null ? "no time" : "",
                    !ai && lap.Time is { } t && personal is { } p && Math.Abs(t - p) < 0.0005 ? "personal best" : "" }.Where(n => n.Length > 0));
                lapsList.Items.Add(TimesRow(lap, (lap.Number.ToString(CultureInfo.CurrentCulture), lap.Number), (lap.Position > 0 ? lap.Position.ToString(CultureInfo.CurrentCulture) : "", lap.Position),
                    (RaceResults.FormatTime(sectors?.S1), sectors?.S1), (RaceResults.FormatTime(sectors?.S2), sectors?.S2), (RaceResults.FormatTime(sectors?.S3), sectors?.S3),
                    (RaceResults.FormatTime(lap.Time), lap.Time), (lap.Time is { } time && personal is { } pb && !ai ? RaceResults.FormatGap(time - pb) : "", lap.Time is { } gap && personal is { } best2 ? gap - best2 : null),
                    (lap.Fuel is { } fuel ? fuel.ToString("0.0#", CultureInfo.CurrentCulture) : "", lap.Fuel), (note, null)));
            }
        }
        finally
        {
            standingsList.EndUpdate();
            lapsList.EndUpdate();
        }
    }

    // The Drive tab's line under the car and track: the best with this car here, and the class's.
    private void UpdateDriveBest()
    {
        var layout = content?.ResultsTrack(Selected(track));
        var vehicle = DriveContent.ResultsCar(Selected(car));
        var setupsLine = DriveSetupsText();
        if (layout is null || vehicle is null || timesGame is null || timesGame != SelectedInstall())
        {
            driveBest.Text = setupsLine;
            driveBest.Visible = setupsLine.Length > 0;
            driveBest.Parent?.PerformLayout();
            return;
        }
        var mine = ResultsLibrary.Best(bests, layout, vehicle);
        var carClass = mine?.CarClass ?? times.ClassOf(vehicle);
        var classBest = carClass is null ? null : ResultsLibrary.ClassBest(bests, layout, carClass);
        var parts = new List<string>();
        parts.Add(mine is null ? "No timed laps yet with this car on this track." :
            $"Your best here: {RaceResults.FormatTime(mine.Time)} ({mine.When.LocalDateTime:d}, {mine.TimedLaps} timed lap{(mine.TimedLaps == 1 ? "" : "s")})" +
            (mine.Optimal is { } optimal ? $", optimal {RaceResults.FormatTime(optimal)}" : "") + ".");
        if (classBest is not null && (mine is null || classBest.Time < mine.Time - 0.0005))
            parts.Add($"Best in class {carClass}: {RaceResults.FormatTime(classBest.Time)} in {CarName(classBest.VehName, classBest.VehFile)}" +
                      (mine is null ? "." : $" ({RaceResults.FormatGap(mine.Time - classBest.Time)} for this car)."));
        if (setupsLine.Length > 0) parts.Add(setupsLine);
        driveBest.Text = string.Join("  ", parts);
        driveBest.Visible = true;
        driveBest.Parent?.PerformLayout();
    }

    private static string CarName(string name, string file) => ModCatalog.FirstNonEmpty(name, Path.GetFileNameWithoutExtension(file));

    // A row whose cells sort by their key (a number) where given, else by their text.
    private static ListViewItem TimesRow(object tag, params (string Text, IComparable? Key)[] cells)
    {
        var item = new ListViewItem(cells[0].Text) { Tag = tag };
        item.SubItems[0].Tag = cells[0].Key;
        foreach (var (text, key) in cells.Skip(1)) item.SubItems.Add(new ListViewItem.ListViewSubItem(item, text) { Tag = key });
        return item;
    }

    private static ListView SortableList(string name, params (string Title, int Width)[] columns)
    {
        var list = List(name, columns);
        list.HeaderStyle = ColumnHeaderStyle.Clickable;
        // Column widths are given at 96 DPI.
        void Scale()
        {
            for (var i = 0; i < columns.Length && i < list.Columns.Count; ++i) list.Columns[i].Width = LauncherAppearance.Px(list, columns[i].Width);
        }
        list.HandleCreated += (_, _) => Scale();
        list.DpiChangedAfterParent += (_, _) => Scale();
        var sorter = new ColumnSorter();
        list.ColumnClick += (_, e) =>
        {
            sorter.Descending = sorter.Column == e.Column && !sorter.Descending;
            sorter.Column = e.Column;
            list.ListViewItemSorter = sorter;
            list.Sort();
        };
        return list;
    }

    private sealed class ColumnSorter : System.Collections.IComparer
    {
        public int Column = -1;
        public bool Descending;

        public int Compare(object? x, object? y)
        {
            if (x is not ListViewItem a || y is not ListViewItem b || Column < 0) return 0;
            var left = Column < a.SubItems.Count ? a.SubItems[Column] : null;
            var right = Column < b.SubItems.Count ? b.SubItems[Column] : null;
            int result;
            if (left?.Tag is IComparable l && right?.Tag is IComparable r && l.GetType() == r.GetType()) result = l.CompareTo(r);
            else if (left?.Tag is null != right?.Tag is null && (left?.Tag ?? right?.Tag) is IComparable) result = left?.Tag is null ? 1 : -1; // no value last
            else result = string.Compare(left?.Text, right?.Text, StringComparison.CurrentCultureIgnoreCase);
            return Descending ? -result : result;
        }
    }
}
