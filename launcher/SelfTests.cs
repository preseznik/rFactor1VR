using System.Runtime.CompilerServices;
using System.Text;

namespace RFactor1VR;

// rFactor1VR.exe --self-test [OUTPUT]. No game, headset or Steam is started and the player's own
// settings and game folders are untouched: every file goes to OUTPUT\data (the real game folder is
// only read, by the catalog's sanity checks). The window is shown off-screen without activation to
// render each tab to OUTPUT\launcher-<tab>.png. With --game FOLDER the window is also shown with
// that install (read only: no session is started and nothing is installed) and every mod's launch
// plan is built, rendering OUTPUT\install-<tab>.png.
internal static class SelfTests
{
    private static int failures, checks;

    public static int Run(string? output, string? game = null)
    {
        output = Path.GetFullPath(output ?? Path.Combine(AppContext.BaseDirectory, "selftest"));
        var data = Path.Combine(output, "data");
        if (Directory.Exists(data)) Directory.Delete(data, true);
        Directory.CreateDirectory(data);
        LauncherSettings.UseDataDirectory(Path.Combine(data, "launcher"));
        MainForm.SelfTesting = true;
        AttachConsole(-1);
        try
        {
            Settings();
            TextFiles(data);
            Journal(data);
            SessionPlan(data);
            Diagnostics(data);
            Presets();
            PanelTests.Run(Directory.CreateDirectory(Path.Combine(data, "panel")).FullName, (condition, detail) => Check(condition, detail));
            ModCatalogTests.Run(Directory.CreateDirectory(Path.Combine(data, "catalog")).FullName, (condition, detail) => Check(condition, detail));
            ModArchiveTests.Run(Directory.CreateDirectory(Path.Combine(data, "archives")).FullName, (condition, detail) => Check(condition, detail));
            ControlsTests.Run(Directory.CreateDirectory(Path.Combine(data, "controls")).FullName, (condition, detail) => Check(condition, detail), game is null ? null : Installations.Normalize(game));
            ApplicationConfiguration.Initialize();
            Application.SetColorMode(SystemColorMode.Dark);
            UpdateTests.Run(output, (condition, detail) => Check(condition, detail));
            Previews(data);
            Window(output);
            if (game is not null) Install(output, Installations.Normalize(game));
        }
        catch (Exception error)
        {
            ++failures;
            Console.Error.WriteLine("FAIL (exception): " + error);
        }
        finally { LauncherSettings.UseDataDirectory(null); MainForm.SelfTesting = false; }
        Console.WriteLine(failures == 0 ? $"Self-test passed ({checks} checks)." : $"Self-test failed: {failures} of {checks} check(s).");
        return failures == 0 ? 0 : 1;
    }

    // The Logs tab's diagnostic logging: the switches, rFactor's trace copied after a session, and the
    // crash dumps the renderer writes (only the newest kept).
    private static void Diagnostics(string data)
    {
        var defaults = new Choices();
        Check(!defaults.DiagnosticLogging && defaults.TraceRFactor && defaults.CrashDump && defaults.FileOpenLog,
            "diagnostic logging is off by default; its three parts are ticked, for when it is turned on");
        LauncherSettings.Save(new Choices(DiagnosticLogging: true, CrashDump: false));
        Check(LauncherSettings.Load() is { DiagnosticLogging: true, TraceRFactor: true, CrashDump: false, FileOpenLog: true }, "the diagnostic switches are saved");
        File.Delete(LauncherSettings.SettingsPath);
        Check(GameSession.TraceArgument == "+trace=5", "Trace rFactor passes +trace=5");
        Check(GameSession.IsCrashDumpName("rFactor-1234.dmp") && !GameSession.IsCrashDumpName("rFactor-.dmp") && !GameSession.IsCrashDumpName("rFactor-12a.dmp") &&
              !GameSession.IsCrashDumpName("rFactor.exe.1234.dmp") && !GameSession.IsCrashDumpName("other-1234.dmp"), "only the renderer's own dump names count as crash dumps");

        var game = Directory.CreateDirectory(Path.Combine(data, "diagnostics", "game")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(data, "diagnostics", "sessions")).FullName;
        var session = Directory.CreateDirectory(Path.Combine(logs, "20261208-120000-vr")).FullName;
        var notes = new List<string>();
        var started = DateTime.UtcNow;
        GameSession.CopyGameTrace(game, session, started, notes.Add);
        Check(notes.Count == 1 && notes[0].Contains("wrote no") && !File.Exists(Path.Combine(session, "trace.txt")), "no trace.txt: noted, nothing copied");
        var trace = Path.Combine(Directory.CreateDirectory(Path.Combine(game, "UserData", "LOG")).FullName, "trace.txt");
        File.WriteAllText(trace, "TRACE LEVEL = 5\r\n");
        File.SetLastWriteTimeUtc(trace, started.AddMinutes(-10));
        notes.Clear();
        GameSession.CopyGameTrace(game, session, started, notes.Add);
        Check(notes.Single().Contains("before this session") && !File.Exists(Path.Combine(session, "trace.txt")), "a trace.txt from an earlier run is not copied");
        File.SetLastWriteTimeUtc(trace, started.AddSeconds(5));
        notes.Clear();
        GameSession.CopyGameTrace(game, session, started, notes.Add);
        Check(File.ReadAllText(Path.Combine(session, "trace.txt")) == "TRACE LEVEL = 5\r\n" && File.Exists(trace) && notes.Single().StartsWith("Copied"),
            "this session's trace.txt is copied into its log folder; the game's own copy stays");

        var dumps = new List<string>();
        for (var i = 0; i < 5; ++i)
        {
            var folder = Directory.CreateDirectory(Path.Combine(logs, $"2026120{i + 1}-120000-flat")).FullName;
            var dump = Path.Combine(folder, $"rFactor-{100 + i}.dmp");
            File.WriteAllText(dump, "dump");
            File.SetLastWriteTimeUtc(dump, started.AddDays(i - 10));
            dumps.Add(dump);
        }
        var werDump = Path.Combine(logs, "20261201-120000-flat", "rFactor.exe.100.dmp");
        File.WriteAllText(werDump, "not ours");
        var removed = GameSession.PruneCrashDumps(logs, session);
        Check(removed.Count == 3 && dumps.Take(3).All(d => !File.Exists(d)) && dumps.Skip(3).All(File.Exists) && File.Exists(werDump),
            $"a session that may write a crash dump keeps only the newest {GameSession.CrashDumpsKept - 1} earlier dumps, and no other files");
    }

    private static void Settings()
    {
        Check(LauncherSettings.Load() == new Choices(), "no settings file gives the defaults");
        var chase = new ChaseCameraSettings("left", 125, 150, InvertVertical: true, HorizontalOnly: true, MaxDistance: 8);
        LauncherSettings.Save(new Choices(ChaseCamera: chase));
        var chaseEnvironment = new Dictionary<string, string>();
        LauncherSettings.Load().ChaseCamera?.AddTo(chaseEnvironment);
        Check(LauncherSettings.Load().ChaseCamera == chase && chaseEnvironment.Count == 6 &&
              chaseEnvironment["RF1VR_CHASE_MOUSE"] == "1" && chaseEnvironment["RF1VR_CHASE_MOUSE_SENS"] == "125" &&
              chaseEnvironment["RF1VR_CHASE_STICK_SENS"] == "150" && chaseEnvironment["RF1VR_CHASE_INVERT_Y"] == "1" &&
              chaseEnvironment["RF1VR_CHASE_HORIZONTAL"] == "1" && chaseEnvironment["RF1VR_CHASE_MAX_M"] == "8",
            "chase camera settings round-trip and reach the renderer in the requested units");
        var saved = new Choices(Runtime: OpenXrRuntimes.SteamVr, RecenterKey: 0x24, Mirrors: 3, AddedInstalls: [@"D:\rF copy"], SelectedInstall: @"D:\rF copy")
            .With(new InstallChoice(@"D:\rF copy", "Player", "SRGrandPrix05.rfm", @"GAMEDATA\VEHICLES\X.VEH", @"GAMEDATA\LOCATIONS\Y.GDB"));
        LauncherSettings.Save(saved);
        var loaded = LauncherSettings.Load();
        Check(loaded.Runtime == OpenXrRuntimes.SteamVr && loaded.RecenterKey == 0x24 && loaded.Mirrors == 3 && loaded.Added.SequenceEqual([@"D:\rF copy"]),
            "settings round-trip");
        Check(new Choices().SkipIntro && loaded.SkipIntro, "Skip intro is on by default");
        Check(new Choices().Start == StartModes.Practice && loaded.Start == StartModes.Practice, "launches start in practice by default");
        LauncherSettings.Save(saved with { Start = StartModes.Race });
        Check(LauncherSettings.Load().Start == StartModes.Race, "the start choice is kept");
        File.WriteAllText(LauncherSettings.SettingsPath, File.ReadAllText(LauncherSettings.SettingsPath).Replace("\"race\"", "\"qualify\""));
        Check(LauncherSettings.Load() == new Choices(), "an unknown start choice gives the defaults");
        Check(StartModes.RendererValue(StartModes.Practice) == "1" && StartModes.RendererValue(StartModes.Race) == "2" && StartModes.RendererValue(StartModes.Menu) == "0",
            "the renderer starts in the game's testing (1) or quick race (2) mode");
        LauncherSettings.Save(saved with { SkipIntro = false });
        Check(!LauncherSettings.Load().SkipIntro && !File.ReadAllText(LauncherSettings.SettingsPath).Contains("\"Valid\""),
            "Skip intro off is kept; the computed Valid is not written");
        LauncherSettings.Save(saved);
        Check(loaded.For(@"d:\RF COPY") is { Profile: "Player", Mod: "SRGrandPrix05.rfm" }, "per-install selection is found case-insensitively");
        Check(loaded.With(new InstallChoice(@"D:\rF copy", "Other")).Selections!.Length == 1, "a selection replaces the folder's earlier one");
        var invalid = false;
        try { LauncherSettings.Save(saved with { Mirrors = 7 }); } catch (ArgumentException) { invalid = true; }
        Check(invalid, "an invalid mirror choice is refused");
        File.WriteAllText(LauncherSettings.SettingsPath, "{ not json");
        Check(LauncherSettings.Load() == new Choices(), "an unreadable settings file gives the defaults");
        File.Delete(LauncherSettings.SettingsPath);
        var window = new LauncherWindow().WithCollapsed(["Mirrors and shadows", "Headset", "Headset"]);
        Check(window.CollapsedSections == "Headset|Mirrors and shadows" && window.Collapsed().Count == 2, "collapsed sections are stored once, sorted");
    }

    // GameTextFile: only the value changes; everything else stays byte for byte.
    private static void TextFiles(string data)
    {
        var sample = "//[[gMa1.002f (c)2007    ]] [[            ]]\r\n[ DRIVER ]\r\nPlayer Name=\"Ana Žagar\"\r\nHead Physics=\"1.00000\" // Fraction of head physics\r\n" +
                     "Rearview=\"0\" // 0=Off, 1=Center and Side\r\nUnquoted=5 // comment\r\nEmpty=\"\"\r\nUpgradeList:\r\nLast=\"x\"";
        var bytes = CodePages.Windows1252.GetBytes(sample);
        var file = GameTextFile.Parse(bytes);
        Check(file.ToBytes().AsSpan().SequenceEqual(bytes), "an unchanged file round-trips byte for byte (1252, CRLF, no final newline)");
        Check(file.Get("head physics") == "1.00000" && file.Get("Player Name") == "Ana Žagar" && file.Get("Unquoted") == "5" && file.Get("Empty") == "" && file.Get("Missing") is null,
            "values are read (case-insensitive keys, quoted and unquoted)");
        Check(file.Set("Head Physics", "0.00000") && file.Set("Rearview", "1") && !file.Set("Missing", "1"), "existing keys are set, missing ones are not added");
        var expected = sample.Replace("Head Physics=\"1.00000\"", "Head Physics=\"0.00000\"").Replace("Rearview=\"0\"", "Rearview=\"1\"");
        Check(CodePages.Windows1252.GetString(file.ToBytes()) == expected, "only the values changed");
        Check(file.Set("Unquoted", "7") && file.Get("Unquoted") == "7" && CodePages.Windows1252.GetString(file.ToBytes()).Contains("Unquoted=\"7\" // comment"),
            "an unquoted value is replaced and quoted, keeping its comment");
        var threw = false;
        try { file.Set("Rearview", "1\" injected=\"2"); } catch (ArgumentException) { threw = true; }
        Check(threw, "values with quotes are refused");

        // The real player file, if this PC has one: every key round-trips.
        var steam = Installations.FindSteam();
        var parent = Installations.DiskCase(data);
        var mixed = Directory.CreateDirectory(Path.Combine(parent, "Steam Library", "rFactor")).FullName;
        Check(Installations.DiskCase(mixed.ToLowerInvariant()) == mixed, "a folder is spelled as on disk, whatever case it was given in");
        if (steam is not null) Check(steam == Installations.DiskCase(steam), "the Steam folder is spelled as on disk");
        if (steam is not null && Installations.Profiles(steam).FirstOrDefault() is { } profile)
        {
            var real = File.ReadAllBytes(Installations.PlayerFilePath(steam, profile));
            var parsed = GameTextFile.Parse(real);
            Check(parsed.ToBytes().AsSpan().SequenceEqual(real), $"the real {profile}.PLR round-trips byte for byte");
            Check(parsed.Get("Rearview") is not null && parsed.Get("Basic Display") is not null && parsed.Get("Head Physics") is not null,
                "the real player file has the keys VR sessions change");
        }
    }

    // A fake game folder with a staged session, restored by the journal.
    private static string FakeGame(string data, string name)
    {
        var game = Path.Combine(data, name);
        Directory.CreateDirectory(Path.Combine(game, "UserData", "Tester"));
        Directory.CreateDirectory(Path.Combine(game, "rFm"));
        Directory.CreateDirectory(Path.Combine(game, "GameData"));
        File.WriteAllBytes(Path.Combine(game, Installations.GameExe), []);
        File.WriteAllText(Path.Combine(game, "UserData", "Tester", "Tester.PLR"),
            "[ Graphic Options ]\r\nRearview=\"0\" // mirrors\r\nBasic Display=\"2\"\r\nHead Physics=\"1.00000\"\r\nGame Description=\"SRGrandPrix05.rfm\"\r\n", CodePages.Windows1252);
        File.WriteAllText(Path.Combine(game, "Config.ini"), "[COMPONENTS]\r\nSubViews=0\r\nWindowedMode=0\r\nVideoMode=3\r\n", CodePages.Windows1252);
        return game;
    }

    private static Dictionary<string, string> Snapshot(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(folder, path), SafeFiles.Sha256, StringComparer.OrdinalIgnoreCase);

    private static bool SameFiles(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var hash) && hash == pair.Value);

    private static void Journal(string data)
    {
        var game = Installations.Normalize(FakeGame(data, "game-journal"));
        var before = Snapshot(game);
        var player = Path.Combine("UserData", "Tester", "Tester.PLR");
        var proxy = Encoding.ASCII.GetBytes("proxy bytes");
        var quick = Encoding.ASCII.GetBytes("// rFactor1VR quick drive\r\n");
        var journal = new SessionJournal(SessionJournal.CurrentVersion, game, DateTime.UtcNow, true, "Tester", SessionJournal.Running, 0, null,
            [new JournalFile(GameSession.ProxyName, SafeFiles.Sha256(proxy)), new JournalFile(Path.Combine("rFm", "RF1VR_Quick.rfm"), SafeFiles.Sha256(quick))],
            [new JournalKey(player, "Rearview", "0", "1"), new JournalKey(player, "Basic Display", "2", "0"), new JournalKey(player, "Head Physics", "1.00000", "0.00000"),
             new JournalKey(player, "Game Description", "SRGrandPrix05.rfm", "RF1VR_Quick.rfm")]);
        journal.Save();
        // What a session leaves while the game runs; the game also rewrote Head Physics itself.
        File.WriteAllBytes(Path.Combine(game, GameSession.ProxyName), proxy);
        File.WriteAllBytes(Path.Combine(game, "rFm", "RF1VR_Quick.rfm"), quick);
        var file = GameTextFile.Load(Path.Combine(game, player));
        file.Set("Rearview", "1"); file.Set("Basic Display", "0"); file.Set("Head Physics", "0.50000"); file.Set("Game Description", "RF1VR_Quick.rfm");
        File.WriteAllBytes(Path.Combine(game, player), file.ToBytes());

        Check(GameSession.Pending(game) && SessionJournal.Load(game) is { Files.Count: 2, Keys.Count: 4 }, "the journal is found for its folder");
        Check(GameSession.Recover(game, out var kept), "a pending session is recovered");
        Check(!GameSession.Pending(game), "the journal is gone after recovery");
        Check(kept.Count == 1 && kept[0].Contains("Head Physics"), "a value changed during the session is kept and reported");
        var after = GameTextFile.Load(Path.Combine(game, player));
        Check(after.Get("Rearview") == "0" && after.Get("Basic Display") == "2" && after.Get("Game Description") == "SRGrandPrix05.rfm" && after.Get("Head Physics") == "0.50000",
            "session values are put back, the player's own change stays");
        Check(!File.Exists(Path.Combine(game, GameSession.ProxyName)) && !File.Exists(Path.Combine(game, "rFm", "RF1VR_Quick.rfm")), "the session's files are removed");

        // A file replaced during the session is left in place.
        var game2 = Installations.Normalize(FakeGame(data, "game-journal2"));
        new SessionJournal(SessionJournal.CurrentVersion, game2, DateTime.UtcNow, true, "Tester", SessionJournal.Running, 0, null,
            [new JournalFile(GameSession.ProxyName, SafeFiles.Sha256(proxy))], []).Save();
        File.WriteAllBytes(Path.Combine(game2, GameSession.ProxyName), Encoding.ASCII.GetBytes("someone else's d3d9.dll"));
        GameSession.Recover(game2, out var kept2);
        Check(File.Exists(Path.Combine(game2, GameSession.ProxyName)) && kept2.Count == 1, "a d3d9.dll replaced during the session is not removed");

        // A journal may only name paths inside its game folder.
        var game3 = Installations.Normalize(FakeGame(data, "game-journal3"));
        new SessionJournal(SessionJournal.CurrentVersion, game3, DateTime.UtcNow, true, "Tester", SessionJournal.Running, 0, null,
            [new JournalFile(@"..\outside.txt", "00")], []).Save();
        var refused = false;
        try { SessionJournal.Load(game3); } catch (IOException) { refused = true; }
        Check(refused, "a journal naming a path outside the game folder is refused");
        SessionJournal.Delete(game3);

        // Nothing staged and nothing changed: the folder is as before (journal lives in the data folder).
        Check(SameFiles(before, Snapshot(game)) is false, "fixture sanity: the player's in-session change is in the folder");
    }

    private static void SessionPlan(string data)
    {
        var game = FakeGame(data, "game-config");
        var config = GameSession.SessionConfig(game);
        Check(config is not null && CodePages.Windows1252.GetString(config) == "[COMPONENTS]\r\nSubViews=0\r\nWindowedMode=1\r\nVideoMode=3\r\n",
            "a full-screen Config.ini gets a windowed session copy, otherwise unchanged");
        File.WriteAllText(Path.Combine(game, "Config.ini"), "WindowedMode=1\r\n");
        Check(GameSession.SessionConfig(game) is null, "a windowed Config.ini needs no session copy");
        var video = new VideoSettings(Width: 1280, Height: 720, Refresh: 60, Windowed: false,
            Shader: 2, Samples: 4, VSync: true, MultiView: true, Language: "French.dic");
        var originalVideo = Encoding.ASCII.GetBytes("[INSTALL]\r\nWindowedMode=0\r\n[COMPONENTS]\r\nTracksDir=GameData\\Locations\\\r\nShaderLevel=3 // quality\r\n");
        var stagedVideo = video.ForSession(vr: true, showroom: false);
        var staged = stagedVideo.Apply(originalVideo);
        var stagedText = Encoding.ASCII.GetString(staged);
        Check(stagedVideo.NativeMode == "0,1280,720,0,32,1,4" && !stagedVideo.MultiView && !video.Windowed,
            "VR keeps the selected resolution and forces windowed mode for that session only");
        Check(stagedText.Contains("[INSTALL]\r\nWindowedMode=0\r\n") && stagedText.Contains("TracksDir=GameData\\Locations\\") &&
            stagedText.Contains("ShaderLevel=2 // quality") && stagedText.Contains("LanguagesFile=French.dic") &&
            stagedText.Contains("SubViews=0") && stagedText.Contains("WindowedMode=1"), "video staging preserves component paths and updates only the video keys");
        var cfg = Path.Combine(game, "Config.ini");
        File.WriteAllBytes(cfg, staged);
        var journal = new SessionJournal(SessionJournal.CurrentVersion, game, DateTime.UtcNow, true, "Tester", SessionJournal.Running,
            0, null, [], [], VideoConfig: new(originalVideo, SafeFiles.Sha256(staged)));
        journal.Restore();
        Check(File.ReadAllBytes(cfg).SequenceEqual(originalVideo), "the session restores the exact original Config.ini");
        File.AppendAllText(cfg, "CustomKey=value\r\n");
        Check(journal.Restore().Single().Contains("changed during the session") && File.ReadAllText(cfg).Contains("CustomKey=value"),
            "a Config.ini changed during the session is retained");
        var request = new SessionRequest(game, "Tester", true, [], Mirrors: 2, VrComfort: false);
        var keys = GameSession.VrPlayerKeys(request);
        Check(keys.Count == 2 && keys.Contains(("Rearview", "2")) && keys.Contains(("Basic Display", "0")), "without comfort, VR sets only the mirror keys");
        Check(GameSession.VrPlayerKeys(request with { VrComfort = true }).Any(k => k.Key == "Head Physics" && k.Value == "0.00000"), "comfort turns head physics off");
        var flat = request with { Vr = false };
        Check(GameSession.SessionPlayerKeys(flat).Count == 0, "a desktop launch sets no session keys in the player file");
        Check(GameSession.SessionPlayerKeys(request).SequenceEqual(keys), "a VR launch sets only the VR keys");
        var menuOnly = flat with { SkipIntro = false, Start = StartModes.Menu };
        Check(GameSession.RendererSkipped(menuOnly, "renderer") is null &&
              GameSession.RendererSkipped(menuOnly, null) is { } fallback && fallback.Contains("camera controls"),
            "desktop menu launches use the renderer for chase controls and report fallback if it is missing");
        Check(GameSession.RendererSkipped(flat, null) is not null && GameSession.RendererSkipped(flat, "renderer") is null &&
              GameSession.RendererSkipped(request, null) is null,
            "desktop starts can fall back to the game when the renderer is missing");
        Check(new Choices().PadRumble == Choices.DefaultPadRumble && new Choices().Valid && new Choices(PadRumble: 0).Valid && new Choices(PadRumble: 400).Valid &&
              !new Choices(PadRumble: 50).Valid && !new Choices(PadRumble: 410).Valid, "rumble is 300% by default, 0 (off) or 100 to 400");
        Check(new Choices().PadEngine == 40 && new Choices().PadBraking == 60 && new Choices(PadEngine: 0, PadBraking: 100).Valid &&
              !new Choices(PadEngine: 42).Valid && !new Choices(PadBraking: 105).Valid && !new Choices(PadEngine: -5).Valid,
            "engine and braking rumble are 40% and 60% by default, 0 to 100 in steps of 5");
        Check(Installations.SteamProcessIdRepair(13952, [28936]) == 28936 && Installations.SteamProcessIdRepair(null, [28936]) == 28936 &&
              Installations.SteamProcessIdRepair(28936, [28936]) is null && Installations.SteamProcessIdRepair(13952, []) is null &&
              Installations.SteamProcessIdRepair(13952, [28936, 4000]) is null,
            "a Steam process id left by a steam.exe that has exited is set to the one running Steam before rFactor starts");
        var xbox = new DrivingInput.Device(0, "{X}", "Controller (Xbox One For Windows)", "{P}", Xbox: true);
        Check(DrivingInput.FeedbackMessage(xbox, 1) == "Rumbling Controller (Xbox One For Windows) for one second." &&
              DrivingInput.FeedbackMessage(xbox, -3, (8u, unchecked((int)0x8007048F))).Contains("XInputSetState returned 0x8007048F"),
            "an Xbox controller's test is a rumble through XInput, not force feedback");
        File.WriteAllBytes(Path.Combine(game, GameSession.ProxyName), [1, 2, 3]);
        Check(GameSession.RendererSkipped(flat, "renderer") is { } foreign && foreign.Contains("Another d3d9.dll"), "without VR another mod's d3d9.dll is left alone and named");
        File.Delete(Path.Combine(game, GameSession.ProxyName));
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["RF1VR_VR"] = "1", ["RF1VR_ACTIVE"] = "1", ["XR_RUNTIME_JSON"] = @"C:\Rt\Ž\runtime.json", ["PATH"] = @"C:\Windows",
            ["RF1VR_BAD"] = "a\r\nRF1VR_INJECTED=1", ["RF1VR_SUPERVISOR"] = "1", ["RF1VR_EMPTY"] = null,
        };
        var envBytes = GameSession.SessionEnvironment(environment, 4321);
        Check(envBytes is [0xFF, 0xFE, ..], "the session settings file is UTF-16 with a byte order mark");
        Check(Encoding.Unicode.GetString(envBytes, 2, envBytes.Length - 2) == "RF1VR_SUPERVISOR=4321\r\nRF1VR_ACTIVE=1\r\nRF1VR_VR=1\r\nXR_RUNTIME_JSON=C:\\Rt\\Ž\\runtime.json\r\n",
            "the session settings file holds the supervisor, the RF1VR_ values and the runtime, nothing else and no line breaks inside a value");
        var proxyless = GameSession.Problem(request, null);
        Check(proxyless is not null, "a VR session needs the renderer (or the fake exe is refused first)");
        Check(Program.InstallProblem(false, Path.Combine(data, "no-such-folder")) is null, "uninstalling with a removed game folder is allowed");
    }

    private static void Presets()
    {
        var mod = new ModPreset(ModPresets.ModKey("Nordschleife.rfm"), SeatForward: 5, HudDistance: 150, Mirrors: 2);
        var car = new ModPreset(ModPresets.CarKey("nordschleife.rfm", @"GameData\Vehicles\A\B.veh"), SeatForward: -3, SeatUp: 2);
        var all = new List<ModPreset> { mod, car };
        var resolved = ModPresets.Resolve(all, "NORDSCHLEIFE.RFM", @"GAMEDATA\VEHICLES\A\B.VEH");
        Check(resolved is { SeatForward: -3, SeatUp: 2, HudDistance: 150, Mirrors: 2 }, "a car's preset wins over its mod's, gaps come from the mod");
        Check(ModPresets.Resolve(all, "Nordschleife.rfm", @"GameData\Vehicles\Other.veh") is { SeatForward: 5, SeatUp: null }, "another car gets the mod's preset");
        var environment = resolved.ProxyEnvironment();
        Check(environment["RF1VR_SEAT_CM"] == "0,2,-3" && environment["RF1VR_HUD_CM"] == "150,5,120,0", "presets become the proxy's settings");
        ModPresets.Save([.. all, new ModPreset("EMPTY.RFM"), mod with { SeatForward = 99 }]);
        var loaded = ModPresets.Load();
        Check(loaded.Count == 2 && loaded.Any(p => p.Key == car.Key), "empty and invalid presets are not saved");
    }

    private static void Window(string output)
    {
        using (var form = new MainForm { ShowInactive = true, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) })
        {
            form.Show();
            Application.DoEvents();
            Check(form.SectionHeaders.Count >= 10, "every page has collapsible sections");
            Check(form.SectionHeaders.Select(h => h.Title).Distinct().Count() == form.SectionHeaders.Count, "section titles are unique (they key the remembered state)");
            var start = (ComboBox)form.Controls.Find("Start", true).Single();
            var launchRace = (RadioButton)form.Controls.Find("Start-race", true).Single();
            launchRace.Checked = true;
            Check(start.SelectedItem is Option { Value: StartModes.Race }, "the Drive mode buttons update the existing startup choice");
            start.SelectedIndex = 0;
            Check(form.Controls.Find("Start-practice", true).Single() is RadioButton { Checked: true }, "restoring the startup choice selects the corresponding Drive mode button");
            Check(form.Tabs.TabPages.Cast<TabPage>().Select(p => p.Text).SequenceEqual(["Drive", "Mods", "Video", "VR", "Controls", "Advanced", "Logs"]) &&
                  new[] { "Recentre in VR", "In-game seat and HUD panel", "Driving controls", "Steering and force feedback" }.All(t => form.SectionHeaders.Any(h => h.Title == t)),
                "the Controls tab follows VR, with collapsible Recentre, Driving controls and Steering sections");
            Check(form.Controls.Find("RecenterShortcut", true).FirstOrDefault() is ShortcutBox { Text: "Ctrl+Delete" } && form.Controls.Find("RecenterKey", true).Length == 0,
                "the recentre shortcut moved to the Controls tab (Ctrl+Delete by default)");
            var invertVertical = (CheckBox)form.Controls.Find("ChaseInvertVertical", true).Single();
            var horizontalOnly = (CheckBox)form.Controls.Find("ChaseHorizontalOnly", true).Single();
            horizontalOnly.Checked = true;
            Check(form.SectionHeaders.Any(h => h.Title == "Chase camera") && !invertVertical.Enabled &&
                  form.Controls.Find("ChaseMaxDistance", true).Single() is NumericUpDown { Value: 0 },
                "the Chase camera section exposes the stock zoom limit and disables inversion in horizontal mode");
            horizontalOnly.Checked = false;
            foreach (TabPage page in form.Tabs.TabPages)
            {
                form.Tabs.SelectedTab = page;
                Application.DoEvents();
                using var bitmap = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(Path.Combine(output, $"launcher-{page.Text.ToLowerInvariant()}.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            form.Tabs.SelectedTab = form.Tabs.TabPages.Cast<TabPage>().First(p => p.Text == "Controls");
            Application.DoEvents();
            var panelKey = (Button)form.Controls.Find("PanelKey1", true).Single();
            var panelPad = (ComboBox)form.Controls.Find("PanelPad0", true).Single();
            Check(panelKey.Text == "Up arrow" && panelPad.Items.Count == PanelPad.Buttons.Length && panelPad.SelectedItem is Option { Value: "ls" },
                "the panel's keys and controller buttons start at the defaults");
            panelKey.PerformClick();
            var changed = form.CapturePanelKey(Keys.W) && panelKey.Text == "W";
            panelKey.PerformClick();
            form.CapturePanelKey(Keys.Return);
            form.CapturePanelKey(Keys.Escape);
            Check(changed && panelKey.Text == "W", "a panel key changes by clicking it and pressing the new key; Enter (the panel's save) is refused");
            var update = (Button)form.Controls.Find("UpdateAvailable", true).Single();
            var hiddenFirst = !update.Visible;
            form.ShowUpdate(new AppRelease("v9.9.9", new ReleaseVersion(9, 9, 9, ""), new Uri("https://github.com/preseznik/rFactor1VR/releases/tag/v9.9.9"), null));
            Application.DoEvents();
            var shown = update is { Visible: true, Text: "Update available: v9.9.9" } && update.Parent?.Name == "LauncherHeader" &&
                        update.Right <= form.Controls.Find("HelpAbout", true).Single().Left;
            using (var bitmap = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(Path.Combine(output, "launcher-update.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            form.ShowUpdate(null);
            Check(hiddenFirst && shown && !update.Visible, "a newer release shows an Update available button in the header, left of ?; none hides it");
            var rumble = (NumericUpDown)form.Controls.Find("PadRumble", true).Single();
            Check(rumble.Value == Choices.DefaultPadRumble && rumble.Increment == 10, "Controls shows the Xbox controller rumble at 300%");
            var engine = (NumericUpDown)form.Controls.Find("PadEngine", true).Single();
            var braking = (NumericUpDown)form.Controls.Find("PadBraking", true).Single();
            Check(engine.Value == 40 && braking.Value == 60 && engine.Increment == 5 && braking.Increment == 5 && engine.Enabled && braking.Enabled,
                "Controls shows engine and braking rumble at 40% and 60%");
            rumble.Value = 0;
            Check(!engine.Enabled && !braking.Enabled, "engine and braking rumble are greyed out while rumble is off");
            rumble.Value = Choices.DefaultPadRumble;
            var diagnostic = (CheckBox)form.Controls.Find("DiagnosticLogging", true).Single();
            var parts = new[] { "TraceRFactor", "CrashDump", "FileOpenLog" }.Select(n => (CheckBox)form.Controls.Find(n, true).Single()).ToList();
            Check(!diagnostic.Checked && parts.All(p => p.Checked && !p.Enabled) && form.SectionHeaders.Any(h => h.Title == "Diagnostic logging"),
                "the Logs tab has Diagnostic logging, off, with its three parts greyed out");
            diagnostic.Checked = true;
            parts[1].Checked = false;
            Check(parts.All(p => p.Enabled), "turning diagnostic logging on enables its parts");
            Check(form.CurrentChoicesForTest() is { DiagnosticLogging: true, TraceRFactor: true, CrashDump: false, FileOpenLog: true }, "the window's choices carry the diagnostic switches");
            parts[1].Checked = true;
            diagnostic.Checked = false;
            var headset = form.SectionHeaders.First(h => h.Title == "Headset");
            headset.Collapsed = true;
            form.Close();
        }
        using (var reopened = new MainForm { ShowInactive = true, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) })
        {
            reopened.Show();
            Application.DoEvents();
            Check(reopened.SectionHeaders.First(h => h.Title == "Headset").Collapsed && !reopened.SectionHeaders.First(h => h.Title == "In the cockpit").Collapsed,
                "a collapsed section stays collapsed after reopening; the others stay open");
            Check(reopened.SectionHeaders.All(h => !h.Text.StartsWith(h.Title, StringComparison.Ordinal)), "headings show a collapse marker, not plain bold text");
            reopened.Close();
        }
    }

    private static void Previews(string data)
    {
        var folder = Directory.CreateDirectory(Path.Combine(data, "preview-fixture")).FullName;
        var track = new PreviewSource(Path.Combine(folder, "test.scn"), true);
        var car = new PreviewSource(Path.Combine(folder, "fixture-car.veh"), false);
        var header = new byte[18];
        header[2] = 10; header[12] = 2; header[14] = 1; header[16] = 24; header[17] = 32;
        var tga = Path.Combine(folder, "testThmb.tga");
        File.WriteAllBytes(tga, [.. header, 0x81, 8, 24, 61]);
        using (var loaded = track.Load(folder))
            Check(loaded is Bitmap b && b.Size == new Size(2, 1) && b.GetPixel(1, 0).ToArgb() == Color.FromArgb(61, 24, 8).ToArgb(),
                "the selected track decodes its native run-length-encoded thumbnail");
        File.WriteAllBytes(Path.Combine(folder, "test_preview.png"), [0]);
        using (var fallback = track.Load(folder))
            Check(fallback is { Width: 2, Height: 1 }, "a corrupt preview falls back to the installed thumbnail");
        Check(!car.HasPreview(folder) && track.HasPreview(folder), "the preview scan finds missing artwork and preserves installed thumbnails");
        car.Import(folder, tga);
        using (var overridden = car.Load(folder))
            Check(overridden is { Width: 2, Height: 1 } && car.OverridePath(folder) != track.OverridePath(folder), "an imported image applies only to its selected content entry");
        var existing = SafeFiles.Sha256(car.OverridePath(folder));
        var kept = false;
        try { car.Import(folder, tga, replace: false); } catch (IOException) { kept = true; }
        Check(kept && car.HasPreview(folder) && SafeFiles.Sha256(car.OverridePath(folder)) == existing,
            "a bulk capture cannot replace artwork added before its image is saved");
        Check(DriveContentPicker.Matches(new Option(@"GameData\Vehicles\WRC\07267.veh", "Subaru Impreza"), "SUBARU 07267") &&
              !DriveContentPicker.Matches(new Option("07267.veh", "Subaru Impreza"), "SUBARU Civic"), "the picker filters by both display name and filename");
    }

    // A real install: the catalog behind the Drive tab, every mod's launch plan, and the window with it.
    private static void Install(string output, string game)
    {
        Check(Installations.Problem(game) is null, $"{game} is a supported install: {Installations.Problem(game)}");
        var profile = Installations.Profiles(game).FirstOrDefault();
        Check(profile is not null, "the install has a profile");
        var content = DriveContent.Load(game);
        Check(content.Mods.Count() >= 2 && content.Mods.First() is { File: DriveContent.QuickDrive, Label: DriveContent.NoModLabel }, "the mods are listed after None (any car on any track)");
        Check(DriveContent.CommandLineMod("none") == DriveContent.QuickDrive && DriveContent.CommandLineMod("QUICK") == DriveContent.QuickDrive &&
              DriveContent.CommandLineMod("Panoz.rfm") == "Panoz.rfm", "--mod none (or quick) means no mod");
        foreach (var item in content.Mods)
        {
            var car = content.Cars(item.File).FirstOrDefault();
            var track = content.Tracks(item.File, car?.Path).FirstOrDefault();
            if (car is null || track is null) { Check(item.File != DriveContent.QuickDrive, $"{item.Label} lists cars and tracks"); continue; }
            var plan = content.Plan(item.File, car.Path, track.Path, profile ?? "Player");
            Check(plan.Selection["Vehicle File"] == car.Path && plan.Selection["Scene File"] == track.Path &&
                  plan.Selection["Game Description"].Equals(item.File, StringComparison.OrdinalIgnoreCase), $"{item.Label}: the plan picks {car.Label} on {track.Label}");
            if (item.File == DriveContent.QuickDrive)
                Check(plan.QuickRfmName == QuickDriveRfm.FileName && plan.QuickRfm is { Length: > 0 } && QuickDriveRfm.IsQuickDrive(plan.QuickRfm) &&
                      plan.CareerFile == Path.Combine("UserData", profile ?? "Player", "RF1VR_Quick.cch") && plan.CareerVehicle == car.Path,
                    "a quick drive brings its own mod file");
            else
                Check(plan.QuickRfm is null && plan.CareerFile == Path.Combine("UserData", profile ?? "Player", Path.GetFileNameWithoutExtension(item.File) + ".cch") && plan.CareerVehicle == car.Path,
                    $"{item.Label}: the career file gets the car");
            Console.WriteLine($"  {item.Label}: {content.Cars(item.File).Count()} cars, {content.Tracks(item.File, null).Count()} tracks");
            var vr = LaunchPlan.Request(game, profile ?? "Player", true, content, item.File, car.Path, track.Path, new Choices(), [], driving: new DrivingControls());
            Check(vr.ProxyEnvironment is { } panel && panel["RF1VR_PANEL_KEYS"] == PanelKeys.Default && panel["RF1VR_PANEL_WHEEL"] == "0" &&
                  panel["RF1VR_SEAT_FOR"] == SeatPanelTarget.Text("All cars of " + item.Label) && vr.SeatPanel?.SeatKey == ModPresets.ModKey(item.File),
                $"{item.Label}: a VR launch gives the seat panel its keys and what it saves for");
            Check(vr.PadRumble == Choices.DefaultPadRumble && vr.PadEngine == Choices.DefaultPadEngine && vr.PadBraking == Choices.DefaultPadBraking &&
                  LaunchPlan.Request(game, profile ?? "Player", false, content, item.File, car.Path, track.Path, new Choices(PadRumble: 0), [], driving: new DrivingControls()).PadRumble == 0 &&
                  LaunchPlan.Request(game, profile ?? "Player", false, content, item.File, car.Path, track.Path, new Choices(PadEngine: 0, PadBraking: 25), [], driving: new DrivingControls()) is { PadEngine: 0, PadBraking: 25 },
                $"{item.Label}: launches carry the rumble settings");
            Check(vr is { TraceGame: false, FullDump: false, FileOpens: false } &&
                  LaunchPlan.Request(game, profile ?? "Player", false, content, item.File, car.Path, track.Path, new Choices(DiagnosticLogging: true, FileOpenLog: false), [], driving: new DrivingControls())
                      is { TraceGame: true, FullDump: true, FileOpens: false },
                $"{item.Label}: launches carry the diagnostic switches, only with diagnostic logging on");
        }

        LauncherSettings.Save(new Choices(AddedInstalls: [game], SelectedInstall: game));
        File.Delete(LauncherSettings.WindowPath);
        using var form = new MainForm { ShowInactive = true, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        form.Show();
        T Find<T>(string name) where T : Control => (T)form.Controls.Find(name, true).Single();
        var mod = Find<ComboBox>("Mod");
        var launch = Find<Button>("LaunchVR");
        for (var waited = 0; waited < 300 && !launch.Enabled; ++waited) { Application.DoEvents(); Thread.Sleep(100); }
        Check(launch.Enabled && mod.Items.Count == content.Mods.Count() && Find<ComboBox>("Car").Items.Count > 0 && Find<ComboBox>("Track").Items.Count > 0,
            "with an install the Drive tab fills in and Launch VR is enabled");
        Check(Find<ListView>("ModList").Items.Count == content.ModRows.Count(), "the Mods tab lists the install's mods");
        foreach (TabPage page in form.Tabs.TabPages)
        {
            if (page.Text is not ("Drive" or "Mods" or "VR" or "Controls")) continue;
            form.Tabs.SelectedTab = page;
            Application.DoEvents();
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(output, $"install-{page.Text.ToLowerInvariant()}.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        var profileName = Find<ComboBox>("Profile").SelectedItem is Option { Value: var chosen } ? chosen : profile;
        var controllerFile = profileName is null ? null : DrivingControls.ControllerFilePath(game, profileName);
        if (controllerFile is not null)
        {
            var range = DrivingControls.ReadNumber(GameTextFile.Load(controllerFile), "Steering Wheel Range");
            Check(range is not null && Find<NumericUpDown>("WheelRange").Value == range && !Find<NumericUpDown>("WheelRange").Enabled,
                "the Controls tab shows the profile's wheel range until its own settings are turned on");
            using var bindings = new DrivingControlsForm(new DrivingControls(), ControlsContext.Load(game, profileName));
            bindings.Show();
            var rows = (ListView)bindings.Controls.Find("BindingRows", true).Single();
            var accelerate = rows.Items.Cast<ListViewItem>().First(r => r.Text == "Accelerate");
            var expected = ControllerCodes.Describe(DrivingControls.ProfileBindings(GameTextFile.Load(controllerFile))["Accelerate"]);
            Check(rows.Items.Count == DrivingControls.Actions.Length && accelerate.SubItems[2].Text == expected && accelerate.SubItems[1].Text == "—",
                $"the bindings list shows every control with the profile's binding ({accelerate.SubItems[2].Text})");
            bindings.Close();
        }
        form.Close();
    }

    private static void Check(bool condition, string? detail = null, [CallerArgumentExpression(nameof(condition))] string? expression = null, [CallerLineNumber] int line = 0)
    {
        ++checks;
        if (condition) return;
        ++failures;
        Console.Error.WriteLine($"FAIL line {line}: {detail ?? expression}");
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
