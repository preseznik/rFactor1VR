using System.Diagnostics;
using System.Text;

namespace RFactor1VR;

// Fixture installs in a scratch folder, plus read-only sanity checks on the real Steam install when
// it is present. Nothing here writes outside `data`.
internal static class ModCatalogTests
{
    private const string SteamGame = @"C:\Program Files (x86)\Steam\steamapps\common\rFactor";

    public static void Run(string data, Action<bool, string> check)
    {
        Section(check, "filters", () => Filters(check));
        Section(check, "parser", () => Parser(check));
        Section(check, "fixture", () => Fixture(Path.Combine(data, "game1"), Path.Combine(data, "cache"), check));
        Section(check, "config.ini", () => ConfigIni(Path.Combine(data, "game2"), check));
        Section(check, "errors", () => Errors(data, check));
        Section(check, "rescan", () => Rescan(Path.Combine(data, "game3"), check));
        if (File.Exists(Path.Combine(SteamGame, "rFactor.exe")))
            Section(check, "steam install", () => RealInstall(Path.Combine(data, "steam-cache"), check));
    }

    private static void Section(Action<bool, string> check, string name, Action body)
    {
        try { body(); }
        catch (Exception e) { check(false, $"{name}: threw {e.GetType().Name}: {e.Message}"); }
    }

    private static void Filters(Action<bool, string> check)
    {
        (string Filter, string Properties, bool Expected, string Why)[] cases =
        [
            ("OR: Rhez ZR Howston Hammer ", "SRGP 2005 ZR AType", true, "OR: admits one shared word"),
            ("OR: Rhez ZR", "Panoz,GTS", false, "OR: refuses no shared word"),
            ("NSCRS SRGrandPrix OWChallenge", "RoadCourse 2005 SRGrandPrix", true, "plain words are OR'ed"),
            ("Lienz LienzFestival SRGrandPrix", "Lienz SRGrandPrix OWChallenge *", true, "unknown plain word does not block"),
            ("AND: Gamma, GT", "Gamma Touring", false, "AND: needs every word"),
            ("AND: Gamma GT", "gt GAMMA x", true, "AND: ignores case and order"),
            ("&AcademyRacer&rtSchool", "OWC 2005 AcademyRacer rTSchool", true, "& words required (case-insensitive)"),
            ("&AcademyRacer&rtSchool", "OWC 2005 AcademyRacer rTAdvanced AI_ONLY", false, "& word missing refuses"),
            ("&AcademyRacer|rtSchool|rtAdvanced", "OWC 2005 AcademyRacer rTAdvanced", true, "& plus one | alternative"),
            ("&AcademyRacer|rtSchool|rtAdvanced", "OWC rTAdvanced", false, "| alternative without the & word refuses"),
            ("|rF3", "OWC 2006 rF3", true, "| prefix alone"),
            ("OR: Rhez ZR !AI_ONLY", "SRGP ZR AI_ONLY", false, "! word excludes"),
            ("NOT: AI_ONLY NO_AI", "SRGP ZR", true, "NOT: admits the rest"),
            ("NOT: AI_ONLY", "x AI_ONLY", false, "NOT: excludes"),
            ("*", "", true, "* admits a car without classes"),
            ("*  // any", "Whatever", true, "* with trailing text"),
            ("", "anything", false, "empty filter admits nothing"),
            ("SRGrandPrix", "SmallOval 2005 *", true, "* in properties passes any filter"),
            ("Oval !Night", "Oval Night *", false, "* in properties does not beat an exclusion"),
            ("Esp", "Panoz,Esperante,GT", false, "words match whole, not as substrings"),
            ("OR: Panoz Esp", "Panoz,Esperante,JRD,RSr", true, "comma-separated classes"),
            ("\"OR: Quoted\"", "quoted", true, "quotes around the filter are ignored"),
        ];
        foreach (var (filter, properties, expected, why) in cases)
            check(RfFilter.Matches(filter, properties) == expected, $"filter: {why} ({filter} / {properties})");
        check(RfFilter.Words("Panoz,Esperante, GT\tx").Count == 4, "filter: words split on comma, space, tab");
        check(RfFilter.Compile("* ").IsWildcard && !RfFilter.Compile("* !Dev").IsWildcard && !RfFilter.Compile("Rhez").IsWildcard, "filter: wildcard detection");
    }

    private static void Parser(Action<bool, string> check)
    {
        var entries = RfText.Parse("A = 1\r\nB\n{\n  C =  2 \n  D { E = 3 }\n}\n}\nF = \"x // y\" // z\nSceneOrder\n{\n  One\n//  Two\n  Three\n");
        check(RfText.Get(entries, "A") == "1" && RfText.Get(entries, "F") == "x // y", "parser: values, comment outside quotes only");
        var b = RfText.Block(entries, "B");
        check(b is not null && RfText.Get(b, "C") == "2" && RfText.Block(b, "D") is { } d && RfText.Get(d, "E") == "3", "parser: nested blocks, block on one line");
        check(RfText.Block(entries, "SceneOrder") is { } order && order.Select(e => e.Key).SequenceEqual(["One", "Three"]),
            "parser: stray } ignored, unclosed block kept, commented entry skipped");
        check(RfText.TrySplit(RfText.StripComment("Category=\"Panoz,ALMS  // note"), out var key, out var value) && key == "Category" && value == "Panoz,ALMS",
            "parser: unclosed quote still strips the comment");
        check(RfText.TrySplit("Track   Filter\t=   *  ", out key, out value) && key == "Track Filter" && value == "*", "parser: key whitespace collapsed");
        check(RfText.Decode(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("Ö")).ToArray()) == "Ö" && RfText.Decode([0xD6]) == "Ö",
            "parser: UTF-8 with BOM and ANSI 1252 both decode");
    }

    private static void Fixture(string game, string cacheDir, Action<bool, string> check)
    {
        BuildFixture(game);
        var catalog = ModCatalog.Load(game);
        check(catalog.Mods.Select(m => m.Name).SequenceEqual(["All Tracks and Vehicles", "Alpha Series", "And Mod", "Österreich Cup", "Redirect Racing"]),
            "fixture: five mods, sorted by name, quick-drive leftover left out (" + string.Join(", ", catalog.Mods.Select(m => m.Name)) + ")");
        check(catalog.QuickDriveFile is { } q && Path.GetFileName(q) == QuickDriveRfm.FileName, "fixture: leftover quick-drive file reported");
        check(catalog.Cars.Count == 14, $"fixture: 14 cars incl. AI-only and redirected ones ({catalog.Cars.Count})");
        check(catalog.Tracks.Count == 6, $"fixture: 6 tracks; .gdb without .scn and .scn without .gdb skipped ({catalog.Tracks.Count})");

        CarInfo Car(string file) => catalog.Cars.Single(c => c.FileName.Equals(file, StringComparison.OrdinalIgnoreCase));
        TrackInfo Track(string scene) => catalog.Tracks.Single(t => Path.GetFileNameWithoutExtension(t.ScnPath).Equals(scene, StringComparison.OrdinalIgnoreCase));
        ModInfo Mod(string file) => catalog.FindMod(file) ?? throw new InvalidOperationException("no mod " + file);
        static string Names(IEnumerable<CarInfo> cars) => string.Join(",", cars.Select(c => Path.GetFileNameWithoutExtension(c.Path).ToLowerInvariant()).Order());
        static string Scenes(IEnumerable<TrackInfo> tracks) => string.Join(",", tracks.Select(t => Path.GetFileNameWithoutExtension(t.ScnPath)));

        var a1 = Car("a1.veh");
        check(a1 is { Description: "Alpha #1", Team: "Team Alpha", Number: "1", Driver: "Ann Driver", Classes: "Alpha 2005 AlphaCar", Category: "Alpha,2005 Alpha" },
            "fixture: quoted .veh values, trailing comment stripped");
        check(Car("b1.veh") is { Description: "Mötor B1", Team: "Bé Team", Number: "7", Classes: "BetaCar,Pro" }, "fixture: ANSI 1252 .veh text, spaces around =");
        check(Car("l1.veh") is { Description: "Loose Racer", Team: "Indie", Drivable: true }, "fixture: unquoted .veh values; NO_AI car is drivable");
        check(Car("l2.veh").Description == "l2", "fixture: missing Description falls back to the file name");
        check(!Car("a2.veh").Drivable && !Car("pace.veh").Drivable, "fixture: AI_ONLY and pace cars are not drivable");
        check(Car("car.VEH").VehiclesDir == catalog.VehiclesDir && SafeFiles.IsInside(Car("r1.veh").VehiclesDir, game) &&
              Car("r1.veh").VehiclesDir.EndsWith("RedirectCars", StringComparison.OrdinalIgnoreCase), "fixture: car roots (default vs redirect)");

        var alphaRing = Track("Alpha_Ring");
        check(alphaRing is { TrackName: "Alpha Ring", VenueName: "Alpha Park", EventName: "Alpha 200", Location: "Alphaville", SceneName: "Alpha_Ring", FilterProperties: "AlphaTrack 2005" } &&
              alphaRing.AiwPath is not null, "fixture: .gdb fields, scene name, .aiw found");
        check(Track("Beta_Ring").FilterProperties == "AlphaTrack Oval" && Track("Beta_Ring").GdbPath.EndsWith("BETA_RING.GDB", StringComparison.Ordinal), "fixture: commented key ignored, upper-case .GDB paired with .scn");
        check(Track("Indie_Track") is { AiwPath: null, SceneDescription: "Indie Track" }, "fixture: missing .aiw is null; scene description falls back to TrackName");

        var alpha = Mod("Alpha.rfm");
        check(alpha is { Version: "1.2", IsCatchAll: false } && alpha.LogoPath?.EndsWith("Alpha_logo.tga", StringComparison.Ordinal) == true, "fixture: mod version and logo");
        check(alpha.Overrides.TryGetValue("PluginsDir", out var plugins) && plugins == @"PLUGINS\ALPHA\" && !alpha.Overrides.ContainsKey("VehiclesDir"),
            "fixture: active ConfigOverrides only (commented VehiclesDir ignored)");
        check(alpha.Seasons.SequenceEqual(["Alpha Cup"]) && alpha.SceneOrder.SequenceEqual(["Beta_Ring", "Alpha_Ring"]), "fixture: seasons and top-level SceneOrder");
        check(Names(alpha.Cars) == "a1,b1,car", $"fixture: Alpha cars by OR: filter with tabs, AI_ONLY left out ({Names(alpha.Cars)})");
        check(Scenes(alpha.Tracks) == "Beta_Ring,Alpha_Ring,Star_Track", $"fixture: Alpha tracks in SceneOrder order, * track included ({Scenes(alpha.Tracks)})");

        var redirect = Mod("Redirect.rfm");
        check(redirect.Name == "Redirect Racing" && Names(redirect.Cars) == "r1" && Scenes(redirect.Tracks) == "Redir_Track",
            $"fixture: VehiclesDir/TracksDir redirect honoured ({Names(redirect.Cars)} / {Scenes(redirect.Tracks)})");
        var andMod = Mod("AndMod.rfm");
        check(Names(andMod.Cars) == "g1" && Scenes(andMod.Tracks) == "Beta_Ring,Star_Track", $"fixture: AND:, & and ! filters ({Names(andMod.Cars)} / {Scenes(andMod.Tracks)})");
        var dev = Mod("ANY_DEV_ONLY.rfm");
        check(dev.IsCatchAll && dev.Cars.Count == 10 && dev.Tracks.Count == 5, $"fixture: catch-all mod sees every drivable car/track of the default folders ({dev.Cars.Count}/{dev.Tracks.Count})");
        var drive = DriveContent.Load(game);
        check(drive.SeriesForCar(dev.FileName,a1.Path,alphaRing.ScnPath) == alpha.FileName &&
              drive.SeriesForCar(DriveContent.QuickDrive,a1.Path,alphaRing.ScnPath) == alpha.FileName,
            "A car selects its series from either generic list");
        check(drive.SeriesForCar(alpha.FileName,a1.Path,alphaRing.ScnPath) == null &&
              drive.SeriesForCar(dev.FileName,a1.Path,Track("Night_Oval").ScnPath) == null &&
              drive.SeriesForCar(dev.FileName,Car("l1.veh").Path,alphaRing.ScnPath) == null,
            "Keep the current series for explicit choices, incompatible layouts and loose cars");
        var racePlan = drive.Plan(dev.FileName, a1.Path, alphaRing.ScnPath, "Player", StartModes.Race);
        var practicePlan = drive.Plan(dev.FileName, a1.Path, alphaRing.ScnPath, "Player", StartModes.Practice);
        var menuPlan = drive.Plan(dev.FileName, a1.Path, alphaRing.ScnPath, "Player");
        var seriesPlan = drive.Plan(alpha.FileName, a1.Path, alphaRing.ScnPath, "Player", StartModes.Race);
        var career = GameTextFile.Parse(Encoding.ASCII.GetBytes("SinglePlayerFilter=\"|Old\"\r\nMultiPlayerFilter=\"|Old\"\r\n"));
        check(QuickDriveRfm.UpdateOpponentFilter(career, racePlan.QuickRfm!) &&
              career.Get("SinglePlayerFilter") == "|2005|Alpha|AlphaCar" && career.Get("MultiPlayerFilter") == "|Old" &&
              !QuickDriveRfm.UpdateOpponentFilter(career, racePlan.QuickRfm!) &&
              !QuickDriveRfm.UpdateOpponentFilter(career, File.ReadAllBytes(alpha.Path)),
              "quick: changing classes updates only the single-player opponents for our generated mod");
        check(racePlan.QuickRfm is { } classRace && RfText.Get(RfText.Parse(RfText.Decode(classRace)), "Vehicle Filter") == "AND: Alpha 2005 AlphaCar" &&
              racePlan.CareerFile == Path.Combine("UserData", "Player", "RF1VR_Quick.cch") && racePlan.CareerVehicle == racePlan.Selection["Vehicle File"] &&
              practicePlan.Selection["Game Description"] == QuickDriveRfm.FileName && practicePlan.CareerVehicle == practicePlan.Selection["Vehicle File"] &&
              menuPlan.Selection["Game Description"] == dev.FileName && seriesPlan.Selection["Game Description"] == alpha.FileName,
              "drive: direct stock catch-all launches use the selected car and class while menu and series choices retain their mod");
        var broken = Mod("Broken.rfm");
        check(broken is { Name: "Österreich Cup", Version: "" } && Names(broken.Cars) == "o1" && Scenes(broken.Tracks) == "Alpha_Ring,Beta_Ring,Star_Track" &&
              broken.Seasons.SequenceEqual(["Unclosed"]), $"fixture: messy 1252 mod with mixed line ends, quoted filter, stray/missing braces ({Names(broken.Cars)} / {Scenes(broken.Tracks)})");

        check(Names(catalog.LooseCars) == "g2,l1,l2,l3,r2,r3", $"fixture: loose cars ignore the catch-all mod and redirects ({Names(catalog.LooseCars)})");
        check(Scenes(catalog.LooseTracks.OrderBy(t => t.ScnPath)) == "Indie_Track,Night_Oval", $"fixture: loose tracks ({Scenes(catalog.LooseTracks)})");

        // Player-file values.
        var selection = ModCatalog.Selection(catalog, alpha, a1, alphaRing);
        check(selection == new PlrSelection("Alpha.rfm", "", @"GAMEDATA\VEHICLES\ALPHA\A1.VEH", @"GAMEDATA\LOCATIONS\ALPHARING\ALPHA_RING\ALPHA_RING.SCN",
            "Alpha 200", @"GAMEDATA\LOCATIONS\ALPHARING\ALPHA_RING\ALPHA_RING.AIW"), "selection: PLR values for a mod car/track: " + selection);
        var dictionary = selection.ToDictionary();
        check(dictionary.Count == 6 && dictionary["Scene File"] == selection.SceneFile && dictionary["Game Description"] == "Alpha.rfm" && dictionary["Season"] == "",
            "selection: player-file key/value pairs");
        check(ModCatalog.Selection(catalog, redirect, Car("r1.veh"), Track("Redir_Track")) is { VehicleFile: @"GAMEDATA\REDIRECTCARS\R1.VEH", SceneFile: @"GAMEDATA\REDIRECTTRACKS\REDIR_TRACK\REDIR_TRACK.SCN" },
            "selection: redirected car and track paths stay game-relative");
        check(Throws<IOException>(() => ModCatalog.Selection(catalog, alpha, Car("l1.veh"), alphaRing)), "selection: a car outside the mod is refused");
        check(Throws<IOException>(() => ModCatalog.Selection(catalog, alpha, a1, Track("Indie_Track"))), "selection: a track outside the mod is refused");
        check(catalog.FindCar(selection.VehicleFile) == a1 && catalog.FindTrack(selection.SceneFile) == alphaRing && catalog.FindMod("alpha.RFM") == alpha,
            "selection: lookups by PLR path and mod file name");

        QuickDrives(game, catalog, Car, Track, check);
        Cache(game, cacheDir, check);

        Write(Path.Combine(game, @"rFm\Nested.rfm"), """
            Mod Name = Nested Series
            Track Filter = *
            Vehicle Filter = NestedCar
            ConfigOverrides
            {
              VehiclesDir=GAMEDATA\VEHICLES\Nested
            }
            """);
        var nestedCar = Path.Combine(game, @"GameData\Vehicles\Nested\Team\123.veh");
        Write(nestedCar, "Classes = NestedCar");
        var nestedPlan = DriveContent.Load(game).Plan(dev.FileName, nestedCar, alphaRing.ScnPath, "Player", StartModes.Practice);
        var nestedRfm = RfText.Parse(RfText.Decode(nestedPlan.QuickRfm ?? []));
        check(nestedPlan.Selection["Vehicle File"] == @"GAMEDATA\VEHICLES\NESTED\TEAM\123.VEH" &&
              RfText.Block(nestedRfm, "ConfigOverrides") is { } nestedOverrides &&
              string.Equals(RfText.Get(nestedOverrides, "VehiclesDir"), @"GAMEDATA\VEHICLES\NESTED\", StringComparison.OrdinalIgnoreCase),
            "drive: direct practice uses the owning series' nested vehicle root and the exact selected car");
        Write(nestedCar, "Classes = NestedCar\nGraphics = Team.gen");
        Write(Path.Combine(game, @"GameData\Vehicles\Nested\Team.gen"), @"SearchPath=<VEHDIR>\Nested\Team");
        var prefixedPlan = DriveContent.Load(game).Plan(dev.FileName, nestedCar, alphaRing.ScnPath, "Player", StartModes.Practice);
        var prefixedRfm = RfText.Parse(RfText.Decode(prefixedPlan.QuickRfm ?? []));
        check(RfText.Block(prefixedRfm, "ConfigOverrides") is { } prefixedOverrides &&
              RfText.Get(prefixedOverrides, "VehiclesDir") is null,
            "drive: a GEN that already includes the series folder keeps the default vehicle root");
    }

    private static void QuickDrives(string game, ModCatalog catalog, Func<string, CarInfo> car, Func<string, TrackInfo> track, Action<bool, string> check)
    {
        var l1 = car("l1.veh");
        var indie = track("Indie_Track");
        var quick = QuickDriveRfm.Build(catalog, l1, indie);
        check(quick.FileName == "RF1VR_Quick.rfm" && quick.FileName.Length <= 19 && quick.TargetPath == Path.Combine(game, "rFm", "RF1VR_Quick.rfm"),
            "quick: file name within rFactor's 19 characters, target in rFm");
        check(QuickDriveRfm.IsQuickDrive(quick.Content) && !QuickDriveRfm.IsQuickDrive(File.ReadAllBytes(Path.Combine(game, "rFm", "Alpha.rfm"))) &&
              QuickDriveRfm.IsQuickDriveFile(Path.Combine(game, "rFm", "RF1VR_Quick.rfm")) && !QuickDriveRfm.IsQuickDriveFile(Path.Combine(game, "rFm", "Missing.rfm")),
            "quick: marker recognises our file only");
        check(quick.Content.All(b => b < 0x80) && Encoding.ASCII.GetString(quick.Content).Contains("\r\n") && !Encoding.ASCII.GetString(quick.Content).Replace("\r\n", "").Contains('\n'),
            "quick: plain ANSI text with CRLF line ends");

        var parsed = RfText.Parse(RfText.Decode(quick.Content));
        var vehicleFilter = RfText.Get(parsed, "Vehicle Filter") ?? "";
        var trackFilter = RfText.Get(parsed, "Track Filter") ?? "";
        check(RfText.Get(parsed, "Mod Name") == QuickDriveRfm.ModName && vehicleFilter == "AND: Indie Racer" && trackFilter == "AND: IndieTrack",
            $"quick: filters are the car's class words (NO_AI dropped) and the track's words ({vehicleFilter} / {trackFilter})");
        check(RfFilter.Matches(vehicleFilter, l1.Classes) && !RfFilter.Matches(vehicleFilter, car("l2.veh").Classes) && !RfFilter.Matches(vehicleFilter, car("a1.veh").Classes),
            "quick: vehicle filter admits the chosen car, not other classes");
        check(RfFilter.Matches(trackFilter, indie.FilterProperties) && !RfFilter.Matches(trackFilter, track("Alpha_Ring").FilterProperties) &&
              !RfFilter.Matches(trackFilter, track("Night_Oval").FilterProperties), "quick: track filter admits the chosen track, not others");
        check(RfText.Block(parsed, "ConfigOverrides") is { Count: 0 } && RfText.Block(parsed, "DefaultScoring") is { Count: > 10 } &&
              RfText.Block(parsed, "SceneOrder") is { } order && order.Select(e => e.Key).SequenceEqual(["Indie_Track"]) &&
              RfText.Get(parsed, "StartingVehicle") == "l1" && RfText.Get(parsed, "DriveAnyUnlocked") == "2" && RfText.Get(parsed, "SafetyCar") == "pace.veh" &&
              RfText.Block(parsed, "PitGroupOrder") is { Count: 17 } && !parsed.Any(e => e.Key == "Season"),
            "quick: stock-shaped blocks, no redirects needed, no seasons");
        check(quick.Selection == new PlrSelection("RF1VR_Quick.rfm", "", @"GAMEDATA\VEHICLES\LOOSE\L1.VEH", @"GAMEDATA\LOCATIONS\INDIE\INDIE_TRACK\INDIE_TRACK.SCN",
            "Indie Track", @"GAMEDATA\LOCATIONS\INDIE\INDIE_TRACK\INDIE_TRACK.AIW"), "quick: PLR values point at the quick-drive mod: " + quick.Selection);

        var r3 = car("r3.veh");
        var redirected = QuickDriveRfm.Build(catalog, r3, track("Night_Oval"));
        var redirectedParsed = RfText.Parse(RfText.Decode(redirected.Content));
        check(RfText.Block(redirectedParsed, "ConfigOverrides") is { } overrides && RfText.Get(overrides, "VehiclesDir") is { } dir &&
              dir.Equals(@"GameData\RedirectCars\", StringComparison.OrdinalIgnoreCase) && RfText.Get(overrides, "TracksDir") is null &&
              RfText.Get(redirectedParsed, "SafetyCar") is null, "quick: car from a redirected folder gets VehiclesDir, no safety car there");
        var redirectedTrack = QuickDriveRfm.Build(catalog, car("a1.veh"), track("Redir_Track"));
        check(RfText.Block(RfText.Parse(RfText.Decode(redirectedTrack.Content)), "ConfigOverrides") is { } trackOverrides &&
              RfText.Get(trackOverrides, "TracksDir")?.Equals(@"GameData\RedirectTracks\", StringComparison.OrdinalIgnoreCase) == true,
            "quick: track from a redirected folder gets TracksDir");
        check(QuickDriveRfm.VehicleFilterFor(car("b1.veh")) == "AND: BetaCar Pro" && QuickDriveRfm.VehicleFilterFor(car("l3.veh")) == "*",
            "quick: comma classes become AND words; a car without classes gets *");
        check(Throws<IOException>(() => QuickDriveRfm.Build(catalog, car("a2.veh"), indie)), "quick: AI-only car refused");

        // End to end: the same files without our marker, read by the catalog as ordinary mods.
        foreach (var (name, content, carFile, scene) in new[] { ("QuickA.rfm", quick.Content, "l1", "Indie_Track"), ("QuickB.rfm", redirected.Content, "r3", "Night_Oval") })
        {
            var path = Path.Combine(game, "rFm", name);
            SafeFiles.WriteAtomically(path, content.AsSpan(QuickDriveRfm.Marker.Length));
            var reloaded = ModCatalog.Load(game);
            var mod = reloaded.FindMod(name);
            check(mod is not null && mod.Cars.Select(c => Path.GetFileNameWithoutExtension(c.Path)).SequenceEqual([carFile]) &&
                  mod.Tracks.Any(t => Path.GetFileNameWithoutExtension(t.ScnPath) == scene) && mod.Tracks.All(t => t.FilterProperties.Contains('*') || Path.GetFileNameWithoutExtension(t.ScnPath) == scene),
                $"quick: {name} re-read as a mod admits exactly {carFile} and {scene} (plus * tracks)");
            File.Delete(path);
        }
        var after = ModCatalog.Load(game);
        check(after.Mods.Count == 5 && after.LooseCars.Count == 6, "quick: catalog back to normal after the end-to-end files are gone");
    }

    private static void Cache(string game, string cacheDir, Action<bool, string> check)
    {
        var first = ModCatalog.Load(game);
        check(ReferenceEquals(first, ModCatalog.Load(game)), "cache: unchanged install returns the same catalog");

        var g2 = Path.Combine(game, @"GameData\Vehicles\Gamma\g2.veh");
        Write(g2, "Description=\"Gamma Touring\"\nClasses=\"Gamma GT Touring\"\n");
        File.SetLastWriteTimeUtc(g2, DateTime.UtcNow.AddMinutes(1));
        var changed = ModCatalog.Load(game);
        check(!ReferenceEquals(first, changed) && changed.ParsedFiles == 1 && changed.FindMod("AndMod.rfm")!.Cars.Count == 2 &&
              changed.LooseCars.All(c => c.FileName != "g2.veh"), $"cache: one changed .veh is re-read and re-filtered (parsed {changed.ParsedFiles})");

        var l4 = Path.Combine(game, @"GameData\Vehicles\Loose\l4.veh");
        Write(l4, "Description=Fourth\nClasses=Indie\n");
        var added = ModCatalog.Load(game);
        check(added.ParsedFiles == 1 && added.LooseCars.Any(c => c.FileName == "l4.veh"), "cache: a new .veh is picked up");
        File.Delete(l4);
        check(ModCatalog.Load(game).Cars.All(c => c.FileName != "l4.veh"), "cache: a removed .veh disappears");

        var withDisk = ModCatalog.Load(game, cacheDir);
        var cacheFiles = Directory.Exists(cacheDir) ? Directory.GetFiles(cacheDir, "catalog-*.json") : [];
        check(cacheFiles.Length == 1, "cache: JSON cache written to the caller's folder");
        ModCatalog.ClearMemoryCache();
        var fromDisk = ModCatalog.Load(game, cacheDir);
        check(fromDisk.ParsedFiles == 0 && fromDisk.Cars.Count == withDisk.Cars.Count && fromDisk.Tracks.Count == withDisk.Tracks.Count &&
              fromDisk.Cars.Zip(withDisk.Cars).All(p => p.First == p.Second), $"cache: JSON cache alone avoids re-reading files (parsed {fromDisk.ParsedFiles})");
        if (cacheFiles.Length == 1) Write(cacheFiles[0], "{ not json");
        ModCatalog.ClearMemoryCache();
        var afterCorrupt = ModCatalog.Load(game, cacheDir);
        check(afterCorrupt.ParsedFiles == afterCorrupt.Cars.Count + afterCorrupt.Tracks.Count && afterCorrupt.Mods.Count == 5,
            $"cache: a corrupt JSON cache is ignored and rebuilt (parsed {afterCorrupt.ParsedFiles})");
        check(Throws<ArgumentException>(() => ModCatalog.Load(game, Path.Combine(game, "UserData"))), "cache: a cache folder inside the game folder is refused");
    }

    // What the launcher says after reading an install again: cars, tracks and mods copied in or deleted by hand.
    private static void Rescan(string game, Action<bool, string> check)
    {
        BuildFixture(game);
        var first = DriveContent.Load(game);
        check(DriveContent.Load(game).ChangesSince(first) is null, "rescan: nothing changed, nothing to say");

        var veh = Path.Combine(game, @"GameData\Vehicles\Loose\l5.veh");
        Write(veh, "Description=Fifth Racer\nClasses=Indie\n");
        var withCar = DriveContent.Load(game);
        var said = withCar.ChangesSince(first);
        check(said == "Found a new car (Fifth Racer).", $"rescan: a car copied in is named ({said})");

        Write(Path.Combine(game, @"GameData\Locations\Delta\Delta_Ring.gdb"), "Delta_Ring\n{\n  Filter Properties = IndieTrack\n  TrackName = Delta Ring\n}\n");
        Write(Path.Combine(game, @"GameData\Locations\Delta\Delta_Ring.scn"), "SearchPath=.\n");
        Write(Path.Combine(game, @"rFm\Delta.rfm"), "Mod Name = Delta Cup\nVehicle Filter = Indie\nTrack Filter = IndieTrack\n");
        var withMore = DriveContent.Load(game);
        said = withMore.ChangesSince(withCar);
        check(said == "Found a new series (Delta Cup) and a new track (Delta Ring).", $"rescan: a series and a track copied in are named ({said})");

        File.Delete(veh);
        Directory.Delete(Path.Combine(game, @"GameData\Locations\Delta"), recursive: true);
        said = DriveContent.Load(game).ChangesSince(withMore);
        check(said == "No longer installed: a car (Fifth Racer) and a track (Delta Ring).", $"rescan: deleted ones are named ({said})");

        for (var i = 1; i <= 4; ++i) Write(Path.Combine(game, $@"GameData\Vehicles\Many\m{i}.veh"), $"Description=Many {i}\nClasses=Indie\n");
        said = DriveContent.Load(game).ChangesSince(withMore);
        check(said is not null && said.StartsWith("Found 4 new cars. ", StringComparison.Ordinal) && said.EndsWith("No longer installed: a car (Fifth Racer) and a track (Delta Ring).", StringComparison.Ordinal),
            $"rescan: many are counted, not listed ({said})");
    }

    private static void ConfigIni(string game, Action<bool, string> check)
    {
        Write(Path.Combine(game, "Config.ini"), "[VERSION]\nVersion=1.255000\n\n[COMPONENTS]\nVehiclesDir=Cars\\\nTracksDir=..\\Outside\\\nGamesDir=Mods\\\n");
        Write(Path.Combine(game, @"Mods\Only.rfm"), "Mod Name = Only\nVehicle Filter = X\nTrack Filter = Y\n");
        Write(Path.Combine(game, @"Mods\Outside.rfm"), "Mod Name = Outside\nVehicle Filter = X\nTrack Filter = Y\nConfigOverrides\n{\n  VehiclesDir=C:\\Windows\\\n}\n");
        Write(Path.Combine(game, @"Cars\X\x.veh"), "Description=\"X car\"\nClasses=\"X\"\n");
        Write(Path.Combine(game, @"GameData\Locations\T\T.gdb"), "T\n{\n  Filter Properties = Y\n  TrackName = Tee\n}\n");
        Write(Path.Combine(game, @"GameData\Locations\T\T.scn"), "SearchPath=.\n");
        var catalog = ModCatalog.Load(game);
        check(catalog.VehiclesDir == Path.Combine(game, "Cars") && catalog.ModsFolder == Path.Combine(game, "Mods") &&
              catalog.TracksDir == Path.Combine(game, @"GameData\Locations"), "config.ini: folders honoured; one pointing outside the game falls back");
        var only = catalog.FindMod("Only.rfm");
        check(only is { Cars.Count: 1, Tracks.Count: 1 } && ModCatalog.Selection(catalog, only, only.Cars[0], only.Tracks[0]).VehicleFile == @"CARS\X\X.VEH",
            "config.ini: mod content found in the configured folders");
        check(catalog.FindMod("Outside.rfm") is { Cars.Count: 0, Tracks.Count: 1 }, "config.ini: a VehiclesDir redirect outside the game folder lists no cars");
    }

    private static void Errors(string data, Action<bool, string> check)
    {
        check(Throws<IOException>(() => ModCatalog.Load(Path.Combine(data, "missing"))), "errors: missing game folder is a plain IOException");
        Directory.CreateDirectory(Path.Combine(data, "empty"));
        check(Throws<IOException>(() => ModCatalog.Load(Path.Combine(data, "empty"))), "errors: folder without rFm is a plain IOException");
    }

    // Read-only checks on the player's real install.
    private static void RealInstall(string cacheDir, Action<bool, string> check)
    {
        var watch = Stopwatch.StartNew();
        var catalog = ModCatalog.Load(SteamGame, cacheDir);
        var firstMs = watch.ElapsedMilliseconds;
        watch.Restart();
        var again = ModCatalog.Load(SteamGame, cacheDir);
        var secondMs = watch.ElapsedMilliseconds;
        check(ReferenceEquals(catalog, again), $"steam: {catalog.Cars.Count} cars, {catalog.Tracks.Count} tracks, {catalog.Mods.Count} mods; first scan {firstMs} ms, re-scan {secondMs} ms");

        foreach (var stock in new[] { "ANY_DEV_ONLY.rfm", "Lienz2006.rfm", "NSCRS06.rfm", "OWChallenge06.rfm", "SRGrandPrix05.rfm" })
            check(catalog.FindMod(stock) is not null, $"steam: stock mod {stock} found");
        foreach (var mod in catalog.Mods)
            check(mod.Cars.Count > 0 && mod.Tracks.Count > 0, $"steam: {mod.FileName} \"{mod.Name}\": {mod.Cars.Count} drivable cars, {mod.Tracks.Count} tracks");

        if (catalog.FindMod("NSCRS06.rfm") is { } nscrs)
            check(nscrs.Cars.Count > 0 && nscrs.Cars.All(c => RfFilter.Words(c.Classes).Overlaps(["StockCar", "NSCRS"])), "steam: NSCRS06 gives only the stock cars");
        if (catalog.FindMod("SRGrandPrix05.rfm") is { } srgp)
            check(srgp.Cars.All(c => RfFilter.Words(c.Classes).Overlaps(["Rhez", "ZR", "Howston", "Hammer"])) && srgp.Cars.Any(c => c.Classes.Contains("Howston")),
                "steam: SRGrandPrix05 gives the SRGP cars (Howston open-wheelers among them)");
        if (catalog.FindMod("OWChallenge06.rfm") is { } owc)
            check(owc.Cars.All(c => RfFilter.Words(c.Classes).Overlaps(["FormulaIS", "AcademyRacer", "rF3"])) && owc.Cars.All(c => c.Drivable),
                "steam: OWChallenge06 gives the open-wheelers, AI-only trainers left out");
        check(catalog.FindMod("ANY_DEV_ONLY.rfm") is { IsCatchAll: true }, "steam: ANY_DEV_ONLY is the catch-all");
        check(catalog.Tracks.All(t => File.Exists(t.ScnPath)), "steam: every track has its .scn");
        check(true, $"steam: loose content: {catalog.LooseCars.Count} cars, {catalog.LooseTracks.Count} tracks" +
                    (catalog.LooseCars.Count + catalog.LooseTracks.Count > 0 ? " (" + string.Join(", ", catalog.LooseCars.Select(c => c.FileName).Concat(catalog.LooseTracks.Select(t => t.SceneName)).Take(8)) + ")" : ""));

        // The selection stored in the player file must come out exactly the same.
        var userData = Path.Combine(SteamGame, "UserData");
        var plr = Directory.Exists(userData) ? Directory.GetDirectories(userData).SelectMany(d => Directory.GetFiles(d, "*.PLR")).FirstOrDefault() : null;
        if (plr is not null)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in RfText.Lines(RfText.ReadText(plr, 1 << 20)))
                if (RfText.TrySplit(RfText.StripComment(line), out var key, out var value)) values.TryAdd(key, value);
            var mod = catalog.FindMod(values.GetValueOrDefault("Game Description", ""));
            var car = catalog.FindCar(values.GetValueOrDefault("Vehicle File", ""));
            var track = catalog.FindTrack(values.GetValueOrDefault("Scene File", ""));
            if (mod is not null && car is not null && track is not null && mod.Cars.Contains(car) && mod.Tracks.Contains(track))
            {
                var selection = ModCatalog.Selection(catalog, mod, car, track);
                var same = selection.ToDictionary().All(p => p.Key == "Season" || values.GetValueOrDefault(p.Key) == p.Value);
                check(same, $"steam: {Path.GetFileName(plr)} selection reproduced exactly ({selection.GameDescription}, {selection.VehicleFile}, {selection.SceneFile}, \"{selection.SceneDescription}\", {selection.AiDatabaseFile})");
            }
        }

        if (catalog.FindMod("SRGrandPrix05.rfm") is { Cars.Count: > 0 } sr && catalog.FindMod("NSCRS06.rfm") is { Cars.Count: > 0 } ns)
        {
            var car = sr.Cars.FirstOrDefault(c => c.FileName.Equals("GRN_08.VEH", StringComparison.OrdinalIgnoreCase)) ?? sr.Cars[0];
            var track = sr.Tracks[0];
            var quick = QuickDriveRfm.Build(catalog, car, track);
            var parsed = RfText.Parse(RfText.Decode(quick.Content));
            var filter = RfText.Get(parsed, "Vehicle Filter") ?? "";
            var admitted = catalog.Cars.Count(c => c.Drivable && RfFilter.Matches(filter, c.Classes));
            check(RfFilter.Matches(filter, car.Classes) && !ns.Cars.Any(c => RfFilter.Matches(filter, c.Classes)) &&
                  RfFilter.Matches(RfText.Get(parsed, "Track Filter") ?? "", track.FilterProperties) && RfText.Get(parsed, "SafetyCar") == "Hammer_PC.veh",
                $"steam: quick drive for {car.FileName} on {track.SceneName}: \"{filter}\" admits {admitted} drivable cars, no stock cars");
        }
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
        catch (Exception) { return false; }
    }

    // Fixture text uses \n; written with CRLF unless lf, as ANSI 1252 unless utf8.
    private static void Write(string path, string text, bool lf = false, bool utf8 = false)
    {
        if (!lf) text = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
        SafeFiles.WriteAtomically(path, utf8 ? Encoding.UTF8.GetBytes(text) : RfText.Encode(text));
    }

    private static void WriteRaw(string path, byte[] bytes) => SafeFiles.WriteAtomically(path, bytes);

    private static void BuildFixture(string game)
    {
        string P(string relative) => Path.Combine(game, relative);

        Write(P(@"rFm\Alpha.rfm"), """
            // Game/Season Info:
            Mod Name = Alpha Series
            Mod Version = 1.2
            Track Filter = AlphaTrack
            Vehicle Filter = OR:<TAB>AlphaCar   BetaCar   // tabs and extra spaces
            SafetyCar = pace.veh

            ConfigOverrides
            {
              //VehiclesDir=GAMEDATA\VEHICLES\
              PluginsDir=PLUGINS\ALPHA\
            }

            Season = Alpha Cup
            {
              Vehicle Filter = AlphaCar
              SceneOrder
              {
                Alpha_Ring
              }
            }

            Drafting { BaseDropoff=0.180 }

            SceneOrder
            {
              Beta_Ring
            //  Night_Oval
              Alpha_Ring
            }
            """.Replace("<TAB>", "\t"));
        WriteRaw(P(@"rFm\Alpha_logo.tga"), [0, 0, 2]);
        WriteRaw(P(@"rFm\Alpha.tga"), [0, 0, 2]);
        Write(P(@"rFm\Redirect.rfm"), "Mod Name = \"Redirect Racing\"\nVehicle Filter = Redir\nTrack Filter = RedirTrack\nConfigOverrides\n{\n  VehiclesDir = GameData\\RedirectCars\\\n  TracksDir=GAMEDATA\\REDIRECTTRACKS\\\n}\n", lf: true);
        Write(P(@"rFm\AndMod.rfm"), "Mod Name = And Mod\nVehicle Filter = AND: Gamma, GT\nTrack Filter = &Oval !Night\n", lf: true);
        Write(P(@"rFm\ANY_DEV_ONLY.rfm"), "Mod Name = All Tracks and Vehicles\nTrack Filter   = *  // any track\nVehicle Filter = *  // any vehicle\n");
        Write(P(@"rFm\Broken.rfm"), "Mod Name = Österreich Cup\r\nMod Version =\nVehicle Filter = Austria\rTrack Filter = \"AlphaTrack\"\n}\nSeason = Unclosed\n{\n  SceneOrder\n  {\n    Star_Track\n", lf: true);
        Write(P(@"rFm\RF1VR_Quick.rfm"), QuickDriveRfm.Marker + " v1\nMod Name = Leftover\nVehicle Filter = *\nTrack Filter = *\n");
        Write(P(@"rFm\readme.txt"), "not a mod\n");

        Write(P(@"GameData\Vehicles\Alpha\a1.veh"), "// comment\nDefaultLivery=\"a1.dds\"\nNumber=1\nTeam=\"Team Alpha\"\nDriver=\"Ann Driver\"\nDescription=\"Alpha #1\"   // trailing comment\nClasses=\"Alpha 2005 AlphaCar\"\nCategory=\"Alpha,2005 Alpha\"\n");
        Write(P(@"GameData\Vehicles\Alpha\a2.veh"), "Description=Alpha AI\nClasses=AlphaCar AI_ONLY\n", lf: true);
        Write(P(@"GameData\Vehicles\Beta\b1.veh"), "Classes = \"BetaCar,Pro\"\nDescription = \"Mötor B1\"\nTeam=\"Bé Team\"\nNumber = 7\n");
        Write(P(@"GameData\Vehicles\Gamma\g1.veh"), "Description=\"Gamma GT\"\nClasses=\"Gamma GT\"\n");
        Write(P(@"GameData\Vehicles\Gamma\g2.veh"), "Description=\"Gamma Touring\"\nClasses=\"Gamma Touring\"\n");
        Write(P(@"GameData\Vehicles\Loose\l1.veh"), "Description=Loose Racer\nTeam=Indie\nClasses=Indie Racer NO_AI\n", lf: true);
        Write(P(@"GameData\Vehicles\Loose\l2.veh"), "Classes=\"Indie2\"\n");
        Write(P(@"GameData\Vehicles\Loose\l3.veh"), "Description=\"No Classes\"\n");
        Write(P(@"GameData\Vehicles\Austria\o1.veh"), "Description=\"Austrian\"\nClasses=\"Austria\"\n");
        Write(P(@"GameData\Vehicles\pace\pace.veh"), "Description=\"Pace\"\nClasses=\"2005 PaceCar NO_AI\"\n");
        Write(P(@"GameData\Vehicles\Redir\r2.veh"), "Description=\"Redir Two\"\nClasses=\"Redir\"\n");
        Write(P(@"GameData\Vehicles\Odd Folder\deep\car.VEH"), "Description=\"Odd\"\nClasses=\"Alpha AlphaCar\"\n");
        Write(P(@"GameData\RedirectCars\r1.veh"), "Description=\"Redirected One\"\nClasses=\"Redir 2006\"\n");
        Write(P(@"GameData\RedirectCars\r3.veh"), "Description=\"Other Car\"\nClasses=\"Other\"\n");

        void TrackFiles(string folder, string stem, string gdb, bool aiw = true, string gdbName = "")
        {
            Write(P(Path.Combine(folder, (gdbName.Length > 0 ? gdbName : stem + ".gdb"))), gdb);
            Write(P(Path.Combine(folder, stem + ".scn")), "SearchPath=.\n");
            if (aiw) Write(P(Path.Combine(folder, stem + ".aiw")), "[Waypoint]\n");
        }
        TrackFiles(@"GameData\Locations\AlphaRing\Alpha_Ring", "Alpha_Ring",
            "Alpha_Ring\n{\n  Filter Properties = AlphaTrack 2005\n  TrackName = Alpha Ring\n  EventName = Alpha 200\n  VenueName = Alpha Park\n  Location = Alphaville\n}\n");
        TrackFiles(@"GameData\Locations\Beta\Beta_Ring", "Beta_Ring",
            "BETA_RING\n{\n//  Filter Properties = Wrong\n  Filter Properties = AlphaTrack Oval\n  TrackName = Beta Ring\n  EventName = Beta 300\n}\n", gdbName: "BETA_RING.GDB");
        TrackFiles(@"GameData\Locations\Night\Night_Oval", "Night_Oval", "Night_Oval\n{\n  Filter Properties = Oval Night\n  TrackName = Night Oval\n}\n");
        TrackFiles(@"GameData\Locations\Indie\Indie_Track", "Indie_Track", "Indie_Track\n{\n\tFilter Properties=IndieTrack\n\tTrackName=Indie Track\n}\n", aiw: false);
        TrackFiles(@"GameData\Locations\Star\Star_Track", "Star_Track", "Star_Track\n{\n  Filter Properties = Whatever *\n  TrackName = Star Track\n}\n");
        Write(P(@"GameData\Locations\NoScn\NoScn.gdb"), "NoScn\n{\n  Filter Properties = AlphaTrack\n}\n");
        Write(P(@"GameData\Locations\Orphan\Orphan.scn"), "SearchPath=.\n");
        TrackFiles(@"GameData\RedirectTracks\Redir_Track", "Redir_Track", "Redir_Track\n{\n  Filter Properties = RedirTrack\n  TrackName = Redirect Track\n}\n");
    }
}
