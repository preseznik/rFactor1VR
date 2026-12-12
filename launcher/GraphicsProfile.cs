using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RFactor1VR;

// Only rendering choices travel with a profile. GPU selection, runtime approvals,
// controller bindings, disabled packages and telemetry stay on the installation.
internal sealed record VulkanGraphics(int Width, int Height, bool Shadows, bool Ambient, bool Wet, int Exposure,
    int DesktopMirrors, int VrMirrors, bool Hud, int HudWidth, int HudDistance, int HudHeight,
    bool DirectNeural, bool EngineFilter, bool EngineVrFilter, bool LiveFilters = true, bool InheritShader = false, bool InheritLanguage = false)
{
    internal static VulkanGraphics Capture(OpenDrive drive) => new(drive.Width, drive.Height, drive.Shadows,
        drive.Ambient, drive.Wet, drive.Exposure, drive.DesktopMirrors, drive.VrMirrors, drive.VrHud,
        drive.HudWidth, drive.HudDistance, drive.HudHeight, drive.DirectNeural, drive.Filter == "", drive.VrFilter == "", drive.LiveFilters,
        drive.Shader == 0, drive.Language == null);

    internal bool Valid => (Width,Height) is (0,0) or (>=640 and <=16384, >=480 and <=16384) &&
        Exposure is >= -200 and <= 200 && DesktopMirrors is >= -1 and <= 4 && VrMirrors is >= -1 and <= 4 &&
        HudWidth is >= 60 and <= 220 && HudDistance is >= 60 and <= 250 && HudHeight is >= -60 and <= 60;
}

// A portable set of graphics choices, independent of the drive preset and the
// player's controls. Keep DLL paths, hashes and approvals local to the install.
internal sealed record GraphicsProfile(string Name, VideoSettings Video, FilterPreset[] CustomFilters,
    int EyeScale, int NearCm, int Mirrors, bool MirrorsOnce, bool ShadowsOnce, bool DesktopMirror,
    bool Comfort, bool Apps, int AppsEdge, bool FloatingApps = true)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VulkanGraphics? Vulkan { get; init; }
    [JsonRequired] public int Version { get; init; } = 1;
    public override string ToString() => Name;
    private static string Folder => Path.Combine(LauncherSettings.DataDirectory, "graphics-profiles");
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = 12, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private const int MaxBytes = 2 * Filters.MaxBytes + 65536;

    private static string FileFor(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > DrivePreset.NameLimit || name != name.Trim() || name.Any(char.IsControl))
            throw new IOException("Choose a profile name of 1 to 60 characters.");
        var file = Path.Combine(Folder, SafeFiles.Sha256(Encoding.UTF8.GetBytes(name.ToUpperInvariant())) + ".json");
        if (SafeFiles.CrossesReparsePoint(file, LauncherSettings.DataDirectory)) throw new IOException("Graphics profiles cannot use links.");
        return file;
    }

    internal static GraphicsProfile Capture(string name, VideoSettings video, Choices settings)
    {
        var custom = new[] { video.DesktopFilter, video.VrFilter }.Distinct().Select(Filters.Load).Where(p => !p.BuiltIn).ToArray();
        var neural = video.Neural is { } n ? n.Normalized() with { Folder = null, Sha256 = null, AllowUnverified = false } : null;
        return new(name.Trim(), video with { Neural = neural }, custom, settings.VrResolutionPercent,
            settings.CockpitNearCm, settings.Mirrors, settings.MirrorsOnce, settings.ShadowsOnce,
            settings.DesktopMirror, settings.VrComfort, settings.Apps, settings.AppsEdge, settings.FloatingApps);
    }

    // A profile may be updated from either engine. Keep the other engine's private settings.
    internal GraphicsProfile ForEngine(VulkanGraphics? extras, GraphicsProfile? previous)
    {
        if (extras != null && previous != null)
        {
            return this with {
                Vulkan = extras, Mirrors = previous.Mirrors, MirrorsOnce = previous.MirrorsOnce, ShadowsOnce = previous.ShadowsOnce,
                Video = Video with { Adapter = previous.Video.Adapter, Bits = previous.Video.Bits }
            };
        }
        if (extras == null && previous?.Vulkan is { } old)
        {
            bool resized = Video.Width != previous.Video.Width || Video.Height != previous.Video.Height;
            extras = old with {
                Width = resized ? Video.Width : old.Width,
                Height = resized ? Video.Height : old.Height,
                InheritShader = old.InheritShader && Video.Shader == previous.Video.Shader,
                InheritLanguage = old.InheritLanguage && Video.Language == previous.Video.Language,
                EngineFilter = old.EngineFilter && Video.DesktopFilter == previous.Video.DesktopFilter,
                EngineVrFilter = old.EngineVrFilter && Video.VrFilter == previous.Video.VrFilter
            };
        }
        return this with { Vulkan = extras };
    }

    private void Validate()
    {
        if (Version != 1 || Vulkan is { Valid: false } || Video is not { Valid: true } || CustomFilters is not { Length: <= 2 } ||
            EyeScale is < Choices.MinVrResolution or > Choices.MaxVrResolution || NearCm is < 1 or > 10 ||
            Mirrors is < 0 or > 3 || AppsEdge is < 0 or > 3 ||
            Video.DesktopDepth?.Normalized() != Video.DesktopDepth || Video.VrDepth?.Normalized() != Video.VrDepth ||
            Video.Neural?.Normalized() != Video.Neural || Video.Neural is { Folder: not null } or { Sha256: not null } or { AllowUnverified: true })
            throw new IOException("Invalid graphics profile.");
        foreach (var p in CustomFilters)
        {
            if (p is null || !Filters.CustomId(p.Id) || (p.Id != Video.DesktopFilter && p.Id != Video.VrFilter))
                throw new IOException("Invalid saved filter.");
            p.Validate();
        }
        foreach (var id in new[] { Video.DesktopFilter, Video.VrFilter })
            if (!Filters.BuiltIns.Any(p => p.Id == id) && CustomFilters.Count(p => p.Id == id) != 1)
                throw new IOException("A graphics profile is missing a filter.");
    }

    internal static bool Exists(string name) => File.Exists(FileFor(name));
    internal void Delete() => File.Delete(FileFor(Name));

    internal void Save()
    {
        Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, Json);
        if (bytes.Length > MaxBytes) throw new IOException("The graphics profile is too large.");
        SafeFiles.WriteAtomically(FileFor(Name), bytes);
    }

    internal static List<GraphicsProfile> Library(out int skipped)
    {
        List<GraphicsProfile> profiles = [];
        skipped = 0;
        if (!Directory.Exists(Folder)) return profiles;
        if (SafeFiles.CrossesReparsePoint(Folder, LauncherSettings.DataDirectory)) throw new IOException("Graphics profiles cannot use links.");
        foreach (var file in Directory.EnumerateFiles(Folder, "*.json"))
        {
            try
            {
                if (SafeFiles.CrossesReparsePoint(file, Folder) || new FileInfo(file).Length > MaxBytes) { ++skipped; continue; }
                using var stream = File.OpenRead(file);
                var item = JsonSerializer.Deserialize<GraphicsProfile>(stream, Json);
                if (item is null || !FileFor(item.Name).Equals(file, StringComparison.OrdinalIgnoreCase)) { ++skipped; continue; }
                item.Validate();
                profiles.Add(item);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { ++skipped; }
        }
        return [.. profiles.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    internal VideoSettings Restore(VideoSettings current)
    {
        Validate();
        var runtime = current.Neural;
        if (Video.Neural is { Live: true } && string.IsNullOrWhiteSpace(runtime?.Folder))
            throw new IOException("Choose the DLSS 5 runtime for this installation before loading this live profile.");
        var neural = Video.Neural is { } n
            ? n with { Folder = runtime?.Folder, Sha256 = runtime?.Sha256, AllowUnverified = runtime?.AllowUnverified ?? false }
            : runtime is null ? null : runtime with { Live = false };

        // A changed or deleted custom look is recovered as a copy. Never overwrite
        // a look edited after saving the profile or duplicate an earlier recovery.
        var ids = new Dictionary<string, string>();
        foreach (var look in CustomFilters)
        {
            var library = Filters.Library(out _);
            var match = library.Find(p => p == look) ??
                library.Find(p => !p.BuiltIn && (p with { Name = look.Name, Id = look.Id }) == look);
            ids[look.Id] = (match ?? Filters.Import(look)).Id;
        }
        return Video with { DesktopFilter = ids.GetValueOrDefault(Video.DesktopFilter, Video.DesktopFilter),
            VrFilter = ids.GetValueOrDefault(Video.VrFilter, Video.VrFilter), Neural = neural, Language = current.Language };
    }

    internal string Describe()
    {
        string Look(string id) => CustomFilters.Concat(Filters.BuiltIns).First(p => p.Id == id).Name;
        return $"{Video.Width} × {Video.Height}   ·   {(Video.Windowed ? "Windowed" : "Fullscreen")}   ·   " +
            $"{(Video.Samples > 0 ? Video.Samples + "× MSAA" : "No MSAA")}   ·   VR {EyeScale}%\n" +
            $"Desktop filter — {Look(Video.DesktopFilter)}     VR filter — {Look(Video.VrFilter)}\n" +
            DepthSettings.Summary(Video.DesktopDepth, Video.VrDepth) + (Video.Neural?.Live == true ? "\nLive DLSS 5 on desktop" : "");
    }
}
