using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RFactor1VR;

// VR placement for one mod (Key = .rfm file name) or one car of it (Key = "<rfm>|<veh path>"):
// eyepoint offset in the cockpit and HUD placement, in centimetres, plus the mirror choice.
// A car's preset wins over its mod's; any value left null falls back to the next level and finally
// to the launcher defaults (offset 0, HUD 120 cm ahead, 5 cm down, 120 cm wide, centred, global
// mirrors). The in-game seat panel saves here too (SeatPanelTarget, PanelControls.cs).
internal sealed record ModPreset(
    string Key,
    int? SeatRight = null, int? SeatUp = null, int? SeatForward = null,
    int? HudDistance = null, int? HudDrop = null, int? HudWidth = null,
    int? Mirrors = null,
    int? HudRight = null)
{
    public const int DefaultHudDistance = 120, DefaultHudDrop = 5, DefaultHudWidth = 120;
    public const int SeatLimit = 50;

    [JsonIgnore]
    public bool Valid =>
        Key.Length is > 0 and <= 600 &&
        new[] { SeatRight, SeatUp, SeatForward }.All(v => v is null or >= -SeatLimit and <= SeatLimit) &&
        HudDistance is null or >= 40 and <= 400 && HudDrop is null or >= -100 and <= 100 && HudWidth is null or >= 20 and <= 400 &&
        HudRight is null or >= -100 and <= 100 && Mirrors is null or >= 0 and <= 3;

    [JsonIgnore]
    public bool Empty => this == new ModPreset(Key);

    // The proxy's settings for this preset (RF1VR_SEAT_CM, RF1VR_HUD_CM).
    public Dictionary<string, string> ProxyEnvironment()
    {
        static string N(int value) => value.ToString(CultureInfo.InvariantCulture);
        return new()
        {
            ["RF1VR_SEAT_CM"] = $"{N(SeatRight ?? 0)},{N(SeatUp ?? 0)},{N(SeatForward ?? 0)}",
            ["RF1VR_HUD_CM"] = $"{N(HudDistance ?? DefaultHudDistance)},{N(HudDrop ?? DefaultHudDrop)},{N(HudWidth ?? DefaultHudWidth)},{N(HudRight ?? 0)}",
        };
    }

    // This preset with the gaps filled from a broader one.
    public ModPreset Over(ModPreset broader) => new(Key,
        SeatRight ?? broader.SeatRight, SeatUp ?? broader.SeatUp, SeatForward ?? broader.SeatForward,
        HudDistance ?? broader.HudDistance, HudDrop ?? broader.HudDrop, HudWidth ?? broader.HudWidth,
        Mirrors ?? broader.Mirrors, HudRight ?? broader.HudRight);
}

internal static class ModPresets
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static string PathFor => Path.Combine(LauncherSettings.DataDirectory, "presets.json");

    public static string ModKey(string rfm) => rfm.ToUpperInvariant();
    public static string CarKey(string rfm, string vehicle) => ModKey(rfm) + "|" + vehicle.Replace('/', '\\').ToUpperInvariant();

    public static List<ModPreset> Load()
    {
        try
        {
            if (!File.Exists(PathFor) || new FileInfo(PathFor).Length > 4 << 20) return [];
            return [.. (JsonSerializer.Deserialize<List<ModPreset>>(File.ReadAllText(PathFor), Options) ?? []).Where(p => p.Valid)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public static void Save(IEnumerable<ModPreset> presets)
    {
        var kept = presets.Where(p => p.Valid && !p.Empty)
            .GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.Last())
            .OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
        SafeFiles.WriteAtomically(PathFor, JsonSerializer.Serialize(kept, Options));
    }

    // The preset a session uses: the car's over the mod's.
    public static ModPreset Resolve(IReadOnlyList<ModPreset> presets, string rfm, string? vehicle)
    {
        ModPreset? Find(string key) => presets.LastOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        var mod = Find(ModKey(rfm)) ?? new ModPreset(ModKey(rfm));
        if (vehicle is null) return mod;
        var car = Find(CarKey(rfm, vehicle));
        return car is null ? mod : car.Over(mod);
    }

    public static List<ModPreset> Replace(IEnumerable<ModPreset> presets, ModPreset preset) =>
        [.. presets.Where(p => !p.Key.Equals(preset.Key, StringComparison.OrdinalIgnoreCase)), preset];
}
