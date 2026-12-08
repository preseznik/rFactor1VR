using System.Buffers.Binary;
using System.IO.Compression;

namespace RFactor1VR;

// Replays (Replays.cs): the .Vcr header as rFactor 1.255 writes it, the replay folder's files and
// the Keep / rename / import / delete actions, and the profile's replay options.
internal static class ReplayTests
{
    internal sealed record Car(int Slot, string Driver, string Vehicle, string Skin);

    // A replay header laid out as rFactor.exe writes it (0x43D300), followed by some frame bytes.
    // Timeline: camera keys of an edited replay, which the reader has to look past.
    internal static byte[] Fixture(string mod, string scene, IReadOnlyList<Car> cars, float start, float end, bool gzip = true, int focus = 0, bool timeline = false)
    {
        using var raw = new MemoryStream();
        void Bytes(ReadOnlySpan<byte> bytes) => raw.Write(bytes);
        void Int(int value) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, value); Bytes(b); }
        void Float(float value) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteSingleLittleEndian(b, value); Bytes(b); }
        void Text(string value) { var b = CodePages.Windows1252.GetBytes(value); Int(b.Length); Bytes(b); }
        void Field(string value) { var b = new byte[32]; CodePages.Windows1252.GetBytes(value).AsSpan(0, Math.Min(31, value.Length)).CopyTo(b); b[^1] = 0x5A; Bytes(b); }
        Bytes("//[[gMb1.002f (c)2007    ]] [[        $   ]]\n"u8);
        Bytes("IRSR"u8);
        Float(1.05f);
        Text(mod);
        Text("");
        Text(scene);
        Text(Path.ChangeExtension(scene, ".AIW"));
        Bytes([(byte)focus, 0, 0x48, 0x03]);
        Int(cars.Count);
        foreach (var car in cars)
        {
            var name = CodePages.Windows1252.GetBytes(car.Driver);
            Bytes([(byte)car.Slot, (byte)name.Length]);
            Bytes(name);
            Bytes([0]);
            Field(car.Vehicle);
            Field(car.Skin);
            Bytes(new byte[8]);
            Float(start);
            Float(-1e32f);
        }
        Float(0);
        Int(0);
        if (timeline)
        {
            Int(1);
            Bytes([1, 2, 3, 4, 5, 6, 7, 8, 0, 0, 0x20, 0xC1, 9, 9, 9, 9]); // keys, with a stray -10 that does not fit
        }
        else Int(0);
        Int(1107);
        Int(1240);
        Float(-10);
        Float(start);
        Float(end);
        Float(end - start);
        Bytes([0x07, 0x00, 0x00, 0x32, 0x20, 0x00, 0x00, 0x40, 0x00, 0x02]);
        if (!gzip) return raw.ToArray();
        using var packed = new MemoryStream();
        using (var zip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true)) raw.WriteTo(zip);
        return packed.ToArray();
    }

    internal static readonly Car[] Field3 =
    [
        new(0, "Ana Novak", "0400010.VEH", "0400010.DDS"),
        new(1, "Bo Kerr", "0400020.VEH", "0400020.DDS"),
        new(5, "Zé Müller", "0400030.VEH", "0400030.DDS"),
    ];

    public static void Run(string data, Action<bool, string> check)
    {
        try { Format(check); } catch (Exception e) { check(false, $"replay format: threw {e.GetType().Name}: {e.Message}"); }
        try { Files(data, check); } catch (Exception e) { check(false, $"replay files: threw {e.GetType().Name}: {e.Message}"); }
        try { Options(check); } catch (Exception e) { check(false, $"replay options: threw {e.GetType().Name}: {e.Message}"); }
    }

    private static ReplayFile? Parse(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), "rf1vr-replay-test-" + Guid.NewGuid().ToString("N") + ".Vcr");
        File.WriteAllBytes(path, bytes);
        try { return Replays.Read(path); }
        finally { File.Delete(path); }
    }

    private static void Format(Action<bool, string> check)
    {
        var race = Parse(Fixture("WRC_SUBARU.rfm", "TOBAN_SHORT.SCN", Field3, 12.5f, 1812.25f, focus: 5));
        check(race is { Compressed: true, Mod: "WRC_SUBARU.rfm", Scene: "TOBAN_SHORT.SCN", Drivers.Count: 3, Focus.Name: "Zé Müller" },
            "a compressed replay's mod, track and cars are read, and the car it starts on");
        check(race is not null && race.Drivers[1] == new ReplayDriver(1, "Bo Kerr", "0400020.VEH", "0400020.DDS"),
            "each car's slot, driver, .veh and skin (32-byte fields, ended by a zero)");
        check(race?.Length is { } length && Math.Abs(length.TotalSeconds - 1799.75) < 0.01 && Replays.LengthText(length) == "29:59",
            $"the replay's length is its session time ({race?.Length})");
        // A real race's replay (Toban, WRC SUBARU): ten cars and, in slot 104, the safety car, which
        // rFactor took from the race cars as the mod's own is not one of them.
        var paced = Parse(Fixture("WRC_SUBARU.rfm", "TOBAN_SHORT.SCN", [new(104, "J Jowood", "08024.VEH", "08024.DDS"), .. Field3], 0, 296, focus: 7));
        check(paced is { Drivers.Count: 4, Cars: 3, Focus.Name: "Ana Novak" } && paced.Drivers[0] is { SafetyCar: true, Slot: 104 } &&
              paced.Drivers.Count(d => d.SafetyCar) == 1,
            "the safety car (slot 104 on) is read but not counted as a race car, nor taken as the car the replay starts on");
        check(Parse(Fixture("SRGrandPrix05.rfm", "ALABAMA500.SCN", [new(0, "Player", "GRN_08.VEH", "GRN_08.dds")], 0, 23.6f, gzip: false)) is
                { Compressed: false, Drivers.Count: 1, Length.TotalSeconds: > 23.5 and < 23.7 },
            "an uncompressed replay reads the same");
        check(Parse(Fixture("WRC_SUBARU.rfm", "TOBAN_SHORT.SCN", Field3, 0, 300, timeline: true))?.Length is { TotalSeconds: > 299.9 and < 300.1 },
            "an edited replay's length is found past its timeline");
        var whole = Fixture("WRC_SUBARU.rfm", "TOBAN_SHORT.SCN", Field3, 0, 300, gzip: false);
        check(Parse(whole[..150]) is null && Parse("//[[gMb1.002f]]\nnot a replay"u8.ToArray()) is null && Parse([0x1F, 0x8B, 1, 2, 3]) is null && Parse([]) is null,
            "a cut-short header, another file and broken gzip are not replays");

        check(Replays.AutoNamed("Toban Raceway Park Short 3", "Toban Raceway Park Short") && Replays.AutoNamed("Toban Raceway Park Short 12", null) &&
              !Replays.AutoNamed("Toban Raceway Park Short 2026-12-08 13.45", "Toban Raceway Park Short") && !Replays.AutoNamed("Best lap", null) &&
              !Replays.AutoNamed("Alabama Superspeedway 1", "Toban Raceway Park Short"),
            "rFactor's own names (track and a number) are told from kept ones");
        check(Replays.NameProblem("") == "Give the replay a name." && Replays.NameProblem("a:b") is not null && Replays.NameProblem("Monza final lap") is null,
            "replay names must be file names");
        check(Replays.SizeText(7162) == "7 KB" && Replays.SizeText(5 * 1024 * 1024) == 5.0.ToString("0.0") + " MB" && Replays.LengthText(TimeSpan.FromSeconds(3725)) == "1:02:05",
            "sizes and lengths read as such");
    }

    private static void Files(string data, Action<bool, string> check)
    {
        var game = Directory.CreateDirectory(Path.Combine(data, "game")).FullName;
        check(Replays.Folder(game) == Path.Combine(game, "ReplayFridge", "Replays") + Path.DirectorySeparatorChar, "without Config.ini, replays are in ReplayFridge\\Replays");
        File.WriteAllText(Path.Combine(game, "Config.ini"), "[DIRECTORIES]\r\nReplayDir=Fridge\\Mine\\\r\n");
        var folder = Replays.Folder(game);
        check(folder == Path.Combine(game, "Fridge", "Mine") + Path.DirectorySeparatorChar, "Config.ini's ReplayDir is followed");
        Directory.CreateDirectory(folder);
        var race = Path.Combine(folder, "Toban Raceway Park Short 1.Vcr");
        File.WriteAllBytes(race, Fixture("WRC_SUBARU.rfm", "TOBAN_SHORT.SCN", Field3, 0, 600));
        File.SetLastWriteTimeUtc(race, new DateTime(2026, 12, 8, 12, 45, 0, DateTimeKind.Utc));
        File.WriteAllBytes(Path.Combine(folder, "Broken.Vcr"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(folder, "_vcr123.tmp"), new byte[4096]);
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "x");
        var (list, unreadable, leftovers) = Replays.Load(folder);
        check(list.Count == 1 && unreadable == 1 && leftovers is [{ Name: "_vcr123.tmp", Length: 4096 }],
            "the folder's replays are read; a broken one is counted, unfinished recordings are listed apart");
        var replay = list[0];

        var kept = Replays.KeepName(replay, "Toban Raceway Park Short", folder);
        check(kept == "Toban Raceway Park Short " + replay.Modified.ToLocalTime().ToString("yyyy-MM-dd HH.mm") && !Replays.AutoNamed(kept, "Toban Raceway Park Short"),
            $"Keep names a replay after its track and date ({kept})");
        var keptPath = Replays.Rename(replay, kept);
        check(!File.Exists(race) && File.Exists(keptPath), "Keep renames the file");
        var again = Replays.Read(keptPath)!;
        check(Replays.Rename(again, kept.ToUpperInvariant()) is var upper && File.Exists(upper) && Path.GetFileNameWithoutExtension(new DirectoryInfo(folder).GetFiles(Path.GetFileName(upper))[0].Name) == kept.ToUpperInvariant(),
            "a change of case only is a rename");
        again = Replays.Read(upper)!;
        File.WriteAllBytes(Path.Combine(folder, "Taken.Vcr"), Fixture("A.rfm", "B.SCN", Field3, 0, 1));
        var clobbered = false;
        try { Replays.Rename(again, "Taken"); } catch (IOException) { clobbered = true; }
        check(clobbered && File.Exists(upper), "a rename does not replace another replay");
        var escaped = false;
        try { Replays.PathFor(folder, @"..\outside"); } catch (IOException) { escaped = true; }
        check(escaped, "a name cannot leave the replay folder");

        var outside = Directory.CreateDirectory(Path.Combine(data, "outside")).FullName;
        var download = Path.Combine(outside, "Club race.vcr");
        File.WriteAllBytes(download, Fixture("A.rfm", "B.SCN", Field3, 0, 90));
        var imported = Replays.Import(download, folder, replace: false);
        check(File.Exists(imported) && File.ReadAllBytes(imported).AsSpan().SequenceEqual(File.ReadAllBytes(download)), "Import copies a replay in, byte for byte");
        var refused = false;
        try { Replays.Import(download, folder, replace: false); } catch (IOException) { refused = true; }
        var notReplay = Path.Combine(outside, "Fake.Vcr");
        File.WriteAllText(notReplay, "hello");
        var rejected = false;
        try { Replays.Import(notReplay, folder, replace: false); } catch (IOException) { rejected = true; }
        check(refused && rejected && !File.Exists(Path.Combine(folder, "Fake.Vcr")), "Import replaces nothing unasked and takes only replays");
        var exported = Path.Combine(outside, "copy.Vcr");
        Replays.Export(Replays.Read(imported)!, exported);
        check(File.ReadAllBytes(exported).AsSpan().SequenceEqual(File.ReadAllBytes(imported)), "Export copies a replay out");
        Replays.Delete(imported, recycle: false);
        Replays.Delete(Path.Combine(folder, "_vcr123.tmp"), recycle: false);
        check(!File.Exists(imported) && Replays.Load(folder).Leftovers.Count == 0, "Delete removes replays and leftovers");
    }

    private static void Options(Action<bool, string> check)
    {
        var player = GameTextFile.Parse(CodePages.Windows1252.GetBytes(
            "[ Replay ]\r\nRecord Replays=\"1\" // whether to record replays or not\r\nSave All Replay Sessions=\"0\"\r\nRecord Hotlaps=\"1\"\r\n" +
            "Replay Fidelity=\"4\"\r\nNumber Track Replays=\"5\" // how many\r\nCompress Replay=\"1\"\r\nSuper Player Replay=\"1\"\r\nInstant Replay Length=\"20\"\r\n"));
        var profile = ReplaySettings.FromPlayer(player);
        check(profile == new ReplaySettings(1, 0, 1, 4, 5, 1, 1, 20, null), "the profile's replay options are read; a missing key stays unset");
        check((profile with { Quality = 2, PerTrack = 10 }).Changes(profile) is { Count: 2 } changes && changes["Replay Fidelity"] == "2" && changes["Number Track Replays"] == "10" &&
              profile.Changes(profile).Count == 0,
            "only changed replay options are written");
        check(ReplaySettings.FromPlayer(GameTextFile.Parse("Replay Fidelity=\"9\"\r\n"u8.ToArray())).Quality is null, "a value out of range is left alone");
    }
}
