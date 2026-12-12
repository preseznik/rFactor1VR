namespace RFactor1VR;

// Drive tab: named presets (series, car, track, session and race settings, DrivePresets.cs) and the
// race settings themselves: the selected profile's quick race keys, read when the profile is chosen
// and after each session; Launch writes only those changed here (RaceSettings.Changes).
internal sealed partial class MainForm
{
    private readonly ComboBox drivePreset = Combo("DrivePreset");
    private readonly Button savePreset = Button("Save as…", "SaveDrivePreset");
    private readonly Button deletePreset = Button("Delete", "DeleteDrivePreset");
    private List<DrivePreset> drivePresets = DrivePresets.Load();

    private readonly NumericUpDown raceOpponents = Number("RaceOpponents", 0, 60);
    private readonly ComboBox raceEnd = Combo("RaceEnd");
    private readonly NumericUpDown raceLaps = Number("RaceLaps", 1, 999);
    private readonly NumericUpDown raceMinutes = Number("RaceMinutes", 1, 1440);
    private readonly NumericUpDown raceStrength = Number("RaceAiStrength", 50, 120);
    private readonly ValueSlider startClock = new("RaceStartTime", "Time of day", 0, 1439, tickEvery: 180, format: RaceSettings.TimeOfDay);
    private readonly ComboBox timeMode = Combo("TimeMode");
    private int? raceTime, practiceTime;
    private bool showingTime;
    private readonly ComboBox raceFormation = Combo("RaceFormation");
    private readonly ComboBox raceFlags = Combo("RaceFlags");
    private readonly NumericUpDown raceDamage = Number("RaceDamage", 0, 200);
    private readonly ComboBox raceFailures = Combo("RaceFailures");
    private readonly NumericUpDown raceFuel = Number("RaceFuel", 0, 10);
    private readonly NumericUpDown raceTires = Number("RaceTires", 0, 10);
    private RaceSettings raceProfile = new(); // as the profile has them

    private Control BuildPresetRow()
    {
        drivePreset.Width = LauncherAppearance.Px(drivePreset, 300);
        drivePreset.AccessibleName = "Preset";
        drivePreset.Tag = "drive-selection";
        drivePreset.DrawItem += DrawDriveSelection;
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = Padding.Empty, Tag = "drive-surface" };
        foreach (var control in new Control[] { drivePreset, savePreset, deletePreset })
        {
            control.Margin = new Padding(0, 0, 6, 0);
            row.Controls.Add(control);
        }
        drivePreset.SelectedIndexChanged += (_, _) => { if (!filling) ApplyDrivePreset(); EnablePresetButtons(); };
        savePreset.Click += (_, _) => SaveDrivePreset();
        deletePreset.Click += (_, _) => DeleteDrivePreset();
        tips.SetToolTip(savePreset, "Saves the series, car, track, session and race settings under a name.");
        FillDrivePresets(null);
        return row;
    }

    private void BuildRaceSection(VerticalStack page)
    {
        Section(page, "Race settings");
        foreach (var (value, text) in new[] { (1, "Laps"), (2, "Time"), (3, "Laps or time, whichever comes first"), (0, "A share of the real race distance (set in rFactor)") })
            raceEnd.Items.Add(new Option(value.ToString(), text));
        foreach (var (value, text) in new[] { (0, "Standing start"), (1, "Formation lap, then a standing start"), (2, "Safety car lap, then a rolling start"),
                     (4, "Fast rolling start"), (3, "The track's default") })
            raceFormation.Items.Add(new Option(value.ToString(), text));
        foreach (var (value, text) in new[] { (0, "None"), (1, "Penalties only"), (2, "Penalties and full-course yellows") })
            raceFlags.Items.Add(new Option(value.ToString(), text));
        foreach (var (value, text) in new[] { (0, "Off"), (1, "Normal"), (2, "Scaled with the race length") })
            raceFailures.Items.Add(new Option(value.ToString(), text));

        var columns = new ResponsiveColumns();
        Field(columns.First, "Opponents", raceOpponents);
        Field(columns.First, "Race ends after", raceEnd);
        Field(columns.First, "Laps", raceLaps);
        Field(columns.First, "Minutes", raceMinutes);
        Field(columns.First, "AI strength (%)", raceStrength);
        Field(columns.Second, "Start", raceFormation);
        Field(columns.Second, "Flag rules", raceFlags);
        Field(columns.Second, "Damage (%)", raceDamage);
        Field(columns.Second, "Mechanical failures", raceFailures);
        Field(columns.Second, "Fuel use (×)", raceFuel);
        Field(columns.Second, "Tyre wear (×)", raceTires);
        page.Controls.Add(columns);
        page.Controls.Add(Hint("rFactor's quick race settings of the selected profile, used by Race; damage, failures, fuel and tyre wear apply in practice too. " +
                               "What you change here is written into the profile when you launch, as the game's own menus would; the rest stays as rFactor has it."));
        raceEnd.SelectedIndexChanged += (_, _) => EnableRaceLength();
    }

    // ---- race settings ----
    private void LoadRaceSettings()
    {
        raceProfile = SelectedInstall() is { } game && Selected(profile) is { } driver
            ? RaceSettings.FromPlayer(Installations.PlayerFilePath(game, driver)) : new RaceSettings();
        ShowRace(raceProfile);
        LoadReplaySettings(); // the profile's replay options (Replays tab), read at the same times
        LoadScreenshotSettings(); // and its screenshot format (Replays tab)
    }

    // Only the settings the profile has can be changed (written into it): the others stay disabled.
    private void ShowRace(RaceSettings values)
    {
        var p = raceProfile;
        static void Set(NumericUpDown box, int? value, int? profile)
        {
            box.Enabled = profile is not null;
            if (profile is not null && value is { } v) box.Value = Math.Clamp(v, (int)box.Minimum, (int)box.Maximum);
        }
        void Pick(ComboBox box, int? value, int? profile)
        {
            box.Enabled = profile is not null;
            if (profile is null || value is not { } v) { box.SelectedIndex = -1; return; }
            SelectValue(box, v.ToString());
        }
        Set(raceOpponents, values.Opponents, p.Opponents);
        Pick(raceEnd, values.RaceEnd, p.RaceEnd);
        Set(raceLaps, values.Laps, p.Laps);
        Set(raceMinutes, values.Minutes, p.Minutes);
        Set(raceStrength, values.AiStrength, p.AiStrength);
        raceTime = p.StartTime is null ? null : values.StartTime;
        practiceTime = p.PracticeStartTime is null ? null : values.PracticeStartTime;
        ShowStartTime();
        Pick(raceFormation, values.Formation, p.Formation);
        Pick(raceFlags, values.Flags, p.Flags);
        Set(raceDamage, values.Damage, p.Damage);
        Pick(raceFailures, values.Failures, p.Failures);
        Set(raceFuel, values.Fuel, p.Fuel);
        Set(raceTires, values.Tires, p.Tires);
        EnableRaceLength();
    }

    private void BindStartTime()
    {
        timeMode.Items.Add("Fixed time");
        for (var i = 1; i <= 3; ++i) timeMode.Items.Add(RaceSettings.TimeOfDay(-i));
        start.SelectedIndexChanged += (_, _) => ShowStartTime();
        timeMode.SelectedIndexChanged += (_, _) =>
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
        if (Selected(start) == StartModes.Race) raceTime = minutes;
        if (Selected(start) == StartModes.Practice) practiceTime = minutes;
    }

    private void ShowStartTime()
    {
        var time = Selected(start) switch { StartModes.Race => raceTime, StartModes.Practice => practiceTime, _ => null };
        showingTime = true;
        startClock.Enabled = timeMode.Enabled = time.HasValue;
        timeMode.SelectedIndex = time is { } v ? Math.Max(0, -v) : -1;
        startClock.Value = time is >= 0 ? time.Value : 720;
        startClock.ShowValue(time is >= 0);
        showingTime = false;
    }

    private void EnableRaceLength()
    {
        var end = int.TryParse(Selected(raceEnd), out var value) ? value : (int?)null;
        if (raceProfile.Laps is not null) raceLaps.Enabled = end is 1 or 3;
        if (raceProfile.Minutes is not null) raceMinutes.Enabled = end is 2 or 3;
    }

    // What the Drive tab shows; null where the profile has no such key.
    private RaceSettings CurrentRace()
    {
        static int? Number(NumericUpDown box, int? profile) => profile is null ? null : (int)box.Value;
        int? Choice(ComboBox box, int? profile) => profile is null || !int.TryParse(Selected(box), out var v) ? null : v;
        var p = raceProfile;
        return new RaceSettings(Number(raceOpponents, p.Opponents), Choice(raceEnd, p.RaceEnd), Number(raceLaps, p.Laps), Number(raceMinutes, p.Minutes),
            Number(raceStrength, p.AiStrength), raceTime, Choice(raceFormation, p.Formation), Choice(raceFlags, p.Flags),
            Number(raceDamage, p.Damage), Choice(raceFailures, p.Failures), Number(raceFuel, p.Fuel), Number(raceTires, p.Tires), practiceTime);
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
            if (select is null || !SelectValue(drivePreset, select)) drivePreset.SelectedIndex = 0;
        }
        finally { filling = false; }
        EnablePresetButtons();
    }

    private void EnablePresetButtons()
    {
        deletePreset.Enabled = Selected(drivePreset) is { Length: > 0 };
        savePreset.Enabled = SelectedInstall() is not null && content is not null;
    }

    private DrivePreset? FindDrivePreset(string? name) =>
        name is { Length: > 0 } ? drivePresets.FirstOrDefault(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) : null;

    private void ApplyDrivePreset()
    {
        if (FindDrivePreset(Selected(drivePreset)) is not { } preset || content is null) return;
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
            if (Selected(mod)?.Equals(rfm, StringComparison.OrdinalIgnoreCase) == true) { }
            else if (!SelectValue(mod, rfm)) missing.Add("its series");
        }
        if (preset.Car is { } vehicle && Selected(car)?.Equals(vehicle, StringComparison.OrdinalIgnoreCase) != true && !SelectValue(car, vehicle)) missing.Add("its car");
        if (preset.Track is { } layout && Selected(track)?.Equals(layout, StringComparison.OrdinalIgnoreCase) != true && !SelectValue(track, layout)) missing.Add("its track");
        if (preset.Start is { } mode) SelectValue(start, mode);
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
            var suggestion = Selected(drivePreset) is { Length: > 0 } current ? current
                : $"{(track.SelectedItem as Option)?.Label ?? "Track"} · {(car.SelectedItem as Option)?.Label ?? "Car"}";
            using var prompt = new NamePrompt("Save preset", "Name of the preset:", suggestion.Length > DrivePreset.NameLimit ? suggestion[..DrivePreset.NameLimit] : suggestion);
            if (prompt.ShowDialog(this) != DialogResult.OK) return;
            name = prompt.Value;
            if (FindDrivePreset(name) is { } existing && MessageBox.Show(this, $"Replace the preset {existing.Name}?", "Save preset",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        }
        var preset = new DrivePreset(name.Trim(), Selected(mod), Selected(car), Selected(track), Selected(start), CurrentRace());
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
        if (FindDrivePreset(Selected(drivePreset)) is not { } preset) return;
        if (confirm && MessageBox.Show(this, $"Delete the preset {preset.Name}?", "Delete preset", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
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
    internal void ApplyDrivePresetForTest(string name) { if (!SelectValue(drivePreset, name)) throw new ArgumentException(name); }
    internal void DeleteDrivePresetForTest() => DeleteDrivePreset(false);
    internal Dictionary<string, string> RaceChangesForTest() => RaceChanges();

    private sealed class NamePrompt : LauncherForm
    {
        private readonly TextBox name = new() { Name = "PresetName", Dock = DockStyle.Fill, MaxLength = DrivePreset.NameLimit };
        public string Value => name.Text.Trim();

        public NamePrompt(string title, string caption, string suggestion, int maxLength = DrivePreset.NameLimit, string okText = "Save")
        {
            Text = title;
            name.MaxLength = maxLength;
            Font = new Font("Segoe UI", 10);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(420, 130);
            name.Text = suggestion;
            name.AccessibleName = caption;
            var ok = new Button { Text = okText, DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            buttons.Controls.AddRange([cancel, ok]);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(14) };
            layout.Controls.Add(new Label { Text = caption, AutoSize = true, UseMnemonic = false }, 0, 0);
            layout.Controls.Add(name, 0, 1);
            layout.Controls.Add(buttons, 0, 2);
            Controls.Add(layout);
            AcceptButton = ok;
            CancelButton = cancel;
            name.TextChanged += (_, _) => ok.Enabled = Value.Length > 0;
        }
    }
}
