using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace RFactor1VR;

// A car in a replay: its slot, driver, .veh file and skin, as the replay's header lists them.
// Safety cars have slots from 104 (rFactor.exe 1.255, 0x46EB63: 104 + the safety car's number); they
// are recorded with the field but take no part in the race. When a mod's SafetyCar is not among the
// cars the mod allows, rFactor uses the first car it allows, with that car's driver's name.
internal sealed record ReplayDriver(int Slot, string Name, string Vehicle, string Skin)
{
    public const int SafetyCarSlot = 104;
    public bool SafetyCar => Slot >= SafetyCarSlot;
}

// A replay in rFactor's replay folder (Config.ini ReplayDir, ReplayFridge\Replays\ by default):
// what its header says (mod, track, cars) and how much session time it covers.
internal sealed record ReplayFile(string Path, long Size, DateTime Modified, bool Compressed, string Mod, string Scene,
    int FocusSlot, IReadOnlyList<ReplayDriver> Drivers, double? Start, double? End)
{
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    public TimeSpan? Length => Start is { } start && End is { } end && end >= start ? TimeSpan.FromSeconds(end - start) : null;

    // The car the replay starts on: the player's in a session they drove.
    public ReplayDriver? Focus => Drivers.FirstOrDefault(d => d.Slot == FocusSlot) ?? Drivers.FirstOrDefault(d => !d.SafetyCar) ?? Drivers.FirstOrDefault();

    // The cars in the session, without the safety car.
    public int Cars => Drivers.Count(d => !d.SafetyCar);
}

// rFactor's replays (.Vcr): gzip when "Compress Replay" is on, otherwise plain. Inside, after the
// gMotor signature line, the header (rFactor.exe 1.255 writes it at 0x43D300, each car at 0x43B380):
//   "IRSR", float version (1.05)
//   4 strings, each int32 length + bytes: the mod (.rfm), an unused one, the scene (.scn), the AI path (.aiw)
//   byte focus slot, byte flags, uint16
//   int32 cars, each: byte slot, byte length + driver, byte length + unused, char[32] .veh, char[32] skin,
//     8 bytes, float time joined, float time left
//   the replay's timeline (camera edits): float, 4 bytes, int32 tracks (their keys are not read here)
//   int32 frames, int32 events, float -10, float start, float end, float length (seconds of session time)
// then the recorded frames.
internal static partial class Replays
{
    public const string DefaultFolder = @"ReplayFridge\Replays\";
    public const string Extension = ".Vcr";
    public const int NameLimit = 60;
    private const int HeaderLimit = 256 * 1024;
    private static readonly Encoding Ansi = CodePages.Windows1252;

    // The install's replay folder, as Config.ini names it.
    public static string Folder(string game)
    {
        var configured = DefaultFolder;
        try
        {
            var config = Path.Combine(game, "Config.ini");
            if (File.Exists(config) && GameTextFile.Load(config).Get("ReplayDir") is { Length: > 0 } dir && dir.IndexOfAny(Path.GetInvalidPathChars()) < 0) configured = dir;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        try { return Path.GetFullPath(Path.Combine(game, configured)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return Path.GetFullPath(Path.Combine(game, DefaultFolder)); }
    }

    // Every replay in the folder; files that are not replays (or not readable) are counted. Leftovers:
    // the recordings rFactor keeps while it runs (_vcr*.tmp), left behind when it did not close normally.
    public static (List<ReplayFile> Replays, int Unreadable, List<FileInfo> Leftovers) Load(string folder)
    {
        var replays = new List<ReplayFile>();
        var unreadable = 0;
        var leftovers = new List<FileInfo>();
        if (!Directory.Exists(folder)) return (replays, 0, leftovers);
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith("_vcr", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                try { leftovers.Add(new FileInfo(path)); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                continue;
            }
            if (!name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) continue;
            if (Read(path) is { } replay) replays.Add(replay);
            else unreadable++;
        }
        return (replays, unreadable, leftovers);
    }

    public static ReplayFile? Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var magic = new byte[2];
            var compressed = file.Read(magic, 0, 2) == 2 && magic[0] == 0x1F && magic[1] == 0x8B;
            file.Position = 0;
            using Stream source = compressed ? new GZipStream(file, CompressionMode.Decompress) : file;
            var header = new byte[HeaderLimit];
            var length = 0;
            for (int read; length < header.Length && (read = source.Read(header, length, header.Length - length)) > 0;) length += read;
            return Parse(header.AsSpan(0, length), path, info.Length, info.LastWriteTimeUtc, compressed);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    // Null when the bytes are not a replay's header (or it is cut short).
    public static ReplayFile? Parse(ReadOnlySpan<byte> data, string path, long size, DateTime modified, bool compressed)
    {
        var at = 0;
        if (data.StartsWith("//"u8))
        {
            var line = data[..Math.Min(data.Length, 256)].IndexOf((byte)'\n');
            if (line < 0) return null;
            at = line + 1;
        }
        var reader = new HeaderReader(data, at);
        if (!reader.Bytes(4).SequenceEqual("IRSR"u8)) return null;
        reader.Skip(4); // version
        var mod = reader.String();
        reader.String();
        var scene = reader.String();
        reader.String(); // .aiw
        var focus = reader.Byte();
        reader.Skip(3);
        var count = reader.Int();
        if (!reader.Ok || count is < 0 or > 1024) return null;
        var drivers = new List<ReplayDriver>(count);
        for (var i = 0; i < count && reader.Ok; i++)
        {
            var slot = reader.Byte();
            var name = Ansi.GetString(reader.Bytes(reader.Byte()));
            reader.Skip(reader.Byte());
            var vehicle = Text(reader.Bytes(32));
            var skin = Text(reader.Bytes(32));
            reader.Skip(16);
            if (reader.Ok) drivers.Add(new ReplayDriver(slot, name, vehicle, skin));
        }
        if (!reader.Ok || mod is null || scene is null) return null;
        var timeline = reader.Position;
        reader.Skip(8);
        var tracks = reader.Int();
        var range = tracks == 0 ? Range(data, reader.Position, exact: true) : null;
        // A replay edited in rFactor's replay studio has a timeline of camera keys: look past it for the range.
        range ??= Range(data, timeline, exact: false);
        return new ReplayFile(path, size, modified, compressed, mod, scene, focus, drivers, range?.Start, range?.End);
    }

    // At the header's end: int32 frames, int32 events, float -10, float start, float end, float end - start.
    // Elsewhere (past a timeline): the first place those fit together.
    private static (double Start, double End)? Range(ReadOnlySpan<byte> data, int from, bool exact)
    {
        if (exact) return RangeAt(data, from);
        ReadOnlySpan<byte> marker = [0x00, 0x00, 0x20, 0xC1];
        for (var at = from; at < data.Length;)
        {
            var found = data[at..].IndexOf(marker);
            if (found < 0) return null;
            var mark = at + found;
            if (mark >= from + 8 && RangeAt(data, mark - 8) is { } range) return range;
            at = mark + 1;
        }
        return null;
    }

    private static (double Start, double End)? RangeAt(ReadOnlySpan<byte> data, int at)
    {
        if (at < 0 || at + 24 > data.Length) return null;
        var frames = BinaryPrimitives.ReadInt32LittleEndian(data[at..]);
        var events = BinaryPrimitives.ReadInt32LittleEndian(data[(at + 4)..]);
        var marker = BinaryPrimitives.ReadSingleLittleEndian(data[(at + 8)..]);
        var start = BinaryPrimitives.ReadSingleLittleEndian(data[(at + 12)..]);
        var end = BinaryPrimitives.ReadSingleLittleEndian(data[(at + 16)..]);
        var length = BinaryPrimitives.ReadSingleLittleEndian(data[(at + 20)..]);
        var fits = frames >= 0 && events >= 0 && marker == -10f && float.IsFinite(start) && float.IsFinite(end) && end >= start &&
                   end - start < 1e7f && Math.Abs(end - start - length) <= 0.01f + 1e-5f * Math.Abs(length);
        return fits ? (start, end) : null;
    }

    private static string Text(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        return Ansi.GetString(end < 0 ? field : field[..end]).Trim();
    }

    private ref struct HeaderReader(ReadOnlySpan<byte> data, int position)
    {
        private readonly ReadOnlySpan<byte> data = data;
        public int Position { get; private set; } = position;
        public bool Ok { get; private set; } = true;

        public ReadOnlySpan<byte> Bytes(int count)
        {
            if (!Ok || count < 0 || Position + count > data.Length) { Ok = false; return []; }
            var bytes = data.Slice(Position, count);
            Position += count;
            return bytes;
        }

        public void Skip(int count) => Bytes(count);
        public int Byte() => Bytes(1) is { Length: 1 } b ? b[0] : 0;
        public int Int() => Bytes(4) is { Length: 4 } b ? BinaryPrimitives.ReadInt32LittleEndian(b) : 0;

        public string? String()
        {
            var length = Int();
            if (length is < 0 or > 1024) { Ok = false; return null; }
            var bytes = Bytes(length);
            return Ok ? Ansi.GetString(bytes) : null;
        }
    }

    // rFactor names replays "<the track's TrackName> <n>" and replaces those, keeping "Number Track
    // Replays" per track; a replay named otherwise stays.
    [GeneratedRegex(@"^(?<track>.+) (?<n>\d{1,4})$")]
    private static partial Regex Numbered();

    public static bool AutoNamed(string name, string? trackName)
    {
        var match = Numbered().Match(name);
        return match.Success && (trackName is null || match.Groups["track"].Value.Equals(trackName, StringComparison.OrdinalIgnoreCase));
    }

    public static string? NameProblem(string name) => Setups.NameProblem(name, "replay", NameLimit);

    public static string PathFor(string folder, string name)
    {
        var path = Path.GetFullPath(Path.Combine(folder, name + Extension));
        var parent = Path.GetDirectoryName(path);
        if (parent is null || !parent.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase))
            throw new IOException($"{name} is not a replay name in this folder.");
        return path;
    }

    // A name for keeping an auto-named replay: the track and when it was saved.
    public static string KeepName(ReplayFile replay, string? trackName, string folder)
    {
        var track = string.IsNullOrWhiteSpace(trackName) ? Numbered().Match(replay.Name) is { Success: true } m ? m.Groups["track"].Value : replay.Name : trackName.Trim();
        var stamp = replay.Modified.ToLocalTime().ToString("yyyy-MM-dd HH.mm", CultureInfo.InvariantCulture);
        if (track.Length > NameLimit - stamp.Length - 4) track = track[..(NameLimit - stamp.Length - 4)].TrimEnd();
        var name = $"{track} {stamp}";
        for (var n = 2; n < 100 && File.Exists(Path.Combine(folder, name + Extension)); ++n) name = $"{track} {stamp} ({n})";
        return name;
    }

    // Adds a replay file to the folder under its own name.
    public static string Import(string source, string folder, bool replace)
    {
        if (Read(source) is null) throw new IOException($"{Path.GetFileName(source)} is not an rFactor replay.");
        var name = Path.GetFileNameWithoutExtension(source);
        if (NameProblem(name) is { } problem) throw new IOException(problem);
        var target = PathFor(folder, name);
        if (File.Exists(target) && !replace) throw new IOException($"There is already a replay called {name}.");
        if (Path.GetFullPath(source).Equals(target, StringComparison.OrdinalIgnoreCase)) return target;
        Directory.CreateDirectory(folder);
        File.Copy(source, target, replace);
        return target;
    }

    public static string Rename(ReplayFile replay, string name)
    {
        if (NameProblem(name) is { } problem) throw new IOException(problem);
        var folder = Path.GetDirectoryName(replay.Path)!;
        var target = PathFor(folder, name);
        if (string.Equals(target, replay.Path, StringComparison.Ordinal)) return target;
        var sameFile = string.Equals(target, replay.Path, StringComparison.OrdinalIgnoreCase);
        if (!sameFile && File.Exists(target)) throw new IOException($"There is already a replay called {name}.");
        File.Move(replay.Path, target);
        return target;
    }

    // To the Recycle Bin by default, so a slip can be undone there.
    public static void Delete(string path, bool recycle = true)
    {
        if (!File.Exists(path)) return;
        if (recycle) FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else File.Delete(path);
    }

    public static void Export(ReplayFile replay, string destination) => File.Copy(replay.Path, destination, true);

    public static string SizeText(long bytes) => bytes switch
    {
        < 1024 * 1024 => $"{Math.Max(1, (bytes + 1023) / 1024)} KB",
        < 1024L * 1024 * 1024 => (bytes / (1024.0 * 1024)).ToString("0.0", CultureInfo.CurrentCulture) + " MB",
        _ => (bytes / (1024.0 * 1024 * 1024)).ToString("0.00", CultureInfo.CurrentCulture) + " GB",
    };

    public static string LengthText(TimeSpan? length) => length is not { } l ? "" :
        l.TotalHours >= 1 ? $"{(int)l.TotalHours}:{l.Minutes:00}:{l.Seconds:00}" : $"{l.Minutes}:{l.Seconds:00}";
}

// rFactor's replay options, as the profile (Player.PLR) keeps them: what the Replays tab's Recording
// shows and changes. As with the race settings, launching writes only what was changed there.
internal sealed record ReplaySettings(
    int? Record = null,        // Record Replays
    int? EverySession = null,  // Save All Replay Sessions
    int? Hotlaps = null,       // Record Hotlaps
    int? Quality = null,       // Replay Fidelity: 0 minimum, 1 low, 2 medium, 3 high, 4 full
    int? PerTrack = null,      // Number Track Replays
    int? Compress = null,      // Compress Replay
    int? PlayerDetail = null,  // Super Player Replay: the player's car at a higher rate
    int? Instant = null,       // Instant Replay Length (seconds)
    int? AutoPlay = null)      // Auto Monitor Replay: play the replay when back at the monitor
{
    internal static readonly (string Key, Func<ReplaySettings, int?> Get, int Min, int Max)[] Fields =
    [
        ("Record Replays", r => r.Record, 0, 1),
        ("Save All Replay Sessions", r => r.EverySession, 0, 1),
        ("Record Hotlaps", r => r.Hotlaps, 0, 1),
        ("Replay Fidelity", r => r.Quality, 0, 4),
        ("Number Track Replays", r => r.PerTrack, 1, 99),
        ("Compress Replay", r => r.Compress, 0, 1),
        ("Super Player Replay", r => r.PlayerDetail, 0, 1),
        ("Instant Replay Length", r => r.Instant, 5, 120),
        ("Auto Monitor Replay", r => r.AutoPlay, 0, 1),
    ];

    public static readonly string[] QualityLabels = ["Minimum", "Low", "Medium", "High", "Full"];

    public static ReplaySettings FromPlayer(GameTextFile player)
    {
        var values = Fields.Select(f => RaceSettings.WholeNumber(player, f.Key) is { } v && v >= f.Min && v <= f.Max ? v : (int?)null).ToArray();
        return new ReplaySettings(values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7], values[8]);
    }

    public static ReplaySettings FromPlayer(string path)
    {
        try { return File.Exists(path) ? FromPlayer(GameTextFile.Load(path)) : new ReplaySettings(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new ReplaySettings(); }
    }

    public Dictionary<string, string> Changes(ReplaySettings profile)
    {
        var keys = new Dictionary<string, string>();
        foreach (var (key, get, _, _) in Fields)
            if (get(this) is { } value && get(profile) != value) keys[key] = value.ToString(CultureInfo.InvariantCulture);
        return keys;
    }
}
