// Controls -> Edit bindings…: every rFactor control with the launcher's binding and the profile's
// own, after GRIDAUTOSPORTVR/launcher/DrivingControlsForm.cs (capture, wizard, calibration,
// profiles), plus rFactor's own controller presets (UserData\Controller\*.ini).
using System.Globalization;
using System.Runtime.InteropServices;

namespace RFactor1VR;

// The profile whose controller file the list compares with, and the controllers connected now.
internal sealed record ControlsContext(string? Game, string? Profile, GameTextFile? ProfileFile, IReadOnlyList<DrivingControls.Slot> Connected)
{
    public Dictionary<string, (int Device, int Code)> ProfileBindings { get; } = ProfileFile is null ? [] : DrivingControls.ProfileBindings(ProfileFile);
    public string? JoystickName(int joy) => Connected.FirstOrDefault(c => c.Index == joy - 1)?.Name;

    public static ControlsContext Load(string? game, string? profile, IReadOnlyList<DrivingControls.Slot>? connected = null)
    {
        GameTextFile? file = null;
        try
        {
            if (game is not null && profile is not null && DrivingControls.ControllerFilePath(game, profile) is { } path) file = GameTextFile.Load(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new(game, profile, file, connected ?? []);
    }
}

internal sealed class DrivingControlsForm : LauncherForm
{
    private DrivingControls settings;
    private readonly ControlsContext context;
    private readonly CheckBox enabled = new() { Name = "BindingsEnabled", Text = "Use these bindings for launcher sessions", AutoSize = true, UseMnemonic = false };
    private readonly ListView rows = new() { Name = "BindingRows", View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false, ShowItemToolTips = true };
    private readonly Label selection = new() { AutoSize = true, Tag = "hint", Margin = new Padding(0, 6, 0, 0), UseMnemonic = false };
    private readonly Button bind, clear, useProfile, calibrate;
    public DrivingControls Result => settings;

    public DrivingControlsForm(DrivingControls current, ControlsContext context)
    {
        settings = current.Copy();
        this.context = context;
        Text = Branding.Title + " — Driving bindings"; ClientSize = new(1000, 760); MinimumSize = new(780, 560);
        StartPosition = FormStartPosition.CenterParent; AutoScaleMode = AutoScaleMode.Dpi; Font = new Font("Segoe UI", 9.5f);
        enabled.Checked = settings.Enabled;
        rows.Columns.Add("Control", 210); rows.Columns.Add("Launcher binding", 330); rows.Columns.Add("Profile's binding", 300); rows.Columns.Add("Note", 120);
        foreach (var group in DrivingControls.Groups) rows.Groups.Add(new ListViewGroup(group.Name, group.Note.Length > 0 ? $"{group.Name} ({group.Note})" : group.Name));

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(16), RowCount = 6, ColumnCount = 1 };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (var i = 0; i < 6; ++i) layout.RowStyles.Add(new(i == 3 ? SizeType.Percent : SizeType.AutoSize, i == 3 ? 100 : 0));
        layout.Controls.Add(enabled, 0, 0);
        var profileText = context.ProfileFile is null
            ? "The profile's controls could not be read (no profile chosen on the Drive tab, or rFactor has not created its controller file yet)."
            : $"Controls you bind here replace the profile's ({context.Profile}) for launcher sessions only; the others keep the profile's, as set in rFactor's Controls menu. " +
              "Controllers are found by name at each launch, so a re-plugged wheel keeps its bindings.";
        layout.Controls.Add(new Label { Text = profileText, AutoSize = true, MaximumSize = new(940, 0), Margin = new(0, 6, 0, 10), Tag = "hint", UseMnemonic = false }, 0, 1);

        Button Add(FlowLayoutPanel panel, string name, string label, Action action)
        {
            var button = new Button { Name = name, Text = label, AutoSize = true, UseMnemonic = false };
            button.Click += (_, _) => Guard(action); panel.Controls.Add(button); return button;
        }
        static (TableLayoutPanel Row, FlowLayoutPanel Actions) Toolbar(string name, string caption)
        {
            var row = new TableLayoutPanel { Name = name, Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            row.ColumnStyles.Add(new(SizeType.AutoSize)); row.ColumnStyles.Add(new(SizeType.Percent, 100));
            var actions = new FlowLayoutPanel { Name = name + "Actions", Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty };
            row.Controls.Add(new Label { Text = caption, AutoSize = true, MinimumSize = new(80, 0), Anchor = AnchorStyles.Left, Margin = new(0, 0, 8, 0), Tag = "section" });
            row.Controls.Add(actions); return (row, actions);
        }
        var setup = Toolbar("BindingSetup", "Set up");
        Add(setup.Actions, "BindingWizard", "Binding wizard…", () => CaptureBinding(null, false));
        Add(setup.Actions, "BindingFromPreset", "From an rFactor preset…", FromPreset);
        Add(setup.Actions, "BindingFromProfile", "Copy the profile's", FromProfile);
        Add(setup.Actions, "BindingLiveInput", "Live input…", () => { using var monitor = new DrivingInputMonitor(); monitor.ShowDialog(this); });
        Add(setup.Actions, "BindingResetAll", "Clear all", () =>
        {
            if (MessageBox.Show(this, "Remove every launcher binding? The profile's controls apply again.", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
            { settings.Bindings.Clear(); RefreshRows(); }
        });
        setup.Row.Margin = new(0, 0, 0, 8); layout.Controls.Add(setup.Row, 0, 2);
        layout.Controls.Add(rows, 0, 3);

        var selected = Toolbar("BindingSelection", "Selected");
        bind = Add(selected.Actions, "BindingBind", "Bind…", () => CaptureBinding(SelectedAction(), false));
        Add(selected.Actions, "BindingKey", "Key…", () => CaptureBinding(SelectedAction(), true));
        calibrate = Add(selected.Actions, "BindingCalibrate", "Axis settings…", Calibrate);
        clear = Add(selected.Actions, "BindingClear", "No input", () => { settings.Assign(DrivingBinding.None(SelectedAction())); enabled.Checked = true; RefreshRows(); });
        useProfile = Add(selected.Actions, "BindingUseProfile", "Use the profile's", () => { settings.Remove(SelectedAction()); RefreshRows(); });
        var selectedPanel = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 2, Margin = new(0, 8, 0, 0) };
        selectedPanel.Controls.Add(selected.Row); selectedPanel.Controls.Add(selection);
        layout.Controls.Add(selectedPanel, 0, 4);

        var profiles = Toolbar("BindingProfiles", "Saved sets");
        Add(profiles.Actions, "BindingSaveProfile", "Save…", SaveProfile);
        Add(profiles.Actions, "BindingLoadProfile", "Load…", LoadProfile);
        var dialogButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill, Margin = Padding.Empty };
        Add(dialogButtons, "BindingOk", "OK", Accept);
        var cancel = new Button { Name = "BindingCancel", Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        dialogButtons.Controls.Add(cancel); CancelButton = cancel;
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new(0, 12, 0, 0) };
        footer.ColumnStyles.Add(new(SizeType.Percent, 100)); footer.ColumnStyles.Add(new(SizeType.AutoSize));
        footer.Controls.Add(profiles.Row); footer.Controls.Add(dialogButtons); layout.Controls.Add(footer, 0, 5);
        rows.SelectedIndexChanged += (_, _) => UpdateSelection();
        rows.DoubleClick += (_, _) => Guard(() => CaptureBinding(SelectedAction(), false));
        Controls.Add(layout);
        RefreshRows();
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        { MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    private string SelectedAction() => rows.SelectedItems.Count == 1 ? (string)rows.SelectedItems[0].Tag! : throw new IOException("Select a control first.");

    // What rFactor will use for an action in a launcher session: the launcher's binding, else the profile's.
    private string? Effective(string action, out string source)
    {
        if (settings.For(action) is { } launcher) { source = "launcher"; return launcher.Unbound ? null : launcher.DeviceId.ToUpperInvariant() + "|" + launcher.Input; }
        source = "profile";
        if (!context.ProfileBindings.TryGetValue(action, out var value) || ControllerCodes.IsEmpty(value)) return null;
        if (value.Device == ControllerCodes.KeyboardDevice) return DrivingBinding.KeyboardId.ToUpperInvariant() + "|dik:" + value.Code.ToString(CultureInfo.InvariantCulture);
        if (value.Device == ControllerCodes.JoystickDevice && ControllerCodes.Joystick(value.Code) is { } entry)
            return context.Connected.FirstOrDefault(c => c.Index == entry.Joy - 1) is { } slot ? slot.Id.ToUpperInvariant() + "|" + entry.Input : $"JOY{entry.Joy}|{entry.Input}";
        return null;
    }

    // Other controls on the same input in a launcher session (rFactor allows it, but both then act).
    private List<string> SharedWith(string action)
    {
        var mine = Effective(action, out _);
        if (mine is null) return [];
        return [.. DrivingControls.Actions.Where(other => other != action && Effective(other, out _) == mine)];
    }

    private void RefreshRows()
    {
        var keep = rows.SelectedItems.Count == 1 ? rows.SelectedItems[0].Tag as string : DrivingControls.Actions[0];
        rows.BeginUpdate(); rows.Items.Clear();
        foreach (var group in DrivingControls.Groups)
            foreach (var action in group.Actions)
            {
                var binding = settings.For(action);
                var row = new ListViewItem(action) { Tag = action, Group = rows.Groups[DrivingControls.Groups.ToList().IndexOf(group)] };
                row.SubItems.Add(binding is null ? "—" : DrivingControls.Describe(binding));
                row.SubItems.Add(context.ProfileBindings.TryGetValue(action, out var value) ? ControllerCodes.Describe(value, context.JoystickName) : "—");
                var shared = SharedWith(action);
                row.SubItems.Add(shared.Count > 0 ? "Shared ⚠" : binding is null ? "" : "Launcher");
                row.ToolTipText = shared.Count > 0 ? "Also on this input: " + string.Join(", ", shared) : binding is null ? "The profile's binding applies." : DrivingControls.Describe(binding);
                if (binding is not null) row.Font = new Font(rows.Font, FontStyle.Bold);
                rows.Items.Add(row);
                if (action == keep) row.Selected = true;
            }
        rows.EndUpdate();
        rows.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.EnsureVisible();
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var action = rows.SelectedItems.Count == 1 ? rows.SelectedItems[0].Tag as string : null;
        var binding = action is null ? null : settings.For(action);
        bind.Enabled = clear.Enabled = action is not null;
        useProfile.Enabled = binding is not null;
        calibrate.Enabled = binding is { Axis: true };
        if (action is null) { selection.Text = ""; return; }
        var shared = SharedWith(action);
        selection.Text = (binding is { Axis: true } ? $"{action}: rests at {binding.Rest}, dead zone {Percent(binding.DeadZone)}, sensitivity {Percent(binding.Sensitivity)}. " : "") +
                         (shared.Count > 0 ? $"Also on this input in launcher sessions: {string.Join(", ", shared)}." : "");
    }

    private static string Percent(decimal? value) => value is { } v ? (v * 100).ToString("0", CultureInfo.InvariantCulture) + "%" : "profile's";

    private void CaptureBinding(string? action, bool keyboard)
    {
        using var dialog = new DrivingBindingForm(action, keyboard, listenAllDevices: settings.ListenAllDevices);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        settings.ListenAllDevices = dialog.ListenAllDevices;
        foreach (var binding in dialog.Bindings) settings.Assign(binding);
        if (dialog.Bindings.Count > 0) enabled.Checked = true;
        RefreshRows();
        if (settings.Problems() is { Count: > 0 } problems) MessageBox.Show(this, string.Join(Environment.NewLine, problems), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private void Calibrate()
    {
        var binding = settings.For(SelectedAction());
        if (binding is not { Axis: true }) throw new IOException("Select an axis binding (steering, pedals) first.");
        using var dialog = new DrivingCalibrationForm(binding, settings.Bindings.Where(b => b.Axis && DrivingControls.SameAxis(b, binding)).Select(b => b.Action).ToList());
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        settings.SetAxis(binding, dialog.Rest, dialog.DeadZone, dialog.Sensitivity);
        RefreshRows();
    }

    private void Import(GameTextFile file, string source)
    {
        var (bindings, skipped) = DrivingControls.FromControllerFile(file, context.Connected);
        var message = $"Take {bindings.Count} bindings from {source}? They replace the launcher's bindings of those controls." +
                      (context.Connected.Count == 0 ? " No controller is connected, so only keyboard bindings can be taken." : $" JOY1 is {context.Connected[0].Name} now.") +
                      (skipped.Count > 0 ? $"{Environment.NewLine}{Environment.NewLine}Left out (controller not connected): {string.Join(", ", skipped.Take(12))}{(skipped.Count > 12 ? ", …" : "")}" : "");
        if (MessageBox.Show(this, message, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        foreach (var binding in bindings) settings.Assign(binding);
        enabled.Checked = true;
        RefreshRows();
    }

    private void FromPreset()
    {
        var folder = context.Game is null ? null : Path.Combine(context.Game, "UserData", "Controller");
        using var dialog = new OpenFileDialog { Title = "rFactor controller preset", Filter = "rFactor controller files (*.ini)|*.ini", InitialDirectory = folder is not null && Directory.Exists(folder) ? folder : "" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var file = GameTextFile.Load(dialog.FileName);
        if (DrivingControls.ProfileBindings(file).Count == 0) throw new IOException("That file has no rFactor controls.");
        Import(file, Path.GetFileNameWithoutExtension(dialog.FileName));
    }

    private void FromProfile()
    {
        if (context.ProfileFile is not { } file) throw new IOException("The profile's controls could not be read.");
        Import(file, $"the profile {context.Profile}");
    }

    private void SaveProfile()
    {
        Directory.CreateDirectory(DrivingControls.ProfilesPath);
        using var dialog = new SaveFileDialog { Title = "Save the launcher's bindings", Filter = "rFactor 1 VR controls (*.json)|*.json", DefaultExt = "json", AddExtension = true,
            InitialDirectory = DrivingControls.ProfilesPath, FileName = "My controls.json", OverwritePrompt = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        settings.Enabled = enabled.Checked;
        settings.SaveFile(dialog.FileName);
    }

    private void LoadProfile()
    {
        using var dialog = new OpenFileDialog { Title = "Load bindings", Filter = "rFactor 1 VR controls (*.json)|*.json", InitialDirectory = DrivingControls.ProfilesPath };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var loaded = DrivingControls.LoadFile(dialog.FileName);
        settings.Bindings = loaded.Bindings;
        enabled.Checked = loaded.Enabled;
        RefreshRows();
    }

    private void Accept()
    {
        settings.Enabled = enabled.Checked;
        settings.Validate();
        if (settings.Problems() is { Count: > 0 } problems) throw new IOException(string.Join(Environment.NewLine, problems));
        DialogResult = DialogResult.OK;
        Close();
    }
}

// Axis settings for an axis binding: where it rests, rFactor's dead zone and sensitivity for that axis.
internal sealed class DrivingCalibrationForm : LauncherForm
{
    private readonly ComboBox rest = new() { Name = "AxisRest", DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    private readonly CheckBox ownValues = new() { Name = "AxisOwnValues", Text = "Set the dead zone and sensitivity (otherwise the profile's apply)", AutoSize = true };
    private readonly NumericUpDown dead = new() { Name = "AxisDeadZone", Minimum = 0, Maximum = 50, Width = 80 };
    private readonly NumericUpDown sensitivity = new() { Name = "AxisSensitivity", Minimum = 0, Maximum = 100, Width = 80 };
    public string Rest => DrivingControls.Rests[rest.SelectedIndex];
    public decimal? DeadZone => ownValues.Checked ? dead.Value / 100m : null;
    public decimal? Sensitivity => ownValues.Checked ? sensitivity.Value / 100m : null;

    public DrivingCalibrationForm(DrivingBinding binding, IReadOnlyList<string> sharing)
    {
        Text = "Axis settings — " + string.Join(" / ", sharing); ClientSize = new(640, 380); MinimumSize = Size;
        StartPosition = FormStartPosition.CenterParent; AutoScaleMode = AutoScaleMode.Dpi;
        rest.Items.AddRange(["Centred (steering, a stick)", "Rests at its minimum (a pedal)", "Rests at its maximum (a pedal)"]);
        rest.SelectedIndex = Math.Max(0, Array.IndexOf(DrivingControls.Rests, binding.Rest));
        ownValues.Checked = binding.DeadZone is not null || binding.Sensitivity is not null;
        dead.Value = (binding.DeadZone ?? 0) * 100; sensitivity.Value = (binding.Sensitivity ?? 0.5m) * 100;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(20), ColumnCount = 2, RowCount = 6 };
        layout.ColumnStyles.Add(new(SizeType.AutoSize)); layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        void Row(string label, Control control) { layout.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false }); layout.Controls.Add(control); }
        Row("Axis", new Label { Text = DrivingControls.Describe(binding with { Rest = "centre" }), AutoSize = true, UseMnemonic = false });
        Row("At rest", rest);
        layout.Controls.Add(ownValues); layout.SetColumnSpan(ownValues, 2);
        Row("Dead zone (%)", dead);
        Row("Sensitivity (%)", sensitivity);
        var help = new Label
        {
            Text = "rFactor applies these per axis: actions sharing it (Steer Left and Right) share them. A pedal that rests at one end uses its whole travel " +
                   "(the axis Center at that end, as in rFactor's wheel presets). Sensitivity 50% is linear; higher is more sensitive near rest.",
            AutoSize = true, MaximumSize = new(590, 0), Margin = new(3, 10, 3, 12), Tag = "hint",
        };
        layout.Controls.Add(help); layout.SetColumnSpan(help, 2);
        var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        AcceptButton = ok; CancelButton = cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([ok, cancel]); layout.Controls.Add(buttons); layout.SetColumnSpan(buttons, 2);
        void Enable() => dead.Enabled = sensitivity.Enabled = ownValues.Checked;
        ownValues.CheckedChanged += (_, _) => Enable(); Enable();
        Controls.Add(layout);
    }
}

// Captures one action, or the wizard's batches: a key (scan code, as rFactor reads it) or a
// controller gesture (DrivingCapture), after GRIDAUTOSPORTVR's DrivingBindingForm.
internal sealed class DrivingBindingForm : LauncherForm
{
    private readonly DrivingWizard wizard;
    private readonly Label batch = new() { AutoSize = true, MaximumSize = new(620, 0), Tag = "hint" };
    private readonly Label heading = new() { AutoSize = true, Font = new((SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont).FontFamily, 20, FontStyle.Bold), UseMnemonic = false };
    private readonly Label instruction = new() { AutoSize = true, MaximumSize = new(620, 0), UseMnemonic = false };
    private readonly Label status = new() { Name = "CaptureStatus", AutoSize = true, MaximumSize = new(620, 0), Tag = "hint", UseMnemonic = false };
    private readonly ComboBox source = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
    private readonly ComboBox devices = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 500 };
    private readonly CheckBox allDevices = new() { Text = "Detect inputs from all connected controllers", Checked = true, AutoSize = true };
    private readonly ComboBox filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly Button refresh = new() { Text = "Refresh controllers", AutoSize = true };
    private readonly FlowLayoutPanel captureButtons = new() { AutoSize = true };
    private readonly FlowLayoutPanel batchButtons = new() { AutoSize = true, Visible = false };
    private readonly Button bindBatch = new() { AutoSize = true };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 40 };
    private readonly Dictionary<string, DrivingCapture> captures = [];
    private readonly bool buttonOnly;
    private DrivingInput? input;
    private DrivingCapture? active;
    private Keys held;
    private long releaseAt = -1;
    private DrivingBinding? pendingKey;
    private bool updating;
    public IReadOnlyList<DrivingBinding> Bindings => wizard.Bindings;
    public bool ListenAllDevices => allDevices.Checked;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    // action null: the wizard. buttonOnly: a controller button or hat for recentring.
    public DrivingBindingForm(string? action, bool keyboard, bool buttonOnly = false, bool listenAllDevices = true)
    {
        this.buttonOnly = buttonOnly;
        wizard = new(action is null ? DrivingControls.WizardBatches : [new DrivingWizardBatch(action, action, [action])]);
        batch.Visible = wizard.Batches.Count > 1;
        allDevices.Checked = listenAllDevices;
        Text = Branding.Title + (buttonOnly ? " — Recentre button" : " — Bind controls"); ClientSize = new(680, 470); MinimumSize = new(600, 470);
        StartPosition = FormStartPosition.CenterParent; AutoScaleMode = AutoScaleMode.Dpi;
        source.Items.AddRange(["Controller, wheel or pedals", "Keyboard"]); source.SelectedIndex = keyboard ? 1 : 0;
        filter.Items.AddRange(["Any input", "Axis only", "Button or hat only"]);
        filter.SelectedIndex = action is not null && !DrivingControls.AnalogAction(action) ? 2 : 0;
        if (buttonOnly) { source.SelectedIndex = 0; source.Visible = false; filter.SelectedIndex = 2; filter.Visible = false; }
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new(20) };
        refresh.Click += (_, _) => RefreshDevices();
        var skip = new Button { Text = action is null ? "Skip / keep current" : "Keep current", AutoSize = true }; skip.Click += (_, _) => Next(null);
        var retry = new Button { Text = "Try again", AutoSize = true }; retry.Click += (_, _) => BeginStep();
        // Escape is a valid binding, so it is not the dialog's cancel key.
        var cancel = new Button { Text = "Cancel", AutoSize = true }; cancel.Click += (_, _) => End();
        captureButtons.Controls.AddRange([skip, retry, cancel]);
        bindBatch.Click += (_, _) => { wizard.Accept(); BeginStep(); };
        var skipBatch = new Button { Text = "Skip batch", AutoSize = true };
        skipBatch.Click += (_, _) => { wizard.Skip(); if (wizard.Done) End(); else BeginStep(); };
        var finish = new Button { Text = "Finish", AutoSize = true }; finish.Click += (_, _) => End();
        batchButtons.Controls.AddRange([bindBatch, skipBatch, finish]);
        panel.Controls.AddRange([batch, heading, source, allDevices, devices, filter, refresh, instruction, status, captureButtons, batchButtons]);
        Controls.Add(panel);
        source.SelectedIndexChanged += (_, _) => BeginStep();
        devices.SelectedIndexChanged += (_, _) =>
        {
            if (updating) return;
            if (devices.SelectedIndex == 0 && !allDevices.Checked) allDevices.Checked = true;
            else BeginStep();
        };
        allDevices.CheckedChanged += (_, _) =>
        {
            updating = true;
            if (allDevices.Checked && devices.Items.Count > 0) devices.SelectedIndex = 0;
            else if (devices.SelectedIndex <= 0 && devices.Items.Count > 1) devices.SelectedIndex = 1;
            updating = false; BeginStep();
        };
        filter.SelectedIndexChanged += (_, _) => BeginStep();
        timer.Tick += (_, _) => Poll();
        Shown += (_, _) => RefreshDevices();
        BeginStep();
    }

    private void RefreshDevices()
    {
        timer.Stop(); input?.Dispose(); input = null; updating = true;
        devices.Items.Clear(); devices.Items.Add("All connected controllers");
        string? error = null;
        try { input = new DrivingInput(Handle); foreach (var device in input.Devices) devices.Items.Add(device); }
        catch (Exception failure) when (failure is IOException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException) { error = failure.Message; }
        finally { devices.SelectedIndex = !allDevices.Checked && devices.Items.Count > 1 ? 1 : 0; updating = false; BeginStep(); timer.Start(); }
        if (error is not null) status.Text = error;
    }

    private void BeginStep()
    {
        captures.Clear(); active = null; held = Keys.None; pendingKey = null; releaseAt = -1;
        if (wizard.Done) return;
        if (wizard.Batches.Count > 1)
        {
            foreach (var control in new Control[] { source, allDevices, devices, filter, refresh, status, captureButtons }) control.Visible = !wizard.Asking;
            batchButtons.Visible = wizard.Asking;
            batch.Text = (wizard.Asking ? "Next: " : "") + wizard.Batch.Name + $" — set {wizard.BatchIndex + 1} of {wizard.Batches.Count}";
        }
        if (wizard.Asking)
        {
            heading.Text = wizard.Batch.Name + "?";
            instruction.Text = $"Bind {wizard.Batch.Summary} next ({wizard.Batch.Actions.Length} controls)? Skip batch keeps their current bindings. Finished sets are kept, even if you cancel a later one.";
            bindBatch.Text = "Bind " + wizard.Batch.Name.ToLowerInvariant(); bindBatch.Focus();
            return;
        }
        var action = wizard.Action!; var count = wizard.Batch.Actions.Length;
        heading.Text = (buttonOnly ? "Recentre" : action) + (count > 1 ? $"  ({wizard.Step + 1}/{count})" : "");
        var keyboard = source.SelectedIndex == 1;
        filter.Enabled = allDevices.Enabled = !keyboard;
        devices.Enabled = !keyboard && !allDevices.Checked;
        instruction.Text = keyboard ? "Press and release a key. Escape can be bound too; use Cancel to leave."
            : buttonOnly ? "Release buttons and hats, wait a moment, then press and release the button or hat direction that should recentre the view."
            : action.EndsWith(" Gear", StringComparison.Ordinal)
                ? "Leave the shifter in neutral, select this gear, then return to neutral. Skip gears your shifter does not have."
                : "Centre the steering and release the pedals. Keep still for a moment, then move the input you want and return it to rest.";
        status.Text = keyboard ? "Ready" : "Waiting for stable rest…";
    }

    private void Next(DrivingBinding? binding)
    {
        wizard.Record(binding);
        if (wizard.Done) End(); else BeginStep();
    }

    private void End()
    {
        wizard.Finish();
        DialogResult = wizard.FinishedBatches > 0 ? DialogResult.OK : DialogResult.Cancel;
        Close();
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (source.SelectedIndex != 1 || wizard.Action is not { } action) return base.ProcessCmdKey(ref message, keyData);
        if (held != Keys.None) return true;
        var key = keyData & Keys.KeyCode;
        if (key == Keys.Tab) return base.ProcessCmdKey(ref message, keyData);
        if (ControllerCodes.KeyFromMessage(key, message.LParam) is not { } dik) { status.Text = "rFactor cannot use that key. Try another."; return true; }
        held = key switch { Keys.ShiftKey => (dik == 0x36 ? Keys.RShiftKey : Keys.LShiftKey), Keys.ControlKey => (dik == 0x9D ? Keys.RControlKey : Keys.LControlKey), Keys.Menu => (dik == 0xB8 ? Keys.RMenu : Keys.LMenu), _ => key };
        releaseAt = -1;
        pendingKey = DrivingBinding.ForKey(action, dik);
        status.Text = DrivingControls.Describe(pendingKey) + " — release to continue.";
        return true;
    }

    private void Poll()
    {
        if (!ContainsFocus || wizard.Action is not { } action) return;
        var now = Environment.TickCount64;
        if (source.SelectedIndex == 1)
        {
            if (held == Keys.None) return;
            if (GetAsyncKeyState((int)held) < 0) { releaseAt = -1; return; }
            if (releaseAt < 0) releaseAt = now;
            if (now - releaseAt >= 160) Next(pendingKey);
            return;
        }
        if (input is null || input.Devices.Count == 0) { status.Text = "Connect a controller and press Refresh, or choose Keyboard."; return; }
        var selected = allDevices.Checked ? null : devices.SelectedItem as DrivingInput.Device;
        if (!allDevices.Checked && selected is null) { status.Text = "Choose a controller, or detect from all of them."; return; }
        int ready = 0, axesReady = 0, connected = 0;
        foreach (var device in input.Devices)
        {
            if (selected is not null && selected.Id != device.Id) continue;
            if (!captures.TryGetValue(device.Id, out var capture))
                captures[device.Id] = capture = new(device, action) { AxesOnly = filter.SelectedIndex == 1, ButtonsOnly = filter.SelectedIndex == 2 };
            var sample = input.Read(device); capture.Update(sample, now);
            if (sample.Connected != 0) ++connected;
            if (ReferenceEquals(active, capture) && sample.Connected == 0) { BeginStep(); status.Text = "The controller was disconnected. Reconnect it and press Refresh."; return; }
            if (capture.Ready) ++ready;
            if (capture.AxesReady) ++axesReady;
        }
        active = DrivingCapture.ChooseActive(captures.Values, active);
        if (active is not null)
        {
            status.Text = DrivingControls.Describe(active.Detected) + " — release or return to rest.";
            if (active.Completed is not null) Next(active.Completed);
        }
        else status.Text = ready > 0 ? filter.SelectedIndex == 0 && axesReady == 0 ? "Buttons and hats ready — keep the axes still a moment." : "Ready — move an axis or press a button."
            : connected > 0 ? "Waiting for stable rest…" : "No controller answers. Reconnect it and press Refresh.";
    }

    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); BeginStep(); }
    protected override void Dispose(bool disposing) { if (disposing) { timer.Dispose(); input?.Dispose(); } base.Dispose(disposing); }
}
