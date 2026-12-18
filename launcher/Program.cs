using System.Diagnostics;
using System.Text;

namespace RFactor1VR;

internal static class Program
{
    private const string Usage = "Usage: rFactor1VR.exe [--classic | --modern] | --play REQUEST | --restore --game-dir FOLDER | --end-session --game-dir FOLDER | --self-test [OUTPUT [--game FOLDER]]" +
        " | --discover OUTPUT | (--check-install | --check-uninstall) --game FOLDER --error-log FILE" +
        " | --list --game FOLDER [--mod RFM|none] | --install-mod ARCHIVE --game FOLDER | --launch --game FOLDER [--profile NAME] --mod RFM|none --car VEH --track SCN [--start practice|race|menu] [--vr] [--dry-run] [--env RF1VR_NAME=VALUE]...";

    // Held by every rFactor1VR.exe that can change game files (the window, a session, an install), so
    // the installer can ask for it to be closed first (Inno Setup AppMutex in installer/rFactor1VR.iss).
    public const string RunningMutex = @"Local\rFactor1VR";

    [STAThread]
    private static int Main(string[] args)
    {
        using var running = args.Length == 0 || args[0] is "--classic" or "--modern" or "--play" or "--launch" or "--install-mod" or "--restore" ? new Mutex(false, RunningMutex) : null;
        if (args is ["--self-test", var testOutput, "--game", var testGame]) return SelfTests.Run(testOutput, testGame);
        if (args.Length > 0 && args[0] == "--self-test") return SelfTests.Run(args.Length > 1 ? args[1] : null);
        if (args is ["--discover", var discovered]) return Discover(discovered);
        if (args is ["--check-install" or "--check-uninstall", "--game", var game, "--error-log", var errorLog])
            return CheckForInstaller(args[0] == "--check-install", game, errorLog);
        // The session supervisor the window starts for Launch / Launch VR (GameSession.cs).
        if (args is ["--play", var request])
        {
            try { return GameSession.Run(GameSession.ReadRequest(request)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                Console.Error.WriteLine(error.Message);
                return 1;
            }
        }
        if (args is ["--restore", "--game-dir", var restoreGame])
        {
            try
            {
                var folder = Installations.Normalize(restoreGame);
                Console.WriteLine(GameSession.Recover(folder, out var kept) ? "Restored the original files." + (kept.Count > 0 ? " " + string.Join(" ", kept) : "")
                    : "No rFactor 1 VR session to restore in that folder.");
                return 0;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                Console.Error.WriteLine(error.Message);
                return 1;
            }
        }
        if (args is ["--install-mod", var archive, "--game", var modGame]) return InstallMod(archive, Installations.Normalize(modGame));
        if (args.Length > 0 && args[0] == "--launch") return LaunchFromCommandLine(args[1..]);
        if (args is ["--list", "--game", var listGame, ..] && args.Length is 3 or 5 && (args.Length == 3 || args[3] == "--mod"))
            return ListContent(Installations.Normalize(listGame), args.Length == 5 ? args[4] : null);
        if (args is ["--end-session", "--game-dir", var endGame])
        {
            Console.WriteLine(GameSession.EndSession(Installations.Normalize(endGame), GameSession.EndGrace)
                ? "Closed rFactor." : "No rFactor started by rFactor 1 VR is running from that folder.");
            return 0;
        }
        if (args.Length > 1 || args.Length == 1 && args[0] is not ("--classic" or "--modern"))
        {
            Console.Error.WriteLine(Usage);
            return 64;
        }
        try
        {
            var settings = LauncherSettings.Load();
            var classic = args is ["--classic"] || args.Length == 0 && settings.ClassicInterface;
            ApplicationConfiguration.Initialize();
            // The Windows Forms dialogs both interfaces open (controller bindings, live input, Help / About).
            Application.SetColorMode(!classic || settings.ModernInterface ? SystemColorMode.Dark : SystemColorMode.System);
            if (!classic) return RunModern();
            using var window = new MainForm();
            Application.Run(window);
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(error.Message, Branding.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    // The Modern interface (Modern/ModernWindow.cs): a WPF application in the same process. Its theme
    // is also the application's, for the menus and tooltips that open outside the window.
    private static int RunModern()
    {
        Modern.Themes.Set(LauncherSettings.Load().Theme);
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
        app.Resources.MergedDictionaries.Add(new Modern.Theme());
        var window = new Modern.ModernWindow();
        return app.Run(window);
    }

    // Each interface's Advanced page: remember the other one and start it (the caller then closes).
    internal static void StartInterface(bool classic)
    {
        LauncherSettings.Save(LauncherSettings.Load() with { ClassicInterface = classic });
        var start = new ProcessStartInfo(Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "rFactor1VR.exe")) { UseShellExecute = false };
        start.ArgumentList.Add(classic ? "--classic" : "--modern");
        Process.Start(start)?.Dispose();
    }

    // The Mods tab's Install from archive, without the window: inspect, show the plan, install with a receipt.
    private static int InstallMod(string archive, string game)
    {
        AttachConsole(-1);
        ModArchivePlan? plan = null;
        try
        {
            if (Installations.Problem(game) is { } problem) { Console.Error.WriteLine(problem); return 1; }
            if (Installations.IsRunning(game)) { Console.Error.WriteLine("Close rFactor before installing mods."); return 1; }
            plan = ModArchiveInstaller.Inspect(Path.GetFullPath(archive), Path.Combine(Installations.DataFolder(game), "staging"), gameFolder: game);
            if (!plan.CanInstall) { Console.Error.WriteLine(plan.Problem ?? "Nothing in that archive can be installed."); return 1; }
            var preview = ModArchiveInstaller.Preview(plan, game);
            Console.WriteLine($"{plan.ArchiveName}: {plan.Files.Count} files, {ModArchiveInstaller.FormatBytes(plan.TotalBytes)}; new {preview.NewCount}, identical {preview.IdenticalCount}, replaced {preview.ReplacedCount}.");
            foreach (var anchor in plan.Anchors) Console.WriteLine($"  {(anchor.ArchiveFolder.Length == 0 ? "(archive root)" : anchor.ArchiveFolder)} -> {anchor.GameFolder} ({anchor.FileCount} files)");
            foreach (var nested in plan.NestedArchives) Console.WriteLine("  contains another archive, not unpacked: " + nested);
            foreach (var note in plan.Notes) Console.WriteLine($"  {note}");
            var receipt = ModArchiveInstaller.Install(plan, game, Path.Combine(Installations.DataFolder(game), "mods"));
            Console.WriteLine($"Installed {receipt.Files.Count} file(s); receipt {receipt.Id}.");
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        finally
        {
            if (plan is not null) try { ModArchiveInstaller.DeleteStaging(plan); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    // Launch / Launch VR without the window, with the saved settings and presets; this process is
    // the session supervisor and returns when rFactor has closed and the files are restored.
    private static int LaunchFromCommandLine(string[] args)
    {
        AttachConsole(-1);
        string? game = null, profile = null, rfm = null, car = null, track = null, startMode = null;
        bool vr = false, dryRun = false;
        var environment = new Dictionary<string, string>();
        for (var i = 0; i < args.Length; ++i)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            try
            {
                switch (args[i])
                {
                    case "--game": game = Installations.Normalize(Next()); break;
                    case "--profile": profile = Next(); break;
                    case "--mod": rfm = Next(); break;
                    case "--car": car = Next(); break;
                    case "--track": track = Next(); break;
                    case "--vr": vr = true; break;
                    case "--start":
                        startMode = Next().ToLowerInvariant();
                        if (!StartModes.Valid(startMode)) throw new ArgumentException("--start expects practice, race or menu.");
                        break;
                    case "--dry-run": dryRun = true; break;
                    case "--env":
                        var pair = Next().Split('=', 2);
                        if (pair.Length != 2) throw new ArgumentException("--env expects RF1VR_NAME=VALUE.");
                        environment[pair[0]] = pair[1];
                        break;
                    default: throw new ArgumentException("Unknown option " + args[i] + ".");
                }
            }
            catch (ArgumentException error) { Console.Error.WriteLine(error.Message + Environment.NewLine + Usage); return 64; }
        }
        if (game is null || rfm is null || car is null || track is null) { Console.Error.WriteLine(Usage); return 64; }
        try
        {
            if (Installations.Problem(game) is { } problem) { Console.Error.WriteLine(problem); return 1; }
            profile ??= Installations.Profiles(game).FirstOrDefault() ?? throw new IOException("This install has no rFactor profile yet.");
            var content = DriveContent.Load(game);
            rfm = DriveContent.CommandLineMod(rfm);
            if (!content.Mods.Any(m => m.File.Equals(rfm, StringComparison.OrdinalIgnoreCase)))
                throw new IOException($"No mod {rfm} in {game}. Mods: {string.Join(", ", content.Mods.Select(m => m.File))}.");
            var vehicle = LaunchPlan.Resolve(content.Cars(rfm), car) ?? throw new IOException($"The mod {rfm} has no car {car} (or more than one by that name).");
            var scene = LaunchPlan.Resolve(content.Tracks(rfm, vehicle), track) ?? throw new IOException($"The mod {rfm} has no track {track} (or more than one by that name).");
            var choices = LauncherSettings.Load();
            if (startMode is not null) choices = choices with { Start = startMode };
            var request = LaunchPlan.Request(game, profile, vr, content, rfm, vehicle, scene, choices, ModPresets.Load(), environment);
            if (GameSession.Problem(request, GameSession.ProxySource()) is { } refused) { Console.Error.WriteLine(refused); return 1; }
            if (dryRun)
            {
                Console.WriteLine($"Would launch {rfm}: {vehicle} on {scene}{(vr ? " in VR" : "")}, profile {profile}, start {request.Start}.");
                foreach (var (key, value) in request.Selection) Console.WriteLine($"  player file: {key}=\"{value}\"");
                if (request.Vr) foreach (var (key, value) in GameSession.VrPlayerKeys(request)) Console.WriteLine($"  player file (put back after): {key}=\"{value}\"");
                if (request.CareerFile is not null) Console.WriteLine($"  career file: {request.CareerFile} SinglePlayerVehicle=\"{request.CareerVehicle}\"");
                if (request.QuickRfm is not null) Console.Write($"  quick drive: rFm\\{request.QuickRfmName} ({request.QuickRfm.Length} bytes){Environment.NewLine}{CodePages.Windows1252.GetString(request.QuickRfm)}{Environment.NewLine}");
                foreach (var (name, value) in request.ProxyEnvironment ?? []) Console.WriteLine($"  renderer: {name}={value}");
                return 0;
            }
            Console.WriteLine($"Launching {rfm}: {vehicle} on {scene}{(vr ? " in VR" : "")}.");
            var code = GameSession.Run(request);
            if (GameSession.ReadStatus(game) is { } status) Console.WriteLine(status.Message);
            return code;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    // The names --launch takes: the install's mods, or one mod's cars and tracks.
    private static int ListContent(string game, string? rfm)
    {
        AttachConsole(-1);
        try
        {
            var content = DriveContent.Load(game);
            Console.WriteLine(content.Summary);
            if (rfm is null)
            {
                foreach (var mod in content.Mods) Console.WriteLine($"{mod.File,-28} {mod.Label}");
                Console.WriteLine(content.LooseSummary);
                return 0;
            }
            rfm = DriveContent.CommandLineMod(rfm);
            Console.WriteLine(content.Describe(rfm));
            Console.WriteLine("Cars:");
            foreach (var car in content.Cars(rfm)) Console.WriteLine($"  {car.Path}  |  {car.Label}");
            Console.WriteLine("Tracks:");
            foreach (var track in content.Tracks(rfm, null)) Console.WriteLine($"  {track.Path}  |  {track.Label}");
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    // Installer helpers (Phase 3, installer\rFactor1VR.iss): suggest the Steam game folder, then
    // refuse to install or uninstall while the game runs or a session's files are staged there.
    private static int Discover(string output)
    {
        try
        {
            File.WriteAllText(output, Installations.FindSteam() ?? "", new UTF8Encoding(false));
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return 1; }
    }

    internal static string? InstallProblem(bool install, string game)
    {
        var classic = File.Exists(Path.Combine(game, Installations.GameExe));
        if (install && classic && Installations.Problem(game) is { } problem) return problem;
        if (!classic && OpenRFactor.ValidData(game) == null)
            return install ? @"Select an rFactor 1.255 installation or an Open-rFactor data folder containing GameData and UIData\UI.OSC." : null;
        if (classic && Installations.IsRunning(game)) return "rFactor is running from this folder. Close it first.";
        if (GameSession.Pending(game))
            return "An rFactor 1 VR session is active or was interrupted. Close the game, open rFactor 1 VR and choose Restore original files first.";
        return null;
    }

    private static int CheckForInstaller(bool install, string game, string errorLog)
    {
        var problem = InstallProblem(install, Installations.Normalize(game));
        if (problem is null) return 0;
        try { File.WriteAllText(errorLog, problem, new UTF8Encoding(false)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return 1;
    }
}
