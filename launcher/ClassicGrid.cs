using System.Text.RegularExpressions;

namespace RFactor1VR;

// 1.255 checks the *configured* class again after the team picker. A stock
// Kodi #60 is listed as RC2 but the base upgrades score as RC3. Apply the
// mod author's package for the eligible vehicles in the session career only.
internal static class ClassicGrid
{
    internal static string? Package(string game, string car, string filter, Dictionary<string,List<RfEntry>> files)
    {
        if (!SafeFiles.IsInside(car,game) || SafeFiles.CrossesReparsePoint(car,game)) return null;
        var vehicle = RfText.Parse(RfText.ReadText(car,256*1024));
        var upgrades = RfText.Get(vehicle,"Upgrades");
        if (string.IsNullOrEmpty(upgrades) || upgrades != Path.GetFileName(upgrades) ||
            !upgrades.EndsWith(".ini",StringComparison.OrdinalIgnoreCase)) return null;
        var classes = RfFilter.Words(RfText.Get(vehicle,"Classes") ?? "");
        classes.IntersectWith(RfFilter.Words(filter.Replace('|',' ')));
        if (classes.Count == 0) return null;
        var preferred = RfText.Get(vehicle,"AIUpgradeClass");
        for (var dir = Path.GetDirectoryName(car); dir != null && SafeFiles.IsInside(dir,game); dir=Path.GetDirectoryName(dir))
        {
            var path = Path.Combine(dir,upgrades);
            if (!File.Exists(path) || SafeFiles.CrossesReparsePoint(path,game)) continue;
            if (!files.TryGetValue(path,out var entries)) files[path] = entries = RfText.Parse(RfText.ReadText(path,1024*1024));
            var group = entries.Where(e=>e.Key.Equals("UpgradeClass",StringComparison.OrdinalIgnoreCase) && classes.Contains(e.Value))
                .OrderByDescending(e=>e.Value.Equals(preferred,StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            if (group?.Children == null || RfText.Block(group.Children,"AIList") is not { Count: >0 and <=64 } levels) return null;
            var lines = new List<string>();
            foreach (var level in levels)
            {
                if (!int.TryParse(level.Value,out int n) || n is <0 or >63 || level.Key.Length is 0 or >63 ||
                    level.Key.IndexOfAny(['[',']','=',',','"','/']) >= 0 || level.Key.Any(char.IsControl)) return null;
                long mask = 1L | (1L << n);
                lines.Add($"{level.Key}={n},{unchecked((int)mask)},{(int)(mask >> 32)}");
            }
            return string.Join("\r\n",lines);
        }
        return null;
    }

    internal static byte[] Compose(byte[]? original, string selected, string filter, Dictionary<string,string> packages)
    {
        var career = GameTextFile.Parse(original ?? CodePages.Windows1252.GetBytes(
            "[CAREER]\r\nSinglePlayerVehicle=\"\"\r\nMultiPlayerFilter=\"\"\r\n"));
        career.Set("SinglePlayerVehicle",selected);
        career.Set("MultiPlayerFilter",filter);
        var text = CodePages.Windows1252.GetString(career.ToBytes());
        var sections = Regex.Split(text,@"(?m)(?=^\[)");
        var remaining = new Dictionary<string,string>(packages,StringComparer.OrdinalIgnoreCase);
        int nextId = 0;
        for (int i=0; i<sections.Length; i++)
        {
            string section = sections[i];
            if (!section.StartsWith("[VEHICLE]",StringComparison.OrdinalIgnoreCase)) continue;
            var info = RfText.Parse(section);
            if (int.TryParse(RfText.Get(info,"ID"),out int id) && id is >=0 and <100000) nextId = Math.Max(nextId,id+1);
            int start = section.IndexOf("UpgradeList:",StringComparison.OrdinalIgnoreCase);
            if (start >= 0 && RfText.Get(info,"File") is { } path && remaining.Remove(path,out var upgrades))
                sections[i] = section[..start] + "UpgradeList:\r\n" + upgrades + "\r\n\r\n";
        }
        // The native reader stops after the second blank line at the end of a career.
        var result = new System.Text.StringBuilder(string.Concat(sections).TrimEnd('\r','\n') + "\r\n");
        foreach (var (path,levels) in remaining)
            result.Append($"\r\n[VEHICLE]\r\nID={nextId++}\r\nFile=\"{path}\"\r\nSkin=\"\"\r\nMetersDriven=0\r\nMoneySpent=0\r\nFreeVehicle=1\r\n" +
                $"Seat=(10.000,10.000)\r\nMirror=(10.000,10.000)\r\nUpgradeList:\r\n{levels}\r\n");
        return CodePages.Windows1252.GetBytes(result.ToString());
    }

    internal static bool Stage(SessionRequest request, ref SessionJournal journal, Action<string> note)
    {
        if (request.Lobby?.CarFilter is not { } filter || request.CareerFile is not { } relative ||
            request.CareerVehicle is not { } selected || !Multiplayer.ValidFilter(filter)) return false;
        var path = SessionJournal.CheckRelative(request.Game,relative);
        if (!relative.EndsWith(".cch",StringComparison.OrdinalIgnoreCase) || SafeFiles.CrossesReparsePoint(path,request.Game))
            throw new IOException("Invalid multiplayer career path.");
        var catalog = ModCatalog.Load(request.Game,Installations.DataFolder(request.Game));
        var series = request.Selection.GetValueOrDefault("Game Description");
        var mod = catalog.Mods.FirstOrDefault(m=>m.FileName.Equals(series,StringComparison.OrdinalIgnoreCase));
        var allowed = RfFilter.Compile(filter);
        var packages = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var files = new Dictionary<string,List<RfEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var car in mod?.Cars ?? [])
        {
            if (!car.Drivable || !allowed.Matches(RfFilter.Words(car.Classes))) continue;
            if (Package(request.Game,car.Path,filter,files) is { } levels)
                packages[ModCatalog.PlrPath(catalog,car.Path)] = levels;
        }
        if (packages.Count == 0) return false;
        var original = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var staged = Compose(original,selected,filter,packages);
        journal = journal with { Career = new(relative,original,SafeFiles.Sha256(staged)) };
        journal.Save();
        SafeFiles.WriteAtomically(path,staged);
        note($"Applied {packages.Count} temporary vehicle upgrade packages for {filter}.");
        return true;
    }
}
