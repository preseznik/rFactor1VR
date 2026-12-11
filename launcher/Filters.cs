using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RFactor1VR;

// Percentages except RGB bytes, EV in hundredths of a stop and speed in hundredths per second.
internal sealed record FilterLook(int Brightness = 0, int Contrast = 100, int Saturation = 100, int Gamma = 100,
    int Temperature = 0, int Red = 255, int Green = 255, int Blue = 255, int Tint = 0, int Sharpness = 0,
    int Bloom = 0, int Threshold = 80, int Spread = 100, int Bias = 0, bool Auto = false, int Target = 42,
    int MinEV = -60, int MaxEV = 60, int Speed = 120,
    int Darken = 0, int Centre = 0, int Protect = 0, int Knee = 8, int Halo = 0, int Glare = 0, int GlowWarmth = 0,
    int Filmic = 0, int Black = 0, int White = 100, int Vignette = 0, int Kelvin = 6500, int Vibrance = 0,
    int Hue = 0, int Sepia = 0, int Shadows = 0, int Highlights = 0, int ShadowTint = 0, int LightTint = 0, int LutMix = 100,
    int Operator = 0, int Toe = 25, int Shoulder = 50, int Midpoint = 50, int Bleach = 0,
    int MeterWidth = 100, int MeterHeight = 100, int MeterX = 0, int MeterY = 0, int AdaptGamma = 0,
    int AdaptContrast = 0, int AdaptSaturation = 0, int DawnEV = 0, int NoonEV = 0, int DuskEV = 0,
    int NightEV = 0, int Star = 0, int StarLength = 40, int Ghost = 0, int Ring = 0,
    int Dirt = 0, int GlowResponse = 0, int StarBlades = 6, int Rays = 0, int RayLength = 45,
    int RayFalloff = 50, int SunGlow = 0, int Atmosphere = 0, int Horizon = 0, int Desaturate = 0,
    int HeightFog = 0, int RayWarmth = 20)
{
    internal void Validate()
    {
        if (Brightness is < -100 or > 100 || Contrast is < 0 or > 200 || Saturation is < 0 or > 200 ||
            Gamma is < 50 or > 200 || Temperature is < -100 or > 100 || Red is < 0 or > 255 ||
            Green is < 0 or > 255 || Blue is < 0 or > 255 || Tint is < 0 or > 100 || Sharpness is < 0 or > 100 ||
            Bloom is < 0 or > 100 || Threshold is < 0 or > 100 || Spread is < 25 or > 300 || Bias is < -300 or > 300 ||
            Target is < 10 or > 90 || MinEV < -300 || MaxEV > 300 || MinEV > MaxEV || Speed is < 10 or > 500 ||
            Darken is < 0 or > 500 || Centre is < 0 or > 100 || Protect is < 0 or > 100 || Knee is < 1 or > 50 ||
            Halo is < 0 or > 100 || Glare is < 0 or > 100 || GlowWarmth is < -100 or > 100 ||
            Filmic is < 0 or > 100 || Black is < -25 or > 25 || White is < 60 or > 150 || Vignette is < 0 or > 100 ||
            Kelvin is < 2000 or > 12000 || Vibrance is < -100 or > 100 || Hue is < -180 or > 180 || Sepia is < 0 or > 100 ||
            Shadows is < -100 or > 100 || Highlights is < -100 or > 100 || ShadowTint is < -100 or > 100 ||
            LightTint is < -100 or > 100 || LutMix is < 0 or > 100 ||
            Operator is < 0 or > 5 || Toe is < 0 or > 100 || Shoulder is < 0 or > 100 ||
            Midpoint is < 0 or > 100 || Bleach is < 0 or > 100 || MeterWidth is < 10 or > 100 ||
            MeterHeight is < 10 or > 100 || MeterX is < -50 or > 50 || MeterY is < -50 or > 50 ||
            AdaptGamma is < -50 or > 50 || AdaptContrast is < -50 or > 50 || AdaptSaturation is < -50 or > 50 ||
            DawnEV is < -200 or > 200 || NoonEV is < -200 or > 200 || DuskEV is < -200 or > 200 ||
            NightEV is < -200 or > 200 || Star is < 0 or > 100 || StarLength is < 0 or > 100 ||
            Ghost is < 0 or > 100 || Ring is < 0 or > 100 || Dirt is < 0 or > 100 ||
            GlowResponse is < 0 or > 100 || StarBlades is < 2 or > 8 || Rays is < 0 or > 100 ||
            RayLength is < 0 or > 100 || RayFalloff is < 0 or > 100 || SunGlow is < 0 or > 100 ||
            Atmosphere is < 0 or > 100 || Horizon is < 0 or > 100 || Desaturate is < 0 or > 100 ||
            HeightFog is < 0 or > 100 || RayWarmth is < -100 or > 100)
            throw new IOException("Filter adjustments are outside the supported range. Check the exposure limits.");
    }

    // Keep in sync with Field in filters.cpp. The renderer receives numbers only.
    internal int[] RendererValues => [Brightness, Contrast, Saturation, Gamma, Temperature, Red, Green, Blue, Tint,
        Sharpness, Bloom, Threshold, Spread, Bias, Auto ? 1 : 0, Target, MinEV, MaxEV, Speed, Darken == 0 ? Speed : Darken,
        Centre, Protect, Knee, Halo, Glare, GlowWarmth, Filmic, Black, White, Vignette,
        Operator, Toe, Shoulder, Midpoint, Bleach, MeterWidth, MeterHeight, MeterX,
        MeterY, AdaptGamma, AdaptContrast, AdaptSaturation, DawnEV, NoonEV, DuskEV, NightEV,
        Star, StarLength, Ghost, Ring, Dirt, GlowResponse, StarBlades, Rays,
        RayLength, RayFalloff, SunGlow, Atmosphere, Horizon, Desaturate, HeightFog, RayWarmth];

    internal bool NeedsDepth => Rays + SunGlow + Atmosphere + Horizon + Desaturate + HeightFog > 0;

    internal bool NeedsGrade => Kelvin != 6500 || Vibrance != 0 || Hue != 0 || Sepia != 0 ||
        Shadows != 0 || Highlights != 0 || ShadowTint != 0 || LightTint != 0;
}

internal sealed record FilterPreset(string Id, string Name, FilterLook Day, FilterLook Night, int Lighting = 0,
    string? Lut = null, int Twilight = 0, string? DirtMap = null)
{
    [JsonRequired] public string Format { get; init; } = "rFactor1VR.Filter";
    [JsonRequired] public int Version { get; init; } = 3;
    internal bool NeedsAtlas => Day?.NeedsGrade == true || Night?.NeedsGrade == true || Lut != null ||
        Day?.Dirt > 0 || Night?.Dirt > 0;
    internal bool NeedsDepth => Day.NeedsDepth || Night.NeedsDepth;
    internal bool BuiltIn => Filters.BuiltIns.Any(p => p.Id == Id);
    public override string ToString() => Name;

    internal void Validate()
    {
        if (Format != "rFactor1VR.Filter" || Version is < 1 or > 3 || Day is null || Night is null ||
            Twilight is < -100 or > 100 ||
            Lighting is < 0 or > 2 || string.IsNullOrWhiteSpace(Name) || Name.Length > 64 ||
            Name != Name.Trim() || Name.Any(char.IsControl) || (!BuiltIn && !Filters.CustomId(Id)))
            throw new IOException("Choose a valid rFactor1VR filter preset (version 1 to 3).");
        if (Lut != null) FilterGrade.Decode(Lut);
        if (DirtMap != null) FilterGrade.DecodeDirt(DirtMap);
        Day.Validate();
        Night.Validate();
    }

    internal string RendererValue()
    {
        Validate();
        int[] values = [3, Lighting, NeedsAtlas ? 1 : 0, Twilight, .. Day.RendererValues, .. Night.RendererValues];
        return string.Join(",", values.Select(v => v.ToString(CultureInfo.InvariantCulture)));
    }
}

internal static class Filters
{
    internal const string Original = "original", Extension = ".rf1vrfilter.json";
    internal static readonly FilterPreset[] BuiltIns =
    [
        new(Original, "Original", new(), new()),
        new("natural", "Natural", new(Contrast: 102, Saturation: 94, Sharpness: 22, Bloom: 6),
            new(Gamma: 105, Saturation: 96, Sharpness: 15, Bloom: 8)),
        new("vivid", "Vivid", new(Contrast: 108, Saturation: 125, Sharpness: 25, Bloom: 12, Threshold: 76),
            new(Contrast: 103, Saturation: 114, Gamma: 106, Sharpness: 18, Bloom: 12)),
        new("muted", "Muted", new(Contrast: 92, Saturation: 72), new(Contrast: 94, Saturation: 78, Gamma: 104)),
        new("cinematic", "Cinematic", new(Contrast: 108, Saturation: 88, Gamma: 104, Temperature: 20, Sharpness: 15,
            Bloom: 14, Threshold: 75, Spread: 170, Auto: true, MinEV: -35, MaxEV: 35),
            new(Contrast: 103, Saturation: 90, Gamma: 108, Temperature: -12, Sharpness: 10,
                Bloom: 17, Threshold: 70, Spread: 160, Auto: true, Target: 28, MinEV: -30, MaxEV: 45)),
        new("classic", "Classic", new(Brightness: 12, Contrast: 93, Saturation: 82, Temperature: 18,
            Green: 236, Blue: 200, Tint: 35, Bloom: 8),
            new(Brightness: 8, Contrast: 95, Saturation: 88, Gamma: 103, Temperature: 12, Bloom: 10)),
        new("clear-vr", "Clear VR", new(Sharpness: 34, Filmic: 30, Shadows: 18, Vibrance: 10,
            Auto: true, Centre: 72, Protect: 68, MinEV: -25, MaxEV: 30, Speed: 85, Darken: 210),
            new(Sharpness: 22, Shadows: 24, Bloom: 5, Halo: 4, Auto: true, Target: 28, Centre: 60, Protect: 55,
                MinEV: -15, MaxEV: 40, Speed: 70, Darken: 180)),
        new("golden-hour", "Golden Hour", new(Filmic: 62, Kelvin: 5400, Vibrance: 16, ShadowTint: -18, LightTint: 24,
            Bloom: 12, Halo: 14, Knee: 16, GlowWarmth: 25, Sharpness: 16),
            new(Filmic: 40, Shadows: 16, Kelvin: 7300, LightTint: 28, Bloom: 15, Halo: 16, Glare: 7, Threshold: 70), Twilight: 35),
        new("endurance", "Endurance", new(Contrast: 106, Filmic: 55, Shadows: 16, Highlights: -12, Vibrance: 14,
            Sharpness: 24, Bloom: 8, Halo: 9, Auto: true, Centre: 60, Protect: 70, Speed: 80, Darken: 200),
            new(Gamma: 106, Shadows: 17, Bloom: 14, Halo: 18, Glare: 12, Threshold: 72, Knee: 12, GlowWarmth: 20,
                Sharpness: 16, Auto: true, Target: 30, Centre: 65, Protect: 80, Speed: 70, Darken: 180)),
        new("pure-natural", "Pure Natural",
            new(Operator: 3, Bleach: 20, Contrast: 104, Saturation: 96, Vibrance: 10, Sharpness: 16,
                Auto: true, Target: 40, MeterHeight: 62, MeterY: -5, Centre: 45, Protect: 60, MinEV: -32, MaxEV: 38,
                AdaptGamma: 6, Bloom: 5, Halo: 5, Atmosphere: 15, Horizon: 10, Rays: 14, SunGlow: 12),
            new(Operator: 3, Gamma: 107, Shadows: 10, Auto: true, Target: 26, Protect: 70, MaxEV: 48,
                Bloom: 10, Halo: 8, GlowResponse: 35, Threshold: 70, Atmosphere: 7)),
        new("photographic", "Photographic",
            new(Operator: 2, Bleach: 26, Saturation: 94, Contrast: 105, Sharpness: 18, ShadowTint: -10,
                Bloom: 9, Halo: 12, Star: 15, Ghost: 7, Ring: 5, Vignette: 12, Rays: 28, SunGlow: 20,
                Auto: true, Target: 39, Protect: 55, MeterHeight: 68, NoonEV: -10, DuskEV: 8),
            new(Operator: 2, Gamma: 108, Shadows: 14, Bloom: 16, Halo: 19, Star: 24, StarLength: 60,
                Ghost: 8, Vignette: 15, Threshold: 69, Auto: true, Target: 29, Protect: 80, GlowResponse: 40)),
        new("golden-sunset", "Golden Sunset",
            new(Operator: 4, Kelvin: 5200, Gamma: 105, Vibrance: 16, ShadowTint: -15, LightTint: 34, Sharpness: 15,
                Auto: true, Target: 42, Centre: 55, Protect: 68, DuskEV: 12, DawnEV: 8, Bloom: 14, Halo: 20, Knee: 15,
                GlowWarmth: 46, Star: 12, Ghost: 12, Ring: 9, Rays: 55, RayLength: 66, RayWarmth: 65, SunGlow: 45,
                Atmosphere: 28, Horizon: 34, HeightFog: 16, Desaturate: 12),
            new(Operator: 4, Gamma: 110, Shadows: 16, Kelvin: 7100, LightTint: 24, Bloom: 16, Halo: 18,
                Threshold: 70, Star: 14, Glare: 8, Auto: true, Target: 28, Atmosphere: 10, HeightFog: 12), Twilight: 45),
        new("endurance-pro", "Endurance Pro",
            new(Operator: 1, Contrast: 110, Bleach: 18, Vibrance: 12, Shadows: 12, Sharpness: 24, Bloom: 7,
                Auto: true, Target: 41, MeterWidth: 76, MeterHeight: 45, MeterY: -2, Centre: 55, Protect: 80,
                AdaptSaturation: -7, AdaptContrast: -6, AdaptGamma: 9, Speed: 115, Darken: 265, MaxEV: 90,
                DawnEV: 8, DuskEV: 10, Rays: 12, Atmosphere: 8, Desaturate: 12),
            new(Operator: 1, Contrast: 106, Gamma: 110, Shadows: 18, Sharpness: 19, Bloom: 15, Halo: 12,
                Threshold: 72, Star: 10, GlowResponse: 45, Auto: true, Target: 29, MeterHeight: 55, Centre: 55,
                Protect: 88, AdaptGamma: 7, Speed: 100, Darken: 240, MaxEV: 75, NightEV: 5)),
        new("crystal-vr", "Crystal VR",
            new(Operator: 5, Toe: 16, Shoulder: 42, Midpoint: 54, Bleach: 14, Sharpness: 36, Vibrance: 10,
                Shadows: 14, Auto: true, Target: 40, MeterHeight: 60, Centre: 65, Protect: 75,
                MinEV: -28, MaxEV: 34, Speed: 75, Darken: 155, AdaptGamma: 5, Desaturate: 8),
            new(Operator: 5, Toe: 12, Shoulder: 50, Midpoint: 57, Sharpness: 26, Shadows: 16, Bloom: 5,
                Auto: true, Target: 28, MeterHeight: 62, Centre: 60, Protect: 75, Speed: 75, Darken: 165, MaxEV: 48))
    ];

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, MaxDepth = 8, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private static string Folder => Path.Combine(LauncherSettings.DataDirectory, "filters");
    internal static bool CustomId(string? id) => Guid.TryParseExact(id, "N", out var guid) && guid.ToString("N") == id;
    private static string Filename(string id)
    {
        if (!CustomId(id)) throw new IOException("Choose an editable filter. Use Save as to copy a built-in.");
        var file = Path.Combine(Folder, id + Extension);
        if (SafeFiles.CrossesReparsePoint(file, LauncherSettings.DataDirectory)) throw new IOException("The filter library cannot contain links.");
        return file;
    }

    internal static FilterPreset Read(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length > 64 * 1024) throw new IOException("Filter presets can be at most 64 KB.");
            var preset = JsonSerializer.Deserialize<FilterPreset>(input, Json) ?? throw new IOException("The filter is empty.");
            preset.Validate();
            return preset with { Version = 3 };
        }
        catch (JsonException e) { throw new IOException("Choose an rFactor1VR filter JSON file (version 1 to 3).", e); }
    }

    internal static FilterPreset Load(string id)
    {
        if (BuiltIns.FirstOrDefault(x => x.Id == id) is { } preset) return preset;
        var path = Filename(id);
        if (!File.Exists(path)) throw new IOException("The selected filter is missing. Choose Original or another preset under Video.");
        var found = Read(path);
        if (found.Id != id) throw new IOException("The filter ID does not match its file. Import the preset again.");
        return found;
    }

    internal static List<FilterPreset> Library(out string warning)
    {
        var custom = new List<FilterPreset>();
        var warnings = new List<string>();
        try
        {
            if (Directory.Exists(Folder))
                foreach (var path in Directory.EnumerateFiles(Folder, "*" + Extension))
                    try
                    {
                        var id = Path.GetFileName(path)[..^Extension.Length];
                        if (!CustomId(id)) throw new IOException("Import this file using Manage filters.");
                        custom.Add(Load(id));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warnings.Add(Path.GetFileName(path) + " — " + e.Message); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warnings.Add(e.Message); }
        warning = string.Join(Environment.NewLine, warnings);
        return [.. BuiltIns, .. custom.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id, StringComparer.Ordinal)];
    }

    internal static void Export(string path, FilterPreset preset)
    {
        if (SafeFiles.IsInside(path, Folder)) throw new IOException("Export to a folder outside the shared filter library.");
        Write(path, preset);
    }
    private static void Write(string path, FilterPreset preset)
    {
        preset.Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(preset, Json);
        if (bytes.Length > 64 * 1024) throw new IOException("The encoded filter exceeds the 64 KB preset limit.");
        SafeFiles.WriteAtomically(path, bytes);
    }
    internal static void Save(FilterPreset preset) => Write(Filename(preset.Id), preset);
    internal static void Delete(string id) => File.Delete(Filename(id));
    internal static FilterPreset Import(string file) => Import(Read(file));
    internal static FilterPreset Import(FilterPreset source)
    {
        source.Validate();
        var names = Library(out _).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = source.Name;
        for (int n = 1; names.Contains(name); n++)
        {
            var suffix = n == 1 ? " copy" : $" copy {n}";
            name = source.Name[..Math.Min(source.Name.Length, 64 - suffix.Length)] + suffix;
        }
        var copy = source with { Id = Guid.NewGuid().ToString("N"), Name = name };
        Save(copy);
        return copy;
    }

    internal static FilterPreset? Apply(VideoSettings video, bool vr, Dictionary<string, string> environment)
    {
        var id = vr ? video.VrFilter : video.DesktopFilter;
        if (environment.GetValueOrDefault("RF1VR_SHOWROOM_PREVIEW") == "1" ||
            environment.ContainsKey("RF1VR_FILTER")) return null;
        if (id == Original) return video.LiveFilters || environment.ContainsKey("RF1VR_APPS") ? BuiltIns[0] : null;
        var preset = Load(id);
        if (preset.NeedsDepth && environment.GetValueOrDefault("RF1VR_STEREO_TEST","0") == "0")
            environment["RF1VR_D3D9ON12"] = "1";
        environment["RF1VR_FILTER"] = preset.RendererValue();
        return preset;
    }
}
