using System.Globalization;

namespace RFactor1VR;

// A picture rFactor saved with its Screenshot control.
internal sealed record ScreenshotFile(string Path, long Size, DateTime Taken)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Format => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant() switch { "JPEG" => "JPG", var type => type };
    // DDS is rFactor's texture format: Windows does not show it.
    public bool CanShow => !Path.EndsWith(".dds", StringComparison.OrdinalIgnoreCase);
}

// What a screenshot shows, from the results of the session it was taken in (Screenshots.Session): the
// player's car (the .veh file name and its name), the layout (the GDB's TrackName) and its venue, and
// the session (Practice 1, Race, ...).
internal sealed record ScreenshotSession(string VehFile, string CarName, string Track, string Venue, string Label, DateTimeOffset Started);

// The control that takes a screenshot, as the next launch has it: Text names it ("F12", "JOY1 B5"),
// or is "Not bound"; FromLauncher when it is the Controls page's binding rather than the profile's.
internal sealed record ScreenshotControl(string Text, bool Bound, bool FromLauncher);

// rFactor's screenshots (ProJict ccf5b048). rFactor has a Screenshot control (F12 in a new profile's
// Controller.ini: "(0, 88)", DIK_F12), which saves the picture it shows into the folder Config.ini's
// ScreenShotsDir names (UserData\ScreenShots\ by default), in the profile's "Screenshot File Type"
// (Player.PLR, [ Graphic Options ]): 0 rFactor's default (JPG), 1 BMP, 2 JPG, 3 PNG, 4 DDS.
internal static class Screenshots
{
    public const string DefaultFolder = @"UserData\ScreenShots\";
    public const string FileTypeKey = "Screenshot File Type";
    public const string Action = "Screenshot";
    public const int DefaultKey = 0x58; // DIK_F12
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".bmp", ".dds"];

    // The formats to choose from, rFactor's value for each (its 2, also JPG, shows as JPG).
    public static readonly (int Value, string Label)[] Formats = [(0, "JPG"), (3, "PNG (larger, no loss)"), (1, "BMP"), (4, "DDS (not shown here)")];

    // The install's screenshot folder, as Config.ini names it, without the "\" it ends with there: Explorer
    // opens Documents instead of a quoted folder that ends in "\" (C:\Program Files (x86)\...\ScreenShots\).
    public static string Folder(string game) => Path.TrimEndingDirectorySeparator(Configured(game));

    private static string Configured(string game)
    {
        var configured = DefaultFolder;
        try
        {
            var config = Path.Combine(game, "Config.ini");
            if (File.Exists(config) && GameTextFile.Load(config).Get("ScreenShotsDir") is { Length: > 0 } dir && dir.IndexOfAny(Path.GetInvalidPathChars()) < 0) configured = dir;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        try { return Path.GetFullPath(Path.Combine(game, configured)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return Path.GetFullPath(Path.Combine(game, DefaultFolder)); }
    }

    // The pictures in the folder and its folders, newest first.
    public static List<ScreenshotFile> Load(string folder)
    {
        var found = new List<ScreenshotFile>();
        if (!Directory.Exists(folder)) return found;
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        foreach (var path in Directory.EnumerateFiles(folder, "*", options))
        {
            if (!Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) continue;
            try
            {
                var info = new FileInfo(path);
                if (info.Length > 0) found.Add(new ScreenshotFile(info.FullName, info.Length, info.LastWriteTime));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        found.Sort((a, b) => b.Taken.CompareTo(a.Taken));
        return found;
    }

    public static void Delete(string path, bool recycle = true) => Replays.Delete(path, recycle);

    // ---- the car and track ----

    // The results files with when each was written, for Session.
    public static List<(ResultFile File, DateTimeOffset Written)> Written(ResultsLibrary results)
    {
        var files = new List<(ResultFile, DateTimeOffset)>();
        foreach (var file in results.Files)
        {
            try { if (File.Exists(file.Path)) files.Add((file, new DateTimeOffset(File.GetLastWriteTime(file.Path)))); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return files;
    }

    // The session a screenshot was taken in, from rFactor's results files: each weekend's file names the
    // track, the player's car and when each session started, and is written when the player leaves the
    // track, so after the pictures taken on it. A screenshot up to a minute before the first session
    // (while it loads) or three after the file was written (the garage and results screens) counts too.
    // When weekends overlap so, the one it was taken inside of, else the one that started last. The
    // launcher keeps every results file (ResultsArchive), so older screenshots are found as well; ones
    // taken in the menus, or in a session rFactor wrote no results for, have none.
    public static ScreenshotSession? Session(DateTime taken, IReadOnlyList<(ResultFile File, DateTimeOffset Written)> files)
    {
        var when = new DateTimeOffset(taken);
        (ResultFile File, DateTimeOffset Start, bool Inside)? best = null;
        foreach (var (file, written) in files)
        {
            var played = file.Sessions.Where(s => s.Player is not null).ToList();
            if (played.Count == 0) continue;
            var start = played.Min(s => Started(s, file));
            if (written < start || when < start - Early || when > written + Late) continue;
            var inside = when >= start && when <= written;
            if (best is not { } current || (inside && !current.Inside) || (inside == current.Inside && start > current.Start)) best = (file, start, inside);
        }
        if (best is not { File: var weekend }) return null;
        var sessions = weekend.Sessions.Where(s => s.Player is not null).OrderBy(s => Started(s, weekend)).ToList();
        var session = sessions.LastOrDefault(s => Started(s, weekend) <= when + Early) ?? sessions[0];
        var player = session.Player!;
        return new ScreenshotSession(player.VehFile, ModCatalog.FirstNonEmpty(player.VehName, Path.GetFileNameWithoutExtension(player.VehFile)),
            weekend.Track, weekend.Venue, session.Label, Started(session, weekend));
    }

    private static readonly TimeSpan Early = TimeSpan.FromMinutes(1), Late = TimeSpan.FromMinutes(3);

    private static DateTimeOffset Started(ResultSession session, ResultFile file) => session.Started != DateTimeOffset.MinValue ? session.Started : file.Started;

    // ---- the profile's format ----
    public static int? FileType(GameTextFile player) => RaceSettings.WholeNumber(player, FileTypeKey) is { } value && value is >= 0 and <= 4 ? value : null;

    public static int? FileType(string playerPath)
    {
        try { return File.Exists(playerPath) ? FileType(GameTextFile.Load(playerPath)) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    // rFactor's 0 and 2 are both JPG.
    public static int Same(int value) => value == 2 ? 0 : value;

    // What a launch writes into the profile: the format chosen here, when it is not the profile's.
    public static Dictionary<string, string> Changes(int? chosen, int? profile) =>
        chosen is { } value && profile is { } current && Same(value) != Same(current)
            ? new() { [FileTypeKey] = value.ToString(CultureInfo.InvariantCulture) } : [];

    public static string FormatLabel(int? value) => value is { } v ? Formats.FirstOrDefault(f => f.Value == Same(v)).Label?.Split(' ')[0] ?? "JPG" : "JPG";

    // ---- the control ----
    // The launcher's bindings (the Controls page) replace the profile's for the launches they apply to.
    public static ScreenshotControl Control(string? game, string? profile, bool vr = true)
    {
        try
        {
            var controls = DrivingControls.Load();
            if (controls.Enabled && (vr || controls.AlsoFlat) && controls.Bindings.FirstOrDefault(b => b.Action == Action) is { } binding)
                return new ScreenshotControl(binding.Unbound ? "Not bound" : Short(DrivingControls.Describe(binding)), !binding.Unbound, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        (int Device, int Code)? value = null;
        try
        {
            if (game is not null && profile is not null && DrivingControls.ControllerFilePath(game, profile) is { } path &&
                DrivingControls.ProfileBindings(GameTextFile.Load(path)).TryGetValue(Action, out var bound)) value = bound;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        var key = value ?? (ControllerCodes.KeyboardDevice, DefaultKey);
        return ControllerCodes.IsEmpty(key) ? new ScreenshotControl("Not bound", false, false) : new ScreenshotControl(Short(ControllerCodes.Describe(key)), true, false);
    }

    private static string Short(string text) => text.StartsWith("Keyboard ", StringComparison.Ordinal) ? text["Keyboard ".Length..] : text;

    // "Press F12 in rFactor …", or how to bind it.
    public static string HowTo(ScreenshotControl control) => control.Bound
        ? $"Press {control.Text} in rFactor, flat or in VR, to take one" + (control.FromLauncher ? " (the Controls page's binding)." : ".")
        : "rFactor's Screenshot control is not bound: bind it on the Controls page (Session), or in rFactor's Controls.";

    public static string Summary(int count, long bytes) =>
        count == 0 ? "No screenshots yet." : $"{count} screenshot{(count == 1 ? "" : "s")}, {Replays.SizeText(bytes)}.";
}
