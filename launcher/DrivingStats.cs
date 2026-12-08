using System.Globalization;

namespace RFactor1VR;

// Totals over a set of the player's sessions. Laps, distance and time count only laps the player
// drove themself (the AI's laps for them are left out); time is the sum of those laps' times, so a
// lap without a time (the first one out of the pits, a lap cut short) adds distance but no time.
internal sealed record DrivingTotals(int Sessions, int Races, int Wins, int Podiums, int Finished, int Retired,
    int Laps, double Kilometres, double Seconds, DateTimeOffset? First, DateTimeOffset? Last)
{
    public static DrivingTotals Of(IEnumerable<PlayerSession> sessions)
    {
        int count = 0, races = 0, wins = 0, podiums = 0, finished = 0, retired = 0, laps = 0;
        double km = 0, seconds = 0;
        DateTimeOffset? first = null, last = null;
        foreach (var session in sessions)
        {
            var own = session.Driver.Laps.Where(l => session.Driver.DroveLap(l.Number)).ToList();
            ++count;
            laps += own.Count;
            km += own.Count * Math.Max(0, session.File.TrackLength) / 1000;
            seconds += own.Sum(l => l.Time is > 0 ? l.Time.Value : 0);
            if (session.Session.IsRace)
            {
                ++races;
                var done = session.Driver.FinishStatus.Equals("Finished Normally", StringComparison.OrdinalIgnoreCase);
                if (done) ++finished;
                else if (session.Driver.FinishStatus is { Length: > 0 } status && !status.Equals("None", StringComparison.OrdinalIgnoreCase)) ++retired;
                if (done && session.Driver.Position == 1) ++wins;
                if (done && session.Driver.Position is >= 1 and <= 3) ++podiums;
            }
            var when = session.When;
            if (first is null || when < first) first = when;
            if (last is null || when > last) last = when;
        }
        return new DrivingTotals(count, races, wins, podiums, finished, retired, laps, km, seconds, first, last);
    }

    // "12 h 05 min", "35 min", "45 s".
    public static string Duration(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, Math.Round(seconds)));
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes:00} min"
            : span.TotalMinutes >= 1 ? $"{span.Minutes} min" : $"{span.Seconds} s";
    }

    public static string Distance(double km) =>
        km >= 100 ? km.ToString("N0", CultureInfo.CurrentCulture) + " km" : km.ToString("0.#", CultureInfo.CurrentCulture) + " km";

    public string Summary
    {
        get
        {
            if (Sessions == 0) return "No sessions yet.";
            var parts = new List<string> { $"{Sessions} session{(Sessions == 1 ? "" : "s")}" };
            if (Races > 0)
                parts[0] += $" ({Races} race{(Races == 1 ? "" : "s")}: {Wins} win{(Wins == 1 ? "" : "s")}, {Podiums} podium{(Podiums == 1 ? "" : "s")}" +
                            (Retired > 0 ? $", {Retired} not finished" : "") + ")";
            parts.Add($"{Laps.ToString("N0", CultureInfo.CurrentCulture)} lap{(Laps == 1 ? "" : "s")}");
            parts.Add(Distance(Kilometres));
            parts.Add(Duration(Seconds) + " of lap times");
            if (First is { } first) parts.Add("since " + first.LocalDateTime.ToString("d", CultureInfo.CurrentCulture));
            return string.Join("  ·  ", parts) + ".";
        }
    }
}

// Statistics per car, track, class or series.
internal sealed record DrivingGroup(string Name, string Detail, DrivingTotals Totals);

internal static class DrivingStats
{
    public const string ByCar = "car", ByTrack = "track", ByClass = "class", BySeries = "series";

    // Most driven first (by distance, then sessions).
    public static List<DrivingGroup> Groups(IEnumerable<PlayerSession> sessions, string by)
    {
        Func<PlayerSession, (string Key, string Name, string Detail)> key = by switch
        {
            ByTrack => s => (s.File.Track.ToUpperInvariant(), s.File.Track, s.File.Venue),
            ByClass => s => (s.Driver.CarClass.ToUpperInvariant(), ModCatalog.FirstNonEmpty(s.Driver.CarClass, "(no class)"), ""),
            BySeries => s => (s.File.Mod.ToUpperInvariant(), ModCatalog.FirstNonEmpty(s.File.Mod, "(no series)"), ""),
            _ => s => (s.Driver.VehFile.ToUpperInvariant(), ModCatalog.FirstNonEmpty(s.Driver.VehName, Path.GetFileNameWithoutExtension(s.Driver.VehFile)), s.Driver.CarClass),
        };
        return [.. sessions.GroupBy(s => key(s).Key)
            .Select(g =>
            {
                var newest = g.MaxBy(s => s.When)!;
                var (_, name, detail) = key(newest);
                return new DrivingGroup(name, detail, DrivingTotals.Of(g));
            })
            .OrderByDescending(g => g.Totals.Kilometres).ThenByDescending(g => g.Totals.Sessions).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
}
