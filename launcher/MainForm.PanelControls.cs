// Controls -> In-game seat and HUD panel (after GRIDAUTOSPORTVR's MainForm.PanelControls.cs): per action
// of the panel (src/seat_panel.cpp), a keyboard key (click, then press the key), an Xbox controller
// button (a list) and a wheel or other controller button (bound with the driving controls' capture
// dialog). All three work at once in the game. Kept in the settings (Choices.SeatPanelKeys, SeatPanelPad,
// SeatPanelWheel) by Save settings and every launch.
namespace RFactor1VR;

internal sealed partial class MainForm
{
    private readonly Button[] panelKeyButtons = [.. Enumerable.Range(0, PanelKeys.Count).Select(i => Button("", "PanelKey" + i))];
    private readonly ComboBox[] panelPadBoxes = [.. Enumerable.Range(0, PanelControls.Count).Select(i => new ComboBox
    {
        Name = "PanelPad" + i, AccessibleName = PanelControls.Actions[i] + ": Xbox controller button", DropDownStyle = ComboBoxStyle.DropDownList, Width = 170,
    })];
    private readonly Button[] panelWheelButtons = [.. Enumerable.Range(0, PanelControls.Count).Select(i => Button("Wheel: bind…", "PanelWheel" + i))];
    private readonly Button[] panelWheelClear = [.. Enumerable.Range(0, PanelControls.Count).Select(i => Button("Clear", "PanelWheelClear" + i))];
    private readonly Button panelDefaults = Button("Default keys and controller", "PanelDefaults");
    private readonly Button panelWheelDpad = Button("Wheel D-pad to move", "PanelWheelDpad");
    private readonly Label panelConflict = Hint("");
    private int[] panelKeys = PanelKeys.Parse(PanelKeys.Default);
    private DrivingBinding?[] panelWheel = new DrivingBinding?[PanelControls.Count];
    private int capturingPanelKey = -1;
    private bool applyingPanel;

    private readonly VerticalStack seatBindings = new();
    private readonly System.Windows.Forms.Integration.WindowsFormsHost seatBindingsHost = new();
    private void BuildPanelControls(Control page)
    {
        var keyWidth = new Size(LogicalToDeviceUnits(124), 0); // one width per column, so the rows line up
        page.Controls.Add(Hint("Move the seat and the HUD from the cockpit, with the headset on. Each row: a keyboard key, an Xbox controller button and a wheel button; all three work."));
        for (var i = 0; i < PanelControls.Count; ++i)
        {
            var index = i;
            Control key;
            if (i < PanelKeys.Count)
            {
                var button = panelKeyButtons[i];
                button.AccessibleName = PanelControls.Actions[i] + ": key";
                button.MinimumSize = button.MaximumSize = keyWidth;
                button.Click += (_, _) =>
                {
                    capturingPanelKey = index;
                    button.Text = "Press a key…";
                    notice.Text = $"Press the new key for {PanelControls.Actions[index]}" + (index >= PanelKeys.Required ? ", Backspace for none" : "") + ", or Escape to keep it.";
                };
                button.LostFocus += (_, _) => { if (capturingPanelKey == index) { capturingPanelKey = -1; UpdatePanelKeys(); } };
                key = button;
            }
            else key = new Label { Text = PanelControls.FixedKeys[i - PanelKeys.Count], AutoSize = true, MinimumSize = keyWidth, MaximumSize = keyWidth, Padding = new Padding(6, 6, 0, 0), UseMnemonic = false };
            panelPadBoxes[i].Width = LogicalToDeviceUnits(130);
            foreach (var (name, label, _) in PanelPad.Buttons) panelPadBoxes[i].Items.Add(new Option(name, label));
            panelPadBoxes[i].SelectedIndexChanged += (_, _) => PanelPadEdited(index);
            panelWheelButtons[i].AccessibleName = PanelControls.Actions[i] + ": wheel button";
            panelWheelButtons[i].MaximumSize = new Size(LogicalToDeviceUnits(320), 0);
            panelWheelButtons[i].Click += (_, _) => BindPanelWheel(index);
            panelWheelClear[i].AccessibleName = PanelControls.Actions[i] + ": clear the wheel button";
            panelWheelClear[i].Click += (_, _) => { panelWheel[index] = null; UpdatePanelWheel(); };
            Field(page, PanelControls.Actions[i], Row(key, panelPadBoxes[i], panelWheelButtons[i], panelWheelClear[i]));
        }
        page.Controls.Add(panelConflict);
        page.Controls.Add(Row(panelDefaults, panelWheelDpad));
        page.Controls.Add(Hint("In the cockpit, the open key or button (Tab, or the left stick click) opens the panel in front of you; the Seat / HUD page key or button (H, X) switches between placing the seat and the HUD. " +
                               "Up and down move it up and down, back and forward move the seat back and forward or the HUD closer and further, sideways moves it left and right (on the keyboard also Shift with back and forward), " +
                               "and narrower / wider size the HUD; held, they repeat. Save and close keeps the changes for the next launches too, Cancel undoes them, Reset puts the page shown back to the defaults. " +
                               "They are saved like the VR tab's Seat and HUD values: for the car when it has its own values there, otherwise for all cars of the mod. " +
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
            for (var i = 0; i < PanelControls.Count; ++i) SelectValue(panelPadBoxes[i], names[i]);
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
                try { SelectValue(panelPadBoxes[i], PanelPad.None); }
                finally { applyingPanel = false; }
                notice.Text = $"{chosen.Label} moved from {PanelControls.Actions[i]} to {PanelControls.Actions[index]}.";
            }
    }

    // The next key press becomes the panel key being changed: one key, no Ctrl, Alt or Shift, not used by another action.
    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (capturingPanelKey >= 0) return CapturePanelKey(keyData);
        return base.ProcessCmdKey(ref message, keyData);
    }

    internal bool CapturePanelKey(Keys keyData)
    {
        if (capturingPanelKey < 0) return false;
        var key = (int)(keyData & Keys.KeyCode);
        var index = capturingPanelKey;
        var action = PanelControls.Actions[index];
        if (key == (int)Keys.Escape) { capturingPanelKey = -1; UpdatePanelKeys(); notice.Text = $"{action}: key unchanged."; return true; }
        if (key == (int)Keys.Back && index >= PanelKeys.Required)
        {
            panelKeys[index] = 0; capturingPanelKey = -1; UpdatePanelKeys();
            notice.Text = $"{action}: no key. Save settings or launch to keep it.";
            return true;
        }
        if (key is (int)Keys.ControlKey or (int)Keys.Menu or (int)Keys.ShiftKey) return true;
        if (!PanelKeys.ValidKey(key) || (keyData & (Keys.Control | Keys.Alt | Keys.Shift)) != 0)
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
        panelConflict.Visible = panelConflict.Text.Length > 0;
    }

    private void BindPanelWheel(int index)
    {
        try
        {
            using var dialog = new DrivingBindingForm("Pause", false, buttonOnly: true);
            dialog.Text = Branding.Title + " — Seat panel: " + PanelControls.Actions[index];
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Bindings.FirstOrDefault() is not { } binding) return;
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
            using var input = new DrivingInput(Handle);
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
            panelWheelClear[i].Enabled = panelWheel[i] is not null;
        }
    }
}
