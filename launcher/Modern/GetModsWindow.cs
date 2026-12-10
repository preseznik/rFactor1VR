namespace RFactor1VR.Modern;

using System.Windows;
using System.Windows.Media;

// Get mods for the Classic interface (its Mods tab's Get mods… button): the Modern interface's browser
// (ModBrowser) in a window of its own, in the Modern colours, installing with the Classic window's install.
internal sealed class GetModsWindow : Window
{
    public ModBrowser Browser { get; }

    public GetModsWindow(ModBrowserHost host)
    {
        Resources.MergedDictionaries.Add(new Theme());
        Title = "Get mods - rFactor 1 VR";
        Width = 1280;
        Height = 860;
        MinWidth = 820;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        SetResourceReference(BackgroundProperty, "PanelHigh");
        SetResourceReference(ForegroundProperty, "Ink");
        Browser = new ModBrowser(host) { Margin = new Thickness(0, 14, 0, 0) };
        Content = Browser;
        Loaded += (_, _) => _ = Browser.Start();
    }
}
