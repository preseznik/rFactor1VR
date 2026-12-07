namespace RFactor1VR;

internal sealed partial class MainForm
{
    private readonly ComboBox chaseMouseMode = Combo("ChaseMouseMode");
    private readonly NumericUpDown chaseMouseSensitivity = Number("ChaseMouseSensitivity", ChaseCameraSettings.MinSensitivity, ChaseCameraSettings.MaxSensitivity);
    private readonly NumericUpDown chaseStickSensitivity = Number("ChaseStickSensitivity", ChaseCameraSettings.MinSensitivity, ChaseCameraSettings.MaxSensitivity);
    private readonly CheckBox chaseInvertVertical = Check("ChaseInvertVertical", "Invert vertical for mouse and right stick");
    private readonly CheckBox chaseHorizontalOnly = Check("ChaseHorizontalOnly", "Horizontal orbit only");
    private readonly NumericUpDown chaseMaxDistance = Number("ChaseMaxDistance", 0, ChaseCameraSettings.MaxDistanceLimit);

    private void BuildChaseCameraControls(Control page)
    {
        Section(page, "Chase camera");
        chaseMouseMode.Items.AddRange([new Option("right", "Hold right mouse button"), new Option("left", "Hold left mouse button"), new Option("always", "Always on")]);
        Field(page, "Mouse look", chaseMouseMode);
        Field(page, "Mouse sensitivity (%)", chaseMouseSensitivity);
        Field(page, "Right-stick sensitivity (%)", chaseStickSensitivity);
        Field(page, "Maximum zoom out (m)", chaseMaxDistance);
        page.Controls.Add(Hint("Use 0 for the car’s built-in zoom limit. Changes apply on the next launch in desktop or VR."));
        page.Controls.Add(chaseInvertVertical);
        page.Controls.Add(chaseHorizontalOnly);
        chaseHorizontalOnly.CheckedChanged += (_, _) => chaseInvertVertical.Enabled = !chaseHorizontalOnly.Checked;
    }

    private void LoadChaseCameraControls()
    {
        var camera = (choices.ChaseCamera ?? new ChaseCameraSettings()).Normalized();
        SelectValue(chaseMouseMode, camera.MouseMode);
        chaseMouseSensitivity.Value = camera.MouseSensitivity;
        chaseStickSensitivity.Value = camera.StickSensitivity;
        chaseInvertVertical.Checked = camera.InvertVertical;
        chaseHorizontalOnly.Checked = camera.HorizontalOnly;
        chaseMaxDistance.Value = camera.MaxDistance;
    }

    private ChaseCameraSettings ChaseCameraChoice => new(Selected(chaseMouseMode) ?? "right", (int)chaseMouseSensitivity.Value,
        (int)chaseStickSensitivity.Value, chaseInvertVertical.Checked, chaseHorizontalOnly.Checked, (int)chaseMaxDistance.Value);
}
