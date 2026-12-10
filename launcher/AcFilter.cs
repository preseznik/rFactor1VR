using System.Globalization;

namespace RFactor1VR;

// Read inert INI values only. Never resolve filenames, includes, LUTs or scripts.
internal static class AcFilter
{
    internal static (FilterPreset Preset, string Report) Read(string file)
    {
        using var input = File.OpenRead(file);
        if (input.Length > 256*1024) throw new IOException("AC filters can be at most 256 KB.");
        using var reader = new StreamReader(input);
        var fields = new Dictionary<string,string>();
        string section = "";
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Split(';',2)[0].Split("//",2)[0].Trim();
            if (line.StartsWith('['))
                section = line.EndsWith(']') ? line[1..^1].Trim().ToUpperInvariant() : "";
            else if (section != "" && line.IndexOf('=') is > 0 and var at)
                fields[section + "." + line[..at].Trim().ToUpperInvariant()] = line[(at+1)..].Trim();
        }
        var mapped = new List<string>();
        var estimated = new List<string>();
        double Get(string key, double fallback, bool approximate = true)
        {
            if (!fields.Remove(key, out var token)) return fallback;
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ||
                !double.IsFinite(v) || Math.Abs(v) > 1000000) throw new IOException($"Invalid number in {key}.");
            (approximate ? estimated : mapped).Add(key);
            return v;
        }
        static int Limit(double v, int min, int max) => (int)Math.Clamp(Math.Round(v),min,max);
        var auto = Get("AUTO_EXPOSURE.ENABLED",0) > 0;
        var glow = Get("GLARE.ENABLED",0) > 0;
        var temperature = Get("COLOR.COLOR_TEMP",6500);
        var white = Get("COLOR.WHITE_BALANCE",6500);
        var gamma = Get("TONEMAPPING.GAMMA",1);
        var tone = Get("TONEMAPPING.FUNCTION",-1);
        var saturation = Get("COLOR.SATURATION",1,false);
        var contrast = Get("COLOR.CONTRAST",1,false);
        var sepia = Get("COLOR.SEPIA",0,false);
        var look = new FilterLook(
            Brightness: Limit((Get("COLOR.BRIGHTNESS",1)-1)*200,-100,100),
            Contrast: Limit(contrast*100,0,200), Saturation: Limit(saturation*100,0,200),
            Gamma: Limit(100+(gamma-1)*30,60,150), Filmic: tone > 0 ? 45 : 0,
            Kelvin: Limit(6500 * temperature/Math.Max(1,white),2000,12000),
            Hue: Limit(Get("COLOR.HUE",0),-180,180), Sepia: Limit(sepia*100,0,100),
            Vignette: Limit(Get("VIGNETTING.STRENGTH",0)*100,0,100),
            Bloom: glow ? 12 : 0, Halo: glow ? 8 : 0,
            Threshold: glow ? Limit(62 + 7*Math.Log2(1+Math.Max(0,Get("GLARE.THRESHOLD",5))),50,96) : 80,
            Spread: glow ? Limit(Get("GLARE.BLOOM_GAUSSIAN_RADIUS_SCALE",1)*100,25,300) : 100,
            Auto: auto, Target: auto ? Limit(42*Math.Sqrt(Math.Max(0,Get("AUTO_EXPOSURE.TARGET",.28))/.28),20,65) : 42,
            Bias: auto ? 0 : Limit(100*Math.Log2(Math.Max(.01,Get("TONEMAPPING.EXPOSURE",.28))/.28),-150,150),
            Centre: auto ? 50 : 0, Protect: auto ? 65 : 0);
        if (mapped.Count + estimated.Count == 0) throw new IOException("This file has no supported AC post-processing settings.");
        var name = "AC · " + Path.GetFileNameWithoutExtension(file);
        var preset = new FilterPreset(Guid.NewGuid().ToString("N"), name[..Math.Min(name.Length,64)].Trim(), look, look);
        preset.Validate();
        static string Names(IEnumerable<string> keys) => string.Join(", ", keys.DefaultIfEmpty("none"));
        var skipped = fields.Keys.Select(k => k.Split('.')[0]).Distinct().Order().ToArray();
        var ignored = Names(skipped.Take(24));
        if (ignored.Length > 380) ignored = ignored[..380] + "…";
        var report = $"Create {preset.Name} with matching Day and Night settings?\n\n" +
            $"Mapped within slider limits\n{Names(mapped)}\n\nEstimated for rFactor\n{Names(estimated)}\n\n" +
            $"Skipped {fields.Count} other values in these sections\n{ignored}\n\n" +
            "Scripts, external assets, weather, CSP and Pure effects are never loaded. Vignette applies only on desktop.";
        return (preset, report);
    }
}
