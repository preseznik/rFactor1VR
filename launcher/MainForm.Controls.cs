using System.Globalization;

namespace RFactor1VR;

// The Controls tab (after the sibling mods' Controls tabs, for what rFactor can use):
//   Recentre in VR: the keyboard shortcut (any key with Ctrl / Alt / Shift) and a controller button.
//   In-game seat and HUD panel: its keys and buttons (MainForm.PanelControls.cs).
//   Driving controls: launcher bindings for rFactor's controls (DrivingControlsForm), the binding
//     wizard, live input and when they apply.
//   Steering and force feedback: the profile's wheel range, speed-sensitive steering and force feedback
//     for launcher sessions, and the Xbox controller's rumble (Choices.PadRumble, with the engine and
//     braking rumble from telemetry: PadEngine, PadBraking; src/pad_rumble.cpp).
// Bindings and steering are written into the profile's controller file for the session only
// (GameSession.ApplyControls); the game's own Controls menu stays the place for everything else.
internal sealed partial class MainForm
{
    private DrivingControls controls = SelfTesting ? new() : DrivingControls.Load();
    private ControlsContext? controlsContext;

    private readonly ShortcutBox recenterKey = new() { Name = "RecenterShortcut", Width = 220 };
    private readonly Button recenterNone = Button("No shortcut", "RecenterNone");
    private readonly Label recenterConflict = Hint("");
    private readonly Label recenterButton = TextLabel("");
    private readonly Button recenterBind = Button("Bind…", "RecenterBind");
    private readonly Button recenterClear = Button("Clear", "RecenterClear");
    private DrivingBinding? recenterDevice;

    private readonly CheckBox bindingsEnabled = Check("BindingsEnabled", "Use the launcher's bindings");
    private readonly ComboBox controlsScope = Combo("ControlsScope");
    private readonly Label bindingsSummary = TextLabel("");
    private readonly Button editBindings = Button("Edit bindings…", "EditBindings");
    private readonly Button bindingWizard = Button("Binding wizard…", "BindingWizardTab");
    private readonly Button liveInput = Button("Live input…", "LiveInput");

    private readonly CheckBox useSteering = Check("UseSteering", "Use these steering and force-feedback settings");
    private readonly NumericUpDown wheelRange = Number("WheelRange", 90, 1800);
    private readonly NumericUpDown physicalWheelRange = Number("PhysicalWheelRange", 90, 1800);
    private readonly NumericUpDown speedSensitive = Number("SpeedSensitive", 0, 100);
    private readonly ComboBox feedbackType = Combo("FeedbackType");
    private readonly ComboBox feedbackLevel = Combo("FeedbackLevel");
    private readonly NumericUpDown feedbackGain = Number("FeedbackGain", 0, 100);
    private readonly CheckBox feedbackReversed = Check("FeedbackReversed", "Reverse the force feedback (the wheel pulls the wrong way)");
    private readonly Label profileSteering = Hint("");
    private readonly NumericUpDown padRumble = Number("PadRumble", 0, Choices.MaxPadRumble);
    private readonly Label padRumbleNote = Hint("");
    private readonly NumericUpDown padEngine = Number("PadEngine", 0, 100);
    private readonly NumericUpDown padBraking = Number("PadBraking", 0, 100);
    private bool loadingControls;
    internal const string PadRumbleHelp = "An Xbox controller has no force feedback of its own, so rFactor never rumbled it. With rumble on, " +
        "rFactor's force feedback effects (kerbs, bumps and jolts) rumble the controller. rFactor's own effects are weak on a controller: " +
        "above 100% weak rumble is about that many times stronger and strong rumble rises towards full. 0 turns it off. Not with a force-feedback wheel connected: " +
        "rFactor's force feedback stays on the wheel. The controller rumbles only while you drive with it.";
    internal const string PadEffectsHelp = "Rumble rFactor doesn't have for a controller, built from its telemetry: the engine on the light motor, " +
        "rising with the revs and pulsing at the rev limiter, and braking on the heavy motor, pulsing when a wheel locks. 0% turns each off.";

    // 0 off, else 100..400 in steps of 10.
    private int PadRumbleChoice => padRumble.Value <= 0 ? 0 : (int)Math.Clamp(Math.Round(padRumble.Value / 10m) * 10, Choices.MinPadRumble, Choices.MaxPadRumble);
    // 0..100 in steps of 5.
    private static int PadEffectChoice(NumericUpDown box) => (int)Math.Clamp(Math.Round(box.Value / 5m) * 5, 0, 100);
    private int PadEngineChoice => PadEffectChoice(padEngine);
    private int PadBrakingChoice => PadEffectChoice(padBraking);

    private void BuildControlsPage()
    {
        var page = Page(Tabs, "Controls");
        BuildChaseCameraControls(page);
        Section(page, "Recentre in VR");
        recenterKey.ShortcutChanged += (_, _) => RecenterChanged();
        Field(page, "Keyboard", Row(recenterKey, recenterNone));
        page.Controls.Add(recenterConflict);
        var buttonRow = Row(recenterButton, recenterBind, recenterClear);
        recenterButton.Margin = new Padding(0, 6, 12, 0);
        Field(page, "Controller button", buttonRow);
        page.Controls.Add(Hint("Click the box and press the shortcut (Ctrl, Alt or Shift with a key). A controller or wheel button works even when the game window is not in front. " +
                               "Recentring also happens each time you get into the car; in the menus it brings the screen in front of you."));
        recenterNone.Click += (_, _) => { recenterKey.SetShortcut(0, 0); RecenterChanged(); };
        recenterBind.Click += (_, _) => BindRecenterButton();
        recenterClear.Click += (_, _) => { recenterDevice = null; RecenterChanged(); };

        Section(page, "In-game seat and HUD panel");
        BuildPanelControls(seatBindings);
        page.Controls.Add(seatBindings);

        Section(page, "Driving controls");
        page.Controls.Add(bindingsEnabled);
        controlsScope.Items.Add(new Option("vr", "Launch VR"));
        controlsScope.Items.Add(new Option("both", "Launch VR and Launch"));
        Field(page, "Applies to", controlsScope);
        page.Controls.Add(bindingsSummary);
        page.Controls.Add(Row(editBindings, bindingWizard, liveInput));
        page.Controls.Add(Hint("Bind rFactor's controls here, without the headset on: keys, wheel, pedals, shifter and button boxes, found by name at every launch. " +
                               "Controls you do not bind keep the profile's, as set in rFactor's own Controls menu. Bindings and the settings below go into the profile's controller file " +
                               "for the session only and are put back when rFactor closes."));
        bindingsEnabled.CheckedChanged += (_, _) => { if (!loadingControls) { controls.Enabled = bindingsEnabled.Checked; RefreshControlsSummary(); } };
        controlsScope.SelectedIndexChanged += (_, _) => { if (!loadingControls) controls.AlsoFlat = Selected(controlsScope) == "both"; };
        editBindings.Click += (_, _) => EditBindings(null);
        bindingWizard.Click += (_, _) => EditBindings(true);
        liveInput.Click += (_, _) => { using var monitor = new DrivingInputMonitor(); monitor.ShowDialog(this); };

        Section(page, "Steering and force feedback");
        page.Controls.Add(useSteering);
        Field(page, "Physical wheel range (°)", physicalWheelRange);
        Field(page, "Steering range at full lock (°)", wheelRange);
        Field(page, "Speed-sensitive steering (%)", speedSensitive);
        foreach (var (label, index) in DrivingControls.FeedbackTypes.Select((l, i) => (l, i))) feedbackType.Items.Add(new Option(index.ToString(CultureInfo.InvariantCulture), label));
        foreach (var (label, index) in DrivingControls.FeedbackLevels.Select((l, i) => (l, i))) feedbackLevel.Items.Add(new Option(index.ToString(CultureInfo.InvariantCulture), label));
        Field(page, "Force feedback device", feedbackType);
        Field(page, "Force feedback effects", feedbackLevel);
        Field(page, "Force feedback strength (%)", feedbackGain);
        page.Controls.Add(feedbackReversed);
        page.Controls.Add(profileSteering);
        page.Controls.Add(Hint("Set the physical range to the rotation configured in your wheel driver. A smaller full-lock range makes steering reach full lock sooner. " +
                               "On a gamepad, reduce the full-lock range relative to the physical range to use less stick travel. Speed-sensitive steering defaults to 0%."));
        padRumble.Increment = 10;
        Field(page, "Xbox controller rumble (%)", padRumble);
        page.Controls.Add(padRumbleNote);
        page.Controls.Add(Hint(PadRumbleHelp));
        padEngine.Increment = 5;
        padBraking.Increment = 5;
        Field(page, "Engine rumble (%)", padEngine);
        Field(page, "Braking rumble (%)", padBraking);
        page.Controls.Add(Hint(PadEffectsHelp));
        padRumble.ValueChanged += (_, _) => { if (!loadingControls) UpdatePadRumbleNote(); };
        foreach (var box in new[] { padEngine, padBraking }) box.ValueChanged += (_, _) => { if (!loadingControls) UpdatePadRumbleNote(); };
        useSteering.CheckedChanged += (_, _) => { if (!loadingControls) StoreSteering(); };
        foreach (var number in new[] { wheelRange, physicalWheelRange, speedSensitive, feedbackGain }) number.ValueChanged += (_, _) => { if (!loadingControls) StoreSteering(); };
        foreach (var combo in new[] { feedbackType, feedbackLevel }) combo.SelectedIndexChanged += (_, _) => { if (!loadingControls) StoreSteering(); };
        feedbackReversed.CheckedChanged += (_, _) => { if (!loadingControls) StoreSteering(); };

        profile.SelectedIndexChanged += (_, _) => { if (!filling) { controlsContext = null; RefreshControlsSummary(); } };
        Tabs.SelectedIndexChanged += (_, _) => { if (Tabs.SelectedTab?.Text == "Controls") { controlsContext = null; RefreshControlsSummary(); } };
    }

    private void LoadControls()
    {
        loadingControls = true;
        try
        {
            recenterKey.SetShortcut(choices.RecenterKey, choices.RecenterModifiers);
            recenterDevice = choices.RecenterButton;
            bindingsEnabled.Checked = controls.Enabled;
            SelectValue(controlsScope, controls.AlsoFlat ? "both" : "vr");
            useSteering.Checked = controls.UseSteering;
            padRumble.Value = Choices.ValidPadRumble(choices.PadRumble) ? choices.PadRumble : Choices.DefaultPadRumble;
            padEngine.Value = Choices.ValidPadEffect(choices.PadEngine) ? choices.PadEngine : Choices.DefaultPadEngine;
            padBraking.Value = Choices.ValidPadEffect(choices.PadBraking) ? choices.PadBraking : Choices.DefaultPadBraking;
        }
        finally { loadingControls = false; }
        LoadSteeringFields();
        RecenterChanged();
        LoadPanelControls();
        LoadChaseCameraControls();
    }

    // The profile's controller file and the connected controllers (read when the tab is shown).
    private ControlsContext Context()
    {
        if (controlsContext is not null) return controlsContext;
        var connected = SelfTesting ? [] : DrivingInput.Connected();
        return controlsContext = ControlsContext.Load(SelectedInstall(), Selected(profile), connected);
    }

    private void RefreshControlsSummary()
    {
        if (loadingControls) return;
        var context = Context();
        var bound = controls.Bindings.Count;
        var devices = controls.DeviceNames();
        var missing = controls.Bindings.Where(b => b.Controller && !context.Connected.Any(c => c.Id.Equals(b.DeviceId, StringComparison.OrdinalIgnoreCase)))
            .Select(b => b.Device).Distinct().ToList();
        bindingsSummary.Text = bound == 0
            ? "No launcher bindings yet: rFactor uses the profile's controls." + (context.Connected.Count > 0 ? $" Connected: {string.Join(", ", context.Connected.Select(c => $"JOY{c.Index + 1} {c.Name}"))}." : "")
            : $"{bound} control{(bound == 1 ? "" : "s")} bound" + (devices.Count > 0 ? $" ({string.Join(", ", devices)})" : "") + (controls.Enabled ? "." : ", not in use (tick the box above).") +
              (missing.Count > 0 ? $" Not connected now: {string.Join(", ", missing)}." : "");
        if (!loadingSteeringFields) LoadSteeringFields();
        RecenterChanged();
        UpdatePanelConflict();
    }

    private bool loadingSteeringFields;

    private void LoadSteeringFields()
    {
        loadingSteeringFields = true;
        loadingControls = true;
        try
        {
            var file = Context().ProfileFile;
            var s = controls.Steering;
            int ProfileInt(string key, int fallback) => DrivingControls.ReadNumber(file, key) is { } v ? (int)Math.Round(v) : fallback;
            var range = s.WheelRange ?? ProfileInt("Steering Wheel Range", 270);
            wheelRange.Value = Math.Clamp(range, (int)wheelRange.Minimum, (int)wheelRange.Maximum);
            physicalWheelRange.Value = Math.Clamp(s.PhysicalWheelRange ?? ProfileInt("Steering Wheel Range", 270), 90, 1800);
            speedSensitive.Value = Math.Clamp(Math.Round((s.SpeedSensitive ?? 0m) * 100), 0, 100);
            SelectValue(feedbackType, (s.FeedbackType ?? Math.Clamp(ProfileInt("FFB Device Type", 0), 0, 3)).ToString(CultureInfo.InvariantCulture));
            SelectValue(feedbackLevel, (s.FeedbackLevel ?? Math.Clamp(ProfileInt("FFB Effects Level", 0), 0, 5)).ToString(CultureInfo.InvariantCulture));
            feedbackGain.Value = Math.Clamp(Math.Round((s.FeedbackGain ?? DrivingControls.ReadNumber(file, "FFB Gain") ?? 1m) * 100), 0, 100);
            feedbackReversed.Checked = s.FeedbackReversed ?? DrivingControls.ReadNumber(file, "FFB steer force input max") is < 0;
            foreach (Control control in new Control[] { wheelRange, physicalWheelRange, speedSensitive, feedbackType, feedbackLevel, feedbackGain, feedbackReversed }) control.Enabled = useSteering.Checked;
            profileSteering.Text = file is null ? "The profile's own values could not be read (choose a profile on the Drive tab; rFactor creates its controller file on the first start)."
                : $"The profile's own: wheel range {ProfileInt("Steering Wheel Range", 270)}°, speed-sensitive {Math.Round((DrivingControls.ReadNumber(file, "Speed Sensitive Steering") ?? 0) * 100)}%, " +
                  $"force feedback {DrivingControls.FeedbackTypes[Math.Clamp(ProfileInt("FFB Device Type", 0), 0, 3)].ToLowerInvariant()}, " +
                  $"{DrivingControls.FeedbackLevels[Math.Clamp(ProfileInt("FFB Effects Level", 0), 0, 5)].ToLowerInvariant()}, strength {Math.Round((DrivingControls.ReadNumber(file, "FFB Gain") ?? 1) * 100)}%.";
        }
        finally { loadingControls = false; loadingSteeringFields = false; }
        UpdatePadRumbleNote();
    }

    // rFactor plays force feedback on the controller only with a force feedback device and effects set.
    private void UpdatePadRumbleNote()
    {
        var file = Context().ProfileFile;
        int ProfileInt(string key) => DrivingControls.ReadNumber(file, key) is { } v ? (int)Math.Round(v) : 0;
        var type = useSteering.Checked ? int.Parse(Selected(feedbackType) ?? "0", CultureInfo.InvariantCulture) : ProfileInt("FFB Device Type");
        var level = useSteering.Checked ? int.Parse(Selected(feedbackLevel) ?? "0", CultureInfo.InvariantCulture) : ProfileInt("FFB Effects Level");
        var effects = PadEngineChoice > 0 || PadBrakingChoice > 0;
        padRumbleNote.Text = PadRumbleChoice == 0 ? "Rumble is off."
            : type == 0 || level == 0 ? (effects ? "⚠ rFactor's force feedback is off in this profile, so the controller rumbles only for the engine and braking, not for kerbs, bumps and jolts. "
                                                 : "⚠ rFactor's force feedback is off in this profile, so the controller will not rumble. ") +
                                        "Tick the box above and choose Rumble pad as the force feedback device, with effects (High or Full)."
            : "";
        padRumbleNote.Visible = padRumbleNote.Text.Length > 0;
        padEngine.Enabled = padBraking.Enabled = PadRumbleChoice > 0;
    }

    private void StoreSteering()
    {
        controls.UseSteering = useSteering.Checked;
        controls.Steering = useSteering.Checked
            ? new SteeringSettings
            {
                WheelRange = (int)wheelRange.Value,
                PhysicalWheelRange = (int)physicalWheelRange.Value,
                SpeedSensitive = speedSensitive.Value / 100m,
                FeedbackType = int.Parse(Selected(feedbackType) ?? "0", CultureInfo.InvariantCulture),
                FeedbackLevel = int.Parse(Selected(feedbackLevel) ?? "0", CultureInfo.InvariantCulture),
                FeedbackGain = feedbackGain.Value / 100m,
                FeedbackReversed = feedbackReversed.Checked,
            }
            : new SteeringSettings();
        foreach (Control control in new Control[] { wheelRange, physicalWheelRange, speedSensitive, feedbackType, feedbackLevel, feedbackGain, feedbackReversed }) control.Enabled = useSteering.Checked;
        UpdatePadRumbleNote();
    }

    private void RecenterChanged()
    {
        var conflicts = RecenterShortcut.GameConflicts(recenterKey.Key, Context().ProfileBindings, controls);
        recenterConflict.Text = recenterKey.Key == 0 ? "No keyboard shortcut: recentre with the controller button, or by getting into the car."
            : conflicts.Count > 0 ? $"⚠ rFactor also uses {RecenterShortcut.Label(recenterKey.Key, 0)} for {string.Join(", ", conflicts)} in this profile; it ignores Ctrl, Alt and Shift, so that control acts too. Choose another key, or rebind it."
            : "";
        recenterConflict.Visible = recenterConflict.Text.Length > 0;
        recenterButton.Text = recenterDevice is null ? "None" : DrivingControls.Describe(recenterDevice);
        recenterClear.Enabled = recenterDevice is not null;
    }

    private void BindRecenterButton()
    {
        using var dialog = new DrivingBindingForm("Pause", false, buttonOnly: true);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Bindings.Count == 0) return;
        recenterDevice = dialog.Bindings[0] with { Action = "Pause" };
        RecenterChanged();
    }

    private void EditBindings(bool? wizard)
    {
        controlsContext = null;
        var context = Context();
        if (wizard == true)
        {
            using var capture = new DrivingBindingForm(null, false, listenAllDevices: controls.ListenAllDevices);
            if (capture.ShowDialog(this) != DialogResult.OK) return;
            controls.ListenAllDevices = capture.ListenAllDevices;
            foreach (var binding in capture.Bindings) controls.Assign(binding);
            if (capture.Bindings.Count > 0) controls.Enabled = true;
        }
        else
        {
            using var dialog = new DrivingControlsForm(controls, context);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            controls = dialog.Result;
        }
        loadingControls = true;
        try { bindingsEnabled.Checked = controls.Enabled; } finally { loadingControls = false; }
        RefreshControlsSummary();
        SaveControls();
    }

    private bool SaveControls()
    {
        try { controls.Save(); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            notice.Text = "The controls could not be saved: " + error.Message;
            return false;
        }
    }
}

// Shows a recentre shortcut and takes a new one: click it and press the keys.
internal sealed class ShortcutBox : TextBox
{
    public int Key { get; private set; }
    public int Modifiers { get; private set; }
    public event EventHandler? ShortcutChanged;

    public ShortcutBox()
    {
        ReadOnly = true; ShortcutsEnabled = false; Cursor = Cursors.Hand; TabStop = true;
        AccessibleName = "Recentre shortcut (press the keys)";
    }

    public void SetShortcut(int key, int modifiers)
    {
        (Key, Modifiers) = RecenterShortcut.Valid(key, modifiers) ? (key, modifiers) : (Choices.DefaultRecenterKey, RecenterShortcut.Ctrl);
        Text = RecenterShortcut.Label(Key, Modifiers);
    }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) != Keys.Tab || base.IsInputKey(keyData);

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Text = "Press the shortcut…"; }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Text = RecenterShortcut.Label(Key, Modifiers); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        e.Handled = e.SuppressKeyPress = true;
        var key = (int)e.KeyCode;
        var modifiers = RecenterShortcut.Modifiers(e.Modifiers);
        if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu) { if (modifiers != 0) Text = RecenterShortcut.Label(65, modifiers)[..^1] + "…"; return; }
        if (e.KeyCode == Keys.Escape) { Parent?.SelectNextControl(this, true, true, true, true); return; }
        if (!RecenterShortcut.Valid(key, modifiers)) { Text = "Not that one: try another"; return; }
        Key = key; Modifiers = modifiers; Text = RecenterShortcut.Label(Key, Modifiers);
        ShortcutChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnKeyPress(KeyPressEventArgs e) => e.Handled = true;
}
