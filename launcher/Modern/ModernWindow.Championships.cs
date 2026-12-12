namespace RFactor1VR.Modern;

using System.Globalization;
using System.Windows;
using System.Windows.Controls;

// Drive -> Championships (as the Classic Championships tab, MainForm.Championships.cs): custom
// championships (Championships.cs). A championship keeps a series, a car, race settings and a points
// system; its rounds are tracks of the series. Start round sets Quick drive to the next round and
// starts rFactor in a quick race with the championship's race settings; once the session has ended,
// the race's result (from the archived results files) is added to the round and the standings follow.
internal sealed partial class ModernWindow
{
    private readonly ComboBox championship = Ui.Combo("Championship");
    private readonly TextButton newChampionship = Ui.Button("New…", "NewChampionship");
    private readonly TextButton renameChampionship = Ui.Button("Rename…", "RenameChampionship");
    private readonly TextButton deleteChampionship = Ui.Button("Delete", "DeleteChampionship");
    private readonly TextBlock championshipSummary = Ui.TextLabel("");
    private readonly ComboBox championshipPoints = Ui.Combo("ChampionshipPoints");
    private readonly TextBlock championshipRace = Ui.TextLabel("");
    private readonly TextButton championshipUseRace = Ui.Button("Use Quick drive's race settings", "ChampionshipUseRace");
    private readonly TextButton startRound = Ui.Button("Start round 1", "StartRound");
    private readonly TextButton startRoundVr = Ui.Button("Start round 1 in VR", "StartRoundVr");

    private readonly ComboBox roundTrack = Ui.Combo("RoundTrack");
    private readonly TextButton addRound = Ui.Button("Add round", "AddRound");
    // The rounds' order is the championship's: not sorted by a heading.
    private readonly SortableList roundsList = RoundsTable();
    private readonly TextButton removeRound = Ui.Button("Remove", "RemoveRound");
    private readonly TextButton roundUp = Ui.Button("Move up", "MoveRoundUp");
    private readonly TextButton roundDown = Ui.Button("Move down", "MoveRoundDown");
    private readonly TextButton clearRound = Ui.Button("Clear result", "ClearRoundResult");

    private readonly SortableList championshipStandings = StandingsTable();
    private readonly TextBlock roundTitle = Ui.TextLabel("Select a raced round to see its result.");
    private readonly SortableList roundResult = RoundTable();

    private List<Championship> championships = Championships.Load();
    // The round the running session was started for, by its launch time: once the session has
    // ended and its results are read, a round that got no race is set back to be raced.
    private (string Name, DateTimeOffset Launched)? roundSession;
    private bool roundSessionEnded, championshipFilling;

    private void BuildChampionshipsPage()
    {
        var page = Page("Championships", "Drive", "Championships", 1300);
        Section(page, "Championship");
        championship.Width = 340;
        AutomationPropertiesName(championship, "Championship");
        page.Add(Ui.Row(championship, newChampionship, renameChampionship, deleteChampionship));
        championshipSummary.Margin = new Thickness(0, 0, 0, 8);
        page.Add(championshipSummary);
        foreach (var system in PointsSystem.All) championshipPoints.Items.Add(new Option(PointsSystem.Key(system.Points), system.Name));
        Field(page, "Points", championshipPoints);
        Field(page, "Race settings", championshipRace);
        page.Add(Ui.Row(championshipUseRace));
        startRoundVr.SetResourceReference(StyleProperty, "LaunchPrimary");
        startRound.SetResourceReference(StyleProperty, "Launch");
        page.Add(Ui.Row(startRoundVr, startRound));
        page.Add(Ui.Hint("A championship is a run of quick races in one car of a series. New… starts one with Quick drive's series, car and race settings; " +
                         "add its tracks under Rounds. Start round sets Quick drive to the next round and starts rFactor in the race. When you have " +
                         "left the track, the race's result is added to the round, and points go to the classified finishers."));

        Section(page, "Rounds");
        roundTrack.Width = 340;
        AutomationPropertiesName(roundTrack, "Track to add");
        page.Add(Ui.Row(roundTrack, addRound));
        roundsList.Height = 230;
        page.Add(roundsList);
        page.Add(Ui.Row(removeRound, roundUp, roundDown, clearRound));
        page.Add(Ui.Hint("The rounds are raced in this order. Clear result sets a round back to be raced again."));

        Section(page, "Championship standings");
        championshipStandings.Height = 270;
        page.Add(championshipStandings);

        Section(page, "Round result");
        page.Add(roundTitle);
        roundResult.Height = 270;
        page.Add(roundResult);

        championship.SelectionChanged += (_, _) => { if (!championshipFilling && !WindowClosing) ShowChampionship(); };
        championshipPoints.SelectionChanged += (_, _) => { if (!championshipFilling && !WindowClosing) ChangePoints(); };
        roundsList.SelectionChanged += (_, _) => { if (!championshipFilling && !WindowClosing) { ShowRoundResult(); EnableChampionshipButtons(); } };
        newChampionship.Click += (_, _) => NewChampionship();
        renameChampionship.Click += (_, _) => RenameChampionship();
        deleteChampionship.Click += (_, _) => DeleteChampionship();
        championshipUseRace.Click += (_, _) => UseDriveRaceSettings();
        addRound.Click += (_, _) => AddRound();
        removeRound.Click += (_, _) => RemoveRound();
        roundUp.Click += (_, _) => MoveRound(-1);
        roundDown.Click += (_, _) => MoveRound(1);
        clearRound.Click += (_, _) => ClearRoundResult();
        startRound.Click += (_, _) => StartRound(false);
        startRoundVr.Click += (_, _) => StartRound(true);
        Ui.Tip(championshipUseRace, "Takes opponents, race length, AI strength and the other race settings from Quick drive for the rounds to come.");
        // Another launcher window may have changed them: read them again whenever the page is opened.
        PageShown += key =>
        {
            if (WindowClosing || key != "Championships") return;
            championships = Championships.Load();
            FillChampionships(Ui.Selected(championship));
        };
        FillChampionships(null);
    }

    // ---- showing ----
    private Championship? SelectedChampionship() => Championships.Find(championships, Ui.Selected(championship));

    private int? SelectedRoundIndex() => roundsList.SelectedRow?.Tag is int index ? index : null;

    private void FillChampionships(string? select, int? selectRound = null)
    {
        if (WindowClosing) return;
        championshipFilling = true;
        try
        {
            championship.Items.Clear();
            championship.Items.Add(new Option("", championships.Count == 0 ? "No championships yet" : "Choose a championship"));
            foreach (var c in championships) championship.Items.Add(new Option(c.Name, c.Name));
            if (select is null || !Ui.SelectValue(championship, select)) championship.SelectedIndex = championships.Count == 1 ? 1 : 0;
        }
        finally { championshipFilling = false; }
        ShowChampionship(selectRound);
    }

    private bool HasMod(string rfm) => content?.Mods.Any(m => m.File.Equals(rfm, StringComparison.OrdinalIgnoreCase)) == true;

    private string ChampionshipModLabel(Championship c) =>
        content?.Mods.FirstOrDefault(m => m.File.Equals(c.Mod, StringComparison.OrdinalIgnoreCase))?.Label ?? Path.GetFileNameWithoutExtension(c.Mod);

    private string ChampionshipCarLabel(Championship c) =>
        (HasMod(c.Mod) ? content!.Cars(c.Mod).FirstOrDefault(i => i.Path.Equals(c.Car, StringComparison.OrdinalIgnoreCase))?.Label : null)
        ?? Path.GetFileNameWithoutExtension(c.Car);

    private Dictionary<string, string> RoundTrackLabels(Championship c) =>
        HasMod(c.Mod) ? content!.Tracks(c.Mod, c.Car).GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Label, StringComparer.OrdinalIgnoreCase)
            : new(StringComparer.OrdinalIgnoreCase);

    private static string RoundLabel(Dictionary<string, string> labels, ChampionshipRound round, RoundResult? result = null) =>
        labels.TryGetValue(round.Track, out var label) ? label : (result?.Track ?? Path.GetFileNameWithoutExtension(round.Track)) + "  (not in this rFactor folder)";

    private void ShowChampionship(int? selectRound = null)
    {
        if (WindowClosing) return;
        var c = SelectedChampionship();
        var keepRound = selectRound ?? SelectedRoundIndex();
        var outer = championshipFilling;
        championshipFilling = true;
        try
        {
            // Points
            championshipPoints.IsEnabled = c is not null;
            for (var i = championshipPoints.Items.Count - 1; i >= PointsSystem.All.Length; --i) championshipPoints.Items.RemoveAt(i);
            if (c is null) championshipPoints.SelectedIndex = -1;
            else if (!Ui.SelectValue(championshipPoints, PointsSystem.Key(c.Points)))
            {
                championshipPoints.Items.Add(new Option(PointsSystem.Key(c.Points), PointsSystem.Label(c.Points)));
                Ui.SelectValue(championshipPoints, PointsSystem.Key(c.Points));
            }
            // Tracks to add: the series's, for the championship's car.
            roundTrack.Items.Clear();
            if (c is not null && HasMod(c.Mod))
                foreach (var item in content!.Tracks(c.Mod, c.Car).OrderBy(i => i.Label, StringComparer.InvariantCultureIgnoreCase)) roundTrack.Items.Add(new Option(item.Path, item.Label));
            if (roundTrack.Items.Count > 0) roundTrack.SelectedIndex = 0;

            var labels = c is null ? new Dictionary<string, string>() : RoundTrackLabels(c);
            var rounds = new List<ListRow>();
            if (c is not null)
            {
                var next = c.NextRound;
                for (var i = 0; i < c.Rounds.Count; ++i)
                {
                    var round = c.Rounds[i];
                    var result = round.Result;
                    var player = result?.Player;
                    var raced = result is not null ? result.Started.ToLocalTime().ToString("g") + (result.Finished ? "" : " (left early)")
                        : round.Launched is { } launched ? "Started " + launched.ToLocalTime().ToString("t")
                        : i == next ? "Next" : "";
                    var row = ListRow.Of(i, ((i + 1).ToString(CultureInfo.CurrentCulture), i), (RoundLabel(labels, round, result), null),
                        (result?.Winner?.Name ?? "", null), (player is null ? "" : result!.PlaceText(player), player is null ? null : result!.Place(player) ?? 999),
                        (player is null ? "" : result!.Points(player, c.Points).ToString(CultureInfo.CurrentCulture), null), (raced, result?.Started.Ticks));
                    row.Bold = i == next;
                    rounds.Add(row);
                }
            }
            roundsList.Fill(rounds);
            if (keepRound is { } keep) roundsList.SelectTag(t => t is int i && i == keep);

            var standings = c?.Standings() ?? [];
            championshipStandings.Fill(StandingRows(standings));

            championshipRace.Text = c is null ? "—" : RaceText(c.Race);
            championshipSummary.Text = ChampionshipSummary(c, standings, labels);
        }
        finally { championshipFilling = outer; }
        ShowRoundResult();
        EnableChampionshipButtons();
    }

    private string ChampionshipSummary(Championship? c, List<Standing> standings, Dictionary<string, string> labels)
    {
        if (c is null)
            return championships.Count == 0 ? "New… starts a championship with the series and car chosen on Quick drive." : "Choose a championship, or start a new one.";
        var parts = new List<string> { ChampionshipModLabel(c), ChampionshipCarLabel(c), $"{c.Raced} of {c.Rounds.Count} round(s) raced" };
        if (!HasMod(c.Mod) && content is not null) parts.Add("its series is not in this rFactor folder");
        var text = string.Join("  ·  ", parts) + ".";
        var you = standings.FirstOrDefault(s => s.Player);
        var leader = standings.FirstOrDefault();
        if (c.Complete && leader is not null)
            text += leader.Player ? $" You are the champion, with {Points(leader.Points)}." : $" Champion: {leader.Name}, {Points(leader.Points)}" +
                (you is null ? "." : $"; you are {Ordinal(you.Position)} with {Points(you.Points)}.");
        else if (you is not null && leader is not null)
            text += you.Position == 1 ? $" You lead with {Points(you.Points)}." : $" You are {Ordinal(you.Position)} with {Points(you.Points)}, {leader.Points - you.Points} behind {leader.Name}.";
        if (c.NextRound is var next and >= 0) text += $" Next: round {next + 1}, {RoundLabel(labels, c.Rounds[next]).Replace("  (not in this rFactor folder)", "")}.";
        else if (c.Rounds.Count == 0) text += " Add its tracks under Rounds.";
        return text;
    }

    private static string Points(int n) => n == 1 ? "1 point" : $"{n} points";

    private static string Ordinal(int n) => n + (n % 100 is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });

    // "12 opponents · 10 laps · AI 95% · standing start · damage 100%"; the profile's own where unset.
    private string RaceText(RaceSettings? race)
    {
        if (race is null || RaceSettings.Fields.All(f => f.Get(race) is null)) return "The profile's own race settings.";
        static string? Choice(ComboBox box, int? value) => value is { } v ? Ui.Options(box).FirstOrDefault(o => o.Value == v.ToString(CultureInfo.InvariantCulture))?.Label : null;
        var parts = new List<string>();
        if (race.Opponents is { } opponents) parts.Add(opponents == 1 ? "1 opponent" : $"{opponents} opponents");
        parts.Add(race.RaceEnd switch
        {
            1 when race.Laps is { } laps => $"{laps} laps",
            2 when race.Minutes is { } minutes => $"{minutes} min",
            3 when race.Laps is { } laps && race.Minutes is { } minutes => $"{laps} laps or {minutes} min",
            0 => "a share of the real race distance",
            _ => "",
        });
        if (race.AiStrength is { } strength) parts.Add($"AI {strength}%");
        if (Choice(raceFields.Formation, race.Formation) is { } formation) parts.Add(formation.ToLower(CultureInfo.CurrentCulture));
        if (race.StartTime is { } startTime) parts.Add("time of day: " + RaceSettings.TimeOfDay(startTime).ToLower(CultureInfo.CurrentCulture));
        if (race.Damage is { } damage) parts.Add($"damage {damage}%");
        if (race.Flags is { } flags && Choice(raceFields.Flags, flags) is { } flagText) parts.Add("flags: " + flagText.ToLower(CultureInfo.CurrentCulture));
        return string.Join("  ·  ", parts.Where(p => p.Length > 0)) + ".";
    }

    internal static SortableList StandingsTable() => new("ChampionshipStandings", ("Pos", 50), ("Driver", 210), ("Car", 250), ("Points", 70),
        ("Wins", 56), ("Podiums", 72), ("Races", 60), ("Best", 60));
    internal static SortableList RoundTable() => new("RoundResult", ("Pos", 50), ("Driver", 200), ("Car", 240), ("Laps", 56), ("Best lap", 86),
        ("Result", 130), ("Points", 64));
    internal static SortableList RoundsTable() => new("RoundsList", false, ("Round", 64), ("Track", 270), ("Winner", 190), ("You", 64), ("Your points", 90), ("Raced", 150));

    internal static IEnumerable<ListRow> StandingRows(IEnumerable<Standing> standings) => standings.Select(s =>
            {
                var row = ListRow.Of(s, (s.Position.ToString(CultureInfo.CurrentCulture), s.Position), (s.Name, null), (s.Car, null),
                    (s.Points.ToString(CultureInfo.CurrentCulture), s.Points), (s.Wins.ToString(CultureInfo.CurrentCulture), s.Wins),
                    (s.Podiums.ToString(CultureInfo.CurrentCulture), s.Podiums), (s.Races.ToString(CultureInfo.CurrentCulture), s.Races), (s.BestText, s.Best ?? 999));
                row.Bold = s.Player;
                return row;
            });

    internal static IEnumerable<ListRow> ResultRows(Championship? c, RoundResult? result)
    {
        var rows = new List<ListRow>();
        if (c is not null && result is not null)
            foreach (var entry in result.Entries)
            {
                var place = result.Place(entry);
                var status = place is not null ? entry.FinishTime is { } time && entry.Status.Equals("Finished Normally", StringComparison.OrdinalIgnoreCase)
                    ? RaceResults.FormatTime(time) : entry.Status is "" or "None" ? "Running" : entry.Status : result.PlaceText(entry);
                var row = ListRow.Of(entry, (place is { } p ? p.ToString(CultureInfo.CurrentCulture) : "—", place ?? 999), (entry.Name, null),
                    (ModCatalog.FirstNonEmpty(entry.VehName, Path.GetFileNameWithoutExtension(entry.VehFile)), null),
                    (entry.Laps.ToString(CultureInfo.CurrentCulture), entry.Laps), (RaceResults.FormatTime(entry.BestLap), entry.BestLap),
                    (status, null), (result.Points(entry, c.Points).ToString(CultureInfo.CurrentCulture), result.Points(entry, c.Points)));
                row.Bold = entry.Player;
                rows.Add(row);
            }
        return rows;
    }

    private void ShowRoundResult()
    {
        if (WindowClosing) return;
        var c = SelectedChampionship();
        var index = SelectedRoundIndex();
        var result = c is not null && index is { } i && i < c.Rounds.Count ? c.Rounds[i].Result : null;
        roundResult.Fill(ResultRows(c, result));
        roundTitle.Text = c is null || index is not { } n || n >= c.Rounds.Count ? "Select a raced round to see its result."
            : result is null ? $"Round {n + 1} has not been raced yet."
            : $"Round {n + 1}: {RoundLabel(RoundTrackLabels(c), c.Rounds[n], result).Replace("  (not in this rFactor folder)", "")}, {result.Started.ToLocalTime():g}" + (result.Finished ? "." : ". The race was left before the finish; it counts as it stood.");
    }

    private void EnableChampionshipButtons()
    {
        if (WindowClosing) return;
        var c = SelectedChampionship();
        var index = SelectedRoundIndex();
        var running = supervisor is not null || findingPreviews || previewBatch is not null;
        renameChampionship.IsEnabled = deleteChampionship.IsEnabled = c is not null;
        newChampionship.IsEnabled = content is not null && Ui.Selected(mod) is not null && Ui.Selected(car) is not null;
        championshipUseRace.IsEnabled = c is not null && SelectedInstall() is not null && Ui.Selected(profile) is not null;
        addRound.IsEnabled = roundTrack.IsEnabled = c is not null && roundTrack.Items.Count > 0 && c.Rounds.Count < Championship.RoundLimit;
        removeRound.IsEnabled = c is not null && index is not null && !RoundRunning(c, index.Value);
        roundUp.IsEnabled = c is not null && index is > 0 && !running;
        roundDown.IsEnabled = c is not null && index is { } down && down < c.Rounds.Count - 1 && !running;
        clearRound.IsEnabled = c is not null && index is { } i && i < c.Rounds.Count && c.Rounds[i].Result is not null;
        var next = c?.NextRound ?? -1;
        var text = next >= 0 ? $"Start round {next + 1}" : "Start round";
        if (startRound.Text != text)
        {
            startRound.Text = text;
            startRoundVr.Text = text + " in VR";
        }
        var ready = !running && c is not null && next >= 0 && content is not null && Ui.Selected(profile) is not null && HasMod(c.Mod) &&
                    SelectedInstall() is { } game && Installations.Problem(game) is null;
        startRound.IsEnabled = startRoundVr.IsEnabled = ready;
    }

    private bool RoundRunning(Championship c, int index) =>
        supervisor is not null && roundSession is { } session && session.Name.Equals(c.Name, StringComparison.CurrentCultureIgnoreCase) &&
        index < c.Rounds.Count && c.Rounds[index].Launched == session.Launched;

    // ---- changing ----
    // Reads the list again (another launcher window may have saved), changes the named championship
    // and saves; null when it is gone or could not be saved (the notice says why).
    private Championship? UpdateChampionship(string name, Func<Championship, Championship?> change, int? selectRound = null)
    {
        try
        {
            var list = Championships.Load();
            if (Championships.Find(list, name) is not { } current) { notice.Text = $"The championship {name} is no longer there."; championships = list; FillChampionships(null); return null; }
            if (change(current) is not { } updated) return null;
            var saved = Championships.Replace(list, updated, current.Name);
            Championships.Save(saved);
            championships = saved;
            FillChampionships(updated.Name, selectRound);
            return updated;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            notice.Text = "The championship could not be saved: " + error.Message;
            return null;
        }
    }

    private void NewChampionship(string? name = null)
    {
        if (content is null || Ui.Selected(mod) is not { } rfm || Ui.Selected(car) is not { } vehicle) return;
        if (name is null)
        {
            var label = (mod.SelectedItem as Option)?.Label ?? "New";
            var suggestion = (label.Length > Championship.NameLimit - 13 ? label[..(Championship.NameLimit - 13)] : label) + " championship";
            for (var n = 2; Championships.Find(championships, suggestion) is not null; ++n) suggestion = $"{label[..Math.Min(label.Length, Championship.NameLimit - 16)]} championship {n}";
            if (ModernDialog.AskName(this, "New championship", "Name of the championship:", suggestion, Championship.NameLimit, "Create") is not { } typed) return;
            name = typed;
        }
        name = name.Trim();
        var list = Championships.Load();
        if (Championships.Find(list, name) is not null) { notice.Text = $"There is already a championship called {name}."; return; }
        var rounds = Ui.Selected(track) is { } layout ? new List<ChampionshipRound> { new(layout) } : [];
        var created = new Championship(name, rfm, vehicle, [.. PointsSystem.All[0].Points], CurrentRace(), rounds, DateTimeOffset.Now);
        if (!created.Valid) { notice.Text = $"A championship name must be 1 to {Championship.NameLimit} characters."; return; }
        try
        {
            var saved = Championships.Replace(list, created);
            Championships.Save(saved);
            championships = saved;
            FillChampionships(created.Name);
            notice.Text = $"Created the championship {created.Name}" + (rounds.Count > 0 ? ", with Quick drive's track as round 1. Add more tracks under Rounds." : ". Add its tracks under Rounds.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            notice.Text = "The championship could not be saved: " + error.Message;
        }
    }

    private void RenameChampionship(string? name = null)
    {
        if (SelectedChampionship() is not { } c) return;
        if (name is null)
        {
            if (ModernDialog.AskName(this, "Rename championship", "New name of the championship:", c.Name, Championship.NameLimit, "Rename") is not { } typed) return;
            name = typed;
        }
        name = name.Trim();
        if (name == c.Name) return;
        if (!name.Equals(c.Name, StringComparison.CurrentCultureIgnoreCase) && Championships.Find(Championships.Load(), name) is not null)
        {
            notice.Text = $"There is already a championship called {name}.";
            return;
        }
        if (UpdateChampionship(c.Name, current => current with { Name = name }) is { } renamed)
        {
            if (roundSession is { } session && session.Name.Equals(c.Name, StringComparison.CurrentCultureIgnoreCase)) roundSession = (renamed.Name, session.Launched);
            notice.Text = $"Renamed the championship to {renamed.Name}.";
        }
    }

    private void DeleteChampionship(bool confirm = true)
    {
        if (SelectedChampionship() is not { } c) return;
        if (confirm && !ModernDialog.Confirm(this, $"Delete the championship {c.Name}" + (c.Raced > 0 ? $" and the results of its {c.Raced} raced round(s)?" : "?") +
                "\n\nrFactor's own results files and Lap times keep the races.", "Delete championship", "Delete")) return;
        try
        {
            var saved = Championships.Remove(Championships.Load(), c.Name);
            Championships.Save(saved);
            championships = saved;
            FillChampionships(null);
            notice.Text = $"Deleted the championship {c.Name}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            notice.Text = "The championship could not be deleted: " + error.Message;
        }
    }

    private void ChangePoints()
    {
        if (SelectedChampionship() is not { } c || Ui.Selected(championshipPoints) is not { } key) return;
        var system = PointsSystem.All.FirstOrDefault(s => PointsSystem.Key(s.Points) == key)?.Points;
        if (system is null || system.SequenceEqual(c.Points)) return;
        if (UpdateChampionship(c.Name, current => current with { Points = [.. system] }) is { } updated)
            notice.Text = $"{updated.Name} now scores {PointsSystem.Label(updated.Points)}; the standings are counted again.";
    }

    private void UseDriveRaceSettings()
    {
        if (SelectedChampionship() is not { } c) return;
        var race = CurrentRace();
        if (UpdateChampionship(c.Name, current => current with { Race = race }) is { } updated)
            notice.Text = $"{updated.Name} uses Quick drive's race settings from the next round.";
    }

    private void AddRound()
    {
        if (SelectedChampionship() is not { } c || Ui.Selected(roundTrack) is not { } layout) return;
        if (c.Rounds.Count >= Championship.RoundLimit) { notice.Text = $"A championship has at most {Championship.RoundLimit} rounds."; return; }
        var label = (roundTrack.SelectedItem as Option)?.Label ?? layout;
        if (UpdateChampionship(c.Name, current => current.Rounds.Count >= Championship.RoundLimit ? null : current.WithRounds(current.Rounds.Append(new ChampionshipRound(layout))),
                c.Rounds.Count) is { } updated)
            notice.Text = $"Added {label} as round {updated.Rounds.Count} of {updated.Name}.";
    }

    private void RemoveRound(bool confirm = true)
    {
        if (SelectedChampionship() is not { } c || SelectedRoundIndex() is not { } index || index >= c.Rounds.Count) return;
        var round = c.Rounds[index];
        if (confirm && round.Result is not null && !ModernDialog.Confirm(this, $"Remove round {index + 1} and its result from {c.Name}?", "Remove round", "Remove")) return;
        if (UpdateChampionship(c.Name, current => current.WithRounds(current.Rounds.Where((r, i) => !(i == index && r == round)))) is { } updated)
            notice.Text = $"Removed round {index + 1} from {updated.Name}.";
    }

    private void MoveRound(int by)
    {
        if (SelectedChampionship() is not { } c || SelectedRoundIndex() is not { } index) return;
        var to = index + by;
        if (to < 0 || to >= c.Rounds.Count) return;
        UpdateChampionship(c.Name, current =>
        {
            if (to >= current.Rounds.Count || index >= current.Rounds.Count) return null;
            var rounds = current.Rounds.ToList();
            (rounds[index], rounds[to]) = (rounds[to], rounds[index]);
            return current.WithRounds(rounds);
        }, to);
    }

    private void ClearRoundResult(bool confirm = true)
    {
        if (SelectedChampionship() is not { } c || SelectedRoundIndex() is not { } index || index >= c.Rounds.Count || c.Rounds[index].Result is null) return;
        if (confirm && !ModernDialog.Confirm(this, $"Clear the result of round {index + 1}, to race it again?\n\nThe race stays in Lap times.", "Clear result", "Clear")) return;
        if (UpdateChampionship(c.Name, current => index < current.Rounds.Count ? current.WithRound(index, current.Rounds[index] with { Launched = null, Result = null }) : null,
                index) is { } updated)
            notice.Text = $"Round {index + 1} of {updated.Name} is to be raced again.";
    }

    // ---- racing ----
    // Quick drive set to the next round: its series, car and track, a race, and the championship's
    // race settings. Null when something is missing from this install (the notice says what).
    private int? PrepareRound(Championship c)
    {
        var index = c.NextRound;
        if (index < 0 || content is null) return null;
        var round = c.Rounds[index];
        var missing = new List<string>();
        if (!(Ui.Selected(mod)?.Equals(c.Mod, StringComparison.OrdinalIgnoreCase) ?? false) && !Ui.SelectValue(mod, c.Mod)) missing.Add("its series");
        else
        {
            if (!(Ui.Selected(car)?.Equals(c.Car, StringComparison.OrdinalIgnoreCase) ?? false) && !Ui.SelectValue(car, c.Car)) missing.Add("its car");
            if (!(Ui.Selected(track)?.Equals(round.Track, StringComparison.OrdinalIgnoreCase) ?? false) && !Ui.SelectValue(track, round.Track)) missing.Add($"the track of round {index + 1}");
        }
        if (missing.Count > 0)
        {
            notice.Text = $"{c.Name}: {string.Join(" and ", missing)} {(missing.Count == 1 ? "is" : "are")} not in this rFactor folder.";
            return null;
        }
        Ui.SelectValue(start, StartModes.Race);
        if (c.Race is { } race) ShowRace(race.Over(raceProfile));
        RememberSelection();
        return index;
    }

    private void StartRound(bool vr)
    {
        if (SelectedChampionship() is not { } c || PrepareRound(c) is not { } index) return;
        var launched = DateTimeOffset.Now;
        Launch(vr);
        if (supervisor is null) { EnableActions(); return; } // Launch said why
        var name = c.Name;
        if (UpdateChampionship(name, current => index < current.Rounds.Count && current.Rounds[index].Track.Equals(c.Rounds[index].Track, StringComparison.OrdinalIgnoreCase)
                ? current.WithRound(index, current.Rounds[index] with { Launched = launched }) : null, index) is not null)
        {
            roundSession = (name, launched);
            roundSessionEnded = false;
        }
        notice.Text = $"Starting round {index + 1} of {name}" + (vr ? " in VR…" : "…");
        EnableActions();
    }

    // Each launched round without a result takes its race from the results read (times). After a
    // round's session, a round that got none is set back to be raced; the notice says how it went.
    private void AttachChampionshipResults()
    {
        if (WindowClosing || content is null || timesGame is null || timesGame != SelectedInstall()) return;
        var sessionEnded = roundSessionEnded && supervisor is null;
        var waiting = championships.Any(c => c.Rounds.Any(r => r is { Result: null, Launched: not null }));
        if (!waiting && !sessionEnded) return;
        List<Championship> list;
        try { list = Championships.Load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }
        var messages = new List<string>();
        var changed = false;
        for (var n = 0; n < list.Count; ++n)
        {
            var (updated, attached) = list[n].Attach(times, content.ResultsTrack);
            if (attached.Count == 0) continue;
            list[n] = updated;
            changed = true;
            var standings = updated.Standings();
            foreach (var index in attached)
            {
                var result = updated.Rounds[index].Result!;
                var you = result.Player;
                var place = you is null ? "" : result.Place(you) is { } p ? $"you finished P{p}, {Points(result.Points(you, updated.Points))}" : "you retired";
                var position = standings.FirstOrDefault(s => s.Player);
                messages.Add($"{updated.Name}, round {index + 1}: {place}" + (position is null ? "." : $"; {Ordinal(position.Position)} in the championship with {Points(position.Points)}."));
            }
        }
        if (sessionEnded && roundSession is { } session)
        {
            var at = list.FindIndex(c => c.Name.Equals(session.Name, StringComparison.CurrentCultureIgnoreCase));
            var round = at < 0 ? -1 : list[at].Rounds.FindIndex(r => r.Launched == session.Launched);
            if (round >= 0 && list[at].Rounds[round].Result is null)
            {
                list[at] = list[at].WithRound(round, list[at].Rounds[round] with { Launched = null });
                changed = true;
                messages.Add($"{list[at].Name}: no race result came back for round {round + 1}, so it is still to be raced.");
            }
            roundSession = null;
            roundSessionEnded = false;
        }
        if (!changed) return;
        try
        {
            Championships.Save(list);
            championships = Championships.Load();
            FillChampionships(Ui.Selected(championship));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            messages.Add("The championship could not be saved: " + error.Message);
        }
        if (messages.Count > 0) notice.Text = (sessionEnded && notice.Text.Length > 0 ? notice.Text + " " : "") + string.Join(" ", messages);
    }

    // ---- self-test hooks: the same paths as the buttons, without the dialogs ----
    internal Championship? NewChampionshipForTest(string name) { NewChampionship(name); return SelectedChampionship(); }
    internal void RenameChampionshipForTest(string name) => RenameChampionship(name);
    internal void DeleteChampionshipForTest() => DeleteChampionship(false);
    internal Championship? SelectedChampionshipForTest() => SelectedChampionship();

    internal Championship? AddRoundForTest(string layout)
    {
        if (!Ui.SelectValue(roundTrack, layout)) throw new ArgumentException(layout);
        AddRound();
        return SelectedChampionship();
    }

    internal void SelectRoundForTest(int index) => roundsList.SelectTag(t => t is int i && i == index);

    internal Championship? MoveRoundForTest(int index, int by) { SelectRoundForTest(index); MoveRound(by); return SelectedChampionship(); }
    internal Championship? RemoveRoundForTest(int index) { SelectRoundForTest(index); RemoveRound(false); return SelectedChampionship(); }
    internal Championship? ClearRoundForTest(int index) { SelectRoundForTest(index); ClearRoundResult(false); return SelectedChampionship(); }
    internal int? PrepareRoundForTest() => SelectedChampionship() is { } c ? PrepareRound(c) : null;
    internal bool StartRoundEnabledForTest => startRound.IsEnabled;
    internal string StartRoundTextForTest => startRound.Text;

    // A round launched at that time, as Start round marks it, and the session over: the results
    // read are matched as after a real one.
    internal Championship? FinishRoundForTest(DateTimeOffset launched, ResultsLibrary library)
    {
        if (SelectedChampionship() is not { } c || c.NextRound < 0) return null;
        var index = c.NextRound;
        UpdateChampionship(c.Name, current => current.WithRound(index, current.Rounds[index] with { Launched = launched }));
        roundSession = (c.Name, launched);
        roundSessionEnded = true;
        var (keptTimes, keptGame) = (times, timesGame);
        times = library;
        timesGame = SelectedInstall();
        try { AttachChampionshipResults(); }
        finally { (times, timesGame) = (keptTimes, keptGame); }
        return SelectedChampionship();
    }

    internal (int Rounds, int Standings, int ResultRows, string Summary, string RoundTitle) ChampionshipViewForTest() =>
        (roundsList.Items.Count, championshipStandings.Items.Count, roundResult.Items.Count, championshipSummary.Text, roundTitle.Text);

    internal string? ChampionshipCellForTest(string list, int row, int column)
    {
        var view = list switch { "rounds" => roundsList, "standings" => championshipStandings, _ => roundResult };
        return row < view.Items.Count && view.Items[row] is ListRow item && column < item.Cells.Length ? item.Cells[column] : null;
    }
}
