namespace RFactor1VR.Modern;

using System.Windows.Controls;

internal sealed partial class OpenRFactorPages
{
    private readonly ShortcutBox recenter = new ShortcutBox { Width = 220 }.Named("OpenRecenterShortcut");

    private void AddPlacement(PageStack page)
    {
        page.Add(new SectionHeading("Seat and HUD for this mod"));
        var scope = Ui.Combo("OpenPresetScope");
        scope.ItemsSource = new[] { "Series", "This car" };
        scope.SelectedIndex = 0;
        var display = Ui.Combo("OpenPresetDisplay");
        display.ItemsSource = new[] { "VR", "Desktop" };
        display.SelectedIndex = 0;
        var fields = new PageStack();
        page.Add(fields);
        Add(fields, "Display", display);
        Add(fields, "Applies to", scope);
        NumberBox Field(string label, string name, int min, int max)
        {
            var box = Ui.Number("Open" + name, min, max);
            Add(fields, label + " (cm)", box);
            return box;
        }
        NumberBox[] boxes = [
            Field("Seat right", "SeatRight", -50, 50), Field("Seat up", "SeatUp", -50, 50),
            Field("Seat forward", "SeatForward", -50, 50), Field("HUD right", "HudRight", -100, 100),
            Field("HUD below eye level", "HudDrop", -100, 100), Field("HUD distance", "PositionDistance", 40, 400),
            Field("HUD width", "PositionWidth", 20, 400)
        ];
        var mirrors = Ui.Combo("OpenPresetMirrors");
        mirrors.Items.Add("Same as above");
        foreach (var choice in vrMirrors.Items) mirrors.Items.Add(choice);
        Add(fields, "Mirrors", mirrors);
        var save = Ui.Button("Save placement", "OpenSavePlacement");
        var reset = Ui.Button("Reset placement", "OpenResetPlacement");
        fields.Add(Ui.Row(save, reset));
        page.Add(Ui.Hint("Save placement updates Seat & HUD and mirrors for this display. Car settings take precedence over series settings. Reset restores inherited values."));
        string? path = null, mirrorPath = null;
        void Load()
        {
            fields.IsEnabled = false;
            path = null;
            if (!valid || !supportsHud || series.SelectedItem is not OpenSeries group || ContentItem(car) is not { } vehicle) return;
            Try(() => {
                bool vr = display.SelectedIndex == 0;
                var preset = ModPresets.Resolve(ModPresets.Load(), group.Item.Id,
                    OpenRFactor.ContentKey(Install.Game, vehicle.Id, false));
                int[] values = [preset.SeatRight ?? 0, preset.SeatUp ?? 0, preset.SeatForward ?? 0, preset.HudRight ?? 0,
                    preset.HudDrop ?? (vr ? -hudHeight.Value : 8), preset.HudDistance ?? (vr ? hudDistance.Value : 130),
                    preset.HudWidth ?? (vr ? hudWidth.Value : 160)];
                for (int i = 0; i <= scope.SelectedIndex; i++)
                {
                    path = Path.Combine(Install.Run, OpenRFactor.PositionFile(group.Item.Id, i == 0 ? null : vehicle.Id, vr));
                    if (!File.Exists(path)) continue;
                    var parts = File.ReadAllText(path).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length != 8 || parts[0] != "RF1POS1") throw new IOException("Unrecognized seat placement.");
                    for (int j = 0; j < boxes.Length; j++)
                        if (!int.TryParse(parts[j + 1], out values[j]) || values[j] < boxes[j].Minimum || values[j] > boxes[j].Maximum)
                            throw new IOException("Invalid seat placement.");
                }
                for (int i = 0; i < boxes.Length; i++) boxes[i].Value = values[i];
                var carId = scope.SelectedIndex == 0 ? null : vehicle.Id;
                mirrorPath = Install.MirrorPath(group.Item.Id, carId, vr);
                mirrors.SelectedIndex = (Install.MirrorOverride(group.Item.Id, carId, vr) ?? -2) + 2;
                reset.IsEnabled = File.Exists(path) || File.Exists(mirrorPath);
                fields.IsEnabled = true;
            });
        }
        scope.SelectionChanged += (_, _) => Load();
        display.SelectionChanged += (_, _) => Load();
        save.Click += (_, _) => Try(() => {
            if (Busy || path == null || mirrorPath == null) return;
            Directory.CreateDirectory(Install.Run);
            SafeFiles.WriteAtomically(path, "RF1POS1 " + string.Join(" ", boxes.Select(box => box.Value)) + "\n");
            if (mirrors.SelectedIndex <= 0) File.Delete(mirrorPath);
            else SafeFiles.WriteAtomically(mirrorPath, (mirrors.SelectedIndex - 2).ToString(System.Globalization.CultureInfo.InvariantCulture));
            reset.IsEnabled = true;
            Report("Seat, HUD and mirrors saved.");
        });
        reset.Click += (_, _) => Try(() => {
            if (Busy || path == null || mirrorPath == null) return;
            File.Delete(path);
            File.Delete(mirrorPath);
            Load();
        });
        refreshLibrary["VR"] = Load;
        CatalogChanged += () => { if (fields.IsLoaded) Load(); };
        fields.Loaded += (_, _) => Load();
    }
}
