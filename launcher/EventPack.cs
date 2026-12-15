using System.IO.Compression;

namespace RFactor1VR;

// Only standard rFactor content folders. No recursive game-folder export or file paths from clients.
internal static partial class EventPack
{
    internal static readonly ModArchiveLimits Limits = new(20000, 2L * 1024 * 1024 * 1024);
    private static readonly HashSet<string> Vehicle = new(StringComparer.OrdinalIgnoreCase) {
        ".veh",".hdv",".gen",".gmt",".mas",".dds",".tga",".bmp",".cam",".pm",".ini",".tbc",".sfx",".rfc",".rcd",".dam",".tyr"
    };
    private static readonly HashSet<string> Circuit = new(StringComparer.OrdinalIgnoreCase) {
        ".gdb",".scn",".aiw",".cam",".mas",".gmt",".dds",".tga",".bmp",".jpg",".tdf",".wet",".wav",".hat"
    };

    internal static bool Allowed(string relative, string series) => Allowed(relative,series,null);

    private static bool Allowed(string relative, string series, SeriesFolders? folders)
    {
        var path = relative.Replace('/','\\');
        if (ModArchiveInstaller.CheckRelativePath(path,out var problem) != path || problem != null) return false;
        if (path.Equals(@"rFm\" + series + ".rfm",StringComparison.OrdinalIgnoreCase))
            return Path.GetFileName(path).Equals(series + ".rfm",StringComparison.OrdinalIgnoreCase);
        if (folders?.Allows(path) == true) return true;
        var parts = path.Split('\\');
        if (parts.Length < 4 || !parts[0].Equals("GameData",StringComparison.OrdinalIgnoreCase)) return false;
        string ext = Path.GetExtension(path);
        return parts[1].ToLowerInvariant() switch {
            "vehicles" => Vehicle.Contains(ext),
            "locations" => Circuit.Contains(ext),
            "sounds" => ext.Equals(".wav",StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    internal static string[] Select(string game, ModInfo mod, TrackInfo track, IEnumerable<CarInfo> cars)
    {
        return SelectFiles(game,mod.Path,track.ScnPath,track.GdbPath,cars.Select(c => c.Path),null);
    }

    // TerrainDataFile is relative to the layout's GDB. It often names a shared
    // file one directory up, sometimes with a completely different stem.
    private static string? TerrainFile(string game, string gdb, EventMounts? mounts = null, bool sharing = true)
    {
        // A nonstandard layout may still be playable locally. Never follow
        // references outside the track's folder when building or checking a ZIP.
        string? Unsupported() => sharing
            ? throw new IOException("The event terrain file must be inside the selected track folder.")
            : null;
        var source = mounts?.Resolve(gdb) ?? gdb;
        foreach (var line in RfText.Lines(RfText.ReadText(source,256*1024)))
        {
            if (!RfText.TrySplit(RfText.StripComment(line),out var key,out var value) ||
                !key.Equals("TerrainDataFile",StringComparison.OrdinalIgnoreCase) || value.Length == 0) continue;
            var locations = Path.Combine(game,"GameData","Locations");
            if (!SafeFiles.IsInside(gdb,locations)) return Unsupported();
            var folder = Path.GetRelativePath(locations,gdb).Split('\\')[0];
            var dir = Path.GetDirectoryName(gdb)!;
            value = value.Replace('/','\\');
            while (value.StartsWith(@"..\",StringComparison.Ordinal))
            {
                if (dir.Equals(locations,StringComparison.OrdinalIgnoreCase)) return Unsupported();
                dir = Path.GetDirectoryName(dir)!;
                value = value[3..];
            }
            var name = ModArchiveInstaller.CheckRelativePath(value,out var problem);
            if (name == null || problem != null || !name.EndsWith(".tdf",StringComparison.OrdinalIgnoreCase) ||
                !SafeFiles.IsInside(dir,Path.Combine(locations,folder))) return Unsupported();
            return Path.Combine(dir,name);
        }
        return null;
    }

    internal static void CheckTerrain(string game, TrackInfo track)
    {
        try
        {
            if (TerrainFile(game,track.GdbPath,sharing:false) is { } file && !File.Exists(file))
                throw new IOException($"Missing {Path.GetFileName(file)}. Download the updated event or reinstall the track.");
        }
        catch (UnauthorizedAccessException e) { throw new IOException("Cannot read the installed track layout.",e); }
    }

    internal static string[] SelectOpen(string game, OpenSeries series, OpenItem layout, OpenItem[] cars, EventMounts mounts, CancellationToken token)
    {
        if (series.Item.Id != Path.GetFileName(series.Item.Id) || !series.Item.Id.EndsWith(".rfm",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a standard rFm series to share.");
        var selected = cars.Append(layout).ToArray();
        if (selected.Any(i => i.Mount.Length > 0 && i.Archive.Length == 0))
            throw new IOException("Read content again with the updated Open-rFactor engine before sharing mounted mods.");
        mounts.Load(selected.Select(i => i.Archive).Prepend(series.Archive),token);
        var rfm = Path.Combine(game,"rFm",series.Item.Id);
        if (series.Archive.Length > 0 && mounts.Resolve(rfm) == rfm ||
            selected.Any(i => i.Archive.Length > 0 && mounts.Resolve(Path.GetFullPath(i.Id,game)) == Path.GetFullPath(i.Id,game)))
            throw new IOException("The selected package no longer contains the catalog files. Read content again.");
        var gdb = Path.ChangeExtension(Path.GetFullPath(layout.Id,game),".gdb");
        return SelectFiles(game,rfm,Path.ChangeExtension(gdb,".scn"),gdb,
            cars.Select(c => Path.GetFullPath(c.Id,game)),mounts,token);
    }

    internal static string[] SelectFiles(string game, string rfm, string scene, string gdb, IEnumerable<string> cars, EventMounts? mounts,
        CancellationToken token = default)
    {
        string series = LanRoom.ContentId(rfm);
        var folders = SeriesFolders.Read(game,series,mounts);
        string Source(string file) => mounts?.Resolve(file) ?? file;
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var leaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var vehicles = cars.ToArray();
        if (vehicles.Length == 0) throw new IOException("No cars selected for sharing.");
        void Check(string file)
        {
            if (!SafeFiles.IsInside(file,game) || SafeFiles.CrossesReparsePoint(file,game))
                throw new IOException("Only local content inside the game folder can be shared.");
        }
        void Add(string file)
        {
            token.ThrowIfCancellationRequested();
            Check(file);
            var relative = Path.GetRelativePath(game,file);
            if (!Allowed(relative,series,folders) || !File.Exists(Source(file)))
                throw new IOException($"Unsupported or missing event file: {relative}");
            files.Add(relative);
            if (files.Count > Limits.MaxEntries) throw new IOException("The event has too many files to share.");
        }
        Add(rfm);
        folders.Collect(game,mounts,Add,token);
        Add(scene);
        Add(gdb);
        TrackFiles(game,scene,gdb,mounts,Add,token);
        void Walk(string source, string category, Action<string,bool> add)
        {
            string root = Path.Combine(game,"GameData",category);
            var leaf = Path.GetDirectoryName(source)!;
            for (var dir = leaf; dir != null && SafeFiles.IsInside(dir,root) &&
                 !dir.Equals(root,StringComparison.OrdinalIgnoreCase); dir = Path.GetDirectoryName(dir))
            {
                // A team folder can also be the parent of another car's folder.
                // Visit it as a leaf once so its loose livery textures are included.
                if (dir == leaf ? !leaves.Add(dir) : !visited.Add(dir)) break;
                Check(dir);
                if (Directory.Exists(dir))
                    foreach (string file in Directory.EnumerateFiles(dir)) add(file,dir == leaf);
                if (mounts != null)
                    foreach (var file in mounts.Children(dir)) add(file,dir == leaf);
            }
        }
        var layout = Path.GetFileNameWithoutExtension(scene);
        var stems = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {layout,layout+"_loading",layout+"mini",layout+"Thmb"};
        Walk(scene,"Locations",(file,leaf) => {
            if (leaf && Circuit.Contains(Path.GetExtension(file)) && !file.EndsWith(".mas",StringComparison.OrdinalIgnoreCase) &&
                stems.Contains(Path.GetFileNameWithoutExtension(file)))
                Add(file);
        });
        var safety = folders.FindSafetyCar(game,mounts,token);
        foreach (var car in safety == null ? vehicles : vehicles.Append(safety))
        {
            Add(car);
            Walk(car,"Vehicles",(file,leaf) => {
                var ext = Path.GetExtension(file);
                if (!Vehicle.Contains(ext) || ext.Equals(".veh",StringComparison.OrdinalIgnoreCase)) return;
                // Shared physics, models and textures live above the selected team folders.
                if (!leaf && ext.ToLowerInvariant() is ".dds" or ".tga" or ".bmp") return;
                Add(file);
            });
        }
        // Team folders sometimes contain personal configuration alongside vehicle data.
        // Keep only INIs referenced by a vehicle or physics file. Engine names can omit .ini.
        var configs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var upgrades = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in files.Where(p => Path.GetExtension(p).ToLowerInvariant() is ".veh" or ".hdv" or ".gen"))
        foreach (var line in File.ReadLines(Source(Path.Combine(game,path)),CodePages.Windows1252))
        {
            if (!RfText.TrySplit(RfText.StripComment(line),out var key,out var value)) continue;
            var name = Path.GetFileName(value);
            configs.Add(name.EndsWith(".ini",StringComparison.OrdinalIgnoreCase) ? name : name+".ini");
            if (key.Equals("Upgrades",StringComparison.OrdinalIgnoreCase) && path.EndsWith(".veh",StringComparison.OrdinalIgnoreCase))
                upgrades.Add(name);
        }
        // Upgrade levels can replace the default HDV engine and gearbox.
        foreach (var path in files.Where(p => p.EndsWith(".ini",StringComparison.OrdinalIgnoreCase) && upgrades.Contains(Path.GetFileName(p))))
            configs.UnionWith(CarDependencies.PhysicsFiles(Source(Path.Combine(game,path)),upgrades:true));
        files.RemoveWhere(p => p.EndsWith(".ini",StringComparison.OrdinalIgnoreCase) && !configs.Contains(Path.GetFileName(p)));
        // Sound references are relative to GameData\Sounds. Never follow absolute paths or "..".
        foreach (var sfx in files.Where(p => p.EndsWith(".sfx",StringComparison.OrdinalIgnoreCase)).ToArray())
        foreach (var line in File.ReadLines(Source(Path.Combine(game,sfx)),CodePages.Windows1252))
        {
            var sound = line.Split("//")[0].Split('=').Last().Split(',').Last().Trim().Trim('"').Replace('/','\\');
            var rel = @"GameData\Sounds\"+sound;
            if (sound.EndsWith(".wav",StringComparison.OrdinalIgnoreCase) && Allowed(rel,series) &&
                File.Exists(Source(Path.Combine(game,rel)))) Add(Path.Combine(game,rel));
        }
        return files.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static long Measure(string game, string[] paths, EventMounts mounts, CancellationToken token)
    {
        long total = 0;
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            total += new FileInfo(mounts.Resolve(Path.Combine(game,path))).Length;
            if (total > Limits.MaxTotalBytes)
                throw new IOException("The track and cars exceed 2 GB uncompressed. Choose fewer classes or a smaller event.");
        }
        return total;
    }

    internal static void Write(string game, string series, string[] paths, string zip, CancellationToken cancel, EventMounts? mounts = null)
    {
        if (paths.Length is 0 || paths.Length > Limits.MaxEntries) throw new IOException("Invalid event package size.");
        var folders = SeriesFolders.Read(game,series,mounts);
        using var output = new FileStream(zip,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var archive = new ZipArchive(output,ZipArchiveMode.Create);
        long total = 0;
        foreach (var path in paths)
        {
            cancel.ThrowIfCancellationRequested();
            var file = SessionJournal.CheckRelative(game,path);
            if (!Allowed(path,series,folders) || SafeFiles.CrossesReparsePoint(file,game)) throw new IOException("Unsafe event file.");
            using var input = File.OpenRead(mounts?.Resolve(file) ?? file);
            total += input.Length;
            if (total > Limits.MaxTotalBytes) throw new IOException("Event sharing is limited to 2 GB uncompressed.");
            using var entry = archive.CreateEntry(path.Replace('\\','/'),CompressionLevel.Fastest).Open();
            input.CopyTo(entry);
        }
    }

    internal static string OpenPackage(string game, ModArchivePlan plan) =>
        Path.Combine(game,"Mods",$"rf1vr-event-{plan.ArchiveSha256[..20].ToLowerInvariant()}.zip");

    // Let Open-rFactor mount the reviewed files without modifying the original game data.
    // Repack the staged entries so the engine never has to interpret an untrusted ZIP directory.
    internal static void InstallOpen(ModArchivePlan plan, string game, LanRoom room, CancellationToken token)
    {
        if (!room.Vulkan || OpenRFactor.ValidData(game) == null) throw new IOException("Choose valid Open-rFactor game data.");
        Review(plan,game,room);
        string destination = OpenPackage(game,plan);
        if (SafeFiles.CrossesReparsePoint(destination,game)) throw new IOException("Cannot install into a linked Mods folder.");
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temp = Path.Combine(folder.FullName,Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Write(plan.StagingFolder,room.Series,plan.Files.Select(f => f.StagedPath).ToArray(),temp,token);
            token.ThrowIfCancellationRequested();
            File.Move(temp,destination,false);
        }
        finally { File.Delete(temp); }
    }

    internal static ModArchivePreview Review(ModArchivePlan plan, string game, LanRoom room)
    {
        if (room.CarFilter == null || room.Offer == null || !room.Offer.Valid || !room.Offer.Sha256.Equals(plan.ArchiveSha256,StringComparison.OrdinalIgnoreCase) ||
            !plan.CanInstall || plan.Ignored.Count != 0 || plan.NestedArchives.Count != 0 ||
            !plan.Files.Any(f => f.StagedPath.Equals($@"rFm\{room.Series}.rfm",StringComparison.OrdinalIgnoreCase)))
            throw new IOException("The event ZIP is invalid or missing the advertised series.");
        var folders = SeriesFolders.Read(plan.StagingFolder,room.Series,null);
        if (plan.Files.Any(f => !Allowed(f.TargetPath,room.Series,folders) || !f.TargetPath.Equals(f.StagedPath,StringComparison.OrdinalIgnoreCase)) ||
            !plan.Files.Any(f => f.TargetPath.EndsWith(".veh",StringComparison.OrdinalIgnoreCase)))
            throw new IOException("The ZIP contains unexpected files or is missing the selected cars or layout.");
        var paths = plan.Files.Select(f => f.TargetPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var layouts = paths.Where(p => p.EndsWith(".gdb",StringComparison.OrdinalIgnoreCase)).ToArray();
        if (layouts.Length != 1 || LanRoom.ContentId(layouts[0]) != room.Track ||
            paths.Count(p => p.StartsWith(@"GameData\Locations\",StringComparison.OrdinalIgnoreCase) && p.EndsWith(".scn",StringComparison.OrdinalIgnoreCase)) != 1)
            throw new IOException("The event ZIP must contain exactly one layout.");
        var gdb = Path.Combine(plan.StagingFolder,layouts[0]);
        void Require(string file)
        {
            if (!paths.Contains(Path.GetRelativePath(plan.StagingFolder,file)))
                throw new IOException($"The host’s ZIP is missing {Path.GetFileName(file)}. Ask the host to rebuild the event with the updated launcher.");
        }
        folders.Collect(plan.StagingFolder,null,Require,default);
        var scene = Path.ChangeExtension(gdb,".scn");
        Require(scene);
        TrackFiles(plan.StagingFolder,scene,gdb,null,Require,default,game);
        var filter = RfFilter.Compile(room.CarFilter);
        bool hasDriver = false, hasSafety = false;
        foreach (var car in plan.Files.Where(f => f.TargetPath.EndsWith(".veh",StringComparison.OrdinalIgnoreCase)))
        {
            if (folders.Vehicles != null && !car.TargetPath.StartsWith(folders.Vehicles+"\\",StringComparison.OrdinalIgnoreCase))
                throw new IOException("The ZIP contains a car outside the series vehicle folder.");
            var text = RfText.ReadText(Path.Combine(plan.StagingFolder,car.StagedPath),256*1024);
            var classes = RfText.Get(RfText.Parse(text),"Classes");
            var words = RfFilter.Words(classes ?? "");
            if (RfFilter.SafetyCar(words))
            {
                if (hasSafety || !folders.IsSafetyCar(car.TargetPath))
                    throw new IOException("The ZIP contains an unexpected safety car.");
                hasSafety = true;
                continue;
            }
            if (words.Contains("AI_ONLY") || !filter.Matches(words))
                throw new IOException("The ZIP contains a car outside the advertised classes.");
            hasDriver = true;
        }
        if (!hasDriver) throw new IOException("The event ZIP is missing a playable car.");
        var preview = ModArchiveInstaller.Preview(plan,game,openData:room.Vulkan);
        if (preview.Files.FirstOrDefault(f=>f.Change==ModFileChange.Replaced) is { } conflict)
            throw new IOException($"Your copy of {conflict.TargetPath} differs from the host’s. No files installed. Check the mod versions with the host.");
        return preview;
    }
}
