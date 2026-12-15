namespace RFactor1VR.Modern;

using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

internal sealed partial class MultiplayerPage
{
    private readonly DockPanel waitingPanel = new(), chatPanel = new();
    private readonly TextBlock lightsText = Ui.TextLabel("").Named("LobbySignal"), chatInfo = Ui.Hint(""), networkInfo = Ui.Hint("");
    private readonly TextButton enter = Ui.Button("Join lobby","JoinLobby"), send = Ui.Button("Send","LobbySend");
    private readonly TextBox roster = ChatArea("LobbyPlayers"), history = ChatArea("LobbyHistory");
    private readonly TextBox message = new TextBox { MaxLength=160, MinHeight=32 }.Named("LobbyMessage");
    private readonly List<Ellipse> lights = [];
    private LobbyBoard? board;
    private CancellationTokenSource? chatting;
    private bool inChat, live;
    private LobbyPoll? outgoing;
    private LobbySetup? joinedSetup;
    private IPEndPoint? lobbyPeer;
    private object? checkedCatalog;
    private readonly TextBlock eventInfo = Ui.Hint("").Named("LobbyEvent");
    private readonly TextButton lobbyDownload = Ui.Button("Download event content…","LobbyDownload");
    private static TextBox ChatArea(string name) => new TextBox {
        Height=105, IsReadOnly=true, TextWrapping=TextWrapping.Wrap, VerticalContentAlignment=VerticalAlignment.Top,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto
    }.Named(name);

    private void BuildWaitingPanel()
    {
        var lobby = new DockPanel();
        waitingPanel.Children.Add(Ui.Card(lobby).Named("LobbyCard"));
        var body = new PageStack();
        var header = new ColumnScroll(body);
        DockPanel.SetDock(header,Dock.Top);
        lobby.Children.Add(header);
        // Keep the message box reachable when the event editor is open in a short window.
        lobby.SizeChanged += (_,e) => header.MaxHeight = DockPanel.GetDock(waitingPanel) == Dock.Right
            ? Math.Max(90,e.NewSize.Height - 180) : double.PositiveInfinity;
        var row = Ui.Row();
        for (int i=0; i<5; ++i)
        {
            var lamp = new Ellipse { Width=20, Height=20, Margin=new Thickness(0,0,6,0) };
            lights.Add(lamp);
            row.Children.Add(lamp);
        }
        lightsText.FontWeight = FontWeights.SemiBold;
        lightsText.VerticalAlignment = VerticalAlignment.Center;
        lightsText.Margin = new Thickness(10,0,16,0);
        row.Children.Add(lightsText);
        row.Children.Add(enter);
        readyButton.Margin = new Thickness(8,0,0,0);
        row.Children.Add(readyButton);
        row.Children.Add(editWaiting);
        body.Add(row);
        body.Add(eventInfo);
        body.Add(waitingEditor);
        body.Add(lobbyDownload);
        Ui.Shown(eventInfo,false);
        Ui.Shown(lobbyDownload,false);
        lobbyDownload.Click += async (_,_) => await DownloadEvent(waiting:true);
        static DockPanel ChatColumn(string title,TextBox text)
        {
            var column = new DockPanel();
            var label = Ui.TextLabel(title);
            DockPanel.SetDock(label,Dock.Top);
            column.Children.Add(label);
            column.Children.Add(text);
            return column;
        }
        DockPanel.SetDock(networkInfo,Dock.Bottom);
        DockPanel.SetDock(chatInfo,Dock.Bottom);
        lobby.Children.Add(networkInfo);
        lobby.Children.Add(chatInfo);
        lobby.Children.Add(chatPanel);
        var input = new DockPanel { Margin=new Thickness(0,6,0,0) };
        DockPanel.SetDock(send,Dock.Right);
        send.Margin = new Thickness(8,0,0,0);
        input.Children.Add(send);
        input.Children.Add(message);
        DockPanel.SetDock(input,Dock.Bottom);
        chatPanel.Children.Add(input);
        chatPanel.Children.Add(new Columns(ChatColumn("Lobby chat",history),ChatColumn("Connected players",roster),500,.66,16)
            { FillHeight=true });
        enter.Click += (_,_) => {
            if (chatting != null) { LeaveChat(); if (chosenRoom != null) DisplayLobby(chosenRoom); }
            else if (chosenRoom is { Room.Started:false, Room.LobbyCertificate:not null } entry) _ = JoinChat(entry);
        };
        send.Click += (_,_) => SendChat();
        message.PreviewKeyDown += (_,e) => { if (e.Key == Key.Enter) { e.Handled=true; SendChat(); } };
        Ui.Shown(waitingPanel,false);
    }

    private void FocusLobby() => waitingPanel.Dispatcher.InvokeAsync(() => {
        if (Ui.IsShown(waitingPanel)) waitingPanel.BringIntoView();
    }, System.Windows.Threading.DispatcherPriority.Loaded);

    private void Signal(bool started)
    {
        live = started;
        foreach (var light in lights) light.Fill = started ? Brushes.MediumSeaGreen : Brushes.Red;
        lightsText.Text = started ? (hosting ? "Server open" : "Server open · Join to race") :
            hosting && InSession ? "Starting server…" : "Waiting for the host";
        Ui.Shown(enter,!hosting && !started && chosenRoom?.Room.LobbyCertificate != null);
        Ui.Shown(editWaiting,hosting && !Coop && board != null && !InSession && !started);
        Ui.Shown(readyButton,!hosting && !started && (inChat || chosenRoom is {Internet:false,Room.LobbyCertificate:null}));
        Ui.Shown(chatPanel,!started && (board != null || inChat));
        if (started) Ui.Shown(lobbyDownload,false);
        enter.Text = chatting == null ? "Join lobby" : "Leave lobby";
        Ui.Shown(networkInfo,hosting && started);
        send.IsEnabled = message.IsEnabled = !started && (board != null || inChat);
    }

    private void ShowChat(LobbyView view)
    {
        if (board != null && view.Setup != null && hostSetup != view.Setup)
        {
            hostSetup = view.Setup;
            DescribeEvent(view.Setup,view.Setup.Offer == null ? "" : "Downloads enabled");
        }
        var lines = string.Join(Environment.NewLine,view.Messages);
        if (history.Text != lines) { history.Text = lines; history.ScrollToEnd(); }
        var names = string.Join(Environment.NewLine,view.Players);
        if (roster.Text != names) roster.Text = names;
    }

    private LobbySetup? hostSetup;
    private void DescribeEvent(LobbySetup setup, string status = "")
    {
        Ui.Shown(eventInfo,true);
        eventInfo.Text = $"{setup.Series}   ·   {setup.CarLabel ?? setup.Car}   ·   {setup.TrackLabel ?? setup.Track}   ·   {setup.Classes[1..].Replace("|",", ")}" +
            (status.Length == 0 ? "" : "\n" + status);
    }

    private void ReceiveEvent(LobbySetup setup, IPEndPoint peer)
    {
        if (chosenRoom is not { } entry || entry.Room.Started) return;
        // A successful installation replaces the catalog. Recheck then, without
        // walking the whole collection for every chat poll on large installs.
        object? current = openPages is { } open ? open.LobbySeries(setup.Series+".rfm") : catalog();
        if (setup == joinedSetup && ReferenceEquals(current,checkedCatalog)) return;
        if (setup != joinedSetup)
        {
            var updated = setup.Apply(entry.Room);
            if (joinedSetup != null && setup.Revision <= joinedSetup.Revision)
                throw new IOException("Stale lobby event.");
            downloading?.Cancel();
            readyForRoom = false;
            readyButton.Text = "Ready";
            joinedSetup = setup;
            lobbyPeer = peer;
            chosenRoom = entry with { Room=updated };
            RefreshRows();
            Trace($"Lobby event revision {setup.Revision} · classes={setup.Classes} · download={setup.Offer != null}");
        }
        checkedCatalog = current;
        OfferCars(chosenRoom);
        var problem = ShowRoom(chosenRoom);
        readyButton.IsEnabled = problem == null;
        ShowEventContent(setup,problem,null);
    }

    private void ShowEventContent(LobbySetup setup, string? problem, string? warning)
    {
        var missing = problem != null;
        var needCar = !missing && !joinCar.Items.OfType<OpenItem>().Any(c => LanRoom.ContentId(c.Id)==setup.Car);
        var offer = setup.Offer;
        // An older event may already have the playable cars but lack the safety
        // car or shared assets. Keep the host's optional repair download accessible.
        var show = offer != null && EventRoot != null;
        Ui.Shown(lobbyDownload,show);
        if (show) lobbyDownload.Text = (missing || needCar || warning != null ? "Download" : "Check and repair") +
            $" event content ({offer!.Bytes/1048576d:0.0} MB)…";
        var status = problem ?? warning ?? (needCar ? "Host car missing. Another eligible car is available." : "Event content installed.");
        if (missing && !show) status += offer == null ? " The host is not sharing this event." : " Choose a game installation first.";
        DescribeEvent(setup,status);
    }

    private void ClearJoinedEvent()
    {
        if (joinedSetup != null && !live) downloading?.Cancel();
        joinedSetup = null;
        checkedCatalog = null;
        hostSetup = null;
        lobbyPeer = null;
        Ui.Shown(eventInfo,false);
        Ui.Shown(lobbyDownload,false);
    }

    private void SendChat()
    {
        var text = message.Text.Trim();
        if (!message.IsEnabled || !LobbyBoard.Plain(text,160)) return;
        if (board != null) ShowChat(board.HostView(false,text));
        else if (outgoing != null && outgoing.Text == "") outgoing = outgoing with {Text=text,Message=Guid.NewGuid()};
        else return;
        message.Clear();
    }

    private void LeaveChat()
    {
        ClearJoinedEvent();
        chatting?.Cancel();
        chatting = null;
        inChat = readyForRoom = false;
        outgoing = null;
        message.Clear();
        history.Clear();
        roster.Clear();
        chatInfo.Text = networkInfo.Text = "";
        playerName.IsEnabled = roomPassword.IsEnabled = true;
        readyButton.Text = "Ready";
        readyButton.IsEnabled = false;
        Ui.Shown(waitingPanel,false);
    }

    private void DisplayLobby(LanEntry entry)
    {
        if (entry.Native || entry.Room.Started && !Ui.IsShown(waitingPanel)) return;
        Ui.Shown(waitingPanel,true);
        Signal(entry.Room.Started);
        if (chatting == null && !entry.Room.Started)
            chatInfo.Text = entry.Room.LobbyCertificate == null ? "This host does not offer lobby chat." :
                "Join the lobby to see drivers and chat. Your player name is visible to everyone in the lobby.";
    }

    private async Task JoinChat(LanEntry entry)
    {
        var room = entry.Room;
        if (!Multiplayer.ValidName(playerName.Text)) { chatInfo.Text = Multiplayer.NameHint; return; }
        var password = roomPassword.Password;
        if (room.Locked && password.Length == 0) { chatInfo.Text = "Enter the server password first."; return; }
        var poll = new LobbyPoll(Guid.NewGuid(),playerName.Text,false);
        using var request = new CancellationTokenSource();
        var token = request.Token;
        chatting = request;
        playerName.IsEnabled = roomPassword.IsEnabled = false;
        chatInfo.Text = "Connecting to lobby…";
        Trace(entry.Internet ? "Joining Internet lobby" : "Joining LAN lobby");
        Signal(false);
        var address = entry.Source;
        var port = room.Port;
        bool joined = false;
        bool external = false;
        try
        {
            if (entry.Internet)
            {
                var target = await InternetRooms.Resolve(room.Id,token,waiting:true);
                var local = await LanLobby.FindHost(room,target,token);
                address = local?.Source ?? IPAddress.Parse(target.Address);
                external = target.LanId == null;
                port = target.Port;
            }
            token.ThrowIfCancellationRequested();
            outgoing = poll;
            while (!token.IsCancellationRequested)
            {
                poll = outgoing! with {Ready=readyForRoom,Revision=joinedSetup?.Revision ?? 0};
                var view = await EventTransfer.Chat(room.LobbyCertificate!,address!,port+1,password,poll,token);
                token.ThrowIfCancellationRequested();
                if (view.Error != null) { chatInfo.Text = view.Error; break; }
                if (!joined) Trace("Lobby TLS connected");
                joined = inChat = true;
                if (outgoing?.Message == poll.Message) outgoing = poll with {Text="",Message=Guid.Empty};
                ShowChat(view);
                if (view.Setup != null) ReceiveEvent(view.Setup,new IPEndPoint(address!,port+1));
                if (view.Started || chosenRoom?.Room.Started == true)
                {
                    // The pinned LAN peer already supplies a usable endpoint. Internet
                    // joins still need the directory to release the started server.
                    if (view.Started && chosenRoom is { Internet:false, Room.Started:false } localRoom)
                    {
                        chosenRoom = localRoom with { Room=localRoom.Room with {
                            Started=true, LobbyCertificate=null, Offer=joinedSetup?.Offer } };
                        UpdateOffer(chosenRoom);
                        ShowRoom(chosenRoom);
                        ActionChanged?.Invoke(MultiplayerAction);
                    }
                    Signal(chosenRoom?.Room.Started == true);
                    chatInfo.Text = live ? "Server started. Chat has closed." : "Waiting for the Internet listing to open…";
                    nextSearch = 0;
                    if (external && view.Started)
                    {
                        // Only the pinned host the driver joined, using the directory port. No peer-supplied targets.
                        var answer = await RoomOccupancy.Read(room with {Started=true,Port=port},address,token);
                        token.ThrowIfCancellationRequested();
                        await EventTransfer.Chat(room.LobbyCertificate!,address!,port+1,password,
                            outgoing! with {QueryReply=answer.HasValue},token);
                    }
                    break;
                }
                if (view.Setup == null) readyButton.IsEnabled = true;
                Signal(false);
                chatInfo.Text = readyForRoom ? "Ready. Waiting for the host." :
                    readyButton.IsEnabled ? "Connected. Choose Ready when you have the event content." : "Waiting for event content.";
                if (poll.Text != "") await Task.Delay(1050,token);
                for (int i=0; i<20 && outgoing?.Text=="" && poll.Ready==readyForRoom; i++) await Task.Delay(100,token);
            }
        }
        catch (Exception e) when (ContentError(e))
        {
            if (!token.IsCancellationRequested && !live)
            {
                Trace("Lobby failed: " + e.GetType().Name);
                chatInfo.Text = port == 0 ? "Lobby lookup unavailable. Try refreshing the server list." :
                    $"Lobby unavailable. Check your password and TCP {port+1}. You can still join the game once it starts.";
            }
        }
        finally
        {
            if (chatting == request)
            {
                ClearJoinedEvent();
                chatting = null;
                inChat = readyForRoom = false;
                outgoing = null;
                playerName.IsEnabled = !InSession;
                roomPassword.IsEnabled = true;
                readyButton.IsEnabled = false;
                readyButton.Text = "Ready";
                Signal(live);
                if (!live) { roster.Clear(); history.Clear(); }
                if (!live && joined && entry.Internet && browsing == null && !token.IsCancellationRequested)
                    _ = RefreshInternet(waiting:true);
            }
            if (joined && address != null)
            {
                try { await EventTransfer.Chat(room.LobbyCertificate!,address,port+1,password,poll with {Leave=true},CancellationToken.None); }
                catch (Exception e) when (ContentError(e)) { } // Membership also expires without polls.
            }
        }
    }
}
