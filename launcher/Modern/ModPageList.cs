namespace RFactor1VR.Modern;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

// Get mods' list of the mods on the page shown (as ModSites.js reads them), beside the page: a filter,
// each mod's details when the pointer rests on it, and its Install (a download) or Open (a mod's own page,
// on a list of mods). A click elsewhere on a row shows the mod on the page. It folds away to a narrow
// strip, which Get mods keeps for next time.
internal sealed class ModPageList : Border
{
    public const double OpenWidth = 340, FoldedWidth = 46;
    private readonly Action<ModPageItem> install, open, point;
    private readonly DockPanel unfolded = new();
    private readonly StackPanel folded = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock count = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock foldedCount = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0), FontSize = 12 };
    private readonly TextBox filter = new TextBox { Tag = "Filter…", Margin = new Thickness(14, 0, 14, 10) }.Named("GetModsFilter");
    private readonly StackPanel rows = new StackPanel { Margin = new Thickness(6, 0, 6, 10) }.Named("GetModsList");
    private readonly TextBlock empty = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 4, 14, 12) };
    private readonly TextButton fold = Ui.Button("", "GetModsListFold"), unfold = Ui.Button("", "GetModsListUnfold");
    private readonly List<Row> all = [];
    private string emptyText = "";
    private bool collapsed;

    public event Action<bool>? CollapsedChanged;

    public ModPageList(Action<ModPageItem> install, Action<ModPageItem> open, Action<ModPageItem> point)
    {
        this.install = install;
        this.open = open;
        this.point = point;
        BorderThickness = new Thickness(0, 0, 1, 0);
        SetResourceReference(BackgroundProperty, "Panel");
        SetResourceReference(BorderBrushProperty, "LineSoft");
        foreach (var (button, label) in new[] { (fold, "Fold the list of mods away"), (unfold, "Show the list of the mods on this page") })
        {
            button.FontFamily = new FontFamily("Segoe MDL2 Assets, Segoe Fluent Icons");
            button.FontSize = 12;
            button.MinWidth = 34;
            button.ToolTip = label;
            System.Windows.Automation.AutomationProperties.SetName(button, label);
        }

        var head = new DockPanel { Margin = new Thickness(14, 10, 8, 8) };
        DockPanel.SetDock(fold, Dock.Right);
        head.Children.Add(fold);
        var title = new TextBlock { Text = "MODS ON THIS PAGE", VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(StyleProperty, "Overline");
        count.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
        var words = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(title);
        words.Children.Add(count);
        head.Children.Add(words);
        DockPanel.SetDock(head, Dock.Top);
        unfolded.Children.Add(head);
        System.Windows.Automation.AutomationProperties.SetName(filter, "Filter the mods on this page");
        Ui.Tip(filter, "Type part of a mod's name, its author, version or what the page says of it. Every word counts, in any order.");
        DockPanel.SetDock(filter, Dock.Top);
        unfolded.Children.Add(filter);
        empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var body = new StackPanel();
        body.Children.Add(empty);
        body.Children.Add(rows);
        unfolded.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });

        unfold.Margin = new Thickness(0, 10, 0, 0);
        folded.Children.Add(unfold);
        foldedCount.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
        folded.Children.Add(foldedCount);

        filter.TextChanged += (_, _) => Apply();
        filter.KeyDown += (_, e) => { if (e.Key == Key.Escape && filter.Text.Length > 0) { filter.Text = ""; e.Handled = true; } };
        fold.Click += (_, _) => Fold(true);
        unfold.Click += (_, _) => Fold(false);
        Collapsed = ModSites.LoadState().ListCollapsed;
        Show([], "");
    }

    public bool Collapsed
    {
        get => collapsed;
        set
        {
            collapsed = value;
            Child = value ? folded : unfolded;
            Width = value ? FoldedWidth : OpenWidth;
        }
    }

    private void Fold(bool value)
    {
        if (collapsed == value) return;
        Collapsed = value;
        ModSites.SetListCollapsed(value);
        CollapsedChanged?.Invoke(value);
        if (!value) filter.Focus();
    }

    // The mods of a newly read page (downloads first), or none with what to say instead.
    public void Show(IReadOnlyList<ModPageItem> items, string whenEmpty)
    {
        emptyText = whenEmpty;
        all.Clear();
        rows.Children.Clear();
        foreach (var item in items.Where(i => i.Download).Concat(items.Where(i => !i.Download)))
        {
            var row = new Row(this, item);
            all.Add(row);
            rows.Children.Add(row);
        }
        Apply();
    }

    public IReadOnlyList<ModPageItem> Items => [.. all.Select(r => r.Item)];

    // What each mod's row says under its name (installed, or how its download is going).
    public void SetStatus(Func<ModPageItem, string?> status)
    {
        foreach (var row in all) row.SetStatus(status(row.Item));
    }

    public void SetStatus(string name, string? status)
    {
        foreach (var row in all.Where(r => r.Item.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) row.SetStatus(status);
    }

    private void Apply()
    {
        var words = DriveSearch.Words(filter.Text);
        var visible = 0;
        foreach (var row in all)
        {
            var match = row.Item.Matches(words);
            row.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match) ++visible;
        }
        count.Text = all.Count == 0 ? "" : words.Length == 0 ? all.Count.ToString() : $"{visible} of {all.Count}";
        foldedCount.Text = all.Count == 0 ? "" : all.Count.ToString();
        unfold.ToolTip = all.Count == 0 ? "Show the list of the mods on this page" : $"Show the list of the {all.Count} mod(s) on this page";
        empty.Text = all.Count == 0 ? emptyText : visible == 0 ? $"No mod on this page matches “{filter.Text.Trim()}”." : "";
        empty.Visibility = empty.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // A mod's details, for its tooltip: name, what the page says of it, its description and address.
    public static FrameworkElement Details(ModPageItem item)
    {
        var panel = new StackPanel { MaxWidth = 420 };
        panel.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (item.Info.Count > 0)
        {
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (var (label, value) in item.Info)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var name = new TextBlock { Text = label, Margin = new Thickness(0, 1, 12, 1) };
                name.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1) };
                Grid.SetRow(name, grid.RowDefinitions.Count - 1);
                Grid.SetRow(text, grid.RowDefinitions.Count - 1);
                Grid.SetColumn(text, 1);
                grid.Children.Add(name);
                grid.Children.Add(text);
            }
            panel.Children.Add(grid);
        }
        if (item.About.Length > 0) panel.Children.Add(new TextBlock { Text = item.About, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        var address = new TextBlock { Text = item.Url, TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 6, 0, 0) };
        address.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
        panel.Children.Add(address);
        var hint = new TextBlock
        {
            Text = item.Download ? "Install downloads it and installs it, after showing what goes where. Click the row to see it on the page."
                                 : "Open goes to its page, where it can be installed. Click the row to see it on this page.",
            TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 6, 0, 0),
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        panel.Children.Add(hint);
        return panel;
    }

    private sealed class Row : Border
    {
        private readonly TextBlock status = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Visibility = Visibility.Collapsed };
        public ModPageItem Item { get; }
        public string Status => status.Text;

        public Row(ModPageList owner, ModPageItem item)
        {
            Item = item;
            Padding = new Thickness(8, 6, 6, 6);
            Margin = new Thickness(0, 0, 0, 2);
            SetResourceReference(CornerRadiusProperty, "Radius");
            Background = Brushes.Transparent;
            Cursor = Cursors.Hand;
            var action = Ui.Button(item.Download ? "Install" : "Open", item.Download ? "GetModsListInstall" : "GetModsListOpen");
            if (item.Download) action.SetResourceReference(StyleProperty, "Primary");
            action.VerticalAlignment = VerticalAlignment.Center;
            action.Margin = new Thickness(8, 0, 0, 0);
            action.ToolTip = item.Download ? $"Download {item.Name} and install it" : $"Open {item.Name}'s page";
            action.Click += (_, _) => { if (item.Download) owner.install(item); else owner.open(item); };
            DockPanel.SetDock(action, Dock.Right);
            var name = new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            var summary = new TextBlock { Text = item.Summary, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            summary.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            if (summary.Text.Length == 0) summary.Visibility = Visibility.Collapsed;
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(name);
            words.Children.Add(summary);
            words.Children.Add(status);
            var line = new DockPanel();
            line.Children.Add(action);
            line.Children.Add(words);
            Child = line;
            ToolTip = Details(item);
            ToolTipService.SetInitialShowDelay(this, 350);
            ToolTipService.SetShowDuration(this, 60000);
            ToolTipService.SetPlacement(this, System.Windows.Controls.Primitives.PlacementMode.Right);
            MouseEnter += (_, _) => SetResourceReference(BackgroundProperty, "FieldHover");
            MouseLeave += (_, _) => Background = Brushes.Transparent;
            MouseLeftButtonUp += (_, e) => { if (!e.Handled) owner.point(item); };
        }

        public void SetStatus(string? text)
        {
            status.Text = text ?? "";
            status.Visibility = status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            status.SetResourceReference(TextBlock.ForegroundProperty, status.Text.StartsWith('✓') || status.Text.StartsWith("Installed", StringComparison.Ordinal) ? "Good" : "Accent");
        }
    }

    // ---- self-tests ----
    internal IReadOnlyList<(ModPageItem Item, bool Visible, string Status)> RowsForTest() => [.. all.Select(r => (r.Item, r.Visibility == Visibility.Visible, r.Status))];
    internal string CountForTest => count.Text;
    internal string EmptyForTest => empty.Visibility == Visibility.Visible ? empty.Text : "";
    internal void FilterForTest(string text) => filter.Text = text;
    internal void FoldForTest(bool value) => Fold(value);
    internal void ClickForTest(int index, bool button)
    {
        var row = all[index];
        if (!button) point(row.Item);
        else if (row.Item.Download) install(row.Item);
        else open(row.Item);
    }
}
