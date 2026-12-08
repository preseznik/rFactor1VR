using System.Diagnostics;
using System.Globalization;

namespace RFactor1VR;

// Setups tab: the setups saved in rFactor's garage for the profile chosen on the Drive tab, one
// folder per track (UserData\<profile>\Settings\<the .gdb's SettingsFolder>). It shows which fit the
// selected car, lists a setup's values or compares two, and imports, exports, copies, renames and
// deletes them (Setups.cs). The Drive tab's line under the car and track counts the ones that fit.
internal sealed partial class MainForm
{
    private readonly ComboBox setupsTrack = Combo("SetupsTrack");
    private readonly CheckBox setupsFitOnly = Check("SetupsFitOnly", "Only setups that fit the car selected on the Drive tab");
    private readonly TextBox setupsFilter = new() { Name = "SetupsFilter", AccessibleName = "Filter setups", PlaceholderText = "Filter by name, track, class or notes" };
    private readonly Label setupsSummary = TextLabel("");
    private readonly ListView setupsList = SortableList("SetupsList", ("Setup", 200), ("Track", 150), ("Fits", 90), ("Class", 200), ("Saved", 125),
        ("Changed", 65), ("Notes", 150));
    private readonly Button importSetup = Button("Import…", "ImportSetup");
    private readonly Button exportSetup = Button("Export…", "ExportSetup");
    private readonly Button copySetup = Button("Copy to track…", "CopySetup");
    private readonly Button duplicateSetup = Button("Duplicate…", "DuplicateSetup");
    private readonly Button renameSetup = Button("Rename…", "RenameSetup");
    private readonly Button deleteSetup = Button("Delete", "DeleteSetup");
    private readonly Button showSetup = Button("Show in folder", "ShowSetup");
    private readonly Label setupTitle = TextLabel("Select a setup to see its values.");
    private readonly ComboBox setupCompare = Combo("SetupCompare");
    private readonly CheckBox setupDefaults = Check("SetupDefaults", "Include values left at the car's default");
    private readonly CheckBox setupDifferences = Check("SetupDifferences", "Only values that differ");
    private readonly ListView setupValues = SortableList("SetupValues", ("Group", 120), ("Setting", 210), ("Value", 170), ("Compared", 170));
    private List<SetupFile> setups = [];
    private int setupsUnreadable, setupsVersion;
    private string? setupsGame, setupsProfile, setupsFollowed, setupToSelect;
    private Font? differsFont;

    private void BuildSetupsPage()
    {
        var page = Page(Tabs, "Setups");
        Section(page, "Saved setups");
        Field(page, "Track", setupsTrack);
        Field(page, "Filter", setupsFilter);
        page.Controls.Add(setupsFitOnly);
        page.Controls.Add(setupsSummary);
        setupsList.Height = 300;
        page.Controls.Add(setupsList);
        page.Controls.Add(Row(importSetup, exportSetup, copySetup, duplicateSetup, renameSetup, deleteSetup, showSetup));
        page.Controls.Add(Hint("The setups you saved in rFactor's garage, for the profile chosen on the Drive tab. rFactor keeps a folder of setups per track " +
                               "(layouts of one track often share it) and its garage marks a setup saved for another class of car N/A. " +
                               "Import and Copy add setups to the chosen track; deleted setups go to the Recycle Bin."));

        Section(page, "Setup values");
        page.Controls.Add(setupTitle);
        Field(page, "Compare with", setupCompare);
        page.Controls.Add(Row(setupDefaults, setupDifferences));
        setupValues.Height = 380;
        page.Controls.Add(setupValues);
        page.Controls.Add(Hint("Values as the garage shows them. A setup lists only what its car lets you adjust; rFactor leaves out the values you did not change from the car's default."));

        // Closing the window destroys the lists, which reports their selections as changed: by then
        // nothing may be filled again (a list being disposed would lose track of its items).
        setupsTrack.SelectedIndexChanged += (_, _) => { if (!filling && !WindowClosing) FillSetups(); };
        setupsFitOnly.CheckedChanged += (_, _) => { if (!WindowClosing) FillSetups(); };
        setupsFilter.TextChanged += (_, _) => { if (!WindowClosing) FillSetups(); };
        setupsList.SelectedIndexChanged += (_, _) => { if (!WindowClosing) ShowSetup(); };
        setupCompare.SelectedIndexChanged += (_, _) => { if (!filling && !WindowClosing) ShowSetupValues(); };
        setupDefaults.CheckedChanged += (_, _) => { if (!WindowClosing) ShowSetupValues(); };
        setupDifferences.CheckedChanged += (_, _) => { if (!WindowClosing) ShowSetupValues(); };
        importSetup.Click += (_, _) => ImportSetups();
        // (the actions below read the setups again when they are done)
        exportSetup.Click += (_, _) => ExportSetup();
        copySetup.Click += (_, _) => CopySetupToTrack();
        duplicateSetup.Click += (_, _) => DuplicateSetup();
        renameSetup.Click += (_, _) => RenameSetup();
        deleteSetup.Click += (_, _) => _ = DeleteSetup();
        showSetup.Click += (_, _) =>
        {
            if (SelectedSetup() is not { } setup) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + setup.Path }, UseShellExecute = false })?.Dispose(); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { notice.Text = error.Message; }
        };
        setupsList.DoubleClick += (_, _) => { if (SelectedSetup() is not null) setupValues.Focus(); };
        // The game saves setups while it runs: read them again whenever the tab is opened.
        Tabs.SelectedIndexChanged += (_, _) => { if (!WindowClosing && Tabs.SelectedTab?.Text == "Setups") LoadSetups(); };
        setupsFitOnly.Checked = true;
        EnableSetupButtons();
    }

    private bool WindowClosing => closingWindow || IsDisposed || Disposing;

    private string? SetupsRoot() =>
        SelectedInstall() is { } game && Selected(profile) is { } driver && Installations.ValidProfile(driver) ? Setups.SettingsRoot(game, driver) : null;

    private void LoadSetups() => _ = LoadSetupsAsync();

    // Reads the profile's setups again and selects the one at path once they are shown.
    private Task LoadSetupsSelecting(string? path)
    {
        setupToSelect = path;
        return LoadSetupsAsync();
    }

    // Reads the profile's setups off the window's thread.
    private async Task LoadSetupsAsync()
    {
        var version = ++setupsVersion;
        var game = SelectedInstall();
        var driver = Selected(profile);
        var root = SetupsRoot();
        (List<SetupFile> Setups, int Unreadable) loaded = ([], 0);
        if (root is not null)
        {
            try { loaded = await Task.Run(() => Setups.Load(root)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        if (WindowClosing || version != setupsVersion) return;
        setups = loaded.Setups;
        setupsUnreadable = loaded.Unreadable;
        setupsGame = root is null ? null : game;
        setupsProfile = driver;
        FillSetupTracks();
        FillSetups();
        setupToSelect = null;
        UpdateDriveBest();
    }

    // The track list: every setups folder the install's tracks use, plus folders on disk that no
    // installed track uses any more.
    private void FillSetupTracks()
    {
        var keep = Selected(setupsTrack);
        var follow = content?.SetupsFolder(Selected(track));
        var wasFilling = filling;
        filling = true;
        try
        {
            setupsTrack.Items.Clear();
            setupsTrack.Items.Add(new Option("", "All tracks"));
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in content?.SetupFolders ?? [])
            {
                known.Add(folder.Name);
                var count = setups.Count(s => s.Folder.Equals(folder.Name, StringComparison.OrdinalIgnoreCase));
                setupsTrack.Items.Add(new Option(folder.Name, SetupFolderLabel(folder.Name, folder.Layouts, count)));
            }
            foreach (var orphan in setups.Select(s => s.Folder).Where(f => !known.Contains(f)).Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(f => f, StringComparer.InvariantCultureIgnoreCase))
                setupsTrack.Items.Add(new Option(orphan, SetupFolderLabel(orphan, content is null ? null : [], setups.Count(s => s.Folder.Equals(orphan, StringComparison.OrdinalIgnoreCase)))));
            // The Drive tab's track when it changed since the last look, else what was shown.
            var choice = follow is not null && !string.Equals(follow, setupsFollowed, StringComparison.OrdinalIgnoreCase) ? follow : keep ?? follow ?? "";
            setupsFollowed = follow;
            if (!SelectValue(setupsTrack, choice)) setupsTrack.SelectedIndex = 0;
        }
        finally { filling = wasFilling; }
    }

    // layouts is null while the install's tracks are still being read.
    private static string SetupFolderLabel(string folder, IReadOnlyList<string>? layouts, int count)
    {
        var shown = layouts is null ? "" : layouts.Count == 0 ? "no installed track uses it"
            : layouts.Count == 1 && layouts[0].Equals(folder, StringComparison.OrdinalIgnoreCase) ? ""
            : string.Join(", ", layouts.Take(3)) + (layouts.Count > 3 ? $" and {layouts.Count - 3} more" : "");
        return folder + (shown.Length > 0 ? ":  " + shown : "") + (count > 0 ? $"  ({count} setup{(count == 1 ? "" : "s")})" : "");
    }

    // What the Drive tab has selected, for matching setups to the car.
    private (string? File, string? Classes) DriveCar() => (DriveContent.ResultsCar(Selected(car)), content?.CarClasses(Selected(car)));

    private void FillSetups()
    {
        var folder = Selected(setupsTrack);
        var (carFile, carClasses) = DriveCar();
        var keep = setupToSelect ?? SelectedSetup()?.Path;
        var filter = setupsFilter.Text.Trim();
        var shown = setups
            .Where(s => string.IsNullOrEmpty(folder) || s.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase))
            .Where(s => !setupsFitOnly.Checked || carClasses is null || Setups.FitFor(s, carFile, carClasses) != Setups.Fit.OtherClass)
            .Where(s => filter.Length == 0 || filter.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .All(word => new[] { s.Name, s.Folder, s.VehicleClass, s.Notes, s.VehicleFile }.Any(f => f.Contains(word, StringComparison.CurrentCultureIgnoreCase))))
            .OrderBy(s => s.Folder, StringComparer.InvariantCultureIgnoreCase).ThenBy(s => s.Name, StringComparer.InvariantCultureIgnoreCase).ToList();
        setupsList.BeginUpdate();
        try
        {
            setupsList.Items.Clear();
            foreach (var setup in shown)
            {
                var fit = Setups.FitFor(setup, carFile, carClasses);
                var fits = setup.Encrypted ? "Car's own" : carClasses is null ? "" : fit switch
                {
                    Setups.Fit.ThisCar => "This car",
                    Setups.Fit.SameClass => "Same class",
                    _ => "Other class",
                };
                var item = TimesRow(setup, (setup.Name, null), (setup.Folder, null), (fits, (int)fit), (setup.Encrypted ? "(encrypted)" : setup.VehicleClass, null),
                    (setup.Modified.ToLocalTime().ToString("g"), setup.Modified.Ticks), (setup.Encrypted ? "" : setup.Adjusted.ToString(CultureInfo.CurrentCulture), setup.Adjusted),
                    (setup.Notes, null));
                setupsList.Items.Add(item);
                if (keep is not null && setup.Path.Equals(keep, StringComparison.OrdinalIgnoreCase)) item.Selected = true;
            }
        }
        finally { setupsList.EndUpdate(); }
        if (setupsList.SelectedItems.Count > 0) setupsList.SelectedItems[0].EnsureVisible();
        var hidden = setups.Count(s => string.IsNullOrEmpty(folder) || s.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)) - shown.Count;
        setupsSummary.Text = setupsGame is null ? "Choose an rFactor folder and profile on the Drive tab."
            : setups.Count == 0 ? $"No saved setups yet for {setupsProfile}. Save one in rFactor's garage, or import one."
            : $"{shown.Count} setup(s) shown" + (hidden > 0 ? $", {hidden} for other cars hidden" : "") + $" of {setups.Count} for {setupsProfile}" +
              (setupsUnreadable > 0 ? $"; {setupsUnreadable} file(s) could not be read" : "") + ".";
        if (SelectedSetup() is null) ShowSetup();
        EnableSetupButtons();
    }

    // Not while the window closes: asking a list whose window is gone for its selection makes it
    // rebuild one, and it then fails to dispose.
    private SetupFile? SelectedSetup() => !WindowClosing && setupsList.SelectedItems.Count > 0 ? setupsList.SelectedItems[0].Tag as SetupFile : null;

    private void EnableSetupButtons()
    {
        if (WindowClosing) return;
        var setup = SelectedSetup();
        var running = supervisor is not null;
        importSetup.Enabled = setupsGame is not null && !string.IsNullOrEmpty(Selected(setupsTrack));
        exportSetup.Enabled = copySetup.Enabled = duplicateSetup.Enabled = showSetup.Enabled = setup is not null;
        // rFactor may hold the file it last loaded: leave renames and deletes until it has closed.
        renameSetup.Enabled = deleteSetup.Enabled = setup is not null && !running;
    }

    private void ShowSetup()
    {
        var setup = SelectedSetup();
        var wasFilling = filling;
        filling = true;
        try
        {
            var keep = Selected(setupCompare);
            setupCompare.Items.Clear();
            setupCompare.Items.Add(new Option("", "Nothing"));
            if (setup is not null)
            {
                // The same track's setups first, then the same class's elsewhere.
                foreach (var other in setups.Where(s => s.Path != setup.Path && !s.Encrypted)
                             .OrderBy(s => s.Folder.Equals(setup.Folder, StringComparison.OrdinalIgnoreCase) ? 0 : s.VehicleClass.Equals(setup.VehicleClass, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
                             .ThenBy(s => s.Folder, StringComparer.InvariantCultureIgnoreCase).ThenBy(s => s.Name, StringComparer.InvariantCultureIgnoreCase))
                    setupCompare.Items.Add(new Option(other.Path, $"{other.Name}  ({other.Folder})"));
            }
            if (keep is null || !SelectValue(setupCompare, keep)) setupCompare.SelectedIndex = 0;
        }
        finally { filling = wasFilling; }
        ShowSetupValues();
        EnableSetupButtons();
    }

    private void ShowSetupValues()
    {
        var setup = SelectedSetup();
        var other = Selected(setupCompare) is { Length: > 0 } path ? setups.FirstOrDefault(s => s.Path == path) : null;
        setupDifferences.Enabled = other is not null;
        setupValues.BeginUpdate();
        try
        {
            setupValues.Items.Clear();
            if (setup is null)
            {
                setupTitle.Text = "Select a setup to see its values.";
                return;
            }
            var saved = setup.VehicleFile.Length > 0 ? $", saved with {Path.GetFileNameWithoutExtension(setup.VehicleFile)}" : "";
            setupTitle.Text = setup.Encrypted
                ? $"{setup.Name} ({setup.Folder}) is encrypted: its values cannot be shown."
                : $"{setup.Name} ({setup.Folder}){saved}: {setup.Adjusted} value(s) changed from the car's default" +
                  (setup.VehicleClass.Length > 0 ? $", class {setup.VehicleClass}." : ".") + (setup.Notes.Length > 0 ? " Notes: " + setup.Notes : "");
            var rows = other is null ? setup.Values.Select(v => new SetupDifference(v.Section, v.Key, v, null)).ToList() : Setups.Compare(setup, other);
            foreach (var row in rows)
            {
                var atDefault = (row.Left?.AtDefault ?? true) && (row.Right?.AtDefault ?? true);
                if (atDefault && !setupDefaults.Checked) continue;
                if (other is not null && setupDifferences.Checked && !row.Differs) continue;
                var first = row.Left ?? row.Right!;
                var item = TimesRow(row, (first.SectionLabel, null), (first.Label, null), (ValueText(row.Left), null), (other is null ? "" : ValueText(row.Right), null));
                if (other is not null && row.Differs) item.Font = differsFont ??= new Font(setupValues.Font, FontStyle.Bold);
                setupValues.Items.Add(item);
            }
        }
        finally { setupValues.EndUpdate(); }
    }

    private static string ValueText(SetupValue? value) => value is null ? "—" : value.AtDefault ? value.Display + " (default)" : value.Display;

    // ---- actions ----

    private void ImportSetups()
    {
        if (Selected(setupsTrack) is not { Length: > 0 } folder) { notice.Text = "Choose the track to import setups into."; return; }
        using var dialog = new OpenFileDialog { Title = "Import setups for " + folder, Filter = "rFactor setups (*.svm)|*.svm", Multiselect = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _ = ImportSetups(folder, dialog.FileNames, confirm: true);
    }

    private Task ImportSetups(string folder, IEnumerable<string> files, bool confirm)
    {
        if (SetupsRoot() is not { } root) return Task.CompletedTask;
        var done = new List<string>();
        try
        {
            PrepareSetupFolder(root, folder);
            foreach (var file in files)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var replace = false;
                if (File.Exists(Setups.PathFor(root, folder, name)))
                {
                    if (!confirm) continue;
                    var answer = MessageBox.Show(this, $"{folder} already has a setup called {name}. Replace it?", "Import setup",
                        MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (answer == DialogResult.Cancel) break;
                    if (answer == DialogResult.No) continue;
                    replace = true;
                }
                Setups.Copy(file, root, folder, name, replace);
                done.Add(name);
            }
            notice.Text = done.Count == 0 ? "No setups were imported." : $"Imported {string.Join(", ", done)} for {folder}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            notice.Text = (done.Count > 0 ? $"Imported {string.Join(", ", done)}; then: " : "The setup could not be imported: ") + error.Message;
        }
        return LoadSetupsSelecting(done.Count > 0 ? Setups.PathFor(root, folder, done[^1]) : null);
    }

    // rFactor fills a track's folder with the setups the track names when it first creates it; do the
    // same when the launcher has to create it, so those are not lost.
    private void PrepareSetupFolder(string root, string folder)
    {
        var folders = content?.SetupFolders ?? [];
        var gdbs = folders.FirstOrDefault(f => f.Name.Equals(folder, StringComparison.OrdinalIgnoreCase))?.GdbPaths ?? [];
        Setups.EnsureFolder(root, folder, gdbs, Path.GetDirectoryName(Path.GetDirectoryName(root))!);
    }

    private void ExportSetup()
    {
        if (SelectedSetup() is not { } setup) return;
        using var dialog = new SaveFileDialog { Title = "Export setup", Filter = "rFactor setups (*.svm)|*.svm", FileName = setup.Name + ".svm", OverwritePrompt = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            Setups.Export(setup, dialog.FileName);
            notice.Text = $"Exported {setup.Name} to {dialog.FileName}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { notice.Text = "The setup could not be exported: " + error.Message; }
    }

    private void CopySetupToTrack()
    {
        if (SelectedSetup() is not { } setup) return;
        var choices = (content?.SetupFolders ?? []).Where(f => !f.Name.Equals(setup.Folder, StringComparison.OrdinalIgnoreCase))
            .Select(f => new Option(f.Name, SetupFolderLabel(f.Name, f.Layouts, 0))).ToList();
        if (choices.Count == 0) { notice.Text = "There is no other track to copy the setup to."; return; }
        using var prompt = new ChoicePrompt("Copy setup", $"Copy {setup.Name} to the setups of:", choices, content?.SetupsFolder(Selected(track)));
        if (prompt.ShowDialog(this) != DialogResult.OK || prompt.Value is not { } folder) return;
        _ = CopySetup(setup, folder, setup.Name, confirm: true);
    }

    private void DuplicateSetup()
    {
        if (SelectedSetup() is not { } setup || SetupsRoot() is not { } root) return;
        var suggestion = UnusedSetupName(root, setup.Folder, setup.Name + " copy");
        using var prompt = new NamePrompt("Duplicate setup", $"Name for the copy of {setup.Name}:", suggestion, Setups.NameLimit, "Duplicate");
        if (prompt.ShowDialog(this) != DialogResult.OK) return;
        _ = CopySetup(setup, setup.Folder, prompt.Value, confirm: true);
    }

    private static string UnusedSetupName(string root, string folder, string stem)
    {
        stem = stem.Length > Setups.NameLimit - 3 ? stem[..(Setups.NameLimit - 3)].TrimEnd() : stem;
        var name = stem;
        for (var n = 2; n < 100 && File.Exists(Path.Combine(root, folder, name + ".svm")); ++n) name = $"{stem} {n}";
        return name;
    }

    private Task CopySetup(SetupFile setup, string folder, string name, bool confirm)
    {
        if (SetupsRoot() is not { } root) return Task.CompletedTask;
        if (Setups.NameProblem(name) is { } problem) { notice.Text = problem; return Task.CompletedTask; }
        try
        {
            var replace = false;
            if (File.Exists(Setups.PathFor(root, folder, name)))
            {
                if (!confirm || MessageBox.Show(this, $"{folder} already has a setup called {name}. Replace it?", "Copy setup",
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) { notice.Text = $"{folder} already has a setup called {name}."; return Task.CompletedTask; }
                replace = true;
            }
            PrepareSetupFolder(root, folder);
            var target = Setups.Copy(setup.Path, root, folder, name, replace);
            notice.Text = name == setup.Name ? $"Copied {setup.Name} to {folder}." : $"Copied {setup.Name} to {folder} as {name}.";
            return LoadSetupsSelecting(target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { notice.Text = "The setup could not be copied: " + error.Message; }
        return Task.CompletedTask;
    }

    private void RenameSetup()
    {
        if (SelectedSetup() is not { } setup) return;
        using var prompt = new NamePrompt("Rename setup", $"New name for {setup.Name}:", setup.Name, Setups.NameLimit, "Rename");
        if (prompt.ShowDialog(this) != DialogResult.OK) return;
        _ = RenameSetup(setup, prompt.Value);
    }

    private Task RenameSetup(SetupFile setup, string name)
    {
        if (Setups.NameProblem(name) is { } problem) { notice.Text = problem; return Task.CompletedTask; }
        try
        {
            var target = Setups.Rename(setup, name);
            notice.Text = $"Renamed {setup.Name} to {name}.";
            return LoadSetupsSelecting(target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { notice.Text = "The setup could not be renamed: " + error.Message; }
        return Task.CompletedTask;
    }

    // From the window, to the Recycle Bin after asking; self-tests delete for good, without asking.
    private Task DeleteSetup(bool confirm = true)
    {
        if (SelectedSetup() is not { } setup) return Task.CompletedTask;
        if (confirm && MessageBox.Show(this, $"Move the setup {setup.Name} ({setup.Folder}) to the Recycle Bin?", "Delete setup",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return Task.CompletedTask;
        try
        {
            Setups.Delete(setup, recycle: confirm);
            notice.Text = confirm ? $"Moved {setup.Name} to the Recycle Bin." : $"Deleted {setup.Name}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException) { notice.Text = "The setup could not be deleted: " + error.Message; }
        return LoadSetupsSelecting(null);
    }

    // The Drive tab's count of saved setups that fit the selected car on the selected track.
    private string DriveSetupsText()
    {
        if (setupsGame is null || setupsGame != SelectedInstall() || setupsProfile != Selected(profile)) return "";
        var folder = content?.SetupsFolder(Selected(track));
        var (carFile, carClasses) = DriveCar();
        if (folder is null || carClasses is null) return "";
        var count = setups.Count(s => s.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase) && Setups.FitFor(s, carFile, carClasses) != Setups.Fit.OtherClass);
        return count == 0 ? "" : $"{count} saved setup{(count == 1 ? "" : "s")} for this car here (Setups tab).";
    }

    // When the Drive tab's car, track or profile changes.
    private void FollowDriveSelection()
    {
        if (WindowClosing) return;
        if (SelectedInstall() != setupsGame || Selected(profile) != setupsProfile) { LoadSetups(); return; }
        FillSetupTracks();
        FillSetups();
    }

    // Self-tests: the same paths as the buttons, without the dialogs.
    internal async Task<int> LoadSetupsForTest()
    {
        await LoadSetupsAsync();
        return setups.Count;
    }

    internal (int Shown, string Summary, string Drive) SetupsViewForTest(string folder, bool fitOnly)
    {
        SelectValue(setupsTrack, folder);
        setupsFitOnly.Checked = fitOnly;
        FillSetups();
        return (setupsList.Items.Count, setupsSummary.Text, DriveSetupsText());
    }

    internal int SelectSetupForTest(string name, string? compareWith = null)
    {
        foreach (ListViewItem item in setupsList.Items)
            if (item.Tag is SetupFile s && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { item.Selected = true; break; }
        if (compareWith is not null)
            for (var i = 0; i < setupCompare.Items.Count; ++i)
                if (setupCompare.Items[i] is Option o && Path.GetFileNameWithoutExtension(o.Value).Equals(compareWith, StringComparison.OrdinalIgnoreCase)) setupCompare.SelectedIndex = i;
        ShowSetupValues();
        return setupValues.Items.Count;
    }

    internal Task ImportSetupForTest(string folder, string file) => ImportSetups(folder, [file], confirm: false);
    internal Task CopySetupForTest(string folder, string name) => SelectedSetup() is { } s ? CopySetup(s, folder, name, confirm: false) : Task.CompletedTask;
    internal Task RenameSetupForTest(string name) => SelectedSetup() is { } s ? RenameSetup(s, name) : Task.CompletedTask;
    internal Task DeleteSetupForTest() => DeleteSetup(confirm: false);
    internal string SetupTitleForTest => setupTitle.Text;

    // A list to pick from (Copy to track).
    private sealed class ChoicePrompt : LauncherForm
    {
        private readonly ComboBox choice = new() { Name = "Choice", Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, MaxDropDownItems = 20 };
        public string? Value => (choice.SelectedItem as Option)?.Value;

        public ChoicePrompt(string title, string caption, IReadOnlyList<Option> options, string? preferred)
        {
            Text = title;
            Font = new Font("Segoe UI", 10);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(520, 130);
            choice.AccessibleName = caption;
            foreach (var option in options) choice.Items.Add(option);
            choice.SelectedIndex = Math.Max(0, options.ToList().FindIndex(o => o.Value.Equals(preferred ?? "", StringComparison.OrdinalIgnoreCase)));
            var ok = new Button { Text = "Copy", DialogResult = DialogResult.OK, AutoSize = true };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            buttons.Controls.AddRange([cancel, ok]);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(14) };
            layout.Controls.Add(new Label { Text = caption, AutoSize = true, UseMnemonic = false }, 0, 0);
            layout.Controls.Add(choice, 0, 1);
            layout.Controls.Add(buttons, 0, 2);
            Controls.Add(layout);
            AcceptButton = ok;
            CancelButton = cancel;
        }
    }
}
