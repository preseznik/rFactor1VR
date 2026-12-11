using System.Text.Json;

namespace RFactor1VR;

// The same relative .VEH and .SCN paths as Ratings. Keep built-in tags out
// of the player's file so adding to the catalogue never overwrites their tags.
internal static class ContentTags
{
    internal static string FilePath => Path.Combine(LauncherSettings.DataDirectory, "tags.json");
    private static string? loaded;
    private static Dictionary<string, string> custom = new(StringComparer.OrdinalIgnoreCase);

    public static string BuiltIn(string path)
    {
        var parts = path.Replace('/', '\\').ToUpperInvariant().Split('\\');
        if (parts.Length < 4 || parts[0] != "GAMEDATA") return "";
        var layout = parts[^1];
        return (parts[1], parts[2]) switch
        {
            ("VEHICLES", "FORMULAIS" or "RF3") => "#open-wheel #formula",
            ("VEHICLES", "RTRAINER") => "#open-wheel #trainer",
            ("VEHICLES", "NATIONALSTOCKCAR") => "#stock-car #oval",
            ("VEHICLES", "RAYZOR" or "VENOM") => "#rallycross #compact",
            ("VEHICLES", "HOWSTON") => "#sports-car #gt",
            ("VEHICLES", "RHEZ" or "ZR" or "HAMMER") => "#touring #tin-top",
            ("VEHICLES", "PANOZ") => "#sports-car #panoz",
            ("VEHICLES", "PACECAR") => "#pace-car",
            ("LOCATIONS", "JOESVILLE") => "#oval #short-track #usa",
            ("LOCATIONS", "JACKSONVILLE" or "BAMASUPERSPEEDWAY") => "#oval #superspeedway #usa",
            ("LOCATIONS", "ORCHARDLAKE") => layout.Contains("OVAL") ? "#oval #usa" : "#road-course #usa",
            ("LOCATIONS", "BRIANZA") => layout.Contains("OVAL") ? "#oval #italy" : "#road-course #italy",
            ("LOCATIONS", "SARDIAN_HEIGHTS") => "#street #fictional",
            ("LOCATIONS", "LIENZ") => "#mountain #austria",
            ("LOCATIONS", "MILLS" or "TOBAN" or "ESSINGTON") => "#road-course #fictional",
            ("LOCATIONS", "MONTREAL") => "#road-course #canada",
            ("LOCATIONS", "NORTHAMPTONSHIRE") => "#road-course #uk",
            ("LOCATIONS", "NUERBURG") => "#road-course #germany",
            ("LOCATIONS", "BARCELONA") => "#road-course #spain",
            ("LOCATIONS", "EURORING") => "#road-course #hungary",
            ("LOCATIONS", "JIADING") => "#road-course #china",
            _ => ""
        };
    }

    private static Dictionary<string, string> Read(string file)
    {
        if (!File.Exists(file)) return new(StringComparer.OrdinalIgnoreCase);
        if (new FileInfo(file).Length > 4 << 20) throw new IOException("The tags file is too large.");
        var tags = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file));
        return new(tags ?? [], StringComparer.OrdinalIgnoreCase);
    }

    public static string Personal(string path)
    {
        if (loaded != FilePath)
        {
            loaded = FilePath;
            try { custom = Read(loaded); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { custom.Clear(); }
        }
        return custom.GetValueOrDefault(path) ?? "";
    }

    public static bool Matches(string path, string word) =>
        BuiltIn(path).Split(' ').Contains(word, StringComparer.OrdinalIgnoreCase) ||
        Personal(path).Split(' ').Contains(word, StringComparer.OrdinalIgnoreCase);

    public static void Save(string path, string text)
    {
        var tags = DriveSearch.Words(text.Replace(',', ' ')).Select(t => t.TrimStart('#').ToLowerInvariant()).Distinct().ToList();
        if (tags.Count > 32 || tags.Any(t => t.Length is 0 or > 48 || t.Any(c => !char.IsLetterOrDigit(c) && c is not ('-' or '_'))))
            throw new ArgumentException("Use up to 32 tags with 1–48 letters, digits, dashes or underscores each.");
        var file = FilePath;
        var next = Read(file); // Preserve changes made by another window. Never replace unreadable data.
        if (tags.Count == 0) next.Remove(path);
        else next[path] = string.Join(' ', tags.Select(t => "#" + t));
        var data = JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine;
        if (data.Length > 4 << 20) throw new IOException("The tags file is too large.");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        SafeFiles.WriteAtomically(file, data);
        custom = next;
        loaded = file;
    }
}
