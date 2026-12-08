namespace RFactor1VR;

// Mods tab: the install's mods and loose content (ModCatalog via DriveContent), the content check
// (MainForm.ContentCheck.cs), installing a mod
// from a .rar/.zip/.7z archive (ModArchiveInstaller: staged, previewed, receipted) and removing it.
internal sealed partial class MainForm
{
    private readonly ListView modList = List("ModList", ("Mod", 260), ("Version", 90), ("Cars", 60), ("Tracks", 60), ("File", 200));
    private readonly Label looseSummary = TextLabel("");
    private readonly Button installArchive = Button("Install from archive…", "InstallArchive");
    private readonly ListView receipts = List("Receipts", ("Archive", 300), ("Installed", 150), ("Files", 70), ("State", 90));
    private readonly Button uninstallArchive = Button("Uninstall", "UninstallArchive");

    private static string ReceiptsFolder(string game) => Path.Combine(Installations.DataFolder(game), "mods");

    private void BuildModsPage()
    {
        var page = Page(Tabs, "Mods");
        Section(page, "Mods in this install");
        page.Controls.Add(modList);
        page.Controls.Add(looseSummary);
        page.Controls.Add(Hint("Cars and tracks that no mod lists (loose content) can be driven with Mod: None (any car on any track) on the Drive tab."));

        BuildContentCheckSection(page);

        Section(page, "Install from an archive");
        page.Controls.Add(Hint("Downloaded car and track mods come as .rar, .zip or .7z files. The archive is unpacked into a temporary folder first; you see which files go where, and which existing files would be replaced, before anything changes. Programs inside archives are never run."));
        page.Controls.Add(installArchive);

        Section(page, "Installed with rFactor 1 VR");
        page.Controls.Add(receipts);
        page.Controls.Add(uninstallArchive);
        page.Controls.Add(Hint("Uninstall removes exactly the files that mod added and puts back any file it replaced. Files changed since are left alone."));

        installArchive.Click += (_, _) => InstallArchive();
        uninstallArchive.Click += (_, _) => UninstallArchive();
        receipts.SelectedIndexChanged += (_, _) => EnableActions();
    }

    private void RefreshModList()
    {
        modList.BeginUpdate();
        try
        {
            modList.Items.Clear();
            if (content is null) return;
            foreach (var row in content.ModRows)
                modList.Items.Add(new ListViewItem([row.Label, row.Version, row.Cars.ToString(), row.Tracks.ToString(), row.File]));
            looseSummary.Text = content.LooseSummary;
        }
        finally { modList.EndUpdate(); }
    }

    private void RefreshArchiveList()
    {
        receipts.BeginUpdate();
        try
        {
            receipts.Items.Clear();
            if (SelectedInstall() is not { } game) return;
            var folder = ReceiptsFolder(game);
            try
            {
                foreach (var (receipt, result) in ModArchiveInstaller.RecoverInterrupted(folder, game))
                    notice.Text = $"An interrupted install of {receipt.ArchiveName} was undone" + (result.Clean ? "." : $"; {result.LeftAlone.Count} file(s) were changed since and left alone.");
                foreach (var receipt in ModArchiveInstaller.List(folder, game))
                    receipts.Items.Add(new ListViewItem([receipt.ArchiveName, receipt.InstalledAt.LocalDateTime.ToString("g"), receipt.Files.Count.ToString(), receipt.State.ToString()]) { Tag = receipt });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                notice.Text = "The list of installed archives could not be read: " + error.Message;
            }
        }
        finally { receipts.EndUpdate(); }
    }

    private async void InstallArchive()
    {
        if (SelectedInstall() is not { } game) return;
        using var dialog = new OpenFileDialog
        {
            Title = "Choose a car or track mod archive",
            Filter = "Mod archives (*.rar;*.zip;*.7z)|*.rar;*.zip;*.7z|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var archive = dialog.FileName;
        var staging = Path.Combine(Installations.DataFolder(game), "staging");
        installArchive.Enabled = false;
        ModArchivePlan? plan = null;
        try
        {
            notice.Text = $"Unpacking {Path.GetFileName(archive)}…";
            plan = await Task.Run(() => ModArchiveInstaller.Inspect(archive, staging));
            if (!plan.CanInstall)
            {
                notice.Text = plan.Problem ?? "Nothing in that archive can be installed.";
                return;
            }
            var preview = await Task.Run(() => ModArchiveInstaller.Preview(plan, game));
            if (!ConfirmInstall(plan, preview)) { notice.Text = "Nothing was installed."; return; }
            if (Installations.IsRunning(game)) { notice.Text = "Close rFactor before installing mods."; return; }
            notice.Text = $"Installing {plan.ArchiveName}…";
            var progress = new Progress<(int Done, int Total)>(p => notice.Text = $"Installing {plan.ArchiveName}: {p.Done} of {p.Total} files…");
            IProgress<(int, int)> report = progress;
            var receipt = await Task.Run(() => ModArchiveInstaller.Install(plan, game, ReceiptsFolder(game), (done, total) => report.Report((done, total))));
            notice.Text = $"Installed {receipt.ArchiveName}: {receipt.Files.Count} file(s)" + (receipt.Files.Any(f => f.Replaced) ? $", {receipt.Files.Count(f => f.Replaced)} replaced (kept for Uninstall)." : ".");
            RefreshArchiveList();
            LoadContent(game);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            notice.Text = "The mod could not be installed: " + error.Message;
        }
        finally
        {
            if (plan is not null)
            {
                try { ModArchiveInstaller.DeleteStaging(plan); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            EnableActions();
        }
    }

    private bool ConfirmInstall(ModArchivePlan plan, ModArchivePreview preview)
    {
        var text = new System.Text.StringBuilder();
        text.AppendLine($"{plan.ArchiveName} ({ModArchiveInstaller.FormatBytes(plan.TotalBytes)}, {plan.Files.Count} files)");
        text.AppendLine();
        foreach (var anchor in plan.Anchors) text.AppendLine($"  {(anchor.ArchiveFolder.Length == 0 ? "(archive root)" : anchor.ArchiveFolder)}  →  {anchor.GameFolder}  ({anchor.FileCount} files)");
        text.AppendLine();
        text.AppendLine($"New files: {preview.NewCount}");
        if (preview.IdenticalCount > 0) text.AppendLine($"Already present, identical: {preview.IdenticalCount}");
        if (preview.ReplacedCount > 0)
        {
            text.AppendLine($"Replaced (backed up for Uninstall): {preview.ReplacedCount}");
            foreach (var file in preview.Files.Where(f => f.Change == ModFileChange.Replaced).Take(12)) text.AppendLine("    " + file.TargetPath);
            if (preview.ReplacedCount > 12) text.AppendLine($"    … and {preview.ReplacedCount - 12} more");
        }
        if (plan.Ignored.Count > 0) text.AppendLine($"Not installed (readme and other files outside the game folders): {plan.Ignored.Count}");
        foreach (var nested in plan.NestedArchives) text.AppendLine($"Contains another archive, not unpacked: {nested}");
        foreach (var note in plan.Notes) text.AppendLine(note);
        text.AppendLine();
        text.Append("Install into ").Append(SelectedInstall()).Append('?');
        return SelfTesting || MessageBox.Show(this, text.ToString(), "Install mod", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;
    }

    private async void UninstallArchive()
    {
        if (SelectedInstall() is not { } game || receipts.SelectedItems.Count == 0 || receipts.SelectedItems[0].Tag is not ModInstallReceipt receipt) return;
        if (MessageBox.Show(this, $"Remove {receipt.ArchiveName} ({receipt.Files.Count} files) from {game}?", "Uninstall mod",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        if (Installations.IsRunning(game)) { notice.Text = "Close rFactor before removing mods."; return; }
        uninstallArchive.Enabled = false;
        try
        {
            var result = await Task.Run(() => ModArchiveInstaller.Uninstall(receipt, game));
            notice.Text = $"Removed {receipt.ArchiveName}: {result.Removed.Count} file(s) removed, {result.Restored.Count} restored." +
                (result.Clean ? "" : $" Left alone (changed since): {string.Join(", ", result.LeftAlone.Take(5).Select(f => f.Path))}{(result.LeftAlone.Count > 5 ? "…" : "")}.");
            RefreshArchiveList();
            LoadContent(game);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            notice.Text = "The mod could not be removed: " + error.Message;
        }
        finally { EnableActions(); }
    }

    private static ListView List(string name, params (string Title, int Width)[] columns)
    {
        var list = new ListView { Name = name, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Height = 220, HeaderStyle = ColumnHeaderStyle.Nonclickable };
        foreach (var (title, width) in columns) list.Columns.Add(title, width);
        return list;
    }
}
