using System.Text;

namespace RFactor1VR;

// A session snapshot. The renderer only receives validated looks and numbered, fixed-size BGRA
// tables in the log folder. Edits to the library during a drive apply to the next launch.
internal static class LiveFilters
{
    internal const int Limit = 64;
    internal const string Flag = "RF1VR_LIVE_FILTERS", Manifest = "filters.live";

    internal static void Stage(SessionRequest request, string folder, IDictionary<string, string?> environment,
        Action<string> note, List<string> warnings, List<FilterPreset>? snapshot = null, bool vulkan = false)
    {
        environment.Remove(Flag);
        if (request.Showroom || request.Filter is not { } selected) return;
        if (selected.NeedsAtlas)
            SafeFiles.WriteAtomically(Path.Combine(folder, "filter.bgra"), FilterGrade.Atlas(selected));
        var apps = environment.ContainsKey("RF1VR_APPS");
        if (!vulkan && !apps && request.Video is not { LiveFilters: true }) return;
        void Warn(string text) { note(text); warnings.Add(text); }
        try
        {
            var keys = request.Video is { LiveFilters: true } ? AvailableKeys(request, Warn) : 0;
            if (!vulkan && !apps && keys == 0 && !environment.ContainsKey("RF1VR_FILTER_TEST_STEP")) return;
            var presets = Filters.Library(out var warning);
            if (warning.Length > 0) note("Live filters skipped unreadable presets. Review the library in Video.");
            // Original is the comparison state, never an extra graded pass. Preserve the exact
            // selected look that LaunchPlan sent, even if the player has since edited its file.
            presets.RemoveAll(p => p.Id == Filters.Original || p.Id == selected.Id);
            if (selected.Id != Filters.Original) presets.Insert(0, selected);
            if (presets.Count > Limit) note($"Only the first {Limit} live filters fit in this session.");
            var count = Math.Min(presets.Count, Limit);
            var text = new StringBuilder(FormattableString.Invariant($"RF1VR1 {keys} {count}\n"));
            for (var i = 0; i < count; i++)
            {
                var preset = presets[i];
                text.Append(preset.RendererValue()).Append('\t').Append(preset.Name).Append('\n');
                if (preset.NeedsAtlas && preset.Id != selected.Id)
                {
                    var file = i == 0 ? "filter.bgra" : FormattableString.Invariant($"filter-{i}.bgra");
                    SafeFiles.WriteAtomically(Path.Combine(folder, file), FilterGrade.Atlas(preset));
                }
            }
            SafeFiles.WriteAtomically(Path.Combine(folder, Manifest), text.ToString());
            if (presets.Take(count).Any(p => p.NeedsDepth)) environment["RF1VR_D3D9ON12"] = "1";
            environment[Flag] = "1";
            if (apps || vulkan) snapshot?.AddRange(presets.Take(count));
            note($"Staged {count} live filters for this session.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Warn("Live switching unavailable. Keeping the selected filter. " + error.Message);
        }
    }

    // ApplyControls already staged the effective controller file. rFactor ignores modifiers,
    // so a game binding on F, C, Ctrl or Shift must take priority over our shortcut.
    private static int AvailableKeys(SessionRequest request, Action<string> note)
    {
        var path = DrivingControls.ControllerFilePath(request.Game, request.Profile);
        if (path is null)
        {
            note("Live filter shortcuts disabled because the controller file is missing.");
            return 0;
        }
        var profile = DrivingControls.ProfileBindings(GameTextFile.Load(path));
        var panelOpen = request.Vr && request.ProxyEnvironment?.GetValueOrDefault("RF1VR_PANEL_KEYS") is { } panel &&
            PanelKeys.TryParse(panel, out var panelKeys) ? panelKeys[0] : 0;
        bool Free(Keys key)
        {
            if (ControllerCodes.KeyFromVirtualKey((int)key) is not { } dik) return false;
            if (request.Vr && (panelOpen == (int)key || request.RecenterKey == (int)key &&
                request.RecenterModifiers == (RecenterShortcut.Ctrl | RecenterShortcut.Shift))) return false;
            return !profile.Values.Contains((ControllerCodes.KeyboardDevice, dik));
        }
        var modifiers = Free(Keys.LControlKey) && Free(Keys.RControlKey) && Free(Keys.LShiftKey) && Free(Keys.RShiftKey);
        var mask = (modifiers && Free(Keys.F) ? 1 : 0) | (modifiers && Free(Keys.C) ? 2 : 0);
        if ((mask & 1) == 0) note("Ctrl+Shift+F disabled because it overlaps a game control.");
        if ((mask & 2) == 0) note("Ctrl+Shift+C disabled because it overlaps a game control.");
        return mask;
    }
}
