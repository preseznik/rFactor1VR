namespace RFactor1VR;

// The Drive tab's race settings (the profile's quick race keys) and named presets (DrivePresets.cs).
internal static class PresetTests
{
    private const string Player =
        "[ Race Conditions ]\r\n" +
        "QUICK Failure Rate=\"2\" // Mechanical failure rate (0-none, 1-normal, 2-timescaled, disabled: 3-season)\r\n" +
        "QUICK Formation Lap=\"3\" // 0=standing start, 1=formation lap & standing start\r\n" +
        "QUICK Flag Rules=\"2\"\r\n" +
        "Practice1StartingTime=\"-2\"\r\n" +
        "QUICK RaceStartingTime=\"845\" // -3=random, -2=random daytime, -1=default RFM\r\n" +
        "QUICK Damage Multiplier=\"500\" // out of range: left alone\r\n" +
        "QUICK AI Driver Strength=\"95\" // 100 should approximate real life\r\n" +
        "QUICK Race Finish Criteria=\"1\" // 0=percentage,1=laps, 2=time, 3=laps&time\r\n" +
        "QUICK Race Laps=\"5\"\r\n" +
        "QUICK Opponents=\"9\"\r\n" +
        "QUICK Fuel Consumption Multiplier=\"1.00000\"\r\n" +
        "QUICK Tire Wear Multiplier=\"x\"\r\n";

    public static void Run(string data, Action<bool, string> check)
    {
        try { Race(data, check); } catch (Exception e) { check(false, $"race settings: threw {e.GetType().Name}: {e.Message}"); }
        try { Presets(check); } catch (Exception e) { check(false, $"drive presets: threw {e.GetType().Name}: {e.Message}"); }
    }

    private static void Race(string data, Action<bool, string> check)
    {
        var path = Path.Combine(data, "Race.PLR");
        File.WriteAllBytes(path, CodePages.Windows1252.GetBytes(Player));
        var profile = RaceSettings.FromPlayer(path);
        check(profile == new RaceSettings(Opponents: 9, RaceEnd: 1, Laps: 5, AiStrength: 95, StartTime: 845, Formation: 3, Flags: 2, Failures: 2, Fuel: 1, PracticeStartTime: -2),
            "the profile's race settings are read; a missing, out-of-range or unreadable key is left out");
        check(RaceSettings.FromPlayer(Path.Combine(data, "missing.PLR")) == new RaceSettings(), "no profile: no race settings");
        check((profile with { PracticeStartTime = 1439 }).Changes(profile).Single() is { Key: "Practice1StartingTime", Value: "1439" }
              && (profile with { StartTime = 0 }).Changes(profile).Single() is { Key: "QUICK RaceStartingTime", Value: "0" }
              && !new RaceSettings(PracticeStartTime: 1440).Valid, "practice and race start times change independently, including midnight");
        var edited = profile with { Opponents = 15, Laps = 5, Minutes = 30 };
        var changes = edited.Changes(profile);
        check(changes.Count == 2 && changes["QUICK Opponents"] == "15" && changes["QUICK Race Time"] == "30",
            "launching writes only what was changed on the Drive tab");
        check(new RaceSettings(Opponents: 3).Over(profile) == profile with { Opponents = 3 } && new RaceSettings().Changes(profile).Count == 0,
            "a preset's settings go over the profile's; nothing set changes nothing");
        check(!new RaceSettings(Opponents: 61).Valid && !new RaceSettings(StartTime: 1440).Valid && new RaceSettings(StartTime: -3).Valid,
            "race settings outside rFactor's ranges are refused");
        check(RaceSettings.TimeOfDay(845) == "14:05" && RaceSettings.TimeOfDay(-1) == "The mod's default", "times of day read as clock times");

        var request = new SessionRequest(@"C:\rF", "Player", false, new() { ["Scene File"] = "X.SCN" }, RaceKeys: changes);
        var (persistent, journaled) = GameSession.PlayerKeyPlan(request);
        check(persistent.Contains(("QUICK Opponents", "15")) && persistent.Contains(("Scene File", "X.SCN")) && journaled.Count == 0,
            "race settings stay in the profile after the session, as the selection does");
        var quick = GameSession.PlayerKeyPlan(request with { QuickRfmName = "RF1VR_Quick.rfm", Vr = true });
        check(quick.Persistent.Contains(("QUICK Opponents", "15")) && quick.Journaled.Contains(("Scene File", "X.SCN")) && quick.Journaled.Contains(("Basic Display", "0")),
            "with a quick drive's own mod the selection goes back, the race settings stay");
    }

    private static void Presets(Action<bool, string> check)
    {
        check(DrivePresets.Load().Count == 0, "no presets file: no presets");
        var race = new RaceSettings(Opponents: 12, Laps: 10, PracticeStartTime: 865, StartTime: -3);
        var first = new DrivePreset("Toban sprint", "WRC_SUBARU.rfm", @"GAMEDATA\VEHICLES\A.VEH", @"GAMEDATA\LOCATIONS\T\T.SCN", StartModes.Race, race);
        var list = DrivePresets.Replace([], first);
        list = DrivePresets.Replace(list, new DrivePreset("Alpha", Start: StartModes.Practice));
        list = DrivePresets.Replace(list, first with { Name = "toban SPRINT", Race = race with { Laps = 3 } });
        check(list.Select(p => p.Name).SequenceEqual(["Alpha", "toban SPRINT"]) && list[1].Race?.Laps == 3,
            "a preset replaces one of the same name, in any case; the list is sorted by name");
        DrivePresets.Save(list);
        var loaded = DrivePresets.Load();
        check(loaded.Count == 2 && loaded[1] == list[1] && loaded[0] == list[0], "presets are saved and read back unchanged");
        check(DrivePresets.Remove(loaded, "ALPHA").Single().Name == "toban SPRINT", "a preset is deleted by name");
        var refused = false;
        try { DrivePresets.Save([new DrivePreset(" ")]); } catch (ArgumentException) { refused = true; }
        check(refused && !new DrivePreset(new string('x', 61)).Valid && !new DrivePreset("A", Start: "fly").Valid &&
              !new DrivePreset("A", Race: new RaceSettings(Laps: 0)).Valid, "a preset without a name, with a long name or invalid values is refused");
        File.WriteAllText(DrivePresets.PathFor, "[{\"Name\":\"Good\"},{\"Name\":\"\"},{\"Name\":\"Bad\",\"Start\":\"fly\"}]");
        check(DrivePresets.Load().Select(p => p.Name).SequenceEqual(["Good"]), "invalid presets in the file are skipped");
        File.WriteAllText(DrivePresets.PathFor, "{ not json");
        check(DrivePresets.Load().Count == 0, "an unreadable presets file gives no presets");
        File.Delete(DrivePresets.PathFor);
    }
}
