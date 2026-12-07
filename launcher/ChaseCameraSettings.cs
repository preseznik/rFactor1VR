using System.Globalization;

namespace RFactor1VR;

internal sealed record ChaseCameraSettings(
    string MouseMode = "right", int MouseSensitivity = 100, int StickSensitivity = 100,
    bool InvertVertical = false, bool HorizontalOnly = false, int MaxDistance = 0)
{
    public const int MinSensitivity = 25, MaxSensitivity = 300, MaxDistanceLimit = 100;

    public ChaseCameraSettings Normalized() => this with
    {
        MouseMode = MouseMode is "left" or "always" ? MouseMode : "right",
        MouseSensitivity = Math.Clamp(MouseSensitivity, MinSensitivity, MaxSensitivity),
        StickSensitivity = Math.Clamp(StickSensitivity, MinSensitivity, MaxSensitivity),
        MaxDistance = Math.Clamp(MaxDistance, 0, MaxDistanceLimit),
    };

    public void AddTo(Dictionary<string, string> environment)
    {
        var settings = Normalized();
        environment["RF1VR_CHASE_MOUSE"] = settings.MouseMode switch { "left" => "1", "always" => "2", _ => "0" };
        environment["RF1VR_CHASE_MOUSE_SENS"] = settings.MouseSensitivity.ToString(CultureInfo.InvariantCulture);
        environment["RF1VR_CHASE_STICK_SENS"] = settings.StickSensitivity.ToString(CultureInfo.InvariantCulture);
        environment["RF1VR_CHASE_INVERT_Y"] = settings.InvertVertical ? "1" : "0";
        environment["RF1VR_CHASE_HORIZONTAL"] = settings.HorizontalOnly ? "1" : "0";
        environment["RF1VR_CHASE_MAX_M"] = settings.MaxDistance.ToString(CultureInfo.InvariantCulture);
    }
}
