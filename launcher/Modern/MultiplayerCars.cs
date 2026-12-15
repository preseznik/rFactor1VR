namespace RFactor1VR.Modern;

using System.Windows;
using System.Windows.Controls;

internal sealed partial class MultiplayerPage
{
    private readonly Action rescan;
    private readonly PageStack carPanel = new();
    private readonly Tick mixed = Ui.Check("MixedClasses","Mixed classes");
    private readonly ComboBox extraClass = Ui.Combo("ExtraClass");
    private readonly TextBlock classInfo = Ui.Hint("");
    private readonly TextBox allowed = new TextBox { IsReadOnly=true, Height=96, VerticalScrollBarVisibility=ScrollBarVisibility.Auto }.Named("AllowedCars");
    private readonly HashSet<string> extras = new(StringComparer.OrdinalIgnoreCase);
    private string? gridKey;
    private readonly ComboBox joinCar = Ui.Combo("AssignedCar");
    private readonly PageStack assignment = new();
    private readonly TextBlock carWarning = Ui.Hint("").Named("MultiplayerCarWarning");
    private int warningRevision;

    private async void CheckSelectedCar()
    {
        int revision = ++warningRevision;
        Ui.Shown(carWarning,false);
        if (EventRoot is not { } root) return;
        var item = hosting ? openPages?.LobbyVehicle : joinCar.SelectedItem as OpenItem;
        var id = hosting ? Selection.Car : item?.Id;
        if (string.IsNullOrEmpty(id)) return;
        var label = hosting ? Selection.CarName : item!.ToString();
        string? warning = item?.Issue;
        string? alternative = null;
        if (string.IsNullOrEmpty(warning) && item?.Mount is not { Length: >0 })
        {
            var db = OpenSelected ? null : catalog();
            var path = OpenSelected ? Path.Combine(root,id) : db?.FindCar(id)?.Path;
            if (path == null) return;
            var series = hosting ? Selection.Series : chosenRoom?.Room.Series+".rfm";
            var mod = series == null ? null : db?.FindMod(series);
            var vehicles = mod?.VehiclesDir ?? Path.Combine(root,"GameData","Vehicles");
            warning = await Task.Run(() => CarDependencies.SeriesWarning(root,mod) ?? CarDependencies.Warning(vehicles,path));
            if (warning != null && revision == warningRevision && db != null)
            {
                var layout = hosting ? LanRoom.ContentId(Selection.Track ?? "") : chosenRoom?.Room.Track;
                foreach (var other in db.Mods)
                {
                    if (db.FindMod(other.File) is not { } candidate || candidate.VehiclesDir.Equals(vehicles,StringComparison.OrdinalIgnoreCase) ||
                        !candidate.Cars.Any(c=>c.Path==path) || !candidate.Tracks.Any(t=>LanRoom.ContentId(t.ScnPath)==layout)) continue;
                    if (await Task.Run(() => CarDependencies.SeriesWarning(root,candidate) ??
                        CarDependencies.Warning(candidate.VehiclesDir,path)) != null) continue;
                    alternative = other.Label;
                    break;
                }
            }
        }
        if (revision != warningRevision) return;
        if (!hosting && joinedSetup is { } setup && readyButton.IsEnabled)
            ShowEventContent(setup,null,warning);
        if (string.IsNullOrWhiteSpace(warning)) return;
        var advice = alternative == null
            ? hosting ? "Check the host’s mod installation before sharing." : "Download the updated event or check the mod version with the host."
            : hosting ? $"Try hosting with the {alternative} series." : $"Ask the host to try the {alternative} series.";
        carWarning.Text = $"{label} · {warning} {advice}".TrimEnd();
        Ui.Shown(carWarning,true);
    }

    private void OfferCars(LanEntry? entry)
    {
        var restricted = entry?.Room.CarFilter != null;
        Ui.Shown(assignment,restricted);
        Ui.Shown(joinWithCar,!hosting && OpenSelected && !restricted);
        if (entry?.Room is not { CarFilter: { } classes } room) { joinCar.ItemsSource = null; return; }
        var selected = (joinCar.SelectedItem as OpenItem)?.Id;
        var preferred = OpenSelected ? Selection.Car : catalog()?.FindCar(Selection.Car ?? "")?.Path;
        var cars = Eligible(room.Series+".rfm",classes).OrderBy(c=>c.ToString(),StringComparer.OrdinalIgnoreCase).ToArray();
        joinCar.ItemsSource = cars;
        joinCar.SelectedItem = cars.FirstOrDefault(c=>c.Id == selected) ??
            cars.FirstOrDefault(c=>c.Id.Equals(preferred,StringComparison.OrdinalIgnoreCase)) ?? cars.FirstOrDefault();
    }

    private NetworkCar Assignment(LanRoom room)
    {
        var series = room.Series+".rfm";
        if (joinCar.SelectedItem is not OpenItem car || !Eligible(series,room.CarFilter!).Any(c=>c.Id==car.Id))
            throw new IOException("No eligible car selected. Install the event content before joining.");
        if (openPages is { } open && open.LobbySeries(series) is { } group &&
            group.Tracks.FirstOrDefault(t=>LanRoom.ContentId(t.Id)==room.Track) is { } layout)
            return new(group.Item.Id,car.Id,layout.Id);
        if (!OpenSelected && catalog()?.FindMod(series) is { } mod &&
            mod.Tracks.FirstOrDefault(t=>LanRoom.ContentId(t.ScnPath)==room.Track) is { } track)
            return new(mod.FileName,car.Id,track.ScnPath);
        throw new IOException("The event layout is no longer installed.");
    }

    private string Filter(string primary) => "|" + primary + (mixed.Checked ?
        string.Concat(extras.Order(StringComparer.OrdinalIgnoreCase).Select(c => "|" + c)) : "");

    private void BuildCars()
    {
        hostPanel.Add(carPanel);
        var add = Ui.Button("Add class","AddClass");
        var reset = Ui.Button("Clear extras","ClearClasses");
        var edit = Ui.Row(extraClass, add, reset);
        extraClass.Width = 255;
        var view = Link("View allowed cars","ViewAllowedCars");
        view.Click += (_,_) => {
            Ui.Shown(allowed,!Ui.IsShown(allowed));
            view.Text = Ui.IsShown(allowed) ? "Hide allowed cars" : "View allowed cars";
        };
        classInfo.VerticalAlignment = VerticalAlignment.Center;
        var classes = Ui.Row(mixed,classInfo,view);
        classes.SizeChanged += (_,e) => classInfo.MaxWidth = Math.Max(170,e.NewSize.Width - 310);
        carPanel.Add(classes);
        carPanel.Add(edit);
        Ui.Shown(edit,false);
        carPanel.Add(allowed);
        Ui.Shown(allowed,false);
        mixed.CheckedChanged += (_,_) => { Ui.Shown(edit,mixed.Checked); ShowCars(); };
        add.Click += (_,_) => {
            if (extraClass.SelectedItem is Option option)
            {
                extras.Add(option.Value);
                ShowCars();
            }
        };
        reset.Click += (_,_) => { extras.Clear(); ShowCars(); };
    }

    private string? EventRoot => openPages is { } open ? open.Install.Game : game();

    // Vulkan's catalog includes mounted paths that the Direct3D catalog cannot see.
    private IEnumerable<OpenItem> GridCars(string series)
    {
        if (openPages is { } open)
            return (open.LobbySeries(series)?.Cars ?? []).Where(c => RfFilter.Drivable(c.Classes));
        return (catalog()?.FindMod(series)?.Cars ?? []).Where(c => c.Drivable)
            .Select(c => new OpenItem(c.Path,c.Description,Team:c.Team,Classes:c.Classes));
    }

    private string? SelectedClass(string? series, string? file)
    {
        if (series == null || file == null) return null;
        var path = OpenSelected ? file : catalog()?.FindCar(file)?.Path;
        var car = GridCars(series).FirstOrDefault(c => c.Id.Equals(path,StringComparison.OrdinalIgnoreCase));
        return car == null ? null : Multiplayer.PrimaryClass(car.Classes);
    }

    private IEnumerable<OpenItem> Eligible(string series, string classes)
    {
        var filter = RfFilter.Compile(classes);
        return GridCars(series).Where(c => filter.Matches(RfFilter.Words(c.Classes)));
    }

    private void UpdateCars(bool keepExtras = false)
    {
        Ui.Shown(carPanel,!Coop);
        if (Coop) return;
        var drive = Selection;
        var key = $"{OpenSelected}|{EventRoot}|{drive.Series}|{drive.Car}";
        if (gridKey != key && !keepExtras)
        {
            extras.Clear();
            mixed.Checked = false;
        }
        gridKey = key;
        var primary = SelectedClass(drive.Series,drive.Car);
        var groups = GridCars(drive.Series ?? "").GroupBy(c => Multiplayer.PrimaryClass(c.Classes),StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Key != null && !string.Equals(g.Key,primary,StringComparison.OrdinalIgnoreCase))
            .OrderBy(g => g.Key,StringComparer.OrdinalIgnoreCase)
            .Select(g => new Option(g.Key!, $"{g.Key} · {g.First()}")).ToArray();
        extras.IntersectWith(groups.Select(g => g.Value));
        extraClass.ItemsSource = groups;
        extraClass.SelectedIndex = groups.Length > 0 ? 0 : -1;
        mixed.IsEnabled = groups.Length > 0;
        ShowCars();
    }

    private void ShowCars()
    {
        var drive = Selection;
        if (drive.Series == null || SelectedClass(drive.Series,drive.Car) is not { } primary)
        {
            classInfo.Text = "Choose an installed series and a car with a class on Quick drive.";
            allowed.Clear();
            return;
        }
        var filter = Filter(primary);
        var names = Eligible(drive.Series,filter).Select(c => string.Join("  ·  ",
                new[] { OpenSelected ? Path.GetFileNameWithoutExtension(c.Id) : null, c.ToString(), c.Team }
                    .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase)))
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        classInfo.Text = $"{filter[1..].Replace("|",", ")}  ·  {names.Length} cars";
        classInfo.ToolTip = "Drivers choose a vehicle within the permitted classes.";
        allowed.Text = string.Join(Environment.NewLine,names);
    }
}
