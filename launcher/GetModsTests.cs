namespace RFactor1VR;

using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RFactor1VR.Modern;

// Get mods (ProJict 28522f86). Core: which pages are the known sites', the one message a page may send,
// the names downloads are saved by. Browser: the real browser (WebView2) against pages laid out like the
// sites', served by a small web server of the test's own on this PC (LookAlikeSites): the Install buttons
// each reader puts beside the archives, the download a click starts, and what the launcher does with it.
// The launcher's install is stood in for (it records the archive), so nothing is installed, and no real
// site is opened.
internal static class GetModsTests
{
    public static void Core(Action<bool, string> check)
    {
        const string tracks = "https://www.mirafiori.com/rfactor/tracks/";
        const string cars = "https://www.mirafiori.com/rfactor/cars/";
        check(ModSites.Known[0].Home == tracks && ModSites.Match(new Uri(tracks)) is { Name: "Mirafiori tracks", Reader: "files" } &&
              ModSites.Match(new Uri(cars + "?C=S;O=A")) is { Home: cars, Reader: "files" } &&
              ModSites.Match(new Uri("https://www.mirafiori.com/rfactor/")) is null &&
              ModSites.Match(new Uri("https://classicmotorsporthub.org/repo/RFACTOR/")) is null,
            "Get mods opens Mirafiori tracks and recognises only the two archive directories on Mirafiori");
        var db = ModSites.Match(new Uri("https://www.moddb.com/games/rfactor/downloads/some-mod"));
        check(db?.Name == "ModDB" && ModSites.Match(new Uri("https://overtake.gg/downloads/cart-factor.52828/"))?.Reader == "overtake",
            "the known sites' pages are recognised, a subdomain (www.) too");
        check(ModSites.Match(new Uri("https://overtake.gg.example.com/")) is null && ModSites.Match(new Uri("https://notovertake.gg/")) is null &&
              ModSites.Match(new Uri("file:///C:/Windows/")) is null && ModSites.Match(new Uri("ftp://www.mirafiori.com/rfactor/tracks/")) is null && ModSites.Match(null) is null,
            "look-alike hosts, files and other schemes are not");

        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var intent = ModSites.ReadMessage(tracks, """{"type":"install","name":"Croft\u0007 Circuit.zip"}""", now);
        check(intent is { Site: "Mirafiori tracks", Name: "Croft Circuit.zip" } && intent.Fresh(now.AddMinutes(2)) && !intent.Fresh(now.AddMinutes(4)) && !intent.Fresh(now.AddMinutes(-1)),
            $"a known site's Install message marks the next downloads for three minutes ({intent})");
        check(ModSites.ReadMessage("https://example.com/", """{"type":"install","name":"x.zip"}""", now) is null &&
              ModSites.ReadMessage(cars, """{"type":"navigate","url":"file:///C:/"}""", now) is null &&
              ModSites.ReadMessage(cars, "not json", now) is null &&
              ModSites.ReadMessage(cars, "\"install\"", now) is null &&
              ModSites.ReadMessage(cars, "{\"type\":\"install\",\"name\":\"" + new string('a', 5000) + "\"}", now) is null &&
              ModSites.ReadMessage("about:blank", """{"type":"install"}""", now) is null,
            "other sites' messages, other messages and broken ones are ignored");

        check(ModSites.SafeFileName(@"C:\Users\x\Downloads\..\evil.zip") == "evil.zip" && ModSites.SafeFileName("a/b/Track Pack.rar") == "Track Pack.rar" &&
              ModSites.SafeFileName("") == "download" && ModSites.SafeFileName("...") == "download" && ModSites.SafeFileName("what?.7z") == "what_.7z" &&
              ModSites.SafeFileName(new string('n', 300) + ".zip") is { Length: 150 } longName && longName.EndsWith(".zip"),
            "a download's suggested name is kept as a plain file name");
        var folder = Path.Combine(Path.GetTempPath(), "rf1vr-downloads");
        check(ModSites.TargetPath(folder, "a.zip", []) == Path.Combine(folder, "a.zip") &&
              ModSites.TargetPath(folder, "a.zip", [Path.Combine(folder, "A.ZIP"), Path.Combine(folder, "a (2).zip")]) == Path.Combine(folder, "a (3).zip"),
            "a download keeps its name, unless one of that name is still downloading");
        check(ModSites.IsArchive("x.ZIP") && ModSites.IsArchive("x.rar") && ModSites.IsArchive("x.7z") && !ModSites.IsArchive("setup.exe") && !ModSites.IsArchive(null),
            "mod archives are .zip, .rar and .7z");
        var pages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Test Car 1.2"] = "test-car.zip", ["Gone Mod"] = "gone.zip" };
        check(ModSites.InstalledNames(["TEST-CAR.zip", "track.rar"], pages) is { Count: 3 } shown && shown.Contains("Test Car 1.2") && !shown.Contains("Gone Mod"),
            "a page whose Install brought in an installed archive shows it installed too");
        File.Delete(ModSites.StatePath);
        check(!ModSites.LoadState().ListCollapsed && ModSites.Remembered().Count == 0, "Get mods starts with its list of the page's mods shown");
        ModSites.SetListCollapsed(true);
        ModSites.Remember("Test Car 1.2", "test-car.zip");
        ModSites.Remember("same.zip", "same.zip");
        ModSites.Remember("  ", "blank.zip");
        check(ModSites.Remembered() is { Count: 1 } remembered && remembered["test car 1.2"] == "test-car.zip" && ModSites.LoadState().ListCollapsed,
            "Get mods remembers which archive a page's Install brought in, and that its list is folded away");
        File.WriteAllText(ModSites.StatePath, """{"ListCollapsed":false,"Pages":{"A Mod":"a.zip","a mod":"b.zip","":"c.zip","Nothing":null}}""");
        check(ModSites.Remembered() is { Count: 1 } edited && edited["A MOD"] == "b.zip", "a hand-edited get-mods.json is read as far as it makes sense");
        File.WriteAllText(ModSites.StatePath, "not json");
        check(ModSites.LoadState() is { ListCollapsed: false, Pages: null }, "a broken get-mods.json is ignored");
        File.Delete(ModSites.StatePath);

        // The page's list of its mods.
        const string page = "https://www.overtake.gg/downloads/categories/rfactor-cars.104/";
        var found = ModSites.ReadFound(page, """
            {"type":"found","items":[
              {"id":"1","kind":"download","name":"Test Car","url":"https://www.overtake.gg/downloads/test-car.1/download",
               "info":[["Version","1.2"],["File size","3.4 MB"],["Last update","Dec 1, 2026"],["Author","Tester"],["Bad",5],["Too","many","values"]],"about":"A car\u0007."},
              {"id":"2","kind":"page","name":"Other Car","url":"https://www.overtake.gg/downloads/other-car.2/"},
              {"id":"3","kind":"download","name":"Local","url":"file:///C:/Windows/win.ini"},
              {"id":"4","kind":"run","name":"Thing","url":"https://www.overtake.gg/"},
              {"id":"","kind":"page","name":"No id","url":"https://www.overtake.gg/"},
              "not an item"
            ]}
            """);
        var car = found?.FirstOrDefault();
        check(found is [{ Id: "1", Download: true, Name: "Test Car", About: "A car." }, { Id: "2", Download: false, Info.Count: 0 }] && car!.Info.Count == 4 &&
              car.Summary == "1.2 · 3.4 MB · Dec 1, 2026 · Tester" && car.Value("Size", "File size") == "3.4 MB",
            $"a known site's list of its mods is read; files, other kinds and broken entries are left out ({found?.Count}: {car?.Summary})");
        check(car is not null && car.Matches(DriveSearch.Words("tester CAR")) && car.Matches([]) && !car.Matches(DriveSearch.Words("car zzz")) &&
              car.Matches(DriveSearch.Words("3.4")),
            "the list's filter finds every word in a mod's name, details or description");
        check(ModSites.ReadFound("https://example.com/", """{"type":"found","items":[]}""") is null && ModSites.ReadFound(page, """{"type":"install"}""") is null &&
              ModSites.ReadFound(page, """{"type":"found","items":{}}""") is null && ModSites.ReadFound(page, "[") is null &&
              ModSites.ReadFound(page, """{"type":"found","items":[]}""") is { Count: 0 },
            "other sites' lists and broken ones are ignored");
        var many = "{\"type\":\"found\",\"items\":[" + string.Join(",", Enumerable.Range(1, 600).Select(n => $"{{\"id\":\"{n}\",\"kind\":\"page\",\"name\":\"Mod {n}\",\"url\":\"https://www.moddb.com/{n}\"}}")) + "]}";
        check(ModSites.ReadFound("https://www.moddb.com/games/rfactor/downloads", many)?.Count == ModSites.MaxItems, "a page's list is cut at 500 mods");
        var script = ModSites.Script(["Say \"hi\".zip"]);
        check(!script.Contains("/*CONFIG*/null") && script.Contains("\"host\":\"www.mirafiori.com\"") && script.Contains("Say \\u0022hi\\u0022.zip") &&
              ModSites.InstalledNames(null).Count == 0 && ModSites.InstalledMessage(["a.zip"]) == """{"type":"installed","names":["a.zip"]}""",
            "the page script gets the sites and the installed archives as data");
    }

    // ---- the browser, against local look-alike pages ----
    public static void Browser(string shots, Action<bool, string> check)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        using var sites = new LookAlikeSites();
        ModSites.Extra.Clear();
        ModSites.Extra.AddRange([
            new("Test hub", sites.Url("/hub/"), sites.Host, "/hub/", "files", ""),
            new("Test take", sites.Url("/take/"), sites.Host, "/take/", "overtake", ""),
            new("Test db", sites.Url("/db/"), sites.Host, "/db/", "moddb", ""),
        ]);
        List<string> installs = [], notices = [];
        var host = new ModBrowserHost(() => @"C:\rFactor test install", path => { installs.Add(path); return Task.FromResult(true); }, notices.Add);
        var browser = new ModBrowser(host);
        var window = new Window { Content = browser, Width = 1280, Height = 860, Left = -32000, Top = -32000, WindowStartupLocation = WindowStartupLocation.Manual,
            ShowActivated = false, ShowInTaskbar = false, FontFamily = new FontFamily("Segoe UI"), FontSize = 14 };
        window.Resources.MergedDictionaries.Add(new Theme());
        window.SetResourceReference(Control.BackgroundProperty, "PanelHigh");
        window.SetResourceReference(Control.ForegroundProperty, "Ink");
        try
        {
            Directory.CreateDirectory(ModSites.DownloadsFolder);
            foreach (var old in Directory.EnumerateFiles(ModSites.DownloadsFolder)) File.Delete(old);
            window.Show();
            var started = Wait(browser.Start(), 60000);
            check(started && browser.Ready && browser.Source?.ToString() == "about:blank", "Get mods' browser starts (WebView2), on a blank page in self-tests");
            if (!started) return;

            var list = browser.ListForTest;
            check(list.Items.Count == 0 && list.EmptyForTest.Contains("Open one of the mod sites"), $"the list of the page's mods starts empty ({list.EmptyForTest})");

            // A repository's folder: its archives get Install buttons, one that appears later too; other links none.
            // The list beside the page names them with what the page says of them.
            check(Wait(browser.NavigateForTest(sites.Url("/hub/"))), "the look-alike repository page opens");
            Pump(() => Buttons(browser) >= 2 && list.Items.Count >= 2, 5000);
            check(Names(browser) == "Test Track 1.0.zip|Late Car.rar" && Run(browser, "document.querySelector('a[href$=\"readme.txt\"]').nextElementSibling.tagName") == "\"SPAN\"",
                $"archive links get an Install button, also one the page adds later; a readme does not ({Names(browser)})");
            var hubItems = list.Items;
            check(hubItems is [{ Name: "Test Track 1.0.zip", Download: true } track, { Name: "Late Car.rar", Download: true } late] &&
                  track.Value("Size") == "1 KB" && track.Value("Date") == "2026-12-01" && track.Value("Folder") == "hub / files" && track.About == "" &&
                  late.Value("Size") == "2.5 MB" && late.Summary == "2.5 MB" && list.CountForTest == "2" && list.EmptyForTest == "",
                $"the list names the page's archives with their size, date and folder ({string.Join("; ", hubItems.Select(i => i.Name + ": " + i.Summary + " / " + i.About))})");
            var details = hubItems.Count > 0 ? Texts(ModPageList.Details(hubItems[0])) : "";
            check(details.Contains("1 KB") && details.Contains("hub / files") && details.Contains(sites.Url("/hub/files/Test%20Track%201.0.zip")),
                $"a mod's tooltip shows its details and address ({details})");
            list.FilterForTest("late CAR");
            check(list.RowsForTest() is [{ Visible: false }, { Visible: true }] && list.CountForTest == "1 of 2", "the filter keeps the mods whose name has every word");
            list.FilterForTest("zzz");
            check(list.RowsForTest().All(r => !r.Visible) && list.EmptyForTest.Contains("No mod on this page matches “zzz”"), "a filter nothing matches says so");
            list.FilterForTest("");
            check(list.RowsForTest().All(r => r.Visible) && list.CountForTest == "2", "an empty filter shows them all");

            browser.InstalledForTest(["Test Track 1.0.zip"]);
            Pump(() => Run(browser, "document.querySelector('.rf1vr-install').textContent").Contains("Installed"), 3000);
            check(Run(browser, "document.querySelector('.rf1vr-install').textContent").Contains("Installed") &&
                  Run(browser, "document.querySelectorAll('.rf1vr-install')[1].textContent") == "\"Install\"" &&
                  list.RowsForTest() is [{ Status: "✓ Installed" }, { Status: "" }],
                "an installed archive's button and row say so; the others still say Install");
            browser.InstalledForTest([]);

            Run(browser, "document.querySelector('.rf1vr-install').click()");
            Pump(() => browser.DownloadsForTest() is [{ Busy: false, Installed: true }], 15000);
            var first = browser.DownloadsForTest().FirstOrDefault();
            check(first.Installed && installs.Count == 1 && Path.GetFileName(installs[0]) == "Test Track 1.0.zip" &&
                  Path.GetDirectoryName(installs[0]) == ModSites.DownloadsFolder && File.ReadAllBytes(installs[0]).SequenceEqual(LookAlikeSites.Archive) && browser.IntentForTest is null,
                $"Install downloads the archive into the launcher's Downloads folder and hands it to the install ({first.Name}: {first.State})");
            list.ClickForTest(1, button: true);
            Pump(() => installs.Count == 2 && list.RowsForTest()[1].Status == "Installed.", 15000);
            check(installs.Count == 2 && Path.GetFileName(installs[1]) == "Late Car.rar" && list.RowsForTest() is [{ Status: "Installed." }, { Status: "Installed." }],
                $"the list's Install downloads and installs that mod, and its row says how it went ({string.Join(", ", list.RowsForTest().Select(r => r.Status))}; " +
                $"downloads {string.Join(", ", browser.DownloadsForTest().Select(d => d.Name + "=" + d.State))})");
            list.ClickForTest(0, button: false);
            Pump(() => Run(browser, "document.querySelector('#tracks tr').style.outline").Contains("solid"), 3000);
            check(Run(browser, "document.querySelector('#tracks tr').style.outline").Contains("solid"), "a click on a row shows that mod on the page");

            // OverTake: a list of resources (a category) names each with its details, to open; the resource's page
            // has its Download button, which leads (here by a redirect) to the file.
            check(Wait(browser.NavigateForTest(sites.Url("/take/categories/cars/"))), "the look-alike OverTake category opens");
            Pump(() => list.Items.Count >= 2, 5000);
            var takeList = list.Items;
            check(Buttons(browser) == 0 && takeList is [{ Name: "Test Car", Download: false } listed, { Name: "Other Car", Download: false }] &&
                  listed.Value("Version") == "1.2" && listed.Value("Author") == "Tester" && listed.Value("Rating") == "4.50 of 5 (2 ratings)" &&
                  listed.Value("Downloads") == "1,234" && listed.Value("File size") == "3.4 MB" && listed.Value("Updated") == "Dec 1, 2026" &&
                  listed.Value("Released") == "Nov 2, 2026" && listed.About == "A test car for the self-test",
                $"OverTake's lists give each mod's version, author, rating, downloads, size and dates, to open; advertisements are left out ({string.Join("; ", takeList.Select(i => i.Name + ": " + string.Join(", ", i.Info.Select(p => p.Key + "=" + p.Value))))})");
            Picture(window, browser, Path.Combine(shots, "get-mods-list.png"));
            if (takeList.Count > 0) Hint(takeList[0], Path.Combine(shots, "get-mods-details.png"));
            list.ClickForTest(0, button: true);
            Pump(() => browser.Source?.AbsolutePath == "/take/downloads/test-car.123/" && list.Items.Count >= 1, 8000);
            var resource = list.Items.FirstOrDefault();
            check(browser.Source?.AbsolutePath == "/take/downloads/test-car.123/" && resource is { Name: "Test Car", Download: true, About: "A test car for the self-test, and what it is." } &&
                  resource.Value("Version") == "1.2" && resource.Value("Author") == "Tester" && resource.Value("File size") == "3.4 MB" && resource.Value("Last update") == "Dec 1, 2026",
                $"Open goes to the mod's page, whose Download is listed with its details ({resource?.Name}: {resource?.Summary})");
            check(Names(browser) == "Test Car", $"OverTake's Download button gets an Install button, named by the resource without its version ({Names(browser)})");
            Run(browser, "document.querySelector('.rf1vr-install').click()");
            Pump(() => installs.Count == 3, 15000);
            check(installs.Count == 3 && Path.GetFileName(installs[2]) == "test-car-1.2.zip" && ModSites.Remembered().GetValueOrDefault("Test Car") == "test-car-1.2.zip",
                "it installs the file the download button leads to, and remembers it as the page's");

            // ModDB: a list of files, each to open; a file's page names it by its Filename row with its details; Download now
            // leads to the mirrors, and the site's own mirror link, clicked soon after, still installs.
            check(Wait(browser.NavigateForTest(sites.Url("/db/games/rfactor/downloads"))), "the look-alike ModDB list opens");
            Pump(() => list.Items.Count >= 1, 5000);
            check(list.Items is [{ Name: "Test Mod", Download: false, About: "A test mod for the self-test." } dbListed] && dbListed.Value("Added") == "Nov 30 2026" &&
                  dbListed.Value("Mod") == "Test Series" && dbListed.Value("Category") == "Full Version",
                $"ModDB's lists give each file's date, mod and category, to open ({string.Join(", ", list.Items.SelectMany(i => i.Info).Select(p => p.Key + "=" + p.Value))})");
            list.ClickForTest(0, button: true);
            Pump(() => browser.Source?.AbsolutePath == "/db/games/rfactor/downloads/test-mod" && Buttons(browser) >= 1 && list.Items.Count >= 1, 8000);
            var dbName = Names(browser);
            var dbFile = list.Items.FirstOrDefault();
            check(dbFile is { Name: "test-mod.zip", Download: true, About: "A test mod for the self-test." } && dbFile.Value("Title") == "Test Mod" &&
                  dbFile.Value("Category") == "Full Version" && dbFile.Value("Size") == "1.2mb (1,234,567 bytes)",
                $"a ModDB file's page lists its download by file name with its details ({dbFile?.Name}: {dbFile?.Summary})");
            Run(browser, "document.querySelector('.rf1vr-install').click()");
            Pump(() => browser.Source?.AbsolutePath.Contains("/downloads/start/") == true && Buttons(browser) >= 1, 8000);
            var mirrors = Buttons(browser);
            Run(browser, "document.querySelector('a[href*=\"/mirror/\"]').click()");
            Pump(() => installs.Count == 4, 15000);
            check(dbName == "test-mod.zip" && mirrors == 1 && installs.Count == 4 && Path.GetFileName(installs[3]) == "test-mod.zip",
                $"ModDB's Download now and its mirrors get Install buttons; the mirror's download is installed ({dbName}, {mirrors})");

            // Another site: no buttons or list, its messages are ignored, and its downloads wait for Install.
            check(Wait(browser.NavigateForTest(sites.Url("/other/"))), "a page of another site opens");
            Pump(() => false, 600);
            Run(browser, "window.chrome.webview.postMessage({type:'found',items:[{id:'1',kind:'download',name:'thing.zip',url:location.href + 'thing.zip'}]})");
            Run(browser, "window.chrome.webview.postMessage({type:'install',name:'thing.zip'})");
            Pump(() => false, 300);
            var buttons = Buttons(browser);
            var intentAfter = browser.IntentForTest;
            Run(browser, "document.querySelector('a').click()");
            Pump(() => browser.DownloadsForTest() is [{ Busy: false }, ..] && browser.DownloadsForTest()[0].Name == "thing.zip", 15000);
            var offered = browser.DownloadsForTest()[0];
            check(buttons == 0 && intentAfter is null && offered is { Name: "thing.zip", Installed: false, CanInstall: true } && installs.Count == 4 &&
                  list.Items.Count == 0 && list.EmptyForTest.Contains("Mirafiori"),
                $"another site's page gets no buttons or list and cannot mark a download; its archive is downloaded and offered ({offered.State})");
            check(Wait(browser.InstallForTest(0)) && installs.Count == 5 && Path.GetFileName(installs[4]) == "thing.zip", "Install in the downloads strip installs it");

            // A download that is not a mod archive, marked or not, is not even downloaded.
            check(Wait(browser.NavigateForTest(sites.Url("/hub/"))), "back on the repository page");
            Run(browser, "window.chrome.webview.postMessage({type:'install',name:'setup'}); location.href = '/files/setup.exe'");
            Pump(() => browser.DownloadsForTest() is [{ Busy: false }, ..] && browser.DownloadsForTest()[0].Name == "setup.exe", 15000);
            var program = browser.DownloadsForTest()[0];
            check(program is { Name: "setup.exe", Busy: false, Installed: false, CanInstall: false } && installs.Count == 5 && program.State.StartsWith("Not downloaded") &&
                  !File.Exists(Path.Combine(ModSites.DownloadsFolder, "setup.exe")) && browser.IntentForTest is null,
                $"a program is not downloaded, so never installed or run ({program.State})");
            check(browser.DownloadsForTest().Where(d => d.Name != "setup.exe").All(d => !d.Busy && d.Installed && !d.CanInstall),
                "installed downloads offer no Install button");

            // Not web pages: not opened here.
            var before = browser.Source;
            Wait(browser.NavigateForTest("file:///C:/Windows/win.ini", 3000));
            check(browser.Source == before && notices.Any(n => n.Contains("not a web page")), "a file: link is not opened in the browser");

            // The list folds away to a strip, and stays so.
            list.FoldForTest(true);
            Pump(() => false, 200);
            check(list.Collapsed && list.ActualWidth <= ModPageList.FoldedWidth + 1 && ModSites.LoadState().ListCollapsed &&
                  new ModPageList(_ => { }, _ => { }, _ => { }).Collapsed, "the list folds away to a narrow strip, and stays folded next time");
            list.FoldForTest(false);
            check(!list.Collapsed && !ModSites.LoadState().ListCollapsed, "and comes back");

            check(Wait(browser.NavigateForTest(sites.Url("/hub/"))), "the repository page again, for its picture");
            Pump(() => Buttons(browser) >= 2 && list.Items.Count >= 2, 5000);
            Picture(window, browser, Path.Combine(shots, "get-mods-browser.png"));
        }
        finally
        {
            window.Close();
            ModSites.Extra.Clear();
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static string Run(ModBrowser browser, string script) => Wait(browser.ScriptForTest(script));

    // Every text in an element, for checking what a tooltip says.
    private static string Texts(DependencyObject element) =>
        string.Join(" | ", (element is TextBlock block ? new[] { block.Text } : Array.Empty<string>())
            .Concat(LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().Select(Texts)));

    // A mod's tooltip as it shows (the theme's tooltip frame around its details), drawn on its own.
    private static void Hint(ModPageItem item, string path)
    {
        var frame = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(9, 6, 9, 6), MaxWidth = 460, Child = ModPageList.Details(item) };
        frame.SetResourceReference(Border.BackgroundProperty, "PanelHigh");
        frame.SetResourceReference(Border.CornerRadiusProperty, "Radius");
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        var host = new Window { Content = new Border { Padding = new Thickness(12), Child = frame }, SizeToContent = SizeToContent.WidthAndHeight, Left = -32000, Top = -32000,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false, FontFamily = new FontFamily("Segoe UI"), FontSize = 14 };
        host.Resources.MergedDictionaries.Add(new Theme());
        host.SetResourceReference(Control.BackgroundProperty, "Panel");
        host.SetResourceReference(Control.ForegroundProperty, "Ink");
        try
        {
            host.Show();
            Pump(() => false, 200);
            var root = (FrameworkElement)host.Content;
            root.UpdateLayout();
            int width = (int)Math.Ceiling(root.ActualWidth), height = (int)Math.Ceiling(root.ActualHeight);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle((Brush?)host.Background ?? Brushes.Black, null, new Rect(0, 0, width, height));
                context.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, width, height));
            }
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(path);
            encoder.Save(file);
        }
        finally { host.Close(); }
    }

    private static int Buttons(ModBrowser browser) => int.TryParse(Run(browser, "document.querySelectorAll('.rf1vr-install').length"), out var count) ? count : -1;

    private static string Names(ModBrowser browser)
    {
        var json = Run(browser, "Array.from(document.querySelectorAll('.rf1vr-install')).map(b => b.dataset.name).join('|')");
        try { return JsonSerializer.Deserialize<string>(json) ?? ""; } catch (JsonException) { return json; }
    }

    // The window with the browser's page drawn where the browser is.
    private static void Picture(Window window, ModBrowser browser, string path)
    {
        window.UpdateLayout();
        var root = (FrameworkElement)window.Content;
        int width = (int)Math.Ceiling(root.ActualWidth), height = (int)Math.Ceiling(root.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var page = Wait(browser.CaptureForTest());
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle((Brush?)window.Background ?? Brushes.Black, null, new Rect(0, 0, width, height));
            context.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, width, height));
            if (page is not null && browser.ViewForTest is { } view)
            {
                var at = view.TranslatePoint(new Point(0, 0), root);
                context.DrawImage(page, new Rect(at.X, at.Y, view.ActualWidth, view.ActualHeight));
            }
        }
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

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

    private static T Wait<T>(Task<T> task, int milliseconds = 30000)
    {
        Pump(() => task.IsCompleted, milliseconds);
        return task.IsCompleted ? task.GetAwaiter().GetResult() : throw new TimeoutException("A Get mods browser action did not finish.");
    }

    // Pages laid out like the mod sites' (only what the readers look at), on http://localhost:<port>/.
    private sealed class LookAlikeSites : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        public static readonly byte[] Archive = MakeArchive();
        public string Host { get; }

        public LookAlikeSites()
        {
            listener.Start();
            Host = "localhost:" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _ = Task.Run(Serve);
        }

        public string Url(string path) => "http://" + Host + path;

        private static byte[] MakeArchive()
        {
            using var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var stream = zip.CreateEntry("GameData/Vehicles/RF1VR Test/test.txt").Open();
                stream.Write("rFactor 1 VR Get mods test"u8);
            }
            return memory.ToArray();
        }

        private async Task Serve()
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(stop.Token); }
                catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
                _ = Task.Run(() => Answer(client));
            }
        }

        private static async Task Answer(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var request = new StringBuilder();
                    var buffer = new byte[4096];
                    while (!request.ToString().Contains("\r\n\r\n"))
                    {
                        var read = await stream.ReadAsync(buffer);
                        if (read == 0) return;
                        request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    }
                    var target = request.ToString().Split(' ', 3)[1];
                    var (status, type, body, extra) = Page(Uri.UnescapeDataString(target.Split('?')[0]));
                    var head = $"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n{extra}\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
                    await stream.WriteAsync(body);
                }
                catch (Exception error) when (error is IOException or SocketException or IndexOutOfRangeException) { }
            }
        }

        private static (string Status, string Type, byte[] Body, string Extra) Page(string path)
        {
            static (string, string, byte[], string) Html(string body) => ("200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes("<!DOCTYPE html><html><head><title>Look-alike</title></head><body>" + body + "</body></html>"), "");
            static (string, string, byte[], string) File(string name, byte[] bytes, string type = "application/zip") => ("200 OK", type, bytes, $"Content-Disposition: attachment; filename=\"{name}\"\r\n");
            return path switch
            {
                "/hub/" => Html("""
                    <h1>Index of /rfactor/tracks</h1>
                    <table id="tracks">
                      <tr><td><a href="files/Test%20Track%201.0.zip">Test Track 1.0.zip</a></td><td>2026-12-01 08:27</td><td>1K</td></tr>
                      <tr><td><a href="setup.exe">setup.exe</a></td><td>2026-12-01 08:30</td><td>8.6M</td></tr>
                    </table>
                    <ul id="files">
                      <li><a href="/hub/readme.txt">readme.txt</a> <span>3 KB</span></li>
                    </ul>
                    <script>setTimeout(() => { const li = document.createElement('li'); li.innerHTML = '<a href="/hub/files/Late%20Car.rar">Late Car.rar</a> <span>2.5 MB</span>'; document.getElementById('files').appendChild(li); }, 300);</script>
                    """),
                "/hub/files/Test Track 1.0.zip" => File("Test Track 1.0.zip", Archive),
                "/hub/files/Late Car.rar" => File("Late Car.rar", Archive, "application/octet-stream"),
                "/take/categories/cars/" => Html("""
                    <div class="structItem structItem--resource" data-author="Tester">
                      <div class="structItem-cell structItem-cell--main">
                        <div class="structItem-title"><a href="/take/downloads/test-car.123/">Test Car</a> <span class="u-muted">1.2</span></div>
                        <div class="structItem-minor"><ul class="structItem-parts"><li><a class="username" href="/take/members/tester.1/">Tester</a></li>
                          <li class="structItem-startDate"><a href="/take/downloads/test-car.123/"><time class="u-dt" data-date="Nov 2, 2026">Nov 2, 2026</time></a></li></ul></div>
                        <div class="structItem-resourceTagLine">A test car for the self-test</div>
                      </div>
                      <div class="structItem-cell structItem-cell--resourceMeta">
                        <span class="ratingStarsRow"><span class="ratingStars" title="4.50 star(s)"></span><span class="ratingStarsRow-text"> 2 ratings </span></span>
                        <dl class="pairs pairs--justified"><dt>Downloads</dt><dd>1,234</dd></dl>
                        <dl class="pairs pairs--justified"><dt>File size</dt><dd>3.4 MB</dd></dl>
                        <dl class="pairs pairs--justified"><dt>Updated</dt><dd><time class="u-dt" data-date="Dec 1, 2026">Dec 1, 2026</time></dd></dl>
                      </div>
                    </div>
                    <div class="structItem structItem--resource samUnitWrapper"><a href="https://ads.example/">Advertisement</a></div>
                    <div class="structItem structItem--resource" data-author="Other">
                      <div class="structItem-title"><a href="/take/downloads/other-car.456/">Other Car</a> <span class="u-muted">0.9</span></div>
                      <div class="structItem-resourceTagLine">Another car</div>
                    </div>
                    """),
                "/take/downloads/test-car.123/" => Html("""
                    <div class="p-title"><h1 class="p-title-value">Test Car <span class="u-muted">1.2</span></h1></div>
                    <a class="button--cta button button--icon--download" href="/take/downloads/test-car.123/download"><span>Download</span></a>
                    <dl class="pairs pairs--justified"><dt>Author</dt><dd>Tester</dd></dl>
                    <dl class="pairs pairs--justified"><dt>File size</dt><dd>3.4 MB</dd></dl>
                    <dl class="pairs pairs--justified"><dt>Last update</dt><dd>Dec 1, 2026</dd></dl>
                    <div class="bbWrapper">A test car for the self-test, and what it is.</div>
                    """),
                "/take/downloads/test-car.123/download" => ("302 Found", "text/plain", [], "Location: /files/test-car-1.2.zip\r\n"),
                "/files/test-car-1.2.zip" => File("test-car-1.2.zip", Archive),
                "/db/games/rfactor/downloads" => Html("""
                    <div class="row rowcontent clear"><div class="content">
                      <h4><a href="/db/games/rfactor/downloads/test-mod">Test Mod</a></h4>
                      <span class="date"><time datetime="2026-11-30">Nov 30 2026</time></span>
                      <span class="subheading"><a href="/db/mods/test-series">Test Series</a> Full Version</span>
                      <p>A test mod for the self-test.</p><p class="filtersearch" style="display: none;">test mod</p>
                    </div></div>
                    """),
                "/db/games/rfactor/downloads/test-mod" => Html("""
                    <h1>Test Mod file - rFactor</h1><h2>rFactor</h2>
                    <div class="row clear"><h5>Filename</h5> <span class="summary"> test-mod.zip </span></div>
                    <div class="row clear"><h5>Category</h5> <span class="summary"> Full Version </span></div>
                    <div class="row clear"><h5>Size</h5> <span class="summary"> 1.2mb (1,234,567 bytes) </span></div>
                    <p id="downloadsummary">A test mod for the self-test.</p>
                    <a class="button buttonlarge buttonfull thickbox" href="/db/downloads/start/456">Download now</a>
                    """),
                "/db/downloads/start/456" => Html("""<h1>Test Mod file - rFactor</h1><p>Mirrors:</p><a href="/db/downloads/mirror/456/1/abc">Mirror 1</a>"""),
                "/db/downloads/mirror/456/1/abc" => File("test-mod.zip", Archive),
                "/other/" => Html("""<a href="/other/thing.zip">thing.zip</a>"""),
                "/other/thing.zip" => File("thing.zip", Archive),
                "/files/setup.exe" => File("setup.exe", "MZ not a program"u8.ToArray(), "application/octet-stream"),
                _ => ("404 Not Found", "text/plain", "Not found"u8.ToArray(), ""),
            };
        }

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
        }
    }
}
