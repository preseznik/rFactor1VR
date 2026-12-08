namespace RFactor1VR;

internal enum ContentSeverity { Error, Warning }

// One problem the check found. Content: the car, track or mod (and how many more share it); File:
// the file to show in Explorer (the .veh, .gen, .scn, .gdb or .rfm that names what is missing).
internal sealed record ContentProblem(ContentSeverity Severity, string Kind, string Content, string Problem, string File)
{
    public string SeverityText => Severity == ContentSeverity.Error ? "Error" : "Warning";
}

// Checks an install's content for what keeps rFactor from loading it, without changing anything:
//   cars: the files a .veh names (HDVehicle, Graphics, Sounds, …) and the MAS archives its graphics
//     file (.gen) loads through its SearchPath entries (<VEHDIR> the vehicles folder, <TEAMDIR> the
//     .veh's own folder);
//   tracks: the MAS archives a .scn loads (SearchPath entries are under the tracks folder), and the
//     AI path (.aiw) a layout needs for its pit lane, grid and AI cars;
//   mods: a mod whose filters admit no installed car or track.
// A file counts as missing only when no file of that name is anywhere in the install's GameData (or
// a mod's own vehicles or tracks folder), so content the game finds some other way is never flagged.
// The same problem in many cars of one mod (each livery has its own .veh) is one row.
internal static class ContentCheck
{
    private static readonly string[] VehicleFiles = ["HDVehicle", "Graphics", "Spinner", "Sounds", "Cameras", "HeadPhysics", "Cockpit", "Upgrades"];
    private const int TextLimit = 1024 * 1024;

    public static List<ContentProblem> Run(ModCatalog catalog, Func<CarInfo, string> carLabel, Func<TrackInfo, string> trackLabel,
        Func<ModInfo, string> modLabel, CancellationToken cancel = default)
    {
        var roots = new[] { Path.Combine(catalog.GameFolder, "GameData"), catalog.VehiclesDir, catalog.TracksDir }
            .Concat(catalog.Mods.SelectMany(m => new[] { m.VehiclesDir, m.TracksDir }))
            .Where(Directory.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var walk = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var root in roots.Where(r => !roots.Any(o => o != r && SafeFiles.IsInside(r, o))))
            foreach (var file in Directory.EnumerateFiles(root, "*", walk))
            {
                cancel.ThrowIfCancellationRequested();
                names.Add(Path.GetFileName(file));
                if (file.EndsWith(".mas", StringComparison.OrdinalIgnoreCase)) names.UnionWith(MasNames(file));
            }

        var found = new List<(ContentSeverity Severity, string Kind, string Content, string Problem, string File)>();
        var gens = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase); // .gen path → its missing MAS files

        foreach (var car in catalog.Cars)
        {
            cancel.ThrowIfCancellationRequested();
            List<RfEntry> entries;
            try { entries = RfText.Parse(RfText.ReadText(car.Path, TextLimit)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { found.Add((ContentSeverity.Error, "Car", carLabel(car), "The .veh file cannot be read: " + error.Message, car.Path)); continue; }
            var folder = Path.GetDirectoryName(car.Path)!;
            foreach (var key in VehicleFiles)
            {
                if (RfText.Get(entries, key) is not { Length: > 0 } value || value.Contains('<')) continue;
                var name = Path.GetFileName(value.Replace('/', '\\'));
                if (name.Length == 0) continue;
                var path = Nearest(folder, car.VehiclesDir, value);
                if (path is null && !names.Contains(name))
                {
                    found.Add((ContentSeverity.Error, "Car", carLabel(car), $"{key} file {name} is missing", car.Path));
                    continue;
                }
                if (key != "Graphics" || path is null) continue;
                if (!gens.TryGetValue(path, out var missing)) gens[path] = missing = MissingMas(path, folder, car.VehiclesDir, names);
                foreach (var mas in missing) found.Add((ContentSeverity.Error, "Car", carLabel(car), $"MAS archive {mas} is missing (loaded by {Path.GetFileName(path)})", path));
            }
        }

        foreach (var track in catalog.Tracks)
        {
            cancel.ThrowIfCancellationRequested();
            if (track.AiwPath is null)
                found.Add((ContentSeverity.Warning, "Track", trackLabel(track), "No AI path (.aiw): rFactor needs it for the pit lane, the grid and AI cars", track.GdbPath));
            if (!File.Exists(track.ScnPath)) continue;
            foreach (var mas in MissingMas(track.ScnPath, track.TracksDir, track.TracksDir, names))
                found.Add((ContentSeverity.Error, "Track", trackLabel(track), $"MAS archive {mas} is missing", track.ScnPath));
        }

        foreach (var mod in catalog.Mods.Where(m => !m.IsCatchAll && !QuickDriveRfm.IsQuickDriveFile(m.Path)))
        {
            if (mod.Cars.Count == 0)
                found.Add((ContentSeverity.Warning, "Mod", modLabel(mod), $"No installed car fits its vehicle filter ({mod.VehicleFilter})", mod.Path));
            if (mod.Tracks.Count == 0)
                found.Add((ContentSeverity.Warning, "Mod", modLabel(mod), $"No installed track fits its track filter ({mod.TrackFilter})", mod.Path));
        }

        // One row per problem and file: the cars of one mod share their .gen and usually their faults.
        return [.. found.GroupBy(f => (f.Severity, f.Kind, f.Problem, Shared: f.Kind == "Car" && f.Problem.StartsWith("MAS", StringComparison.Ordinal) ? f.File : Path.GetDirectoryName(Path.GetDirectoryName(f.File))))
            .Select(g =>
            {
                var contents = g.Select(f => f.Content).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var first = g.First();
                var label = contents.Count > 1 ? $"{contents[0]} and {contents.Count - 1} more" : contents[0];
                return new ContentProblem(first.Severity, first.Kind, label, first.Problem, first.File);
            })
            .OrderBy(p => p.Severity).ThenBy(p => p.Kind == "Mod" ? 2 : p.Kind == "Track" ? 1 : 0).ThenBy(p => p.Content, StringComparer.InvariantCultureIgnoreCase)];
    }

    // The files packed in a MAS archive (gMotor MAS 2): a scrambled 16-byte signature, the file count at
    // 0x14, then a 256-byte entry per file from 0x1C, its name (ended by a zero) 4 bytes in.
    private static readonly byte[] MasSignature = Convert.FromHexString("C8CFD2D8CED8E6C9CADDD8BEBBA6BF90");

    internal static IEnumerable<string> MasNames(string path)
    {
        var list = new List<string>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var header = new byte[0x1C];
            if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length || !header.AsSpan(0, 16).SequenceEqual(MasSignature)) return list;
            var count = BitConverter.ToInt32(header, 0x14);
            if (count is <= 0 or > 100_000 || 0x1C + (long)count * 256 > stream.Length) return list;
            var table = new byte[count * 256];
            if (stream.ReadAtLeast(table, table.Length, throwOnEndOfStream: false) < table.Length) return list;
            for (var i = 0; i < count; i++)
            {
                var field = table.AsSpan(i * 256 + 4, 252);
                var end = field.IndexOf((byte)0);
                if (end > 0) list.Add(RfText.Decode(field[..end]));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return list;
    }

    // The game looks for a .veh's files from its folder up to the vehicles folder.
    private static string? Nearest(string folder, string root, string value)
    {
        var relative = value.Replace('/', '\\').TrimStart('\\');
        for (var dir = folder; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, relative);
            if (File.Exists(candidate)) return candidate;
            if (Path.TrimEndingDirectorySeparator(dir).Equals(Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase)) break;
            if (!SafeFiles.IsInside(dir, root)) break;
        }
        return null;
    }

    // The MASFile entries of a .gen or .scn found in none of its SearchPath folders and nowhere else.
    private static List<string> MissingMas(string file, string team, string root, HashSet<string> names)
    {
        var missing = new List<string>();
        string text;
        try { text = RfText.ReadText(file, TextLimit); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return missing; }
        // Besides its SearchPath entries, the vehicles (or tracks) folder itself and the file's own folder:
        // spinner .gen files name "Rayzor\Rayzor.mas" with no SearchPath at all.
        var searchPaths = new List<string> { Path.GetFullPath(root), Path.GetDirectoryName(Path.GetFullPath(file))! };
        var archives = new List<string>();
        foreach (var raw in RfText.Lines(text))
        {
            if (!RfText.TrySplit(RfText.StripComment(raw).Trim(), out var key, out var value) || value.Length == 0) continue;
            if (key.Equals("SearchPath", StringComparison.OrdinalIgnoreCase))
            {
                var path = value.Replace("<VEHDIR>", root + "\\", StringComparison.OrdinalIgnoreCase).Replace("<TEAMDIR>", team + "\\", StringComparison.OrdinalIgnoreCase).Replace('/', '\\');
                if (path.Contains('<')) continue;
                try { searchPaths.Add(Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(root, path))); }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { }
            }
            else if (key.Equals("MASFile", StringComparison.OrdinalIgnoreCase) && !value.Contains('<')) archives.Add(value.Replace('/', '\\'));
        }
        foreach (var mas in archives.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (searchPaths.Any(dir => File.Exists(Path.Combine(dir, mas)))) continue;
            if (names.Contains(Path.GetFileName(mas))) continue;
            missing.Add(Path.GetFileName(mas));
        }
        return missing;
    }
}
