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
            ResultsTests.Run(Directory.CreateDirectory(Path.Combine(data, "results")).FullName, (condition, detail) => Check(condition, detail));
            PresetTests.Run(Directory.CreateDirectory(Path.Combine(data, "presets")).FullName, (condition, detail) => Check(condition, detail));
            SetupTests.Run(Directory.CreateDirectory(Path.Combine(data, "setups")).FullName, (condition, detail) => Check(condition, detail));
            ReplayTests.Run(Directory.CreateDirectory(Path.Combine(data, "replays")).FullName, (condition, detail) => Check(condition, detail));
            ChampionshipTests.Run(Directory.CreateDirectory(Path.Combine(data, "championships")).FullName, (condition, detail) => Check(condition, detail));
            ContentCheckTests.Run(Directory.CreateDirectory(Path.Combine(data, "content-check")).FullName, (condition, detail) => Check(condition, detail));
            ControlsTests.Run(Directory.CreateDirectory(Path.Combine(data, "controls")).FullName, (condition, detail) => Check(condition, detail), game is null ? null : Installations.Normalize(game));
            ApplicationConfiguration.Initialize();
            Application.SetColorMode(SystemColorMode.Dark);
            UpdateTests.Run(output, (condition, detail) => Check(condition, detail));
            Previews(data);
            // A window exception fails the test.
            Application.ThreadException += (_, e) => { ++failures; Console.Error.WriteLine("FAIL (window): " + e.Exception); };
            FilterTests.Run(output, (condition, detail) => Check(condition, detail));
            OpenRFactorTests.Run(output, (condition, detail) => Check(condition, detail));
            MultiplayerTests.Run(data, (condition, detail) => Check(condition, detail));
            LiveBindingsTests.Run(output, (condition, detail) => Check(condition, detail));
            DepthTests.Run(output, (condition, detail) => Check(condition, detail));
            NeuralTests.Run(output, (condition, detail) => Check(condition, detail));
            Window(output);
            if (game is not null) Install(output, Installations.Normalize(game));
            ModernTests.Run(output, game is null ? null : Installations.Normalize(game), (condition, detail) => Check(condition, detail));
            GetModsTests.Browser(Directory.CreateDirectory(Path.Combine(output, "modern")).FullName, (condition, detail) => Check(condition, detail));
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
        Check(GameSession.AllCpusArgument == "+fullproc", "rFactor starts with +fullproc (all CPUs, not only the first)");
        SteamVrStartChecks();
        RatingsChecks();
        ScreenshotsChecks();
        ScreenshotSessionChecks();
        GetModsTests.Core((condition, detail) => Check(condition, detail));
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
        var chase = new ChaseCameraSettings(125, 150, InvertVertical: true, HorizontalOnly: true, MaxDistance: 8);
        LauncherSettings.Save(new Choices(ChaseCamera: chase));
        var chaseEnvironment = new Dictionary<string, string>();
        LauncherSettings.Load().ChaseCamera?.AddTo(chaseEnvironment);
        Check(LauncherSettings.Load().ChaseCamera == chase && chaseEnvironment.Count == 5 &&
              !chaseEnvironment.ContainsKey("RF1VR_CHASE_MOUSE") && chaseEnvironment["RF1VR_CHASE_MOUSE_SENS"] == "125" &&
              chaseEnvironment["RF1VR_CHASE_STICK_SENS"] == "150" && chaseEnvironment["RF1VR_CHASE_INVERT_Y"] == "1" &&
              chaseEnvironment["RF1VR_CHASE_HORIZONTAL"] == "1" && chaseEnvironment["RF1VR_CHASE_MAX_M"] == "8",
            "chase camera settings round-trip and reach the renderer in the requested units");
        foreach (var oldMode in new[] { "left", "always" })
        {
            var legacy = new { ChaseCamera = new { MouseMode = oldMode, MouseSensitivity = 175 } };
            File.WriteAllText(LauncherSettings.SettingsPath, System.Text.Json.JsonSerializer.Serialize(legacy));
            var old = LauncherSettings.Load().ChaseCamera;
            Check(old == new ChaseCameraSettings(MouseSensitivity: 175), $"old {oldMode} mode is ignored without losing mouse sensitivity");
        }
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
        Check(Installations.Home() is null, "a launcher outside an rFactor folder has no folder of its own to list");
        Check(string.Join("|", Installations.Listed(@"C:\Steam\rFactor", @"D:\rFactor", [@"d:\RFACTOR", @"E:\rF"])) == @"C:\Steam\rFactor|D:\rFactor|E:\rF",
            "Steam's copy, then the launcher's own rFactor folder, then added folders, each once");
        Check(string.Join("|", Installations.Listed(null, @"D:\rFactor", [])) == @"D:\rFactor", "without Steam, the launcher's own rFactor folder is listed");
        Check(string.Join("|", Installations.Listed(@"C:\Steam\rFactor", @"c:\steam\RFACTOR", [])) == @"C:\Steam\rFactor", "installed in Steam's copy, it is listed once");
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
              DrivingInput.FeedbackMessage(xbox, 2).StartsWith("Rumbling every connected controller like Controller (Xbox One For Windows)") &&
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
        UseWindowContext();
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
            Check(form.Tabs.TabPages.Cast<TabPage>().Select(p => p.Text).SequenceEqual(["Drive", "Times", "Setups", "Replays", "Championships", "Multiplayer", "Mods", "Video", "VR", "Controls", "Apps", "Advanced", "Logs"]) &&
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
            // The Times tab with results: bests, sessions, the selected race's standings and the player's laps.
            var timesShown = form.ShowTimesForTest(new ResultsLibrary([RaceResults.Parse(ResultsTests.Fixture(), Path.Combine(output, "fixture.xml"))!]));
            form.Tabs.SelectedTab = form.Tabs.TabPages.Cast<TabPage>().First(p => p.Text == "Times");
            Application.DoEvents();
            Check(timesShown == (1, 2, 2, 2), $"the Times tab lists one best, two sessions, and the race standings and laps (shown {timesShown})");
            var stats = form.StatsForTest(DrivingStats.ByTrack);
            Check(stats.Rows == 1 && stats.Summary.StartsWith("2 sessions (1 race"), $"the Times tab's statistics sum up the sessions per track ({stats.Summary})");
            form.StatsForTest(DrivingStats.ByCar);
            using (var bitmap = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(Path.Combine(output, "launcher-times-results.png"), System.Drawing.Imaging.ImageFormat.Png);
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
            var resolution = (ValueSlider)form.Controls.Find("VrResolution", true).Single();
            var resolutionLabel = form.Controls.Find("VrResolutionValue", true).Single();
            var shownAt = resolution.Value;
            resolution.Value = 83;
            var snapped = resolution.Value;
            var snappedText = resolutionLabel.Text;
            resolution.Value = 10;
            var bottom = resolution.Value;
            resolution.Value = shownAt;
            Check(shownAt == 100 && snapped == 85 && snappedText == "85%" && bottom == Choices.MinVrResolution && resolution.Track.TickStyle == TickStyle.BottomRight &&
                  form.Controls.Find("VrResolutionRow", true).Single() is SettingRow,
                $"VR resolution is a slider in 5% steps from 50% to 150%, its value beside it (100; 83 → {snapped} '{snappedText}'; 10 → {bottom})");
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
        UseWindowContext();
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
        Check(PreviewSource.ShowroomCrop(640, 480) == new System.Drawing.Rectangle(128, 150, 512, 264),
            "a showroom preview starts under the money buttons, so a saloon's roof is in it");
        Check(PreviewSource.ShowroomCrop(1280, 960) is { Right: <= 1280, Bottom: <= 960 } big && big.Width == 1024 && big.Height == 528,
            "the showroom crop scales with the frame and stays inside it");
        Check(DriveContentPicker.Matches(new Option(@"GameData\Vehicles\WRC\07267.veh", "Subaru Impreza"), "SUBARU 07267") &&
              !DriveContentPicker.Matches(new Option("07267.veh", "Subaru Impreza"), "SUBARU Civic"), "the picker filters by both display name and filename");
        Check(DriveContentPicker.Matches(new Option("07267.veh", "Subaru Impreza"), "solberg wrc", "Subaru Impreza Petter Solberg 2007 WRC") &&
              !DriveContentPicker.Matches(new Option("07267.veh", "Subaru Impreza"), "solberg gt", "Subaru Impreza Petter Solberg 2007 WRC") &&
              DriveSearch.Find([new Option("a.veh", "Alpha"), new Option("b.veh", "Beta")], "  ", null).Count == 0 &&
              DriveSearch.Find([new Option("a.veh", "Alpha"), new Option("b.veh", "Beta")], "ALPHA", null) is [{ Label: "Alpha" }],
            "the find boxes and the picker also find a car by its other words (team, driver, class), every word typed, in any case");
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
            if (item.File == DriveContent.QuickDrive)
            {
                var choices = new Choices().With(new InstallChoice(game, Video: new(DesktopFilter: "muted", VrFilter: "vivid")));
                Check(vr.ProxyEnvironment?.ContainsKey("RF1VR_APPS") == false && !new Choices(AppsEdge: 4).Valid,
                    "Apps default to off and reject unknown edges");
                for (var edge = 0; edge < 4; edge++)
                {
                    var apps = LaunchPlan.Request(game, profile ?? "Player", false, content, item.File, car.Path, track.Path,
                        choices with { Apps = true, AppsEdge = edge, FloatingApps = edge != 1 }, [], driving: new DrivingControls());
                    Check(apps.SeatPanel != null && apps.ProxyEnvironment is { } env && env["RF1VR_APPS"] == (edge + 1).ToString() &&
                        env["RF1VR_FLOATING_APPS"] == (edge == 1 ? "0" : "1") &&
                        env["RF1VR_D3D9ON12"] == "1" && !env.ContainsKey("RF1VR_EYE_PERCENT"), $"Desktop Apps uses the {Choices.Edges[edge]} edge");
                }
                string? Filter(bool stereo) => LaunchPlan.Request(game, profile ?? "Player", stereo, content, item.File, car.Path,
                    track.Path, choices, [], driving: new DrivingControls()).ProxyEnvironment?.GetValueOrDefault("RF1VR_FILTER");
                Check(vr.ProxyEnvironment?.ContainsKey("RF1VR_FILTER") == false && Filter(false) == Filters.Load("muted").RendererValue() &&
                      Filter(true) == Filters.Load("vivid").RendererValue(), "Default, desktop and VR launch plans select the right filter");
            }
            Check(vr.ProxyEnvironment is { } panel && panel["RF1VR_PANEL_KEYS"] == PanelKeys.Default && panel["RF1VR_PANEL_WHEEL"] == "0" &&
                  panel["RF1VR_SEAT_FOR"] == SeatPanelTarget.Text("All cars of " + item.Label) && vr.SeatPanel?.SeatKey == ModPresets.ModKey(item.File),
                $"{item.Label}: a VR launch gives the seat panel its keys and what it saves for");
            Check(vr.ProxyEnvironment?["RF1VR_EYE_PERCENT"] == "100" &&
                  LaunchPlan.Request(game, profile ?? "Player", true, content, item.File, car.Path, track.Path, new Choices(VrResolutionPercent: 75), [], driving: new DrivingControls())
                      .ProxyEnvironment?["RF1VR_EYE_PERCENT"] == "75" &&
                  LaunchPlan.Request(game, profile ?? "Player", false, content, item.File, car.Path, track.Path, new Choices(), [], driving: new DrivingControls())
                      .ProxyEnvironment?.ContainsKey("RF1VR_EYE_PERCENT") != true &&
                  new Choices(VrResolutionPercent: 49) is { Valid: false } && new Choices(VrResolutionPercent: 151) is { Valid: false },
                $"{item.Label}: a VR launch carries the VR resolution (50-150%)");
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
        UseWindowContext();
        using var form = new MainForm { ShowInactive = true, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        form.Show();
        T Find<T>(string name) where T : Control => (T)form.Controls.Find(name, true).Single();
        var mod = Find<ComboBox>("Mod");
        var launch = Find<Button>("LaunchVR");
        for (var waited = 0; waited < 300 && !launch.Enabled; ++waited) { Application.DoEvents(); Thread.Sleep(100); }
        Check(launch.Enabled && mod.Items.Count == content.Mods.Count() && Find<ComboBox>("Car").Items.Count > 0 && Find<ComboBox>("Track").Items.Count > 0,
            "with an install the Drive tab fills in and Launch VR is enabled");
        Check(Find<ListView>("ModList").Items.Count == content.ModRows.Count(), "the Mods tab lists the install's mods");
        Find<ComboBox>("DesktopFilter").SelectedIndex = 1;
        Find<ComboBox>("VrFilter").SelectedIndex = 2;
        Find<CheckBox>("LiveFilters").Checked = true;
        Check(form.CurrentChoicesForTest().For(game).Video is { DesktopFilter: "natural", VrFilter: "vivid", LiveFilters: true } &&
            Find<Button>("GraphicsProfiles").Enabled && Find<Button>("DesktopDepth").Enabled && Find<Button>("VrDepth").Enabled,
            "Classic saves both filter selections and live switching, with separate depth editors");
        DepthTests.CheckProfileUi(game,form.CurrentChoicesForTest,form.ApplyGraphicsProfile,(ok,detail) => Check(ok,detail));
        var driveBest = Find<Label>("DriveBest");
        for (var waited = 0; waited < 100 && driveBest.Text.Length == 0; ++waited) { Application.DoEvents(); Thread.Sleep(100); }
        Check(driveBest.Text.Length > 0 && Directory.Exists(ResultsArchive.Folder(game)) == Directory.Exists(ResultsArchive.GameFolder(game)),
            $"the install's results are archived and the Drive tab shows the best lap line ({driveBest.Text})");

        // Race settings: the profile's, and only what is changed here goes into the launch.
        var profileFile = Find<ComboBox>("Profile").SelectedItem is Option { Value: var driver } ? Installations.PlayerFilePath(game, driver) : null;
        var raceProfile = profileFile is null ? new RaceSettings() : RaceSettings.FromPlayer(profileFile);
        var opponents = Find<NumericUpDown>("RaceOpponents");
        Check(raceProfile.Opponents is null ? !opponents.Enabled : opponents.Enabled && opponents.Value == raceProfile.Opponents.Value,
            "the Drive tab shows the profile's race settings");
        Check(form.RaceChangesForTest().Count == 0, "unchanged race settings write nothing");
        var startClock = Find<ValueSlider>("RaceStartTime");
        var timeMode = Find<ComboBox>("TimeMode");
        if (startClock.Enabled && Find<RadioButton>("Start-practice").Checked)
        {
            var original = startClock.Value;
            var mode = timeMode.SelectedIndex;
            startClock.Value = original == 865 ? 864 : 865;
            Check(timeMode.SelectedIndex == 0 && form.RaceChangesForTest().Single().Key == "Practice1StartingTime",
                "the Drive time slider changes the practice start independently");
            startClock.Value = original;
            timeMode.SelectedIndex = mode;
        }
        if (opponents.Enabled)
        {
            var before = opponents.Value;
            opponents.Value = before == 12 ? 13 : 12;
            Check(form.RaceChangesForTest() is { Count: 1 } changed && changed["QUICK Opponents"] == opponents.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "a changed race setting goes into the launch");
            opponents.Value = before;
        }

        // Ratings: the Drive tab's car and track cards set them; the selected one's shows.
        {
            var ratedCar = Find<ComboBox>("Car").SelectedItem as Option;
            var circles = Find<RatingCircles>("CarRating");
            var shownFirst = circles.Value == Ratings.Get(ratedCar?.Value, false) && circles.Visible == (ratedCar is not null);
            circles.Rate(4);
            var saved = Ratings.Get(ratedCar?.Value, false);
            circles.Rate(4);
            var cleared = Ratings.Get(ratedCar?.Value, false);
            Find<RatingCircles>("TrackRating").Rate(2);
            var track2 = Ratings.Get((Find<ComboBox>("Track").SelectedItem as Option)?.Value, true);
            Find<RatingCircles>("TrackRating").Rate(2);
            Check(shownFirst && ratedCar is not null && saved == 4 && cleared == 0 && circles.Value == 0 && track2 == 2,
                $"the Drive tab's cards rate the selected car and track (car 4 → {saved}, again → {cleared}; track 2 → {track2})");
        }

        // A preset brings back the series, car and track.
        var carBox = Find<ComboBox>("Car");
        var savedCar = carBox.SelectedItem as Option;
        form.SaveDrivePresetForTest("Self-test preset");
        Check(DrivePresets.Load().SingleOrDefault() is { Name: "Self-test preset" } savedPreset && savedPreset.Car == savedCar?.Value &&
              Find<ComboBox>("DrivePreset").SelectedItem is Option { Value: "Self-test preset" }, "Save as… stores the Drive tab's choices under a name");
        if (carBox.Items.Count > 1)
        {
            carBox.SelectedIndex = carBox.SelectedIndex == 0 ? 1 : 0;
            Find<ComboBox>("DrivePreset").SelectedIndex = 0;
            form.ApplyDrivePresetForTest("Self-test preset");
            Check(carBox.SelectedItem is Option presetCar && presetCar.Value == savedCar?.Value, "choosing the preset selects its car again");
        }
        form.DeleteDrivePresetForTest();
        Check(DrivePresets.Load().Count == 0 && Find<ComboBox>("DrivePreset").SelectedIndex == 0, "a preset is deleted");

        // Setups: the profile's, per track; which fit the selected car; a copy renamed and deleted again.
        var setupsRoot = Setups.SettingsRoot(game, SelectedProfile(form) ?? profile ?? "Player");
        form.Tabs.SelectedTab = form.Tabs.TabPages.Cast<TabPage>().First(p => p.Text == "Setups"); // its lists get their windows
        Application.DoEvents();
        var onDisk = Setups.Load(setupsRoot).Setups;
        Check(Wait(form.LoadSetupsForTest()) == onDisk.Count, $"the Setups tab reads the profile's {onDisk.Count} saved setups");
        var all = form.SetupsViewForTest("", fitOnly: false);
        Check(all.Shown == onDisk.Count, $"All tracks lists every setup ({all.Summary})");
        var fitting = form.SetupsViewForTest("", fitOnly: true);
        Check(fitting.Shown <= all.Shown && (fitting.Shown == all.Shown || fitting.Summary.Contains("for other cars hidden")),
            $"only the setups that fit the selected car can be shown ({fitting.Summary})");
        if (onDisk.FirstOrDefault(s => !s.Encrypted && onDisk.Count(o => o.Folder == s.Folder && !o.Encrypted) > 1) is { } sample)
        {
            var folder = form.SetupsViewForTest(sample.Folder, fitOnly: false);
            Check(folder.Shown == onDisk.Count(s => s.Folder.Equals(sample.Folder, StringComparison.OrdinalIgnoreCase)), $"one track's setups ({sample.Folder})");
            var partner = onDisk.First(s => s.Folder == sample.Folder && s.Path != sample.Path && !s.Encrypted);
            var rows = form.SelectSetupForTest(sample.Name, partner.Name);
            Check(rows > 0 && form.SetupTitleForTest.StartsWith(sample.Name), $"a setup's values are listed against another ({rows} rows: {form.SetupTitleForTest})");
            Find<CheckBox>("SetupDifferences").Checked = true;
            var differing = form.SelectSetupForTest(sample.Name, partner.Name);
            Check(differing == Setups.Compare(sample, partner).Count(r => r.Differs && (!(r.Left?.AtDefault ?? true) || !(r.Right?.AtDefault ?? true))),
                $"Only values that differ leaves the differences ({differing})");
            Find<CheckBox>("SetupDifferences").Checked = false;
            Wait(form.CopySetupForTest(sample.Folder, "Self-test copy"));
            var copy = Path.Combine(setupsRoot, sample.Folder, "Self-test copy.svm");
            Check(File.Exists(copy) && File.ReadAllBytes(copy).AsSpan().SequenceEqual(File.ReadAllBytes(sample.Path)), "Duplicate copies a setup within its track");
            Wait(form.RenameSetupForTest("Self-test renamed"));
            var renamed = Path.Combine(setupsRoot, sample.Folder, "Self-test renamed.svm");
            Check(!File.Exists(copy) && File.Exists(renamed), "Rename renames the selected setup (the copy stays selected)");
            Wait(form.DeleteSetupForTest());
            Check(!File.Exists(renamed) && Setups.Load(setupsRoot).Setups.Count == onDisk.Count, "Delete removes it again");
            form.SelectSetupForTest(sample.Name, partner.Name);
        }
        // Content check: what the Mods tab shows is what ContentCheck finds.
        form.Tabs.SelectedTab = form.Tabs.TabPages.Cast<TabPage>().First(p => p.Text == "Mods");
        Application.DoEvents();
        var expectedProblems = content.CheckContent();
        var contentChecked = Wait(form.CheckContentForTest());
        var rescanned = Wait(form.RescanContentForTest());
        Check(rescanned == "No cars, tracks or mods were added or removed.", $"Refresh content reads the install again ({rescanned})");
        Check(contentChecked.Rows == expectedProblems.Count && contentChecked.Summary.Length > 0, $"the Mods tab checks the install's content ({contentChecked.Summary})");

        // Replays: the install's, named from its content; an auto-named one is kept, then deleted.
        var replayFolder = Replays.Folder(game);
        var toban = content.ReplayTrack("TOBAN_SHORT.SCN");
        var replayName = (toban?.TrackName ?? "Self-test track") + " 99";
        var replayPath = Path.Combine(replayFolder, replayName + Replays.Extension);
        var replayCar = content.Cars(DriveContent.QuickDrive).Select(c => Path.GetFileName(c.Path)).First();
        Directory.CreateDirectory(replayFolder);
        File.WriteAllBytes(replayPath, ReplayTests.Fixture("SelfTest.rfm", "TOBAN_SHORT.SCN",
            [new(0, "Self-test driver", replayCar, "selftest.dds"), new(3, "Self-test rival", replayCar, "rival.dds"), new(104, "Self-test pacer", replayCar, "pace.dds")], 4, 99));
        form.Tabs.SelectedTab = form.Tabs.TabPages.Cast<TabPage>().First(p => p.Text == "Replays");
        Application.DoEvents();
        var replaysOnDisk = Replays.Load(replayFolder);
        Check(Wait(form.LoadReplaysForTest()) == replaysOnDisk.Replays.Count, $"the Replays tab reads the install's {replaysOnDisk.Replays.Count} replay(s)");
        var replayView = form.ReplaysViewForTest("Self-test rival");
        Check(replayView.Shown == 1 && replayView.Leftovers.Length > 0 == replaysOnDisk.Leftovers.Count > 0,
            $"the filter finds a replay by a driver's name; unfinished recordings are offered for removal ({replayView.Summary} {replayView.Leftovers})");
        var picked = form.SelectReplayForTest(replayName);
        Check(picked.Cars == 3 && picked.Title.StartsWith(replayName + ": " + (toban?.Label ?? "TOBAN_SHORT") + ", 2 car(s) and the safety car") &&
              picked.CanKeep == (toban is not null) && form.SelectedReplayRowForTest(3) == content.ReplayCar(replayCar) &&
              form.SelectedReplayRowForTest(4) == "2" && form.SelectedReplayRowForTest(5) == "1:35",
            $"a replay shows its track, car, length and cars, the safety car apart ({picked.Title})");
        Check(form.ReplaysViewForTest("Self-test pacer").Shown == 0, "the filter does not find a replay by its safety car's borrowed driver");
        form.ReplaysViewForTest("Self-test rival");
        form.SelectReplayForTest(replayName);
        using (var bitmap = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(output, "install-replays.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        if (toban is not null)
        {
            Wait(form.KeepReplayForTest());
            var keptName = form.SelectedReplayRowForTest(0);
            Check(!File.Exists(replayPath) && keptName is not null && File.Exists(Path.Combine(replayFolder, keptName + Replays.Extension)) &&
                  !Replays.AutoNamed(keptName, toban.Value.TrackName), $"Keep renames an auto-named replay after its date ({keptName})");
        }
        Wait(form.DeleteReplayForTest());
        Check(!File.Exists(replayPath) && Replays.Load(replayFolder).Replays.Count == replaysOnDisk.Replays.Count - 1, "Delete removes the replay again");
        form.ReplaysViewForTest("");

        // Screenshots: the Replays tab counts the install's and says what takes them.
        var shotFolder = Screenshots.Folder(game);
        var shotPath = Path.Combine(shotFolder, "rF1VR-selftest-classic.jpg");
        try
        {
            Directory.CreateDirectory(shotFolder);
            using (var picture = new Bitmap(320, 180)) picture.Save(shotPath, System.Drawing.Imaging.ImageFormat.Jpeg);
            var shotsOnDisk = Screenshots.Load(shotFolder);
            var shotsShown = Wait(form.LoadScreenshotsForTest());
            Check(shotsShown.Summary.StartsWith(Screenshots.Summary(shotsOnDisk.Count, shotsOnDisk.Sum(s => s.Size))) && shotsShown.Summary.Contains(shotFolder) &&
                  shotsShown.Newest && shotsShown.HowTo == Screenshots.HowTo(Screenshots.Control(game, SelectedProfile(form))),
                $"the Replays tab counts the install's screenshots and says what takes them ({shotsShown.Summary} {shotsShown.HowTo})");
        }
        finally { File.Delete(shotPath); }

        // Get mods…: the Mods tab opens the mod sites' browser in a window of its own (once).
        var getModsButton = Find<Button>("GetMods");
        var getMods = form.OpenGetModsForTest();
        Check(getModsButton.Text == "Get mods…" && getMods is { IsVisible: true } && getMods.Browser is not null && form.OpenGetModsForTest() == getMods,
            "the Mods tab's Get mods… opens the mod sites' browser in a window of its own, once");
        getMods?.Close();
        var replayOptions = profileFile is null ? new ReplaySettings() : ReplaySettings.FromPlayer(profileFile);
        var quality = Find<ComboBox>("ReplayQuality");
        Check(replayOptions.Quality is null ? !quality.Enabled : quality.SelectedItem is Option { Value: var shownQuality } && shownQuality == replayOptions.Quality.ToString(),
            "the Replays tab shows the profile's replay quality");
        Check(form.ProfileChangesForTest().Count == 0, "unchanged replay options write nothing");
        if (replayOptions.Quality is { } qualityBefore && quality.Enabled)
        {
            quality.SelectedIndex = qualityBefore == 2 ? 3 : 2;
            Check(form.ProfileChangesForTest() is { Count: 1 } replayChange && replayChange["Replay Fidelity"] == quality.SelectedIndex.ToString(),
                "a changed replay option goes into the launch");
            quality.SelectedIndex = qualityBefore;
        }
        foreach (TabPage page in form.Tabs.TabPages)
        {
            if (page.Text is not ("Drive" or "Times" or "Setups" or "Mods" or "VR" or "Controls")) continue;
            form.Tabs.SelectedTab = page;
            Application.DoEvents();
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(output, $"install-{page.Text.ToLowerInvariant()}.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        // The Drive tab's lower part: the race settings.
        var drivePage = form.Tabs.TabPages.Cast<TabPage>().First(p => p.Text == "Drive");
        form.Tabs.SelectedTab = drivePage;
        Application.DoEvents();
        drivePage.ScrollControlIntoView(Find<SectionHeader>("SectionRacesettings"));
        drivePage.AutoScrollPosition = new Point(0, Find<SectionHeader>("SectionRacesettings").Top - drivePage.AutoScrollPosition.Y - 40);
        Application.DoEvents();
        using (var bitmap = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(output, "install-drive-race.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        drivePage.AutoScrollPosition = Point.Empty;
        // The Setups tab's lower part: the selected setup's values against another.
        var setupsPage = form.Tabs.TabPages.Cast<TabPage>().First(p => p.Text == "Setups");
        form.Tabs.SelectedTab = setupsPage;
        Application.DoEvents();
        setupsPage.AutoScrollPosition = new Point(0, Find<SectionHeader>("SectionSetupvalues").Top - setupsPage.AutoScrollPosition.Y - 40);
        Application.DoEvents();
        using (var bitmap = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(output, "install-setups-values.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        setupsPage.AutoScrollPosition = Point.Empty;
        // The Replays tab's lower part: the profile's replay options.
        var replaysPage = form.Tabs.TabPages.Cast<TabPage>().First(p => p.Text == "Replays");
        form.Tabs.SelectedTab = replaysPage;
        Application.DoEvents();
        replaysPage.AutoScrollPosition = new Point(0, Find<SectionHeader>("SectionRecording").Top - replaysPage.AutoScrollPosition.Y - 40);
        Application.DoEvents();
        using (var bitmap = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(output, "install-replays-recording.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        replaysPage.AutoScrollPosition = Point.Empty;

        // Championships: one made from the Drive tab's series, car and track, a second round added and
        // moved, round 1 raced from a results file as the game writes it, then renamed and deleted.
        var championshipsPage = form.Tabs.TabPages.Cast<TabPage>().First(p => p.Text == "Championships");
        form.Tabs.SelectedTab = championshipsPage;
        Application.DoEvents();
        var championshipsBefore = Championships.Load().Count;
        string? Value(string name) => (Find<ComboBox>(name).SelectedItem as Option)?.Value;
        var created = form.NewChampionshipForTest("Self-test championship");
        Check(created is { Rounds.Count: 1 } && created.Mod == Value("Mod") && created.Car == Value("Car") && created.Rounds[0].Track == Value("Track") &&
              Championships.Load().Count == championshipsBefore + 1, "New… starts a championship with the Drive tab's series, car and track as round 1");
        if (created is not null)
        {
            var secondTrack = content.Tracks(created.Mod, created.Car).Select(t => t.Path).FirstOrDefault(t => !t.Equals(created.Rounds[0].Track, StringComparison.OrdinalIgnoreCase));
            if (secondTrack is not null)
            {
                var added = form.AddRoundForTest(secondTrack);
                Check(added is { Rounds.Count: 2 } && added.Rounds[1].Track == secondTrack, "Add round puts a track of the series last");
                var moved = form.MoveRoundForTest(1, -1);
                Check(moved?.Rounds[0].Track == secondTrack && form.MoveRoundForTest(0, 1)?.Rounds[1].Track == secondTrack, "Move up and Move down reorder the rounds");
                // The Drive tab elsewhere: Start round sets it to the round's track.
                var trackBox = Find<ComboBox>("Track");
                for (var i = 0; i < trackBox.Items.Count; ++i)
                    if (trackBox.Items[i] is Option { Value: var v } && v.Equals(secondTrack, StringComparison.OrdinalIgnoreCase)) { trackBox.SelectedIndex = i; break; }
                Find<ComboBox>("Start").SelectedIndex = 0;
            }
            Check(form.StartRoundEnabledForTest && form.StartRoundTextForTest == "Start round 1", $"the next round can be started ({form.StartRoundTextForTest})");
            Check(form.PrepareRoundForTest() == 0 && Value("Track") == created.Rounds[0].Track && Value("Start") == StartModes.Race && Value("Car") == created.Car,
                "Start round sets the Drive tab to the round's series, car and track, in a race");
            var resultsTrack = content.ResultsTrack(created.Rounds[0].Track) ?? "Self-test track";
            var vehFile = DriveContent.ResultsCar(created.Car)!;
            var launched = DateTimeOffset.Now - TimeSpan.FromMinutes(30);
            var raceFile = ChampionshipTests.Race(Path.Combine(output, "championship-race.xml"), launched + TimeSpan.FromMinutes(4), resultsTrack, drivers:
                [ChampionshipTests.Driver("Self-test rival", 1), ChampionshipTests.Driver("Self-test driver", 2, player: true, car: vehFile), ChampionshipTests.Driver("Self-test third", 3, "DNF")]);
            var raced = form.FinishRoundForTest(launched, new ResultsLibrary([raceFile]));
            Check(raced is { Raced: 1 } && raced.Rounds[0].Result?.Player is { Position: 2 } && raced.NextRound == (secondTrack is null ? -1 : 1),
                "after the session the round takes its race from the results");
            form.SelectRoundForTest(0);
            Application.DoEvents();
            var view = form.ChampionshipViewForTest();
            Check(view.Standings == 3 && form.ChampionshipCellForTest("standings", 0, 1) == "Self-test rival" && form.ChampionshipCellForTest("standings", 1, 3) == "18" &&
                  form.ChampionshipCellForTest("standings", 2, 7) == "DNF" && view.Summary.Contains($"1 of {raced?.Rounds.Count} round(s) raced") && view.Summary.Contains("7 behind"),
                $"the standings follow the round's result ({view.Summary})");
            Check(view.ResultRows == 3 && form.ChampionshipCellForTest("result", 1, 6) == "18" && form.ChampionshipCellForTest("result", 2, 5) == "DNF" &&
                  form.ChampionshipCellForTest("rounds", 0, 3) == "P2" && form.ChampionshipCellForTest("rounds", 0, 2) == "Self-test rival",
                $"a raced round shows its result ({view.RoundTitle})");
            using (var bitmap = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(Path.Combine(output, "install-championships.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            championshipsPage.AutoScrollPosition = new Point(0, Find<SectionHeader>("SectionChampionshipstandings").Top - championshipsPage.AutoScrollPosition.Y - 40);
            Application.DoEvents();
            using (var bitmap = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(Path.Combine(output, "install-championships-standings.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            championshipsPage.AutoScrollPosition = Point.Empty;
            if (secondTrack is not null)
            {
                var unraced = form.FinishRoundForTest(DateTimeOffset.Now, ResultsLibrary.Empty);
                Check(unraced is { Raced: 1, NextRound: 1 } && unraced.Rounds[1].Launched is null, "a round whose session brought no race is still to be raced");
            }
            Check(form.ClearRoundForTest(0) is { Raced: 0, NextRound: 0 } cleared && cleared.Rounds[0].Launched is null, "Clear result sets a round back to be raced");
            form.RenameChampionshipForTest("Self-test cup");
            Check(form.SelectedChampionshipForTest()?.Name == "Self-test cup" && Championships.Find(Championships.Load(), "Self-test championship") is null,
                "Rename keeps the championship under its new name");
            form.DeleteChampionshipForTest();
            Check(Championships.Load().Count == championshipsBefore && form.SelectedChampionshipForTest() is null, "Delete removes the championship");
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
            LiveBindings(game, profileName!, controllerFile, output);
        }
        form.Close();
    }

    // Edit bindings lights each binding up while its input is pressed: bright where a launcher session
    // uses it, dim where it does not, with how far in the Live column (levels given here, not read).
    private static void LiveBindings(string game, string profileName, string controllerFile, string output)
    {
        var wheel = new DrivingBinding { Action = "Steer Left", DeviceId = "{RF1VR-SELF-TEST-WHEEL}", Device = "Self-test wheel", Product = "{RF1VR-SELF-TEST}", Input = "X-", Rest = "centre" };
        var launcherSet = new DrivingControls { Enabled = true };
        launcherSet.Assign(wheel);
        var context = ControlsContext.Load(game, profileName);
        var profileKeys = DrivingControls.FromControllerFile(GameTextFile.Load(controllerFile), context.Connected).Bindings
            .Where(b => b.Keyboard).Select(b => b.Action).ToHashSet();
        using var dialog = new DrivingControlsForm(launcherSet, context);
        dialog.Show();
        Application.DoEvents();
        var rows = (ListView)dialog.Controls.Find("BindingRows", true).Single();
        double? turned(DrivingBinding b) => b.DeviceId == wheel.DeviceId ? 0.62 : b.Keyboard && b.Action is "Steer Left" or "Accelerate" ? 1 : 0;
        var steer = dialog.LiveForTest("Steer Left", turned);
        Check(steer == (2, 2, profileKeys.Contains("Steer Left") ? 1 : 0, "62%"),
            $"a launcher binding lights up with its control and travel, the profile's under it dimly ({steer})");
        var accelerate = dialog.LiveForTest("Accelerate", turned);
        Check(accelerate == (profileKeys.Contains("Accelerate") ? (2, 0, 2, "On") : (0, 0, 0, "")), $"the profile's key lights up where no launcher binding replaces it ({accelerate})");
        var brake = dialog.LiveForTest("Brake", turned);
        Check(brake == (0, 0, 0, ""), $"a control whose input is not pressed stays dark ({brake})");
        var steerRow = rows.Items.Cast<ListViewItem>().First(r => r.Text == "Steer Left");
        Check(steerRow.SubItems[4].Text == "62%" && rows.OwnerDraw, "the Live column shows the travel, and the list draws the lit cells");
        var unplugged = dialog.LiveForTest("Steer Left", b => b.DeviceId == wheel.DeviceId ? double.NaN : 0);
        Check(unplugged == (0, 0, 0, "Not connected"), $"a launcher binding on a missing controller says so ({unplugged})");
        var released = dialog.LiveForTest("Steer Left", _ => 0);
        Check(released == (0, 0, 0, "") && steerRow.SubItems[4].Text == "", $"released, the row goes dark again ({released})");
        ((CheckBox)dialog.Controls.Find("BindingsEnabled", true).Single()).Checked = false;
        var profileOnly = dialog.LiveForTest("Steer Left", turned);
        Check(profileOnly == (profileKeys.Contains("Steer Left") ? (2, 1, 2, "On") : (0, 1, 0, "")),
            $"with the launcher's bindings off, the profile's is the one used ({profileOnly})");
        ((CheckBox)dialog.Controls.Find("BindingsEnabled", true).Single()).Checked = true;
        var accelerateRow = rows.Items.Cast<ListViewItem>().First(r => r.Text == "Accelerate");
        accelerateRow.Selected = true;
        rows.TopItem = rows.Items[0];
        dialog.LiveForTest("Steer Left", turned);
        Toolbars(dialog, rows, "default size");
        Snap(dialog, Path.Combine(output, "install-bindings-live.png"));
        dialog.ClientSize = new Size(1, dialog.ClientSize.Height); // as narrow as it goes: the buttons wrap
        Toolbars(dialog, rows, "narrowest");
        Snap(dialog, Path.Combine(output, "install-bindings-narrow.png"));
        dialog.Close();
    }

    // Each toolbar row is as tall as its lines of buttons, with its caption level with the first line,
    // and the list has the rest of the window.
    private static void Toolbars(Form dialog, ListView rows, string size)
    {
        for (var i = 0; i < 5; ++i) { Application.DoEvents(); Thread.Sleep(20); }
        foreach (var name in new[] { "BindingSetup", "BindingSelection", "BindingProfiles" })
        {
            var row = (TableLayoutPanel)dialog.Controls.Find(name, true).Single();
            var actions = (FlowLayoutPanel)dialog.Controls.Find(name + "Actions", true).Single();
            var caption = row.Controls.OfType<Label>().Single();
            var buttons = actions.Controls.Cast<Control>().ToList();
            var bottom = buttons.Max(b => b.Bottom + b.Margin.Bottom);
            var first = buttons[0];
            var middle = caption.Top + caption.Height / 2;
            var shown = buttons.All(b => b.Right <= actions.Width && b.Bottom <= actions.Height) && actions.Bottom <= row.Height &&
                        row.Parent is { } parent && row.Bottom <= parent.ClientSize.Height;
            Check(shown && Math.Abs(actions.Height - bottom) <= 2 && Math.Abs(row.Height - bottom) <= 2 && middle >= first.Top && middle <= first.Bottom,
                $"{size}: the {caption.Text} row is as tall as its buttons ({row.Height} for {bottom}) with its caption beside the first ({middle} in {first.Top}..{first.Bottom})");
        }
        Check(rows.Height >= 200, $"{size}: the bindings list has the room the toolbars leave ({rows.Height})");
    }

    // DrawToBitmap leaves a list view blank: the window draws itself, as on screen.
    private static void Snap(Form form, string path)
    {
        for (var i = 0; i < 5; ++i) { Application.DoEvents(); Thread.Sleep(20); }
        using var bitmap = new Bitmap(form.Width, form.Height);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var hdc = graphics.GetHdc();
            try { PrintWindow(form.Handle, hdc, 2); } // PW_RENDERFULLCONTENT
            finally { graphics.ReleaseHdc(hdc); }
        }
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(nint window, nint hdc, uint flags);

    // Without Application.Run, each DoEvents is the outermost message loop, and leaving it puts a
    // plain context back on the thread: the window's awaits would then resume on the thread pool and
    // fill its lists from there, which can count a list's items twice. With automatic installs off,
    // the window's own context stays, and the awaits come back to this thread, as in the launcher.
    private static void UseWindowContext()
    {
        WindowsFormsSynchronizationContext.AutoInstall = false;
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
    }

    private static string? SelectedProfile(MainForm form) =>
        form.Controls.Find("Profile", true).SingleOrDefault() is ComboBox { SelectedItem: Option { Value: var name } } ? name : null;

    // Runs the window's message loop until an action's task is done.
    private static T Wait<T>(Task<T> task)
    {
        for (var waited = 0; waited < 1000 && !task.IsCompleted; ++waited) { Application.DoEvents(); Thread.Sleep(10); }
        return task.IsCompleted ? task.GetAwaiter().GetResult() : throw new TimeoutException("A window action did not finish.");
    }

    private static void Wait(Task task) => Wait(task.ContinueWith(done => { done.GetAwaiter().GetResult(); return true; }, TaskScheduler.Default));

    // rFactor's screenshots (ProJict ccf5b048): the folder Config.ini names, the pictures in it newest first,
    // the profile's format, and the control that takes them.
    // The session a screenshot was taken in, from the results files: the weekend it was taken inside of
    // (a minute early or three late still count), and in it the session that had started by then.
    private static void ScreenshotSessionChecks()
    {
        var t0 = new DateTimeOffset(2026, 12, 10, 14, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 10, 14, 0, 0)));
        var you = ChampionshipTests.Driver("You", 1, player: true, car: "NSC06_0.VEH");
        var first = ChampionshipTests.Race("a.xml", t0, "Toban Raceway Park Short", "Practice1", you) with { Venue = "Toban" };
        first = first with { Sessions = [.. first.Sessions, new ResultSession("Race", t0.AddMinutes(20), 5, 0, [you])] };
        var second = ChampionshipTests.Race("b.xml", t0.AddMinutes(31), "Orchard Lake Oval", "Practice1",
            ChampionshipTests.Driver("You", 1, player: true, car: "RF302.VEH"));
        var nobody = ChampionshipTests.Race("c.xml", t0.AddHours(2), "Empty", "Practice1", ChampionshipTests.Driver("AI", 1));
        List<(ResultFile, DateTimeOffset)> files = [(first, t0.AddMinutes(30)), (second, t0.AddMinutes(60)), (nobody, t0.AddHours(3))];
        string At(double minutes) => Screenshots.Session(t0.AddMinutes(minutes).LocalDateTime, files) is { } s ? $"{s.VehFile} {s.Track} {s.Label}" : "none";
        Check(At(5) == "NSC06_0.VEH Toban Raceway Park Short Practice 1" && At(25) == "NSC06_0.VEH Toban Raceway Park Short Race",
            $"a screenshot during a weekend has its car, track and the session that had started ({At(5)}; {At(25)})");
        Check(At(-0.5) == "NSC06_0.VEH Toban Raceway Park Short Practice 1" && At(-2) == "none",
            $"half a minute before the first session counts (loading), two minutes do not ({At(-0.5)}; {At(-2)})");
        Check(At(32) == "RF302.VEH Orchard Lake Oval Practice 1" && At(65) == "none" && At(62) == "RF302.VEH Orchard Lake Oval Practice 1",
            $"after a weekend's results were written: the next weekend it was taken in, else three minutes of the last ({At(32)}; {At(62)}; {At(65)})");
        Check(At(150) == "none" && Screenshots.Session(t0.LocalDateTime, []) is null, "a weekend without the player, or no results, gives none");
    }

    private static void ScreenshotsChecks()
    {
        var game = Path.Combine(LauncherSettings.DataDirectory, "screenshot-test");
        if (Directory.Exists(game)) Directory.Delete(game, true);
        Directory.CreateDirectory(game);
        Check(Screenshots.Folder(game) == Path.Combine(game, @"UserData\ScreenShots"), "screenshots go to UserData\\ScreenShots without a Config.ini, named without a closing \\ (Explorer opens Documents for one)");
        File.WriteAllText(Path.Combine(game, "Config.ini"), "[ Directories ]\r\nScreenShotsDir=Pictures\\Shots\\\r\n");
        var folder = Screenshots.Folder(game);
        Check(folder == Path.Combine(game, @"Pictures\Shots"), $"the screenshot folder is Config.ini's ScreenShotsDir ({folder})");

        Directory.CreateDirectory(Path.Combine(folder, "Old"));
        var now = DateTime.Now;
        void Make(string name, int bytes, TimeSpan age)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllBytes(path, new byte[bytes]);
            File.SetLastWriteTime(path, now - age);
        }
        Make("Shot2.JPG", 100, TimeSpan.FromMinutes(5));
        Make("Shot3.png", 200, TimeSpan.FromMinutes(1));
        Make("Shot4.dds", 300, TimeSpan.FromMinutes(3));
        Make(@"Old\Shot1.bmp", 400, TimeSpan.FromDays(2));
        Make("notes.txt", 10, TimeSpan.Zero);
        Make("empty.jpg", 0, TimeSpan.Zero);
        var shots = Screenshots.Load(folder);
        Check(string.Join(",", shots.Select(s => s.Name)) == "Shot3.png,Shot4.dds,Shot2.JPG,Shot1.bmp" && shots.Sum(s => s.Size) == 1000,
            $"the pictures in the folder and its folders, newest first, without other or empty files ({string.Join(",", shots.Select(s => s.Name))})");
        Check(string.Join(",", shots.Select(s => s.Format)) == "PNG,DDS,JPG,BMP" && shots.Count(s => s.CanShow) == 3, "their formats; DDS is not shown");
        Check(Screenshots.Summary(4, 1000) == "4 screenshots, 1 KB." && Screenshots.Summary(0, 0) == "No screenshots yet.", "the count and size");

        var player = Installations.PlayerFilePath(game, "Tester");
        Directory.CreateDirectory(Path.GetDirectoryName(player)!);
        File.WriteAllText(player, "[ Graphic Options ]\r\nScreenshot File Type=\"3\" // 0=default (jpg), 1=bmp, 2=jpg, 3=png, 4=dds\r\n");
        var type = Screenshots.FileType(player);
        File.WriteAllText(player, "[ Graphic Options ]\r\nScreenshot File Type=\"9\"\r\n");
        Check(type == 3 && Screenshots.FileType(player) is null && Screenshots.FormatLabel(3) == "PNG" && Screenshots.FormatLabel(2) == "JPG",
            "the profile's Screenshot File Type is read (3 is PNG; values outside 0-4 are not)");
        Check(Screenshots.Changes(3, 0) is { Count: 1 } png && png[Screenshots.FileTypeKey] == "3" && Screenshots.Changes(0, 2).Count == 0 &&
              Screenshots.Changes(null, 0).Count == 0 && Screenshots.Changes(3, null).Count == 0,
            "a launch writes the format only when it changed (rFactor's 0 and 2 are both JPG), and only into a profile that has it");

        if (DrivingControls.Load() is { Enabled: true } controls && controls.Bindings.Any(b => b.Action == Screenshots.Action)) return; // the launcher's own binding wins
        File.WriteAllText(player, "[ Graphic Options ]\r\nScreenshot File Type=\"0\"\r\n");
        var noFile = Screenshots.Control(game, "Tester");
        var controller = Path.Combine(Path.GetDirectoryName(player)!, "Controller.ini");
        File.WriteAllText(controller, "[ Input ]\r\nControl - Screenshot=\"(0, 87)\"\r\n");
        var rebound = Screenshots.Control(game, "Tester");
        File.WriteAllText(controller, "[ Input ]\r\nControl - Screenshot=\"(0, 89)\"\r\n");
        var unbound = Screenshots.Control(game, "Tester");
        Check(noFile is { Text: "F12", Bound: true, FromLauncher: false } && rebound.Text == "F11" && Screenshots.HowTo(rebound).StartsWith("Press F11 in rFactor") &&
              unbound is { Bound: false } && Screenshots.HowTo(unbound).Contains("not bound"),
            $"the Screenshot control is the profile's (F12 when it has none; {noFile.Text}, {rebound.Text}, {unbound.Text})");
        Directory.Delete(game, true);
    }

    // Ratings of cars and tracks (ProJict fbf9c292): 1-5 or none, saved in ratings.json for every install.
    private static void RatingsChecks()
    {
        const string car = @"GAMEDATA\VEHICLES\RF3\TEAM +OCTANE\RF302.VEH", track = @"GAMEDATA\LOCATIONS\ORCHARDLAKE\ORCHARD_LAKE_OVAL\ORCHARD_LAKE_OVAL.SCN";
        File.Delete(Ratings.FilePath);
        ContentTags.Save(car, "#Weekend, weekend Test-car");
        ContentTags.Save(track, "Weekend");
        Check(ContentTags.Personal(car.ToLowerInvariant()) == "#weekend #test-car" &&
              DriveContentPicker.Matches(new Option(car, "Team"), "#OPEN-WHEEL #weekend tea") &&
              !DriveContentPicker.Matches(new Option(car, "Team"), "#week") &&
              DriveContentPicker.Matches(new Option(track, "Orchard"), "#oval #weekend") &&
              ContentTags.BuiltIn(@"GAMEDATA\VEHICLES\OTHER\RF3\CAR.VEH") == "",
            "personal and stock tags match whole tags, combine with text and stay scoped to their paths");
        ContentTags.Save(car, "");
        Check(!ContentTags.Matches(car, "#weekend") && ContentTags.Matches(car, "#formula") &&
              File.ReadAllText(ContentTags.FilePath).Contains("#weekend"), "clearing car tags preserves built-ins and other entries");
        ContentTags.Save(track, "");
        Check(Ratings.Get(car, false) == 0 && Ratings.Get(null, false) == 0, "nothing is rated at first");
        Ratings.Set(car, false, 4);
        Ratings.Set(track, true, 2);
        Check(Ratings.Filter(5, false)(car) && !Ratings.Filter(4, false)(car) && Ratings.Filter(3, true)(track) &&
              !Ratings.Filter(1, true)(track) && Ratings.Filter(1, true)("unrated.scn") && Ratings.Filter(0, true)(track),
            "rating filters match the exact rating, unrated or all");
        Check(Ratings.Get(car.ToLowerInvariant(), false) == 4 && Ratings.Get(car, true) == 0 && Ratings.Get(track, true) == 2 &&
              File.ReadAllText(Ratings.FilePath).Contains("RF302.VEH", StringComparison.OrdinalIgnoreCase),
            "a car's and a track's ratings are saved apart, whatever the case of their path");
        File.SetLastWriteTimeUtc(Ratings.FilePath, DateTime.UtcNow.AddMinutes(-1)); // as if another window had written it: read again
        Check(Ratings.Get(car, false) == 4, "ratings are read back from ratings.json");
        Ratings.Set(car, false, 0);
        Ratings.Set(track, true, 9);
        Check(Ratings.Get(car, false) == 0 && Ratings.Get(track, true) == 0, "0 (or anything outside 1-5) removes a rating");
        File.WriteAllText(Ratings.FilePath, "{ not json");
        Check(Ratings.Get(car, false) == 0, "an unreadable ratings.json counts as nothing rated");
        File.WriteAllText(Ratings.FilePath, """{"schema": 1, "cars": {"a.veh": 3, "b.veh": 12}, "tracks": null}""");
        Check(Ratings.Get("A.VEH", false) == 3 && Ratings.Get("b.veh", false) == 0, "ratings outside 1-5 in the file are ignored");
        File.Delete(Ratings.FilePath);
        var colours = Enumerable.Range(1, Ratings.Max).Select(Ratings.Colour).ToList();
        Check(colours[0].R > 200 && colours[0].G < 100 && colours[1].R > colours[1].G && colours[1].G > colours[1].B + 60 && colours[2].R > 200 && colours[2].G > 180 &&
              colours[3].G > colours[3].R && colours[4].G > 150 && colours[4].R < 80 && colours.Distinct().Count() == 5,
            "the circles are red for 1, orange for 2, yellow for 3, light green for 4 and green for 5");
    }

    // Launch VR starts SteamVR first only when the session's runtime is SteamVR's (ProJict 91ef7722).
    private static void SteamVrStartChecks()
    {
        var folder = Directory.CreateTempSubdirectory("rf1vr-steamvr-");
        var inherited = Environment.GetEnvironmentVariable("XR_RUNTIME_JSON");
        try
        {
            var steamVr = Directory.CreateDirectory(Path.Combine(folder.FullName, "SteamVR")).FullName;
            var named = Path.Combine(steamVr, "steamxr_win32.json");
            File.WriteAllText(named, """{"runtime": {"library_path": "bin\\vrclient.dll"}}""");
            var flagged = Path.Combine(folder.FullName, "renamed.json");
            File.WriteAllText(flagged, "{\"runtime\": {\"library_path\": \"vrclient.dll\", \"VALVE_runtime_is_steamvr\": true}}");
            var other = Path.Combine(folder.FullName, "xrsim-x86.json");
            File.WriteAllText(other, "{\"runtime\": {\"library_path\": \"xrsim.dll\", \"VALVE_runtime_is_steamvr\": false}}");
            var broken = Path.Combine(folder.FullName, "broken.json");
            File.WriteAllText(broken, "{ not json");
            Check(OpenXrRuntimes.SteamVrFolder(named) == steamVr && OpenXrRuntimes.SteamVrFolder(flagged) == folder.FullName &&
                  OpenXrRuntimes.SteamVrFolder(other) is null && OpenXrRuntimes.SteamVrFolder(broken) is null &&
                  OpenXrRuntimes.SteamVrFolder(null) is null && OpenXrRuntimes.SteamVrFolder(Path.Combine(folder.FullName, "missing.json")) is null,
                "SteamVR's runtime is told by its manifest's name or its VALVE_runtime_is_steamvr; other and unreadable manifests are not SteamVR");
            Check(SteamVrStart.Starter(steamVr) is null, "no vrstartup.exe in a SteamVR folder: nothing to start");
            var starter = Path.Combine(Directory.CreateDirectory(Path.Combine(steamVr, "bin", "win64")).FullName, "vrstartup.exe");
            File.WriteAllBytes(starter, []);
            Check(SteamVrStart.Starter(steamVr) == starter, @"SteamVR is started with its own bin\win64\vrstartup.exe");
            Environment.SetEnvironmentVariable("XR_RUNTIME_JSON", other);
            var notes = new List<string>();
            var started = SteamVrStart.Ensure(OpenXrRuntimes.Default, notes.Add, notes.Add);
            Check(OpenXrRuntimes.EffectiveManifest(OpenXrRuntimes.Default) == other && !started && notes.Count == 0,
                "with another runtime (here xr-sim through XR_RUNTIME_JSON) Launch VR leaves SteamVR alone");
        }
        finally
        {
            Environment.SetEnvironmentVariable("XR_RUNTIME_JSON", inherited);
            folder.Delete(true);
        }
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
