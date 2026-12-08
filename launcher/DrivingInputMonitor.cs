// Controls -> Live input…: what each controller sends, named as rFactor names it (JOY1 X+, JOY2 B5),
// and a force-feedback test (a rumble on an Xbox controller). After GRIDAUTOSPORTVR/launcher/DrivingInputMonitor.cs.
using System.Globalization;

namespace RFactor1VR;

internal sealed class DrivingInputMonitor : LauncherForm
{
    private readonly ComboBox devices = new() { Name = "MonitorDevice", DropDownStyle = ComboBoxStyle.DropDownList, Width = 520 };
    private readonly ProgressBar[] bars = new ProgressBar[8];
    private readonly Label[] values = new Label[8];
    private readonly Label buttons = new() { Name = "MonitorButtons", AutoSize = true, MaximumSize = new(620, 0), UseMnemonic = false };
    private readonly Label hats = new() { Name = "MonitorHats", AutoSize = true, UseMnemonic = false };
    private readonly Label last = new() { Name = "MonitorLast", AutoSize = true, Font = new Font("Segoe UI", 12, FontStyle.Bold), UseMnemonic = false };
    private readonly Label status = new() { Name = "MonitorStatus", AutoSize = true, MaximumSize = new(620, 0), Tag = "hint", UseMnemonic = false };
    private readonly Button feedback = new() { Name = "MonitorFeedback", Text = "Test force feedback", AutoSize = true };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 40 };
    private DrivingInput? input;
    private DrivingInput.Sample previous = DrivingInput.Sample.Empty();
    private long feedbackUntil;

    public DrivingInputMonitor()
    {
        Text = Branding.Title + " — Live input"; ClientSize = new(680, 560); MinimumSize = new(600, 520);
        StartPosition = FormStartPosition.CenterParent; AutoScaleMode = AutoScaleMode.Dpi;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(20), ColumnCount = 3, AutoScroll = true };
        layout.ColumnStyles.Add(new(SizeType.AutoSize)); layout.ColumnStyles.Add(new(SizeType.Percent, 100)); layout.ColumnStyles.Add(new(SizeType.AutoSize));
        var refresh = new Button { Text = "Refresh", AutoSize = true };
        layout.Controls.Add(new Label { Text = "Controller", AutoSize = true, Anchor = AnchorStyles.Left }); layout.Controls.Add(devices); layout.Controls.Add(refresh);
        var help = new Label
        {
            Text = "rFactor numbers controllers JOY1 to JOY6 in this order. Move an input to see its rFactor name; the launcher binds by controller name, so the numbers may change without harm.",
            AutoSize = true, MaximumSize = new(620, 0), Tag = "hint", Margin = new(3, 6, 3, 10),
        };
        layout.Controls.Add(help); layout.SetColumnSpan(help, 3);
        for (var i = 0; i < 8; ++i)
        {
            bars[i] = new ProgressBar { Minimum = 0, Maximum = 1000, Dock = DockStyle.Fill, Height = 18, Margin = new(3, 5, 3, 5) };
            values[i] = new Label { AutoSize = true, MinimumSize = new(60, 0), Anchor = AnchorStyles.Left };
            layout.Controls.Add(new Label { Text = ControllerCodes.Axes[i].StartsWith('S') ? "Slider " + (ControllerCodes.Axes[i][1] - '0' + 1) : ControllerCodes.Axes[i] + " axis", AutoSize = true, Anchor = AnchorStyles.Left });
            layout.Controls.Add(bars[i]); layout.Controls.Add(values[i]);
        }
        void Wide(Control control) { layout.Controls.Add(control); layout.SetColumnSpan(control, 3); }
        Wide(hats); Wide(buttons); Wide(last); Wide(feedback); Wide(status);
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        CancelButton = close; Wide(close);
        Controls.Add(layout);
        refresh.Click += (_, _) => Open();
        devices.SelectedIndexChanged += (_, _) =>
        {
            previous = DrivingInput.Sample.Empty(); last.Text = "";
            feedback.Text = devices.SelectedItem is DrivingInput.Device { Xbox: true } ? "Test rumble" : "Test force feedback";
        };
        feedback.Click += (_, _) => TestFeedback();
        timer.Tick += (_, _) => Poll();
        Shown += (_, _) => Open();
    }

    private void Open()
    {
        timer.Stop(); input?.Dispose(); input = null; devices.Items.Clear(); status.Text = "";
        try
        {
            input = new DrivingInput(Handle);
            foreach (var device in input.Devices) devices.Items.Add(device);
            if (devices.Items.Count > 0) devices.SelectedIndex = 0;
            else status.Text = "No controller is connected. Connect one and press Refresh.";
            if (input.Devices.Count > ControllerCodes.MaxJoysticks) status.Text = $"rFactor reads only the first {ControllerCodes.MaxJoysticks} controllers in this list.";
        }
        catch (Exception error) when (error is IOException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException) { status.Text = error.Message; }
        timer.Start();
    }

    private void Poll()
    {
        if (input is null || devices.SelectedItem is not DrivingInput.Device device) return;
        if (feedbackUntil != 0 && Environment.TickCount64 > feedbackUntil) { input.Feedback(device, 0); feedbackUntil = 0; }
        var sample = input.Read(device);
        if (sample.Connected == 0) { status.Text = $"{device.Name} does not answer (unplugged, or another program holds it)."; return; }
        for (var i = 0; i < 8; ++i)
        {
            var present = (sample.Axes & (1u << i)) != 0;
            bars[i].Enabled = present;
            bars[i].Value = present ? (int)Math.Round((Math.Clamp(sample.Values[i], -1, 1) + 1) * 500) : 0;
            values[i].Text = present ? sample.Values[i].ToString("+0.00;−0.00", CultureInfo.InvariantCulture) : "—";
        }
        var pressed = Enumerable.Range(0, 128).Where(b => sample.Buttons[b] != 0).Select(b => "B" + (b + 1)).ToList();
        buttons.Text = "Buttons: " + (pressed.Count == 0 ? "none pressed" : string.Join(" ", pressed));
        hats.Text = "Hats: " + string.Join("   ", Enumerable.Range(0, 4).Select(h => $"{h + 1} {HatText(sample.Pov[h])}"));
        // The newest gesture, named as rFactor names it.
        if (previous.Connected != 0 && DrivingInput.Detect("Shift Up", device, previous, sample) is { } detected)
            last.Text = $"rFactor sees: JOY{device.Joy} {ControllerCodes.InputLabel(detected.Input)}" + (device.Joy > ControllerCodes.MaxJoysticks ? " (beyond JOY6: not read by rFactor)" : "");
        previous = sample.Copy();
        for (var i = 0; i < 8; ++i) previous.Values[i] = sample.Values[i];
    }

    private static string HatText(uint value) => DrivingInput.PovNeutral(value) ? "centred" : (value / 100).ToString(CultureInfo.InvariantCulture) + "°";

    private void TestFeedback()
    {
        if (input is null || devices.SelectedItem is not DrivingInput.Device device) return;
        var games = System.Diagnostics.Process.GetProcessesByName("rFactor");
        var running = games.Length > 0;
        foreach (var game in games) game.Dispose();
        if (running && !device.Xbox) { status.Text = "Close rFactor first: the test takes the wheel for a second."; return; }
        var result = input.Feedback(device, 1000);
        status.Text = DrivingInput.FeedbackMessage(device, result, input.FeedbackError(), input.FeedbackShapeResults());
        if (result is 1 or 2) feedbackUntil = Environment.TickCount64 + 1200; // 2: rumbling every controller of that model
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            if (input is not null && devices.SelectedItem is DrivingInput.Device device && feedbackUntil != 0) input.Feedback(device, 0);
            input?.Dispose();
        }
        base.Dispose(disposing);
    }
}
