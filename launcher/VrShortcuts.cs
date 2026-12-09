// Controls -> Recentre in VR: the keyboard shortcut (key and modifiers, after GRIDAUTOSPORTVR's
// RecenterShortcut) and a controller or wheel button (after its DeviceRecenter). The renderer reads
// the key itself (RF1VR_RECENTER_KEY / RF1VR_RECENTER_MODS, src/vr_screen.cpp); a button is watched
// by the session supervisor, which signals a named event the renderer polls (RF1VR_RECENTER_EVENT).
using System.Globalization;

namespace RFactor1VR;

internal static class RecenterShortcut
{
    public const int Ctrl = 1, Alt = 2, Shift = 4;

    // Letters, digits, F1-F24, the editing and arrow keys, numpad keys, Space, Enter, Backspace, Pause.
    public static bool ValidKey(int key) => key is >= 48 and <= 57 or >= 65 and <= 90 or >= 96 and <= 111 or >= 112 and <= 135 or
        8 or 13 or 19 or 32 or >= 33 and <= 40 or 45 or 46;

    // Key 0 is no shortcut. Alt+Tab, Alt+F4, Ctrl+Alt+Delete and plain Enter / Space / Backspace (used
    // in the game's menus) are refused.
    public static bool Valid(int key, int modifiers) => key == 0 ? modifiers == 0 :
        ValidKey(key) && modifiers is >= 0 and <= 7 &&
        !((modifiers & Alt) != 0 && key is 9 or 115) && !(key == 46 && (modifiers & (Ctrl | Alt)) == (Ctrl | Alt)) &&
        !(modifiers == 0 && key is 8 or 13 or 32);

    public static string Label(int key, int modifiers)
    {
        if (key == 0) return "None";
        var name = (Keys)key switch
        {
            Keys.Delete => "Delete", Keys.Insert => "Insert", Keys.Home => "Home", Keys.End => "End", Keys.PageUp => "Page Up", Keys.PageDown => "Page Down",
            Keys.Back => "Backspace", Keys.Return => "Enter", Keys.Pause => "Pause", Keys.Space => "Space",
            >= Keys.D0 and <= Keys.D9 => ((char)key).ToString(),
            >= Keys.NumPad0 and <= Keys.NumPad9 => "Num " + (key - (int)Keys.NumPad0),
            var other => other.ToString(),
        };
        return ((modifiers & Ctrl) != 0 ? "Ctrl+" : "") + ((modifiers & Alt) != 0 ? "Alt+" : "") + ((modifiers & Shift) != 0 ? "Shift+" : "") + name;
    }

    public static int Modifiers(Keys keys) => ((keys & Keys.Control) != 0 ? Ctrl : 0) | ((keys & Keys.Alt) != 0 ? Alt : 0) | ((keys & Keys.Shift) != 0 ? Shift : 0);

    // Actions of the profile's controller file on the shortcut's key: rFactor reads the keyboard
    // itself and ignores Ctrl, Alt and Shift, so it would see the key too.
    public static IReadOnlyList<string> GameConflicts(int key, IReadOnlyDictionary<string, (int Device, int Code)> profile, DrivingControls? controls)
    {
        if (key == 0 || ControllerCodes.KeyFromVirtualKey(key) is not { } dik) return [];
        var conflicts = new List<string>();
        foreach (var action in DrivingControls.Actions)
        {
            var launcher = controls is { Enabled: true } ? controls.For(action) : null;
            var bound = launcher is not null ? launcher.Keyboard && launcher.Key == dik
                : profile.TryGetValue(action, out var value) && value == (ControllerCodes.KeyboardDevice, dik);
            if (bound) conflicts.Add(action);
        }
        return conflicts;
    }
}

internal static class DeviceRecenter
{
    public static string EventName(int supervisor) => "Local\\rFactor1VR.Recenter." + supervisor.ToString(CultureInfo.InvariantCulture);

    public static void Validate(DrivingBinding binding)
    {
        new DrivingControls { Bindings = [binding with { Action = "Pause" }] }.Validate();
        if (!binding.Controller || ControllerCodes.IsAxis(binding.Input)) throw new IOException("Recentring needs a controller or wheel button, or a hat direction.");
    }

    // Polls the bound controller every 25 ms until disposed and signals the event once per press.
    // Read-only, non-exclusive input: rFactor keeps reading the same device.
    public static IDisposable Watch(DrivingBinding binding, EventWaitHandle request, Action<string> record)
    {
        Validate(binding);
        var stop = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            int presses = 0, opens = 0, lost = 0;
            try
            {
                using var window = new Form { ShowInTaskbar = false }; // DirectInput needs a window handle; never shown
                var handle = window.Handle;
                DrivingInput? input = null; DrivingInput.Device? device = null;
                var edge = new RecenterEdge(); long refreshAt = 0;
                try
                {
                    while (!stop.IsSet)
                    {
                        var now = Environment.TickCount64;
                        if (device is null && now >= refreshAt)
                        {
                            input?.Dispose(); input = new DrivingInput(handle); ++opens; // enumerates every game controller again
                            device = input.Devices.FirstOrDefault(d => d.Id.Equals(binding.DeviceId, StringComparison.OrdinalIgnoreCase))
                                ?? (binding.Product.Length > 0 ? input.Devices.SingleOrDefault(d => d.Product.Equals(binding.Product, StringComparison.OrdinalIgnoreCase)) : null);
                            refreshAt = now + 2000;
                        }
                        var sample = device is null ? DrivingInput.Sample.Empty() : input!.Read(device);
                        if (edge.Update(sample.Connected != 0, DrivingInput.Down(binding, sample))) { request.Set(); ++presses; }
                        if (sample.Connected == 0) { if (device is not null) ++lost; device = null; }
                        stop.Wait(25);
                    }
                }
                finally { input?.Dispose(); }
                record($"Controller recentre: {presses} press(es) of {DrivingControls.Describe(binding)}; controllers opened {opens} time(s), the button's controller unreadable {lost} time(s).");
            }
            catch (Exception error) { record("Controller recentre stopped: " + error.Message); }
        }) { IsBackground = true, Name = "Controller recentre" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return new Stopper(() => { stop.Set(); thread.Join(2000); });
    }

    private sealed class Stopper(Action stop) : IDisposable
    {
        private Action? pending = stop;
        public void Dispose() => Interlocked.Exchange(ref pending, null)?.Invoke();
    }
}
