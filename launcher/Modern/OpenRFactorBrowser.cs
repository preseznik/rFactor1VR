namespace RFactor1VR.Modern;

using System.Windows;
using System.Windows.Controls;

internal sealed partial class OpenRFactorPages
{
    internal event Action<string>? Navigate;
    private OpenCatalog? library;
    internal event Action? CatalogChanged;
    internal string? SelectedKey(bool layout) => Ui.Selected(layout ? track : car);
    internal bool CanCapture => supportsParity && Ready && ActiveProfile != null && loaded;
    internal string? BrowserFolder => valid ? Install.Game : null;
    internal void PictureChanged() => ShowPreviewChanged?.Invoke();

    internal IEnumerable<ModernWindow.BrowserEntry> Entries(bool layout)
    {
        if (library == null) yield break;
        var entries = library.Series.SelectMany(group => (layout ? group.Tracks : group.Cars)
            .Select(item => (group, item, key: OpenRFactor.ContentKey(root.Text, item.Id, layout, item.Mount))));
        foreach (var group in entries.GroupBy(e => e.key, StringComparer.OrdinalIgnoreCase))
        {
            var item = group.First().item;
            var mods = group.Select(e => new DriveContent.ModItem(e.group.Item.Id, e.group.Item.Label)).Distinct().ToList();
            yield return new ModernWindow.BrowserEntry {
                Path = group.Key, Label = item.ToString(), IsTrack = layout, Series = mods, Loose = item.Mount.Length == 0,
                Detail = item.Metadata.Length > 0 ? item.Metadata : mods[0].Label,
                Search = item.Metadata + " " + item.Id + " " + string.Join(" ", mods.Select(m => m.Label)),
                Source = PreviewFor(item, layout), Native = item
            };
        }
    }

    internal bool SelectEntry(ModernWindow.BrowserEntry entry)
    {
        if (Busy || library == null) return false;
        var group = !entry.IsTrack && entry.Native is OpenItem vehicle && ContentItem(track) is { } layout
            ? library.SeriesForCar(series.SelectedItem as OpenSeries,vehicle,layout) : null;
        group ??= library.Series.Where(s => entry.Series.Any(m => m.File.Equals(s.Item.Id, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(s => ReferenceEquals(s, series.SelectedItem)).FirstOrDefault();
        if (group == null) return false;
        var other = SelectedKey(!entry.IsTrack);
        series.SelectedItem = group;
        if (other != null && entry.IsTrack) SetSeriesCar(other);
        if (other != null && !entry.IsTrack) Ui.SelectValue(track,other);
        if (!Ui.SelectValue(entry.IsTrack ? track : car, entry.Path)) return false;
        if (mode.SelectedIndex == 0) mode.SelectedIndex = 1;
        return true;
    }

    internal List<PersonalBest> BestsFor(OpenItem item, bool layout)
    {
        string match = layout ? ResultsLayout(item) : Path.GetFileName(item.Id);
        return Results.Bests(ActiveProfile).Where(b => string.Equals(layout ? b.Track : Path.GetFileName(b.VehFile),
            match, StringComparison.OrdinalIgnoreCase)).OrderBy(b => b.Time).ToList();
    }

    private void BuildBrowser(bool layout)
    {
        string title = layout ? "Tracks" : "Cars";
        var page = Page(title, title);
        var find = new TextBox { MinWidth = 210, ToolTip = "Search by name, series, path or #tag" }.Named("Open" + title + "Find");
        var stars = Ui.Combo("Open" + title + "Ratings"); stars.ItemsSource = Ratings.Filters; stars.SelectedIndex = 0;
        var previous = Ui.Button("Previous", "Open" + title + "Previous");
        var next = Ui.Button("Next", "Open" + title + "Next");
        var count = Ui.Hint("");
        page.Add(Ui.Row(find, stars, previous, next, count));
        var tiles = new WrapPanel();
        page.Add(tiles);
        var box = layout ? track : car;
        int offset = 0;
        const int pageSize = 24;
        void Refresh()
        {
            tiles.Children.Clear();
            if (library == null) { count.Text = "Read content on Quick Drive."; return; }
            var entries = library.Series.SelectMany(s => (layout ? s.Tracks : s.Cars)
                .Select(item => (s, item, key: OpenRFactor.ContentKey(root.Text, item.Id, layout, item.Mount))))
                .GroupBy(e => e.key, StringComparer.OrdinalIgnoreCase);
            var words = DriveSearch.Words(find.Text);
            var rating = Ratings.Filter(stars.SelectedIndex,layout);
            var filtered = entries.Select(g => g.FirstOrDefault(e => ReferenceEquals(e.s,series.SelectedItem)) is { s: not null } current
                    ? current : g.First())
                .Where(e => rating(e.key) && DriveSearch.Matches(new Option(e.key,e.item.ToString()), words,
                    e.item.Metadata + " " + e.item.Id + " " + e.s.Item.Label))
                .OrderBy(e => e.item.Label,StringComparer.CurrentCultureIgnoreCase).ToList();
            offset = Math.Clamp(offset,0,Math.Max(0,(filtered.Count-1)/pageSize*pageSize));
            previous.IsEnabled = offset>0; next.IsEnabled = offset+pageSize<filtered.Count;
            count.Text = filtered.Count == 0 ? "No matches" : $"{offset+1}–{Math.Min(filtered.Count,offset+pageSize)} of {filtered.Count}";
            foreach (var e in filtered.Skip(offset).Take(pageSize))
            {
                var tile = new ModernWindow.BrowserTile(new ModernWindow.BrowserEntry {
                    Path=e.key,Label=e.item.ToString(),Detail=e.item.Metadata.Length>0?e.item.Metadata:e.s.Item.Label,
                    IsTrack=layout,Loose=false,Series=[],Search=e.item.Metadata
                }) { Driving = Ui.Selected(box)==e.key };
                var button = new Button { Content=tile, Padding=new Thickness(0), Margin=new Thickness(4) };
                button.Click += (_,_) => {
                    series.SelectedItem=e.s;
                    Ui.SelectValue(box,e.key);
                    if (mode.SelectedIndex==0) mode.SelectedIndex=1;
                    Navigate?.Invoke("Drive");
                };
                tiles.Children.Add(button);
                tile.Show(OpenPicture(e.item,layout,220));
            }
        }
        page.Loaded += (_,_) => Refresh();
        CatalogChanged += () => { if (page.IsLoaded) Refresh(); };
        find.TextChanged += (_,_) => { offset=0; Refresh(); };
        stars.SelectionChanged += (_,_) => { offset=0; Refresh(); };
        previous.Click += (_,_) => { offset-=pageSize; Refresh(); };
        next.Click += (_,_) => { offset+=pageSize; Refresh(); };
    }
}
