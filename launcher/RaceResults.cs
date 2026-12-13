using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace RFactor1VR;

// rFactor's results files: UserData\LOG\Results\<date>-<nn><session>.xml, written when the player
// leaves the track (and by the renderer before an on-track close, window_focus.cpp). Each holds the
// weekend's settings and, per session so far (TestDay, Practice1-4, Qualify, Warmup, Race), every
// driver with their laps. The layout is the game's own writer's (Steam 1.255, 0x48E990):
//   <rFactorXML><RaceResults> Setting, PlayerFile, DateTime (Unix seconds), Mod, Season, TrackVenue,
//     TrackCourse (the GDB's TrackName), TrackEvent, TrackLength (m), GameVersion, RaceLaps, ...
//     <Race> DateTime, Laps, Minutes, <Stream>…</Stream>, MostLapsCompleted, <Driver>…</Driver>…
//   <Driver> Name, VehFile (the .veh file name), VehName, CarType, CarClass, CarNumber, TeamName,
//     isPlayer, GridPos, Position, ClassPosition, Laps, BestLapTime, FinishTime, Pitstops,
//     FinishStatus, DNFReason, then per lap
//     <Lap num="1" p="3" et="91.2345" s1="31.0" s2="29.5" s3="30.7" fuel="0.812" pit="1">91.2345</Lap>
//     (">--.----</Lap>" without a time; sectors, fuel and pit only when known), and who drove which
//     laps: <ControlAndAids startLap="1" endLap="4">PlayerControl,ABS=1,...</ControlAndAids>
//     (PlayerControl, AIControl, MixedControl), both numbered from 1 like the laps.
// rFactor does not escape names (an "&" in a driver name is written as is) and says utf-8 while
// writing the profile's Windows-1252 text; a byte may follow the closing tag. All of that is read.
internal sealed record ResultLap(int Number, int Position, double? Elapsed, double? Sector1, double? Sector2, double? Sector3,
    double? Fuel, bool Pit, double? Time)
{
    // The three sector times, when all are known: rFactor's s1-s3 are splits; cumulative ones are converted.
    public (double S1, double S2, double S3)? Sectors
    {
        get
        {
            if (Sector1 is not { } a || Sector2 is not { } b || Sector3 is not { } c || a <= 0 || b <= 0 || c <= 0) return null;
            if (Time is { } time && a < b && b < c && Math.Abs(c - time) < 0.002 && Math.Abs(a + b + c - time) > 0.01) return (a, b - a, c - b);
            return (a, b, c);
        }
    }
}

internal sealed record ResultControl(int StartLap, int EndLap, string Control, string Aids)
{
    public bool Player => Control.Equals("PlayerControl", StringComparison.OrdinalIgnoreCase);
}

internal sealed record ResultDriver(string Name, string VehFile, string VehName, string CarType, string CarClass, string CarNumber, string Team,
    bool IsPlayer, int GridPos, int Position, int ClassPosition, int LapsDone, int Pitstops, string FinishStatus, string DnfReason,
    double? BestLap, double? FinishTime, IReadOnlyList<ResultLap> Laps, IReadOnlyList<ResultControl> Controls)
{
    // Laps this driver drove themself: no AI or mixed control over the lap. Without any control record
    // (older files), every lap counts.
    public bool DroveLap(int lap) => Controls.Count == 0 || Controls.Where(c => lap >= c.StartLap && lap <= c.EndLap).All(c => c.Player);

    public bool AiDrove => Controls.Any(c => !c.Player);

    // Timed laps the player drove, fastest first.
    public IEnumerable<ResultLap> TimedLaps => Laps.Where(l => l.Time is > 0 && DroveLap(l.Number)).OrderBy(l => l.Time);

    public ResultLap? FastestLap => TimedLaps.FirstOrDefault();
}

internal sealed record ResultSession(string Kind, DateTimeOffset Started, int LapLimit, int Minutes, IReadOnlyList<ResultDriver> Drivers)
{
    public ResultDriver? Player => Drivers.FirstOrDefault(d => d.IsPlayer);
    public bool IsRace => Kind.Equals("Race", StringComparison.OrdinalIgnoreCase);
    public string Label => RaceResults.SessionLabel(Kind);
}

internal sealed record ResultFile(string Path, string Setting, string PlayerFile, DateTimeOffset Started, string Mod, string Season,
    string Venue, string Course, string Event, double TrackLength, string GameVersion, IReadOnlyList<ResultSession> Sessions)
{
    // A layout, as the player sees it: the GDB's TrackName (TrackCourse), else its event or venue.
    public string Track => ModCatalog.FirstNonEmpty(Course, Event, Venue);
    public bool OpenRFactorResult { get; init; }
    public string ServerName { get; init; } = "";
    public bool Dedicated { get; init; }
}

internal static class RaceResults
{
    private static readonly Regex BareAmpersand = new(@"&(?!(?:amp|lt|gt|quot|apos|#\d+|#x[0-9A-Fa-f]+);)", RegexOptions.CultureInvariant);
    private const string Closing = "</rFactorXML>";

    public static ResultFile? Load(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return Parse(bytes, path);
    }

    // Null for a file that is not (or not yet entirely) an rFactor results file.
    public static ResultFile? Parse(byte[] bytes, string path)
    {
        var text = Decode(bytes);
        var end = text.LastIndexOf(Closing, StringComparison.Ordinal);
        if (end < 0) return null;
        text = BareAmpersand.Replace(text[..(end + Closing.Length)], "&amp;");
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, CheckCharacters = false, XmlResolver = null });
            document = XDocument.Load(reader);
        }
        catch (XmlException) { return null; }
        if (document.Root?.Element("RaceResults") is not { } results) return null;
        var sessions = results.Elements().Where(e => e.Elements("Driver").Any() || IsSessionName(e.Name.LocalName))
            .Select(ParseSession).ToList();
        return new ResultFile(path, Text(results, "Setting"), Text(results, "PlayerFile"), Time(results, "DateTime"), Text(results, "Mod"),
            Text(results, "Season"), Text(results, "TrackVenue"), Text(results, "TrackCourse"), Text(results, "TrackEvent"),
            Number(results, "TrackLength") ?? 0, Text(results, "GameVersion"), sessions)
            { OpenRFactorResult = Text(results, "Simulator").Equals("Open-rFactor", StringComparison.OrdinalIgnoreCase),
                ServerName = Text(results, "ServerName"), Dedicated = Text(results, "Dedicated") == "1" };
    }

    private static ResultSession ParseSession(XElement session) =>
        new(session.Name.LocalName, Time(session, "DateTime"), Integer(session, "Laps") ?? 0, Integer(session, "Minutes") ?? 0,
            [.. session.Elements("Driver").Select(ParseDriver)]);

    private static ResultDriver ParseDriver(XElement driver)
    {
        var laps = driver.Elements("Lap").Select(ParseLap).Where(l => l is not null).Select(l => l!).ToList();
        var controls = driver.Elements("ControlAndAids").Select(c =>
        {
            var value = c.Value.Trim();
            var comma = value.IndexOf(',');
            return new ResultControl(Attribute(c, "startLap") is { } s ? (int)s : 0, Attribute(c, "endLap") is { } e ? (int)e : int.MaxValue,
                comma < 0 ? value : value[..comma], comma < 0 ? "" : value[(comma + 1)..]);
        }).ToList();
        return new ResultDriver(Text(driver, "Name"), Text(driver, "VehFile"), Text(driver, "VehName"), Text(driver, "CarType"), Text(driver, "CarClass"),
            Text(driver, "CarNumber"), Text(driver, "TeamName"), Text(driver, "isPlayer") == "1", Integer(driver, "GridPos") ?? 0,
            Integer(driver, "Position") ?? 0, Integer(driver, "ClassPosition") ?? 0, Integer(driver, "Laps") ?? 0, Integer(driver, "Pitstops") ?? 0,
            Text(driver, "FinishStatus"), Text(driver, "DNFReason"), Positive(Number(driver, "BestLapTime")), Positive(Number(driver, "FinishTime")),
            laps, controls);
    }

    private static ResultLap? ParseLap(XElement lap)
    {
        var number = Attribute(lap, "num") ?? Attribute(lap, "number");
        if (number is null) return null;
        return new ResultLap((int)number, Attribute(lap, "p") is { } p ? (int)p : 0, Attribute(lap, "et"), Attribute(lap, "s1"), Attribute(lap, "s2"),
            Attribute(lap, "s3"), Attribute(lap, "fuel"), lap.Attribute("pit")?.Value == "1", Positive(ParseNumber(lap.Value)));
    }

    private static bool IsSessionName(string name) =>
        name is "TestDay" or "Qualify" or "Warmup" or "Race" || (name.StartsWith("Practice", StringComparison.Ordinal) && name.Length == 9 && char.IsDigit(name[8]));

    public static string SessionLabel(string kind) => kind switch
    {
        "TestDay" => "Test day",
        "Qualify" => "Qualifying",
        "Warmup" => "Warm-up",
        _ when kind.StartsWith("Practice", StringComparison.Ordinal) && kind.Length == 9 => "Practice " + kind[8],
        _ => kind,
    };

    // rFactor claims utf-8 but writes the profile's text as Windows-1252.
    private static string Decode(byte[] bytes)
    {
        var start = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
        try { return new UTF8Encoding(false, true).GetString(bytes, start, bytes.Length - start); }
        catch (DecoderFallbackException) { return CodePages.Windows1252.GetString(bytes, start, bytes.Length - start); }
    }

    private static string Text(XElement parent, string name) => parent.Element(name)?.Value.Trim() ?? "";
    private static double? Number(XElement parent, string name) => ParseNumber(parent.Element(name)?.Value);
    private static int? Integer(XElement parent, string name) =>
        int.TryParse(parent.Element(name)?.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    private static double? Attribute(XElement element, string name) => ParseNumber(element.Attribute(name)?.Value);
    private static double? Positive(double? value) => value is > 0 ? value : null;

    private static double? ParseNumber(string? text) =>
        double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    private static DateTimeOffset Time(XElement parent, string name) =>
        long.TryParse(parent.Element(name)?.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? DateTimeOffset.FromUnixTimeSeconds(seconds) : DateTimeOffset.MinValue;

    // 1:23.456 (59.012 under a minute, 1:02:03.456 over an hour).
    public static string FormatTime(double? seconds)
    {
        if (seconds is not { } value || value <= 0) return "—";
        var thousandths = (long)Math.Round(value * 1000);
        var hours = thousandths / 3_600_000;
        var minutes = thousandths / 60_000 % 60;
        var rest = thousandths % 60_000 / 1000.0;
        return hours > 0 ? $"{hours}:{minutes:00}:{rest.ToString("00.000", CultureInfo.InvariantCulture)}"
            : minutes > 0 ? $"{minutes}:{rest.ToString("00.000", CultureInfo.InvariantCulture)}"
            : rest.ToString("0.000", CultureInfo.InvariantCulture);
    }

    // +0.321 / −0.321
    public static string FormatGap(double seconds) =>
        (seconds < 0 ? "−" : "+") + Math.Abs(seconds).ToString("0.000", CultureInfo.InvariantCulture);
}
