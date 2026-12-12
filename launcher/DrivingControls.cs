// The Controls tab's driving bindings, after GRIDAUTOSPORTVR/launcher/DrivingControls.cs (itself from
// GRID2VR), for rFactor's own controller file: UserData\<profile>\<Current Control File>.ini, one
// input per action, 6 controllers (ControllerCodes). The launcher keeps its bindings and steering /
// force-feedback settings in its data folder and writes them into that file for its sessions only
// (GameSession, journaled key by key and put back afterwards); actions it does not bind keep the
// profile's own controls, as set in the game's Controls menu.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RFactor1VR;

// One launcher binding. DeviceId: "keyboard", "none" (an action left unbound: -EMPTY-), or a
// DirectInput instance GUID ("{...}") with Product its product GUID. Input: keyboard "dik:N"
// (DirectInput key code), controller an rFactor input (ControllerCodes: "X-", "B5", "P0U", "S1+").
// Axes: Rest is where the axis sits untouched ("centre", "min" or "max"; rFactor's Axis Center 0.5,
// 0 or 1: a pedal resting at one end uses its whole travel), DeadZone / Sensitivity rFactor's own
// per-axis values (null keeps the profile's).
internal sealed record DrivingBinding
{
    public string Action { get; init; } = "";
    public string DeviceId { get; init; } = "";
    public string Device { get; init; } = "";
    public string Product { get; init; } = "";
    public string Input { get; init; } = "";
    public string Rest { get; init; } = "";
    public decimal? DeadZone { get; init; }
    public decimal? Sensitivity { get; init; }

    public const string KeyboardId = "keyboard", NoneId = "none";
    [JsonIgnore] public bool Keyboard => DeviceId == KeyboardId;
    [JsonIgnore] public bool Unbound => DeviceId == NoneId;
    [JsonIgnore] public bool Controller => !Keyboard && !Unbound;
    [JsonIgnore] public bool Axis => Controller && ControllerCodes.IsAxis(Input);
    [JsonIgnore] public int Key => Keyboard && Input.StartsWith("dik:", StringComparison.Ordinal) && int.TryParse(Input.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var key) ? key : 0;

    public static DrivingBinding ForKey(string action, int dik) => new() { Action = action, DeviceId = KeyboardId, Device = "Keyboard", Input = "dik:" + dik.ToString(CultureInfo.InvariantCulture) };
    public static DrivingBinding None(string action) => new() { Action = action, DeviceId = NoneId, Device = "No input" };

    // Same device and input (what rFactor would see as the same control).
    public bool SameInput(DrivingBinding other) => !Unbound && !other.Unbound &&
        StringComparer.OrdinalIgnoreCase.Equals(DeviceId, other.DeviceId) && Input == other.Input;
}

internal sealed record DrivingActionGroup(string Name, string Note, string[] Actions);

internal sealed record DrivingWizardBatch(string Name, string Summary, string[] Actions);

// Launcher steering and force-feedback values; null keeps the profile's.
internal sealed record SteeringSettings
{
    public int? WheelRange { get; init; }          // Desired lock-to-lock input travel and cockpit wheel animation, degrees
    public int? PhysicalWheelRange { get; init; }  // Full hardware travel before scaling, degrees
    public decimal? SpeedSensitive { get; init; }  // Speed Sensitive Steering, 0..1 (defaults to off)
    public int? FeedbackType { get; init; }        // FFB Device Type: 0 none, 1 wheel, 2 stick / custom, 3 rumble pad
    public int? FeedbackLevel { get; init; }       // FFB Effects Level: 0 none .. 4 full, 5 custom
    public decimal? FeedbackGain { get; init; }    // FFB Gain, 0..1
    public bool? FeedbackReversed { get; init; }   // the sign of FFB steer force input max (negative: reversed)
}

internal sealed class DrivingControls
{
    internal const int MaxFileBytes = 524288;
    public int Version { get; set; } = 1;
    public bool Enabled { get; set; }
    public bool UseSteering { get; set; }
    public bool AlsoFlat { get; set; }
    public bool ListenAllDevices { get; set; } = true;
    public List<DrivingBinding> Bindings { get; set; } = [];
    public SteeringSettings Steering { get; set; } = new();

    public static readonly string[] Rests = ["centre", "min", "max"];
    public static readonly string[] FeedbackTypes = ["None", "Wheel", "Stick or custom", "Rumble pad"];
    public static readonly string[] FeedbackLevels = ["No effects", "Low", "Medium", "High", "Full", "Custom"];
    public static readonly string[] AnalogActions = ["Steer Left", "Steer Right", "Accelerate", "Brake", "Clutch In", "Handbrake"];

    // rFactor's 141 controls (its Controller.ini order within each group).
    public static readonly DrivingActionGroup[] Groups =
    [
        new("Driving", "", ["Steer Left", "Steer Right", "Accelerate", "Brake", "Clutch In", "Handbrake", "Shift Up", "Shift Down", "Neutral"]),
        new("H-pattern shifter", "", ["Reverse Gear", "First Gear", "Second Gear", "Third Gear", "Fourth Gear", "Fifth Gear", "Sixth Gear", "Seventh Gear"]),
        new("Car", "", ["Pit Request", "Headlights", "Speed Limiter", "Ignition", "Starter", "Horn", "Launch Control", "TCOverride", "Bias Forward", "Bias Rearward",
            "Increment Boost", "Decrement Boost", "Temporary Boost", "Toggle AI Control", "Driver Hot Swap", "Passenger Select"]),
        new("Pit menu and displays", "", ["Display Mode", "Pit Menu Up", "Pit Menu Down", "Pit Menu Inc", "Pit Menu Dec", "Standard Display", "Pit Display",
            "Vehicle Status", "Driving Aids", "Extra Info", "Race Info", "Standings Display", "Toggle HUD Stats Bar", "Toggle HUD Tachometer", "Cycle HUD MFDs",
            "Toggle Overlays", "Toggle Mirror", "Display Vehicle Labels"]),
        new("Driving aids", "", ["Traction Control", "Anti-lock Brakes", "Stability Control", "Auto Shifting", "Auto Clutch", "Steering Help", "Braking Help",
            "Opposite Lock", "Spin Recovery", "Invulnerability", "Auto Pit Lane"]),
        new("Session", "", ["Pause", "Instant Replay", "Restart Race", "Time Acceleration", "Screenshot", "Reset Force Feedback", "Toggle use of hardware plugins",
            "Realtime Chat", "Push To Talk Control for Voice Chat"]),
        new("Views", "the headset replaces looking around and the seat in VR", ["Look Left", "Look Right", "Rear Look", "Look Up", "Look Down", "Look Roll Left", "Look Roll Right",
            "Adjust Seat Fore", "Adjust Seat Aft", "Adjust Seat Up", "Adjust Seat Down", "Increase Vertical FOV", "Decrease Vertical FOV", "Driving Cameras",
            "Onboard Cameras", "Swingman Camera", "Spectator Cameras", "Tracking Cameras", "Push To change camera view", "View Next Vehicle",
            "View Previous Vehicle", "View Original Vehicle"]),
        new("Free and swingman cameras", "", ["Toggle Free Move", "Zero Free Move", "Swingman Up", "Swingman Down", "Swingman Left", "Swingman Right",
            "Swingman Zoom In", "Swingman Zoom Out", "Swingman Reset", "Camera Slow Move", "Camera Move Forward", "Camera Move Backward", "Camera Move Left",
            "Camera Move Right", "Camera Move Up", "Camera Move Down", "Camera Tilt Up", "Camera Tilt Down", "Camera Tilt Left", "Camera Tilt Right",
            "Camera Turn Left", "Camera Turn Right", "Camera Zoom In", "Camera Zoom Out"]),
        new("Chat and signals", "", [.. Enumerable.Range(1, 12).Select(i => "Quick Chat #" + i), "External Signal Up", "External Signal Down",
            "External Signal Left", "External Signal Right", "External Signal Select", "External Signal Cancel"]),
        new("Music", "", ["Play Music", "Pause Music", "Play Next Song", "Play Previous Song", "Music Volume Up", "Music Volume Down"]),
    ];
    public static readonly string[] Actions = [.. Groups.SelectMany(g => g.Actions)];

    // The wizard binds Essentials, then asks before each later batch.
    internal static readonly DrivingWizardBatch[] WizardBatches =
    [
        new("Essentials", "steering, pedals, gear up and down, pit request and pause",
            ["Steer Left", "Steer Right", "Accelerate", "Brake", "Clutch In", "Shift Up", "Shift Down", "Pit Request", "Pause"]),
        new("H-pattern shifter", "Reverse, 1st to 7th gear and neutral", ["Reverse Gear", "First Gear", "Second Gear", "Third Gear", "Fourth Gear", "Fifth Gear", "Sixth Gear", "Seventh Gear", "Neutral"]),
        new("Pit menu and displays", "the pit menu and the on-screen displays", ["Display Mode", "Pit Menu Up", "Pit Menu Down", "Pit Menu Inc", "Pit Menu Dec", "Cycle HUD MFDs", "Toggle Mirror"]),
        new("Car", "handbrake, lights, limiter, engine and brake bias",
            ["Handbrake", "Headlights", "Speed Limiter", "Ignition", "Starter", "Horn", "Launch Control", "Bias Forward", "Bias Rearward"]),
        new("Driving aids", "traction control, ABS, stability, automatic gears and clutch",
            ["Traction Control", "Anti-lock Brakes", "Stability Control", "Auto Shifting", "Auto Clutch", "Steering Help", "Braking Help"]),
        new("Session", "instant replay, restart, screenshot and force-feedback reset", ["Instant Replay", "Restart Race", "Screenshot", "Reset Force Feedback"]),
    ];

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static string SettingsPath => Path.Combine(LauncherSettings.DataDirectory, "controls.json");
    public static string ProfilesPath => Path.Combine(LauncherSettings.DataDirectory, "control-profiles");
    public static bool AnalogAction(string action) => AnalogActions.Contains(action);
    public DrivingBinding? For(string action) => Bindings.FirstOrDefault(b => b.Action == action);

    // Bindings and steering apply to this launch.
    public bool AppliesTo(bool vr) => (Enabled || UseSteering) && (vr || AlsoFlat);

    public static DrivingControls Load()
    {
        try { return File.Exists(SettingsPath) ? LoadFile(SettingsPath) : new(); }
        catch (IOException) { return new(); }
    }

    public static DrivingControls LoadFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length is < 2 or > MaxFileBytes) throw new IOException("The controls file is empty or too large.");
        try
        {
            ReadOnlySpan<byte> json = bytes;
            if (json.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) json = json[3..];
            var value = JsonSerializer.Deserialize<DrivingControls>(json, Json) ?? throw new IOException("Invalid controls file.");
            value.Bindings ??= [];
            value.Steering ??= new();
            value.Validate();
            return value;
        }
        catch (JsonException error) { throw new IOException("The controls file is not valid: " + error.Message, error); }
    }

    public void Save() => SaveFile(SettingsPath);

    public void SaveFile(string path)
    {
        Validate();
        SafeFiles.WriteAtomically(Path.GetFullPath(path), JsonSerializer.Serialize(this, Json) + Environment.NewLine);
    }

    public DrivingControls Copy() => new()
    {
        Enabled = Enabled, UseSteering = UseSteering, AlsoFlat = AlsoFlat, ListenAllDevices = ListenAllDevices, Bindings = [.. Bindings], Steering = Steering,
    };

    public void Validate()
    {
        if (Version != 1 || Bindings is null || Steering is null || Bindings.Count > Actions.Length) throw new IOException("Invalid controls settings.");
        var actions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in Bindings)
        {
            if (b is null || !Actions.Contains(b.Action) || !actions.Add(b.Action)) throw new IOException("A control is unknown or bound twice: " + b?.Action);
            if (b.Device is null || b.Device.Length > 260 || b.Device.Any(char.IsControl)) throw new IOException("Invalid device name for " + b.Action + ".");
            var valid = b.DeviceId switch
            {
                DrivingBinding.KeyboardId => ControllerCodes.ValidKey(b.Key) && b.Input == "dik:" + b.Key.ToString(CultureInfo.InvariantCulture),
                DrivingBinding.NoneId => b.Input.Length == 0,
                _ => Guid.TryParseExact(b.DeviceId, "B", out _) && (b.Product.Length == 0 || Guid.TryParseExact(b.Product, "B", out _)) && ControllerCodes.ValidInput(b.Input),
            };
            if (!valid) throw new IOException("Invalid binding for " + b.Action + ". Bind it again.");
            if (b.Axis ? !Rests.Contains(b.Rest) : b.Rest.Length != 0 || b.DeadZone is not null || b.Sensitivity is not null)
                throw new IOException("Invalid axis settings for " + b.Action + ".");
            if (b.DeadZone is < 0 or > 0.5m || b.Sensitivity is < 0 or > 1) throw new IOException("Dead zone or sensitivity out of range for " + b.Action + ".");
        }
        // Two actions on one axis share rFactor's settings for that axis.
        foreach (var axis in Bindings.Where(b => b.Axis).GroupBy(b => (b.DeviceId.ToUpperInvariant(), ControllerCodes.AxisIndex(b.Input))))
            if (axis.Select(b => (b.Rest, b.DeadZone, b.Sensitivity)).Distinct().Count() > 1)
                throw new IOException($"{string.Join(" and ", axis.Select(b => b.Action))} share an axis but not its settings.");
        var s = Steering;
        if (s.WheelRange is < 90 or > 1800 || s.PhysicalWheelRange is < 90 or > 1800 || s.SpeedSensitive is < 0 or > 1 || s.FeedbackType is < 0 or > 3 || s.FeedbackLevel is < 0 or > 5 || s.FeedbackGain is < 0 or > 1)
            throw new IOException("Steering or force-feedback setting out of range.");
    }

    // Binds an action (rFactor has one input per action). A new axis binding takes the settings of
    // another action already on that axis (Steer Left / Right share X).
    public void Assign(DrivingBinding binding)
    {
        if (binding.Axis && Bindings.FirstOrDefault(b => b.Action != binding.Action && b.Axis && SameAxis(b, binding)) is { } twin)
            binding = binding with { Rest = twin.Rest, DeadZone = twin.DeadZone, Sensitivity = twin.Sensitivity };
        Bindings.RemoveAll(b => b.Action == binding.Action);
        Bindings.Add(binding);
    }

    // Axis settings (Calibrate…) for every action on that axis.
    public void SetAxis(DrivingBinding binding, string rest, decimal? deadZone, decimal? sensitivity)
    {
        Bindings = [.. Bindings.Select(b => b.Axis && SameAxis(b, binding) ? b with { Rest = rest, DeadZone = deadZone, Sensitivity = sensitivity } : b)];
    }

    public static bool SameAxis(DrivingBinding a, DrivingBinding b) =>
        StringComparer.OrdinalIgnoreCase.Equals(a.DeviceId, b.DeviceId) && ControllerCodes.AxisIndex(a.Input) == ControllerCodes.AxisIndex(b.Input);

    public void Remove(string action) => Bindings.RemoveAll(b => b.Action == action);

    public List<string> Problems()
    {
        var problems = new List<string>();
        if (For("Steer Left") is { Axis: true } left && For("Steer Right") is { Axis: true } right && left.SameInput(right))
            problems.Add("Steer Left and Steer Right use the same direction. Bind steering again.");
        return problems;
    }

    // Devices of the bindings, for the summary.
    public IReadOnlyList<string> DeviceNames() => [.. Bindings.Where(b => !b.Unbound).GroupBy(b => b.DeviceId, StringComparer.OrdinalIgnoreCase).Select(g => g.First().Device)];

    public static string Describe(DrivingBinding? binding)
    {
        if (binding is null) return "Profile's";
        if (binding.Unbound) return "Not bound";
        if (binding.Keyboard) return "Keyboard " + ControllerCodes.KeyName(binding.Key);
        var text = binding.Device + " · " + ControllerCodes.InputLabel(binding.Input);
        if (binding.Axis && binding.Rest != "centre") text += binding.Rest == "max" ? " (pedal, rests at max)" : " (pedal, rests at min)";
        return text;
    }

    // ---- writing into the controller file ----

    // A connected controller as the game will number it (JOY = Index + 1).
    internal sealed record Slot(int Index, string Id, string Product, string Name);

    // A bound controller that is not connected under its stored instance moves to the one connected,
    // not otherwise bound controller of the same product (Windows gives a wheel a new instance after a
    // driver update or another USB port; GRID2VR 9f1715a). Returns a copy and what was done.
    internal (DrivingControls Resolved, List<string> Retargeted, List<string> Missing) Resolve(IReadOnlyList<Slot> connected)
    {
        var copy = Copy();
        List<string> retargeted = [], missing = [];
        var controllers = copy.Bindings.Where(b => b.Controller).ToList();
        var stored = controllers.Select(b => b.DeviceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Present(DrivingBinding b) => connected.Any(d => StringComparer.OrdinalIgnoreCase.Equals(d.Id, b.DeviceId));
        foreach (var lost in controllers.Where(b => !Present(b)).GroupBy(b => b.DeviceId, StringComparer.OrdinalIgnoreCase))
        {
            var product = lost.First().Product;
            var lostOfProduct = controllers.Where(b => !Present(b) && StringComparer.OrdinalIgnoreCase.Equals(b.Product, product)).Select(b => b.DeviceId).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var free = product.Length == 0 ? [] : connected.Where(d => StringComparer.OrdinalIgnoreCase.Equals(d.Product, product) && !stored.Contains(d.Id)).ToList();
            if (lostOfProduct == 1 && free.Count == 1)
            {
                copy.Bindings = [.. copy.Bindings.Select(b => StringComparer.OrdinalIgnoreCase.Equals(b.DeviceId, lost.Key) ? b with { DeviceId = free[0].Id, Device = free[0].Name } : b)];
                retargeted.Add(free[0].Name);
            }
            else missing.Add(lost.First().Device.Length > 0 ? lost.First().Device : lost.Key);
        }
        return (copy, retargeted, missing);
    }

    // The controller-file keys for this launch. Bindings of controllers that are not connected (or
    // past JOY6, or past the codes the game build reads: codeCount, Installations.GameBuild) are left
    // out, with a note; vr selects whether the bindings apply at all.
    internal List<(string Key, string Value)> ControllerKeys(IReadOnlyList<Slot> connected, GameTextFile? profileFile, List<string> notes,
        int codeCount = int.MaxValue)
    {
        var keys = new List<(string, string)>();
        var resolved = this;
        if (Enabled && Bindings.Any(b => b.Controller))
        {
            var (copy, retargeted, missing) = Resolve(connected);
            resolved = copy;
            foreach (var name in retargeted) notes.Add($"Controls: {name} is now known to Windows under another instance; its bindings follow it.");
            foreach (var name in missing) notes.Add($"Controls: {name} is not connected; its bindings were left out (the profile's apply).");
        }
        if (Enabled)
        {
            var axes = new Dictionary<string, DrivingBinding>(StringComparer.Ordinal);
            foreach (var b in resolved.Bindings)
            {
                string value;
                if (b.Unbound) value = ControllerCodes.Format(ControllerCodes.KeyboardDevice, ControllerCodes.EmptyKey);
                else if (b.Keyboard) value = ControllerCodes.Format(ControllerCodes.KeyboardDevice, b.Key);
                else
                {
                    var slot = connected.FirstOrDefault(d => StringComparer.OrdinalIgnoreCase.Equals(d.Id, b.DeviceId));
                    if (slot is null) continue; // reported above
                    var joy = slot.Index + 1;
                    if (joy > ControllerCodes.MaxJoysticks || ControllerCodes.JoystickCode(joy, b.Input) is not { } code)
                    {
                        notes.Add($"Controls: {b.Device} is controller {joy}; rFactor reads only the first {ControllerCodes.MaxJoysticks}. {b.Action} keeps the profile's binding.");
                        continue;
                    }
                    if (code >= codeCount)
                    {
                        notes.Add($"Controls: this rFactor reads JOY1-JOY3 with buttons 1-32 only, not {b.Device} (JOY{joy}) {ControllerCodes.InputLabel(b.Input)}. {b.Action} keeps the profile's binding.");
                        continue;
                    }
                    value = ControllerCodes.Format(ControllerCodes.JoystickDevice, code);
                    if (b.Axis) axes[string.Create(CultureInfo.InvariantCulture, $"Axis [{joy - 1:00}, {ControllerCodes.AxisIndex(b.Input):00}]")] = b;
                }
                keys.Add(("Control - " + b.Action, value));
            }
            // Match a manual rebind. A nonzero Basic Controls value still selects
            // the keyboard or device preset when rFactor opens its Settings page.
            if (profileFile?.Get("Basic Controls") is not null && keys.Any(k => profileFile.Get(k.Item1) is not null))
                keys.Add(("Basic Controls", "0"));
            foreach (var (prefix, b) in axes.OrderBy(a => a.Key, StringComparer.Ordinal))
            {
                keys.Add((prefix + " Center", Number(b.Rest switch { "min" => 0m, "max" => 1m, _ => 0.5m })));
                if (b.DeadZone is { } dead) keys.Add((prefix + " Dead Zone", Number(dead)));
                if (b.Sensitivity is { } sensitivity) keys.Add((prefix + " Sensitivity", Number(sensitivity)));
            }
        }
        if (UseSteering)
        {
            var s = Steering;
            if (s.WheelRange is { } range) keys.Add(("Steering Wheel Range", range.ToString(CultureInfo.InvariantCulture)));
            keys.Add(("Speed Sensitive Steering", Number(s.SpeedSensitive ?? 0)));
            if (s.FeedbackType is { } type) keys.Add(("FFB Device Type", type.ToString(CultureInfo.InvariantCulture)));
            if (s.FeedbackLevel is { } level) keys.Add(("FFB Effects Level", level.ToString(CultureInfo.InvariantCulture)));
            if (s.FeedbackGain is { } gain) keys.Add(("FFB Gain", Number(gain)));
            if (s.FeedbackReversed is { } reversed)
            {
                var current = decimal.TryParse(profileFile?.Get("FFB steer force input max"), NumberStyles.Float, CultureInfo.InvariantCulture, out var max) && max != 0 ? Math.Abs(max) : 11500m;
                keys.Add(("FFB steer force input max", Number(reversed ? -current : current)));
            }
        }
        return keys;
    }

    internal static string Number(decimal value) => value.ToString("0.00000", CultureInfo.InvariantCulture);

    // Both halves of a centred axis must steer; shared pedal axes and digital bindings are left alone.
    internal string? SteeringInput(GameTextFile applied, IReadOnlyList<Slot> connected, int originalRange)
    {
        if (!UseSteering || Steering.WheelRange is not { } target) return null;
        var physical = Steering.PhysicalWheelRange ?? originalRange;
        if (physical <= target) return null;
        var bindings = ProfileBindings(applied);
        if (bindings.GetValueOrDefault("Steer Left") is not (ControllerCodes.JoystickDevice, var leftCode) ||
            bindings.GetValueOrDefault("Steer Right") is not (ControllerCodes.JoystickDevice, var rightCode) ||
            ControllerCodes.Joystick(leftCode) is not { } left || ControllerCodes.Joystick(rightCode) is not { } right ||
            left.Joy != right.Joy || leftCode == rightCode) return null;
        var axis = ControllerCodes.AxisIndex(left.Input);
        if (axis < 0 || axis != ControllerCodes.AxisIndex(right.Input)) return null;
        if (bindings.Any(x => x.Key is not ("Steer Left" or "Steer Right") &&
            x.Value.Device == ControllerCodes.JoystickDevice && ControllerCodes.Joystick(x.Value.Code) is { } other &&
            other.Joy == left.Joy && ControllerCodes.AxisIndex(other.Input) == axis)) return null;
        if (connected.FirstOrDefault(x => x.Index + 1 == left.Joy) is not { } slot || !Guid.TryParse(slot.Id, out var guid)) return null;
        var centerKey = string.Create(CultureInfo.InvariantCulture, $"Axis [{left.Joy - 1:00}, {axis:00}] Center");
        if (ReadNumber(applied, centerKey) is { } center && center != 0.5m) return null;
        return string.Create(CultureInfo.InvariantCulture, $"{guid:B},{axis},{(decimal)physical / target:0.00000}");
    }

    // ---- the profile's controller file ----
    public static string? ControllerFilePath(string game, string profile)
    {
        var player = Installations.PlayerFilePath(game, profile);
        if (!File.Exists(player)) return null;
        var name = GameTextFile.Load(player).Get("Current Control File");
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..") name = "Controller";
        var path = Path.Combine(game, "UserData", profile, name + ".ini");
        return File.Exists(path) ? path : null;
    }

    // The profile's binding of every action ((device, code)), for the binding list.
    public static Dictionary<string, (int Device, int Code)> ProfileBindings(GameTextFile file)
    {
        var result = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        foreach (var key in file.Keys())
            if (key.StartsWith("Control - ", StringComparison.Ordinal) && ControllerCodes.Parse(file.Get(key)) is { } value) result[key[10..]] = value;
        return result;
    }

    // Bindings from an rFactor controller file (a profile's, or a preset in UserData\Controller):
    // keys as they are, JOYn as the controllers connected now. Returns the bindings and what was skipped.
    public static (List<DrivingBinding> Bindings, List<string> Skipped) FromControllerFile(GameTextFile file, IReadOnlyList<Slot> connected)
    {
        List<DrivingBinding> bindings = [];
        List<string> skipped = [];
        foreach (var (action, value) in ProfileBindings(file))
        {
            if (!Actions.Contains(action)) continue;
            if (ControllerCodes.IsEmpty(value)) { bindings.Add(DrivingBinding.None(action)); continue; }
            if (value.Device == ControllerCodes.KeyboardDevice && ControllerCodes.ValidKey(value.Code)) { bindings.Add(DrivingBinding.ForKey(action, value.Code)); continue; }
            if (value.Device == ControllerCodes.JoystickDevice && ControllerCodes.Joystick(value.Code) is { } entry && connected.FirstOrDefault(d => d.Index == entry.Joy - 1) is { } slot)
            {
                var binding = new DrivingBinding { Action = action, DeviceId = slot.Id, Device = slot.Name, Product = slot.Product, Input = entry.Input };
                if (binding.Axis)
                {
                    var prefix = string.Create(CultureInfo.InvariantCulture, $"Axis [{entry.Joy - 1:00}, {ControllerCodes.AxisIndex(entry.Input):00}]");
                    decimal? Read(string name) => decimal.TryParse(file.Get(prefix + name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
                    var center = Read(" Center") ?? 0.5m;
                    binding = binding with
                    {
                        Rest = center <= 0.25m ? "min" : center >= 0.75m ? "max" : "centre",
                        DeadZone = Read(" Dead Zone") is { } dead ? Math.Clamp(dead, 0, 0.5m) : null,
                        Sensitivity = Read(" Sensitivity") is { } sensitivity ? Math.Clamp(sensitivity, 0, 1) : null,
                    };
                }
                bindings.Add(binding);
                continue;
            }
            skipped.Add($"{action}: {ControllerCodes.Describe(value)}");
        }
        return (bindings, skipped);
    }

    public static decimal? ReadNumber(GameTextFile? file, string key) =>
        decimal.TryParse(file?.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
}

// Binding wizard progress, one batch at a time (GRIDAUTOSPORTVR): every batch after the first waits
// for Accept or Skip; only finished batches are kept.
internal sealed class DrivingWizard
{
    private readonly List<DrivingBinding> kept = [], pending = [];
    public IReadOnlyList<DrivingWizardBatch> Batches { get; }
    public int BatchIndex { get; private set; }
    public int Step { get; private set; }
    public int FinishedBatches { get; private set; }
    public bool Asking { get; private set; }
    public bool Done { get; private set; }
    public DrivingWizardBatch Batch => Batches[BatchIndex];
    public string? Action => Asking || Done ? null : Batch.Actions[Step];
    public IReadOnlyList<DrivingBinding> Bindings => kept;

    public DrivingWizard(IReadOnlyList<DrivingWizardBatch> batches)
    {
        if (batches.Count == 0 || batches.Any(b => b.Actions.Length == 0)) throw new ArgumentException("The binding wizard needs actions.", nameof(batches));
        Batches = batches;
    }

    public void Record(DrivingBinding? binding)
    {
        var action = Action ?? throw new InvalidOperationException("The binding wizard is not capturing.");
        if (binding is not null && binding.Action != action) throw new InvalidOperationException("Binding does not match the wizard step.");
        if (binding is not null) pending.Add(binding);
        if (++Step < Batch.Actions.Length) return;
        kept.AddRange(pending); pending.Clear(); ++FinishedBatches; Advance();
    }

    public void Accept()
    {
        if (!Asking) throw new InvalidOperationException("The binding wizard is not asking.");
        Asking = false;
    }

    public void Skip()
    {
        if (!Asking) throw new InvalidOperationException("The binding wizard is not asking.");
        Advance();
    }

    public void Finish() { pending.Clear(); Asking = false; Done = true; }

    private void Advance()
    {
        Step = 0;
        if (BatchIndex + 1 < Batches.Count) { ++BatchIndex; Asking = true; }
        else { Asking = false; Done = true; }
    }
}
