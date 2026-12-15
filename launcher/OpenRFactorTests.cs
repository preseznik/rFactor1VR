namespace RFactor1VR;

internal static class OpenRFactorTests
{
    internal static void Run(string output, Action<bool,string> check)
    {
        var folder = Path.Combine(output, "data", "rfpc test");
        var game = new OpenRFactor(folder, Path.Combine(folder, "rfpc", "rfpc.exe"));
        var drive = new OpenDrive("race", "Player", "My Series.rfm", "Team A/my car.veh", "Mills Long.gdb",
            Minutes: 1070, Weather: 2, Opponents: 4, Laps: 3, Filter: "cinematic", Exposure: 100);
        var args = game.Plan(drive, true).ArgumentList;
        string? Value(string key, IList<string>? options = null)
        {
            options ??= args;
            var index = options.IndexOf("--" + key);
            return index < 0 ? null : options[index + 1];
        }
        check(Value("root") == folder && Value("run") == game.Run && !game.Run.StartsWith(folder) &&
              Value("RF1VRSeries") == drive.Series && Value("RF1VRCar") == drive.Car && Value("RF1VRTrack") == drive.Track,
            "Open-rFactor data isolation and exact paths with spaces");
        check(Value("RF1VRTime") == "1070" && Value("RF1VRWeather") == "2" && Value("RF1VROpponents") == "4" &&
              Value("RF1VRLaps") == "3" && Value("~Mods Folder Only") == "0", "Open-rFactor races include loose mods by default");
        check(Value("~Tone Mapping Exposure") == "5" && Value("~Auto Exposure") == "1" && Value("~Bloom") == "1" &&
              Value("RF1VRSaturation") == "88" && Value("RF1VRContrast") == "108", "Open-rFactor native preset mapping");
        var appDrive = drive with { DesktopMaterials = new(EnhancedMaterials: true, Asphalt: 122, FollowHeadlights: true),
            VrMaterials = new(Paint: 35, Headlights: 40), HudWidth = 175, HudHeight = -13 };
        var desktopApps = game.Plan(appDrive, true, driveApps: true).ArgumentList;
        check(Value("RF1VRMaterials", desktopApps) == "1,100,65,65,65,0,0,0,0,0,0,0,0" && Value("RF1VRHudWidth", desktopApps) == "160",
            "Desktop driving apps start with the normalized desktop material profile");
        var vrApps = game.Plan(appDrive, true, vr: true, driveApps: true).ArgumentList;
        check(Value("RF1VRMaterials", vrApps) == "0,65,35,65,65,0,0,0,0,40,1,0,0" && Value("RF1VRHudWidth", vrApps) == "175" &&
              Value("RF1VRHudHeight", vrApps) == "-13" && vrApps.Count(v => v == "--RF1VRHudWidth") == 1,
            "VR driving apps start with the headset material profile and HUD placement");
        var skies = appDrive with { DesktopMaterials = new(Weather: 2, LayeredSky: true, Scattering: 42, CloudShadows: 35, VisualTime: 359),
            VrMaterials = new(Weather: 3, VisualTime: 1090) };
        var deskSky = game.Plan(skies, true, driveApps: true, weatherApp: true).ArgumentList;
        var vrSky = game.Plan(skies, true, vr: true, driveApps: true, weatherApp: true).ArgumentList;
        var sunset = game.Plan(skies with { VrMaterials = new(Weather:9, VisualTime:-2, CloudQuality:2,
            CloudCoverage:88, CloudDensity:75, CloudWind:0, CloudAltitude:120) },
            true, vr:true, driveApps:true, weatherApp:true).ArgumentList;
        check(Value("RF1VRSkyMode",sunset)=="9" && Value("RF1VRSkyMinutes",sunset)=="-2" &&
              Value("RF1VRSkyQuality",sunset)=="2" && Value("RF1VRSkyWind",sunset)=="0" &&
              Value("RF1VRSkyCoverage",sunset)=="88" && Value("RF1VRSkyDensity",sunset)=="75" &&
              Value("RF1VRSkyAltitude",sunset)=="120" && Value("RF1VRTime",sunset)=="1070",
              "Vulkan VR receives sunset controls without changing the race");
        var originalSky = game.Plan(appDrive with { DesktopMaterials = new(VisualTime: 141) },
            true, driveApps: true, weatherApp: true).ArgumentList;
        check(Value("RF1VRSkyMode", originalSky) == "0" && Value("RF1VRSkyMinutes", originalSky) == "141" &&
              Value("RF1VRTime", originalSky) == "1070" && Value("RF1VRWeather", originalSky) == "2",
            "Original keeps the race weather when overriding only the visual clock");
        check(Value("RF1VRSkyMode", deskSky) == "2" && Value("RF1VRSkyMinutes", deskSky) == "359" &&
              Value("RF1VRSkyLayered", deskSky) == "1" && Value("RF1VRSkyScattering", deskSky) == "42" &&
              Value("RF1VRSkyShadows", deskSky) == "35" && Value("RF1VRTime", deskSky) == "1070" &&
              Value("RF1VRWeather", deskSky) == "2", "Desktop sky overrides are independent of race weather and time");
        check(Value("RF1VRSkyMode", vrSky) == "3" && Value("RF1VRSkyMinutes", vrSky) == "1090" &&
              Value("RF1VRSkyMinutes", vrApps) == null, "Separate VR sky profile and integration 5 compatibility");
        var depthDrive = drive with { DesktopMaterials = new(Occlusion:true, Strength:65, RadiusCm:80, Range:35, Quality:2,
            Haze:true, Density:72, Start:55, HalfDistance:215, Colour:0x84baf0), VrMaterials = new() };
        var depthArgs = game.Plan(depthDrive,true,driveApps:true,neuralBuild:true).ArgumentList;
        check(Value("~Ambient Occlusion Strength",depthArgs) == "0.65" && Value("~Ambient Occlusion Radius",depthArgs) == "0.8" &&
              Value("RF1VRAORange",depthArgs) == "35" && Value("RF1VRAOSteps",depthArgs) == "4" &&
              Value("RF1VRHazeDistance",depthArgs) == "215" && Value("RF1VRHazeStart",depthArgs) == "55" &&
              Value("RF1VRHazeColour",depthArgs) == "8698608", "Native AO units, distance haze and quality");
        check(!game.Plan(depthDrive,true,driveApps:true).ArgumentList.Contains("--RF1VRHazeDensity") &&
              !game.Plan(depthDrive,true,vr:true,driveApps:true,neuralBuild:true).ArgumentList.Contains("--RF1VRAORange"),
              "Preserve older engine arguments and separate headset depth settings");
        var scan = game.Plan(drive, true, true).ArgumentList;
        check(scan.Contains("catalog") && scan.Contains("--Headless") && !scan.Contains("--RF1VRCar") &&
              Value("~Mods Folder Only",scan) == "0", "Open-rFactor scans loose mods by default");
        check(Value("~Mods Folder Only",game.Plan(drive with { Loose=false },true,true).ArgumentList) == "1",
            "Open-rFactor can still restrict scans to the Mods folder");
        var standard = game.Plan(new(), false);
        check(!standard.ArgumentList.Any(k => k.StartsWith("--RF1VR")), "Stock rfpc main menu does not require the bridge");
        void Reject(Action run, string label)
        {
            try { run(); check(false, label); } catch (IOException) { check(true, label); }
        }
        Reject(() => game.Plan(drive, false), "Standard rfpc cannot silently downgrade Quick Drive");
        Reject(() => game.Plan(drive with { Minutes = 1440 }, true), "Open-rFactor time bounds");
        Reject(() => game.Plan(drive with { Car = "--run" }, true), "Reject command-like mod paths");
        Reject(() => OpenCatalog.Read(["V\t1\tBridge", "S\tTest.rfm\tTest"]), "Reject interrupted scans");
        var catalog = OpenCatalog.Read(["V\t1\tBridge", "P\tJosé\tJosé", "S\tMy Series.rfm\tDemo", "C\t1.veh\tThévenin",
            "T\tMills_Long.gdb\tMills", "S\tNext.rfm\tNext", "T\tMills_Long_Rev.gdb\tMills", "E\t1\t"]);
        check(catalog.Profiles.Single() == "José" && catalog.Series[0].Cars.Single().Label == "Thévenin" &&
              catalog.Series[1].Cars.Count == 0 && catalog.Series[1].Tracks.Single().Id == "Mills_Long_Rev.gdb",
            "Open-rFactor series boundaries, accented labels and layout IDs");
        var mounted = OpenCatalog.Read(["V\t2\tBridge","S\tOne.rfm\tOne",
            "C\tteam/driver.veh\tDriver\tInfo\t\tOne.rfm\tTeam\tGT3 GT\t",
            "T\tMills.gdb\tMills\t\t\tOne.rfm\t\t\tNo matching AIW","E\t1\t"]);
        check(mounted.ReplayItem("DRIVER.VEH",false) is { Label:"Driver", Classes:"GT3 GT" } &&
              mounted.ReplayItem("Mills.scn",true)?.Issue == "No matching AIW",
            "Mounted metadata identifies replay scenes and setup classes without consulting Direct3D");
        mounted.Series[0].Cars.Add(new OpenItem("other/driver.veh","Other"));
        check(mounted.ReplayItem("driver.veh",false) == null, "Ambiguous basenames do not mislabel recordings");
        var display = drive with { Width=1920,Height=1080,Refresh=144,Shader=2,MultiView=true,Widescreen=false,Language="English.DIC" };
        var options2D = game.Plan(display,true).ArgumentList;
        var optionsVR = game.Plan(display,true,vr:true).ArgumentList;
        check(Value("Refresh",options2D)=="144" && Value("ShaderLevel",options2D)=="2" &&
              Value("SubViews",options2D)=="1" && Value("WidescreenUI",options2D)=="0" &&
              Value("RF1VRLanguage",options2D)=="English.DIC" && Value("SubViews",optionsVR)=="0" &&
              Value("Refresh",optionsVR)==null, "Vulkan desktop display options keep VR stereo independent");
        Reject(()=>game.Plan(display with { Language=@"..\outside.dic" },true), "Language selection is a filename only");
        Directory.CreateDirectory(game.Run);
        var seriesPath = game.MirrorPath(drive.Series,null,true);
        var carPath = game.MirrorPath(drive.Series,drive.Car,true);
        File.WriteAllText(seriesPath,"4");
        File.WriteAllText(carPath,"0");
        string? Mirrors(OpenDrive data, bool headset) => Value("RF1VRMirrors",game.Plan(data,true,vr:headset).ArgumentList);
        check(Mirrors(drive,true)=="0" && Mirrors(drive,false)=="1" && Mirrors(drive with { Car="Other.veh" },true)=="4",
            "Car mirror override wins over series without changing the desktop");
        File.Delete(carPath);
        check(Mirrors(drive,true)=="4", "Reset car mirrors falls back to the series");
        File.Delete(seriesPath);
        check(Mirrors(drive,true)=="2", "Reset series mirrors falls back to VR settings");
        File.WriteAllText(Path.Combine(game.Folder,"drive.json"), """{"Profile":"Player"}""");
        check(game.Load() is { Profile:"Player", Loose:true }, "Older settings without a loose mod preference include installed mods");
        game.Save(drive);
        check(game.Load() == drive && (game with { Game = folder + "2" }).Load() == new OpenDrive(), "Independent installation settings");
        var chase = drive with { Runtime = OpenXrRuntimes.Vdxr, ChaseCamera = new(125, 175, true, true, 15) };
        game.Save(chase);
        check(game.Load() == chase, "Open-rFactor saves its runtime and chase adjustments");
        var vrChase = game.Plan(chase, true, vr: true, chaseBuild: true);
        var flatChase = game.Plan(chase, true, chaseBuild: true);
        foreach (var options in new[] { vrChase.ArgumentList, flatChase.ArgumentList })
            check(Value("RF1VR_CHASE_MOUSE_SENS", options) == "125" && Value("RF1VR_CHASE_STICK_SENS", options) == "175" &&
                  Value("RF1VR_CHASE_HORIZONTAL", options) == "1" && Value("RF1VR_CHASE_INVERT_Y", options) == "1" &&
                  Value("RF1VR_CHASE_MAX_M", options) == "15", "Chase controls use the same normalized values in desktop and VR");
        const string chaseFlag = "--RF1VR_CHASE_MOUSE_SENS";
        check(!game.Plan(chase,true).ArgumentList.Contains(chaseFlag) &&
              !game.Plan(chase,true,catalog:true,chaseBuild:true).ArgumentList.Contains(chaseFlag) &&
              !game.Plan(chase,true,parityBuild:true,replay:"Example.Vcr",chaseBuild:true).ArgumentList.Contains(chaseFlag),
            "Chase controls leave older builds, scans and replay cameras alone");
        static string? RuntimeOverride(System.Diagnostics.ProcessStartInfo start) =>
            start.Environment.TryGetValue("XR_RUNTIME_JSON", out var path) ? path : null;
        var inherited = Environment.GetEnvironmentVariable("XR_RUNTIME_JSON");
        check(Path.GetFileName(vrChase.Environment["XR_RUNTIME_JSON"]) == "virtualdesktop-openxr.json" &&
              Path.GetFileName(OpenXrRuntimes.Manifest(OpenXrRuntimes.Vdxr)) == "virtualdesktop-openxr-32.json" &&
              RuntimeOverride(flatChase) == inherited &&
              RuntimeOverride(game.Plan(drive, true, vr: true)) == inherited,
            "Only explicit headset overrides replace the inherited manifest, with the correct architecture");
        if (OpenXrRuntimes.Manifest(OpenXrRuntimes.SteamVr, x64:true) is { } steam64)
        {
            var steam = game.Plan(chase with { Runtime = OpenXrRuntimes.SteamVr },true,vr:true,parityBuild:true,replay:"Example.Vcr");
            check(Path.GetFileName(steam64) == "steamxr_win64.json" && steam.Environment["XR_RUNTIME_JSON"] == steam64 &&
                  OpenXrRuntimes.SteamVrFolder(steam64) == Path.GetDirectoryName(steam64),
                "SteamVR playback selects the 64-bit manifest and identifies its startup folder");
        }
        Reject(() => game.Plan(drive with { Runtime = "unknown" },true,vr:true), "Reject unknown OpenXR choices");
        game.Save(drive);
        var xr = game.Plan(drive with { EyeScale = 85 }, true, vr: true).ArgumentList;
        string? XrValue(string key) => Value(key, xr);
        check(XrValue("RF1VRXR") == "1" && XrValue("RF1VRResolution") == "85" && XrValue("Fullscreen") == "0" &&
              XrValue("VSync") == "0" && Value("RF1VRXR") == "0" && !scan.Contains("--RF1VRXR"),
            "Only native VR requests headset initialization, with independent mirror settings");
        check(XrValue("RF1VRHudDistance") == "130" && XrValue("RF1VRHudWidth") == "160" && XrValue("RF1VRHudHeight") == "-8" &&
              XrValue("RF1VRHud") == "1" && XrValue("RF1VRMirrors") == "2" && Value("RF1VRMirrors") == "1" &&
              Value("RF1VRHud") == null && !scan.Contains("--RF1VRMirrors"), "Independent desktop mirrors, VR mirrors and HUD defaults");
        var hidden = game.Plan(drive with { VrHud = false, VrMirrors = 3, HudDistance = 185 }, true, vr: true).ArgumentList;
        check(hidden[hidden.IndexOf("--RF1VRHud") + 1] == "0" && hidden[hidden.IndexOf("--RF1VRMirrors") + 1] == "3" &&
              hidden[hidden.IndexOf("--RF1VRHudDistance") + 1] == "185", "Virtual mirrors can run with HUD hidden");
        Reject(() => game.Plan(drive with { VrMirrors = 5 }, true, vr: true), "Reject invalid mirror mode");
        Reject(() => game.Plan(drive with { HudDistance = 0 }, true, vr: true), "Reject invalid HUD placement");
        check(!game.Plan(drive, true, vr: true, hudBuild: false).ArgumentList.Contains("--RF1VRHud"), "Old stereo builds keep their original arguments");
        Reject(() => game.Plan(drive with { EyeScale = 151 }, true, vr: true), "Reject invalid headset scale");
        Reject(() => game.Plan(new(), false, vr: true), "Stock engine cannot silently launch in desktop mode for VR");

        // A PE header fixture only. Nothing under the synthetic installation is executed.
        Directory.CreateDirectory(Path.Combine(folder, "GameData"));
        Directory.CreateDirectory(Path.Combine(folder, "UIData"));
        File.WriteAllText(Path.Combine(folder, "UIData", "UI.OSC"), "");
        var other = Path.Combine(output, "data", "second install");
        Directory.CreateDirectory(Path.Combine(other, "GameData"));
        check(Program.InstallProblem(true,other) != null, "GameData alone is not an Open-rFactor installation");
        Directory.CreateDirectory(Path.Combine(other, "UIData"));
        check(Program.InstallProblem(true,other) != null, "Open-rFactor setup requires UIData/UI.OSC");
        File.WriteAllText(Path.Combine(other, "UIData", "UI.OSC"), "");
        check(Program.InstallProblem(true,other) == null && Installations.Problem(other) != null &&
              Updates.InstallFolder(other) == other, "Data-only installs support setup and updates but cannot launch Direct3D 9");
        File.WriteAllText(Path.Combine(other, "OpenRFactor.install"), "");
        check(Program.InstallProblem(true,other) == null && Program.InstallProblem(false,other) == null,
            "Setup and uninstall accept an existing Open-rFactor data copy");
        Reject(() => (game with { Game = other }).Plan(new(), false), "Stock engine cannot write directly into managed data");
        var journal = SessionJournal.PathFor(other);
        SafeFiles.WriteAtomically(journal, "{}");
        check(Program.InstallProblem(true,other) != null && Program.InstallProblem(false,other) != null,
            "A pending session blocks changes to a data-only installation");
        File.Delete(journal);
        File.WriteAllText(Path.Combine(other, Installations.GameExe), "unsupported");
        check(Program.InstallProblem(true,other) != null, "Existing rFactor.exe still requires a supported build");
        File.Delete(Path.Combine(other, Installations.GameExe));
        check(OpenRFactor.GameFolder(other, null) == other && OpenRFactor.GameFolder(other, game) == other,
            "Open-rFactor defaults to the current Direct3D installation even after a previous launch elsewhere");
        var overrideGame = game with { DataOverrideFor = other };
        overrideGame.Save(drive);
        check(OpenRFactor.GameFolder(other, OpenRFactor.Previous()) == folder &&
              OpenRFactor.GameFolder(other, overrideGame with { Game = Path.Combine(folder, "missing") }) == other &&
              OpenRFactor.GameFolder(other, overrideGame with { Game = "" }) == other,
            "An explicit Open-rFactor data choice survives a restart and falls back if moved or cleared");
        game.Save(drive);
        Directory.CreateDirectory(Path.GetDirectoryName(game.Engine)!);
        File.WriteAllText(Path.Combine(folder, "rfpc", "glslang.dll"), "");
        void Fixture(string marker)
        {
            using var file = new BinaryWriter(File.Create(game.Engine));
            file.Write((ushort)0x5A4D);
            file.Seek(60, SeekOrigin.Begin);
            file.Write(64);
            file.Write(0x4550);
            file.Write((ushort)0x8664);
            file.Seek(65531, SeekOrigin.Begin);
            file.Write(System.Text.Encoding.ASCII.GetBytes(marker));
        }
        Fixture("Stock engine");
        check(!game.CheckEngine(out var stockVr, out _, out var stockFilters) && !stockVr && !stockFilters,
            "Stock rfpc has no launcher VR or filter integration");
        Fixture("rFactor1VR desktop integration 1");
        check(game.CheckEngine(out var legacyVr) && !legacyVr, "Legacy desktop build remains available without VR");
        Fixture(OpenRFactor.StereoMarker);
        check(game.CheckEngine(out _, out var oldHud) && !oldHud, "Earlier OpenXR engine does not advertise HUD support");
        Fixture("rFactor1VR OpenXR integration 3");
        check(game.CheckEngine(out _, out var hud3, out var filters3) && hud3 && !filters3, "0.1.20 keeps its launch-time filter mapping");
        Fixture(OpenRFactor.FilterMarker);
        check(game.CheckEngine(out _, out _, out var filters4, out var apps4) && filters4 && !apps4, "Phase 11G engines retain their live Filters app");
        Fixture(OpenRFactor.DriveAppsMarker);
        check(game.CheckEngine(out _, out _, out _, out var apps5, out var weather5) && apps5 && !weather5, "Integration 5 driving apps");
        Fixture(OpenRFactor.WeatherMarker);
        check(game.CheckEngine(out _, out _, out _, out _, out var weather6, out var neural6) && weather6 && !neural6, "Detect native Weather app and earlier desktop renderer");
        Fixture(OpenRFactor.NeuralMarker);
        check(game.CheckEngine(out _,out _,out _,out _,out _,out var transport7,out var parity7) && transport7 && !parity7,
            "Older Vulkan neural build keeps matching transport");
        Fixture(OpenRFactor.ParityMarker);
        check(game.CheckEngine(out _,out _,out _,out _,out _,out _,out var oldParity,out var oldReplay) && oldParity && !oldReplay,
            "Integration 8 retains desktop replay without advertising stereo playback");
        Fixture(OpenRFactor.StereoReplayMarker);
        check(game.CheckEngine(out _,out _,out _,out _,out _,out _,out _,out var replay9,out var mirror9,out _) && replay9 && !mirror9,
            "Integration 9 retains stereo replays without advertising mirrored controls");
        Fixture(OpenRFactor.MirrorMarker);
        check(game.CheckEngine(out _,out _,out _,out _,out _,out _,out _,out _,out var mirror10,out var chase10) && mirror10 && !chase10,
            "Integration 10 retains controller mirroring without chase controls");
        Fixture(OpenRFactor.ChaseMarker);
        check(game.CheckEngine(out _,out _,out _,out _,out _,out _,out _,out _,out _,out var oldChase,out var oldRules) && oldChase && !oldRules,
            "Integration 11 retains chase controls without extended rules");
        Fixture(OpenRFactor.RulesMarker);
        check(game.CheckEngine(out _,out _,out _,out _,out _,out _,out _,out _,out _,out _,out var legacyRules,out var extendedControls)
              && legacyRules && !extendedControls, "Integration 12 retains rules without the new Seat and HUD shortcuts");
        Fixture(OpenRFactor.Marker);
        check(OpenRFactor.Detect(folder, game.Engine) == game.Engine, "Keep a separately selected rfpc.exe");
        var bundled = Path.Combine(AppContext.BaseDirectory, "rfpc", "rfpc.exe");
        if (File.Exists(bundled))
        {
            File.WriteAllText(Path.Combine(folder, "rFactor1VR.exe"), "");
            check(OpenRFactor.Detect(folder, game.Engine) == bundled, "Use this launcher's engine after moving between builds");
            File.Delete(Path.Combine(folder, "rFactor1VR.exe"));
        }
        check(game.CheckEngine(out _,out _,out _,out _,out _,out _,out _,out var stereoReplay,out var mirror11,out var chase11, out var rules12) && stereoReplay && mirror11 && chase11 && rules12,
            "Integration 13 provides stereo playback, control mirroring, chase and extended rules");
        var specialized = drive with {
            Loose=false, LiveFilters=false, Shader=2, Widescreen=false, MultiView=true, Refresh=144, Language="Driver.DIC",
            Width = 2304, Height = 1296, Minutes = 1439, Opponents = 103, Laps = 1500, Samples = 4,
            AppsEdge = 3, DirectNeural = true, FrameTrace = true, DisabledMods = ["disabled.zip"],
            Filter = "pure-dynamic", VrFilter = "crystal-vr-plus", Shadows = false, Wet = false, Ambient = false,
            Weather = 4, Scale = 37, Exposure = 117, EyeScale = 107, VrHud = false, HudWidth = 179, HudDistance = 161, HudHeight = -19,
            Runtime = OpenXrRuntimes.SteamVr, PadRumble = 135, ChaseCamera = new(MaxDistance: 19),
            NearCm = 4, MirrorLeftEye = true, Comfort = true, Adapter = "Test GPU", DesktopMirrors = 3, VrMirrors = -1,
            Rules = new(RaceEnd:3, Minutes:25, AiStrength:96, Formation:1, Damage:73, Flags:1, Failures:0, Fuel:2, Tires:3, StartTime:-2)
        };
        var shared = new DrivePreset("Endurance", Race:new(Opponents:60,Laps:999), OpenWeather:4, OpenTimeScale:15, OpenOpponents:103, OpenLaps:1500);
        var replacement = DrivePresets.Replace([shared], new DrivePreset("Endurance", Race:new(Opponents:60,Laps:999))).Single();
        check(replacement == shared && DrivePresets.Replace([shared], new DrivePreset("Endurance", Race:new(Opponents:12,Laps:3))).Single()
            is { OpenWeather:4, OpenTimeScale:15, OpenOpponents:null, OpenLaps:null }, "Editing a shared preset preserves Vulkan fields and respects explicit race changes");
        var extendedArgs = game.Plan(specialized, true, parityBuild:true, rulesBuild:true).ArgumentList;
        check(Value("RF1VRAdapter",extendedArgs) == "Test GPU" && Value("RF1VRTime",extendedArgs) == "-2" &&
            Value("RF1VRDuration",extendedArgs) == "25" && Value("RF1VRStrength",extendedArgs) == "96" &&
            Value("RF1VRDamage",extendedArgs) == "73" && Value("RF1VROpponents",extendedArgs) == "103" && Value("RF1VRLaps",extendedArgs) == "1500",
            "Open-rFactor keeps extended grid and race lengths and passes race choices to Vulkan");
        var eyeArgs = game.Plan(specialized,true,vr:true,parityBuild:true,rulesBuild:true).ArgumentList;
        check(Value("RF1VRNearCm",eyeArgs) == "4" && Value("RF1VRMirrorEye",eyeArgs) == "1" &&
            Value("RF1VRComfort",eyeArgs) == "1" && Value("RF1VRAdapter",eyeArgs) == null,
            "VR keeps its runtime GPU and accepts mirror, comfort and near plane");
        var older = game.Plan(specialized,true,parityBuild:true).ArgumentList;
        check(Value("RF1VRDuration",older) == null && Value("RF1VRTime",older) == "1439" && Value("RF1VRAdapter",older) == null,
            "Older engines retain fixed time without unsupported arguments");
        var graphics = GraphicsProfile.Capture("Open 11N", new VideoSettings(), new Choices()) with { Vulkan = VulkanGraphics.Capture(specialized) };
        graphics.Save();
        check(GraphicsProfile.Library(out _).Single(p => p.Name == graphics.Name).Vulkan == graphics.Vulkan &&
            !(graphics.Vulkan with { Exposure = 201 }).Valid, "Vulkan profile extras round-trip and reject invalid exposure");
        var classicProfile = graphics with { Mirrors = 3, MirrorsOnce = false, ShadowsOnce = false,
            Video = graphics.Video with { Adapter = 2, Bits = 16 } };
        var fromVulkan = graphics.ForEngine(graphics.Vulkan, classicProfile);
        check(fromVulkan is { Mirrors:3, MirrorsOnce:false, ShadowsOnce:false, Video:{ Adapter:2, Bits:16 } } &&
            fromVulkan.Vulkan == graphics.Vulkan, "Saving a Vulkan graphics profile retains Direct3D device and VR overrides");
        check(classicProfile.ForEngine(null, fromVulkan).Vulkan == graphics.Vulkan &&
            (classicProfile with { Video = classicProfile.Video with { Width = 1920, Height = 1080 } }).ForEngine(null, fromVulkan).Vulkan ==
                graphics.Vulkan with { Width = 1920, Height = 1080 }, "A Direct3D profile update preserves Vulkan extras and applies deliberate resolution changes");
        graphics.Delete();
        game.Save(specialized with { MirrorControls = true });
        using (var owner = new Form())
        {
            var pages = new Modern.OpenRFactorPages(owner, folder);
            var savedOk = pages.SaveSettings();
            var roundTrip = game.Load();
            check(savedOk && roundTrip is { LiveFilters:false, Shader:2, Widescreen:false, MultiView:true, Refresh:144, Language:"Driver.DIC",
                Width:2304, Height:1296, Samples:4, Minutes:1439, Opponents:103, Laps:1500,
                AppsEdge:3, DirectNeural:true, FrameTrace:true, Shadows:false, Wet:false, Ambient:false,
                Adapter:"Test GPU", NearCm:4, Comfort:true, MirrorLeftEye:true, DesktopMirrors:3, VrMirrors:-1,
                Filter:"pure-dynamic", VrFilter:"crystal-vr-plus", DisabledMods:["disabled.zip"] } && roundTrip.Rules == specialized.Rules,
                "Loading and saving the actual launcher pages preserves native Vulkan settings and custom modes");
            check(roundTrip is { Loose:false, Weather:4, Scale:37, Exposure:117, EyeScale:107, VrHud:false, HudWidth:179,
                HudDistance:161, HudHeight:-19, MirrorControls:true, PadRumble:135, ChaseCamera.MaxDistance:19 } &&
                roundTrip.Runtime == OpenXrRuntimes.SteamVr, "Vulkan-only HUD, device, runtime and session choices survive the full page round-trip");
        }
        game.Save(drive);
        var mirrored = drive with { MirrorControls = true };
        Reject(() => game.Plan(mirrored,true), "Mirroring requires an engine that understands session controls");
        Reject(() => game.Plan(mirrored with { Profile = "" },true,mirrorBuild:true), "Mirroring requires a destination profile");
        var mirrorArgs = game.Plan(mirrored,true,mirrorBuild:true).ArgumentList;
        check(Value("RF1VRMirrorControls",mirrorArgs) == "1" && Value("~XInput Pads",mirrorArgs) == "0" &&
              Value("RF1VRMirrorControls",game.Plan(mirrored,true,vr:true,mirrorBuild:true).ArgumentList) == "1" &&
              Value("RF1VRMirrorControls") == null && Value("RF1VRMirrorControls",game.Plan(mirrored,true,catalog:true).ArgumentList) == null &&
              Value("RF1VRMirrorControls",game.Plan(mirrored,true,parityBuild:true,replay:"Example.Vcr").ArgumentList) == null,
            "Only opted-in desktop and VR drives request the classic controller copy");
        var previousData = LauncherSettings.DataDirectory;
        try
        {
            LauncherSettings.UseDataDirectory(Path.Combine(output,"data","mirror"));
            var source = Path.Combine(folder,"UserData","Player");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source,"Player.PLR"), "Current Control File=\"Wheel\"\r\n");
            var wheel = Path.Combine(source,"Wheel.ini");
            const string wheelText = "[ Joystick ]\r\nControl - Horn=\"(0, 31)\"\r\nControl - Accelerate=\"(1, 6)\"\r\n";
            var extended = wheelText + $"Control - Brake=\"(1, {ControllerCodes.JoystickCode(4,"B1")})\"\r\n" +
                $"Control - Clutch In=\"(1, {ControllerCodes.JoystickCode(1,"B33")})\"\r\n";
            File.WriteAllText(wheel, extended);
            var separate = Path.Combine(game.Run,"UserData","Player","Controller.ini");
            Directory.CreateDirectory(Path.GetDirectoryName(separate)!);
            File.WriteAllText(separate,"independent");
            new DrivingControls { Enabled = true, AlsoFlat = false, Bindings = [DrivingBinding.ForKey("Horn",30)] }.Save();
            var copy = Path.Combine(game.Run,"rf1vr-mirror.ini");
            game.StageControls("Player",false,_ => { });
            check(DrivingControls.ProfileBindings(GameTextFile.Load(copy))["Horn"] == (0,31), "Desktop keeps the 32-bit file when overrides are VR only");
            game.StageControls("Player",true,_ => { });
            var staged = DrivingControls.ProfileBindings(GameTextFile.Load(copy));
            check(staged["Brake"] == (2,4013) && ControllerCodes.IsEmpty(staged["Clutch In"]),
                "Mirror extra DirectInput slots and leave unsupported buttons unbound");
            check(staged["Horn"] == (0,30) && staged["Accelerate"] == (1,6) && File.ReadAllText(wheel) == extended &&
                  File.ReadAllText(separate) == "independent","VR overlays launcher bindings without editing either profile");
            Reject(() => game.StageControls("Missing",false,_ => { }), "Do not reuse a stale controller copy when the source is missing");
        }
        finally { LauncherSettings.UseDataDirectory(previousData); }
        check(game.CheckEngine(out _,out _,out _,out _,out _,out _,out var parity8) && parity8,"Detect native replay and pipelined bridge");
        var parity = drive with { DesktopMaterials = new(SoftLighting:true,DetailedShadows:true,EnhancedMaterials:true,
            SceneHdr:true,HdrBloom:45,SkyReflections:65,ShadowSoftness:40) };
        var native = game.Plan(parity,true,driveApps:true,neuralBuild:true,parityBuild:true).ArgumentList;
        check(Value("RF1VRSceneLinear",native)=="1" && Value("RF1VRHdrBloom",native)=="45" &&
              Value("RF1VRSkyReflections",native)=="65" && Value("RF1VRSoftDiffuse",native)=="1" &&
              Value("~Dynamic Shadow Map Size",native)=="8192","Desktop profile reaches the native material and shadow stages");
        var legacy = game.Plan(parity,true,driveApps:true,neuralBuild:true).ArgumentList;
        check(Value("RF1VRSceneLinear",legacy)==null && Value("~Dynamic Shadow Map Size",legacy)==null,"Earlier engines preserve their pipeline");
        var replay = game.Plan(drive,true,parityBuild:true,replay:"Example.Vcr").ArgumentList;
        check(Value("RF1VRSession",replay)=="replay" && Value("RF1VRReplay",replay)=="Example.Vcr" && !replay.Contains("--RF1VRCar"),
            "Replay opens the native studio without a Quick Drive selection");
        var xrReplay=game.Plan(drive,true,vr:true,parityBuild:true,replay:"Example.Vcr").ArgumentList;
        check(Value("RF1VRReplayStereo",xrReplay)=="1" && Value("RF1VRXR",xrReplay)=="1" &&
              !xrReplay.Contains("--RF1VRNeural") && !replay.Contains("--RF1VRReplayStereo"),"Replay rendering follows the selected display");
        var seasonPath=Path.Combine(folder,"round-test.json");
        var rounds=new List<ChampionshipRound>{OpenRoundSettings.From(drive),OpenRoundSettings.From(drive with {Weather=0,Minutes=840,Laps=9})};
        Championships.Save([new Championship("Test",drive.Series,drive.Car,PointsSystem.All[0].Points,null,rounds,DateTimeOffset.UtcNow)],seasonPath);
        var saved=Championships.Load(seasonPath).Single();
        check(saved.NextRound==0 && saved.Rounds.SequenceEqual(rounds),"Each round remembers time, race length, grid and weather");
        bool rejected=false;
        try { game.Plan(drive,true,parityBuild:true,replay:@"..\other.Vcr"); } catch(IOException) { rejected=true; }
        check(rejected,"Only replay filenames in the selected engine library are accepted");
        var tempConfig=Path.Combine(folder,"Config.ini");
        File.WriteAllLines(tempConfig, [@"LogDir=Logs\Isolated", @"ReplayDir=..\classic"]);
        check(game.DataPath("LogDir","UserData/LOG","Results")==Path.Combine(game.Run,"Logs","Isolated","Results") &&
              game.DataPath("ReplayDir","REPLAYS")==Path.Combine(game.Run,"REPLAYS"),"Library directories follow relative settings inside the isolated run");
        File.Delete(tempConfig);
        var nativeResults=game.DataPath("LogDir",@"UserData\LOG","Results");
        var classicResults=ResultsArchive.GameFolder(folder);
        Directory.CreateDirectory(nativeResults);
        Directory.CreateDirectory(classicResults);
        var seed=ResultsTests.Fixture(trailingByte:false);
        File.WriteAllBytes(Path.Combine(classicResults,"seed.xml"),seed);
        File.WriteAllBytes(Path.Combine(nativeResults,"seed.xml"),seed);
        var attributed=CodePages.Windows1252.GetString(seed).Replace("<RaceResults>","<RaceResults><Simulator>Open-rFactor</Simulator>");
        File.WriteAllBytes(Path.Combine(nativeResults,"native.xml"),CodePages.Windows1252.GetBytes(attributed));
        File.WriteAllBytes(Path.Combine(nativeResults,"legacy.xml"),ResultsTests.Fixture(profile:"Second"));
        var records=game.Results();
        check(records.Files.Count==2 && records.Files.Count(r=>r.OpenRFactorResult)==1 &&
              records.Bests("Player").Single().Time>80 && records.Sessions("Second").Any() && records.Bests("Missing").Count==0,
              "Open results keep legacy native laps and separate profiles, seeded Classic files and AI-driven laps");
        var savedMods = drive with { DisabledMods = ["Team A.7z"], FrameTrace = true };
        var flags = game.Plan(savedMods,true,parityBuild:true).ArgumentList;
        check(Value("DisabledMods",flags)=="Team A.7z" && Value("RF1VRFrameTrace",flags)=="1" &&
              !game.Plan(savedMods,true,vr:true,parityBuild:true).ArgumentList.Contains("--RF1VRFrameTrace") &&
              Value("DisabledMods",game.Plan(savedMods,true,catalog:true).ArgumentList)=="Team A.7z",
              "Disabled packages reach both scan and drive, presentation tracing is desktop only");
        Reject(()=>game.Plan(drive with {DisabledMods=[@"..\escape.zip"]},true), "Mod overrides require archive names");
        Reject(()=>game.Plan(drive with {DisabledMods=[new string('a',512)]},true), "Mod overrides fit native setting capacity");
        game.Save(savedMods);
        check(game.Load().DisabledMods?.SequenceEqual(["Team A.7z"])==true && game.Load().FrameTrace,
              "Native mod and diagnostic settings survive a launcher restart");
        var archive=Path.Combine(output,"Native test "+Guid.NewGuid().ToString("N")+".zip");
        File.WriteAllBytes(archive,[1,2,3]);
        game.AddPackage(archive);
        File.WriteAllBytes(archive,[4]);
        Reject(()=>game.AddPackage(archive),"Installing an identically named archive preserves the existing package");
        check(File.ReadAllBytes(Path.Combine(game.ModFolder,Path.GetFileName(archive))).SequenceEqual(new byte[]{1,2,3}),
              "Native Mods installs the selected archive exactly once");
        File.Delete(Path.Combine(game.ModFolder,Path.GetFileName(archive)));
        File.Delete(archive);
        game.ForgetCatalog();
        game.Save(drive);

        check(game.CheckEngine(out _, out _, out var pp7, out _, out var weather7, out var neural7) && pp7 && weather7 && neural7, "Detect advanced filter and desktop neural engine");
        var unverifiedNeural = drive with { Neural = new NeuralSettings(Live: true) };
        check(!game.Plan(unverifiedNeural, true, vr: true, neuralBuild: true).ArgumentList.Contains("--RF1VRNeural") &&
              !game.Plan(unverifiedNeural, true, catalog: true, neuralBuild: true).ArgumentList.Contains("--RF1VRNeural") &&
              !game.Plan(unverifiedNeural, true).ArgumentList.Contains("--RF1VRNeural"), "Open-rFactor desktop neural settings bypass VR, scans and older engines");
        check(game.CheckEngine(out var missingLoader) && !missingLoader, "VR disabled without the adjacent loader");
        File.WriteAllText(game.Loader, "");
        check(game.CheckEngine(out var vrCapable) && vrCapable, "Detect OpenXR integration across a read boundary");

        var virtualCatalog = OpenCatalog.Read(["V\t2\tBridge", "S\tMod.rfm\tTest", "C\tcar.veh\tTest car\tTeam\tart-001.png\tMod.rfm", "E\t1\t"]);
        check(virtualCatalog.Series[0].Cars[0] is { Metadata: "Team", Preview: "art-001.png", Mount: "Mod.rfm" } &&
              OpenRFactor.ContentKey(folder, "GameData/Locations/Mills.gdb", true) == @"GAMEDATA\LOCATIONS\MILLS.SCN",
            "Open catalog preserves mounted identities and reuses classic layout keys");
        var snapshot = new List<FilterPreset>();
        var manifestFolder = Path.Combine(output,"open-showcase");
        Directory.CreateDirectory(manifestFolder);
        using var strip = new Bitmap(4,2);
        for (int b=0;b<2;++b) for (int g=0;g<2;++g) for (int r=0;r<2;++r)
            strip.SetPixel(b*2+r,g,Color.FromArgb(b*255,g*255,r*255));
        using var image = new MemoryStream();
        strip.Save(image,System.Drawing.Imaging.ImageFormat.Png);
        var ini = Path.Combine(manifestFolder,"test.ini");
        File.WriteAllText(ini,"[COLOR]\nSATURATION=1.1\n[EXT_COLOR_GRADING]\nENABLED=1\nFILE=data:image/png;base64," +
            Convert.ToBase64String(image.ToArray()) + "\nSTRENGTH=1\n");
        var imported = Filters.Import(AcFilter.Read(ini).Preset with { Name="Imported AC LUT" });
        var custom = Filters.Import(Filters.Load("pure-dynamic") with { Name="Custom tone curve",
            Day=new FilterLook(Operator:5,Toe:80,Shoulder:90,Midpoint:25), Night=new FilterLook(Operator:1) });
        LiveFilters.Stage(new SessionRequest(folder,"Player",false,[],Filter: Filters.Load("pure-dynamic")), manifestFolder,
            new Dictionary<string,string?>(), _ => { }, [], snapshot, vulkan: true);
        check(imported.Lut != null && snapshot.Contains(imported) && snapshot.Contains(custom), "Imported AC LUT and custom curve reach the native session");
        Filters.Delete(imported.Id); Filters.Delete(custom.Id);
        File.WriteAllLines(Path.Combine(manifestFolder,"slots.txt"), snapshot.Select(p => p.Id));
        check(new[]{"pure-dynamic","nordschleife","motorsport-tv","midnight-racing","crystal-vr-plus"}.All(id=>snapshot.Any(p=>p.Id==id)) &&
              File.Exists(Path.Combine(manifestFolder,LiveFilters.Manifest)), "All five showcase presets reach the Vulkan manifest");

        var firstRun = game with { Game = other };
        firstRun.Save(drive);
        Directory.CreateDirectory(Path.Combine(firstRun.Run, "UserData.part"));
        File.WriteAllLines(Path.Combine(firstRun.Folder, "catalog-loose.tsv"), ["V\t2\tBridge", "E\t1\t"]);
        using var form = new MainForm { ShowInactive = true, StartPosition = FormStartPosition.Manual, Location = new Point(-32000,-32000) };
        form.Show();
        var engine = (ComboBox)form.Controls.Find("Engine", true).Single();
        var original = form.Tabs.TabCount;
        engine.SelectedIndex = 1;
        Application.DoEvents();
        var retryNotice = form.Controls.Find("Notice", true).Single().Text;
        check(retryNotice.Contains("Read content to retry"),
            $"An interrupted profile copy offers a retry instead of suggesting a new profile (saw '{retryNotice}')");
        check(form.Tabs.TabPages.Cast<TabPage>().Select(t => t.Text).SequenceEqual(["Drive","Times","Setups","Replays","Championships","Multiplayer","Mods","Video","VR","Controls","Apps","Advanced","Logs","Statistics","Screenshots","Cars","Tracks"]) &&
              !form.Controls.Find("LaunchVR", true).Single().Enabled, "Classic switches to Open-rFactor inside its own tabs");
        var host = (System.Windows.Forms.Integration.ElementHost)form.Tabs.TabPages[0].Controls[0];
        check(Modern.Ui.Find<Modern.Tick>(host.Child, "OpenLoose")?.Checked == true,
            "The 64-bit Quick drive page includes loose mods by default");
        var session = Modern.Ui.Find<System.Windows.Controls.ComboBox>(host.Child, "OpenMode")!;
        session.SelectedIndex = 0;
        check(form.Controls.Find("LaunchVR", true).Single().Enabled && form.Controls.Find("Launch", true).Single().Enabled,
            "Both launch buttons follow the selected OpenXR engine");
        form.Tabs.SelectedTab = form.Tabs.TabPages["MultiplayerPage"];
        var lobby = (System.Windows.Forms.Integration.ElementHost)form.Tabs.SelectedTab!.Controls[0];
        Modern.Ui.Find<System.Windows.Controls.RadioButton>(lobby.Child, "HostMode")!.IsChecked = true;
        check(form.Controls.Find("Launch", true).Single() is { Text:"Host", Enabled:false } &&
            form.Controls.Find("LaunchVR", true).Single() is { Text:"Host in VR", Enabled:false },
            "Classic waits for Open lobby before hosting on desktop or in VR");
        form.Tabs.SelectedIndex = 0;
        session.SelectedIndex = 1;
        check(!form.Controls.Find("LaunchVR", true).Single().Enabled, "Practice waits for a catalog selection");
        Modern.Ui.Find<System.Windows.Controls.ComboBox>(host.Child, "Engine")!.SelectedIndex = 0;
        check(form.Tabs.TabCount == original && engine.SelectedIndex == 0, "Classic restores its original tabs");
        var installs = (ComboBox)form.Controls.Find("Install", true).Single();
        installs.SelectedIndex = installs.Items.Add(new Option(folder, folder));
        engine.SelectedIndex = 1;
        check(Modern.Ui.Find<System.Windows.Controls.TextBox>(host.Child, "OpenGameData")?.Text == folder,
            "Classic refreshes the Open-rFactor folder after changing Direct3D installations");
        engine.SelectedIndex = 0;
    }
}
