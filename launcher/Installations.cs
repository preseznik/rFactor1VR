using System.Diagnostics;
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

    // Builds the proxy supports (src/game_build.h).
    public static readonly (string Sha256, string Name)[] SupportedBuilds =
    [
        ("84CB37A9E8E63ABAF057AF6E4AA2011125A9E915BFBE1F160AFC2DA0D19D1466", "Steam 1.255"),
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

    public static string? BuildName(string folder)
    {
        try
        {
            var hash = ExeHash(folder);
            return SupportedBuilds.FirstOrDefault(b => b.Sha256.Equals(hash, StringComparison.OrdinalIgnoreCase)).Name;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    // Why this folder cannot be used, or null when it can.
    public static string? Problem(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "Choose an rFactor folder (the one that contains rFactor.exe).";
        if (!Directory.Exists(folder)) return $"The rFactor folder is missing: {folder}";
        if (!File.Exists(Path.Combine(folder, GameExe))) return $"{folder} does not contain {GameExe}.";
        if (!Directory.Exists(Path.Combine(folder, "GameData"))) return $"{folder} has no GameData folder; it is not a complete rFactor install.";
        if (BuildName(folder) is null)
            return $"This {GameExe} is not a version rFactor 1 VR supports. Supported: {string.Join(", ", SupportedBuilds.Select(b => b.Name))} (update rFactor through Steam).";
        return null;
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
