namespace RFactor1VR.Modern;

using System.Windows;
using System.Windows.Controls;

internal sealed partial class OpenRFactorPages
{
    internal string SeasonsPath() => Path.Combine(Install.Folder, "championships", ProfileName() + ".json");
    internal string RoundLayout(CoopRound stage)
    {
        var group = library?.Series.FirstOrDefault(s => s.Item.Id == stage.Series);
        var layout = group?.Tracks.FirstOrDefault(t => t.Id == stage.Track && t.Mount == stage.Mount);
        if (layout == null || !group!.Cars.Any(c => c.Id == stage.Car))
            throw new IOException("Read content to locate the co-op series, car and track.");
        return ResultsLayout(layout);
    }

    private void BuildChampionships()
    {
        List<Championship> Seasons() => Championships.Load(SeasonsPath());
        var page = Page("Championships", "Championships");
        var seasons = Ui.Combo("OpenSeason");
        seasons.Width = 340;
        var create = Ui.Button("New…", "OpenNewSeason");
        var rename = Ui.Button("Rename…", "OpenRenameSeason");
        var delete = Ui.Button("Delete", "OpenDeleteSeason");
        var summary = Ui.Hint("");
        var scoring = Ui.Combo("OpenScoring");
        scoring.ItemsSource = PointsSystem.All;
        bool showingPoints = false;
        var useRace = Ui.Button("Use Quick drive's race settings", "OpenUseRace");
        var raceSummary = Ui.TextLabel("");
        var next = Ui.Button("Start round", "OpenDriveRound");
        var nextVr = Ui.Button("Start round in VR", "OpenDriveRoundVr");
        next.SetResourceReference(FrameworkElement.StyleProperty, "Launch");
        nextVr.SetResourceReference(FrameworkElement.StyleProperty, "LaunchPrimary");
        page.Add(new SectionHeading("Championship"));
        page.Add(Ui.Row(seasons, create, rename, delete));
        page.Add(summary);
        Add(page, "Points", scoring);
        Add(page, "Race settings", raceSummary);
        var useAll = Ui.Button("Apply to all remaining rounds", "OpenUseRaceAll");
        page.Add(Ui.Row(useRace, useAll));
        page.Add(Ui.Row(nextVr, next));
        page.Add(Ui.Hint("New championships use the car and series on Quick drive. Each round keeps its own time, weather and race settings."));

        page.Add(new SectionHeading("Rounds"));
        var layouts = Ui.Combo("OpenRoundTrack");
        layouts.Width = 340;
        var add = Ui.Button("Add round", "OpenAddRound");
        page.Add(Ui.Row(layouts, add));
        var roundsList = ModernWindow.RoundsTable();
        roundsList.Height = 230;
        page.Add(roundsList);
        var removeRound = Ui.Button("Remove", "OpenRemoveRound");
        var up = Ui.Button("Move up", "OpenRoundUp");
        var down = Ui.Button("Move down", "OpenRoundDown");
        var clear = Ui.Button("Clear result", "OpenClearResult");
        page.Add(Ui.Row(removeRound, up, down, clear));
        page.Add(new SectionHeading("Championship standings"));
        var standings = ModernWindow.StandingsTable();
        standings.Height = 270;
        page.Add(standings);
        page.Add(new SectionHeading("Round result"));
        var resultList = ModernWindow.RoundTable();
        resultList.Height = 270;
        page.Add(resultList);

        Championship? SelectedSeason() => seasons.SelectedItem as Championship;
        void ShowRound()
        {
            var c = SelectedSeason();
            var index = roundsList.SelectedIndex;
            var round = index < 0 ? null : c?.Rounds.ElementAtOrDefault(index);
            var settings = round?.OpenSettings;
            raceSummary.Text = settings == null ? "—" :
                $"{settings.Minutes/60:00}:{settings.Minutes%60:00} · {settings.Laps} laps · {settings.Opponents} opponents · {weather.Items[Math.Clamp(settings.Weather,0,4)]}";
            resultList.Fill(ModernWindow.ResultRows(c, round?.Result));
            useRace.IsEnabled = round is { Result: null };
            removeRound.IsEnabled = round != null;
            up.IsEnabled = round != null && index > 0;
            down.IsEnabled = round != null && index + 1 < c!.Rounds.Count;
            clear.IsEnabled = round?.Result != null;
        }
        void ShowSeason()
        {
            var c = SelectedSeason();
            var group = library?.Series.FirstOrDefault(s => s.Item.Id == c?.Mod);
            next.IsEnabled = c is { NextRound: >= 0 } && group != null;
            nextVr.IsEnabled = next.IsEnabled && supportsVr;
            next.Text = c is { NextRound: >= 0 } ? $"Start round {c.NextRound + 1}" : "Start round";
            nextVr.Text = next.Text + " in VR";
            rename.IsEnabled = delete.IsEnabled = c != null;
            useAll.IsEnabled = c is { NextRound: >= 0 };
            summary.Text = c == null ? "New… starts a championship with the series and car chosen on Quick drive." :
                $"{group?.Item.ToString() ?? c.Mod} · {group?.Cars.Find(v => v.Id == c.Car)?.ToString() ?? Path.GetFileName(c.Car)} · {c.Raced} of {c.Rounds.Count} races completed";
            showingPoints = true;
            scoring.SelectedItem = PointsSystem.All.FirstOrDefault(p => c != null && p.Points.SequenceEqual(c.Points)) ?? PointsSystem.All[0];
            showingPoints = false;
            layouts.ItemsSource = group?.Tracks.OrderBy(t => t.Label).ToList();
            layouts.SelectedItem = group?.Tracks.FirstOrDefault(t => t == ContentItem(track));
            if (layouts.SelectedIndex < 0 && layouts.Items.Count > 0) layouts.SelectedIndex = 0;
            add.IsEnabled = layouts.IsEnabled = layouts.Items.Count > 0 && c != null && c.Rounds.Count < Championship.RoundLimit;
            var rows = new List<ListRow>();
            if (c != null) for (int i = 0; i < c.Rounds.Count; ++i)
            {
                var round = c.Rounds[i];
                var label = group?.Tracks.FirstOrDefault(t => t.Id == round.Track && (round.OpenSettings == null || t.Mount == round.OpenSettings.Mount))?.Label;
                var result = round.Result;
                var player = result?.Player;
                var row = ListRow.Of(i, ((i+1).ToString(), i), (label ?? Path.GetFileNameWithoutExtension(round.Track), null),
                    (result?.Winner?.Name ?? "", null), (player == null ? "" : result!.PlaceText(player), null),
                    (player == null ? "" : result!.Points(player, c.Points).ToString(), null),
                    (result?.Started.LocalDateTime.ToString("g") ?? (i == c.NextRound ? "Next" : ""), null));
                row.Bold = i == c.NextRound;
                rows.Add(row);
            }
            roundsList.Fill(rows);
            roundsList.SelectedIndex = c?.NextRound ?? -1;
            standings.Fill(ModernWindow.StandingRows(c?.Standings() ?? []));
            ShowRound();
        }
        void Refresh(string? name = null)
        {
            name ??= SelectedSeason()?.Name;
            bool ready = valid && ActiveProfile != null;
            var items = ready ? Seasons() : [];
            seasons.ItemsSource = items;
            seasons.SelectedItem = items.Find(c => c.Name == name) ?? items.FirstOrDefault();
            create.IsEnabled = ready && ContentItem(car) != null && ContentItem(track) != null;
            ShowSeason();
        }
        refreshLibrary["Championships"] = () => Refresh();
        seasons.SelectionChanged += (_, _) => ShowSeason();
        roundsList.SelectionChanged += (_, _) => ShowRound();
        void Keep(Championship c, string? oldName = null)
        {
            Championships.Save(Championships.Replace(Seasons(),c,oldName),SeasonsPath());
            Refresh(c.Name);
        }
        void EditRound(int step = 0, bool remove = false, bool clear = false)
        {
            int index = roundsList.SelectedIndex;
            if (index < 0 || SelectedSeason() is not { } season || index >= season.Rounds.Count) return;
            var rounds = season.Rounds.ToList();
            var round = rounds[index];
            if (remove || clear)
            {
                if (clear && round.Result == null) return;
                if (!ModernDialog.Confirm(Window.GetWindow(page),
                    $"{(remove ? "Remove round" : "Clear the result of round")} {index + 1} from {season.Name}?", "Championship", remove ? "Remove" : "Clear")) return;
                if (remove) rounds.RemoveAt(index);
                else rounds[index] = round with { Result = null, Launched = null };
            }
            else if (step != 0)
            {
                if (index + step < 0 || index + step >= rounds.Count) return;
                rounds.RemoveAt(index);
                rounds.Insert(index + step, round);
            }
            else
            {
                if (round.Result != null) throw new IOException("Clear the result before changing this round.");
                var drive = Values() with { Track = round.Track, TrackMount = round.OpenSettings?.Mount ?? "" };
                rounds[index] = OpenRoundSettings.From(drive);
            }
            Keep(season.WithRounds(rounds));
            roundsList.SelectedIndex = Math.Min(index + step, rounds.Count - 1);
        }
        up.Click += (_, _) => Try(() => EditRound(-1));
        down.Click += (_, _) => Try(() => EditRound(1));
        removeRound.Click += (_, _) => Try(() => EditRound(remove:true));
        clear.Click += (_, _) => Try(() => EditRound(clear:true));
        useRace.Click += (_, _) => Try(() => EditRound());
        useAll.Click += (_, _) => Try(() => {
            if (SelectedSeason() is not { } season || !ModernDialog.Confirm(Window.GetWindow(page),
                "Replace time, weather and race rules for all unraced rounds with Quick drive settings?", "Race settings")) return;
            var drive = Values();
            Keep(season.WithRounds(season.Rounds.Select(r => r.Result != null ? r :
                OpenRoundSettings.From(drive with { Track = r.Track, TrackMount = r.OpenSettings?.Mount ?? "" }))));
        });
        scoring.SelectionChanged += (_, _) => Try(() => {
            if (showingPoints) return;
            if (SelectedSeason() is { } c && scoring.SelectedItem is PointsSystem points) Keep(c with { Points = points.Points });
        });
        rename.Click += (_, _) => Try(() => {
            if (SelectedSeason() is not { } c) return;
            var name = ModernDialog.AskName(Window.GetWindow(page), "Championship", "Name", c.Name, Championship.NameLimit)?.Trim();
            if (string.IsNullOrEmpty(name) || name == c.Name) return;
            if (Championships.Find(Seasons(), name) is { } other && other.Name != c.Name) throw new IOException("A championship already uses that name.");
            Keep(c with { Name = name }, c.Name);
        });
        delete.Click += (_, _) => Try(() => {
            if (SelectedSeason() is not { } c || !ModernDialog.Confirm(Window.GetWindow(page),
                $"Delete {c.Name} and its standings?", "Championship", "Delete")) return;
            Championships.Save(Seasons().Where(s => s.Name != c.Name).ToList(), SeasonsPath());
            Refresh();
        });
        create.Click += (_, _) => Try(() => {
            var drive=Values();
            if(drive.Car.Length==0 || drive.Track.Length==0) throw new IOException("Choose a series, car and track first.");
            var name=ModernDialog.AskName(Window.GetWindow(page),"Championship","Name","",Championship.NameLimit)?.Trim();
            if(string.IsNullOrWhiteSpace(name)) return;
            if(Championships.Find(Seasons(),name)!=null) throw new IOException("A championship already uses that name.");
            Keep(new Championship(name,drive.Series,drive.Car,((PointsSystem)scoring.SelectedItem).Points,null,[OpenRoundSettings.From(drive)],DateTimeOffset.UtcNow));
        });
        add.Click += (_, _) => Try(() => {
            if (SelectedSeason() is not { } c || layouts.SelectedItem is not OpenItem layout || c.Rounds.Count >= Championship.RoundLimit) return;
            var drive = Values() with { Track = layout.Id, TrackMount = layout.Mount };
            Keep(c.WithRounds(c.Rounds.Append(OpenRoundSettings.From(drive))));
            roundsList.SelectedIndex = c.Rounds.Count;
        });
        async Task DriveRound(bool vr) {
            if(Busy || !valid || SelectedSeason() is not {} c || c.NextRound<0) return;
            var index=c.NextRound;
            try {
                if(series.Items.OfType<OpenSeries>().FirstOrDefault(s=>s.Item.Id==c.Mod) is not {} group)
                    throw new IOException("Read content to locate the championship series.");
                series.SelectedItem=group;
                var settings=c.Rounds[index].OpenSettings;
                var layout=group.Tracks.FirstOrDefault(t=>t.Id==c.Rounds[index].Track && (settings==null || settings.Mount==t.Mount));
                var vehicle=group.Cars.FirstOrDefault(v=>v.Id==c.Car);
                if(vehicle==null || layout==null) throw new IOException("This round’s car or layout is unavailable.");
                Ui.SelectValue(track,OpenRFactor.ContentKey(root.Text,layout.Id,true,layout.Mount));
                Ui.SelectValue(car,OpenRFactor.ContentKey(root.Text,vehicle.Id,false,vehicle.Mount));
                Ui.SelectValue(mode,"race");
                if(settings!=null) {
                    time.Value=settings.Minutes;
                    LoadRules(settings.Rules);
                    weather.SelectedIndex=Math.Clamp(settings.Weather,0,4);
                    speed.Value=settings.Scale;
                    laps.Value=settings.Laps;
                    opponents.Value=settings.Opponents;
                }
                if(vr ? !VrReady : !Ready) throw new IOException("Check the installation and player profile in Quick Drive.");
                var rounds=c.Rounds.ToList();
                rounds[index]=rounds[index] with {Launched=DateTimeOffset.UtcNow};
                c=c.WithRounds(rounds); Keep(c);
                await Run(false,vr);
                var personal=new ResultsLibrary(openResults.Files.Where(f=>string.Equals(f.PlayerFile,ProfileName(),StringComparison.OrdinalIgnoreCase)).ToList());
                var attached=c.Attach(personal,id=>group.Tracks.FirstOrDefault(t=>t.Id==id) is {} t ? ResultsLayout(t) : null);
                if (attached.Attached.Count > 0) Keep(attached.Updated);
                else
                {
                    rounds[index] = rounds[index] with { Launched = null };
                    Keep(c.WithRounds(rounds));
                }
            } catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException) { Report(e.Message); }
        }
        next.Click+=async (_,_)=>await DriveRound(false);
        nextVr.Click+=async (_,_)=>await DriveRound(true);
    }
}
