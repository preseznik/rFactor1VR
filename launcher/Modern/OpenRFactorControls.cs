namespace RFactor1VR.Modern;

using System.Windows.Controls;
using Forms = System.Windows.Forms;

internal sealed partial class OpenRFactorPages
{
    private readonly Tick comfort = Ui.Check("OpenVrComfort", "Turn off head movement, look-ahead and vibration (recommended)");
    private readonly Tick mirrorEye = Ui.Check("OpenMirrorEye", "Show the left eye in the game window");
    private readonly Tick useSteering = Ui.Check("OpenUseSteering", "Use these steering and force-feedback settings");
    private readonly PageStack steeringRows = new();
    private readonly NumberBox physical = Ui.Number("OpenPhysicalWheelRange", 90, 1800);
    private readonly NumberBox fullLock = Ui.Number("OpenWheelRange", 90, 1800);
    private readonly NumberBox sensitivity = Ui.Number("OpenSpeedSensitive", 0, 100);
    private readonly ComboBox feedbackType = Ui.Combo("OpenFeedbackType"), feedbackLevel = Ui.Combo("OpenFeedbackLevel");
    private readonly NumberBox gain = Ui.Number("OpenFeedbackGain", 0, 100);
    private readonly Tick reverse = Ui.Check("OpenFeedbackReversed", "Reverse force feedback");
    private readonly NumberBox rumble = Ui.Number("OpenPadRumble", 0, 400), engineRumble = Ui.Number("OpenPadEngine", 0, 100),
        brakeRumble = Ui.Number("OpenPadBraking", 0, 100);
    private readonly TextBlock buttonLabel = Ui.TextLabel("");
    private readonly PageStack recentreRows = new();
    private DrivingBinding? recenterButton;

    private void AddRecenter(PageStack page, Forms.IWin32Window owner)
    {
        page.Add(new SectionHeading("Recentre in VR"));
        page.Add(recentreRows);
        var none = Ui.Button("No shortcut", "OpenRecenterNone");
        none.Click += (_, _) => recenter.SetShortcut(0, 0);
        Add(recentreRows, "Keyboard", Ui.Row(recenter, none));
        var bind = Ui.Button("Bind…", "OpenRecenterBind");
        var clear = Ui.Button("Clear", "OpenRecenterClear");
        Add(recentreRows, "Controller button", Ui.Row(buttonLabel, bind, clear));
        bind.Click += (_, _) => {
            using var dialog = new DrivingBindingForm("Pause", false, buttonOnly: true);
            if (dialog.ShowDialog(owner) == Forms.DialogResult.OK && dialog.Bindings.Count > 0)
                SetButton(dialog.Bindings[0] with { Action = "Pause" });
        };
        clear.Click += (_, _) => SetButton(null);
    }

    private void SetButton(DrivingBinding? binding)
    {
        recenterButton = binding;
        buttonLabel.Text = binding == null ? "None" : DrivingControls.Describe(binding);
    }

    private void AddSteering(PageStack page)
    {
        page.Add(new SectionHeading("Steering and force feedback"));
        page.Add(steeringRows);
        steeringRows.Add(useSteering);
        var overrides = new PageStack();
        steeringRows.Add(overrides);
        useSteering.CheckedChanged += (_, _) => overrides.IsEnabled = useSteering.Checked;
        overrides.IsEnabled = false;
        Add(overrides, "Physical wheel range (°)", physical);
        Add(overrides, "Steering range at full lock (°)", fullLock);
        Add(overrides, "Speed-sensitive steering (%)", sensitivity);
        feedbackType.ItemsSource = DrivingControls.FeedbackTypes;
        feedbackLevel.ItemsSource = DrivingControls.FeedbackLevels;
        Add(overrides, "Force feedback device", feedbackType);
        Add(overrides, "Force feedback effects", feedbackLevel);
        Add(overrides, "Force feedback strength (%)", gain);
        overrides.Add(reverse);
        steeringRows.Add(Ui.Hint("Steering overrides apply to the session copy of the active or mirrored controller profile."));
        Add(steeringRows, "Xbox controller rumble (%)", rumble);
        Add(steeringRows, "Engine rumble (%)", engineRumble);
        Add(steeringRows, "Braking rumble (%)", brakeRumble);
        steeringRows.Add(Ui.Hint("100% keeps the game's effect strength. Xbox rumble uses native XInput pads. Mirroring uses DirectInput."));
    }

    private void LoadOpenControls(Choices defaults)
    {
        comfort.Checked = selection.Comfort ?? defaults.VrComfort;
        mirrorEye.Checked = selection.MirrorLeftEye ?? defaults.DesktopMirror;
        SetButton(selection.RecenterKey == null ? defaults.RecenterButton : selection.RecenterButton);
        var s = selection.Steering ?? DrivingControls.Load().Steering;
        useSteering.Checked = selection.UseSteering;
        physical.Value = Math.Clamp(s.PhysicalWheelRange ?? 270, 90, 1800);
        fullLock.Value = Math.Clamp(s.WheelRange ?? 270, 90, 1800);
        sensitivity.Value = (int)Math.Clamp(Math.Round((s.SpeedSensitive ?? 0) * 100), 0, 100);
        feedbackType.SelectedIndex = Math.Clamp(s.FeedbackType ?? 1, 0, feedbackType.Items.Count - 1);
        feedbackLevel.SelectedIndex = Math.Clamp(s.FeedbackLevel ?? 4, 0, feedbackLevel.Items.Count - 1);
        gain.Value = (int)Math.Clamp(Math.Round((s.FeedbackGain ?? 1) * 100), 0, 100);
        reverse.Checked = s.FeedbackReversed ?? false;
        rumble.Value = Math.Clamp(selection.PadRumble ?? 100, 0, 400);
        engineRumble.Value = Math.Clamp(selection.PadEngine ?? 100, 0, 100);
        brakeRumble.Value = Math.Clamp(selection.PadBraking ?? 100, 0, 100);
    }

    private SteeringSettings SteeringChoice() => new()
    {
        PhysicalWheelRange = physical.Value, WheelRange = fullLock.Value, SpeedSensitive = sensitivity.Value / 100m,
        FeedbackType = feedbackType.SelectedIndex, FeedbackLevel = feedbackLevel.SelectedIndex,
        FeedbackGain = gain.Value / 100m, FeedbackReversed = reverse.Checked
    };
}
