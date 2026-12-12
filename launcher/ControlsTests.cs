using System.Text;

namespace RFactor1VR;

// Self-tests of the Controls tab's model (rFactor1VR.exe --self-test): rFactor's binding codes, the
// launcher bindings and their validation, the controller-file keys for a session (devices found,
// re-plugged or missing), the session-only edit and its restore, presets, capture, recentring.
internal static class ControlsTests
{
    private static Action<bool, string> check = (_, _) => { };

    public static void Run(string folder, Action<bool, string> report, string? game = null)
    {
        check = report;
        Codes();
        Model(folder);
        Keys();
        Session(folder);
        Presets();
        Capture();
        Recentre();
        if (game is not null) GameNames(game);
    }

    private static void Check(bool condition, string detail) => check(condition, detail);

    private static void Codes()
    {
        Check(ControllerCodes.Count == 577, "rFactor's input-name table has 577 codes");
        var expected = new Dictionary<int, string>
        {
            [1] = "JOY1 X+", [2] = "JOY1 X-", [4] = "JOY1 Y-", [12] = "JOY1 RZ-", [13] = "JOY1 B1", [29] = "JOY1 B17", [30] = "JOY2 X+", [42] = "JOY2 B1",
            [58] = "JOY1 B18", [70] = "JOY1 P0U", [85] = "JOY1 P3L", [86] = "JOY2 P0U", [102] = "JOY1 S0+", [105] = "JOY1 S1-", [109] = "JOY2 S1-",
            [110] = "JOY3 X+", [122] = "JOY3 B1", [138] = "JOY3 P0U", [157] = "JOY3 S1-", [158] = "JOY1 B30", [161] = "JOY2 B17", [177] = "JOY3 B17",
            [182] = "JOY3 B22", [188] = "JOY3 B28", [192] = "JOY3 B32", [193] = "JOY1 B33", [225] = "JOY2 B33", [257] = "JOY3 B33", [289] = "JOY4 X+",
            [301] = "JOY4 S0+", [305] = "JOY4 P0U", [321] = "JOY4 B1", [385] = "JOY5 X+", [481] = "JOY6 X+", [513] = "JOY6 B1", [576] = "JOY6 B64",
        };
        Check(expected.All(p => ControllerCodes.JoystickName(p.Key) == p.Value), "the codes match the game's table (182 and 188 are JOY3's B22 and B28)");
        var all = Enumerable.Range(1, 6).SelectMany(joy => ControllerCodes.Axes.SelectMany(a => new[] { a + "+", a + "-" })
            .Concat(Enumerable.Range(0, 16).Select(i => ControllerCodes.HatInput(i / 4, i % 4))).Concat(Enumerable.Range(0, 64).Select(ControllerCodes.ButtonInput))
            .Select(input => ControllerCodes.JoystickCode(joy, input))).ToList();
        Check(all.Count == 576 && all.All(c => c is not null) && all.Distinct().Count() == 576, "every input of JOY1-JOY6 has its own code");
        Check(ControllerCodes.JoystickCode(7, "X+") is null && ControllerCodes.JoystickCode(1, "B65") is null && !ControllerCodes.ValidInput("B65") && !ControllerCodes.ValidInput("P4U"),
            "inputs past JOY6 or B64 have no code");
        Check(ControllerCodes.Parse("(1, 105)") == (1, 105) && ControllerCodes.Parse(" ( 0 ,30 ) ") == (0, 30) && ControllerCodes.Parse("1, 2") is null && ControllerCodes.Format(1, 2) == "(1, 2)",
            "binding values parse and format as rFactor writes them");
        Check(ControllerCodes.IsEmpty((0, 89)) && ControllerCodes.Describe((0, 89)) == "Not bound" && ControllerCodes.Describe((1, 2)) == "JOY1 X axis −" &&
              ControllerCodes.Describe((1, 105), j => j == 1 ? "Wheel" : null) == "JOY1 Slider 2 − (Wheel)", "bindings are described for the list");
        Check(ControllerCodes.KeyFromVirtualKey((int)System.Windows.Forms.Keys.A) == 30 && ControllerCodes.KeyFromVirtualKey((int)System.Windows.Forms.Keys.Delete) == 0xD3 &&
              ControllerCodes.KeyFromVirtualKey((int)System.Windows.Forms.Keys.Up) == 0xC8 && ControllerCodes.KeyFromVirtualKey((int)System.Windows.Forms.Keys.NumPad8) == 0x48 &&
              ControllerCodes.KeyFromVirtualKey((int)System.Windows.Forms.Keys.Pause) == 0xC5, "Windows keys become DirectInput key codes (extended keys + 0x80)");
        Check(ControllerCodes.KeyFromMessage(System.Windows.Forms.Keys.Return, (0x1CL << 16) | (1L << 24)) == 0x9C && ControllerCodes.KeyFromMessage(System.Windows.Forms.Keys.Return, 0x1CL << 16) == 0x1C,
            "the numpad's Enter and the main Enter are told apart");
        Check(!ControllerCodes.ValidKey(89) && ControllerCodes.KeyName(30).Length > 0, "the empty marker (89) is not a bindable key");
        var steam = Installations.SupportedBuilds.Single(b => b.Steam);
        var retail = Installations.SupportedBuilds.Single(b => !b.Steam);
        Check(steam.ControllerCodes == ControllerCodes.Count && retail.ControllerCodes == 193 && ControllerCodes.JoystickName(retail.ControllerCodes - 1) == "JOY3 B32",
            "the 2007 build reads the Steam table's first 193 codes (JOY1-JOY3, buttons 1-32)");
    }

    private static DrivingBinding Pad(string action, string input, string id = "{00000000-0000-0000-0000-000000000002}") =>
        new() { Action = action, DeviceId = id, Device = "Pad", Product = "{10000000-0000-0000-0000-000000000002}", Input = input, Rest = ControllerCodes.IsAxis(input) ? "centre" : "" };

    private static DrivingBinding Wheel(string action, string input, string rest = "centre") =>
        new() { Action = action, DeviceId = "{00000000-0000-0000-0000-000000000001}", Device = "Wheel", Product = "{10000000-0000-0000-0000-000000000001}", Input = input, Rest = ControllerCodes.IsAxis(input) ? rest : "" };

    private static readonly DrivingControls.Slot WheelSlot = new(0, "{00000000-0000-0000-0000-000000000001}", "{10000000-0000-0000-0000-000000000001}", "Wheel");
    private static readonly DrivingControls.Slot PadSlot = new(1, "{00000000-0000-0000-0000-000000000002}", "{10000000-0000-0000-0000-000000000002}", "Pad");

    private static bool Refused(DrivingControls controls)
    {
        try { controls.Validate(); return false; } catch (IOException) { return true; }
    }

    private static void Model(string folder)
    {
        Check(DrivingControls.Actions.Length == 141 && DrivingControls.Actions.Distinct().Count() == 141, "the 141 rFactor controls are listed once each");
        var wizard = DrivingControls.WizardBatches.SelectMany(b => b.Actions).ToList();
        Check(wizard.All(DrivingControls.Actions.Contains) && wizard.Distinct().Count() == wizard.Count, "the wizard's sets name known controls, each once");
        Check(Refused(new DrivingControls { Bindings = [DrivingBinding.ForKey("Fly", 30)] }), "an unknown control is refused");
        Check(Refused(new DrivingControls { Bindings = [DrivingBinding.ForKey("Horn", 30), DrivingBinding.ForKey("Horn", 31)] }), "a control bound twice is refused");
        Check(Refused(new DrivingControls { Bindings = [DrivingBinding.ForKey("Horn", 89)] }), "the empty key code cannot be bound");
        Check(Refused(new DrivingControls { Bindings = [Wheel("Horn", "B99")] }), "a button past B64 is refused");
        Check(Refused(new DrivingControls { Bindings = [Wheel("Steer Left", "X-") with { DeadZone = 0.9m }] }), "a dead zone past 50% is refused");
        Check(Refused(new DrivingControls { Bindings = [Wheel("Steer Left", "X-"), Wheel("Steer Right", "X+") with { Sensitivity = 0.7m }] }), "two controls on one axis must share its settings");
        Check(Refused(new DrivingControls { Steering = new() { WheelRange = 5000 } }), "a wheel range out of range is refused");

        var controls = new DrivingControls { Enabled = true };
        controls.Assign(Wheel("Steer Left", "X-") with { DeadZone = 0.02m, Sensitivity = 0.6m });
        controls.Assign(Wheel("Steer Right", "X+"));
        Check(controls.For("Steer Right") is { DeadZone: 0.02m, Sensitivity: 0.6m }, "a new binding on a bound axis takes that axis's settings");
        controls.SetAxis(controls.For("Steer Left")!, "centre", 0.05m, null);
        Check(controls.For("Steer Right") is { DeadZone: 0.05m, Sensitivity: null }, "axis settings change for every control on the axis");
        controls.Assign(Wheel("Steer Left", "X+"));
        Check(controls.Problems().Count == 1 && controls.Bindings.Count(b => b.Action == "Steer Left") == 1, "one input per control; left and right on one direction is a problem");
        controls.Assign(Wheel("Steer Left", "X-"));
        controls.Assign(DrivingBinding.None("Horn"));
        controls.Assign(DrivingBinding.ForKey("Pit Request", 31));
        controls.UseSteering = true; controls.Steering = new() { WheelRange = 900, FeedbackGain = 0.8m };
        var path = Path.Combine(folder, "controls.json");
        controls.SaveFile(path);
        var loaded = DrivingControls.LoadFile(path);
        Check(loaded.Enabled && loaded.UseSteering && loaded.Bindings.SequenceEqual(controls.Bindings) && loaded.Steering == controls.Steering, "the launcher's controls round-trip");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"Pit Request\"", "\"Pit Lane\""));
        var bad = false;
        try { DrivingControls.LoadFile(path); } catch (IOException) { bad = true; }
        Check(bad, "a controls file with an unknown control is refused");
        Check(new DrivingControls { Enabled = true }.AppliesTo(true) && !new DrivingControls { Enabled = true }.AppliesTo(false) &&
              new DrivingControls { UseSteering = true, AlsoFlat = true }.AppliesTo(false) && !new DrivingControls().AppliesTo(true),
            "the controls apply to VR launches, and to the others only when asked");
    }

    private static Dictionary<string, string> KeysOf(DrivingControls controls, IReadOnlyList<DrivingControls.Slot> slots, List<string> notes, GameTextFile? file = null) =>
        controls.ControllerKeys(slots, file, notes).ToDictionary(k => k.Key, k => k.Value);

    private static void Keys()
    {
        var controls = new DrivingControls
        {
            Enabled = true,
            Bindings = [Wheel("Steer Left", "X-"), Wheel("Steer Right", "X+"), Wheel("Accelerate", "Y-", "max") with { DeadZone = 0.05m }, Wheel("Clutch In", "S1-", "max"),
                Pad("Shift Up", "B5"), Pad("Shift Down", "P0L"), DrivingBinding.ForKey("Pit Request", 31), DrivingBinding.None("Horn")],
        };
        var notes = new List<string>();
        var keys = KeysOf(controls, [WheelSlot, PadSlot], notes);
        Check(keys["Control - Steer Left"] == "(1, 2)" && keys["Control - Steer Right"] == "(1, 1)" && keys["Control - Accelerate"] == "(1, 4)" &&
              keys["Control - Clutch In"] == "(1, 105)", "wheel bindings become JOY1 codes (G27-like: X-, X+, Y-, S1-)");
        Check(keys["Control - Shift Up"] == "(1, 46)" && keys["Control - Shift Down"] == "(1, 89)", "the second controller's inputs are JOY2 codes");
        Check(keys["Control - Pit Request"] == "(0, 31)" && keys["Control - Horn"] == "(0, 89)", "keys and cleared controls");
        Check(keys["Axis [00, 00] Center"] == "0.50000" && keys["Axis [00, 01] Center"] == "1.00000" && keys["Axis [00, 01] Dead Zone"] == "0.05000" &&
              keys["Axis [00, 07] Center"] == "1.00000" && !keys.ContainsKey("Axis [00, 00] Dead Zone") && !keys.ContainsKey("Axis [01, 00] Center"),
            "axis settings follow the bound axes (a pedal resting at its maximum uses the whole travel)");
        Check(notes.Count == 0, "nothing to report with every controller connected");

        notes.Clear();
        keys = KeysOf(controls, [new DrivingControls.Slot(0, "{00000000-0000-0000-0000-0000000000FF}", WheelSlot.Product, "Wheel"), PadSlot with { Index = 1 }], notes);
        Check(keys["Control - Steer Left"] == "(1, 2)" && notes.Count == 1 && notes[0].Contains("another instance"), "a wheel Windows re-registered keeps its bindings");
        notes.Clear();
        keys = KeysOf(controls, [PadSlot with { Index = 0 }], notes);
        Check(!keys.ContainsKey("Control - Steer Left") && keys["Control - Shift Up"] == "(1, 17)" && notes.Count == 1 && notes[0].Contains("Wheel is not connected"),
            "an unplugged wheel's bindings are left out; the pad, now JOY1, gets JOY1 codes");
        notes.Clear();
        keys = KeysOf(controls, [WheelSlot, PadSlot with { Index = 6 }], notes);
        Check(!keys.ContainsKey("Control - Shift Up") && notes.Any(n => n.Contains("first 6")), "a seventh controller cannot be bound");
        notes.Clear();
        var past = new DrivingControls { Enabled = true, Bindings = [Wheel("Steer Left", "X-"), Pad("Shift Up", "B33"), Pad("Shift Down", "B32")] };
        keys = past.ControllerKeys([WheelSlot, PadSlot with { Index = 3 }], null, notes, 193).ToDictionary(k => k.Key, k => k.Value);
        Check(keys["Control - Steer Left"] == "(1, 2)" && !keys.ContainsKey("Control - Shift Up") && !keys.ContainsKey("Control - Shift Down") &&
              notes.Count == 2 && notes.All(n => n.Contains("JOY1-JOY3")), "the 2007 build: JOY4 and buttons past 32 are left out, with a note");
        notes.Clear();
        keys = past.ControllerKeys([WheelSlot, PadSlot with { Index = 2 }], null, notes, 193).ToDictionary(k => k.Key, k => k.Value);
        Check(keys["Control - Shift Down"] == "(1, 192)" && !keys.ContainsKey("Control - Shift Up") && notes.Count == 1, "the 2007 build: JOY3 B32 is its last code");

        var steering = new DrivingControls { UseSteering = true, Steering = new() { WheelRange = 900, SpeedSensitive = 0.25m, FeedbackType = 1, FeedbackLevel = 4, FeedbackGain = 0.75m, FeedbackReversed = true } };
        var file = GameTextFile.Parse(Encoding.ASCII.GetBytes("FFB steer force input max=\"11500.00000\" // c\r\n"));
        keys = KeysOf(steering, [], notes, file);
        Check(keys["Steering Wheel Range"] == "900" && keys["Speed Sensitive Steering"] == "0.25000" && keys["FFB Device Type"] == "1" && keys["FFB Effects Level"] == "4" &&
              keys["FFB Gain"] == "0.75000" && keys["FFB steer force input max"] == "-11500.00000" && !keys.Keys.Any(k => k.StartsWith("Control - ")),
            "steering and force feedback, reversed by the sign of the profile's input max; no bindings when they are off");
        steering.Steering = new() { PhysicalWheelRange = 900, WheelRange = 450 };
        var paired = GameTextFile.Parse(Encoding.ASCII.GetBytes("Control - Steer Left=\"(1, 2)\"\r\nControl - Steer Right=\"(1, 1)\"\r\nControl - Accelerate=\"(1, 3)\"\r\n"));
        Check(KeysOf(steering, [], notes)["Speed Sensitive Steering"] == "0.00000", "launcher steering starts with speed sensitivity disabled");
        Check(steering.SteeringInput(paired, [WheelSlot], 270) == WheelSlot.Id + ",0,2.00000" &&
            steering.SteeringInput(paired, [PadSlot], 270) is null, "half the physical range doubles input on the bound controller only");
        paired.Set("Control - Accelerate", "(1, 1)");
        Check(steering.SteeringInput(paired, [WheelSlot], 270) is null, "a shared pedal axis is never rescaled");
    }

    private const string ControllerSample =
        "//[[gMa1.002f (c)2007    ]] [[            ]]\r\n[CONTROLS]\r\n[ Basic Controls ]\r\nBasic Controls=\"1\"\r\n[ General Controls ]\r\nSpeed Sensitive Steering=\"0.60000\"\r\n" +
        "Steering Wheel Range=\"270\" // Degrees of rotation of in-game steering wheel\r\n\r\n[ Joystick ]\r\n" +
        "Axis [00, 00] Dead Zone=\"0.00000\" // Controller 1 X\r\nAxis [00, 00] Sensitivity=\"0.50000\"\r\nAxis [00, 00] Center=\"0.50000\" // 0.0=min\r\n" +
        "Axis [00, 01] Dead Zone=\"0.00000\" // Controller 1 Y\r\nAxis [00, 01] Sensitivity=\"0.50000\"\r\nAxis [00, 01] Center=\"0.50000\"\r\n\r\n[ Input ]\r\n" +
        "Control - Accelerate=\"(0, 30)\"\r\nControl - Brake=\"(0, 44)\"\r\nControl - Steer Left=\"(0, 51)\"\r\nControl - Steer Right=\"(0, 52)\"\r\n" +
        "Control - Shift Up=\"(0, 56)\"\r\nControl - Pause=\"(0, 25)\"\r\nControl - Passenger Select=\"(0, 25)\"\r\nControl - Horn=\"(0, 89)\"\r\n\r\n" +
        "[ Force Feedback ]\r\nFFB Device Type=\"0\" // Type of FFB controller\r\nFFB Gain=\"1.00000\" // Strength\r\n";

    private static void Session(string folder)
    {
        var game = Directory.CreateDirectory(Path.Combine(folder, "game")).FullName;
        var profileFolder = Directory.CreateDirectory(Path.Combine(game, "UserData", "Racer")).FullName;
        File.WriteAllText(Path.Combine(profileFolder, "Racer.PLR"), "[DRIVER]\r\nCurrent Control File=\"Wheel setup\"\r\n", Encoding.ASCII);
        var controllerPath = Path.Combine(profileFolder, "Wheel setup.ini");
        var original = Encoding.ASCII.GetBytes(ControllerSample);
        File.WriteAllBytes(controllerPath, original);
        Check(DrivingControls.ControllerFilePath(game, "Racer") == controllerPath, "the controller file follows the profile's Current Control File");

        var controls = new DrivingControls
        {
            Enabled = true, UseSteering = true, Steering = new() { WheelRange = 900, FeedbackType = 1 },
            Bindings = [Wheel("Steer Left", "X-"), Wheel("Steer Right", "X+"), Wheel("Accelerate", "Y-", "max"), DrivingBinding.ForKey("Shift Up", 0xC8), DrivingBinding.None("Pause")],
        };
        var request = new SessionRequest(game, "Racer", true, new Dictionary<string, string>());
        var journal = new SessionJournal(SessionJournal.CurrentVersion, game, DateTime.UtcNow, true, "Racer", SessionJournal.Staging, 0, null, [], [], []);
        var log = new List<string>(); var warnings = new List<string>();
        var noPad = new DrivingControls { Enabled = true, Bindings = [Pad("Shift Up", "B5")] };
        Check(!KeysOf(noPad, [], [], GameTextFile.Load(controllerPath)).ContainsKey("Basic Controls"),
            "an unplugged device alone does not displace the profile preset");
        GameSession.ApplyControls(request, controls, journal, log.Add, warnings, [WheelSlot]);
        var applied = GameTextFile.Load(controllerPath);
        Check(applied.Get("Basic Controls") == "0", "Settings sees the session bindings as Custom");
        Check(applied.Get("Control - Steer Left") == "(1, 2)" && applied.Get("Control - Accelerate") == "(1, 4)" && applied.Get("Control - Shift Up") == "(0, 200)" &&
              applied.Get("Control - Pause") == "(0, 89)" && applied.Get("Control - Brake") == "(0, 44)" && applied.Get("Axis [00, 01] Center") == "1.00000" &&
              applied.Get("Steering Wheel Range") == "900" && applied.Get("FFB Device Type") == "1", "a session writes the launcher's controls into the profile's file; the rest stays");
        Check(SessionJournal.Load(game) is { } saved && saved.Keys.Count == journal.Keys.Count && journal.Keys.All(k => k.File == Path.Combine("UserData", "Racer", "Wheel setup.ini")),
            "every changed key is journaled before the file is written");
        Check(File.ReadAllText(controllerPath).Contains("Steering Wheel Range=\"900\" // Degrees of rotation"), "comments stay on changed lines");

        var restored = journal.Restore();
        Check(restored.Count == 0 && File.ReadAllBytes(controllerPath).SequenceEqual(original), "after the session the controller file is byte-identical to before");

        GameSession.ApplyControls(request, controls, journal = journal with { Keys = [] }, log.Add, warnings, [WheelSlot]);
        var changed = GameTextFile.Load(controllerPath);
        changed.Set("Control - Shift Up", "(1, 17)"); // rebound in the game's menu during the session
        File.WriteAllBytes(controllerPath, changed.ToBytes());
        var kept = journal.Restore();
        var after = GameTextFile.Load(controllerPath);
        Check(kept.Count == 1 && kept[0].Contains("Shift Up") && after.Get("Basic Controls") == "0" &&
              after.Get("Control - Shift Up") == "(1, 17)" && after.Get("Control - Steer Left") == "(0, 51)",
            "a control the player rebound in the game during the session keeps the new binding; the others go back");
        SessionJournal.Delete(game);

        File.Delete(controllerPath);
        warnings.Clear();
        GameSession.ApplyControls(request, controls, journal with { Keys = [] }, log.Add, warnings, [WheelSlot]);
        Check(warnings.Count == 1 && !File.Exists(controllerPath), "a profile without a controller file yet is left alone, with a note");
    }

    private static void Presets()
    {
        var preset = GameTextFile.Parse(Encoding.ASCII.GetBytes(
            "Axis [00, 01] Dead Zone=\"0.04000\"\r\nAxis [00, 01] Sensitivity=\"0.50345\"\r\nAxis [00, 01] Center=\"1.00000\"\r\n" +
            "Control - Accelerate=\"(1, 4)\"\r\nControl - Steer Left=\"(1, 2)\"\r\nControl - Shift Up=\"(1, 47)\"\r\nControl - Pause=\"(0, 25)\"\r\nControl - Horn=\"(0, 89)\"\r\nControl - Warp=\"(0, 3)\"\r\n"));
        var (bindings, skipped) = DrivingControls.FromControllerFile(preset, [WheelSlot]);
        var accelerate = bindings.FirstOrDefault(b => b.Action == "Accelerate");
        Check(accelerate is { DeviceId: "{00000000-0000-0000-0000-000000000001}", Input: "Y-", Rest: "max", DeadZone: 0.04m } && accelerate.Sensitivity == 0.50345m,
            "a preset's pedal comes with its axis settings (Center 1 is a pedal resting at its maximum)");
        Check(bindings.Any(b => b is { Action: "Pause", Keyboard: true, Key: 25 }) && bindings.Any(b => b is { Action: "Horn", Unbound: true }) &&
              !bindings.Any(b => b.Action == "Warp"), "keys and empty controls are taken; unknown controls are not");
        Check(skipped.Count == 1 && skipped[0].StartsWith("Shift Up", StringComparison.Ordinal), "a binding of a controller that is not connected (JOY2) is left out and reported");
        var taken = new DrivingControls { Enabled = true, Bindings = bindings };
        Check(!Refused(taken), "bindings taken from a preset are valid launcher bindings");
    }

    private static DrivingInput.Sample Sample(Action<DrivingInput.Sample>? change = null)
    {
        var sample = DrivingInput.Sample.Empty();
        sample.Connected = 1; sample.Axes = 0b111;
        change?.Invoke(sample);
        return sample;
    }

    private static void Capture()
    {
        var device = new DrivingInput.Device(0, WheelSlot.Id, "Wheel", WheelSlot.Product);
        var rest = Sample(s => s.Values[1] = 1f); // a pedal resting at its maximum on Y
        Check(DrivingInput.Detect("Steer Left", device, rest, Sample(s => { s.Values[0] = -0.6f; s.Values[1] = 1f; })) is { Input: "X-", Rest: "centre" }, "steering left binds X-");
        Check(DrivingInput.Detect("Accelerate", device, rest, Sample(s => s.Values[1] = -0.9f)) is { Input: "Y-", Rest: "max" }, "a pedal pressed from its maximum binds Y- resting at max");
        Check(DrivingInput.Detect("Shift Up", device, rest, Sample(s => { s.Values[1] = 1f; s.Buttons[4] = 1; })) is { Input: "B5" }, "the fifth button is B5");
        Check(DrivingInput.Detect("Pit Menu Up", device, rest, Sample(s => { s.Values[1] = 1f; s.Pov[0] = 9000; })) is { Input: "P0R" }, "a hat pushed right is P0R");
        Check(DrivingInput.Detect("Pit Menu Up", device, rest, Sample(s => { s.Values[1] = 1f; s.Pov[0] = 4500; })) is null, "a diagonal hat binds nothing");

        // How far a binding is pressed, for Edit bindings to light it up.
        var steer = new DrivingBinding { Action = "Steer Left", DeviceId = WheelSlot.Id, Input = "X-", Rest = "centre" };
        Check(Math.Abs(DrivingInput.Level(steer, Sample(s => s.Values[0] = -0.62f)) - 0.62) < 0.001 && DrivingInput.Level(steer, Sample(s => s.Values[0] = 0.5f)) == 0,
            "a steering half is pressed by how far it is turned, and not at all the other way");
        var pedal = new DrivingBinding { Action = "Accelerate", DeviceId = WheelSlot.Id, Input = "Y-", Rest = "max" };
        Check(DrivingInput.Level(pedal, Sample(s => s.Values[1] = 1f)) == 0 && Math.Abs(DrivingInput.Level(pedal, Sample(s => s.Values[1] = 0f)) - 0.5) < 0.001 &&
              DrivingInput.Level(pedal, Sample(s => s.Values[1] = -1f)) == 1, "a pedal resting at its maximum is pressed over its whole travel");
        var floor = pedal with { Input = "Y+", Rest = "min" };
        Check(DrivingInput.Level(floor, Sample(s => s.Values[1] = -1f)) == 0 && Math.Abs(DrivingInput.Level(floor, Sample(s => s.Values[1] = 0.5f)) - 0.75) < 0.001,
            "a pedal resting at its minimum too");
        var button = new DrivingBinding { Action = "Shift Up", DeviceId = WheelSlot.Id, Input = "B5" };
        Check(DrivingInput.Level(button, Sample(s => s.Buttons[4] = 1)) == 1 && DrivingInput.Level(button, Sample()) == 0, "a button is pressed while held");
        var noAxis = Sample(s => s.Values[0] = -1f);
        noAxis.Axes = 0; // a struct: set here, not in the lambda
        Check(DrivingInput.Level(steer, DrivingInput.Sample.Empty()) == 0 && DrivingInput.Level(steer, noAxis) == 0,
            "a missing controller or axis presses nothing");

        var capture = new DrivingCapture(device, "Shift Up");
        long now = 0;
        void Feed(DrivingInput.Sample sample, int milliseconds) { for (var t = 0; t < milliseconds; t += 40) capture.Update(sample, now += 40); }
        Feed(Sample(s => s.Buttons[2] = 1), 800); // B3 held from the start
        Feed(Sample(s => s.Buttons[2] = 1), 200);
        Check(capture.Completed is null && capture.Detected is null, "a button held since the start is not a gesture");
        Feed(Sample(), 200);
        Feed(Sample(s => s.Buttons[6] = 1), 120);
        Feed(Sample(), 240);
        Check(capture.Completed is { Input: "B7" }, "a press and release binds that button");
        Check(DrivingInput.Down(Pad("Pause", "P1D"), Sample(s => s.Pov[1] = 18000)) && !DrivingInput.Down(Pad("Pause", "B1"), Sample()), "pressed buttons and hats are seen");
    }

    private static void Recentre()
    {
        Check(RecenterShortcut.Valid(0x2E, RecenterShortcut.Ctrl) && RecenterShortcut.Valid(0x79, 0) && RecenterShortcut.Valid(0, 0) && RecenterShortcut.Valid('R', RecenterShortcut.Ctrl | RecenterShortcut.Shift),
            "Ctrl+Delete, F10, none and Ctrl+Shift+R are shortcuts");
        Check(!RecenterShortcut.Valid(115, RecenterShortcut.Alt) && !RecenterShortcut.Valid(9, RecenterShortcut.Alt) && !RecenterShortcut.Valid(0x2E, RecenterShortcut.Ctrl | RecenterShortcut.Alt) &&
              !RecenterShortcut.Valid(13, 0) && !RecenterShortcut.Valid(0, RecenterShortcut.Ctrl) && !RecenterShortcut.Valid(0x5B, 0), "Alt+F4, Alt+Tab, Ctrl+Alt+Delete, plain Enter and the Windows key are refused");
        Check(RecenterShortcut.Label(0x2E, 1) == "Ctrl+Delete" && RecenterShortcut.Label(0x79, 6) == "Alt+Shift+F10" && RecenterShortcut.Label(0x67, 0) == "Num 7", "shortcut labels");
        var profile = new Dictionary<string, (int, int)> { ["Look Back"] = (0, 0xD3), ["Rear Look"] = (0, 0xD3), ["Horn"] = (0, 30) };
        Check(RecenterShortcut.GameConflicts(0x2E, profile, null).SequenceEqual(["Rear Look"]), "a profile control on the shortcut's key is reported");
        Check(RecenterShortcut.GameConflicts(0x2E, profile, new DrivingControls { Enabled = true, Bindings = [DrivingBinding.ForKey("Rear Look", 48)] }).Count == 0,
            "a launcher binding that moves the control off the key clears the conflict");
        var edge = new RecenterEdge();
        Check(!edge.Update(true, true) && !edge.Update(true, false) && edge.Update(true, true) && !edge.Update(true, true) && !edge.Update(false, false) && !edge.Update(true, true),
            "one recentre per press, and none for a button held while the controller (re)appears");
        var axisRefused = false;
        try { DeviceRecenter.Validate(Wheel("Pause", "X+")); } catch (IOException) { axisRefused = true; }
        Check(axisRefused && DeviceRecenter.EventName(42) == "Local\\rFactor1VR.Recenter.42", "recentring takes a button or hat; the event is the supervisor's");
        var choices = new Choices(RecenterKey: 0x79, RecenterModifiers: 0, RecenterButton: Wheel("Pause", "B3"));
        Check(choices.Valid && !(choices with { RecenterButton = Wheel("Pause", "Y-") }).Valid && !(choices with { RecenterModifiers = RecenterShortcut.Alt, RecenterKey = 115 }).Valid,
            "the recentre settings are checked with the others");
        var request = LaunchPlanDriving(new DrivingControls { Enabled = true, Bindings = [DrivingBinding.ForKey("Horn", 30)] });
        Check(request.Vr is { } vr && vr.Bindings.Count == 1 && request.Flat is null, "the controls reach VR launches only, unless asked");
    }

    private static (DrivingControls? Vr, DrivingControls? Flat) LaunchPlanDriving(DrivingControls controls) =>
        (controls.AppliesTo(true) ? controls.Copy() : null, controls.AppliesTo(false) ? controls.Copy() : null);

    // The 2007 profile predates the two FOV actions and six music controls.
    private static void GameNames(string game)
    {
        var profile = Installations.Profiles(game).FirstOrDefault();
        if (profile is null || DrivingControls.ControllerFilePath(game, profile) is not { } path) return;
        var bindings = DrivingControls.ProfileBindings(GameTextFile.Load(path));
        var expected = DrivingControls.Actions.ToHashSet();
        if (Installations.Build(game) is { Steam: false })
            expected.ExceptWith(["Increase Vertical FOV", "Decrease Vertical FOV", "Play Music", "Pause Music",
                "Play Next Song", "Play Previous Song", "Music Volume Up", "Music Volume Down"]);
        Check(expected.SetEquals(bindings.Keys), $"{path}: its controls match this game build ({bindings.Count})");
        foreach (var preset in Directory.EnumerateFiles(Path.Combine(game, "UserData", "Controller"), "*.ini"))
        {
            var file = GameTextFile.Load(preset);
            var unknown = DrivingControls.ProfileBindings(file).Keys.Where(a => !DrivingControls.Actions.Contains(a)).ToList();
            Check(unknown.Count == 0, $"{Path.GetFileName(preset)}: every control is known ({string.Join(", ", unknown)})");
            var (taken, _) = DrivingControls.FromControllerFile(file, [WheelSlot, PadSlot]);
            Check(!Refused(new DrivingControls { Enabled = true, Bindings = taken }), $"{Path.GetFileName(preset)}: its bindings are valid launcher bindings");
        }
    }
}
