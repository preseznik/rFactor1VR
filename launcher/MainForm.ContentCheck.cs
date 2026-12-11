using System.Diagnostics;

namespace RFactor1VR;

// Mods tab, Content check: what keeps rFactor from loading the install's cars and tracks
// (ContentCheck.cs). It runs off the window's thread when the Mods tab is opened after the content
// was read (again), and on Check again; it changes nothing.
internal sealed partial class MainForm
{
    private readonly Button checkContent = Button("Check again", "CheckContent");
    private readonly Button showProblem = Button("Show in folder", "ShowContentProblem");
    private readonly Label contentSummary = TextLabel("The content is checked when you open this tab.");
    private readonly ListView contentProblems = SortableList("ContentProblems", ("Severity", 75), ("Type", 60), ("Content", 240), ("Problem", 420), ("File", 180));
    private int checkedVersion = -1, checkVersion;
    private bool checkingContent;

    private void BuildContentCheckSection(VerticalStack page)
    {
        Section(page, "Content check");
        page.Controls.Add(contentSummary);
        contentProblems.Height = 220;
        page.Controls.Add(contentProblems);
        page.Controls.Add(Row(checkContent, showProblem));
        page.Controls.Add(Hint("Looks for what keeps rFactor from loading a car or track: files a car or track names that are not installed (often a shared pack " +
                               "the mod needs, such as its MAS archives), layouts without an AI path, and mods that no installed car or track fits. Nothing is changed."));
        checkContent.Click += (_, _) => _ = CheckContent();
        contentProblems.SelectedIndexChanged += (_, _) => { if (!WindowClosing) EnableContentCheckButtons(); };
        contentProblems.DoubleClick += (_, _) => ShowContentProblem();
        showProblem.Click += (_, _) => ShowContentProblem();
        Tabs.SelectedIndexChanged += (_, _) =>
        {
            if (!WindowClosing && Tabs.SelectedTab?.Text == "Mods" && checkedVersion != contentVersion && content is not null) _ = CheckContent();
        };
        EnableContentCheckButtons();
    }

    // Another install, or the same one read again: what was found no longer applies.
    private void ResetContentCheck()
    {
        ++checkVersion;
        checkingContent = false;
        contentProblems.Items.Clear();
        contentSummary.Text = "The content is checked when you open this tab.";
        EnableContentCheckButtons();
    }

    // Opening the tab starts a scan. A second caller must await that same result.
    private Task contentScan = Task.CompletedTask;
    private Task CheckContent() => checkingContent ? contentScan : contentScan = RunContentCheck();

    private async Task RunContentCheck()
    {
        if (content is not { } checking) return;
        var version = contentVersion;
        var run = ++checkVersion;
        checkingContent = true;
        contentSummary.Text = "Checking the install's cars, tracks and mods…";
        EnableContentCheckButtons();
        List<ContentProblem>? problems = null;
        string? failure = null;
        try { problems = await Task.Run(() => checking.CheckContent()); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failure = error.Message; }
        finally { if (run == checkVersion) checkingContent = false; }
        if (WindowClosing || run != checkVersion) return;
        if (version != contentVersion) { contentSummary.Text = "The content changed while it was checked: open the tab again, or Check again."; EnableContentCheckButtons(); return; }
        checkedVersion = version;
        ShowContentProblems(problems, failure);
    }

    private void ShowContentProblems(List<ContentProblem>? problems, string? failure)
    {
        contentProblems.BeginUpdate();
        try
        {
            contentProblems.Items.Clear();
            foreach (var problem in problems ?? [])
                contentProblems.Items.Add(TimesRow(problem, (problem.SeverityText, (int)problem.Severity), (problem.Kind, null), (problem.Content, null), (problem.Problem, null),
                    (Path.GetFileName(problem.File), null)));
        }
        finally { contentProblems.EndUpdate(); }
        var errors = problems?.Count(p => p.Severity == ContentSeverity.Error) ?? 0;
        var warnings = (problems?.Count ?? 0) - errors;
        contentSummary.Text = failure is not null ? "The content could not be checked: " + failure
            : errors + warnings == 0 ? "No problems found: every car and track has the files it names."
            : $"{errors} error(s) and {warnings} warning(s). An error usually means a missing file: reinstall the mod, or the pack it needs.";
        EnableContentCheckButtons();
    }

    private ContentProblem? SelectedContentProblem() =>
        !WindowClosing && contentProblems.SelectedItems.Count > 0 ? contentProblems.SelectedItems[0].Tag as ContentProblem : null;

    private void EnableContentCheckButtons()
    {
        if (WindowClosing) return;
        checkContent.Enabled = content is not null && !checkingContent;
        showProblem.Enabled = SelectedContentProblem() is not null;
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

    // Self-tests: a check of the loaded content, as opening the tab runs it.
    internal async Task<(int Rows, string Summary)> CheckContentForTest()
    {
        await CheckContent();
        return (contentProblems.Items.Count, contentSummary.Text);
    }
}
