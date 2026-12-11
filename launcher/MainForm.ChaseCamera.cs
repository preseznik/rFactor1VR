namespace RFactor1VR;

internal sealed partial class MainForm
{
    private readonly NumericUpDown chaseMouseSensitivity = Number("ChaseMouseSensitivity", ChaseCameraSettings.MinSensitivity, ChaseCameraSettings.MaxSensitivity);
    private readonly NumericUpDown chaseStickSensitivity = Number("ChaseStickSensitivity", ChaseCameraSettings.MinSensitivity, ChaseCameraSettings.MaxSensitivity);
    private readonly CheckBox chaseInvertVertical = Check("ChaseInvertVertical", "Invert vertical for mouse and right stick");
    private readonly CheckBox chaseHorizontalOnly = Check("ChaseHorizontalOnly", "Horizontal orbit only");
    private readonly NumericUpDown chaseMaxDistance = Number("ChaseMaxDistance", 0, ChaseCameraSettings.MaxDistanceLimit);

    private void BuildChaseCameraControls(Control page)
    {
        Section(page, "Chase camera");
        page.Controls.Add(Hint("Hold the right mouse button to orbit or scroll to zoom. Release it to show the pointer."));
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
        chaseMouseSensitivity.Value = camera.MouseSensitivity;
        chaseStickSensitivity.Value = camera.StickSensitivity;
        chaseInvertVertical.Checked = camera.InvertVertical;
        chaseHorizontalOnly.Checked = camera.HorizontalOnly;
        chaseMaxDistance.Value = camera.MaxDistance;
    }

    private ChaseCameraSettings ChaseCameraChoice => new((int)chaseMouseSensitivity.Value,
        (int)chaseStickSensitivity.Value, chaseInvertVertical.Checked, chaseHorizontalOnly.Checked, (int)chaseMaxDistance.Value);
}
