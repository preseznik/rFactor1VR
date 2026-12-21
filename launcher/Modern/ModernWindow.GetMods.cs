namespace RFactor1VR.Modern;

using System.Windows;
using System.Windows.Controls;

// Content -> Get mods (ProJict 28522f86): the mod sites in the launcher's browser (ModBrowser), whose
// Install buttons and downloads end in the Mods page's archive install (InstallArchiveFile). The
// browser starts the first time the page is shown.
internal sealed partial class ModernWindow
{
    private ModBrowser? modBrowser;

    private void BuildGetModsPage()
    {
        modBrowser = new ModBrowser(new ModBrowserHost(
            () => OpenSelected ? openPages?.PackageGame : SelectedInstall(),
            file => OpenSelected ? Task.FromResult(openPages!.ConfirmPackage(file)) : InstallArchiveFile(file), text => notice.Text = text));
        var top = new StackPanel { Margin = new Thickness(30, 18, 18, 10) };
        top.Children.Add(Shapes.Title(new TextBlock { Text = "Get mods" }));
        var hint = Ui.Hint("Browse cars and tracks on Mirafiori, OverTake and ModDB. The list on the left shows the mods on the current page. " +
                           "Choose Install in the list or on the page to download a mod and preview the changes to the installation selected on Quick drive. " +
                           "The launcher saves only mod archives (.zip, .rar, .7z) in its Downloads folder and never runs programs inside them.");
        hint.MaxWidth = 980;
        hint.HorizontalAlignment = HorizontalAlignment.Left;
        top.Children.Add(hint);
        var root = new DockPanel().Named("GetModsPage");
        DockPanel.SetDock(top, Dock.Top);
        var classicHint = hint.Text;
        hint.Loaded += (_, _) => hint.Text = OpenSelected
            ? "Install ZIP or 7z archives in the selected Open-rFactor Mods folder. Confirm the destination before copying."
            : classicHint;
        root.Children.Add(top);
        root.Children.Add(modBrowser);
        AddPage("GetMods", "Content", "Get mods", root);
        PageShown += key => { if (key == "GetMods" && !WindowClosing) _ = modBrowser.Start(); };
    }

    // Self-tests.
    internal ModBrowser? ModBrowserForTest => modBrowser;
}
