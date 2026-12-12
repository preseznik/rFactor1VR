using System.Text.Json;
using System.Text.Json.Serialization;

namespace RFactor1VR;

// What the player picked for one install: profile, mod (.rfm file name, or QuickDrive), car (.veh
// path relative to the game folder) and track (.gdb path, relative).
internal sealed record InstallChoice(string Folder, string? Profile = null, string? Mod = null, string? Car = null, string? Track = null, VideoSettings? Video = null);

// Launcher choices, saved by Save settings or a launch (settings.json in the data folder).
// RecenterKey / RecenterModifiers: the shortcut that recentres in VR (virtual-key code, 0 for none; Ctrl 1,
// Alt 2, Shift 4: Ctrl+Delete by default). RecenterButton: a controller button that recentres too.
// Mirrors: the game's Rearview setting for VR sessions (0 off, 1 centre and side, 2 centre, 3 side).
// SkipIntro: no intro videos (the ISI logo, the mod's film, the pre-game film) for every launch.
// Start: where a launch begins (StartModes): the main menu, or straight in the car on the chosen track,
// alone (practice) or in a quick race.
// SeatPanelKeys / SeatPanelPad / SeatPanelWheel: the in-game seat and HUD panel's keys, Xbox controller
// buttons and wheel buttons (PanelControls.cs: PanelKeys, PanelPad, PanelWheel formats).
// PadRumble: an Xbox controller's rumble from rFactor's force feedback (src/pad_rumble.cpp), in percent:
// 0 off, 100 rFactor's own strength, up to 400 (weak rumble about that many times stronger).
// PadEngine / PadBraking: with PadRumble on, the engine and braking rumble the mod adds from rFactor's
// telemetry, 0 (off) to 100 percent in steps of 5.
// DiagnosticLogging (Logs tab): extra logging for bug reports, each part on its own switch, all off while
// DiagnosticLogging is off. TraceRFactor: rFactor's own trace (+trace=5, UserData\LOG\trace.txt copied into the
// session's log folder). CrashDump: a full-memory dump into the log folder when rFactor crashes. FileOpenLog: the
// renderer keeps the last files rFactor opened and logs them when it crashes (and when it closes).
// ModernInterface: the Classic window's dark blue style. ClassicInterface: open the Classic (Windows Forms)
// window instead of the Modern (WPF) one; each interface's Advanced page switches, and --classic / --modern
// choose for one launch. Theme: the Modern interface's theme (Modern/Themes.cs), DarkBlue, rFactor or
// Bohloney; one this version does not know shows Dark blue and leaves the other settings as they are.
internal sealed record Choices(
    bool ModernInterface = true,
    string Runtime = OpenXrRuntimes.Default,
    string? SelectedInstall = null,
    string[]? AddedInstalls = null,
    InstallChoice[]? Selections = null,
    int RecenterKey = Choices.DefaultRecenterKey,
    int Mirrors = 1,
    bool MirrorsOnce = true,
    bool ShadowsOnce = true,
    bool DesktopMirror = true,
    bool VrComfort = true,
    bool DiagnosticLogging = false,
    bool SkipIntro = true,
    string Start = StartModes.Practice,
    int RecenterModifiers = RecenterShortcut.Ctrl,
    DrivingBinding? RecenterButton = null,
    string SeatPanelKeys = PanelKeys.Default,
    string SeatPanelPad = PanelPad.Default,
    string SeatPanelWheel = "",
    int PadRumble = Choices.DefaultPadRumble,
    ChaseCameraSettings? ChaseCamera = null,
    int CockpitNearCm = 1,
    int PadEngine = Choices.DefaultPadEngine,
    int PadBraking = Choices.DefaultPadBraking,
    bool TraceRFactor = true,
    bool CrashDump = true,
    bool FileOpenLog = true,
    bool ClassicInterface = false,
    int VrResolutionPercent = 100,
    string Theme = Modern.Themes.DarkBlue,
    bool Apps = false, int AppsEdge = 0, bool FloatingApps = true)
{
    public static readonly string[] Edges = ["Top", "Bottom", "Left", "Right"];
    public const int MinVrResolution = 50, MaxVrResolution = 150;
    public const int DefaultRecenterKey = 0x2E;
    public const int DefaultPadRumble = 300, MinPadRumble = 100, MaxPadRumble = 400;
    public static bool ValidPadRumble(int value) => value == 0 || value is >= MinPadRumble and <= MaxPadRumble;
    public const int DefaultPadEngine = 40, DefaultPadBraking = 60;
    public static bool ValidPadEffect(int value) => value is >= 0 and <= 100 && value % 5 == 0;
    public static readonly string[] MirrorLabels = ["Off", "Centre and side", "Centre only", "Side only"];

    private bool ValidButton
    {
        get
        {
            if (RecenterButton is null) return true;
            try { DeviceRecenter.Validate(RecenterButton); return true; }
            catch (IOException) { return false; }
        }
    }

    [JsonIgnore] public IReadOnlyList<string> Added => AddedInstalls ?? [];

    public InstallChoice For(string folder) =>
        Selections?.FirstOrDefault(s => s.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)) ?? new InstallChoice(folder);

    public Choices With(InstallChoice choice) => this with
    {
        Selections = [.. (Selections ?? []).Where(s => !s.Folder.Equals(choice.Folder, StringComparison.OrdinalIgnoreCase)), choice],
    };

    [JsonIgnore] public bool Valid => Runtime is not null && OpenXrRuntimes.Valid(Runtime) && RecenterShortcut.Valid(RecenterKey, RecenterModifiers) && ValidButton && Mirrors is >= 0 and <= 3 && StartModes.Valid(Start) &&
        SeatPanelKeys is not null && PanelKeys.TryParse(SeatPanelKeys, out _) && SeatPanelPad is not null && PanelPad.TryParse(SeatPanelPad, out _) &&
        SeatPanelWheel is not null && PanelWheel.TryParse(SeatPanelWheel, out _) && ValidPadRumble(PadRumble) && ValidPadEffect(PadEngine) && ValidPadEffect(PadBraking) && CockpitNearCm is >= 1 and <= 10 &&
        VrResolutionPercent is >= MinVrResolution and <= MaxVrResolution && AppsEdge is >= 0 and <= 3;
}

internal static class LauncherSettings
{
    private static string? dataOverride;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    // %LOCALAPPDATA%\rFactor1VR (the proxy logs there too when no log folder is given).
    public static string DataDirectory
    {
        get
        {
            if (dataOverride is not null) return dataOverride;
            var userData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (string.IsNullOrWhiteSpace(userData)) userData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(userData, "rFactor1VR");
        }
    }

    // Self-tests point every file at a temporary folder.
    internal static void UseDataDirectory(string? folder) => dataOverride = folder;

    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public static string WindowPath => Path.Combine(DataDirectory, "launcher-window.json");

    public static Choices Load()
    {
        try
        {
            if (!File.Exists(SettingsPath) || new FileInfo(SettingsPath).Length > 1 << 20) return new();
            var choices = JsonSerializer.Deserialize<Choices>(File.ReadAllText(SettingsPath), Options);
            return choices is { Valid: true } ? choices : new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public static void Save(Choices choices)
    {
        if (!choices.Valid) throw new ArgumentException("Unsupported launcher setting.");
        SafeFiles.WriteAtomically(SettingsPath, JsonSerializer.Serialize(choices, Options) + Environment.NewLine);
    }

    public static LauncherWindow LoadWindow()
    {
        try
        {
            if (!File.Exists(WindowPath) || new FileInfo(WindowPath).Length > 4096) return new();
            var value = JsonSerializer.Deserialize<LauncherWindow>(File.ReadAllText(WindowPath));
            return value is { Valid: true } ? value : new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public static void SaveWindow(LauncherWindow value)
    {
        if (!value.Valid) return;
        SafeFiles.WriteAtomically(WindowPath, JsonSerializer.Serialize(value, Options));
    }
}

// Where a launch begins. Practice and Race go from the main menu straight into the car on the chosen
// track, through the game's own start (src/game_start.cpp): alone (the game's testing mode) or in its
// quick race, with the profile's quick race settings (opponents, laps).
internal static class StartModes
{
    public const string Menu = "menu", Practice = "practice", Race = "race";
    public static readonly (string Value, string Label)[] All =
        [(Practice, "Practice: alone on the track"), (Race, "Race: a quick race against the AI"), (Menu, "Main menu")];

    public static bool Valid(string? value) => All.Any(m => m.Value == value);

    // The renderer's RF1VR_START: the game mode it starts in (1 testing, 2 quick race), 0 for the main menu.
    public static string RendererValue(string value) => value switch { Practice => "1", Race => "2", _ => "0" };
}
