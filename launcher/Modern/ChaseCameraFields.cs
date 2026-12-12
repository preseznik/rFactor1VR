namespace RFactor1VR.Modern;

// The two engines keep their own values but expose the same camera adjustments.
internal sealed class ChaseCameraFields(string prefix = "")
{
    private readonly NumberBox mouse = Ui.Number(prefix + "ChaseMouseSensitivity", ChaseCameraSettings.MinSensitivity, ChaseCameraSettings.MaxSensitivity);
    private readonly NumberBox stick = Ui.Number(prefix + "ChaseStickSensitivity", ChaseCameraSettings.MinSensitivity, ChaseCameraSettings.MaxSensitivity);
    private readonly NumberBox distance = Ui.Number(prefix + "ChaseMaxDistance", 0, ChaseCameraSettings.MaxDistanceLimit);
    private readonly Tick invert = Ui.Check(prefix + "ChaseInvertVertical", "Invert vertical for mouse and right stick");
    private readonly Tick horizontal = Ui.Check(prefix + "ChaseHorizontalOnly", "Horizontal orbit only");

    internal void AddTo(PageStack page)
    {
        page.Add(Ui.Hint("Use Driving Cameras to cycle to Swingman, or press Page Up with the default bindings. Hold the right mouse button to orbit or scroll to zoom. Release it to show the pointer."));
        page.Add(new FieldRow("Mouse sensitivity (%)", mouse));
        page.Add(new FieldRow("Right-stick sensitivity (%)", stick));
        page.Add(new FieldRow("Maximum zoom out (m)", distance));
        page.Add(Ui.Hint("Use 0 for the car’s built-in zoom limit. Changes apply on the next launch in desktop or VR."));
        page.Add(invert);
        page.Add(horizontal);
        horizontal.CheckedChanged += (_, _) => invert.IsEnabled = !horizontal.Checked;
    }

    internal void Load(ChaseCameraSettings? saved)
    {
        var camera = (saved ?? new ChaseCameraSettings()).Normalized();
        mouse.Value = camera.MouseSensitivity;
        stick.Value = camera.StickSensitivity;
        invert.Checked = camera.InvertVertical;
        horizontal.Checked = camera.HorizontalOnly;
        invert.IsEnabled = !camera.HorizontalOnly;
        distance.Value = camera.MaxDistance;
    }

    internal ChaseCameraSettings Value => new(mouse.Value, stick.Value, invert.Checked, horizontal.Checked, distance.Value);
}
