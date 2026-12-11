namespace RFactor1VR;

internal static class OpenRFactorTests
{
    internal static void Run(string output, Action<bool,string> check)
    {
        var folder = Path.Combine(output, "data", "rfpc test");
        var game = new OpenRFactor(folder, Path.Combine(folder, "rfpc", "rfpc.exe"));
        var drive = new OpenDrive("race", "Player", "My Series.rfm", "Team A/my car.veh", "Mills Long.gdb",
            Minutes: 1070, Weather: 2, Opponents: 4, Laps: 3, Filter: "cinematic", Exposure: 100);
        var args = game.Plan(drive, true).ArgumentList;
        string? Value(string key) => args.IndexOf("--" + key) is var i && i >= 0 ? args[i + 1] : null;
        check(Value("root") == folder && Value("run") == game.Run && !game.Run.StartsWith(folder) &&
              Value("RF1VRSeries") == drive.Series && Value("RF1VRCar") == drive.Car && Value("RF1VRTrack") == drive.Track,
            "Open-rFactor data isolation and exact paths with spaces");
        check(Value("RF1VRTime") == "1070" && Value("RF1VRWeather") == "2" && Value("RF1VROpponents") == "4" &&
              Value("RF1VRLaps") == "3" && Value("~Mods Folder Only") == "1", "Open-rFactor race and content defaults");
        check(Value("~Tone Mapping Exposure") == "5" && Value("~Auto Exposure") == "1" && Value("~Bloom") == "1" &&
              Value("RF1VRSaturation") == "88" && Value("RF1VRContrast") == "108", "Open-rFactor native preset mapping");
        var scan = game.Plan(drive with { Loose = true }, true, true).ArgumentList;
        check(scan.Contains("catalog") && scan.Contains("--Headless") && !scan.Contains("--RF1VRCar") &&
              scan[scan.IndexOf("--~Mods Folder Only") + 1] == "0", "Open-rFactor loose mod scan");
        var standard = game.Plan(new(), false);
        check(!standard.ArgumentList.Any(k => k.StartsWith("--RF1VR")), "Stock rfpc main menu does not require the bridge");
        void Reject(Action run, string label)
        {
            try { run(); check(false, label); } catch (IOException) { check(true, label); }
        }
        Reject(() => game.Plan(drive, false), "Standard rfpc cannot silently downgrade Quick Drive");
        Reject(() => game.Plan(drive with { Minutes = 1440 }, true), "Open-rFactor time bounds");
        Reject(() => game.Plan(drive with { Car = "--run" }, true), "Reject command-like mod paths");
        Reject(() => OpenCatalog.Read(["V\t1\tBridge", "S\tTest.rfm\tTest"]), "Reject interrupted scans");
        var catalog = OpenCatalog.Read(["V\t1\tBridge", "P\tJosé\tJosé", "S\tMy Series.rfm\tDemo", "C\t1.veh\tThévenin",
            "T\tMills_Long.gdb\tMills", "S\tNext.rfm\tNext", "T\tMills_Long_Rev.gdb\tMills", "E\t1\t"]);
        check(catalog.Profiles.Single() == "José" && catalog.Series[0].Cars.Single().Label == "Thévenin" &&
              catalog.Series[1].Cars.Count == 0 && catalog.Series[1].Tracks.Single().Id == "Mills_Long_Rev.gdb",
            "Open-rFactor series boundaries, accented labels and layout IDs");
        game.Save(drive);
        check(game.Load() == drive && (game with { Game = folder + "2" }).Load() == new OpenDrive(), "Independent installation settings");
        var xr = game.Plan(drive with { EyeScale = 85 }, true, vr: true).ArgumentList;
        string? XrValue(string key) => xr.IndexOf("--" + key) is var i && i >= 0 ? xr[i + 1] : null;
        check(XrValue("RF1VRXR") == "1" && XrValue("RF1VRResolution") == "85" && XrValue("Fullscreen") == "0" &&
              XrValue("VSync") == "0" && Value("RF1VRXR") == "0" && !scan.Contains("--RF1VRXR"),
            "Only native VR requests headset initialization, with independent mirror settings");
        check(XrValue("RF1VRHudDistance") == "130" && XrValue("RF1VRHudWidth") == "160" && XrValue("RF1VRHudHeight") == "-8" &&
              XrValue("RF1VRHud") == "1" && XrValue("RF1VRMirrors") == "2" && Value("RF1VRMirrors") == "1" &&
              Value("RF1VRHud") == null && !scan.Contains("--RF1VRMirrors"), "Independent desktop mirrors, VR mirrors and HUD defaults");
        var hidden = game.Plan(drive with { VrHud = false, VrMirrors = 3, HudDistance = 185 }, true, vr: true).ArgumentList;
        check(hidden[hidden.IndexOf("--RF1VRHud") + 1] == "0" && hidden[hidden.IndexOf("--RF1VRMirrors") + 1] == "3" &&
              hidden[hidden.IndexOf("--RF1VRHudDistance") + 1] == "185", "Virtual mirrors can run with HUD hidden");
        Reject(() => game.Plan(drive with { VrMirrors = 5 }, true, vr: true), "Reject invalid mirror mode");
        Reject(() => game.Plan(drive with { HudDistance = 0 }, true, vr: true), "Reject invalid HUD placement");
        check(!game.Plan(drive, true, vr: true, hudBuild: false).ArgumentList.Contains("--RF1VRHud"), "Old stereo builds keep their original arguments");
        Reject(() => game.Plan(drive with { EyeScale = 151 }, true, vr: true), "Reject invalid headset scale");
        Reject(() => game.Plan(new(), false, vr: true), "Stock engine cannot silently launch in desktop mode for VR");

        // A PE header fixture only. Nothing under the synthetic installation is executed.
        Directory.CreateDirectory(Path.Combine(folder, "GameData"));
        Directory.CreateDirectory(Path.Combine(folder, "UIData"));
        File.WriteAllText(Path.Combine(folder, "UIData", "UI.OSC"), "");
        Directory.CreateDirectory(Path.GetDirectoryName(game.Engine)!);
        File.WriteAllText(Path.Combine(folder, "rfpc", "glslang.dll"), "");
        void Fixture(string marker)
        {
            using var file = new BinaryWriter(File.Create(game.Engine));
            file.Write((ushort)0x5A4D);
            file.Seek(60, SeekOrigin.Begin);
            file.Write(64);
            file.Write(0x4550);
            file.Write((ushort)0x8664);
            file.Seek(65531, SeekOrigin.Begin);
            file.Write(System.Text.Encoding.ASCII.GetBytes(marker));
        }
        Fixture("rFactor1VR desktop integration 1");
        check(game.CheckEngine(out var legacyVr) && !legacyVr, "Legacy desktop build remains available without VR");
        Fixture(OpenRFactor.StereoMarker);
        check(game.CheckEngine(out _, out var oldHud) && !oldHud, "Earlier OpenXR engine does not advertise HUD support");
        Fixture(OpenRFactor.Marker);
        check(game.CheckEngine(out var missingLoader) && !missingLoader, "VR disabled without the adjacent loader");
        File.WriteAllText(game.Loader, "");
        check(game.CheckEngine(out var vrCapable) && vrCapable, "Detect OpenXR integration across a read boundary");

        using var form = new MainForm { ShowInactive = true, StartPosition = FormStartPosition.Manual, Location = new Point(-32000,-32000) };
        form.Show();
        var engine = (ComboBox)form.Controls.Find("Engine", true).Single();
        var original = form.Tabs.TabCount;
        engine.SelectedIndex = 1;
        Application.DoEvents();
        check(form.Tabs.TabPages.Cast<TabPage>().Select(t => t.Text).SequenceEqual(["Drive","Video","VR"]) &&
              !form.Controls.Find("LaunchVR", true).Single().Enabled, "Classic switches to Open-rFactor inside its own tabs");
        var host = (System.Windows.Forms.Integration.ElementHost)form.Tabs.TabPages[0].Controls[0];
        var session = Modern.Ui.Find<System.Windows.Controls.ComboBox>(host.Child, "OpenMode")!;
        session.SelectedIndex = 0;
        check(form.Controls.Find("LaunchVR", true).Single().Enabled && form.Controls.Find("Launch", true).Single().Enabled,
            "Both launch buttons follow the selected OpenXR engine");
        session.SelectedIndex = 1;
        check(!form.Controls.Find("LaunchVR", true).Single().Enabled, "Practice waits for a catalog selection");
        Modern.Ui.Find<System.Windows.Controls.ComboBox>(host.Child, "Engine")!.SelectedIndex = 0;
        check(form.Tabs.TabCount == original && engine.SelectedIndex == 0, "Classic restores its original tabs");
    }
}
