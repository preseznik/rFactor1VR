namespace RFactor1VR;

// Both headlight meshes in the Top Gear Suzuki Liana refer to MATH for LIANA_HFLARE.
// The original release lacks it. Keep the neutral texture local to this car.
internal static class LianaHeadlights
{
    private const string Folder = @"GameData\Vehicles\Liana\";
    private const string Archive = Folder + "Liana.mas";
    private const string Texture = Folder + "MATH.dds";
    // The .gen also searches <TEAMDIR> and <VEHDIR>.
    private static readonly string[] LooseTextures =
    [
        Texture, Folder + @"Teams\MATH.dds", @"GameData\Vehicles\MATH.dds",
        Folder + "MATH.tga", Folder + @"Teams\MATH.tga", @"GameData\Vehicles\MATH.tga"
    ];

    private static bool NeedsTexture(string game, string mas)
    {
        if (SafeFiles.CrossesReparsePoint(Path.Combine(game, Texture), game) ||
            LooseTextures.Any(path => File.Exists(Path.Combine(game, path)))) return false;
        var names = ContentCheck.MasNames(mas).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return names.Contains("HLGLO_DS.GMT") && names.Contains("HLGLO_PS.GMT") &&
            names.Contains("LIANA_HFLARE_.TGA") && !names.Contains("MATH.DDS") && !names.Contains("MATH.TGA");
    }

    private static byte[] NeutralTexture()
    {
        using var stream = typeof(LianaHeadlights).Assembly.GetManifestResourceStream("RFactor1VR.liana-math.dds")
            ?? throw new IOException("The launcher is missing the Suzuki Liana headlight texture.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    public static ModArchivePlan IncludeInMod(ModArchivePlan plan, string game)
    {
        var mas = plan.Files.FirstOrDefault(file => file.TargetPath.Equals(Archive, StringComparison.OrdinalIgnoreCase));
        if (mas == null || plan.Files.Any(file => LooseTextures.Contains(file.TargetPath, StringComparer.OrdinalIgnoreCase)) ||
            !NeedsTexture(game, Path.Combine(plan.StagingFolder, mas.StagedPath))) return plan;

        var staged = Path.GetRandomFileName();
        var bytes = NeutralTexture();
        SafeFiles.WriteAtomically(Path.Combine(plan.StagingFolder, staged), bytes, overwrite: false);
        return plan with
        {
            Files = [.. plan.Files, new ModArchiveFile(staged, Texture, bytes.Length, OnlyIfMissing: true)],
            Notes = [.. plan.Notes, "Includes the missing Suzuki Liana headlight texture (MATH.dds)."]
        };
    }

    // Manually copied cars and older installs have no receipt for the extra file.
    public static void Stage(SessionJournal journal, string? vehicle, Action<string> note)
    {
        if (vehicle?.Replace('/', '\\').StartsWith(Folder, StringComparison.OrdinalIgnoreCase) != true) return;
        var mas = Path.Combine(journal.Game, Archive);
        if (SafeFiles.CrossesReparsePoint(mas, journal.Game) || !NeedsTexture(journal.Game, mas)) return;
        var bytes = NeutralTexture();
        journal.Files.Add(new JournalFile(Texture, SafeFiles.Sha256(bytes)));
        journal.Save();
        SafeFiles.WriteAtomically(SessionJournal.CheckRelative(journal.Game, Texture), bytes, overwrite: false);
        note($"Supplied missing Liana headlight texture {Texture} for this session.");
    }
}
