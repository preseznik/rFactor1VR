using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RFactor1VR;

// A vehicle (.veh). Paths are full. VehiclesDir is the vehicles root the car was found under: the
// install's default, or a mod's ConfigOverrides redirect (the quick-drive .rfm needs it).
internal sealed record CarInfo(
    string Path, string Description, string Team, string Number, string Driver,
    string Classes, string Category, string VehiclesDir)
{
    // The game keeps AI_ONLY cars and pace cars out of the player's car list.
    public bool Drivable { get; } = RfFilter.Drivable(Classes);
    public string FileName => System.IO.Path.GetFileName(Path);
}

// A track layout: a .gdb with the .scn of the same name beside it (the game lists scenes, and skips
// a scene without its .gdb). AiwPath is null when the AI file is missing. SceneName is the name at
// the top of the .gdb, which SceneOrder lists refer to. SettingsFolder is the .gdb's SettingsFolder:
// the garage keeps setups in UserData\<profile>\Settings\<SettingsFolder>, and layouts may share one.
internal sealed record TrackInfo(
    string GdbPath, string ScnPath, string? AiwPath, string SceneName,
    string TrackName, string VenueName, string EventName, string FilterProperties, string Location,
    string TracksDir, string SettingsFolder)
{
    // Player.PLR's Scene Description holds the GDB EventName ("Alabama 500" for Alabama500.scn).
    public string SceneDescription => ModCatalog.FirstNonEmpty(EventName, TrackName, SceneName, System.IO.Path.GetFileNameWithoutExtension(ScnPath));
}

// One .rfm. Cars are the ones the player can pick (filter match, inside VehiclesDir, Drivable);
// Tracks are in SceneOrder order first. Overrides are the active ConfigOverrides entries.
// IsCatchAll: both filters admit everything (ANY_DEV_ONLY); ignored when finding loose content.
internal sealed record ModInfo(
    string FileName, string Path, string Name, string Version, string? LogoPath,
    string VehicleFilter, string TrackFilter, IReadOnlyDictionary<string, string> Overrides,
    IReadOnlyList<string> Seasons, IReadOnlyList<string> SceneOrder,
    string VehiclesDir, string TracksDir, bool IsCatchAll,
    IReadOnlyList<CarInfo> Cars, IReadOnlyList<TrackInfo> Tracks);

// The Player.PLR values that pick a mod, car and track, exactly as the game writes them.
internal sealed record PlrSelection(
    string GameDescription, string Season, string VehicleFile, string SceneFile, string SceneDescription, string AiDatabaseFile)
{
    public Dictionary<string, string> ToDictionary() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Game Description"] = GameDescription,
        ["Season"] = Season,
        ["Vehicle File"] = VehicleFile,
        ["Scene File"] = SceneFile,
        ["Scene Description"] = SceneDescription,
        ["AI Database File"] = AiDatabaseFile,
    };
}

// Read-only catalog of an rFactor install's mods, cars and tracks. Nothing here writes into the game
// folder. Loose content: drivable cars and tracks that no mod admits, so only the quick-drive .rfm
// reaches them. Mods whose vehicle and track filters are both wildcards (ANY_DEV_ONLY, "All Tracks
// and Vehicles") are left out of that test, or they would cover everything; a normal mod with
// "Track Filter = *" still counts, because its tracks really are drivable in it.
internal sealed class ModCatalog
{
    public required string GameFolder { get; init; }
    public required string ModsFolder { get; init; }
    public required string VehiclesDir { get; init; }
    public required string TracksDir { get; init; }
    public required IReadOnlyList<ModInfo> Mods { get; init; }
    public required IReadOnlyList<CarInfo> Cars { get; init; }          // every .veh, AI-only ones too
    public required IReadOnlyList<TrackInfo> Tracks { get; init; }
    public required IReadOnlyList<CarInfo> LooseCars { get; init; }
    public required IReadOnlyList<TrackInfo> LooseTracks { get; init; }
    public string? QuickDriveFile { get; init; }                        // our own .rfm, if one was left behind
    internal int ParsedFiles { get; init; }                             // .veh/.gdb files read by this scan

    private const int SmallFileLimit = 256 * 1024, ModFileLimit = 4 * 1024 * 1024, CacheVersion = 2;
    private static readonly string[] VehKeys = ["Classes", "Description", "Team", "Number", "Driver", "Category"];
    private static readonly string[] GdbKeys = ["Filter Properties", "TrackName", "VenueName", "EventName", "Location", "SettingsFolder"];
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, GameState> States = new(StringComparer.OrdinalIgnoreCase);
    // Lists are shown to the player: "Österreich Cup" belongs next to O, not after Z. Invariant, so
    // the order does not depend on the PC's language.
    private static readonly StringComparer Display = StringComparer.InvariantCultureIgnoreCase;

    public ModInfo? FindMod(string fileName) => Mods.FirstOrDefault(m => m.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));

    // Accepts a full path or a game-relative one as Player.PLR stores it.
    public CarInfo? FindCar(string path) => Full(path) is { } full ? Cars.FirstOrDefault(c => SamePath(c.Path, full)) : null;
    public TrackInfo? FindTrack(string path) =>
        Full(path) is { } full ? Tracks.FirstOrDefault(t => SamePath(t.ScnPath, full) || SamePath(t.GdbPath, full)) : null;

    // Scans the install. Unchanged files are not read again: parsed .veh/.gdb facts are kept per file
    // (modification time + size), in memory and, when cacheFolder is given, in a JSON file there.
    // If no relevant file changed at all, the previous catalog object is returned as is.
    public static ModCatalog Load(string gameFolder, string? cacheFolder = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameFolder);
        var game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameFolder));
        if (!Directory.Exists(game)) throw new IOException($"The rFactor folder \"{game}\" was not found.");
        string? cacheFile = null;
        if (cacheFolder is not null)
        {
            if (SafeFiles.IsInside(cacheFolder, game)) throw new ArgumentException("The catalog cache must be kept outside the game folder.", nameof(cacheFolder));
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(game.ToUpperInvariant())))[..12];
            cacheFile = Path.Combine(Path.GetFullPath(cacheFolder), "catalog-" + key + ".json");
        }
        lock (Gate)
        {
            if (!States.TryGetValue(game, out var state)) States[game] = state = new GameState();
            if (cacheFile is not null && !state.DiskCacheRead)
            {
                state.DiskCacheRead = true;
                ReadDiskCache(state, cacheFile, game);
            }
            return Scan(game, state, cacheFile);
        }
    }

    // Forgets every in-memory cache (tests use it to prove the JSON cache works on its own).
    internal static void ClearMemoryCache()
    {
        lock (Gate) States.Clear();
    }

    // Validates that the car and track belong to the mod, then gives the player-file values.
    public static PlrSelection Selection(ModCatalog catalog, ModInfo mod, CarInfo car, TrackInfo track)
    {
        if (!mod.Cars.Any(c => SamePath(c.Path, car.Path)))
            throw new IOException($"The car \"{car.Description}\" is not part of the mod \"{mod.Name}\".");
        if (!mod.Tracks.Any(t => SamePath(t.ScnPath, track.ScnPath)))
            throw new IOException($"The track \"{FirstNonEmpty(track.TrackName, track.SceneName)}\" is not part of the mod \"{mod.Name}\".");
        return Selection(catalog, mod.FileName, car, track);
    }

    internal static PlrSelection Selection(ModCatalog catalog, string modFileName, CarInfo car, TrackInfo track)
    {
        // The game wants the AI file named after the scene even when it is missing.
        var aiw = track.AiwPath ?? Path.ChangeExtension(track.ScnPath, ".AIW");
        return new PlrSelection(modFileName, "", PlrPath(catalog, car.Path), PlrPath(catalog, track.ScnPath),
            track.SceneDescription.Replace('"', '\''), PlrPath(catalog, aiw));
    }

    // Player.PLR stores game-relative, upper-case, backslash paths.
    internal static string PlrPath(ModCatalog catalog, string path) => GameRelative(catalog, path).ToUpperInvariant();

    internal static string GameRelative(ModCatalog catalog, string path)
    {
        if (!SafeFiles.IsInside(path, catalog.GameFolder) || SamePath(path, catalog.GameFolder))
            throw new IOException($"\"{path}\" is outside the game folder, so the game cannot be pointed at it.");
        return Path.GetRelativePath(catalog.GameFolder, path).Replace('/', '\\');
    }

    internal static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";

    private static bool SamePath(string a, string b) =>
        Path.TrimEndingDirectorySeparator(a).Equals(Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private string? Full(string path)
    {
        try { return Path.GetFullPath(Path.IsPathFullyQualified(path) ? path : Path.Combine(GameFolder, path.TrimStart('\\', '/'))); }
        catch (ArgumentException) { return null; }
    }

    private sealed class GameState
    {
        public string Fingerprint = "";
        public ModCatalog? Catalog;
        public bool DiskCacheRead;
        public Dictionary<string, (long Ticks, long Length, VehFacts Facts)> Vehicles = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, (long Ticks, long Length, GdbFacts Facts)> Tracks = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly record struct Stamp(string Path, long Ticks, long Length);

    private static ModCatalog Scan(string game, GameState state, string? cacheFile)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var configPath = Path.Combine(game, "Config.ini");
        var config = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(configPath))
        {
            Feed(hash, new Stamp(configPath, File.GetLastWriteTimeUtc(configPath).Ticks, new FileInfo(configPath).Length));
            foreach (var line in RfText.Lines(RfText.ReadText(configPath, SmallFileLimit)))
                if (RfText.TrySplit(RfText.StripComment(line), out var key, out var value)) config.TryAdd(key, value);
        }
        var modsFolder = ConfigDir(game, config, "GamesDir", "rFm");
        var vehiclesDir = ConfigDir(game, config, "VehiclesDir", @"GameData\Vehicles");
        var tracksDir = ConfigDir(game, config, "TracksDir", @"GameData\Locations");
        if (!Directory.Exists(modsFolder)) throw new IOException($"\"{game}\" does not look like an rFactor folder: it has no rFm folder.");

        // .rfm files are few and small: parse them every time.
        var modFolderFiles = Enumerate(modsFolder, false, null);
        foreach (var stamp in modFolderFiles) Feed(hash, stamp);
        var mods = new List<ModInfo>();
        string? quickDriveFile = null;
        foreach (var stamp in modFolderFiles.Where(s => HasExtension(s.Path, [".rfm"])).OrderBy(s => s.Path, StringComparer.OrdinalIgnoreCase))
        {
            string text;
            try { text = RfText.ReadText(stamp.Path, ModFileLimit); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (QuickDriveRfm.IsQuickDriveText(text)) { quickDriveFile = stamp.Path; continue; }
            mods.Add(ParseMod(stamp.Path, text, game, vehiclesDir, tracksDir, modFolderFiles));
        }

        var vehicleRoots = Roots(game, vehiclesDir, mods.Select(m => m.VehiclesDir));
        var trackRoots = Roots(game, tracksDir, mods.Select(m => m.TracksDir));
        var vehicleFiles = vehicleRoots.SelectMany(r => Enumerate(r, true, [".veh"])).ToList();
        var trackFiles = trackRoots.SelectMany(r => Enumerate(r, true, [".gdb", ".scn", ".aiw"])).ToList();
        foreach (var root in vehicleRoots.Concat(trackRoots)) Feed(hash, new Stamp(root, 0, 0));
        foreach (var stamp in vehicleFiles.Concat(trackFiles)) Feed(hash, stamp);
        var fingerprint = Convert.ToHexString(hash.GetHashAndReset());
        if (state.Catalog is not null && fingerprint == state.Fingerprint)
        {
            if (cacheFile is not null && !File.Exists(cacheFile)) WriteDiskCache(state, cacheFile, game);
            return state.Catalog;
        }

        var parsed = 0;
        var failed = false;
        var vehicles = new Dictionary<string, (long Ticks, long Length, VehFacts Facts)>(StringComparer.OrdinalIgnoreCase);
        foreach (var stamp in vehicleFiles)
        {
            if (vehicles.ContainsKey(stamp.Path)) continue;
            if (!state.Vehicles.TryGetValue(stamp.Path, out var known) || known.Ticks != stamp.Ticks || known.Length != stamp.Length)
            {
                try { known = (stamp.Ticks, stamp.Length, ReadVeh(stamp.Path)); parsed++; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; continue; }
            }
            vehicles[stamp.Path] = known;
        }

        var gdbFacts = new Dictionary<string, (long Ticks, long Length, GdbFacts Facts)>(StringComparer.OrdinalIgnoreCase);
        var trackList = new List<TrackInfo>();
        foreach (var group in trackFiles.GroupBy(s => Path.ChangeExtension(s.Path, null), StringComparer.OrdinalIgnoreCase))
        {
            var gdb = group.FirstOrDefault(s => HasExtension(s.Path, [".gdb"]));
            var scn = group.FirstOrDefault(s => HasExtension(s.Path, [".scn"]));
            var aiw = group.FirstOrDefault(s => HasExtension(s.Path, [".aiw"]));
            if (gdb.Path is null || scn.Path is null || gdbFacts.ContainsKey(gdb.Path)) continue;
            if (!state.Tracks.TryGetValue(gdb.Path, out var known) || known.Ticks != gdb.Ticks || known.Length != gdb.Length)
            {
                try { known = (gdb.Ticks, gdb.Length, ReadGdb(gdb.Path)); parsed++; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; continue; }
            }
            gdbFacts[gdb.Path] = known;
            var f = known.Facts;
            trackList.Add(new TrackInfo(gdb.Path, scn.Path, aiw.Path, f.SceneName, f.TrackName, f.VenueName, f.EventName,
                f.FilterProperties, f.Location, RootOf(scn.Path, tracksDir, trackRoots),
                // Every stock and add-on .gdb seen names one; without it, the scene's own name is a guess.
                ModCatalog.FirstNonEmpty(f.SettingsFolder, Path.GetFileNameWithoutExtension(gdb.Path))));
        }
        var dirty = parsed > 0 || vehicles.Count != state.Vehicles.Count || gdbFacts.Count != state.Tracks.Count;
        state.Vehicles = vehicles;
        state.Tracks = gdbFacts;

        var cars = vehicles
            .Select(v => new CarInfo(v.Key, FirstNonEmpty(v.Value.Facts.Description, Path.GetFileNameWithoutExtension(v.Key)),
                v.Value.Facts.Team, v.Value.Facts.Number, v.Value.Facts.Driver, v.Value.Facts.Classes, v.Value.Facts.Category,
                RootOf(v.Key, vehiclesDir, vehicleRoots)))
            .OrderBy(c => c.Description, Display).ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var tracks = trackList
            .OrderBy(t => FirstNonEmpty(t.TrackName, t.SceneName), Display)
            .ThenBy(t => t.EventName, Display).ThenBy(t => t.ScnPath, StringComparer.OrdinalIgnoreCase).ToList();

        // Filters are tested against pre-split words; "inside this root" is worked out once per root.
        var carWords = cars.Select(c => (Car: c, Words: RfFilter.Words(c.Classes))).ToList();
        var trackWords = tracks.Select(t => (Track: t, Words: RfFilter.Words(t.FilterProperties))).ToList();
        var carsInside = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var tracksInside = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        HashSet<string> Inside(Dictionary<string, HashSet<string>> memo, string root, IEnumerable<string> paths)
        {
            if (memo.TryGetValue(root, out var set)) return set;
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (InsideGame(root, game)) foreach (var p in paths) if (SafeFiles.IsInside(p, root)) set.Add(p);
            return memo[root] = set;
        }

        var finished = new List<ModInfo>();
        foreach (var mod in mods)
        {
            var vehicleFilter = RfFilter.Compile(mod.VehicleFilter);
            var trackFilter = RfFilter.Compile(mod.TrackFilter);
            var carSet = Inside(carsInside, mod.VehiclesDir, cars.Select(c => c.Path));
            var trackSet = Inside(tracksInside, mod.TracksDir, tracks.Select(t => t.ScnPath));
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < mod.SceneOrder.Count; i++) order.TryAdd(mod.SceneOrder[i], i);
            int Position(TrackInfo t) =>
                order.TryGetValue(t.SceneName, out var i) || order.TryGetValue(Path.GetFileNameWithoutExtension(t.ScnPath), out i) ? i : int.MaxValue;
            finished.Add(mod with
            {
                Cars = carWords.Where(e => e.Car.Drivable && carSet.Contains(e.Car.Path) && vehicleFilter.Matches(e.Words)).Select(e => e.Car).ToList(),
                Tracks = trackWords.Where(e => trackSet.Contains(e.Track.ScnPath) && trackFilter.Matches(e.Words)).Select(e => e.Track)
                    .OrderBy(Position).ToList(), // stable: the name order stays within each position
            });
        }

        var coveredCars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var coveredTracks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in finished.Where(m => !m.IsCatchAll))
        {
            coveredCars.UnionWith(mod.Cars.Select(c => c.Path));
            coveredTracks.UnionWith(mod.Tracks.Select(t => t.ScnPath));
        }

        var catalog = new ModCatalog
        {
            GameFolder = game,
            ModsFolder = modsFolder,
            VehiclesDir = vehiclesDir,
            TracksDir = tracksDir,
            Mods = finished.OrderBy(m => m.Name, Display).ThenBy(m => m.FileName, StringComparer.OrdinalIgnoreCase).ToList(),
            Cars = cars,
            Tracks = tracks,
            LooseCars = cars.Where(c => c.Drivable && !coveredCars.Contains(c.Path)).ToList(),
            LooseTracks = tracks.Where(t => !coveredTracks.Contains(t.ScnPath)).ToList(),
            QuickDriveFile = quickDriveFile,
            ParsedFiles = parsed,
        };
        state.Catalog = catalog;
        state.Fingerprint = failed ? "" : fingerprint; // a file we could not read is tried again next time
        if (cacheFile is not null && (dirty || !File.Exists(cacheFile))) WriteDiskCache(state, cacheFile, game);
        return catalog;
    }

    private static ModInfo ParseMod(string path, string text, string game, string vehiclesDir, string tracksDir, List<Stamp> folderFiles)
    {
        var entries = RfText.Parse(text);
        var stem = Path.GetFileNameWithoutExtension(path);
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in RfText.Block(entries, "ConfigOverrides") ?? [])
            if (entry.HasValue) overrides[entry.Key] = entry.Value;
        var seasons = entries.Where(e => e.HasValue && e.Value.Length > 0 && e.Key.Equals("Season", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Value).ToList();
        var sceneOrder = (RfText.Block(entries, "SceneOrder") ?? []).Where(e => !e.HasValue && e.Key.Length > 0).Select(e => e.Key).ToList();

        // The real keys are VehiclesDir and TracksDir (rFactor.exe knows no "LocationsDir"). An unusable
        // redirect (outside the game folder) is kept as is, so the mod simply lists nothing there.
        string Redirect(string key, string fallback) =>
            overrides.TryGetValue(key, out var value) && value.Length > 0 ? ResolveDir(game, value) ?? value : fallback;

        string? logo = null;
        foreach (var candidate in new[] { stem + "_logo.tga", stem + "_logo.dds", stem + ".tga", stem + ".dds" })
        {
            var match = folderFiles.FirstOrDefault(f => Path.GetFileName(f.Path).Equals(candidate, StringComparison.OrdinalIgnoreCase));
            if (match.Path is not null) { logo = match.Path; break; }
        }

        var vehicleFilter = RfText.Get(entries, "Vehicle Filter") ?? "";
        var trackFilter = RfText.Get(entries, "Track Filter") ?? "";
        return new ModInfo(Path.GetFileName(path), path, FirstNonEmpty(RfText.Get(entries, "Mod Name") ?? "", stem),
            RfText.Get(entries, "Mod Version") ?? "", logo, vehicleFilter, trackFilter, overrides, seasons, sceneOrder,
            Redirect("VehiclesDir", vehiclesDir), Redirect("TracksDir", tracksDir),
            RfFilter.Compile(vehicleFilter).IsWildcard && RfFilter.Compile(trackFilter).IsWildcard, [], []);
    }

    private static VehFacts ReadVeh(string path)
    {
        var v = ReadKeys(path, VehKeys, false, out _);
        return new VehFacts(v[0] ?? "", v[1] ?? "", v[2] ?? "", v[3] ?? "", v[4] ?? "", v[5] ?? "");
    }

    internal static GdbFacts ReadGdb(string path)
    {
        var v = ReadKeys(path, GdbKeys, true, out var sceneName);
        return new GdbFacts(sceneName ?? Path.GetFileNameWithoutExtension(path), v[1] ?? "", v[2] ?? "", v[3] ?? "", v[0] ?? "", v[4] ?? "", RfText.Unquote(v[5] ?? ""));
    }

    // First value of each key, at any depth. Stops reading once everything wanted was seen. firstWord
    // is the bare word before the first "{" (a .gdb's scene name).
    private static string?[] ReadKeys(string path, string[] keys, bool wantWord, out string? firstWord)
    {
        var values = new string?[keys.Length];
        var missing = keys.Length;
        var seenBrace = !wantWord;
        firstWord = null;
        foreach (var raw in RfText.Lines(RfText.ReadText(path, SmallFileLimit)))
        {
            var line = RfText.StripComment(raw).Trim();
            if (line.Length == 0) continue;
            if (RfText.TrySplit(line, out var key, out var value))
            {
                var i = Array.FindIndex(keys, k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
                if (i >= 0 && values[i] is null) { values[i] = value; missing--; }
            }
            else if (!seenBrace)
            {
                var brace = line.IndexOf('{');
                var word = RfText.Unquote(brace >= 0 ? line[..brace] : line);
                if (firstWord is null && word.Length > 0 && word != "}") firstWord = word;
                seenBrace = brace >= 0;
            }
            if (missing == 0 && seenBrace) break;
        }
        return values;
    }

    // Directories from Config.ini (falling back to rFactor's defaults when missing or outside the game).
    private static string ConfigDir(string game, Dictionary<string, string> config, string key, string fallback)
    {
        if (config.TryGetValue(key, out var value) && value.Length > 0 && ResolveDir(game, value) is { } dir && InsideGame(dir, game)) return dir;
        return ResolveDir(game, fallback)!;
    }

    private static string? ResolveDir(string game, string value)
    {
        value = RfText.Unquote(value);
        try
        {
            var combined = Path.IsPathFullyQualified(value) ? value : Path.Combine(game, value.TrimStart('\\', '/'));
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(combined));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static bool InsideGame(string path, string game)
    {
        try { return Path.IsPathFullyQualified(path) && SafeFiles.IsInside(path, game); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    // Folders to scan: the default plus every usable mod redirect, minus those inside another one.
    private static List<string> Roots(string game, string defaultDir, IEnumerable<string> redirects)
    {
        var roots = new List<string>();
        foreach (var dir in redirects.Prepend(defaultDir).Where(d => InsideGame(d, game) && Directory.Exists(d))
                     .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(d => d.Length))
            if (!roots.Any(r => SafeFiles.IsInside(dir, r))) roots.Add(dir);
        return roots;
    }

    // The root a file counts as found under: the default folder when inside it, else its scanned root.
    private static string RootOf(string path, string defaultDir, List<string> roots) =>
        SafeFiles.IsInside(path, defaultDir) ? defaultDir : roots.FirstOrDefault(r => SafeFiles.IsInside(path, r)) ?? defaultDir;

    private static List<Stamp> Enumerate(string root, bool recurse, string[]? extensions)
    {
        if (!Directory.Exists(root)) return [];
        var options = new EnumerationOptions { RecurseSubdirectories = recurse, IgnoreInaccessible = true };
        var files = new FileSystemEnumerable<Stamp>(root,
            (ref FileSystemEntry e) => new Stamp(e.ToFullPath(), e.LastWriteTimeUtc.UtcTicks, e.Length), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && (extensions is null || HasExtension(e.FileName, extensions)),
        };
        try { return [.. files]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static bool HasExtension(ReadOnlySpan<char> name, string[] extensions)
    {
        foreach (var extension in extensions)
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static void Feed(IncrementalHash hash, Stamp stamp)
    {
        hash.AppendData(Encoding.UTF8.GetBytes(stamp.Path.ToUpperInvariant()));
        Span<byte> numbers = stackalloc byte[17];
        BitConverter.TryWriteBytes(numbers, stamp.Ticks);
        BitConverter.TryWriteBytes(numbers[8..], stamp.Length);
        numbers[16] = 0; // separator, so one path cannot run into the next
        hash.AppendData(numbers);
    }

    private static void ReadDiskCache(GameState state, string file, string game)
    {
        try
        {
            if (!File.Exists(file)) return;
            var cache = JsonSerializer.Deserialize(File.ReadAllBytes(file), CatalogCacheJson.Default.CatalogCacheFile);
            if (cache is null || cache.Version != CacheVersion || cache.GameFolder is null || !cache.GameFolder.Equals(game, StringComparison.OrdinalIgnoreCase)) return;
            foreach (var v in cache.Vehicles ?? [])
                if (v?.Path is not null && v.Facts is { Classes: not null, Description: not null, Team: not null, Number: not null, Driver: not null, Category: not null })
                    state.Vehicles[v.Path] = (v.Ticks, v.Length, v.Facts);
            foreach (var t in cache.Tracks ?? [])
                if (t?.Path is not null && t.Facts is { SceneName: not null, TrackName: not null, VenueName: not null, EventName: not null, FilterProperties: not null, Location: not null, SettingsFolder: not null })
                    state.Tracks[t.Path] = (t.Ticks, t.Length, t.Facts);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
    }

    // Best effort: a cache that cannot be written only costs a slower scan next time.
    private static void WriteDiskCache(GameState state, string file, string game)
    {
        try
        {
            var cache = new CatalogCacheFile(CacheVersion, game,
                state.Vehicles.Select(v => new CachedVeh(v.Key, v.Value.Ticks, v.Value.Length, v.Value.Facts)).ToList(),
                state.Tracks.Select(t => new CachedGdb(t.Key, t.Value.Ticks, t.Value.Length, t.Value.Facts)).ToList());
            SafeFiles.WriteAtomically(file, JsonSerializer.SerializeToUtf8Bytes(cache, CatalogCacheJson.Default.CatalogCacheFile));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

internal sealed record VehFacts(string Classes, string Description, string Team, string Number, string Driver, string Category);
internal sealed record GdbFacts(string SceneName, string TrackName, string VenueName, string EventName, string FilterProperties, string Location, string SettingsFolder);
internal sealed record CachedVeh(string Path, long Ticks, long Length, VehFacts Facts);
internal sealed record CachedGdb(string Path, long Ticks, long Length, GdbFacts Facts);
internal sealed record CatalogCacheFile(int Version, string GameFolder, List<CachedVeh> Vehicles, List<CachedGdb> Tracks);

// Source-generated, so the cache keeps working in a trimmed build.
[JsonSerializable(typeof(CatalogCacheFile))]
internal sealed partial class CatalogCacheJson : JsonSerializerContext
{
}

// rFm filter rules, worked out from the stock rFm/VEH/GDB files, the 1.255 ReadMe and rFactor.exe's
// string table (which holds "NOT:", "AND:", "OR:" and the separator set " ,\t|&!"):
// - A filter is a list of words separated by spaces, commas or tabs. Case does not matter
//   (OWChallenge06's "rtSchool" must match the cars' "rTSchool"); words match whole, never as
//   substrings (Panoz lists both "Esp" and "Esperante").
// - Plain words are OR'ed: one shared word admits the car or track. The ReadMe: "each filter allows
//   ANY car with the given filter class"; Lienz2006's track filter names "LienzFestival", which no
//   track has, and NSCRS06's season races on tracks that only match "SRGrandPrix". A leading "OR:"
//   says the same explicitly.
// - A leading "AND:" makes plain words all required, "NOT:" makes them all excluded.
// - A word prefixed with & is required, with | is one of the alternatives, with ! is excluded
//   (OWChallenge06 seasons: "&AcademyRacer&rtSchool", "&AcademyRacer|rtSchool|rtAdvanced", "|rF3";
//   the exe appends "!AI_ONLY" itself for the player's car list).
// - "*" in a filter admits everything (ANY_DEV_ONLY). "*" among a track's Filter Properties (or a
//   car's Classes) passes every filter: the later stock tracks carry it so they show in every mod,
//   and third-party tracks use it the same way. Excluded words still apply.
// - An empty filter admits nothing; a filter of only excluded words admits everything else.
internal static class RfFilter
{
    internal static bool SafetyCar(IReadOnlySet<string> classes) =>
        classes.Overlaps(["PaceCar","Pace_Car","SafetyCar","Safety_Car"]);

    internal static bool Drivable(string classes)
    {
        var words = Words(classes);
        return !words.Contains("AI_ONLY") && !SafetyCar(words);
    }

    private static readonly char[] Separators = [' ', ',', '\t', '|', '&', '!', '\r', '\n'];
    private static readonly (string Keyword, char Mode)[] Keywords = [("AND:", '&'), ("NOT:", '!'), ("OR:", '|')];

    internal sealed class Compiled
    {
        public List<string> Any { get; } = [];
        public List<string> All { get; } = [];
        public List<string> None { get; } = [];
        public bool Star { get; set; }
        public bool IsWildcard => Star && None.Count == 0;

        public bool Matches(IReadOnlySet<string> words)
        {
            foreach (var word in None) if (words.Contains(word)) return false;
            if (Any.Count == 0 && All.Count == 0 && !Star) return None.Count > 0;
            if (Star || words.Contains("*")) return true;
            foreach (var word in All) if (!words.Contains(word)) return false;
            if (Any.Count == 0) return true;
            foreach (var word in Any) if (words.Contains(word)) return true;
            return false;
        }
    }

    public static bool Matches(string filter, string properties) => Compile(filter).Matches(Words(properties));

    public static Compiled Compile(string filter)
    {
        var result = new Compiled();
        var text = RfText.Unquote(filter);
        var mode = '|';
        foreach (var (keyword, keywordMode) in Keywords)
        {
            if (!text.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)) continue;
            mode = keywordMode;
            text = text[keyword.Length..];
            break;
        }
        char? pending = null;
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : ' ';
            if (Array.IndexOf(Separators, c) < 0) { if (start < 0) start = i; continue; }
            if (start >= 0)
            {
                var word = text[start..i];
                var op = pending ?? mode;
                if (word == "*") { if (op != '!') result.Star = true; }
                else (op == '&' ? result.All : op == '!' ? result.None : result.Any).Add(word);
                start = -1;
                pending = null;
            }
            if (c is '|' or '&' or '!') pending = c;
        }
        return result;
    }

    public static HashSet<string> Words(string properties) => new(WordList(properties), StringComparer.OrdinalIgnoreCase);

    public static List<string> WordList(string properties) =>
        [.. RfText.Unquote(properties).Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}

// One entry of an rFactor text file: "key = value" or a bare word, either possibly owning a { } block.
internal sealed class RfEntry(string key, string value, bool hasValue)
{
    public string Key { get; } = key;           // whitespace runs collapsed ("Track Filter")
    public string Value { get; } = value;       // trimmed, quotes removed
    public bool HasValue { get; } = hasValue;   // false for bare words (SceneOrder entries, block names)
    public List<RfEntry>? Children { get; set; }
}

// Tolerant reader for rFactor's text formats (.rfm, .veh, .gdb, .ini, .plr): "//" comments, CRLF or
// LF, ANSI (Windows-1252) text, quoted or bare values, unbalanced braces.
internal static class RfText
{
    private static readonly Encoding Ansi =
        CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback) ?? Encoding.Latin1;

    // The game reads bytes as ANSI; a byte order mark is the only sign of anything else.
    public static string Decode(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [0xEF, 0xBB, 0xBF, ..] => Encoding.UTF8.GetString(bytes[3..]),
        [0xFF, 0xFE, ..] => Encoding.Unicode.GetString(bytes[2..]),
        [0xFE, 0xFF, ..] => Encoding.BigEndianUnicode.GetString(bytes[2..]),
        _ => Ansi.GetString(bytes),
    };

    public static byte[] Encode(string text) => Ansi.GetBytes(text);

    // Reads at most limit bytes; the keys we need sit near the top of any sane file.
    public static string ReadText(string path, int limit)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[(int)Math.Min(stream.Length, limit)];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer, total, buffer.Length - total);
            if (read == 0) break;
            total += read;
        }
        return Decode(buffer.AsSpan(0, total));
    }

    public static IEnumerable<string> Lines(string text)
    {
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line) yield return line;
    }

    // "//" outside quotes starts a comment. With an unclosed quote (seen in stock files) any "//" does.
    public static string StripComment(string line)
    {
        var inQuote = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') inQuote = !inQuote;
            else if (!inQuote && line[i] == '/' && i + 1 < line.Length && line[i + 1] == '/') return line[..i];
        }
        if (!inQuote) return line;
        var comment = line.IndexOf("//", StringComparison.Ordinal);
        return comment >= 0 ? line[..comment] : line;
    }

    public static bool TrySplit(string line, out string key, out string value)
    {
        var equals = line.IndexOf('=');
        key = equals > 0 ? NormalizeKey(line[..equals]) : "";
        value = equals > 0 ? Unquote(line[(equals + 1)..]) : "";
        return key.Length > 0;
    }

    public static string Unquote(string value)
    {
        value = value.Trim();
        if (value.StartsWith('"')) value = value[1..];
        if (value.EndsWith('"')) value = value[..^1];
        return value.Trim();
    }

    public static string NormalizeKey(string key) =>
        string.Join(' ', key.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries));

    // "{" opens a block owned by the entry just before it ("Season = X", "SceneOrder", a .gdb's
    // scene name); "}" closes it. A stray "}" is ignored, a missing one ends at the end of the file.
    public static List<RfEntry> Parse(string text)
    {
        var root = new List<RfEntry>();
        var current = root;
        var stack = new Stack<List<RfEntry>>();
        foreach (var raw in Lines(text))
        {
            var line = StripComment(raw);
            var start = 0;
            var inQuote = false;
            for (var i = 0; i <= line.Length; i++)
            {
                var c = i < line.Length ? line[i] : '\n';
                if (c == '"') { inQuote = !inQuote; continue; }
                if (c is not ('{' or '}' or '\n') || (inQuote && c != '\n')) continue;
                Add(current, line[start..i]);
                start = i + 1;
                if (c == '{')
                {
                    var owner = current.Count > 0 && current[^1].Children is null ? current[^1] : null;
                    if (owner is null) current.Add(owner = new RfEntry("", "", false));
                    owner.Children = [];
                    stack.Push(current);
                    current = owner.Children;
                }
                else if (c == '}' && stack.Count > 0) current = stack.Pop();
            }
        }
        return root;
    }

    private static void Add(List<RfEntry> list, string segment)
    {
        segment = segment.Trim();
        if (segment.Length == 0) return;
        if (TrySplit(segment, out var key, out var value)) list.Add(new RfEntry(key, value, true));
        else if (!segment.StartsWith('=')) list.Add(new RfEntry(NormalizeKey(Unquote(segment)), "", false));
    }

    public static string? Get(IEnumerable<RfEntry> entries, string key) =>
        entries.FirstOrDefault(e => e.HasValue && e.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Value;

    public static List<RfEntry>? Block(IEnumerable<RfEntry> entries, string key) =>
        entries.FirstOrDefault(e => e.Children is not null && e.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Children;
}
