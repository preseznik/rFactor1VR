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
    private ModInfo? FindMod(string file) => mods.FirstOrDefault(m => m.FileName.Equals(file, StringComparison.OrdinalIgnoreCase));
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
