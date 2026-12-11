namespace RFactor1VR.Modern;

using System.Windows;
using System.Windows.Media;

// The Modern interface's themes (Settings -> Advanced -> Appearance). Theme.xaml holds Dark blue, the
// first one. A theme replaces some of its resources: the colours, and the shapes that every control takes
// from it as well (corner radii, the slant of buttons, cut card corners, capitals in titles, the marks
// beside headings, the rating marks). Each window's Theme registers here, and a change of theme rewrites
// those resources in all of them; the controls follow at once, as they take them by DynamicResource or
// SetResourceReference.
internal static class Themes
{
    public const string DarkBlue = "DarkBlue", RFactor = "rFactor", Bohloney = "Bohloney";

    public static readonly IReadOnlyList<(string Key, string Name)> All = [(DarkBlue, "Dark blue"), (RFactor, "rFactor"), (Bohloney, "Bohloney")];

    public static string Current { get; private set; } = DarkBlue;

    private static readonly Dictionary<string, IReadOnlyDictionary<string, object>> Values = new(StringComparer.OrdinalIgnoreCase)
    {
        [DarkBlue] = new Dictionary<string, object>(),
        [RFactor] = RFactorTheme(),
        [Bohloney] = BohloneyTheme(),
    };

    // Every resource a theme changes; Theme.xaml has each with its Dark blue value.
    private static readonly string[] Keys = [.. Values.Values.SelectMany(theme => theme.Keys).Distinct()];

    private static readonly List<WeakReference<Theme>> live = [];

    public static string Normalize(string? key) => All.FirstOrDefault(theme => theme.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Key ?? DarkBlue;

    public static string Name(string key) => All.First(theme => theme.Key == Normalize(key)).Name;

    // The WinForms tools opened by the Modern launcher share these solid colours.
    internal static System.Drawing.Color FormsColour(string key, System.Drawing.Color fallback)
    {
        if (!Values[Current].TryGetValue(key, out var value) || value is not SolidColorBrush brush) return fallback;
        var c = brush.Color;
        return System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);
    }

    // A window's Theme as it is loaded: remembers its Dark blue values and takes the current theme.
    internal static void Register(Theme theme)
    {
        foreach (var key in Keys)
            theme.Defaults[key] = theme[key] ?? throw new InvalidOperationException($"Theme.xaml has no resource {key}.");
        live.RemoveAll(reference => !reference.TryGetTarget(out _));
        live.Add(new WeakReference<Theme>(theme));
        if (Current != DarkBlue) Apply(theme, Current);
    }

    // Changes the theme of every open window (and of those opened later).
    public static void Set(string? key)
    {
        var next = Normalize(key);
        if (next == Current) return;
        Current = next;
        foreach (var reference in live.ToList())
            if (reference.TryGetTarget(out var theme)) Apply(theme, next);
    }

    private static void Apply(Theme theme, string key)
    {
        var values = Values[key];
        foreach (var name in Keys) theme[name] = values.TryGetValue(name, out var value) ? value : theme.Defaults[name];
    }

    // ---- rFactor: black, white and the logo's orange-red, with square corners ----
    private static Dictionary<string, object> RFactorTheme()
    {
        var accent = Solid("#EE7C3E");
        var ink = Solid("#F4F4F5");
        var line = Solid("#3D3D42");
        var field = Solid("#232326");
        var theme = Palette(
            ("Base", "#0D0D0E"), ("Surface", "#121213"), ("Panel", "#18181A"), ("PanelHigh", "#1F1F22"), ("FieldHover", "#2F2F33"),
            ("LineSoft", "#29292D"), ("Muted", "#B7B7BC"), ("Faint", "#808087"),
            ("AccentFill", "#C9521B"), ("AccentHover", "#D85C22"), ("AccentPressed", "#A8431A"), ("AccentDim", "#4A2615"), ("OnAccent", "#FFFFFF"),
            ("Bad", "#F0605A"), ("CloseHover", "#C42B1C"), ("PictureShade", "#C80D0D0E"));
        theme["Accent"] = accent;
        theme["Ink"] = ink;
        theme["Line"] = line;
        theme["Field"] = field;
        theme["CaptionShade"] = Shade("#D80A0A0B");
        Square(theme);
        // Cards: a hairline round them with an accent edge along the top.
        theme["CardLine"] = TopEdge(accent, line);
        theme["CardBorder"] = new Thickness(1, 2, 1, 1);
        theme["SubNavOnFill"] = Brushes.Transparent;
        theme["SubNavOnInk"] = ink;
        theme["SubNavLineOn"] = 1.0;
        theme["TitleCapitals"] = true;
        theme["HeadingCapitals"] = true;
        theme["HeadingSquareShown"] = Visibility.Visible;
        theme["RatingShape"] = "square";
        // Launch outlined in white beside the solid Launch VR.
        theme["LaunchFill"] = Brushes.Transparent;
        theme["LaunchLine"] = ink;
        return theme;
    }

    // ---- Bohloney: black, red and flame orange, with slants and cut corners ----
    private static Dictionary<string, object> BohloneyTheme()
    {
        var ink = Solid("#F7F6F6");
        var theme = Palette(
            ("Base", "#070708"), ("Surface", "#0C0C0E"), ("Panel", "#141416"), ("PanelHigh", "#1B1A1C"), ("Field", "#1F1D1F"), ("FieldHover", "#2C2627"),
            ("Line", "#3E3433"), ("LineSoft", "#262021"), ("CardLine", "#262021"), ("Muted", "#C2B6B0"), ("Faint", "#8A7B74"),
            ("Accent", "#F5841F"), ("AccentFill", "#CC0000"), ("AccentHover", "#E00808"), ("AccentPressed", "#A00000"), ("AccentDim", "#4C0B06"),
            ("OnAccent", "#FFFFFF"), ("Bad", "#FF6B5E"), ("CloseHover", "#CC0000"), ("PictureShade", "#C8070708"), ("LaunchFill", "#1F1D1F"), ("LaunchLine", "#3E3433"));
        theme["Ink"] = ink;
        theme["CaptionShade"] = Shade("#D8060606");
        Square(theme);
        theme["SubNavOnFill"] = Brushes.Transparent;
        theme["SubNavOnInk"] = ink;
        theme["SubNavLineOn"] = 1.0;
        // The selected group is a slanted red block; buttons lean forward with their words upright, and
        // titles and headings lean as italics would.
        theme["NavBarOn"] = 0.0;
        theme["NavBlockOn"] = 1.0;
        theme["NavSlant"] = Skew(-18);
        theme["Slant"] = Skew(-12);
        theme["Unslant"] = Skew(12);
        theme["CardCut"] = 14.0;
        theme["TitleCapitals"] = true;
        theme["HeadingCapitals"] = true;
        theme["HeadingSlashesShown"] = Visibility.Visible;
        theme["TitleMarkShown"] = Visibility.Visible;
        theme["SpeedStripes"] = Visibility.Visible;
        theme["RatingShape"] = "slant";
        theme["LaunchEdge"] = new Thickness(6, 1, 1, 1);
        return theme;
    }

    // No rounded corners anywhere: buttons, fields, cards, lists, menus, switches and slider knobs.
    private static void Square(Dictionary<string, object> theme)
    {
        foreach (var key in new[] { "Radius", "RadiusInner", "RadiusPanel", "RadiusCard", "RadiusCardTop", "RadiusSmall", "RadiusPill", "RadiusRound" })
            theme[key] = new CornerRadius(0);
    }

    private static Dictionary<string, object> Palette(params (string Key, string Colour)[] colours) =>
        colours.ToDictionary(entry => entry.Key, entry => (object)Solid(entry.Colour));

    private static SolidColorBrush Solid(string colour)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour));
        brush.Freeze();
        return brush;
    }

    // Under the name on a car or track picture: clear at the top, dark at the bottom.
    private static LinearGradientBrush Shade(string bottom)
    {
        var brush = new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#00000000"), (Color)ColorConverter.ConvertFromString(bottom), 90);
        brush.Freeze();
        return brush;
    }

    // A border brush that is the edge colour for the first 2 pixels from the top and the line colour below.
    private static LinearGradientBrush TopEdge(SolidColorBrush edge, SolidColorBrush line)
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(0, 2), SpreadMethod = GradientSpreadMethod.Pad,
            GradientStops = [new GradientStop(edge.Color, 0), new GradientStop(edge.Color, 0.999), new GradientStop(line.Color, 1)],
        };
        brush.Freeze();
        return brush;
    }

    private static SkewTransform Skew(double angle)
    {
        var skew = new SkewTransform(angle, 0);
        skew.Freeze();
        return skew;
    }
}
