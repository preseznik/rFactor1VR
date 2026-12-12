namespace RFactor1VR.Modern;

using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

// Results -> Lap times (personal bests and sessions from rFactor's results, kept by ResultsArchive) and
// Statistics (totals per car, track, class or series: DrivingStats.cs). As the Classic Times tab
// (MainForm.Times.cs); the statistics have a page of their own here.
internal sealed partial class ModernWindow
{
    private readonly TextBlock statsSummary = Ui.TextLabel("");
    private readonly ComboBox statsGroup = Ui.Combo("StatsGroup");
    private readonly SortableList statsList = new("DrivingStats", ("Car", 260), ("Sessions", 74), ("Races", 64), ("Wins", 56), ("Podiums", 70),
        ("Laps", 64), ("Distance", 96), ("Lap time", 100), ("Last driven", 140));
    private readonly TextBox timesFilter = new TextBox { Tag = "Filter by track, car, class or mod", MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Stretch }.Named("TimesFilter");
    private readonly TextBlock timesSummary = Ui.TextLabel("");
    private readonly SortableList bestsList = new("PersonalBests", ("Track", 200), ("Car", 200), ("Class", 86), ("Best lap", 84), ("Optimal", 84),
        ("S1", 68), ("S2", 68), ("S3", 68), ("Laps", 54), ("Set", 136), ("Mod", 150));
    private readonly SortableList sessionsList = new("Sessions", ("Date", 136), ("Session", 100), ("Track", 210), ("Car", 210), ("Result", 116),
        ("Laps", 62), ("Best lap", 88), ("Mod", 150));
    private readonly TextBlock sessionTitle = Ui.TextLabel("Select a session to see its results and your laps.");
    private readonly SortableList standingsList = new("Standings", ("Pos", 50), ("Driver", 180), ("Car", 210), ("Class", 96), ("Laps", 62),
        ("Best lap", 88), ("Finish", 126));
    private readonly SortableList lapsList = new("YourLaps", ("Lap", 50), ("Pos", 50), ("S1", 74), ("S2", 74), ("S3", 74), ("Time", 88),
        ("To best", 84), ("Fuel", 64), ("Note", 130));
    private readonly TextButton openResultsFile = Ui.Button("Show results file", "ShowResultsFile");
    private readonly TextButton openResultsFolder = Ui.Button("Open results folder", "OpenResultsFolder");
    private readonly TextBlock driveBest = Ui.Hint("").Named("DriveBest");
    private ResultsLibrary times = ResultsLibrary.Empty;
    private List<PersonalBest> bests = [];
    private string? timesGame;
    private int timesVersion;

    private void BuildTimesPage()
    {
        var page = Page("Times", "Results", "Lap times", 1400);
        Section(page, "Personal bests");
        Field(page, "Filter", timesFilter);
        System.Windows.Automation.AutomationProperties.SetName(timesFilter, "Filter times");
        page.Add(timesSummary);
        bestsList.Height = 300;
        page.Add(bestsList);
        page.Add(Ui.Hint("Only laps you drove yourself count: laps the AI drove for you are left out. Optimal adds up your best three sectors. " +
                         "Times are kept per rFactor folder and profile (the profile chosen on Quick drive). Double-click a best to see its session."));

        Section(page, "Sessions");
        sessionsList.Height = 260;
        page.Add(sessionsList);
        page.Add(sessionTitle);
        standingsList.Height = 220;
        lapsList.Height = 220;
        page.Add(new Columns(standingsList, lapsList, 1240, 0.5, 14) { Margin = new Thickness(0, 0, 0, 10) });
        page.Add(Ui.Row(openResultsFile, openResultsFolder));
        page.Add(Ui.Hint("rFactor writes a results file each time you leave the track, and keeps only its newest few. rFactor 1 VR keeps a copy of each, " +
                         "including races driven without the launcher, as long as it sees them before rFactor removes them."));

        timesFilter.TextChanged += (_, _) => { if (!closing) FillTimes(); };
        sessionsList.SelectionChanged += (_, _) => { if (!closing) ShowSession(); };
        bestsList.MouseDoubleClick += (_, _) =>
        {
            if (bestsList.SelectedRow?.Tag is not PersonalBest best) return;
            sessionsList.SelectTag(tag => tag is PlayerSession s && s.File.Path == best.ResultPath && s.Session.Label == best.Session);
            sessionsList.Focus();
        };
        openResultsFile.Click += (_, _) =>
        {
            if (SelectedSession() is not { } session) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + session.File.Path }, UseShellExecute = false })?.Dispose(); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { notice.Text = error.Message; }
        };
        openResultsFolder.Click += (_, _) => { if (OpenSelected) OpenFolder(openPages!.ResultFolder); else if (SelectedInstall() is { } game) OpenFolder(ResultsArchive.Folder(game)); };
        profile.SelectionChanged += (_, _) => { if (!filling) FillTimes(); };
        openResultsFile.IsEnabled = false;
    }

    private void BuildStatisticsPage()
    {
        var page = Page("Statistics", "Results", "Statistics", 1200);
        Section(page, "Driving statistics");
        page.Add(statsSummary);
        Field(page, "Group by", statsGroup);
        statsList.Height = 460;
        page.Add(statsList);
        page.Add(Ui.Hint("Laps, distance and lap time count the laps you drove yourself; lap time adds up their times (a lap without a time, " +
                         "such as the first one out of the pits, adds only distance). Distance uses each track's length from its results."));
        foreach (var (value, label) in new[] { (DrivingStats.ByCar, "Car"), (DrivingStats.ByTrack, "Track"), (DrivingStats.ByClass, "Class"), (DrivingStats.BySeries, "Series") })
            statsGroup.Items.Add(new Option(value, label));
        statsGroup.SelectedIndex = 0;
        statsGroup.SelectionChanged += (_, _) => { if (!closing) FillStats(); };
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
        if (closed || version != timesVersion) return;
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

    private static string CarName(string name, string file) => ModCatalog.FirstNonEmpty(name, Path.GetFileNameWithoutExtension(file));

    private void FillTimes()
    {
        var driver = OpenSelected ? openPages?.ActiveProfile : Ui.Selected(profile);
        var results = OpenSelected ? openPages?.Results ?? ResultsLibrary.Empty : times;
        var entries = results.Bests(driver);
        if (!OpenSelected) bests = entries;
        var sessions = results.Sessions(driver).ToList();
        bestsList.Fill(entries.Where(b => MatchesFilter(b.Track, b.VehName, b.VehFile, b.CarClass, b.Mod)).Select(best =>
        {
            var sectors = best.Lap.Sectors;
            return ListRow.Of(best,
                (best.Track, null), (CarName(best.VehName, best.VehFile), null), (best.CarClass, null),
                (RaceResults.FormatTime(best.Time), best.Time), (RaceResults.FormatTime(best.Optimal), best.Optimal ?? double.MaxValue),
                (RaceResults.FormatTime(sectors?.S1), sectors?.S1), (RaceResults.FormatTime(sectors?.S2), sectors?.S2), (RaceResults.FormatTime(sectors?.S3), sectors?.S3),
                (best.TimedLaps.ToString(CultureInfo.CurrentCulture), best.TimedLaps), (best.When.LocalDateTime.ToString("g"), best.When.UtcTicks), (best.Mod, null));
        }));
        var selected = SelectedSession();
        sessionsList.Fill(sessions.Where(s => MatchesFilter(s.File.Track, s.Driver.VehName, s.Driver.VehFile, s.Driver.CarClass, s.File.Mod, s.Session.Label)).Select(session =>
        {
            var fastest = session.Driver.FastestLap?.Time;
            return ListRow.Of(session,
                (session.When.LocalDateTime.ToString("g"), session.When.UtcTicks), (session.Session.Label, null), (session.File.Track, null),
                (CarName(session.Driver.VehName, session.Driver.VehFile), null), (session.Result, session.Session.IsRace ? session.Driver.Position : int.MaxValue),
                (session.Driver.LapsDone.ToString(CultureInfo.CurrentCulture), session.Driver.LapsDone), (RaceResults.FormatTime(fastest), fastest), (session.File.Mod, null));
        }));
        if (selected is not null) sessionsList.SelectTag(tag => tag is PlayerSession s && s.File.Path == selected.File.Path && s.Session.Kind == selected.Session.Kind);
        timesSummary.Text = !OpenSelected && timesGame is null ? "Choose an rFactor folder on Quick drive."
            : results.Files.Count == 0 ? "No results yet. rFactor writes them when you leave the track."
            : $"{entries.Count} car and track combination(s), {sessions.Count} session(s)" + (driver is null ? "" : $" for {driver}") +
              (results.Unreadable > 0 ? $"; {results.Unreadable} results file(s) could not be read" : "") + ".";
        ShowSession();
        FillStats();
        if (OpenSelected) return;
        UpdateDriveBest();
        ShowBrowserDetails();
    }

    private void FillStats()
    {
        var sessions = (OpenSelected ? openPages!.Results.Sessions(openPages.ActiveProfile) : times.Sessions(Ui.Selected(profile))).ToList();
        statsSummary.Text = !OpenSelected && timesGame is null ? "" : DrivingTotals.Of(sessions).Summary;
        var by = Ui.Selected(statsGroup) ?? DrivingStats.ByCar;
        if (statsList.View is GridView grid && grid.Columns.Count > 0 && grid.Columns[0].Header is GridViewColumnHeader header)
            header.Content = (statsGroup.SelectedItem as Option)?.Label ?? "Car";
        string N(int n) => n.ToString("N0", CultureInfo.CurrentCulture);
        statsList.Fill(DrivingStats.Groups(sessions, by).Select(group =>
        {
            var t = group.Totals;
            return ListRow.Of(group, (group.Detail.Length > 0 && by == DrivingStats.ByCar ? $"{group.Name} ({group.Detail})" : group.Name, null),
                (N(t.Sessions), t.Sessions), (N(t.Races), t.Races), (N(t.Wins), t.Wins), (N(t.Podiums), t.Podiums), (N(t.Laps), t.Laps),
                (DrivingTotals.Distance(t.Kilometres), t.Kilometres), (DrivingTotals.Duration(t.Seconds), t.Seconds),
                (t.Last?.LocalDateTime.ToString("g") ?? "", t.Last?.UtcTicks ?? 0));
        }));
    }

    // Self-test: the statistics rows shown for a grouping.
    internal (int Rows, string Summary) StatsForTest(string by)
    {
        Ui.SelectValue(statsGroup, by);
        FillStats();
        return (statsList.Rows.Count, statsSummary.Text);
    }

    // Self-test: the page filled from a library, its first session selected; the rows shown.
    internal (int Bests, int Sessions, int Standings, int Laps) ShowTimesForTest(ResultsLibrary library)
    {
        times = library;
        timesGame = "self-test";
        FillTimes();
        if (sessionsList.Rows.Count > 0) sessionsList.SelectedIndex = 0;
        ShowSession();
        return (bestsList.Rows.Count, sessionsList.Rows.Count, standingsList.Rows.Count, lapsList.Rows.Count);
    }

    private PlayerSession? SelectedSession() => sessionsList.SelectedRow?.Tag as PlayerSession;

    private void ShowSession()
    {
        var session = SelectedSession();
        openResultsFile.IsEnabled = session is not null;
        if (session is null)
        {
            standingsList.Fill([]);
            lapsList.Fill([]);
            sessionTitle.Text = "Select a session to see its results and your laps.";
            return;
        }
        var driven = session.Driver.AiDrove ? " The AI drove some of your laps; those are marked and do not count as bests." : "";
        sessionTitle.Text = $"{session.Session.Label} at {session.File.Track}, {session.When.LocalDateTime:g}" +
            (session.File.Mod.Length > 0 ? $" ({session.File.Mod})" : "") + "." + driven;
        var order = session.Session.IsRace ? session.Session.Drivers.OrderBy(d => d.Position <= 0 ? int.MaxValue : d.Position)
            : session.Session.Drivers.OrderBy(d => d.FastestLap?.Time ?? d.BestLap ?? double.MaxValue);
        var place = 0;
        var standings = new List<ListRow>();
        foreach (var driver in order)
        {
            ++place;
            var best = driver.BestLap ?? driver.FastestLap?.Time;
            var finish = session.Session.IsRace
                ? driver.FinishStatus is "Finished Normally" ? RaceResults.FormatTime(driver.FinishTime) : driver.FinishStatus is "" or "None" ? "—" : driver.FinishStatus
                : driver.FinishStatus is "" or "None" or "Finished Normally" ? "" : driver.FinishStatus;
            var position = session.Session.IsRace && driver.Position > 0 ? driver.Position : place;
            var row = ListRow.Of(driver, (position.ToString(CultureInfo.CurrentCulture), position), (driver.Name + (driver.IsPlayer ? " (you)" : ""), null),
                (CarName(driver.VehName, driver.VehFile), null), (driver.CarClass, null), (driver.LapsDone.ToString(CultureInfo.CurrentCulture), driver.LapsDone),
                (RaceResults.FormatTime(best), best), (finish, driver.FinishTime));
            row.Bold = driver.IsPlayer;
            standings.Add(row);
        }
        standingsList.Fill(standings);
        var player = session.Driver;
        var personal = ResultsLibrary.Best(bests, session.File.Track, player.VehFile)?.Time;
        lapsList.Fill(player.Laps.OrderBy(l => l.Number).Select(lap =>
        {
            var sectors = lap.Sectors;
            var ai = !player.DroveLap(lap.Number);
            var note = string.Join(", ", new[] { ai ? "AI drove" : "", lap.Pit ? "pit" : "", lap.Time is null ? "no time" : "",
                !ai && lap.Time is { } t && personal is { } p && Math.Abs(t - p) < 0.0005 ? "personal best" : "" }.Where(n => n.Length > 0));
            return ListRow.Of(lap, (lap.Number.ToString(CultureInfo.CurrentCulture), lap.Number), (lap.Position > 0 ? lap.Position.ToString(CultureInfo.CurrentCulture) : "", lap.Position),
                (RaceResults.FormatTime(sectors?.S1), sectors?.S1), (RaceResults.FormatTime(sectors?.S2), sectors?.S2), (RaceResults.FormatTime(sectors?.S3), sectors?.S3),
                (RaceResults.FormatTime(lap.Time), lap.Time), (lap.Time is { } time && personal is { } pb && !ai ? RaceResults.FormatGap(time - pb) : "", lap.Time is { } gap && personal is { } best2 ? gap - best2 : null),
                (lap.Fuel is { } fuel ? fuel.ToString("0.0#", CultureInfo.CurrentCulture) : "", lap.Fuel), (note, null));
        }));
    }

    // Quick drive's line under the car and track: the best with this car here, and the class's.
    private void UpdateDriveBest()
    {
        var layout = content?.ResultsTrack(Ui.Selected(track));
        var vehicle = DriveContent.ResultsCar(Ui.Selected(car));
        var setupsLine = DriveSetupsText();
        if (layout is null || vehicle is null || timesGame is null || timesGame != SelectedInstall())
        {
            driveBest.Text = setupsLine;
            Ui.Shown(driveBest, setupsLine.Length > 0);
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
        Ui.Shown(driveBest, true);
    }

    internal string DriveBestForTest => Ui.IsShown(driveBest) ? driveBest.Text : "";
}
