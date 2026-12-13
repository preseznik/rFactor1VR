using System.Text.RegularExpressions;

namespace RFactor1VR;

internal static partial class EventPack
{
    // Use the same scene resolution for the host and the reviewed ZIP. During review,
    // never let files already installed on the client fill holes in the download.
    private static void TrackFiles(string root, string scene, string gdb, EventMounts? mounts,
        Action<string> add, CancellationToken token, string? client = null)
    {
        var locations = Path.Combine(root,"GameData","Locations");
        var leaf = Path.GetDirectoryName(gdb)!;
        if (!SafeFiles.IsInside(leaf,locations) ||
            !Path.ChangeExtension(gdb,".scn").Equals(scene,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a matching track layout and scene in GameData\\Locations.");
        var terrain = TerrainFile(root,gdb,mounts);
        if (terrain != null) add(terrain);
        add(Path.ChangeExtension(gdb,".aiw"));

        string Source(string file) => mounts?.Resolve(file) ?? file;
        var dirs = new List<string>();
        var archives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var meshes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Search(string dir)
        {
            if (!dirs.Contains(dir,StringComparer.OrdinalIgnoreCase)) dirs.Add(dir);
            if (dirs.Count > 128) throw new IOException("Too many track search paths to share.");
        }
        static string Relative(string value)
        {
            var name = ModArchiveInstaller.CheckRelativePath(value,out var problem);
            if (name == null || problem != null) throw new IOException("Unsupported track reference. Use relative paths inside GameData\\Locations.");
            return name;
        }
        if (new FileInfo(Source(scene)).Length > 32*1024*1024) throw new IOException("The track scene is too large to share.");
        foreach (var line in File.ReadLines(Source(scene),CodePages.Windows1252))
        {
            token.ThrowIfCancellationRequested();
            if (!RfText.TrySplit(RfText.StripComment(line),out var key,out var value)) continue;
            switch (key.ToLowerInvariant())
            {
                case "searchpath":
                    Search(Path.Combine(locations,Relative(value)));
                    break;
                case "masfile":
                    if (!value.EndsWith(".mas",StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Invalid MASFile in the track scene.");
                    archives.Add(Relative(value));
                    break;
                case "meshfile":
                    // MeshFile can be quoted and followed by CollTarget, HATTarget, etc.
                    int end = value.IndexOf(".gmt",StringComparison.OrdinalIgnoreCase);
                    if (end < 0) throw new IOException("Invalid MeshFile in the track scene.");
                    meshes.Add(Relative(value[..(end+4)]));
                    break;
            }
            if (archives.Count > 256 || meshes.Count > 100_000) throw new IOException("Too many track references to share.");
        }
        for (var dir = leaf; dir != null && SafeFiles.IsInside(dir,locations); dir = Path.GetDirectoryName(dir))
            Search(dir);

        // SearchPath is relative to Locations, including sibling layouts and shared
        // track folders. Only take an explicitly requested file from another track.
        string? Find(string name)
        {
            foreach (var dir in dirs)
            {
                if (dir.Equals(locations,StringComparison.OrdinalIgnoreCase) && !name.Contains('\\')) continue;
                var path = Path.Combine(dir,name);
                if (File.Exists(Source(path))) return path;
            }
            return null;
        }
        IOException Missing(string name) => new(client == null
            ? $"Missing {name} referenced by {Path.GetFileName(scene)}. Check the host’s track installation."
            : $"The host’s ZIP is missing {name}. Ask the host to rebuild the event with the updated launcher.");
        var packed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool opaque = false;
        foreach (var name in archives)
        {
            token.ThrowIfCancellationRequested();
            var file = Find(name);
            if (file != null) add(file);
            else if (name.Equals("commonmaps.mas",StringComparison.OrdinalIgnoreCase))
            {
                // Stock global data belongs to each installation, never to the ZIP.
                file = Path.Combine(client ?? root,"GameData","Locations",name);
                if (!File.Exists(file) || SafeFiles.CrossesReparsePoint(file,client ?? root))
                    throw new IOException("Missing stock CommonMaps.mas. Check your base game installation.");
            }
            else throw Missing(name);
            if (meshes.Count == 0) continue;
            var names = ContentCheck.MasNames(Source(file));
            if (!names.Any()) opaque = true; // Older MAS formats may not expose an index.
            packed.UnionWith(names.Where(meshes.Contains));
        }
        var loose = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mesh in meshes)
        {
            token.ThrowIfCancellationRequested();
            if (Find(mesh) is { } file)
            {
                add(file);
                loose.Add(Path.GetDirectoryName(file)!);
            }
            else if (!opaque && !packed.Contains(mesh)) throw Missing(mesh);
        }
        if (client != null) return;

        if (terrain != null)
        {
            Search(Path.GetDirectoryName(terrain)!);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in RfText.Lines(RfText.ReadText(Source(terrain),1024*1024)))
            foreach (Match match in Regex.Matches(
                RfText.StripComment(line),@"(?i)(?:^|\s)Tex\s*=\s*""?([^\s""\\/,:]+\.(?:tga|dds|bmp|jpg))(?=""|,|\s|$)"))
            {
                var name = match.Groups[1].Value;
                if (seen.Add(name) && Find(Relative(name)) is { } file) add(file);
            }
        }
        // Loose GMTs can use whole animated texture sets. Keep these local to
        // the mesh folder and never recurse through an arbitrary search path.
        var track = Path.Combine(locations,Path.GetRelativePath(locations,gdb).Split('\\')[0]);
        foreach (var dir in loose.Concat(dirs.Where(d => Path.GetFileName(d).Equals("SNDS",StringComparison.OrdinalIgnoreCase)))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!SafeFiles.IsInside(dir,track) || SafeFiles.CrossesReparsePoint(dir,root)) continue;
            var files = Directory.Exists(dir) ? Directory.EnumerateFiles(dir) : [];
            foreach (var file in files.Concat(mounts?.Children(dir) ?? []))
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                if (loose.Contains(dir) && ext is ".dds" or ".tga" or ".bmp" ||
                    ext == ".wav" && Path.GetFileName(dir).Equals("SNDS",StringComparison.OrdinalIgnoreCase)) add(file);
            }
        }
    }
}
