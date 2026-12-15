namespace RFactor1VR.Modern;

using System.Windows;
using System.Windows.Controls;

internal sealed partial class MultiplayerPage
{
    private readonly TextButton change = Ui.Button("Choose car and track…", "LobbyDrive");
    private readonly TextButton editWaiting = Ui.Button("Change car and track…", "LobbyEdit");
    private readonly StackPanel setupEditor = new(), waitingEditor = new();
    private readonly PageStack picker = new();
    private readonly ComboBox pickSeries = Ui.Combo("LobbySeries"), pickCar = Ui.Combo("LobbyCar"), pickTrack = Ui.Combo("LobbyTrack");
    private readonly TextBlock pickInfo = Ui.Hint("");
    private readonly Tick pickShare = Ui.Check("LobbyShare","Offer the updated event for download");
    private readonly TextButton applyEvent = Ui.Button("Apply selection","LobbyApply");
    private bool fillingPicker;

    private void BuildPicker(PageStack top, Action<string,string,string> setDrive)
    {
        top.Add(setupEditor);
        setupEditor.Children.Add(picker);
        var body = new PageStack();
        picker.Add(Ui.Card(body));
        Ui.Shown(picker,false);
        Field(body,"Series",pickSeries);
        Field(body,"Car",pickCar);
        Field(body,"Track layout",pickTrack);
        body.Add(pickShare);
        body.Add(pickInfo);
        var cancel = Ui.Button("Cancel","LobbyCancel");
        body.Add(Ui.Row(applyEvent,cancel));
        change.Click += (_,_) => LobbyAction(Edit);
        editWaiting.Click += (_,_) => LobbyAction(Edit);
        void Edit()
        {
            if (InSession || packing != null || Coop) return;
            var options = openPages is { } open
                ? open.LobbySeriesList.Select(s => new Option(s.Item.Id,s.ToString()))
                : catalog()?.Mods.Where(m=>m.File != DriveContent.QuickDrive).Select(m=>new Option(m.File,m.Label)) ?? [];
            pickSeries.ItemsSource = options.ToArray();
            if (pickSeries.Items.Count == 0) { roomInfo.Text = "Read content on Quick drive to find installed series."; return; }
            pickShare.Checked = share.Checked;
            Ui.Shown(pickShare,board != null);
            applyEvent.Text = board == null ? "Apply to Quick drive" : "Update lobby and Quick drive";
            if (!Ui.SelectValue(pickSeries,Selection.Series ?? "")) pickSeries.SelectedIndex = 0;
            var container = board == null ? setupEditor : waitingEditor;
            if (picker.Parent != container)
            {
                ((Panel)picker.Parent).Children.Remove(picker);
                container.Children.Add(picker);
            }
            Ui.Shown(picker,true);
            ActionChanged?.Invoke(MultiplayerAction);
            picker.Dispatcher.InvokeAsync(() => {
                if (Ui.IsShown(picker)) picker.BringIntoView();
            },System.Windows.Threading.DispatcherPriority.Loaded);
        }
        pickSeries.SelectionChanged += (_,_) => { if (!fillingPicker) LobbyAction(() => FillPicker()); };
        pickCar.SelectionChanged += (_,_) => { if (!fillingPicker) LobbyAction(PickCar); };
        pickTrack.SelectionChanged += (_,_) => DescribePick();
        applyEvent.Click += async (_,_) => await ApplyPick(setDrive);
        cancel.Click += (_,_) => {
            Ui.Shown(picker,false);
            ActionChanged?.Invoke(MultiplayerAction);
        };
    }

    private void PickCar()
    {
        if (Ui.Selected(pickSeries) is { } series && pickCar.SelectedItem is OpenItem car && pickTrack.SelectedItem is OpenItem track)
        {
            var target = openPages is { } open ? open.SeriesForCar(series,car,track)?.Item.Id :
                catalog()?.SeriesForCar(series,car.Id,track.Id);
            if (target != null) { FillPicker(target,car,track); return; }
        }
        DescribePick();
    }

    private void FillPicker(string? target = null, OpenItem? car = null, OpenItem? track = null)
    {
        fillingPicker = true;
        try
        {
            if (target != null) Ui.SelectValue(pickSeries,target);
            FillPickerItems(car,track);
        }
        finally { fillingPicker = false; }
    }

    private void FillPickerItems(OpenItem? car, OpenItem? track)
    {
        if (Ui.Selected(pickSeries) is not { } series) return;
        var current = Selection;
        void Fill(ComboBox box, IEnumerable<OpenItem> source, string? id, string? mount)
        {
            var items = source.OrderBy(i=>i.ToString(),StringComparer.CurrentCultureIgnoreCase).ToArray();
            box.ItemsSource = items;
            box.SelectedItem = items.FirstOrDefault(i => i.Id.Equals(id,StringComparison.OrdinalIgnoreCase) &&
                (mount == null || i.Mount == mount)) ?? items.FirstOrDefault();
        }
        if (openPages is { } open && open.LobbySeries(series) is { } group)
        {
            Fill(pickCar,GridCars(series),car?.Id ?? current.Car,car?.Mount ?? open.LobbyVehicle?.Mount);
            Fill(pickTrack,group.Tracks,track?.Id ?? current.Track,track?.Mount ?? open.LobbyLayout?.Mount);
        }
        else if (catalog() is { } db)
        {
            Fill(pickCar,db.Cars(series).Where(c => db.FindCar(c.Path)?.Drivable == true)
                .Select(c=>new OpenItem(c.Path,c.Label,Classes:db.CarClasses(c.Path) ?? "")),car?.Id ?? current.Car,null);
            Fill(pickTrack,db.Tracks(series,null).Select(t=>new OpenItem(t.Path,t.Label)),track?.Id ?? current.Track,null);
        }
        DescribePick();
    }

    private string? PickFilter()
    {
        if (pickCar.SelectedItem is not OpenItem car || Multiplayer.PrimaryClass(car.Classes) is not { } primary) return null;
        var keep = mixed.Checked && Ui.Selected(pickSeries) == Selection.Series;
        return "|" + primary + (keep ? string.Concat(extras.Where(c=>!c.Equals(primary,StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).Select(c=>"|"+c)) : "");
    }

    private void DescribePick()
    {
        var filter = PickFilter();
        applyEvent.IsEnabled = pickTrack.SelectedItem != null && Multiplayer.ValidFilter(filter);
        pickInfo.Text = !applyEvent.IsEnabled ? "Choose a series with a playable car class and track." :
            $"Classes  ·  {filter![1..].Replace("|",", ")}" +
            (board == null ? "    ·    Quick drive will use this selection too." :
             "    ·    Drivers will see the new event and need to mark themselves ready again.");
    }

    private LobbySetup EventDetails(LanRoom ad, string car, EventOffer? offer)
    {
        var current = Selection;
        return new(0,ad.Series,LanRoom.ContentId(car),ad.Track,ad.CarFilter!,offer,
            Coop ? null : LobbySetup.Label(current.CarName),Coop ? null : LobbySetup.Label(current.TrackName));
    }

    private async Task ApplyPick(Action<string,string,string> setDrive)
    {
        if (InSession || packing != null || Coop || !Ui.IsShown(picker) || Ui.Selected(pickSeries) is not { } series ||
            pickCar.SelectedItem is not OpenItem vehicle || pickTrack.SelectedItem is not OpenItem track || PickFilter() is not { } filter) return;
        using var request = new CancellationTokenSource();
        packing = request;
        string? zip = null;
        picker.IsEnabled = false;
        try
        {
            var current = Selection;
            var host = lan?.Host;
            var service = transfer;
            var sameSeries = current.Series == series;
            var sharing = pickShare.Checked;
            if (sameSeries && current.Car == vehicle.Id && current.Track == track.Id &&
                (openPages == null || openPages.LobbyLayout?.Mount == track.Mount && openPages.LobbyVehicle?.Mount == vehicle.Mount) &&
                (host == null || share.Checked == sharing))
            { Ui.Shown(picker,false); return; }

            LanRoom? next = null;
            EventTransfer.Prepared? prepared = null;
            if (host != null && service != null)
            {
                if (!OpenSelected && game() is { } root && catalog()?.FindTrack(track.Id) is { } selected)
                    EventPack.CheckTerrain(root,selected);
                next = host with { Series=LanRoom.ContentId(series), Track=LanRoom.ContentId(track.Id), CarFilter=filter };
                if (!next.Valid || !EventDetails(next,vehicle.Id,null).Valid) throw new IOException("Check the series, class and layout names.");
                if (sharing)
                {
                    pickInfo.Text = "Preparing the new event. The current lobby stays open…";
                    zip = await BuildZip(series,track.Id,track.Mount,next,request.Token);
                    if (zip == null) { pickInfo.Text = "Sharing cancelled. The current event is unchanged."; return; }
                    prepared = await Task.Run(() => service.Prepare(zip),request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    if (host != lan?.Host || service != transfer || current != Selection) throw new IOException("Event changed. Confirm again.");
                }
            }

            if (openPages is { } open) open.SetLobbyDrive(series,vehicle,track);
            else setDrive(series,vehicle.Id,track.Id);
            if (hosting) UpdateCars(keepExtras:sameSeries);
            if (next != null && service != null)
            {
                service.Replace(prepared,roomPassword.Password);
                zip = null;
                share.Checked = sharing;
                board!.SetEvent(EventDetails(next,vehicle.Id,prepared?.Offer));
                lan!.UpdateEvent(next);
                if (publicRoom != null) { publicRoom=next; PublishLobby(next,1); }
                ShowChat(board.HostView(false));
                chatInfo.Text = "Event updated. Waiting for drivers to confirm readiness.";
                Trace("Lobby event changed · sharing=" + sharing);
            }
            Ui.Shown(picker,false);
            ShowSelection();
            if (chosenRoom != null) OfferCars(chosenRoom);
            if (next != null) FocusLobby();
        }
        catch (Exception e) when (ContentError(e))
        {
            if (!request.IsCancellationRequested) pickInfo.Text = e.Message;
        }
        finally
        {
            if (zip != null) DeleteZip(zip);
            packing = null;
            picker.IsEnabled = true;
            ActionChanged?.Invoke(MultiplayerAction);
        }
    }
}
