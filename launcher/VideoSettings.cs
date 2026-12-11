using System.Globalization;
using System.Runtime.InteropServices;

namespace RFactor1VR;

internal sealed record VideoSettings(int Adapter = 0, int Width = 640, int Height = 480, int Refresh = 0,
    int Bits = 32, bool Windowed = true, int Shader = 3, int Samples = 0, bool VSync = false,
    bool Widescreen = true, bool MultiView = false, string Language = "GAME.DIC",
    string DesktopFilter = Filters.Original, string VrFilter = Filters.Original, NeuralSettings? Neural = null,
    bool LiveFilters = false, DepthSettings? DesktopDepth = null, DepthSettings? VrDepth = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid => Adapter is >= 0 and < 32 && Width is >= 640 and <= 7680 && Height is >= 480 and <= 4320 &&
        Refresh is >= 0 and <= 1000 && Bits is 16 or 32 && Shader is >= 1 and <= 3 && Samples is 0 or 2 or 4 or 8 &&
        !string.IsNullOrWhiteSpace(Language) && Language.EndsWith(".dic", StringComparison.OrdinalIgnoreCase) &&
        Language.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !Language.Contains('=');

    public static VideoSettings Read(string game)
    {
        var path = Path.Combine(game, "Config.ini");
        if (!File.Exists(path)) return new();
        var ini = GameTextFile.Load(path);
        int Value(string key, int fallback) => int.TryParse(ini.Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;
        var custom = (ini.Get("CustomVidRes") ?? "").Trim('(', ')').Split(',');
        var width = custom.Length == 2 && int.TryParse(custom[0], out var w) && w is >= 640 and <= 7680 ? w : 640;
        var height = custom.Length == 2 && int.TryParse(custom[1], out var h) && h is >= 480 and <= 4320 ? h : 480;
        var nativeSamples = Value("FSAA", 0);
        var samples = nativeSamples is 2 or 4 or 8 ? nativeSamples : 0;
        var video = new VideoSettings(Math.Clamp(Value("VideoDriver", 0), 0, 31), width, height, 0,
            Windowed: Value("WindowedMode", 1) != 0, Shader: Math.Clamp(Value("ShaderLevel", 3), 1, 3),
            Samples: samples, VSync: Value("VSync", 0) != 0, Widescreen: Value("WidescreenUI", 1) != 0,
            MultiView: Value("SubViews", 0) != 0, Language: ini.Get("LanguagesFile") ?? "GAME.DIC");
        return video.Valid ? video : video with { Language = "GAME.DIC" };
    }

    public VideoSettings ForSession(bool vr, bool showroom) => vr || showroom ? this with
    {
        Windowed = true, Refresh = 0, Bits = 32, MultiView = false, Neural = null
    } : this;

    public string NativeMode => string.Create(CultureInfo.InvariantCulture,
        $"{Adapter},{Width},{Height},{Refresh},{Bits},{(Windowed ? 1 : 0)},{Samples}");

    // rFactor reads these only in [COMPONENTS]. Keep other sections, paths and
    // comments intact, including Config.ini files supplied with standalone mods.
    public byte[] Apply(byte[]? original)
    {
        var text = original is null ? "[VERSION]\r\nVersion=1.255000\r\n" : CodePages.Windows1252.GetString(original);
        var ending = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["VideoDriver"] = Adapter.ToString(CultureInfo.InvariantCulture),
            ["VideoRefresh"] = Refresh.ToString(CultureInfo.InvariantCulture),
            ["WindowedMode"] = Windowed ? "1" : "0",
            ["ShaderLevel"] = Shader.ToString(CultureInfo.InvariantCulture),
            ["FSAA"] = "0", // the renderer selects and validates the requested sample count
            ["VSync"] = VSync ? "1" : "0",
            ["WidescreenUI"] = Widescreen ? "1" : "0",
            ["SubViews"] = MultiView ? "1" : "0",
            ["LanguagesFile"] = Language,
        };
        var section = lines.FindIndex(x => x.Trim().Equals("[COMPONENTS]", StringComparison.OrdinalIgnoreCase));
        if (section < 0)
        {
            section = lines.Count;
            lines.Add("[COMPONENTS]");
        }
        var i = section + 1;
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (; i < lines.Count && !lines[i].TrimStart().StartsWith('['); i++)
        {
            var equal = lines[i].IndexOf('=');
            if (equal < 1) continue;
            var key = lines[i][..equal].Trim();
            if (!settings.TryGetValue(key, out var value)) continue;
            var comment = lines[i].IndexOf("//", equal + 1, StringComparison.Ordinal);
            lines[i] = lines[i][..(equal + 1)] + value + (comment < 0 ? "" : " " + lines[i][comment..]);
            written.Add(key);
        }
        lines.InsertRange(i, settings.Where(x => !written.Contains(x.Key)).Select(x => x.Key + "=" + x.Value));
        if (lines[^1].Length > 0) lines.Add("");
        return CodePages.Windows1252.GetBytes(string.Join(ending, lines));
    }
}

internal sealed record DisplayMode(int Width, int Height, int Refresh, int Bits)
{
    public override string ToString() => $"{Width} × {Height}" + (Refresh > 0 ? $" · {Refresh} Hz · {Bits}-bit" : "");
}

internal sealed record VideoAdapter(int Index, string Name, DisplayMode[] FullscreenModes);

internal static class VideoDisplays
{
    [DllImport("d3d9.dll", ExactSpelling = true)]
    private static extern nint Direct3DCreate9(uint version);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct Identifier
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 512)] public string Driver;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 512)] public string Description;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Display;
        public long Version;
        public uint Vendor, Device, Subsystem, Revision;
        public Guid Id;
        public uint Whql;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Mode { public int Width, Height, Refresh, Format; }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint AdapterCount(nint self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AdapterInfo(nint self, uint adapter, uint flags, out Identifier id);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ModeCount(nint self, uint adapter, int format);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EnumMode(nint self, uint adapter, int format, uint index, out Mode mode);

    public static VideoAdapter[] Read()
    {
        var d3d = Direct3DCreate9(32);
        if (d3d == 0) return [];
        try
        {
            var table = Marshal.ReadIntPtr(d3d);
            T Method<T>(int slot) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(table, slot * nint.Size));
            var count = Method<AdapterCount>(4)(d3d);
            var info = Method<AdapterInfo>(5);
            var modeCount = Method<ModeCount>(6);
            var enumMode = Method<EnumMode>(7);
            var adapters = new List<VideoAdapter>();
            for (uint adapter = 0; adapter < Math.Min(count, 32); adapter++)
            {
                if (info(d3d, adapter, 0, out var id) < 0) continue;
                var modes = new HashSet<DisplayMode>();
                foreach (var (format, bits) in new[] { (22, 32), (23, 16) })
                {
                    var total = Math.Min(4096, modeCount(d3d, adapter, format));
                    for (uint i = 0; i < total; i++)
                        if (enumMode(d3d, adapter, format, i, out var m) >= 0 && m.Width is >= 640 and <= 7680 && m.Height is >= 480 and <= 4320 && m.Refresh > 0)
                            modes.Add(new(m.Width, m.Height, m.Refresh, bits));
                }
                adapters.Add(new((int)adapter, id.Description, [.. modes.OrderBy(x => x.Width).ThenBy(x => x.Height).ThenByDescending(x => x.Bits).ThenBy(x => x.Refresh)]));
            }
            return [.. adapters];
        }
        finally { Marshal.Release(d3d); }
    }
}
