using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RFactor1VR;

// Independent of SessionRequest: rfpc owns the profiles, virtual mod filesystem and renderer.
// Never stage Classic DLLs, change the original PLR or synthesize an RFM here.
internal sealed record OpenDrive(string Mode = "menu", string Profile = "", string Series = "", string Car = "", string Track = "",
    bool Loose = false, int Minutes = 840, int Weather = 0, int Scale = 1, int Opponents = 9, int Laps = 5,
    int Width = 0, int Height = 0, bool VSync = true, int Samples = 0, bool Shadows = true, bool Ambient = true,
    bool Wet = true, string Filter = "", int Exposure = 0, bool Fullscreen = true, int EyeScale = 100,
    int DesktopMirrors = 1, int VrMirrors = 2, bool VrHud = true, int HudWidth = 160, int HudDistance = 130, int HudHeight = -8);

internal sealed record OpenItem(string Id, string Label)
{
    public override string ToString() => string.IsNullOrWhiteSpace(Label) ? Path.GetFileNameWithoutExtension(Id) : Label;
}

internal sealed record OpenSeries(OpenItem Item)
{
    public List<OpenItem> Cars { get; } = [];
    public List<OpenItem> Tracks { get; } = [];
    public override string ToString() => $"{Item}  ({Item.Id})";
}

internal sealed class OpenCatalog
{
    public List<string> Profiles { get; } = [];
    public List<OpenSeries> Series { get; } = [];

    internal static OpenCatalog Read(IEnumerable<string> lines)
    {
        var catalog = new OpenCatalog();
        OpenSeries? series = null;
        bool started = false, complete = false;
        foreach (var line in lines)
        {
            var parts = line.Split('\t');
            if (complete || parts.Length != 3 || parts[1].Length == 0 || !started && parts[0] != "V")
                throw new IOException("Invalid Open-rFactor catalog.");
            var item = new OpenItem(parts[1], parts[2]);
            switch (parts[0])
            {
                case "V" when !started && item.Id == "1": started = true; break;
                case "P": catalog.Profiles.Add(item.Id); break;
                case "S": catalog.Series.Add(series = new(item)); break;
                case "C" when series != null: series.Cars.Add(item); break;
                case "T" when series != null: series.Tracks.Add(item); break;
                case "E" when item.Id == "1": complete = true; break;
                default: throw new IOException("Unrecognised Open-rFactor catalog version or entry.");
            }
        }
        if (!complete) throw new IOException("Open-rFactor did not finish scanning content. Check log.txt in its data folder.");
        return catalog;
    }
}

internal sealed record OpenRFactor(string Game, string Engine)
{
    internal const string Marker = "rFactor1VR OpenXR integration 3";
    internal const string StereoMarker = "rFactor1VR OpenXR integration 2";
    private const string DesktopMarker = "rFactor1VR desktop integration 1";
    internal string Loader => Path.Combine(Path.GetDirectoryName(Engine)!, "openxr_loader.dll");
    internal string Folder => Path.Combine(Installations.DataFolder(Game), "open-rfactor");
    internal string Run => Path.Combine(Folder, "run");
    private string Settings => Path.Combine(Folder, "drive.json");
    private static string Last => Path.Combine(LauncherSettings.DataDirectory, "open-rfactor.json");
    internal static OpenRFactor? Previous() => Read<OpenRFactor>(Last);
    internal OpenDrive Load() => Read<OpenDrive>(Settings) ?? new();
    private static T? Read<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal void Save(OpenDrive drive)
    {
        SafeFiles.WriteAtomically(Settings, JsonSerializer.Serialize(drive));
        SafeFiles.WriteAtomically(Last, JsonSerializer.Serialize(this));
    }

    internal static string? Detect(string root) =>
        new[] { Path.Combine(AppContext.BaseDirectory, "rfpc", "rfpc.exe"), Path.Combine(root, "rfpc", "rfpc.exe"),
            Path.Combine(root, "rfpc.exe") }.FirstOrDefault(File.Exists);

    internal bool CheckEngine() => CheckEngine(out _);

    internal bool CheckEngine(out bool supportsVr) => CheckEngine(out supportsVr, out _);

    internal bool CheckEngine(out bool supportsVr, out bool supportsHud)
    {
        supportsVr = supportsHud = false;
        if (!Path.IsPathFullyQualified(Game) || !File.Exists(Path.Combine(Game, "UIData", "UI.OSC")) || !Directory.Exists(Path.Combine(Game, "GameData")))
            throw new IOException("Choose the rFactor data folder containing UIData\\UI.OSC and GameData.");
        if (!Path.IsPathFullyQualified(Engine) || !File.Exists(Engine) || !Path.GetFileName(Engine).Equals("rfpc.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose rfpc.exe in the Open-rFactor engine folder.");
        if (!File.Exists(Path.Combine(Path.GetDirectoryName(Engine)!, "glslang.dll")))
            throw new IOException("glslang.dll is missing beside rfpc.exe. Choose a complete engine build.");
        using var file = File.OpenRead(Engine);
        using var reader = new BinaryReader(file);
        if (file.Length < 64 || reader.ReadUInt16() != 0x5A4D) throw new IOException("Invalid rfpc.exe.");
        file.Position = 60;
        file.Position = reader.ReadUInt32();
        if (file.Position > file.Length - 6 || reader.ReadUInt32() != 0x4550 || reader.ReadUInt16() != 0x8664)
            throw new IOException("Open-rFactor needs a Windows x64 executable.");
        // Capability hint, not a trust check. Executables are only started by an explicit user action.
        file.Position = 0;
        var key = Encoding.ASCII.GetBytes(Marker);
        var legacy = Encoding.ASCII.GetBytes(DesktopMarker);
        var stereo = Encoding.ASCII.GetBytes(StereoMarker);
        var buffer = new byte[65536];
        int used = 0, count;
        while ((count = file.Read(buffer, used, buffer.Length - used)) > 0)
        {
            var bytes = buffer.AsSpan(0, used + count);
            if ((supportsHud = bytes.IndexOf(key) >= 0) || bytes.IndexOf(stereo) >= 0)
            {
                supportsVr = File.Exists(Loader);
                return true;
            }
            if (bytes.IndexOf(legacy) >= 0) return true;
            used = Math.Min(Math.Max(key.Length, legacy.Length) - 1, bytes.Length);
            bytes[^used..].CopyTo(buffer);
        }
        return false;
    }

    internal ProcessStartInfo Plan(OpenDrive drive, bool integrated, bool catalog = false, bool vr = false, bool hudBuild = true)
    {
        if (vr && (catalog || !integrated || drive.EyeScale is < 50 or > 150))
            throw new IOException("VR requires the OpenXR engine and a resolution of 50–150%.");
        if (drive.DesktopMirrors is < -1 or > 4 || drive.VrMirrors is < -1 or > 4 || drive.HudWidth is < 60 or > 220 ||
            drive.HudDistance is < 60 or > 250 || drive.HudHeight is < -60 or > 60)
            throw new IOException("Invalid Open-rFactor mirror mode or VR HUD placement.");
        if (!integrated && (catalog || drive.Mode != "menu"))
            throw new IOException("Quick Drive requires the rFactor1VR build of Open-rFactor. The standard engine supports Main menu.");
        if (!integrated && File.Exists(Path.Combine(Game, "OpenRFactor.install")))
            throw new IOException("This engine writes to installer-managed copies. Choose original rFactor data or the isolated rFactor1VR build.");
        if (drive.Mode is not ("menu" or "practice" or "race") || drive.Minutes is < 0 or > 1439 || drive.Weather is < 0 or > 4 ||
            drive.Scale is < 0 or > 60 || drive.Laps is < 1 or > 1500 || drive.Opponents is < 0 or > 103 ||
            drive.Samples is not (0 or 2 or 4) || drive.Exposure is < -200 or > 200 ||
            (drive.Width, drive.Height) is not ((0,0) or (>= 640 and <= 16384, >= 480 and <= 16384)))
            throw new IOException("Invalid Open-rFactor settings.");
        var start = new ProcessStartInfo(Engine) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Engine)! };
        void Arg(string key, object value)
        {
            var text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            if (string.IsNullOrEmpty(text) || text.StartsWith("--", StringComparison.Ordinal) || text.Any(char.IsControl) ||
                Encoding.UTF8.GetByteCount(text) >= 512) throw new IOException($"Invalid or missing {key} for Open-rFactor.");
            start.ArgumentList.Add("--" + key);
            start.ArgumentList.Add(text);
        }
        void Toggle(string key, bool on) => Arg("~" + key, on ? 1 : 0);
        Arg("root", Game);
        Arg("run", Run);
        Toggle("Mods Folder Only", !drive.Loose);
        if (integrated) Arg("RF1VRSession", catalog ? "catalog" : drive.Mode);
        if (catalog) { Arg("Headless", 1); return start; }
        if (integrated && hudBuild)
        {
            Arg("RF1VRMirrors", vr ? drive.VrMirrors : drive.DesktopMirrors);
            if (vr)
            {
                Arg("RF1VRHud", drive.VrHud ? 1 : 0);
                Arg("RF1VRHudWidth", drive.HudWidth);
                Arg("RF1VRHudDistance", drive.HudDistance);
                Arg("RF1VRHudHeight", drive.HudHeight);
            }
        }
        if (vr)
        {
            Arg("RF1VRXR", 1);
            Arg("Headless", 0);
            Arg("RF1VRResolution", drive.EyeScale);
            Arg("NoFocusPause", 1);
            Toggle("Drawn Cursor", true);
            drive = drive with { Width = 1280, Height = 720, Fullscreen = false, VSync = false };
        }
        else if (integrated) Arg("RF1VRXR", 0);
        if (drive.Width > 0) { Arg("Width", drive.Width); Arg("Height", drive.Height); }
        Arg("Fullscreen", drive.Fullscreen ? 1 : 0);
        Arg("ExclusiveFullscreen", drive.Fullscreen && drive.Width > 0 ? 1 : 0);
        Arg("VSync", drive.VSync ? 1 : 0);
        Arg("FSAA", drive.Samples);
        if (integrated && !string.IsNullOrEmpty(drive.Profile)) Arg("RF1VRProfile", drive.Profile);
        if (drive.Mode != "menu")
        {
            if (string.IsNullOrEmpty(drive.Profile)) throw new IOException("Create a profile in the main menu first.");
            Arg("RF1VRSeries", drive.Series);
            Arg("RF1VRCar", drive.Car);
            Arg("RF1VRTrack", drive.Track);
            Arg("RF1VRTime", drive.Minutes);
            Arg("RF1VRWeather", drive.Weather);
            Arg("RF1VRScale", drive.Scale);
            Arg("RF1VRLaps", drive.Laps);
            Arg("RF1VROpponents", drive.Opponents);
        }
        Toggle("Dynamic Shadows", drive.Shadows);
        Toggle("Ambient Occlusion", drive.Ambient);
        Toggle("Wet Track Look", drive.Wet);
        Toggle("Wet Reflections", drive.Wet);
        if (drive.Filter.Length > 0)
        {
            var preset = Filters.Load(drive.Filter);
            var look = drive.Minutes is >= 360 and < 1080 ? preset.Day : preset.Night;
            var enabled = preset.Id != Filters.Original;
            Toggle("Tone Mapping", enabled);
            Arg("~Tone Mapping Exposure", Math.Round(2.5 * Math.Pow(2, (look.Bias + drive.Exposure) / 100.0), 3));
            Toggle("Auto Exposure", look.Auto);
            Toggle("Bloom", look.Bloom > 0);
            Toggle("Glare", look.Glare > 0 || look.Star > 0);
            Toggle("Lens Flare", look.SunFlare > 0 || look.Ghost > 0 || look.Ring > 0);
            Toggle("Sun Shafts", look.Rays > 0);
            Toggle("Sky Grading", look.Atmosphere > 0 || look.Horizon > 0 || look.SunGlow > 0);
            Toggle("Sky Haze", look.HeightFog > 0 || look.Atmosphere > 0);
            Toggle("Grade Curve", look.Filmic > 0 || look.Operator != 0);
            Toggle("Grade Saturation", look.Vibrance > 0 || !integrated && look.Saturation > 100);
            if (integrated && enabled)
            {
                Arg("RF1VRSaturation", look.Saturation);
                Arg("RF1VRContrast", look.Contrast);
                Arg("RF1VRBrightness", look.Brightness);
                Arg("RF1VRGamma", look.Gamma);
                int Gain(int channel, double warmth) =>
                    (int)Math.Round((100 - look.Tint * (1 - channel / 255.0)) * (1 + warmth));
                Arg("RF1VRRed", Gain(look.Red, look.Temperature / 500.0));
                Arg("RF1VRGreen", Gain(look.Green, 0));
                Arg("RF1VRBlue", Gain(look.Blue, -look.Temperature / 500.0));
            }
        }
        return start;
    }

    internal async Task<OpenCatalog?> Start(OpenDrive drive, bool catalog, Action<string> report, bool vr = false)
    {
        var integrated = CheckEngine(out var supportsVr, out var hudBuild);
        if (vr && !supportsVr) throw new IOException("Choose the OpenXR build of rfpc.exe with its 64-bit openxr_loader.dll.");
        var start = Plan(drive, integrated, catalog, vr, hudBuild);
        Directory.CreateDirectory(Run);
        if (File.Exists(Path.Combine(Run, "autotest.txt"))) throw new IOException("Remove autotest.txt from the Open-rFactor data folder first.");
        using var guard = new FileStream(Path.Combine(Folder, "session.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var result = Path.Combine(Run, catalog ? "rf1vr-catalog.tsv" : "rf1vr-status.txt");
        File.Delete(result);
        using var process = Process.Start(start) ?? throw new IOException("Could not start Open-rFactor.");
        report(catalog ? "Reading Open-rFactor content…" : "Open-rFactor is running.");
        await process.WaitForExitAsync();
        if (!catalog && integrated && File.Exists(result) && File.ReadAllText(result) is { } error && error.StartsWith("Error:"))
            throw new IOException(error);
        if (process.ExitCode != 0) throw new IOException($"Open-rFactor exited with code 0x{process.ExitCode:X8}. See log.txt in its data folder.");
        if (!integrated) { report("Open-rFactor closed."); return null; }
        if (!File.Exists(result)) throw new IOException("Open-rFactor did not confirm startup. Close other copies and check log.txt.");
        if (catalog) return OpenCatalog.Read(File.ReadLines(result));
        var status = File.ReadAllText(result);
        var expected = drive.Mode == "menu" ? "Menu" : "Driving " + drive.Mode;
        if (status != expected) throw new IOException(status.StartsWith("Error:") ? status : "The requested session was not confirmed.");
        report("Open-rFactor closed. Last session · " + status);
        return null;
    }
}
