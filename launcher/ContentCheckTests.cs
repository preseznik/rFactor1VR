using System.Text;

namespace RFactor1VR;

// The Mods tab's content check (ContentCheck.cs) on a fixture install with known faults: missing
// .veh files and MAS archives (one shared by two liveries), a layout without an AI path, a mod
// that fits nothing; and files it must not report (in a parent folder, elsewhere in GameData,
// packed in a MAS archive).
internal static class ContentCheckTests
{
    public static void Run(string data, Action<bool, string> check)
    {
        try { Check(Path.Combine(data, "game"), check); }
        catch (Exception e) { check(false, $"content check: threw {e.GetType().Name}: {e.Message}"); }
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(text.Replace("\n", "\r\n")));
    }

    // A MAS 2 archive's header and file table (no file data).
    internal static byte[] Mas(params string[] files)
    {
        var bytes = new byte[0x1C + files.Length * 256];
        Convert.FromHexString("C8CFD2D8CED8E6C9CADDD8BEBBA6BF90").CopyTo(bytes, 0);
        BitConverter.GetBytes(files.Length).CopyTo(bytes, 0x14);
        for (var i = 0; i < files.Length; i++)
        {
            BitConverter.GetBytes(0x11).CopyTo(bytes, 0x1C + i * 256);
            Encoding.ASCII.GetBytes(files[i]).CopyTo(bytes, 0x1C + i * 256 + 4);
        }
        return bytes;
    }

    private static void Check(string game, Action<bool, string> check)
    {
        string P(string relative) => Path.Combine(game, relative);
        Write(P(@"rFm\Cup.rfm"), "Mod Name = Cup Series\nVehicle Filter = Cup\nTrack Filter = CupTrack\n");
        Write(P(@"rFm\Empty.rfm"), "Mod Name = Empty Series\nVehicle Filter = Nothing\nTrack Filter = Nowhere\n");

        var cupVeh = "HDVehicle=cup.hdv\nGraphics=cup.gen\nSounds=shared.sfx\nCameras=cup.cam\nHeadPhysics=Headphysics.ini\nUpgrades=cup_upgrades.ini\nClasses=\"Cup\"\nDescription=\"Cup {0}\"\nNumber={0}\n";
        Write(P(@"GameData\Vehicles\Cup\Team1\c1.veh"), string.Format(cupVeh, 1));
        Write(P(@"GameData\Vehicles\Cup\Team2\c2.veh"), string.Format(cupVeh, 2));
        Write(P(@"GameData\Vehicles\Cup\cup.hdv"), "[GENERAL]\n");
        Write(P(@"GameData\Vehicles\Cup\cup.gen"), " SearchPath=<VEHDIR>\n SearchPath=<VEHDIR>/Cup\n SearchPath=<TEAMDIR>\n MASFile=cup.mas\n MASFile=cupmaps.mas\n MASFile=gone.mas // a pack not installed\n");
        File.WriteAllBytes(P(@"GameData\Vehicles\Cup\cup.mas"), Mas("cup_body.gmt", "cup.cam"));
        File.WriteAllBytes(P(@"GameData\Vehicles\cupmaps.mas"), Mas("cup_maps.dds"));
        Write(P(@"GameData\Vehicles\Headphysics.ini"), "[x]\n");
        Write(P(@"GameData\Sounds\shared.sfx"), "x\n");
        Write(P(@"GameData\Vehicles\Solo\s1.veh"), "HDVehicle=solo.hdv\nGraphics=solo.gen\nClasses=\"Cup\"\nDescription=\"Solo\"\n");

        Write(P(@"GameData\Locations\Ring\Ring_GP\Ring_GP.gdb"), "Ring_GP\n{\n  Filter Properties = CupTrack\n  TrackName = Ring GP\n}\n");
        Write(P(@"GameData\Locations\Ring\Ring_GP\Ring_GP.scn"), "SearchPath=.\nSearchPath=Ring\nSearchPath=Ring\\Ring_GP\nMASFile=Ring.mas\nMASFile=COMMONMAPS.MAS\n");
        Write(P(@"GameData\Locations\Ring\Ring_GP\Ring_GP.aiw"), "[Waypoint]\n");
        Write(P(@"GameData\Locations\Ring\Ring_Short\Ring_Short.gdb"), "Ring_Short\n{\n  Filter Properties = CupTrack\n  TrackName = Ring Short\n}\n");
        Write(P(@"GameData\Locations\Ring\Ring_Short\Ring_Short.scn"), "SearchPath=.\nSearchPath=Ring\nMASFile=Ring.mas\nMASFile=COMMONMAPS.MAS\n");
        File.WriteAllBytes(P(@"GameData\Locations\Ring\Ring.mas"), Mas("track.gmt"));

        var catalog = ModCatalog.Load(game);
        var problems = ContentCheck.Run(catalog, c => Path.GetFileNameWithoutExtension(c.Path), t => t.TrackName, m => m.Name);
        string Rows() => string.Join(" | ", problems.Select(p => $"{p.Severity} {p.Kind} {p.Content}: {p.Problem}"));

        check(problems.Any(p => p is { Severity: ContentSeverity.Error, Kind: "Car", Content: "c1 and 1 more", Problem: "Upgrades file cup_upgrades.ini is missing" }),
            $"content check: a file both liveries of a car name, missing, is one row ({Rows()})");
        check(problems.Any(p => p is { Severity: ContentSeverity.Error, Content: "c1 and 1 more", Problem: "MAS archive gone.mas is missing (loaded by cup.gen)" }) &&
              !problems.Any(p => p.Problem.Contains("cup.mas") || p.Problem.Contains("cupmaps.mas")),
            "content check: a MAS archive the graphics file loads is found through its SearchPath entries, or reported missing");
        check(problems.Count(p => p.Content == "s1") == 2 && problems.Any(p => p.Problem == "HDVehicle file solo.hdv is missing") && problems.Any(p => p.Problem == "Graphics file solo.gen is missing"),
            "content check: each missing file of a car is named");
        check(!problems.Any(p => p.Problem.Contains("shared.sfx") || p.Problem.Contains("Headphysics") || p.Problem.Contains("cup.cam") || p.Problem.Contains("cup.hdv")),
            "content check: files in a parent folder, elsewhere in GameData or packed in a MAS archive are not reported");
        check(problems.Any(p => p is { Kind: "Track", Content: "Ring GP and 1 more", Problem: "MAS archive COMMONMAPS.MAS is missing" }) && !problems.Any(p => p.Problem.Contains("Ring.mas")),
            "content check: a MAS archive both layouts of a track need, missing, is one row");
        check(problems.Any(p => p is { Severity: ContentSeverity.Warning, Kind: "Track", Content: "Ring Short" } && p.Problem.StartsWith("No AI path")),
            "content check: a layout without an AI path is a warning");
        check(problems.Count(p => p is { Kind: "Mod", Content: "Empty Series", Severity: ContentSeverity.Warning }) == 2 && !problems.Any(p => p.Content == "Cup Series"),
            "content check: a mod that fits no installed car or track is a warning");
        check(problems.Count == 8 && problems.TakeWhile(p => p.Severity == ContentSeverity.Error).Count() == 5, $"content check: errors first ({problems.Count} rows: {Rows()})");
        check(ContentCheck.MasNames(P(@"GameData\Vehicles\Cup\cup.mas")).SequenceEqual(["cup_body.gmt", "cup.cam"]) && !ContentCheck.MasNames(P(@"GameData\Vehicles\Cup\cup.gen")).Any(),
            "content check: a MAS archive's file table is read; other files are not archives");
    }
}
