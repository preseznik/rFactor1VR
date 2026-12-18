using System.Security.Cryptography;

namespace RFactor1VR;

// File helpers shared by the launcher's modules. Paths are full paths; every write that replaces a
// file goes through WriteAtomically, so a crash leaves either the old or the new content.
internal static class SafeFiles
{
    // Writes to a sibling temporary file, flushes it to disk, then replaces the target in one rename.
    public static void WriteAtomically(string path, ReadOnlySpan<byte> content, bool overwrite = true)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? throw new IOException("No folder for " + path);
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(content);
                stream.Flush(true);
            }
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static void WriteAtomically(string path, string text) =>
        WriteAtomically(path, new System.Text.UTF8Encoding(false).GetBytes(text));

    public static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static string Sha256(ReadOnlySpan<byte> content) => Convert.ToHexString(SHA256.HashData(content));

    // True when path is root itself or lies inside it (both made full; case-insensitive, as on NTFS).
    public static bool IsInside(string path, string root)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return full.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
               full.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    // True for a reparse point (symbolic link, junction) anywhere from path up to, not including, root.
    public static bool CrossesReparsePoint(string path, string root)
    {
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        for (var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
             current.Length > parent.Length && IsInside(current, parent);
             current = Path.GetDirectoryName(current) ?? parent)
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return true;
        }
        return false;
    }
}
