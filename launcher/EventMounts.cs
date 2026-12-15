namespace RFactor1VR;

// Resolve only archives named by the selected Open-rFactor catalog entries. Use the same
// bounded staging and path checks as a normal mod install. Never serve a whole mod archive.
internal sealed class EventMounts(string game) : IDisposable
{
    private readonly List<ModArchivePlan> staged = [];
    private readonly Dictionary<string,string> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,List<string>> directories = new(StringComparer.OrdinalIgnoreCase);

    internal void Load(IEnumerable<string> archives, CancellationToken token)
    {
        long bytes = 0;
        foreach (var name in archives.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (!OpenRFactor.PackageExtension(name) || name != Path.GetFileName(name) ||
                ModArchiveInstaller.CheckRelativePath(name,out var problem) != name || problem != null)
                throw new IOException("Online events require ZIP or 7z packages in Mods. Repack folder mods first.");
            string source = Path.Combine(game,"Mods",name);
            if (!File.Exists(source) || SafeFiles.CrossesReparsePoint(source,game))
                throw new IOException($"Refresh content. The local archive {name} is unavailable.");
            var limits = new ModArchiveLimits(EventPack.Limits.MaxEntries - files.Count,EventPack.Limits.MaxTotalBytes - bytes);
            if (limits.MaxEntries <= 0 || limits.MaxTotalBytes <= 0) throw new IOException("The event archives exceed the sharing limit.");
            var plan = ModArchiveInstaller.Inspect(source,Path.GetTempPath(),limits);
            staged.Add(plan);
            if (!plan.CanInstall) throw new IOException(plan.Problem ?? $"Cannot read {name}.");
            bytes += plan.TotalBytes;
            foreach (var file in plan.Files)
            {
                var path = SessionJournal.CheckRelative(game,file.TargetPath);
                var stagedFile = Path.Combine(plan.StagingFolder,file.StagedPath);
                if (files.TryGetValue(path,out var existing))
                {
                    if (SafeFiles.Sha256(existing) != SafeFiles.Sha256(stagedFile))
                        throw new IOException($"Selected packages contain different copies of {file.TargetPath}.");
                    continue;
                }
                files.Add(path,stagedFile);
                var dir = Path.GetDirectoryName(path)!;
                if (!directories.TryGetValue(dir,out var list)) directories.Add(dir,list=[]);
                list.Add(path);
            }
        }
    }

    internal string Resolve(string path) => files.GetValueOrDefault(path,path);
    internal IEnumerable<string> Children(string dir) => directories.GetValueOrDefault(dir) ?? [];
    internal IEnumerable<string> Vehicles => files.Keys.Where(p => p.EndsWith(".veh",StringComparison.OrdinalIgnoreCase));

    public void Dispose()
    {
        foreach (var plan in staged) ModArchiveInstaller.DeleteStaging(plan);
    }
}
