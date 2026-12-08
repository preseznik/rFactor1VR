namespace RFactor1VR;

// Saved setups (Setups.cs): the .svm format as the garage writes it, matching setups to a car, and
// the file actions of the Setups tab.
internal static class SetupTests
{
    // As rFactor 1.255's garage saves one (header from a Lienz Rhez setup, values cut down), CRLF.
    internal const string Saved =
        "VehicleClassSetting=\"2006 Hillclimb Lienz Rhez Vayline\"\r\n" +
        "UpgradeSetting=(309998,0)\r\n" +
        "//VEH=GAMEDATA\\VEHICLES\\RHEZ\\2006RHEZ\\RHEZ_08\\RHEZ_08.VEH\r\n" +
        "//UpgradeClass=GT1\r\n" +
        "//Note: settings commented out if using the default\r\n" +
        "\r\n" +
        "[GENERAL]\r\n" +
        "Notes=\"Dry, low fuel\"\r\n" +
        "Symmetric=1\r\n" +
        "//CGRightSetting=0//55.0:45.0\r\n" +
        "FuelSetting=26//13.5 gal (23 laps)\r\n" +
        "[BASIC]\r\n" +
        "Downforce=0.250000\r\n" +
        "[FRONTWING]\r\n" +
        "FWSetting=3//4\r\n" +
        "[SUSPENSION]\r\n" +
        "FrontAntiSwaySetting=7//1.125 in\r\n" +
        "//Front3rdSpringSetting=0//Detached\r\n" +
        "[FRONTLEFT]\r\n" +
        "//CamberSetting=25//-3.0 deg\r\n" +
        "PressureSetting=110//210 kPa\r\n" +
        "[DRIVELINE]\r\n" +
        "Gear1Setting=5//3.09 (11.75)\r\n";

    public static void Run(string data, Action<bool, string> check)
    {
        try { Format(data, check); } catch (Exception e) { check(false, $"setup format: threw {e.GetType().Name}: {e.Message}"); }
        try { Files(data, check); } catch (Exception e) { check(false, $"setup files: threw {e.GetType().Name}: {e.Message}"); }
    }

    private static void Format(string data, Action<bool, string> check)
    {
        var setup = Setups.Parse(CodePages.Windows1252.GetBytes(Saved), @"C:\rF\UserData\Ana\Settings\Lienz_RHC\Gravel.svm", "Lienz_RHC", DateTime.UtcNow);
        check(setup is { Name: "Gravel", Folder: "Lienz_RHC", VehicleClass: "2006 Hillclimb Lienz Rhez Vayline", VehicleFile: "RHEZ_08.VEH", Upgrades: "(309998,0)", Notes: "Dry, low fuel", Encrypted: false },
            "a saved setup's class, car, upgrades and notes are read");
        if (setup is null) return;
        var values = setup.Values.ToDictionary(v => v.Section + "/" + v.Key);
        check(values["FRONTWING/FWSetting"] is { Step: "3", Display: "4", AtDefault: false } && values["FRONTLEFT/CamberSetting"] is { Display: "-3.0 deg", AtDefault: true },
            "values keep the garage's own text; commented-out ones are at the car's default");
        check(values["BASIC/Downforce"].Display == 25.ToString() + "%" && values["GENERAL/Symmetric"].Display == "Yes",
            "the basic sliders read as percentages, switches as yes or no");
        check(!values.ContainsKey("GENERAL/Notes") && setup.Adjusted == 7, "notes are not a value; seven values differ from the default");
        check(Setups.KeyLabel("FrontAntiSwaySetting") == "Front anti-roll bar" && Setups.KeyLabel("Front3rdSpringSetting") == "Front 3rd spring" &&
              Setups.KeyLabel("Gear1Setting") == "Gear 1" && Setups.KeyLabel("Pitstop2Setting") == "Pit stop 2 fuel" && Setups.KeyLabel("RearTireCompoundSetting") == "Rear tyre compound" &&
              Setups.SectionLabel("FRONTLEFT") == "Front left" && Setups.SectionLabel("TURBO") == "Turbo",
            "setting and group names read as words");

        check(Setups.Parse("//[[gMb1.000f (c)2005    ]] [[\0\x01]]"u8, "x.svm", "T", DateTime.UtcNow) is { Encrypted: true, Values.Count: 0 },
            "a car's encrypted setup is listed without values");
        check(Setups.Parse("[Player]\r\nName=Ana\r\n"u8, "x.svm", "T", DateTime.UtcNow) is not null && Setups.Parse("just text"u8, "x.svm", "T", DateTime.UtcNow) is null,
            "a file with no section and no class line is not a setup");

        // Matching: the car it was saved with; a car of the same classes (in any order, NO_AI aside); others.
        check(Setups.FitFor(setup, "rhez_08.veh", "2006 Vayline Rhez Lienz Hillclimb RGT1") == Setups.Fit.ThisCar, "a setup fits the car it was saved with");
        check(Setups.FitFor(setup, "RHEZ_02.VEH", "2006 Vayline Rhez Lienz Hillclimb RGT2") == Setups.Fit.SameClass, "and other cars of its classes");
        check(Setups.FitFor(setup, "NSC06_1.VEH", "StockCar NSCRS 2006") == Setups.Fit.OtherClass, "but not cars of another class");
        var stock = setup with { VehicleClass = "2006 NSCRS StockCar NO_AI", Vehicle = "" };
        check(Setups.FitFor(stock, "NSC06_1.VEH", "StockCar,NSCRS,2006") == Setups.Fit.SameClass, "classes match whatever their order and separators");

        var other = Setups.Parse(CodePages.Windows1252.GetBytes(Saved.Replace("FWSetting=3//4", "FWSetting=5//6").Replace("//CamberSetting=25//-3.0 deg", "CamberSetting=25//-3.0 deg")
            .Replace("Gear1Setting=5//3.09 (11.75)\r\n", "") + "[ENGINE]\r\nRevLimitSetting=2//8,800\r\n"), "B.svm", "Lienz_RHC", DateTime.UtcNow)!;
        var compared = Setups.Compare(setup, other);
        var differing = compared.Where(r => r.Differs).Select(r => r.Key).ToList();
        check(differing.SequenceEqual(["FWSetting", "Gear1Setting", "RevLimitSetting"]),
            "comparing shows a changed value, and values only one setup has; a value at the default equals the same value set by hand: " + string.Join(",", differing));
        check(compared.First(r => r.Key == "Gear1Setting").Right is null && compared.Last().Left is null, "values one setup lacks are empty on its side");

        check(Setups.NameProblem("Monza dry 2") is null && Setups.NameProblem("") is not null && Setups.NameProblem("a/b") is not null && Setups.NameProblem(" x") is not null &&
              Setups.NameProblem("x.") is not null && Setups.NameProblem("con") is not null && Setups.NameProblem(new string('a', Setups.NameLimit + 1)) is not null,
            "setup names must be usable file names");
        check(Setups.ValidFolder("Lienz_RHC") && Setups.ValidFolder("Joesville Speedway") && !Setups.ValidFolder("..") && !Setups.ValidFolder(@"a\b") && !Setups.ValidFolder(""),
            "setups folders are plain folder names");
    }

    private static void Files(string data, Action<bool, string> check)
    {
        var userData = Directory.CreateDirectory(Path.Combine(data, "UserData")).FullName;
        var root = Path.Combine(userData, "Ana", "Settings");
        var lienz = Directory.CreateDirectory(Path.Combine(root, "Lienz_RHC")).FullName;
        var bytes = CodePages.Windows1252.GetBytes(Saved);
        File.WriteAllBytes(Path.Combine(lienz, "Gravel.svm"), bytes);
        File.WriteAllBytes(Path.Combine(lienz, "Broken.svm"), "nothing here"u8.ToArray());
        File.WriteAllBytes(Path.Combine(root, "loose.svm"), bytes); // not in a track folder: not a garage setup
        var (loaded, unreadable) = Setups.Load(root);
        check(loaded.Count == 1 && loaded[0].Name == "Gravel" && unreadable == 1, "the profile's setups are read per track folder; a broken file is counted");

        // A track the profile has not driven yet: its folder is created with the setups the track names.
        var gdb = Path.Combine(data, "Alabama500.gdb");
        File.WriteAllText(gdb, "Alabama500\r\n{\r\n  SettingsFolder = Alabama\r\n  SettingsCopy = Easy.svm\r\n  SettingsCopy = Missing.svm\r\n  SettingsCopy = ..\\evil.svm\r\n}\r\n");
        File.WriteAllBytes(Path.Combine(userData, "Easy.svm"), bytes);
        check(Setups.SettingsCopies(gdb).SequenceEqual(["Easy.svm", "Missing.svm"]), "a track's SettingsCopy names are read, plain names only");
        Setups.EnsureFolder(root, "Alabama", [gdb], userData);
        check(File.Exists(Path.Combine(root, "Alabama", "Easy.svm")) && !File.Exists(Path.Combine(root, "Alabama", "Missing.svm")),
            "a new track folder starts with the setups the track names, as rFactor's does");

        var copied = Setups.Copy(loaded[0].Path, root, "Alabama", "Gravel", false);
        check(File.ReadAllBytes(copied).AsSpan().SequenceEqual(bytes), "copying keeps a setup byte for byte");
        check(Throws(() => Setups.Copy(loaded[0].Path, root, "Alabama", "Gravel", false)), "a copy does not replace a setup unless asked");
        check(Throws(() => Setups.Copy(Path.Combine(lienz, "Broken.svm"), root, "Alabama", "Broken", false)), "a file that is not a setup is not copied");
        check(Throws(() => Setups.Copy(loaded[0].Path, root, "..", "Gravel", false)) && Throws(() => Setups.Copy(loaded[0].Path, root, "Alabama", "..\\x", false)),
            "nothing is copied outside the profile's Settings folder");

        var renamed = Setups.Rename(Setups.Read(copied)!, "Gravel low");
        check(!File.Exists(copied) && File.Exists(renamed) && Path.GetFileName(renamed) == "Gravel low.svm", "a setup is renamed in its folder");
        File.WriteAllBytes(Path.Combine(root, "Alabama", "Taken.svm"), bytes);
        check(Throws(() => Setups.Rename(Setups.Read(renamed)!, "taken")), "a rename does not replace another setup");
        var recased = Setups.Rename(Setups.Read(renamed)!, "GRAVEL LOW");
        check(Path.GetFileName(recased) == "GRAVEL LOW.svm", "a change of case is a rename too");
        var export = Path.Combine(data, "export.svm");
        Setups.Export(Setups.Read(recased)!, export);
        check(File.ReadAllBytes(export).AsSpan().SequenceEqual(bytes), "an exported setup is the same file");
        Setups.Delete(Setups.Read(recased)!, recycle: false);
        check(!File.Exists(recased), "a setup is deleted");
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (IOException) { return true; }
    }
}
