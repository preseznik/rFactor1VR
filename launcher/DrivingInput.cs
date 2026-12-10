// The launcher's controller reader (driving_input.dll, input/driving_input.cpp) and the gesture
// capture, after GRIDAUTOSPORTVR/launcher/DrivingInput.cs. Read-only and non-exclusive: it never
// injects input, and rFactor keeps reading its devices while the launcher watches them.
using System.Runtime.InteropServices;
using System.Text;

namespace RFactor1VR;

internal sealed class DrivingInput : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Sample
    {
        public uint Connected, Axes;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public float[] Values;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public byte[] Buttons;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public uint[] Pov;
        public static Sample Empty() => new() { Values = new float[8], Buttons = new byte[128], Pov = [uint.MaxValue, uint.MaxValue, uint.MaxValue, uint.MaxValue] };
        public readonly Sample Copy() => new() { Connected = Connected, Axes = Axes, Values = (float[])Values.Clone(), Buttons = (byte[])Buttons.Clone(), Pov = (uint[])Pov.Clone() };
    }

    // Index: DirectInput's order, which is rFactor's: JOY = Index + 1. Xbox: an Xbox controller (XInput),
    // whose test is a rumble.
    internal sealed record Device(uint Index, string Id, string Name, string Product, bool Xbox = false)
    {
        public int Joy => (int)Index + 1;
        public override string ToString() => $"JOY{Joy}: {Name}";
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint OpenFn(nint window);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void CloseFn(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint CountFn(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)] private delegate int NameFn(nint handle, uint index, StringBuilder id, uint idSize, StringBuilder name, uint nameSize);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)] private delegate int ProductFn(nint handle, uint index, StringBuilder product, uint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ReadFn(nint handle, uint index, ref Sample sample);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int XboxFn(nint handle, uint index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FeedbackFn(nint handle, uint index, uint milliseconds);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int StopFeedbackFn(nint handle, uint index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint FeedbackErrorFn(nint handle, out int result);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint FeedbackShapesFn(nint handle, [Out] int[] results, uint capacity);

    private nint library, handle;
    private CloseFn? close;
    private ReadFn? read;
    private FeedbackFn? feedback;
    private FeedbackErrorFn? feedbackError;
    private FeedbackShapesFn? feedbackShapes;
    public List<Device> Devices { get; } = [];

    public static string HelperPath => Path.Combine(AppContext.BaseDirectory, "driving_input.dll");
    public static bool Available => File.Exists(HelperPath);

    private T Export<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

    // window: any window of this process (DirectInput needs its top-level window).
    public DrivingInput(nint window)
    {
        if (!Available) throw new IOException("The controller reader (driving_input.dll) is missing next to rFactor1VR.exe. Reinstall rFactor 1 VR; keyboard binding still works.");
        try
        {
            library = NativeLibrary.Load(HelperPath);
            close = Export<CloseFn>("CaptureClose"); read = Export<ReadFn>("CaptureRead");
            feedback = Export<FeedbackFn>("CaptureFeedback");
            feedbackError = Export<FeedbackErrorFn>("CaptureFeedbackError");
            feedbackShapes = Export<FeedbackShapesFn>("CaptureFeedbackShapes");
            handle = Export<OpenFn>("CaptureOpen")(window);
            if (handle == 0) throw new IOException("Windows could not start reading controllers.");
            var count = Export<CountFn>("CaptureCount")(handle);
            if (count > 64) throw new IOException("Unexpected controller count.");
            var name = Export<NameFn>("CaptureName"); var product = Export<ProductFn>("CaptureProduct");
            var xbox = NativeLibrary.TryGetExport(library, "CaptureXbox", out var xboxExport) ? Marshal.GetDelegateForFunctionPointer<XboxFn>(xboxExport) : null;
            for (uint index = 0; index < count; ++index)
            {
                var id = new StringBuilder(128); var label = new StringBuilder(512); var type = new StringBuilder(128);
                if (name(handle, index, id, 128, label, 512) != 0 && product(handle, index, type, 128) != 0)
                    Devices.Add(new(index, id.ToString(), label.ToString(), type.ToString(), xbox?.Invoke(handle, index) == 1));
            }
        }
        catch { Dispose(); throw; }
    }

    public IReadOnlyList<DrivingControls.Slot> Slots() => [.. Devices.Select(d => new DrivingControls.Slot((int)d.Index, d.Id, d.Product, d.Name))];

    // The connected controllers in rFactor's order, read once with a throwaway window (the session
    // supervisor and the launcher's summary). Empty when the reader is missing or fails.
    public static IReadOnlyList<DrivingControls.Slot> Connected()
        => WithInput<IReadOnlyList<DrivingControls.Slot>>(input => input.Slots(), []);

    internal static IReadOnlyList<string> StopSessionFeedback(string? logFolder)
    {
        if (logFolder is null) return [];
        var path = Path.Combine(logFolder, "force-feedback-devices.txt");
        HashSet<Guid> used = [];
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 128 * 1024) return [];
            foreach (var line in File.ReadLines(path))
                if (Guid.TryParse(line, out var guid)) used.Add(guid);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { return ["Cannot read the session's force-feedback devices: " + error.Message]; }
        if (used.Count == 0) return [];
        return WithInput<IReadOnlyList<string>>(input =>
        {
            var stop = input.Export<StopFeedbackFn>("CaptureStopWheelFeedback");
            var log = new List<string>();
            foreach (var device in input.Devices)
            {
                if (!Guid.TryParse(device.Id, out var guid) || !used.Remove(guid)) continue;
                var result = stop(input.handle, device.Index);
                if (result < 0)
                {
                    Thread.Sleep(150); // the process exited, but the driver can still be releasing it
                    result = stop(input.handle, device.Index);
                }
                log.Add(result >= 0 ? $"Stopped force feedback on {device.Name}." :
                    $"Could not stop force feedback on {device.Name} (0x{result:X8}).");
            }
            if (used.Count > 0) log.Add($"{used.Count} force-feedback device(s) used by rFactor are no longer connected.");
            return log;
        }, ["The controller reader was unavailable while stopping force feedback."]);
    }

    private static T WithInput<T>(Func<DrivingInput, T> action, T fallback)
    {
        if (!Available) return fallback;
        var result = fallback;
        var thread = new Thread(() =>
        {
            try
            {
                using var window = new Form { ShowInTaskbar = false };
                using var input = new DrivingInput(window.Handle);
                result = action(input);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread.Join(TimeSpan.FromSeconds(10)) ? result : fallback;
    }

    public Sample Read(Device device)
    {
        ObjectDisposedException.ThrowIf(handle == 0, this);
        var sample = Sample.Empty(); read!(handle, device.Index, ref sample); return sample;
    }

    // Plays (milliseconds > 0) or stops (0) the helper's short test effect.
    public int Feedback(Device device, uint milliseconds)
    {
        ObjectDisposedException.ThrowIf(handle == 0, this);
        return feedback!(handle, device.Index, milliseconds);
    }

    public (uint Step, int Result)? FeedbackError()
    {
        if (handle == 0 || feedbackError is null) return null;
        var step = feedbackError(handle, out var result);
        return step == 0 ? null : (step, result);
    }

    public int[] FeedbackShapeResults()
    {
        if (handle == 0 || feedbackShapes is null) return [];
        var results = new int[FeedbackShapes.Length];
        var count = feedbackShapes(handle, results, (uint)results.Length);
        return results[..(int)Math.Min(count, (uint)results.Length)];
    }

    internal static readonly string[] FeedbackSteps = ["", "GetCapabilities", "CreateDevice", "SetDataFormat", "SetCooperativeLevel", "Acquire", "CreateEffect", "Start", "XInputSetState"];
    internal static readonly string[] FeedbackShapes = ["sine", "sine on X", "constant force"];

    internal static string FeedbackMessage(Device device, int result, (uint Step, int Result)? error = null, int[]? shapes = null)
    {
        if (device.Xbox)
            return result switch
            {
                1 => $"Rumbling {device.Name} for one second.",
                2 => $"Rumbling every connected controller like {device.Name} for one second: Windows does not say which of them is this one.",
                _ => $"Windows could not rumble {device.Name}" + (error is { Step: 8 } x ? $" (XInputSetState returned 0x{x.Result:X8})." : "."),
            };
        var message = result switch
        {
            1 => $"Playing a force-feedback shake on {device.Name} for one second.",
            -1 => $"{device.Name} reports no force feedback.",
            -2 => $"{device.Name} is in use by another program. Close rFactor (or other games) and try again.",
            -3 => $"Windows could not start force feedback on {device.Name}.",
            _ => $"The feedback test is unavailable for {device.Name}.",
        };
        shapes ??= [];
        if (result < 0 && error is { } detail && detail.Step < FeedbackSteps.Length)
            message += detail.Step == 6 && shapes.Length > 1
                ? $" (CreateEffect: {string.Join(", ", shapes.Select((code, i) => $"{FeedbackShapes[i]} 0x{code:X8}"))})"
                : $" ({FeedbackSteps[detail.Step]} returned 0x{detail.Result:X8})";
        else if (result == 1 && shapes.Length > 1)
            message += $" (using {FeedbackShapes[shapes.Length - 1]})";
        return message;
    }

    public void Dispose()
    {
        if (handle != 0) { close!(handle); handle = 0; }
        if (library != 0) { NativeLibrary.Free(library); library = 0; }
    }

    // Diagonals are ignored so that one gesture cannot bind two directions.
    internal static int PovDirection(uint value)
    {
        if (PovNeutral(value)) return -1;
        return value switch { <= 2250 or >= 33750 and < 36000 => 0, >= 6750 and <= 11250 => 1, >= 15750 and <= 20250 => 2, >= 24750 and <= 29250 => 3, _ => -1 };
    }

    internal static bool PovNeutral(uint value) => (value & 0xffff) == 0xffff;

    // Whether a bound input is pressed in a sample (buttons and hats; axes past half travel).
    public static bool Down(DrivingBinding binding, Sample sample)
    {
        if (sample.Connected == 0 || !binding.Controller) return false;
        var input = binding.Input;
        if (ControllerCodes.IsHat(input))
            return PovDirection(sample.Pov[input[1] - '0']) == "URDL".IndexOf(input[2]);
        if (ControllerCodes.IsAxis(input))
        {
            var axis = ControllerCodes.AxisIndex(input);
            return (sample.Axes & (1u << axis)) != 0 && (input[^1] == '+' ? sample.Values[axis] > 0.5f : sample.Values[axis] < -0.5f);
        }
        var button = int.Parse(input.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture) - 1;
        return button is >= 0 and < 128 && sample.Buttons[button] != 0;
    }

    // How far a bound input is pressed in a sample, 0 to 1 (Edit bindings lights a binding by it): an
    // axis by its travel from where it rests toward the bound direction (a centred axis over its half,
    // a pedal over its whole range), a button or hat 1 while held.
    public static double Level(DrivingBinding binding, Sample sample)
    {
        if (sample.Connected == 0 || !binding.Controller) return 0;
        if (!binding.Axis) return Down(binding, sample) ? 1 : 0;
        var axis = ControllerCodes.AxisIndex(binding.Input);
        if ((sample.Axes & (1u << axis)) == 0) return 0;
        var value = Math.Clamp((double)sample.Values[axis], -1, 1);
        if (!double.IsFinite(value)) return 0;
        var direction = binding.Input[^1] == '+' ? 1 : -1;
        var rest = binding.Rest switch { "min" => -1.0, "max" => 1.0, _ => 0.0 };
        return Math.Clamp((value - rest) * direction / (rest == 0 ? 1 : 2), 0, 1);
    }

    // A deliberate gesture since the rest sample, as an rFactor input. Buttons and hats win over
    // incidental axis travel. Axes: a centred axis (steering, a stick) binds the half it moved to; an
    // axis resting at one end (a pedal) binds its direction of travel, with Rest at that end.
    public static DrivingBinding? Detect(string action, Device device, Sample baseline, Sample current, bool axesOnly = false, bool buttonsOnly = false)
    {
        if (baseline.Connected == 0 || current.Connected == 0) return null;
        var result = new DrivingBinding { Action = action, DeviceId = device.Id, Device = device.Name, Product = device.Product };
        if (!axesOnly)
        {
            for (var i = 0; i < 4; ++i)
            {
                var direction = PovDirection(current.Pov[i]);
                if (PovNeutral(baseline.Pov[i]) && direction >= 0) return result with { Input = ControllerCodes.HatInput(i, direction) };
            }
            for (var i = 0; i < ControllerCodes.MaxButtons; ++i)
                if (current.Buttons[i] != 0 && baseline.Buttons[i] == 0) return result with { Input = ControllerCodes.ButtonInput(i) };
        }
        if (!buttonsOnly)
        {
            var best = -1; var movement = 0f; var steering = action.StartsWith("Steer ", StringComparison.Ordinal);
            for (var i = 0; i < 8; ++i)
            {
                if ((current.Axes & baseline.Axes & (1u << i)) == 0) continue;
                var delta = Math.Abs(current.Values[i] - baseline.Values[i]);
                var centred = Math.Abs(baseline.Values[i]) < .35f;
                if (steering && !centred) continue;
                var threshold = steering ? .15f : centred ? .55f : .9f;
                if (float.IsFinite(delta) && delta >= threshold && delta > movement) { best = i; movement = delta; }
            }
            if (best >= 0)
            {
                var centred = steering || Math.Abs(baseline.Values[best]) < .35f;
                var negative = current.Values[best] < baseline.Values[best];
                if (steering)
                {
                    if (Math.Abs(current.Values[best]) < .15f) return null;
                    negative = current.Values[best] < 0;
                }
                var rest = centred ? "centre" : baseline.Values[best] > 0 ? "max" : "min";
                return result with { Input = ControllerCodes.AxisInput(best, negative), Rest = rest };
            }
        }
        return null;
    }
}

// Learns a stable rest, then needs a deliberate movement and its release, so a held switch, a noisy
// unused pedal, lost focus or a disconnect cannot assign a stale gesture (GRIDAUTOSPORTVR).
internal sealed class DrivingCapture(DrivingInput.Device device, string action)
{
    private DrivingInput.Sample baseline;
    private bool initialized;
    private uint presentAxes;
    private readonly long[] axisSince = new long[8];
    private long candidateSince, releaseSince = -1;
    private DrivingBinding? candidate;
    public bool AxesOnly { get; init; }
    public bool ButtonsOnly { get; init; }
    public bool Ready { get; private set; }
    public bool AxesReady => initialized && !ButtonsOnly && baseline.Axes != 0;
    public bool WaitingForRelease { get; private set; }
    public DrivingBinding? Completed { get; private set; }
    public DrivingBinding? Detected => candidate;

    private static bool IsAxis(DrivingBinding binding) => ControllerCodes.IsAxis(binding.Input);
    private static bool IsHat(DrivingBinding binding) => ControllerCodes.IsHat(binding.Input);

    public static DrivingCapture? ChooseActive(IEnumerable<DrivingCapture> captures, DrivingCapture? current)
    {
        static bool Digital(DrivingCapture capture) => capture.WaitingForRelease && capture.Detected is not null && !IsAxis(capture.Detected);
        static bool Hat(DrivingCapture capture) => Digital(capture) && IsHat(capture.Detected!);
        var list = captures.ToList();
        if (current is not null && Hat(current)) return current;
        if (list.FirstOrDefault(Hat) is { } hat) return hat;
        if (current is not null && Digital(current)) return current;
        return list.FirstOrDefault(Digital) ?? (current?.WaitingForRelease == true ? current : list.FirstOrDefault(c => c.WaitingForRelease));
    }

    public void Reset() { initialized = Ready = WaitingForRelease = false; Completed = candidate = null; releaseSince = -1; }

    public void Update(DrivingInput.Sample current, long now)
    {
        if (current.Connected == 0) { Reset(); return; }
        if (Completed is not null) return;
        if (!initialized)
        {
            baseline = current.Copy(); presentAxes = current.Axes; baseline.Axes = 0;
            Array.Fill(axisSince, now); initialized = true; Ready = !AxesOnly; return;
        }
        if (presentAxes != current.Axes) { Reset(); return; }
        for (var i = 0; i < 8; ++i)
        {
            var bit = 1u << i;
            if (ButtonsOnly || (presentAxes & bit) == 0 || (baseline.Axes & bit) != 0) continue;
            var shifted = !float.IsFinite(baseline.Values[i]) || !float.IsFinite(current.Values[i]) || Math.Abs(current.Values[i] - baseline.Values[i]) > .06f;
            if (shifted) { baseline.Values[i] = current.Values[i]; axisSince[i] = now; }
            if (float.IsFinite(current.Values[i]) && now - axisSince[i] >= 600) baseline.Axes |= bit;
        }
        Ready = !ButtonsOnly && baseline.Axes != 0 || !AxesOnly;
        if (!Ready) return;
        for (var i = 0; i < 128; ++i) if (current.Buttons[i] == 0) baseline.Buttons[i] = 0;
        for (var i = 0; i < 4; ++i) if (DrivingInput.PovNeutral(current.Pov[i])) baseline.Pov[i] = uint.MaxValue;
        if (WaitingForRelease && !AxesOnly && candidate is not null && !IsHat(candidate))
        {
            var digital = DrivingInput.Detect(action, device, baseline, current, buttonsOnly: true);
            if (digital is not null && (IsAxis(candidate) || IsHat(digital))) { candidate = digital; releaseSince = -1; }
        }
        if (!WaitingForRelease)
        {
            var detected = DrivingInput.Detect(action, device, baseline, current, AxesOnly, ButtonsOnly);
            if (detected is null) { candidate = null; return; }
            if (candidate != detected) { candidate = detected; candidateSince = now; }
            if (IsAxis(candidate) && now - candidateSince < 100) return;
            WaitingForRelease = true;
        }
        bool released;
        var axis = ControllerCodes.AxisIndex(candidate!.Input);
        if (axis >= 0) released = Math.Abs(current.Values[axis] - baseline.Values[axis]) < .12f;
        else if (IsHat(candidate)) released = DrivingInput.PovNeutral(current.Pov[candidate.Input[1] - '0']);
        else released = current.Buttons[int.Parse(candidate.Input.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture) - 1] == 0;
        if (!released) { releaseSince = -1; return; }
        if (releaseSince < 0) releaseSince = now;
        if (now - releaseSince >= 160) Completed = candidate;
    }
}

// One request per press: a release must be seen first, and only while the device is connected.
internal sealed class RecenterEdge
{
    private bool armed;
    public bool Update(bool connected, bool down)
    {
        if (!connected) { armed = false; return false; }
        if (!down) { armed = true; return false; }
        if (!armed) return false;
        armed = false; return true;
    }
}
