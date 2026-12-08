using System.Globalization;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace RFactor1VR;

// One value of a setup. "FrontAntiSwaySetting=7//1.125 in" is key FrontAntiSwaySetting in its
// [SUSPENSION] section, step 7, shown as "1.125 in". rFactor comments out the values left at the
// car's default ("//Note: settings commented out if using the default"): those are AtDefault.
internal sealed record SetupValue(string Section, string Key, string Step, string Display, bool AtDefault)
{
    public string Label => Setups.KeyLabel(Key);
    public string SectionLabel => Setups.SectionLabel(Section);
}

// A setup (.svm) as the garage saves it: UserData\<profile>\Settings\<Folder>\<Name>.svm. Vehicle is
// the car it was saved with (the "//VEH=" line of newer saves, else ""); VehicleClass the car's classes
// as the garage writes them; Upgrades the "UpgradeSetting=(...)" code. Setups that cars ship with may
// be encrypted (a "//[[gMb" header): those show no values.
internal sealed record SetupFile(
    string Path, string Folder, string VehicleClass, string Vehicle, string Upgrades, string Notes,
    DateTime Modified, bool Encrypted, IReadOnlyList<SetupValue> Values)
{
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    public string VehicleFile => Vehicle.Length == 0 ? "" : System.IO.Path.GetFileName(Vehicle.Replace('/', '\\'));
    public int Adjusted => Values.Count(v => !v.AtDefault);
}

// A setups folder and the layouts (track labels) that use it; GdbPaths lists their .gdb files.
internal sealed record SetupFolder(string Name, IReadOnlyList<string> Layouts, IReadOnlyList<string> GdbPaths);

// One row of a comparison: a value of either setup, null where that setup has no such value.
internal sealed record SetupDifference(string Section, string Key, SetupValue? Left, SetupValue? Right)
{
    // A value left at the default and the same value set by hand read the same, so they do not differ.
    public bool Differs => !string.Equals(Left?.Display, Right?.Display, StringComparison.Ordinal);
}

// The garage's setups for one profile: reading, matching to a car, and copying, renaming, importing,
// exporting and deleting them. Files are copied byte for byte; nothing here edits a setup's content.
internal static class Setups
{
    public const int NameLimit = 60;
    private const int SizeLimit = 1024 * 1024;

    public static string SettingsRoot(string game, string profile) => System.IO.Path.Combine(game, "UserData", profile, "Settings");

    // Every setup under root (one folder per track). Unreadable files are counted, not listed.
    public static (List<SetupFile> Setups, int Unreadable) Load(string root)
    {
        var list = new List<SetupFile>();
        var unreadable = 0;
        if (!Directory.Exists(root)) return (list, 0);
        IEnumerable<string> folders;
        try { folders = Directory.EnumerateDirectories(root).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (list, 0); }
        foreach (var folder in folders)
        {
            List<string> files;
            try { files = [.. Directory.EnumerateFiles(folder, "*.svm")]; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ++unreadable; continue; }
            foreach (var file in files)
            {
                if (Read(file) is { } setup) list.Add(setup);
                else ++unreadable;
            }
        }
        return (list, unreadable);
    }

    public static SetupFile? Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > SizeLimit) return null;
            return Parse(File.ReadAllBytes(path), path, info.Directory?.Name ?? "", info.LastWriteTimeUtc);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // Null when the bytes are not a setup: no class line and no [SECTION] at all.
    public static SetupFile? Parse(ReadOnlySpan<byte> bytes, string path, string folder, DateTime modified)
    {
        if (bytes.StartsWith("//[[gMb"u8))
            return new SetupFile(path, folder, "", "", "", "", modified, true, []);
        var text = RfText.Decode(bytes);
        string vehicleClass = "", vehicle = "", upgrades = "", notes = "", section = "";
        var values = new List<SetupValue>();
        var looksLikeSetup = false;
        foreach (var raw in RfText.Lines(text))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('[') && line.IndexOf(']') is > 1 and var close)
            {
                section = line[1..close].Trim();
                looksLikeSetup = true;
                continue;
            }
            var atDefault = line.StartsWith("//", StringComparison.Ordinal);
            var body = atDefault ? line[2..].TrimStart() : line;
            var equals = body.IndexOf('=');
            if (equals <= 0) continue;
            var key = body[..equals].Trim();
            var rest = body[(equals + 1)..];
            if (section.Length == 0)
            {
                // Lines above the first section describe the setup; "//VEH=" names the car it was saved with.
                if (key.Equals("VehicleClassSetting", StringComparison.OrdinalIgnoreCase)) { vehicleClass = RfText.Unquote(rest); looksLikeSetup = true; }
                else if (key.Equals("UpgradeSetting", StringComparison.OrdinalIgnoreCase)) upgrades = rest.Trim();
                else if (key.Equals("VEH", StringComparison.OrdinalIgnoreCase)) vehicle = RfText.Unquote(rest);
                continue;
            }
            if (!atDefault && section.Equals("GENERAL", StringComparison.OrdinalIgnoreCase) && key.Equals("Notes", StringComparison.OrdinalIgnoreCase))
            {
                notes = RfText.Unquote(rest);
                continue;
            }
            var comment = rest.IndexOf("//", StringComparison.Ordinal);
            var step = (comment >= 0 ? rest[..comment] : rest).Trim();
            var display = comment >= 0 ? rest[(comment + 2)..].Trim() : Readable(section, key, step);
            values.Add(new SetupValue(section, key, step, display, atDefault));
        }
        return looksLikeSetup ? new SetupFile(path, folder, vehicleClass, vehicle, upgrades, notes, modified, false, values) : null;
    }

    // Values without the garage's own text: [BASIC]'s sliders (0 to 1) as percentages, Symmetric as yes/no.
    private static string Readable(string section, string key, string step)
    {
        if (section.Equals("BASIC", StringComparison.OrdinalIgnoreCase) && !key.Equals("Custom", StringComparison.OrdinalIgnoreCase)
            && double.TryParse(step, NumberStyles.Float, CultureInfo.InvariantCulture, out var slider) && slider is >= 0 and <= 1)
            return (slider * 100).ToString("0", CultureInfo.CurrentCulture) + "%";
        if (key.Equals("Symmetric", StringComparison.OrdinalIgnoreCase) || key.Equals("Custom", StringComparison.OrdinalIgnoreCase))
            return step == "0" ? "No" : step == "1" ? "Yes" : step;
        return step;
    }

    // How a setup fits a car: saved with this very car, for its classes, or for another class. rFactor
    // compares the class line with the car's classes (dropping NO_AI); a setup without one fits anything.
    public enum Fit { OtherClass, SameClass, ThisCar }

    public static Fit FitFor(SetupFile setup, string? carFile, string? carClasses)
    {
        if (carFile is not null && setup.VehicleFile.Length > 0 && setup.VehicleFile.Equals(carFile, StringComparison.OrdinalIgnoreCase)) return Fit.ThisCar;
        if (carClasses is null) return Fit.OtherClass;
        var wanted = RfFilter.Words(setup.VehicleClass);
        wanted.Remove("NO_AI");
        return wanted.Count == 0 || wanted.IsSubsetOf(RfFilter.Words(carClasses)) ? Fit.SameClass : Fit.OtherClass;
    }

    // Null when name can be a setup's name; otherwise what is wrong with it.
    // Why a name cannot be a file name (in rFactor's folders); null when it can.
    public static string? NameProblem(string name, string what = "setup", int limit = NameLimit)
    {
        if (name.Length == 0) return $"Give the {what} a name.";
        if (name.Length > limit) return $"Keep the name to {limit} characters.";
        if (name != name.Trim() || name.EndsWith('.')) return "The name cannot start or end with a space, or end with a dot.";
        if (name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0) return "The name cannot contain \\ / : * ? \" < > |.";
        var stem = name.Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]))
            return "Windows reserves that name.";
        return null;
    }

    // Folder names come from the tracks' .gdb files: one plain folder name, nothing that leaves Settings.
    public static bool ValidFolder(string folder) =>
        folder.Length > 0 && folder == folder.Trim() && folder is not "." and not ".." && !folder.EndsWith('.')
        && folder.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0;

    public static string PathFor(string root, string folder, string name)
    {
        if (!ValidFolder(folder)) throw new IOException($"\"{folder}\" is not a usable setups folder name.");
        if (NameProblem(name) is { } problem) throw new IOException(problem);
        var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, folder, name + ".svm"));
        if (!SafeFiles.IsInside(path, root)) throw new IOException("That setup would land outside the profile's Settings folder.");
        return path;
    }

    // Creates a track's setups folder the way rFactor does on the first visit: with the setups its
    // .gdb files name in SettingsCopy, from UserData, where add-ons put them.
    public static void EnsureFolder(string root, string folder, IEnumerable<string> gdbPaths, string userData)
    {
        if (!ValidFolder(folder)) throw new IOException($"\"{folder}\" is not a usable setups folder name.");
        var target = System.IO.Path.Combine(root, folder);
        if (Directory.Exists(target)) return;
        Directory.CreateDirectory(target);
        foreach (var name in gdbPaths.SelectMany(SettingsCopies).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var source = System.IO.Path.Combine(userData, name);
            var copy = System.IO.Path.Combine(target, name);
            try { if (File.Exists(source) && !File.Exists(copy)) File.Copy(source, copy); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    // A .gdb's SettingsCopy entries (it may have several); plain file names only.
    public static List<string> SettingsCopies(string gdbPath)
    {
        var names = new List<string>();
        try
        {
            foreach (var raw in RfText.Lines(RfText.ReadText(gdbPath, 256 * 1024)))
                if (RfText.TrySplit(RfText.StripComment(raw).Trim(), out var key, out var value) && key.Equals("SettingsCopy", StringComparison.OrdinalIgnoreCase)
                    && value.Length > 0 && value.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0 && value.EndsWith(".svm", StringComparison.OrdinalIgnoreCase))
                    names.Add(value);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return names;
    }

    // Copies a setup file into a track folder under a name; refuses to replace one unless asked.
    public static string Copy(string source, string root, string folder, string name, bool replace)
    {
        if (!File.Exists(source)) throw new IOException("The setup file is gone.");
        var info = new FileInfo(source);
        if (info.Length > SizeLimit || Parse(File.ReadAllBytes(source), source, "", info.LastWriteTimeUtc) is null)
            throw new IOException($"\"{System.IO.Path.GetFileName(source)}\" is not an rFactor setup.");
        var target = PathFor(root, folder, name);
        if (string.Equals(System.IO.Path.GetFullPath(source), target, StringComparison.OrdinalIgnoreCase)) throw new IOException("That is the setup itself.");
        if (File.Exists(target) && !replace) throw new IOException($"There is already a setup called {name} for that track.");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        File.Copy(source, target, replace);
        return target;
    }

    public static string Rename(SetupFile setup, string name)
    {
        var root = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(setup.Path))!;
        var target = PathFor(root, setup.Folder, name);
        if (string.Equals(target, setup.Path, StringComparison.Ordinal)) return target;
        // A change of case only is a rename too.
        var sameFile = string.Equals(target, setup.Path, StringComparison.OrdinalIgnoreCase);
        if (!sameFile && File.Exists(target)) throw new IOException($"There is already a setup called {name} for this track.");
        File.Move(setup.Path, target);
        return target;
    }

    // To the Recycle Bin by default, so a slip can be undone there.
    public static void Delete(SetupFile setup, bool recycle = true)
    {
        if (!File.Exists(setup.Path)) return;
        if (recycle) FileSystem.DeleteFile(setup.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else File.Delete(setup.Path);
    }

    public static void Export(SetupFile setup, string destination) => File.Copy(setup.Path, destination, true);

    // Every value of either setup, in the left one's order, then the right one's extras.
    public static List<SetupDifference> Compare(SetupFile left, SetupFile right)
    {
        static string Id(SetupValue v) => v.Section.ToUpperInvariant() + "\n" + v.Key.ToUpperInvariant();
        var rights = new Dictionary<string, SetupValue>();
        foreach (var v in right.Values) rights.TryAdd(Id(v), v);
        var rows = new List<SetupDifference>();
        var seen = new HashSet<string>();
        foreach (var v in left.Values)
        {
            if (!seen.Add(Id(v))) continue;
            rows.Add(new SetupDifference(v.Section, v.Key, v, rights.GetValueOrDefault(Id(v))));
        }
        foreach (var v in right.Values)
            if (seen.Add(Id(v))) rows.Add(new SetupDifference(v.Section, v.Key, null, v));
        return rows;
    }

    private static readonly Dictionary<string, string> Sections = new(StringComparer.OrdinalIgnoreCase)
    {
        ["GENERAL"] = "General", ["BASIC"] = "Basic", ["LEFTFENDER"] = "Left fender", ["RIGHTFENDER"] = "Right fender",
        ["FRONTWING"] = "Front wing", ["REARWING"] = "Rear wing", ["BODYAERO"] = "Aero", ["SUSPENSION"] = "Suspension",
        ["CONTROLS"] = "Controls", ["ENGINE"] = "Engine", ["DRIVELINE"] = "Drivetrain",
        ["FRONTLEFT"] = "Front left", ["FRONTRIGHT"] = "Front right", ["REARLEFT"] = "Rear left", ["REARRIGHT"] = "Rear right",
    };

    private static readonly Dictionary<string, string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["FW"] = "Front wing", ["RW"] = "Rear wing", ["CGRight"] = "Weight left:right", ["CGRear"] = "Weight front:rear",
        ["RearBrake"] = "Brake balance front:rear", ["RearSplit"] = "Torque split front:rear", ["FrontAntiSway"] = "Front anti-roll bar",
        ["RearAntiSway"] = "Rear anti-roll bar", ["FrontToeIn"] = "Front toe-in", ["RearToeIn"] = "Rear toe-in", ["SteerLock"] = "Steering lock",
        ["Pressure"] = "Tyre pressure", ["Packer"] = "Packers", ["Spring"] = "Spring rate", ["NumPitstops"] = "Pit stops",
        ["FrontTireCompound"] = "Front tyre compound", ["RearTireCompound"] = "Rear tyre compound", ["HandbrakePress"] = "Handbrake pressure",
        ["BrakeDuct"] = "Brake ducts", ["Radiator"] = "Radiator opening", ["Reverse"] = "Reverse gear", ["EngineBrakingMap"] = "Engine braking",
        ["Custom"] = "Custom setup", ["Symmetric"] = "Symmetric",
    };

    // "FrontAntiSwaySetting" → "Front anti-roll bar"; unknown keys are split at their capitals and digits.
    public static string KeyLabel(string key)
    {
        var stem = key.EndsWith("Setting", StringComparison.OrdinalIgnoreCase) && key.Length > 7 ? key[..^7] : key;
        if (Keys.TryGetValue(stem, out var known)) return known;
        var pit = stem.StartsWith("Pitstop", StringComparison.OrdinalIgnoreCase) && stem.Length > 7 && stem[7..].All(char.IsDigit);
        if (pit) return $"Pit stop {stem[7..]} fuel";
        var words = new StringBuilder();
        for (var i = 0; i < stem.Length; i++)
        {
            var c = stem[i];
            var startsWord = i > 0 && (char.IsUpper(c) && (char.IsLower(stem[i - 1]) || char.IsDigit(stem[i - 1]) || i + 1 < stem.Length && char.IsLower(stem[i + 1]) && char.IsUpper(stem[i - 1]))
                                       || char.IsDigit(c) && !char.IsDigit(stem[i - 1]));
            if (startsWord) words.Append(' ');
            words.Append(c);
        }
        var parts = words.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 1; i < parts.Length; i++)
            if (!parts[i].All(char.IsUpper)) parts[i] = parts[i].ToLowerInvariant();
        return string.Join(' ', parts).Replace("Tire", "Tyre").Replace("tire", "tyre");
    }

    public static string SectionLabel(string section) =>
        Sections.TryGetValue(section, out var known) ? known
        : section.Length == 0 ? "" : char.ToUpperInvariant(section[0]) + section[1..].ToLowerInvariant();
}
