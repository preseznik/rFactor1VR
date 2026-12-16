using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RFactor1VR;

internal static class MultiplayerTests
{
    internal static void Run(string data, Action<bool,string> check)
    {
        static bool Refused(Action action)
        {
            try { action(); return false; }
            catch (IOException) { return true; }
        }

        var rules = new RaceSettings(Opponents: 2, RaceEnd: 1, Laps: 8, AiStrength: 96, StartTime: 885, Flags: 2);
        var host = new Multiplayer("", 35492, "Saturday GP", 6, 10, 5, 1, 2, rules, PlayerName:"Racer42");
        var join = host with { Address = "127.0.0.1" };
        var localSky = new DepthSettings(Weather:9,VisualTime:246,CloudCoverage:32,CloudQuality:2,Paint:77);
        check(join.RaceSky(localSky) is { Weather:3,VisualTime:-1,CloudCoverage:100,CloudQuality:2,Paint:77 } &&
            (join with {Weather=-1}).RaceSky(localSky) is {Weather:0,VisualTime:-1} && localSky.VisualTime==246,
            "Multiplayer replaces local sky and time for this race only, retaining rendering quality and materials");
        check(Refused(() => (host with {Weather=-1}).Validate("")),"Only direct and native joins can have no advertised weather");
        check(Multiplayer.ValidName("A") && Multiplayer.ValidName("Racer12345678901") &&
              new[] { "", " ", "Two words", "a\0b", "A\n", "A\tB", "A\" +host", "A/B", "A_B", "Böb", "１２", new string('A',17) }
              .All(s => Refused(() => (host with { PlayerName=s }).Validate("")) && Refused(() => (join with { PlayerName=s }).Validate(""))),
              "Host and join enforce the same ASCII display name limits");
        check(Multiplayer.ParseAddress("192.168.1.23") == ("192.168.1.23",34397) &&
              Multiplayer.ParseAddress(join.Endpoint) == ("127.0.0.1",35492), "Direct join uses the default or selected game port");
        check(new[] {"", "127.0.0.1:0", "127.0.0.1:65536", "127.0.0.1:80:9", "1.2.3.4 +host", "255.255.255.255", "127.1"}
            .All(input => Refused(() => Multiplayer.ParseAddress(input))), "Malformed and broadcast game addresses rejected");
        check(Refused(() => (host with { Players = 104 }).Validate("")) && Refused(() => (host with { Room = "+host" }).Validate("")) &&
              Refused(() => host.Validate("a\" +trace")), "Illegal grids and command line values rejected");
        foreach (var p in new[] {0, 10})
        foreach (var q in new[] {0, 5})
        {
            var weekend = host with { Practice = p, Qualify = q };
            var keys = weekend.PlayerKeys();
            check(keys["Run Practice1"] == (p > 0 ? "1" : "0") && keys["Run Qualify"] == (q > 0 ? "1" : "0") &&
                  keys["Run Warmup"] == (p + q == 0 ? "1" : "0") && keys["MULTI Race Laps"] == "8" &&
                  keys["MULTI Weather"] == "1" && keys["Practice1StartingTime"] == "885" && keys.Keys.All(k => !k.StartsWith("QUICK")),
                $"Multiplayer weekend {p}/{q} and race-only staging");
        }
        var classic = new ProcessStartInfo { ArgumentList = { "+profile", "Team Player", "+fullproc" } };
        join.ClassicArguments(classic, "Room.123");
        Multiplayer.QuoteClassicPassword(classic);
        check(classic.Arguments.Contains("+name Racer42 +connect 127.0.0.1:35392 +password \"Room.123\"") &&
              !JsonSerializer.Serialize(join).Contains("Room.123"), "Classic uses the query port, quotes passwords and keeps them out of session requests");
        var game = Path.Combine(data,"network");
        var profile = Path.Combine(game, "UserData", "Driver");
        Directory.CreateDirectory(profile);
        var path = Path.Combine(profile,"Multiplayer.ini");
        var original = string.Concat(new[] { "Multiplayer Enum Type", "Spectator Mode", "Request Autodownloads", "Auto Join Chat Server",
            "Buddy List Announce", "RaceCast Auto Login", "Delay Vehicle Graphics" }.Select(k => $"{k}=\"1\"\r\n"));
        File.WriteAllText(path,original);
        var journal = new SessionJournal(SessionJournal.CurrentVersion, game, DateTime.UtcNow, false, "Driver", SessionJournal.Staging, 0, null, [], []);
        join.StageClassic(journal);
        check(GameTextFile.Load(path).Get("Delay Vehicle Graphics") == "0" &&
              GameTextFile.Load(path).Get("Request Autodownloads") == "0" && SessionJournal.Load(game)!.Restore().Count == 0 &&
              File.ReadAllText(path) == original, "Session recovery restores temporary LAN options");
        SessionJournal.Delete(game);
        journal.Keys.Clear();
        host.StageClassic(journal);
        check(GameTextFile.Load(path).Get("Delay Vehicle Graphics") == "0" &&
              journal.Restore(endingMultiplayer:true).Count == 0 && File.ReadAllText(path) == original,
              "Classic host loads late joiners immediately and restores graphics on exit");
        journal.Keys.Clear();
        SessionJournal.Delete(game);

        var playerFile = Path.Combine(profile, "Driver.PLR");
        var careerFile = Path.Combine(profile, "series.cch");
        File.WriteAllText(playerFile, "Vehicle File=\"assigned.veh\"\r\nOther=\"edited\"\r\n");
        File.WriteAllText(careerFile, "SinglePlayerVehicle=\"assigned.veh\"\r\n");
        journal.Keys.Add(new(Path.GetRelativePath(game, playerFile), "Vehicle File", "offline.veh", "offline.veh"));
        journal.Keys.Add(new(Path.GetRelativePath(game, careerFile), "SinglePlayerVehicle", "old.veh", "chosen.veh"));
        journal.Keys.Add(new(Path.GetRelativePath(game, playerFile), "Other", "before", "staged"));
        check(journal.Restore().Count == 3 && GameTextFile.Load(playerFile).Get("Vehicle File") == "assigned.veh",
            "Recovery preserves subsequent edits when the original session is no longer active");
        check(journal.Restore(endingMultiplayer: true).Count == 1 && GameTextFile.Load(playerFile).Get("Vehicle File") == "offline.veh" &&
            GameTextFile.Load(careerFile).Get("SinglePlayerVehicle") == "old.veh" && GameTextFile.Load(playerFile).Get("Other") == "edited",
            "Leaving multiplayer restores the two offline cars without undoing unrelated changes");

        var engine = Path.Combine(game,"rfpc.exe");
        var hash = new string('a',64);
        File.WriteAllBytes(engine, Encoding.ASCII.GetBytes(new string(' ',65532) + "rf1vr-mp/1/24/" + hash + "     "));
        var identity = Multiplayer.OpenIdentity(engine);
        check(identity == "Vulkan/24/" + hash, "Embedded network identity read across buffers");
        check(Refused(() => Multiplayer.OpenIdentity(engine,requireClasses:true)),
            "An older host cannot silently advertise unenforced car restrictions");
        File.AppendAllText(engine,"RF1VRClasses");
        check(Multiplayer.OpenIdentity(engine,requireClasses:true) == identity,
            "Host class support keeps the stock multiplayer identity");
        var forward = Modern.MultiplayerPage.ForwardingHint(35492,true);
        check(forward.Contains("UDP 35492") && forward.Contains("UDP 35392") && forward.Contains("forward TCP 35493") &&
            Modern.MultiplayerPage.ForwardingHint(35492,false).Contains("lobby chat, forward TCP 35493") && forward.Contains("LAN only"),
            "Forwarding instructions use the selected game, query and optional download ports");
        var open = new OpenRFactor(game, engine);
        var drive = new OpenDrive("race", "Driver", "series.rfm", "car.veh", "layout.gdb", Laps: 8, Opponents: 2, Rules: rules);
        var args = open.Plan(drive, true, rulesBuild:true, lobby:host).ArgumentList;
        string? Value(string key) => args.IndexOf("--" + key) is var i && i >= 0 ? args[i+1] : null;
        check(Value("RF1VRSession") == "host" && Value("RF1VRPlayerName") == "Racer42" && Value("RF1VRPractice") == "10" && Value("RF1VRQualify") == "5" &&
            Value("~Router Port") == "0" && Value("~Internet List") == "0" && Value("~Mod Downloads") == "0" &&
            Value("~Mod Folders") == "0", "Open host disables automatic publication, port mapping, downloads and folder mods");
        args = open.Plan(drive with { Mode = "menu" }, true, rulesBuild:true, lobby:join).ArgumentList;
        check(Value("RF1VRSession") == "join" && Value("RF1VRPlayerName") == "Racer42" && Value("RF1VRAddress") == join.Endpoint && Value("RF1VRCar") == null,
            "Open join uses game port and native vehicle selection");
        check(Value("RF1VRClasses") == null && Refused(() => (join with { CarFilter="|RC2|*" }).Validate("")),
            "Unrestricted stock joins keep the normal picker and untrusted filters are refused");
        foreach (var lobby in new[] {host,join})
        {
            args = open.Plan(drive with { DesktopMaterials=localSky, Mode=lobby.Host ? "race" : "menu" },true,
                driveApps:true,weatherApp:true,rulesBuild:true,lobby:lobby).ArgumentList;
            check(Value("RF1VRSkyMinutes")=="-1" && Value("RF1VRSkyMode")=="3" && Value("RF1VRSkyCoverage")=="100",
                "Open host and guest use the same sky and follow the race clock");
            args = open.Plan(drive,true,rulesBuild:true,lobby:lobby with {CarFilter="|RC2|RC3"}).ArgumentList;
            check(Value("RF1VRClasses") == "|RC2|RC3" && Value("~Mod Downloads") == "0",
                "Open host and launcher join use the same local mixed-class selection without native downloads");
        }
        var room = new LanRoom(Guid.NewGuid(),identity,"Saturday GP",35492,"SERIES","LAYOUT","8 laps",6,true,false);
        check(room.Problem(identity,[("Series.rfm",@"folder\layout.scn")]) == null &&
            room.Problem(identity,[]) != null && room.Problem("D3D9/1.255",[]) != null && room.Problem("Vulkan/24/other",[]) != null,
            "Cross-engine, missing content and mismatched Open builds detected");
        using var server = new LanLobby(room, 0);
        using var client = new LanLobby(port:server.Port);
        client.Search(target:IPAddress.Loopback);
        bool Until(Func<bool> done) => SpinWait.SpinUntil(() => { server.Poll(); client.Poll(); return done(); }, 1500);
        check(Until(() => client.Entries.Any(e => e.Room.Id == room.Id && e.Room.Ready == 1)), "Loopback LAN room discovery");
        var entry = client.Entries.Single();
        check(entry.Room.Vulkan && entry.ToString().Contains("64-bit") && !(room with { Engine="Other" }).Valid,
            "Only known versioned engine identities can be selected");
        server.Host = room with { Started = true, Connected = 1 };
        client.Search(entry);
        check(Until(() => client.Entries.Single().Room is { Ready: 2, Started: true, Slots: "1/6" }) &&
              entry.Room.Drivers == "1/6 ready", "LAN distinguishes ready drivers from connected drivers");
        Occupancy(server.Host,check);
        var target = new InternetRooms.Target("192.0.2.1",room.Port,room.Id);
        var listing = room with { Id=Guid.NewGuid(), Port=0, Started=true };
        check(LanLobby.MatchesHost(client.Entries.Single(),listing,target) &&
            !LanLobby.MatchesHost(client.Entries.Single(),listing,target with {LanId=Guid.NewGuid()}) &&
            !LanLobby.MatchesHost(client.Entries.Single(),listing,target with {Port=34397}) &&
            !LanLobby.MatchesHost(client.Entries.Single(),listing with {Track="OTHER"},target),
            "Internet join can only use the matching local server on the same connection");
        check((host with { CarFilter="|RC2|RC3" }).PlayerKeys()["MULTI Allowed Vehicles"]=="|RC2|RC3" &&
            new[] { "RC2","|","|RC2\nOther","|RC2|*","|RC2\\x" }.All(s=>Refused(()=>(host with {CarFilter=s}).Validate(""))),
            "Dedicated class restriction replaces stale filters and accepts only simple class names");
        args = open.Plan(drive,true,rulesBuild:true,lobby:join with { CarFilter="|RC2",Assigned=new("series.rfm","cars/Kodi.veh","track") }).ArgumentList;
        check(Value("RF1VRJoinCar")=="cars/Kodi.veh" && Value("RF1VRClasses")=="|RC2",
            "A restricted Open-rFactor join always requests the selected eligible vehicle");
        GridAndLogs(game,profile,join,check);
        Task.Run(() => Chat(data,check)).GetAwaiter().GetResult();
        Task.Run(() => Transfer(data,check)).GetAwaiter().GetResult();
        var day = host with { Practice=165, Qualify=0, TrackDay=true };
        day.Validate("");
        args = open.Plan(drive,true,rulesBuild:true,lobby:day).ArgumentList;
        check(Value("RF1VRTrackDay") == "1" && day.PlayerKeys()["Run Practice1"] == "1" &&
            day.PlayerKeys()["Run Warmup"] == "0" && Refused(() => (day with { Qualify=5 }).Validate("")),
            "Track Day is practice only on both engines");
        Task.Run(() => DirectoryLoop(server.Host!,check)).GetAwaiter().GetResult();
        Coop(data,check);
    }

    private static void GridAndLogs(string game,string profile,Multiplayer join,Action<bool,string> check)
    {
        var path = Path.Combine(profile,"series.cch");
        var before = Encoding.ASCII.GetBytes("[CAREER]\r\nMultiPlayerFilter=\"|OLD\"\r\nSinglePlayerVehicle=\"old.veh\"\r\n\r\n\r\n");
        var vehicle = Path.Combine(game,"cars","team","test.veh");
        Directory.CreateDirectory(Path.GetDirectoryName(vehicle)!);
        File.WriteAllText(vehicle,"Classes=\"RC2 Base\"\r\nAIUpgradeClass=RC2\r\nUpgrades=kit.ini // package");
        File.WriteAllText(Path.Combine(game,"cars","kit.ini"),
            "UpgradeClass=RC3 { AIList { Wing=0 } }\nUpgradeClass=RC2 { AIList { Wing=1\nFront End=2 } }");
        var levels = ClassicGrid.Package(game,vehicle,"|RC2",new());
        check(levels=="Wing=1,3,0\r\nFront End=2,5,0" && ClassicGrid.Package(game,vehicle,"|RC3",new())==null,
            "Configure the advertised upgrade class, not the base car or another category");
        var staged = ClassicGrid.Compose(before,"test.veh","|RC2",new() { ["test.veh"]=levels! });
        var text = Encoding.ASCII.GetString(staged);
        check(text.Contains("MultiPlayerFilter=\"|RC2\"") && text.Contains("UpgradeList:\r\nWing=1") &&
            !text.Contains("\r\n\r\n\r\n[VEHICLE]"), "Class package survives the stock career end marker");
        var more = ClassicGrid.Compose(staged,"test.veh","|RC2",new() { ["TEST.veh"]="Wing=2,5,0" });
        check(Encoding.ASCII.GetString(more).Split("[VEHICLE]").Length==2 && !Encoding.ASCII.GetString(more).Contains("Wing=1"),
            "Reuse an existing car without duplicate upgrade records");
        var request = new SessionRequest(game,"Driver",false,new() { ["Vehicle File"]="test.veh" },
            Lobby:join with {CarFilter="|RC2"});
        var keys = GameSession.PlayerKeyPlan(request);
        check(keys.Persistent.Count==0 && keys.Journaled.Contains(("MULTI Allowed Vehicles","|RC2")) &&
            keys.Journaled.Contains(("CURNT Allowed Vehicles","|RC2")), "Both 32-bit client filters are temporary");
        var journal = new SessionJournal(SessionJournal.CurrentVersion,game,DateTime.UtcNow,false,"Driver",SessionJournal.Staging,0,null,[],[],
            Career:new(Path.GetRelativePath(game,path),before,SafeFiles.Sha256(staged)));
        File.WriteAllBytes(path,staged);
        journal.Save();
        SessionJournal.Load(game)!.Restore();
        check(File.ReadAllBytes(path).SequenceEqual(before),"Recover the original career byte for byte after an interrupted join");
        SessionJournal.Delete(game);
        File.WriteAllText(Path.Combine(profile,"match.xml"),"<Chat et=\"2\">You have been booted: Configured Vehicle Class Does Not Pass Filter</Chat>\n<Chat et=\"2\">Connection lost</Chat>");
        check(MultiplayerLog.Result(profile,DateTime.MinValue)?.Contains("configured car class")==true &&
            MultiplayerLog.Result(profile,DateTime.UtcNow.AddMinutes(1))==null,"Show the class rejection before generic connection loss and ignore old races");
        MultiplayerLog.Write(join.Diagnostics,"off");
        check(!File.Exists(MultiplayerLog.FilePath),"Multiplayer diagnostics are off by default");
        MultiplayerLog.Write(true,"test query");
        check(File.ReadAllText(MultiplayerLog.FilePath).Contains("test query"),"Opt-in multiplayer diagnostics");
    }

    private static async Task Chat(string data,Action<bool,string> check)
    {
        var board = new LobbyBoard("Host",2);
        using var service = new EventTransfer(null,0,"Pass",false,IPAddress.Loopback,board);
        var poll = new LobbyPoll(Guid.NewGuid(),"Driver",true,"Ready?",Guid.NewGuid());
        Task<LobbyView> Send(LobbyPoll p, string password="Pass") =>
            EventTransfer.Chat(service.Pin,IPAddress.Loopback,service.Port,password,p,CancellationToken.None);
        try { await Send(poll,"bad"); check(false,"Wrong lobby password"); }
        catch (IOException) { check(board.Ready==0,"Wrong lobby password reveals no roster or chat"); }
        var first = await Send(poll);
        check(first is { Started:false,Ready:2,Players.Length:2,Messages.Length:1 } && board.Ready==1 &&
            (await Send(poll)).Messages.Length==1, "Pinned lobby join, ready roster, red light and duplicate suppression");
        var blocked = await Send(poll with {Name="Other",Member=Guid.NewGuid()});
        check(blocked.Error!=null && blocked.Players.Length==0 && blocked.Messages.Length==0,"Lobby capacity enforced");
        check((await Send(poll with {Text="line\nbreak"})).Error!=null && (await Send(poll with {Text=new string('x',161)})).Error!=null,
            "Reject multiline and oversized chat");
        board.HostView("Hello");
        var zip = Path.Combine(data,"chat-pack.zip");
        File.WriteAllText(zip,"event");
        service.Attach(zip,"Pass");
        var view = await Send(poll);
        check(view.Messages.Length==2 && view.Messages.Last().Contains("Hello") && service.Offer!=null,
            "Lobby stays active on the same socket while the event pack is prepared");
        var old = service.Offer!;
        board.SetEvent(new(0,"SERIES","KODI_60","TOBAN","|RC2",old));
        var second = Path.Combine(data,"chat-second.zip");
        File.WriteAllText(second,"new event content");
        var next = service.Prepare(second);
        check(service.Offer==old && (await Send(poll)).Setup?.Offer==old && board.Ready==1,
            "Preparing a replacement leaves the current download and confirmations intact");
        service.Replace(next,"Pass");
        board.SetEvent(new(0,"SERIES","CAR2","LAYOUT2","|RC3",next.Offer));
        var update = await Send(poll);
        check(update is { Setup: { Revision:1,Car:"CAR2",Track:"LAYOUT2" }, Players.Length:2 } &&
            board.Ready==0 && update.Messages.Contains(view.Messages[0]) && update.Setup.Offer==next.Offer &&
            update.Messages.Any(m=>m.Contains("LAYOUT2")) && update.Messages.Any(m=>m.Contains("CAR2")) &&
            !File.Exists(zip),"Event change keeps chat, ignores stale readiness and retires the old ZIP");
        var received = Path.Combine(data,"received-event.zip");
        try { await EventTransfer.Receive(old,IPAddress.Loopback,service.Port,"Pass",received+".old",CancellationToken.None); check(false,"Stale event ZIP rejected"); }
        catch (IOException) { check(true,"A stale event request cannot download the new package"); }
        try
        {
            update.Setup!.Apply(new LanRoom(Guid.NewGuid(),"D3D9/1.255","Host",34397,"S","T","Weekend",2,false,false,
                LobbyCertificate:new string('A',64)));
            check(false,"Refuse offers with unrelated pins");
        }
        catch (IOException) { check(true,"A lobby update cannot redirect downloads to another TLS certificate"); }
        await EventTransfer.Receive(next.Offer,IPAddress.Loopback,service.Port,"Pass",received,CancellationToken.None);
        check(File.ReadAllText(received)=="new event content","Lobby offers the new ZIP over its original TLS connection");
        await Send(poll with {Revision=1});
        check(board.Ready==1 && !new LobbySetup(2,"../files","CAR","TRACK","|RC2",null).Valid,
            "Ready requires the current event revision and the event cannot supply paths");
        service.Replace(null,"Pass");
        board.SetEvent(new(0,"SERIES","CAR2","LAYOUT2","|RC3",null));
        check((await Send(poll)).Setup is {Revision:2,Offer:null} && !File.Exists(second) && board.Ready==0,
            "Sharing can be withdrawn without closing the waiting lobby");
        File.WriteAllText(zip,"retained pack");
        service.Attach(zip,"Pass");
        board.SetEvent(new(0,"SERIES","CAR2","LAYOUT2","|RC3",service.Offer));
        var now = Environment.TickCount64;
        board.Launching();
        check(board.Server(false,null,now) is { Started:false, Countdown:null } &&
            board.Server(true,1,now) is { Started:false, Countdown:5 } &&
            board.Server(true,1,now+4000) is { Started:false, Countdown:1 } &&
            board.Server(false,null,now+5000) is { Started:false, Countdown:null } &&
            board.Server(true,1,now+6000).Countdown==5, "Losing the server cancels the countdown. A retry gets the full countdown");
        board.Server(true,1,now+6900);
        board.Server(true,1,now+8050);
        var opened = board.Server(true,1,now+11000);
        check(opened.Messages.TakeLast(6).SequenceEqual(new[] {5,4,3,2,1}
            .Select(i => $"•   Ready drivers join in {i}…").Append("•   Server open. Ready drivers are joining.")),
            "Early and delayed server replies preserve every countdown step exactly once");
        await Task.Delay(1050); // Keep the normal chat rate limit between distinct messages.
        poll = poll with {Text="Still here",Message=Guid.NewGuid()};
        var green = await Send(poll with {QueryReply=true});
        check(green is { Started:true, Countdown:0, Connected:1 } && green.Messages.Last().Contains("Still here") &&
            board.HostView("Welcome").Started && (await Send(poll)).Messages.Last().Contains("Welcome") && board.Remote==null,
            "Both sides can chat after green without changing the lights or claiming Internet reachability");
        board.Server(false,null,now,ended:true);
        var retry = await Send(poll);
        check(!retry.Started && retry.Players.Length==2 && retry.Messages.Any(m=>m.Contains("Still here")) &&
            retry.Messages.Last().Contains("stopped"),"Stopping the game keeps membership and chat open on the same TLS listener");
        await EventTransfer.Receive(retry.Setup!.Offer!,IPAddress.Loopback,service.Port,"Pass",received+".retry",CancellationToken.None);
        check(retry.Setup.Offer==green.Setup?.Offer && File.ReadAllText(received+".retry")=="retained pack",
            "Guests can download the same password-protected event pack after a game stops");
        await Send(poll with {Leave=true});
        check(board.Ready==0,"Leave drops connected player");
        var remote = IPAddress.Parse("192.0.2.1");
        board.Apply(poll,remote,now);
        board.Server(true,1,now);
        board.Server(true,1,now+5000);
        board.Apply(poll with {QueryReply=true},remote,now);
        check(board.Remote==true && board.Apply(poll with {Member=Guid.NewGuid()},remote,now+13000).Error==null,
            "Outside member reports a query and abandoned membership expires while the game is open");
    }

    private static async Task Transfer(string data, Action<bool,string> check)
    {
        string folder = Directory.CreateDirectory(Path.Combine(data,"event-"+Guid.NewGuid().ToString("N"))).FullName;
        var source = Path.Combine(folder,"source");
        string Add(string relative, string text)
        {
            string path = Path.Combine(source,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,text);
            return path;
        }
        var vehicles = Path.Combine(source,@"GameData\Vehicles");
        var layouts = Path.Combine(source,@"GameData\Locations");
        string prefix = @"GameData\Vehicles\Rayzor\RC2\Kodi\";
        string circuit = @"GameData\Locations\Mills\Long\Mills_Long";
        var car = new CarInfo(Add(prefix+"Kodi_60.veh","Classes=RC2 Rayzor\nHDVehicle=RC.hdv\nGraphics=RC.gen\nUpgrades=RC_upgrades.ini"),
            "Kodi #60","Kodi","60","","RC2 Rayzor","",vehicles);
        const string terrain = @"GameData\Locations\Mills\shared.tdf";
        const string dust = @"GameData\Locations\Mills\dustroad.TGA";
        const string layout = "Mills_Long\n{\n  TerrainDataFile = \"..\\shared.tdf\" // shared by layouts\n}";
        const string scene = "SearchPath=.\nSearchPath=\"Mills/Shared/\" // priority\nSearchPath=Mills\nSearchPath=Mills\\Long\n" +
            "MASFile=\"Mills.mas\" // track\nMeshFile=packed.gmt CollTarget=True\nMeshFile=\"road 1.gmt\" HATTarget=True";
        const string archive = @"GameData\Locations\Mills\Shared\Mills.mas";
        const string mesh = @"GameData\Locations\Mills\Long\road 1.gmt";
        const string texture = @"GameData\Locations\Mills\Long\road.dds";
        const string spray = @"GameData\Locations\Mills\Shared\spray.tga";
        const string waypoints = "wp_pos=(0,0,0)\nwp_branchID=(0)\nwp_pos=(7,0,0)\nwp_branchID=( 0 )\n" +
            "wp_pos=(99,0,99)\nwp_branchID=(1)\nwp_pos=(7,0,2)\nwp_branchID=(0)\nwp_pos=(0,0,2)\nwp_branchID=(0)";
        var track = new TrackInfo(Add(circuit+".gdb",layout),Add(circuit+".scn",scene),Add(circuit+".aiw",waypoints),
            "Mills_Long","Mills","","","","",layouts,"");
        check(Modern.MultiplayerPage.ReadMap(source,track.AiwPath!,null)?.Bounds is { Width:7, Height:2 },
            "The server preview follows the circuit and ignores the pit lane");
        var mod = new ModInfo("Test.rfm",Add(@"rFm\Test.rfm","Mod Name = Test"),"Test","",null,"*","*",new Dictionary<string,string>(),
            [],[],vehicles,layouts,true,[car],[track]);
        var custom = mod with { Overrides = new Dictionary<string,string> { ["OptionsDir"] = @"UIData\Test Series\" } };
        check(CarDependencies.SeriesWarning(source,custom)?.Contains("Test Series")==true,
            "Missing custom menus can make rFactor revert to the wrong vehicle root");
        const string menu = @"UIData\Test Series\";
        Add(menu+"menu.mas","menu");
        check(CarDependencies.SeriesWarning(source,custom)?.Contains("UI.OSC")==true,"An empty menu folder is insufficient");
        Add(menu+"UI.OSC","Source_MAS=\"menu.mas\"");
        check(CarDependencies.SeriesWarning(source,custom)==null,"Installed custom menu recognised");
        File.WriteAllBytes(Add(archive,""),ContentCheckTests.Mas("packed.gmt"));
        Add(@"GameData\Locations\Mills\Mills.mas","wrong version");
        Add(texture,"surface");
        Add(@"GameData\Locations\Mills\Long\unrelated.gmt","not referenced");
        Add(@"GameData\Locations\Mills\Short\Mills_Short.scn","unselected");
        Add(@"GameData\Vehicles\Rayzor\RC.hdv","Normal=RC_Engine // engine");
        Add(@"GameData\Vehicles\Rayzor\RC_Engine.ini","engine");
        const string model = @"GameData\Vehicles\Rayzor\";
        Add(model+"RC_upgrades.ini","HDV=Normal=WRX_Engine.ini\nHDV=GearFile=WRX_Gears // gear ratios\nHDV=Description=private.ini");
        Add(model+"RC.gen","SearchPath=<VEHDIR>\nMASFile=CMAPS.mas\nMeshFile=car.gmt ShadowObject=(True,Solid,512,512,undershadow.tga)");
        File.WriteAllBytes(Add(@"GameData\Vehicles\cmaps.mas",""),ContentCheckTests.Mas("unrelated.dds"));
        File.WriteAllBytes(Add(model+"cmaps.mas",""),ContentCheckTests.Mas("undershadow.dds"));
        check(CarDependencies.Warning(vehicles,car.Path) is { } problem && problem.Contains("WRX_Engine.ini") &&
            problem.Contains("WRX_Gears.ini") && problem.Contains("undershadow.tga"),
            "An unrelated series archive cannot hide a missing shadow or missing upgrade physics");
        Add(model+"WRX_Engine.ini","engine override");
        Add(model+"WRX_Gears.ini","gear override");
        check(CarDependencies.Warning(Path.Combine(vehicles,"Rayzor"),car.Path)==null,
            "The correct series provides its own CMAPS and DDS is valid for a TGA reference");
        Add(prefix+"private.ini","private");
        Add(prefix+"Kodi_60.dds","paint");
        Add(prefix+"Other.veh","Classes=RC1");
        Add(prefix+"helper.dll","program");
        Add(@"UserData\Player\Player.PLR","private");
        try { EventPack.Select(source,mod,track,[car]); check(false,"Missing terrain rejected"); }
        catch(IOException e) { check(e.Message.Contains("shared.tdf"),"Host sees the missing terrain filename"); }
        Add(terrain,"Reaction=dust Tex=dustroad.tga Max=10\nReaction=skid Tex=archived.tga // Tex=other.tga\nReaction=spray Tex=spray.tga");
        Add(dust,"dust");
        Add(spray,"wet");
        Add(@"GameData\Locations\Mills\other.tga","unrelated");
        Add(@"GameData\Locations\Mills\short.tdf","another layout");
        Add(@"GameData\Locations\Other\shared.tdf","outside track");
        foreach (var invalid in new[]{@"..\..\Other\shared.tdf",Path.Combine(source,terrain),@"..\Mills.mas"})
        {
            Add(circuit+".gdb","TerrainDataFile="+invalid);
            try { EventPack.Select(source,mod,track,[car]); check(false,"Out-of-scope terrain rejected"); }
            catch(IOException) { check(true,"A layout cannot request files outside its own track"); }
        }
        Add(circuit+".gdb",layout);
        try { EventPack.Select(source,mod,track,[car]); check(false,"Missing loose geometry rejected"); }
        catch(IOException e) { check(e.Message.Contains("road 1.gmt"),"Check both MAS indexes and loose geometry"); }
        Add(mesh,"model");
        foreach (var invalid in new[]{@"SearchPath=..\Vehicles",@"MASFile=C:\private.mas",@"MeshFile=..\other.gmt","MASFile=absent.mas"})
        {
            Add(circuit+".scn",scene+"\n"+invalid);
            try { EventPack.Select(source,mod,track,[car]); check(false,"Unsafe or missing scene reference rejected"); }
            catch(IOException e) { check(!invalid.Contains("absent") || e.Message.Contains("absent.mas"),"Check scene references before sharing"); }
        }
        Add(circuit+".scn",scene);
        var paths = EventPack.Select(source,mod,track,[car]);
        check(paths.Length==19 && new[]{terrain,dust,archive,mesh,texture,spray,circuit+".aiw",model+"WRX_Engine.ini",model+"WRX_Gears.ini"}
            .All(p=>paths.Contains(p,StringComparer.OrdinalIgnoreCase)),
            "Honor scene search order, shared terrain textures and loose geometry without unrelated files");
        using (var empty = new EventMounts(source))
            check(EventPack.Measure(source,paths,empty,default)==paths.Sum(p=>new FileInfo(Path.Combine(source,p)).Length),
                "Check the uncompressed event size before building the ZIP");
        check(Multiplayer.PrimaryClass(car.Classes)=="RC2" &&
            paths.Contains(@"GameData\Vehicles\Rayzor\RC_Engine.ini") && !paths.Contains(prefix+"private.ini") &&
            paths.Contains(prefix+"Kodi_60.dds") && !paths.Contains(prefix+"Other.veh") &&
            !EventPack.Allowed(@"GameData\Vehicles\..\UserData\a.ini","TEST") &&
            !EventPack.Allowed(@"rFm\Other.rfm","TEST"),"Event ZIP includes selected content and shared assets only");
        // A custom series needs its menu and showroom even when the latter
        // borrows an archive from a car outside the advertised class.
        const string showroom = model+"Vview.scn", prop = model+@"Other\Display.mas";
        Add(showroom,@"SearchPath=GameData\Vehicles\Rayzor\Other"+"\nMASFile=Display.mas\nMeshFile=Video_LCD.gmt CollTarget=True");
        Add(model+"video_lcd.bik","showroom texture");
        Add(model+"intro.bik","unrelated");
        Add(model+"MultiplayerVehicle.scn","MASFile=Multicar.mas");
        Add(prop,"display"); Add(model+@"Other\Other.veh","Classes=RC1");
        Add(model+@"Other\Unrelated.mas","unrelated");
        Add(menu+@"UISounds\click.wav","sound");
        Add(menu+"private.ini","private"); Add(menu+"plugin.dll","code");
        Add(@"UIData\UI.OSC","stock"); Add(@"UIData\Unrelated\UI.OSC","unrelated");
        Add(@"GameData\Talent\Test\driver.rcd","driver");
        const string config = "Mod Name = Test\nConfigOverrides\n{\nOptionsDir=UIData\\Test Series\\\n" +
            "VehiclesDir=GameData\\Vehicles\\Rayzor\nDriversDir=GameData\\Talent\\Test\n}";
        foreach (var invalid in new[]{@"UIData\..\UserData", @"UserData\Player", @"UIData\UISounds"})
        {
            File.WriteAllText(mod.Path,config.Replace(@"UIData\Test Series",invalid));
            try { EventPack.Select(source,mod,track,[car]); check(false,"Invalid menu path refused"); }
            catch(IOException) { check(true,"A series cannot export unrelated folders"); }
        }
        const string pace = model+@"Pace\PaceCar.veh", paceModel = model+@"Pace\Car.mas", paceSound = model+@"Pace\Car.sfx";
        Add(pace,"Classes=\"Pace_Car\"");
        Add(paceModel,"pace model");
        Add(paceSound,@"VS_INSIDE_POWER_ENGINE_1=Safety\engine.wav");
        Add(@"GameData\Sounds\Safety\engine.wav","sound");
        Add(model+@"Pace\Another.veh","Classes=Pace_Car");
        Add(@"GameData\Vehicles\Other\PaceCar.veh","Classes=PaceCar");
        File.WriteAllText(mod.Path,"SafetyCar=..\\Other\\private.veh\n"+config);
        try { EventPack.Select(source,mod,track,[car]); check(false,"Invalid safety car path refused"); }
        catch(IOException) { check(true,"Safety car cannot escape the vehicle root"); }
        File.WriteAllText(mod.Path,"SafetyCar=PACEcar.veh\n"+config);
        var extra = new[]{menu+"UI.OSC",menu+"menu.mas",menu+@"UISounds\click.wav",showroom,prop,
            pace,paceModel,paceSound,@"GameData\Sounds\Safety\engine.wav",
            model+"MultiplayerVehicle.scn",model+"video_lcd.bik",@"GameData\Talent\Test\driver.rcd"};
        var expected = paths.Concat(extra).ToHashSet(StringComparer.OrdinalIgnoreCase);
        paths = EventPack.Select(source,mod,track,[car]);
        check(expected.SetEquals(paths) && !RfFilter.Drivable("Pace_Car") && !RfFilter.Drivable("2005 PaceCar NO_AI"),
            "Only the series safety car and its assets accompany the drivers, menus and showroom");
        string zip = Path.Combine(folder,"event.zip");
        EventPack.Write(source,"TEST",paths,zip,default);
        using var service = new EventTransfer(zip,0,"Race123",false,IPAddress.Loopback);
        var room = new LanRoom(Guid.NewGuid(),"D3D9/1.255","Test",34397,"TEST","MILLS_LONG","Practice",8,true,true,
            CarFilter:"|RC2", Offer:service.Offer);
        check(room.Valid && !(room with {Started=false}).Valid && !(room with { Offer=service.Offer! with {Bytes=-1}}).Valid,
            "Sharing needs a running server and a bounded offer");
        async Task Get(string name, string password) => await EventTransfer.Receive(service.Offer!,IPAddress.Loopback,service.Port,
            password,Path.Combine(folder,name),default);
        try { await Get("bad.zip","Wrong"); check(false,"Refuse wrong sharing password"); }
        catch (IOException) { check(true,"Wrong sharing password rejected"); }
        check(!EventPack.Allowed(@"GameData\Vehicles\RC2\plugin.dll","TEST"),
            "Never install code from the server");
        await Get("download.zip","Race123");
        var received = Path.Combine(folder,"download.zip");
        check(SafeFiles.Sha256(received)==service.Offer!.Sha256,"Password-protected direct ZIP transfer and SHA-256");
        var client = Directory.CreateDirectory(Path.Combine(folder,"client")).FullName;
        File.WriteAllBytes(Path.Combine(client,"rFactor.exe"),[]);
        var plan = ModArchiveInstaller.Inspect(received,folder,EventPack.Limits);
        try
        {
            try { EventPack.Review(plan with {ArchiveSha256=SafeFiles.Sha256("Other data"u8)},client,room);
                  check(false,"Modified ZIP rejected"); }
            catch(IOException) { check(true,"Modified ZIP rejected before installation"); }
            try { EventPack.Review(plan,client,room with {CarFilter="|RC1"}); check(false,"Other class rejected"); }
            catch(IOException) { check(true,"Reject cars outside the advertised classes"); }
            try { EventPack.Review(plan with { Files=plan.Files.Where(f=>!f.TargetPath.EndsWith("Kodi_60.veh",StringComparison.OrdinalIgnoreCase)).ToArray() },client,room);
                  check(false,"Safety-only event refused"); }
            catch(IOException) { check(true,"An approved safety car cannot substitute for a playable car"); }
            var unexpected = model+@"Pace\Another.veh";
            File.WriteAllText(Path.Combine(plan.StagingFolder,unexpected),"Classes=PaceCar");
            try { EventPack.Review(plan with { Files=[..plan.Files,new ModArchiveFile(unexpected,unexpected,15)] },client,room);
                  check(false,"Unexpected safety car refused"); }
            catch(IOException) { check(true,"The guest only accepts the declared safety car"); }
            foreach (var outside in new[]{@"UIData\UI.OSC",@"UIData\Unrelated\UI.OSC",menu+"plugin.dll",model+"Other.scn",model+"intro.bik",circuit+"2.scn"})
            {
                var injected = new ModArchiveFile(outside,outside,1);
                try { EventPack.Review(plan with {Files=[..plan.Files,injected]},client,room); check(false,"Out-of-scope archive entry refused"); }
                catch(IOException) { check(true,"Reject unrelated UI, code, vehicle scenes and extra tracks"); }
            }
            foreach (var missing in new[]{terrain,archive,mesh,circuit+".aiw",menu+"UI.OSC",menu+"menu.mas",showroom,prop})
            {
                try { EventPack.Review(plan with {Files=plan.Files.Where(f=>!f.TargetPath.Equals(missing,StringComparison.OrdinalIgnoreCase)).ToArray()},client,room);
                      check(false,"Incomplete event rejected"); }
                catch(IOException e) { check(e.Message.Contains(Path.GetFileName(missing),StringComparison.OrdinalIgnoreCase),
                    "Incomplete event names the missing file before installation"); }
            }
            check(EventPack.Review(plan,client,room).NewCount==paths.Length,"Inspect before installing files");
            var vulkan = room with {Engine=RoomOccupancy.Stock081};
            var dataOnly = Path.Combine(folder,"open");
            Directory.CreateDirectory(Path.Combine(dataOnly,"GameData"));
            Directory.CreateDirectory(Path.Combine(dataOnly,"UIData"));
            File.WriteAllText(Path.Combine(dataOnly,@"UIData\UI.OSC"),"");
            check(vulkan.Valid && (vulkan with {Port=0}).ValidSummary &&
                EventPack.Review(plan,dataOnly,vulkan).NewCount == paths.Length,
                "Open-rFactor accepts a verified event in a separate data-only installation");
            EventPack.InstallOpen(plan,dataOnly,vulkan,default);
            var package = EventPack.OpenPackage(dataOnly,plan);
            check(File.Exists(package) && !File.Exists(Path.Combine(dataOnly,prefix+"Kodi_60.veh")),
                "Open event installs as one Mods ZIP without writing loose files");
            try { EventPack.InstallOpen(plan,dataOnly,vulkan,default); check(false,"Existing ZIP preserved"); }
            catch(IOException) { check(true,"An existing Open-rFactor package is never overwritten"); }
            var name = Path.GetFileName(package);
            check(Modern.MultiplayerPage.ReadMap(dataOnly,Path.Combine(dataOnly,circuit+".aiw"),name)?.Bounds is { Width:7, Height:2 },
                "The server preview reads a mounted event ZIP without installing loose files");
            var series = OpenCatalog.Read(["V\t2\tBridge","S\tTest.rfm\tTest","A\t"+name+"\t",
                $"C\t{prefix}Kodi_60.veh\tKodi\t\t\tTest.rfm\tKodi\tRC2 Rayzor\t\t{name}",
                $"T\t{circuit}.gdb\tMills\t\t\tTest.rfm\t\t\t\t{name}","E\t1\t"]).Series.Single();
            using (var mounts = new EventMounts(dataOnly))
            {
                var openPaths = EventPack.SelectOpen(dataOnly,series,series.Tracks.Single(),series.Cars.ToArray(),mounts,default);
                check(paths.SequenceEqual(openPaths,StringComparer.OrdinalIgnoreCase),
                    "Mounted series, car and track re-export only the same eligible event files");
                EventPack.Write(dataOnly,"TEST",openPaths,Path.Combine(folder,"shared-again.zip"),default,mounts);
                try { mounts.Load([@"..\outside.zip"],default); check(false,"Outside source refused"); }
                catch(IOException) { check(true,"Mounted archive names cannot escape Mods"); }
            }
            var oldTrack = track with {GdbPath=Path.Combine(client,circuit+".gdb")};
            Directory.CreateDirectory(Path.GetDirectoryName(oldTrack.GdbPath)!);
            File.Copy(track.GdbPath,oldTrack.GdbPath);
            try { EventPack.CheckTerrain(client,oldTrack); check(false,"Incomplete installed layout rejected"); }
            catch(IOException e) { check(e.Message.Contains("shared.tdf"),"An existing layout can still need a terrain download"); }
            var receipt = ModArchiveInstaller.Install(plan,client,Path.Combine(folder,"receipts"),newFilesOnly:true);
            EventPack.CheckTerrain(client,oldTrack);
            check(EventPack.Review(plan,client,room).NewCount==0 && receipt.Files.Count==paths.Length-1 &&
                File.ReadAllText(Path.Combine(client,terrain))==File.ReadAllText(Path.Combine(source,terrain)),
                "Install missing event files once and preserve the existing layout");
            File.WriteAllText(Path.Combine(client,prefix+"Kodi_60.dds"),"other");
            try { EventPack.Review(plan,client,room); check(false,"Conflict refused"); }
            catch(IOException) { check(true,"Conflicting local files prevent installation"); }
        }
        finally { ModArchiveInstaller.DeleteStaging(plan); }
    }

    private static void Occupancy(LanRoom room, Action<bool,string> check)
    {
        check((room with { Connected=null }).Slots == "—/6" && (room with { Connected=0 }).Slots == "0/6" &&
            !(room with { Connected=7 }).Valid && !(room with { Region="Some city" }).Valid &&
            !(room with { EdgePing=0 }).Valid, "Unknown counts are distinct from zero and invalid metadata is rejected");

        var classic = room with { Engine="D3D9/1.255" };
        byte[] status = new byte[623];
        "rFactor\0"u8.CopyTo(status);
        new byte[] {0xa4,0x8a,0x40,0x8a}.CopyTo(status,21); // game 35492, query 35392
        status[207] = 1;
        status[208] = 6;
        status[209] = 2;
        check(RoomOccupancy.Parse(classic,[],status) == 1 && RoomOccupancy.Parse(classic,[],status[..209]) == null &&
            RoomOccupancy.Parse(classic with { Port=34397 },[],status) == null, "Dedicated status excludes AI and checks the port pair");

        byte[] query = new byte[29], info = new byte[78];
        "ORFN\x18\0\x02"u8.CopyTo(info);
        info[22] = 54;
        query[24] = info[24] = 17;
        new byte[] {2,65,66,1,67,2,68,69,1,70}.CopyTo(info,28);
        new byte[] {0xa4,0x8a,1,0,6,2}.CopyTo(info,70);
        check(RoomOccupancy.Parse(room,query,info) == 2 && RoomOccupancy.Parse(room,new byte[29],info) == null &&
            RoomOccupancy.Parse(room,query,info[..75]) == null, "Open-rFactor status checks the echoed nonce and payload length");
        info[75] = 7;
        check(RoomOccupancy.Parse(room,query,info) == null, "Impossible driver counts are unavailable");
        info[28] = 255;
        check(RoomOccupancy.Parse(room,query,info) == null, "Malformed Open-rFactor text lengths are bounded");

        // INFO from the unmodified Windows 0.8.1 server, through the server flags.
        var source = new IPEndPoint(IPAddress.Loopback,34305);
        var native = new byte[162];
        var request = RoomOccupancy.OpenQuery();
        "ORFN\x18\0\x02"u8.CopyTo(native);
        native[22] = (byte)(native.Length - 24);
        request.AsSpan(24,4).CopyTo(native.AsSpan(24));
        "\u000cOpen-rFactor\u0011SRGrandPrix05.rfm\nMILLS_LONG\u0010unofficial build"u8.CopyTo(native.AsSpan(28));
        Convert.FromHexString("4b8f3e360e0f03441bc33ce8c795055786b7829fb7d3a2e4d89b05c79247c175").CopyTo(native,87);
        new byte[] {0x65,0x86,1,0,16,1}.CopyTo(native,119);
        native[160] = 0x6e;
        native[161] = 0x7a;
        var found = RoomOccupancy.OpenServer(source,request,native);
        check(found is { Started:true, Locked:true, Seats:16, Connected:1, Port:34405, Weekend:"Practice" } &&
            found.Problem(RoomOccupancy.Stock081,[("SRGrandPrix05.rfm","MILLS_LONG.gdb")]) == null &&
            found.Id == RoomOccupancy.OpenServer(source,request,native)?.Id, "Stock LAN listing maps to the compatible 64-bit engine");
        check(RoomOccupancy.OpenServer(new(source.Address,34304),request,native) == null &&
            RoomOccupancy.OpenServer(source,request,native[..^1]) == null, "Native LAN rejects inconsistent endpoints and truncated replies");
        native[87] ^= 1;
        check(RoomOccupancy.OpenServer(source,request,native) == null, "Same protocol with different simulation is incompatible");
        native[87] ^= 1;
        native[4] = 22;
        check(RoomOccupancy.OpenServer(source,request,native) == null, "Protocol 22 is not advertised as a 0.8.1 server");
    }

    private sealed class TestDirectory : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method,string? Key,string? Data)> Calls = [];
        public int Sessions;
        public bool Expired;
        public string Address = "192.0.2.1";
        private string current = "";
        private int sequence;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string Header(string name) => request.Headers.TryGetValues(name,out var values) ? values.Single() : "";
            var pub = Header("X-RF-Key");
            if (request.Headers.UserAgent.ToString() != "rFactor1VR/" + BuildInfo.Version)
                throw new InvalidDataException("Missing or incorrect directory User-Agent.");
            var seq = Header("X-RF-Sequence");
            var owner = Header("X-Room-Key");
            var auth = request.Headers.Authorization?.Parameter ?? "";
            var path = request.RequestUri!.AbsolutePath;
            var data = request.Content == null ? "" : await request.Content.ReadAsStringAsync(token);
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(pub),out _);
            var message = string.Join('\n',"rfactor1vr/1",request.Method.Method,path,pub,auth,seq,owner,data);
            if (!key.VerifyData(Encoding.UTF8.GetBytes(message),Convert.FromBase64String(Header("X-RF-Signature")),HashAlgorithmName.SHA256))
                throw new InvalidDataException("Invalid directory request signature.");
            if (path == "/v1/session" && request.Method == HttpMethod.Post && seq == "0" && auth == "" && owner == "")
            {
                Sessions++;
                current = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                sequence = 0;
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new {Token=current,Seconds=900})) };
            }
            if (Expired || current.Length == 0 || current != auth || int.Parse(seq) != ++sequence)
            {
                Expired = false;
                return new(HttpStatusCode.Unauthorized);
            }
            Calls.Add((request.Method,owner,data));
            var json = "{}";
            if (request.Method == HttpMethod.Get)
            {
                var room = JsonSerializer.Deserialize<LanRoom>(Calls[0].Data!)!;
                json = path == "/v1/rooms" ? JsonSerializer.Serialize(new[] {room with {Port=0,Region="EU",EdgePing=17},room,
                    room with {Port=0,Started=false},room with {Port=0,Started=false,Connected=null,Ready=1}}) :
                    path == "/v1/rooms/"+room.Id || path == "/v1/rooms/"+room.Id+"/lobby" ?
                        JsonSerializer.Serialize(new {Address,room.Port}) : "{}";
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }

    private static async Task DirectoryLoop(LanRoom room, Action<bool,string> check)
    {
        var handler = new TestDirectory();
        using var http = new HttpClient(handler);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var client = new DirectorySession(http,key);
        var directory = new InternetRooms(room.Port,client);
        var posted = new TaskCompletionSource();
        directory.Publish(room,_ => posted.TrySetResult());
        await posted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var list = await InternetRooms.Browse(CancellationToken.None,client);
        var calls = handler.Calls;
        check(list is [{ Internet:true,Address:"" }, { Internet:true, Address:"",Room.Started:false }] &&
              list[0].Room == (room with { Port=0,Region="EU",EdgePing=17 }) && calls.Count == 2 &&
              handler.Sessions == 1 && calls[0].Method == HttpMethod.Put && calls[0].Key?.Length == 64 &&
              calls[1].Key == "" && !calls[0].Data!.Contains(calls[0].Key!), "Authenticated browse never resolves an address or shares host credentials");
        handler.Expired = true;
        var target = await InternetRooms.Resolve(room.Id,CancellationToken.None,client);
        check(target.Endpoint == "192.0.2.1:"+room.Port && handler.Sessions == 2 && calls[2].Key == "", "Join transparently renews expired credentials");
        check(await InternetRooms.Resolve(room.Id,CancellationToken.None,client,waiting:true)==target && calls[^1].Key=="",
            "Explicit waiting-lobby resolution is signed without host credentials");
        foreach (var ip in new[] {"127.0.0.1","10.0.0.1","100.65.0.1","::1","224.1.1.1"})
        {
            handler.Address = ip;
            try { await InternetRooms.Resolve(room.Id,CancellationToken.None,client); check(false,"Rejected "+ip); }
            catch (HttpRequestException) { check(true,"Rejected "+ip); }
        }
        posted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = room with { Started=false, Ready=1, Connected=null, Offer=null, LobbyCertificate=new string('A',64) };
        directory.Publish(waiting,_=>{});
        await posted.Task.WaitAsync(TimeSpan.FromSeconds(4));
        check(calls[^1].Method==HttpMethod.Put && calls[^1].Key==calls[0].Key &&
            JsonSerializer.Deserialize<LanRoom>(calls[^1].Data!) == waiting,
            "A stopped game downgrades its Internet listing immediately under the original room key");
        posted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        directory.Publish(room,_=>{});
        await posted.Task.WaitAsync(TimeSpan.FromSeconds(4));
        check(calls[^1].Key==calls[0].Key && JsonSerializer.Deserialize<LanRoom>(calls[^1].Data!)==room,
            "A retry can reopen the same Internet listing");
        await directory.Close();
        check(calls[^1].Method == HttpMethod.Delete && calls[^1].Key == calls[0].Key, "Withdrawal keeps ownership across token renewal");
    }

    private static void Coop(string data,Action<bool,string> check)
    {
        var results = Directory.CreateDirectory(Path.Combine(data,"co-op")).FullName;
        var path = Path.Combine(results,"standings.json");
        var c = new Championship("Two rounds","WRC_SUBARU.rfm","car.veh",[10,6],null,
            [new("Toban.scn"),new("Mills.scn")],DateTimeOffset.UtcNow);
        Championships.Save([c],path);
        var run = new CoopChampionship(path,results,c,"Test room","Toban Raceway Park Short",false);
        var bytes = ResultsTests.Fixture(started:DateTimeOffset.UtcNow.ToUnixTimeSeconds()-2000,trailingByte:false);
        var xml = Encoding.UTF8.GetString(bytes).Replace("<RaceResults>","<RaceResults><ServerName>Test room</ServerName><Dedicated>1</Dedicated>");
        var result = RaceResults.Parse(Encoding.UTF8.GetBytes(xml),"test.xml")!;
        check(run.Find([result with { ServerName = "Other" },result with { Course = "Other" },result with { OpenRFactorResult=true }]) == null,
            "Offline, unrelated and cross-engine results cannot score");
        File.WriteAllText(Path.Combine(results,"race.xml"),xml);
        var message = run.Finish();
        var stored = Championships.Load(path).Single();
        check(stored.NextRound == 1 && stored.Standings(multiplayer:true).Count == 2 && CoopRound.Next(stored).Track == "Mills.scn" &&
              stored.Standings(multiplayer:true)[0].Points == 10, "Host classification advances the saved co-op schedule. " + message);
        run.Finish();
        check(Championships.Load(path).Single().Raced == 1 && CoopChampionship.Copy(stored,"New").Raced == 0 &&
            c.Raced == 0, "Co-op result cannot be counted twice or change offline standings");
    }
}
