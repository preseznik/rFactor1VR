namespace RFactor1VR.Modern;

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

// What the Get mods browser needs from the window it is in: the install mods go into, the launcher's own
// archive install (preview, confirm, receipt), and its notice line.
internal sealed class ModBrowserHost(Func<string?> game, Func<string, Task<bool>> install, Action<string> notice)
{
    public string? Game => game();
    public Task<bool> InstallArchive(string path) => install(path);
    public void Notice(string text) => notice(text);
}

// Get mods (ProJict 28522f86): the mod sites in a browser (WebView2, Windows' Edge engine) inside the
// launcher, shown as they are. On the sites it knows (ModSites.cs) ModSites.js puts an Install button
// beside each mod archive; a click marks the next download for installing and follows the site's own
// link. Downloads show in the strip below the page and go to the launcher's Downloads folder: a marked
// archive is installed when it arrives (the launcher's install, which asks first), any other archive can
// be with its Install button. Other files are not downloaded at all, so nothing downloaded is ever run. The browser's
// sign-ins and cookies are kept in the launcher's data folder (Clear sign-ins removes them).
internal sealed class ModBrowser : DockPanel
{
    private readonly ModBrowserHost host;
    private readonly Grid viewHost = new();
    private readonly TextBox address = new TextBox { MinWidth = 320 }.Named("GetModsAddress");
    private readonly TextButton back = Ui.Button("\uE72B", "GetModsBack"), forward = Ui.Button("\uE72A", "GetModsForward"), reload = Ui.Button("\uE72C", "GetModsReload");
    private readonly TextButton outside = Ui.Button("Open in your browser", "GetModsOutside"), clear = Ui.Button("Clear sign-ins", "GetModsClear");
    private readonly TextButton openDownloads = Ui.Button("Downloads folder", "GetModsDownloadsFolder");
    private readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
    private readonly StackPanel messageStack = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextButton getRuntime = Ui.Button("Get the WebView2 Runtime from Microsoft", "GetModsRuntime");
    private readonly StackPanel rows = new StackPanel().Named("GetModsDownloads");
    private readonly Border strip;
    private readonly ModPageList list;
    private HashSet<string> installed = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DownloadRow> downloads = [];
    private WebView2? view;
    private Task<bool>? starting;
    private string? scriptId;
    private ModInstallIntent? intent;
    private TaskCompletionSource<bool>? navigated;

    public const string RuntimePage = "https://developer.microsoft.com/microsoft-edge/webview2/";

    public ModBrowser(ModBrowserHost host)
    {
        this.host = host;
        // The bar: back, forward, reload, the address, the known sites, and the rest.
        foreach (var (button, label) in new[] { (back, "Back"), (forward, "Forward"), (reload, "Reload") })
        {
            button.MinWidth = 40;
            button.FontFamily = new FontFamily("Segoe MDL2 Assets, Segoe Fluent Icons");
            button.FontSize = 13;
            button.ToolTip = label;
            System.Windows.Automation.AutomationProperties.SetName(button, label);
        }
        System.Windows.Automation.AutomationProperties.SetName(address, "Address");
        address.Width = 360;
        var bar = Ui.Row(back, forward, reload, address);
        foreach (var site in ModSites.Known)
        {
            var go = Ui.Button(site.Name, "GetModsSite" + new string([.. site.Name.Where(char.IsLetterOrDigit)]));
            Ui.Tip(go, site.Note);
            go.Click += (_, _) => Navigate(site.Home);
            bar.Children.Add(go);
        }
        bar.Children.Add(outside);
        bar.Children.Add(clear);
        bar.Margin = new Thickness(30, 0, 18, 8);
        Ui.Tip(outside, "Opens this page in your own web browser.");
        Ui.Tip(clear, "Signs you out of the sites here and removes their cookies and what this browser kept of them.");
        SetDock(bar, Dock.Top);
        Children.Add(bar);

        // Below the page: the downloads.
        var stripStack = new StackPanel();
        var stripHead = new DockPanel();
        var heading = new TextBlock { Text = "DOWNLOADS", VerticalAlignment = VerticalAlignment.Center };
        heading.SetResourceReference(StyleProperty, "Overline");
        DockPanel.SetDock(openDownloads, Dock.Right);
        stripHead.Children.Add(openDownloads);
        stripHead.Children.Add(heading);
        stripStack.Children.Add(stripHead);
        stripStack.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        strip = new Border { Child = stripStack, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(30, 8, 18, 10), Visibility = Visibility.Collapsed };
        strip.SetResourceReference(Border.BackgroundProperty, "Panel");
        strip.SetResourceReference(Border.BorderBrushProperty, "LineSoft");
        SetDock(strip, Dock.Bottom);
        Children.Add(strip);

        // The page, or why there is none.
        message.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        messageStack.Children.Add(message);
        getRuntime.Margin = new Thickness(0, 12, 0, 0);
        getRuntime.HorizontalAlignment = HorizontalAlignment.Center;
        Ui.Shown(getRuntime, false);
        messageStack.Children.Add(getRuntime);
        viewHost.Children.Add(messageStack);
        viewHost.SetResourceReference(Panel.BackgroundProperty, "Field");
        // Beside the page: the mods on it.
        list = new ModPageList(InstallFromList, item => Navigate(item.Url), item => PostToPage(new { type = "point", id = item.Id }));
        list.Show([], "Open one of the mod sites above.");
        SetDock(list, Dock.Left);
        Children.Add(list);
        Children.Add(viewHost);
        message.Text = "Loading the browser…";

        back.Click += (_, _) => { if (view?.CanGoBack == true) view.GoBack(); };
        forward.Click += (_, _) => { if (view?.CanGoForward == true) view.GoForward(); };
        reload.Click += (_, _) => view?.Reload();
        address.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Navigate(address.Text); e.Handled = true; } };
        outside.Click += (_, _) => OpenOutside(view?.Source?.ToString());
        clear.Click += async (_, _) => await ClearSignIns();
        openDownloads.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(ModSites.DownloadsFolder);
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { ModSites.DownloadsFolder }, UseShellExecute = false })?.Dispose();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { host.Notice(error.Message); }
        };
        getRuntime.Click += (_, _) => OpenOutside(RuntimePage);
        EnableBar();
    }

    public bool Ready => view?.CoreWebView2 is not null;
    public Uri? Source => view?.Source;

    // Starts the browser the first time it is shown (Windows' WebView2 Runtime, with the launcher's own
    // profile) and opens the first site. False when it cannot start; the page then says why.
    public Task<bool> Start() => starting ??= StartAsync();

    private async Task<bool> StartAsync()
    {
        try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException)
        {
            message.Text = "Get mods shows the mod sites with Microsoft Edge WebView2, which comes with Windows 11 and most Windows 10 PCs but is missing here. " +
                           "Install the WebView2 Runtime from Microsoft, then open this page again. Mods you download yourself install with Install from archive….";
            Ui.Shown(getRuntime, true);
            starting = null; // try again next time
            return false;
        }
        try
        {
            Directory.CreateDirectory(ModSites.BrowserDataFolder);
            var environment = await CoreWebView2Environment.CreateAsync(null, ModSites.BrowserDataFolder);
            var created = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.White }.Named("GetModsView");
            viewHost.Children.Add(created);
            await created.EnsureCoreWebView2Async(environment);
            var core = created.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsWebMessageEnabled = true;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
            core.NavigationStarting += (_, e) =>
            {
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "about" or "data" or "blob") return;
                e.Cancel = true; // file:, mailto: and other programs' links are not followed from here
                host.Notice("That link is not a web page, so it was not opened here: " + e.Uri);
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true; // one view: links that open a window open here
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") core.Navigate(uri.AbsoluteUri);
            };
            core.SourceChanged += (_, e) =>
            {
                address.Text = core.Source;
                EnableBar();
                if (e.IsNewDocument) list.Show([], KnownPage ? "Reading the page…" : NotASite);
            };
            core.HistoryChanged += (_, _) => EnableBar();
            core.NavigationCompleted += (_, e) =>
            {
                EnableBar();
                SendInstalled();
                if (KnownPage) PostToPage(new { type = "list" });
                if (list.Items.Count == 0) list.Show([], KnownPage ? NothingFound : core.Source == "about:blank" ? "Open one of the mod sites above." : NotASite);
                navigated?.TrySetResult(e.IsSuccess);
            };
            core.WebMessageReceived += (_, e) =>
            {
                var json = e.WebMessageAsJson;
                if (ModSites.ReadMessage(e.Source, json, DateTime.UtcNow) is { } wanted) intent = wanted;
                else if (e.Source == core.Source && ModSites.ReadFound(e.Source, json) is { } items)
                {
                    list.Show(items, NothingFound);
                    list.SetStatus(ListStatus);
                }
            };
            core.DownloadStarting += OnDownloadStarting;
            core.PermissionRequested += (_, e) =>
            {
                // The list's Install clicks the page's link for it, which Edge counts as the page downloading on its
                // own: the known sites may, more than once. Nothing else (notifications, location, camera…) is given.
                var site = Uri.TryCreate(e.Uri, UriKind.Absolute, out var asking) ? ModSites.Match(asking) : null;
                e.State = e.PermissionKind == CoreWebView2PermissionKind.MultipleAutomaticDownloads && site is not null
                    ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            };
            view = created;
            await RegisterScript();
            message.Text = "";
            Ui.Shown(messageStack, false);
            EnableBar();
            core.Navigate(MainForm.SelfTesting ? "about:blank" : ModSites.Known[0].Home); // self-tests open no real site
            return true;
        }
        catch (Exception error) when (error is WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException or InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            message.Text = "The browser could not start: " + error.Message;
            Ui.Shown(messageStack, true);
            starting = null;
            return false;
        }
    }

    private void EnableBar()
    {
        back.IsEnabled = view?.CanGoBack == true;
        forward.IsEnabled = view?.CanGoForward == true;
        reload.IsEnabled = outside.IsEnabled = clear.IsEnabled = address.IsEnabled = Ready;
    }

    public void Navigate(string text)
    {
        if (view?.CoreWebView2 is not { } core) return;
        text = text.Trim();
        if (text.Length == 0) return;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") core.Navigate(uri.AbsoluteUri);
        else host.Notice("That is not a web address: " + text);
    }

    private void OpenOutside(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { host.Notice(error.Message); }
    }

    private async Task ClearSignIns()
    {
        if (view?.CoreWebView2 is not { } core) return;
        if (!ModernDialog.Confirm(Window.GetWindow(this), "Sign out of the mod sites in this browser and remove their cookies and what it kept of them?", "Clear sign-ins", "Clear")) return;
        await core.Profile.ClearBrowsingDataAsync();
        host.Notice("Signed out of the mod sites here and removed their cookies.");
        core.Reload();
    }

    private const string NotASite = "Get mods lists mods from Mirafiori's rFactor tracks and cars folders, OverTake and ModDB. You can still install archives downloaded from this page below.";
    private const string NothingFound = "No mods on this page. Open a folder of the repository, a mod's page or a list of mods.";

    private bool KnownPage => ModSites.Match(view?.Source) is not null;

    // A message to the page's script (ModSites.js), if it is there to read it.
    private void PostToPage(object message)
    {
        if (view?.CoreWebView2 is not { } core) return;
        try { core.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(message)); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException) { }
    }

    // The installed archives, in every page from now on and in the one shown.
    private async Task RegisterScript()
    {
        if (view?.CoreWebView2 is not { } core) return;
        installed = new HashSet<string>(ModSites.InstalledNames(host.Game), StringComparer.OrdinalIgnoreCase);
        if (scriptId is not null) core.RemoveScriptToExecuteOnDocumentCreated(scriptId);
        scriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(ModSites.Script(installed));
    }

    private void SendInstalled()
    {
        if (view?.CoreWebView2 is not { } core) return;
        try { core.PostWebMessageAsJson(ModSites.InstalledMessage(installed)); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException) { }
        list.SetStatus(ListStatus);
    }

    // The list's Install: marks the next download for installing, as the page's own Install button does, and
    // follows the mod's link as a click on it would (from this page).
    private void InstallFromList(ModPageItem item)
    {
        if (view?.CoreWebView2 is not { } core || !Uri.TryCreate(item.Url, UriKind.Absolute, out var link) || link.Scheme is not ("http" or "https")) return;
        intent = new ModInstallIntent(ModSites.Match(view.Source)?.Name ?? "", item.Name, DateTime.UtcNow);
        list.SetStatus(item.Name, "Starting the download…");
        try { core.NavigateWithWebResourceRequest(core.Environment.CreateWebResourceRequest(link.AbsoluteUri, "GET", null, "Referer: " + core.Source)); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException) { core.Navigate(link.AbsoluteUri); }
    }

    // What the list says of a mod: how its download is going, else whether it is installed.
    private string? ListStatus(ModPageItem item) =>
        downloads.FirstOrDefault(d => item.Name.Equals(d.Page, StringComparison.OrdinalIgnoreCase))?.State is { Length: > 0 } state ? state
        : installed.Contains(item.Name) ? "✓ Installed" : null;

    private void DownloadChanged(DownloadRow row)
    {
        if (row.Page is { } page) list.SetStatus(page, row.State);
    }

    // Another install was chosen, or a mod installed or removed: the pages show it.
    public async void InstalledChanged()
    {
        if (!Ready) return;
        await RegisterScript();
        SendInstalled();
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var name = ModSites.SafeFileName(Path.GetFileName(e.ResultFilePath));
        var marked = intent is { } fresh && fresh.Fresh(DateTime.UtcNow) ? intent : null;
        if (marked is not null) intent = null;
        if (!ModSites.IsArchive(name))
        {
            // Only mod archives: the launcher installs nothing else, and runs nothing it downloads.
            e.Cancel = true;
            e.Handled = true;
            var row = new DownloadRow(this, null, Path.Combine(ModSites.DownloadsFolder, name), null);
            row.Refused("Not downloaded: Get mods only downloads mod archives (.zip, .rar, .7z). For other files, use Open in your browser.");
            Add(row);
            return;
        }
        try { Directory.CreateDirectory(ModSites.DownloadsFolder); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { host.Notice("The downloads folder could not be made: " + error.Message); e.Cancel = true; return; }
        var path = ModSites.TargetPath(ModSites.DownloadsFolder, name, downloads.Where(d => d.Busy).Select(d => d.Path));
        e.ResultFilePath = path;
        e.Handled = true; // the strip shows it, not Edge's download bubble
        Add(new DownloadRow(this, e.DownloadOperation, path, marked?.Name));
    }

    private void Add(DownloadRow row)
    {
        downloads.Insert(0, row);
        rows.Children.Insert(0, row);
        strip.Visibility = Visibility.Visible;
    }

    private async Task Install(DownloadRow row)
    {
        if (host.Game is null) { row.Say("Choose an rFactor install first (Quick drive), then Install."); row.Offer(); return; }
        row.Installing();
        bool installed;
        try { installed = await host.InstallArchive(row.Path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { row.Say("Not installed: " + error.Message); row.Offer(); return; }
        row.Installed(installed);
        if (!installed) return;
        ModSites.Remember(row.Page, Path.GetFileName(row.Path));
        InstalledChanged();
    }

    // A download in the strip: its name, how far it got, and what can be done with it.
    private sealed class DownloadRow : DockPanel
    {
        private readonly ModBrowser owner;
        private readonly CoreWebView2DownloadOperation? operation;
        private readonly TextBlock name = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock state = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        private readonly ColumnDefinition doneColumn = new() { Width = new GridLength(0, GridUnitType.Star) }, leftColumn = new() { Width = new GridLength(1, GridUnitType.Star) };
        private readonly Grid bar = new() { Width = 140, Height = 6, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly TextButton install = Ui.Button("Install", "GetModsInstall"), show = Ui.Button("Show in folder", "GetModsShow"), cancel = Ui.Button("Cancel", "GetModsCancel");
        private readonly bool installWhenDone;
        public string? Page { get; } // the name the Install click gave, for a marked download
        public string Path { get; private set; }
        public bool Busy { get; private set; } = true;
        public string State => state.Text;
        public string FileName => name.Text;
        public bool CanInstall => install.Visibility == Visibility.Visible;
        public bool WasInstalled { get; private set; }

        public DownloadRow(ModBrowser owner, CoreWebView2DownloadOperation? operation, string path, string? page)
        {
            this.owner = owner;
            this.operation = operation;
            Page = page;
            installWhenDone = page is not null;
            Path = path;
            Margin = new Thickness(0, 4, 0, 0);
            name.Text = System.IO.Path.GetFileName(path);
            name.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            state.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            bar.ColumnDefinitions.Add(doneColumn);
            bar.ColumnDefinitions.Add(leftColumn);
            var done = new Border();
            done.SetResourceReference(Border.BackgroundProperty, "AccentFill");
            var left = new Border();
            left.SetResourceReference(Border.BackgroundProperty, "Field");
            Grid.SetColumn(left, 1);
            bar.Children.Add(done);
            bar.Children.Add(left);
            var buttons = Ui.Row(install, show, cancel);
            buttons.Margin = new Thickness(12, 0, 0, 0);
            install.SetResourceReference(StyleProperty, "Primary");
            SetDock(buttons, Dock.Right);
            Children.Add(buttons);
            var words = new StackPanel { Orientation = Orientation.Horizontal };
            words.Children.Add(name);
            words.Children.Add(bar);
            words.Children.Add(state);
            Children.Add(words);
            Ui.Shown(install, false);
            Ui.Shown(show, false);
            install.Click += async (_, _) => await owner.Install(this);
            show.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + Path }, UseShellExecute = false })?.Dispose(); }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { owner.host.Notice(error.Message); }
            };
            cancel.Click += (_, _) => operation?.Cancel();
            Say(installWhenDone ? "Downloading, to install…" : "Downloading…");
            if (operation is null) return;
            operation.BytesReceivedChanged += (_, _) => Progress();
            operation.StateChanged += async (_, _) => await Changed();
        }

        private void Progress()
        {
            if (operation is null) return;
            var total = operation.TotalBytesToReceive is { } t && t > 0 ? (long)t : 0;
            var got = operation.BytesReceived;
            var fraction = total > 0 ? Math.Clamp(got / (double)total, 0, 1) : 0;
            doneColumn.Width = new GridLength(fraction, GridUnitType.Star);
            leftColumn.Width = new GridLength(1 - fraction, GridUnitType.Star);
            Say((installWhenDone ? "Downloading, to install: " : "Downloading: ") + ModArchiveInstaller.FormatBytes(got) + (total > 0 ? " of " + ModArchiveInstaller.FormatBytes(total) : ""));
        }

        private async Task Changed()
        {
            if (operation is null) return;
            switch (operation.State)
            {
                case CoreWebView2DownloadState.Completed:
                    Busy = false;
                    if (!string.IsNullOrEmpty(operation.ResultFilePath)) Path = operation.ResultFilePath;
                    Ui.Shown(cancel, false);
                    Ui.Shown(bar, false);
                    Ui.Shown(show, true);
                    if (installWhenDone) await owner.Install(this);
                    else { Say("Downloaded."); Offer(); }
                    break;
                case CoreWebView2DownloadState.Interrupted:
                    Busy = false;
                    Ui.Shown(cancel, false);
                    Ui.Shown(bar, false);
                    Say(operation.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled ? "Cancelled." : "Stopped: " + Words(operation.InterruptReason.ToString()) + ".");
                    break;
            }
        }

        private static string Words(string name) => System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();

        public void Say(string text)
        {
            state.Text = text;
            owner.DownloadChanged(this);
        }

        public void Refused(string text)
        {
            Busy = false;
            Ui.Shown(cancel, false);
            Ui.Shown(bar, false);
            Say(text);
        }

        public void Installing()
        {
            Ui.Shown(install, false);
            Say("Installing…");
        }
        public void Offer() => Ui.Shown(install, ModSites.IsArchive(Path) && !Busy);

        public void Installed(bool installed)
        {
            WasInstalled = installed;
            Say(installed ? "Installed." : "Not installed.");
            if (!installed) Offer();
        }
    }

    // ---- self-tests ----
    internal async Task<bool> NavigateForTest(string url, int milliseconds = 15000)
    {
        if (view?.CoreWebView2 is not { } core) return false;
        navigated = new TaskCompletionSource<bool>();
        core.Navigate(url);
        var finished = await Task.WhenAny(navigated.Task, Task.Delay(milliseconds));
        return finished == navigated.Task && navigated.Task.Result;
    }

    internal async Task<string> ScriptForTest(string script) => view?.CoreWebView2 is { } core ? await core.ExecuteScriptAsync(script) : "";

    internal ModInstallIntent? IntentForTest => intent;

    internal void InstalledForTest(IEnumerable<string> names)
    {
        installed = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        SendInstalled();
    }

    internal ModPageList ListForTest => list;

    // The page as the browser shows it (WebView2 draws outside WPF, so window pictures leave it blank).
    internal async Task<System.Windows.Media.Imaging.BitmapSource?> CaptureForTest()
    {
        if (view?.CoreWebView2 is not { } core) return null;
        using var stream = new MemoryStream();
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        stream.Position = 0;
        var image = System.Windows.Media.Imaging.BitmapFrame.Create(stream, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        image.Freeze();
        return image;
    }

    internal FrameworkElement? ViewForTest => view;

    internal IReadOnlyList<(string Name, string State, bool Busy, bool CanInstall, bool Installed, string Path)> DownloadsForTest() =>
        [.. downloads.Select(d => (d.FileName, d.State, d.Busy, d.CanInstall, d.WasInstalled, d.Path))];

    internal async Task<bool> InstallForTest(int index)
    {
        if (index < 0 || index >= downloads.Count || !downloads[index].CanInstall) return false;
        await Install(downloads[index]);
        return downloads[index].WasInstalled;
    }
}
