namespace RFactor1VR.Modern;

// The shared media pages read and write settings only for the profile that owns
// the displayed values. Keep unlaunched Direct3D edits across an engine switch.
internal sealed partial class ModernWindow
{
    private string? openMediaPath;
    private readonly Dictionary<string, (ReplaySettings Recording, int? Format)> openMediaEdits = new(StringComparer.OrdinalIgnoreCase);

    private int? CurrentFormat() => int.TryParse(Ui.Selected(shotFormat), out int n) ? n : null;

    private void KeepOpenMedia()
    {
        if (openMediaPath is not { Length: > 0 } path) return;
        var recording = CurrentReplaySettings();
        if (recording.Changes(replayProfile).Count > 0 || ScreenshotChanges().Count > 0)
            openMediaEdits[path] = (recording, CurrentFormat());
        else openMediaEdits.Remove(path);
    }
    private ReplaySettings? classicRecording, classicRecordingProfile;
    private int? classicFormat, classicFormatProfile;

    private void PrepareOpenMedia(OpenRFactorPages open)
    {
        string path = open.PlayerPath ?? "";
        if (openMediaPath == path) return;
        if (openMediaPath == null)
        {
            classicRecordingProfile = replayProfile;
            classicRecording = CurrentReplaySettings();
            classicFormatProfile = shotFormatProfile;
            classicFormat = CurrentFormat();
        }
        else KeepOpenMedia();
        openMediaPath = path;
        replayProfile = ReplaySettings.FromPlayer(path);
        shotFormatProfile = Screenshots.FileType(path);
        var changed = openMediaEdits.TryGetValue(path, out var draft);
        ShowReplaySettings(changed ? draft.Recording : replayProfile);
        ShowShotFormat(changed ? draft.Format : shotFormatProfile);
    }

    private void RestoreClassicMedia()
    {
        if (openMediaPath == null) return;
        KeepOpenMedia();
        openMediaPath = null;
        replayProfile = classicRecordingProfile!;
        shotFormatProfile = classicFormatProfile;
        ShowReplaySettings(classicRecording!);
        ShowShotFormat(classicFormat);
    }

    private void SaveOpenMedia()
    {
        if (openPages?.PlayerPath is not { } path) return;
        if (openMediaPath != path && !openMediaEdits.ContainsKey(path)) return;
        PrepareOpenMedia(openPages);
        var changes = CurrentReplaySettings().Changes(replayProfile);
        foreach (var (key, value) in ScreenshotChanges()) changes[key] = value;
        if (changes.Count == 0) return;
        var file = GameTextFile.Load(path);
        foreach (var (key, value) in changes)
            if (file.Get(key) != null) file.Set(key, value);
        SafeFiles.WriteAtomically(path, file.ToBytes());
        openMediaEdits.Remove(path);
        replayProfile = ReplaySettings.FromPlayer(file);
        shotFormatProfile = Screenshots.FileType(file);
    }
}
