namespace RFactor1VR;

// What the Drive and Mods tabs show for one install, built on ModCatalog: the mods with their cars
// and tracks, plus "None" (no mod's rules: any drivable car on any track, through the launcher's own
// .rfm, QuickDriveRfm.cs), which is the only way to drive loose content. Car and track values are the
// player-file paths the game itself stores (GAMEDATA\VEHICLES\...VEH, ...SCN), so remembered choices
// and per-car presets mean the same thing in every install.
internal sealed class DriveContent
{
    internal sealed record Item(string Path, string Label);
    internal sealed record ModItem(string File, string Label);
    internal sealed record ModRow(string Label, string Version, int Cars, int Tracks, string File);
    internal sealed record DrivePlan(Dictionary<string, string> Selection, string? CareerFile, string? CareerVehicle, string? QuickRfmName, byte[]? QuickRfm);

    public const string QuickDrive = QuickDriveRfm.FileName;

    private readonly ModCatalog catalog;
    private readonly List<ModInfo> mods;
    private readonly List<CarInfo> drivable;
    private readonly HashSet<string> looseCars, looseTracks;

    private DriveContent(ModCatalog catalog)
    {
        this.catalog = catalog;
        mods = [.. catalog.Mods.Where(m => !QuickDriveRfm.IsQuickDriveFile(m.Path))];
        drivable = [.. catalog.Cars.Where(c => c.Drivable)];
        looseCars = new(catalog.LooseCars.Select(c => c.Path), StringComparer.OrdinalIgnoreCase);
        looseTracks = new(catalog.LooseTracks.Select(t => t.ScnPath), StringComparer.OrdinalIgnoreCase);
    }

    public static DriveContent Load(string game) => new(ModCatalog.Load(game, Installations.DataFolder(game)));

    // What changed since the install was read before, for the launcher to say after reading it again
    // (cars, tracks and mods copied in or deleted by hand); null when nothing did: the catalog then is
    // the same object (ModCatalog.Load returns it when no file changed).
    public string? ChangesSince(DriveContent before)
    {
        if (ReferenceEquals(before.catalog, catalog)) return null;
        static (List<T> Added, List<T> Removed) Diff<T>(IEnumerable<T> was, IEnumerable<T> now, Func<T, string> key)
        {
            var old = was.DistinctBy(key, StringComparer.OrdinalIgnoreCase).ToDictionary(key, StringComparer.OrdinalIgnoreCase);
            var current = now.DistinctBy(key, StringComparer.OrdinalIgnoreCase).ToDictionary(key, StringComparer.OrdinalIgnoreCase);
            return ([.. current.Where(p => !old.ContainsKey(p.Key)).Select(p => p.Value)], [.. old.Where(p => !current.ContainsKey(p.Key)).Select(p => p.Value)]);
        }
        static string Count<T>(List<T> items, Func<T, string> label, string one, string many) => items.Count switch
        {
            0 => "",
            1 => $"{one} ({label(items[0])})",
            <= 3 => $"{items.Count} {many} ({string.Join(", ", items.Select(label))})",
            _ => $"{items.Count} {many}",
        };
        static string List(IEnumerable<string> parts)
        {
            var shown = parts.Where(p => p.Length > 0).ToList();
            return shown.Count <= 1 ? shown.FirstOrDefault() ?? "" : string.Join(", ", shown[..^1]) + " and " + shown[^1];
        }
        var series = Diff(before.mods, mods, m => m.Path);
        var cars = Diff(before.drivable, drivable, c => c.Path);
        var tracks = Diff(before.catalog.Tracks, catalog.Tracks, t => t.ScnPath);
        var found = List([Count(series.Added, m => m.Name, "a new series", "new series"), Count(cars.Added, c => c.Description, "a new car", "new cars"),
            Count(tracks.Added, t => t.SceneDescription, "a new track", "new tracks")]);
        var gone = List([Count(series.Removed, m => m.Name, "a series", "series"), Count(cars.Removed, c => c.Description, "a car", "cars"),
            Count(tracks.Removed, t => t.SceneDescription, "a track", "tracks")]);
        var text = (found.Length > 0 ? "Found " + found + ". " : "") + (gone.Length > 0 ? "No longer installed: " + gone + "." : "");
        return text.Length > 0 ? text.Trim() : "The installed cars and tracks changed, and were read again.";
    }

    public string Summary =>
        $"{mods.Count} mod(s), {drivable.Count} car(s), {catalog.Tracks.Count} track(s)" +
        (catalog.LooseCars.Count + catalog.LooseTracks.Count > 0 ? $", of which {catalog.LooseCars.Count} car(s) and {catalog.LooseTracks.Count} track(s) are in no mod." : ".");

    public string DriveSummary => $"{mods.Count} series  ·  {drivable.Count} cars  ·  {catalog.Tracks.Count} layouts";

    public string LooseSummary => catalog.LooseCars.Count + catalog.LooseTracks.Count == 0
        ? "Every car and track in this install belongs to a mod."
        : $"Loose content (in no mod): {catalog.LooseCars.Count} car(s), {catalog.LooseTracks.Count} track(s).";

    public IEnumerable<ModItem> Mods =>
        mods.Select(m => new ModItem(m.FileName, ModLabel(m))).Prepend(new ModItem(QuickDrive, NoModLabel));

    public const string NoModLabel = "None: any car on any track";

    // "none" (or the older "quick") on the command line.
    public static string CommandLineMod(string rfm) =>
        rfm.Equals("none", StringComparison.OrdinalIgnoreCase) || rfm.Equals("quick", StringComparison.OrdinalIgnoreCase) ? QuickDrive : rfm;

    public IEnumerable<ModRow> ModRows => mods.Select(m => new ModRow(ModLabel(m), m.Version, m.Cars.Count, m.Tracks.Count, m.FileName));

    public string Describe(string file)
    {
        if (IsQuickDrive(file))
            return $"No mod: every car on every track ({drivable.Count} cars, {catalog.Tracks.Count} tracks); in a race, AI cars of the same class. " +
                   "rFactor 1 VR adds its own mod file for the session and removes it afterwards.";
        if (FindMod(file) is not { } mod) return "";
        var parts = new List<string> { $"{mod.Cars.Count} car(s), {mod.Tracks.Count} track(s)" };
        if (mod.Version.Length > 0) parts.Insert(0, "Version " + mod.Version);
        if (mod.Seasons.Count > 0) parts.Add($"{mod.Seasons.Count} season(s)");
        if (mod.Overrides.Count > 0) parts.Add("own game folders (" + string.Join(", ", mod.Overrides.Keys) + ")");
        if (IsStockCatchAll(mod)) parts.Add("direct starts use the selected car's class and vehicle folder");
        return string.Join(" · ", parts) + "  —  " + mod.FileName;
    }

    public IEnumerable<Item> Cars(string file)
    {
        var cars = IsQuickDrive(file) ? drivable : FindMod(file)?.Cars ?? [];
        return Labelled(cars.Select(c => (Plr(c.Path), CarLabel(c) + (looseCars.Contains(c.Path) ? "  (in no mod)" : ""), c.FileName)))
            .OrderBy(i => i.Label, StringComparer.InvariantCultureIgnoreCase);
    }

    public IEnumerable<Item> Tracks(string file, string? vehicle)
    {
        var tracks = IsQuickDrive(file) ? (IReadOnlyList<TrackInfo>)catalog.Tracks : FindMod(file)?.Tracks ?? [];
        return Labelled(tracks.Select(t => (Plr(t.ScnPath), TrackLabel(t) + (looseTracks.Contains(t.ScnPath) ? "  (in no mod)" : ""), Path.GetFileName(t.ScnPath))));
    }

    // How rFactor's results files name the selection: the layout's GDB TrackName (TrackCourse) and the
    // car's .veh file name (VehFile).
    public string? ResultsTrack(string? selection) =>
        selection is not null && catalog.FindTrack(selection) is { } track ? ModCatalog.FirstNonEmpty(track.TrackName, track.EventName, track.VenueName) : null;

    public static string? ResultsCar(string? selection) => selection is null ? null : Path.GetFileName(selection);

    // The installed car and layout a results file names (a screenshot's, Screenshots.Session), when only
    // one fits: the .veh file name, and by its name when several have it; the GDB's TrackName, and by
    // the venue when several have it.
    public CarEntry? ResultsCarEntry(string vehFile, string carName)
    {
        var named = CarEntries.Where(e => Path.GetFileName(e.Path).Equals(vehFile, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count > 1) named = [.. named.Where(e => e.Car.Description.Equals(carName, StringComparison.OrdinalIgnoreCase))];
        return named.Count == 1 ? named[0] : null;
    }

    public TrackEntry? ResultsTrackEntry(string track, string venue)
    {
        var named = TrackEntries.Where(e => ModCatalog.FirstNonEmpty(e.Track.TrackName, e.Track.EventName, e.Track.VenueName).Equals(track, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count > 1) named = [.. named.Where(e => e.Track.VenueName.Equals(venue, StringComparison.OrdinalIgnoreCase))];
        return named.Count == 1 ? named[0] : null;
    }

    // The garage's setups folder for the selected layout (UserData\<profile>\Settings\<this>).
    public string? SetupsFolder(string? selection) => selection is not null && catalog.FindTrack(selection) is { } track ? track.SettingsFolder : null;

    // The selected car's Classes, which saved setups are matched against.
    public string? CarClasses(string? selection) => selection is not null && catalog.FindCar(selection) is { } car ? car.Classes : null;

    // Every setups folder the install's layouts use, with the layouts that share it.
    public IReadOnlyList<SetupFolder> SetupFolders =>
        [.. catalog.Tracks.GroupBy(t => t.SettingsFolder, StringComparer.OrdinalIgnoreCase)
            .Select(g => new SetupFolder(g.First().SettingsFolder, [.. g.Select(TrackLabel).Distinct(StringComparer.InvariantCultureIgnoreCase)],
                [.. g.Select(t => t.GdbPath)]))
            .OrderBy(f => f.Name, StringComparer.InvariantCultureIgnoreCase)];

    // A replay names its scene, cars and mod by file name only. TrackName: what rFactor names the
    // track's replays after.
    public (string Label, string TrackName)? ReplayTrack(string scene)
    {
        var file = Path.GetFileName(scene);
        return catalog.Tracks.FirstOrDefault(t => Path.GetFileName(t.ScnPath).Equals(file, StringComparison.OrdinalIgnoreCase)) is { } track
            ? (TrackLabel(track), ModCatalog.FirstNonEmpty(track.TrackName, track.SceneName, Path.GetFileNameWithoutExtension(track.ScnPath))) : null;
    }

    public string? ReplayCar(string vehicle)
    {
        var file = Path.GetFileName(vehicle);
        return catalog.Cars.FirstOrDefault(c => c.FileName.Equals(file, StringComparison.OrdinalIgnoreCase)) is { } car ? CarLabel(car) : null;
    }

    public string? ReplayMod(string rfm) =>
        QuickDriveRfm.IsQuickDriveFile(rfm) || IsQuickDrive(rfm) ? "None (any car, any track)" : FindMod(rfm) is { } mod ? ModLabel(mod) : null;

    // The Mods tab's content check (ContentCheck.cs), named as the Drive tab names things.
    public List<ContentProblem> CheckContent(CancellationToken cancel = default) => ContentCheck.Run(catalog, CarLabel, TrackLabel, ModLabel, cancel);

    // The Modern interface's Cars and Tracks browsers: every drivable car and every layout, by the
    // Drive tab's value and label, with what the catalog knows of it and the series that have it.
    internal sealed record CarEntry(string Path, string Label, CarInfo Car, IReadOnlyList<ModItem> Series, bool Loose);
    internal sealed record TrackEntry(string Path, string Label, TrackInfo Track, IReadOnlyList<ModItem> Series, bool Loose);

    private List<CarEntry>? carEntries;
    private List<TrackEntry>? trackEntries;

    public IReadOnlyList<CarEntry> CarEntries => carEntries ??= BuildCarEntries();
    public IReadOnlyList<TrackEntry> TrackEntries => trackEntries ??= BuildTrackEntries();

    // The words a search finds a car or a track by (DriveSearch): its name and what else is known of it.
    public static string CarSearch(CarEntry e) =>
        string.Join(' ', new[] { e.Label, e.Car.Team, e.Car.Driver, e.Car.Number, e.Car.Classes, e.Car.Category, e.Car.FileName }.Concat(e.Series.Select(s => s.Label)));
    public static string TrackSearch(TrackEntry e) =>
        string.Join(' ', new[] { e.Label, e.Track.TrackName, e.Track.VenueName, e.Track.EventName, e.Track.Location, System.IO.Path.GetFileName(e.Track.ScnPath) }
            .Concat(e.Series.Select(s => s.Label)));

    private Dictionary<string, string>? carSearch, trackSearch;

    // A Drive tab value's search words ("" for one the catalog does not know).
    public string SearchText(string path, bool isTrack)
    {
        var table = isTrack
            ? trackSearch ??= TrackEntries.GroupBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => TrackSearch(g.First()), StringComparer.OrdinalIgnoreCase)
            : carSearch ??= CarEntries.GroupBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => CarSearch(g.First()), StringComparer.OrdinalIgnoreCase);
        return table.TryGetValue(path, out var words) ? words : "";
    }

    private List<CarEntry> BuildCarEntries()
    {
        var series = SeriesOf(m => m.Cars.Select(c => c.Path));
        var labelled = Labelled(drivable.Select(c => (Plr(c.Path), CarLabel(c), c.FileName)));
        return [.. labelled.Zip(drivable, (item, car) => new CarEntry(item.Path, item.Label, car, series.GetValueOrDefault(car.Path) ?? [], looseCars.Contains(car.Path)))
            .OrderBy(e => e.Label, StringComparer.InvariantCultureIgnoreCase)];
    }

    private List<TrackEntry> BuildTrackEntries()
    {
        var series = SeriesOf(m => m.Tracks.Select(t => t.ScnPath));
        var labelled = Labelled(catalog.Tracks.Select(t => (Plr(t.ScnPath), TrackLabel(t), Path.GetFileName(t.ScnPath))));
        return [.. labelled.Zip(catalog.Tracks, (item, track) => new TrackEntry(item.Path, item.Label, track, series.GetValueOrDefault(track.ScnPath) ?? [], looseTracks.Contains(track.ScnPath)))
            .OrderBy(e => e.Label, StringComparer.InvariantCultureIgnoreCase)];
    }

    private Dictionary<string, List<ModItem>> SeriesOf(Func<ModInfo, IEnumerable<string>> paths)
    {
        // A catch-all (All Tracks and Vehicles) has everything: it comes last.
        var series = new Dictionary<string, List<ModItem>>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods.OrderBy(m => m.IsCatchAll))
            foreach (var path in paths(mod).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!series.TryGetValue(path, out var list)) series[path] = list = [];
                list.Add(new ModItem(mod.FileName, ModLabel(mod)));
            }
        return series;
    }

    public PreviewSource? Preview(string? selection, bool isTrack)
    {
        if (selection is null) return null;
        if (isTrack) return catalog.FindTrack(selection) is { } track ? new PreviewSource(track.ScnPath, true) : null;
        return catalog.FindCar(selection) is { } car ? new PreviewSource(car.Path, false, car.Team) : null;
    }

    // The player-file values for the choice, and for a quick drive our .rfm.
    public DrivePlan Plan(string rfm, string? vehicle, string? track, string profile, string start = StartModes.Menu)
    {
        var car = (vehicle is null ? null : catalog.FindCar(vehicle)) ?? throw new IOException("Pick a car first.");
        var scene = (track is null ? null : catalog.FindTrack(track)) ?? throw new IOException("Pick a track first.");
        var mod = FindMod(rfm);
        // The stock catch-all can select cars that require their own series' asset paths.
        if (IsQuickDrive(rfm) || (IsStockCatchAll(mod) && start is StartModes.Practice or StartModes.Race))
        {
            var quick = QuickDriveRfm.Build(catalog, car, scene);
            var quickCareer = Path.Combine("UserData", profile, Path.GetFileNameWithoutExtension(quick.FileName) + ".cch");
            return new DrivePlan(quick.Selection.ToDictionary(), quickCareer, quick.Selection.VehicleFile, quick.FileName, quick.Content);
        }
        if (mod is null) throw new IOException($"The mod {rfm} is no longer in this install.");
        var selection = ModCatalog.Selection(catalog, mod, car, scene);
        var values = selection.ToDictionary();
        // A season the player picked in a mod with seasons is theirs to keep.
        if (mod.Seasons.Count > 0) values.Remove("Season");
        var career = Path.Combine("UserData", profile, Path.GetFileNameWithoutExtension(mod.FileName) + ".cch");
        return new DrivePlan(values, career, selection.VehicleFile, null, null);
    }

    // What the player last picked in the game (for an install the launcher has not seen yet).
    public InstallChoice FromPlayer(string game, string profile)
    {
        try
        {
            var file = GameTextFile.Load(Installations.PlayerFilePath(game, profile));
            var rfm = file.Get("Game Description");
            return new InstallChoice(game, profile, rfm is not null && FindMod(rfm) is not null ? rfm : null, file.Get("Vehicle File"), file.Get("Scene File"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new InstallChoice(game, profile); }
    }

    private bool IsQuickDrive(string file) => file.Equals(QuickDrive, StringComparison.OrdinalIgnoreCase);
    private static bool IsStockCatchAll(ModInfo? mod) => mod is { IsCatchAll: true } &&
        mod.FileName.Equals("ANY_DEV_ONLY.rfm", StringComparison.OrdinalIgnoreCase);
    internal ModInfo? FindMod(string file) => mods.FirstOrDefault(m => m.FileName.Equals(file, StringComparison.OrdinalIgnoreCase));
    internal CarInfo? FindCar(string path) => catalog.FindCar(path);
    internal TrackInfo? FindTrack(string path) => catalog.FindTrack(path);

    // Generic series can list a car without supplying its <VEHDIR> and menu.
    // Never trade away the chosen layout or guess between equally good matches.
    internal string? SeriesForCar(string? current, string? vehicle, string? layout)
    {
        if (vehicle == null || FindCar(vehicle) is not { Drivable: true } car ||
            layout == null || FindTrack(layout) is not { } track) return null;
        bool OwnFolder(ModInfo m) => !m.VehiclesDir.Equals(catalog.VehiclesDir,StringComparison.OrdinalIgnoreCase);
        bool Specific(ModInfo m) => !m.IsCatchAll || OwnFolder(m);
        bool HasCar(ModInfo m) => m.Cars.Contains(car);
        if (current != null && FindMod(current) is { } selected && Specific(selected) && HasCar(selected)) return null;
        var matches = mods.Where(m => Specific(m) && HasCar(m) && m.Tracks.Contains(track) &&
            CarDependencies.SeriesWarning(catalog.GameFolder,m) == null).ToList();
        if (matches.Any(OwnFolder)) matches.RemoveAll(m => !OwnFolder(m));
        return matches.Count == 1 ? matches[0].FileName : null;
    }

    private string Plr(string path) => ModCatalog.PlrPath(catalog, path);

    private static string ModLabel(ModInfo mod) => ModCatalog.FirstNonEmpty(mod.Name, Path.GetFileNameWithoutExtension(mod.FileName));

    private static string CarLabel(CarInfo car)
    {
        var label = ModCatalog.FirstNonEmpty(car.Description, Path.GetFileNameWithoutExtension(car.Path));
        if (car.Number.Length > 0 && !label.Contains('#')) label += " #" + car.Number;
        if (car.Team.Length > 0 && !label.Contains(car.Team, StringComparison.OrdinalIgnoreCase)) label += " (" + car.Team + ")";
        return label;
    }

    private static string TrackLabel(TrackInfo track)
    {
        var label = ModCatalog.FirstNonEmpty(track.TrackName, track.SceneName, Path.GetFileNameWithoutExtension(track.ScnPath));
        if (track.EventName.Length > 0 && !label.Contains(track.EventName, StringComparison.OrdinalIgnoreCase) && !track.EventName.Contains(label, StringComparison.OrdinalIgnoreCase))
            label += " — " + track.EventName;
        return label;
    }

    // Equal labels get their file name, so every entry can be told apart.
    private static List<Item> Labelled(IEnumerable<(string Path, string Label, string File)> items)
    {
        var list = items.ToList();
        var duplicate = list.GroupBy(i => i.Label, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. list.Select(i => new Item(i.Path, duplicate.Contains(i.Label) ? $"{i.Label}  [{i.File}]" : i.Label))];
    }
}

// Quick drive's searches over the car and track lists (ProJict ce872eed): every word typed must appear
// in the name, the value or the search words (DriveContent.SearchText), in any order and case.
internal static class DriveSearch
{
    public static string[] Words(string? text) => (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    public static bool Matches(Option item, string[] words, string search = "") =>
        words.All(word =>
        {
            if (word.StartsWith('#'))
            {
                if (ContentTags.Matches(item.Value, word)) return true;
                // Racing numbers such as #27 are also part of car names.
                if (word.Length < 2 || !char.IsDigit(word[1])) return false;
            }
            return item.Label.Contains(word, StringComparison.CurrentCultureIgnoreCase) ||
                   item.Value.Contains(word, StringComparison.OrdinalIgnoreCase) ||
                   search.Contains(word, StringComparison.CurrentCultureIgnoreCase);
        });

    // The items a search finds, in their list's order; none for an empty search.
    public static List<Option> Find(IEnumerable<Option> items, string? text, Func<string, string>? search)
    {
        var words = Words(text);
        return words.Length == 0 ? [] : [.. items.Where(item => Matches(item, words, search?.Invoke(item.Value) ?? ""))];
    }
}
