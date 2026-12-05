using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace RFactor1VR;

// rFactor's binding codes (Controller.ini, [ Input ]): Control - <action>="(device, code)".
//   Device 0, the keyboard: code = the DirectInput key code (DIK_*, e.g. 30 = A, 200 = Up).
//     (0, 89) is "-EMPTY-", an unbound action (89 = DIK_NUMPADEQUALS, so that key cannot be bound).
//   Device 1, the controllers: code = an index into the game's input-name table (Steam 1.255,
//     char[9] names at 0x8526E0: "JOY1 X+" ...), 577 entries. Its order grew over the game's
//     versions (JOY1 had 17 buttons at first, JOY4-6 came last), so it is rebuilt here from its
//     runs. The game's table names codes 182 and 188 "JOY2 B22" / "JOY2 B28" (copies of 166 and
//     172); their place in the run says they are JOY3's B22 and B28, which is how they are read.
// Inputs of a controller: axis halves X+ X- Y+ Y- Z+ Z- RX+ ... RZ-, sliders S0+ S0- S1+ S1-,
// hat directions P0U P0R P0D P0L ... P3L, buttons B1-B64. JOY1-JOY6 follow DirectInput's order of
// attached game controllers (input/driving_input.cpp lists them the same way).
internal static partial class ControllerCodes
{
    public const int KeyboardDevice = 0, JoystickDevice = 1, EmptyKey = 89, MaxJoysticks = 6, MaxButtons = 64;
    public static readonly string[] Axes = ["X", "Y", "Z", "RX", "RY", "RZ", "S0", "S1"];
    private static readonly string[] HatDirections = ["U", "R", "D", "L"];
    private static readonly (int Joy, string Input)[] Table = Build();
    private static readonly Dictionary<(int, string), int> Codes = Table.Select((entry, code) => (entry, code)).Skip(1)
        .ToDictionary(p => (p.entry.Joy, p.entry.Input), p => p.code);

    public static int Count => Table.Length;

    private static (int, string)[] Build()
    {
        var table = new List<(int, string)> { (0, "") };
        void AxisHalves(int joy) { foreach (var axis in Axes[..6]) { table.Add((joy, axis + "+")); table.Add((joy, axis + "-")); } }
        void Sliders(int joy) { foreach (var slider in Axes[6..]) { table.Add((joy, slider + "+")); table.Add((joy, slider + "-")); } }
        void Hats(int joy) { for (var hat = 0; hat < 4; ++hat) foreach (var direction in HatDirections) table.Add((joy, $"P{hat}{direction}")); }
        void Buttons(int joy, int first, int last) { for (var button = first; button <= last; ++button) table.Add((joy, "B" + button)); }
        AxisHalves(1); Buttons(1, 1, 17);
        AxisHalves(2); Buttons(2, 1, 16);
        Buttons(1, 18, 29); Hats(1); Hats(2); Sliders(1); Sliders(2);
        AxisHalves(3); Buttons(3, 1, 16); Hats(3); Sliders(3);
        Buttons(1, 30, 32); Buttons(2, 17, 32); Buttons(3, 17, 32);
        Buttons(1, 33, 64); Buttons(2, 33, 64); Buttons(3, 33, 64);
        for (var joy = 4; joy <= MaxJoysticks; ++joy) { AxisHalves(joy); Sliders(joy); Hats(joy); Buttons(joy, 1, 64); }
        return [.. table];
    }

    // ---- controller inputs ----
    public static int? JoystickCode(int joy, string input) => Codes.TryGetValue((joy, input), out var code) ? code : null;
    public static (int Joy, string Input)? Joystick(int code) => code > 0 && code < Table.Length ? Table[code] : null;
    public static string JoystickName(int code) => Joystick(code) is { } entry ? $"JOY{entry.Joy} {entry.Input}" : "-EMPTY-";

    [GeneratedRegex(@"\A(?:(?:X|Y|Z|RX|RY|RZ|S0|S1)[+-]|P[0-3][URDL]|B(?:[1-9]|[1-5][0-9]|6[0-4]))\z")]
    private static partial Regex InputPattern();
    public static bool ValidInput(string? input) => input is not null && InputPattern().IsMatch(input);
    public static bool IsAxis(string input) => input.Length > 1 && input[^1] is '+' or '-';
    public static bool IsHat(string input) => input.StartsWith('P');
    public static int AxisIndex(string input) => IsAxis(input) ? Array.IndexOf(Axes, input[..^1]) : -1;
    public static string AxisInput(int axis, bool negative) => Axes[axis] + (negative ? "-" : "+");
    public static string ButtonInput(int index) => "B" + (index + 1);            // DIJOYSTATE2 button (0-based)
    public static string HatInput(int hat, int direction) => $"P{hat}{HatDirections[direction]}"; // direction 0 up, 1 right, 2 down, 3 left

    public static string InputLabel(string input)
    {
        if (IsAxis(input))
        {
            var axis = input[..^1];
            var sign = input[^1] == '+' ? "+" : "−";
            return axis.StartsWith('S') ? $"Slider {axis[1] - '0' + 1} {sign}" : $"{axis} axis {sign}";
        }
        if (IsHat(input)) return $"Hat {input[1] - '0' + 1} " + (input[2] switch { 'U' => "up", 'R' => "right", 'D' => "down", _ => "left" });
        return "Button " + input[1..];
    }

    // ---- "(device, code)" values ----
    [GeneratedRegex(@"\A\(\s*(?<device>\d{1,3})\s*,\s*(?<code>\d{1,4})\s*\)\z")]
    private static partial Regex ValuePattern();
    public static (int Device, int Code)? Parse(string? value)
    {
        var match = value is null ? Match.Empty : ValuePattern().Match(value.Trim());
        if (!match.Success) return null;
        return (int.Parse(match.Groups["device"].Value, CultureInfo.InvariantCulture), int.Parse(match.Groups["code"].Value, CultureInfo.InvariantCulture));
    }
    public static string Format(int device, int code) => string.Create(CultureInfo.InvariantCulture, $"({device}, {code})");
    public static bool IsEmpty((int Device, int Code) value) => value is (KeyboardDevice, EmptyKey) || value.Device == JoystickDevice && value.Code == 0;

    // What a stored value means, for the binding list.
    public static string Describe((int Device, int Code)? value, Func<int, string?>? joystickName = null)
    {
        if (value is not { } v) return "—";
        if (IsEmpty(v)) return "Not bound";
        if (v.Device == KeyboardDevice) return "Keyboard " + KeyName(v.Code);
        if (v.Device == JoystickDevice && Joystick(v.Code) is { } entry)
            return $"JOY{entry.Joy} {InputLabel(entry.Input)}" + (joystickName?.Invoke(entry.Joy) is { } name ? $" ({name})" : "");
        return Format(v.Device, v.Code);
    }

    // ---- keyboard ----
    // DirectInput key codes are scan codes, plus 0x80 for the extended (E0) keys. Pause and Num Lock
    // swap places: Windows reports Num Lock extended and Pause plain, DirectInput the reverse.
    public static bool ValidKey(int dik) => dik is > 0 and < 256 && dik != EmptyKey && dik is not (0xDB or 0xDC or 0xDD); // not the Windows / menu keys

    public static int? KeyFromMessage(Keys key, long lParam)
    {
        if (key == Keys.Pause) return 0xC5;
        if (key == Keys.NumLock) return 0x45;
        var scan = (int)((lParam >> 16) & 0xFF);
        var extended = ((lParam >> 24) & 1) != 0;
        if (scan == 0) scan = (int)MapVirtualKeyW((uint)key, 0); // MAPVK_VK_TO_VSC
        var dik = scan | (extended ? 0x80 : 0);
        return ValidKey(dik) ? dik : null;
    }

    public static int? KeyFromVirtualKey(int vk)
    {
        if (vk == (int)Keys.Pause) return 0xC5;
        if (vk == (int)Keys.NumLock) return 0x45;
        if (vk == (int)Keys.PrintScreen) return 0xB7;
        // MapVirtualKey does not mark the extended keys (it maps Delete like Num . and Up like Num 8),
        // so they are listed: Page Up/Down, End, Home, the arrows, Insert, Delete, Num /, right Ctrl and Alt.
        var extended = vk is >= 0x21 and <= 0x28 or 0x2D or 0x2E or 0x6F or 0xA3 or 0xA5;
        var scan = MapVirtualKeyW((uint)vk, 0); // MAPVK_VK_TO_VSC
        if (scan is 0 or > 0x7F) return null;
        var dik = (int)scan | (extended ? 0x80 : 0);
        return ValidKey(dik) ? dik : null;
    }

    public static string KeyName(int dik)
    {
        if (dik == 0xC5) return "Pause";
        if (dik == 0x45) return "Num Lock";
        var text = new StringBuilder(64);
        var lParam = ((dik & 0x7F) << 16) | ((dik & 0x80) != 0 ? 1 << 24 : 0);
        var length = GetKeyNameTextW(lParam, text, text.Capacity);
        return length > 0 ? text.ToString(0, length) : "key " + dik.ToString(CultureInfo.InvariantCulture);
    }

    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint mapType);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetKeyNameTextW(int lParam, StringBuilder text, int size);
}
