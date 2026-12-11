namespace RFactor1VR;

internal sealed class DriveColumns : Panel
{
    private readonly Control left, right;
    private readonly int breakpoint;
    private bool arranging;

    public DriveColumns(Control left, Control right, int breakpoint)
    {
        this.left = left;
        this.right = right;
        this.breakpoint = breakpoint;
        TabStop = false;
        Margin = new Padding(0, 0, 0, 12);
        Controls.AddRange([left, right]);
        left.SizeChanged += (_, _) => PerformLayout();
        right.SizeChanged += (_, _) => PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (arranging || left is null || Width <= 0) return;
        arranging = true;
        try
        {
            var gap = LauncherAppearance.Px(this, 12);
            var available = Math.Max(1, Width - Padding.Horizontal);
            var wide = available >= LauncherAppearance.Px(this, breakpoint);
            var column = wide ? (available - gap) / 2 : available;
            left.SetBounds(Padding.Left, Padding.Top, column, left.Height);
            left.PerformLayout();
            right.SetBounds(wide ? Padding.Left + column + gap : Padding.Left, wide ? Padding.Top : left.Bottom + gap,
                wide ? available - column - gap : available, right.Height);
            right.PerformLayout();
            Height = Math.Max(left.Bottom, right.Bottom) + Padding.Bottom;
        }
        finally { arranging = false; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Tag is not "drive-surface" || !LauncherAppearance.Modern || SystemInformation.HighContrast) return;
        using var pen = new Pen(LauncherAppearance.Line);
        e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
    }
}

internal sealed class DrivePreviewCard : Panel
{
    private readonly Label heading;
    private readonly Label empty;
    private readonly PictureBox image;
    private readonly ComboBox selector;
    private readonly bool isTrack;
    public Button Browse { get; }
    public Button PreviewMenu { get; }
    public Button CaptureButton { get; }
    public RatingCircles Rating { get; }

    public DrivePreviewCard(string title, ComboBox selector, bool isTrack)
    {
        this.selector = selector;
        this.isTrack = isTrack;
        Name = selector.Name + "Card";
        Tag = "drive-surface";
        TabStop = false;
        heading = new Label { Text = title, Font = new Font(Font.FontFamily, 13, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft, Tag = "drive-surface" };
        Browse = new Button { Text = "Browse", Name = selector.Name + "Browse", AccessibleName = "Browse " + title.ToLowerInvariant() + "s", UseMnemonic = false };
        PreviewMenu = new Button { Text = "⋯", Name = selector.Name + "PreviewMenu", AccessibleName = title + " preview options", UseMnemonic = false };
        image = new PictureBox { Name = selector.Name + "Preview", SizeMode = PictureBoxSizeMode.Zoom, Tag = "preview-canvas", AccessibleName = title + " preview", TabStop = false };
        empty = new Label { Text = "Select " + (title == "Car" ? "a car" : "a track"), Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter, Tag = "preview-empty", UseMnemonic = false };
        CaptureButton = new Button { Name = selector.Name + "CapturePreview", Text = "Capture car preview", Visible = false, AutoSize = true, UseMnemonic = false };
        image.Controls.Add(empty);
        image.Controls.Add(CaptureButton);
        CaptureButton.BringToFront();
        image.Resize += (_, _) => PlaceCapture();
        selector.AccessibleName = title;
        Rating = new RatingCircles(selector.Name + "Rating") { Tag = "drive-surface" };
        Rating.AccessibleName = "Your rating of this " + title.ToLowerInvariant();
        Controls.AddRange([heading, Rating, Browse, PreviewMenu, image, selector]);
        selector.SelectedIndexChanged += (_, _) => { Invalidate(); ShowRating(); };
        ShowRating();
    }

    // The selected car's or track's rating (Ratings.cs; none shown without a selection).
    public void ShowRating()
    {
        var value = (selector.SelectedItem as Option)?.Value;
        Rating.Value = Ratings.Get(value, isTrack);
        Rating.Visible = value is not null;
    }

    public void ShowPreview(Image? next, string fallback, bool canCapture = false)
    {
        var old = image.Image;
        image.Image = next;
        old?.Dispose();
        empty.Text = fallback;
        empty.Visible = next is null;
        CaptureButton.Visible = next is null && canCapture;
        empty.Padding = next is null && canCapture ? new Padding(0, 0, 0, LauncherAppearance.Px(this, 36)) : Padding.Empty;
        PlaceCapture();
        image.AccessibleDescription = next is null ? fallback : selector.Text;
    }

    private void PlaceCapture()
    {
        CaptureButton.Size = CaptureButton.GetPreferredSize(Size.Empty);
        CaptureButton.Location = new Point(Math.Max(0, (image.Width - CaptureButton.Width) / 2), image.Height / 2 + LauncherAppearance.Px(this, 6));
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (image is null || Width < 4) return;
        int Px(int n) => LauncherAppearance.Px(this, n);
        var inset = Px(9);
        var bar = Px(42);
        var inner = Math.Max(1, Width - 2*inset);
        var pictureHeight = Math.Clamp(inner / 2, Px(120), Px(325));
        PreviewMenu.SetBounds(Width - inset - Px(34), Px(7), Px(34), Px(28));
        Browse.SetBounds(PreviewMenu.Left - Px(83), Px(7), Px(76), Px(28));
        var ratingWidth = Rating.PreferredWidth(Px(20));
        Rating.SetBounds(Browse.Left - Px(12) - ratingWidth, Px(11), ratingWidth, Px(20));
        heading.SetBounds(inset + Px(3), 0, Math.Max(1, Rating.Left - inset - Px(6)), bar);
        image.SetBounds(inset, bar, inner, pictureHeight);
        selector.SetBounds(inset, image.Bottom + Px(9), inner, selector.PreferredHeight);
        Height = selector.Bottom + inset;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!LauncherAppearance.Modern || SystemInformation.HighContrast) return;
        using var pen = new Pen(LauncherAppearance.Line);
        e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { var old = image.Image; image.Image = null; old?.Dispose(); }
        base.Dispose(disposing);
    }
}

internal sealed class DriveContentPicker : LauncherForm
{
    private readonly TextBox search = new() { Name = "ContentSearch", AccessibleName = "Search", Dock = DockStyle.Fill };
    private readonly ListBox results = new() { Name = "ContentResults", Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly Button select = new() { Text = "Select", Name = "SelectContent", DialogResult = DialogResult.OK, AutoSize = true };
    private readonly Option[] items;
    private readonly bool isTrack;
    private readonly ComboBox rating = new() { Name = "ContentRatingFilter", AccessibleName = "Filter by exact rating", DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox tags = new() { Name = "ContentTags", AccessibleName = "Your tags", PlaceholderText = "Your #tags", Dock = DockStyle.Fill, MaxLength = 1600 };
    private readonly Label builtIn = new() { AutoSize = true, UseMnemonic = false };
    private readonly Func<string, string>? searchText;

    // searchText: more words to find an item by (DriveContent.SearchText), besides its name and value.
    public DriveContentPicker(string title, Option[] items, string? current, Func<string, string>? searchText = null, bool isTrack = false)
    {
        this.items = items;
        this.isTrack = isTrack;
        rating.Items.AddRange(Ratings.Filters);
        rating.SelectedIndex = 0;
        this.searchText = searchText;
        Text = "Browse " + title;
        search.PlaceholderText = "Search " + title + " or #tags";
        results.AccessibleName = title;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(560, 420);
        MinimumSize = new Size(370, 290);
        ShowInTaskbar = false;
        MinimizeBox = false;
        Font = new Font("Segoe UI", 10);
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.AddRange([select, cancel]);
        var layout = new TableLayoutPanel { ColumnCount = 2, RowCount = 5, Dock = DockStyle.Fill, Padding = new Padding(14) };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        search.Margin = new Padding(0, 0, 0, 9);
        results.Margin = new Padding(0, 0, 0, 10);
        layout.Controls.Add(search, 0, 0);
        layout.Controls.Add(rating, 1, 0);
        layout.Controls.Add(results, 0, 1);
        layout.SetColumnSpan(results, 2);
        layout.Controls.Add(builtIn, 0, 2);
        layout.SetColumnSpan(builtIn, 2);
        layout.Controls.Add(tags, 0, 3);
        var save = new Button { Name = "SaveTags", Text = "Save tags", AutoSize = true };
        layout.Controls.Add(save, 1, 3);
        layout.Controls.Add(actions, 0, 4);
        layout.SetColumnSpan(actions, 2);
        rating.SelectedIndexChanged += (_, _) => Filter(Selection);
        save.Click += (_, _) =>
        {
            if (Selection is not { } path) return;
            try { ContentTags.Save(path, tags.Text); Filter(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
            {
                MessageBox.Show(this, error.Message, "Could not save tags", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        Controls.Add(layout);
        AcceptButton = select;
        CancelButton = cancel;
        search.TextChanged += (_, _) => Filter(Selection);
        results.DoubleClick += (_, _) => { if (Selection is not null) DialogResult = DialogResult.OK; };
        results.SelectedIndexChanged += (_, _) =>
        {
            select.Enabled = save.Enabled = tags.Enabled = Selection is not null;
            builtIn.Text = Selection is { } path ? ContentTags.BuiltIn(path) : "";
            tags.Text = Selection is { } value ? ContentTags.Personal(value) : "";
        };
        Filter(current);
        ActiveControl = search;
    }

    public string? Selection => (results.SelectedItem as Option)?.Value;

    internal static bool Matches(Option item, string query, string search = "") => DriveSearch.Matches(item, DriveSearch.Words(query), search);

    private void Filter(string? current)
    {
        results.BeginUpdate();
        try
        {
            results.Items.Clear();
            var include = Ratings.Filter(rating.SelectedIndex, isTrack);
            results.Items.AddRange(items.Where(item => include(item.Value) && Matches(item, search.Text, searchText?.Invoke(item.Value) ?? "")).ToArray());
            var selected = items.FirstOrDefault(item => item.Value.Equals(current, StringComparison.OrdinalIgnoreCase));
            if (selected is not null) results.SelectedItem = selected;
            if (results.SelectedIndex < 0 && results.Items.Count > 0) results.SelectedIndex = 0;
            select.Enabled = Selection is not null;
        }
        finally { results.EndUpdate(); }
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (search.Focused && keyData is Keys.Down or Keys.Up && results.Items.Count > 0)
        {
            results.SelectedIndex = Math.Clamp(results.SelectedIndex + (keyData == Keys.Down ? 1 : -1), 0, results.Items.Count - 1);
            results.Focus();
            return true;
        }
        return base.ProcessCmdKey(ref message, keyData);
    }
}
