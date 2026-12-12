namespace RFactor1VR.Modern;

using System.Windows;
using System.Windows.Controls;

// Quick drive: named presets (series, car, track, session and race settings, DrivePresets.cs) and the
// race settings themselves: the selected profile's quick race keys, read when the profile is chosen
// and after each session; Launch writes only those changed here (RaceSettings.Changes). As the
// Classic MainForm.Presets.cs.
internal sealed partial class ModernWindow
{
    private readonly ComboBox drivePreset = Ui.Combo("DrivePreset");
    private readonly TextButton savePreset = Ui.Button("Save as…", "SaveDrivePreset");
    private readonly TextButton deletePreset = Ui.Button("Delete", "DeleteDrivePreset");
    private List<DrivePreset> drivePresets = DrivePresets.Load();

    private readonly ValueSlider startClock = new ValueSlider(0, 1439, tickEvery: 180, format: RaceSettings.TimeOfDay)
        { MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Stretch }.Named("RaceStartTime");
    private readonly ComboBox timeMode = Ui.Combo("TimeMode");
    private int? raceTime, practiceTime;
    private bool showingTime;
    private readonly RaceFields raceFields = new();
    private RaceSettings raceProfile = new(); // as the profile has them

    private FrameworkElement BuildPresetRow()
    {
        drivePreset.Width = 240;
        drivePreset.HorizontalAlignment = HorizontalAlignment.Left;
        System.Windows.Automation.AutomationProperties.SetName(drivePreset, "Preset");
        var row = new WrapPanel();
        foreach (var control in new FrameworkElement[] { drivePreset, savePreset, deletePreset })
        {
            control.Margin = new Thickness(0, 0, 6, 4);
            row.Children.Add(control);
        }
        drivePreset.SelectionChanged += (_, _) => { if (!filling) ApplyDrivePreset(); EnablePresetButtons(); };
        savePreset.Click += (_, _) => SaveDrivePreset();
        deletePreset.Click += (_, _) => DeleteDrivePreset();
        Ui.Tip(savePreset, "Saves the series, car, track, session and race settings under a name.");
        FillDrivePresets(null);
        return row;
    }

    private void BuildRaceSection(PageStack page)
    {
        Section(page, "Race settings");
        raceFields.AddTo(page);
        page.Add(Ui.Hint("rFactor's quick race settings of the selected profile, used by Race; damage, failures, fuel and tyre wear apply in practice too. " +
                         "What you change here is written into the profile when you launch, as the game's own menus would; the rest stays as rFactor has it."));
        raceFields.End.SelectionChanged += (_, _) => EnableRaceLength();
    }

    // ---- race settings ----
    private void LoadRaceSettings()
    {
        raceProfile = SelectedInstall() is { } game && Ui.Selected(profile) is { } driver
            ? RaceSettings.FromPlayer(Installations.PlayerFilePath(game, driver)) : new RaceSettings();
        ShowRace(raceProfile);
        LoadReplaySettings(); // the profile's replay options (Replays page), read at the same times
        LoadScreenshotSettings(); // and its screenshot format (Screenshots page)
    }

    // Only the settings the profile has can be changed (written into it): the others stay disabled.
    private void ShowRace(RaceSettings values)
    {
        var p = raceProfile;
        static void Set(NumberBox box, int? value, int? profile)
        {
            box.IsEnabled = profile is not null;
            if (profile is not null && value is { } v) box.Value = Math.Clamp(v, box.Minimum, box.Maximum);
        }
        void Pick(ComboBox box, int? value, int? profile)
        {
            box.IsEnabled = profile is not null;
            if (profile is null || value is not { } v) { box.SelectedIndex = -1; return; }
            Ui.SelectValue(box, v.ToString());
        }
        Set(raceFields.Opponents, values.Opponents, p.Opponents);
        Pick(raceFields.End, values.RaceEnd, p.RaceEnd);
        Set(raceFields.Laps, values.Laps, p.Laps);
        Set(raceFields.Minutes, values.Minutes, p.Minutes);
        Set(raceFields.Strength, values.AiStrength, p.AiStrength);
        raceTime = p.StartTime is null ? null : values.StartTime;
        practiceTime = p.PracticeStartTime is null ? null : values.PracticeStartTime;
        ShowStartTime();
        Pick(raceFields.Formation, values.Formation, p.Formation);
        Pick(raceFields.Flags, values.Flags, p.Flags);
        Set(raceFields.Damage, values.Damage, p.Damage);
        Pick(raceFields.Failures, values.Failures, p.Failures);
        Set(raceFields.Fuel, values.Fuel, p.Fuel);
        Set(raceFields.Tires, values.Tires, p.Tires);
        EnableRaceLength();
    }

    private void BindStartTime()
    {
        timeMode.Items.Add("Fixed time");
        for (var i = 1; i <= 3; ++i) timeMode.Items.Add(RaceSettings.TimeOfDay(-i));
        start.SelectionChanged += (_, _) => ShowStartTime();
        timeMode.SelectionChanged += (_, _) =>
        {
            startClock.ShowValue(timeMode.SelectedIndex == 0);
            if (showingTime || timeMode.SelectedIndex < 0) return;
            SetStartTime(timeMode.SelectedIndex == 0 ? startClock.Value : -timeMode.SelectedIndex);
        };
        startClock.ValueChanged += (_, _) =>
        {
            if (showingTime) return;
            timeMode.SelectedIndex = 0;
            SetStartTime(startClock.Value);
        };
    }

    private void SetStartTime(int minutes)
    {
        if (Ui.Selected(start) == StartModes.Race) raceTime = minutes;
        if (Ui.Selected(start) == StartModes.Practice) practiceTime = minutes;
    }

    private void ShowStartTime()
    {
        var time = Ui.Selected(start) switch { StartModes.Race => raceTime, StartModes.Practice => practiceTime, _ => null };
        showingTime = true;
        startClock.IsEnabled = timeMode.IsEnabled = time.HasValue;
        timeMode.SelectedIndex = time is { } v ? Math.Max(0, -v) : -1;
        startClock.Value = time is >= 0 ? time.Value : 720;
        startClock.ShowValue(time is >= 0);
        showingTime = false;
    }

    private void EnableRaceLength()
    {
        var end = int.TryParse(Ui.Selected(raceFields.End), out var value) ? value : (int?)null;
        if (raceProfile.Laps is not null) raceFields.Laps.IsEnabled = end is 1 or 3;
        if (raceProfile.Minutes is not null) raceFields.Minutes.IsEnabled = end is 2 or 3;
    }

    // What Quick drive shows; null where the profile has no such key.
    private RaceSettings CurrentRace()
    {
        static int? Number(NumberBox box, int? profile) => profile is null ? null : box.Value;
        static int? Choice(ComboBox box, int? profile) => profile is null || !int.TryParse(Ui.Selected(box), out var v) ? null : v;
        var p = raceProfile;
        return new RaceSettings(Number(raceFields.Opponents, p.Opponents), Choice(raceFields.End, p.RaceEnd), Number(raceFields.Laps, p.Laps), Number(raceFields.Minutes, p.Minutes),
            Number(raceFields.Strength, p.AiStrength), raceTime, Choice(raceFields.Formation, p.Formation), Choice(raceFields.Flags, p.Flags),
            Number(raceFields.Damage, p.Damage), Choice(raceFields.Failures, p.Failures), Number(raceFields.Fuel, p.Fuel), Number(raceFields.Tires, p.Tires), practiceTime);
    }

    private Dictionary<string, string> RaceChanges() => CurrentRace().Changes(raceProfile);

    // ---- presets ----
    private void FillDrivePresets(string? select)
    {
        filling = true;
        try
        {
            drivePreset.Items.Clear();
            drivePreset.Items.Add(new Option("", drivePresets.Count == 0 ? "No presets yet" : "Choose a preset"));
            foreach (var preset in drivePresets) drivePreset.Items.Add(new Option(preset.Name, preset.Name));
            if (select is null || !Ui.SelectValue(drivePreset, select)) drivePreset.SelectedIndex = 0;
        }
        finally { filling = false; }
        EnablePresetButtons();
    }

    private void EnablePresetButtons()
    {
        deletePreset.IsEnabled = Ui.Selected(drivePreset) is { Length: > 0 };
        savePreset.IsEnabled = SelectedInstall() is not null && content is not null;
    }

    private DrivePreset? FindDrivePreset(string? name) =>
        name is { Length: > 0 } ? drivePresets.FirstOrDefault(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) : null;

    private void ApplyDrivePreset()
    {
        if (FindDrivePreset(Ui.Selected(drivePreset)) is not { } preset || content is null) return;
        ApplyDriveSelection(preset);
    }

    private void CopyOpenDrive()
    {
        if (content == null || openPages?.CurrentSelection is not { Mod: { } modFile } preset ||
            !string.Equals(SelectedInstall(), openPages.Install.Game, StringComparison.OrdinalIgnoreCase) ||
            !content.Cars(modFile).Any(item => item.Path.Equals(preset.Car, StringComparison.OrdinalIgnoreCase)) ||
            !content.Tracks(modFile, preset.Car).Any(item => item.Path.Equals(preset.Track, StringComparison.OrdinalIgnoreCase)))
        { notice.Text = "Choose a matching car, track and series in Open-rFactor first."; return; }
        ApplyDriveSelection(preset);
    }

    private void ApplyDriveSelection(DrivePreset preset)
    {
        var missing = new List<string>();
        if (preset.Mod is { } rfm)
        {
            if (Ui.Selected(mod)?.Equals(rfm, StringComparison.OrdinalIgnoreCase) == true) { }
            else if (!Ui.SelectValue(mod, rfm)) missing.Add("its series");
        }
        if (preset.Car is { } vehicle && Ui.Selected(car)?.Equals(vehicle, StringComparison.OrdinalIgnoreCase) != true && !Ui.SelectValue(car, vehicle)) missing.Add("its car");
        if (preset.Track is { } layout && Ui.Selected(track)?.Equals(layout, StringComparison.OrdinalIgnoreCase) != true && !Ui.SelectValue(track, layout)) missing.Add("its track");
        if (preset.Start is { } mode) Ui.SelectValue(start, mode);
        if (preset.Race is { } race) ShowRace(race.Over(raceProfile));
        notice.Text = missing.Count == 0 ? $"Preset {preset.Name}." :
            $"Preset {preset.Name}: {string.Join(" and ", missing)} {(missing.Count == 1 ? "is" : "are")} not in this rFactor folder; the rest is set.";
        RememberSelection();
    }

    private void SaveDrivePreset(string? name = null)
    {
        if (SelectedInstall() is null || content is null) return;
        if (name is null)
        {
            var suggestion = Ui.Selected(drivePreset) is { Length: > 0 } current ? current
                : $"{(track.SelectedItem as Option)?.Label ?? "Track"} · {(car.SelectedItem as Option)?.Label ?? "Car"}";
            name = ModernDialog.AskName(this, "Save preset", "Name of the preset:", suggestion.Length > DrivePreset.NameLimit ? suggestion[..DrivePreset.NameLimit] : suggestion, DrivePreset.NameLimit);
            if (name is null) return;
            if (FindDrivePreset(name) is { } existing && !ModernDialog.Confirm(this, $"Replace the preset {existing.Name}?", "Save preset")) return;
        }
        var preset = new DrivePreset(name.Trim(), Ui.Selected(mod), Ui.Selected(car), Ui.Selected(track), Ui.Selected(start), CurrentRace());
        if (!preset.Valid) { notice.Text = $"A preset name must be 1 to {DrivePreset.NameLimit} characters."; return; }
        try
        {
            var updated = DrivePresets.Replace(DrivePresets.Load(), preset); // presets saved by another launcher window are kept
            DrivePresets.Save(updated);
            drivePresets = updated;
            FillDrivePresets(preset.Name);
            notice.Text = $"Saved the preset {preset.Name}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            notice.Text = "The preset could not be saved: " + error.Message;
        }
    }

    private void DeleteDrivePreset(bool confirm = true)
    {
        if (FindDrivePreset(Ui.Selected(drivePreset)) is not { } preset) return;
        if (confirm && !ModernDialog.Confirm(this, $"Delete the preset {preset.Name}?", "Delete preset")) return;
        try
        {
            var updated = DrivePresets.Remove(DrivePresets.Load(), preset.Name);
            DrivePresets.Save(updated);
            drivePresets = updated;
            FillDrivePresets(null);
            notice.Text = $"Deleted the preset {preset.Name}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            notice.Text = "The preset could not be deleted: " + error.Message;
        }
    }

    // Self-tests: the same paths as the buttons, without the dialogs.
    internal void SaveDrivePresetForTest(string name) => SaveDrivePreset(name);
    internal void ApplyDrivePresetForTest(string name) { if (!Ui.SelectValue(drivePreset, name)) throw new ArgumentException(name); }
    internal void DeleteDrivePresetForTest() => DeleteDrivePreset(false);
    internal Dictionary<string, string> RaceChangesForTest() => RaceChanges();
}
