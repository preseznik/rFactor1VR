namespace RFactor1VR.Modern;

using System.Windows;
using System.Windows.Controls;

internal sealed partial class MultiplayerPage
{
    private readonly PageStack mainPanel = new(), sidePanel = new(), driveBox = new(), directPanel = new();
    private readonly StackPanel directEngine = new(), hostEngine = new(), directDrive = new(), hostDrive = new(),
        hostPassword = new(), joinPassword = new();
    private readonly WrapPanel troubleshooting = Ui.Row();
    private readonly StackPanel HostActions = new() { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right };
    private readonly RadioButton joinTab = Tab("Join"), hostTab = Tab("Host");
    private bool BrowsingWhileHosting => board != null && !hosting;
    internal PageStack[] SettingsPanels => [hostPanel,weekendPanel];

    // Modern has a fixed WPF footer. Classic keeps these controls in its embedded page.
    internal void AttachFooter(Panel footer)
    {
        mainPanel.Children.Remove(HostActions);
        footer.Children.Add(HostActions);
    }

    // In the stacked layout the page handles scrolling, including over these columns.
    private sealed class ColumnScroll : ScrollViewer
    {
        internal ColumnScroll(UIElement content)
        {
            Content = content;
            Focusable = false;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }

        protected override void OnMouseWheel(System.Windows.Input.MouseWheelEventArgs e)
        {
            if (ScrollableHeight > 0) base.OnMouseWheel(e);
        }
    }

    private void BuildLobbyLayout()
    {
        var page = new DockPanel().Named("MultiplayerContent");
        Content.Content = page;
        DockPanel.SetDock(multiplayerPanel,Dock.Top);
        page.Children.Add(multiplayerPanel);
        var body = new DockPanel();
        page.Children.Add(body);
        DockPanel.SetDock(waitingPanel,Dock.Top);
        body.Children.Add(waitingPanel);
        var preview = Ui.Card(new ColumnScroll(sidePanel)).Named("ServerPreviewCard");
        body.Children.Add(new Columns(new ColumnScroll(mainPanel),preview,985,.72,20) { FillHeight=true });
        body.SizeChanged += (_,e) => {
            if (!e.WidthChanged) return;
            var wide = e.NewSize.Width >= 1800;
            // In wide windows the columns share the remaining viewport below the header.
            Content.VerticalScrollBarVisibility = wide ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            DockPanel.SetDock(waitingPanel,wide ? Dock.Right : Dock.Top);
            waitingPanel.Width = wide ? Math.Round(e.NewSize.Width * .30) : double.NaN;
            waitingPanel.Margin = new Thickness(wide ? 20 : 0,0,0,0);
            history.Height = roster.Height = wide ? double.NaN : 105;
        };
    }

    private static RadioButton Tab(string name)
    {
        var tab = new RadioButton { GroupName="MultiplayerMode", Content=Ui.Text(name),
            MinHeight=42, MinWidth=68, FontSize=16 }.Named(name+"Mode");
        tab.SetResourceReference(FrameworkElement.StyleProperty,"SubNav");
        return tab;
    }

    private static TextButton Link(string text,string name)
    {
        var button = Ui.Button(text,name);
        button.SetResourceReference(FrameworkElement.StyleProperty,"Quiet");
        return button;
    }

    private static StackPanel Input(string title, FrameworkElement control)
    {
        var field = new StackPanel { Margin=new Thickness(0,0,0,8) };
        var label = Ui.Hint(title);
        label.Margin = new Thickness(0,0,0,5);
        field.Children.Add(label);
        field.Children.Add(control);
        System.Windows.Automation.AutomationProperties.SetName(control,title);
        if (control is NumberBox) { control.Width = double.NaN; control.HorizontalAlignment = HorizontalAlignment.Stretch; }
        return field;
    }

    private void BuildHeading()
    {
        var heading = new DockPanel { LastChildFill=false };
        var tabs = new StackPanel { Orientation=Orientation.Horizontal };
        var title = Shapes.Title(new TextBlock {Text="Multiplayer",MinWidth=176,Margin=new Thickness(0)});
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Margin = new Thickness(0,0,10,0);
        tabs.Children.Add(title);
        var divider = new Border {Width=1,Height=24,Margin=new Thickness(0,0,14,0)};
        divider.SetResourceReference(Border.BackgroundProperty,"Line");
        tabs.Children.Add(divider);
        tabs.Children.Add(joinTab);
        tabs.Children.Add(hostTab);
        joinTab.IsChecked = true;
        hostTab.Checked += (_,_) => SwitchTab(true);
        joinTab.Checked += (_,_) => SwitchTab(false);
        var tools = Link("Diagnostics…","ShowNetworkDiagnostics");
        tools.Click += (_,_) => Ui.Shown(troubleshooting,!Ui.IsShown(troubleshooting));
        playerName.Width = 155;
        var identity = Ui.Row(Ui.Text("Player name"),playerName,tools);
        identity.Margin = new Thickness(0);
        DockPanel.SetDock(identity,Dock.Right);
        heading.Children.Add(identity);
        heading.Children.Add(tabs);
        var line = new Border { Child=heading, BorderThickness=new Thickness(0,0,0,1), Margin=new Thickness(0,0,0,14) };
        line.SetResourceReference(Border.BorderBrushProperty,"LineSoft");
        multiplayerPanel.Add(line);
        multiplayerPanel.Add(troubleshooting);
        Ui.Shown(troubleshooting,false);
        roomInfo.Margin = new Thickness(0,0,0,8);
    }

    private void SwitchTab(bool host)
    {
        if (hosting == host) return;
        if (InSession || packing != null || downloading != null || chatting != null)
        {
            (hosting ? hostTab : joinTab).IsChecked = true;
            roomInfo.Text = chatting != null ? "Leave the lobby before hosting." : "Finish the current operation before switching tabs.";
            return;
        }
        // A host can inspect the browser without giving up the TCP service, password,
        // driver roster or current event. Joining requires explicitly closing the lobby.
        if (board == null)
        {
            EndLobby();
            hosting = host;
            ShowMultiplayer();
            return;
        }
        hosting = host;
        if (host) StopBrowsing();
        ShowLayout();
        Ui.Shown(waitingPanel,host);
        if (host) Signal(false);
        roomInfo.Text = host ? "Lobby open." : "Your lobby is still open. Return to Host to start or close it.";
        ActionChanged?.Invoke(MultiplayerAction);
    }

    private static void Put(FrameworkElement item, StackPanel target)
    {
        if (item.Parent == target) return;
        if (item.Parent is Panel old) old.Children.Remove(item);
        target.Children.Add(item);
    }

    private void ShowLayout()
    {
        Ui.Shown(joinPanel,!hosting);
        Ui.Shown(hostPanel,hosting);
        Ui.Shown(weekendPanel,hosting);
        Ui.Shown(HostActions,hosting);
        Ui.Shown(lobbyHint,hosting);
        Ui.Shown(publicStatus,hosting && publicRoom != null);
        Ui.Shown(portHint,hosting);
        Ui.Shown(joinPassword,!hosting && !BrowsingWhileHosting);
        Ui.Shown(joinWithCar,!hosting && !BrowsingWhileHosting && OpenSelected && chosenRoom?.Room.CarFilter == null);
        directPanel.IsEnabled = !BrowsingWhileHosting;
        if (!BrowsingWhileHosting)
        {
            Put(engine,hosting ? hostEngine : directEngine);
            Put(driveBox,hosting ? hostDrive : directDrive);
            Put(roomPassword,hosting ? hostPassword : joinPassword);
            Put(secretHint,hosting ? hostPassword : joinPassword);
        }
        UpdatePreview();
    }

    private void BuildHostEditor()
    {
        hostPanel.Add(new SectionHeading("Server") {Margin=new Thickness(0,0,0,10)});
        hostPanel.Add(new Columns(Input("Server name",roomName),Input("Engine",hostEngine),600,.50,16));
        var ports = new Columns(Input("Driver slots",seats),Input("Game port (UDP)",gamePort),290,.5,10);
        hostPanel.Add(new Columns(ports,Input("Server password (optional)",hostPassword),600,.50,16));
        publish.ToolTip = "The directory lists the event, driver count, approximate region and ping to Cloudflare. Drivers receive your address and port when entering the lobby, joining or requesting a download.";
        hostPanel.Add(Ui.Row(publish,share));
        var privacy = Ui.Hint("Guests receive your public address and port when they join or request a download.");
        hostPanel.Add(privacy);
        Ui.Shown(privacy,false);
        publish.CheckedChanged += (_,_) => Ui.Shown(privacy,publish.Checked);
        hostPanel.Add(new SectionHeading("Car and track") {Margin=new Thickness(0,10,0,10)});
        hostPanel.Add(hostDrive);
        BuildCars();
        hostPanel.Add(new SectionHeading("Event settings") {Margin=new Thickness(0,10,0,10)});
        BuildModes();
    }
}
