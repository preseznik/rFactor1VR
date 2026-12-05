using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RFactor1VR;

// One launch, prepared by the window from its choices and the mod catalog. Selection holds the
// player-file keys that pick the mod, car and track (they stay after the session, as if picked in
// the game's menus); CareerFile/CareerVehicle the per-mod career file's vehicle (same).
// QuickRfmName/QuickRfm: a launcher-owned mod file for loose content, removed after the session
// together with the selection that points at it (put back as it was).
// RecenterKey / RecenterModifiers / RecenterButton: the Controls tab's recentre shortcut and button (VR).
// Driving: the Controls tab's bindings and steering settings, when they apply to this launch: written
// into the profile's controller file for the session only.
// SeatPanel: where the in-game seat panel's saves go (VR); SeatPanelWheel: its wheel buttons, watched by
// the supervisor (the keys and Xbox buttons reach the renderer in ProxyEnvironment).
internal sealed record SessionRequest(
    string Game,
    string Profile,
    bool Vr,
    Dictionary<string, string> Selection,
    string? CareerFile = null,
    string? CareerVehicle = null,
    string? QuickRfmName = null,
    byte[]? QuickRfm = null,
    int Mirrors = 1,
    bool VrComfort = true,
    bool MirrorsOnce = true,
    bool ShadowsOnce = true,
    bool DesktopMirror = true,
    int RecenterKey = Choices.DefaultRecenterKey,
    string Runtime = OpenXrRuntimes.Default,
    bool DiagnosticLogging = false,
    Dictionary<string, string>? ProxyEnvironment = null,
    bool SkipIntro = true,
    string Start = StartModes.Practice,
    int RecenterModifiers = RecenterShortcut.Ctrl,
    DrivingBinding? RecenterButton = null,
    DrivingControls? Driving = null,
    SeatPanelTarget? SeatPanel = null,
    DrivingBinding?[]? SeatPanelWheel = null);

// The supervisor's progress for the launcher window (status.json beside the journal).
internal sealed record SessionStatus(string State, string Message, int ProcessId, DateTime UpdatedUtc, string? LogFolder)
{
    public const string Preparing = "preparing", Running = "running", Restoring = "restoring", Finished = "finished", Failed = "failed";
}

// The session supervisor (rFactor1VR.exe --play REQUEST): checks, stages, starts rFactor, waits for
// it to exit and restores everything (SessionJournal). It is its own process so that closing the
// launcher window never leaves the game folder changed.
internal static class GameSession
{
    public const string ProxyName = "d3d9.dll";
    public const string SessionConfigName = "RF1VR_Session.ini";
    // The VR settings for a game Steam starts by itself (src/session_file.cpp reads it).
    public const string SessionEnvName = "RF1VR_Session.env";
    // A game that exits this soon never got past SteamStub's check (a real session lasts minutes)...
    private static readonly TimeSpan HandOffWindow = TimeSpan.FromSeconds(5);
    // ...and Steam starts it again within seconds (longer when it shows a dialog first).
    private static readonly TimeSpan SteamStartWait = TimeSpan.FromSeconds(60);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    // Player-file values for VR (comfort): head movement, look-ahead and vibration all come from
    // the headset instead. Mirrors: Rearview plus Basic Display = 0 (Custom), without which the
    // game re-applies its Quality preset at session load and Normal turns the mirrors off.
    public static IReadOnlyList<(string Key, string Value)> VrPlayerKeys(SessionRequest request)
    {
        var keys = new List<(string, string)>();
        if (request.VrComfort)
            keys.AddRange([("Head Physics", "0.00000"), ("Head Rotation", "0.00000"), ("Exaggerate Yaw", "0.00000"),
                ("Cockpit Vibration Mult1", "0.00000"), ("Cockpit Vibration Mult2", "0.00000"),
                ("Lookahead Angle", "0.00000"), ("Leanahead Angle", "0.00000")]);
        keys.Add(("Rearview", request.Mirrors.ToString(CultureInfo.InvariantCulture)));
        keys.Add(("Basic Display", "0"));
        return keys;
    }

    // Player-file values for this session only (put back afterwards): the VR keys. The intro videos
    // ignore the player file (the renderer turns them off, see src/game_start.cpp).
    public static IReadOnlyList<(string Key, string Value)> SessionPlayerKeys(SessionRequest request) =>
        request.Vr ? VrPlayerKeys(request) : [];

    // The renderer (d3d9.dll) runs for VR, and without VR for Skip intro and a Practice or Race start.
    public static bool UsesRenderer(SessionRequest request) => request.Vr || request.SkipIntro || request.Start != StartModes.Menu;

    // Without VR the renderer is optional: another mod's d3d9.dll (or a missing renderer) only costs
    // Skip intro and the Practice or Race start. With VR, Problem refuses both.
    public static string? RendererSkipped(SessionRequest request, string? proxy)
    {
        if (request.Vr || !UsesRenderer(request)) return null;
        if (proxy is null) return "The renderer (renderer\\d3d9.dll) is missing next to rFactor1VR.exe, so rFactor starts with its intro and menus.";
        var staged = Path.Combine(request.Game, ProxyName);
        return File.Exists(staged) ? $"Another d3d9.dll is in the game folder ({staged}), so rFactor starts with its intro and menus." : null;
    }

    public static string RequestPath(string game) => Path.Combine(Installations.DataFolder(game), "request.json");
    public static string StatusPath(string game) => Path.Combine(Installations.DataFolder(game), "status.json");

    public static void WriteRequest(SessionRequest request) =>
        SafeFiles.WriteAtomically(RequestPath(request.Game), JsonSerializer.Serialize(request, Options));

    public static SessionRequest ReadRequest(string path) =>
        JsonSerializer.Deserialize<SessionRequest>(File.ReadAllText(path), Options) ?? throw new IOException("The session request is empty.");

    public static SessionStatus? ReadStatus(string game)
    {
        try
        {
            var path = StatusPath(game);
            return File.Exists(path) ? JsonSerializer.Deserialize<SessionStatus>(File.ReadAllText(path), Options) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static void Report(string game, string state, string message, int processId = 0, string? logFolder = null)
    {
        try { SafeFiles.WriteAtomically(StatusPath(game), JsonSerializer.Serialize(new SessionStatus(state, message, processId, DateTime.UtcNow, logFolder), Options)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // The proxy shipped next to the launcher.
    public static string? ProxySource(string? baseDirectory = null)
    {
        var path = Path.Combine(baseDirectory ?? AppContext.BaseDirectory, "renderer", ProxyName);
        return File.Exists(path) ? path : null;
    }

    // Why a session cannot start now, or null.
    public static string? Problem(SessionRequest request, string? proxy)
    {
        if (Installations.Problem(request.Game) is { } install) return install;
        if (Installations.IsRunning(request.Game)) return "rFactor is already running from this folder. Close it first.";
        if (!Installations.ValidProfile(request.Profile) || !File.Exists(Installations.PlayerFilePath(request.Game, request.Profile)))
            return $"The profile \"{request.Profile}\" was not found. Start rFactor once and create a profile, then choose it here.";
        if (!Installations.SteamRunning()) return "Start Steam and sign in first: rFactor needs it running.";
        if (request.QuickRfmName is { } quick && (quick.Length > 19 || quick.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !quick.EndsWith(".rfm", StringComparison.OrdinalIgnoreCase)))
            return "The quick drive mod file name is not valid.";
        if (request.Vr)
        {
            if (proxy is null) return "The VR renderer (renderer\\d3d9.dll) is missing next to rFactor1VR.exe. Reinstall rFactor 1 VR.";
            var staged = Path.Combine(request.Game, ProxyName);
            if (File.Exists(staged))
                return $"Another d3d9.dll is in the game folder ({staged}), probably from another mod. rFactor 1 VR cannot run alongside it: move it out of the folder, then launch again.";
            if (OpenXrRuntimes.Problem(request.Runtime) is { } runtime) return runtime;
        }
        return null;
    }

    // Puts back what an earlier session left (crash, killed supervisor). False when nothing was pending.
    public static bool Recover(string game, out IReadOnlyList<string> kept)
    {
        kept = [];
        var journal = SessionJournal.Load(game);
        if (journal is null) return false;
        if (Installations.IsRunning(game)) throw new IOException("rFactor is still running from this folder. Close it, then restore the original files.");
        kept = journal.Restore();
        SessionJournal.Delete(game);
        return true;
    }

    public static bool Pending(string game) => File.Exists(SessionJournal.PathFor(game));

    // The supervisor's main.
    public static int Run(SessionRequest request)
    {
        var game = Installations.Normalize(request.Game);
        request = request with { Game = game };
        // One supervisor per install: a second Launch while a session runs must not touch its files.
        using var exclusive = new Mutex(false, "Local\\rFactor1VR-session-" + Path.GetFileName(Installations.DataFolder(game)));
        bool owned;
        try { owned = exclusive.WaitOne(0); }
        catch (AbandonedMutexException) { owned = true; } // a supervisor that died: its journal is recovered below
        if (!owned)
        {
            Report(game, SessionStatus.Failed, "A session is already running for this rFactor folder.");
            return 2;
        }
        var logFolder = Path.Combine(Installations.LogDirectory, $"{DateTime.Now:yyyyMMdd-HHmmss}-{(request.Vr ? "vr" : "flat")}");
        Directory.CreateDirectory(logFolder);
        using var log = new StreamWriter(Path.Combine(logFolder, "launcher.log"), false, new UTF8Encoding(false)) { AutoFlush = true };
        void Note(string text) { lock (log) log.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {text}"); } // the recentre watcher notes from its thread
        Note($"rFactor 1 VR {BuildInfo.Version} ({BuildInfo.Channel}), session for {game}, profile {request.Profile}, {(request.Vr ? "VR" : "desktop")}");
        try
        {
            Report(game, SessionStatus.Preparing, "Preparing the game folder…", 0, logFolder);
            if (Recover(game, out var leftovers))
            {
                Note("Restored the files of an earlier session first.");
                foreach (var line in leftovers) Note("  " + line);
            }
            var proxy = UsesRenderer(request) ? ProxySource() : null;
            if (Problem(request, proxy) is { } problem) throw new IOException(problem);
            var journal = new SessionJournal(SessionJournal.CurrentVersion, game, DateTime.UtcNow, request.Vr, request.Profile,
                SessionJournal.Staging, 0, logFolder, [], [], []);
            journal.Save();
            var warnings = new List<string>();
            var start = Stage(request, journal, proxy, logFolder, Note, warnings);
            // A controller button that recentres: watched here, signalled to the renderer (RF1VR_RECENTER_EVENT).
            using var recenterRequest = request.Vr && request.RecenterButton is not null
                ? new EventWaitHandle(false, EventResetMode.AutoReset, DeviceRecenter.EventName(Environment.ProcessId)) : null;
            using var recenterWatch = recenterRequest is not null ? DeviceRecenter.Watch(request.RecenterButton!, recenterRequest, Note) : null;
            // The in-game seat panel: its wheel buttons are watched here (panel-wheel.state for the renderer), and
            // what it saves (seat-panel.txt) goes into the launcher's presets while rFactor runs and once more after.
            using var panelWheel = request.Vr && request.SeatPanelWheel is { } wheel ? PanelWheel.Watch(logFolder, wheel, Note) : null;
            using var panelSaves = request.Vr && request.SeatPanel is { } target ? SeatPanelSaves.Watch(logFolder, target, Note) : null;
            var runningMessage = (request.Vr ? "rFactor is running in VR." : "rFactor is running.") + (warnings.Count > 0 ? " " + string.Join(" ", warnings) : "");
            using var process = Process.Start(start) ?? throw new IOException("rFactor did not start.");
            var running = Stopwatch.StartNew();
            journal = journal with { State = SessionJournal.Running, ProcessId = process.Id };
            journal.Save();
            Note($"Started {start.FileName} {string.Join(' ', start.ArgumentList)} as process {process.Id}.");
            Report(game, SessionStatus.Running, runningMessage, process.Id, logFolder);
            process.WaitForExit();
            Note($"rFactor exited with code {process.ExitCode}.");
            if (running.Elapsed < HandOffWindow)
            {
                // SteamStub could not verify the direct start and had Steam start the game instead (steam -applaunch,
                // exit code 53). That copy finds this session's files still in place, and the VR settings in
                // RF1VR_Session.env: follow it as the session's game.
                Note($"rFactor closed at once, as when SteamStub hands the start to Steam; waiting up to {SteamStartWait.TotalSeconds:0} s for the rFactor Steam starts.");
                Report(game, SessionStatus.Preparing, "Steam is starting rFactor…", 0, logFolder);
                using var steamStarted = WaitForSteamStart(game, process.Id, SteamStartWait);
                if (steamStarted is null)
                {
                    Note("Steam did not start rFactor.");
                    var restored = RestoreAfter(game, journal, Note);
                    var failed = $"rFactor closed at once (exit code {process.ExitCode}) and Steam did not start it again. Launch again; if it keeps happening, report it with the session log (Open logs)." +
                                 (restored.Count > 0 ? " " + string.Join(" ", restored) : "");
                    Report(game, SessionStatus.Failed, failed, 0, logFolder);
                    return 1;
                }
                journal = journal with { ProcessId = steamStarted.Id };
                journal.Save();
                Note($"Steam started rFactor as process {steamStarted.Id}; following it.");
                Report(game, SessionStatus.Running, request.Vr ? "rFactor is running in VR (started by Steam)." : "rFactor is running (started by Steam).", steamStarted.Id, logFolder);
                steamStarted.WaitForExit();
                Note($"rFactor exited{ExitCodeText(steamStarted)}.");
            }
            panelWheel?.Dispose();
            panelSaves?.Dispose(); // its last look at seat-panel.txt
            Report(game, SessionStatus.Restoring, "Restoring the original files…", 0, logFolder);
            var kept = RestoreAfter(game, journal, Note);
            var saved = panelSaves is { Saves: > 0 } ? " Your seat and HUD changes from the in-game panel are saved." : "";
            Report(game, SessionStatus.Finished, (kept.Count == 0 ? "Session ended; the original files are back." :
                "Session ended. " + string.Join(" ", kept)) + saved, 0, logFolder);
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException or ArgumentException)
        {
            Note("Failed: " + error);
            var message = error.Message;
            try
            {
                // Undo whatever was staged before the failure (nothing runs from the folder then).
                if (Pending(game) && !Installations.IsRunning(game) && Recover(game, out var kept) && kept.Count > 0) message += " " + string.Join(" ", kept);
            }
            catch (Exception restore) when (restore is IOException or UnauthorizedAccessException or JsonException)
            {
                Note("Restore after the failure failed: " + restore);
                message += " The original files could not be restored yet: " + restore.Message + " Use Restore original files.";
            }
            Report(game, SessionStatus.Failed, message, 0, logFolder);
            return 1;
        }
    }

    // After the game exited: puts the original files back and ends the journal. Returns what was kept.
    private static IReadOnlyList<string> RestoreAfter(string game, SessionJournal journal, Action<string> note)
    {
        // The game's own processes may linger a moment after the main one exits.
        for (var wait = 0; wait < 50 && Installations.IsRunning(game); ++wait) Thread.Sleep(200);
        journal = journal with { State = SessionJournal.Restoring };
        journal.Save();
        var kept = journal.Restore();
        SessionJournal.Delete(game);
        foreach (var line in kept) note("Kept: " + line);
        note("Restored the original files.");
        return kept;
    }

    // The rFactor that Steam starts from this folder after a hand-off (any but the one that handed off), or null.
    private static Process? WaitForSteamStart(string game, int handedOff, TimeSpan wait)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < wait)
        {
            var running = Installations.Running(game);
            var found = running.FirstOrDefault(p => p.Id != handedOff);
            foreach (var other in running) if (!ReferenceEquals(other, found)) other.Dispose();
            if (found is not null) return found;
            Thread.Sleep(250);
        }
        return null;
    }

    // " with code N" for a process this one did not start, when Windows still tells.
    private static string ExitCodeText(Process process)
    {
        try { return $" with code {process.ExitCode}"; }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return ""; }
    }

    private static ProcessStartInfo Stage(SessionRequest request, SessionJournal journal, string? proxy, string logFolder, Action<string> note, List<string> warnings)
    {
        var game = request.Game;
        var playerRelative = Path.Combine("UserData", request.Profile, request.Profile + ".PLR");
        var playerPath = Path.Combine(game, playerRelative);
        var player = GameTextFile.Load(playerPath);

        // Quick drive: our own mod file, recorded before it is written.
        if (request.QuickRfmName is { } quickName && request.QuickRfm is { } quickBytes)
        {
            var relative = Path.Combine("rFm", quickName);
            var path = SessionJournal.CheckRelative(game, relative);
            if (File.Exists(path)) throw new IOException($"{relative} already exists in the game folder and was not written by this session. Use Restore original files, or remove it.");
            journal.Files.Add(new JournalFile(relative, SafeFiles.Sha256(quickBytes)));
            journal.Save();
            SafeFiles.WriteAtomically(path, quickBytes);
            note($"Wrote {relative} ({quickBytes.Length} bytes).");
        }

        // rFactor "brings up" a mod missing from UserData\KnownRFMs.ini in place of the one in the player file
        // (seen with freshly installed mods), so every mod is listed first, as the game itself does once it has
        // seen them. Only the quick-drive mod's line is taken out again.
        const string knownRelative = @"UserData\KnownRFMs.ini";
        var knownPath = SessionJournal.CheckRelative(game, knownRelative);
        var knownLines = File.Exists(knownPath) ? File.ReadAllLines(knownPath, CodePages.Windows1252).ToList()
            : ["// Known RFMs so we can detect new mods and automatically bring them up after they are installed"];
        var listed = knownLines.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = Directory.EnumerateFiles(Path.Combine(game, "rFm"), "*.rfm").Select(Path.GetFileName).OfType<string>()
            .Where(name => !listed.Contains(name)).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0)
        {
            var temporary = missing.Where(name => name.Equals(request.QuickRfmName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (temporary.Count > 0)
            {
                journal.Lines!.AddRange(temporary.Select(name => new JournalLine(knownRelative, name)));
                journal.Save();
            }
            SafeFiles.WriteAtomically(knownPath, CodePages.Windows1252.GetBytes(string.Concat(knownLines.Concat(missing).Select(l => l + "\r\n"))));
            note($"Listed {string.Join(", ", missing)} in {knownRelative}, so rFactor keeps the chosen mod.");
        }

        // Player file: the selection stays (except a quick drive's, which is put back); session keys are put back.
        var journaled = new List<(string Key, string Value)>();
        var persistent = new List<(string Key, string Value)>();
        foreach (var (key, value) in request.Selection)
        {
            // A quick drive's mod file is gone afterwards, so its car and track go back with the mod.
            if (request.QuickRfmName is not null) journaled.Add((key, value));
            else persistent.Add((key, value));
        }
        journaled.AddRange(SessionPlayerKeys(request));
        foreach (var (key, value) in journaled)
        {
            var original = player.Get(key);
            if (original is null) { note($"The player file has no {key}; left alone."); continue; }
            journal.Keys.Add(new JournalKey(playerRelative, key, original, value));
        }
        journal.Save();
        foreach (var (key, value) in persistent.Concat(journaled))
            if (!player.Set(key, value)) note($"The player file has no {key}; not set.");
        SafeFiles.WriteAtomically(playerPath, player.ToBytes());
        note($"Player file: {string.Join(", ", persistent.Concat(journaled).Select(p => $"{p.Key}=\"{p.Value}\""))}.");

        // The mod's career file remembers the player's car too; the game creates it on first use.
        if (request.CareerFile is { } careerRelative && request.CareerVehicle is { } vehicle)
        {
            var career = SessionJournal.CheckRelative(game, careerRelative);
            if (File.Exists(career))
            {
                var file = GameTextFile.Load(career);
                if (file.Set("SinglePlayerVehicle", vehicle)) { SafeFiles.WriteAtomically(career, file.ToBytes()); note($"{careerRelative}: SinglePlayerVehicle=\"{vehicle}\"."); }
            }
        }

        // The Controls tab: bindings and steering, in the profile's controller file for this session.
        if (request.Driving is { } driving && driving.AppliesTo(request.Vr))
            ApplyControls(request, driving, journal, note, warnings, driving.Enabled && driving.Bindings.Any(b => b.Controller) ? DrivingInput.Connected() : []);

        // The renderer: VR, Skip intro, Practice or Race start.
        var skipped = RendererSkipped(request, proxy);
        if (skipped is not null) note(skipped);
        var renderer = UsesRenderer(request) && proxy is not null && skipped is null;
        if (renderer && proxy is not null)
        {
            var bytes = File.ReadAllBytes(proxy);
            journal.Files.Add(new JournalFile(ProxyName, SafeFiles.Sha256(bytes)));
            journal.Save();
            SafeFiles.WriteAtomically(Path.Combine(game, ProxyName), bytes);
            note($"Staged {ProxyName} ({bytes.Length} bytes, SHA-256 {SafeFiles.Sha256(bytes)[..12]}).");
        }

        var start = new ProcessStartInfo(Path.Combine(game, Installations.GameExe)) { WorkingDirectory = game, UseShellExecute = false };
        start.ArgumentList.Add("+profile");
        start.ArgumentList.Add(request.Profile);

        // VR needs a window: a copy of Config.ini with WindowedMode=1 when the player's runs full screen.
        if (request.Vr && SessionConfig(game) is { } config)
        {
            journal.Files.Add(new JournalFile(SessionConfigName, SafeFiles.Sha256(config)));
            journal.Save();
            SafeFiles.WriteAtomically(Path.Combine(game, SessionConfigName), config);
            start.ArgumentList.Add("config=" + SessionConfigName);
            note($"Wrote {SessionConfigName} (windowed mode for VR).");
        }

        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("RF1VR_", StringComparison.OrdinalIgnoreCase)).ToList()) start.Environment.Remove(name);
        // Compatibility layers the launcher inherited are not the game's: the installer's "Open rFactor 1 VR"
        // passes Setup's __COMPAT_LAYER ("DetectorsAppHealth Installer") down. Layers set on rFactor.exe itself
        // (its Properties, Compatibility) still apply.
        start.Environment.Remove("__COMPAT_LAYER");
        start.Environment["SteamAppId"] = Installations.SteamAppId.ToString(CultureInfo.InvariantCulture);
        start.Environment["SteamGameId"] = Installations.SteamAppId.ToString(CultureInfo.InvariantCulture);
        if (renderer)
        {
            start.Environment["RF1VR_ACTIVE"] = "1";
            start.Environment["RF1VR_LOG_DIR"] = logFolder;
            start.Environment["RF1VR_SKIP_INTRO"] = request.SkipIntro ? "1" : "0";
            start.Environment["RF1VR_START"] = StartModes.RendererValue(request.Start);
            if (request.Vr)
            {
                start.Environment["RF1VR_VR"] = "1";
                start.Environment["RF1VR_D3D9ON12"] = "1";
                start.Environment["RF1VR_RECENTER_KEY"] = request.RecenterKey.ToString(CultureInfo.InvariantCulture);
                start.Environment["RF1VR_RECENTER_MODS"] = request.RecenterModifiers.ToString(CultureInfo.InvariantCulture);
                if (request.RecenterButton is not null) start.Environment["RF1VR_RECENTER_EVENT"] = DeviceRecenter.EventName(Environment.ProcessId);
                start.Environment["RF1VR_MIRROR"] = request.DesktopMirror ? "1" : "0";
                start.Environment["RF1VR_SHADOWS_ONCE"] = request.ShadowsOnce ? "1" : "0";
                start.Environment["RF1VR_REARVIEW_ONCE"] = request.MirrorsOnce ? "1" : "0";
            }
            foreach (var (name, value) in request.ProxyEnvironment ?? [])
                if (name.StartsWith("RF1VR_", StringComparison.Ordinal) && name != "RF1VR_LOG_DIR") start.Environment[name] = value;
            if (request.Vr) OpenXrRuntimes.Apply(start, request.Runtime);

            // The same settings for a game that Steam starts by itself (see Run), which has none of this
            // environment: the renderer reads them only while this supervisor runs.
            var settings = SessionEnvironment(start.Environment, Environment.ProcessId);
            journal.Files.Add(new JournalFile(SessionEnvName, SafeFiles.Sha256(settings)));
            journal.Save();
            SafeFiles.WriteAtomically(Path.Combine(game, SessionEnvName), settings);
            note($"Wrote {SessionEnvName} (the renderer's settings, in case Steam starts rFactor itself).");
        }
        return start;
    }

    // The Controls tab's keys in the profile's controller file (UserData\<profile>\<Current Control File>.ini),
    // each journaled before the file is written, put back afterwards unless the player changed it in the game.
    // connected: the controllers in rFactor's order (DrivingInput.Connected).
    internal static void ApplyControls(SessionRequest request, DrivingControls driving, SessionJournal journal, Action<string> note, List<string> warnings,
        IReadOnlyList<DrivingControls.Slot> connected)
    {
        driving.Validate();
        var path = DrivingControls.ControllerFilePath(request.Game, request.Profile);
        if (path is null)
        {
            note("The profile has no controller file yet; the launcher's controls were not applied.");
            warnings.Add("Your launcher controls apply from the next launch: rFactor creates the profile's controller file the first time it runs.");
            return;
        }
        var relative = Path.GetRelativePath(request.Game, path);
        SessionJournal.CheckRelative(request.Game, relative);
        var file = GameTextFile.Load(path);
        var notes = new List<string>();
        note($"Controllers in rFactor's order: {(connected.Count == 0 ? "none" : string.Join(", ", connected.Select(c => $"JOY{c.Index + 1} {c.Name}")))}.");
        var keys = driving.ControllerKeys(connected, file, notes);
        foreach (var line in notes) { note(line); warnings.Add(line); }
        var applied = new List<(string Key, string Value)>();
        foreach (var (key, value) in keys)
        {
            var original = file.Get(key);
            if (original is null) { note($"{relative} has no {key}; left alone."); continue; }
            journal.Keys.Add(new JournalKey(relative, key, original, value));
            applied.Add((key, value));
        }
        if (applied.Count == 0) return;
        journal.Save();
        foreach (var (key, value) in applied) file.Set(key, value);
        SafeFiles.WriteAtomically(path, file.ToBytes());
        note($"{relative}: {string.Join(", ", applied.Select(p => $"{p.Key}=\"{p.Value}\""))}.");
    }

    // RF1VR_Session.env: UTF-16 lines NAME=VALUE with the renderer's settings and the supervisor's process id.
    internal static byte[] SessionEnvironment(IDictionary<string, string?> environment, int supervisor)
    {
        var text = new StringBuilder($"RF1VR_SUPERVISOR={supervisor}\r\n");
        foreach (var (name, value) in environment.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            if (value is null || value.AsSpan().IndexOfAny('\r', '\n') >= 0 || name == "RF1VR_SUPERVISOR") continue;
            if (name.StartsWith("RF1VR_", StringComparison.Ordinal) || name == "XR_RUNTIME_JSON") text.Append(name).Append('=').Append(value).Append("\r\n");
        }
        return [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text.ToString())];
    }

    // Config.ini with WindowedMode=1, or null when it already is (or cannot be read).
    internal static byte[]? SessionConfig(string game)
    {
        var path = Path.Combine(game, "Config.ini");
        if (!File.Exists(path)) return null;
        var text = CodePages.Windows1252.GetString(File.ReadAllBytes(path));
        var lines = text.Split('\n');
        var found = false;
        for (var i = 0; i < lines.Length; ++i)
        {
            var line = lines[i].TrimEnd('\r');
            if (!line.StartsWith("WindowedMode=", StringComparison.OrdinalIgnoreCase)) continue;
            found = true;
            if (line.Equals("WindowedMode=1", StringComparison.OrdinalIgnoreCase)) return null;
            lines[i] = "WindowedMode=1" + (lines[i].EndsWith('\r') ? "\r" : "");
        }
        return found ? CodePages.Windows1252.GetBytes(string.Join('\n', lines)) : null;
    }

    // End session (launcher button): asks the game started by this folder's session to close, and
    // ends it after the grace period. Only the process the session started is ever ended.
    public static bool EndSession(string game, TimeSpan grace)
    {
        SessionJournal? journal;
        try { journal = SessionJournal.Load(game); }
        catch (Exception error) when (error is IOException or JsonException) { return false; }
        if (journal is not { ProcessId: > 0 }) return false;
        Process process;
        try { process = Process.GetProcessById(journal.ProcessId); }
        catch (ArgumentException) { return false; }
        using (process)
        {
            var exe = Path.Combine(journal.Game, Installations.GameExe);
            if (Installations.ImagePath(process) is not { } image || !image.Equals(exe, StringComparison.OrdinalIgnoreCase)) return false;
            process.CloseMainWindow();
            if (!process.WaitForExit(grace)) process.Kill();
            return true;
        }
    }
}
