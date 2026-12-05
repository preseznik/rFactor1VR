// The in-game seat and HUD panel (src/seat_panel.cpp, after GRIDAUTOSPORTVR's): its controls, set on
// the Controls tab (In-game seat and HUD panel), and what the session does with what you save in it.
//
// Controls: one row per action, with a keyboard key (PanelKeys), an Xbox controller button (PanelPad)
// and a wheel or other controller button (PanelWheel). All three work at once. The renderer reads the
// keyboard and the Xbox controllers itself (RF1VR_PANEL_KEYS, RF1VR_PANEL_PAD); the session supervisor
// watches the wheel buttons and writes the actions they hold to the session folder (panel-wheel.state,
// RF1VR_PANEL_WHEEL=1), as it does for the recentre button.
//
// Saving: the renderer writes seat-panel.txt to the session folder; the supervisor puts its values into
// the launcher's presets (SeatPanelSave), where the launch's values came from: the car's preset when it
// has its own seat (or HUD) values, otherwise the mod's.
using System.Globalization;
using System.Text.Json;

namespace RFactor1VR;

internal static class PanelControls
{
    // src/seat_panel.h Action order.
    public static readonly string[] Actions =
    [
        "Open / save and close", "Up", "Down", "Back / closer", "Forward / further", "Sideways left", "Sideways right",
        "HUD narrower", "HUD wider", "Seat / HUD page", "Save and close", "Cancel", "Reset this page",
    ];
    public const int Count = 13, Save = 10, Cancel = 11, Reset = 12;
    // The keyboard's own keys for save, cancel and reset (not rebindable).
    public static readonly string[] FixedKeys = ["Enter", "Esc", "Backspace"];
}

// The panel's keyboard keys (Windows virtual-key codes), one per action up to the page key: open /
// close, up, down, back, forward, left, right, narrower, wider, page. The first five are always bound;
// the others may be none (0). Shift turns back / forward into left / right; Enter, Esc and Backspace
// are the panel's own save, cancel and reset. As GRIDAUTOSPORTVR's SeatKeys.
internal static class PanelKeys
{
    public const string Default = "9,38,40,37,39,0,0,189,187,72"; // Tab, the arrows, none, none, -, +, H.
    public const int Count = 10, Required = 5;
    public static string[] Actions => PanelControls.Actions[..Count];
    private static readonly int[] Reserved = [(int)Keys.Return, (int)Keys.Escape, (int)Keys.Back, (int)Keys.ShiftKey,
        (int)Keys.ControlKey, (int)Keys.Menu, (int)Keys.LWin, (int)Keys.RWin, (int)Keys.LShiftKey, (int)Keys.RShiftKey];

    public static int[] Parse(string value)
    {
        var parts = value.Split(',');
        if (parts.Length != Count) throw new FormatException("The seat panel needs ten keys.");
        var keys = parts.Select(p => int.Parse(p, NumberStyles.None, CultureInfo.InvariantCulture)).ToArray();
        if (!Valid(keys)) throw new FormatException("Unsupported seat panel keys.");
        return keys;
    }
    public static bool TryParse(string value, out int[] keys)
    {
        try { keys = Parse(value); return true; }
        catch (Exception error) when (error is FormatException or OverflowException) { keys = []; return false; }
    }
    public static bool Valid(int[] keys) => keys.Length == Count && keys.Select((k, i) => k == 0 ? i >= Required : ValidKey(k)).All(ok => ok) &&
        keys.Where(k => k != 0).Distinct().Count() == keys.Count(k => k != 0);
    // The recentre shortcut's keys, and the punctuation keys (- and + among them; 186-192, 219-222).
    public static bool ValidKey(int key) => (RecenterShortcut.ValidKey(key) || key is >= 186 and <= 192 or >= 219 and <= 222 || key == (int)Keys.Tab) &&
        !Reserved.Contains(key);
    public static string Format(int[] keys) => string.Join(',', keys.Select(k => k.ToString(CultureInfo.InvariantCulture)));
    public static string Label(int key) => key switch
    {
        0 => "None", (int)Keys.Prior => "Page Up", (int)Keys.Next => "Page Down", (int)Keys.Up => "Up arrow", (int)Keys.Down => "Down arrow",
        (int)Keys.Left => "Left arrow", (int)Keys.Right => "Right arrow", (int)Keys.OemMinus => "-", (int)Keys.Oemplus => "+",
        _ => ((Keys)key).ToString(),
    };

    // The profile's controls on a panel key: rFactor reads the keyboard itself, so while the panel is
    // closed it would see these keys too (the open key is kept from rFactor in the cockpit, the others
    // only while the panel is open).
    public static IReadOnlyList<string> GameConflicts(int key, IReadOnlyDictionary<string, (int Device, int Code)> profile, DrivingControls? controls) =>
        RecenterShortcut.GameConflicts(key, profile, controls);
}

// Xbox controller buttons per action, as short names (or "none"), in PanelControls.Actions order.
internal static class PanelPad
{
    public const string None = "none";
    public const string Default = "ls,up,down,left,right,lb,rb,lt,rt,x,a,b,y";
    // Name, label and the renderer's mask (XINPUT_GAMEPAD buttons; 0x10000 / 0x20000 the triggers).
    public static readonly (string Name, string Label, int Mask)[] Buttons =
    [
        (None, "None", 0), ("a", "A", 0x1000), ("b", "B", 0x2000), ("x", "X", 0x4000), ("y", "Y", 0x8000),
        ("lb", "LB", 0x100), ("rb", "RB", 0x200), ("lt", "LT", 0x10000), ("rt", "RT", 0x20000),
        ("up", "D-pad up", 0x1), ("down", "D-pad down", 0x2), ("left", "D-pad left", 0x4), ("right", "D-pad right", 0x8),
        ("view", "View", 0x20), ("menu", "Menu", 0x10), ("ls", "Left stick click", 0x40), ("rs", "Right stick click", 0x80),
    ];

    public static string[] Parse(string value)
    {
        var names = value.Split(',');
        if (names.Length != PanelControls.Count || !names.All(n => Buttons.Any(b => b.Name == n)))
            throw new FormatException("Unsupported controller buttons for the seat panel.");
        var bound = names.Where(n => n != None).ToArray();
        if (bound.Distinct().Count() != bound.Length) throw new FormatException("A controller button is used twice in the seat panel.");
        return names;
    }
    public static bool TryParse(string value, out string[] names)
    {
        try { names = Parse(value); return true; }
        catch (FormatException) { names = []; return false; }
    }
    public static string Format(IEnumerable<string> names) => string.Join(',', names);
    public static string Label(string name) => Buttons.First(b => b.Name == name).Label;
    // RF1VR_PANEL_PAD: one hex mask per action.
    public static string RendererValue(string value) =>
        string.Join(',', Parse(value).Select(n => Buttons.First(b => b.Name == n).Mask.ToString("x", CultureInfo.InvariantCulture)));
}

// Wheel (or any DirectInput controller) buttons and hat directions per action, kept in the settings as
// a JSON array of bindings or nulls; "" when none is bound.
internal static class PanelWheel
{
    internal const string StateFile = "panel-wheel.state";

    public static DrivingBinding?[] Parse(string value)
    {
        if (value.Length == 0) return new DrivingBinding?[PanelControls.Count];
        if (value.Length > 32768) throw new JsonException("The seat panel's wheel buttons exceed their size limit.");
        var bindings = JsonSerializer.Deserialize<DrivingBinding?[]>(value) ?? throw new JsonException("The seat panel's wheel buttons are empty.");
        if (bindings.Length != PanelControls.Count) throw new JsonException("The seat panel needs one wheel entry per action.");
        foreach (var binding in bindings) if (binding is not null) Validate(binding);
        return bindings;
    }
    public static bool TryParse(string value, out DrivingBinding?[] bindings)
    {
        try { bindings = Parse(value); return true; }
        catch (Exception error) when (error is JsonException or IOException) { bindings = new DrivingBinding?[PanelControls.Count]; return false; }
    }
    public static string Format(DrivingBinding?[] bindings) => bindings.All(b => b is null) ? "" : JsonSerializer.Serialize(bindings);

    public static void Validate(DrivingBinding binding)
    {
        DeviceRecenter.Validate(binding); // a controller button or hat direction, as for recentring
    }

    // The actions held now, one bit per action (the renderer's panel-wheel.state mask).
    public static int Held(DrivingBinding?[] bindings, Func<DrivingBinding, bool> down)
    {
        var mask = 0;
        for (var i = 0; i < bindings.Length; ++i) if (bindings[i] is { } binding && down(binding)) mask |= 1 << i;
        return mask;
    }

    // Polls the bound devices every 20 ms until disposed and writes "SEQUENCE MASK" to the session's
    // panel-wheel.state whenever the actions held change. Read-only, non-exclusive input.
    public static IDisposable Watch(string sessionFolder, DrivingBinding?[] bindings, Action<string> record)
    {
        var stop = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            int presses = 0, sequence = 0, last = 0;
            var path = Path.Combine(sessionFolder, StateFile);
            try
            {
                using var window = new Form { ShowInTaskbar = false }; // DirectInput needs a window handle; never shown
                var handle = window.Handle;
                DrivingInput? input = null;
                var devices = new Dictionary<string, DrivingInput.Device?>(StringComparer.OrdinalIgnoreCase);
                long refreshAt = 0;
                try
                {
                    while (!stop.IsSet)
                    {
                        var now = Environment.TickCount64;
                        if (now >= refreshAt && bindings.Any(b => b is not null && devices.GetValueOrDefault(Key(b)) is null))
                        {
                            input?.Dispose(); input = new DrivingInput(handle); devices.Clear();
                            foreach (var binding in bindings.OfType<DrivingBinding>())
                                devices[Key(binding)] = input.Devices.FirstOrDefault(d => d.Id.Equals(binding.DeviceId, StringComparison.OrdinalIgnoreCase))
                                    ?? (binding.Product.Length > 0 ? input.Devices.SingleOrDefault(d => d.Product.Equals(binding.Product, StringComparison.OrdinalIgnoreCase)) : null);
                            refreshAt = now + 2000;
                        }
                        var samples = new Dictionary<string, DrivingInput.Sample>(StringComparer.OrdinalIgnoreCase);
                        foreach (var (key, device) in devices.ToList())
                            if (device is not null && input is not null)
                            {
                                var sample = input.Read(device);
                                samples[key] = sample;
                                if (sample.Connected == 0) devices[key] = null;
                            }
                        var held = Held(bindings, b => samples.TryGetValue(Key(b), out var s) && DrivingInput.Down(b, s));
                        if (held != last)
                        {
                            presses += System.Numerics.BitOperations.PopCount((uint)(held & ~last));
                            last = held;
                            try
                            {
                                var temporary = path + ".tmp";
                                File.WriteAllText(temporary, string.Create(CultureInfo.InvariantCulture, $"{++sequence} {held}"));
                                File.Move(temporary, path, true);
                            }
                            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { last = -1; } // the renderer is reading it: again next time
                        }
                        stop.Wait(20);
                    }
                }
                finally { input?.Dispose(); }
                record($"Seat panel wheel buttons: {presses} press(es).");
            }
            catch (Exception error) { record("Seat panel wheel buttons stopped: " + error.Message); }
        }) { IsBackground = true, Name = "Seat panel wheel buttons" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return new Stopper(() => { stop.Set(); thread.Join(2000); });
    }

    private static string Key(DrivingBinding binding) => binding.DeviceId + "|" + binding.Product;

    private sealed class Stopper(Action stop) : IDisposable
    {
        private Action? pending = stop;
        public void Dispose() => Interlocked.Exchange(ref pending, null)?.Invoke();
    }
}

// Where the seat panel's saved values go: the preset keys (ModPresets.ModKey / CarKey) for the seat and
// for the HUD, and how the panel names them ("All cars of …", "Only …").
internal sealed record SeatPanelTarget(string SeatKey, string HudKey, string SeatFor, string HudFor)
{
    public const string FileName = "seat-panel.txt";

    // The car's preset when it has its own values for that page, otherwise the mod's.
    public static SeatPanelTarget For(IReadOnlyList<ModPreset> presets, string rfm, string? vehicle, string modLabel, string? carLabel)
    {
        var modKey = ModPresets.ModKey(rfm);
        var car = vehicle is null ? null : presets.LastOrDefault(p => p.Key.Equals(ModPresets.CarKey(rfm, vehicle), StringComparison.OrdinalIgnoreCase));
        var carSeat = car is { SeatRight: not null } or { SeatUp: not null } or { SeatForward: not null };
        var carHud = car is { HudDistance: not null } or { HudDrop: not null } or { HudWidth: not null } or { HudRight: not null };
        var allCars = "All cars of " + modLabel;
        var onlyCar = "Only " + (carLabel ?? "this car");
        return new(carSeat ? car!.Key : modKey, carHud ? car!.Key : modKey, carSeat ? onlyCar : allCars, carHud ? onlyCar : allCars);
    }

    // What the panel shows under its title (RF1VR_SEAT_FOR / RF1VR_HUD_FOR): one line, short enough for
    // the renderer (it keeps up to 95 characters) and for two lines of the panel.
    public static string Text(string label)
    {
        var line = label.ReplaceLineEndings(" ").Trim();
        return line.Length <= 80 ? line : line[..79].TrimEnd() + "…";
    }

    // seat-panel.txt: "seat RIGHT UP FORWARD" and/or "hud DISTANCE DROP WIDTH RIGHT" (centimetres; '#' lines
    // are comments). Values out of the presets' range are refused. Null when the file has neither.
    public static (int[]? Seat, int[]? Hud)? Read(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length > 4096) return null;
        int[]? seat = null, hud = null;
        foreach (var line in File.ReadAllLines(path))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || parts[0].StartsWith('#')) continue;
            int[]? numbers = parts.Skip(1).All(p => int.TryParse(p, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                ? [.. parts.Skip(1).Select(p => int.Parse(p, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture))] : null;
            if (numbers is null) continue;
            if (parts[0] == "seat" && numbers.Length == 3 && numbers.All(v => Math.Abs(v) <= ModPreset.SeatLimit)) seat = numbers;
            else if (parts[0] == "hud" && numbers.Length == 4 && new ModPreset("x", HudDistance: numbers[0], HudDrop: numbers[1], HudWidth: numbers[2], HudRight: numbers[3]).Valid) hud = numbers;
        }
        return seat is null && hud is null ? null : (seat, hud);
    }

    // The presets with the saved values put in. In the mod's preset a value equal to the launcher's
    // default is left unset; in a car's preset every value is kept (it must win over the mod's).
    public List<ModPreset> Apply(IReadOnlyList<ModPreset> presets, int[]? seat, int[]? hud)
    {
        var result = presets.ToList();
        ModPreset Get(string key) => result.LastOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? new ModPreset(key);
        static int? Value(string key, int value, int fallback) => key.Contains('|') || value != fallback ? value : null;
        if (seat is not null)
            result = ModPresets.Replace(result, Get(SeatKey) with
            {
                SeatRight = Value(SeatKey, seat[0], 0), SeatUp = Value(SeatKey, seat[1], 0), SeatForward = Value(SeatKey, seat[2], 0),
            });
        if (hud is not null)
            result = ModPresets.Replace(result, Get(HudKey) with
            {
                HudDistance = Value(HudKey, hud[0], ModPreset.DefaultHudDistance), HudDrop = Value(HudKey, hud[1], ModPreset.DefaultHudDrop),
                HudWidth = Value(HudKey, hud[2], ModPreset.DefaultHudWidth), HudRight = Value(HudKey, hud[3], 0),
            });
        return result;
    }

    // Reads the session's seat-panel.txt and saves its values into presets.json (whatever else is there
    // now, as the launcher window may have changed other presets). Returns a line for the session log,
    // or null when there was nothing new.
    public string? Save(string sessionFolder)
    {
        var path = Path.Combine(sessionFolder, FileName);
        if (Read(path) is not { } values) return null;
        ModPresets.Save(Apply(ModPresets.Load(), values.Seat, values.Hud));
        static string Cm(int[] v) => string.Join(" ", v.Select(n => n.ToString(CultureInfo.InvariantCulture)));
        return "Seat panel saved" + (values.Seat is { } s ? $" the seat ({Cm(s)} cm right, up, forward) for {SeatFor.ToLowerInvariant()[..1] + SeatFor[1..]}" : "") +
               (values.Seat is not null && values.Hud is not null ? " and" : "") +
               (values.Hud is { } h ? $" the HUD ({Cm(h)} cm distance, below eye level, width, right) for {HudFor.ToLowerInvariant()[..1] + HudFor[1..]}" : "") + ".";
    }
}

// The supervisor's watch on the session's seat-panel.txt: each time the renderer writes it (Save in the
// panel), its values go into presets.json. Disposing it looks once more (after rFactor closed).
internal sealed class SeatPanelSaves : IDisposable
{
    private readonly string folder;
    private readonly SeatPanelTarget target;
    private readonly Action<string> record;
    private readonly ManualResetEventSlim stop = new();
    private readonly Thread thread;
    private readonly object gate = new();
    private DateTime seen = DateTime.MinValue;
    private int disposed;

    public int Saves { get; private set; }

    private SeatPanelSaves(string folder, SeatPanelTarget target, Action<string> record)
    {
        this.folder = folder; this.target = target; this.record = record;
        thread = new Thread(() => { while (!stop.Wait(500)) Check(); }) { IsBackground = true, Name = "Seat panel saves" };
    }

    public static SeatPanelSaves Watch(string sessionFolder, SeatPanelTarget target, Action<string> record)
    {
        var watch = new SeatPanelSaves(sessionFolder, target, record);
        watch.thread.Start();
        return watch;
    }

    // A new seat-panel.txt into the presets; one the renderer is still replacing is read next time.
    private void Check()
    {
        lock (gate)
        {
            var path = Path.Combine(folder, SeatPanelTarget.FileName);
            try
            {
                var written = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
                if (written == seen) return;
                if (target.Save(folder) is { } line) { record(line); ++Saves; }
                seen = written;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Set();
        thread.Join(2000);
        Check();
    }
}
