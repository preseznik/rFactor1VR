namespace RFactor1VR;

// Only fixed event names, validated classes, counts and ports. Never append
// raw game traces, chat, exception messages, identities or network endpoints.
internal static class MultiplayerLog
{
    internal static string FilePath => Path.Combine(Installations.LogDirectory,"multiplayer.log");
    internal static void Write(bool enabled,string text)
    {
        if (!enabled) return;
        try
        {
            Directory.CreateDirectory(Installations.LogDirectory);
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length >= 256*1024)
                File.Move(FilePath,FilePath+".1",true);
            File.AppendAllText(FilePath,$"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff} UTC  {text}\r\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Never interrupt a race.
    }

    internal static string? Result(string folder,DateTime since)
    {
        if (!Directory.Exists(folder)) return null;
        try
        {
            string? reason = null;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.xml")
                .Where(f=>f.LastWriteTimeUtc >= since && f.Length < 8*1024*1024).OrderByDescending(f=>f.LastWriteTimeUtc).Take(8))
            {
                foreach (var line in File.ReadLines(file.FullName))
                {
                    if (!line.TrimStart().StartsWith("<Chat ",StringComparison.Ordinal)) continue;
                    if (line.Contains(">You have been booted: Configured Vehicle Class Does Not Pass Filter</Chat>",StringComparison.OrdinalIgnoreCase))
                        return "rFactor rejected the configured car class. Check the car’s upgrades and the server’s allowed classes.";
                    if (line.Contains(">You have been booted:",StringComparison.OrdinalIgnoreCase))
                        reason = "The server removed this driver. Check the race result for details.";
                    if (line.Contains(">Connection lost</Chat>",StringComparison.OrdinalIgnoreCase))
                        reason ??= "rFactor reported a lost connection.";
                }
            }
            return reason;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
