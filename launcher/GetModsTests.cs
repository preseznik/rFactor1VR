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
        var hub = ModSites.Match(new Uri("https://classicmotorsporthub.org/repo/RFACTOR/CARS/A-F/"));
        var db = ModSites.Match(new Uri("https://www.moddb.com/games/rfactor/downloads/some-mod"));
        check(hub?.Name == "Classic Motorsport Hub" && db?.Name == "ModDB" && ModSites.Match(new Uri("https://overtake.gg/downloads/cart-factor.52828/"))?.Reader == "overtake",
            "the known sites' pages are recognised, a subdomain (www.) too");
        check(ModSites.Match(new Uri("https://overtake.gg.example.com/")) is null && ModSites.Match(new Uri("https://notovertake.gg/")) is null &&
              ModSites.Match(new Uri("file:///C:/Windows/")) is null && ModSites.Match(new Uri("ftp://classicmotorsporthub.org/")) is null && ModSites.Match(null) is null,
            "look-alike hosts, files and other schemes are not");

        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var intent = ModSites.ReadMessage("https://classicmotorsporthub.org/repo/RFACTOR/TRACKS/", """{"type":"install","name":"Croft\u0007 Circuit.zip"}""", now);
        check(intent is { Site: "Classic Motorsport Hub", Name: "Croft Circuit.zip" } && intent.Fresh(now.AddMinutes(2)) && !intent.Fresh(now.AddMinutes(4)) && !intent.Fresh(now.AddMinutes(-1)),
            $"a known site's Install message marks the next downloads for three minutes ({intent})");
        check(ModSites.ReadMessage("https://example.com/", """{"type":"install","name":"x.zip"}""", now) is null &&
              ModSites.ReadMessage("https://classicmotorsporthub.org/", """{"type":"navigate","url":"file:///C:/"}""", now) is null &&
              ModSites.ReadMessage("https://classicmotorsporthub.org/", "not json", now) is null &&
              ModSites.ReadMessage("https://classicmotorsporthub.org/", "\"install\"", now) is null &&
              ModSites.ReadMessage("https://classicmotorsporthub.org/", "{\"type\":\"install\",\"name\":\"" + new string('a', 5000) + "\"}", now) is null &&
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
        File.Delete(ModSites.PagesPath);
        ModSites.Remember("Test Car 1.2", "test-car.zip");
        ModSites.Remember("same.zip", "same.zip");
        ModSites.Remember("  ", "blank.zip");
        check(ModSites.Remembered() is { Count: 1 } remembered && remembered["test car 1.2"] == "test-car.zip", "Get mods remembers which archive a page's Install brought in");
        File.Delete(ModSites.PagesPath);
        var script = ModSites.Script(["Say \"hi\".zip"]);
        check(!script.Contains("/*CONFIG*/null") && script.Contains("\"host\":\"classicmotorsporthub.org\"") && script.Contains("Say \\u0022hi\\u0022.zip") &&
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

            // A repository's folder: its archives get Install buttons, one that appears later too; other links none.
            check(Wait(browser.NavigateForTest(sites.Url("/hub/"))), "the look-alike repository page opens");
            Pump(() => Buttons(browser) >= 2, 5000);
            check(Names(browser) == "Test Track 1.0.zip|Late Car.rar" && Run(browser, "document.querySelector('a[href$=\"readme.txt\"]').nextElementSibling === null") == "true",
                $"archive links get an Install button, also one the page adds later; a readme does not ({Names(browser)})");
            Run(browser, "document.querySelector('.rf1vr-install').click()");
            Pump(() => browser.DownloadsForTest() is [{ Busy: false, Installed: true }], 15000);
            var first = browser.DownloadsForTest().FirstOrDefault();
            check(first.Installed && installs.Count == 1 && Path.GetFileName(installs[0]) == "Test Track 1.0.zip" &&
                  Path.GetDirectoryName(installs[0]) == ModSites.DownloadsFolder && File.ReadAllBytes(installs[0]).SequenceEqual(LookAlikeSites.Archive) && browser.IntentForTest is null,
                $"Install downloads the archive into the launcher's Downloads folder and hands it to the install ({first.Name}: {first.State})");
            browser.PostInstalledForTest(["Test Track 1.0.zip"]);
            Pump(() => Run(browser, "document.querySelector('.rf1vr-install').textContent").Contains("Installed"), 3000);
            check(Run(browser, "document.querySelector('.rf1vr-install').textContent").Contains("Installed") &&
                  Run(browser, "document.querySelectorAll('.rf1vr-install')[1].textContent") == "\"Install\"",
                "an installed archive's button says so; the others still say Install");

            // OverTake: the resource's Download button, which leads (here by a redirect) to the file.
            check(Wait(browser.NavigateForTest(sites.Url("/take/downloads/test-car.123/"))), "the look-alike OverTake page opens");
            Pump(() => Buttons(browser) >= 1, 5000);
            check(Names(browser) == "Test Car 1.2", $"OverTake's Download button gets an Install button, named by the resource ({Names(browser)})");
            Run(browser, "document.querySelector('.rf1vr-install').click()");
            Pump(() => installs.Count == 2, 15000);
            check(installs.Count == 2 && Path.GetFileName(installs[1]) == "test-car-1.2.zip" && ModSites.Remembered().GetValueOrDefault("Test Car 1.2") == "test-car-1.2.zip",
                "it installs the file the download button leads to, and remembers it as the page's");

            // ModDB: Download now leads to the mirrors; the site's own mirror link, clicked soon after, still installs.
            check(Wait(browser.NavigateForTest(sites.Url("/db/games/rfactor/downloads/test-mod"))), "the look-alike ModDB page opens");
            Pump(() => Buttons(browser) >= 1, 5000);
            var dbName = Names(browser);
            Run(browser, "document.querySelector('.rf1vr-install').click()");
            Pump(() => browser.Source?.AbsolutePath.Contains("/downloads/start/") == true && Buttons(browser) >= 1, 8000);
            var mirrors = Buttons(browser);
            Run(browser, "document.querySelector('a[href*=\"/mirror/\"]').click()");
            Pump(() => installs.Count == 3, 15000);
            check(dbName == "test-mod.zip" && mirrors == 1 && installs.Count == 3 && Path.GetFileName(installs[2]) == "test-mod.zip",
                $"ModDB's Download now and its mirrors get Install buttons; the mirror's download is installed ({dbName}, {mirrors})");

            // Another site: no buttons, its messages are ignored, and its downloads wait for Install.
            check(Wait(browser.NavigateForTest(sites.Url("/other/"))), "a page of another site opens");
            Pump(() => false, 600);
            Run(browser, "window.chrome.webview.postMessage({type:'install',name:'thing.zip'})");
            Pump(() => false, 300);
            var buttons = Buttons(browser);
            var intentAfter = browser.IntentForTest;
            Run(browser, "document.querySelector('a').click()");
            Pump(() => browser.DownloadsForTest() is [{ Busy: false }, ..] && browser.DownloadsForTest()[0].Name == "thing.zip", 15000);
            var offered = browser.DownloadsForTest()[0];
            check(buttons == 0 && intentAfter is null && offered is { Name: "thing.zip", Installed: false, CanInstall: true } && installs.Count == 3,
                $"another site's page gets no buttons and cannot mark a download; its archive is downloaded and offered ({offered.State})");
            check(Wait(browser.InstallForTest(0)) && installs.Count == 4 && Path.GetFileName(installs[3]) == "thing.zip", "Install in the downloads strip installs it");

            // A download that is not a mod archive, marked or not, is not even downloaded.
            check(Wait(browser.NavigateForTest(sites.Url("/hub/"))), "back on the repository page");
            Run(browser, "window.chrome.webview.postMessage({type:'install',name:'setup'}); location.href = '/files/setup.exe'");
            Pump(() => browser.DownloadsForTest() is [{ Busy: false }, ..] && browser.DownloadsForTest()[0].Name == "setup.exe", 15000);
            var program = browser.DownloadsForTest()[0];
            check(program is { Name: "setup.exe", Busy: false, Installed: false, CanInstall: false } && installs.Count == 4 && program.State.StartsWith("Not downloaded") &&
                  !File.Exists(Path.Combine(ModSites.DownloadsFolder, "setup.exe")) && browser.IntentForTest is null,
                $"a program is not downloaded, so never installed or run ({program.State})");
            check(browser.DownloadsForTest().Where(d => d.Name != "setup.exe").All(d => !d.Busy && d.Installed && !d.CanInstall),
                "installed downloads offer no Install button");

            // Not web pages: not opened here.
            var before = browser.Source;
            Wait(browser.NavigateForTest("file:///C:/Windows/win.ini", 3000));
            check(browser.Source == before && notices.Any(n => n.Contains("not a web page")), "a file: link is not opened in the browser");

            check(Wait(browser.NavigateForTest(sites.Url("/hub/"))), "the repository page again, for its picture");
            Pump(() => Buttons(browser) >= 2, 5000);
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
                    <h1>repo / RFACTOR / CARS</h1>
                    <ul id="files">
                      <li><a href="/hub/files/Test%20Track%201.0.zip">Test Track 1.0.zip</a> 1 KB</li>
                      <li><a href="/hub/readme.txt">readme.txt</a></li>
                    </ul>
                    <script>setTimeout(() => { const li = document.createElement('li'); li.innerHTML = '<a href="/hub/files/Late%20Car.rar">Late Car.rar</a>'; document.getElementById('files').appendChild(li); }, 300);</script>
                    """),
                "/hub/files/Test Track 1.0.zip" => File("Test Track 1.0.zip", Archive),
                "/hub/files/Late Car.rar" => File("Late Car.rar", Archive, "application/octet-stream"),
                "/take/downloads/test-car.123/" => Html("""
                    <div class="p-title"><h1 class="p-title-value">Test Car 1.2</h1></div>
                    <a class="button--cta button button--icon--download" href="/take/downloads/test-car.123/download"><span>Download</span></a>
                    """),
                "/take/downloads/test-car.123/download" => ("302 Found", "text/plain", [], "Location: /files/test-car-1.2.zip\r\n"),
                "/files/test-car-1.2.zip" => File("test-car-1.2.zip", Archive),
                "/db/games/rfactor/downloads/test-mod" => Html("""
                    <h1>Test Mod file - rFactor</h1><h2>rFactor</h2>
                    <div class="row clear"><h5>Filename</h5> <span class="summary"> test-mod.zip </span></div>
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
