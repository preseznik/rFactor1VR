namespace RFactor1VR;

// Scene effects per installation and display mode. Missing settings keep the stock game.
internal sealed record DepthSettings(bool Occlusion = false, int Strength = 45, int RadiusCm = 50, int Range = 40,
    int Quality = 1, bool Haze = false, int Density = 35, int Start = 70, int HalfDistance = 350, int Colour = 0xBECEDF,
    bool SoftLighting = false, bool DetailedShadows = false, bool EnhancedMaterials = false,
    int Asphalt = 65, int Paint = 65, int Reflections = 65, int Sunlight = 65, bool SceneHdr = false,
    int Weather = 0, int Scattering = 55, int ShadowSoftness = 0, int HdrBloom = 0,
    bool LayeredSky = false, int CloudShadows = 0, int SkyReflections = 0, int RoadGrain = 0, int MetallicPaint = 0,
    int SceneReflections = 0, int WetRoad = 0, int Headlights = 0, int NightLighting = 0, bool FollowHeadlights = false,
    int Emissive = 0, int VisualTime = -1, int CloudCoverage = 100, int CloudDensity = 100,
    int CloudAltitude = 100, int CloudWind = 100, int CloudQuality = 1)
{
    internal static readonly string[] WeatherNames = ["Original", "Clear", "Broken clouds", "Overcast", "Changing", "Fair weather", "High cirrus", "Approaching storm", "Golden hour", "Sunset through broken clouds", "Blue hour", "Moonlit night"];
    internal const int PresetTime = -2;
    internal static bool TimedSky(int mode) => mode >= 8 && mode < WeatherNames.Length;

    internal DepthSettings Normalized() => this with
    {
        Strength = Math.Clamp(Strength,0,100), RadiusCm = Math.Clamp(RadiusCm,5,200),
        Range = Math.Clamp(Range,2,150), Quality = Math.Clamp(Quality,0,2),
        Density = Math.Clamp(Density,0,100), Start = Math.Clamp(Start,0,2000),
        HalfDistance = Math.Clamp(HalfDistance,10,3000), Colour = Math.Clamp(Colour,0,0xffffff),
        Asphalt = Math.Clamp(Asphalt,0,100), Paint = Math.Clamp(Paint,0,100),
        Reflections = Math.Clamp(Reflections,0,100), Sunlight = Math.Clamp(Sunlight,0,100),
        Weather = (uint)Weather < WeatherNames.Length ? Weather : 0,
        Scattering = Math.Clamp(Scattering,0,100), ShadowSoftness = Math.Clamp(ShadowSoftness,0,100),
        HdrBloom = Math.Clamp(HdrBloom,0,100), CloudShadows = Math.Clamp(CloudShadows,0,100),
        SkyReflections = Math.Clamp(SkyReflections,0,100), RoadGrain = Math.Clamp(RoadGrain,0,100),
        MetallicPaint = Math.Clamp(MetallicPaint,0,100), SceneReflections = Math.Clamp(SceneReflections,0,100),
        WetRoad = Math.Clamp(WetRoad,0,100), Headlights = Math.Clamp(Headlights,0,100),
        NightLighting = Math.Clamp(NightLighting,0,100), Emissive = Math.Clamp(Emissive,0,100),
        VisualTime = VisualTime == PresetTime && TimedSky(Weather) ? PresetTime : VisualTime is >= 0 and < 1440 ? VisualTime : -1,
        CloudCoverage = Math.Clamp(CloudCoverage,0,200), CloudDensity = Math.Clamp(CloudDensity,0,200),
        CloudAltitude = Math.Clamp(CloudAltitude,50,200), CloudWind = Math.Clamp(CloudWind,0,200),
        CloudQuality = Math.Clamp(CloudQuality,0,2)
    };

    internal static string Summary(DepthSettings? desktop, DepthSettings? vr)
    {
        static string Caption(DepthSettings? value)
        {
            var effects = new List<string>();
            if (value is { Weather: > 0 } && value.Weather < WeatherNames.Length)
                effects.Add(WeatherNames[value.Weather] + (value.LayeredSky ? " (layered)" : "") +
                    (value.VisualTime is >= 0 and < 1440 ? " at " + RaceSettings.TimeOfDay(value.VisualTime) : ""));
            else if (value is { VisualTime: >= 0 and < 1440 })
                effects.Add("Original at " + RaceSettings.TimeOfDay(value.VisualTime));
            if (value is { EnhancedMaterials: true }) effects.Add(value.SceneHdr ? "materials + HDR" : "materials");
            else if (value is { SoftLighting: true }) effects.Add("soft lighting");
            if (value is { EnhancedMaterials: true, WetRoad: > 0 }) effects.Add("wet road");
            if (value is { Headlights: > 0 } or { NightLighting: > 0 }) effects.Add("night lights");
            if (value is { DetailedShadows: true }) effects.Add("2× shadows");
            if (value is { Occlusion: true, Strength: > 0 }) effects.Add("ambient occlusion");
            if (value is { Haze: true, Density: > 0 }) effects.Add("haze");
            return effects.Count == 0 ? "off" : string.Join(", ", effects);
        }
        return $"Desktop — {Caption(desktop)}      VR — {Caption(vr)}";
    }

    internal static void Apply(VideoSettings video, bool vr, Dictionary<string,string> env)
    {
        var s = (vr ? video.VrDepth : video.DesktopDepth)?.Normalized();
        if (s == null || env.GetValueOrDefault("RF1VR_SHOWROOM_PREVIEW") == "1" ||
            env.GetValueOrDefault("RF1VR_STEREO_TEST","0") != "0") return;
        void DepthEffect(string key, int percent)
        {
            if (percent == 0) return;
            env["RF1VR_D3D9ON12"] = "1";
            env.TryAdd(key, FormattableString.Invariant($"{percent}"));
        }
        DepthEffect("RF1VR_HEADLIGHTS", s.Headlights);
        if (s.FollowHeadlights && (s.Headlights > 0 || env.ContainsKey("RF1VR_APPS"))) env.TryAdd("RF1VR_FOLLOW_HEADLIGHTS", "1");
        DepthEffect("RF1VR_NIGHT_LIGHTING", s.NightLighting);
        if (s.EnhancedMaterials)
        {
            env.TryAdd("RF1VR_MATERIALS", FormattableString.Invariant($"{s.Asphalt},{s.Paint},{s.Reflections},{s.Sunlight}"));
            if (s.RoadGrain > 0) env.TryAdd("RF1VR_ROAD_GRAIN", FormattableString.Invariant($"{s.RoadGrain}"));
            if (s.MetallicPaint > 0) env.TryAdd("RF1VR_METALLIC_PAINT", FormattableString.Invariant($"{s.MetallicPaint}"));
            DepthEffect("RF1VR_SCENE_REFLECTIONS", s.SceneReflections);
            DepthEffect("RF1VR_WET_ROAD", s.WetRoad);
            if (s.SceneHdr)
            {
                env.TryAdd("RF1VR_SCENE_HDR", "1");
                if (s.Emissive > 0) env.TryAdd("RF1VR_EMISSIVE", FormattableString.Invariant($"{s.Emissive}"));
                if (s.HdrBloom > 0) env.TryAdd("RF1VR_HDR_BLOOM", FormattableString.Invariant($"{s.HdrBloom}"));
            }
        }
        else if (s.SoftLighting) env.TryAdd("RF1VR_SOFT_LIGHTING", "1");
        if (s.DetailedShadows)
        {
            env.TryAdd("RF1VR_DETAILED_SHADOWS", "1");
            if (s.ShadowSoftness > 0) env.TryAdd("RF1VR_SHADOW_SOFTNESS", FormattableString.Invariant($"{s.ShadowSoftness}"));
        }
        if (s.VisualTime == PresetTime) env.TryAdd("RF1VR_PRESET_TIME", "1");
        if (s.VisualTime >= 0)
        {
            env["RF1VR_D3D9ON12"] = "1";
            env.TryAdd("RF1VR_VISUAL_TIME", FormattableString.Invariant($"{s.VisualTime}"));
        }
        if (s.Weather > 0)
        {
            env["RF1VR_D3D9ON12"] = "1";
            env.TryAdd("RF1VR_WEATHER", FormattableString.Invariant($"{s.Weather}"));
            env.TryAdd("RF1VR_SCATTERING", FormattableString.Invariant($"{s.Scattering}"));
            env.TryAdd("RF1VR_CLOUDS", FormattableString.Invariant($"{s.CloudCoverage},{s.CloudDensity},{s.CloudAltitude},{s.CloudWind},{s.CloudQuality}"));
            if (s.LayeredSky) env.TryAdd("RF1VR_LAYERED_SKY", "1");
            if (s.Weather > 1 && s.CloudShadows > 0)
                env.TryAdd("RF1VR_CLOUD_SHADOWS", FormattableString.Invariant($"{s.CloudShadows}"));
            if (s.EnhancedMaterials && s.SkyReflections > 0)
                env.TryAdd("RF1VR_SKY_REFLECTIONS", FormattableString.Invariant($"{s.SkyReflections}"));
        }
        if (env.ContainsKey("RF1VR_DEPTH_EFFECTS")) return;
        int strength = s.Occlusion ? s.Strength : 0, density = s.Haze ? s.Density : 0;
        if (strength == 0 && density == 0) return;
        env["RF1VR_D3D9ON12"] = "1";
        env["RF1VR_DEPTH_EFFECTS"] = FormattableString.Invariant(
            $"1,{strength},{s.RadiusCm},{s.Range},{s.Quality},{density},{s.Start},{s.HalfDistance},{s.Colour}");
    }
}
