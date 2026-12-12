using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RFactor1VR;

// rFactor's quick race settings, as the profile (Player.PLR) keeps them: what the Drive tab's Race
// settings show and change. Null leaves the profile's value alone. Launching writes only the values
// changed on the Drive tab since they were read from the profile (Changes), so a setting changed in
// the game's own menus is not overwritten by an old copy; written values stay, as if set in the game.
internal sealed record RaceSettings(
    int? Opponents = null,
    int? RaceEnd = null,      // QUICK Race Finish Criteria: 0 share of the real distance, 1 laps, 2 time, 3 laps or time
    int? Laps = null,
    int? Minutes = null,
    int? AiStrength = null,   // %
    int? StartTime = null,    // -3 random, -2 random daytime, -1 the mod's default, else minutes after midnight
    int? Formation = null,    // 0 standing, 1 formation lap and standing, 2 safety car and rolling, 3 track default, 4 fast rolling
    int? Flags = null,        // 0 none, 1 penalties only, 2 penalties and full-course yellows
    int? Damage = null,       // %
    int? Failures = null,     // 0 none, 1 normal, 2 time-scaled
    int? Fuel = null,         // fuel use multiplier
    int? Tires = null,        // tyre wear multiplier
    int? PracticeStartTime = null)
{
    // Each setting: its profile key and the values the Drive tab offers.
    internal static readonly (string Key, Func<RaceSettings, int?> Get, int Min, int Max)[] Fields =
    [
        ("QUICK Opponents", r => r.Opponents, 0, 60),
        ("QUICK Race Finish Criteria", r => r.RaceEnd, 0, 3),
        ("QUICK Race Laps", r => r.Laps, 1, 999),
        ("QUICK Race Time", r => r.Minutes, 1, 1440),
        ("QUICK AI Driver Strength", r => r.AiStrength, 50, 120),
        ("QUICK RaceStartingTime", r => r.StartTime, -3, 1439),
        ("QUICK Formation Lap", r => r.Formation, 0, 4),
        ("QUICK Flag Rules", r => r.Flags, 0, 2),
        ("QUICK Damage Multiplier", r => r.Damage, 0, 200),
        ("QUICK Failure Rate", r => r.Failures, 0, 2),
        ("QUICK Fuel Consumption Multiplier", r => r.Fuel, 0, 10),
        ("QUICK Tire Wear Multiplier", r => r.Tires, 0, 10),
        ("Practice1StartingTime", r => r.PracticeStartTime, -3, 1439),
    ];

    [JsonIgnore]
    public bool Valid => Fields.All(f => f.Get(this) is not { } v || (v >= f.Min && v <= f.Max));

    // The profile's values; a missing or unreadable key stays null.
    public static RaceSettings FromPlayer(GameTextFile player)
    {
        var values = Fields.Select(f => WholeNumber(player, f.Key) is { } v && v >= f.Min && v <= f.Max ? v : (int?)null).ToArray();
        return new RaceSettings(values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7], values[8], values[9], values[10], values[11], values[12]);
    }

    // A whole-number value, though the game writes some as "1.00000"; null when missing or not whole.
    public static int? WholeNumber(GameTextFile player, string key)
    {
        var text = player.Get(key);
        if (text is null) return null;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && Math.Abs(value - Math.Round(value)) < 1e-6 &&
               value is >= int.MinValue and <= int.MaxValue ? (int)Math.Round(value) : null;
    }

    public static RaceSettings FromPlayer(string path)
    {
        try { return File.Exists(path) ? FromPlayer(GameTextFile.Load(path)) : new RaceSettings(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new RaceSettings(); }
    }

    // The profile keys for the values set here that differ from the profile's (null: keep the profile's).
    public Dictionary<string, string> Changes(RaceSettings profile)
    {
        var keys = new Dictionary<string, string>();
        foreach (var (key, get, _, _) in Fields)
            if (get(this) is { } value && get(profile) != value) keys[key] = value.ToString(CultureInfo.InvariantCulture);
        return keys;
    }

    // These values over the profile's: what rFactor will use.
    public RaceSettings Over(RaceSettings profile) => new(Opponents ?? profile.Opponents, RaceEnd ?? profile.RaceEnd, Laps ?? profile.Laps,
        Minutes ?? profile.Minutes, AiStrength ?? profile.AiStrength, StartTime ?? profile.StartTime, Formation ?? profile.Formation,
        Flags ?? profile.Flags, Damage ?? profile.Damage, Failures ?? profile.Failures, Fuel ?? profile.Fuel, Tires ?? profile.Tires,
        PracticeStartTime ?? profile.PracticeStartTime);

    public static string TimeOfDay(int minutes) => minutes switch
    {
        -3 => "Random",
        -2 => "Random, in daylight",
        -1 => "The mod's default",
        _ => $"{minutes / 60:00}:{minutes % 60:00}",
    };
}

// A Drive tab setup saved under a name: series, car, track, session and the race settings. Car and
// track are player-file paths, the same in every install (DriveContent).
internal sealed record DrivePreset(string Name, string? Mod = null, string? Car = null, string? Track = null, string? Start = null, RaceSettings? Race = null,
    int? OpenWeather = null, int? OpenTimeScale = null, int? OpenOpponents = null, int? OpenLaps = null)
{
    public const int NameLimit = 60;

    [JsonIgnore]
    public bool Valid => Name.Trim().Length is > 0 and <= NameLimit && Name == Name.Trim() && (Start is null || StartModes.Valid(Start)) &&
                         (OpenWeather is null or >= 0 and <= 4) && (OpenTimeScale is null or >= 0 and <= 60) &&
                         (OpenOpponents is null or >= 0 and <= 103) && (OpenLaps is null or >= 1 and <= 1500) &&
                         (Race?.Valid ?? true) && new[] { Mod, Car, Track }.All(v => v is null || v.Length <= 600);
}

internal static class DrivePresets
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static string PathFor => Path.Combine(LauncherSettings.DataDirectory, "drive-presets.json");

    public static List<DrivePreset> Load()
    {
        try
        {
            if (!File.Exists(PathFor) || new FileInfo(PathFor).Length > 1 << 20) return [];
            var list = JsonSerializer.Deserialize<List<DrivePreset>>(File.ReadAllText(PathFor), Options) ?? [];
            return [.. list.Where(p => p is { Valid: true }).GroupBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(g => g.Last())
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public static void Save(IEnumerable<DrivePreset> presets)
    {
        var list = presets.ToList();
        if (list.Any(p => !p.Valid)) throw new ArgumentException("A preset name must be 1 to 60 characters.");
        SafeFiles.WriteAtomically(PathFor, JsonSerializer.Serialize(list, Options) + Environment.NewLine);
    }

    // The list with this preset in place of one of the same name (any case), sorted by name.
    public static List<DrivePreset> Replace(IEnumerable<DrivePreset> presets, DrivePreset preset)
    {
        var list = presets.ToList();
        var previous = list.FirstOrDefault(p => p.Name.Equals(preset.Name, StringComparison.CurrentCultureIgnoreCase));
        // A Direct3D editor cannot display every Vulkan choice. Keep the extra values when its capped fields didn't change.
        if (previous != null && preset.OpenWeather == null)
            preset = preset with {
                OpenWeather = previous.OpenWeather, OpenTimeScale = previous.OpenTimeScale,
                OpenOpponents = previous.Race?.Opponents == preset.Race?.Opponents ? previous.OpenOpponents : null,
                OpenLaps = previous.Race?.Laps == preset.Race?.Laps ? previous.OpenLaps : null
            };
        return [.. list.Where(p => !p.Name.Equals(preset.Name, StringComparison.CurrentCultureIgnoreCase)).Append(preset)
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static List<DrivePreset> Remove(IEnumerable<DrivePreset> presets, string name) =>
        [.. presets.Where(p => !p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase))];
}
