// The player's own ratings of cars and tracks (ProJict fbf9c292): 1 to 5 circles, or none. One file
// for every install (ratings.json beside settings.json), keyed by the Drive tab's value: the player-file
// path the game stores (GAMEDATA\VEHICLES\...VEH, ...SCN), which names the same car or track in every
// install. Each rating has its colour, and that many circles show in it: 1 red, 2 orange, 3 yellow,
// 4 light green, 5 green.
using System.Text.Json;

namespace RFactor1VR;

internal static class Ratings
{
    public const int Max = 5;
    public static readonly string[] Filters = ["All ratings", "Unrated", "1 of 5", "2 of 5", "3 of 5", "4 of 5", "5 of 5"];

    // Take one snapshot per search, rather than checking the file for every tile.
    public static Func<string, bool> Filter(int index, bool isTrack)
    {
        if (index <= 0) return _ => true;
        var values = isTrack ? Load().Tracks : Load().Cars;
        return path => values.GetValueOrDefault(path) == index - 1;
    }

    // The colours of ratings 1 to 5, as red, green, blue.
    private static readonly (byte R, byte G, byte B)[] Colours =
        [(0xE5, 0x48, 0x4D), (0xF2, 0x8A, 0x2E), (0xF4, 0xC8, 0x1E), (0x9B, 0xD8, 0x56), (0x2F, 0xB8, 0x5E)];

    public static (byte R, byte G, byte B) Colour(int rating) => Colours[Math.Clamp(rating, 1, Max) - 1];

    public static string Describe(int rating) => rating is >= 1 and <= Max ? $"Your rating: {rating} of {Max}" : "Not rated";

    private sealed class Store
    {
        public int Schema { get; set; } = 1;
        public Dictionary<string, int> Cars { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> Tracks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static Store? cache;
    private static (string Path, DateTime Written, long Length) cacheKey;

    public static string FilePath => Path.Combine(LauncherSettings.DataDirectory, "ratings.json");

    // The file as it is now (read again when another launcher window or a self-test changed it: its time,
    // or its length when two writes came within the same tick of the file's clock).
    private static Store Load()
    {
        var path = FilePath;
        var file = new FileInfo(path);
        var written = file.Exists ? file.LastWriteTimeUtc : DateTime.MinValue;
        var length = file.Exists ? file.Length : -1;
        if (cache is not null && cacheKey == (path, written, length)) return cache;
        var store = new Store();
        try
        {
            if (written != DateTime.MinValue && length <= 4 << 20 &&
                JsonSerializer.Deserialize<Store>(File.ReadAllText(path), Options) is { } read)
            {
                foreach (var (key, value) in read.Cars ?? []) if (value is >= 1 and <= Max) store.Cars[key] = value;
                foreach (var (key, value) in read.Tracks ?? []) if (value is >= 1 and <= Max) store.Tracks[key] = value;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        cache = store;
        cacheKey = (path, written, length);
        return store;
    }

    public static int Get(string? value, bool isTrack) =>
        value is { Length: > 0 } && (isTrack ? Load().Tracks : Load().Cars).TryGetValue(value, out var rating) ? rating : 0;

    // Rates a car or a track 1 to 5; 0 (or anything outside 1-5) removes its rating.
    public static void Set(string value, bool isTrack, int rating)
    {
        if (value.Length == 0) return;
        var store = Load();
        var table = isTrack ? store.Tracks : store.Cars;
        if (rating is >= 1 and <= Max) table[value] = rating;
        else if (!table.Remove(value)) return;
        var path = FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        SafeFiles.WriteAtomically(path, JsonSerializer.Serialize(store, Options) + Environment.NewLine);
        cache = store;
        var saved = new FileInfo(path);
        cacheKey = (path, saved.LastWriteTimeUtc, saved.Length);
    }
}

// The Classic interface's rating circles (Modern/Controls.cs RatingDots is the Modern twin): a click
// sets that many (on the rating already set, it clears it), the mouse over them shows what a click
// would set, and with the keyboard 1-5 set, 0 or Delete clear, Left and Right step.
internal sealed class RatingCircles : Control
{
    private int value, hover;
    public event EventHandler? Rated;

    public RatingCircles(string name)
    {
        Name = name;
        AccessibleName = "Rating";
        AccessibleRole = AccessibleRole.Slider;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Selectable |
                 ControlStyles.SupportsTransparentBackColor, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        ShowValue();
    }

    private int Diameter => Math.Max(6, Height - LauncherAppearance.Px(this, 4));
    private int Gap => (int)Math.Round(Diameter * 0.4);
    public int PreferredWidth(int height) { var d = Math.Max(6, height - LauncherAppearance.Px(this, 4)); return Ratings.Max * d + (Ratings.Max - 1) * (int)Math.Round(d * 0.4) + LauncherAppearance.Px(this, 4); }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => value;
        set { this.value = Math.Clamp(value, 0, Ratings.Max); ShowValue(); }
    }

    public void Rate(int rating)
    {
        Value = rating == value ? 0 : rating;
        Rated?.Invoke(this, EventArgs.Empty);
    }

    private ToolTip? tip;
    private void ShowValue()
    {
        AccessibleDescription = Ratings.Describe(value);
        tip ??= new ToolTip();
        tip.SetToolTip(this, Ratings.Describe(value) + (value > 0 ? ". Click a circle to change it; the same one again clears it." : ". Click a circle to rate."));
        Invalidate();
    }

    private int CircleAt(int x) => Math.Clamp((x - LauncherAppearance.Px(this, 2)) / Math.Max(1, Diameter + Gap) + 1, 1, Ratings.Max);

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (CircleAt(e.X) != hover) { hover = CircleAt(e.X); Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = 0; Invalidate(); }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        Rate(CircleAt(e.X));
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int? next = e.KeyCode switch
        {
            >= Keys.D1 and <= Keys.D5 => e.KeyCode - Keys.D0,
            >= Keys.NumPad1 and <= Keys.NumPad5 => e.KeyCode - Keys.NumPad0,
            Keys.D0 or Keys.NumPad0 or Keys.Delete or Keys.Back => 0,
            Keys.Right or Keys.Up => Math.Min(Ratings.Max, value + 1),
            Keys.Left or Keys.Down => Math.Max(0, value - 1),
            _ => null,
        };
        if (next is not { } rating) return;
        if (rating != value) { Value = rating; Rated?.Invoke(this, EventArgs.Empty); }
        e.Handled = true;
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tip?.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var shown = hover > 0 ? hover : value;
        var (r, g, b) = Ratings.Colour(Math.Max(shown, 1));
        using var fill = new SolidBrush(Color.FromArgb(hover > 0 ? 0xB0 : 0xFF, r, g, b));
        using var outline = new Pen(Color.FromArgb(150, ForeColor), Math.Max(1.2f, Diameter / 10f));
        var d = Diameter;
        var top = (Height - d) / 2;
        for (var i = 0; i < Ratings.Max; ++i)
        {
            var box = new Rectangle(LauncherAppearance.Px(this, 2) + i * (d + Gap), top, d, d);
            if (i < shown) e.Graphics.FillEllipse(fill, box);
            else { box.Inflate(-1, -1); e.Graphics.DrawEllipse(outline, box); }
        }
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle);
    }
}
