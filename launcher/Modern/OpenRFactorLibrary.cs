using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;
using Forms = System.Windows.Forms;

namespace RFactor1VR.Modern;

internal sealed partial class OpenRFactorPages
{
    private readonly Tick tracePresents=Ui.Check("OpenFrameTrace","Record desktop presentation times to frame-times.csv");
    private sealed record PackageEntry(string Name,bool Disabled)
    {
        public override string ToString()=>Disabled?Name+"  (disabled)":Name;
    }
    private readonly TextBlock personalBest = Ui.Hint("");
    private ResultsLibrary openResults = ResultsLibrary.Empty;
    private readonly Dictionary<string,Action> refreshLibrary = new();
    internal void PageShown(string name)
    {
        if (refreshLibrary.TryGetValue(name,out var refresh)) refresh();
    }
    internal string? MediaRoot => valid ? Install.Run : null;
    internal string? PlayerPath => MediaRoot is { } dir && ActiveProfile is { } name && name is not ("." or "..") && Installations.ValidProfile(name)
        ? Installations.PlayerFilePath(dir, name) : null;
    internal string ReplayDirectory => Install.DataPath("ReplayDir", @"REPLAYFRIDGE\REPLAYS");
    internal string PictureDirectory => Install.DataPath("ScreenShotsDir", @"UserData\ScreenShots");
    internal bool CanPlay(bool vr) => valid && supportsParity && !Busy && (!vr || supportsVr && supportsStereoReplay);
    internal Task Play(string path, bool vr) => Run(false, vr, replay: Path.GetFileName(path));
    internal (string Label, string TrackName)? ReplayTrack(string scene) =>
        library?.ReplayItem(scene, true) is { } layout ? (layout.ToString(), ResultsLayout(layout)) : null;
    internal string? ReplayCar(string vehicle) => library?.ReplayItem(vehicle, false)?.ToString();
    internal string? ReplayMod(string mod) => library?.Series.FirstOrDefault(s =>
        Path.GetFileName(s.Item.Id).Equals(Path.GetFileName(mod), StringComparison.OrdinalIgnoreCase))?.ToString();
    internal string? SetupClasses => ContentItem(car)?.Classes is { Length: > 0 } classes ? classes : null;
    internal string? SetupCar => ContentItem(car)?.Id;
    internal string? SetupTrack => ContentItem(track) is { } item ? SetupName(item) : null;
    private string SetupName(OpenItem layout)
    {
        var gdb = Path.GetFullPath(layout.Id, Install.Game);
        var folder = layout.Mount.Length == 0 && File.Exists(gdb) ? ModCatalog.ReadGdb(gdb).SettingsFolder : "";
        return Setups.ValidFolder(folder) ? folder : Path.GetFileNameWithoutExtension(layout.Id);
    }

    internal IReadOnlyList<SetupFolder> SetupFolders() => library == null ? [] :
        library.Series.SelectMany(s => s.Tracks).DistinctBy(t => (t.Id, t.Mount))
            .GroupBy(SetupName, StringComparer.OrdinalIgnoreCase).Where(g => Setups.ValidFolder(g.Key))
            .Select(g => new SetupFolder(g.Key, g.Select(t => t.Label).Distinct().ToList(), []))
            .OrderBy(f => f.Name).ToList();

    internal ResultsLibrary Results => openResults;
    internal string ResultFolder => Install.DataPath("LogDir", @"UserData\LOG", "Results");
    internal string? ActiveProfile => profile.SelectedItem as string;
    private string ProfileName() => ActiveProfile is { Length: > 0 } name &&
        name == Path.GetFileName(name) && name is not ("." or "..") ? name : throw new IOException("Choose a player profile in Quick Drive.");

    internal bool ConfirmPackage(string file)
    {
        if (Busy || !valid) return false;
        bool added = false;
        Try(() => {
            if (!OpenRFactor.PackageExtension(file)) throw new IOException("Open-rFactor accepts ZIP or 7z archives.");
            if (System.Windows.MessageBox.Show($"Copy {Path.GetFileName(file)} into {Install.ModFolder}?", "Install Open-rFactor mod",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            Install.AddPackage(file);
            Install.ForgetCatalog();
            selection = Values();
            InvalidateCatalog();
            added = true;
        });
        return added;
    }

    internal void RefreshResults() => Try(ReadResults);

    internal ModernWindow.BrowserEntry? ShotEntry(ScreenshotSession session, bool layout)
    {
        var matches = Entries(layout).Where(e => e.Native is { } item && (layout
            ? string.Equals(ResultsLayout(item), session.Track, StringComparison.OrdinalIgnoreCase)
            : string.Equals(Path.GetFileName(item.Id), Path.GetFileName(session.VehFile), StringComparison.OrdinalIgnoreCase)))
            .Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private void ReadResults()
    {
        openResults = valid ? Install.Results() : ResultsLibrary.Empty;
        UpdatePersonalBest();
    }

    private readonly Dictionary<string,string> resultTrackNames=new(StringComparer.OrdinalIgnoreCase);
    private string ResultsLayout(OpenItem layout)
    {
        if(layout.Mount.Length!=0) return layout.Label;
        var path=Path.GetFullPath(layout.Id,Install.Game);
        if(!resultTrackNames.TryGetValue(path,out var name))
        {
            name=layout.Label;
            if(File.Exists(path)) {
                var gdb=ModCatalog.ReadGdb(path);
                name=ModCatalog.FirstNonEmpty(gdb.TrackName,gdb.EventName,gdb.VenueName,layout.Label);
            }
            resultTrackNames[path]=name;
        }
        return name;
    }

    private void UpdatePersonalBest()
    {
        var layout = ContentItem(track);
        var vehicle = ContentItem(car);
        var match = layout == null || vehicle == null || ActiveProfile == null ? null :
            openResults.Bests(ActiveProfile).FirstOrDefault(b =>
                string.Equals(b.Track, ResultsLayout(layout), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetFileName(b.VehFile), Path.GetFileName(vehicle.Id), StringComparison.OrdinalIgnoreCase));
        personalBest.Text = match == null ? "No timed laps yet with this car on this track." :
            $"Personal best  {RaceResults.FormatTime(match.Time)}  ·  {match.When.LocalDateTime:d}";
    }

    internal event Action<PreviewSource>? Captured;
    internal bool Generating { get; private set; }
    private bool stopGeneration;
    internal void StopGeneration() => stopGeneration = true;

    private async Task GeneratePreview()
    {
        if (Entries(false).FirstOrDefault(e => e.Path == SelectedKey(false)) is { } entry)
            await CapturePreviews(entry);
    }

    internal async Task CapturePreviews(ModernWindow.BrowserEntry? entry = null)
    {
        if (!CanCapture || Generating || library is null) return;
        try
        {
            var cars = entry == null ? Entries(false).Where(e => e.Source?.HasPreview(Install.Game) == false).ToList() : [entry];
            if (cars.Count == 0) { Report("All cars have previews."); return; }
            if (entry == null && !ModernDialog.Confirm(Window.GetWindow(Pages["Drive"]),
                $"Launch Open-rFactor once for each of {cars.Count} missing car previews?", "Generate missing car previews", "Generate")) return;
            Generating = entry == null;
            stopGeneration = false;
            var draft = Values();
            int saved = 0;
            foreach (var e in cars)
            {
                if (stopGeneration) break;
                var group = library.Series.Where(s => s.Tracks.Count > 0 && e.Series.Any(m => m.File == s.Item.Id))
                    .OrderByDescending(s => ReferenceEquals(s, series.SelectedItem)).FirstOrDefault();
                if (group == null || e.Native is not { } item || e.Source is not { } source) continue;
                var layout = group.Tracks.FirstOrDefault(t => t.Id == draft.Track && t.Mount == draft.TrackMount) ?? group.Tracks[0];
                var name = "preview-" + Guid.NewGuid().ToString("N");
                await Run(false, preview: name, previewDrive: draft with {
                    Series = group.Item.Id, Car = item.Id, Track = layout.Id, TrackMount = layout.Mount });
                var path = Path.Combine(Install.Run, "captures", name + ".png");
                if (!File.Exists(path)) { Report($"Stopped at {item}. " + Message); return; }
                source.Import(Install.Game, path, showroom: true, replace: entry != null);
                Captured?.Invoke(source);
                ShowPreviewChanged?.Invoke();
                saved++;
            }
            Report($"Saved {saved} of {cars.Count} showroom previews.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { Report(error.Message); }
        finally { Generating = false; Sync(); }
    }

    internal readonly ContentControl SeatBindings = new();

    private void BuildLibrary(Forms.IWin32Window owner)
    {
        (PageStack stack,ListBox list,Action refresh) Listing(string key, string title, Func<IEnumerable<object>> read, string? heading = null)
        {
            var stack = Page(key,title);
            if (heading != null) stack.Add(new SectionHeading(heading));
            if (key == "Mods")
            {
                AddCatalogCheck(stack);
                stack.Add(new SectionHeading("Installed packages"));
            }
            var list = new ListBox { MinWidth = 500, MaxHeight = 450 };
            var empty = Ui.Hint("");
            stack.Add(list); stack.Add(empty);
            void Refresh()
            {
                list.ItemsSource = null;
                if (!valid) { empty.Text = "Choose an installation in Quick Drive."; return; }
                Try(() => {
                    var rows = read().ToArray();
                    list.ItemsSource = rows;
                    empty.Text = rows.Length == 0 ? "No entries in this installation yet." : "";
                });
            }
            refreshLibrary[key]=Refresh;
            return (stack,list,Refresh);
        }

        TextButton Button(PageStack page,string label,Action action)
        {
            var button=Ui.Button(label,"Open"+string.Concat(label.Where(char.IsLetterOrDigit)));
            button.Click += (_,_) => { if (!Busy && valid) Try(action); };
            page.Add(Ui.Row(button));
            return button;
        }

        string? Pick(string filter)
        {
            using var dialog = new Forms.OpenFileDialog { Filter=filter, RestoreDirectory=true };
            return dialog.ShowDialog(owner)==Forms.DialogResult.OK ? dialog.FileName : null;
        }
        void Explore(string folder) {
            if (!Directory.Exists(folder)) throw new IOException("This installation has not created the folder yet.");
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList={folder}, UseShellExecute=false });
        }
        Listing("Times","Lap times", () => {
            ReadResults();
            return openResults.Bests(ProfileName()).Select(b => $"{RaceResults.FormatTime(b.Time)}    {b.Track}    {b.VehName}    {b.When.LocalDateTime:d}");
        });
        Listing("Statistics","Driving statistics", () => {
            ReadResults();
            var sessions=openResults.Sessions(ProfileName()).ToList();
            return new[]{DrivingTotals.Of(sessions).Summary}.Concat(DrivingStats.Groups(sessions,DrivingStats.ByTrack).Select(g=>$"{g.Name}    {g.Totals.Summary}"));
        });
        string ReplayFolder() => Install.DataPath("ReplayDir", @"REPLAYFRIDGE\REPLAYS");
        var replays=Listing("Replays","Replays", () => Directory.Exists(ReplayFolder()) ?
            Directory.EnumerateFiles(ReplayFolder(),"*.vcr").OrderByDescending(File.GetLastWriteTimeUtc).Select(Path.GetFileName).OfType<string>() : []);
        var play=Ui.Button("Play replay","OpenPlayReplay");
        play.Click += async (_,_) => { if (replays.list.SelectedItem is string name) await Run(false,replay:name); };
        var playVr=Ui.Button("Play in VR","OpenPlayReplayVr");
        playVr.Click += async (_,_) => { if (replays.list.SelectedItem is string name) await Run(false,true,replay:name); };
        replays.stack.Add(Ui.Row(play,playVr));
        replays.stack.Add(Ui.Hint("In VR, F10 switches between the track and replay studio. Space pauses or resumes playback."));
        replays.list.SelectionChanged += (_,_) => {
            play.IsEnabled=supportsParity && replays.list.SelectedItem != null;
            playVr.IsEnabled=play.IsEnabled && supportsVr && supportsStereoReplay;
        };
        play.IsEnabled=playVr.IsEnabled=false;
        Button(replays.stack,"Import replay…", () => {
            if (Pick("Replays|*.vcr") is not { } path) return;
            Directory.CreateDirectory(ReplayFolder());
            Replays.Import(path,ReplayFolder(),false); replays.refresh();
        });

        BuildChampionships();

        string SetupRoot() => Setups.SettingsRoot(Install.Run,ProfileName());
        var setups=Listing("Setups","Car setups", () => Setups.Load(SetupRoot()).Setups.Select(f=>Path.GetRelativePath(SetupRoot(),f.Path)));
        string TrackFolder() => SetupTrack ?? throw new IOException("Choose a track in Quick Drive.");
        SetupFile SelectedSetup() => setups.list.SelectedItem is string relative &&
            Setups.Read(Path.Combine(SetupRoot(),relative)) is {} file ? file : throw new IOException("Select a saved setup.");
        void SelectSetup(string file)
        {
            setups.refresh();
            setups.list.SelectedItem=Path.GetRelativePath(SetupRoot(),file);
        }
        var details=Ui.Hint("");
        setups.stack.Add(details);
        setups.list.SelectionChanged+=(_,_)=>Try(()=> {
            details.Text="";
            if(setups.list.SelectedItem==null) return;
            var setup=SelectedSetup();
            details.Text=setup.Encrypted ? "Encrypted setup" :
                $"{setup.VehicleFile}    {setup.Adjusted} changes    {setup.Modified:g}\n{setup.Notes}";
        });
        var import=Ui.Button("Import…","OpenImportSetup");
        import.Click+=(_,_)=>Try(()=> {
            if (Pick("Car setups|*.svm") is not {} path) return;
            SelectSetup(Setups.Copy(path,SetupRoot(),TrackFolder(),Path.GetFileNameWithoutExtension(path),false));
        });
        var copy=Ui.Button("Copy to selected track…","OpenCopySetup");
        var rename=Ui.Button("Rename…","OpenRenameSetup");
        var export=Ui.Button("Export…","OpenExportSetup");
        var remove=Ui.Button("Delete…","OpenDeleteSetup");
        foreach(var button in new[]{copy,rename,export,remove}) {
            button.IsEnabled=false;
            setups.list.SelectionChanged+=(_,_)=>button.IsEnabled=setups.list.SelectedItem!=null;
        }
        void SaveAs(bool duplicate) => Try(()=> {
            var file=SelectedSetup();
            var folder=duplicate ? TrackFolder() : file.Folder;
            var name=ModernDialog.AskName(Window.GetWindow(setups.stack),duplicate ? "Copy setup" : "Rename setup",
                $"Setup name in {folder}",file.Name,Setups.NameLimit);
            if(string.IsNullOrWhiteSpace(name)) return;
            SelectSetup(duplicate ? Setups.Copy(file.Path,SetupRoot(),folder,name,false) : Setups.Rename(file,name));
        });
        copy.Click+=(_,_)=>SaveAs(true);
        rename.Click+=(_,_)=>SaveAs(false);
        export.Click+=(_,_)=>Try(()=> {
            var file=SelectedSetup();
            using var dialog=new Forms.SaveFileDialog { Filter="Car setups|*.svm",FileName=file.Name+".svm",RestoreDirectory=true };
            if(dialog.ShowDialog(owner)==Forms.DialogResult.OK) Setups.Export(file,dialog.FileName);
        });
        remove.Click+=(_,_)=>Try(()=> {
            var file=SelectedSetup();
            if(!ModernDialog.Confirm(Window.GetWindow(setups.stack),$"Move {file.Name} ({file.Folder}) to the Recycle Bin?","Delete setup")) return;
            try { Setups.Delete(file); }
            catch(OperationCanceledException) { return; }
            setups.refresh();
        });
        setups.stack.Add(Ui.Row(import,copy,rename,export,remove));
        string ShotFolder() => Install.DataPath("ScreenShotsDir",@"UserData\ScreenShots");
        var shots=Listing("Screenshots","Screenshots",() => new[]{ShotFolder(),Path.Combine(Install.Run,"captures")}.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(Directory.Exists).SelectMany(d=>Directory.EnumerateFiles(d)).Where(f=>new[]{".png",".jpg",".jpeg",".bmp",".dds"}.Contains(Path.GetExtension(f),StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc).Select(f=>Path.GetRelativePath(Install.Run,f)));
        var photo=new System.Windows.Controls.Image { MaxWidth=760, MaxHeight=460, Stretch=System.Windows.Media.Stretch.Uniform };
        shots.stack.Add(photo);
        shots.list.SelectionChanged+=(_,_)=>Try(()=> {
            photo.Source=null;
            if (shots.list.SelectedItem is string name) { using var image=PreviewSource.Read(Path.Combine(Install.Run,name)); photo.Source=Pictures.From(image,960); }
        });
        var controls=Listing("Controls","Controls",() => {
            var folder=Install.DataPath("ControllerDir",@"UserData\Controller");
            return Directory.Exists(folder) ? Directory.EnumerateFiles(folder,"*.ini").Select(Path.GetFileName).OfType<string>() : [];
        });
        var top = new PageStack();
        top.Add(new SectionHeading("Chase camera"));
        chase.AddTo(chaseFields);
        top.Add(chaseFields);
        AddRecenter(top, owner);
        top.Add(new SectionHeading("In-game seat and HUD panel"));
        top.Add(SeatBindings);
        top.Add(Ui.Hint("Shared with Direct3D 9. Enable Apps to use the shortcuts. Choose buttons that do not operate the car."));
        top.Add(new SectionHeading("Driving controls"));
        top.Add(Ui.Row(mirrorControls));
        controls.stack.Children.Insert(1, top);
        controls.stack.Children.Insert(2, Ui.Hint("Each drive copies your Direct3D 9 profile and any launcher bindings enabled for that mode. Open-rFactor supports buttons 1–32 per device. Turn mirroring off to use the independent controls below."));
        string Controller() => DrivingControls.ControllerFilePath(Install.Run,ProfileName()) ?? throw new IOException("Start the game once to create the profile’s controller file.");
        Button(controls.stack,"Use selected controller preset",()=> {
            if(controls.list.SelectedItem is not string preset) return;
            var from=Path.Combine(Install.DataPath("ControllerDir",@"UserData\Controller"),preset);
            var bytes=File.ReadAllBytes(from);
            if(DrivingControls.ProfileBindings(GameTextFile.Parse(bytes)).Count==0) throw new IOException("This preset contains no control bindings.");
            SafeFiles.WriteAtomically(Controller(),bytes); Report("Controller preset saved for "+ProfileName()+".");
        });
        Button(controls.stack,"Edit permanent bindings…",()=> {
            var path=Controller();
            var ctx=ControlsContext.Load(Install.Run,ProfileName());
            var file=GameTextFile.Load(path);
            using var editor=new DrivingControlsForm(new DrivingControls { Enabled=true },ctx, permanent:true);
            if(editor.ShowDialog(owner)!=Forms.DialogResult.OK) return;
            var warnings=new List<string>();
            foreach(var (key,value) in editor.Result.ControllerKeys(ctx.Connected,file,warnings,ControllerCodes.Count))
                if(file.Get(key)!=null) file.Set(key,value);
            SafeFiles.WriteAtomically(path,file.ToBytes());
            Report(warnings.Count==0?"Bindings saved for "+ProfileName()+".":string.Join(" ",warnings));
        });
        var strength=new ValueSlider(0,100,1,10,"%").Named("OpenForceFeedback");
        Add(controls.stack,"Force feedback gain",strength);
        refreshLibrary["Controls"]=()=> {
            controls.refresh();
            if (valid && ActiveProfile!=null) Try(()=>strength.Value=Math.Clamp((int)Math.Round((DrivingControls.ReadNumber(GameTextFile.Load(Controller()),"FFB Gain")??1)*100),0,100));
        };
        Button(controls.stack,"Save gain to player profile",()=> {
            var path=Controller(); var file=GameTextFile.Load(path);
            if(file.Get("FFB Gain")==null) throw new IOException("The current controller file has no force feedback gain.");
            file.Set("FFB Gain",(strength.Value/100.0).ToString("F5",CultureInfo.InvariantCulture));
            SafeFiles.WriteAtomically(path,file.ToBytes()); Report("Force feedback saved for "+ProfileName()+".");
        });

        var monitor = Ui.Button("Live input…", "OpenLiveInput");
        monitor.Click += (_, _) => { using var viewer = new DrivingInputMonitor(); viewer.ShowDialog(owner); };
        var wizard = Ui.Button("Binding wizard…", "OpenWizard");
        wizard.Click += (_, _) => Try(() => {
            using var dialog = new DrivingBindingForm(null, false);
            if (dialog.ShowDialog(owner) != Forms.DialogResult.OK || dialog.Bindings.Count == 0) return;
            var bindings = new DrivingControls { Enabled = true };
            foreach (var binding in dialog.Bindings) bindings.Assign(binding);
            var path = Controller();
            var file = GameTextFile.Load(path);
            var notes = new List<string>();
            foreach (var (key,value) in bindings.ControllerKeys(DrivingInput.Connected(),file,notes,ControllerCodes.Count))
                if (file.Get(key) != null) file.Set(key, value);
            SafeFiles.WriteAtomically(path, file.ToBytes());
            Report(notes.Count == 0 ? "Bindings saved for " + ProfileName() + "." : string.Join(" ", notes));
        });
        var independent = controls.stack.Children.Cast<UIElement>().Skip(3).Append(wizard).ToArray();
        controls.stack.Add(Ui.Row(wizard, monitor));
        void UpdateMirroring()
        {
            foreach (var control in independent) control.IsEnabled = !mirrorControls.Checked;
        }
        mirrorControls.CheckedChanged += (_, _) => UpdateMirroring();
        UpdateMirroring();
        AddSteering(controls.stack);
        var mods=Listing("Mods","Mods",()=> {
            if(!Directory.Exists(Install.ModFolder)) return [];
            var disabled=Install.DisabledPackages(selection).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Directory.EnumerateFileSystemEntries(Install.ModFolder)
                .Where(f=>Directory.Exists(f) || OpenRFactor.PackageExtension(f)).Select(Path.GetFileName).OfType<string>()
                .Where(n=>!n.Equals("Showrooms",StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.CurrentCultureIgnoreCase).Select(n=>new PackageEntry(n,disabled.Contains(n)));
        }, "Mods in this install");
        mods.list.MinHeight = 75;
        mods.stack.Add(Ui.Hint("Open-rFactor reads packages from Mods. Disabled packages stay on disk."));
        Button(mods.stack,"Open Mods folder",()=>Explore(Install.ModFolder));
        Button(mods.stack,"Enable or disable selected mod",()=> {
            if(mods.list.SelectedItem is not PackageEntry entry) return;
            var disabled=Install.DisabledPackages(selection).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(entry.Disabled) disabled.Remove(entry.Name); else disabled.Add(entry.Name);
            var names=disabled.Order(StringComparer.OrdinalIgnoreCase).ToArray();
            if(System.Text.Encoding.UTF8.GetByteCount(string.Join("|",names))>=512) throw new IOException("Open-rFactor accepts up to 511 bytes of disabled mod names.");
            selection=Values() with {DisabledMods=names};
            Install.Save(selection); Install.ForgetCatalog(); mods.refresh(); InvalidateCatalog();
        });
        mods.stack.Add(new SectionHeading("Install from an archive"));
        mods.stack.Add(Ui.Hint("Copy a ZIP or 7z package into the selected game’s Mods folder. Use Refresh to read the updated catalog."));
        Button(mods.stack,"Install from archive…",()=> {
            if(Pick("Mod archives|*.zip;*.7z") is not {} path) return;
            if (ConfirmPackage(path)) mods.refresh();
        });
        var preview=Ui.Button("Generate showroom preview","OpenGeneratePreview");
        preview.Click+=async (_,_)=> await GeneratePreview();
        var advanced=Page("Advanced","Advanced");
        advanced.Add(new SectionHeading("Game files"));
        Button(advanced,"Open isolated game data",()=>Explore(Install.Run));
        Button(advanced,"Open engine folder",()=>Explore(Path.GetDirectoryName(Install.Engine)!));
        advanced.Add(new SectionHeading("Showroom"));
        advanced.Add(Ui.Row(preview));
        var logs = Page("Logs", "Logs");
        logs.Add(new SectionHeading("Diagnostic logging"));
        logs.Add(tracePresents);
        logs.Add(Ui.Hint("Records desktop presentation times in frame-times.csv in the Open-rFactor logs folder."));
        logs.Add(new SectionHeading("Last session"));
        var reload = Ui.Button("Refresh", "OpenReloadLog");
        var folderButton = Ui.Button("Open logs folder", "OpenLogFolder");
        var files = Ui.Combo("OpenLogFile");
        files.Width = 320;
        logs.Add(Ui.Row(reload, folderButton, files));
        var tail = new TextBox {
            IsReadOnly = true, TextWrapping = TextWrapping.NoWrap, Height = 410,
            VerticalContentAlignment = VerticalAlignment.Top, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        }.Named("OpenLogText");
        tail.SetResourceReference(FrameworkElement.StyleProperty, "Log");
        logs.Add(tail);
        logs.Add(Ui.Hint("Shows the last 200 lines of the selected log."));
        files.SelectionChanged += (_, _) => Try(() => {
            tail.Text = files.SelectedItem is string file
                ? string.Join(Environment.NewLine, File.ReadLines(Path.Combine(Install.Run, file)).TakeLast(200))
                : "No sessions yet.";
            tail.ScrollToEnd();
        });
        void Logs()
        {
            var previous = files.SelectedItem as string;
            files.Items.Clear();
            tail.Text = "No sessions yet.";
            folderButton.IsEnabled = valid && Directory.Exists(Install.Run);
            if (!folderButton.IsEnabled) return;
            Try(() => {
                foreach (var file in Directory.EnumerateFiles(Install.Run).Where(f =>
                    Path.GetExtension(f).Equals(".log",StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f) is "log.txt" or "rf1vr-status.txt")
                    .OrderByDescending(File.GetLastWriteTimeUtc)) files.Items.Add(Path.GetFileName(file));
                files.SelectedItem = previous;
                if (files.SelectedIndex < 0 && files.Items.Count > 0) files.SelectedIndex = 0;
            });
        }
        reload.Click += (_, _) => Logs();
        folderButton.Click += (_, _) => Try(() => Explore(Install.Run));
        refreshLibrary["Logs"] = Logs;
    }

    private void AddCatalogCheck(PageStack page)
    {
        var seriesList = new SortableList("OpenModList", ("Mod", 360), ("Cars", 70), ("Tracks", 70), ("RFM", 310)) { Height = 240 };
        page.Add(seriesList);
        var counts = Ui.Hint("Read content on Quick drive to list mounted series.");
        page.Add(counts);
        page.Add(new SectionHeading("Content check"));
        var issues = new SortableList("OpenContentProblems", ("Severity", 80), ("Type", 72), ("Content", 240),
            ("Problem", 430), ("File", 180)) { Height = 200 };
        var status = Ui.Hint("");
        page.Add(status);
        page.Add(issues);
        var check = Ui.Button("Check content", "OpenCheckContent");
        page.Add(Ui.Row(check));
        page.Add(Ui.Hint("Compares the two catalogs by file path. Read content to check mounted vehicles, layouts and AIW files. A missing match can also mean the series filters differ."));
        int version = 0;
        List<ContentProblem> MissingSeries()
        {
            var groups = library?.Series ?? [];
            var problems = groups
            .Where(s => s.Cars.Count == 0 || s.Tracks.Count == 0)
            .Select(s => new ContentProblem(ContentSeverity.Warning, "Series", s.Item.Label,
                s.Cars.Count == 0 ? "No mounted cars" : "No mounted layouts", s.Item.Id)).ToList();
            foreach (var item in groups.SelectMany(s => s.Cars.Concat(s.Tracks)).Where(i => i.Issue.Length != 0).DistinctBy(i => (i.Mount, i.Id)))
                problems.Add(new(ContentSeverity.Warning, "Package", item.Label, item.Issue, item.Mount + " / " + item.Id));
            return problems;
        }
        void Show(List<ContentProblem> problems)
        {
            issues.Fill(problems.Select(p => ListRow.Of(p, (p.SeverityText, (int)p.Severity), (p.Kind, null),
                (p.Content, null), (p.Problem, null), (p.File, null))));
        }
        CatalogChanged += () => {
            ++version;
            var groups = library?.Series ?? [];
            seriesList.Fill(groups.Select(s => ListRow.Of(s, (s.Item.Label, null), (s.Cars.Count.ToString(), s.Cars.Count),
                (s.Tracks.Count.ToString(), s.Tracks.Count), (s.Item.Id, null))));
            counts.Text = library == null ? "Read content on Quick drive to list mounted series." : catalogSummary;
            var missing = MissingSeries();
            Show(missing);
            status.Text = $"Mounted content issues   {missing.Count}";
            check.IsEnabled = library != null;
        };
        check.IsEnabled = false;
        check.Click += async (_, _) => {
            if (library is not { } catalog) return;
            var includeLoose = loose.Checked;
            var game = Install.Game;
            int current = ++version;
            status.Text = "Checking unpacked content…";
            check.IsEnabled = false;
            try
            {
                var files = await Task.Run(() => {
                    var original = DriveContent.Load(game);
                    return original.CheckContent().Concat(catalog.Compare(game, original, includeLoose)).ToList();
                });
                if (current != version) return;
                var problems = MissingSeries();
                problems.AddRange(files);
                Show(problems);
                status.Text = $"Checks complete   ·   {problems.Count} issues   ·   " +
                    (includeLoose ? "Loose mods included" : "Mods folder only");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { if (current == version) status.Text = error.Message; }
            finally { if (current == version) check.IsEnabled = true; }
        };
        page.Add(new SectionHeading("Packages"));
    }
}
