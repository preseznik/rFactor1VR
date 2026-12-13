using System.Text.Json;

namespace RFactor1VR;

// A file a session put into the game folder (path relative to it) and the hash it had.
internal sealed record JournalFile(string Path, string Sha256);

// A key a session changed in one of the game's text files (relative path), with the player's
// value before and the value the session wrote.
internal sealed record JournalKey(string File, string Key, string Original, string Applied);

// A line a session added to a list file (UserData\KnownRFMs.ini), removed again afterwards.
internal sealed record JournalLine(string File, string Line);
internal sealed record JournalVideoConfig(byte[]? Original, string AppliedSha256);
internal sealed record JournalCareer(string File, byte[]? Original, string AppliedSha256);

// The record of everything a session changed, saved (atomically) before each change is made, so a
// crash, a killed launcher or a power cut can always be undone: by the session itself when the game
// exits, otherwise at the launcher's next start or with Restore original files.
// Files are removed only while they still have the hash the session wrote; keys get their original
// value back only while they still have the session's value (rFactor rewrites the whole player file
// itself, so a value the player changed in the game is kept).
internal sealed record SessionJournal(
    int Version,
    string Game,
    DateTime StartedUtc,
    bool Vr,
    string Profile,
    string State,
    int ProcessId,
    string? LogFolder,
    List<JournalFile> Files,
    List<JournalKey> Keys,
    List<JournalLine>? Lines = null,
    JournalVideoConfig? VideoConfig = null,
    JournalCareer? Career = null)
{
    public const int CurrentVersion = 1;
    public const string Staging = "staging", Running = "running", Restoring = "restoring";
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string PathFor(string game) => System.IO.Path.Combine(Installations.DataFolder(game), "session.json");

    public static SessionJournal? Load(string game)
    {
        var path = PathFor(game);
        if (!File.Exists(path)) return null;
        var journal = JsonSerializer.Deserialize<SessionJournal>(File.ReadAllText(path), Options) ?? throw new IOException("The session journal is empty: " + path);
        if (journal.Version != CurrentVersion) throw new IOException($"The session journal was written by another version of rFactor 1 VR: {path}");
        if (!journal.Game.Equals(Installations.Normalize(game), StringComparison.OrdinalIgnoreCase)) throw new IOException($"The session journal belongs to another folder ({journal.Game}): {path}");
        foreach (var file in journal.Files) CheckRelative(game, file.Path);
        foreach (var key in journal.Keys) CheckRelative(game, key.File);
        foreach (var line in journal.Lines ?? []) CheckRelative(game, line.File);
        return journal;
    }

    public void Save() => SafeFiles.WriteAtomically(PathFor(Game), JsonSerializer.Serialize(this, Options));

    public static void Delete(string game)
    {
        var path = PathFor(game);
        if (File.Exists(path)) File.Delete(path);
    }

    // Journal paths come from a file on disk: they must stay inside the game folder.
    public static string CheckRelative(string game, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || System.IO.Path.IsPathRooted(relative) || relative.Contains(':'))
            throw new IOException($"The session journal names a path outside the game folder: {relative}");
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(game, relative));
        if (!SafeFiles.IsInside(full, game) || full.Equals(Installations.Normalize(game), StringComparison.OrdinalIgnoreCase))
            throw new IOException($"The session journal names a path outside the game folder: {relative}");
        return full;
    }

    // Undoes everything recorded. Returns what could not be undone because the player (or another
    // program) changed it since; those are left as they are.
    public List<string> Restore(bool endingMultiplayer = false)
    {
        var kept = new List<string>();
        if (Career is { } career)
        {
            var path = CheckRelative(Game,career.File);
            if (!path.EndsWith(".cch",StringComparison.OrdinalIgnoreCase) || SafeFiles.CrossesReparsePoint(path,Game) ||
                !SafeFiles.IsInside(path,CheckRelative(Game,Path.Combine("UserData",Profile))))
                throw new IOException("Invalid temporary multiplayer career.");
            // rFactor rewrites the career on exit. Keep a separate copy of the
            // session changes, even when recovering after an interrupted race.
            if (File.Exists(path) && SafeFiles.Sha256(path) != career.AppliedSha256)
            {
                var current = File.ReadAllBytes(path);
                if (!current.AsSpan().SequenceEqual(career.Original))
                {
                    var backup = Path.Combine(Installations.DataFolder(Game),$"multiplayer-{StartedUtc:yyyyMMdd-HHmmss}.cch");
                    SafeFiles.WriteAtomically(backup,current);
                    if (!endingMultiplayer) kept.Add($"Saved the interrupted multiplayer career in {backup}.");
                }
            }
            if (career.Original != null) SafeFiles.WriteAtomically(path,career.Original);
            else if (File.Exists(path)) File.Delete(path);
        }
        foreach (var group in Keys.GroupBy(k => k.File, StringComparer.OrdinalIgnoreCase))
        {
            var path = CheckRelative(Game, group.Key);
            if (!File.Exists(path)) { kept.Add($"{group.Key} is missing; its settings could not be put back."); continue; }
            var file = GameTextFile.Load(path);
            var changed = false;
            // A rebind made in Settings must stay Custom after the launcher overrides expire.
            var rebound = group.Any(k => k.Key.StartsWith("Control - ", StringComparison.Ordinal) &&
                file.Get(k.Key) is { } value && value != k.Applied && value != k.Original);
            foreach (var key in group)
            {
                if (rebound && key.Key == "Basic Controls") continue;
                var current = file.Get(key.Key);
                if (current is null) continue;
                // Joining a room automatically writes its assigned car into both offline slots.
                // Only undo that substitution at game exit. Later recovery still respects edits.
                if (current == key.Applied || endingMultiplayer && (key.Key is "Vehicle File" or "SinglePlayerVehicle" ||
                    key.Key is "Scene File" or "AI Database File" && current.Equals(key.Applied,StringComparison.OrdinalIgnoreCase)))
                {
                    if (key.Original != current) { file.Set(key.Key, key.Original); changed = true; }
                }
                else if (current != key.Original) kept.Add($"{key.Key} in {group.Key} was changed to \"{current}\" during the session; kept.");
            }
            if (changed) SafeFiles.WriteAtomically(path, file.ToBytes());
        }
        foreach (var group in (Lines ?? []).GroupBy(l => l.File, StringComparer.OrdinalIgnoreCase))
        {
            var path = CheckRelative(Game, group.Key);
            if (!File.Exists(path)) continue;
            var lines = File.ReadAllLines(path, CodePages.Windows1252).ToList();
            var removed = lines.RemoveAll(l => group.Any(g => g.Line.Equals(l.Trim(), StringComparison.OrdinalIgnoreCase)));
            if (removed > 0) SafeFiles.WriteAtomically(path, CodePages.Windows1252.GetBytes(string.Concat(lines.Select(l => l + "\r\n"))));
        }
        foreach (var entry in Files)
        {
            var path = CheckRelative(Game, entry.Path);
            if (!File.Exists(path)) continue;
            if (SafeFiles.Sha256(path).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
            else kept.Add($"{entry.Path} was replaced during the session; it was left in place.");
        }
        if (VideoConfig is { } config)
        {
            var path = CheckRelative(Game, "Config.ini");
            if (File.Exists(path) && SafeFiles.Sha256(path).Equals(config.AppliedSha256, StringComparison.OrdinalIgnoreCase))
            {
                if (config.Original is null) File.Delete(path);
                else SafeFiles.WriteAtomically(path, config.Original);
            }
            else if (File.Exists(path)) kept.Add("Config.ini was changed during the session and was left in place.");
        }
        return kept;
    }
}
