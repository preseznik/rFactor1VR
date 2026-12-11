using System.Globalization;
using System.Text;

namespace RFactor1VR;

// Only the launcher writes library files. The app sends a slot and bounded numeric
// day/night values. File paths and names never come from the renderer.
internal sealed class FilterSaves : IDisposable
{
    private readonly SessionRequest request;
    private readonly string folder;
    private readonly IReadOnlyList<FilterPreset> presets;
    private readonly Action<string> note;
    private readonly System.Threading.Timer timer;
    private readonly object gate = new();
    private int last;
    private FilterPreset? lastSource, lastCopy;
    private bool closed;

    internal FilterSaves(SessionRequest request, string folder, IReadOnlyList<FilterPreset> presets, Action<string> note)
    {
        this.request = request;
        this.folder = folder;
        this.presets = presets;
        this.note = note;
        timer = new(_ => Poll(),null,250,250);
    }

    private static string? TrackFile(string game, Dictionary<string,string> selection, bool vr)
    {
        if (!selection.TryGetValue("Scene File", out var scene) || string.IsNullOrWhiteSpace(scene)) return null;
        string key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(game)) + "\n" + scene.Replace('/','\\') + (vr ? "\nVR" : "\nDesktop");
        return Path.Combine(LauncherSettings.DataDirectory,"track-filters",SafeFiles.Sha256(Encoding.UTF8.GetBytes(key.ToUpperInvariant()))+".txt");
    }

    internal static VideoSettings ForTrack(VideoSettings video, string game, Dictionary<string,string> selection, bool vr)
    {
        try
        {
            if (TrackFile(game,selection,vr) is not { } path || !File.Exists(path) || new FileInfo(path).Length > 64) return video;
            var id = File.ReadAllText(path);
            Filters.Load(id); // A removed or unreadable copy falls back to the installation setting.
            return vr ? video with { VrFilter = id } : video with { DesktopFilter = id };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return video; }
    }

    // Keep this small editable subset in sync with controls[] in filters.cpp.
    private static FilterLook Apply(FilterLook original, ReadOnlySpan<int> v)
    {
        if (v.Length != 24 || v[6] is < 0 or > 1) throw new IOException("Invalid live filter adjustments.");
        var look = original with
        {
            Bias = v[0],
            Contrast = v[1],
            Saturation = v[2],
            Temperature = v[3],
            Sharpness = v[4],
            Gamma = v[5],
            Auto = v[6] != 0,
            Histogram = v[7],
            Target = v[8],
            TrimLow = v[9],
            TrimHigh = v[10],
            Stability = v[11],
            Bloom = v[12],
            Threshold = v[13],
            Glare = v[14],
            Diffusion = v[15],
            Halation = v[16],
            Star = v[17],
            Adaptive = v[18],
            SunEV = v[19],
            CloudEV = v[20],
            ShadeEV = v[21],
            WetContrast = v[22],
            LampBloom = v[23],
        };
        look.Validate();
        return look;
    }

    // 1 = save a copy, 2 = use on track, 3 = clear track override.
    internal void Save(string command)
    {
        var parts = command.Trim().Split(' ');
        if (parts.Length != 50) throw new IOException("Incomplete filter save.");
        var values = new int[50];
        for (int i = 0; i < parts.Length; ++i)
            if (!int.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,out values[i]))
                throw new IOException("Invalid filter value.");
        int action = values[0], slot = values[1];
        if (action is < 1 or > 3 || slot < 0 || slot > presets.Count || action == 1 && slot == 0)
            throw new IOException("Invalid filter command.");
        string? track = TrackFile(request.Game,request.Selection,request.Vr);
        if (action != 1 && track == null) throw new IOException("No track was selected at launch.");
        if (action == 3) { if (File.Exists(track)) File.Delete(track); return; }
        var source = slot == 0 ? Filters.BuiltIns[0] : presets[slot-1];
        var result = source;
        if (slot != 0)
        {
            result = source with { Day = Apply(source.Day,values.AsSpan(2,24)), Night = Apply(source.Night,values.AsSpan(26,24)) };
            if (action == 2 && lastSource == result && lastCopy != null)
                result = lastCopy;
            else if (action == 1 || result != source)
            {
                var copy = Filters.Import(result with { Name = source.Name[..Math.Min(54,source.Name.Length)] + " · Drive" });
                lastSource = result;
                lastCopy = result = copy;
            }
        }
        if (action == 2) SafeFiles.WriteAtomically(track!,result.Id);
        note($"Filters app saved {result.Name}" + (action == 2 ? " for this track." : " to the library."));
    }

    private void Poll()
    {
        lock (gate)
        {
            if (closed) return;
            string path = Path.Combine(folder,"filter-save.txt");
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length > 1024) return;
                var line = File.ReadAllText(path);
                int space = line.IndexOf(' ');
                if (space <= 0 || !int.TryParse(line.AsSpan(0,space),out int sequence) || sequence <= last) return;
                last = sequence;
                try { Save(line[(space+1)..]); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    note("Filter save failed. " + e.Message);
                    sequence = -sequence;
                }
                SafeFiles.WriteAtomically(Path.Combine(folder,"filter-ack.txt"),sequence.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { note("Filter handoff failed. " + e.Message); }
        }
    }

    public void Dispose()
    {
        timer.Dispose();
        lock (gate) { Poll(); closed = true; }
    }
}
