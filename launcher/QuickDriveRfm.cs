namespace RFactor1VR;

// A launcher-owned .rfm for content no installed mod covers. Content is the file's bytes and
// TargetPath where it belongs (the rFm folder); the session code journals and writes it, and
// Selection holds the player-file values that point the game at it.
internal sealed record QuickDrive(string FileName, string TargetPath, byte[] Content, PlrSelection Selection);

// Builds the quick-drive .rfm: its Vehicle Filter requires every class word of the chosen car and
// its Track Filter every filter word of the chosen track, so any loose car can go on any track.
// Filters work on words, so cars of the same class (the AI field) and tracks with the same words
// are admitted too; the player file still picks the exact car and track. The layout follows the
// stock ANY_DEV_ONLY.rfm (no seasons), minus the multiplayer lines.
internal static class QuickDriveRfm
{
    public const string FileName = "RF1VR_Quick.rfm";   // rFactor's limit: 19 characters including ".rfm"
    public const string ModName = "RF1VR Quick Drive";
    public const string Marker = "// RF1VR-QUICKDRIVE"; // first line of every file we write

    // Words about who may drive a car, not what it is: kept out of the filter so the class's
    // AI-only cars can join as opponents.
    private static readonly string[] RoleWords = ["AI_ONLY", "NO_AI", "PaceCar"];

    public static QuickDrive Build(ModCatalog catalog, CarInfo car, TrackInfo track)
    {
        if (!car.Drivable) throw new IOException($"\"{car.Description}\" can only be driven by the AI.");
        var vehicleFilter = VehicleFilterFor(car);
        var trackFilter = TrackFilterFor(track);
        var carFile = ModCatalog.PlrPath(catalog, car.Path);
        var sceneFile = ModCatalog.PlrPath(catalog, track.ScnPath);

        var vehiclesDir = VehicleRoot(catalog, car);
        var overrides = new List<string>();
        if (!SameDir(vehiclesDir, catalog.VehiclesDir)) overrides.Add("  VehiclesDir=" + ModCatalog.GameRelative(catalog, vehiclesDir) + "\\");
        if (!SameDir(track.TracksDir, catalog.TracksDir)) overrides.Add("  TracksDir=" + ModCatalog.GameRelative(catalog, track.TracksDir) + "\\");

        // The safety car is found by file name in the vehicles folder, whatever the filter says.
        var safetyCar = catalog.Cars
            .Where(c => SafeFiles.IsInside(c.Path, vehiclesDir) && RfFilter.Words(c.Classes).Contains("PaceCar"))
            .OrderBy(c => c.FileName.Equals("Hammer_PC.veh", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Select(c => c.FileName).FirstOrDefault();
        var scene = ModCatalog.FirstNonEmpty(track.SceneName, Path.GetFileNameWithoutExtension(track.ScnPath));

        var lines = new List<string>
        {
            Marker + " v1",
            "// Written by the rFactor1VR launcher for one quick drive and removed after it.",
            "// Car:   " + carFile,
            "// Track: " + sceneFile,
            "",
            "Mod Name = " + ModName,
            "Track Filter = " + trackFilter,
            "Vehicle Filter = " + vehicleFilter,
        };
        if (safetyCar is not null) lines.Add("SafetyCar = " + safetyCar);
        lines.AddRange(["", "Max Opponents = 19", "Min Championship Opponents = 1", "", "ConfigOverrides", "{"]);
        lines.AddRange(overrides);
        lines.AddRange(["}", ""]);
        lines.AddRange(Scoring.Split('\n').Select(l => l.TrimEnd('\r')));
        lines.AddRange([
            "",
            "StartingMoney = 5000000",
            "StartingVehicle = " + Path.GetFileNameWithoutExtension(car.Path),
            "DriveAnyUnlocked = 2         // drive anything: no career unlocks for a quick drive",
            "",
            "SceneOrder",
            "{",
            "  " + scene,
            "}",
            "",
            "PitOrderByQualifying = false",
            "PitGroupOrder",
            "{",
        ]);
        lines.AddRange(Enumerable.Range(1, 17).Select(i => $"  PitGroup = 1, Group{i}"));
        lines.AddRange(["}", ""]);
        var content = RfText.Encode(string.Join("\r\n", lines));

        // Read our own output back the way the catalog reads mods, so a car or track whose words do not
        // survive ANSI text is refused here rather than giving an empty car list in the game.
        var parsed = RfText.Parse(RfText.Decode(content));
        if (!RfFilter.Matches(RfText.Get(parsed, "Vehicle Filter") ?? "", car.Classes) ||
            !RfFilter.Matches(RfText.Get(parsed, "Track Filter") ?? "", track.FilterProperties))
            throw new IOException($"A quick drive cannot be set up for \"{car.Description}\" on \"{track.SceneDescription}\": their class names use characters rFactor cannot read.");

        return new QuickDrive(FileName, Path.Combine(catalog.ModsFolder, FileName), content, ModCatalog.Selection(catalog, FileName, car, track));
    }

    public static string VehicleFilterFor(CarInfo car) => AndFilter(car.Classes, RoleWords);

    // All quick drives share one career. A stale opponent filter can leave the
    // retail game with an empty vehicle list and crash it while loading a race.
    public static bool UpdateOpponentFilter(GameTextFile career, byte[] content)
    {
        if (!IsQuickDrive(content)) return false;
        var filter = RfText.Get(RfText.Parse(RfText.Decode(content)), "Vehicle Filter");
        if (filter is null || !filter.StartsWith("AND: ", StringComparison.Ordinal)) return false;
        var classes = RfFilter.WordList(filter[5..]).Order(StringComparer.OrdinalIgnoreCase);
        var value = "|" + string.Join('|', classes);
        return career.Get("SinglePlayerFilter") != value && career.Set("SinglePlayerFilter", value);
    }

    public static string TrackFilterFor(TrackInfo track) => AndFilter(track.FilterProperties, []);

    // True for bytes we wrote (the session removes only such a file).
    public static bool IsQuickDrive(ReadOnlySpan<byte> content) => IsQuickDriveText(RfText.Decode(content[..Math.Min(content.Length, 256)]));

    public static bool IsQuickDriveFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            return IsQuickDriveText(RfText.ReadText(path, 256));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool IsQuickDriveText(string text) => text.TrimStart().StartsWith(Marker, StringComparison.Ordinal);

    // "AND: w1 w2 ..." over the given words. Words that would break the .rfm line are left out; with no
    // word left the filter is "*" (a car or track without words passes only that).
    private static string AndFilter(string properties, string[] skip)
    {
        var all = RfFilter.WordList(properties)
            .Where(w => w != "*" && !w.Contains("//") && w.IndexOfAny(['"', '{', '}', '=']) < 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var words = all.Where(w => !skip.Contains(w, StringComparer.OrdinalIgnoreCase)).ToList();
        if (words.Count == 0) words = all;
        return words.Count == 0 ? "*" : "AND: " + string.Join(' ', words);
    }

    private static bool SameDir(string a, string b) =>
        Path.TrimEndingDirectorySeparator(a).Equals(Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private static string VehicleRoot(ModCatalog catalog, CarInfo car)
    {
        if (!SameDir(car.VehiclesDir, catalog.VehiclesDir)) return car.VehiclesDir;
        var seriesRoot = catalog.Mods
            .Where(mod => !mod.IsCatchAll && !SameDir(mod.VehiclesDir, car.VehiclesDir) &&
                          mod.Cars.Any(candidate => SameDir(candidate.Path, car.Path)))
            .OrderByDescending(mod => mod.VehiclesDir.Length)
            .Select(mod => mod.VehiclesDir).FirstOrDefault();
        if (seriesRoot is null) return car.VehiclesDir;

        // Different versions of a mod can share a series but use different roots. For example,
        // some Subaru GENs already include WRC_SUBARU after <VEHDIR> and need the default root.
        try
        {
            var veh = RfText.Parse(RfText.ReadText(car.Path, 65536));
            var graphics = RfText.Get(veh, "Graphics");
            if (string.IsNullOrWhiteSpace(graphics) || Path.IsPathRooted(graphics)) return seriesRoot;
            for (var dir = Path.GetDirectoryName(car.Path); dir is not null && SafeFiles.IsInside(dir, seriesRoot); dir = Path.GetDirectoryName(dir))
            {
                var gen = Path.GetFullPath(Path.Combine(dir, graphics));
                if (!SafeFiles.IsInside(gen, seriesRoot) || !File.Exists(gen)) continue;
                const string token = "<VEHDIR>";
                var paths = RfText.Parse(RfText.ReadText(gen, 512 * 1024))
                    .Where(e => e.Key.Equals("SearchPath", StringComparison.OrdinalIgnoreCase) &&
                                e.Value.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.Value[token.Length..].Trim('\\', '/')).Where(p => p.Length != 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                int Matches(string root) => paths.Count(p => SafeFiles.IsInside(Path.Combine(root, p), root) && Directory.Exists(Path.Combine(root, p)));
                return Matches(car.VehiclesDir) > Matches(seriesRoot) ? car.VehiclesDir : seriesRoot;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        return seriesRoot;
    }

    // Session times and points as in the stock ANY_DEV_ONLY.rfm.
    private const string Scoring = """
        DefaultScoring
        {
          RacePitKPH = 100
          NormalPitKPH = 100
          Practice1Day = Friday
          Practice1Start = 11:00
          Practice1Duration = 60
          Practice2Day = Friday
          Practice2Start = 13:00
          Practice2Duration = 60
          Practice3Day = Saturday
          Practice3Start = 9:00
          Practice3Duration = 45
          Practice4Day = Saturday
          Practice4Start = 10:15
          Practice4Duration = 45
          QualifyDay = Saturday
          QualifyStart = 13:00
          QualifyDuration = 60
          QualifyLaps = 12
          WarmupDay = Sunday
          WarmupStart = 9:30
          WarmupDuration = 30
          RaceDay = Sunday
          RaceStart = 14:00
          RaceLaps = 50
          RaceTime = 120
        }

        SeasonScoringInfo
        {
          FirstPlace = 8
          SecondPlace = 5
          ThirdPlace = 3
          FourthPlace = 2
          FifthPlace = 1
          SixthPlace = 0
          SeventhPlace = 0
          EighthPlace = 0
        }
        """;
}
