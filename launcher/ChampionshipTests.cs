namespace RFactor1VR;

// Custom championships (Championships.cs): scoring, standings with their tie-break, the round's race
// found in the archived results, and the saved list.
internal static class ChampionshipTests
{
    private const string Track = "Toban Raceway Park Short", Car = "0400010.VEH";
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1796724833);

    public static void Run(string data, Action<bool, string> check)
    {
        Section(check, "scoring", () => Scoring(check));
        Section(check, "standings", () => Standings(check));
        Section(check, "results", () => Results(check));
        Section(check, "storage", () => Storage(data, check));
    }

    private static void Section(Action<bool, string> check, string name, Action body)
    {
        try { body(); }
        catch (Exception e) { check(false, $"championship {name}: threw {e.GetType().Name}: {e.Message}"); }
    }

    internal static ResultDriver Driver(string name, int position, string status = "Finished Normally", bool player = false, string? car = null, int laps = 5) =>
        new(name, car ?? (player ? Car : "07267.VEH"), player ? "WRC Subaru#01" : "Rival " + name, "", "STI", "", "", player, position, position, position, laps, 0,
            status, "", 80 + position, 400 + position, [], []);

    internal static ResultFile Race(string path, DateTimeOffset started, string track = Track, string kind = "Race", params ResultDriver[] drivers) =>
        new(path, "Race Weekend", "Player", started, "WRC_SUBARU.rfm", "", "Toban Raceway Park", track, "", 2603.8, "1.255", [new ResultSession(kind, started, 5, 0, drivers)]);

    private static RoundResult Result(params RoundEntry[] entries) => new("r.xml", Start, Track, [.. entries]);
    private static RoundEntry Entry(string name, int position, string status = "Finished Normally", bool player = false) =>
        RoundEntry.From(Driver(name, position, status, player));

    private static void Scoring(Action<bool, string> check)
    {
        var result = Result(Entry("A", 1), Entry("B", 2, "DNF"), Entry("You", 3, player: true), Entry("C", 4, "DQ"), Entry("D", 5, "None"));
        var f1 = PointsSystem.All[0].Points;
        check(result.Classification.Select(e => e.Name).SequenceEqual(["A", "You", "D"]) && result.Place(result.Player!) == 2 &&
              result.Points(result.Player!, f1) == 18 && result.Points(result.Entries[1], f1) == 0 && result.PlaceText(result.Entries[1]) == "DNF" &&
              result.PlaceText(result.Entries[3]) == "DQ" && result.Winner?.Name == "A",
            "retirements and disqualifications score nothing, and the finishers behind them move up");
        check(result.Finished && !Result(Entry("A", 1, "None"), Entry("You", 2, "None", true)).Finished,
            "a race is finished once someone took the flag; one left early still counts as it stood");
        var tail = Result([.. Enumerable.Range(1, 12).Select(i => Entry("P" + i, i))]);
        check(tail.Points(tail.Entries[9], f1) == 1 && tail.Points(tail.Entries[10], f1) == 0, "points end where the system ends");
        check(PointsSystem.Label([25, 18, 15, 12, 10, 8, 6, 4, 2, 1]) == PointsSystem.All[0].Name && PointsSystem.Label([3, 2, 1]) == "3, 2, 1",
            "a points system is named, or listed when it is not one of the offered");
    }

    private static Championship Season(params RoundResult?[] results) =>
        new("Test", "WRC_SUBARU.rfm", @"GAMEDATA\VEHICLES\WRC\0400010.VEH", [10, 8, 6, 5, 4, 3, 2, 1], null,
            [.. results.Select((r, i) => new ChampionshipRound($@"GAMEDATA\LOCATIONS\T{i}.SCN", r is null ? null : Start, r))], Start);

    private static void Standings(Action<bool, string> check)
    {
        // A and B tie on points (10 + 6 and 8 + 8): A has a win, so A is ahead. The player is "Player",
        // then "You renamed".
        var season = Season(
            Result(Entry("A", 1), Entry("B", 2), Entry("D", 3), Entry("Player", 4, player: true)),
            Result(Entry("You renamed", 1, player: true), Entry("B", 2), Entry("A", 3, "None"), Entry("C", 4, "DNF"), Entry("D", 5)),
            null);
        var standings = season.Standings();
        check(standings.Select(s => (s.Position, s.Name, s.Points)).SequenceEqual([(1, "A", 16), (2, "B", 16), (3, "You renamed", 15), (4, "D", 11), (5, "C", 0)]),
            "standings: points, then wins, then second places (" + string.Join(", ", standings.Select(s => $"{s.Position} {s.Name} {s.Points}")) + ")");
        var you = standings[2];
        check(you is { Player: true, Wins: 1, Podiums: 1, Races: 2, Retired: 0, Best: 1 } && standings[4] is { Races: 1, Retired: 1, BestText: "DNF" },
            "the player is one driver across rounds whatever the profile's name; wins, podiums, races and retirements are counted");
        check(season is { Raced: 2, NextRound: 2, Complete: false } && Season().NextRound == -1 && Season(Result(Entry("A", 1))).Complete,
            "the next round is the first without a result");
        var twins = Season(Result(Entry("K Block", 1), RoundEntry.From(Driver("K Block", 2, car: "040033.VEH"))), Result(Entry("K Block", 1)));
        check(twins.Standings() is [{ Name: "K Block", Points: 20, Races: 2 }, { Name: "K Block", Points: 8, Races: 1 }],
            "two cars that name the same driver are two drivers");
        var swapped = season.WithRounds(season.Rounds.AsEnumerable().Reverse());
        check(swapped.NextRound == 0 && swapped.Standings().Select(s => (s.Points, s.Player)).SequenceEqual(standings.Select(s => (s.Points, s.Player))),
            "reordering rounds changes what is next, not the standings");
    }

    private static void Results(Action<bool, string> check)
    {
        var launched = Start;
        // rFactor lists the drivers in their slots' order, not by position.
        var raced = Race("c.xml", launched + TimeSpan.FromMinutes(5), drivers: [Driver("Ana", 2, player: true), Driver("Third", 3), Driver("Rival", 1)]);
        var library = new ResultsLibrary([
            Race("a.xml", launched - TimeSpan.FromHours(1), drivers: [Driver("Ana", 1, player: true)]),                         // before the launch
            Race("b.xml", launched + TimeSpan.FromMinutes(1), kind: "Practice1", drivers: [Driver("Ana", 1, player: true)]),     // not a race
            Race("b2.xml", launched + TimeSpan.FromMinutes(2), drivers: [Driver("Ana", 1, player: true, laps: 0), Driver("Rival", 2, laps: 0)]), // no lap done
            Race("b3.xml", launched + TimeSpan.FromMinutes(3), track: "Mills", drivers: [Driver("Ana", 1, player: true)]),       // another track
            Race("b4.xml", launched + TimeSpan.FromMinutes(4), drivers: [Driver("Ana", 1, player: false), Driver("X", 2, player: true, car: "OTHER.VEH")]), // another car
            raced,
            Race("d.xml", launched + TimeSpan.FromHours(13), drivers: [Driver("Ana", 1, player: true)]),                       // too late
        ]);
        var found = Championship.FindResult(library, launched, Track, Car);
        check(found is { ResultFile: "c.xml", Track: Track } && found.Player is { Name: "Ana", Position: 2 } && found.Winner?.Name == "Rival" &&
              found.Entries.Select(e => e.Name).SequenceEqual(["Rival", "Ana", "Third"]) &&
              found.Started == raced.Started,
            $"the round's race is the first one after the launch on its track with the player in its car, where a lap was done ({found?.ResultFile})");
        check(Championship.FindResult(library, launched + TimeSpan.FromMinutes(8), Track, Car) is null, "a race started before the launch (2 minutes allowed) is not the round's");

        var season = new Championship("Test", "WRC_SUBARU.rfm", @"GAMEDATA\VEHICLES\WRC\" + Car, [25, 18, 15], null,
            [new(@"GAMEDATA\LOCATIONS\TOBAN\TOBAN_SHORT.SCN", launched), new(@"GAMEDATA\LOCATIONS\TOBAN\TOBAN_SHORT.SCN", launched), new(@"GAMEDATA\LOCATIONS\MILLS\MILLS.SCN")], Start);
        string? Name(string scene) => scene.Contains("TOBAN") ? Track : scene.Contains("MILLS") ? "Mills" : null;
        var (updated, attached) = season.Attach(library, Name);
        check(attached.SequenceEqual([0]) && updated.Rounds[0].Result?.ResultFile == "c.xml" && updated.Rounds[1].Result is null && updated.Rounds[2].Result is null,
            "a launched round takes its race; the same race does not count twice, and a round not launched waits");
        var (again, none) = updated.Attach(library, Name);
        check(none.Count == 0 && ReferenceEquals(again, updated), "attaching again changes nothing");

        // The game's own results file, read as the Times tab reads it.
        var file = RaceResults.Parse(ResultsTests.Fixture(), @"C:\results\fixture.xml")!;
        var real = Championship.FindResult(new ResultsLibrary([file]), file.Started, file.Track, Car);
        check(real is { Entries.Count: 2 } && real.Player is { Name: "Ana Žagar", Position: 2, Grid: 2, Status: "Finished Normally", FinishTime: 170.0 } &&
              real.Winner?.Name == "Smith & Sons" && real.Points(real.Player, PointsSystem.All[0].Points) == 18,
            "a race from an rFactor results file scores its finishers");
    }

    private static void Storage(string data, Action<bool, string> check)
    {
        var before = LauncherSettings.DataDirectory;
        LauncherSettings.UseDataDirectory(Directory.CreateDirectory(Path.Combine(data, "championships")).FullName);
        try
        {
            var result = Result(Entry("A", 1), Entry("Ana", 2, player: true));
            var first = new Championship("Winter cup", "WRC_SUBARU.rfm", @"GAMEDATA\VEHICLES\WRC\0400010.VEH", [.. PointsSystem.All[0].Points],
                new RaceSettings(Opponents: 9, RaceEnd: 1, Laps: 5), [new(@"GAMEDATA\LOCATIONS\TOBAN\TOBAN_SHORT.SCN", Start, result), new(@"GAMEDATA\LOCATIONS\MILLS\MILLS.SCN")], Start);
            var second = first with { Name = "Autumn cup", Race = null, Rounds = [] };
            Championships.Save([first, second]);
            var loaded = Championships.Load();
            check(loaded.Select(c => c.Name).SequenceEqual(["Autumn cup", "Winter cup"]) && loaded[1].Points.SequenceEqual(first.Points) && loaded[1].Race == first.Race &&
                  loaded[1].Rounds.Count == 2 && loaded[1].Rounds[0].Result is { } back && back.Entries.SequenceEqual(result.Entries) && back.Started == Start &&
                  loaded[1].Rounds[1] == first.Rounds[1] && loaded[1].Standings().Select(s => s.Points).SequenceEqual([25, 18]),
                "championships are saved with their rounds and results, sorted by name");
            var renamed = Championships.Replace(loaded, loaded[1] with { Name = "Spring cup" }, "Winter cup");
            check(renamed.Select(c => c.Name).SequenceEqual(["Autumn cup", "Spring cup"]) && Championships.Remove(renamed, "spring CUP").Count == 1 &&
                  Championships.Find(renamed, "autumn cup")?.Name == "Autumn cup",
                "a rename replaces the old name; names match in any case");
            check(!(first with { Name = " Padded" }).Valid && !(first with { Points = [] }).Valid && !(first with { Car = "" }).Valid &&
                  !(first with { Rounds = [.. Enumerable.Repeat(new ChampionshipRound("T.SCN"), Championship.RoundLimit + 1)] }).Valid &&
                  !(first with { Race = new RaceSettings(Opponents: 99) }).Valid,
                "a championship needs a trimmed name, points, a car, at most the round limit and valid race settings");
            File.WriteAllText(Championships.PathFor, "[{\"Name\":\"\",\"Mod\":\"x\"}, {\"Name\":\"Kept\",\"Mod\":\"A.rfm\",\"Car\":\"B.VEH\",\"Points\":[3,2,1],\"Rounds\":[]}]");
            check(Championships.Load() is [{ Name: "Kept" }], "an invalid entry in the file is left out");
            File.WriteAllText(Championships.PathFor, "not json");
            check(Championships.Load().Count == 0, "an unreadable file reads as no championships");
        }
        finally { LauncherSettings.UseDataDirectory(before); }
    }
}
