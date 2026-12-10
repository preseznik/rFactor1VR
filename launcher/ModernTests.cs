namespace RFactor1VR;

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RFactor1VR.Modern;

// The Modern interface (Modern/): the window builds every page under its group, keeps the shared
// settings, collapsed sections and window size, and with an install fills Quick drive, the Cars and
// Tracks browsers and the other pages from the same data as the Classic window. Each page is rendered
// into <output>\modern\<page>.png to look at. Nothing here starts rFactor or another process.
internal static class ModernTests
{
    private static readonly string[] Pages =
        ["Drive", "Championships", "Times", "Statistics", "Cars", "Tracks", "Mods", "Setups", "Replays", "Video", "VR", "Controls", "Advanced", "Logs"];

    public static void Run(string output, string? game, Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        // As at a real start (Program.RunModern): no synchronization context until the window installs its own.
        SynchronizationContext.SetSynchronizationContext(null);
        var shots = Directory.CreateDirectory(Path.Combine(output, "modern")).FullName;
        try
        {
            Interface(check);
            Empty(shots, check);
            if (game is not null)
            {
                WithInstall(shots, game, check);
                RoundRacedWhileClosed(game, check);
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    // Which interface opens: the Modern one, unless the Classic one was chosen.
    private static void Interface(Action<bool, string> check)
    {
        check(!new Choices().ClassicInterface, "the Modern interface is the default");
        LauncherSettings.Save(new Choices(ClassicInterface: true, ModernInterface: false));
        check(LauncherSettings.Load() is { ClassicInterface: true, ModernInterface: false }, "the interface choice and the Classic style are saved");
        File.Delete(LauncherSettings.SettingsPath);
        check(!LauncherSettings.Load().ClassicInterface, "settings from before the Modern interface open it");
    }

    private static ModernWindow Open()
    {
        var window = new ModernWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        Pump(() => false, 300);
        return window;
    }

    // No install: every page is there, under its group, with collapsible sections that are remembered.
    private static void Empty(string shots, Action<bool, string> check)
    {
        LauncherSettings.Save(new Choices(Runtime: OpenXrRuntimes.SteamVr, Mirrors: 2, PadRumble: 150, Start: StartModes.Race, VrResolutionPercent: 80));
        File.Delete(LauncherSettings.WindowPath);
        var window = Open();
        try
        {
            check(SynchronizationContext.Current is DispatcherSynchronizationContext, "the Modern window brings its own synchronization context, so its awaits come back to its thread");
            check(window.PageKeys.SequenceEqual(Pages), "the Modern window has every page: " + string.Join(", ", window.PageKeys));
            check(window.CurrentPage == "Drive", "it opens on Quick drive");
            check(window.SectionHeadings.Count >= 20 && window.SectionHeadings.Select(h => h.Title).Distinct().Count() == window.SectionHeadings.Count,
                $"its pages have collapsible sections with unique titles ({window.SectionHeadings.Count})");
            foreach (var key in Pages)
            {
                window.ShowPage(key);
                check(window.CurrentPage == key && window.Content is Grid, $"page {key} opens");
            }
            var current = window.CurrentChoicesForTest();
            check(current is { Runtime: OpenXrRuntimes.SteamVr, Mirrors: 2, PadRumble: 150, Start: StartModes.Race, ClassicInterface: false, VrResolutionPercent: 80 },
                "the window shows the saved settings and keeps them");
            var resolution = window.FindForTest<Modern.ValueSlider>("VrResolution");
            var resolutionShown = resolution is { Value: 80 };
            if (resolution is not null)
            {
                resolution.Value = 83;
                var snapped = resolution.Value;
                resolution.Editor.Value = 121; // a drag between steps
                var dragged = resolution.Value;
                resolution.Value = 400;
                var top = resolution.Value;
                resolution.Value = 80;
                check(resolutionShown && snapped == 85 && dragged == 120 && top == Choices.MaxVrResolution && resolution.Editor.TickPlacement == System.Windows.Controls.Primitives.TickPlacement.BottomRight,
                    $"VR resolution is a slider in 5% steps from 50% to 150%, with ticks (80, 83 → {snapped}, drag 121 → {dragged}, 400 → {top})");
            }
            else check(false, "VR resolution is a slider");
            foreach (var name in new[] { "Install", "Profile", "Mod", "Car", "Track", "LaunchVR", "Launch", "Runtime", "ReplayRecord", "SetupsList", "ModList", "RecenterShortcut",
                         "PanelKey0", "VideoResolution", "Championship", "CarsTiles", "TracksTiles", "LogText" })
                check(window.FindForTest<FrameworkElement>(name) is not null, $"the control {name} is there under its Classic name");
            check(window.FindForTest<Button>("LaunchVR") is { IsEnabled: false }, "without an install nothing can be launched");

            var recording = window.SectionHeadings.Single(h => h.Title == "Recording");
            recording.Collapsed = true;
            check(window.WindowPreferences.Collapsed().Contains("Recording"), "a collapsed section is remembered");
            window.Width = 1300;
            Pump(() => false, 100);
        }
        finally { window.Close(); }
        check(LauncherSettings.LoadWindow() is { Width: 1300 } saved && saved.Collapsed().Contains("Recording"), "the window size and collapsed sections are saved");
        var reopened = Open();
        try
        {
            check(reopened.SectionHeadings.Single(h => h.Title == "Recording").Collapsed && Math.Abs(reopened.Width - 1300) < 1,
                "reopened, the window has its size and the section stays collapsed");
            reopened.ApplyCollapsedSections(null);
            check(!reopened.SectionHeadings.Any(h => h.Collapsed), "sections open again");
            Render(reopened, Path.Combine(shots, "empty-drive.png"));
        }
        finally { reopened.Close(); }
    }

    // Quick drive's find boxes (ProJict ce872eed): the words typed drop down the matching cars, by name or
    // what else is known of them; a pick selects it in the list, which itself keeps every car.
    private static void FindOnQuickDrive(string shots, ModernWindow window, DriveContent content, ComboBox car, ComboBox track, Action<bool, string> check)
    {
        var card = window.DriveCardControlForTest(false)!;
        var all = car.Items.Count;
        var before = car.SelectedItem as Option;
        var target = car.Items.OfType<Option>().LastOrDefault(o => !ReferenceEquals(o, before));
        if (target is null) { check(false, "Quick drive lists at least two cars to find"); return; }
        var words = content.SearchText(target.Value, false);
        var team = content.CarEntries.FirstOrDefault(e => e.Path.Equals(target.Value, StringComparison.OrdinalIgnoreCase))?.Car.Team ?? "";
        card.Find.Text = target.Label.ToUpperInvariant();
        Pump(() => false, 50);
        var found = card.Matches.Items.OfType<Option>().ToList();
        check(card.MatchesShown && found.Contains(target) && found.All(o => DriveSearch.Matches(o, DriveSearch.Words(target.Label), content.SearchText(o.Value, false))) &&
              car.Items.Count == all && ReferenceEquals(car.SelectedItem, before),
            $"typing a car's name drops down what matches, in any case ({found.Count} for '{target.Label}'), and leaves the list and its selection alone");
        if (team.Length > 0 && !target.Label.Contains(team, StringComparison.CurrentCultureIgnoreCase))
        {
            card.Find.Text = team;
            Pump(() => false, 50);
            check(card.Matches.Items.OfType<Option>().Contains(target), $"a car is found by its team too ({team})");
        }
        var word = target.Label.Split(' ', StringSplitOptions.RemoveEmptyEntries).OrderByDescending(w => w.Length).First();
        card.Find.Text = word.Length > 4 ? word[..4].ToLowerInvariant() : word;
        Pump(() => false, 100);
        RenderFind(window, card, Path.Combine(shots, "drive-find.png"));
        card.Find.Text = target.Label;
        card.Pick(target);
        Pump(() => false, 50);
        check(ReferenceEquals(car.SelectedItem, target) && card.Find.Text.Length == 0 && !card.MatchesShown && track.Items.Count > 0,
            $"picking a match selects that car on Quick drive and empties the find box ({target.Label})");
        card.Find.Text = "zzqx-nothing-matches";
        Pump(() => false, 50);
        check(card.MatchesShown && !card.Matches.Items.OfType<Option>().Any() && ReferenceEquals(car.SelectedItem, target), "a search that matches nothing says so");
        card.Find.Text = "";
        check(!card.MatchesShown && words.Length > 0, "an empty find box shows nothing");
        if (before is not null) car.SelectedItem = before;
        Pump(() => false, 50);
    }

    // Ratings (ProJict fbf9c292): Quick drive's card rates the car; its tile in Cars shows it, and its details
    // there change it too.
    private static void RateOnQuickDrive(ModernWindow window, ComboBox car, Action<bool, string> check)
    {
        var card = window.DriveCardControlForTest(false)!;
        if (Ui.Selected(car) is not { } value) { check(false, "Quick drive has a car to rate"); return; }
        var first = card.Rating.Value;
        card.Rating.Rate(4);
        var saved = Ratings.Get(value, false);
        var inBrowser = window.BrowserRatingForTest(false, value).Tile;
        window.SelectInBrowserForTest(false, value);
        window.RateInBrowserForTest(false, 3);
        var afterDetails = (Ratings.Get(value, false), card.Rating.Value, window.BrowserRatingForTest(false, value));
        window.RateInBrowserForTest(false, 4);
        check(first == 0 && saved == 4 && inBrowser == 4 && afterDetails is (3, 3, (3, 3)) && card.Rating.Value == 4 && Ratings.Get(value, false) == 4,
            $"the car card rates Quick drive's car (4 → saved {saved}, its tile {inBrowser}); its details in Cars change it everywhere ({afterDetails})");
    }

    private static void WithInstall(string shots, string game, Action<bool, string> check)
    {
        var content = DriveContent.Load(game);
        LauncherSettings.Save(new Choices(AddedInstalls: [game], SelectedInstall: game));
        File.Delete(LauncherSettings.WindowPath);
        var window = Open();
        try
        {
            var launch = window.FindForTest<Button>("LaunchVR")!;
            Pump(() => launch.IsEnabled, 60000);
            var mod = window.FindForTest<ComboBox>("Mod")!;
            var car = window.FindForTest<ComboBox>("Car")!;
            var track = window.FindForTest<ComboBox>("Track")!;
            check(launch.IsEnabled && mod.Items.Count == content.Mods.Count() && car.Items.Count > 0 && track.Items.Count > 0,
                "with an install Quick drive fills in and Launch VR is enabled");
            check(window.FindForTest<ListView>("ModList")?.Items.Count == content.ModRows.Count(), "the Mods page lists the install's mods");
            check(window.DriveCardForTest(false).Name.Length > 0 && window.DriveCardForTest(true).Name.Length > 0, "the car and track cards name the selection");
            FindOnQuickDrive(shots, window, content, car, track, check);
            RateOnQuickDrive(window, car, check);

            // The browsers: every car and layout, by name and series, and Select for Quick drive.
            window.ShowPage("Cars");
            var cars = window.BrowserForTest(false, "");
            check(cars.Total == content.CarEntries.Count && cars.Shown == cars.Total && cars.Count.StartsWith(cars.Total.ToString()),
                $"the Cars page shows every drivable car ({cars.Count})");
            var tracks = window.BrowserForTest(true, "");
            check(tracks.Total == content.TrackEntries.Count && tracks.Shown == tracks.Total, $"the Tracks page shows every layout ({tracks.Count})");
            var sample = content.CarEntries[content.CarEntries.Count / 2];
            var word = sample.Label.Split(' ', StringSplitOptions.RemoveEmptyEntries).OrderByDescending(w => w.Length).First();
            var filtered = window.BrowserForTest(false, word);
            check(filtered.Shown >= 1 && filtered.Shown <= cars.Total, $"the car filter narrows the tiles ({word}: {filtered.Count})");
            if (sample.Series.FirstOrDefault() is { } series)
            {
                var bySeries = window.BrowserForTest(false, "", series.File);
                check(bySeries.Shown == content.CarEntries.Count(e => e.Series.Any(s => s.File.Equals(series.File, StringComparison.OrdinalIgnoreCase))),
                    $"the series filter shows its cars ({series.Label}: {bySeries.Count})");
            }
            window.BrowserForTest(false, "");
            var pictures = Wait(window.LoadBrowserPicturesForTest(false));
            Console.WriteLine($"  Modern Cars page: {pictures} of {cars.Total} cars have a picture");

            // A car of another series than Quick drive's, when there is one.
            var currentMod = Ui.Selected(mod);
            var other = content.CarEntries.FirstOrDefault(e => e.Series.Count > 0 && !e.Series.Any(s => s.File.Equals(currentMod, StringComparison.OrdinalIgnoreCase)))
                        ?? content.CarEntries.First(e => !e.Path.Equals(Ui.Selected(car), StringComparison.OrdinalIgnoreCase));
            var shown = window.SelectInBrowserForTest(false, other.Path);
            check(shown.Title == other.Label && shown.Facts.Contains("File: "), $"selecting a car shows its details ({shown.Title})");
            check(window.DriveFromBrowserForTest(false) && Ui.Selected(car) == other.Path && content.Cars(Ui.Selected(mod)!).Any(i => i.Path == other.Path),
                $"Select for Quick drive puts the car on Quick drive, in a series that has it ({other.Label}, {(mod.SelectedItem as Option)?.Label})");
            var layout = content.TrackEntries.FirstOrDefault(e => !e.Path.Equals(Ui.Selected(track), StringComparison.OrdinalIgnoreCase)) ?? content.TrackEntries[0];
            window.SelectInBrowserForTest(true, layout.Path);
            check(window.DriveFromBrowserForTest(true) && Ui.Selected(track) == layout.Path, $"Select for Quick drive sets the track ({layout.Label})");
            check(launch.IsEnabled, "after picking from the browsers Quick drive can launch");

            // The other pages, from the same data as the Classic window.
            window.ShowPage("Mods");
            var checkedContent = Wait(window.CheckContentForTest());
            check(checkedContent.Summary.Length > 0 && !checkedContent.Summary.Contains("could not"), $"the content check runs ({checkedContent.Summary})");
            var replays = Wait(window.LoadReplaysForTest());
            var onDisk = Replays.Load(Replays.Folder(game)).Replays.Count;
            check(replays == onDisk && window.ReplaysViewForTest("").Shown == onDisk, $"the Replays page lists the install's replays ({replays})");
            var setups = Wait(window.LoadSetupsForTest());
            check(setups >= 0, $"the Setups page reads the profile's setups ({setups})");
            window.SaveDrivePresetForTest("Modern self-test preset");
            check(DrivePresets.Load().Any(p => p.Name == "Modern self-test preset"), "a drive preset is saved from the Modern window");
            window.DeleteDrivePresetForTest();
            check(!DrivePresets.Load().Any(p => p.Name == "Modern self-test preset"), "and deleted");
            var created = window.NewChampionshipForTest("Modern self-test");
            check(created is { Rounds.Count: 1 } && window.ChampionshipViewForTest().Rounds == 1 && window.StartRoundEnabledForTest,
                "a championship starts with Quick drive's track as round 1, ready to race");
            window.RenameChampionshipForTest("Modern self-test renamed");
            check(window.SelectedChampionshipForTest()?.Name == "Modern self-test renamed", "a championship is renamed");
            if (window.SelectedChampionshipForTest() is { } season && content.ResultsTrack(season.Rounds[0].Track) is { } raceTrack)
            {
                // The round's session over: the race found in the results goes into round 1.
                var launched = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) - TimeSpan.FromMinutes(30);
                var raced = ChampionshipTests.Race("modern-round.xml", launched + TimeSpan.FromMinutes(4), track: raceTrack,
                    drivers: [ChampionshipTests.Driver("Modern driver", 2, player: true, car: DriveContent.ResultsCar(season.Car)), ChampionshipTests.Driver("Rival", 1)]);
                var finished = window.FinishRoundForTest(launched, new ResultsLibrary([raced]));
                window.SelectRoundForTest(0);
                Pump(() => false, 200);
                var roundView = window.ChampionshipViewForTest();
                check(finished?.Rounds[0].Result is { ResultFile: "modern-round.xml" } && Championships.Find(Championships.Load(), season.Name)?.Rounds[0].Result is not null &&
                      roundView is { Standings: 2, ResultRows: 2 } && window.ChampionshipCellForTest("standings", 0, 1) == "Rival",
                    $"when a round's session ends, the Modern window puts its race's result into the round and counts the standings " +
                    $"({finished?.Rounds[0].Result?.ResultFile ?? "no result"}; {roundView.Standings} standings, {roundView.ResultRows} result rows)");
            }
            else check(false, "the championship has a round on a track with a name in the results files");
            window.DeleteChampionshipForTest();
            check(window.SelectedChampionshipForTest() is null && !Championships.Load().Any(c => c.Name.StartsWith("Modern self-test")), "and deleted");
            check(window.RaceChangesForTest().Count == 0, "unchanged race settings write nothing into the profile");

            // Every page, to look at: wide, and Quick drive narrow too. Quick drive's car and track rated, to show the circles.
            foreach (var (isTrack, stars) in new[] { (false, 4), (true, 2) })
                if (window.DriveCardControlForTest(isTrack)!.Rating is { } dots && dots.Value != stars) dots.Rate(stars);
            window.Width = 1400; window.Height = 900;
            foreach (var key in Pages)
            {
                window.ShowPage(key);
                if (key is "Cars" or "Tracks") Wait(window.LoadBrowserPicturesForTest(key == "Tracks"));
                Pump(() => false, 250);
                var colours = Render(window, Path.Combine(shots, key.ToLowerInvariant() + ".png"));
                check(colours > 12, $"page {key} draws ({colours} colours)");
            }
            window.Width = 900;
            window.ShowPage("Drive");
            Pump(() => false, 250);
            Render(window, Path.Combine(shots, "drive-narrow.png"));
        }
        finally { window.Close(); }
    }

    // A round raced while the launcher was closed (the window closed during the session): its result is
    // added when the Modern window next opens, from the results file rFactor wrote meanwhile.
    private static void RoundRacedWhileClosed(string game, Action<bool, string> check)
    {
        var content = DriveContent.Load(game);
        // A series of the install with a car, and a track of it that results files name.
        var pick = content.Mods.Where(m => !m.File.Equals(DriveContent.QuickDrive, StringComparison.OrdinalIgnoreCase))
            .Select(m => (Mod: m.File, Car: content.Cars(m.File).Select(c => c.Path).FirstOrDefault()))
            .Select(p => (p.Mod, p.Car, Track: p.Car is null ? null : content.Tracks(p.Mod, p.Car).Select(t => t.Path).FirstOrDefault(t => content.ResultsTrack(t) is not null)))
            .FirstOrDefault(p => p.Track is not null);
        if (pick is not { Mod: var mod, Car: { } car, Track: { } track } || content.ResultsTrack(track) is not { } trackName)
        {
            check(false, "the install has a series with a car and a track to race a round with");
            return;
        }
        var launched = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) - TimeSpan.FromMinutes(30);
        var name = "Modern self-test round";
        var championship = new Championship(name, mod, car, [.. PointsSystem.All[0].Points], null, [new ChampionshipRound(track, launched)], launched);
        var file = Path.Combine(Directory.CreateDirectory(ResultsArchive.Folder(game)).FullName, "modern-self-test-round.xml");
        Championships.Save(Championships.Replace(Championships.Load(), championship));
        // The fixture's race starts 2000 s after its file: a minute after the launch.
        File.WriteAllBytes(file, ResultsTests.Fixture(started: launched.ToUnixTimeSeconds() + 60 - 2000, car: DriveContent.ResultsCar(car)!, track: trackName));
        ModernWindow? window = null;
        try
        {
            window = Open();
            RoundResult? Attached() => Championships.Find(Championships.Load(), name)?.Rounds[0].Result;
            Pump(() => Attached() is not null, 30000);
            check(Attached() is { ResultFile: "modern-self-test-round.xml" } result && result.Player is { Position: 2 } && result.Entries.Count == 2,
                $"a round raced while the launcher was closed gets its result when the Modern window opens ({Attached()?.ResultFile ?? "none"})");
        }
        finally
        {
            window?.Close();
            File.Delete(file);
            Championships.Save(Championships.Remove(Championships.Load(), name));
        }
    }

    // Draws the window with a Quick drive card's open find list (a popup, outside the window's visuals) under its row.
    private static void RenderFind(Window window, DriveCard card, string path)
    {
        window.UpdateLayout();
        var root = (FrameworkElement)window.Content;
        var width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight));
        var page = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        page.Render(root);
        var list = card.Matches;
        var listBitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(list.ActualWidth)), Math.Max(1, (int)Math.Ceiling(list.ActualHeight)), 96, 96, PixelFormats.Pbgra32);
        listBitmap.Render(list);
        var at = card.FindRow.TransformToAncestor(root).Transform(new Point(12, card.FindRow.ActualHeight));
        var picture = new DrawingVisual();
        using (var context = picture.RenderOpen())
        {
            context.DrawRectangle((Brush?)window.Background ?? Brushes.Black, null, new Rect(0, 0, width, height));
            context.DrawImage(page, new Rect(0, 0, width, height));
            context.DrawImage(listBitmap, new Rect(at, new Size(listBitmap.PixelWidth, listBitmap.PixelHeight)));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(picture);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    // Draws the window into a PNG; returns how many colours it has (a blank page has one or two).
    private static int Render(Window window, string path)
    {
        window.UpdateLayout();
        var root = (FrameworkElement)window.Content;
        var width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var context = background.RenderOpen())
            context.DrawRectangle((Brush?)window.Background ?? Brushes.Black, null, new Rect(0, 0, width, height));
        bitmap.Render(background);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(path)) encoder.Save(file);
        var pixels = new int[width * height];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return pixels.Where((_, i) => i % 7 == 0).Distinct().Take(1000).Count();
    }

    // Runs the window's dispatcher until done (or for the time given, when done never is).
    private static void Pump(Func<bool> done, int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.ElapsedMilliseconds < milliseconds)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }
    }

    private static T Wait<T>(Task<T> task)
    {
        Pump(() => task.IsCompleted, 60000);
        return task.IsCompleted ? task.GetAwaiter().GetResult() : throw new TimeoutException("A Modern window action did not finish.");
    }
}
