namespace RFactor1VR;

// Lap times that last. rFactor keeps only its newest results files (the profile's Number Race
// Results, 10 by default), so every new one is copied into the install's data folder
// (%LOCALAPPDATA%\rFactor1VR\installs\<key>\results) after each session and whenever the launcher
// reads the install. The game's own files are only read. Personal bests, the sessions list and the
// end-of-session summary come from those copies (ResultsLibrary).
internal static class ResultsArchive
{
    public static string Folder(string game) => Path.Combine(Installations.DataFolder(game), "results");
    public static string GameFolder(string game) => Path.Combine(game, "UserData", "LOG", "Results");

    // Copies the results files not archived yet; returns the copies made. A file that is not (or not
    // yet entirely) a results file is left for later.
    public static List<string> Import(string game, string? archive = null)
    {
        archive ??= Folder(game);
        var added = new List<string>();
        var source = GameFolder(game);
        if (!Directory.Exists(source)) return added;
        // The window and a session's supervisor may both import: one at a time, so no file is copied twice.
        using var turn = new Mutex(false, "Local\\rFactor1VR-results-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(archive).ToUpperInvariant())))[..16]);
        try { turn.WaitOne(TimeSpan.FromSeconds(10)); }
        catch (AbandonedMutexException) { }
        try { Copy(source, archive, added); }
        finally { try { turn.ReleaseMutex(); } catch (ApplicationException) { } }
        return added;
    }

    private static void Copy(string source, string archive, List<string> added)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*.xml"))
        {
            try
            {
                var bytes = ReadShared(file);
                var name = Path.GetFileName(file);
                if (Archived(archive, name, bytes) || RaceResults.Parse(bytes, file) is null) continue;
                Directory.CreateDirectory(archive);
                var target = Path.Combine(archive, name);
                for (var n = 2; File.Exists(target); ++n) target = Path.Combine(archive, $"{Path.GetFileNameWithoutExtension(name)}~{n}.xml");
                SafeFiles.WriteAtomically(target, bytes);
                File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(file));
                added.Add(target);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    // The same name with the same bytes (or a ~n copy of it) is archived already.
    private static bool Archived(string archive, string name, byte[] bytes)
    {
        var first = Path.Combine(archive, name);
        if (!File.Exists(first)) return false;
        var n = 2;
        for (var path = first; File.Exists(path); path = Path.Combine(archive, $"{Path.GetFileNameWithoutExtension(name)}~{n++}.xml"))
            if (new FileInfo(path).Length == bytes.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) return true;
        return false;
    }

    private static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }
}

// The best lap of one car on one layout.
internal sealed record PersonalBest(string Track, string Venue, string VehFile, string VehName, string CarClass, string Mod,
    double Time, ResultLap Lap, DateTimeOffset When, string Session, string ResultPath, int TimedLaps, int Sessions,
    (double S1, double S2, double S3)? BestSectors)
{
    // The best three sectors added up, when they beat the best lap.
    public double? Optimal => BestSectors is { } s && s.S1 + s.S2 + s.S3 < Time - 0.0005 ? s.S1 + s.S2 + s.S3 : null;
}

// One session the player took part in.
internal sealed record PlayerSession(ResultFile File, ResultSession Session, ResultDriver Driver)
{
    public DateTimeOffset When => Session.Started != DateTimeOffset.MinValue ? Session.Started : File.Started;
    public string Result => Session.IsRace && Driver.Position > 0 ? $"P{Driver.Position} of {Session.Drivers.Count}" + Status : Status.TrimStart(' ', '·');
    private string Status => Driver.FinishStatus is "" or "None" or "Finished Normally" ? "" : " · " + Driver.FinishStatus;
}

internal sealed class ResultsLibrary
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public IReadOnlyList<ResultFile> Files { get; }
    public int Unreadable { get; }

    public ResultsLibrary(IReadOnlyList<ResultFile> files, int unreadable = 0)
    {
        Files = [.. files.OrderBy(f => f.Started).ThenBy(f => f.Path, StringComparer.Ordinal)];
        Unreadable = unreadable;
    }

    public static ResultsLibrary Empty { get; } = new([]);

    public static ResultsLibrary Load(string folder)
    {
        var files = new List<ResultFile>();
        var unreadable = 0;
        if (Directory.Exists(folder))
            foreach (var path in Directory.EnumerateFiles(folder, "*.xml"))
            {
                try
                {
                    if (RaceResults.Load(path) is { } file) files.Add(file);
                    else ++unreadable;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { ++unreadable; }
            }
        return new ResultsLibrary(files, unreadable);
    }

    // The profiles that have results, for the Times tab's driver choice.
    public IEnumerable<string> Profiles => Files.Select(f => f.PlayerFile).Where(p => p.Length > 0).Distinct(Names).Order(Names);

    private bool Mine(ResultFile file, string? profile) => profile is null || file.PlayerFile.Length == 0 || Names.Equals(file.PlayerFile, profile);

    // Newest first.
    public IEnumerable<PlayerSession> Sessions(string? profile) =>
        Files.Where(f => Mine(f, profile))
            .SelectMany(f => f.Sessions.Where(s => s.Player is not null).Select(s => new PlayerSession(f, s, s.Player!)))
            .OrderByDescending(s => s.When);

    // One per car and layout, fastest laps the player drove themself.
    public List<PersonalBest> Bests(string? profile)
    {
        var bests = new List<PersonalBest>();
        foreach (var group in Sessions(profile).GroupBy(s => (Track: s.File.Track.ToUpperInvariant(), Car: s.Driver.VehFile.ToUpperInvariant())))
        {
            var laps = group.SelectMany(s => s.Driver.TimedLaps.Select(l => (Session: s, Lap: l))).ToList();
            if (laps.Count == 0) continue;
            var (session, lap) = laps.MinBy(x => x.Lap.Time!.Value);
            var sectors = laps.Select(x => x.Lap.Sectors).Where(s => s is not null).Select(s => s!.Value).ToList();
            (double, double, double)? best = sectors.Count == 0 ? null : (sectors.Min(s => s.S1), sectors.Min(s => s.S2), sectors.Min(s => s.S3));
            bests.Add(new PersonalBest(session.File.Track, session.File.Venue, session.Driver.VehFile, session.Driver.VehName, session.Driver.CarClass,
                session.File.Mod, lap.Time!.Value, lap, session.When, session.Session.Label, session.File.Path, laps.Count,
                group.Select(s => (s.File.Path, s.Session.Kind)).Distinct().Count(), best));
        }
        return [.. bests.OrderBy(b => b.Track, Names).ThenBy(b => b.Time)];
    }

    public static PersonalBest? Best(IEnumerable<PersonalBest> bests, string track, string vehFile) =>
        bests.FirstOrDefault(b => Names.Equals(b.Track, track) && Names.Equals(b.VehFile, vehFile));

    // The fastest of any car of that class on the layout.
    public static PersonalBest? ClassBest(IEnumerable<PersonalBest> bests, string track, string carClass) => carClass.Length == 0 ? null :
        bests.Where(b => Names.Equals(b.Track, track) && Names.Equals(b.CarClass, carClass)).MinBy(b => b.Time);

    // The class rFactor wrote for that car, from any results file.
    public string? ClassOf(string vehFile) => Files.SelectMany(f => f.Sessions).SelectMany(s => s.Drivers)
        .LastOrDefault(d => Names.Equals(d.VehFile, vehFile) && d.CarClass.Length > 0)?.CarClass;

    // The session's line on the launcher after rFactor closes: the best lap of each car and layout
    // driven in the new files, against the personal best before them.
    public static string? Summary(ResultsLibrary before, ResultsLibrary added, string? profile)
    {
        var earlier = before.Bests(profile);
        var parts = new List<string>();
        foreach (var best in added.Bests(profile))
        {
            var where = $"{best.Track} in {ModCatalog.FirstNonEmpty(best.VehName, Path.GetFileNameWithoutExtension(best.VehFile))}";
            if (Best(earlier, best.Track, best.VehFile) is not { } previous)
                parts.Add($"Best lap {RaceResults.FormatTime(best.Time)} at {where}, your first timed lap there.");
            else if (best.Time < previous.Time - 0.0005)
                parts.Add($"New personal best: {RaceResults.FormatTime(best.Time)} at {where} ({RaceResults.FormatGap(best.Time - previous.Time)}).");
            else
                parts.Add($"Best lap {RaceResults.FormatTime(best.Time)} at {where}; your best there is {RaceResults.FormatTime(previous.Time)} ({RaceResults.FormatGap(best.Time - previous.Time)}).");
        }
        return parts.Count == 0 ? null : string.Join(" ", parts.Take(2)) + (parts.Count > 2 ? $" And {parts.Count - 2} more on the Times tab." : "");
    }
}
