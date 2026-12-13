using Microsoft.Win32;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace RFactor1VR;

// rFactor installs: the Steam copy (app 339790) and folders the player adds (other copies, e.g. one
// per big mod). Each is recognised by rFactor.exe's SHA-256 (the proxy's game_build.h lists the
// same builds) and gets its own data folder for its session journal, mod receipts and caches.
internal static partial class Installations
{
    public const int SteamAppId = 339790;
    public const string GameExe = "rFactor.exe";

    // Builds the proxy supports (src/game_build.h, same names). Steam: the 2015 Steam rebuild, which
    // SteamStub starts only with Steam running; the 2007 release of 1.255 has no Steam in it.
    // ControllerCodes: the size of the build's input-name table (ControllerCodes.cs): the 2007 build's
    // is the Steam table's first 193 codes, JOY1-JOY3 with buttons 1-32.
    public sealed record GameBuild(string Sha256, string Name, bool Steam, int ControllerCodes);

    public static readonly GameBuild[] SupportedBuilds =
    [
        new("84CB37A9E8E63ABAF057AF6E4AA2011125A9E915BFBE1F160AFC2DA0D19D1466", "Steam 1.255", Steam: true, ControllerCodes: 577),
        new("0D7E79B03036952175FBBF1A4FD81E7347E2E207815389A02D096533830686C7", "1.255 (2007)", Steam: false, ControllerCodes: 193),
    ];

    public static string Normalize(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    [GeneratedRegex("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex InstallDir();

    // The Steam copy, from the app manifest in any Steam library.
    public static string? FindSteam()
    {
        foreach (var library in SteamLibrary.SteamLibraries())
        {
            try
            {
                var manifest = Path.Combine(library, "steamapps", $"appmanifest_{SteamAppId}.acf");
                if (!File.Exists(manifest)) continue;
                var match = InstallDir().Match(File.ReadAllText(manifest));
                if (!match.Success) continue;
                var folder = Path.Combine(library, "steamapps", "common", match.Groups[1].Value);
                if (File.Exists(Path.Combine(folder, GameExe))) return Normalize(DiskCase(folder));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return null;
    }

    // A folder as it is spelled on disk. Steam's registry path is lower case ("c:\program files (x86)\
    // steam"), which the launcher and the installer's folder page would otherwise show.
    internal static string DiskCase(string folder)
    {
        try
        {
            var directory = new DirectoryInfo(Path.GetFullPath(folder));
            if (directory.Parent is not { } parent) return directory.FullName.ToUpperInvariant();
            var name = parent.EnumerateDirectories(directory.Name).FirstOrDefault()?.Name ?? directory.Name;
            return Path.Combine(DiskCase(parent.FullName), name);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { return folder; }
    }

    private static readonly Dictionary<string, (long Size, DateTime Written, string Hash)> hashes = new(StringComparer.OrdinalIgnoreCase);

    public static string ExeHash(string folder)
    {
        var exe = Path.Combine(folder, GameExe);
        var info = new FileInfo(exe);
        lock (hashes)
        {
            if (hashes.TryGetValue(exe, out var known) && known.Size == info.Length && known.Written == info.LastWriteTimeUtc) return known.Hash;
        }
        var hash = SafeFiles.Sha256(exe);
        lock (hashes) hashes[exe] = (info.Length, info.LastWriteTimeUtc, hash);
        return hash;
    }

    public static GameBuild? Build(string folder)
    {
        try
        {
            var hash = ExeHash(folder);
            return SupportedBuilds.FirstOrDefault(b => b.Sha256.Equals(hash, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    public static string? BuildName(string folder) => Build(folder)?.Name;

    // Why this folder cannot be used, or null when it can.
    public static string? Problem(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "Choose an rFactor folder (the one that contains rFactor.exe).";
        if (!Directory.Exists(folder)) return $"The rFactor folder is missing: {folder}";
        if (!File.Exists(Path.Combine(folder, GameExe))) return $"{folder} does not contain {GameExe}.";
        if (!Directory.Exists(Path.Combine(folder, "GameData"))) return $"{folder} has no GameData folder; it is not a complete rFactor install.";
        if (BuildName(folder) is null)
            return $"This {GameExe} is not a version rFactor 1 VR supports. Supported: {string.Join(", ", SupportedBuilds.Select(b => b.Name))}. On Steam, let Steam update rFactor.";
        return null;
    }

    internal static string? LauncherParent => Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))?.FullName;

    // Only list folders with the original executable in the Direct3D 9 picker.
    public static string? Home() => LauncherParent is { } folder && File.Exists(Path.Combine(folder, GameExe)) ? folder : null;

    // The folders the launcher lists: Steam's copy, its own rFactor folder (Home), then those added with
    // Add folder…, each once.
    public static List<string> Listed(string? steam, string? home, IEnumerable<string> added)
    {
        var folders = new List<string>();
        foreach (var folder in new[] { steam, home }.Concat(added))
            if (folder is not null && !folders.Contains(folder, StringComparer.OrdinalIgnoreCase)) folders.Add(folder);
        return folders;
    }

    public static string Label(string folder, string? steam) =>
        steam is not null && folder.Equals(steam, StringComparison.OrdinalIgnoreCase) ? $"Steam: {folder}" : folder;

    // %LOCALAPPDATA%\rFactor1VR\installs\<hash of the folder path>.
    public static string DataFolder(string folder)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(folder).ToUpperInvariant())))[..16];
        return Path.Combine(LauncherSettings.DataDirectory, "installs", key);
    }

    public static string LogDirectory => Path.Combine(LauncherSettings.DataDirectory, "sessions");

    // Profiles: UserData\<name>\<name>.PLR (the game's +profile "<name>").
    public static IReadOnlyList<string> Profiles(string folder)
    {
        var userData = Path.Combine(folder, "UserData");
        if (!Directory.Exists(userData)) return [];
        try
        {
            return [.. Directory.EnumerateDirectories(userData)
                .Select(Path.GetFileName).OfType<string>()
                .Where(name => File.Exists(PlayerFilePath(folder, name)))
                .Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    public static string PlayerFilePath(string folder, string profile) => Path.Combine(folder, "UserData", profile, profile + ".PLR");

    // Profile names the game's command line accepts: no quotes or path characters.
    public static bool ValidProfile(string name) =>
        name.Length is > 0 and <= 64 && name.IndexOfAny(['"', '\\', '/', ':', '*', '?', '<', '>', '|']) < 0 && name.Trim() == name;

    // rFactor.exe processes started from this folder.
    public static IReadOnlyList<Process> Running(string folder)
    {
        var found = new List<Process>();
        var exe = Path.Combine(Normalize(folder), GameExe);
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(GameExe)))
        {
            if (ImagePath(process) is { } path && path.Equals(exe, StringComparison.OrdinalIgnoreCase)) found.Add(process);
            else process.Dispose();
        }
        return found;
    }

    public static bool IsRunning(string folder)
    {
        var running = Running(folder);
        foreach (var process in running) process.Dispose();
        return running.Count > 0;
    }

    public static Process? VideoSetup(string folder)
    {
        var exe = Path.Combine(Normalize(folder), "rF Config.exe");
        Process? found = null;
        foreach (var process in Process.GetProcessesByName("rF Config"))
        {
            if (found is null && ImagePath(process) is { } path && path.Equals(exe, StringComparison.OrdinalIgnoreCase))
                found = process;
            else process.Dispose();
        }
        return found;
    }

    public static bool SteamRunning()
    {
        var processes = Process.GetProcessesByName("steam");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    // Steam keeps its process id in HKCU\Software\Valve\Steam\ActiveProcess (pid), and rFactor's SteamStub
    // reads it to see whether Steam runs. A steam.exe that ran only briefly (a steam:// link, steam -applaunch)
    // can leave its own id there. SteamStub then finds no Steam and hands every start to Steam (exit code 53),
    // and Steam starts rFactor from its own folder, never from a copy the player added. So before a start, an
    // id that is not the one running Steam is set to it.
    internal static int? SteamProcessIdRepair(int? registered, IReadOnlyCollection<int> running) =>
        running.Count == 1 && registered != running.First() ? running.First() : null;

    // A note for the session log when the id was put right, else null.
    public static string? RepairSteamProcessId()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess", writable: true);
            if (key is null) return null;
            var registered = key.GetValue("pid") is int value ? value : (int?)null;
            var processes = Process.GetProcessesByName("steam");
            var running = processes.Select(p => p.Id).ToList();
            foreach (var process in processes) process.Dispose();
            if (SteamProcessIdRepair(registered, running) is not { } pid) return null;
            key.SetValue("pid", pid, RegistryValueKind.DWord);
            return $"Steam's process id in the registry was {(registered is { } old ? old.ToString(CultureInfo.InvariantCulture) : "missing")}, " +
                   $"not the running Steam's; set it to {pid} so that rFactor starts here, not through Steam.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    // Works for the 32-bit game from the 64-bit launcher without opening the process for reading.
    public static string? ImagePath(Process process)
    {
        var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, process.Id);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            var size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
        }
        finally { CloseHandle(handle); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
