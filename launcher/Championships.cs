using System.Text.Json;
using System.Text.Json.Serialization;

namespace RFactor1VR;

// Custom championships: one series and car, race settings, a points system and an ordered list of
// rounds (tracks). Starting a round sets the Drive tab to it and starts rFactor in a quick race; the
// race's results file (archived by ResultsArchive) is then copied into the round (RoundResult), so
// the standings stay when rFactor's own results are rotated away or the install is removed. Kept in
// the launcher's data folder (championships.json), like the Drive presets; series, car and tracks
// are the player-file values, the same in every install (DriveContent).

// One driver of a round's race, as the results file has them.
internal sealed record RoundEntry(string Name, string VehFile, string VehName, string Team, bool Player, int Position, int Grid,
    string Status, int Laps, double? BestLap, double? FinishTime)
{
    // A retirement or disqualification scores nothing; a race cut short (everyone still "None") is
    // classified as it stood.
    [JsonIgnore]
    public bool Classified => Position > 0 && !Status.Contains("DNF", StringComparison.OrdinalIgnoreCase) &&
                              !Status.StartsWith("DQ", StringComparison.OrdinalIgnoreCase) && !Status.Contains("Disqualif", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool Retired => !Classified;

    public static RoundEntry From(ResultDriver driver) => new(driver.Name, driver.VehFile, driver.VehName, driver.Team, driver.IsPlayer, driver.Position,
        driver.GridPos, driver.FinishStatus, driver.LapsDone, driver.BestLap, driver.FinishTime);
}

internal sealed record RoundResult(string ResultFile, DateTimeOffset Started, string Track, List<RoundEntry> Entries)
{
    // The leader took the chequered flag (rFactor's "Finished Normally"); otherwise the race was left early.
    [JsonIgnore]
    public bool Finished => Entries.Any(e => e.Status.Equals("Finished Normally", StringComparison.OrdinalIgnoreCase));

    [JsonIgnore]
    public RoundEntry? Player => Entries.FirstOrDefault(e => e.Player);

    // Classified drivers in finishing order: their place in this list (from 1) is what scores.
    [JsonIgnore]
    public List<RoundEntry> Classification => [.. Entries.Where(e => e.Classified).OrderBy(e => e.Position)];

    [JsonIgnore]
    public RoundEntry? Winner => Classification.FirstOrDefault();

    // The place that scored (1 = winner), or null for a retirement.
    public int? Place(RoundEntry entry)
    {
        var index = Classification.IndexOf(entry);
        return index < 0 ? null : index + 1;
    }

    public int Points(RoundEntry entry, IReadOnlyList<int> system) => Place(entry) is { } place && place <= system.Count ? system[place - 1] : 0;

    // "P3", or the reason it scored nothing.
    public string PlaceText(RoundEntry entry) => Place(entry) is { } place ? "P" + place :
        entry.Status.StartsWith("DQ", StringComparison.OrdinalIgnoreCase) || entry.Status.Contains("Disqualif", StringComparison.OrdinalIgnoreCase) ? "DQ" : "DNF";
}

internal sealed record ChampionshipRound(string Track, DateTimeOffset? Launched = null, RoundResult? Result = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OpenRoundSettings? OpenSettings { get; init; }
}

internal sealed record OpenRoundSettings(int Minutes, int Weather, int Scale, int Opponents, int Laps, string Mount, RaceSettings? Rules = null)
{
    public static ChampionshipRound From(OpenDrive drive) => new(drive.Track) {
        OpenSettings = new(drive.Minutes,drive.Weather,drive.Scale,drive.Opponents,drive.Laps,drive.TrackMount,drive.Rules)
    };
}

internal sealed record PointsSystem(string Name, int[] Points)
{
    public override string ToString() => Name;
    public static readonly PointsSystem[] All =
    [
        new("Formula 1 since 2010: 25, 18, 15, 12, 10, 8, 6, 4, 2, 1", [25, 18, 15, 12, 10, 8, 6, 4, 2, 1]),
        new("Formula 1 2003–2009: 10, 8, 6, 5, 4, 3, 2, 1", [10, 8, 6, 5, 4, 3, 2, 1]),
        new("Formula 1 1991–2002: 10, 6, 4, 3, 2, 1", [10, 6, 4, 3, 2, 1]),
        new("MotoGP: 25, 20, 16, 13, 11, 10 down to 1 for 15th", [25, 20, 16, 13, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1]),
        new("Touring cars: 20, 15, 12, 10, 8, 6, 4, 3, 2, 1", [20, 15, 12, 10, 8, 6, 4, 3, 2, 1]),
    ];

    public static string Key(IEnumerable<int> points) => string.Join("-", points);

    public static string Label(IReadOnlyList<int> points) =>
        All.FirstOrDefault(s => s.Points.SequenceEqual(points))?.Name ?? string.Join(", ", points);
}

// One driver's championship: points, then wins, second places and so on to break a tie.
internal sealed record Standing(int Position, string Name, bool Player, string Car, int Points, int Wins, int Podiums, int Races, int Retired,
    int? Best, int[] Places)
{
    public string BestText => Best is { } best ? "P" + best : Races > 0 ? "DNF" : "—";
}

internal sealed record Championship(string Name, string Mod, string Car, int[] Points, RaceSettings? Race, List<ChampionshipRound> Rounds,
    DateTimeOffset Created)
{
    public const int NameLimit = 60, RoundLimit = 60;
    public override string ToString() => Name;

    [JsonIgnore]
    public bool Valid => Name is { } name && name.Trim().Length is > 0 and <= NameLimit && name == name.Trim() && Mod is { Length: > 0 and <= 600 } &&
                         Car is { Length: > 0 and <= 600 } && Points is { Length: > 0 and <= 60 } && Points.All(p => p is >= 0 and <= 1000) &&
                         (Race?.Valid ?? true) && Rounds is { Count: <= RoundLimit } && Rounds.All(r => r is { Track.Length: > 0 and <= 600 } && ValidResult(r.Result));

    // A result read back from the file has every field the standings use.
    private static bool ValidResult(RoundResult? result) => result is null ||
        result is { ResultFile: not null, Track: not null, Entries: not null } &&
        result.Entries.All(e => e is { Name: not null, VehFile: not null, VehName: not null, Team: not null, Status: not null });

    [JsonIgnore]
    public int Raced => Rounds.Count(r => r.Result is not null);

    [JsonIgnore]
    public bool Complete => Rounds.Count > 0 && Raced == Rounds.Count;

    // The first round without a result, or -1.
    [JsonIgnore]
    public int NextRound => Rounds.FindIndex(r => r.Result is null);

    public Championship WithRounds(IEnumerable<ChampionshipRound> rounds) => this with { Rounds = [.. rounds] };

    public Championship WithRound(int index, ChampionshipRound round) =>
        WithRounds(Rounds.Select((r, i) => i == index ? round : r));

    // An AI driver is a name in a car across rounds: each of rFactor's AI is a .veh with its driver,
    // and two cars may name the same driver. The player is the player whatever the profile is called.
    private static string DriverKey(RoundEntry entry) =>
        entry.Player ? "\u0001player" : entry.Name.Trim().ToUpperInvariant() + "\u0001" + entry.VehFile.Trim().ToUpperInvariant();

    public List<Standing> Standings(bool multiplayer = false)
    {
        var raced = Rounds.Select(r => r.Result).Where(r => r is not null).Select(r => r!).ToList();
        var rows = raced.SelectMany(result => result.Entries.Select(entry => (Result: result, Entry: entry)))
            .GroupBy(x => multiplayer ? x.Entry.Name.Trim().ToUpperInvariant() : DriverKey(x.Entry))
            .Select(group =>
            {
                var latest = group.Last().Entry;
                var places = new int[Math.Max(1, group.Max(x => x.Result.Entries.Count))];
                var points = 0;
                foreach (var (result, entry) in group)
                {
                    points += result.Points(entry, Points);
                    if (result.Place(entry) is { } place) ++places[place - 1];
                }
                int? best = places.Select((count, i) => (count, i)).Where(p => p.count > 0).Select(p => (int?)(p.i + 1)).FirstOrDefault();
                return new Standing(0, latest.Name, latest.Player, ModCatalog.FirstNonEmpty(latest.VehName, Path.GetFileNameWithoutExtension(latest.VehFile)),
                    points, places[0], places.Take(3).Sum(), group.Count(), group.Count(x => x.Entry.Retired), best, places);
            })
            .ToList();
        rows.Sort(Compare);
        return [.. rows.Select((s, i) => s with { Position = i + 1 })];
    }

    // More points first; on a tie, more wins, then more second places, and so on; then the name.
    private static int Compare(Standing a, Standing b)
    {
        if (a.Points != b.Points) return b.Points.CompareTo(a.Points);
        for (var i = 0; i < Math.Max(a.Places.Length, b.Places.Length); ++i)
        {
            var x = i < a.Places.Length ? a.Places[i] : 0;
            var y = i < b.Places.Length ? b.Places[i] : 0;
            if (x != y) return y.CompareTo(x);
        }
        return StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
    }

    // The round's race in the archived results: the first race, started after the round was launched
    // (and within half a day of it), on the round's track, with the player in the championship's car,
    // where someone completed a lap.
    public static RoundResult? FindResult(ResultsLibrary library, DateTimeOffset launched, string trackName, string vehFile)
    {
        var earliest = launched - TimeSpan.FromMinutes(2);
        var latest = launched + TimeSpan.FromHours(12);
        foreach (var file in library.Files)
        {
            if (!file.Track.Equals(trackName, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var session in file.Sessions.Where(s => s.IsRace))
            {
                var when = session.Started != DateTimeOffset.MinValue ? session.Started : file.Started;
                if (when < earliest || when > latest) continue;
                if (session.Player is not { } player || !player.VehFile.Equals(vehFile, StringComparison.OrdinalIgnoreCase)) continue;
                if (!session.Drivers.Any(d => d.LapsDone > 0)) continue;
                return new RoundResult(Path.GetFileName(file.Path), when, file.Track,
                    [.. session.Drivers.OrderBy(d => d.Position <= 0 ? int.MaxValue : d.Position).Select(RoundEntry.From)]);
            }
        }
        return null;
    }

    // The rounds launched and still without a result take theirs from the library. Returns the indexes
    // of the rounds that got one. trackName: the results files' name of a round's track (DriveContent.ResultsTrack).
    public (Championship Updated, List<int> Attached) Attach(ResultsLibrary library, Func<string, string?> trackName)
    {
        var attached = new List<int>();
        var rounds = Rounds.ToList();
        var vehFile = DriveContent.ResultsCar(Car) ?? "";
        for (var i = 0; i < rounds.Count; ++i)
        {
            if (rounds[i] is not { Result: null, Launched: { } launched } round || trackName(round.Track) is not { } track) continue;
            if (FindResult(library, launched, track, vehFile) is not { } result) continue;
            // A race already counted for an earlier round is not counted again.
            if (rounds.Any(r => r.Result is { } other && other.ResultFile.Equals(result.ResultFile, StringComparison.OrdinalIgnoreCase) && other.Started == result.Started)) continue;
            rounds[i] = round with { Result = result };
            attached.Add(i);
        }
        return (attached.Count == 0 ? this : WithRounds(rounds), attached);
    }
}

internal static class Championships
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static string PathFor => Path.Combine(LauncherSettings.DataDirectory, "championships.json");

    public static List<Championship> Load() => Load(PathFor);
    public static List<Championship> Load(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 16 << 20) return [];
            var list = JsonSerializer.Deserialize<List<Championship>>(File.ReadAllText(path), Options) ?? [];
            return Sorted(list.Where(c => c is { Valid: true }).GroupBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => g.Last()));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return []; }
    }

    public static void Save(IEnumerable<Championship> championships) => Save(championships,PathFor);
    public static void Save(IEnumerable<Championship> championships,string path)
    {
        var list = championships.ToList();
        if (list.Any(c => !c.Valid)) throw new ArgumentException($"A championship needs a name of 1 to {Championship.NameLimit} characters, a series, a car and at most {Championship.RoundLimit} rounds.");
        SafeFiles.WriteAtomically(path, JsonSerializer.Serialize(list, Options) + Environment.NewLine);
    }

    private static List<Championship> Sorted(IEnumerable<Championship> list) => [.. list.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];

    public static Championship? Find(IEnumerable<Championship> list, string? name) =>
        name is { Length: > 0 } ? list.FirstOrDefault(c => c.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) : null;

    // The list with this championship in place of one of the same name (any case), sorted by name.
    public static List<Championship> Replace(IEnumerable<Championship> list, Championship championship, string? oldName = null) =>
        Sorted(list.Where(c => !c.Name.Equals(championship.Name, StringComparison.CurrentCultureIgnoreCase) &&
                               (oldName is null || !c.Name.Equals(oldName, StringComparison.CurrentCultureIgnoreCase))).Append(championship));

    public static List<Championship> Remove(IEnumerable<Championship> list, string name) =>
        [.. list.Where(c => !c.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase))];
}
