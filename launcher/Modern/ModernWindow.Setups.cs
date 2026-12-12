namespace RFactor1VR.Modern;

using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

// Content -> Setups (as the Classic Setups tab, MainForm.Setups.cs): the setups saved in rFactor's garage for the profile chosen on the Drive tab, one
// folder per track (UserData\<profile>\Settings\<the .gdb's SettingsFolder>). It shows which fit the
// selected car, lists a setup's values or compares two, and imports, exports, copies, renames and
// deletes them (Setups.cs). The Drive tab's line under the car and track counts the ones that fit.
internal sealed partial class ModernWindow
{
    private readonly ComboBox setupsTrack = Ui.Combo("SetupsTrack");
    private readonly Tick setupsFitOnly = Ui.Check("SetupsFitOnly", "Only setups that fit the car selected on Quick drive");
    private readonly TextBox setupsFilter = new TextBox { Tag = "Filter by name, track, class or notes", MaxWidth = 520 }.Named("SetupsFilter");
    private readonly TextBlock setupsSummary = Ui.TextLabel("");
    private readonly SortableList setupsList = new("SetupsList", ("Setup", 210), ("Track", 160), ("Fits", 94), ("Class", 210), ("Saved", 130),
        ("Changed", 70), ("Notes", 170));
    private readonly TextButton importSetup = Ui.Button("Import…", "ImportSetup");
    private readonly TextButton exportSetup = Ui.Button("Export…", "ExportSetup");
    private readonly TextButton copySetup = Ui.Button("Copy to track…", "CopySetup");
    private readonly TextButton duplicateSetup = Ui.Button("Duplicate…", "DuplicateSetup");
    private readonly TextButton renameSetup = Ui.Button("Rename…", "RenameSetup");
    private readonly TextButton deleteSetup = Ui.Button("Delete", "DeleteSetup");
    private readonly TextButton showSetup = Ui.Button("Show in folder", "ShowSetup");
    private readonly TextBlock setupTitle = Ui.TextLabel("Select a setup to see its values.");
    private readonly ComboBox setupCompare = Ui.Combo("SetupCompare");
    private readonly Tick setupDefaults = Ui.Check("SetupDefaults", "Include values left at the car's default");
    private readonly Tick setupDifferences = Ui.Check("SetupDifferences", "Only values that differ");
    private readonly SortableList setupValues = new("SetupValues", ("Group", 130), ("Setting", 230), ("Value", 190), ("Compared", 190));
    private List<SetupFile> setups = [];
    private int setupsUnreadable, setupsVersion;
    private string? setupsGame, setupsProfile, setupsFollowed, setupToSelect;

    private void BuildSetupsPage()
    {
        var page = Page("Setups", "Content", "Setups", 1300);
        Section(page, "Saved setups");
        Field(page, "Track", setupsTrack);
        Field(page, "Filter", setupsFilter);
        page.Add(setupsFitOnly);
        page.Add(setupsSummary);
        setupsList.Height = 300;
        page.Add(setupsList);
        page.Add(Ui.Row(importSetup, exportSetup, copySetup, duplicateSetup, renameSetup, deleteSetup, showSetup));
        page.Add(Ui.Hint("The setups you saved in rFactor's garage, for the profile chosen on Quick drive. rFactor keeps a folder of setups per track " +
                               "(layouts of one track often share it) and its garage marks a setup saved for another class of car N/A. " +
                               "Import and Copy add setups to the chosen track; deleted setups go to the Recycle Bin."));

        Section(page, "Setup values");
        page.Add(setupTitle);
        Field(page, "Compare with", setupCompare);
        page.Add(Ui.Row(setupDefaults, setupDifferences));
        setupValues.Height = 380;
        page.Add(setupValues);
        page.Add(Ui.Hint("Values as the garage shows them. A setup lists only what its car lets you adjust; rFactor leaves out the values you did not change from the car's default."));

        // Closing the window destroys the lists, which reports their selections as changed: by then
        // nothing may be filled again (a list being disposed would lose track of its items).
        setupsTrack.SelectionChanged += (_, _) => { if (!filling && !WindowClosing) FillSetups(); };
        setupsFitOnly.CheckedChanged += (_, _) => { if (!WindowClosing) FillSetups(); };
        setupsFilter.TextChanged += (_, _) => { if (!WindowClosing) FillSetups(); };
        setupsList.SelectionChanged += (_, _) => { if (!WindowClosing) ShowSetup(); };
        setupCompare.SelectionChanged += (_, _) => { if (!filling && !WindowClosing) ShowSetupValues(); };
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
        setupsList.MouseDoubleClick += (_, _) => { if (SelectedSetup() is not null) setupValues.Focus(); };
        // The game saves setups while it runs: read them again whenever the tab is opened.
        PageShown += key => { if (!WindowClosing && key == "Setups") LoadSetups(); };
        setupsFitOnly.Checked = true;
        EnableSetupButtons();
    }

    private bool WindowClosing => closing || closed;

    private IReadOnlyList<SetupFolder> openSetupFolders = [];
    private IReadOnlyList<SetupFolder> SetupFolders => OpenSelected ? openSetupFolders : content?.SetupFolders ?? [];
    private string? SetupTrack => OpenSelected ? openPages?.SetupTrack : content?.SetupsFolder(Ui.Selected(track));

    private string? SetupsRoot() =>
        OpenSelected ? openPages?.PlayerPath is { } ? Setups.SettingsRoot(openPages.Install.Run, openPages.ActiveProfile!) : null :
        SelectedInstall() is { } game && Ui.Selected(profile) is { } driver && Installations.ValidProfile(driver) ? Setups.SettingsRoot(game, driver) : null;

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
        var open = OpenSelected ? openPages : null;
        var game = open == null ? SelectedInstall() : open.MediaRoot;
        var driver = open == null ? Ui.Selected(profile) : open.ActiveProfile;
        if (game != setupsGame || driver != setupsProfile)
        {
            setups = [];
            setupsGame = setupsProfile = null;
            setupsList.Fill([]);
        }
        if (open != null) openSetupFolders = open.SetupFolders();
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
        var keep = Ui.Selected(setupsTrack);
        var follow = SetupTrack;
        var wasFilling = filling;
        filling = true;
        try
        {
            setupsTrack.Items.Clear();
            setupsTrack.Items.Add(new Option("", "All tracks"));
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in SetupFolders)
            {
                known.Add(folder.Name);
                var count = setups.Count(s => s.Folder.Equals(folder.Name, StringComparison.OrdinalIgnoreCase));
                setupsTrack.Items.Add(new Option(folder.Name, SetupFolderLabel(folder.Name, folder.Layouts, count)));
            }
            foreach (var orphan in setups.Select(s => s.Folder).Where(f => !known.Contains(f)).Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(f => f, StringComparer.InvariantCultureIgnoreCase))
                setupsTrack.Items.Add(new Option(orphan, SetupFolderLabel(orphan, content is null ? null : [], setups.Count(s => s.Folder.Equals(orphan, StringComparison.OrdinalIgnoreCase)))));
            // Quick drive's track when it changed since the last look, else what was shown.
            var choice = follow is not null && !string.Equals(follow, setupsFollowed, StringComparison.OrdinalIgnoreCase) ? follow : keep ?? follow ?? "";
            setupsFollowed = follow;
            if (!Ui.SelectValue(setupsTrack, choice)) setupsTrack.SelectedIndex = 0;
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

    // What Quick drive has selected, for matching setups to the car.
    private (string? File, string? Classes) DriveCar() => OpenSelected ? (DriveContent.ResultsCar(openPages?.SetupCar), openPages?.SetupClasses) : (DriveContent.ResultsCar(Ui.Selected(car)), content?.CarClasses(Ui.Selected(car)));

    private void FillSetups()
    {
        var folder = Ui.Selected(setupsTrack);
        var (carFile, carClasses) = DriveCar();
        var keep = setupToSelect ?? SelectedSetup()?.Path;
        var filter = setupsFilter.Text.Trim();
        var shown = setups
            .Where(s => string.IsNullOrEmpty(folder) || s.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase))
            .Where(s => !setupsFitOnly.Checked || carClasses is null || Setups.FitFor(s, carFile, carClasses) != Setups.Fit.OtherClass)
            .Where(s => filter.Length == 0 || filter.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .All(word => new[] { s.Name, s.Folder, s.VehicleClass, s.Notes, s.VehicleFile }.Any(f => f.Contains(word, StringComparison.CurrentCultureIgnoreCase))))
            .OrderBy(s => s.Folder, StringComparer.InvariantCultureIgnoreCase).ThenBy(s => s.Name, StringComparer.InvariantCultureIgnoreCase).ToList();
        var rows = new List<ListRow>();
        {
            foreach (var setup in shown)
            {
                var fit = Setups.FitFor(setup, carFile, carClasses);
                var fits = setup.Encrypted ? "Car's own" : carClasses is null ? "" : fit switch
                {
                    Setups.Fit.ThisCar => "This car",
                    Setups.Fit.SameClass => "Same class",
                    _ => "Other class",
                };
                rows.Add(ListRow.Of(setup, (setup.Name, null), (setup.Folder, null), (fits, (int)fit), (setup.Encrypted ? "(encrypted)" : setup.VehicleClass, null),
                    (setup.Modified.ToLocalTime().ToString("g"), setup.Modified.Ticks), (setup.Encrypted ? "" : setup.Adjusted.ToString(CultureInfo.CurrentCulture), setup.Adjusted),
                    (setup.Notes, null)));
            }
        }
        setupsList.Fill(rows);
        if (keep is not null) setupsList.SelectTag(tag => tag is SetupFile s && s.Path.Equals(keep, StringComparison.OrdinalIgnoreCase));
        var hidden = setups.Count(s => string.IsNullOrEmpty(folder) || s.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)) - shown.Count;
        setupsSummary.Text = setupsGame is null ? "Choose an rFactor folder and profile on Quick drive."
            : setups.Count == 0 ? $"No saved setups yet for {setupsProfile}. Save one in rFactor's garage, or import one."
            : $"{shown.Count} setup(s) shown" + (hidden > 0 ? $", {hidden} for other cars hidden" : "") + $" of {setups.Count} for {setupsProfile}" +
              (setupsUnreadable > 0 ? $"; {setupsUnreadable} file(s) could not be read" : "") + ".";
        if (SelectedSetup() is null) ShowSetup();
        EnableSetupButtons();
    }

    // Not while the window closes: asking a list whose window is gone for its selection makes it
    // rebuild one, and it then fails to dispose.
    private SetupFile? SelectedSetup() => !WindowClosing ? setupsList.SelectedRow?.Tag as SetupFile : null;

    private void EnableSetupButtons()
    {
        if (WindowClosing) return;
        var setup = SelectedSetup();
        var running = supervisor is not null;
        importSetup.IsEnabled = setupsGame is not null && !string.IsNullOrEmpty(Ui.Selected(setupsTrack));
        exportSetup.IsEnabled = copySetup.IsEnabled = duplicateSetup.IsEnabled = showSetup.IsEnabled = setup is not null;
        // rFactor may hold the file it last loaded: leave renames and deletes until it has closed.
        renameSetup.IsEnabled = deleteSetup.IsEnabled = setup is not null && !running;
    }

    private void ShowSetup()
    {
        var setup = SelectedSetup();
        var wasFilling = filling;
        filling = true;
        try
        {
            var keep = Ui.Selected(setupCompare);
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
            if (keep is null || !Ui.SelectValue(setupCompare, keep)) setupCompare.SelectedIndex = 0;
        }
        finally { filling = wasFilling; }
        ShowSetupValues();
        EnableSetupButtons();
    }

    private void ShowSetupValues()
    {
        var setup = SelectedSetup();
        var other = Ui.Selected(setupCompare) is { Length: > 0 } path ? setups.FirstOrDefault(s => s.Path == path) : null;
        setupDifferences.IsEnabled = other is not null;
        var values = new List<ListRow>();
        try
        {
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
                var item = ListRow.Of(row, (first.SectionLabel, null), (first.Label, null), (ValueText(row.Left), null), (other is null ? "" : ValueText(row.Right), null));
                item.Bold = other is not null && row.Differs;
                values.Add(item);
            }
        }
        finally { setupValues.Fill(values); }
    }

    private static string ValueText(SetupValue? value) => value is null ? "—" : value.AtDefault ? value.Display + " (default)" : value.Display;

    // ---- actions ----

    private void ImportSetups()
    {
        if (Ui.Selected(setupsTrack) is not { Length: > 0 } folder) { notice.Text = "Choose the track to import setups into."; return; }
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Import setups for " + folder, Filter = "rFactor setups (*.svm)|*.svm", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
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
                    var answer = ModernDialog.YesNoCancel(this, $"{folder} already has a setup called {name}. Replace it?", "Import setup");
                    if (answer is null) break;
                    if (answer == false) continue;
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
        var folders = SetupFolders;
        var gdbs = folders.FirstOrDefault(f => f.Name.Equals(folder, StringComparison.OrdinalIgnoreCase))?.GdbPaths ?? [];
        Setups.EnsureFolder(root, folder, gdbs, Path.GetDirectoryName(Path.GetDirectoryName(root))!);
    }

    private void ExportSetup()
    {
        if (SelectedSetup() is not { } setup) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Export setup", Filter = "rFactor setups (*.svm)|*.svm", FileName = setup.Name + ".svm", OverwritePrompt = true };
        if (dialog.ShowDialog(this) != true) return;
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
        var choices = (SetupFolders).Where(f => !f.Name.Equals(setup.Folder, StringComparison.OrdinalIgnoreCase))
            .Select(f => new Option(f.Name, SetupFolderLabel(f.Name, f.Layouts, 0))).ToList();
        if (choices.Count == 0) { notice.Text = "There is no other track to copy the setup to."; return; }
        if (ModernDialog.Choose(this, "Copy setup", $"Copy {setup.Name} to the setups of:", choices, SetupTrack, "Copy") is not { } folder) return;
        _ = CopySetup(setup, folder, setup.Name, confirm: true);
    }

    private void DuplicateSetup()
    {
        if (SelectedSetup() is not { } setup || SetupsRoot() is not { } root) return;
        var suggestion = UnusedSetupName(root, setup.Folder, setup.Name + " copy");
        if (ModernDialog.AskName(this, "Duplicate setup", $"Name for the copy of {setup.Name}:", suggestion, Setups.NameLimit, "Duplicate") is not { } name) return;
        _ = CopySetup(setup, setup.Folder, name, confirm: true);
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
                if (!confirm || !ModernDialog.Confirm(this, $"{folder} already has a setup called {name}. Replace it?", "Copy setup")) { notice.Text = $"{folder} already has a setup called {name}."; return Task.CompletedTask; }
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
        if (ModernDialog.AskName(this, "Rename setup", $"New name for {setup.Name}:", setup.Name, Setups.NameLimit, "Rename") is not { } name) return;
        _ = RenameSetup(setup, name);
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
        if (confirm && !ModernDialog.Confirm(this, $"Move the setup {setup.Name} ({setup.Folder}) to the Recycle Bin?", "Delete setup")) return Task.CompletedTask;
        try
        {
            Setups.Delete(setup, recycle: confirm);
            notice.Text = confirm ? $"Moved {setup.Name} to the Recycle Bin." : $"Deleted {setup.Name}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException) { notice.Text = "The setup could not be deleted: " + error.Message; }
        return LoadSetupsSelecting(null);
    }

    // Quick drive's count of saved setups that fit the selected car on the selected track.
    private string DriveSetupsText()
    {
        if (setupsGame is null || setupsGame != SelectedInstall() || setupsProfile != Ui.Selected(profile)) return "";
        var folder = SetupTrack;
        var (carFile, carClasses) = DriveCar();
        if (folder is null || carClasses is null) return "";
        var count = setups.Count(s => s.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase) && Setups.FitFor(s, carFile, carClasses) != Setups.Fit.OtherClass);
        return count == 0 ? "" : $"{count} saved setup{(count == 1 ? "" : "s")} for this car here (Setups page).";
    }

    // When Quick drive's car, track or profile changes.
    private void FollowDriveSelection()
    {
        if (WindowClosing) return;
        if (SelectedInstall() != setupsGame || Ui.Selected(profile) != setupsProfile) { LoadSetups(); return; }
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
        Ui.SelectValue(setupsTrack, folder);
        setupsFitOnly.Checked = fitOnly;
        FillSetups();
        return (setupsList.Rows.Count, setupsSummary.Text, DriveSetupsText());
    }

    internal int SelectSetupForTest(string name, string? compareWith = null)
    {
        setupsList.SelectTag(tag => tag is SetupFile s && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (compareWith is not null)
            for (var i = 0; i < setupCompare.Items.Count; ++i)
                if (setupCompare.Items[i] is Option o && Path.GetFileNameWithoutExtension(o.Value).Equals(compareWith, StringComparison.OrdinalIgnoreCase)) setupCompare.SelectedIndex = i;
        ShowSetupValues();
        return setupValues.Rows.Count;
    }

    internal Task ImportSetupForTest(string folder, string file) => ImportSetups(folder, [file], confirm: false);
    internal Task CopySetupForTest(string folder, string name) => SelectedSetup() is { } s ? CopySetup(s, folder, name, confirm: false) : Task.CompletedTask;
    internal Task RenameSetupForTest(string name) => SelectedSetup() is { } s ? RenameSetup(s, name) : Task.CompletedTask;
    internal Task DeleteSetupForTest() => DeleteSetup(confirm: false);
    internal string SetupTitleForTest => setupTitle.Text;
}
