namespace RFactor1VR.Modern;

using System.Windows;
using System.Windows.Controls;

internal sealed partial class MultiplayerPage
{
    private readonly ComboBox mode = Ui.Combo("MultiplayerEvent"), templates = Ui.Combo("SeasonTemplate"), seasons = Ui.Combo("CoopSeason");
    private readonly TextBox seasonName = new TextBox { Width = 250, MaxLength = Championship.NameLimit }.Named("CoopName");
    private readonly TextBlock nextRound = Ui.Hint(""), standings = Ui.TextLabel("");
    private readonly PageStack league = new();
    private readonly TextButton copyTable = Ui.Button("Copy standings", "CopyStandings");
    private CoopChampionship? playing;
    private bool Coop => hosting && mode.SelectedIndex == 2;
    private bool TrackDay => hosting && mode.SelectedIndex == 1;
    private string SeasonFile => Path.Combine(LauncherSettings.DataDirectory, OpenSelected ? "coop-vulkan.json" : "coop-d3d9.json");

    private void BuildModes()
    {
        hostPanel.Add(new Columns(Input("Event",mode),Input("AI opponents",roomRace.Opponents),600,.5,16));
        mode.ItemsSource = new[] { "Weekend", "Track day", "Co-op" };
        mode.SelectedIndex = 0;
        mode.SelectionChanged += (_, _) => ShowMultiplayer();
        hostPanel.Add(league);
        league.Add(Ui.Hint("Create a calendar on Championships, then copy it here. Co-op keeps its own results. Use unique driver names and keep the same names each round."));
        Field(league,"Calendar to copy",templates);
        var create = Ui.Button("Create co-op season","CreateCoop");
        Field(league,"New season name",Ui.Row(seasonName,create));
        Field(league,"Host championship",seasons);
        league.Add(nextRound);
        league.Add(standings);
        league.Add(Ui.Row(copyTable));
        create.Click += (_, _) => LobbyAction(() => {
            if (templates.SelectedItem is not Championship template)
                throw new IOException("Choose a championship with at least one round.");
            var season = CoopChampionship.Copy(template,seasonName.Text);
            if (!season.Valid) throw new IOException("Enter a co-op season name.");
            var existing = Championships.Load(SeasonFile);
            if (Championships.Find(existing,season.Name) != null) throw new IOException("That season name is already in use.");
            Championships.Save(existing.Append(season),SeasonFile);
            seasonName.Clear();
            LoadSeasons(season.Name);
        });
        seasons.SelectionChanged += (_, _) => ShowRound();
        copyTable.Click += (_, _) => {
            if (seasons.SelectedItem is not Championship season) return;
            try { Clipboard.SetText(CoopChampionship.Table(season)); roomInfo.Text = "Standings copied for the other drivers."; }
            catch (System.Runtime.InteropServices.ExternalException) { roomInfo.Text = "The clipboard is busy. Try again."; }
        };
    }

    private void LoadSeasons() => LoadSeasons((seasons.SelectedItem as Championship)?.Name);
    private void LoadSeasons(string? selected)
    {
        Ui.Shown(league,Coop);
        WeekendChanged();
        foreach (FrameworkElement editor in new FrameworkElement[] {roomRace.End,roomRace.Laps,roomRace.Minutes,roomRace.Formation})
            Ui.Shown((UIElement)editor.Parent,!TrackDay);
        if (!Coop) return;
        var source = openPages?.SeasonsPath() ?? Championships.PathFor;
        templates.ItemsSource = Championships.Load(source).Where(c => c.Rounds.Count > 0 && c.Mod != DriveContent.QuickDrive).ToList();
        templates.SelectedIndex = templates.Items.Count > 0 ? 0 : -1;
        var saved = Championships.Load(SeasonFile);
        seasons.ItemsSource = saved;
        seasons.SelectedItem = Championships.Find(saved,selected) ?? saved.FirstOrDefault();
        ShowRound();
    }

    private void ShowRound()
    {
        UpdatePreview();
        copyTable.IsEnabled = false;
        standings.Text = "";
        nextRound.Text = "Copy a calendar to get started.";
        if (seasons.SelectedItem is not Championship season) return;
        copyTable.IsEnabled = season.Raced > 0;
        standings.Text = CoopChampionship.Table(season);
        if (season.Complete) { nextRound.Text = "Championship complete."; return; }
        var stage = CoopRound.Next(season);
        nextRound.Text = $"Round {stage.Index+1} of {stage.Total} · {LanRoom.ContentId(stage.Series)} · {LanRoom.ContentId(stage.Track)}";
        var settings = season.Rounds[stage.Index].OpenSettings;
        FillWeekend(settings?.Rules ?? season.Race ?? new());
        if (settings != null)
        {
            roomClock.Value = settings.Minutes;
            roomWeather.SelectedIndex = settings.Weather;
            roomScale.Value = settings.Scale;
            roomRace.Opponents.Value = Math.Min(32,settings.Opponents);
            roomRace.Laps.Value = Math.Min(999,settings.Laps);
        }
    }

    private Multiplayer PrepareRound(Multiplayer lobby)
    {
        if (seasons.SelectedItem is not Championship season)
            throw new IOException("Create or choose a co-op championship first.");
        var stage = CoopRound.Next(season);
        if (openPages is { } open) open.RoundLayout(stage);
        else if (catalog() is not { } library ||
            !library.Tracks(stage.Series,stage.Car).Any(t => t.Path.Equals(stage.Track,StringComparison.OrdinalIgnoreCase)) ||
            !library.Cars(stage.Series).Any(c => c.Path.Equals(stage.Car,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Install the co-op series, car and track before hosting.");
        return lobby with { Round = stage };
    }

    private void BeginRound(Multiplayer lobby)
    {
        playing = null;
        if (lobby.Round is not { } stage || seasons.SelectedItem is not Championship season) return;
        var folder = openPages?.Install.DataPath("LogDir",@"UserData\LOG","Results") ??
            ResultsArchive.GameFolder(game() ?? throw new IOException("Choose a game installation."));
        var name = openPages?.RoundLayout(stage) ?? catalog()?.ResultsTrack(stage.Track);
        if (string.IsNullOrEmpty(name)) throw new IOException("The round's result layout could not be identified.");
        playing = new(SeasonFile,folder,season,lobby.Room,name,OpenSelected);
    }

    internal void FinishSession()
    {
        var completed = playing;
        playing = null;
        SetSession(false);
        if (lan?.Host is { } host && board != null)
        {
            // The game and its dedicated server belong to one attempt. The room,
            // password, TLS listener and prepared ZIP belong to the lobby.
            missedQueries = 0;
            ShowChat(board.Server(false,null,Environment.TickCount64,ended:true));
            var waiting = host with { Started=false, Connected=null, Offer=null };
            lan.Host = waiting;
            if (publicRoom != null)
            {
                publicRoom = waiting;
                PublishLobby(waiting,lan.Ready+1);
            }
            Signal(false);
            chatInfo.Text = "Lobby open. Choose Host to try again or Close lobby to stop sharing.";
            ActionChanged?.Invoke(MultiplayerAction);
            if (completed != null) LobbyAction(() => {
                var previous = (seasons.SelectedItem as Championship)?.NextRound;
                var result = completed.Finish();
                LoadSeasons();
                // A scored round's ZIP and layout cannot be reused for the next round.
                if ((seasons.SelectedItem as Championship)?.NextRound != previous) EndLobby();
                roomInfo.Text = result;
            });
            return;
        }

        if (chatting == null)
        {
            playerName.IsEnabled = publish.IsEnabled = true;
            SelectRoom(null);
            roomAddress.Clear();
        }
        else Signal(live);
        roomInfo.Text = "Session ended.";
        if (searched) RefreshBrowser();
    }
}
