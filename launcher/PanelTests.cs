using System.Text.Json;

namespace RFactor1VR;

// Self-tests of the in-game seat and HUD panel's launcher side (PanelControls.cs): its keys, Xbox
// controller and wheel buttons as settings, where its saves go, and how they reach presets.json.
internal static class PanelTests
{
    private static Action<bool, string> check = (_, _) => { };
    private static void Check(bool condition, string detail) => check(condition, detail);

    public static void Run(string folder, Action<bool, string> report)
    {
        check = report;
        Keys();
        Pad();
        Wheel();
        Targets(folder);
        Saves(folder);
    }

    private static void Keys()
    {
        var keys = PanelKeys.Parse(PanelKeys.Default);
        Check(keys.SequenceEqual([9, 38, 40, 37, 39, 0, 0, 189, 187, 72]) && PanelKeys.Format(keys) == PanelKeys.Default,
            "the panel's default keys are Tab, the arrows, none, none, - and +, H");
        Check(!PanelKeys.TryParse("9,38,40,37,39,0,0,189,187", out _) && !PanelKeys.TryParse("9,38,40,37,0,0,0,189,187,72", out _) &&
              !PanelKeys.TryParse("13,38,40,37,39,0,0,189,187,72", out _) && !PanelKeys.TryParse("9,38,40,37,39,0,0,189,187,38", out _) &&
              !PanelKeys.TryParse("9,38,40,37,39,0,0,189,187,-1", out _),
            "nine keys, an unbound required key, Enter (the panel's own) and a key used twice are refused");
        Check(PanelKeys.TryParse("112,104,98,100,102,103,105,0,0,0", out _), "F1 and the number pad can drive the panel; the optional keys can be none");
        Check(PanelKeys.Label(9) == "Tab" && PanelKeys.Label(0) == "None" && PanelKeys.Label(189) == "-" && PanelKeys.Label(38) == "Up arrow", "panel key labels");
        Check(new Choices().Valid && !(new Choices() with { SeatPanelKeys = "1,2,3" }).Valid && !(new Choices() with { SeatPanelPad = "a" }).Valid &&
              !(new Choices() with { SeatPanelWheel = "[1]" }).Valid, "the panel's settings are checked with the others");
    }

    private static void Pad()
    {
        Check(PanelPad.RendererValue(PanelPad.Default) == "40,1,2,4,8,100,200,10000,20000,4000,1000,2000,8000",
            "the default controller buttons reach the renderer as XInput masks (left stick click, D-pad, LB / RB, LT / RT, X, A, B, Y)");
        Check(!PanelPad.TryParse("ls,up,down,left,right,lb,rb,lt,rt,x,a,b,a", out _) && !PanelPad.TryParse("ls,up", out _) && !PanelPad.TryParse("ls,up,down,left,right,lb,rb,lt,rt,x,a,b,start", out _),
            "a button used twice, too few and unknown buttons are refused");
        Check(PanelPad.RendererValue("none,none,none,none,none,none,none,none,none,none,none,none,none") == "0,0,0,0,0,0,0,0,0,0,0,0,0", "every action can be without a controller button");
    }

    private static void Wheel()
    {
        Check(PanelWheel.Parse("").Length == PanelControls.Count && PanelWheel.Parse("").All(b => b is null) && PanelWheel.Format(new DrivingBinding?[PanelControls.Count]) == "",
            "no wheel buttons is an empty setting");
        var bindings = new DrivingBinding?[PanelControls.Count];
        bindings[0] = new DrivingBinding { Action = "Pause", DeviceId = "{00000000-0000-0000-0000-000000000001}", Device = "Wheel", Product = "{10000000-0000-0000-0000-000000000001}", Input = "B3" };
        bindings[1] = bindings[0]! with { Input = "P0U" };
        var text = PanelWheel.Format(bindings);
        var parsed = PanelWheel.Parse(text);
        Check(parsed[0] is { Input: "B3" } && parsed[1] is { Input: "P0U" } && parsed.Skip(2).All(b => b is null) && new Choices(SeatPanelWheel: text).Valid,
            "wheel buttons and hat directions round-trip");
        var axis = (DrivingBinding?[])bindings.Clone();
        axis[2] = bindings[0]! with { Input = "Y-" };
        Check(!PanelWheel.TryParse(PanelWheel.Format(axis), out _) && !PanelWheel.TryParse("[null]", out _), "an axis, or the wrong count, is refused");
        Check(PanelWheel.Held(bindings, b => b.Input == "P0U") == 2 && PanelWheel.Held(bindings, _ => true) == 3, "held wheel buttons are one bit per action");
    }

    private static void Targets(string folder)
    {
        const string rfm = "Nordschleife.rfm", vehicle = @"GAMEDATA\VEHICLES\A\B.VEH";
        var none = SeatPanelTarget.For([], rfm, vehicle, "Nordschleife 2007", "Porsche #1");
        Check(none == new SeatPanelTarget("NORDSCHLEIFE.RFM", "NORDSCHLEIFE.RFM", "All cars of Nordschleife 2007", "All cars of Nordschleife 2007"),
            "without a car preset the panel saves for all cars of the mod");
        var carSeat = new ModPreset(ModPresets.CarKey(rfm, vehicle), SeatUp: 3, Mirrors: 2);
        var target = SeatPanelTarget.For([new ModPreset("NORDSCHLEIFE.RFM", HudWidth: 90), carSeat], rfm, vehicle, "Nordschleife 2007", "Porsche #1");
        Check(target is { SeatKey: "NORDSCHLEIFE.RFM|GAMEDATA\\VEHICLES\\A\\B.VEH", HudKey: "NORDSCHLEIFE.RFM", SeatFor: "Only Porsche #1", HudFor: "All cars of Nordschleife 2007" },
            "a car with its own seat values gets the seat saves; the HUD still goes to the mod");

        var path = Path.Combine(folder, SeatPanelTarget.FileName);
        File.WriteAllText(path, "# rFactor 1 VR seat panel\nseat -2 4 51\nhud 150 -10 90 7\n");
        Check(SeatPanelTarget.Read(path) is (null, [150, -10, 90, 7]), "a seat value out of range is refused, the HUD is read");
        File.WriteAllText(path, "seat -2 4 6\r\nhud 30 0 90 0\r\nother 1\r\n");
        Check(SeatPanelTarget.Read(path) is ([-2, 4, 6], null), "the seat is read; a HUD closer than 40 cm is refused");
        File.WriteAllText(path, "# nothing\n");
        Check(SeatPanelTarget.Read(path) is null && SeatPanelTarget.Read(Path.Combine(folder, "missing.txt")) is null, "an empty or missing file has nothing to save");

        var applied = target.Apply([new ModPreset("NORDSCHLEIFE.RFM", HudWidth: 90), carSeat], [0, 0, 5], [ModPreset.DefaultHudDistance, 20, 90, 0]);
        var car = applied.Single(p => p.Key == carSeat.Key);
        var mod = applied.Single(p => p.Key == "NORDSCHLEIFE.RFM");
        Check(car is { SeatRight: 0, SeatUp: 0, SeatForward: 5, Mirrors: 2 } && mod is { HudDistance: null, HudDrop: 20, HudWidth: 90, HudRight: null },
            "a car's preset keeps every saved value (they must win over the mod's); in the mod's, the defaults are left unset; the rest of each preset stays");

        Check(SeatPanelTarget.Text("All cars of " + new string('x', 200)) is { Length: 80 } shortened && shortened.EndsWith('\u2026') &&
              SeatPanelTarget.Text("Only A\r\nB") == "Only A B", "what the panel shows is one line, short enough for the renderer");
    }

    private static void Saves(string folder)
    {
        var session = Directory.CreateDirectory(Path.Combine(folder, "session")).FullName;
        ModPresets.Save([new ModPreset("OTHER.RFM", SeatUp: 9), new ModPreset("NORDSCHLEIFE.RFM", Mirrors: 3)]);
        var target = SeatPanelTarget.For(ModPresets.Load(), "Nordschleife.rfm", null, "Nordschleife 2007", null);
        Check(target.Save(session) is null, "no seat-panel.txt, nothing saved");
        var lines = new List<string>();
        using (var watch = SeatPanelSaves.Watch(session, target, line => { lock (lines) lines.Add(line); }))
        {
            File.WriteAllText(Path.Combine(session, SeatPanelTarget.FileName), "seat 1 2 3\nhud 200 5 120 -4\n");
            for (var waited = 0; waited < 40 && watch.Saves == 0; ++waited) Thread.Sleep(100);
            Check(watch.Saves == 1, "a seat-panel.txt written during the session is saved within a second");
        }
        var saved = ModPresets.Load();
        Check(saved.Single(p => p.Key == "NORDSCHLEIFE.RFM") is { SeatRight: 1, SeatUp: 2, SeatForward: 3, HudDistance: 200, HudDrop: null, HudWidth: null, HudRight: -4, Mirrors: 3 } &&
              saved.Single(p => p.Key == "OTHER.RFM").SeatUp == 9, "the panel's values go into presets.json beside the other presets");
        Check(lines.Count == 1 && lines[0].Contains("for all cars of Nordschleife 2007", StringComparison.Ordinal), $"the session log says what was saved ({string.Join(" | ", lines)})");
        var request = new SessionRequest("C:\\game", "Racer", true, [], SeatPanel: target, SeatPanelWheel: new DrivingBinding?[PanelControls.Count]);
        var copy = JsonSerializer.Deserialize<SessionRequest>(JsonSerializer.Serialize(request));
        Check(copy?.SeatPanel == target && copy.SeatPanelWheel?.Length == PanelControls.Count, "the panel's target and wheel buttons reach the session supervisor");
        File.Delete(ModPresets.PathFor);
    }
}
