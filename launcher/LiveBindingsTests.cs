namespace RFactor1VR;

internal static class LiveBindingsTests
{
    internal static void Run(string output, Action<bool, string> check)
    {
        var game = Path.Combine(output, "live-bindings");
        var profile = Path.Combine(game, "UserData", "Tester");
        SafeFiles.WriteAtomically(Path.Combine(profile, "Tester.PLR"), "Current Control File=\"Wheel setup\"\n");
        var path = Path.Combine(profile, "Wheel setup.ini");
        SafeFiles.WriteAtomically(path, """
            [ Input ]
            Control - Shift Up="(0, 200)"
            Control - Brake="(0, 44)"
            Control - Accelerate="(1, 4)"
            Control - Steer Left="(1, 1)"
            Control - Headlights="(0, 89)"
            Control - Pause="(0, 25)"
            Control - Passenger Select="(0, 25)"
            Control - Unlisted="(0, 50)"
            """);
        var request = new SessionRequest(game, "Tester", true, [], RecenterKey: (int)Keys.Delete, Video: new(LiveFilters: true));
        var env = new Dictionary<string, string?>();
        var warnings = new List<string>();
        string[] Stage(string folder, SessionRequest launch)
        {
            LiveBindings.Stage(launch, folder, env, _ => { }, warnings);
            var file = Path.Combine(folder, LiveBindings.Manifest);
            return File.Exists(file) ? File.ReadAllLines(file) : [];
        }
        check(Stage(Path.Combine(game, "off"), request).Length == 0, "No live bindings without Apps");
        env["RF1VR_APPS"] = "4";
        env[LiveFilters.Flag] = "1";
        check(Stage(Path.Combine(game, "showroom"), request with { ProxyEnvironment = new() { ["RF1VR_SHOWROOM_PREVIEW"] = "1" } }).Length == 0,
            "No live bindings for the showroom");
        check(Stage(Path.Combine(game, "missing"), request with { Profile = "Missing" }).Length == 0, "No controller file is created by Apps");
        var desktop = Stage(Path.Combine(game, "desktop"), request with { Vr = false });
        check(desktop[1] == "44\tBrake" && desktop[2] == "200\tShift Up" && !desktop.Contains("211\t-"),
            "Only unique keyboard bindings are editable, in Controls order. Desktop leaves the VR shortcut free");

        var controller = GameTextFile.Load(path);
        var driving = new DrivingControls { Enabled = true, Bindings = [DrivingBinding.ForKey("Accelerate", 30)] };
        foreach (var (key, value) in driving.ControllerKeys([], controller, [])) controller.Set(key, value);
        SafeFiles.WriteAtomically(path, controller.ToBytes());
        var rows = Stage(game, request);
        check(rows[0] == $"RF1KEY1 {rows.Length-1}" && rows.Skip(1).Take(3).SequenceEqual(["30\tAccelerate", "44\tBrake", "200\tShift Up"]) &&
            rows.Skip(4).All(r => r.EndsWith("\t-")) && rows.Contains("25\t-") && rows.Contains("50\t-") && !rows.Contains("89\t-"),
            "Apps see staged controls. Shared and unknown bindings stay occupied, and empty bindings stay unbound");
        check(new[] { Keys.F, Keys.C, Keys.Tab, Keys.Delete }.All(k => rows.Contains($"{ControllerCodes.KeyFromVirtualKey((int)k)}\t-")),
            "Apps reserve launcher shortcuts for filters, the seat panel and recentring");
        check(rows.SequenceEqual(Stage(game, request)) && File.ReadAllBytes(path).SequenceEqual(controller.ToBytes()) && warnings.Count == 0,
            "Staging the same keyboard profile is deterministic and preserves the controller file");
    }
}
