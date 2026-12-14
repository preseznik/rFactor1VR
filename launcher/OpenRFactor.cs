using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RFactor1VR;

// Independent of SessionRequest: rfpc owns the profiles, virtual mod filesystem and renderer.
// Never stage Classic DLLs, change the original PLR or synthesize an RFM here.
internal sealed record OpenDrive(string Mode = "menu", string Profile = "", string Series = "", string Car = "", string Track = "",
    bool Loose = true, int Minutes = 840, int Weather = 0, int Scale = 1, int Opponents = 9, int Laps = 5,
    int Width = 0, int Height = 0, bool VSync = true, int Samples = 0, bool Shadows = true, bool Ambient = true,
    bool Wet = true, string Filter = "", int Exposure = 0, bool Fullscreen = true, int EyeScale = 100,
    int DesktopMirrors = 1, int VrMirrors = 2, bool VrHud = true, int HudWidth = 160, int HudDistance = 130, int HudHeight = -8,
    string? VrFilter = null, bool Apps = true, int AppsEdge = 0, string TrackMount = "", DepthSettings? DesktopMaterials = null, DepthSettings? VrMaterials = null,
    NeuralSettings? Neural = null, bool DirectNeural = false, string[]? DisabledMods = null, bool FrameTrace = false,
    bool MirrorControls = false, string? Runtime = null, ChaseCameraSettings? ChaseCamera = null, RaceSettings? Rules = null,
    string? Adapter = null, int? NearCm = null, int? RecenterKey = null, int? RecenterModifiers = null,
    DrivingBinding? RecenterButton = null, bool? Comfort = null, bool? MirrorLeftEye = null,
    SteeringSettings? Steering = null, bool UseSteering = false,
    int? PadRumble = null, int? PadEngine = null, int? PadBraking = null, bool LiveFilters = true,
    int Shader = 0, bool? Widescreen = null, bool? MultiView = null, string? Language = null, int Refresh = 0,
    bool FloatingApps = true);

internal sealed record OpenItem(string Id, string Label, string Metadata = "", string Preview = "", string Mount = "", string Team = "", string Classes = "", string Issue = "", string Archive = "")
{
    public override string ToString() => string.IsNullOrWhiteSpace(Label) ? Path.GetFileNameWithoutExtension(Id) : Label;
}

internal sealed record OpenSeries(OpenItem Item)
{
    internal string Archive { get; set; } = "";
    public List<OpenItem> Cars { get; } = [];
    public List<OpenItem> Tracks { get; } = [];
    public override string ToString() => Item.ToString();
}

internal sealed class OpenCatalog
{
    public List<string> Profiles { get; } = [];
    public List<OpenSeries> Series { get; } = [];

    internal OpenSeries? SeriesForCar(OpenSeries? current, OpenItem vehicle, OpenItem layout)
    {
        static bool Specific(OpenSeries group) => !group.Item.Id.Equals("ANY_DEV_ONLY.rfm",StringComparison.OrdinalIgnoreCase);
        // Two packages can expose the same virtual path. Keep both mounts intact.
        static bool Same(OpenItem a, OpenItem b) => a.Id.Equals(b.Id,StringComparison.OrdinalIgnoreCase) &&
            a.Mount.Equals(b.Mount,StringComparison.OrdinalIgnoreCase) && a.Archive.Equals(b.Archive,StringComparison.OrdinalIgnoreCase);
        bool HasCar(OpenSeries group) => group.Cars.Any(c => Same(c,vehicle) && c.Issue.Length == 0);
        if (current != null && Specific(current) && HasCar(current)) return null;
        var matches = Series.Where(s => Specific(s) && HasCar(s) &&
            s.Tracks.Any(t => Same(t,layout) && t.Issue.Length == 0)).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    // Replay headers contain basenames only. Never guess between different mounted vehicles.
    internal OpenItem? ReplayItem(string file, bool layout)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var matches = Series.SelectMany(s => layout ? s.Tracks : s.Cars)
            .Where(item => Path.GetFileNameWithoutExtension(item.Id).Equals(name, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(item => (item.Mount, item.Id)).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    // Reuse the same car and layout labels without substituting a different vehicle, mount or driver.
    internal void UseNames(string game, DriveContent source)
    {
        foreach (var layout in new[] { false, true })
        {
            var items = layout ? source.Tracks(DriveContent.QuickDrive, null) : source.Cars(DriveContent.QuickDrive);
            var names = items.DistinctBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(i => i.Path, i => i.Label, StringComparer.OrdinalIgnoreCase);
            foreach (var series in Series)
            {
                var entries = layout ? series.Tracks : series.Cars;
                for (int i = 0; i < entries.Count; i++)
                {
                    var item = entries[i];
                    if (item.Mount.Length == 0 && names.TryGetValue(OpenRFactor.ContentKey(game, item.Id, layout), out var label))
                        entries[i] = item with { Label = label };
                }
            }
        }
    }

    internal IEnumerable<ContentProblem> Compare(string game, DriveContent original, bool loose)
    {
        var series = Series.Select(s => s.Item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hint = loose ? "Check enabled packages and series filters" : "Enable loose mods and read content again";
        foreach (var mod in original.ModRows.Where(m => !series.Contains(m.File)))
            yield return new(ContentSeverity.Warning, "Series", mod.Label, "Missing from Vulkan catalog. " + hint, mod.File);
        foreach (var layout in new[] { false, true })
        {
            var keys = Series.SelectMany(s => layout ? s.Tracks : s.Cars)
                .Select(i => OpenRFactor.ContentKey(game, i.Id, layout, i.Mount)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var items = layout ? original.Tracks(DriveContent.QuickDrive, null) : original.Cars(DriveContent.QuickDrive);
            foreach (var item in items.Where(i => !keys.Contains(i.Path)))
                yield return new(ContentSeverity.Warning, layout ? "Track" : "Car", item.Label,
                    "No matching path in Vulkan. " + hint, item.Path);
        }
    }

    internal static OpenCatalog Read(IEnumerable<string> lines)
    {
        var catalog = new OpenCatalog();
        OpenSeries? series = null;
        bool started = false, complete = false;
        foreach (var line in lines)
        {
            var parts = line.Split('\t');
            if (complete || (parts.Length != 3 && !(parts.Length is 6 or 7 or 9 or 10 && parts[0] is "C" or "T")) || parts[1].Length == 0 || !started && parts[0] != "V")
                throw new IOException("Invalid Open-rFactor catalog.");
            var item = new OpenItem(parts[1], parts[2], parts.ElementAtOrDefault(3) ?? "", parts.ElementAtOrDefault(4) ?? "", parts.ElementAtOrDefault(5) ?? "", parts.ElementAtOrDefault(6) ?? "",
                parts.ElementAtOrDefault(7) ?? "", parts.ElementAtOrDefault(8) ?? "", parts.ElementAtOrDefault(9) ?? "");
            switch (parts[0])
            {
                case "V" when !started && item.Id is "1" or "2": started = true; break;
                case "P": catalog.Profiles.Add(item.Id); break;
                case "S": catalog.Series.Add(series = new(item)); break;
                case "A" when series != null: series.Archive = item.Id; break;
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

internal sealed record OpenRFactor(string Game, string Engine, string? DataOverrideFor = null)
{
    internal const string Marker = "rFactor1VR OpenXR integration 13";
    internal const string RulesMarker = "rFactor1VR OpenXR integration 12";
    internal const string ChaseMarker = "rFactor1VR OpenXR integration 11";
    internal const string MirrorMarker = "rFactor1VR OpenXR integration 10";
    internal const string StereoReplayMarker = "rFactor1VR OpenXR integration 9";
    internal const string ParityMarker = "rFactor1VR OpenXR integration 8";
    internal const string NeuralMarker = "rFactor1VR OpenXR integration 7";
    internal const string WeatherMarker = "rFactor1VR OpenXR integration 6";
    internal const string DriveAppsMarker = "rFactor1VR OpenXR integration 5";
    internal const string FilterMarker = "rFactor1VR OpenXR integration 4";
    private const string HudMarker = "rFactor1VR OpenXR integration 3";
    internal const string StereoMarker = "rFactor1VR OpenXR integration 2";
    private const string DesktopMarker = "rFactor1VR desktop integration 1";
    internal static string ContentKey(string game, string path, bool track, string mount = "")
    {
        if (string.IsNullOrEmpty(path)) return "";
        var relative = Path.GetRelativePath(game, Path.GetFullPath(path, game)).Replace('/', '\\');
        if (track) relative = Path.ChangeExtension(relative, ".SCN");
        return ((mount.Length == 0 ? "" : mount + "\\") + relative).ToUpperInvariant();
    }

    private string Cache(bool loose) => Path.Combine(Folder, loose ? "catalog-loose.tsv" : "catalog-mods.tsv");
    internal OpenCatalog? CachedCatalog(bool loose)
    {
        try { return OpenCatalog.Read(File.ReadLines(Cache(loose))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal string Loader => Path.Combine(Path.GetDirectoryName(Engine)!, "openxr_loader.dll");
    internal string Folder => Path.Combine(Installations.DataFolder(Game), "open-rfactor");
    internal string Run => Path.Combine(Folder, "run");
    internal string DataPath(string key, string fallback, string suffix = "")
    {
        var config = Path.Combine(Game, "Config.ini");
        var rel = File.Exists(config) ? GameTextFile.Load(config).Get(key) : null;
        if (string.IsNullOrWhiteSpace(rel)) rel = fallback;
        var path = Path.GetFullPath(Path.Combine(rel, suffix), Run);
        return path.StartsWith(Path.TrimEndingDirectorySeparator(Run) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? path : Path.Combine(Run, fallback, suffix);
    }
    internal ResultsLibrary Results()
    {
        var folder = DataPath("LogDir", @"UserData\LOG", "Results");
        var library = ResultsLibrary.Load(folder);
        var original = Path.Combine(Game,Path.GetRelativePath(Run,folder));
        // The native first-start migration copies the original UserData tree. Older
        // native results share Classic's XML format. Exclude byte-identical imports.
        bool FromPort(ResultFile result)
        {
            if (string.IsNullOrWhiteSpace(result.PlayerFile)) return false;
            if (result.OpenRFactorResult) return true;
            var other = Path.Combine(original,Path.GetFileName(result.Path));
            if (!File.Exists(other) || new FileInfo(other).Length != new FileInfo(result.Path).Length) return true;
            using var seed = File.OpenRead(other);
            using var copy = File.OpenRead(result.Path);
            return !System.Security.Cryptography.SHA256.HashData(seed).AsSpan()
                .SequenceEqual(System.Security.Cryptography.SHA256.HashData(copy));
        }
        return new ResultsLibrary(library.Files.Where(FromPort).ToList(),library.Unreadable);
    }

    internal string[] DisabledPackages(OpenDrive drive)
    {
        if(drive.DisabledMods!=null) return drive.DisabledMods;
        var ini=Path.Combine(Path.GetDirectoryName(Engine)!,"rfpc.ini");
        return File.Exists(ini) ? (GameTextFile.Load(ini).Get("DisabledMods")??"").Split('|',
            StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries) : [];
    }
    internal void ForgetCatalog()
    {
        if (!Directory.Exists(Folder)) return;
        File.Delete(Cache(false));
        File.Delete(Cache(true));
    }
    internal string ModFolder => Path.Combine(Game, "Mods");
    internal static bool PackageExtension(string file) => Path.GetExtension(file).ToLowerInvariant() is ".zip" or ".7z";
    internal void AddPackage(string file)
    {
        if (!PackageExtension(file)) throw new IOException("Choose a ZIP or 7z mod archive.");
        Directory.CreateDirectory(ModFolder);
        var destination = Path.Combine(ModFolder, Path.GetFileName(file));
        var temp = Path.Combine(ModFolder, Guid.NewGuid().ToString("N") + ".tmp");
        try { File.Copy(file,temp); File.Move(temp,destination,false); }
        finally { File.Delete(temp); }
    }
    private string Settings => Path.Combine(Folder, "drive.json");
    private static string Last => Path.Combine(LauncherSettings.DataDirectory, "open-rfactor.json");
    internal static OpenRFactor? Previous() => Read<OpenRFactor>(Last);
    internal static string? ValidData(string? game) =>
        !string.IsNullOrWhiteSpace(game) && Path.IsPathFullyQualified(game) &&
        File.Exists(Path.Combine(game, "UIData", "UI.OSC")) && Directory.Exists(Path.Combine(game, "GameData")) ? game : null;

    // A data-only install has its own Quick Drive root, even if Steam finds a second copy.
    internal static string? DataOnlyHome => Installations.LauncherParent is { } folder &&
        !File.Exists(Path.Combine(folder, Installations.GameExe)) ? ValidData(folder) : null;

    // Only an explicit choice for this Direct3D installation takes priority over Quick Drive.
    internal static string GameFolder(string? selected, OpenRFactor? last)
    {
        var game = ValidData(selected) ?? ValidData(LauncherSettings.Load().SelectedInstall);
        if (game != null && !string.Equals(last?.DataOverrideFor, game, StringComparison.OrdinalIgnoreCase)) return game;
        return ValidData(last?.Game) ?? game ?? ValidData(Installations.FindSteam()) ?? "";
    }

    internal bool HasSavedDrive => File.Exists(Settings);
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

    internal static string Bundled => Path.Combine(AppContext.BaseDirectory, "rfpc", "rfpc.exe");

    internal static string? Detect(string root, string? previous = null)
    {
        var bundled = Bundled;
        // A bundle from another launcher directory would silently disable automatic scanning.
        if (File.Exists(previous))
        {
            var dir = Path.GetDirectoryName(previous)!;
            if (!Path.GetFileName(dir).Equals("rfpc", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(Path.Combine(dir, "..", "rFactor1VR.exe")) || !File.Exists(bundled)) return previous;
        }
        if (File.Exists(bundled)) return bundled;
        if (root.Length == 0) return null;
        return new[] { Path.Combine(root, "rfpc", "rfpc.exe"), Path.Combine(root, "rfpc.exe") }.FirstOrDefault(File.Exists);
    }

    internal bool CheckEngine() => CheckEngine(out _);

    internal bool CheckEngine(out bool supportsVr) => CheckEngine(out supportsVr, out _);

    internal bool CheckEngine(out bool supportsVr, out bool supportsHud)
    {
        return CheckEngine(out supportsVr, out supportsHud, out _);
    }

    internal bool CheckEngine(out bool supportsVr, out bool supportsHud, out bool live)
    {
        return CheckEngine(out supportsVr, out supportsHud, out live, out _);
    }

    internal bool CheckEngine(out bool supportsVr, out bool supportsHud, out bool live, out bool driveApps)
        => CheckEngine(out supportsVr, out supportsHud, out live, out driveApps, out _);

    internal bool CheckEngine(out bool supportsVr, out bool supportsHud, out bool live, out bool driveApps, out bool weatherApp)
        => CheckEngine(out supportsVr, out supportsHud, out live, out driveApps, out weatherApp, out _);

    internal bool CheckEngine(out bool supportsVr, out bool supportsHud, out bool live, out bool driveApps, out bool weatherApp, out bool neuralBuild)
        => CheckEngine(out supportsVr, out supportsHud, out live, out driveApps, out weatherApp, out neuralBuild, out _);

    internal bool CheckEngine(out bool supportsVr, out bool supportsHud, out bool live, out bool driveApps, out bool weatherApp, out bool neuralBuild, out bool parityBuild)
        => CheckEngine(out supportsVr, out supportsHud, out live, out driveApps, out weatherApp, out neuralBuild, out parityBuild, out _);

    internal bool CheckEngine(out bool supportsVr, out bool supportsHud, out bool live, out bool driveApps, out bool weatherApp, out bool neuralBuild, out bool parityBuild, out bool stereoReplay)
        => CheckEngine(out supportsVr, out supportsHud, out live, out driveApps, out weatherApp, out neuralBuild, out parityBuild, out stereoReplay, out _, out _);

    internal bool CheckEngine(out bool supportsVr, out bool supportsHud, out bool live, out bool driveApps, out bool weatherApp, out bool neuralBuild, out bool parityBuild, out bool stereoReplay, out bool mirrorControls, out bool chase)
        => CheckEngine(out supportsVr, out supportsHud, out live, out driveApps, out weatherApp, out neuralBuild, out parityBuild, out stereoReplay, out mirrorControls, out chase, out _);

    internal bool CheckEngine(out bool supportsVr, out bool supportsHud, out bool live, out bool driveApps, out bool weatherApp, out bool neuralBuild, out bool parityBuild, out bool stereoReplay, out bool mirrorControls, out bool chase, out bool rules)
        => CheckEngine(out supportsVr, out supportsHud, out live, out driveApps, out weatherApp, out neuralBuild, out parityBuild,
            out stereoReplay, out mirrorControls, out chase, out rules, out _);

    internal bool CheckEngine(out bool supportsVr, out bool supportsHud, out bool live, out bool driveApps, out bool weatherApp, out bool neuralBuild, out bool parityBuild, out bool stereoReplay, out bool mirrorControls, out bool chase, out bool rules, out bool extended)
    {
        extended = rules = chase = mirrorControls = stereoReplay = parityBuild = neuralBuild = weatherApp = driveApps = live = supportsVr = supportsHud = false;
        if (ValidData(Game) == null)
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
        var rulesKey = Encoding.ASCII.GetBytes(RulesMarker);
        var chaseKey = Encoding.ASCII.GetBytes(ChaseMarker);
        var mirrorKey = Encoding.ASCII.GetBytes(MirrorMarker);
        var replayKey = Encoding.ASCII.GetBytes(StereoReplayMarker);
        var parityKey = Encoding.ASCII.GetBytes(ParityMarker);
        var neuralKey = Encoding.ASCII.GetBytes(NeuralMarker);
        var weatherKey = Encoding.ASCII.GetBytes(WeatherMarker);
        var driveAppsKey = Encoding.ASCII.GetBytes(DriveAppsMarker);
        var filtersKey = Encoding.ASCII.GetBytes(FilterMarker);
        var hudKey = Encoding.ASCII.GetBytes(HudMarker);
        var legacy = Encoding.ASCII.GetBytes(DesktopMarker);
        var stereo = Encoding.ASCII.GetBytes(StereoMarker);
        var buffer = new byte[65536];
        int used = 0, count;
        while ((count = file.Read(buffer, used, buffer.Length - used)) > 0)
        {
            var bytes = buffer.AsSpan(0, used + count);
            extended = bytes.IndexOf(key) >= 0;
            rules = extended || bytes.IndexOf(rulesKey) >= 0;
            chase = rules || bytes.IndexOf(chaseKey) >= 0;
            mirrorControls = chase || bytes.IndexOf(mirrorKey) >= 0;
            stereoReplay = mirrorControls || bytes.IndexOf(replayKey) >= 0;
            parityBuild = stereoReplay || bytes.IndexOf(parityKey) >= 0;
            neuralBuild = parityBuild || bytes.IndexOf(neuralKey) >= 0;
            weatherApp = neuralBuild || bytes.IndexOf(weatherKey) >= 0;
            driveApps = weatherApp || bytes.IndexOf(driveAppsKey) >= 0;
            live = driveApps || bytes.IndexOf(filtersKey) >= 0;
            supportsHud = live || bytes.IndexOf(hudKey) >= 0;
            if (supportsHud || bytes.IndexOf(stereo) >= 0)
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

    internal ProcessStartInfo Plan(OpenDrive drive, bool integrated, bool catalog = false, bool vr = false, bool hudBuild = true, bool driveApps = false, bool weatherApp = false, bool neuralBuild = false, bool parityBuild = false, string? replay = null, string? preview = null, bool mirrorBuild = false, bool chaseBuild = false, bool rulesBuild = false, Multiplayer? lobby = null)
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
        if (drive.Mode is not ("menu" or "practice" or "race" or "preview") || drive.Minutes is < 0 or > 1439 || drive.Weather is < 0 or > 4 ||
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
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("RF1VR_NEURAL", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        if (integrated && neuralBuild && !catalog && !vr && drive.Neural is { Live: true } neural)
        {
            var environment = new Dictionary<string, string>();
            NeuralRendering.Apply(neural with { Pipelined = parityBuild && neural.Pipelined }, false, environment);
            var surface = Path.Combine(Path.GetDirectoryName(environment["RF1VR_NEURAL_HELPER"])!, "rf1vr-neural-surface.dll");
            if (!File.Exists(surface)) throw new IOException("The Open-rFactor desktop neural surface is missing from the launcher renderer folder.");
            foreach (var (key, value) in environment.Where(e => e.Key.StartsWith("RF1VR_NEURAL", StringComparison.Ordinal)))
                start.Environment[key] = value;
            start.Environment["RF1VR_NEURAL_SURFACE"] = surface;
            start.Environment["RF1VR_NEURAL_LOG"] = Path.Combine(Run, "neural-helper.log");
            Arg("RF1VRNeural", 1);
            if(parityBuild && !neural.Pipelined && drive.DirectNeural) Arg("RF1VRNeuralDirect",1);
        }
        Arg("root", Game);
        Arg("run", Run);
        Toggle("Mods Folder Only", !drive.Loose);
        if(drive.DisabledMods!=null)
        {
            var names=string.Join("|",drive.DisabledMods);
            if(drive.DisabledMods.Any(n=>string.IsNullOrWhiteSpace(n) || n!=Path.GetFileName(n) || n.Contains('|') || n.Any(char.IsControl)) ||
               Encoding.UTF8.GetByteCount(names)>=512) throw new IOException("The disabled mod list exceeds the engine’s settings format.");
            start.ArgumentList.Add("--DisabledMods"); start.ArgumentList.Add(names);
        }
        if(parityBuild && !catalog && !vr && drive.FrameTrace) Arg("RF1VRFrameTrace",1);
        if (drive.Mode=="preview")
        {
            if(!parityBuild || catalog || vr || preview==null || !System.Text.RegularExpressions.Regex.IsMatch(preview,@"\Apreview-[a-f0-9]{32}\z"))
                throw new IOException("Choose a car in the integrated engine for a showroom preview.");
            Arg("RF1VRPreview",preview); Arg("RF1VRHidden",1);
        }
        if (replay != null)
        {
            if (catalog || !parityBuild || !replay.Equals(Path.GetFileName(replay), StringComparison.Ordinal) ||
                !Path.GetExtension(replay).Equals(".vcr", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a replay for the current integrated engine.");
            Arg("RF1VRReplay", replay);
            if (vr) Arg("RF1VRReplayStereo", 1);
        }
        if (lobby != null)
        {
            if (!integrated || !rulesBuild || catalog || replay != null || preview != null || drive.Profile.Length == 0)
                throw new IOException("Choose a profile and the current Open-rFactor build for multiplayer.");
            if (!Multiplayer.ValidName(lobby.PlayerName)) throw new IOException("Invalid player name. " + Multiplayer.NameHint);
            Arg("RF1VRPlayerName", lobby.PlayerName);
            if (lobby.CarFilter != null)
            {
                if (!Multiplayer.ValidFilter(lobby.CarFilter)) throw new IOException("Invalid multiplayer classes.");
                Arg("RF1VRClasses",lobby.CarFilter);
            }
            Toggle("Internet List", false);
            Toggle("Router Port", false);
            Toggle("Mod Downloads", false);
            Toggle("Mod Folders", false);
            if (lobby.Host)
            {
                Arg("RF1VRRoom", lobby.Room);
                Arg("RF1VRPlayers", lobby.Players);
                Arg("RF1VRPort", lobby.Port);
                Arg("RF1VRPractice", lobby.Practice);
                Arg("RF1VRQualify", lobby.Qualify);
                if (lobby.TrackDay) Arg("RF1VRTrackDay", 1);
            }
            else
            {
                Arg("RF1VRAddress", lobby.Endpoint);
                if (lobby.Assigned != null) Arg("RF1VRJoinCar",lobby.Assigned.Car);
                else if (lobby.JoinWithCar && drive.Car.Length > 0) Arg("RF1VRJoinCar", drive.Car);
            }
        }
        if (integrated) Arg("RF1VRSession", lobby != null ? (lobby.Host ? "host" : "join") : catalog ? "catalog" : replay != null ? "replay" : drive.Mode);
        if (catalog) { Arg("Headless", 1); return start; }
        if (chaseBuild && replay == null && preview == null)
        {
            var camera = new Dictionary<string, string>();
            (drive.ChaseCamera ?? new ChaseCameraSettings()).AddTo(camera);
            foreach (var (key, value) in camera) Arg(key, value);
        }
        if (rulesBuild && replay == null && preview == null)
        {
            if (drive.PadRumble is >= 0 and <= 400) Arg("RF1VRPadRumble", drive.PadRumble.Value);
            if (drive.PadEngine is >= 0 and <= 100) Arg("RF1VRPadEngine", drive.PadEngine.Value);
            if (drive.PadBraking is >= 0 and <= 100) Arg("RF1VRPadBraking", drive.PadBraking.Value);
        }
        if (rulesBuild && drive.UseSteering && drive.Steering is { } steering && replay == null && preview == null)
        {
            new DrivingControls { Steering = steering }.Validate();
            if (string.IsNullOrWhiteSpace(drive.Profile)) throw new IOException("Select a profile to override steering.");
            if (!drive.MirrorControls) Arg("RF1VRMirrorControls", 1);
            if (steering.PhysicalWheelRange is int physical) Arg("RF1VRPhysical", physical);
            if (steering.WheelRange is int range) Arg("RF1VRLock", range);
        }
        if (drive.MirrorControls && replay == null && preview == null)
        {
            if (!mirrorBuild) throw new IOException("Choose the current bundled engine to mirror Direct3D 9 controls.");
            if (string.IsNullOrWhiteSpace(drive.Profile)) throw new IOException("Select an Open-rFactor profile to mirror controls.");
            Arg("RF1VRMirrorControls", 1);
            // Match the original game's DirectInput ordering and combined trigger axis.
            Toggle("XInput Pads", false);
            Toggle("Controllers Keep Their Slots", false);
            Toggle("All Game Controllers", true);
            Toggle("Vita Pad Bindings", false);
        }
        if (rulesBuild && !vr && drive.Adapter is { Length: > 0 } gpu) Arg("RF1VRAdapter", gpu);
        if (integrated && hudBuild)
        {
            int mirrors = vr ? drive.VrMirrors : drive.DesktopMirrors;
            if (drive.Mode is "practice" or "race" && replay == null && preview == null && !catalog)
                mirrors = MirrorOverride(drive.Series, drive.Car, vr) ?? MirrorOverride(drive.Series, null, vr) ?? mirrors;
            Arg("RF1VRMirrors", mirrors);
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
            var runtime = drive.Runtime ?? OpenXrRuntimes.Default;
            if (!OpenXrRuntimes.Valid(runtime)) throw new IOException("Choose a supported VR runtime.");
            OpenXrRuntimes.Apply(start, runtime, x64: true);
            if (rulesBuild)
            {
                if (drive.Comfort == true) Arg("RF1VRComfort", 1);
                if (drive.MirrorLeftEye == true) Arg("RF1VRMirrorEye", 1);
                if (drive.NearCm is >= 1 and <= 10) Arg("RF1VRNearCm", drive.NearCm.Value);
                if (drive.RecenterKey is int key && drive.RecenterModifiers is int mods && RecenterShortcut.Valid(key, mods))
                {
                    Arg("RF1VRRecenter", key);
                    Arg("RF1VRModifiers", mods);
                }
            }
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
        if (drive.Refresh is < 0 or > 1000 || drive.Shader is < 0 or > 3) throw new IOException("Invalid display settings.");
        if (drive.Fullscreen && drive.Width > 0 && drive.Refresh > 0) Arg("Refresh", drive.Refresh);
        if (drive.Shader > 0) Arg("ShaderLevel", drive.Shader);
        if (drive.Widescreen != null) Arg("WidescreenUI", drive.Widescreen.Value ? 1 : 0);
        if (vr || preview != null || drive.MultiView != null) Arg("SubViews", !vr && preview == null && drive.MultiView == true ? 1 : 0);
        if (integrated && drive.Language is { Length: > 0 } language)
        {
            if (!(new VideoSettings(Language: language)).Valid || language.Length > 240)
                throw new IOException("Choose a language dictionary from the game folder.");
            Arg("RF1VRLanguage", language);
        }
        if (integrated && !string.IsNullOrEmpty(drive.Profile)) Arg("RF1VRProfile", drive.Profile);
        if (drive.Mode != "menu" && replay == null)
        {
            if (string.IsNullOrEmpty(drive.Profile)) throw new IOException("Create a profile in the main menu first.");
            Arg("RF1VRSeries", drive.Series);
            Arg("RF1VRCar", drive.Car);
            Arg("RF1VRTrack", drive.Track);
            var rules = rulesBuild ? drive.Rules : null;
            if (rules is { Valid: false }) throw new IOException("Invalid Open-rFactor race settings.");
            Arg("RF1VRTime", rules?.StartTime is < 0 and int special ? special : drive.Minutes);
            if (rules != null)
            {
                if (drive.Mode == "race")
                {
                    if (rules.RaceEnd is int end) Arg("RF1VRFinish", end);
                    if (rules.Minutes is int duration) Arg("RF1VRDuration", duration);
                    if (rules.AiStrength is int strength) Arg("RF1VRStrength", strength);
                    if (rules.Formation is int startType) Arg("RF1VRFormation", startType);
                    if (rules.Flags is int flags) Arg("RF1VRFlags", flags);
                }
                if (rules.Damage is int damage) Arg("RF1VRDamage", damage);
                if (rules.Failures is int failures) Arg("RF1VRFailures", failures);
                if (rules.Fuel is int fuel) Arg("RF1VRFuel", fuel);
                if (rules.Tires is int tires) Arg("RF1VRTires", tires);
            }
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
        if (integrated && driveApps) StageDriveApps(start, drive, vr, weatherApp, neuralBuild, parityBuild, lobby);
        return start;
    }

    // Same names and field order as rf_position_context in rf_drive_apps.h. The app
    // uses the original Windows game strings before catalog conversion to UTF-8.
    internal static string PositionFile(string series, string? car, bool headset)
    {
        string id = Path.GetFileName(series) + (car == null ? "" : "|" + car);
        ulong hash = 14695981039346656037UL;
        foreach (byte value in CodePages.Windows1252.GetBytes(id.Replace('\\', '/')))
        {
            int c = value is >= 65 and <= 90 ? value + 32 : value;
            hash = unchecked((hash ^ (ulong)c) * 1099511628211UL);
        }
        return $"placement-{(headset ? "vr" : "desktop")}-{(car == null ? "series" : "car")}-{hash:x16}.txt";
    }

    // Separate from the in-game RF1POS1 file so adjusting the seat never clears a mirror override.
    internal string MirrorPath(string series, string? car, bool vr) =>
        Path.ChangeExtension(Path.Combine(Run, PositionFile(series, car, vr)), ".mirrors");

    internal int? MirrorOverride(string series, string? car, bool vr)
    {
        var path = MirrorPath(series, car, vr);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length <= 16 && int.TryParse(File.ReadAllText(path), out int value) && value is >= -1 and <= 4) return value;
        throw new IOException("Invalid mirror override. Reset the placement on the VR page.");
    }

    private void StageDriveApps(ProcessStartInfo start, OpenDrive drive, bool vr, bool weatherApp, bool depthProfile, bool parityBuild, Multiplayer? lobby)
    {
        void Set(string option, int value)
        {
            var key = "--" + option;
            var index = start.ArgumentList.IndexOf(key);
            var text = value.ToString(CultureInfo.InvariantCulture);
            if (index >= 0) start.ArgumentList[index + 1] = text;
            else { start.ArgumentList.Add(key); start.ArgumentList.Add(text); }
        }
        var preset = drive.Mode != "menu" && drive.Car.Length != 0
            ? ModPresets.Resolve(ModPresets.Load(), drive.Series, ContentKey(Game, drive.Car, false)) : null;
        Set("RF1VRFloatingApps", drive.FloatingApps ? 1 : 0);
        Set("RF1VRSeatRight", preset?.SeatRight ?? 0);
        Set("RF1VRSeatUp", preset?.SeatUp ?? 0);
        Set("RF1VRSeatForward", preset?.SeatForward ?? 0);
        Set("RF1VRHudRight", preset?.HudRight ?? 0);
        Set("RF1VRHudHeight", -(preset?.HudDrop ?? (vr ? -drive.HudHeight : 8)));
        Set("RF1VRHudWidth", preset?.HudWidth ?? (vr ? drive.HudWidth : 160));
        Set("RF1VRHudDistance", preset?.HudDistance ?? (vr ? drive.HudDistance : 130));
        var video = LauncherSettings.Load().For(Game).Video;
        var effects = (vr ? drive.VrMaterials ?? video?.VrDepth : drive.DesktopMaterials ?? video?.DesktopDepth) ?? new();
        effects = effects.Normalized();
        if (lobby != null) effects = lobby.RaceSky(effects);
        if (parityBuild)
        {
            if (effects.EnhancedMaterials && effects.SceneHdr) {
                Set("RF1VRSceneLinear", 1);
                Set("RF1VRHdrBloom", effects.HdrBloom);
            }
            if (effects.EnhancedMaterials) Set("RF1VRSkyReflections", effects.SkyReflections);
            if (effects.SoftLighting) Set("RF1VRSoftDiffuse", 1);
            if (drive.Shadows && effects.DetailedShadows) {
                Set("~Dynamic Shadow Map Size", 8192);
                start.ArgumentList.Add("--~Dynamic Shadow Filter");
                start.ArgumentList.Add((0.85 + effects.ShadowSoftness * 0.015).ToString(CultureInfo.InvariantCulture));
            }
        }
        if (depthProfile && effects.Occlusion && drive.Ambient)
        {
            // Vulkan's radius is in metres. A direction has two sides and two rotations.
            void SetDecimal(string key, double value) {
                start.ArgumentList.Add("--" + key);
                start.ArgumentList.Add(value.ToString(CultureInfo.InvariantCulture));
            }
            SetDecimal("~Ambient Occlusion Radius", effects.RadiusCm / 100.0);
            SetDecimal("~Ambient Occlusion Strength", effects.Strength / 100.0);
            Set("RF1VRAORange", effects.Range);
            Set("RF1VRAOSteps", effects.Quality + 2);
        }
        if (depthProfile && effects.Haze) {
            Set("RF1VRHazeDensity", effects.Density);
            Set("RF1VRHazeStart", effects.Start);
            Set("RF1VRHazeDistance", effects.HalfDistance);
            Set("RF1VRHazeColour", effects.Colour);
        }
        if (weatherApp)
        {
            Set("RF1VRSkyMode", effects.Weather);
            Set("RF1VRSkyMinutes", effects.VisualTime);
            Set("RF1VRSkyCoverage", effects.CloudCoverage);
            Set("RF1VRSkyDensity", effects.CloudDensity);
            Set("RF1VRSkyAltitude", effects.CloudAltitude);
            Set("RF1VRSkyWind", effects.CloudWind);
            Set("RF1VRSkyQuality", effects.CloudQuality);
            Set("RF1VRSkyLayered", effects.LayeredSky ? 1 : 0);
            Set("RF1VRSkyScattering", effects.Scattering);
            Set("RF1VRSkyShadows", effects.CloudShadows);
        }
        int[] values = [effects.EnhancedMaterials ? 1 : 0, effects.Asphalt, effects.Paint, effects.Reflections,
            effects.Sunlight, effects.RoadGrain, effects.MetallicPaint, effects.SceneReflections, effects.WetRoad,
            effects.Headlights, effects.FollowHeadlights ? 0 : 1, effects.NightLighting, effects.Emissive];
        start.ArgumentList.Add("--RF1VRMaterials");
        start.ArgumentList.Add(string.Join(",", values));
    }

    internal void StageControls(string profile, bool vr, Action<string> report, bool mirror = true, SteeringSettings? steering = null)
    {
        var game = mirror ? DataOverrideFor ?? Game : Run;
        var source = mirror ? LauncherSettings.Load().For(game).Profile ?? profile : profile;
        if (string.IsNullOrWhiteSpace(source) || source is "." or ".." || source.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            DrivingControls.ControllerFilePath(game, source) is not { } path)
            throw new IOException(mirror ? "Save a Direct3D 9 profile with controller settings first, or turn off mirroring in Controls." : "Create the controller profile in Open-rFactor before overriding steering.");
        var file = GameTextFile.Load(path);
        if (DrivingControls.ProfileBindings(file).Count == 0) throw new IOException("The Direct3D 9 controller file has no bindings.");
        var controls = DrivingControls.Load();
        if (mirror && controls.AppliesTo(vr))
        {
            var notes = new List<string>();
            var devices = controls.Enabled && controls.Bindings.Any(b => b.Controller) ? DrivingInput.Connected() : [];
            foreach (var (key, value) in controls.ControllerKeys(devices, file, notes, ControllerCodes.Count))
                if (file.Get(key) != null) file.Set(key, value);
            foreach (var note in notes) report(note);
        }
        if (steering != null)
        {
            var overrides = new DrivingControls { Steering = steering, UseSteering = true };
            overrides.Validate();
            foreach (var (key, value) in overrides.ControllerKeys([], file, []))
                if (file.Get(key) != null) file.Set(key, value);
        }
        // Codes 1–192 match. For JOY4 and up the port uses type 2 and
        // the JOY1 element code with a thousands prefix for the slot.
        if (mirror) foreach (var (action, binding) in DrivingControls.ProfileBindings(file))
        {
            if (binding.Device != ControllerCodes.JoystickDevice || binding.Code < 193) continue;
            if (ControllerCodes.Joystick(binding.Code) is { Joy: >= 4 } input &&
                ControllerCodes.JoystickCode(1, input.Input) is int element && element < 193)
                file.Set("Control - " + action, ControllerCodes.Format(2, 1000 * input.Joy + element));
            else
            {
                file.Set("Control - " + action, ControllerCodes.Format(0, ControllerCodes.EmptyKey));
                report($"Open-rFactor cannot mirror {action} on {ControllerCodes.JoystickName(binding.Code)}.");
            }
        }
        SafeFiles.WriteAtomically(Path.Combine(Run, "rf1vr-mirror.ini"), file.ToBytes());
    }

    internal async Task<OpenCatalog?> Start(OpenDrive drive, bool catalog, Action<string> report, bool vr = false, string? replay = null, string? preview = null, Action<Process?>? session = null,
        Multiplayer? lobby = null, string password = "")
    {
        if (lobby != null)
        {
            lobby.Validate(password);
            Multiplayer.OpenIdentity(Engine,lobby.CarFilter != null);
            if (lobby.Round is { } round) drive = drive with { Series = round.Series, Car = round.Car, Track = round.Track, TrackMount = round.Mount };
            drive = lobby.Host ? drive with { Mode = "race", Rules = lobby.Rules, Laps = lobby.Rules.Laps!.Value,
                Opponents = lobby.Rules.Opponents!.Value, Minutes = lobby.Rules.StartTime!.Value, Weather = lobby.Weather, Scale = lobby.Scale }
                : drive with { Mode = "menu" };
        }
        var integrated = CheckEngine(out var supportsVr, out var hudBuild, out var live, out var driveApps, out var weatherApp, out var neuralBuild, out var parityBuild, out var stereoReplay, out var mirrorBuild, out var chaseBuild, out var rulesBuild, out var extended);
        if (vr && replay != null && !stereoReplay) throw new IOException("VR replays require the current Open-rFactor engine.");
        if (vr && !supportsVr) throw new IOException("Choose the OpenXR build of rfpc.exe with its 64-bit openxr_loader.dll.");
        var runtime = drive.Runtime ?? OpenXrRuntimes.Default;
        if (vr && OpenXrRuntimes.Problem(runtime, x64: true) is { } problem) throw new IOException(problem);
        var scene = new Dictionary<string,string>();
        if (drive.Mode != "menu" && drive.Track.Length != 0) scene["Scene File"] = ContentKey(Game, drive.Track, true, drive.TrackMount);
        var video = FilterSaves.ForTrack(new VideoSettings(DesktopFilter: drive.Filter, VrFilter: drive.VrFilter ?? drive.Filter), Game, scene, vr);
        var selected = vr ? video.VrFilter : video.DesktopFilter;
        var start = Plan(drive with { Filter = live ? "" : selected }, integrated, catalog, vr, hudBuild, driveApps, weatherApp, neuralBuild, parityBuild, replay, preview, mirrorBuild, chaseBuild, rulesBuild, lobby);
        if (lobby != null) start.Environment[Multiplayer.Secret] = password;
        Directory.CreateDirectory(Run);
        if (File.Exists(Path.Combine(Run, "autotest.txt"))) throw new IOException("Remove autotest.txt from the Open-rFactor data folder first.");
        using var guard = new FileStream(Path.Combine(Folder, "session.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var steering = rulesBuild && drive.UseSteering ? drive.Steering : null;
        if ((drive.MirrorControls || steering != null) && !catalog && replay == null && preview == null)
            StageControls(drive.Profile, vr, report, drive.MirrorControls, steering);
        var result = Path.Combine(Run, catalog ? "rf1vr-catalog.tsv" : "rf1vr-status.txt");
        File.Delete(result);
        var snapshot = new List<FilterPreset>();
        var request = new SessionRequest(Game, drive.Profile, vr, scene);
        if (live && !catalog && (selected.Length != 0 || drive.Apps || drive.LiveFilters))
        {
            request = request with { Filter = selected.Length == 0 ? Filters.BuiltIns[0] : Filters.Load(selected) };
            var warnings = new List<string>();
            var env = new Dictionary<string,string?>();
            await Task.Run(() => LiveFilters.Stage(request, Run, env, _ => { }, warnings, snapshot, vulkan: true));
            if (!env.ContainsKey(LiveFilters.Flag)) throw new IOException(string.Join(" ", warnings));
            foreach (var (key, value) in new[] {
                ("RF1VRFilters", selected.Length == 0 ? -1 : selected == Filters.Original ? 0 : 1),
                ("RF1VRLiveKeys", drive.LiveFilters ? 1 : 0),
                ("RF1VRApps", drive.Apps ? 1 + Math.Clamp(drive.AppsEdge,0,3) : 0),
                ("RF1VRBias", drive.Exposure) })
            {
                start.ArgumentList.Add("--" + key);
                start.ArgumentList.Add(value.ToString(CultureInfo.InvariantCulture));
            }
            File.Delete(Path.Combine(Run, "filter-save.txt"));
            File.Delete(Path.Combine(Run, "filter-ack.txt"));
        }
        DrivingBinding?[]? wheel = null;
        if (extended && drive.Apps && !catalog && preview == null)
        {
            var settings = LauncherSettings.Load();
            var keys = PanelKeys.Parse(settings.SeatPanelKeys).Select(k => k == 0 ? 0 : ControllerCodes.KeyFromVirtualKey(k) ?? 0);
            start.ArgumentList.Add("--RF1VRPanelKeys");
            start.ArgumentList.Add(string.Join(",", keys));
            start.ArgumentList.Add("--RF1VRPanelPad");
            start.ArgumentList.Add(PanelPad.RendererValue(settings.SeatPanelPad));
            var buttons = PanelWheel.Parse(settings.SeatPanelWheel);
            if (buttons.Any(b => b != null))
            {
                File.Delete(Path.Combine(Run, PanelWheel.StateFile));
                wheel = buttons;
                start.ArgumentList.Add("--RF1VRPanelWheel");
                start.ArgumentList.Add("1");
            }
        }
        using var panelWheel = wheel == null ? null : PanelWheel.Watch(Run, wheel, _ => { });
        using var saves = live && !catalog && drive.Apps ? new FilterSaves(request, Run, snapshot, _ => { }) : null;
        if (vr)
        {
            IProgress<string> progress = new Progress<string>(report);
            await Task.Run(() => SteamVrStart.Ensure(runtime, progress.Report, progress.Report, x64: true));
        }
        using var recenter = vr && rulesBuild && drive.RecenterButton != null
            ? new EventWaitHandle(false, EventResetMode.AutoReset, DeviceRecenter.EventName(Environment.ProcessId)) : null;
        using var controller = recenter != null ? DeviceRecenter.Watch(drive.RecenterButton!, recenter, _ => { }) : null;
        if (recenter != null) start.Environment["RF1VR_RECENTER_EVENT"] = DeviceRecenter.EventName(Environment.ProcessId);
        using var process = Process.Start(start) ?? throw new IOException("Could not start Open-rFactor.");
        try
        {
            session?.Invoke(process);
            report(catalog ? "Reading Open-rFactor content…" : "Open-rFactor is running.");
            await process.WaitForExitAsync();
        }
        finally { session?.Invoke(null); }
        MultiplayerLog.Write(lobby?.Diagnostics == true,$"64-bit game stopped code={process.ExitCode}");
        if (!catalog && integrated && File.Exists(result) && File.ReadAllText(result) is { } error && error.StartsWith("Error:"))
            throw new IOException(lobby != null && Engine.Equals(Bundled, StringComparison.OrdinalIgnoreCase) &&
                error.Contains("Incompatible game versions", StringComparison.OrdinalIgnoreCase)
                ? "This server needs a different engine version. The bundled engine supports Open-rFactor 0.8.1 (protocol 24)."
                : error);
        if (process.ExitCode != 0) throw new IOException($"Open-rFactor exited with code 0x{process.ExitCode:X8}. See log.txt in its data folder.");
        if (!integrated) { report("Open-rFactor closed."); return null; }
        if (!File.Exists(result)) throw new IOException("Open-rFactor did not confirm startup. Close other copies and check log.txt.");
        if (catalog) {
            var parsed = OpenCatalog.Read(File.ReadLines(result));
            SafeFiles.WriteAtomically(Cache(drive.Loose), File.ReadAllText(result));
            return parsed;
        }
        var status = File.ReadAllText(result);
        var expected = lobby != null ? (lobby.Host ? "Hosting" : "Joined") : preview != null ? "Showroom preview" : replay != null ? "Playing replay" : drive.Mode == "menu" ? "Menu" : "Driving " + drive.Mode;
        if (status != expected) throw new IOException(status.StartsWith("Error:") ? status : "The requested session was not confirmed.");
        report("Open-rFactor closed. Last session · " + status);
        return null;
    }
}
