using System.Globalization;

namespace RFactor1VR;

// Read inert values and bounded colour tables only. Never follow an INI path or execute scripts.
internal static class AcFilter
{
    internal static (FilterPreset Preset, string Report) Read(string file, int quality = 32)
    {
        using var input = File.OpenRead(file);
        if (input.Length > 2*1024*1024) throw new IOException("AC filters can be at most 2 MB.");
        using var reader = new StreamReader(input);
        var fields = new Dictionary<string,string>();
        string section = "";
        while (reader.ReadLine() is { } raw)
        {
            var line = section == "EXT_COLOR_GRADING" && raw.Contains("data:image/png;base64,",StringComparison.OrdinalIgnoreCase)
                ? raw.Trim() : raw.Split(';',2)[0].Split("//",2)[0].Trim();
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
        // AC meters HDR radiance. Convert multiplicative bounds to stops around the
        // stock 0.28 exposure, then keep the result within the display-referred range.
        static int Stops(double value) => Limit(100*Math.Log2(Math.Max(.001,value)/.28),-300,300);
        var auto = Get("AUTO_EXPOSURE.ENABLED",0,false) > 0;
        var low = auto ? Get("AUTO_EXPOSURE.MIN",.18) : 0;
        var high = auto ? Get("AUTO_EXPOSURE.MAX",.42) : 0;
        // A script may supply the real range at runtime. Zero has no finite EV equivalent.
        var min = low > 0 ? Stops(low) : -60;
        var max = high > 0 ? Stops(high) : 60;
        var delay = auto ? Math.Max(0,Get("AUTO_EXPOSURE.DELAY",0)) : 0;
        var rays = Get("GODRAYS.ENABLED",0) > 0;
        var glare = rays ? Math.Max(0,Get("GODRAYS.GLARE_RATIO",.005)) : 0;
        var glow = Get("GLARE.ENABLED",0) > 0;
        var luminosity = glow ? Math.Sqrt(Math.Max(0,Get("GLARE.LUMINANCE",1.6))/1.6) : 0;
        var bloom = glow ? Math.Sqrt(Math.Max(0,Get("GLARE.SHAPE_BLOOM_LUMINANCE",.038))/.038)*luminosity : 0;
        var star = glow ? Math.Sqrt(Math.Max(0,Get("GLARE.SHAPE_STAR_LUMINANCE",0))/.025)*luminosity : 0;
        var ghost = glow && Get("GLARE.GHOST",0)>0;
        var temperature = Get("COLOR.COLOR_TEMP",6500);
        var white = Get("COLOR.WHITE_BALANCE",6500);
        var gamma = Get("TONEMAPPING.GAMMA",1);
        var tone = Get("TONEMAPPING.FUNCTION",-1);
        var op = tone switch { 1 => 5, 2 => 1, 3 or 4 => 2, 5 => 4, 6 or 8 => 3, _ => 0 };
        var factor = op != 0 ? Math.Log2(Math.Clamp(Get("TONEMAPPING.MAPPING_FACTOR",1),.25,32)) : 0;
        var saturation = Get("COLOR.SATURATION",1,false);
        var contrast = Get("COLOR.CONTRAST",1,false);
        var sepia = Get("COLOR.SEPIA",0,false);
        (double X,double Y)? Pair(string key)
        {
            if (!fields.Remove(key,out var token)) return null;
            var parts = token.Split(',');
            if (parts.Length != 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
                !double.IsFinite(x) || !double.IsFinite(y)) throw new IOException($"Invalid coordinate in {key}.");
            estimated.Add(key);
            return (x,y);
        }
        var size = auto ? Pair("EXT_AUTO_EXPOSURE.METERING_AREA_SIZE") : null;
        var offset = auto ? Pair("EXT_AUTO_EXPOSURE.METERING_AREA_OFFSET") : null;
        var extended = auto && Get("EXT_AE_ADJUSTMENT.ENABLED",0) > 0;
        var scale = extended ? Math.Clamp(Get("EXT_AE_ADJUSTMENT.ADAPTATION_SCALE",1),.1,5) : 1;
        var sensitivity = extended ? Math.Clamp(Get("EXT_AE_ADJUSTMENT.ADAPTATION_SENSITIVITY",1),.1,5) : 1;
        var darkScale = extended ? Math.Clamp(Get("EXT_AE_ADJUSTMENT.DARK_ADAPTATION_SCALE",scale),.1,5) : 1;
        var darkSensitivity = extended ? Math.Clamp(Get("EXT_AE_ADJUSTMENT.DARK_ADAPTATION_SENSITIVITY",sensitivity),.1,5) : 1;
        var brighten = extended ? Math.Min(Get("EXT_AE_ADJUSTMENT.DARK_ADAPTATION_SPEED_LIMIT",5),1.2*darkScale*darkSensitivity) : 1.2;
        var darken = extended ? Math.Min(Get("EXT_AE_ADJUSTMENT.ADAPTATION_SPEED_LIMIT",5),2.1*scale*sensitivity) : 2.1;
        string? lut = null;
        string tableReport = "";
        if (Get("EXT_COLOR_GRADING.ENABLED",0,false) > 0 && fields.TryGetValue("EXT_COLOR_GRADING.FILE",out var table))
        {
            try
            {
                const string prefix = "data:image/png;base64,";
                table = table.Trim('\'','"');
                if (table.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                {
                    using var data = new MemoryStream(Convert.FromBase64String(table[prefix.Length..]));
                    lut = FilterGrade.ImportPng(data,quality);
                }
                else
                {
                    if (table.StartsWith("data:",StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The embedded PNG data is missing or incomplete.");
                    // Only the basename is used, below the installation containing the selected INI.
                    var pp = new FileInfo(file).Directory!;
                    var ac = pp.Parent?.Parent?.Parent;
                    var leaf = Path.GetFileName(table);
                    if (ac == null || !pp.FullName.Equals(Path.Combine(ac.FullName,"system","cfg","ppfilters"),StringComparison.OrdinalIgnoreCase) ||
                        leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                        Path.GetExtension(leaf).ToLowerInvariant() is not (".png" or ".cube"))
                        throw new IOException("Select a filter in AC's system/cfg/ppfilters or load the table manually.");
                    var path = Path.Combine(ac.FullName,"extension","textures","color_grading",leaf);
                    if (SafeFiles.CrossesReparsePoint(path,ac.FullName) || !File.Exists(path)) throw new IOException("Table missing or linked.");
                    lut = FilterGrade.ImportTable(path,quality);
                }
                fields.Remove("EXT_COLOR_GRADING.FILE");
                mapped.Add("EXT_COLOR_GRADING.FILE");
                tableReport = $"Embedded {quality}³ colour table.\n";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
            { tableReport = $"Skipped colour table. {ex.Message}\n"; }
        }
        // Extended filters often rely on a script to adjust an HDR meter. On a
        // display-encoded scene, a target of 1.0 can turn the entire road white.
        // Compress the target response and keep a small, editable exposure range.
        var enhanced = auto && (size != null || extended || lut != null);
        var target = auto ? Math.Max(.001,Get("AUTO_EXPOSURE.TARGET",.28)) : .28;
        // A graded HDR preset has already shaped its highlights. Leave headroom
        // for the table and keep glare off ordinary sunlit road surfaces.
        var graded = enhanced && lut != null;
        if (enhanced)
        {
            min = Math.Clamp(min,-80,45);
            max = Math.Clamp(max,-80,45);
        }
        var look = new FilterLook(
            Brightness: Limit((Get("COLOR.BRIGHTNESS",1)-1)*200,-100,100),
            Contrast: Limit(contrast*100,0,200), Saturation: Limit(saturation*100,0,200),
            Gamma: Limit(100+(gamma-1)*(graded ? 10 : 30),60,150), Operator: op, Bleach: op == 0 ? 0 : 18,
            White: Limit(100+factor*1.5,90,115),
            Kelvin: Limit(6500 * temperature/Math.Max(1,white),2000,12000),
            Hue: Limit(Get("COLOR.HUE",0),-180,180), Sepia: Limit(sepia*100,0,100),
            Vignette: Limit(Get("VIGNETTING.STRENGTH",0)*100,0,100),
            Bloom: Limit(bloom*(graded ? 6 : 10),0,55), Halo: Limit(bloom*(graded ? 4 : 7),0,42),
            Star: Limit(star*(graded ? 5.5 : 8),0,48),
            StarBlades: glow ? Limit(Get("GLARE.SHAPE_STAR_STREAKS_NUMBER",6),2,8) : 6,
            StarLength: glow ? Limit(Get("GLARE.SHAPE_STAR_LENGTH",.25)*160,0,100) : 40,
            Glare: glow && Get("GLARE.ANAMORPHIC",0)>0 ? Limit(luminosity*(graded ? 8 : 12),0,40) : 0,
            Ghost: ghost ? Limit(Get("GLARE.SHAPE_GHOST_LUMINANCE",.1)*60*luminosity,0,38) : 0,
            Ring: rays ? Limit(Get("GODRAYS.DIFFRACTION_RING",0)*40,0,22) : 0,
            Rays: Limit(Math.Sqrt(glare)*300,0,65), SunGlow: Limit(Math.Sqrt(glare)*220,0,55),
            RayLength: rays ? Limit(Get("GODRAYS.LENGTH",11)*4,0,100) : 45,
            RayFalloff: rays ? Limit(Get("GODRAYS.ANGLE_ATTENUATION",5)*10,0,100) : 50,
            Threshold: glow ? Limit(62 + 7*Math.Log2(1+Math.Max(0,Get("GLARE.THRESHOLD",5))),graded ? 78 : 50,96) : 80,
            Spread: glow ? Limit(Get("GLARE.BLOOM_GAUSSIAN_RADIUS_SCALE",1)*100,25,300) : 100,
            Auto: auto, Target: enhanced ? Limit(32+2*Math.Log2(target/.28),27,35) : Limit(42*Math.Sqrt(target/.28),20,65),
            Bias: graded ? -30 : auto ? 0 : Limit(100*Math.Log2(Math.Max(.01,Get("TONEMAPPING.EXPOSURE",.28))/.28),-150,150),
            Centre: auto ? 36 : 0, Protect: auto ? 65 : 0, MinEV: Math.Min(min,max), MaxEV: Math.Max(min,max),
            Speed: Limit(brighten*100/(1+delay*2),10,500), Darken: auto ? Limit(darken*100/(1+delay*2),10,500) : 0,
            LutMix: lut == null ? 100 : Limit(Get("EXT_COLOR_GRADING.STRENGTH",1,false)*100,0,100),
            MeterWidth: auto ? Limit(size?.X*100 ?? Get("AUTO_EXPOSURE.METERING_WIDTH",100,false),10,100) : 100,
            MeterHeight: auto ? Limit(size?.Y*100 ?? Get("AUTO_EXPOSURE.METERING_HEIGHT",100,false),10,100) : 100,
            MeterX: auto ? Limit(offset?.X*100 ?? Get("AUTO_EXPOSURE.METERING_OFFSET_X",0),-50,50) : 0,
            MeterY: auto ? Limit(offset?.Y*100 ?? Get("AUTO_EXPOSURE.METERING_OFFSET_Y",0),-50,50) : 0)
        {
            FilmicContrast = Limit(Get("EXT_HDR.FILMIC_CONTRAST",0)*100,0,100),
            Histogram = size != null || extended ? 1 : 0,
            Softness = glow ? Limit(Get("GLARE.STAR_SOFTNESS",0)*100,0,100) : 0,
            Rotation = glow ? Limit(Get("GLARE.SHAPE_STAR_INCLINATION_ANGLE",0)*180/Math.PI,-180,180) : 0,
            Dispersion = glow ? Limit(Get("GLARE.SHAPE_STAR_DISPERSION",0)*100,0,100) : 0,
            Diffusion = glow ? Limit(Get("GLARE.SHAPE_BLOOM_DISPERSION",0)*100,0,100) : 0
        };
        if (mapped.Count + estimated.Count == 0) throw new IOException("This file has no supported AC post-processing settings.");
        var name = "AC · " + Path.GetFileNameWithoutExtension(file);
        var preset = new FilterPreset(Guid.NewGuid().ToString("N"), name[..Math.Min(name.Length,64)].Trim(), look, look, Lut:lut);
        preset.Validate();
        static string Names(IEnumerable<string> keys) => string.Join(", ", keys.DefaultIfEmpty("none"));
        var ignored = Names(fields.Keys.Order(StringComparer.Ordinal));
        var report = $"Create {preset.Name} with matching Day and Night settings?\n\n" +
            $"Mapped within slider limits\n{Names(mapped)}\n\nEstimated for rFactor\n{Names(estimated)}\n\n" +
            (auto && (low <= 0 || high <= 0) ? "Zero or negative exposure bounds use the launcher defaults.\n\n" : "") +
            (enhanced ? $"Adapted HDR metering for rFactor. Target {look.Target}%, range {look.MinEV/100.0:F2} to {look.MaxEV/100.0:F2} EV, bias {look.Bias/100.0:F2} EV.\n\n" : "") +
            $"Skipped {fields.Count} settings\n{ignored}\n\n" +
            tableReport + "The curve and lighting are approximations for a display-encoded scene. Sun effects use rFactor's own sky. Scripts and unsupported assets are skipped. Vignette, ghosts, rings and dirt apply only on desktop.";
        return (preset, report);
    }
}
