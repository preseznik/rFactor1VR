namespace RFactor1VR.Modern;

using System.Globalization;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

internal sealed partial class MultiplayerPage
{
    private readonly TextBlock previewSignal = Ui.TextLabel("").Named("ServerSignal"), previewName = Ui.TextLabel(""),
        previewInfo = Ui.Hint(""), previewTrack = Ui.TextLabel(""), previewLocation = Ui.Hint(""),
        previewFields = Ui.Hint(""), previewValues = Ui.TextLabel(""), contentState = Ui.Hint("").Named("EventContentState");
    private readonly System.Windows.Shapes.Path outline = new() {
        Stretch=Stretch.Uniform, Height=85, Width=128, StrokeThickness=2.4, StrokeLineJoin=PenLineJoin.Round
    };
    private readonly Border circuit = new();
    private (string? File,string? Archive) lastMap;

    private void BuildPreview()
    {
        previewName.FontSize = 20;
        previewName.FontWeight = previewSignal.FontWeight = FontWeights.SemiBold;
        sidePanel.Add(previewSignal);
        sidePanel.Add(previewName);
        sidePanel.Add(previewInfo);
        var track = new StackPanel { VerticalAlignment=VerticalAlignment.Center };
        var title = Ui.Text("TRACK");
        title.SetResourceReference(FrameworkElement.StyleProperty,"Overline");
        track.Children.Add(title);
        previewTrack.FontSize = 16;
        previewTrack.FontWeight = FontWeights.SemiBold;
        track.Children.Add(previewTrack);
        track.Children.Add(previewLocation);
        var map = new DockPanel();
        outline.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Ink");
        DockPanel.SetDock(outline,Dock.Right);
        map.Children.Add(outline);
        Ui.Shown(outline,false);
        map.Children.Add(track);
        circuit.Child = map;
        circuit.Padding = new Thickness(10);
        circuit.Margin = new Thickness(0,4,0,12);
        circuit.SetResourceReference(Border.BackgroundProperty,"Surface");
        sidePanel.Add(circuit);
        previewFields.FontSize = 14;
        previewValues.TextAlignment = TextAlignment.Right;
        previewValues.TextTrimming = TextTrimming.CharacterEllipsis;
        previewValues.TextWrapping = TextWrapping.NoWrap;
        previewFields.LineHeight = previewValues.LineHeight = 28;
        var facts = new DockPanel();
        facts.Children.Add(previewFields);
        facts.Children.Add(previewValues);
        sidePanel.Add(facts);
        sidePanel.Add(portHint);
        sidePanel.Add(lobbyHint);
        sidePanel.Add(contentState);
        joinPassword.Children.Add(Ui.Hint("Server password"));
        sidePanel.Add(joinPassword);
        Ui.Shown(contentState,false);
    }

    private void UpdatePreview()
    {
        var entry = BrowsingWhileHosting ? lanRooms.SelectedRow?.Tag as LanEntry : chosenRoom;
        var room = entry?.Room;
        var drive = hosting ? Selection : null;
        var round = Coop && seasons.SelectedItem is Championship { Complete:false } season ? CoopRound.Next(season) : null;
        var series = hosting ? round?.Series ?? drive!.Series : room?.Series+".rfm";
        var layout = hosting ? round?.Track ?? drive!.Track : room?.Track;
        var direct = !hosting && Ui.IsShown(directPanel);
        var locked = room?.Locked == true;
        Ui.Shown(joinPassword,!hosting && !BrowsingWhileHosting && (direct || locked));
        Ui.Shown(secretHint,hosting ? roomPassword.Password.Length > 0 : direct || locked);
        Ui.Shown(previewSignal,hosting || room != null);
        Ui.Shown(circuit,layout != null);
        Ui.Shown(previewFields,hosting || room != null);
        Ui.Shown(previewValues,hosting || room != null);
        if (!hosting && room == null)
        {
            previewName.Text = direct ? "Direct connection" : "Select a server";
            previewInfo.Text = direct ? "Enter the host’s address or choose a saved server." :
                "Choose a server to see its track, available cars and event files.";
            ShowMap(null,null);
            return;
        }

        string? aiw = null, archive = null;
        var seriesName = series == null ? "—" : openPages?.LobbySeries(series)?.ToString() ??
            (OpenSelected ? null : catalog()?.FindMod(series)?.Name) ?? Path.GetFileNameWithoutExtension(series);
        previewLocation.Text = "";
        previewTrack.Text = layout == null ? "Choose a track" : LanRoom.ContentId(layout);
        if (series != null && layout != null && !BrowsingWhileHosting)
        {
            if (openPages is { } open && open.LobbySeries(series) is { } group &&
                group.Tracks.FirstOrDefault(t => hosting ? t.Id == layout && t.Mount == (round?.Mount ?? open.LobbyLayout?.Mount)
                    : LanRoom.ContentId(t.Id) == layout) is { } track)
            {
                previewTrack.Text = track.ToString();
                if (EventRoot is { } root && ModArchiveInstaller.CheckRelativePath(track.Id,out _) is { } file)
                {
                    aiw = Path.ChangeExtension(Path.Combine(root,file),".aiw");
                    if (track.Archive.Length > 0) archive = track.Archive;
                }
            }
            else if (!OpenSelected && catalog() is { } db &&
                (hosting ? db.FindTrack(layout) : db.FindMod(series)?.Tracks.FirstOrDefault(t=>LanRoom.ContentId(t.ScnPath)==layout)) is { } local)
            {
                previewTrack.Text = ModCatalog.FirstNonEmpty(local.TrackName,local.EventName,local.SceneName);
                previewLocation.Text = local.Location;
                aiw = local.AiwPath;
            }
        }
        ShowMap(aiw,archive);

        if (hosting)
        {
            previewSignal.Text = "SERVER PREVIEW";
            previewSignal.SetResourceReference(TextBlock.ForegroundProperty,"Accent");
            previewName.Text = roomName.Text.Trim();
            previewInfo.Text = (publish.Checked ? "Internet and LAN" : "LAN only") +
                (roomPassword.Password.Length > 0 ? "   ·   Password required" : "   ·   Open access");
            var time = roomClock.Value;
            previewFields.Text = "Engine\nSeries\nEvent\nConditions\nGrid\nDownloads";
            var downloads = !share.Checked ? "Off" : transfer?.Offer != null ? "Available" : "On lobby open";
            previewValues.Text = $"{EngineLabel(OpenSelected)}\n{seriesName}\n{mode.SelectedItem}\n"+
                $"{time/60:00}:{time%60:00} · {roomWeather.SelectedItem}\n{seats.Value} slots · {roomRace.Opponents.Value} AI\n{downloads}";
            int port = gamePort.Value;
            portHint.Text = publish.Checked ? $"Forward these ports to this PC\nGame   ·   UDP {port}\nServer queries   ·   UDP {port-100}\n"+
                (share.Checked ? "Lobby and downloads" : "Lobby chat only") + $"   ·   TCP {port+1}" :
                "No port forwarding needed for LAN play.";
        }
        else
        {
            bool full = room!.Connected == room.Seats;
            previewSignal.Text = "● ● ● ● ●   " + (!room.Started ? "Waiting for host" : full ? "Server full" :
                CanLaunch ? "Ready to join" : "Server open");
            previewSignal.SetResourceReference(TextBlock.ForegroundProperty,!room.Started ? "Bad" : full ? "Muted" : "Good");
            previewName.Text = room.Name;
            previewInfo.Text = $"{(entry!.Native ? "Open-rFactor" : room.Mode)}   ·   {room.Drivers}";
            previewFields.Text = "Engine\nSeries\nWeather\nAccess";
            previewValues.Text = $"{EngineLabel(room.Vulkan)}\n{seriesName}\n{(entry.Native ? "—" : roomWeather.Items[room.Weather])}\n"+
                (locked ? "Password" : "Open");
        }
        previewValues.ToolTip = previewValues.Text;
    }

    private static string EngineLabel(bool vulkan) => vulkan ? "Vulkan · 64-bit" : "Direct3D 9 · 32-bit";

    // Only read catalog paths. Never turn a network track ID into a local file name.
    private async void ShowMap(string? file, string? archive)
    {
        if (lastMap == (file,archive)) return;
        lastMap = (file,archive);
        outline.Data = null;
        Ui.Shown(outline,false);
        if (file == null || EventRoot is not { } root) return;
        try
        {
            var route = await Task.Run(() => ReadMap(root,file,archive));
            if (lastMap != (file,archive)) return;
            outline.Data = route;
            Ui.Shown(outline,route != null);
        }
        catch (Exception e) when (ContentError(e) || e is NotSupportedException) { } // Map is optional.
    }

    internal static Geometry? ReadMap(string root, string file, string? archive)
    {
        if (!SafeFiles.IsInside(file,root) || SafeFiles.CrossesReparsePoint(file,root)) return null;
        const int limit = 16*1024*1024;
        if (archive == null) return File.Exists(file) ? Route(RfText.ReadText(file,limit)) : null;
        if (archive != Path.GetFileName(archive) || !archive.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)) return null;
        var zip = Path.Combine(root,"Mods",archive);
        if (SafeFiles.CrossesReparsePoint(zip,root)) return null;
        using var pack = ZipFile.OpenRead(zip);
        var relative = Path.GetRelativePath(root,file).Replace('\\','/');
        var entry = pack.Entries.FirstOrDefault(e=>e.FullName.Replace('\\','/').Equals(relative,StringComparison.OrdinalIgnoreCase));
        if (entry == null || entry.Length > limit) return null;
        using var stream = entry.Open();
        var bytes = new byte[entry.Length];
        stream.ReadExactly(bytes);
        return Route(RfText.Decode(bytes));
    }

    private static Geometry? Route(string text)
    {
        var points = new List<Point>();
        Point? current = null;
        foreach (var raw in RfText.Lines(text))
        {
            var line = raw.TrimStart();
            if (line.StartsWith("wp_pos",StringComparison.OrdinalIgnoreCase))
            {
                current = null;
                var parts = line.Split('(',',',')');
                if (parts.Length >= 4 && double.TryParse(parts[1],CultureInfo.InvariantCulture,out double x) &&
                    double.TryParse(parts[3],CultureInfo.InvariantCulture,out double z) && Math.Abs(x)<1e7 && Math.Abs(z)<1e7)
                    current = new Point(x,z);
            }
            else if (current != null && line.StartsWith("wp_branchID",StringComparison.OrdinalIgnoreCase))
            {
                var start = line.IndexOf('(');
                var end = line.IndexOf(')');
                if (start >= 0 && end > start && line.AsSpan(start+1,end-start-1).Trim().SequenceEqual("0"))
                    points.Add(current.Value);
                current = null;
            }
        }
        if (points.Count < 4) return null;
        var shape = new StreamGeometry();
        using (var ctx = shape.Open())
        {
            ctx.BeginFigure(points[0],false,true);
            for (int i=1;i<points.Count;i+=Math.Max(1,points.Count/400)) ctx.LineTo(points[i],true,true);
        }
        shape.Freeze();
        return shape;
    }
}
