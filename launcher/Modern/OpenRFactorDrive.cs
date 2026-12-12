namespace RFactor1VR.Modern;

using System.Windows;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

internal sealed partial class OpenRFactorPages
{
    private event Action? ShowPreviewChanged;
    private bool autoScanned;
    internal Func<DrivePreset>? OriginalSelection;
    internal DrivePreset? CurrentSelection => loaded && ContentItem(car) != null && ContentItem(track) != null ?
        new("Open-rFactor", (series.SelectedItem as OpenSeries)?.Item.Id, Ui.Selected(car), Ui.Selected(track), Ui.Selected(mode),
            Rules() with { Opponents = Math.Min(60, opponents.Value), Laps = Math.Min(999, laps.Value),
                StartTime = timeMode.SelectedIndex > 0 ? -timeMode.SelectedIndex : time.Value,
                PracticeStartTime = timeMode.SelectedIndex > 0 ? -timeMode.SelectedIndex : time.Value }) : null;

    private void ImportSelection()
    {
        if (OriginalSelection?.Invoke() is not { Car: not null, Track: not null } preset || library == null ||
            !string.Equals(selectedGame, Install.Game, StringComparison.OrdinalIgnoreCase))
        { Report("Choose the same game folder and read content in both engines first."); return; }
        bool Match(OpenItem item, string key, bool layout) =>
            OpenRFactor.ContentKey(Install.Game, item.Id, layout, item.Mount).Equals(key, StringComparison.OrdinalIgnoreCase);
        var group = library.Series.FirstOrDefault(s =>
            (s.Item.Id.Equals(preset.Mod, StringComparison.OrdinalIgnoreCase) || preset.Mod == DriveContent.QuickDrive) &&
            s.Cars.Any(c => Match(c, preset.Car, false)) && s.Tracks.Any(t => Match(t, preset.Track, true)));
        if (group == null)
        {
            Report(loose.Checked ? "No matching series, car and track. Check content in Mods." :
                "No match in Mods. Include loose mods and read content again.");
            return;
        }
        ApplyDrive(preset with { Mod = group.Item.Id });
        Report("Copied the Direct3D 9 selection. Your Vulkan graphics, weather and controls are unchanged.");
    }

    private void ApplyDrive(DrivePreset preset)
    {
        series.SelectedItem = series.Items.OfType<OpenSeries>().FirstOrDefault(s => s.Item.Id.Equals(preset.Mod, StringComparison.OrdinalIgnoreCase)) ?? series.SelectedItem;
        if (preset.Car != null) Ui.SelectValue(car, preset.Car);
        if (preset.Track != null) Ui.SelectValue(track, preset.Track);
        if (preset.Start != null) Ui.SelectValue(mode, preset.Start);
        var clock = preset.Start == StartModes.Practice ? preset.Race?.PracticeStartTime ?? preset.Race?.StartTime : preset.Race?.StartTime;
        if (preset.Race != null) LoadRules(preset.Race with { StartTime = clock });
        if (clock is >= 0) time.Value = clock.Value;
        if (preset.OpenWeather is int w) weather.SelectedIndex = w;
        if (preset.OpenTimeScale is int scale) speed.Value = scale;
        if ((preset.OpenLaps ?? preset.Race?.Laps) is int l) laps.Value = l;
        if ((preset.OpenOpponents ?? preset.Race?.Opponents) is int o) opponents.Value = o;
    }

    private void LoadRules(RaceSettings? saved)
    {
        timeMode.SelectedIndex = saved?.StartTime is < 0 and >= -3 ? -saved.StartTime.Value : 0;
        Ui.SelectValue(race.End, (saved?.RaceEnd ?? 1).ToString());
        race.Minutes.Value = saved?.Minutes ?? 120;
        race.Strength.Value = saved?.AiStrength ?? 95;
        Ui.SelectValue(race.Formation, (saved?.Formation ?? 3).ToString());
        Ui.SelectValue(race.Flags, (saved?.Flags ?? 2).ToString());
        race.Damage.Value = saved?.Damage ?? 50;
        Ui.SelectValue(race.Failures, (saved?.Failures ?? 2).ToString());
        race.Fuel.Value = saved?.Fuel ?? 1;
        race.Tires.Value = saved?.Tires ?? 1;
    }

    private RaceSettings Rules() => new(RaceEnd: int.Parse(Ui.Selected(race.End) ?? "1"),
        Minutes: race.Minutes.Value, AiStrength: race.Strength.Value, StartTime: timeMode.SelectedIndex > 0 ? -timeMode.SelectedIndex : null,
        Formation: int.Parse(Ui.Selected(race.Formation) ?? "3"), Flags: int.Parse(Ui.Selected(race.Flags) ?? "2"),
        Damage: race.Damage.Value, Failures: int.Parse(Ui.Selected(race.Failures) ?? "2"), Fuel: race.Fuel.Value, Tires: race.Tires.Value);

    private readonly Dictionary<(bool, string), OpenItem> catalogItems = [];
    private bool BundledEngine() => string.Equals(exe.Text, Path.Combine(AppContext.BaseDirectory, "rfpc", "rfpc.exe"), StringComparison.OrdinalIgnoreCase);
    private OpenItem? ContentItem(ComboBox box) => Ui.Selected(box) is { } key ? catalogItems.GetValueOrDefault((box == track, key)) : null;

    private PreviewSource PreviewFor(OpenItem item, bool layout)
    {
        string path = Path.GetFullPath(item.Id,root.Text);
        if (item.Mount.Length != 0)
        {
            string key = OpenRFactor.ContentKey(root.Text,item.Id,layout,item.Mount);
            path = Path.Combine(Install.Folder,"mounts", SafeFiles.Sha256(System.Text.Encoding.UTF8.GetBytes(key)), Path.GetFileName(path));
        }
        return new PreviewSource(layout ? Path.ChangeExtension(path,".scn") : path,layout,item.Team) {
            ArchivedImage = item.Preview == Path.GetFileName(item.Preview) && item.Preview.StartsWith("art-", StringComparison.Ordinal)
                ? Path.Combine(Install.Run, item.Preview) : null
        };
    }

    private System.Windows.Media.Imaging.BitmapSource? OpenPicture(OpenItem? item, bool layout, int width = 0)
    {
        if (item == null) return null;
        try
        {
            using var picture = PreviewFor(item,layout).Load(root.Text);
            return picture == null ? null : Pictures.From(picture,width);
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    private void BuildDriveCards(PageStack page, Forms.IWin32Window owner)
    {
        DriveCard Card(ComboBox box, bool layout)
        {
            var card = new DriveCard(layout ? "Track" : "Car", box, layout, !layout);
            void Refresh()
            {
                var item = ContentItem(box);
                card.ShowPreview(OpenPicture(item,layout), item == null ? "Read content to choose" :
                    layout ? "No track preview" : "No car preview", !layout && item != null && supportsParity);
            }
            if (!layout)
            {
                card.CaptureButton.Click += async (_, _) => await GeneratePreview();
                Changed += () => card.CaptureButton.IsEnabled = CanCapture;
            }
            box.SelectionChanged += (_, _) => Refresh();
            ShowPreviewChanged += () => { Refresh(); card.ShowRating(); };
            card.SearchText = key => catalogItems.TryGetValue((layout, key), out var item) ? item.Metadata + " " + item.Id : key;
            card.Rating.Rated += (_, _) => Try(() => {
                if (Ui.Selected(box) is { } key) Ratings.Set(key, layout, card.Rating.Value);
                card.ShowRating();
            });
            card.Browse.Click += (_, _) => Navigate?.Invoke(layout ? "Tracks" : "Cars");
            card.PreviewMenu.Click += (_, _) => Try(() => {
                if (Ui.Selected(box) is not { } key) return;
                var menu = new ContextMenu();
                var tags = new MenuItem { Header = "Edit tags…" };
                tags.Click += (_, _) => {
                    var value = ModernDialog.AskName(Window.GetWindow(page), "Content tags", "Tags", ContentTags.Personal(key), 240);
                    if (value != null) Try(() => ContentTags.Save(key, value));
                };
                menu.Items.Add(tags);
                if (ContentItem(box) is { } item)
                {
                    var import = new MenuItem { Header = "Choose preview…" };
                    import.Click += (_, _) => {
                        using var dialog = new Forms.OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.tga" };
                        if (dialog.ShowDialog(owner) == Forms.DialogResult.OK) Try(() => {
                            var source = PreviewFor(item,layout);
                            source.Import(root.Text, dialog.FileName);
                            Captured?.Invoke(source);
                            Refresh();
                        });
                    };
                    menu.Items.Add(import);
                    var source = PreviewFor(item,layout);
                    if (File.Exists(source.OverridePath(Install.Game)))
                    {
                        var reset = new MenuItem { Header = "Use installed preview" };
                        reset.Click += (_, _) => Try(() => {
                            File.Delete(source.OverridePath(Install.Game));
                            Captured?.Invoke(source);
                            Refresh();
                        });
                        menu.Items.Add(reset);
                    }
                    if (!layout && supportsParity)
                    {
                        var generate = new MenuItem { Header = "Generate showroom preview" };
                        generate.Click += async (_, _) => await GeneratePreview();
                        menu.Items.Add(generate);
                    }
                }
                menu.PlacementTarget = card.PreviewMenu; menu.IsOpen = true;
            });
            return card;
        }
        page.Add(new Columns(Card(car, false), Card(track, true), 760) { Margin = new Thickness(0,10,0,4) });
        page.Add(personalBest);
        foreach (var box in new[]{car,track,profile}) box.SelectionChanged+=(_,_)=>UpdatePersonalBest();
        mode.Visibility = Visibility.Collapsed;
        var modes = new StackPanel { Orientation = Orientation.Horizontal };
        modes.Children.Add(mode);
        foreach (var (index, label) in new[] { (1, "Practice"), (2, "Race"), (0, "Main menu") })
        {
            var button = new RadioButton { Content = Ui.Text(label), GroupName = "OpenSession" };
            button.SetResourceReference(FrameworkElement.StyleProperty, "Segment");
            button.Checked += (_, _) => mode.SelectedIndex = index;
            mode.SelectionChanged += (_, _) => button.IsChecked = mode.SelectedIndex == index;
            if (index != 0) button.SetBinding(UIElement.IsEnabledProperty, new System.Windows.Data.Binding("IsEnabled") { Source = mode });
            modes.Children.Add(button);
        }
        var session = new PageStack(); Add(session, "Session", modes); Add(session, "Time of day", time);
        series.SelectionChanged += (_, _) => series.ToolTip = (series.SelectedItem as OpenSeries)?.Item.Id;
        var seriesPanel = new PageStack(); Add(seriesPanel, "Series", series);
        timeMode.Items.Add("Fixed time");
        for (int i = 1; i <= 3; i++) timeMode.Items.Add(RaceSettings.TimeOfDay(-i));
        Add(seriesPanel, "Time mode", timeMode);
        var generate = Ui.Button("Generate missing car previews…", "OpenGenerateMissing");
        seriesPanel.Add(Ui.Row(generate));
        generate.Click += async (_, _) => await CapturePreviews();
        Changed += () => generate.IsEnabled = CanCapture;
        timeMode.SelectionChanged += (_, _) => time.ShowValue(timeMode.SelectedIndex == 0);
        time.ValueChanged += (_, _) => timeMode.SelectedIndex = 0;
        var presets = Ui.Combo("OpenDrivePresets");
        var save = Ui.Button("Save as…", "OpenSavePreset"); var remove = Ui.Button("Delete", "OpenDeletePreset");
        var savedPresets = new List<DrivePreset>();
        void Presets()
        {
            var updated = DrivePresets.Load();
            if (presets.Items.Count != 0 && savedPresets.SequenceEqual(updated)) return;
            savedPresets = updated;
            presets.Items.Clear();
            presets.Items.Add(savedPresets.Count == 0 ? "No presets yet" : "Choose a preset");
            foreach (var preset in savedPresets) presets.Items.Add(preset.Name);
            presets.SelectedIndex = 0;
            remove.IsEnabled = false;
        }
        Presets();
        presets.Loaded += (_, _) => Presets();
        presets.SelectionChanged += (_, _) => {
            remove.IsEnabled = presets.SelectedIndex > 0;
            if (!remove.IsEnabled) return;
            var preset = savedPresets[presets.SelectedIndex - 1];
            ApplyDrive(preset);
        };
        save.Click += (_, _) => Try(() => {
            if (ModernDialog.AskName(Window.GetWindow(page), "Save drive preset", "Name", "", DrivePreset.NameLimit) is not { Length: > 0 } name) return;
            name = name.Trim();
            if (DrivePresets.Load().Any(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) &&
                !ModernDialog.Confirm(Window.GetWindow(page), $"Replace the preset {name}?", "Save preset")) return;
            var preset = new DrivePreset(name, (series.SelectedItem as OpenSeries)?.Item.Id, Ui.Selected(car), Ui.Selected(track), Ui.Selected(mode),
                Rules() with { Opponents = Math.Min(60, opponents.Value), Laps = Math.Min(999, laps.Value),
                    StartTime = timeMode.SelectedIndex > 0 ? -timeMode.SelectedIndex : time.Value },
                weather.SelectedIndex, speed.Value, opponents.Value, laps.Value);
            DrivePresets.Save(DrivePresets.Replace(DrivePresets.Load(), preset)); Presets();
            presets.SelectedItem = preset.Name;
        });
        remove.Click += (_, _) => Try(() => {
            if (presets.SelectedIndex <= 0 || presets.SelectedItem is not string name ||
                !ModernDialog.Confirm(Window.GetWindow(page), $"Delete the preset {name}?", "Delete preset")) return;
            DrivePresets.Save(DrivePresets.Remove(DrivePresets.Load(), name));
            Presets();
        });
        presets.Width = 240;
        var presetRow = new WrapPanel();
        foreach (var control in new FrameworkElement[] { presets, save, remove })
        {
            control.Margin = new Thickness(0, 0, 6, 4);
            presetRow.Children.Add(control);
        }
        Add(session, "Preset", presetRow);
        page.Add(Ui.Card(new Columns(session, seriesPanel, 980, .52, 26), new Thickness(16,10,16,6)));
    }
}
