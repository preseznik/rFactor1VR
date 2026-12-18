using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Readers;

namespace RFactor1VR;

// Zip-bomb guard. Checked against the archive headers first and again against the bytes actually unpacked.
internal sealed record ModArchiveLimits(int MaxEntries, long MaxTotalBytes)
{
    public const int DefaultMaxEntries = 200_000;
    public const long DefaultMaxTotalBytes = 16L * 1024 * 1024 * 1024;
    public static ModArchiveLimits Default { get; } = new(DefaultMaxEntries, DefaultMaxTotalBytes);
}

// A folder of the archive that lands in a folder of the game, e.g. "My Mod v1.2\GameData" -> "GameData".
internal sealed record ModArchiveAnchor(string ArchiveFolder, string GameFolder, int FileCount);

// Both paths are relative: StagedPath to the plan's staging folder, TargetPath to the game folder.
internal sealed record ModArchiveFile(string StagedPath, string TargetPath, long Size, bool OnlyIfMissing = false);

internal sealed record ModArchiveIgnoredFile(string Path, string Reason);

internal sealed record ModArchivePlan(
    string ArchivePath,
    string ArchiveName,
    string ArchiveSha256,
    string Format,
    string StagingFolder,
    IReadOnlyList<ModArchiveAnchor> Anchors,
    IReadOnlyList<ModArchiveFile> Files,
    IReadOnlyList<ModArchiveIgnoredFile> Ignored,
    IReadOnlyList<string> NestedArchives,
    IReadOnlyList<string> Notes,
    string? Problem)
{
    public bool CanInstall => Problem is null && Files.Count > 0;
    public long TotalBytes => Files.Sum(file => file.Size);
}

internal enum ModFileChange { New, Identical, Replaced }

internal sealed record ModPreviewFile(string TargetPath, ModFileChange Change, long Size);

internal sealed record ModArchivePreview(IReadOnlyList<ModPreviewFile> Files)
{
    public int NewCount => Files.Count(file => file.Change == ModFileChange.New);
    public int IdenticalCount => Files.Count(file => file.Change == ModFileChange.Identical);
    public int ReplacedCount => Files.Count(file => file.Change == ModFileChange.Replaced);
}

// Pending: the install has not finished (or crashed); Complete: installed; Partial: uninstalled, but files
// changed since the install were left in place and are still listed.
[JsonConverter(typeof(JsonStringEnumConverter<ModReceiptState>))]
internal enum ModReceiptState { Pending, Complete, Partial }

// BackupPath is relative to the receipt's folder, so a receipts folder can be moved as a whole.
internal sealed record ModReceiptFile(string Path, string Sha256, long Size, bool Replaced, string? BackupPath, string? BackupSha256);

internal sealed record ModInstallReceipt
{
    public int Version { get; init; } = 1;
    public string Id { get; init; } = "";
    public ModReceiptState State { get; init; }
    public string ArchiveName { get; init; } = "";
    public string ArchiveSha256 { get; init; } = "";
    public DateTimeOffset InstalledAt { get; init; }
    public string GameFolder { get; init; } = "";
    public IReadOnlyList<ModReceiptFile> Files { get; init; } = [];
    // Directories that did not exist before the install, parents first.
    public IReadOnlyList<string> CreatedDirectories { get; init; } = [];
    // Files the archive also holds that were already present byte for byte; never ours to remove.
    public IReadOnlyList<string> Unchanged { get; init; } = [];

    // Where receipt.json and its backup folder live; set by Install and List.
    [JsonIgnore] public string Folder { get; init; } = "";
}

internal sealed record ModLeftFile(string Path, string Reason);

internal sealed record ModUninstallResult(
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> Restored,
    IReadOnlyList<ModLeftFile> LeftAlone,
    IReadOnlyList<string> RemovedDirectories)
{
    public bool Clean => LeftAlone.Count == 0;
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ModInstallReceipt))]
internal sealed partial class ModInstallReceiptJson : JsonSerializerContext;

// Thrown for archives, plans and folders the launcher refuses; the message is meant for the player.
internal sealed class ModArchiveException(string message) : IOException(message);

// Installs rFactor mods from untrusted .zip/.rar/.7z archives: unpack into a fresh staging folder, map the
// GameData/rFm content onto the game folder, copy with backups and a receipt so every install can be undone.
internal static partial class ModArchiveInstaller
{
    public const string ReceiptFileName = "receipt.json";
    private const string BackupFolderName = "backup";
    private const string GameExecutable = "rFactor.exe";

    private static readonly string[] RootFolders = ["GameData", "rFm"];
    // Game-root folders a mod's .rfm points at (OptionsDir=UIData\..., MusicDir=Music\..., MovieDir=MovieFiles\...);
    // installed only when they sit beside a GameData/rFm folder. UserData (player files) and Plugins (code) never are.
    private static readonly string[] CompanionFolders = ["UIData", "Music", "MovieFiles"];
    private static readonly string[] LooseAnchorFolders = ["Vehicles", "Locations"];
    private static readonly HashSet<string> ClutterNames = new(StringComparer.OrdinalIgnoreCase) { "Thumbs.db", "desktop.ini", ".DS_Store" };
    private static readonly string[] GameDataFolders =
        ["Vehicles", "Locations", "Commentary", "Helmets", "Nations", "Scripts", "Shared", "Sounds", "Talent"];

    private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".com", ".bat", ".cmd", ".scr", ".pif", ".ps1", ".vbs", ".vbe", ".js", ".jse",
        ".wsf", ".wsh", ".hta", ".lnk", ".reg", ".dll", ".cpl",
    };

    private static readonly Regex ArchiveExtension =
        new(@"\.(zip|rar|7z|tar|gz|tgz|bz2|xz|cab|r\d\d|\d{3})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex DeviceName =
        new(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]|CONIN\$|CONOUT\$)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly char[] InvalidNameCharacters = Path.GetInvalidFileNameChars();

    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    // Test hook: throw after this many files have landed, skipping the automatic rollback, as a crash would.
    internal static int? SimulateCrashAfterFiles { get; set; }

    internal sealed class SimulatedCrashException() : Exception("Simulated crash during install.");

    // Test hook: decode front to back, as for solid archives, so that path can be checked on non-solid ones.
    internal static bool ReadSequentiallyForTests { get; set; }

    // ---------------------------------------------------------------- Inspect

    // Unpacks the archive into a new folder under stagingRoot and works out what would be installed where.
    // Unsafe or unreadable archives throw (leaving nothing behind); archives that are merely not installable
    // return a plan whose Problem says why. Call DeleteStaging when the plan is no longer needed.
    public static ModArchivePlan Inspect(string archivePath, string stagingRoot, ModArchiveLimits? limits = null, string? gameFolder = null)
    {
        limits ??= ModArchiveLimits.Default;
        var archive = Path.GetFullPath(archivePath);
        var name = Path.GetFileName(archive);
        if (!File.Exists(archive)) throw new ModArchiveException($"The archive {name} was not found.");
        if (ProgramExtensions.Contains(Path.GetExtension(archive)))
            throw new ModArchiveException($"{name} is a program, not an archive. The launcher never runs installers from mods; run it yourself only if you trust it.");

        var root = Path.GetFullPath(stagingRoot);
        Directory.CreateDirectory(root);
        // A fresh folder per archive, so nothing left over from an earlier attempt can mix into this plan.
        var staging = Path.Combine(root, SafeFolderName(Path.GetFileNameWithoutExtension(archive)) + "-" + Guid.NewGuid().ToString("N")[..8]);
        if (Directory.Exists(staging) || File.Exists(staging)) throw new IOException($"The staging folder {staging} already exists.");
        Directory.CreateDirectory(staging);
        try
        {
            var sha = SafeFiles.Sha256(archive);
            var state = new ExtractState(name, staging, limits);
            var format = Extract(archive, state);
            EnsureNoReparsePoints(staging, name);
            var plan = BuildPlan(archive, sha, format, state);
            // Only regular mod installs specify a destination. Event packs must match their manifests exactly.
            return gameFolder != null && plan.CanInstall ? LianaHeadlights.IncludeInMod(plan, gameFolder) : plan;
        }
        catch
        {
            DeleteFolder(staging);
            throw;
        }
    }

    public static void DeleteStaging(ModArchivePlan plan) => DeleteFolder(plan.StagingFolder);

    private sealed class ExtractState(string archiveName, string staging, ModArchiveLimits limits)
    {
        public string ArchiveName { get; } = archiveName;
        public string Staging { get; } = staging;
        public ModArchiveLimits Limits { get; } = limits;
        public byte[] Buffer { get; } = new byte[1 << 20];
        public long BytesWritten { get; set; }
        public int EntriesSeen { get; set; }
        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase); // NTFS ignores case
        public int Duplicates { get; set; }
    }

    private static string Extract(string archivePath, ExtractState state)
    {
        var name = state.ArchiveName;
        try
        {
            using var archive = ArchiveFactory.OpenArchive(new FileInfo(archivePath), new ReaderOptions { LookForHeader = false });
            var format = DescribeFormat(archivePath, archive);
            if (archive.Type == ArchiveType.Rar) PadRarInputBuffer(archive);

            // Header pass: every entry is checked before a single byte is written.
            long declared = 0;
            var count = 0;
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                if (++count > state.Limits.MaxEntries) throw TooManyEntries(state);
                var relative = CheckEntry(entry, name);
                if (relative is null) continue;
                if (entry.IsDirectory) { folders.Add(relative); continue; }
                declared += Math.Max(0, entry.Size);
                if (declared > state.Limits.MaxTotalBytes) throw TooLarge(state);
                files.Add(relative);
                for (var parent = Path.GetDirectoryName(relative); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                    folders.Add(parent);
            }
            var clash = files.FirstOrDefault(folders.Contains);
            if (clash is not null)
                throw new ModArchiveException($"{name} uses \"{clash}\" both as a file and as a folder, so it cannot be unpacked. Nothing was installed.");
            if (!archive.IsComplete) throw MissingParts(name);

            // Solid RAR and 7z have to be decoded front to back; everything else can be read entry by entry.
            // (The test hook decodes a non-solid archive front to back with the streaming reader, which
            // SharpCompress 0.48 requires: ExtractAllEntries refuses non-solid archives.)
            var solid = archive.IsSolid || archive.Type == ArchiveType.SevenZip;
            if (solid || ReadSequentiallyForTests)
            {
                using var reader = solid ? archive.ExtractAllEntries() : ReaderFactory.OpenReader(new FileInfo(archivePath), new ReaderOptions { LookForHeader = false });
                if (archive.Type == ArchiveType.Rar) PadRarInputBuffer(reader);
                while (reader.MoveToNextEntry())
                {
                    var relative = Accept(reader.Entry, state);
                    if (relative is null) continue;
                    using var source = reader.OpenEntryStream();
                    WriteStaged(source, relative, reader.Entry, state);
                }
            }
            else
            {
                foreach (var entry in archive.Entries)
                {
                    var relative = Accept(entry, state);
                    if (relative is null) continue;
                    if (!entry.IsComplete) throw MissingParts(name);
                    using var source = entry.OpenEntryStream();
                    WriteStaged(source, relative, entry, state);
                }
            }
            return format;
        }
        catch (ModArchiveException) { throw; }
        catch (SharpCompress.Common.CryptographicException) { throw PasswordProtected(name); }
        // Corrupt input can make a decoder throw almost anything; disk errors (IOException) pass through as they are.
        catch (Exception e) when (e is EndOfStreamException || e is not (IOException or OutOfMemoryException or UnauthorizedAccessException))
        {
            throw new ModArchiveException($"{name} could not be unpacked; it may be damaged or in a format the launcher does not read (.zip, .rar and .7z are supported). Details: {e.Message}");
        }
    }

    // Re-checks an entry as the decoder presents it; returns the path to write, or null for folders.
    private static string? Accept(IEntry entry, ExtractState state)
    {
        if (++state.EntriesSeen > state.Limits.MaxEntries) throw TooManyEntries(state);
        var relative = CheckEntry(entry, state.ArchiveName);
        if (relative is null || entry.IsDirectory) return null;
        if (!state.Files.Add(relative)) state.Duplicates++; // the later copy wins, as with WinRAR's "overwrite all"
        return relative;
    }

    private static void WriteStaged(Stream source, string relative, IEntry entry, ExtractState state)
    {
        var path = Path.GetFullPath(Path.Combine(state.Staging, relative));
        if (!SafeFiles.IsInside(path, state.Staging) || SamePath(path, state.Staging))
            throw new ModArchiveException($"{state.ArchiveName} contains an entry that leaves its folder. It was refused and nothing was installed.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var declared = entry.Size;
        long written = 0;
        uint crc = 0;
        using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
        {
            for (int read; (read = source.Read(state.Buffer, 0, state.Buffer.Length)) > 0;)
            {
                written += read;
                state.BytesWritten += read;
                // Counted on the real output: headers can lie about sizes.
                if (state.BytesWritten > state.Limits.MaxTotalBytes) throw TooLarge(state);
                if (declared > 0 && written > declared)
                    throw new ModArchiveException($"{state.ArchiveName} unpacks to more data than its headers declare (\"{entry.Key}\"). It is damaged or a zip bomb, so it was refused.");
                crc = Crc32(crc, state.Buffer.AsSpan(0, read));
                output.Write(state.Buffer, 0, read);
            }
        }
        // Checked here as well as by the decoders, so a decoder fault (see PadRarInputBuffer) cannot stage bad data.
        // Formats without a checksum report 0.
        var expected = ExpectedCrc(entry);
        if (expected != 0 && expected != crc)
            throw new ModArchiveException($"{state.ArchiveName} is damaged: \"{entry.Key}\" did not unpack correctly (checksum mismatch). Nothing was installed.");
    }

    private static uint ExpectedCrc(IEntry entry)
    {
        try { return (uint)entry.Crc; }
        catch (NotImplementedException) { return 0; }
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    // CRC-32 (IEEE), the checksum zip, rar and 7z store per file; continue a running value by passing it back in.
    internal static uint Crc32(uint crc, ReadOnlySpan<byte> data)
    {
        crc = ~crc;
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    // SharpCompress's RAR 1.5-4.x decoder (0.30.1, and still 0.48.1: checked) reads up to 3 bytes past its 32 KB input buffer. unrar allocates
    // MAX_SIZE + 3 bytes for exactly that; the port does not, so some archives (3862_WRC Subaru.rar) crash it with
    // IndexOutOfRangeException. Give the decoder that slack before its first use. The version is pinned and the
    // members are looked up by name; if they are not found nothing changes. The CRC check above verifies the output.
    private static void PadRarInputBuffer(object archiveOrReader)
    {
        var unpack = ReadMember(ReadMember(archiveOrReader, "UnpackV1"), "Value");
        foreach (var input in new[] { unpack, ReadMember(unpack, "Inp") })
        {
            for (var type = input?.GetType(); type is not null; type = type.BaseType)
            {
                if (type.GetField("<InBuf>k__BackingField", AnyInstance) is { } field && field.GetValue(input) is byte[] { Length: 0x8000 })
                    field.SetValue(input, new byte[0x8000 + 16]);
            }
        }
    }

    // Returns the entry's relative path (backslashes), or null for an entry naming the archive root itself.
    private static string? CheckEntry(IEntry entry, string archiveName)
    {
        var key = entry.Key ?? "";
        if (entry.IsEncrypted)
            throw new ModArchiveException($"{archiveName} is password-protected (\"{key}\" is encrypted). The launcher cannot install encrypted archives.");
        if (IsLink(entry))
            throw new ModArchiveException($"{archiveName} contains a link (\"{key}\"). Links are never installed because they can point outside the game folder.");
        var relative = CheckRelativePath(key, out var problem);
        if (problem is not null)
            throw new ModArchiveException($"{archiveName} contains an unsafe entry \"{key}\": {problem}. It was refused and nothing was installed.");
        return string.IsNullOrEmpty(relative) ? null : relative;
    }

    // Validates a path that must stay relative and inside its folder on Windows; returns it with backslashes
    // ("" when it names the folder itself), or sets problem to a short phrase saying why it is refused.
    internal static string? CheckRelativePath(string path, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(path)) { problem = "it has no name"; return null; }
        var normalized = path.Replace('\\', '/');
        if (normalized.StartsWith('/')) { problem = "it uses an absolute path"; return null; }
        var colon = normalized.IndexOf(':');
        if (colon >= 0)
        {
            problem = colon == 1 && char.IsAsciiLetter(normalized[0]) ? "it names a drive letter" : "it names an alternate data stream (\":\")";
            return null;
        }
        var parts = new List<string>();
        foreach (var part in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..") { problem = "it climbs out of its folder with \"..\""; return null; }
            if (part.IndexOfAny(InvalidNameCharacters) >= 0) { problem = "it contains characters Windows does not allow in names"; return null; }
            // Windows silently drops trailing dots and spaces, which would let "..." or "a." alias another name.
            if (part.EndsWith('.') || part.EndsWith(' ')) { problem = "a name in it ends in a dot or a space"; return null; }
            if (DeviceName.IsMatch(part.Split('.')[0].TrimEnd())) { problem = $"\"{part}\" is a reserved Windows device name"; return null; }
            if (part.Length > 255) { problem = "a name in it is longer than Windows allows"; return null; }
            parts.Add(part);
        }
        return string.Join('\\', parts);
    }

    // Links are refused by name and kind before anything is written. SharpCompress reports RAR5 redirections
    // (symlinks, junctions, hard links) and zip symlinks as LinkTarget; Attrib adds a Windows reparse point (0x400)
    // and a Unix symlink mode in the high half (zip and 7z made on Unix). A RAR4 Unix symlink carries neither, but
    // extraction only ever writes plain files and staging is checked for links afterwards, so a link that is not
    // recognised here lands as a small ordinary file holding its target's name and cannot redirect a write.
    private static bool IsLink(IEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.LinkTarget)) return true;
        try
        {
            if (entry.Attrib is not int a) return false;
            // RAR from Unix keeps the mode in the attributes; SharpCompress 0.48 no longer exposes the host OS,
            // and S_IFLNK (0xA000) there is no sensible set of Windows attributes, so it is taken as a link.
            if (entry is RarEntry && (a & 0xF000) == 0xA000) return true;
            return (a & 0x400) != 0 || ((a >>> 16) & 0xF000) == 0xA000;
        }
        catch (NotImplementedException) { return false; }
    }

    private static object? ReadMember(object? target, string name)
    {
        for (var type = target?.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetProperty(name, AnyInstance) is { } property) return property.GetValue(target);
            if (type.GetField(name, AnyInstance) is { } field) return field.GetValue(target);
        }
        return null;
    }

    private static string DescribeFormat(string archivePath, IArchive archive)
    {
        var kind = archive.Type switch
        {
            ArchiveType.Rar => IsRar5(archivePath) ? "RAR5" : "RAR4",
            ArchiveType.SevenZip => "7z",
            var other => other.ToString(),
        };
        return archive.IsSolid ? kind + ", solid" : kind;
    }

    private static bool IsRar5(string archivePath)
    {
        Span<byte> signature = stackalloc byte[8];
        using var stream = File.OpenRead(archivePath);
        return stream.Read(signature) == 8 && signature.SequenceEqual("Rar!\u001A\u0007\u0001\0"u8);
    }

    private static void EnsureNoReparsePoints(string staging, string archiveName)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 };
        if (new DirectoryInfo(staging).EnumerateFileSystemInfos("*", options).Any(info => info.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            throw new ModArchiveException($"Unpacking {archiveName} produced a link, so it was refused.");
    }

    private static ModArchiveException TooManyEntries(ExtractState state) =>
        new($"{state.ArchiveName} holds more than {state.Limits.MaxEntries:N0} entries, which no rFactor mod needs. It was refused as a possible zip bomb.");

    private static ModArchiveException TooLarge(ExtractState state) =>
        new($"{state.ArchiveName} unpacks to more than {FormatBytes(state.Limits.MaxTotalBytes)}, which no rFactor mod needs. It was refused as a possible zip bomb.");

    private static ModArchiveException PasswordProtected(string name) =>
        new($"{name} is password-protected. The launcher cannot install encrypted archives.");

    private static ModArchiveException MissingParts(string name) =>
        new($"{name} is one part of a multi-part archive and the other parts are missing. Put all parts in the same folder and choose the first one.");

    // ---------------------------------------------------------------- Plan

    private sealed record Mapped(string Staged, string Target, string ArchiveFolder, string GameFolder, long Size);

    private static ModArchivePlan BuildPlan(string archivePath, string sha, string format, ExtractState state)
    {
        var name = state.ArchiveName;
        var staging = state.Staging;
        var notes = new List<string>();
        var ignored = new List<ModArchiveIgnoredFile>();
        var nested = new List<string>();
        var installers = new List<string>();
        var mapped = new List<Mapped>();
        if (state.Duplicates > 0)
            notes.Add($"{state.Duplicates} file(s) appear more than once in the archive; the last copy was kept, as WinRAR would.");

        // macOS resource forks and Explorer thumbnails would otherwise ride along into GameData (__MACOSX\GameData\...).
        var files = new List<string[]>();
        foreach (var path in state.Files.Order(StringComparer.OrdinalIgnoreCase))
        {
            var parts = path.Split('\\');
            if (parts.Contains("__MACOSX", StringComparer.OrdinalIgnoreCase) || parts[^1].StartsWith("._") || ClutterNames.Contains(parts[^1]))
                ignored.Add(new(path, "system clutter, not part of the mod"));
            else
                files.Add(parts);
        }

        // GameData/rFm anywhere wins; only without them are bare Vehicles/Locations folders taken as GameData, and
        // only without those are the cars and tracks placed by their own files (see ModArchiveInstaller.Content.cs).
        string? problem = null;
        var rootMode = files.Any(parts => FindFolder(parts, RootFolders) >= 0);
        var looseMode = !rootMode && files.Any(parts => FindFolder(parts, LooseAnchorFolders) >= 0);
        var content = rootMode || looseMode ? null : FindContent(files, staging, name, out problem);
        var anchorParents = ParentsOf(files, rootMode ? RootFolders : LooseAnchorFolders);
        var outsideReason = rootMode ? "not part of the GameData, rFm, UIData, Music or MovieFiles folders"
            : looseMode ? "not inside a Vehicles or Locations folder"
            : "not part of a car or track found in the archive";
        if (content is { Count: > 0 })
            notes.Add($"{name} has no GameData folder, so each track and car in it was placed where its own .scn or .gen file looks for it.");

        foreach (var parts in files)
        {
            var relative = string.Join('\\', parts);
            var extension = Path.GetExtension(relative);
            var isProgram = ProgramExtensions.Contains(extension);
            var isArchive = ArchiveExtension.IsMatch(relative);
            if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) || extension.Equals(".msi", StringComparison.OrdinalIgnoreCase))
                installers.Add(relative);
            if (isArchive) nested.Add(relative);

            var place = content is not null ? PlaceByContent(parts, content) : PlaceByFolders(parts, rootMode, anchorParents);
            var reason = isArchive ? "an archive inside the archive; it is not unpacked automatically"
                : place is null ? outsideReason
                : isProgram ? "programs are never installed from mod archives"
                : null;
            if (reason is not null) { ignored.Add(new(relative, reason)); continue; }

            var (target, archiveFolder, gameFolder) = place!.Value;
            mapped.Add(new(relative, target, archiveFolder, gameFolder, new FileInfo(Path.Combine(staging, relative)).Length));
        }

        // Two archive folders feeding the same game file: fine when identical, otherwise these are alternatives.
        var final = new List<Mapped>();
        var sameCopies = 0;
        foreach (var group in mapped.GroupBy(file => file.Target, StringComparer.OrdinalIgnoreCase))
        {
            var copies = group.ToList();
            final.Add(copies[0]);
            if (copies.Count == 1) continue;
            var firstHash = SafeFiles.Sha256(Path.Combine(staging, copies[0].Staged));
            var different = copies.Skip(1).FirstOrDefault(copy => SafeFiles.Sha256(Path.Combine(staging, copy.Staged)) != firstHash);
            if (different is null) { sameCopies += copies.Count - 1; continue; }
            problem ??= $"{name} holds different versions of {group.Key} (in \"{copies[0].ArchiveFolder}\" and \"{different.ArchiveFolder}\"), " +
                        "probably alternative versions of the mod. Unpack it yourself and install the version you want.";
        }
        if (sameCopies > 0) notes.Add($"{sameCopies} file(s) appear in more than one folder of the archive with identical content; each is installed once.");

        if (final.Count == 0)
        {
            problem ??= files.Count == 0 ? $"{name} is empty."
                : installers.Count > 0 ? $"{name} contains an installer program ({installers[0]}) instead of game files. The launcher never runs programs from mod archives; run it yourself only if you trust it."
                : nested.Count > 0 ? $"{name} contains another archive ({nested[0]}) instead of game files. Choose that archive instead; it is in the unpacked folder."
                : content is not null && files.Any(parts => HasExtension(parts, ".veh"))
                    ? $"{name} has cars (.veh files) but no GameData folder and no .gen file that says where they go: it is probably a skin or team pack " +
                      "for a car mod you have. Unpack it into that mod's folder under GameData\\Vehicles yourself."
                : $"No GameData, rFm, Vehicles or Locations folder, and no track (.scn and .gdb) or car (.gen), was found in {name}, so there is nothing to install.";
        }

        var anchors = final
            .GroupBy(file => (Folder: file.ArchiveFolder.ToUpperInvariant(), file.GameFolder))
            .Select(group => new ModArchiveAnchor(group.First().ArchiveFolder, group.Key.GameFolder, group.Count()))
            .OrderBy(anchor => anchor.ArchiveFolder, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ModArchivePlan(archivePath, name, sha, format, staging, anchors,
            final.Select(file => new ModArchiveFile(file.Staged, file.Target, file.Size)).ToList(),
            ignored, nested, notes, problem);
    }

    // Where a file lands by the archive's GameData/rFm folders (rootMode) or its bare Vehicles/Locations folders.
    private static (string Target, string ArchiveFolder, string GameFolder)? PlaceByFolders(string[] parts, bool rootMode, HashSet<string> anchorParents)
    {
        var index = !rootMode ? FindBeside(parts, GameDataFolders, anchorParents)
            : FindFolder(parts, RootFolders) is var root and >= 0 ? root
            : FindBeside(parts, CompanionFolders, anchorParents);
        if (index < 0) return null;
        var folder = Canonical(parts[index]);
        var gameFolder = rootMode ? folder : "GameData\\" + folder;
        return (gameFolder + "\\" + string.Join('\\', parts[(index + 1)..]), string.Join('\\', parts[..(index + 1)]), gameFolder);
    }

    // Index of the first folder (never the file name itself) named like one of the given names.
    private static int FindFolder(string[] parts, string[] names)
    {
        for (var i = 0; i < parts.Length - 1; i++)
            if (names.Contains(parts[i], StringComparer.OrdinalIgnoreCase)) return i;
        return -1;
    }

    // Archive folders that hold an anchor folder, e.g. "My Mod v1.2" for "My Mod v1.2\GameData\...".
    private static HashSet<string> ParentsOf(List<string[]> files, string[] anchors) => files
        .Select(parts => (parts, index: FindFolder(parts, anchors)))
        .Where(found => found.index >= 0)
        .Select(found => string.Join('\\', found.parts[..found.index]))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    // Index of a folder named like one of names that sits in one of parents: UIData/Music/MovieFiles beside
    // GameData, or, for archives without GameData, the GameData-style siblings (Sounds, Talent, ...) of
    // Vehicles/Locations, which then stand in for GameData. Same-named folders elsewhere do not count.
    private static int FindBeside(string[] parts, string[] names, HashSet<string> parents)
    {
        for (var i = 0; i < parts.Length - 1; i++)
            if (names.Contains(parts[i], StringComparer.OrdinalIgnoreCase) && parents.Contains(string.Join('\\', parts[..i])))
                return i;
        return -1;
    }

    private static string Canonical(string folder) =>
        RootFolders.Concat(CompanionFolders).Concat(GameDataFolders).FirstOrDefault(known => known.Equals(folder, StringComparison.OrdinalIgnoreCase)) ?? folder;

    // ---------------------------------------------------------------- Preview

    public static ModArchivePreview Preview(ModArchivePlan plan, string gameFolder, bool openData = false)
    {
        var game = openData && OpenRFactor.ValidData(gameFolder) != null ? Path.GetFullPath(gameFolder) : CheckGameFolder(gameFolder);
        var result = new List<ModPreviewFile>(plan.Files.Count);
        foreach (var (relative, staged, target, file) in ResolveTargets(plan, game))
        {
            if (file.OnlyIfMissing && File.Exists(target)) continue;
            var size = new FileInfo(staged).Length;
            var change = !File.Exists(target) ? ModFileChange.New
                : new FileInfo(target).Length != size ? ModFileChange.Replaced
                : SafeFiles.Sha256(target) == SafeFiles.Sha256(staged) ? ModFileChange.Identical
                : ModFileChange.Replaced;
            result.Add(new ModPreviewFile(relative, change, size));
        }
        return new ModArchivePreview(result);
    }

    // ---------------------------------------------------------------- Install

    // Copies the plan's files into the game folder. The receipt is written (Pending) before anything else, then
    // rewritten to list every file and directory about to be touched, with backups of the files to be replaced,
    // before the first copy; whatever subset of the copies landed before a crash, Rollback undoes exactly that.
    // Any other failure rolls back at once and throws an IOException. progress gets (files copied, total).
    public static ModInstallReceipt Install(ModArchivePlan plan, string gameFolder, string receiptsFolder, Action<int, int>? progress = null,
        bool newFilesOnly = false)
    {
        if (!plan.CanInstall) throw new ModArchiveException(plan.Problem ?? $"{plan.ArchiveName} has nothing to install.");
        var game = CheckGameFolder(gameFolder);
        var targets = ResolveTargets(plan, game);

        var receipts = Path.GetFullPath(receiptsFolder);
        var id = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
        var folder = Path.Combine(receipts, id);
        Directory.CreateDirectory(folder);
        var receipt = new ModInstallReceipt
        {
            Id = id,
            State = ModReceiptState.Pending,
            ArchiveName = plan.ArchiveName,
            ArchiveSha256 = plan.ArchiveSha256,
            InstalledAt = DateTimeOffset.Now,
            GameFolder = game,
            Folder = folder,
        };
        Save(receipt);

        try
        {
            // Prepare: hash, back up what will be overwritten, and record it all before touching the game folder.
            var files = new List<ModReceiptFile>();
            var unchanged = new List<string>();
            var stagedFor = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (relative, staged, target, file) in targets)
            {
                var stagedHash = SafeFiles.Sha256(staged);
                var size = new FileInfo(staged).Length;
                stagedFor[relative] = staged;
                if (!File.Exists(target))
                {
                    files.Add(new ModReceiptFile(relative, stagedHash, size, false, null, null));
                    continue;
                }
                if (file.OnlyIfMissing) continue;
                var existingHash = SafeFiles.Sha256(target);
                if (existingHash == stagedHash) { unchanged.Add(relative); continue; }
                if (newFilesOnly) throw new IOException($"{relative} already exists and differs. No files installed.");
                var backup = Path.Combine(BackupFolderName, relative);
                var backupHash = CopyWithHash(target, Path.Combine(folder, backup), overwrite: false);
                if (backupHash != existingHash) throw new IOException($"{relative} changed while it was being backed up.");
                files.Add(new ModReceiptFile(relative, stagedHash, size, true, backup, backupHash));
            }
            var created = targets
                .SelectMany(target => Ancestors(target.Target, game))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(directory => !Directory.Exists(directory))
                .OrderBy(directory => directory.Length)
                .Select(directory => Path.GetRelativePath(game, directory))
                .ToList();
            receipt = receipt with { Files = files, Unchanged = unchanged, CreatedDirectories = created };
            Save(receipt);

            foreach (var directory in created)
            {
                var full = Path.Combine(game, directory);
                if (SafeFiles.CrossesReparsePoint(full, game)) throw LinkInGame(directory);
                Directory.CreateDirectory(full);
            }
            var done = 0;
            foreach (var entry in files)
            {
                CopyIntoGame(stagedFor[entry.Path], entry, game, id);
                done++;
                progress?.Invoke(done, files.Count);
                if (SimulateCrashAfterFiles == done) throw new SimulatedCrashException();
            }

            receipt = receipt with { State = ModReceiptState.Complete };
            Save(receipt);
            return receipt;
        }
        catch (Exception e) when (e is not SimulatedCrashException)
        {
            ModUninstallResult undo;
            try { undo = Uninstall(receipt, game); }
            catch (Exception undoError)
            {
                throw new IOException($"Installing {plan.ArchiveName} failed ({e.Message}) and undoing it failed too ({undoError.Message}). " +
                                      "The launcher will try to undo it again the next time it starts.", e);
            }
            var outcome = undo.Clean ? "nothing was changed" : $"{undo.LeftAlone.Count} file(s) had changed meanwhile and were left in place";
            throw new IOException($"Installing {plan.ArchiveName} failed and was undone ({outcome}). {e.Message}", e);
        }
    }

    // Temporary copies sit next to their target (so the final rename stays on one volume) under a name derived
    // from the receipt, so a rollback finds and removes one that a crash left half-written.
    internal static string TemporaryPath(string target, string receiptId) =>
        Path.Combine(Path.GetDirectoryName(target)!, "." + Path.GetFileName(target) + ".rf1vr-" + receiptId[^8..] + ".tmp");

    private static void CopyIntoGame(string staged, ModReceiptFile entry, string game, string receiptId)
    {
        var target = Path.Combine(game, entry.Path);
        if (SafeFiles.CrossesReparsePoint(target, game)) throw LinkInGame(entry.Path);
        var temporary = TemporaryPath(target, receiptId);
        try
        {
            var hash = CopyWithHash(staged, temporary, overwrite: true);
            if (hash != entry.Sha256) throw new IOException($"The unpacked copy of {entry.Path} changed after it was checked; inspect the archive again.");
            // A file that was absent when the receipt was written is not clobbered if it appeared since.
            File.Move(temporary, target, overwrite: entry.Replaced);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    // ---------------------------------------------------------------- Uninstall / rollback

    // Removes the files the install added (only while they still hold what was installed), restores replaced
    // files from their backups and removes directories it created once they are empty. When nothing had to be
    // left alone the receipt and its backups are deleted; otherwise the receipt stays, Partial, listing the rest.
    public static ModUninstallResult Uninstall(ModInstallReceipt receipt, string gameFolder)
    {
        var game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameFolder));
        if (!SamePath(receipt.GameFolder, game))
            throw new ModArchiveException($"{receipt.ArchiveName} was installed into {receipt.GameFolder}, not into {game}.");
        CheckReceiptFolder(receipt);
        var result = Revert(receipt, game);
        if (result.Clean)
        {
            DeleteFolder(receipt.Folder);
            return result;
        }
        var left = result.LeftAlone.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Save(receipt with
        {
            State = ModReceiptState.Partial,
            Files = receipt.Files.Where(file => left.Contains(file.Path)).ToList(),
            CreatedDirectories = receipt.CreatedDirectories.Where(directory => Directory.Exists(Path.Combine(game, directory))).ToList(),
        });
        return result;
    }

    // Undoes an interrupted (Pending) install. The steps are those of Uninstall, which already copes with
    // files that never landed (absent, or still holding the original).
    public static ModUninstallResult Rollback(ModInstallReceipt receipt, string gameFolder) => Uninstall(receipt, gameFolder);

    // Rolls back every interrupted install recorded for this game folder. Call at start-up, before installing.
    public static IReadOnlyList<(ModInstallReceipt Receipt, ModUninstallResult Result)> RecoverInterrupted(string receiptsFolder, string gameFolder) =>
        List(receiptsFolder, gameFolder)
            .Where(receipt => receipt.State == ModReceiptState.Pending)
            .Select(receipt => (receipt, Rollback(receipt, gameFolder)))
            .ToList();

    private static ModUninstallResult Revert(ModInstallReceipt receipt, string game)
    {
        var removed = new List<string>();
        var restored = new List<string>();
        var left = new List<ModLeftFile>();
        foreach (var entry in receipt.Files.Reverse())
        {
            var target = Path.GetFullPath(Path.Combine(game, entry.Path));
            if (!SafeFiles.IsInside(target, game) || SamePath(target, game) || SafeFiles.CrossesReparsePoint(target, game))
            {
                left.Add(new(entry.Path, "it is outside the rFactor folder or behind a link"));
                continue;
            }
            var temporary = TemporaryPath(target, receipt.Id);
            if (File.Exists(temporary)) File.Delete(temporary);

            var current = File.Exists(target) ? SafeFiles.Sha256(target) : null;
            if (current is not null && current != entry.Sha256)
            {
                // Either it never landed (the original is still there) or someone changed it since; not ours either way.
                if (!(entry.Replaced && current == entry.BackupSha256)) left.Add(new(entry.Path, "it was changed after the install"));
                continue;
            }
            if (!entry.Replaced)
            {
                if (current is not null) { File.Delete(target); removed.Add(entry.Path); }
                continue;
            }
            var backup = Path.GetFullPath(Path.Combine(receipt.Folder, entry.BackupPath ?? ""));
            if (entry.BackupPath is null || !SafeFiles.IsInside(backup, receipt.Folder) || !File.Exists(backup))
            {
                left.Add(new(entry.Path, "its backup is missing"));
                continue;
            }
            try
            {
                if (CopyWithHash(backup, temporary, overwrite: true) != entry.BackupSha256)
                {
                    left.Add(new(entry.Path, "its backup is damaged"));
                    continue;
                }
                File.Move(temporary, target, overwrite: true);
                restored.Add(entry.Path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        var removedDirectories = new List<string>();
        foreach (var directory in receipt.CreatedDirectories.OrderByDescending(directory => directory.Length))
        {
            var full = Path.GetFullPath(Path.Combine(game, directory));
            if (!SafeFiles.IsInside(full, game) || SamePath(full, game) || !Directory.Exists(full)) continue;
            if (File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint) || Directory.EnumerateFileSystemEntries(full).Any()) continue;
            Directory.Delete(full);
            removedDirectories.Add(directory);
        }
        return new ModUninstallResult(removed, restored, left, removedDirectories);
    }

    // ---------------------------------------------------------------- List

    // Mods recorded for this game folder, oldest first: Complete, Partial (uninstalled, with changed files left
    // behind) and Pending (interrupted; undo with Rollback or RecoverInterrupted).
    public static IReadOnlyList<ModInstallReceipt> List(string receiptsFolder, string gameFolder)
    {
        var receipts = Path.GetFullPath(receiptsFolder);
        if (!Directory.Exists(receipts)) return [];
        var game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameFolder));
        var found = new List<ModInstallReceipt>();
        foreach (var folder in Directory.EnumerateDirectories(receipts))
        {
            var receipt = ReadReceipt(folder);
            if (receipt is not null && SamePath(receipt.GameFolder, game)) found.Add(receipt);
        }
        return found.OrderBy(receipt => receipt.InstalledAt).ToList();
    }

    private static ModInstallReceipt? ReadReceipt(string folder)
    {
        var path = Path.Combine(folder, ReceiptFileName);
        if (!File.Exists(path)) return null;
        try
        {
            var receipt = JsonSerializer.Deserialize(File.ReadAllText(path), ModInstallReceiptJson.Default.ModInstallReceipt);
            return receipt is null || string.IsNullOrEmpty(receipt.Id) || string.IsNullOrEmpty(receipt.GameFolder) ? null : receipt with { Folder = folder };
        }
        catch (Exception e) when (e is JsonException or NotSupportedException) { return null; }
    }

    // ---------------------------------------------------------------- Helpers

    private static void Save(ModInstallReceipt receipt) =>
        SafeFiles.WriteAtomically(Path.Combine(receipt.Folder, ReceiptFileName), JsonSerializer.Serialize(receipt, ModInstallReceiptJson.Default.ModInstallReceipt));

    // The receipt folder gets deleted after a clean uninstall, so make sure it really holds this receipt.
    private static void CheckReceiptFolder(ModInstallReceipt receipt)
    {
        if (string.IsNullOrEmpty(receipt.Folder) || ReadReceipt(receipt.Folder) is not { } stored || stored.Id != receipt.Id)
            throw new ModArchiveException($"The install record of {receipt.ArchiveName} could not be found; list the installed mods again.");
    }

    private static string CheckGameFolder(string gameFolder)
    {
        var game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameFolder));
        if (!Directory.Exists(game)) throw new ModArchiveException($"The rFactor folder {game} does not exist.");
        if (!File.Exists(Path.Combine(game, GameExecutable)))
            throw new ModArchiveException($"{game} does not look like an rFactor folder ({GameExecutable} is missing).");
        return game;
    }

    // Re-validates a plan (a plain record anyone could build) and resolves its full paths.
    private static List<(string Relative, string Staged, string Target, ModArchiveFile File)> ResolveTargets(ModArchivePlan plan, string game)
    {
        var staging = Path.GetFullPath(plan.StagingFolder);
        if (!Directory.Exists(staging)) throw new ModArchiveException($"The unpacked files of {plan.ArchiveName} are gone; inspect the archive again.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<(string, string, string, ModArchiveFile)>(plan.Files.Count);
        foreach (var file in plan.Files)
        {
            var relative = CheckRelativePath(file.TargetPath, out var problem);
            if (problem is not null || string.IsNullOrEmpty(relative) ||
                !RootFolders.Concat(CompanionFolders).Any(root => relative.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)))
                throw new ModArchiveException($"The plan for {plan.ArchiveName} has an invalid target \"{file.TargetPath}\"; inspect the archive again.");
            if (!seen.Add(relative)) throw new ModArchiveException($"The plan for {plan.ArchiveName} lists {relative} twice; inspect the archive again.");
            var staged = Path.GetFullPath(Path.Combine(staging, file.StagedPath));
            if (!SafeFiles.IsInside(staged, staging) || !File.Exists(staged))
                throw new ModArchiveException($"The unpacked file {file.StagedPath} is missing; inspect {plan.ArchiveName} again.");
            var target = Path.GetFullPath(Path.Combine(game, relative));
            if (!SafeFiles.IsInside(target, game)) throw new ModArchiveException($"{relative} would land outside the rFactor folder, so it was refused.");
            if (SafeFiles.CrossesReparsePoint(target, game)) throw LinkInGame(relative);
            if (Directory.Exists(target)) throw new ModArchiveException($"The mod has a file {relative}, but the rFactor folder has a folder of that name.");
            result.Add((relative, staged, target, file));
        }
        return result;
    }

    private static ModArchiveException LinkInGame(string relative) =>
        new($"{relative} is inside a linked folder (symbolic link or junction) of the rFactor folder. The launcher never installs through links.");

    // Directories strictly between the game folder and the target file, outermost first.
    private static IEnumerable<string> Ancestors(string target, string game)
    {
        var stack = new Stack<string>();
        for (var directory = Path.GetDirectoryName(target); directory is not null && directory.Length > game.Length && SafeFiles.IsInside(directory, game);
             directory = Path.GetDirectoryName(directory))
            stack.Push(directory);
        return stack;
    }

    private static string CopyWithHash(string source, string destination, bool overwrite)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
        using (var output = new FileStream(destination, overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
        {
            var buffer = new byte[1 << 20];
            for (int read; (read = input.Read(buffer, 0, buffer.Length)) > 0;)
            {
                hash.AppendData(buffer, 0, read);
                output.Write(buffer, 0, read);
            }
            output.Flush(true);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static bool SamePath(string a, string b) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    // Deletes a folder this module created (staging or receipt); it never contains links, as both are checked.
    private static void DeleteFolder(string folder)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) return;
        Directory.Delete(folder, recursive: true);
    }

    private static string SafeFolderName(string name)
    {
        var cleaned = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray()).Trim('.', ' ');
        return cleaned.Length == 0 ? "archive" : cleaned.Length > 40 ? cleaned[..40] : cleaned;
    }

    internal static string FormatBytes(long bytes) =>
        bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} GB" : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0.#} MB" : $"{bytes / 1024.0:0.#} KB";
}
