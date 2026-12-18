using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace RFactor1VR;

// Self-checks for ModArchiveInstaller. data must be an empty scratch folder; fixtures are built in code, and the
// real archives in RealArchives (untrusted mods from the web) are used when that folder exists.
internal static class ModArchiveTests
{
    private const string RealArchives = @"C:\Temp\rFact0or Concent";

    public static void Run(string data, Action<bool, string> check)
    {
        Directory.CreateDirectory(data);
        var context = new Context(data, check);
        NestedRoot(context);
        DirectVehiclesAndLocations(context);
        PlacedByOwnFiles(context);
        UnsafeEntries(context);
        ZipBombCaps(context);
        NothingInstallable(context);
        AlternativesAndDuplicates(context);
        LinksAndEncryption(context);
        Rar5Container(context);
        CollisionsInstallUninstall(context);
        LianaTexture(context);
        InterruptedInstall(context);
        FailedInstallRollsBack(context);
        ModifiedAfterInstall(context);
        LinkInGameFolder(context);
        RealArchiveRoundTrips(context);
    }

    private sealed class Context(string data, Action<bool, string> check)
    {
        public string Data { get; } = data;
        public Action<bool, string> Check { get; } = check;
        public string Fixtures { get; } = Directory.CreateDirectory(Path.Combine(data, "fixtures")).FullName;
        public string Staging { get; } = Path.Combine(data, "staging");
        public string Receipts { get; } = Path.Combine(data, "receipts");
        private int _zips;

        public string Zip(params (string Name, string? Text)[] entries) => Zip(ZipBytes(entries));

        public string Zip(byte[] bytes, string extension = ".zip")
        {
            var path = Path.Combine(Fixtures, $"fixture{++_zips}{extension}");
            File.WriteAllBytes(path, bytes);
            return path;
        }

        public bool StagingIsEmpty => !Directory.Exists(Staging) || !Directory.EnumerateFileSystemEntries(Staging).Any();
    }

    // ---------------------------------------------------------------- Inspect

    private static void NestedRoot(Context c)
    {
        var plan = ModArchiveInstaller.Inspect(c.Zip(
            ("My Mod v1.2/", null),
            ("My Mod v1.2/gamedata/Vehicles/Car/car.veh", "veh"),
            ("My Mod v1.2/GameData/Locations/Track/track.gdb", "gdb"),
            ("My Mod v1.2/rFm/MyMod.rfm", "rfm"),
            ("My Mod v1.2/uidata/MyMod/rfm.uit", "ui"),
            ("My Mod v1.2/Music/MyMod/menu.mp3", "music"),
            ("My Mod v1.2/Docs/UIData/screenshot.jpg", "not beside GameData"),
            ("My Mod v1.2/UserData/player/player.PLR", "player file"),
            ("__MACOSX/My Mod v1.2/GameData/Vehicles/Car/._car.veh", "resource fork"),
            ("My Mod v1.2/Readme.txt", "read me")), c.Staging);
        var targets = plan.Files.Select(file => file.TargetPath).ToArray();
        c.Check(plan.CanInstall && Same(targets, @"GameData\Locations\Track\track.gdb", @"GameData\Vehicles\Car\car.veh",
                    @"Music\MyMod\menu.mp3", @"rFm\MyMod.rfm", @"UIData\MyMod\rfm.uit"),
            "nested root: My Mod v1.2/GameData (any case), rFm and the UIData/Music beside them map onto the game: " + string.Join(", ", targets));
        c.Check(plan.Anchors.Count == 4 && plan.Anchors.Any(a => a.GameFolder == "GameData" && a.FileCount == 2) && plan.Anchors.Any(a => a.GameFolder == "UIData"),
            "nested root: anchors " + string.Join("; ", plan.Anchors.Select(a => $"{a.ArchiveFolder} -> {a.GameFolder} ({a.FileCount})")));
        c.Check(Same(plan.Ignored.Select(file => file.Path), @"__MACOSX\My Mod v1.2\GameData\Vehicles\Car\._car.veh",
                    @"My Mod v1.2\Docs\UIData\screenshot.jpg", @"My Mod v1.2\Readme.txt", @"My Mod v1.2\UserData\player\player.PLR"),
            "nested root: readme, player files, stray UIData and macOS clutter are reported as ignored: " +
            string.Join(", ", plan.Ignored.Select(i => $"{i.Path} ({i.Reason})")));
        var sequential = InspectSequentially(plan.ArchivePath, c.Staging);
        c.Check(Snapshot(sequential.StagingFolder) == Snapshot(plan.StagingFolder) && sequential.Files.Count == plan.Files.Count,
            "nested root: front-to-back decoding (used for solid archives) stages the same files");
        ModArchiveInstaller.DeleteStaging(sequential);
        ModArchiveInstaller.DeleteStaging(plan);
        c.Check(!Directory.Exists(plan.StagingFolder), "nested root: DeleteStaging removes the staging folder");
    }

    private static void DirectVehiclesAndLocations(Context c)
    {
        var plan = ModArchiveInstaller.Inspect(c.Zip(
            ("Vehicles/Car/car.veh", "veh"),
            ("locations/Track/track.gdb", "gdb"),
            ("Sounds/engine.wav", "wav"),
            ("Docs/Sounds/not-game-data.wav", "doc"),
            ("Readme.txt", "read me")), c.Staging);
        var targets = plan.Files.Select(file => file.TargetPath).ToArray();
        c.Check(plan.CanInstall && Same(targets, @"GameData\Locations\Track\track.gdb", @"GameData\Sounds\engine.wav", @"GameData\Vehicles\Car\car.veh"),
            "direct Vehicles/Locations at the top map under GameData (with sibling Sounds): " + string.Join(", ", targets));
        c.Check(Same(plan.Ignored.Select(file => file.Path), @"Docs\Sounds\not-game-data.wav", "Readme.txt"),
            "direct Vehicles/Locations: unrelated Sounds folder and readme ignored");
        ModArchiveInstaller.DeleteStaging(plan);
    }

    // Archives with no GameData, rFm, Vehicles or Locations folder, as tracks and cars are often shared: placed by
    // the folders their own .scn and .gen files name (as Melbourne25.rar and WaterWorld.zip on the mod sites).
    private const string MelbourneScene = "// scene\r\nSearchPath=Melbourne25\r\nSearchPath=Melbourne25\\Melbourne \r\nSearchPath=.\r\n" +
                                          "MASFile=sky.mas\r\nMASFile=melbourne.mas\r\nMASFile=COMMONMAPS.MAS\r\nInstance=track\r\n";

    private static void PlacedByOwnFiles(Context c)
    {
        string[] Targets(ModArchivePlan plan) => plan.Files.Select(file => file.TargetPath).ToArray();
        string Anchors(ModArchivePlan plan) => string.Join("; ", plan.Anchors.Select(a => $"\"{a.ArchiveFolder}\" -> {a.GameFolder} ({a.FileCount})"));

        // The track's own folder at the top, as Melbourne25.rar.
        var plan = ModArchiveInstaller.Inspect(c.Zip(
            ("Melbourne25/Melbourne/Melbourne.scn", MelbourneScene),
            ("Melbourne25/Melbourne/Melbourne.gdb", "gdb"),
            ("Melbourne25/Melbourne/Melbourne.aiw", "aiw"),
            ("Melbourne25/melbourne.mas", "mas"),
            ("Melbourne25/sky.mas", "sky")), c.Staging);
        c.Check(plan.CanInstall && Same(Targets(plan), @"GameData\Locations\Melbourne25\Melbourne\Melbourne.aiw", @"GameData\Locations\Melbourne25\Melbourne\Melbourne.gdb",
                    @"GameData\Locations\Melbourne25\Melbourne\Melbourne.scn", @"GameData\Locations\Melbourne25\melbourne.mas", @"GameData\Locations\Melbourne25\sky.mas") &&
                Anchors(plan) == @"""Melbourne25"" -> GameData\Locations\Melbourne25 (5)" && plan.Notes.Any(note => note.Contains("no GameData folder")),
            "own files: a track's folder at the top goes under GameData\\Locations, as its .scn says: " + Describe(plan));
        var game = MakeGame(Path.Combine(c.Data, "game-own-files"));
        var before = Snapshot(game);
        var receipt = ModArchiveInstaller.Install(plan, game, c.Receipts);
        c.Check(Read(game, @"GameData\Locations\Melbourne25\Melbourne\Melbourne.scn") == MelbourneScene && Read(game, @"GameData\Locations\Melbourne25\sky.mas") == "sky",
            "own files: the track installs into GameData\\Locations\\Melbourne25");
        c.Check(ModArchiveInstaller.Uninstall(receipt, game).Clean && Snapshot(game) == before, "own files: uninstalling the track leaves the game folder as before");
        ModArchiveInstaller.DeleteStaging(plan);

        // The track's files loose at the top, as WaterWorld.zip: its .scn names the folder.
        plan = ModArchiveInstaller.Inspect(c.Zip(
            ("WaterWorld.scn", "SearchPath=.\r\nSearchPath=WaterWorld\\\r\nMASFile=WaterWorld.mas\r\nMASFile=RFE_75Tracks.MAS\r\n"),
            ("WaterWorld.gdb", "gdb"),
            ("WaterWorld.mas", "mas"),
            ("xfinish.gmt", "gmt")), c.Staging);
        c.Check(plan.CanInstall && Same(Targets(plan), @"GameData\Locations\WaterWorld\WaterWorld.gdb", @"GameData\Locations\WaterWorld\WaterWorld.mas",
                    @"GameData\Locations\WaterWorld\WaterWorld.scn", @"GameData\Locations\WaterWorld\xfinish.gmt") &&
                Anchors(plan) == @""""" -> GameData\Locations\WaterWorld (4)",
            "own files: a track's loose files go into the folder its .scn names: " + Describe(plan));
        ModArchiveInstaller.DeleteStaging(plan);

        // A wrapper folder of another name around a part of the track's path: the names that match are the game's.
        plan = ModArchiveInstaller.Inspect(c.Zip(
            ("Albert Park v2/Melbourne/Melbourne.scn", MelbourneScene),
            ("Albert Park v2/Melbourne/Melbourne.gdb", "gdb"),
            ("Albert Park v2/melbourne.mas", "mas"),
            ("Albert Park v2/sky.mas", "sky")), c.Staging);
        c.Check(plan.CanInstall && Same(Targets(plan), @"GameData\Locations\Melbourne25\Melbourne\Melbourne.gdb", @"GameData\Locations\Melbourne25\Melbourne\Melbourne.scn",
                    @"GameData\Locations\Melbourne25\melbourne.mas", @"GameData\Locations\Melbourne25\sky.mas"),
            "own files: a renamed wrapper folder takes the name the .scn looks for: " + Describe(plan));
        ModArchiveInstaller.DeleteStaging(plan);

        // The whole path under a wrapper with a readme beside it: the wrapper and the readme stay out.
        plan = ModArchiveInstaller.Inspect(c.Zip(
            ("Melbourne 2025 by Someone/Readme.txt", "read me"),
            ("Melbourne 2025 by Someone/Melbourne25/Melbourne/Melbourne.scn", MelbourneScene),
            ("Melbourne 2025 by Someone/Melbourne25/Melbourne/Melbourne.gdb", "gdb"),
            ("Melbourne 2025 by Someone/Melbourne25/melbourne.mas", "mas")), c.Staging);
        c.Check(plan.CanInstall && Same(Targets(plan), @"GameData\Locations\Melbourne25\Melbourne\Melbourne.gdb", @"GameData\Locations\Melbourne25\Melbourne\Melbourne.scn",
                    @"GameData\Locations\Melbourne25\melbourne.mas") &&
                Same(plan.Ignored.Select(file => file.Path), @"Melbourne 2025 by Someone\Readme.txt"),
            "own files: a wrapper folder and its readme are left out: " + Describe(plan));
        ModArchiveInstaller.DeleteStaging(plan);

        // A car mod's folder: its .gen names its .mas under <VEHDIR>; spinner .gen files name nothing; the .rfm goes to rFm.
        plan = ModArchiveInstaller.Inspect(c.Zip(
            ("LEMANS98/911 GT1/911GT1.gen", "SearchPath=<VEHDIR>\r\nMASFile=LEMANS98\\911 GT1\\911GT1.MAS\r\n"),
            ("LEMANS98/911 GT1/911GT1_spinner.gen", "Instance=spinner\r\n"),
            ("LEMANS98/911 GT1/911GT1.MAS", "mas"),
            ("LEMANS98/911 GT1/Team/98008_911GT1.veh", "veh"),
            ("LEMANS98/Vview.scn", "SearchPath=<VEHDIR>LEMANS98\r\n"),
            ("LeMans98.rfm", "rfm")), c.Staging);
        c.Check(plan.CanInstall && Same(Targets(plan), @"GameData\Vehicles\LEMANS98\911 GT1\911GT1.gen", @"GameData\Vehicles\LEMANS98\911 GT1\911GT1.MAS",
                    @"GameData\Vehicles\LEMANS98\911 GT1\911GT1_spinner.gen", @"GameData\Vehicles\LEMANS98\911 GT1\Team\98008_911GT1.veh",
                    @"GameData\Vehicles\LEMANS98\Vview.scn", @"rFm\LeMans98.rfm"),
            "own files: a car mod's folder goes under GameData\\Vehicles, as its .gen says, and its .rfm into rFm: " + Describe(plan));
        ModArchiveInstaller.DeleteStaging(plan);

        // A .scn names folders outside the game: those names are dropped and the track keeps its own folder.
        plan = ModArchiveInstaller.Inspect(c.Zip(
            ("Track/Track.scn", "SearchPath=..\\..\\Windows\r\nSearchPath=C:\\Windows\r\nSearchPath=<VEHDIR>x\r\nMASFile=..\\evil.mas\r\n"),
            ("Track/Track.gdb", "gdb"),
            ("Track/Track.mas", "mas")), c.Staging);
        c.Check(plan.CanInstall && Same(Targets(plan), @"GameData\Locations\Track\Track.gdb", @"GameData\Locations\Track\Track.mas", @"GameData\Locations\Track\Track.scn"),
            "own files: search paths that leave the game folder are ignored: " + Describe(plan));
        ModArchiveInstaller.DeleteStaging(plan);

        // Two tracks loose at the top that ask for different folders: refused rather than guessed.
        plan = ModArchiveInstaller.Inspect(c.Zip(
            ("A.scn", "SearchPath=TrackA\r\n"), ("A.gdb", "gdb"),
            ("B.scn", "SearchPath=TrackB\r\n"), ("B.gdb", "gdb")), c.Staging);
        c.Check(!plan.CanInstall && plan.Problem?.Contains("different folders") == true, $"own files: conflicting tracks at the top are refused: {plan.Problem}");
        ModArchiveInstaller.DeleteStaging(plan);

        // Skins for a car mod: .veh files with no .gen to say where; a car mod's .scn without a .gdb is no track.
        plan = ModArchiveInstaller.Inspect(c.Zip(
            ("Blue Team/blue.veh", "veh"), ("Blue Team/blue.dds", "dds"), ("Vview.scn", "SearchPath=<VEHDIR>Mod\r\n")), c.Staging);
        c.Check(!plan.CanInstall && plan.Problem?.Contains("skin or team pack") == true, $"own files: a skin pack is not placed by guessing: {plan.Problem}");
        ModArchiveInstaller.DeleteStaging(plan);
    }

    private static void UnsafeEntries(Context c)
    {
        (string Entry, string Expect, string Label)[] cases =
        [
            ("../evil.txt", "..", "traversal ../"),
            ("GameData/../../evil.txt", "..", "traversal inside a path"),
            ("/abs/evil.txt", "absolute", "absolute path"),
            ("C:/evil.txt", "drive letter", "drive letter"),
            (@"\\server\share\evil.txt", "absolute", "UNC path"),
            ("GameData/Vehicles/a.txt:hidden", "alternate data stream", "alternate data stream"),
            ("GameData/CON.txt", "device name", "device name"),
            ("GameData/evil.../x.txt", "dot or a space", "trailing dots"),
        ];
        foreach (var (entry, expect, label) in cases)
        {
            var zip = c.Zip(("GameData/Vehicles/ok.txt", "ok"), (entry, "evil"));
            var error = Failure(() => ModArchiveInstaller.Inspect(zip, c.Staging));
            c.Check(error is ModArchiveException && error.Message.Contains(expect, StringComparison.OrdinalIgnoreCase),
                $"unsafe entry ({label}) is refused: {error?.Message}");
        }
        c.Check(c.StagingIsEmpty, "unsafe entries leave no staging folder behind");
        c.Check(!File.Exists(Path.Combine(c.Data, "evil.txt")) && !File.Exists(Path.Combine(c.Data, "..", "evil.txt")) && !File.Exists(@"C:\evil.txt"),
            "unsafe entries wrote nothing outside staging");
    }

    private static void ZipBombCaps(Context c)
    {
        var thousand = new string('x', 1000);
        var honest = c.Zip(("GameData/a.txt", thousand), ("GameData/b.txt", thousand), ("GameData/c.txt", thousand));
        var error = Failure(() => ModArchiveInstaller.Inspect(honest, c.Staging, new ModArchiveLimits(100, 2000)));
        c.Check(error is ModArchiveException && error.Message.Contains("zip bomb"), $"size cap from headers: {error?.Message}");

        var many = c.Zip(Enumerable.Range(0, 5).Select(i => ($"GameData/{i}.txt", (string?)"x")).ToArray());
        error = Failure(() => ModArchiveInstaller.Inspect(many, c.Staging, new ModArchiveLimits(3, 1 << 30)));
        c.Check(error is ModArchiveException && error.Message.Contains("entries"), $"entry count cap: {error?.Message}");

        // Headers that understate the size: only counting the bytes as they are unpacked catches these.
        foreach (var claimed in new uint[] { 10, 0 })
        {
            var bytes = ZipBytes(("GameData/Vehicles/bomb.txt", new string('\0', 100_000)));
            PatchEntry(bytes, "GameData/Vehicles/bomb.txt", (zip, at, central) => BitConverter.TryWriteBytes(zip.AsSpan(at + (central ? 24 : 22), 4), claimed));
            var lying = c.Zip(bytes);
            error = Failure(() => ModArchiveInstaller.Inspect(lying, c.Staging, new ModArchiveLimits(100, 50_000)));
            c.Check(error is ModArchiveException && error.Message.Contains("zip bomb"), $"size cap while streaming (header claims {claimed} bytes): {error?.Message}");
        }
        c.Check(c.StagingIsEmpty, "refused zip bombs leave no staging folder behind");
    }

    private static void NothingInstallable(Context c)
    {
        var plan = ModArchiveInstaller.Inspect(c.Zip(("Mod Installer.exe", "MZ"), ("readme.txt", "run the installer")), c.Staging);
        c.Check(!plan.CanInstall && plan.Problem?.Contains("installer") == true && plan.Ignored.Count == 2, $"installer archive: {plan.Problem}");
        ModArchiveInstaller.DeleteStaging(plan);

        plan = ModArchiveInstaller.Inspect(c.Zip(("inner/Mod.rar", "Rar!"), ("readme.txt", "x")), c.Staging);
        c.Check(!plan.CanInstall && plan.Problem?.Contains("another archive") == true && plan.NestedArchives.SequenceEqual([@"inner\Mod.rar"]),
            $"archive in an archive: {plan.Problem}");
        ModArchiveInstaller.DeleteStaging(plan);

        plan = ModArchiveInstaller.Inspect(c.Zip(("readme.txt", "x"), ("Pictures/shot.jpg", "jpg")), c.Staging);
        c.Check(!plan.CanInstall && plan.Problem?.Contains("No GameData") == true, $"no game folders: {plan.Problem}");
        ModArchiveInstaller.DeleteStaging(plan);

        plan = ModArchiveInstaller.Inspect(c.Zip(), c.Staging);
        c.Check(!plan.CanInstall && plan.Problem?.Contains("empty") == true, $"empty archive: {plan.Problem}");
        ModArchiveInstaller.DeleteStaging(plan);

        plan = ModArchiveInstaller.Inspect(c.Zip(("GameData/Vehicles/Car/car.veh", "veh"), ("GameData/Vehicles/Car/setup.exe", "MZ")), c.Staging);
        c.Check(plan.CanInstall && plan.Files.Count == 1 && plan.Ignored.Any(file => file.Reason.Contains("programs")), "programs inside GameData are never installed");
        ModArchiveInstaller.DeleteStaging(plan);

        var notArchive = c.Zip(Encoding.UTF8.GetBytes("this is not an archive"));
        var error = Failure(() => ModArchiveInstaller.Inspect(notArchive, c.Staging));
        c.Check(error is ModArchiveException && error.Message.Contains("could not be unpacked"), $"not an archive: {error?.Message}");

        var program = c.Zip(Encoding.UTF8.GetBytes("MZ"), ".exe");
        error = Failure(() => ModArchiveInstaller.Inspect(program, c.Staging));
        c.Check(error is ModArchiveException && error.Message.Contains("is a program"), $"choosing an installer .exe: {error?.Message}");
        c.Check(c.StagingIsEmpty, "plans that were discarded leave no staging folder behind");
    }

    private static void AlternativesAndDuplicates(Context c)
    {
        var plan = ModArchiveInstaller.Inspect(c.Zip(
            ("Low detail/GameData/Vehicles/Car/car.veh", "low"),
            ("High detail/GameData/Vehicles/Car/car.veh", "high")), c.Staging);
        c.Check(!plan.CanInstall && plan.Problem?.Contains("different versions") == true, $"two GameData folders with different copies: {plan.Problem}");
        ModArchiveInstaller.DeleteStaging(plan);

        plan = ModArchiveInstaller.Inspect(c.Zip(
            ("Part 1/GameData/Shared/common.txt", "same"),
            ("Part 2/GameData/Shared/common.txt", "same"),
            ("Part 2/GameData/Vehicles/Car/car.veh", "veh"),
            ("Part 2/GameData/Vehicles/Car/car.veh", "veh, second copy")), c.Staging);
        var car = plan.Files.SingleOrDefault(file => file.TargetPath.EndsWith("car.veh"));
        c.Check(plan.CanInstall && plan.Files.Count == 2 && plan.Notes.Count == 2 && car is not null &&
                File.ReadAllText(Path.Combine(plan.StagingFolder, car.StagedPath)) == "veh, second copy",
            "identical copies in two GameData folders install once; a repeated entry keeps its last copy: " + string.Join(" / ", plan.Notes));
        ModArchiveInstaller.DeleteStaging(plan);

        var damaged = ZipBytes(("GameData/Vehicles/Car/car.veh", "veh"));
        PatchEntry(damaged, "GameData/Vehicles/Car/car.veh", (zip, at, central) => zip[at + (central ? 16 : 14)] ^= 0xFF);
        var error = Failure(() => ModArchiveInstaller.Inspect(c.Zip(damaged), c.Staging));
        c.Check(error is ModArchiveException && error.Message.Contains("damaged"), $"checksum mismatch is refused: {error?.Message}");
        c.Check(c.StagingIsEmpty, "conflicting and damaged archives leave no staging folder behind");
    }

    private static void LinksAndEncryption(Context c)
    {
        const string name = "GameData/Vehicles/link";
        var unixLink = ZipBytes((name, "../../../Windows"));
        PatchEntry(unixLink, name, (zip, at, central) =>
        {
            if (!central) return;
            zip[at + 5] = 3; // made by Unix
            BitConverter.TryWriteBytes(zip.AsSpan(at + 38, 4), 0xA1FFu << 16); // S_IFLNK | 0777
        });
        var error = Failure(() => ModArchiveInstaller.Inspect(c.Zip(unixLink), c.Staging));
        c.Check(error is ModArchiveException && error.Message.Contains("link"), $"Unix symbolic link entry is refused: {error?.Message}");

        var windowsLink = ZipBytes((name, ""));
        PatchEntry(windowsLink, name, (zip, at, central) =>
        {
            if (central) BitConverter.TryWriteBytes(zip.AsSpan(at + 38, 4), 0x420u); // FILE_ATTRIBUTE_REPARSE_POINT | ARCHIVE
        });
        error = Failure(() => ModArchiveInstaller.Inspect(c.Zip(windowsLink), c.Staging));
        c.Check(error is ModArchiveException && error.Message.Contains("link"), $"reparse point entry is refused: {error?.Message}");

        var encrypted = ZipBytes(("GameData/Vehicles/secret.txt", "secret"));
        PatchEntry(encrypted, "GameData/Vehicles/secret.txt", (zip, at, central) => zip[at + (central ? 8 : 6)] |= 1);
        error = Failure(() => ModArchiveInstaller.Inspect(c.Zip(encrypted), c.Staging));
        c.Check(error is ModArchiveException && error.Message.Contains("password"), $"encrypted entry is refused: {error?.Message}");
        c.Check(c.StagingIsEmpty, "refused links and encrypted entries leave no staging folder behind");
    }

    // No RAR5 sample or encoder is available, so these archives are assembled from the RAR 5.0 format description
    // with stored (uncompressed) files: they cover SharpCompress's RAR5 container and this module's RAR5 handling,
    // not the RAR5 decompressor.
    private static void Rar5Container(Context c)
    {
        var archive = c.Zip(Rar5(
            ("My Mod/GameData/Vehicles/Car/car.veh", "veh from rar5", 0, 0x20),
            ("My Mod/rFm/MyMod.rfm", "rfm from rar5", 1, 0x81A4),
            ("My Mod/readme.txt", "read me", 0, 0x20)), ".rar");
        var plan = ModArchiveInstaller.Inspect(archive, c.Staging);
        var veh = plan.Files.SingleOrDefault(file => file.TargetPath == @"GameData\Vehicles\Car\car.veh");
        c.Check(plan.CanInstall && plan.Format.StartsWith("RAR5") && plan.Files.Count == 2 && veh is not null &&
                File.ReadAllText(Path.Combine(plan.StagingFolder, veh.StagedPath)) == "veh from rar5",
            $"RAR5 archive unpacks and maps ({plan.Format}, {plan.Files.Count} files, {plan.Problem})");
        if (plan.CanInstall)
        {
            var game = MakeGame(Path.Combine(c.Data, "game-rar5"));
            var before = Snapshot(game);
            var receipt = ModArchiveInstaller.Install(plan, game, c.Receipts);
            var landed = Read(game, @"rFm\MyMod.rfm") == "rfm from rar5";
            var result = ModArchiveInstaller.Uninstall(receipt, game);
            c.Check(landed && result.Clean && Snapshot(game) == before, "RAR5 archive installs and uninstalls byte-identically");
        }
        ModArchiveInstaller.DeleteStaging(plan);

        var link = c.Zip(Rar5(("GameData/Vehicles/link", "../../Windows", 1, 0xA1FF)), ".rar");
        var error = Failure(() => ModArchiveInstaller.Inspect(link, c.Staging));
        c.Check(error is ModArchiveException && error.Message.Contains("link"), $"RAR5 Unix symbolic link entry is refused: {error?.Message}");

        var traversal = c.Zip(Rar5(("../../evil.txt", "evil", 0, 0x20)), ".rar");
        error = Failure(() => ModArchiveInstaller.Inspect(traversal, c.Staging));
        c.Check(error is ModArchiveException && error.Message.Contains(".."), $"RAR5 traversal entry is refused: {error?.Message}");
        c.Check(c.StagingIsEmpty, "refused RAR5 archives leave no staging folder behind");
    }

    // ---------------------------------------------------------------- Install / uninstall

    private static void CollisionsInstallUninstall(Context c)
    {
        var game = MakeGame(Path.Combine(c.Data, "game-collisions"));
        Write(game, @"GameData\Vehicles\Car\same.txt", "same");
        Write(game, @"GameData\Vehicles\Car\diff.txt", "old");
        Write(game, @"GameData\Locations\Other\keep.txt", "unrelated");
        var plan = ModArchiveInstaller.Inspect(c.Zip(
            ("Mod/GameData/Vehicles/Car/same.txt", "same"),
            ("Mod/GameData/Vehicles/Car/diff.txt", "new"),
            ("Mod/GameData/Vehicles/Car/new.txt", "new file"),
            ("Mod/GameData/Vehicles/Car2/deep/x.txt", "x"),
            ("Mod/rFm/Mod.rfm", "rfm")), c.Staging);

        var preview = ModArchiveInstaller.Preview(plan, game);
        c.Check(preview is { NewCount: 3, IdenticalCount: 1, ReplacedCount: 1 } &&
                preview.Files.Single(f => f.Change == ModFileChange.Replaced).TargetPath == @"GameData\Vehicles\Car\diff.txt",
            $"preview: {preview.NewCount} new, {preview.IdenticalCount} identical, {preview.ReplacedCount} replaced");

        var before = Snapshot(game);
        var receipt = ModArchiveInstaller.Install(plan, game, c.Receipts);
        var replaced = receipt.Files.SingleOrDefault(file => file.Replaced);
        c.Check(receipt.State == ModReceiptState.Complete && receipt.Files.Count == 4 && receipt.Unchanged.SequenceEqual([@"GameData\Vehicles\Car\same.txt"]),
            "install: receipt complete, 4 files installed, the identical one left as it was");
        c.Check(replaced is not null && File.ReadAllText(Path.Combine(receipt.Folder, replaced.BackupPath!)) == "old" &&
                replaced.BackupSha256 == SafeFiles.Sha256(Encoding.UTF8.GetBytes("old")),
            "install: the replaced file was backed up inside the receipt folder");
        c.Check(Read(game, @"GameData\Vehicles\Car\diff.txt") == "new" && Read(game, @"GameData\Vehicles\Car2\deep\x.txt") == "x" && Read(game, @"rFm\Mod.rfm") == "rfm",
            "install: files landed in the game folder");
        c.Check(receipt.CreatedDirectories.SequenceEqual([@"GameData\Vehicles\Car2", @"GameData\Vehicles\Car2\deep"]),
            "install: receipt lists the directories it created: " + string.Join(", ", receipt.CreatedDirectories));
        var json = File.ReadAllText(Path.Combine(receipt.Folder, ModArchiveInstaller.ReceiptFileName));
        c.Check(json.Contains("\"state\": \"Complete\"") && json.Contains(plan.ArchiveSha256) && json.Contains("installedAt"),
            "install: receipt JSON on disk records state, archive hash and time");
        var listed = ModArchiveInstaller.List(c.Receipts, game);
        c.Check(listed.Count == 1 && listed[0].Id == receipt.Id && listed[0].Files.Count == 4, "list: the install is listed for its game folder");
        c.Check(ModArchiveInstaller.List(c.Receipts, Path.Combine(c.Data, "elsewhere")).Count == 0, "list: nothing listed for another folder");

        var result = ModArchiveInstaller.Uninstall(listed[0], game);
        c.Check(result.Clean && result.Removed.Count == 3 && result.Restored.SequenceEqual([@"GameData\Vehicles\Car\diff.txt"]) && result.RemovedDirectories.Count == 2,
            $"uninstall: {result.Removed.Count} removed, {result.Restored.Count} restored, {result.RemovedDirectories.Count} directories removed");
        c.Check(Snapshot(game) == before, "uninstall: game folder is byte-identical to before the install");
        c.Check(!Directory.Exists(receipt.Folder) && ModArchiveInstaller.List(c.Receipts, game).Count == 0, "uninstall: receipt and backups removed");
        ModArchiveInstaller.DeleteStaging(plan);
    }

    private static void LianaTexture(Context c)
    {
        const string texture = @"GameData\Vehicles\Liana\MATH.dds";
        const string vehicle = @"GAMEDATA\VEHICLES\LIANA\TEAMS\TOPGEAR.VEH";
        const string expected = "23FC269C1448C6A2FE60EFEA81442D88F8F05B38EAC5E47885A604AF98DA2DE8";
        var game = MakeGame(Path.Combine(c.Data, "game-liana"));
        var path = Path.Combine(game, texture);
        string Archive(bool packed = false, bool loose = false)
        {
            var zip = c.Zip(("Mod/GameData/Vehicles/Liana/Teams/TopGear.veh", "veh"));
            using var archive = ZipFile.Open(zip, ZipArchiveMode.Update);
            if (loose) archive.CreateEntry("Mod/GameData/Vehicles/Liana/math.DDS");
            using var mas = archive.CreateEntry("Mod/GameData/Vehicles/Liana/LIANA.MAS").Open();
            mas.Write(ContentCheckTests.Mas("hlglo_ds.gmt", "HLGLO_PS.GMT", "LIANA_HFLARE_.TGA", packed ? "math.dds" : "other.dds"));
            return zip;
        }

        var zip = Archive();
        var original = Snapshot(game);
        var plan = ModArchiveInstaller.Inspect(zip, c.Staging, gameFolder: game);
        var preview = ModArchiveInstaller.Preview(plan, game);
        c.Check(preview.NewCount == 3 && preview.Files.Any(f => f.TargetPath == texture) && !File.Exists(path),
            "Liana preview includes the missing texture without writing to the game");
        var receipt = ModArchiveInstaller.Install(plan, game, c.Receipts);
        c.Check(receipt.Files.Any(f => f.Path == texture && !f.Replaced) && SafeFiles.Sha256(path) == expected,
            "Liana installs the tested neutral DDS with the car");
        c.Check(ModArchiveInstaller.Uninstall(receipt, game).Clean && Snapshot(game) == original,
            "Liana uninstall removes the added texture with the mod");

        Write(game, texture, "custom");
        receipt = ModArchiveInstaller.Install(plan, game, c.Receipts);
        c.Check(receipt.Files.All(f => f.Path != texture) && Read(game, texture) == "custom",
            "Liana leaves a texture added after preview out of the receipt");
        ModArchiveInstaller.DeleteStaging(plan);
        plan = ModArchiveInstaller.Inspect(zip, c.Staging, gameFolder: game);
        c.Check(plan.Files.Count == 2, "Liana reinstall preserves a separate texture fix");
        ModArchiveInstaller.DeleteStaging(plan);
        var journal = new SessionJournal(SessionJournal.CurrentVersion, game, DateTime.UtcNow, true, "Driver", SessionJournal.Staging, 0, null, [], []);
        LianaHeadlights.Stage(journal, vehicle, _ => { });
        c.Check(journal.Files.Count == 0 && Read(game, texture) == "custom", "Liana launch leaves a custom texture alone");
        File.Delete(path);

        foreach (var other in new[] { Archive(packed: true), Archive(loose: true), c.Zip(("GameData/Vehicles/Liana/Liana.mas", "unrelated")) })
        {
            plan = ModArchiveInstaller.Inspect(other, c.Staging, gameFolder: game);
            c.Check(plan.CanInstall && !plan.Files.Any(f => f.OnlyIfMissing), "Liana skips fixed and unrelated archives");
            ModArchiveInstaller.DeleteStaging(plan);
        }
        plan = ModArchiveInstaller.Inspect(zip, c.Staging, EventPack.Limits);
        c.Check(plan.Files.Count == 2, "Liana event pack inspection returns only the original files");
        ModArchiveInstaller.DeleteStaging(plan);

        LianaHeadlights.Stage(journal, @"GameData\Vehicles\Other\Car.veh", _ => { });
        c.Check(!File.Exists(path), "Another car leaves the Liana folder alone");
        LianaHeadlights.Stage(journal, vehicle, _ => { });
        c.Check(File.Exists(path) && SafeFiles.Sha256(path) == expected &&
            SessionJournal.Load(game)?.Restore().Count == 0 && !File.Exists(path),
            "Existing Liana installs get the same DDS for the session and recover on interruption");
        SessionJournal.Delete(game);
        ModArchiveInstaller.Uninstall(receipt, game);
    }

    private static (string Game, ModArchivePlan Plan) FiveFileMod(Context c, string folder)
    {
        var game = MakeGame(Path.Combine(c.Data, folder));
        Write(game, @"GameData\Vehicles\Five\c.txt", "original c");
        var plan = ModArchiveInstaller.Inspect(c.Zip(
            ("GameData/Vehicles/Five/a.txt", "a"),
            ("GameData/Vehicles/Five/b.txt", "b"),
            ("GameData/Vehicles/Five/c.txt", "new c"),
            ("GameData/Vehicles/Five/sub/d.txt", "d"),
            ("rFm/five.rfm", "rfm")), c.Staging);
        return (game, plan);
    }

    private static void InterruptedInstall(Context c)
    {
        var (game, plan) = FiveFileMod(c, "game-crash");
        var before = Snapshot(game);
        ModArchiveInstaller.SimulateCrashAfterFiles = 3;
        Exception? crash;
        try { crash = Failure(() => ModArchiveInstaller.Install(plan, game, c.Receipts)); }
        finally { ModArchiveInstaller.SimulateCrashAfterFiles = null; }
        c.Check(crash is ModArchiveInstaller.SimulatedCrashException && Snapshot(game) != before, "crash: simulated crash after 3 of 5 files");

        var pending = ModArchiveInstaller.List(c.Receipts, game);
        c.Check(pending.Count == 1 && pending[0].State == ModReceiptState.Pending && pending[0].Files.Count == 5,
            "crash: a pending receipt listing all 5 files is left behind");
        // A crash in the middle of a copy leaves its temporary file; recovery removes it too.
        var notLanded = pending[0].Files.Last();
        var temporary = ModArchiveInstaller.TemporaryPath(Path.Combine(game, notLanded.Path), pending[0].Id);
        File.WriteAllText(temporary, "half written");

        var recovered = ModArchiveInstaller.RecoverInterrupted(c.Receipts, game);
        c.Check(recovered.Count == 1 && recovered[0].Result.Clean, "crash: recovery rolled the pending install back cleanly");
        c.Check(Snapshot(game) == before, "crash: game folder is byte-identical to before the interrupted install");
        c.Check(ModArchiveInstaller.List(c.Receipts, game).Count == 0, "crash: receipt removed after recovery");
        ModArchiveInstaller.DeleteStaging(plan);
    }

    private static void FailedInstallRollsBack(Context c)
    {
        var (game, plan) = FiveFileMod(c, "game-failure");
        var before = Snapshot(game);
        var error = Failure(() => ModArchiveInstaller.Install(plan, game, c.Receipts, (done, _) =>
        {
            if (done == 2) throw new InvalidOperationException("Disk unplugged.");
        }));
        c.Check(error is IOException && error.Message.Contains("undone"), $"failure: install reports it was undone: {error?.Message}");
        c.Check(Snapshot(game) == before && ModArchiveInstaller.List(c.Receipts, game).Count == 0, "failure: game folder byte-identical, no receipt left");
        ModArchiveInstaller.DeleteStaging(plan);
    }

    private static void ModifiedAfterInstall(Context c)
    {
        var (game, plan) = FiveFileMod(c, "game-modified");
        var before = Snapshot(game);
        var receipt = ModArchiveInstaller.Install(plan, game, c.Receipts);
        Write(game, @"GameData\Vehicles\Five\b.txt", "edited by the player");

        var wrongGame = MakeGame(Path.Combine(c.Data, "game-other"));
        var error = Failure(() => ModArchiveInstaller.Uninstall(receipt, wrongGame));
        c.Check(error is ModArchiveException, $"uninstall refuses another game folder: {error?.Message}");

        var result = ModArchiveInstaller.Uninstall(receipt, game);
        c.Check(!result.Clean && result.LeftAlone.Select(file => file.Path).SequenceEqual([@"GameData\Vehicles\Five\b.txt"]) &&
                Read(game, @"GameData\Vehicles\Five\b.txt") == "edited by the player",
            "modified: the file changed after install is left alone and reported");
        c.Check(result.Restored.SequenceEqual([@"GameData\Vehicles\Five\c.txt"]) && Read(game, @"GameData\Vehicles\Five\c.txt") == "original c" &&
                !File.Exists(Path.Combine(game, @"GameData\Vehicles\Five\a.txt")),
            "modified: the other files are still removed or restored");
        var partial = ModArchiveInstaller.List(c.Receipts, game);
        c.Check(partial.Count == 1 && partial[0].State == ModReceiptState.Partial && partial[0].Files.Count == 1,
            "modified: the receipt stays as Partial, listing only the file left behind");

        File.Delete(Path.Combine(game, @"GameData\Vehicles\Five\b.txt"));
        result = ModArchiveInstaller.Uninstall(partial[0], game);
        c.Check(result.Clean && Snapshot(game) == before && ModArchiveInstaller.List(c.Receipts, game).Count == 0,
            "modified: once the player removes it, uninstalling again finishes cleanly");
        ModArchiveInstaller.DeleteStaging(plan);
    }

    private static void LinkInGameFolder(Context c)
    {
        var game = MakeGame(Path.Combine(c.Data, "game-link"));
        var outside = Directory.CreateDirectory(Path.Combine(c.Data, "outside-the-game")).FullName;
        var link = Path.Combine(game, "GameData", "Vehicles");
        Directory.Delete(link);
        if (!TryCreateDirectoryLink(link, outside))
        {
            c.Check(true, "link in game folder: skipped (this account can create neither symbolic links nor junctions)");
            return;
        }
        var plan = ModArchiveInstaller.Inspect(c.Zip(("GameData/Vehicles/Car/car.veh", "veh")), c.Staging);
        var previewError = Failure(() => ModArchiveInstaller.Preview(plan, game));
        var installError = Failure(() => ModArchiveInstaller.Install(plan, game, c.Receipts));
        c.Check(previewError is ModArchiveException && installError is ModArchiveException && installError.Message.Contains("link"),
            $"link in game folder: preview and install refuse to write through it: {installError?.Message}");
        c.Check(!Directory.EnumerateFileSystemEntries(outside).Any() && ModArchiveInstaller.List(c.Receipts, game).Count == 0,
            "link in game folder: nothing written behind the link, no receipt");
        Directory.Delete(link); // removes the link only
        ModArchiveInstaller.DeleteStaging(plan);
    }

    // ---------------------------------------------------------------- Real archives

    private static void RealArchiveRoundTrips(Context c)
    {
        if (!Directory.Exists(RealArchives)) return;
        var archives = Directory.GetFiles(RealArchives)
            .Where(path => Path.GetExtension(path).ToLowerInvariant() is ".rar" or ".zip" or ".7z")
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var index = 0;
        foreach (var archive in archives)
        {
            var name = Path.GetFileName(archive);
            var root = Path.Combine(c.Data, "real-" + ++index);
            var game = MakeGame(Path.Combine(root, "game"));
            var before = Snapshot(game);
            var clock = Stopwatch.StartNew();
            ModArchivePlan plan;
            try { plan = ModArchiveInstaller.Inspect(archive, Path.Combine(root, "staging")); }
            catch (IOException e)
            {
                c.Check(false, $"real {name}: inspect failed: {e.Message}");
                continue;
            }
            var inspected = clock.Elapsed;
            c.Check(plan.CanInstall, $"real {name}: {Describe(plan)} [unpacked in {inspected.TotalSeconds:0.0}s]");
            if (!plan.Format.Contains("solid"))
            {
                var sequential = InspectSequentially(archive, Path.Combine(root, "staging"));
                c.Check(Snapshot(sequential.StagingFolder) == Snapshot(plan.StagingFolder),
                    $"real {name}: front-to-back decoding (used for solid archives) stages byte-identical files");
                ModArchiveInstaller.DeleteStaging(sequential);
            }
            if (plan.CanInstall)
            {
                var preview = ModArchiveInstaller.Preview(plan, game);
                c.Check(preview.NewCount == plan.Files.Count, $"real {name}: preview shows {preview.NewCount} new files in an empty game folder");
                var receipt = ModArchiveInstaller.Install(plan, game, Path.Combine(root, "receipts"));
                var landed = receipt.Files.All(file => new FileInfo(Path.Combine(game, file.Path)) is { Exists: true } info && info.Length == file.Size);
                c.Check(receipt.State == ModReceiptState.Complete && receipt.Files.Count == plan.Files.Count && landed,
                    $"real {name}: installed {receipt.Files.Count} files, {receipt.CreatedDirectories.Count} new directories");
                var result = ModArchiveInstaller.Uninstall(receipt, game);
                c.Check(result.Clean && result.Removed.Count == plan.Files.Count && Snapshot(game) == before,
                    $"real {name}: uninstall leaves the game folder byte-identical [round trip {clock.Elapsed.TotalSeconds:0.0}s]");
            }
            ModArchiveInstaller.DeleteStaging(plan);
            Directory.Delete(root, recursive: true);
        }
    }

    private static string Describe(ModArchivePlan plan)
    {
        var text = new StringBuilder();
        text.Append($"{plan.Format}; {plan.Files.Count} files, {ModArchiveInstaller.FormatBytes(plan.TotalBytes)}; anchors ");
        text.Append(string.Join("; ", plan.Anchors.Select(a => $"\"{a.ArchiveFolder}\" -> {a.GameFolder} ({a.FileCount})")));
        if (plan.Ignored.Count > 0)
            text.Append($"; ignored {plan.Ignored.Count}: " + string.Join(", ", plan.Ignored.Take(4).Select(i => $"{i.Path} ({i.Reason})")) + (plan.Ignored.Count > 4 ? ", ..." : ""));
        if (plan.NestedArchives.Count > 0) text.Append("; nested archives: " + string.Join(", ", plan.NestedArchives));
        foreach (var note in plan.Notes) text.Append("; note: " + note);
        if (plan.Problem is not null) text.Append("; PROBLEM: " + plan.Problem);
        return text.ToString();
    }

    // ---------------------------------------------------------------- Helpers

    private static ModArchivePlan InspectSequentially(string archive, string staging)
    {
        ModArchiveInstaller.ReadSequentiallyForTests = true;
        try { return ModArchiveInstaller.Inspect(archive, staging); }
        finally { ModArchiveInstaller.ReadSequentiallyForTests = false; }
    }

    private static bool Same(IEnumerable<string> actual, params string[] expected) =>
        actual.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal));

    private static Exception? Failure(Action action)
    {
        try { action(); return null; }
        catch (Exception e) { return e; }
    }

    private static Exception? Failure<T>(Func<T> action) => Failure(() => { action(); });

    private static string MakeGame(string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder, "GameData", "Vehicles"));
        Directory.CreateDirectory(Path.Combine(folder, "GameData", "Locations"));
        Directory.CreateDirectory(Path.Combine(folder, "rFm"));
        File.WriteAllBytes(Path.Combine(folder, "rFactor.exe"), []);
        return Path.GetFullPath(folder);
    }

    private static void Write(string game, string relative, string text)
    {
        var path = Path.Combine(game, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string Read(string game, string relative) =>
        File.Exists(Path.Combine(game, relative)) ? File.ReadAllText(Path.Combine(game, relative)) : "";

    // Every directory and file (with its SHA-256) under folder, folded into one hash.
    private static string Snapshot(string folder)
    {
        var lines = new List<string>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 };
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder, "*", options))
        {
            var relative = Path.GetRelativePath(folder, entry);
            lines.Add(Directory.Exists(entry) ? "D " + relative : "F " + relative + " " + SafeFiles.Sha256(entry));
        }
        lines.Sort(StringComparer.OrdinalIgnoreCase);
        return SafeFiles.Sha256(Encoding.UTF8.GetBytes(string.Join("\n", lines)));
    }

    private static byte[] ZipBytes(params (string Name, string? Text)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                if (text is null) continue; // a folder entry ("name/")
                using var stream = entry.Open();
                stream.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        return memory.ToArray();
    }

    // Calls patch(zip, headerOffset, isCentralDirectory) for the local and central headers of the named entry,
    // to forge what System.IO.Compression will not write: lying sizes, link attributes, the encryption flag.
    private static void PatchEntry(byte[] zip, string name, Action<byte[], int, bool> patch)
    {
        var wanted = Encoding.UTF8.GetBytes(name);
        for (var at = 0; at + 46 <= zip.Length; at++)
        {
            var signature = BitConverter.ToUInt32(zip, at);
            if (signature == 0x04034B50 && NameAt(zip, at + 30, BitConverter.ToUInt16(zip, at + 26), wanted)) patch(zip, at, false);
            else if (signature == 0x02014B50 && NameAt(zip, at + 46, BitConverter.ToUInt16(zip, at + 28), wanted)) patch(zip, at, true);
        }
    }

    // A RAR 5.0 archive of stored files: (name, content, host OS 0 = Windows / 1 = Unix, attributes).
    private static byte[] Rar5(params (string Name, string Text, int HostOs, uint Attributes)[] files)
    {
        var archive = new List<byte>("Rar!\u001A\u0007\u0001\0"u8.ToArray());
        Rar5Header(archive, type: 1, flags: 0, [.. Vint(0)]); // main header, no archive flags
        foreach (var (name, text, hostOs, attributes) in files)
        {
            var data = Encoding.UTF8.GetBytes(text);
            var nameBytes = Encoding.UTF8.GetBytes(name);
            byte[] fields =
            [
                .. Vint((ulong)data.Length),  // data size (header flag 0x0002)
                .. Vint(0x0004),              // file flags: data CRC32 present
                .. Vint((ulong)data.Length),  // unpacked size
                .. Vint(attributes),
                .. BitConverter.GetBytes(ModArchiveInstaller.Crc32(0, data)),
                .. Vint(0),                   // compression: version 0, method 0 = store
                .. Vint((ulong)hostOs),
                .. Vint((ulong)nameBytes.Length),
                .. nameBytes,
            ];
            Rar5Header(archive, type: 2, flags: 0x0002, fields);
            archive.AddRange(data);
        }
        Rar5Header(archive, type: 5, flags: 0, [.. Vint(0)]); // end of archive
        return archive.ToArray();
    }

    // CRC32 of the header (from its size field on), header size, then type, flags and the type's own fields.
    private static void Rar5Header(List<byte> archive, ulong type, ulong flags, byte[] fields)
    {
        byte[] content = [.. Vint(type), .. Vint(flags), .. fields];
        byte[] sized = [.. Vint((ulong)content.Length), .. content];
        archive.AddRange(BitConverter.GetBytes(ModArchiveInstaller.Crc32(0, sized)));
        archive.AddRange(sized);
    }

    private static List<byte> Vint(ulong value)
    {
        var bytes = new List<byte>();
        do
        {
            var low = (byte)(value & 0x7F);
            value >>= 7;
            bytes.Add(value != 0 ? (byte)(low | 0x80) : low);
        } while (value != 0);
        return bytes;
    }

    private static bool NameAt(byte[] zip, int offset, int length, byte[] wanted) =>
        length == wanted.Length && offset + length <= zip.Length && zip.AsSpan(offset, length).SequenceEqual(wanted);

    // A symbolic link needs Developer Mode or elevation; a junction (made by cmd's mklink) needs neither.
    private static bool TryCreateDirectoryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start);
        process?.WaitForExit(10_000);
        return Directory.Exists(link) && File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint);
    }
}
