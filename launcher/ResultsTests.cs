using System.Text;

namespace RFactor1VR;

// rFactor's results files (RaceResults.cs), the launcher's archive of them and the bests built from
// it (ResultsArchive.cs). The fixtures follow the game's own writer (Steam 1.255): its format
// strings, its unescaped names, its Windows-1252 text under an utf-8 declaration and the byte that
// may follow the closing tag.
internal static class ResultsTests
{
    public static void Run(string data, Action<bool, string> check)
    {
        Section(check, "parser", () => Parser(check));
        Section(check, "bests", () => Bests(check));
        Section(check, "archive", () => Archive(data, check));
        Section(check, "format", () => Format(check));
        Section(check, "statistics", () => Statistics(check));
    }

    // Driving statistics (DrivingStats.cs): own laps only, distance from the track length.
    private static void Statistics(Action<bool, string> check)
    {
        var first = File(Fixture(), "a.xml");
        var second = File(Fixture(started: 1796724833 + 86400, car: "0400020.VEH", carName: "WRC Subaru#02"), "b.xml");
        var library = new ResultsLibrary([first, second, File(Fixture(profile: "Other"), "c.xml")]);
        var mine = library.Sessions("Player").ToList();
        var one = DrivingTotals.Of(mine.Where(s => s.File == first));
        check(one is { Sessions: 2, Races: 1, Wins: 0, Podiums: 1, Finished: 1, Retired: 0, Laps: 5 } && Math.Abs(one.Kilometres - 5 * 2.6038) < 1e-9 &&
              Math.Abs(one.Seconds - (83.4567 + 83.8 + 85.0 + 83.2)) < 1e-9,
            $"a weekend counts the laps you drove (the AI's lap left out), their distance and lap times, and the race's podium: {one}");
        var all = DrivingTotals.Of(mine);
        check(all.Sessions == 4 && all.Laps == 10 && all.First == first.Sessions[0].Started && all.Last == second.Sessions[1].Started, "totals cover every session of the profile");
        check(all.Summary.StartsWith("4 sessions (2 races: 0 wins, 2 podiums)") && all.Summary.Contains(DrivingTotals.Distance(all.Kilometres)) && all.Summary.Contains("11 min of lap times"),
            "the summary line reads: " + all.Summary);
        var cars = DrivingStats.Groups(mine, DrivingStats.ByCar);
        var tracks = DrivingStats.Groups(mine, DrivingStats.ByTrack);
        check(cars.Count == 2 && cars.All(c => c.Totals.Sessions == 2) && cars.Select(c => c.Name).Order().SequenceEqual(["WRC Subaru#01", "WRC Subaru#02"]) &&
              tracks is [{ Name: "Toban Raceway Park Short", Totals.Sessions: 4 }] && DrivingStats.Groups(mine, DrivingStats.BySeries) is [{ Name: "WRC_SUBARU.rfm" }],
            "statistics group by car, track and series");
        check(DrivingTotals.Of([]).Summary == "No sessions yet." && DrivingTotals.Duration(45) == "45 s" && DrivingTotals.Duration(3600 + 5 * 60) == "1 h 05 min",
            "no sessions, and durations read as hours and minutes");
    }

    private static void Section(Action<bool, string> check, string name, Action body)
    {
        try { body(); }
        catch (Exception e) { check(false, $"results {name}: threw {e.GetType().Name}: {e.Message}"); }
    }

    internal static byte[] Fixture(string profile = "Player", long started = 1796724833, string car = "0400010.VEH", string carName = "WRC Subaru#01",
        string carClass = "STI", double raceBest = 83.2, bool trailingByte = true, string track = "Toban Raceway Park Short")
    {
        string Lap(int n, string time, string sectors = "", string extra = "") =>
            $"<Lap num=\"{n}\" p=\"1\"{(time == "--.----" ? " et=\"--.---\"" : $" et=\"{100 * n}.0000\"")}{sectors}{extra}>{time}</Lap>\n";
        var text = new StringBuilder();
        text.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!DOCTYPE rF [\n<!ENTITY rFEnt \"rFactor Entity\">\n]>\n<rFactorXML version=\"1.0\">\n<RaceResults>\n");
        text.Append($"<Setting>Race Weekend</Setting>\n<PlayerFile>{profile}</PlayerFile>\n<DateTime>{started}</DateTime>\n<TimeString>2026/12/08 11:13:53</TimeString>\n");
        text.Append("<Mod>WRC_SUBARU.rfm</Mod>\n<Season></Season>\n<TrackVenue>Toban Raceway Park</TrackVenue>\n");
        text.Append($"<TrackCourse>{System.Security.SecurityElement.Escape(track)}</TrackCourse>\n");
        text.Append("<TrackEvent>Toban Raceway Runoffs</TrackEvent>\n<TrackLength>2603.8</TrackLength>\n<GameVersion>1.255g</GameVersion>\n<RaceLaps>2</RaceLaps>\n");
        text.Append($"<Practice1>\n<DateTime>{started + 3}</DateTime>\n<Laps>0</Laps>\n<Minutes>30</Minutes>\n<Stream>\n</Stream>\n<MostLapsCompleted>4</MostLapsCompleted>\n");
        text.Append($"<Driver>\n<Name>Ana Žagar</Name>\n<Connected>1</Connected>\n<VehFile>{car}</VehFile>\n<VehName>{carName}</VehName>\n<CarType>TypeRA_STI</CarType>\n");
        text.Append($"<CarClass>{carClass}</CarClass>\n<CarNumber>01</CarNumber>\n<TeamName>WRC Racing</TeamName>\n<isPlayer>1</isPlayer>\n<GridPos>1</GridPos>\n<Position>1</Position>\n");
        text.Append("<ClassPosition>1</ClassPosition>\n<Laps>4</Laps>\n<BestLapTime>80.0000</BestLapTime>\n<Pitstops>0</Pitstops>\n<FinishStatus>None</FinishStatus>\n");
        text.Append(Lap(1, "--.----"));
        text.Append(Lap(2, "83.4567", " s1=\"28.1000\" s2=\"27.2000\" s3=\"28.1567\"", " fuel=\"0.812\""));
        text.Append(Lap(3, "83.8000", " s1=\"27.9000\" s2=\"27.5000\" s3=\"28.4000\"", " fuel=\"0.790\""));
        text.Append(Lap(4, "80.0000", " s1=\"27.0000\" s2=\"26.0000\" s3=\"27.0000\"", " fuel=\"0.770\""));
        text.Append("<ControlAndAids startLap=\"1\" endLap=\"3\">PlayerControl,ABS=1,TC=1</ControlAndAids>\n");
        text.Append("<ControlAndAids startLap=\"4\" endLap=\"4\">AIControl</ControlAndAids>\n</Driver>\n");
        text.Append("<Driver>\n<Name>Smith & Sons</Name>\n<VehFile>07267.VEH</VehFile>\n<VehName>FURYGAN Subaru</VehName>\n<CarClass>WRC2</CarClass>\n<isPlayer>0</isPlayer>\n");
        text.Append("<Position>2</Position>\n<Laps>2</Laps>\n<BestLapTime>82.0000</BestLapTime>\n<FinishStatus>None</FinishStatus>\n");
        text.Append(Lap(1, "85.0000") + Lap(2, "82.0000") + "<ControlAndAids startLap=\"1\" endLap=\"2\">AIControl</ControlAndAids>\n</Driver>\n</Practice1>\n");
        text.Append($"<Race>\n<DateTime>{started + 2000}</DateTime>\n<Laps>2</Laps>\n<Minutes>0</Minutes>\n<Stream>\n</Stream>\n<MostLapsCompleted>2</MostLapsCompleted>\n");
        text.Append($"<Driver>\n<Name>Ana Žagar</Name>\n<VehFile>{car}</VehFile>\n<VehName>{carName}</VehName>\n<CarClass>{carClass}</CarClass>\n<isPlayer>1</isPlayer>\n");
        text.Append("<GridPos>2</GridPos>\n<Position>2</Position>\n<Laps>2</Laps>\n<FinishTime>170.0000</FinishTime>\n<Pitstops>1</Pitstops>\n<FinishStatus>Finished Normally</FinishStatus>\n");
        text.Append(Lap(1, "85.0000", "", " fuel=\"0.700\" pit=\"1\""));
        text.Append(Lap(2, raceBest.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture), " s1=\"28.0000\" s2=\"27.3000\" s3=\"27.9000\""));
        text.Append("<ControlAndAids startLap=\"1\" endLap=\"2\">PlayerControl,ABS=1</ControlAndAids>\n</Driver>\n");
        text.Append("<Driver>\n<Name>Smith & Sons</Name>\n<VehFile>07267.VEH</VehFile>\n<VehName>FURYGAN Subaru</VehName>\n<CarClass>WRC2</CarClass>\n<isPlayer>0</isPlayer>\n");
        text.Append("<Position>1</Position>\n<Laps>2</Laps>\n<FinishTime>168.0000</FinishTime>\n<FinishStatus>Finished Normally</FinishStatus>\n</Driver>\n</Race>\n");
        text.Append("</RaceResults>\n</rFactorXML>\n");
        var bytes = CodePages.Windows1252.GetBytes(text.ToString());
        return trailingByte ? [.. bytes, 0xCD] : bytes;
    }

    private static void Parser(Action<bool, string> check)
    {
        var file = RaceResults.Parse(Fixture(), @"C:\results\a.xml");
        check(file is { Sessions.Count: 2, Track: "Toban Raceway Park Short", Mod: "WRC_SUBARU.rfm", PlayerFile: "Player", TrackLength: 2603.8 } &&
              file.Started == DateTimeOffset.FromUnixTimeSeconds(1796724833), "a results file is read: track, mod, profile, start, two sessions");
        if (file is null) return;
        var practice = file.Sessions[0];
        var race = file.Sessions[1];
        check(practice is { Kind: "Practice1", Label: "Practice 1", IsRace: false, Minutes: 30 } && race is { Kind: "Race", IsRace: true, LapLimit: 2 },
            "sessions are named as rFactor names them, labelled for the player");
        var player = practice.Player;
        check(player is { Name: "Ana Žagar", VehFile: "0400010.VEH", CarClass: "STI", IsPlayer: true, LapsDone: 4, BestLap: 80.0 },
            "Windows-1252 text under the utf-8 declaration is read (the player's name)");
        check(practice.Drivers.Count == 2 && practice.Drivers[1].Name == "Smith & Sons", "an unescaped & in a name is read");
        if (player is null) return;
        check(player.Laps.Count == 4 && player.Laps[0] is { Number: 1, Time: null, Elapsed: null } &&
              player.Laps[1] is { Time: 83.4567, Fuel: 0.812, Elapsed: 200.0 } && player.Laps[1].Sectors == (28.1, 27.2, 28.1567),
            "laps are read: no time as --.----, sectors, fuel");
        check(player.DroveLap(3) && !player.DroveLap(4) && player.AiDrove && player.FastestLap?.Number == 2,
            "a lap the AI drove does not count: the fastest lap is the player's own, not the AI's quicker one");
        check(race.Player is { Position: 2, FinishStatus: "Finished Normally", FinishTime: 170.0, Pitstops: 1 } && race.Player.Laps[0].Pit,
            "race results: position, finish, pit stops and the pit lap");
        check(RaceResults.Parse(Fixture(trailingByte: false), "b.xml") is not null, "a file without the trailing byte is read too");
        var whole = Fixture();
        check(RaceResults.Parse(whole[..(whole.Length / 2)], "c.xml") is null, "a file still being written (no closing tag) is not read");
        check(RaceResults.Parse(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Other/>"), "d.xml") is null, "another XML file is not taken for results");
        check(new ResultLap(1, 1, null, 30, 60, 90.5, null, false, 90.5).Sectors == (30, 30, 30.5) &&
              new ResultLap(1, 1, null, 30, 30, 30.5, null, false, 90.5).Sectors == (30, 30, 30.5) &&
              new ResultLap(1, 1, null, 30, null, 30.5, null, false, 90.5).Sectors is null,
            "sector splits are used as they are; cumulative sectors are converted; a missing one gives none");
    }

    private static ResultFile File(byte[] bytes, string path) => RaceResults.Parse(bytes, path) ?? throw new InvalidDataException(path);

    private static void Bests(Action<bool, string> check)
    {
        var first = File(Fixture(), @"C:\results\1.xml");
        var library = new ResultsLibrary([first]);
        var bests = library.Bests("Player");
        var best = bests.SingleOrDefault();
        check(best is { Track: "Toban Raceway Park Short", VehFile: "0400010.VEH", Time: 83.2, Session: "Race", TimedLaps: 4, Sessions: 2 },
            "one best per car and layout, over every session, from the player's own laps");
        check(best?.BestSectors == (27.9, 27.2, 27.9) && best?.Optimal is { } optimal && Math.Abs(optimal - 83.0) < 1e-9, "optimal: the best three sectors added up");
        check(library.Bests("Someone else").Count == 0 && library.Bests(null).Count == 1, "bests are per profile");
        check(library.Sessions("Player").Select(s => s.Session.Kind).SequenceEqual(["Race", "Practice1"]) &&
              library.Sessions("Player").First().Result == "P2 of 2", "the sessions list is newest first, with the race result");
        var other = File(Fixture(started: 1796800000, car: "0400011.VEH", carName: "WRC Subaru#02", raceBest: 82.5), @"C:\results\2.xml");
        var both = new ResultsLibrary([other, first]);
        var all = both.Bests("Player");
        check(all.Count == 2 && ResultsLibrary.Best(all, "toban raceway park short", "0400010.veh")?.Time == 83.2, "a best is found by layout and car file, in any case");
        check(ResultsLibrary.ClassBest(all, "Toban Raceway Park Short", "STI")?.VehFile == "0400011.VEH" && both.ClassOf("0400010.VEH") == "STI",
            "the class best is the fastest car of the class");

        var faster = File(Fixture(started: 1796900000, raceBest: 82.9), @"C:\results\3.xml");
        var slower = File(Fixture(started: 1796900000, raceBest: 83.5), @"C:\results\4.xml");
        check(ResultsLibrary.Summary(library, new ResultsLibrary([faster]), "Player") == "New personal best: 1:22.900 at Toban Raceway Park Short in WRC Subaru#01 (−0.300).",
            "a faster lap is reported as a new personal best, with the gain");
        check(ResultsLibrary.Summary(library, new ResultsLibrary([slower]), "Player") ==
              "Best lap 1:23.457 at Toban Raceway Park Short in WRC Subaru#01; your best there is 1:23.200 (+0.257).",
            "a slower session reports its best lap against the personal best");
        check(ResultsLibrary.Summary(ResultsLibrary.Empty, new ResultsLibrary([first]), "Player")?.Contains("first timed lap there") == true,
            "the first timed lap on a layout is said to be so");
        check(ResultsLibrary.Summary(library, new ResultsLibrary([first]), "Someone else") is null, "another profile's session reports nothing");
    }

    private static void Archive(string data, Action<bool, string> check)
    {
        var game = Path.Combine(data, "results-game");
        var archive = Path.Combine(data, "results-archive");
        var results = Directory.CreateDirectory(ResultsArchive.GameFolder(game)).FullName;
        check(ResultsArchive.Import(Path.Combine(data, "no-game"), archive).Count == 0, "an install without results imports nothing");
        var name = "2026_12_08_11_15_24-42SR.xml";
        System.IO.File.WriteAllBytes(Path.Combine(results, name), Fixture());
        System.IO.File.WriteAllText(Path.Combine(results, "notes.xml"), "<notes/>");
        var whole = Fixture(started: 1796800000);
        System.IO.File.WriteAllBytes(Path.Combine(results, "2026_12_08_12_00_00-11SQ.xml"), whole[..(whole.Length / 3)]);
        var added = ResultsArchive.Import(game, archive);
        check(added.Count == 1 && Path.GetFileName(added[0]) == name && System.IO.File.ReadAllBytes(added[0]).SequenceEqual(Fixture()),
            "a results file is copied byte for byte; other XML files and unfinished ones are not");
        check(ResultsArchive.Import(game, archive).Count == 0, "an archived file is not copied again");
        System.IO.File.WriteAllBytes(Path.Combine(results, "2026_12_08_12_00_00-11SQ.xml"), whole);
        check(ResultsArchive.Import(game, archive) is [var later] && Path.GetFileName(later) == "2026_12_08_12_00_00-11SQ.xml", "a file is copied once rFactor has finished it");
        System.IO.File.WriteAllBytes(Path.Combine(results, name), Fixture(raceBest: 82.0));
        check(ResultsArchive.Import(game, archive) is [var renamed] && Path.GetFileName(renamed) == "2026_12_08_11_15_24-42SR~2.xml" &&
              ResultsArchive.Import(game, archive).Count == 0, "different content under an archived name is kept beside it, once");
        System.IO.File.Delete(Path.Combine(results, name));
        check(ResultsLibrary.Load(archive).Files.Count == 3, "the archive keeps results rFactor has since removed");

        var notes = new List<string>();
        var session = Path.Combine(data, "results-session");
        Directory.CreateDirectory(ResultsArchive.GameFolder(session));
        check(GameSession.ArchiveResults(session, "Player", notes.Add) == "" && notes.Single().Contains("no new results file"),
            "a session without a results file says so in its log");
        System.IO.File.WriteAllBytes(Path.Combine(ResultsArchive.GameFolder(session), name), Fixture());
        notes.Clear();
        var line = GameSession.ArchiveResults(session, "Player", notes.Add);
        check(line.StartsWith(" Best lap 1:23.200 at Toban Raceway Park Short") && notes[0].StartsWith("Archived 1 results file") &&
              System.IO.File.Exists(Path.Combine(ResultsArchive.Folder(session), name)), "the session's results are archived into the install's data folder and summed up");
    }

    private static void Format(Action<bool, string> check)
    {
        check(RaceResults.FormatTime(83.4567) == "1:23.457" && RaceResults.FormatTime(59.0124) == "59.012" && RaceResults.FormatTime(3723.4) == "1:02:03.400" &&
              RaceResults.FormatTime(null) == "—" && RaceResults.FormatTime(0) == "—" && RaceResults.FormatTime(59.9996) == "1:00.000",
            "lap times read m:ss.fff");
        check(RaceResults.FormatGap(-0.3214) == "−0.321" && RaceResults.FormatGap(0.2) == "+0.200", "gaps are signed");
    }
}
