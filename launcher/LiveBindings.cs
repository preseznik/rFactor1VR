using System.Text;

namespace RFactor1VR;

// Stage after ApplyControls. A DirectInput remap can only target an existing, unambiguous
// keyboard binding. Keep other profile keys occupied, including actions we don't recognise.
internal static class LiveBindings
{
    internal const string Manifest = "bindings.live";

    internal static void Stage(SessionRequest request, string folder, IDictionary<string, string?> environment,
        Action<string> note, List<string> warnings)
    {
        if (request.Showroom || !environment.ContainsKey("RF1VR_APPS")) return;
        try
        {
            var path = DrivingControls.ControllerFilePath(request.Game, request.Profile);
            if (path is null) { note("No controller file yet for live keyboard bindings."); return; }
            SessionJournal.CheckRelative(request.Game, Path.GetRelativePath(request.Game, path));
            if (new FileInfo(path).Length > DrivingControls.MaxFileBytes) throw new IOException("Controller file too large.");
            var file = GameTextFile.Load(path);
            var keys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var occupied = new HashSet<int>();
            var shared = new HashSet<int>();
            foreach (var key in file.Keys())
            {
                if (!key.StartsWith("Control - ", StringComparison.OrdinalIgnoreCase) ||
                    ControllerCodes.Parse(file.Get(key)) is not (ControllerCodes.KeyboardDevice, var dik) ||
                    !ControllerCodes.ValidKey(dik)) continue;
                if (!occupied.Add(dik)) shared.Add(dik);
                keys[key[10..]] = dik;
            }

            void Reserve(int vk)
            {
                if (ControllerCodes.KeyFromVirtualKey(vk) is { } dik) occupied.Add(dik);
            }
            if (request.Vr)
            {
                Reserve(request.RecenterKey);
                var panel = environment.TryGetValue("RF1VR_PANEL_KEYS", out var text) && text is not null &&
                    PanelKeys.TryParse(text, out var parsed) ? parsed : PanelKeys.Parse(PanelKeys.Default);
                Reserve(panel[0]);
            }
            if (request.Video is { LiveFilters: true } && environment.ContainsKey(LiveFilters.Flag))
            {
                Reserve((int)Keys.F);
                Reserve((int)Keys.C);
            }

            // Only built-in ASCII action names cross this boundary. A dash reserves the key
            // without offering it for editing. Native code keeps every original key for reset.
            var lines = new StringBuilder();
            var count = occupied.Count;
            foreach (var action in DrivingControls.Actions)
                if (keys.TryGetValue(action, out var dik) && dik != 1 && !shared.Contains(dik) && occupied.Remove(dik))
                    lines.Append(FormattableString.Invariant($"{dik}\t{action}\n"));
            var editable = count - occupied.Count;
            foreach (var dik in occupied.Order()) lines.Append(FormattableString.Invariant($"{dik}\t-\n"));
            SafeFiles.WriteAtomically(Path.Combine(folder, Manifest), FormattableString.Invariant($"RF1KEY1 {count}\n{lines}"));
            note($"Staged {editable} unique keyboard bindings for this session.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            var warning = "Live keyboard bindings unavailable. " + error.Message;
            note(warning);
            warnings.Add(warning);
        }
    }
}
