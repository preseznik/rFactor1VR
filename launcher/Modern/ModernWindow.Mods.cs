namespace RFactor1VR.Modern;

using System.Diagnostics;
using System.Windows.Controls;

// Content -> Mods (as the Classic Mods tab, MainForm.Mods.cs and .ContentCheck.cs): the install's mods
// and loose content (ModCatalog via DriveContent), the content check (ContentCheck.cs), installing a
// mod from a .rar/.zip/.7z archive (ModArchiveInstaller: staged, previewed, receipted) and removing it.
internal sealed partial class ModernWindow
{
    private readonly SortableList modList = new("ModList", ("Mod", 280), ("Version", 90), ("Cars", 60), ("Tracks", 60), ("File", 220));
    private readonly TextBlock looseSummary = Ui.TextLabel("");
    private readonly TextButton installArchive = Ui.Button("Install from archive…", "InstallArchive");
    private readonly SortableList receipts = new("Receipts", false, ("Archive", 320), ("Installed", 150), ("Files", 70), ("State", 100));
    private readonly TextButton uninstallArchive = Ui.Button("Uninstall", "UninstallArchive");

    private readonly TextButton checkContent = Ui.Button("Check again", "CheckContent");
    private readonly TextButton showProblem = Ui.Button("Show in folder", "ShowContentProblem");
    private readonly TextBlock contentSummary = Ui.TextLabel("The content is checked when you open this page.");
    private readonly SortableList contentProblems = new("ContentProblems", ("Severity", 80), ("Type", 64), ("Content", 240), ("Problem", 430), ("File", 180));
    private int checkedVersion = -1, checkVersion;
    private bool checkingContent;

    private static string ReceiptsFolder(string game) => Path.Combine(Installations.DataFolder(game), "mods");

    private void BuildModsPage()
    {
        var page = Page("Mods", "Content", "Mods", 1240);
        Section(page, "Mods in this install");
        modList.Height = 240;
        page.Add(modList);
        page.Add(looseSummary);
        page.Add(Ui.Hint("Cars and tracks that no mod lists (loose content) can be driven with Mod: None (any car on any track) on Quick drive."));

        Section(page, "Content check");
        page.Add(contentSummary);
        contentProblems.Height = 230;
        page.Add(contentProblems);
        page.Add(Ui.Row(checkContent, showProblem));
        page.Add(Ui.Hint("Looks for what keeps rFactor from loading a car or track: files a car or track names that are not installed (often a shared pack " +
                         "the mod needs, such as its MAS archives), layouts without an AI path, and mods that no installed car or track fits. Nothing is changed."));

        Section(page, "Install from an archive");
        page.Add(Ui.Hint("Downloaded car and track mods come as .rar, .zip or .7z files. The archive is unpacked into a temporary folder first; you see which files go where, and which existing files would be replaced, before anything changes. Programs inside archives are never run."));
        page.Add(installArchive);

        Section(page, "Installed with rFactor 1 VR");
        receipts.Height = 180;
        page.Add(receipts);
        page.Add(Ui.Row(uninstallArchive));
        page.Add(Ui.Hint("Uninstall removes exactly the files that mod added and puts back any file it replaced. Files changed since are left alone."));

        installArchive.Click += (_, _) => InstallArchive();
        uninstallArchive.Click += (_, _) => UninstallArchive();
        receipts.SelectionChanged += (_, _) => { if (!WindowClosing) EnableActions(); };
        checkContent.Click += (_, _) => _ = CheckContent();
        contentProblems.SelectionChanged += (_, _) => { if (!WindowClosing) EnableContentCheckButtons(); };
        contentProblems.MouseDoubleClick += (_, _) => ShowContentProblem();
        showProblem.Click += (_, _) => ShowContentProblem();
        PageShown += key =>
        {
            if (!WindowClosing && key == "Mods" && checkedVersion != contentVersion && content is not null) _ = CheckContent();
        };
        EnableContentCheckButtons();
    }

    private void RefreshModList()
    {
        if (content is null) { modList.Fill([]); looseSummary.Text = ""; return; }
        modList.Fill(content.ModRows.Select(row => ListRow.Of(row, (row.Label, null), (row.Version, null), (row.Cars.ToString(), row.Cars), (row.Tracks.ToString(), row.Tracks),
            (row.File, null))));
        looseSummary.Text = content.LooseSummary;
    }

    private void RefreshArchiveList()
    {
        var rows = new List<ListRow>();
        if (SelectedInstall() is { } game)
        {
            var folder = ReceiptsFolder(game);
            try
            {
                foreach (var (receipt, result) in ModArchiveInstaller.RecoverInterrupted(folder, game))
                    notice.Text = $"An interrupted install of {receipt.ArchiveName} was undone" + (result.Clean ? "." : $"; {result.LeftAlone.Count} file(s) were changed since and left alone.");
                foreach (var receipt in ModArchiveInstaller.List(folder, game))
                    rows.Add(ListRow.Of(receipt, (receipt.ArchiveName, null), (receipt.InstalledAt.LocalDateTime.ToString("g"), receipt.InstalledAt.Ticks),
                        (receipt.Files.Count.ToString(), receipt.Files.Count), (receipt.State.ToString(), null)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                notice.Text = "The list of installed archives could not be read: " + error.Message;
            }
        }
        receipts.Fill(rows);
        modBrowser?.InstalledChanged(); // Get mods marks what is installed
    }

    private async void InstallArchive()
    {
        if (SelectedInstall() is null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a car or track mod archive",
            Filter = "Mod archives (*.rar;*.zip;*.7z)|*.rar;*.zip;*.7z|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        await InstallArchiveFile(dialog.FileName);
    }

    private bool installingArchive;

    // Installs a mod archive into the selected install, after showing what goes where (Install from
    // archive…, and Get mods' downloads). True when it was installed.
    private async Task<bool> InstallArchiveFile(string archive)
    {
        if (SelectedInstall() is not { } game) return false;
        if (installingArchive) { notice.Text = "Another mod is being installed: try again when it is done."; return false; }
        installingArchive = true;
        var staging = Path.Combine(Installations.DataFolder(game), "staging");
        installArchive.IsEnabled = false;
        ModArchivePlan? plan = null;
        try
        {
            notice.Text = $"Unpacking {Path.GetFileName(archive)}…";
            plan = await Task.Run(() => ModArchiveInstaller.Inspect(archive, staging, gameFolder: game));
            if (!plan.CanInstall)
            {
                notice.Text = plan.Problem ?? "Nothing in that archive can be installed.";
                return false;
            }
            var preview = await Task.Run(() => ModArchiveInstaller.Preview(plan, game));
            if (!ConfirmInstall(plan, preview)) { notice.Text = "Nothing was installed."; return false; }
            if (Installations.IsRunning(game)) { notice.Text = "Close rFactor before installing mods."; return false; }
            notice.Text = $"Installing {plan.ArchiveName}…";
            var progress = new Progress<(int Done, int Total)>(p => notice.Text = $"Installing {plan.ArchiveName}: {p.Done} of {p.Total} files…");
            IProgress<(int, int)> report = progress;
            var receipt = await Task.Run(() => ModArchiveInstaller.Install(plan, game, ReceiptsFolder(game), (done, total) => report.Report((done, total))));
            notice.Text = $"Installed {receipt.ArchiveName}: {receipt.Files.Count} file(s)" + (receipt.Files.Any(f => f.Replaced) ? $", {receipt.Files.Count(f => f.Replaced)} replaced (kept for Uninstall)." : ".");
            RefreshArchiveList();
            LoadContent(game);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            notice.Text = "The mod could not be installed: " + error.Message;
            return false;
        }
        finally
        {
            installingArchive = false;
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
        return SelfTesting || ModernDialog.Confirm(this, text.ToString(), "Install mod", "Install");
    }

    private async void UninstallArchive()
    {
        if (SelectedInstall() is not { } game || receipts.SelectedRow?.Tag is not ModInstallReceipt receipt) return;
        if (!ModernDialog.Confirm(this, $"Remove {receipt.ArchiveName} ({receipt.Files.Count} files) from {game}?", "Uninstall mod", "Uninstall")) return;
        if (Installations.IsRunning(game)) { notice.Text = "Close rFactor before removing mods."; return; }
        uninstallArchive.IsEnabled = false;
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

    // ---- content check ----

    // Another install, or the same one read again: what was found no longer applies.
    private void ResetContentCheck()
    {
        ++checkVersion;
        checkingContent = false;
        contentProblems.Fill([]);
        contentSummary.Text = "The content is checked when you open this page.";
        EnableContentCheckButtons();
    }

    private async Task CheckContent()
    {
        if (content is not { } checking || checkingContent) return;
        var version = contentVersion;
        var run = ++checkVersion;
        checkingContent = true;
        contentSummary.Text = "Checking the install's cars, tracks and mods…";
        EnableContentCheckButtons();
        List<ContentProblem>? problems = null;
        string? failure = null;
        try { problems = await Task.Run(() => checking.CheckContent()); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failure = error.Message; }
        finally { checkingContent = false; }
        if (WindowClosing || run != checkVersion) return;
        if (version != contentVersion) { contentSummary.Text = "The content changed while it was checked: open the page again, or Check again."; EnableContentCheckButtons(); return; }
        checkedVersion = version;
        ShowContentProblems(problems, failure);
    }

    private void ShowContentProblems(List<ContentProblem>? problems, string? failure)
    {
        contentProblems.Fill((problems ?? []).Select(problem => ListRow.Of(problem, (problem.SeverityText, (int)problem.Severity), (problem.Kind, null), (problem.Content, null),
            (problem.Problem, null), (Path.GetFileName(problem.File), null))));
        var errors = problems?.Count(p => p.Severity == ContentSeverity.Error) ?? 0;
        var warnings = (problems?.Count ?? 0) - errors;
        contentSummary.Text = failure is not null ? "The content could not be checked: " + failure
            : errors + warnings == 0 ? "No problems found: every car and track has the files it names."
            : $"{errors} error(s) and {warnings} warning(s). An error usually means a missing file: reinstall the mod, or the pack it needs.";
        EnableContentCheckButtons();
    }

    private ContentProblem? SelectedContentProblem() => !WindowClosing ? contentProblems.SelectedRow?.Tag as ContentProblem : null;

    private void EnableContentCheckButtons()
    {
        if (WindowClosing) return;
        checkContent.IsEnabled = content is not null && !checkingContent;
        showProblem.IsEnabled = SelectedContentProblem() is not null;
    }

    private void ShowContentProblem()
    {
        if (SelectedContentProblem() is not { } problem) return;
        try
        {
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            start.ArgumentList.Add("/select," + problem.File);
            Process.Start(start)?.Dispose();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { notice.Text = error.Message; }
    }

    // Self-tests: a check of the loaded content, as opening the page runs it.
    internal async Task<(int Rows, string Summary)> CheckContentForTest()
    {
        await CheckContent();
        return (contentProblems.Items.Count, contentSummary.Text);
    }
}
