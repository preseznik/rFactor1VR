using System.Text;
using System.Text.RegularExpressions;

namespace RFactor1VR;

// Archives with no GameData, rFm, Vehicles or Locations folder: a track's own folder (Melbourne25\...), a
// track's files loose at the top, or a car mod's folder. Their own files say where they belong. A track's scene
// file (.scn, beside its .gdb) lists the folders under GameData\Locations it loads from
// (SearchPath=Melbourne25\Melbourne), and a car's .gen names its .mas files under GameData\Vehicles
// (SearchPath=<VEHDIR>..., MASFile=LEMANS98\911 GT1\911GT1.MAS). Matching those names against where the files
// sit in the archive says which archive folder is which game folder, also under a wrapper folder of another name.
internal static partial class ModArchiveInstaller
{
    private const long MaxDefinitionBytes = 8L << 20;
    private const int MaxDefinitionPaths = 64;

    private static readonly Regex DefinitionLine =
        new(@"^\s*(?<key>SearchPath|MASFile)\s*=\s*(?<value>.*?)\s*(//.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // An archive folder (its parts; none for the archive's top) and the game folder it lands in.
    private sealed record ContentUnit(string[] Archive, string Game);

    // The tracks and cars found by their own files. Two that ask for different game folders for the same archive
    // folder set problem, and neither is installed.
    private static List<ContentUnit> FindContent(List<string[]> files, string staging, string archiveName, out string? problem)
    {
        problem = null;
        var byName = files.ToLookup(parts => parts[^1], StringComparer.OrdinalIgnoreCase);
        var trackFolders = files.Where(parts => HasExtension(parts, ".gdb")).Select(parts => Join(parts[..^1])).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new List<ContentUnit>();
        foreach (var parts in files)
        {
            // Car mods carry .scn files too (Vview.scn, MultiplayerVehicle.scn): only one beside a .gdb is a track.
            var track = HasExtension(parts, ".scn") && trackFolders.Contains(Join(parts[..^1]));
            if (!track && !HasExtension(parts, ".gen")) continue;
            var folder = parts[..^1];
            var (searchPaths, masFiles) = ReadDefinition(Path.Combine(staging, Join(parts)), vehicle: !track);
            var place = Locate(folder, searchPaths, masFiles, byName);
            if (place is null)
            {
                // A .gen that names no folders (spinner, upgrades) says nothing; a track still has its own folder.
                if (!track) continue;
                place = folder.Length > 0 ? (folder, [folder[^1]]) : ([], [SafeFolderName(Path.GetFileNameWithoutExtension(archiveName))]);
            }
            found.Add(new ContentUnit(place.Value.Archive, (track ? @"GameData\Locations\" : @"GameData\Vehicles\") + Join(place.Value.Game)));
        }

        var units = new List<ContentUnit>();
        foreach (var group in found.GroupBy(unit => Join(unit.Archive), StringComparer.OrdinalIgnoreCase))
        {
            var games = group.Select(unit => unit.Game).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (games.Count == 1) { units.Add(group.First()); continue; }
            var where = group.Key.Length == 0 ? "the top of the archive" : $"\"{group.Key}\"";
            problem ??= $"{archiveName} has no GameData folder, and the cars or tracks in {where} ask for different folders ({games[0]} and {games[1]}). " +
                        "Unpack it yourself and copy each where it belongs.";
        }
        return units;
    }

    // Where a file lands when the archive's content was found by its own files: in the innermost car or track
    // folder that holds it, or, for a mod's .rfm outside them, in rFm. Null when it belongs to neither.
    private static (string Target, string ArchiveFolder, string GameFolder)? PlaceByContent(string[] parts, List<ContentUnit> units)
    {
        var unit = units.Where(unit => unit.Archive.Length < parts.Length && StartsWith(parts, unit.Archive)).MaxBy(unit => unit.Archive.Length);
        if (unit is not null) return (unit.Game + "\\" + Join(parts[unit.Archive.Length..]), Join(unit.Archive), unit.Game);
        if (HasExtension(parts, ".rfm")) return (@"rFm\" + parts[^1], Join(parts[..^1]), "rFm");
        return null;
    }

    // Each pairing of an archive folder with the game folder (under Locations or Vehicles) that the definition file
    // names for it is a vote. The definition's own folder pairs with each search path; a .mas file it loads pairs
    // with each search path joined to its MASFile name. A pairing whose names match further back wins: the archive
    // folders that match the names are the game folders, and what is left above them is the archive's own wrapping.
    private static (string[] Archive, string[] Game)? Locate(string[] folder, List<string[]> searchPaths, List<string[]> masFiles,
        ILookup<string, string[]> byName)
    {
        var votes = new List<(string[] Archive, string[] Game, int Matched)>();
        void Pair(string[] archiveFolder, string[] gameFolder)
        {
            var matched = 0;
            while (matched < archiveFolder.Length && matched < gameFolder.Length &&
                   archiveFolder[^(matched + 1)].Equals(gameFolder[^(matched + 1)], StringComparison.OrdinalIgnoreCase))
                matched++;
            var top = archiveFolder.Length - matched;
            string[] archive, game;
            if (matched == gameFolder.Length)
            {
                // The archive holds the whole path: its first folder there is the car's or track's own folder.
                if (gameFolder.Length == 0) return;
                archive = archiveFolder[..(top + 1)];
                game = [archiveFolder[top]];
            }
            else
            {
                archive = archiveFolder[..top];
                game = gameFolder[..(gameFolder.Length - matched)];
            }
            if (StartsWith(folder, archive)) votes.Add((archive, game, matched));
        }

        foreach (var path in searchPaths) Pair(folder, path);
        foreach (var mas in masFiles)
            foreach (var path in searchPaths.Prepend([]))
            {
                string[] expected = [.. path, .. mas];
                if (expected.Length < 2) continue;
                foreach (var file in byName[expected[^1]]) Pair(file[..^1], expected[..^1]);
            }

        var best = votes
            .GroupBy(vote => Join(vote.Archive) + "|" + Join(vote.Game), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Max(vote => vote.Matched))
            .ThenByDescending(group => group.Count())
            .ThenByDescending(group => group.First().Game.Length)
            .FirstOrDefault();
        return best is null ? null : (best.First().Archive, best.First().Game);
    }

    // The SearchPath and MASFile names of a .scn or .gen, as folder parts. A .gen's <VEHDIR> is GameData\Vehicles,
    // a .scn's paths are under GameData\Locations, and "." is that folder itself. Names that would leave it are
    // dropped: they come from the archive, like everything else in it.
    private static (List<string[]> SearchPaths, List<string[]> MasFiles) ReadDefinition(string path, bool vehicle)
    {
        var searchPaths = new List<string[]>();
        var masFiles = new List<string[]>();
        if (new FileInfo(path).Length > MaxDefinitionBytes) return (searchPaths, masFiles);
        foreach (var line in File.ReadLines(path, Encoding.Latin1))
        {
            var match = DefinitionLine.Match(line);
            if (!match.Success) continue;
            var value = match.Groups["value"].Value.Trim().Trim('"').Trim();
            if (vehicle && value.StartsWith("<VEHDIR>", StringComparison.OrdinalIgnoreCase)) value = value["<VEHDIR>".Length..];
            if (value.Length == 0 && !vehicle) continue;
            var relative = value.Length == 0 ? "" : CheckRelativePath(value.TrimEnd('\\', '/'), out var problem) is { } checkedPath && problem is null ? checkedPath : null;
            if (relative is null) continue;
            var parts = relative.Length == 0 ? [] : relative.Split('\\');
            var masFile = match.Groups["key"].Value.Equals("MASFile", StringComparison.OrdinalIgnoreCase);
            var list = masFile ? masFiles : searchPaths;
            if ((masFile && parts.Length == 0) || list.Count >= MaxDefinitionPaths || list.Any(known => known.SequenceEqual(parts, StringComparer.OrdinalIgnoreCase)))
                continue;
            list.Add(parts);
        }
        return (searchPaths, masFiles);
    }

    private static bool HasExtension(string[] parts, string extension) =>
        Path.GetExtension(parts[^1]).Equals(extension, StringComparison.OrdinalIgnoreCase);

    private static bool StartsWith(string[] parts, string[] prefix) =>
        prefix.Length <= parts.Length && prefix.Select((part, i) => part.Equals(parts[i], StringComparison.OrdinalIgnoreCase)).All(same => same);

    private static string Join(string[] parts) => string.Join('\\', parts);
}
