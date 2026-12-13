using System.Text.RegularExpressions;

namespace RFactor1VR;

// Inspect the selected vehicle's own files. A texture in a different mod's MAS
// is not evidence that the game can load it with this car's search paths.
internal static class CarDependencies
{
    // rFactor can silently revert to All Tracks and Vehicles when the RFM's
    // custom menu is absent. A partial series can have the folder but no UI.OSC.
    internal static string? SeriesWarning(string game, ModInfo? series)
    {
        if (series == null || !series.Overrides.TryGetValue("OptionsDir",out var options) ||
            ModArchiveInstaller.CheckRelativePath(options.TrimEnd('\\','/'),out _) is not { Length: >0 } folder)
            return null;
        if (!File.Exists(Path.Combine(game,folder,"UI.OSC"))) return $"Missing {folder}\\UI.OSC.";
        if (series.Overrides.ContainsKey("VehiclesDir") && SafeFiles.IsInside(series.VehiclesDir,game) &&
            !File.Exists(Path.Combine(series.VehiclesDir,"Vview.scn")))
            return $"Missing the {series.Name} showroom (Vview.scn).";
        return null;
    }

    internal static IEnumerable<string> PhysicsFiles(string path, bool upgrades)
    {
        foreach (var raw in RfText.Lines(RfText.ReadText(path,1024*1024)))
        {
            if (!RfText.TrySplit(RfText.StripComment(raw),out var key,out var value)) continue;
            if (upgrades && (!key.Equals("HDV",StringComparison.OrdinalIgnoreCase) ||
                !RfText.TrySplit(value,out key,out value))) continue;
            if (key.ToLowerInvariant() is not ("normal" or "restrictorplate" or "gearfile" or "damagefile")) continue;
            if (value.Length == 0 || value.Contains('<') || value.Contains('/') || value.Contains('\\')) continue;
            var name = Path.HasExtension(value) ? value : value+".ini";
            if (name.EndsWith(".ini",StringComparison.OrdinalIgnoreCase) && ModArchiveInstaller.CheckRelativePath(name,out _) == name)
                yield return name;
        }
    }

    internal static string? Warning(string root, string car)
    {
        try
        {
            bool Local(string path) => SafeFiles.IsInside(path,root) && File.Exists(path) && !SafeFiles.CrossesReparsePoint(path,root);
            if (!Local(car)) return null;
            var team = Path.GetDirectoryName(car)!;
            string? Find(string name)
            {
                if (ModArchiveInstaller.CheckRelativePath(name,out var problem) is not { Length: >0 } relative || problem != null) return null;
                for (var dir = team; dir != null && SafeFiles.IsInside(dir,root); dir=Path.GetDirectoryName(dir))
                    if (Local(Path.Combine(dir,relative))) return Path.Combine(dir,relative);
                return null;
            }
            var entries = RfText.Parse(RfText.ReadText(car,256*1024));
            var issues = new List<string>();
            foreach (var key in new[]{"HDVehicle","Upgrades","Graphics"})
            {
                if (RfText.Get(entries,key) is not { Length: >0 } name || name.Contains('<')) continue;
                var file = Find(name);
                if (file == null)
                {
                    issues.Add($"Could not find {Path.GetFileName(name)} for this car.");
                    continue;
                }
                if (key == "Graphics")
                {
                    if (MissingShadow(file,team,root,Local) is { } texture)
                        issues.Add($"Missing shadow texture {texture} in the car’s graphics search paths.");
                    continue;
                }
                var missing = PhysicsFiles(file,key == "Upgrades").Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(f => Find(f) == null).Take(3).ToArray();
                if (missing.Length != 0)
                    issues.Add($"Missing {string.Join(", ",missing)}. This can cause a physics mismatch.");
            }
            return issues.Count == 0 ? null : string.Join(" ",issues);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "Could not check the car’s graphics and physics files.";
        }
    }

    private static string? MissingShadow(string gen, string team, string root, Func<string,bool> local)
    {
        var dirs = new List<string>();
        var archives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var textures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in RfText.Lines(RfText.ReadText(gen,1024*1024)))
        {
            var line = RfText.StripComment(raw);
            if (!RfText.TrySplit(line,out var key,out var value)) continue;
            if (key.Equals("SearchPath",StringComparison.OrdinalIgnoreCase))
            {
                var dir = value.Replace("<TEAMDIR>",team+"\\",StringComparison.OrdinalIgnoreCase)
                               .Replace("<VEHDIR>",root+"\\",StringComparison.OrdinalIgnoreCase);
                if (!dir.Contains('<')) dirs.Add(Path.GetFullPath(dir,root));
            }
            else if (key.Equals("MASFile",StringComparison.OrdinalIgnoreCase)) archives.Add(value);
            else if (line.Contains("ShadowObject",StringComparison.OrdinalIgnoreCase) &&
                Regex.Match(line,@"(?i)\bShadowObject\s*=\s*\([^)]*,\s*""?([\w .-]+\.(?:dds|tga|bmp))""?\s*\)") is { Success:true } match)
                textures.Add(match.Groups[1].Value);
            if (dirs.Count > 64 || archives.Count > 64 || textures.Count > 32) return null;
        }
        if (textures.Count == 0) return null;
        dirs.Add(Path.GetDirectoryName(gen)!);
        dirs.Add(root);
        string? Resolve(string name) => ModArchiveInstaller.CheckRelativePath(name,out _) is { Length: >0 } relative
            ? dirs.Select(dir => Path.Combine(dir,relative)).FirstOrDefault(local) : null;
        // Stock GENs often name a TGA while shipping the compressed DDS.
        textures.RemoveWhere(name => Resolve(name) != null || Resolve(Path.ChangeExtension(name,".dds")) != null);
        foreach (var archive in archives)
        {
            if (textures.Count == 0) break;
            if (Resolve(archive) is not { } path) continue;
            var names = ContentCheck.MasNames(path);
            if (!names.Any()) return null; // An opaque archive might supply it.
            var packed = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
            textures.RemoveWhere(name => packed.Contains(name) || packed.Contains(Path.ChangeExtension(name,".dds")));
        }
        return textures.FirstOrDefault();
    }
}
