using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RFactor1VR;

// +host stops at rFactor's name/password dialog. The stock dedicated program can open the selected
// event unattended. Keep it attached to the session supervisor so the launcher window can close safely.
internal sealed class ClassicServer : IDisposable
{
    private readonly string folder;
    private readonly Action<string> note;
    private Process? process;
    private System.Threading.Timer? renewal;
    private bool disposed;

    private ClassicServer(string folder, Action<string> note)
    {
        this.folder = folder;
        this.note = note;
    }

    internal static ClassicServer Start(SessionRequest request, Multiplayer lobby, string password, Action<string> note)
    {
        lobby.Validate(password);
        var exe = Path.Combine(request.Game, "rFactor Dedicated.exe");
        if (!File.Exists(exe)) throw new IOException("Hosting requires rFactor Dedicated.exe in the game folder.");
        if (lobby.Players > 32) throw new IOException("Choose up to 32 slots for original rFactor.");
        var ports = Multiplayer.UdpPorts();
        if (ports.Contains(lobby.Port) || ports.Contains(lobby.Port - 100))
            throw new IOException("The game or query port is already in use. Choose another game port.");
        var profile = "RF1VR_" + Guid.NewGuid().ToString("N")[..10];
        var folder = SessionJournal.CheckRelative(request.Game, Path.Combine("UserData", profile));
        if (Directory.Exists(folder)) throw new IOException("The temporary server profile already exists.");
        Directory.CreateDirectory(folder);
        var server = new ClassicServer(folder, note);
        try
        {
            server.Configure(request, profile, lobby, password);
            var start = new ProcessStartInfo(exe) {
                UseShellExecute = false, WorkingDirectory = request.Game, WindowStyle = ProcessWindowStyle.Minimized,
                Arguments = $"+profile \"{profile}\" +oneclick +portstart {lobby.Port} +queryportstart {lobby.Port - 100} +maxplayers {lobby.Players}"
            };
            start.Environment.Remove(Multiplayer.Secret);
            server.process = Process.Start(start) ?? throw new IOException("rFactor Dedicated could not start.");
            for (int i = 0; i < 120 && !server.process.WaitForExit(250); ++i)
            {
                ports = Multiplayer.UdpPorts();
                if (ports.Contains(lobby.Port) && ports.Contains(lobby.Port - 100))
                {
                    note($"Local dedicated server running on game port {lobby.Port}, query {lobby.Port - 100}.");
                    if (lobby.TrackDay)
                    {
                        // 1.255g limits practice to 165 minutes. Leave a margin for loading and pauses.
                        var interval = TimeSpan.FromMinutes(150);
                        server.renewal = new System.Threading.Timer(_ => server.RestartPractice(), null, interval, interval);
                        note("Track Day active. Restart Weekend scheduled every 150 minutes.");
                    }
                    return server;
                }
            }
            throw new IOException("rFactor Dedicated did not open the requested ports. Check the selected series and layout.");
        }
        catch { server.Dispose(); throw; }
    }

    private void Configure(SessionRequest request, string profile, Multiplayer lobby, string password)
    {
        var series = request.Selection.GetValueOrDefault("Game Description") ?? "";
        var layout = LanRoom.ContentId(request.Selection.GetValueOrDefault("Scene File") ?? "");
        if (series.Length == 0 || series != Path.GetFileName(series) || !series.EndsWith(".rfm", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(request.Game, "rFm", series)) || string.IsNullOrWhiteSpace(layout) || layout.Any(char.IsControl))
            throw new IOException("Choose a valid installed series and layout.");
        var playerFile = Installations.PlayerFilePath(request.Game, request.Profile);
        var player = GameTextFile.Load(playerFile);
        foreach (var (key, value) in lobby.PlayerKeys())
            if (!player.Set(key, value)) throw new IOException($"The profile is missing {key}.");
        player.Set("Game Description", series);
        if (lobby.CarFilter != null)
        {
            // Dedicated inherits the player's previous multiplayer class unless we set it explicitly.
            player.Set("CURNT Allowed Vehicles",lobby.CarFilter);
            note($"Dedicated vehicle classes: {lobby.CarFilter}");
        }
        SafeFiles.WriteAtomically(Path.Combine(folder, profile + ".PLR"), player.ToBytes());
        var settings = GameTextFile.Load(Path.Combine(Path.GetDirectoryName(playerFile)!, "Multiplayer.ini"));
        void Set(string key, object value)
        {
            if (!settings.Set(key, value.ToString()!)) throw new IOException($"Multiplayer.ini is missing {key}.");
        }
        Set("Default Game Name", lobby.Room);
        Set("Join Password", password);
        Set("Admin Password", "");
        Set("SuperAdminPassword", "");
        Set("Announce Host", 0);
        Set("Enable Autodownloads", 0);
        Set("Port Start", lobby.Port);
        Set("Query Port Start", lobby.Port - 100);
        Set("Max MP Players", lobby.Players);
        Set("Minimum AI", lobby.Rules.Opponents!.Value);
        Set("Closed MP Qualify Sessions", 0);
        if (lobby.TrackDay) Set("Pause While Zero Players", 1);
        if (lobby.Practice > 0) Set("Practice 1 Time", lobby.Practice);
        if (lobby.Qualify > 0) Set("Qualifying Time", lobby.Qualify);
        if (lobby.Assembly) Set("Warmup Time", 2);
        SafeFiles.WriteAtomically(Path.Combine(folder, "Multiplayer.ini"), settings.ToBytes());
        var schedule = $"[SETTINGS]\r\nMaxClients={lobby.Players}\r\n[TRACKS]\r\n{layout}\r\n";
        SafeFiles.WriteAtomically(Path.Combine(folder, $"Dedicated{Path.GetFileNameWithoutExtension(series)}.ini"), CodePages.Windows1252.GetBytes(schedule));
    }

    // This is the stock dedicated window's Restart Weekend command. Only address our
    // own child, without changing focus or sending keyboard input to the user's desktop.
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr window, int id);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr command, IntPtr control);
    private void RestartPractice()
    {
        try
        {
            if (disposed || process is not { HasExited:false }) return;
            process.Refresh();
            var window = process.MainWindowHandle;
            const int restart = 1188;
            var button = GetDlgItem(window, restart);
            if (window != IntPtr.Zero && button != IntPtr.Zero && IsWindowEnabled(button) && GetWindowThreadProcessId(button, out var owner) != 0 &&
                owner == process.Id && PostMessageW(window, 0x0111, restart, button))
                note("Track Day requested Restart Weekend.");
            else note("Could not renew practice. Select Restart Weekend in rFactor Dedicated.");
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        { note("Could not renew practice. " + e.Message); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        renewal?.Dispose();
        try
        {
            if (process is { HasExited: false })
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(2500)) { process.Kill(); process.WaitForExit(); }
            }
            // Only the fresh, private server profile created above belongs to this run.
            if (Directory.Exists(folder) && new DirectoryInfo(folder).LinkTarget == null) Directory.Delete(folder, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { note($"Check the temporary server profile {folder}. {e.Message}"); }
        finally { process?.Dispose(); }
    }
}
