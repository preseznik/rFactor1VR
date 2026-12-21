using System.Reflection;
using System.Text.Json;

namespace RFactor1VR;

// A mod site the Get mods browser knows (ProJict 28522f86): where its button opens it, and which reader
// of ModSites.js finds the mod archives on its pages. Pages of other sites show as they are, without
// Install buttons; their downloads are still caught and offered for installing.
internal sealed record ModSite(string Name, string Home, string Host, string Path, string Reader, string Note);

// A page's Install click: the next download (within Lifetime) is meant to be installed.
internal sealed record ModInstallIntent(string Site, string Name, DateTime At)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(3); // time to sign in or pick a mirror
    public bool Fresh(DateTime now) => now >= At && now - At <= Lifetime;
}

// A mod a page shows, as ModSites.js reads it: a download (Install) or, on a list of mods, the mod's own
// page (Open); with what the page says of it (Info: label and value) and its description.
internal sealed record ModPageItem(string Id, bool Download, string Name, string Url, IReadOnlyList<KeyValuePair<string, string>> Info, string About)
{
    public string? Value(params string[] labels) => Info.Where(p => labels.Contains(p.Key, StringComparer.OrdinalIgnoreCase)).Select(p => p.Value).FirstOrDefault();

    // One line under its name: version, size, date, author, as far as the page says them.
    public string Summary => string.Join(" · ", new[]
    {
        Value("Version"), Value("Size", "File size"), Value("Last update", "Updated", "Added", "Date", "Released", "First release"), Value("Author", "Uploader"),
    }.Where(v => !string.IsNullOrEmpty(v)));

    // The list's filter: every word, in any order and case, in its name, details or description.
    public bool Matches(string[] words) => words.All(word => Name.Contains(word, StringComparison.CurrentCultureIgnoreCase) ||
        About.Contains(word, StringComparison.CurrentCultureIgnoreCase) || Info.Any(p => p.Value.Contains(word, StringComparison.CurrentCultureIgnoreCase)));
}

// What Get mods keeps between runs (get-mods.json): whether its list of the page's mods is folded away,
// and which archive each page's Install brought in.
internal sealed record GetModsState(bool ListCollapsed = false, Dictionary<string, string>? Pages = null);

internal static class ModSites
{
    public static readonly ModSite[] Known =
    [
        new("Mirafiori tracks", "https://www.mirafiori.com/rfactor/tracks/", "www.mirafiori.com", "/rfactor/tracks/", "files",
            "Track archives for rFactor 1 on Mirafiori."),
        new("Mirafiori cars", "https://www.mirafiori.com/rfactor/cars/", "www.mirafiori.com", "/rfactor/cars/", "files",
            "Car mods, skins and updates for rFactor 1 on Mirafiori."),
        new("OverTake", "https://overtake.gg/tags/rf1/", "overtake.gg", "/", "overtake",
            "The OverTake (formerly RaceDepartment) community's rFactor 1 downloads; downloading needs a free account there."),
        new("ModDB", "https://www.moddb.com/games/rfactor/downloads", "moddb.com", "/", "moddb", "rFactor files on ModDB."),
    ];

    // Self-tests add their local look-alike sites here.
    internal static List<ModSite> Extra { get; } = [];
    public static IEnumerable<ModSite> All => Known.Concat(Extra);

    public static readonly string[] ArchiveExtensions = [".zip", ".rar", ".7z"];
    public static bool IsArchive(string? name) => name is not null && ArchiveExtensions.Contains(System.IO.Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    public static string DownloadsFolder => System.IO.Path.Combine(LauncherSettings.DataDirectory, "Downloads");
    public static string BrowserDataFolder => System.IO.Path.Combine(LauncherSettings.DataDirectory, "Browser");

    // The known site a page belongs to: its host or a subdomain of it, under its path; web pages only.
    public static ModSite? Match(Uri? page)
    {
        if (page is null || !page.IsAbsoluteUri || page.Scheme is not ("http" or "https")) return null;
        var host = page.IsDefaultPort ? page.Host : page.Host + ":" + page.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return All.FirstOrDefault(site => (host.Equals(site.Host, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + site.Host, StringComparison.OrdinalIgnoreCase)) &&
                                          page.AbsolutePath.StartsWith(site.Path, StringComparison.Ordinal));
    }

    // A page's message, as ModSites.js sends it: {"type":"install","name":"…"}. Only pages of the known sites
    // may send one, and all it does is mark the next download for installing; the launcher still asks first.
    public static ModInstallIntent? ReadMessage(string? source, string json, DateTime now)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var page) || Match(page) is not { } site || json.Length > 4096) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != "install") return null;
            return new ModInstallIntent(site.Name, Text(root, "name", 200), now);
        }
        catch (JsonException) { return null; }
    }

    // The page's list of its mods, as ModSites.js sends it: {"type":"found","items":[{"id","kind","name","url",
    // "info":[[label,value]…],"about"}…]}. Only pages of the known sites send one; what does not fit is left out.
    public const int MaxItems = 500;

    public static List<ModPageItem>? ReadFound(string? source, string json)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var page) || Match(page) is null || json.Length > 2_000_000) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "type", 10) != "found" || !root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return null;
            var list = new List<ModPageItem>();
            foreach (var item in items.EnumerateArray().Take(MaxItems))
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var (id, kind, name, url) = (Text(item, "id", 20), Text(item, "kind", 10), Text(item, "name", 200), Text(item, "url", 2048));
                if (id.Length == 0 || name.Length == 0 || kind is not ("download" or "page") ||
                    !Uri.TryCreate(url, UriKind.Absolute, out var link) || link.Scheme is not ("http" or "https")) continue;
                var info = new List<KeyValuePair<string, string>>();
                if (item.TryGetProperty("info", out var pairs) && pairs.ValueKind == JsonValueKind.Array)
                    foreach (var pair in pairs.EnumerateArray().Take(12))
                    {
                        if (pair.ValueKind != JsonValueKind.Array || pair.GetArrayLength() != 2 || pair[0].ValueKind != JsonValueKind.String || pair[1].ValueKind != JsonValueKind.String) continue;
                        var (label, value) = (Clean(pair[0].GetString(), 40), Clean(pair[1].GetString(), 200));
                        if (label.Length > 0 && value.Length > 0) info.Add(new(label, value));
                    }
                list.Add(new ModPageItem(id, kind == "download", name, link.AbsoluteUri, info, Text(item, "about", 400)));
            }
            return list;
        }
        catch (JsonException) { return null; }
    }

    private static string Text(JsonElement element, string name, int max) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? Clean(value.GetString(), max) : "";

    private static string Clean(string? text, int max)
    {
        var clean = new string([.. (text ?? "").Where(c => !char.IsControl(c))]).Trim();
        return clean.Length > max ? clean[..max] : clean;
    }

    // A download's file name, as the site suggests it, made safe to save.
    public static string SafeFileName(string? suggested)
    {
        var name = System.IO.Path.GetFileName((suggested ?? "").Replace('/', '\\'));
        name = new string([.. name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)]).Trim().TrimEnd('.');
        if (name.Length > 150) name = name[..(150 - System.IO.Path.GetExtension(name).Length)] + System.IO.Path.GetExtension(name);
        return name.Length == 0 || name.All(c => c == '_' || c == '.') ? "download" : name;
    }

    // Where a download goes: its own name in the downloads folder, so an archive keeps the name it is
    // installed (and later recognised) by. A finished one of the same name is replaced; one still coming
    // (busy) is not, and the new one gets "name (2).zip".
    public static string TargetPath(string folder, string name, IEnumerable<string> busy)
    {
        var taken = new HashSet<string>(busy, StringComparer.OrdinalIgnoreCase);
        var path = System.IO.Path.Combine(folder, name);
        for (var n = 2; taken.Contains(path); ++n)
            path = System.IO.Path.Combine(folder, $"{System.IO.Path.GetFileNameWithoutExtension(name)} ({n}){System.IO.Path.GetExtension(name)}");
        return path;
    }

    public static string ReceiptsFolder(string game) => System.IO.Path.Combine(Installations.DataFolder(game), "mods");

    // What the pages show as installed in an install: the archives installed into it with the launcher
    // (their receipts), and the pages whose Install brought one of them in.
    public static List<string> InstalledNames(string? game)
    {
        if (game is null) return [];
        try
        {
            var archives = ModArchiveInstaller.List(ReceiptsFolder(game), game).Where(r => r.State == ModReceiptState.Complete).Select(r => r.ArchiveName);
            return InstalledNames(archives, Remembered());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public static List<string> InstalledNames(IEnumerable<string> archives, IReadOnlyDictionary<string, string> pages)
    {
        var installed = new HashSet<string>(archives, StringComparer.OrdinalIgnoreCase);
        return [.. installed.Concat(pages.Where(p => installed.Contains(p.Value)).Select(p => p.Key)).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    public static string StatePath => System.IO.Path.Combine(LauncherSettings.DataDirectory, "get-mods.json");

    public static GetModsState LoadState()
    {
        try { return File.Exists(StatePath) ? JsonSerializer.Deserialize<GetModsState>(File.ReadAllText(StatePath)) ?? new() : new(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    private static void SaveState(GetModsState state)
    {
        try { SafeFiles.WriteAtomically(StatePath, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public static void SetListCollapsed(bool collapsed)
    {
        var state = LoadState();
        if (state.ListCollapsed != collapsed) SaveState(state with { ListCollapsed = collapsed });
    }

    // Which archive each page's Install brought in (the page's name, such as an OverTake resource's
    // title, to the archive's file name), so pages that name the mod rather than its file show it installed.
    public static Dictionary<string, string> Remembered() => Pages(LoadState());

    private static Dictionary<string, string> Pages(GetModsState state)
    {
        var pages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (page, archive) in state.Pages ?? [])
            if (page.Length > 0 && archive is { Length: > 0 }) pages[page] = archive;
        return pages;
    }

    public static void Remember(string? page, string archive)
    {
        if (string.IsNullOrWhiteSpace(page) || page.Equals(archive, StringComparison.OrdinalIgnoreCase)) return;
        var state = LoadState();
        var pages = Pages(state);
        pages[page] = archive;
        SaveState(state with { Pages = pages });
    }

    // ModSites.js with the sites and the installed archives filled in, to run in every page.
    public static string Script(IEnumerable<string> installed)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("RFactor1VR.ModSites.js") ?? throw new InvalidOperationException("ModSites.js is missing.");
        using var reader = new StreamReader(stream);
        var config = JsonSerializer.Serialize(new
        {
            sites = All.Select(s => new { host = s.Host.ToLowerInvariant(), path = s.Path, reader = s.Reader }),
            installed = installed.ToArray(),
        });
        return reader.ReadToEnd().Replace("/*CONFIG*/null", config, StringComparison.Ordinal);
    }

    // What the page is told after an install.
    public static string InstalledMessage(IEnumerable<string> installed) => JsonSerializer.Serialize(new { type = "installed", names = installed.ToArray() });
}
