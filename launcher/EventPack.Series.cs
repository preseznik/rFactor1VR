namespace RFactor1VR;

internal static partial class EventPack
{
    // Reconstruct the scope from the RFM on both ends. Never export the stock
    // UI, a different series' menus or a whole car folder for a showroom prop.
    private sealed record SeriesFolders(string? Menu, string? Vehicles, string? Drivers, string? SafetyCar)
    {
        private readonly HashSet<string> clips = new(StringComparer.OrdinalIgnoreCase);

        internal static SeriesFolders Read(string root, string series, EventMounts? mounts)
        {
            var relative = $@"rFm\{series}.rfm";
            if (!Allowed(relative,series)) throw new IOException("Invalid event series.");
            var file = Path.Combine(root,relative);
            if (SafeFiles.CrossesReparsePoint(file,root)) throw new IOException("Cannot share a linked series.");
            var rfm = RfText.Parse(RfText.ReadText(mounts?.Resolve(file) ?? file,1024*1024));
            var config = RfText.Block(rfm,"ConfigOverrides") ?? [];
            string? Folder(string key, string parent)
            {
                if (RfText.Get(config,key) is not {Length:>0} value) return null;
                var name = ModArchiveInstaller.CheckRelativePath(value,out var problem);
                if (problem != null || name == null) throw new IOException($"Unsupported series folder ({key}).");
                if (name.Equals(parent,StringComparison.OrdinalIgnoreCase)) return null;
                if (!name.StartsWith(parent+"\\",StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith(@"UIData\UISounds\",StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(@"UIData\UISounds",StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"Only custom {key} folders under {parent} can be shared.");
                return name;
            }
            var safety = RfText.Get(rfm,"SafetyCar");
            if (!string.IsNullOrEmpty(safety) && (ModArchiveInstaller.CheckRelativePath(safety,out var problem) is not { } path ||
                problem != null || !path.EndsWith(".veh",StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Invalid series safety car path.");
            var folders = new SeriesFolders(Folder("OptionsDir","UIData"),Folder("VehiclesDir",@"GameData\Vehicles"),
                Folder("DriversDir",@"GameData\Talent"),safety?.Replace('/','\\'));
            if (folders.Vehicles != null)
            {
                // Some showroom meshes play a same-name Bink texture (e.g. video_lcd.gmt).
                // Do not share intro movies or unrelated clips alongside the cars.
                var scene = Path.Combine(root,folders.Vehicles,"Vview.scn");
                if (SafeFiles.CrossesReparsePoint(scene,root)) throw new IOException("Cannot share a linked showroom.");
                var source = mounts?.Resolve(scene) ?? scene;
                if (File.Exists(source))
                    foreach (var line in RfText.Lines(RfText.ReadText(source,1024*1024)))
                    {
                        if (!RfText.TrySplit(RfText.StripComment(line),out var key,out var value) ||
                            !key.Equals("MeshFile",StringComparison.OrdinalIgnoreCase)) continue;
                        var end = value.IndexOf(".gmt",StringComparison.OrdinalIgnoreCase);
                        if (end > 0) folders.clips.Add(Path.GetFileName(value[..end])+".bik");
                    }
            }
            return folders;
        }

        // The RFM normally gives just a filename. Only search its own vehicle tree,
        // including already staged Open-rFactor packages, never other mod archives.
        internal bool IsSafetyCar(string relative)
        {
            if (string.IsNullOrEmpty(SafetyCar)) return false;
            var folder = (Vehicles ?? @"GameData\Vehicles") + "\\";
            return relative.StartsWith(folder,StringComparison.OrdinalIgnoreCase) && SafetyCar.Equals(
                SafetyCar.Contains('\\') ? relative[folder.Length..] : Path.GetFileName(relative),StringComparison.OrdinalIgnoreCase);
        }

        internal string? FindSafetyCar(string game, EventMounts? mounts, CancellationToken token)
        {
            if (string.IsNullOrEmpty(SafetyCar)) return null;
            var root = Path.Combine(game,Vehicles ?? @"GameData\Vehicles");
            if (SafeFiles.CrossesReparsePoint(root,game)) throw new IOException("Cannot share a linked vehicle folder.");
            var options = new EnumerationOptions { RecurseSubdirectories=true, AttributesToSkip=FileAttributes.ReparsePoint };
            var local = Directory.Exists(root) ? Directory.EnumerateFiles(root,"*.veh",options) : [];
            string? found = null;
            foreach (var file in local.Concat(mounts?.Vehicles ?? []))
            {
                token.ThrowIfCancellationRequested();
                if (!IsSafetyCar(Path.GetRelativePath(game,file)) || file.Equals(found,StringComparison.OrdinalIgnoreCase)) continue;
                if (SafeFiles.CrossesReparsePoint(file,game)) throw new IOException("Cannot share a linked safety car.");
                var classes = RfText.Get(RfText.Parse(RfText.ReadText(mounts?.Resolve(file) ?? file,256*1024)),"Classes");
                if (classes == null || !RfFilter.SafetyCar(RfFilter.Words(classes))) continue;
                if (found != null) throw new IOException($"Multiple safety cars named {SafetyCar} in the series. Check the installed mods.");
                found = file;
            }
            return found;
        }

        internal bool Allows(string path)
        {
            var dir = Path.GetDirectoryName(path);
            var name = Path.GetFileName(path).ToLowerInvariant();
            var ext = Path.GetExtension(name);
            if (Menu != null)
            {
                if (Menu.Equals(dir,StringComparison.OrdinalIgnoreCase))
                    return name == "ui.osc" || ext is ".mas" or ".uit" or ".bmp" or ".jpg" or ".tga" or ".dds";
                if (Path.Combine(Menu,"UISounds").Equals(dir,StringComparison.OrdinalIgnoreCase)) return ext == ".wav";
            }
            if (Drivers != null && Drivers.Equals(dir,StringComparison.OrdinalIgnoreCase)) return ext == ".rcd";
            return Vehicles != null && Vehicles.Equals(dir,StringComparison.OrdinalIgnoreCase) &&
                (name is "vview.scn" or "multiplayervehicle.scn" || clips.Contains(name));
        }

        internal void Collect(string root, EventMounts? mounts, Action<string> add, CancellationToken token)
        {
            string Source(string file) => mounts?.Resolve(file) ?? file;
            void Assets(string folder)
            {
                var dir = Path.Combine(root,folder);
                if (SafeFiles.CrossesReparsePoint(dir,root)) throw new IOException("Cannot share a linked series folder.");
                var local = Directory.Exists(dir) ? Directory.EnumerateFiles(dir) : [];
                foreach (var file in local.Concat(mounts?.Children(dir) ?? []))
                {
                    token.ThrowIfCancellationRequested();
                    var rel = Path.GetRelativePath(root,file);
                    if (Allows(rel)) add(file);
                }
            }
            if (Drivers != null) Assets(Drivers);
            if (Menu != null)
            {
                var ui = Path.Combine(root,Menu,"UI.OSC");
                add(ui);
                Assets(Menu);
                Assets(Path.Combine(Menu,"UISounds"));
                foreach (var line in RfText.Lines(RfText.ReadText(Source(ui),4*1024*1024)))
                    if (RfText.TrySplit(RfText.StripComment(line),out var key,out var value) &&
                        key.Equals("Source_MAS",StringComparison.OrdinalIgnoreCase))
                        add(Path.Combine(root,Menu,Archive(value)));
            }
            if (Vehicles == null) return;
            var cars = Path.Combine(root,Vehicles);
            Assets(Vehicles);
            foreach (var scene in new[]{"Vview.scn","MultiplayerVehicle.scn"})
            {
                var path = Path.Combine(cars,scene);
                if (!File.Exists(Source(path)) && (Menu == null || scene != "Vview.scn")) continue;
                add(path);
                var dirs = new List<string>();
                var archives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in RfText.Lines(RfText.ReadText(Source(path),1024*1024)))
                {
                    if (!RfText.TrySplit(RfText.StripComment(line),out var key,out var value)) continue;
                    if (key.Equals("MASFile",StringComparison.OrdinalIgnoreCase)) archives.Add(Archive(value));
                    if (key.Equals("SearchPath",StringComparison.OrdinalIgnoreCase) && value != ".")
                    {
                        var relative = ModArchiveInstaller.CheckRelativePath(
                            value.Replace("<VEHDIR>",Vehicles,StringComparison.OrdinalIgnoreCase),out var problem);
                        if (relative == null || problem != null) throw new IOException($"Invalid search path in {scene}.");
                        var dir = relative.StartsWith(@"GameData\",StringComparison.OrdinalIgnoreCase)
                            ? Path.Combine(root,relative) : Path.Combine(cars,relative);
                        if (SafeFiles.IsInside(dir,cars)) dirs.Add(dir);
                    }
                    if (dirs.Count > 64 || archives.Count > 128) throw new IOException("Too many series scene references.");
                }
                dirs.Add(cars);
                foreach (var archive in archives)
                {
                    var match = dirs.Select(dir=>Path.Combine(dir,archive)).FirstOrDefault(f=>File.Exists(Source(f)));
                    if (match == null && archive.Equals("Multicar.mas",StringComparison.OrdinalIgnoreCase)) continue;
                    add(match ?? Path.Combine(cars,archive));
                }
            }
        }

        private static string Archive(string name) =>
            name.EndsWith(".mas",StringComparison.OrdinalIgnoreCase) && name == Path.GetFileName(name) &&
            ModArchiveInstaller.CheckRelativePath(name,out _) == name ? name : throw new IOException("Invalid series archive name.");
    }
}
