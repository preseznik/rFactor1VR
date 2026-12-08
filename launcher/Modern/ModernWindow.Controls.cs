namespace RFactor1VR.Modern;

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using WinForms = System.Windows.Forms;

// Settings -> Controls (as the Classic Controls tab: MainForm.Controls.cs, .PanelControls.cs and
// .ChaseCamera.cs): the chase camera, the recentre shortcut and button, the in-game seat and HUD
// panel's keys and buttons, the launcher's driving bindings (the shared Windows Forms dialogs:
// DrivingControlsForm, DrivingBindingForm, DrivingInputMonitor), steering, force feedback and the Xbox
// controller's rumble. Bindings and steering go into the profile's controller file for the session only.
internal sealed partial class ModernWindow
{
    private DrivingControls controls = SelfTesting ? new() : DrivingControls.Load();
    private ControlsContext? controlsContext;

    // ---- chase camera ----
    private readonly ComboBox chaseMouseMode = Ui.Combo("ChaseMouseMode");
    private readonly NumberBox chaseMouseSensitivity = Ui.Number("ChaseMouseSensitivity", ChaseCameraSettings.MinSensitivity, ChaseCameraSettings.MaxSensitivity);
    private readonly NumberBox chaseStickSensitivity = Ui.Number("ChaseStickSensitivity", ChaseCameraSettings.MinSensitivity, ChaseCameraSettings.MaxSensitivity);
    private readonly Tick chaseInvertVertical = Ui.Check("ChaseInvertVertical", "Invert vertical for mouse and right stick");
    private readonly Tick chaseHorizontalOnly = Ui.Check("ChaseHorizontalOnly", "Horizontal orbit only");
    private readonly NumberBox chaseMaxDistance = Ui.Number("ChaseMaxDistance", 0, ChaseCameraSettings.MaxDistanceLimit);

    // ---- recentre ----
    private readonly ShortcutBox recenterKey = new ShortcutBox { Width = 220 }.Named("RecenterShortcut");
    private readonly TextButton recenterNone = Ui.Button("No shortcut", "RecenterNone");
    private readonly TextBlock recenterConflict = Ui.Hint("");
    private readonly TextBlock recenterButton = Ui.TextLabel("");
    private readonly TextButton recenterBind = Ui.Button("Bind…", "RecenterBind");
    private readonly TextButton recenterClear = Ui.Button("Clear", "RecenterClear");
    private DrivingBinding? recenterDevice;

    // ---- driving controls ----
    private readonly Tick bindingsEnabled = Ui.Check("BindingsEnabled", "Use the launcher's bindings");
    private readonly ComboBox controlsScope = Ui.Combo("ControlsScope");
    private readonly TextBlock bindingsSummary = Ui.TextLabel("");
    private readonly TextButton editBindings = Ui.Button("Edit bindings…", "EditBindings");
    private readonly TextButton bindingWizard = Ui.Button("Binding wizard…", "BindingWizardTab");
    private readonly TextButton liveInput = Ui.Button("Live input…", "LiveInput");

    // ---- steering and force feedback ----
    private readonly Tick useSteering = Ui.Check("UseSteering", "Use these steering and force-feedback settings");
    private readonly NumberBox wheelRange = Ui.Number("WheelRange", 90, 1800);
    private readonly NumberBox physicalWheelRange = Ui.Number("PhysicalWheelRange", 90, 1800);
    private readonly NumberBox speedSensitive = Ui.Number("SpeedSensitive", 0, 100);
    private readonly ComboBox feedbackType = Ui.Combo("FeedbackType");
    private readonly ComboBox feedbackLevel = Ui.Combo("FeedbackLevel");
    private readonly NumberBox feedbackGain = Ui.Number("FeedbackGain", 0, 100);
    private readonly Tick feedbackReversed = Ui.Check("FeedbackReversed", "Reverse the force feedback (the wheel pulls the wrong way)");
    private readonly TextBlock profileSteering = Ui.Hint("");
    private readonly NumberBox padRumble = Ui.Number("PadRumble", 0, Choices.MaxPadRumble);
    private readonly TextBlock padRumbleNote = Ui.Hint("");
    private readonly NumberBox padEngine = Ui.Number("PadEngine", 0, 100);
    private readonly NumberBox padBraking = Ui.Number("PadBraking", 0, 100);
    private bool loadingControls, loadingSteeringFields;

    // ---- seat and HUD panel ----
    private readonly TextButton[] panelKeyButtons = [.. Enumerable.Range(0, PanelKeys.Count).Select(i => Ui.Button("", "PanelKey" + i))];
    private readonly ComboBox[] panelPadBoxes = [.. Enumerable.Range(0, PanelControls.Count).Select(i => Ui.Combo("PanelPad" + i))];
    private readonly TextButton[] panelWheelButtons = [.. Enumerable.Range(0, PanelControls.Count).Select(i => Ui.Button("Wheel: bind…", "PanelWheel" + i))];
    private readonly TextButton[] panelWheelClear = [.. Enumerable.Range(0, PanelControls.Count).Select(i => Ui.Button("Clear", "PanelWheelClear" + i))];
    private readonly TextButton panelDefaults = Ui.Button("Default keys and controller", "PanelDefaults");
    private readonly TextButton panelWheelDpad = Ui.Button("Wheel D-pad to move", "PanelWheelDpad");
    private readonly TextBlock panelConflict = Ui.Hint("");
    private int[] panelKeys = PanelKeys.Parse(PanelKeys.Default);
    private DrivingBinding?[] panelWheel = new DrivingBinding?[PanelControls.Count];
    private int capturingPanelKey = -1;
    private bool applyingPanel;

    // 0 off, else 100..400 in steps of 10.
    private int PadRumbleChoice => padRumble.Value <= 0 ? 0 : (int)Math.Clamp(Math.Round(padRumble.Value / 10m) * 10, Choices.MinPadRumble, Choices.MaxPadRumble);
    // 0..100 in steps of 5.
    private static int PadEffectChoice(NumberBox box) => (int)Math.Clamp(Math.Round(box.Value / 5m) * 5, 0, 100);
    private int PadEngineChoice => PadEffectChoice(padEngine);
    private int PadBrakingChoice => PadEffectChoice(padBraking);

    private void BuildControlsPage()
    {
        var page = Page("Controls", "Settings", "Controls", 1100);
        BuildChaseCameraControls(page);

        Section(page, "Recentre in VR");
        recenterKey.ShortcutChanged += (_, _) => RecenterChanged();
        Field(page, "Keyboard", Ui.Row(recenterKey, recenterNone));
        page.Add(recenterConflict);
        recenterButton.VerticalAlignment = VerticalAlignment.Center;
        recenterButton.MinWidth = 120;
        Field(page, "Controller button", Ui.Row(recenterButton, recenterBind, recenterClear));
        page.Add(Ui.Hint("Click the box and press the shortcut (Ctrl, Alt or Shift with a key). A controller or wheel button works even when the game window is not in front. " +
                         "Recentring also happens each time you get into the car; in the menus it brings the screen in front of you."));
        recenterNone.Click += (_, _) => { recenterKey.SetShortcut(0, 0); RecenterChanged(); };
        recenterBind.Click += (_, _) => BindRecenterButton();
        recenterClear.Click += (_, _) => { recenterDevice = null; RecenterChanged(); };

        BuildPanelControls(page);

        Section(page, "Driving controls");
        page.Add(bindingsEnabled);
        controlsScope.Items.Add(new Option("vr", "Launch VR"));
        controlsScope.Items.Add(new Option("both", "Launch VR and Launch"));
        Field(page, "Applies to", controlsScope);
        page.Add(bindingsSummary);
        page.Add(Ui.Row(editBindings, bindingWizard, liveInput));
        page.Add(Ui.Hint("Bind rFactor's controls here, without the headset on: keys, wheel, pedals, shifter and button boxes, found by name at every launch. " +
                         "Controls you do not bind keep the profile's, as set in rFactor's own Controls menu. Bindings and the settings below go into the profile's controller file " +
                         "for the session only and are put back when rFactor closes."));
        bindingsEnabled.CheckedChanged += (_, _) => { if (!loadingControls) { controls.Enabled = bindingsEnabled.Checked; RefreshControlsSummary(); } };
        controlsScope.SelectionChanged += (_, _) => { if (!loadingControls) controls.AlsoFlat = Ui.Selected(controlsScope) == "both"; };
        editBindings.Click += (_, _) => EditBindings(null);
        bindingWizard.Click += (_, _) => EditBindings(true);
        liveInput.Click += (_, _) => { using var monitor = new DrivingInputMonitor(); monitor.ShowDialog(Owner32); };

        Section(page, "Steering and force feedback");
        page.Add(useSteering);
        Field(page, "Physical wheel range (°)", physicalWheelRange);
        Field(page, "Steering range at full lock (°)", wheelRange);
        Field(page, "Speed-sensitive steering (%)", speedSensitive);
        foreach (var (label, index) in DrivingControls.FeedbackTypes.Select((l, i) => (l, i))) feedbackType.Items.Add(new Option(index.ToString(CultureInfo.InvariantCulture), label));
        foreach (var (label, index) in DrivingControls.FeedbackLevels.Select((l, i) => (l, i))) feedbackLevel.Items.Add(new Option(index.ToString(CultureInfo.InvariantCulture), label));
        Field(page, "Force feedback device", feedbackType);
        Field(page, "Force feedback effects", feedbackLevel);
        Field(page, "Force feedback strength (%)", feedbackGain);
        page.Add(feedbackReversed);
        page.Add(profileSteering);
        page.Add(Ui.Hint("Set the physical range to the rotation configured in your wheel driver. A smaller full-lock range makes steering reach full lock sooner. " +
                         "On a gamepad, reduce the full-lock range relative to the physical range to use less stick travel. Speed-sensitive steering defaults to 0%."));
        padRumble.Increment = 10;
        Field(page, "Xbox controller rumble (%)", padRumble);
        page.Add(padRumbleNote);
        page.Add(Ui.Hint(MainForm.PadRumbleHelp));
        padEngine.Increment = 5;
        padBraking.Increment = 5;
        Field(page, "Engine rumble (%)", padEngine);
        Field(page, "Braking rumble (%)", padBraking);
        page.Add(Ui.Hint(MainForm.PadEffectsHelp));
        padRumble.ValueChanged += (_, _) => { if (!loadingControls) UpdatePadRumbleNote(); };
        foreach (var box in new[] { padEngine, padBraking }) box.ValueChanged += (_, _) => { if (!loadingControls) UpdatePadRumbleNote(); };
        useSteering.CheckedChanged += (_, _) => { if (!loadingControls) StoreSteering(); };
        foreach (var number in new[] { wheelRange, physicalWheelRange, speedSensitive, feedbackGain }) number.ValueChanged += (_, _) => { if (!loadingControls) StoreSteering(); };
        foreach (var combo in new[] { feedbackType, feedbackLevel }) combo.SelectionChanged += (_, _) => { if (!loadingControls) StoreSteering(); };
        feedbackReversed.CheckedChanged += (_, _) => { if (!loadingControls) StoreSteering(); };

        profile.SelectionChanged += (_, _) => { if (!filling) { controlsContext = null; RefreshControlsSummary(); } };
        PageShown += key => { if (key == "Controls") { controlsContext = null; RefreshControlsSummary(); } };
    }

    private void BuildChaseCameraControls(PageStack page)
    {
        Section(page, "Chase camera");
        foreach (var option in new[] { new Option("right", "Hold right mouse button"), new Option("left", "Hold left mouse button"), new Option("always", "Always on") })
            chaseMouseMode.Items.Add(option);
        Field(page, "Mouse look", chaseMouseMode);
        Field(page, "Mouse sensitivity (%)", chaseMouseSensitivity);
        Field(page, "Right-stick sensitivity (%)", chaseStickSensitivity);
        Field(page, "Maximum zoom out (m)", chaseMaxDistance);
        page.Add(Ui.Hint("Use 0 for the car’s built-in zoom limit. Changes apply on the next launch in desktop or VR."));
        page.Add(chaseInvertVertical);
        page.Add(chaseHorizontalOnly);
        chaseHorizontalOnly.CheckedChanged += (_, _) => chaseInvertVertical.IsEnabled = !chaseHorizontalOnly.Checked;
    }

    private void LoadChaseCameraControls()
    {
        var camera = (choices.ChaseCamera ?? new ChaseCameraSettings()).Normalized();
        Ui.SelectValue(chaseMouseMode, camera.MouseMode);
        chaseMouseSensitivity.Value = camera.MouseSensitivity;
        chaseStickSensitivity.Value = camera.StickSensitivity;
        chaseInvertVertical.Checked = camera.InvertVertical;
        chaseHorizontalOnly.Checked = camera.HorizontalOnly;
        chaseInvertVertical.IsEnabled = !camera.HorizontalOnly;
        chaseMaxDistance.Value = camera.MaxDistance;
    }

    private ChaseCameraSettings ChaseCameraChoice => new(Ui.Selected(chaseMouseMode) ?? "right", chaseMouseSensitivity.Value,
        chaseStickSensitivity.Value, chaseInvertVertical.Checked, chaseHorizontalOnly.Checked, chaseMaxDistance.Value);

    private void LoadControls()
    {
        loadingControls = true;
        try
        {
            recenterKey.SetShortcut(choices.RecenterKey, choices.RecenterModifiers);
            recenterDevice = choices.RecenterButton;
            bindingsEnabled.Checked = controls.Enabled;
            Ui.SelectValue(controlsScope, controls.AlsoFlat ? "both" : "vr");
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

    // The profile's controller file and the connected controllers (read when the page is shown).
    private ControlsContext Context()
    {
        if (controlsContext is not null) return controlsContext;
        var connected = SelfTesting ? [] : DrivingInput.Connected();
        return controlsContext = ControlsContext.Load(SelectedInstall(), Ui.Selected(profile), connected);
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

    private UIElement[] SteeringFields => [wheelRange, physicalWheelRange, speedSensitive, feedbackType, feedbackLevel, feedbackGain, feedbackReversed];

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
            wheelRange.Value = Math.Clamp(range, wheelRange.Minimum, wheelRange.Maximum);
            physicalWheelRange.Value = Math.Clamp(s.PhysicalWheelRange ?? ProfileInt("Steering Wheel Range", 270), 90, 1800);
            speedSensitive.Value = (int)Math.Clamp(Math.Round((s.SpeedSensitive ?? 0m) * 100), 0, 100);
            Ui.SelectValue(feedbackType, (s.FeedbackType ?? Math.Clamp(ProfileInt("FFB Device Type", 0), 0, 3)).ToString(CultureInfo.InvariantCulture));
            Ui.SelectValue(feedbackLevel, (s.FeedbackLevel ?? Math.Clamp(ProfileInt("FFB Effects Level", 0), 0, 5)).ToString(CultureInfo.InvariantCulture));
            feedbackGain.Value = (int)Math.Clamp(Math.Round((s.FeedbackGain ?? DrivingControls.ReadNumber(file, "FFB Gain") ?? 1m) * 100), 0, 100);
            feedbackReversed.Checked = s.FeedbackReversed ?? DrivingControls.ReadNumber(file, "FFB steer force input max") is < 0;
            foreach (var control in SteeringFields) control.IsEnabled = useSteering.Checked;
            profileSteering.Text = file is null ? "The profile's own values could not be read (choose a profile on Quick drive; rFactor creates its controller file on the first start)."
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
        var type = useSteering.Checked ? int.Parse(Ui.Selected(feedbackType) ?? "0", CultureInfo.InvariantCulture) : ProfileInt("FFB Device Type");
        var level = useSteering.Checked ? int.Parse(Ui.Selected(feedbackLevel) ?? "0", CultureInfo.InvariantCulture) : ProfileInt("FFB Effects Level");
        var effects = PadEngineChoice > 0 || PadBrakingChoice > 0;
        padRumbleNote.Text = PadRumbleChoice == 0 ? "Rumble is off."
            : type == 0 || level == 0 ? (effects ? "⚠ rFactor's force feedback is off in this profile, so the controller rumbles only for the engine and braking, not for kerbs, bumps and jolts. "
                                                 : "⚠ rFactor's force feedback is off in this profile, so the controller will not rumble. ") +
                                        "Tick the box above and choose Rumble pad as the force feedback device, with effects (High or Full)."
            : "";
        Ui.Shown(padRumbleNote, padRumbleNote.Text.Length > 0);
        padEngine.IsEnabled = padBraking.IsEnabled = PadRumbleChoice > 0;
    }

    private void StoreSteering()
    {
        controls.UseSteering = useSteering.Checked;
        controls.Steering = useSteering.Checked
            ? new SteeringSettings
            {
                WheelRange = wheelRange.Value,
                PhysicalWheelRange = physicalWheelRange.Value,
                SpeedSensitive = speedSensitive.Value / 100m,
                FeedbackType = int.Parse(Ui.Selected(feedbackType) ?? "0", CultureInfo.InvariantCulture),
                FeedbackLevel = int.Parse(Ui.Selected(feedbackLevel) ?? "0", CultureInfo.InvariantCulture),
                FeedbackGain = feedbackGain.Value / 100m,
                FeedbackReversed = feedbackReversed.Checked,
            }
            : new SteeringSettings();
        foreach (var control in SteeringFields) control.IsEnabled = useSteering.Checked;
        UpdatePadRumbleNote();
    }

    private void RecenterChanged()
    {
        var conflicts = RecenterShortcut.GameConflicts(recenterKey.Key, Context().ProfileBindings, controls);
        recenterConflict.Text = recenterKey.Key == 0 ? "No keyboard shortcut: recentre with the controller button, or by getting into the car."
            : conflicts.Count > 0 ? $"⚠ rFactor also uses {RecenterShortcut.Label(recenterKey.Key, 0)} for {string.Join(", ", conflicts)} in this profile; it ignores Ctrl, Alt and Shift, so that control acts too. Choose another key, or rebind it."
            : "";
        Ui.Shown(recenterConflict, recenterConflict.Text.Length > 0);
        recenterButton.Text = recenterDevice is null ? "None" : DrivingControls.Describe(recenterDevice);
        recenterClear.IsEnabled = recenterDevice is not null;
    }

    private void BindRecenterButton()
    {
        using var dialog = new DrivingBindingForm("Pause", false, buttonOnly: true);
        if (dialog.ShowDialog(Owner32) != WinForms.DialogResult.OK || dialog.Bindings.Count == 0) return;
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
            if (capture.ShowDialog(Owner32) != WinForms.DialogResult.OK) return;
            controls.ListenAllDevices = capture.ListenAllDevices;
            foreach (var binding in capture.Bindings) controls.Assign(binding);
            if (capture.Bindings.Count > 0) controls.Enabled = true;
        }
        else
        {
            using var dialog = new DrivingControlsForm(controls, context);
            if (dialog.ShowDialog(Owner32) != WinForms.DialogResult.OK) return;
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

    // ---- in-game seat and HUD panel ----
    // Per action of the panel (src/seat_panel.cpp): a keyboard key (click, then press the key), an Xbox
    // controller button (a list) and a wheel or other controller button. All three work at once in the game.
    private void BuildPanelControls(PageStack page)
    {
        Section(page, "In-game seat and HUD panel");
        page.Add(Ui.Hint("Move the seat and the HUD from the cockpit, with the headset on. Each row: a keyboard key, an Xbox controller button and a wheel button; all three work."));
        for (var i = 0; i < PanelControls.Count; ++i)
        {
            var index = i;
            FrameworkElement key;
            if (i < PanelKeys.Count)
            {
                var button = panelKeyButtons[i];
                AutomationPropertiesName(button, PanelControls.Actions[i] + ": key");
                button.Width = 124;
                button.Click += (_, _) =>
                {
                    capturingPanelKey = index;
                    button.Text = "Press a key…";
                    notice.Text = $"Press the new key for {PanelControls.Actions[index]}" + (index >= PanelKeys.Required ? ", Backspace for none" : "") + ", or Escape to keep it.";
                };
                button.LostKeyboardFocus += (_, _) => { if (capturingPanelKey == index) { capturingPanelKey = -1; UpdatePanelKeys(); } };
                key = button;
            }
            else
            {
                var fixedKey = Ui.TextLabel(PanelControls.FixedKeys[i - PanelKeys.Count]);
                fixedKey.Width = 124;
                fixedKey.Padding = new Thickness(10, 0, 0, 0);
                fixedKey.VerticalAlignment = VerticalAlignment.Center;
                key = fixedKey;
            }
            panelPadBoxes[i].Width = 150;
            AutomationPropertiesName(panelPadBoxes[i], PanelControls.Actions[i] + ": Xbox controller button");
            foreach (var (name, label, _) in PanelPad.Buttons) panelPadBoxes[i].Items.Add(new Option(name, label));
            panelPadBoxes[i].SelectionChanged += (_, _) => PanelPadEdited(index);
            AutomationPropertiesName(panelWheelButtons[i], PanelControls.Actions[i] + ": wheel button");
            panelWheelButtons[i].MaxWidth = 320;
            panelWheelButtons[i].Click += (_, _) => BindPanelWheel(index);
            AutomationPropertiesName(panelWheelClear[i], PanelControls.Actions[i] + ": clear the wheel button");
            panelWheelClear[i].Click += (_, _) => { panelWheel[index] = null; UpdatePanelWheel(); };
            var row = Ui.Row(key, panelPadBoxes[i], panelWheelButtons[i], panelWheelClear[i]);
            row.Margin = new Thickness(0);
            Field(page, PanelControls.Actions[i], row);
        }
        page.Add(panelConflict);
        page.Add(Ui.Row(panelDefaults, panelWheelDpad));
        page.Add(Ui.Hint("In the cockpit, the open key or button (Tab, or the left stick click) opens the panel in front of you; the Seat / HUD page key or button (H, X) switches between placing the seat and the HUD. " +
                         "Up and down move it up and down, back and forward move the seat back and forward or the HUD closer and further, sideways moves it left and right (on the keyboard also Shift with back and forward), " +
                         "and narrower / wider size the HUD; held, they repeat. Save and close keeps the changes for the next launches too, Cancel undoes them, Reset puts the page shown back to the defaults. " +
                         "They are saved like the VR page's Seat and HUD values: for the car when it has its own values there, otherwise for all cars of the mod. " +
                         "While the panel is open rFactor sees neither its keys nor the Xbox controller's buttons; wheel buttons still reach the game, so bind ones it does not use. " +
                         "Click a key to change it (Backspace: none, for the optional ones). Wheel D-pad to move binds a connected wheel's D-pad to up, down, back and forward."));
        panelDefaults.Click += (_, _) =>
        {
            panelKeys = PanelKeys.Parse(PanelKeys.Default);
            ShowPanelPad(PanelPad.Default);
            UpdatePanelKeys();
            notice.Text = "Panel keys and controller buttons are back to the defaults (Tab, the arrows, - and +, H; left stick click, D-pad, LB / RB, LT / RT, X, A, B, Y). Save settings or launch to keep them.";
        };
        panelWheelDpad.Click += (_, _) => BindPanelWheelDpad();
    }

    private void LoadPanelControls()
    {
        panelKeys = PanelKeys.TryParse(choices.SeatPanelKeys, out var keys) ? keys : PanelKeys.Parse(PanelKeys.Default);
        ShowPanelPad(PanelPad.TryParse(choices.SeatPanelPad, out _) ? choices.SeatPanelPad : PanelPad.Default);
        panelWheel = PanelWheel.TryParse(choices.SeatPanelWheel, out var wheel) ? wheel : new DrivingBinding?[PanelControls.Count];
        UpdatePanelKeys();
        UpdatePanelWheel();
    }

    private string PanelKeysChoice => PanelKeys.Format(panelKeys);
    private string PanelPadChoice => PanelPad.Format(panelPadBoxes.Select(box => box.SelectedItem is Option o ? o.Value : PanelPad.None));
    private string PanelWheelChoice => PanelWheel.Format(panelWheel);

    private void ShowPanelPad(string value)
    {
        applyingPanel = true;
        try
        {
            var names = PanelPad.Parse(value);
            for (var i = 0; i < PanelControls.Count; ++i) Ui.SelectValue(panelPadBoxes[i], names[i]);
        }
        finally { applyingPanel = false; }
    }

    // A controller button chosen for one action leaves any other action that had it.
    private void PanelPadEdited(int index)
    {
        if (applyingPanel || panelPadBoxes[index].SelectedItem is not Option chosen || chosen.Value == PanelPad.None) return;
        for (var i = 0; i < PanelControls.Count; ++i)
            if (i != index && panelPadBoxes[i].SelectedItem is Option other && other.Value == chosen.Value)
            {
                applyingPanel = true;
                try { Ui.SelectValue(panelPadBoxes[i], PanelPad.None); }
                finally { applyingPanel = false; }
                notice.Text = $"{chosen.Label} moved from {PanelControls.Actions[i]} to {PanelControls.Actions[index]}.";
            }
    }

    // The window's key press while a panel key is being changed (PreviewKeyDown).
    private void CapturePanelKey(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var keys = (WinForms.Keys)KeyInterop.VirtualKeyFromKey(key);
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) keys |= WinForms.Keys.Control;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) keys |= WinForms.Keys.Alt;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) keys |= WinForms.Keys.Shift;
        if (CapturePanelKey(keys)) e.Handled = true;
    }

    // The next key press becomes the panel key being changed: one key, no Ctrl, Alt or Shift, not used by another action.
    internal bool CapturePanelKey(WinForms.Keys keyData)
    {
        if (capturingPanelKey < 0) return false;
        var key = (int)(keyData & WinForms.Keys.KeyCode);
        var index = capturingPanelKey;
        var action = PanelControls.Actions[index];
        if (key == (int)WinForms.Keys.Escape) { capturingPanelKey = -1; UpdatePanelKeys(); notice.Text = $"{action}: key unchanged."; return true; }
        if (key == (int)WinForms.Keys.Back && index >= PanelKeys.Required)
        {
            panelKeys[index] = 0; capturingPanelKey = -1; UpdatePanelKeys();
            notice.Text = $"{action}: no key. Save settings or launch to keep it.";
            return true;
        }
        if (key is (int)WinForms.Keys.ControlKey or (int)WinForms.Keys.Menu or (int)WinForms.Keys.ShiftKey or (int)WinForms.Keys.LControlKey or (int)WinForms.Keys.RControlKey
            or (int)WinForms.Keys.LMenu or (int)WinForms.Keys.RMenu or (int)WinForms.Keys.LShiftKey or (int)WinForms.Keys.RShiftKey) return true;
        if (!PanelKeys.ValidKey(key) || (keyData & (WinForms.Keys.Control | WinForms.Keys.Alt | WinForms.Keys.Shift)) != 0)
        {
            notice.Text = "Choose another key: one key without Ctrl, Alt or Shift. Enter, Esc and Backspace are the panel's own save, cancel and reset.";
            return true;
        }
        var other = Array.IndexOf(panelKeys, key);
        if (other >= 0 && other != index) { notice.Text = $"{PanelKeys.Label(key)} is already {PanelControls.Actions[other]}."; return true; }
        panelKeys[index] = key; capturingPanelKey = -1;
        UpdatePanelKeys();
        notice.Text = $"{action}: {PanelKeys.Label(key)}. Save settings or launch to keep it.";
        if (key == recenterKey.Key && recenterKey.Modifiers == 0) notice.Text += " It is also the recentre shortcut.";
        return true;
    }

    // Self-tests: a panel key changed as by clicking its button and pressing the key.
    internal bool SetPanelKeyForTest(int index, WinForms.Keys key)
    {
        capturingPanelKey = index;
        return CapturePanelKey(key);
    }

    internal string PanelKeysForTest => PanelKeysChoice;

    private void UpdatePanelKeys()
    {
        for (var i = 0; i < panelKeyButtons.Length; ++i) panelKeyButtons[i].Text = PanelKeys.Label(panelKeys[i]);
        UpdatePanelConflict();
    }

    // rFactor does not see the open key in the cockpit (it opens the panel there): say which of the
    // profile's controls that takes away.
    private void UpdatePanelConflict()
    {
        if (loadingControls) return;
        var conflicts = PanelKeys.GameConflicts(panelKeys[0], Context().ProfileBindings, controls);
        panelConflict.Text = conflicts.Count > 0
            ? $"⚠ In the cockpit {PanelKeys.Label(panelKeys[0])} opens the panel, so rFactor no longer sees it there for {string.Join(", ", conflicts)} in this profile. Choose another open key if you use that."
            : "";
        Ui.Shown(panelConflict, panelConflict.Text.Length > 0);
    }

    private void BindPanelWheel(int index)
    {
        try
        {
            using var dialog = new DrivingBindingForm("Pause", false, buttonOnly: true);
            dialog.Text = Branding.Title + " — Seat panel: " + PanelControls.Actions[index];
            if (dialog.ShowDialog(Owner32) != WinForms.DialogResult.OK || dialog.Bindings.FirstOrDefault() is not { } binding) return;
            binding = binding with { Action = "Pause" };
            PanelWheel.Validate(binding);
            for (var i = 0; i < PanelControls.Count; ++i)
                if (i != index && panelWheel[i] is { } other && other.DeviceId.Equals(binding.DeviceId, StringComparison.OrdinalIgnoreCase) && other.Input == binding.Input) panelWheel[i] = null;
            panelWheel[index] = binding;
            UpdatePanelWheel();
            notice.Text = $"{PanelControls.Actions[index]}: {DrivingControls.Describe(binding)}. Save settings or launch to keep it.";
            if (binding.Device.Contains("Xbox", StringComparison.OrdinalIgnoreCase) || binding.Device.Contains("XInput", StringComparison.OrdinalIgnoreCase))
                notice.Text += " That looks like an Xbox controller: its own column already reads it, and wheel buttons are not kept from the game.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { notice.Text = "Wheel button: " + error.Message; }
    }

    // The D-pad (hat) of the first connected controller that is not an Xbox one: up, down, back, forward.
    private void BindPanelWheelDpad()
    {
        try
        {
            using var input = new DrivingInput(new WindowInteropHelper(this).Handle);
            var device = input.Devices.FirstOrDefault(d => !d.Name.Contains("Xbox", StringComparison.OrdinalIgnoreCase) && !d.Name.Contains("XInput", StringComparison.OrdinalIgnoreCase));
            if (device is null) { notice.Text = "No wheel is connected. Connect it, then try again."; return; }
            int[] directions = [0, 2, 3, 1]; // up, down, left (back), right (forward): ControllerCodes.HatInput order is up, right, down, left
            for (var i = 0; i < directions.Length; ++i)
            {
                var binding = new DrivingBinding
                {
                    Action = "Pause", DeviceId = device.Id, Device = device.Name, Product = device.Product, Input = ControllerCodes.HatInput(0, directions[i]),
                };
                PanelWheel.Validate(binding);
                panelWheel[1 + i] = binding;
            }
            UpdatePanelWheel();
            notice.Text = $"{device.Name}: its D-pad moves the seat and the HUD. Bind open, save and cancel to spare wheel buttons too, or use the keyboard or controller for them. Save settings or launch to keep it.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or DllNotFoundException) { notice.Text = "Wheel D-pad: " + error.Message; }
    }

    private void UpdatePanelWheel()
    {
        for (var i = 0; i < PanelControls.Count; ++i)
        {
            panelWheelButtons[i].Text = panelWheel[i] is { } binding ? "Wheel: " + DrivingControls.Describe(binding) : "Wheel: bind…";
            panelWheelClear[i].IsEnabled = panelWheel[i] is not null;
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
        SetResourceReference(StyleProperty, typeof(TextBox));
        IsReadOnly = true;
        IsUndoEnabled = false;
        Cursor = Cursors.Hand;
        IsReadOnlyCaretVisible = false;
        System.Windows.Automation.AutomationProperties.SetName(this, "Recentre shortcut (press the keys)");
        CommandManager.AddPreviewCanExecuteHandler(this, (_, e) => { e.CanExecute = false; e.Handled = true; }); // no copy, cut or paste
    }

    public void SetShortcut(int key, int modifiers)
    {
        (Key, Modifiers) = RecenterShortcut.Valid(key, modifiers) ? (key, modifiers) : (Choices.DefaultRecenterKey, RecenterShortcut.Ctrl);
        Text = RecenterShortcut.Label(Key, Modifiers);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); Text = "Press the shortcut…"; }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); Text = RecenterShortcut.Label(Key, Modifiers); }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var pressed = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        if (pressed == System.Windows.Input.Key.Tab && Keyboard.Modifiers == ModifierKeys.None) return; // moves on, as in any box
        e.Handled = true;
        var key = KeyInterop.VirtualKeyFromKey(pressed);
        var modifiers = ((Keyboard.Modifiers & ModifierKeys.Control) != 0 ? RecenterShortcut.Ctrl : 0) |
                        ((Keyboard.Modifiers & ModifierKeys.Alt) != 0 ? RecenterShortcut.Alt : 0) |
                        ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? RecenterShortcut.Shift : 0);
        if (pressed is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift
            or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt)
        {
            if (modifiers != 0) Text = RecenterShortcut.Label(65, modifiers)[..^1] + "…";
            return;
        }
        if (pressed == System.Windows.Input.Key.Escape) { MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); return; }
        if (!RecenterShortcut.Valid(key, modifiers)) { Text = "Not that one: try another"; return; }
        Key = key; Modifiers = modifiers; Text = RecenterShortcut.Label(Key, Modifiers);
        ShortcutChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPreviewTextInput(TextCompositionEventArgs e) => e.Handled = true;
}
