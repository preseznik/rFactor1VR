namespace RFactor1VR;

internal sealed record CoopRound(string Series, string Car, string Track, string Mount, int Index, int Total)
{
    internal static CoopRound Next(Championship season)
    {
        if (season.NextRound < 0) throw new IOException("Choose a co-op championship with an unplayed round.");
        var round = season.Rounds[season.NextRound];
        return new(season.Mod,season.Car,round.Track,round.OpenSettings?.Mount ?? "",season.NextRound,season.Rounds.Count);
    }
}

// Freeze a copy of the calendar and scoring rules, then score only the host's new race XML.
// The offline season, its pending rounds, and other multiplayer rooms are never modified.
internal sealed class CoopChampionship
{
    internal static Championship Copy(Championship template, string name) =>
        template.WithRounds(template.Rounds.Select(r => r with { Result = null, Launched = null })) with {
            Name = name.Trim(), Created = DateTimeOffset.UtcNow
        };

    private readonly string file, folder, room, layout;
    private readonly bool vulkan;
    private readonly Championship season;
    private readonly DateTimeOffset started = DateTimeOffset.UtcNow;
    private readonly Dictionary<string,DateTime> existing;

    internal CoopChampionship(string file, string folder, Championship season, string room, string layout, bool vulkan)
    {
        this.file = file;
        this.folder = folder;
        this.season = season;
        this.room = room;
        this.layout = layout;
        this.vulkan = vulkan;
        existing = Files().ToDictionary(p => p, File.GetLastWriteTimeUtc, StringComparer.OrdinalIgnoreCase);
    }

    private IEnumerable<string> Files() => Directory.Exists(folder) ? Directory.EnumerateFiles(folder,"*.xml") : [];

    internal string Finish()
    {
        var current = Championships.Load(file);
        var saved = Championships.Find(current,season.Name);
        if (saved == null || saved.Created != season.Created || saved.NextRound != season.NextRound || saved.NextRound < 0)
            return "The host calendar changed. No additional points were awarded.";
        var results = Files().Where(p => !existing.TryGetValue(p,out var time) || time != File.GetLastWriteTimeUtc(p))
            .Select(RaceResults.Load).OfType<ResultFile>();
        var race = Find(results);
        if (race == null) return "No new completed race matched the room and layout. The round stays open.";
        var index = saved.NextRound;
        var scored = saved.WithRound(index,saved.Rounds[index] with { Result = race });
        Championships.Save(Championships.Replace(current,scored),file);
        return $"Round {index + 1} scored. " + (scored.Complete ? "Championship complete." : $"Next up: round {scored.NextRound+1}.");
    }

    internal RoundResult? Find(IEnumerable<ResultFile> files)
    {
        foreach (var result in files.Where(r => r.OpenRFactorResult == vulkan &&
            r.ServerName.Equals(room,StringComparison.OrdinalIgnoreCase) && r.Track.Equals(layout,StringComparison.OrdinalIgnoreCase) &&
            LanRoom.ContentId(r.Mod) == LanRoom.ContentId(season.Mod))
            .OrderByDescending(r => r.Dedicated).ThenBy(r => r.Started))
        {
            foreach (var race in result.Sessions.Where(r => r.IsRace))
            {
                var when = race.Started == DateTimeOffset.MinValue ? result.Started : race.Started;
                if (when < started.AddSeconds(-3) || when > DateTimeOffset.UtcNow.AddMinutes(1) ||
                    season.Rounds.Any(r => r.Result?.Started == when) || race.Drivers.Count < 2) continue;
                var entries = race.Drivers.Select(RoundEntry.From).ToList();
                if (entries.Any(e => string.IsNullOrWhiteSpace(e.Name)) ||
                    entries.Select(e => e.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Count)
                    throw new IOException("Use unique driver names for co-op scoring. The round stays open.");
                if (!entries.Any(e => e.Status.Equals("Finished Normally",StringComparison.OrdinalIgnoreCase))) continue;
                // Unfinished and disconnected drivers cannot score as classified finishers.
                entries = entries.Select(e => e.Status.Equals("Finished Normally",StringComparison.OrdinalIgnoreCase) || !e.Classified
                    ? e : e with { Status = "DNF" }).ToList();
                return new(Path.GetFileName(result.Path),when,result.Track,entries);
            }
        }
        return null;
    }

    internal static string Table(Championship c)
    {
        var lines = c.Standings(multiplayer:true).Select(s => $"{s.Position}. {s.Name}    {s.Points} pts    {s.Wins} wins");
        return $"{c.Name} · {c.Raced}/{c.Rounds.Count} rounds" + Environment.NewLine + string.Join(Environment.NewLine,lines);
    }
}
