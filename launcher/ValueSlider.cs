// Ported from GRIDAUTOSPORTVR/launcher/ValueSlider.cs (2026-12-10), via GRID2VR: a whole number on a
// slider, with its value beside it. Modern/Controls.cs has the Modern interface's twin.
using System.ComponentModel;

namespace RFactor1VR;

internal sealed class ValueSlider : UserControl
{
    private readonly TrackBar track;
    private readonly Label valueText;
    private readonly int step;
    private readonly string suffix;
    private readonly Func<int,string>? format;
    public event EventHandler? ValueChanged;

    // The slider moves in steps; ticks mark every tickEvery (0: none). A value set between steps goes
    // to the nearest one, and one outside the range to its end.
    public ValueSlider(string name, string title, int minimum, int maximum, int step = 1, int tickEvery = 0, string suffix = "", Func<int,string>? format = null)
    {
        if (step < 1 || minimum % step != 0 || maximum % step != 0 || maximum <= minimum || tickEvery < 0 || tickEvery % step != 0)
            throw new ArgumentException("Invalid slider range.");
        this.step = step; this.suffix = suffix; this.format = format;
        Name = name; AccessibleName = title; Dock = DockStyle.Top;
        Height = 42; Width = 280; MinimumSize = new Size(150, 42); TabStop = false;
        track = new ToolTrackBar { Name = name + "Slider", AccessibleName = title, Minimum = minimum / step, Maximum = maximum / step, Value = minimum / step,
            SmallChange = 1, LargeChange = Math.Max(1, tickEvery / step), TickFrequency = Math.Max(1, tickEvery / step),
            TickStyle = tickEvery > 0 ? TickStyle.BottomRight : TickStyle.None, Dock = DockStyle.Fill, AutoSize = false, Margin = Padding.Empty };
        valueText = new Label { Name = name + "Value", AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(8, 0, 0, 0) };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100)); layout.ColumnStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(track, 0, 0); layout.Controls.Add(valueText, 1, 0);
        Controls.Add(layout);
        track.ValueChanged += (_, _) => { RefreshValue(); ValueChanged?.Invoke(this, EventArgs.Empty); };
        RefreshValue();
    }

    public TrackBar Track => track;
    public void ShowValue(bool show) => valueText.Visible = show;
    public int Minimum => track.Minimum * step;
    public int Maximum => track.Maximum * step;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => track.Value * step;
        set => track.Value = Math.Clamp((int)Math.Round(value / (double)step, MidpointRounding.AwayFromZero), track.Minimum, track.Maximum);
    }

    private void RefreshValue()
    {
        valueText.Text = format?.Invoke(Value) ?? Value + suffix;
        track.AccessibleDescription = AccessibleDescription = format is null
            ? $"{Value}{suffix} ({Minimum}–{Maximum}{suffix})"
            : $"{valueText.Text} ({format(Minimum)}–{format(Maximum)})";
    }
}
