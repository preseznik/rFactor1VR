namespace RFactor1VR.Modern;

using System.Collections;
using System.Drawing.Drawing2D;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

// The Modern interface's shared pieces. Pages are built in code like the Classic ones (MainForm.*.cs),
// from the same data classes; Theme.xaml styles every control.

internal partial class Theme : ResourceDictionary
{
    public Theme()
    {
        InitializeComponent();
        Themes.Register(this);
    }

    // Dark blue's values of the resources a theme changes (Themes.cs), to go back to.
    internal Dictionary<string, object> Defaults { get; } = [];
}

// Shapes a theme sets on elements through their resources (Theme.xaml, Themes.cs).
internal static class Shapes
{
    // Cut: how much of a card's top-left and bottom-right corners is cut off on the diagonal (0: none).
    public static readonly DependencyProperty CutProperty =
        DependencyProperty.RegisterAttached("Cut", typeof(double), typeof(Shapes), new PropertyMetadata(0.0, CutChanged));

    public static double GetCut(DependencyObject element) => (double)element.GetValue(CutProperty);
    public static void SetCut(DependencyObject element, double value) => element.SetValue(CutProperty, value);

    private static void CutChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not FrameworkElement shaped) return;
        shaped.SizeChanged -= Resized;
        if ((double)e.NewValue > 0) shaped.SizeChanged += Resized;
        Clip(shaped);
    }

    private static void Resized(object sender, SizeChangedEventArgs e) => Clip((FrameworkElement)sender);

    private static void Clip(FrameworkElement element)
    {
        var cut = Math.Min(GetCut(element), Math.Min(element.ActualWidth, element.ActualHeight) / 3);
        if (cut <= 0) { element.ClearValue(UIElement.ClipProperty); return; }
        double w = element.ActualWidth, h = element.ActualHeight;
        var outline = new StreamGeometry();
        using (var draw = outline.Open())
        {
            draw.BeginFigure(new Point(cut, 0), true, true);
            draw.PolyLineTo([new Point(w, 0), new Point(w, h - cut), new Point(w - cut, h), new Point(0, h), new Point(0, cut)], false, false);
        }
        outline.Freeze();
        element.Clip = outline;
    }

    // Capitals: a text block shows its text in capitals while this is true (page titles and section
    // headings in the rFactor and Bohloney themes), and as written again when it is false.
    public static readonly DependencyProperty CapitalsProperty =
        DependencyProperty.RegisterAttached("Capitals", typeof(bool), typeof(Shapes), new PropertyMetadata(false, CapitalsChanged));
    private static readonly DependencyProperty WrittenProperty = DependencyProperty.RegisterAttached("Written", typeof(string), typeof(Shapes));

    public static bool GetCapitals(DependencyObject element) => (bool)element.GetValue(CapitalsProperty);
    public static void SetCapitals(DependencyObject element, bool value) => element.SetValue(CapitalsProperty, value);

    private static void CapitalsChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not TextBlock text) return;
        if ((bool)e.NewValue)
        {
            text.SetValue(WrittenProperty, text.Text);
            text.Text = text.Text.ToUpper(System.Globalization.CultureInfo.CurrentCulture);
        }
        else if (text.GetValue(WrittenProperty) is string written)
        {
            // Unless the text was changed meanwhile, which then stays.
            if (text.Text == written.ToUpper(System.Globalization.CultureInfo.CurrentCulture)) text.Text = written;
            text.ClearValue(WrittenProperty);
        }
    }

    // A page's title: in the Bohloney theme a slanted red mark stands before it.
    public static FrameworkElement Title(TextBlock heading)
    {
        heading.SetResourceReference(FrameworkElement.StyleProperty, "PageTitle");
        var mark = new Border { Width = 13, Height = 20, Margin = new Thickness(2, 3, 14, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5) };
        mark.SetResourceReference(Border.BackgroundProperty, "AccentFill");
        mark.SetResourceReference(UIElement.RenderTransformProperty, "NavSlant");
        mark.SetResourceReference(UIElement.VisibilityProperty, "TitleMarkShown");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(mark);
        row.Children.Add(heading);
        return row;
    }

    // A card's frame: its corners, border and cut from the theme.
    public static T Card<T>(T card) where T : Border
    {
        card.SetResourceReference(Border.CornerRadiusProperty, "RadiusCard");
        card.SetResourceReference(Border.BorderBrushProperty, "CardLine");
        card.SetResourceReference(Border.BorderThicknessProperty, "CardBorder");
        card.SetResourceReference(CutProperty, "CardCut");
        return card;
    }
}

internal static class Ui
{
    // An element's test and accessibility name: the Classic control's Name (WPF names cannot hold '-').
    public static T Named<T>(this T element, string name) where T : FrameworkElement
    {
        AutomationProperties.SetAutomationId(element, name);
        var valid = new string([.. name.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_')]);
        element.Name = valid.Length > 0 && !char.IsDigit(valid[0]) ? valid : "_" + valid;
        return element;
    }

    public static string Id(DependencyObject element) => AutomationProperties.GetAutomationId(element);

    // Every element under root with this test name (AutomationId), in tree order.
    public static T? Find<T>(DependencyObject root, string name) where T : DependencyObject
    {
        if (root is T match && Id(root) == name) return match;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (Find<T>(child, name) is { } found) return found;
        return null;
    }

    public static ComboBox Combo(string name) => new ComboBox().Named(name);

    public static Tick Check(string name, string text) => new Tick { Text = text }.Named(name);

    public static Tick SubCheck(string name, string text)
    {
        var box = Check(name, text);
        box.Margin = new Thickness(28, 2, 0, 4);
        return box;
    }

    public static NumberBox Number(string name, int minimum, int maximum) => new NumberBox(minimum, maximum).Named(name);

    public static TextButton Button(string text, string name) => new TextButton { Text = text, HorizontalAlignment = HorizontalAlignment.Left }.Named(name);

    // Content text that keeps underscores (WPF would make them access keys).
    public static TextBlock Text(string text) => new() { Text = text };

    public static TextBlock TextLabel(string text)
    {
        var label = new TextBlock { Text = text };
        label.SetResourceReference(FrameworkElement.StyleProperty, "Body");
        return label;
    }

    public static TextBlock Hint(string text)
    {
        var label = new TextBlock { Text = text };
        label.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
        return label;
    }

    public static WrapPanel Row(params UIElement[] elements)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 2, 0, 10) };
        foreach (var element in elements)
        {
            if (element is FrameworkElement framework) framework.Margin = new Thickness(0, 0, 8, 6);
            row.Children.Add(element);
        }
        return row;
    }

    public static void SetText(ContentControl control, string text)
    {
        if (control.Content is TextBlock block) block.Text = text;
        else control.Content = Text(text);
    }

    public static string GetText(ContentControl control) => control.Content is TextBlock block ? block.Text : control.Content?.ToString() ?? "";

    public static void Tip(FrameworkElement element, string? text) => element.ToolTip = string.IsNullOrEmpty(text) ? null : text;

    // Shows or hides an element; in a PageStack the section headings keep it hidden while collapsed.
    public static void Shown(UIElement element, bool shown)
    {
        if (element is FrameworkElement { Parent: PageStack stack }) stack.SetShown(element, shown);
        else element.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    public static bool IsShown(UIElement element) => element is FrameworkElement { Parent: PageStack stack } ? stack.IsShown(element) : element.Visibility == Visibility.Visible;

    public static Border Card(UIElement child, Thickness? padding = null)
    {
        var card = Shapes.Card(new Border { Child = child, Padding = padding ?? new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 12) });
        card.SetResourceReference(Border.BackgroundProperty, "Panel");
        return card;
    }

    public static string? Selected(ComboBox box) => (box.SelectedItem as Option)?.Value;

    public static bool SelectValue(ComboBox box, string value)
    {
        for (var i = 0; i < box.Items.Count; ++i)
            if (box.Items[i] is Option option && option.Value.Equals(value, StringComparison.OrdinalIgnoreCase)) { box.SelectedIndex = i; return true; }
        return false;
    }

    public static IEnumerable<Option> Options(ComboBox box) => box.Items.OfType<Option>();
}

// A button whose words are its Text, as in Windows Forms (no access keys from underscores). Implicit
// styles go by exact type, so the subclasses here take their base type's style from the theme.
internal class TextButton : Button
{
    public TextButton() => SetResourceReference(StyleProperty, typeof(Button));
    public string Text { get => Ui.GetText(this); set => Ui.SetText(this, value); }
}

// A check box with Windows Forms' Checked, CheckedChanged and Text.
internal sealed class Tick : CheckBox
{
    public Tick()
    {
        SetResourceReference(StyleProperty, typeof(CheckBox));
        AddHandler(CheckedEvent, new RoutedEventHandler((_, _) => CheckedChanged?.Invoke(this, EventArgs.Empty)));
        AddHandler(UncheckedEvent, new RoutedEventHandler((_, _) => CheckedChanged?.Invoke(this, EventArgs.Empty)));
    }
    public event EventHandler? CheckedChanged;
    public new bool Checked { get => IsChecked == true; set => IsChecked = value; }
    public string Text { get => Ui.GetText(this); set => Ui.SetText(this, value); }
}

// A collapsible section heading. Collapsing hides the rows after it in its PageStack, up to the next
// heading; the titles collapsed are remembered with the Classic ones (launcher-window.json).
internal sealed class SectionHeading : ToggleButton
{
    public SectionHeading(string title)
    {
        Title = title;
        var text = new TextBlock { Text = title };
        text.SetResourceReference(Shapes.CapitalsProperty, "HeadingCapitals");
        Content = text;
        SetResourceReference(StyleProperty, "SectionHeading");
        this.Named("Section" + new string([.. title.Where(char.IsLetterOrDigit)]));
        AutomationProperties.SetName(this, title);
        Checked += (_, _) => CollapsedChanged?.Invoke(this, EventArgs.Empty);
        Unchecked += (_, _) => CollapsedChanged?.Invoke(this, EventArgs.Empty);
    }

    public string Title { get; }
    public event EventHandler? CollapsedChanged;
    public bool Collapsed { get => IsChecked == true; set => IsChecked = value; }
}

// A page's column of rows, under collapsible section headings.
internal sealed class PageStack : StackPanel
{
    private readonly HashSet<UIElement> hidden = [];

    public void Add(UIElement element)
    {
        Children.Add(element);
        if (element is SectionHeading heading) heading.CollapsedChanged += (_, _) => Refresh();
        Refresh();
    }

    public void SetShown(UIElement element, bool shown)
    {
        if (shown) hidden.Remove(element); else hidden.Add(element);
        Refresh();
    }

    public bool IsShown(UIElement element) => !hidden.Contains(element);

    private void Refresh()
    {
        var collapsed = false;
        foreach (UIElement child in Children)
        {
            if (child is SectionHeading heading) { collapsed = heading.Collapsed; child.Visibility = hidden.Contains(child) ? Visibility.Collapsed : Visibility.Visible; continue; }
            child.Visibility = collapsed || hidden.Contains(child) ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}

// A setting: its name on the left and the control beside it, or above it in a narrow window.
internal sealed class FieldRow : Panel
{
    private const double LabelWidth = 230, Gap = 14, StackBelow = 560;
    public TextBlock Caption { get; }
    public UIElement Editor { get; }

    public FieldRow(string title, UIElement editor)
    {
        Caption = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Caption.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Editor = editor;
        Margin = new Thickness(0, 3, 0, 5);
        Children.Add(Caption);
        Children.Add(editor);
        // A list or a text box beside its name: as wide as its words need, not the whole page.
        if (editor is ComboBox or TextBox && editor is FrameworkElement { Width: double.NaN } sized && double.IsPositiveInfinity(sized.MaxWidth))
        {
            sized.MaxWidth = 460;
            sized.MinWidth = Math.Max(sized.MinWidth, 300);
            sized.HorizontalAlignment = HorizontalAlignment.Left;
        }
        if (editor is FrameworkElement framework)
        {
            if (string.IsNullOrEmpty(AutomationProperties.GetName(framework))) AutomationProperties.SetName(framework, title);
            if (Ui.Id(framework) is { Length: > 0 } id) this.Named(id + "Row");
        }
    }

    private bool Stacked(double width) => width < StackBelow && Editor is not CheckBox;

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 900 : available.Width;
        if (Stacked(width))
        {
            Caption.Measure(new Size(width, double.PositiveInfinity));
            Editor.Measure(new Size(width, double.PositiveInfinity));
            return new Size(width, Caption.DesiredSize.Height + 4 + Editor.DesiredSize.Height);
        }
        var label = Math.Min(LabelWidth, width / 2);
        Caption.Measure(new Size(label, double.PositiveInfinity));
        Editor.Measure(new Size(Math.Max(1, width - label - Gap), double.PositiveInfinity));
        return new Size(width, Math.Max(Caption.DesiredSize.Height, Editor.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (Stacked(final.Width))
        {
            Caption.Arrange(new Rect(0, 0, final.Width, Caption.DesiredSize.Height));
            Editor.Arrange(new Rect(0, Caption.DesiredSize.Height + 4, EditorWidth(final.Width), Editor.DesiredSize.Height));
            return final;
        }
        var label = Math.Min(LabelWidth, final.Width / 2);
        var room = EditorWidth(Math.Max(1, final.Width - label - Gap));
        if (Editor is Panel)
        {
            // A row of controls: the name sits level with its first line, also when the row wraps.
            Editor.Arrange(new Rect(label + Gap, 0, room, Editor.DesiredSize.Height));
            var (top, line) = FirstLine();
            Caption.Arrange(new Rect(0, top + Math.Max(0, (line - Caption.DesiredSize.Height) / 2), label, Caption.DesiredSize.Height));
            return final;
        }
        var height = Math.Max(Caption.DesiredSize.Height, Editor.DesiredSize.Height);
        Caption.Arrange(new Rect(0, (height - Caption.DesiredSize.Height) / 2, label, Caption.DesiredSize.Height));
        Editor.Arrange(new Rect(label + Gap, (height - Editor.DesiredSize.Height) / 2, room, Editor.DesiredSize.Height));
        return final;
    }

    // Where an arranged panel editor's first line of controls is, without the margins that space it from what follows.
    private (double Top, double Height) FirstLine()
    {
        var panel = (Panel)Editor;
        var slots = panel.Children.OfType<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible)
            .Select(c => (Slot: System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(c), c.Margin)).ToList();
        if (slots.Count == 0) return (panel.Margin.Top, 0);
        var first = slots.Min(s => s.Slot.Top);
        var line = slots.Where(s => s.Slot.Top < first + 1).ToList();
        var top = line.Min(s => s.Slot.Top + s.Margin.Top);
        return (panel.Margin.Top + top, Math.Max(0, line.Max(s => s.Slot.Bottom - s.Margin.Bottom) - top));
    }

    // A stretching editor with a maximum width starts at its name's column instead of centring in the room.
    private double EditorWidth(double room) =>
        Editor is FrameworkElement { HorizontalAlignment: HorizontalAlignment.Stretch } sized && !double.IsPositiveInfinity(sized.MaxWidth) ? Math.Min(room, sized.MaxWidth + sized.Margin.Left + sized.Margin.Right) : room;
}

// Two columns side by side in a wide window, one above the other below the breakpoint.
internal sealed class Columns : Panel
{
    public bool FillHeight { get; init; }
    private readonly double breakpoint, ratio, gap;
    public Columns(UIElement first, UIElement second, double breakpoint = 900, double ratio = 0.5, double gap = 16)
    {
        this.breakpoint = breakpoint; this.ratio = ratio; this.gap = gap;
        Children.Add(first); Children.Add(second);
    }
    private UIElement First => Children[0];
    private UIElement Second => Children[1];
    private bool Wide(double width) => width >= breakpoint;

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? breakpoint : available.Width;
        if (!Wide(width))
        {
            First.Measure(new Size(width, double.PositiveInfinity));
            Second.Measure(new Size(width, double.PositiveInfinity));
            return new Size(width, First.DesiredSize.Height + (First.DesiredSize.Height > 0 ? gap : 0) + Second.DesiredSize.Height);
        }
        var left = Math.Round((width - gap) * ratio);
        var height = FillHeight ? available.Height : double.PositiveInfinity;
        First.Measure(new Size(left, height));
        Second.Measure(new Size(width - left - gap, height));
        return new Size(width, Math.Max(First.DesiredSize.Height, Second.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (!Wide(final.Width))
        {
            First.Arrange(new Rect(0, 0, final.Width, First.DesiredSize.Height));
            var top = First.DesiredSize.Height + (First.DesiredSize.Height > 0 ? gap : 0);
            Second.Arrange(new Rect(0, top, final.Width, Second.DesiredSize.Height));
            return final;
        }
        var left = Math.Round((final.Width - gap) * ratio);
        var height = FillHeight ? final.Height : Math.Max(First.DesiredSize.Height, Second.DesiredSize.Height);
        First.Arrange(new Rect(0, 0, left, height));
        Second.Arrange(new Rect(left + gap, 0, final.Width - left - gap, height));
        return final;
    }
}

// A rating as five circles (Ratings.cs): as many as the rating filled in its colour (1 red to 5 green),
// the rest outlined. Editable ones take a click (on the rating already set, it clears it), show what
// a click would set while the mouse is over them, and with the keyboard 1-5 set, 0 or Delete clear,
// Left and Right step. Rated tells the owner; Value alone (from code) does not.
internal sealed class RatingDots : FrameworkElement
{
    private int value, hover;
    private readonly bool editable;
    private readonly double diameter, gap;
    public event EventHandler? Rated;

    public RatingDots(double diameter, bool editable)
    {
        this.diameter = diameter;
        this.editable = editable;
        gap = Math.Round(diameter * 0.4);
        Width = Ratings.Max * diameter + (Ratings.Max - 1) * gap + 2;
        Height = diameter + 2;
        Focusable = editable;
        Cursor = editable ? Cursors.Hand : null;
        if (editable) SetResourceReference(FocusVisualStyleProperty, "FocusRing");
        SetResourceReference(MarkShapeProperty, "RatingShape");
        SetResourceReference(OutlineProperty, "Muted");
        AutomationProperties.SetName(this, "Rating");
        Refresh();
    }

    // The marks: round, square or slant (a parallelogram leaning forward), as the theme has them.
    public static readonly DependencyProperty MarkShapeProperty = DependencyProperty.Register(nameof(MarkShape), typeof(string), typeof(RatingDots),
        new FrameworkPropertyMetadata("round", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty OutlineProperty = DependencyProperty.Register(nameof(Outline), typeof(Brush), typeof(RatingDots),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
    public string MarkShape { get => (string)GetValue(MarkShapeProperty); set => SetValue(MarkShapeProperty, value); }
    public Brush Outline { get => (Brush)GetValue(OutlineProperty); set => SetValue(OutlineProperty, value); }

    public int Value
    {
        get => value;
        set { this.value = Math.Clamp(value, 0, Ratings.Max); Refresh(); }
    }

    // A click or a key: sets the rating (the same again clears it) and tells the owner.
    public void Rate(int rating)
    {
        if (!editable) return;
        Value = rating == value ? 0 : rating;
        Rated?.Invoke(this, EventArgs.Empty);
    }

    private void Refresh()
    {
        ToolTip = editable ? Ratings.Describe(value) + (value > 0 ? ". Click a circle to change it; the same one again clears it." : ". Click a circle to rate.")
            : Ratings.Describe(value);
        AutomationProperties.SetHelpText(this, Ratings.Describe(value));
        InvalidateVisual();
    }

    private int CircleAt(Point point) => Math.Clamp((int)(point.X / (diameter + gap)) + 1, 1, Ratings.Max);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (editable && CircleAt(e.GetPosition(this)) is var over && over != hover) { hover = over; InvalidateVisual(); }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (hover != 0) { hover = 0; InvalidateVisual(); }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!editable) return;
        Focus();
        Rate(CircleAt(e.GetPosition(this)));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (editable) e.Handled = true; // the card or the tile under it does not take the click
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!editable) return;
        int? next = e.Key switch
        {
            >= Key.D1 and <= Key.D5 => e.Key - Key.D0,
            >= Key.NumPad1 and <= Key.NumPad5 => e.Key - Key.NumPad0,
            Key.D0 or Key.NumPad0 or Key.Delete or Key.Back => 0,
            Key.Right or Key.Up => Math.Min(Ratings.Max, value + 1),
            Key.Left or Key.Down => Math.Max(0, value - 1),
            _ => null,
        };
        if (next is not { } rating) return;
        if (rating != value) { Value = rating; Rated?.Invoke(this, EventArgs.Empty); }
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext context)
    {
        context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // the gaps take clicks too
        var shown = hover > 0 ? hover : value;
        var (r, g, b) = Ratings.Colour(Math.Max(shown, 1));
        var fill = new SolidColorBrush(Color.FromArgb(hover > 0 ? (byte)0xB0 : (byte)0xFF, r, g, b));
        var outline = new Pen(Outline ?? Brushes.Gray, Math.Max(1.2, diameter / 10));
        var radius = diameter / 2;
        var shape = MarkShape;
        for (var i = 0; i < Ratings.Max; ++i)
        {
            var centre = new Point(1 + radius + i * (diameter + gap), 1 + radius);
            var filled = i < shown;
            // An outline is drawn inside the mark's size, as a filled one would be.
            var inset = filled ? 0 : outline.Thickness / 2;
            switch (shape)
            {
                case "square":
                    var side = diameter * 0.86 - 2 * inset;
                    context.DrawRectangle(filled ? fill : null, filled ? null : outline, new Rect(centre.X - side / 2, centre.Y - side / 2, side, side));
                    break;
                case "slant":
                    double half = radius - inset, lean = diameter * 0.2, width = diameter * 0.62 - 2 * inset;
                    var mark = new StreamGeometry();
                    using (var draw = mark.Open())
                    {
                        draw.BeginFigure(new Point(centre.X - width / 2 + lean, centre.Y - half), true, true);
                        draw.PolyLineTo([new Point(centre.X + width / 2 + lean, centre.Y - half), new Point(centre.X + width / 2 - lean, centre.Y + half),
                            new Point(centre.X - width / 2 - lean, centre.Y + half)], true, true);
                    }
                    mark.Freeze();
                    context.DrawGeometry(filled ? fill : null, filled ? null : outline, mark);
                    break;
                default:
                    context.DrawEllipse(filled ? fill : null, filled ? null : outline, centre, radius - inset, radius - inset);
                    break;
            }
        }
    }
}

// A whole number on a slider, with its value beside it (the Classic interface's ValueSlider). It moves
// in steps; ticks mark every tickEvery (0: none); a value set between steps goes to the nearest one.
internal sealed class ValueSlider : UserControl
{
    private readonly Slider slider;
    private readonly TextBlock valueText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), MinWidth = 44 };
    private readonly int step;
    private readonly string suffix;
    public event EventHandler? ValueChanged;

    private readonly Func<int, string>? format;

    public ValueSlider(int minimum, int maximum, int step = 1, int tickEvery = 0, string suffix = "", Func<int, string>? format = null)
    {
        if (step < 1 || maximum <= minimum || tickEvery < 0) throw new ArgumentException("Invalid slider range.");
        this.step = step; this.suffix = suffix; this.format = format;
        slider = new Slider
        {
            Minimum = minimum, Maximum = maximum, Value = minimum, SmallChange = step, LargeChange = Math.Max(step, tickEvery),
            TickFrequency = Math.Max(step, tickEvery), TickPlacement = tickEvery > 0 ? TickPlacement.BottomRight : TickPlacement.None,
            IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center,
        };
        // The slider's own name is the row's (FieldRow names this control after its caption).
        slider.SetBinding(AutomationProperties.NameProperty, new Binding { Source = this, Path = new PropertyPath(AutomationProperties.NameProperty) });
        valueText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        MinWidth = 340;
        HorizontalAlignment = HorizontalAlignment.Left;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(slider);
        Grid.SetColumn(valueText, 1);
        grid.Children.Add(valueText);
        Content = grid;
        slider.ValueChanged += (_, e) =>
        {
            var snapped = Snap(e.NewValue);
            if (snapped != e.NewValue) { slider.Value = snapped; return; } // a drag or click between steps
            Refresh();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        };
        Refresh();
        IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1 : 0.45;
    }

    private double Snap(double value) =>
        Math.Clamp(slider.Minimum + Math.Round((value - slider.Minimum) / step, MidpointRounding.AwayFromZero) * step, slider.Minimum, slider.Maximum);

    public Slider Editor => slider;
    public void ShowValue(bool show) => valueText.Visibility = show ? Visibility.Visible : Visibility.Hidden;

    public int Value
    {
        get => (int)Math.Round(slider.Value);
        set => slider.Value = Snap(value);
    }

    private void Refresh()
    {
        valueText.Text = format?.Invoke(Value) ?? Value + suffix;
        AutomationProperties.SetHelpText(slider, format is null ? $"{Value}{suffix} ({slider.Minimum}–{slider.Maximum}{suffix})" : valueText.Text);
    }
}

// A whole number with up and down buttons (the Classic interface's NumericUpDown).
internal sealed class NumberBox : UserControl
{
    private readonly TextBox text = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, MinHeight = 30, HorizontalContentAlignment = HorizontalAlignment.Left };
    private int value, minimum, maximum;
    public int Increment { get; set; } = 1;
    public event EventHandler? ValueChanged;

    public NumberBox(int minimum, int maximum)
    {
        this.minimum = minimum; this.maximum = Math.Max(minimum, maximum);
        value = Math.Clamp(0, this.minimum, this.maximum);
        text.Text = value.ToString();
        Width = 120;
        HorizontalAlignment = HorizontalAlignment.Left;
        var frame = new Border { BorderThickness = new Thickness(1) };
        frame.SetResourceReference(Border.CornerRadiusProperty, "Radius");
        frame.SetResourceReference(Border.BackgroundProperty, "Field");
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        grid.Children.Add(text);
        var arrows = new Grid();
        arrows.RowDefinitions.Add(new RowDefinition());
        arrows.RowDefinitions.Add(new RowDefinition());
        var up = Arrow("M0,4.5 L4.5,0 9,4.5", 1);
        var down = Arrow("M0,0 L4.5,4.5 9,0", -1);
        Grid.SetRow(down, 1);
        arrows.Children.Add(up); arrows.Children.Add(down);
        Grid.SetColumn(arrows, 1);
        grid.Children.Add(arrows);
        frame.Child = grid;
        Content = frame;
        text.LostKeyboardFocus += (_, _) => Commit();
        text.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
            else if (e.Key == Key.Up) { Step(1); e.Handled = true; }
            else if (e.Key == Key.Down) { Step(-1); e.Handled = true; }
        };
        GotKeyboardFocus += (_, e) => { if (e.NewFocus == this) text.Focus(); };
        IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1 : 0.45;
    }

    private RepeatButton Arrow(string data, int direction)
    {
        var path = new System.Windows.Shapes.Path { Data = Geometry.Parse(data), StrokeThickness = 1.5, Width = 9, Height = 5, Stretch = Stretch.None };
        path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Muted");
        var button = new RepeatButton { Content = path, Delay = 350, Interval = 60 };
        button.Click += (_, _) => Step(direction);
        return button;
    }

    private void Step(int direction) { Commit(); Value = value + direction * Increment; }

    private void Commit()
    {
        if (int.TryParse(text.Text.Trim(), out var typed)) Value = typed;
        else text.Text = value.ToString();
    }

    public TextBox Editor => text;
    public int Minimum { get => minimum; set { minimum = value; if (maximum < value) maximum = value; Value = this.value; } }
    public int Maximum { get => maximum; set { maximum = Math.Max(value, minimum); Value = this.value; } }

    public int Value
    {
        get => value;
        set
        {
            var next = Math.Clamp(value, minimum, maximum);
            text.Text = next.ToString();
            if (next == this.value) return;
            this.value = next;
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

// A row of a SortableList: the cells' text, and a key per cell to sort by where text would not
// (numbers, times, dates); a row without a key in that column goes last.
internal sealed class ListRow(object? tag, string[] cells, IComparable?[] keys)
{
    public object? Tag { get; } = tag;
    public string[] Cells { get; } = cells;
    public IComparable?[] Keys { get; } = keys;
    public bool Bold { get; set; }
    public FontWeight Weight => Bold ? FontWeights.SemiBold : FontWeights.Normal;
    public string? Tip { get; set; }

    public static ListRow Of(object? tag, params (string Text, IComparable? Key)[] cells) =>
        new(tag, [.. cells.Select(c => c.Text)], [.. cells.Select(c => c.Key)]);
}

// A list with columns that sorts by the column heading clicked (again for the reverse order).
internal sealed class SortableList : ListView
{
    private readonly GridView grid = new() { AllowsColumnReorder = false };
    private int column = -1;
    private bool descending;

    public SortableList(string name, params (string Title, double Width)[] columns) : this(name, true, columns) { }

    public SortableList(string name, bool sortable, params (string Title, double Width)[] columns)
    {
        this.Named(name);
        SetResourceReference(StyleProperty, typeof(ListView));
        View = grid;
        SelectionMode = SelectionMode.Single;
        SetResourceReference(ItemContainerStyleProperty, "Row");
        MinHeight = 120;
        for (var i = 0; i < columns.Length; ++i)
        {
            var header = new GridViewColumnHeader { Content = columns[i].Title, Tag = i, IsHitTestVisible = true };
            if (sortable)
            {
                var index = i;
                header.Click += (_, _) => SortBy(index, column == index && !descending);
            }
            else header.Focusable = false;
            grid.Columns.Add(new GridViewColumn { Header = header, Width = columns[i].Width, DisplayMemberBinding = new Binding($"Cells[{i}]") });
        }
    }

    public IReadOnlyList<ListRow> Rows { get; private set; } = [];
    public ListRow? SelectedRow => SelectedItem as ListRow;
    public IEnumerable<ListRow> SelectedRows => SelectedItems.OfType<ListRow>();
    public int ColumnCount => grid.Columns.Count;

    public void Fill(IEnumerable<ListRow> rows)
    {
        Rows = [.. rows];
        ItemsSource = Rows;
        Sort();
    }

    public void SortBy(int index, bool reverse)
    {
        column = index;
        descending = reverse;
        Sort();
    }

    private void Sort()
    {
        if (column < 0 || ItemsSource is null) return;
        if (CollectionViewSource.GetDefaultView(ItemsSource) is ListCollectionView view) view.CustomSort = new RowComparer(column, descending);
    }

    public void SelectTag(Func<object?, bool> match)
    {
        var row = Rows.FirstOrDefault(r => match(r.Tag));
        SelectedItem = row;
        if (row is not null) ScrollIntoView(row);
    }

    private sealed class RowComparer(int column, bool descending) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (x is not ListRow a || y is not ListRow b) return 0;
            var left = column < a.Keys.Length ? a.Keys[column] : null;
            var right = column < b.Keys.Length ? b.Keys[column] : null;
            int result;
            if (left is not null && right is not null && left.GetType() == right.GetType()) result = left.CompareTo(right);
            else if (left is null != right is null) result = left is null ? 1 : -1; // no value last
            else result = string.Compare(column < a.Cells.Length ? a.Cells[column] : "", column < b.Cells.Length ? b.Cells[column] : "", StringComparison.CurrentCultureIgnoreCase);
            return descending ? -result : result;
        }
    }
}

internal static class Pictures
{
    // A frozen WPF copy of a preview image (decoded by PreviewSource), at most width pixels wide.
    public static BitmapSource? From(System.Drawing.Image? image, int width = 0)
    {
        if (image is null || image.Width <= 0 || image.Height <= 0) return null;
        var scale = width > 0 && image.Width > width ? width / (double)image.Width : 1;
        var w = Math.Max(1, (int)Math.Round(image.Width * scale));
        var h = Math.Max(1, (int)Math.Round(image.Height * scale));
        using var copy = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var graphics = System.Drawing.Graphics.FromImage(copy))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(image, 0, 0, w, h);
        }
        var data = copy.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, data.Scan0, data.Stride * h, data.Stride);
            source.Freeze();
            return source;
        }
        finally { copy.UnlockBits(data); }
    }

    public static BitmapSource? Logo(int size)
    {
        using var logo = Branding.LoadLogo();
        return From(logo, size * 2);
    }

    public static ImageSource Icon()
    {
        using var icon = Branding.Icon.ToBitmap();
        return (ImageSource?)From(icon) ?? new DrawingImage();
    }
}

// A Windows Forms dialog's owner: the Modern window (the controller dialogs, About and updates).
internal sealed class FormsOwner(Window window) : System.Windows.Forms.IWin32Window
{
    public IntPtr Handle => new WindowInteropHelper(window).Handle;
}

// The Modern interface's message boxes and prompts, in its own colours.
internal sealed class ModernDialog : Window
{
    private readonly StackPanel body = new() { Margin = new Thickness(22, 4, 22, 0) };
    private readonly StackPanel buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(22, 18, 22, 20) };
    private object? answer;

    private ModernDialog(Window? owner, string title)
    {
        Resources.MergedDictionaries.Add(new Theme());
        Title = title;
        Owner = owner is { IsVisible: true } ? owner : null;
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        MinWidth = 380;
        MaxWidth = 620;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 40, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false });
        SetResourceReference(BackgroundProperty, "PanelHigh");
        SetResourceReference(ForegroundProperty, "Ink");
        var heading = new TextBlock { Text = title, Margin = new Thickness(22, 16, 22, 10), FontSize = 17 };
        heading.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        var layout = new DockPanel();
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(heading);
        layout.Children.Add(buttons);
        layout.Children.Add(body);
        var frame = new Border { Child = layout, BorderThickness = new Thickness(1) };
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        Content = frame;
    }

    private Button AddButton(string text, object? result, bool primary = false, bool cancel = false)
    {
        var button = new Button { Content = Ui.Text(text), MinWidth = 92, Margin = new Thickness(8, 0, 0, 0), IsDefault = primary, IsCancel = cancel };
        if (primary) button.SetResourceReference(StyleProperty, "Primary");
        button.Click += (_, _) => { answer = result; DialogResult = result is not null; };
        buttons.Children.Add(button);
        return button;
    }

    private void AddMessage(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 560 };
        body.Children.Add(block);
    }

    // OK / Cancel (or the given words): true for OK.
    public static bool Confirm(Window? owner, string text, string title, string ok = "OK", string cancel = "Cancel")
    {
        var dialog = new ModernDialog(owner, title);
        dialog.AddMessage(text);
        dialog.AddButton(ok, true, primary: true);
        dialog.AddButton(cancel, null, cancel: true);
        return dialog.ShowDialog() == true && dialog.answer is true;
    }

    // Yes / No / Cancel: true, false or null.
    public static bool? YesNoCancel(Window? owner, string text, string title)
    {
        var dialog = new ModernDialog(owner, title);
        dialog.AddMessage(text);
        dialog.AddButton("Yes", true, primary: true);
        dialog.AddButton("No", false);
        dialog.AddButton("Cancel", null, cancel: true);
        dialog.ShowDialog();
        return dialog.answer as bool?;
    }

    public static void Inform(Window? owner, string text, string title)
    {
        var dialog = new ModernDialog(owner, title);
        dialog.AddMessage(text);
        dialog.AddButton("OK", true, primary: true, cancel: true);
        dialog.ShowDialog();
    }

    // A name (presets, championships, replays): null when cancelled.
    public static string? AskName(Window? owner, string title, string caption, string suggestion, int maxLength, string okText = "Save")
    {
        var dialog = new ModernDialog(owner, title);
        dialog.AddMessage(caption);
        var name = new TextBox { Text = suggestion, MaxLength = maxLength, Margin = new Thickness(0, 10, 0, 0), MinWidth = 380 }.Named("PresetName");
        AutomationProperties.SetName(name, caption);
        dialog.body.Children.Add(name);
        var ok = dialog.AddButton(okText, "", primary: true);
        dialog.AddButton("Cancel", null, cancel: true);
        name.TextChanged += (_, _) => ok.IsEnabled = name.Text.Trim().Length > 0;
        ok.IsEnabled = name.Text.Trim().Length > 0;
        dialog.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        return dialog.ShowDialog() == true ? name.Text.Trim() : null;
    }

    // One of a list (Copy to track): the option's value, or null when cancelled.
    public static string? Choose(Window? owner, string title, string caption, IReadOnlyList<Option> options, string? preferred, string okText)
    {
        var dialog = new ModernDialog(owner, title);
        dialog.AddMessage(caption);
        var choice = new ComboBox { Margin = new Thickness(0, 10, 0, 0), MinWidth = 460 }.Named("Choice");
        AutomationProperties.SetName(choice, caption);
        foreach (var option in options) choice.Items.Add(option);
        choice.SelectedIndex = Math.Max(0, options.ToList().FindIndex(o => o.Value.Equals(preferred ?? "", StringComparison.OrdinalIgnoreCase)));
        dialog.body.Children.Add(choice);
        dialog.AddButton(okText, "", primary: true);
        dialog.AddButton("Cancel", null, cancel: true);
        return dialog.ShowDialog() == true ? Ui.Selected(choice) : null;
    }
}
