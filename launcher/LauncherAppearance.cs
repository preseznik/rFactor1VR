// Ported from GRIDAUTOSPORTVR/launcher/LauncherAppearance.cs (2026-12-05), via GRID2VR.
using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace RFactor1VR;

// Adapted from DiRT2VR's LauncherAppearance: preserve controls and handlers when
// switching appearance, follow Windows colours, and use the launcher's colours in its tools.
internal static class LauncherAppearance
{
    public static bool Modern { get; set; }
    public static bool Dark => Modern || Application.IsDarkModeEnabled;
    private static Color Theme(string key, Color fallback) => Modern && !SystemInformation.HighContrast
        ? RFactor1VR.Modern.Themes.FormsColour(key, fallback) : fallback;
    public static Color Surface => Dark ? Theme("Surface", Color.FromArgb(16, 22, 31)) : Color.FromArgb(246, 248, 251);
    public static Color Cell => Dark ? Theme("Field", Color.FromArgb(31, 44, 60)) : Color.White;
    public static Color Ink => Dark ? Theme("Ink", Color.FromArgb(236, 242, 248)) : Color.FromArgb(28, 32, 40);
    public static Color Line => Dark ? Theme("Line", Color.FromArgb(67, 87, 111)) : Color.FromArgb(184, 194, 210);
    public static Color Accent => Theme("Accent", AccentFor(Dark));
    internal static Color AccentFor(bool dark) => dark ? Color.FromArgb(82, 181, 250) : Color.FromArgb(22, 86, 184);
    public static int Px(Control control, int value) => (int)Math.Round(value * control.DeviceDpi / 96.0);

    public static void StyleDriveMode(RadioButton mode)
    {
        if (!Modern || SystemInformation.HighContrast)
        {
            mode.FlatStyle = FlatStyle.Standard;
            mode.UseVisualStyleBackColor = true;
            return;
        }
        mode.FlatStyle = FlatStyle.Flat;
        mode.UseVisualStyleBackColor = false;
        mode.BackColor = mode.Checked ? Theme("AccentFill", Color.FromArgb(8, 111, 178)) : Cell;
        mode.ForeColor = Ink;
        mode.FlatAppearance.BorderColor = mode.Checked ? Accent : Line;
        mode.FlatAppearance.CheckedBackColor = Theme("AccentFill", Color.FromArgb(8, 111, 178));
        mode.FlatAppearance.MouseOverBackColor = Theme("FieldHover", Color.FromArgb(31, 64, 92));
    }

    private sealed class OriginalStyle(Control control)
    {
        public Padding Padding { get; } = control.Padding;
        public Padding Margin { get; } = control.Margin;
        public FlatStyle Flat { get; } = control is ButtonBase button ? button.FlatStyle : FlatStyle.Standard;
        public bool Visual { get; } = control is Button button && button.UseVisualStyleBackColor;
    }
    private static readonly ConditionalWeakTable<Control, OriginalStyle> Originals = new();

    public static void Apply(Control root)
    {
        var original = Originals.GetValue(root, c => new(c));
        var styled = Modern && !SystemInformation.HighContrast;
        var input = (root is TextBoxBase or ListControl or ListView or NumericUpDown) && root is not SelectableStatusText;
        root.SuspendLayout();
        try
        {
            root.BackColor = styled ? (input ? Cell : Surface) : Dark && !SystemInformation.HighContrast ? Color.FromArgb(32, 32, 32) : input ? SystemColors.Window : SystemColors.Control;
            root.ForeColor = styled ? Ink : Dark && !SystemInformation.HighContrast ? Color.White : input ? SystemColors.WindowText : SystemColors.ControlText;
            if (styled)
            {
                if (root.Tag is "drive-surface") root.BackColor = Theme("Panel", Color.FromArgb(24, 34, 48));
                if (root.Tag is "preview-canvas" or "preview-empty") root.BackColor = Theme("Base", Color.FromArgb(11, 17, 26));
                if (root.Tag is "hint" or "preview-empty") root.ForeColor = Theme("Muted", Color.FromArgb(161, 181, 203));
                if (root.Parent?.Tag is "drive-surface" && !input && root.Tag is not ("preview-canvas" or "preview-empty" or "drive-mode"))
                    root.BackColor = Theme("Panel", Color.FromArgb(24, 34, 48));
            }
            if (root is RadioButton { Tag: "drive-mode" } mode) StyleDriveMode(mode);
            if (root is ComboBox { Tag: "drive-selection" } selector)
            {
                selector.FlatStyle = styled ? FlatStyle.Flat : FlatStyle.Standard;
                selector.DrawMode = styled ? DrawMode.OwnerDrawFixed : DrawMode.Normal;
                if (styled) selector.ItemHeight = TextRenderer.MeasureText("Ag", selector.Font).Height + Px(selector, 3);
            }
            // Windows dark mode draws flat buttons with a frame even at border size 0;
            // matching the frame to the background keeps headings borderless.
            if (root is Button { Tag: "section" } heading) { heading.FlatAppearance.BorderSize = 0; heading.FlatAppearance.BorderColor = heading.BackColor; }
            if (root.Tag is "setting-row") root.Margin = styled ? new Padding(0, 0, 0, Px(root, 6)) : original.Margin;
            // Section headers keep their borderless heading look in both themes.
            if (root is Button button && root.Tag is not "section")
            {
                button.FlatStyle = styled ? FlatStyle.Flat : original.Flat;
                button.Padding = styled && button.Name != "HelpAbout" ? new Padding(Px(root, 9), Px(root, 3), Px(root, 9), Px(root, 3)) : original.Padding;
                button.UseVisualStyleBackColor = !styled && original.Visual;
                if (styled)
                {
                    button.BackColor = Cell;
                    button.FlatAppearance.BorderColor = button.Name == "SaveSettings" ? Accent : Line;
                    button.FlatAppearance.MouseOverBackColor = Dark ? Theme("FieldHover", Color.FromArgb(38, 50, 72)) : Color.FromArgb(226, 236, 252);
                    button.FlatAppearance.MouseDownBackColor = Dark ? Theme("AccentDim", Color.FromArgb(40, 60, 98)) : Color.FromArgb(204, 222, 250);
                    if (button.Name == "LaunchVR")
                    {
                        button.BackColor = Theme("AccentFill", Color.FromArgb(8, 111, 178)); button.ForeColor = Color.White;
                        button.FlatAppearance.MouseOverBackColor = Theme("AccentHover", Color.FromArgb(12, 128, 196));
                        button.FlatAppearance.MouseDownBackColor = Theme("AccentPressed", Color.FromArgb(7, 85, 145));
                    }
                }
            }
            if (root is CheckBox check && check is not AppearanceSwitch)
                check.FlatStyle = styled && RFactor1VR.Modern.Themes.Current != RFactor1VR.Modern.Themes.DarkBlue
                    ? FlatStyle.Flat : original.Flat;
            if (root is LinkLabel link)
            {
                link.LinkColor = styled ? Accent : SystemColors.HotTrack;
                link.ActiveLinkColor = link.LinkColor; link.VisitedLinkColor = link.LinkColor;
            }
            if (root is ModernTabs tabs) tabs.UseModernStyle = styled;
            foreach (Control child in root.Controls) Apply(child);
        }
        finally { root.ResumeLayout(true); }
        root.Invalidate();
    }
}

// Leave range, input, ticks, accessibility and the focus rectangle to Windows.
// Draw just the thumb in the active palette instead of the system accent.
internal sealed class ToolTrackBar : TrackBar
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Header { internal nint Window, Id; internal int Code; }
    [StructLayout(LayoutKind.Sequential)]
    private struct CustomDraw
    {
        internal Header Header;
        internal int Stage;
        internal nint DC;
        internal int Left, Top, Right, Bottom;
        internal nuint Part;
        internal int State;
        internal nint Data;
    }

    protected override void WndProc(ref Message m)
    {
        const int reflectedNotify = 0x204E, customDraw = -12, prePaint = 1, itemPrePaint = 0x10001, thumb = 2;
        if (m.Msg == reflectedNotify && m.LParam != 0 && LauncherAppearance.Modern &&
            !SystemInformation.HighContrast && Modern.Themes.Current != Modern.Themes.DarkBlue &&
            Marshal.PtrToStructure<Header>(m.LParam).Code == customDraw)
        {
            var draw = Marshal.PtrToStructure<CustomDraw>(m.LParam);
            if (draw.Stage == prePaint) { m.Result = 0x20; return; } // CDRF_NOTIFYITEMDRAW
            if (draw.Stage == itemPrePaint && draw.Part == thumb)
            {
                using var graphics = Graphics.FromHdc(draw.DC);
                using var brush = new SolidBrush(Enabled ? LauncherAppearance.Accent : LauncherAppearance.Line);
                graphics.FillRectangle(brush, draw.Left, draw.Top, draw.Right - draw.Left, draw.Bottom - draw.Top);
                m.Result = 4; // CDRF_SKIPDEFAULT
                return;
            }
        }
        base.WndProc(ref m);
    }
}

internal class LauncherForm : Form
{
    private readonly SettingsWheelGuard wheelGuard;
    public LauncherForm() { Icon = Branding.Icon; wheelGuard = new SettingsWheelGuard(this); }
    // Self-test previews show the window off-screen without taking focus from the desktop.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool ShowInactive { get; set; }
    protected override bool ShowWithoutActivation => ShowInactive;
    protected override void OnLoad(EventArgs e)
    {
        LauncherAppearance.Apply(this);
        SystemEvents.UserPreferenceChanged += PreferencesChanged;
        base.OnLoad(e);
    }
    private void PreferencesChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Accessibility or UserPreferenceCategory.General) || IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => { if (!IsDisposed) LauncherAppearance.Apply(this); }); }
        catch (InvalidOperationException) { /* Window closed during the notification. */ }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { wheelGuard.Dispose(); SystemEvents.UserPreferenceChanged -= PreferencesChanged; }
        base.Dispose(disposing);
    }
}

// Real CheckBox semantics keep keyboard focus, Space and accessibility working.
internal sealed class AppearanceSwitch : CheckBox
{
    public AppearanceSwitch()
    {
        Name = "ModernInterface"; AccessibleName = "Dark blue style";
        AutoSize = false; Size = new Size(225, 34);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        UpdateText();
    }
    protected override void OnCheckedChanged(EventArgs e) { UpdateText(); base.OnCheckedChanged(e); Invalidate(); }
    private void UpdateText() => Text = Checked ? "On · Dark blue" : "Off · Windows";
    public override Size GetPreferredSize(Size proposedSize) => new(LauncherAppearance.Px(this, 225), LauncherAppearance.Px(this, 34));
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var height = LauncherAppearance.Px(this, 22); var width = LauncherAppearance.Px(this, 42); var y = (Height - height) / 2;
        var colour = !Enabled ? SystemColors.GrayText : SystemInformation.HighContrast ? (Checked ? SystemColors.Highlight : SystemColors.GrayText) : Checked ? LauncherAppearance.Accent : LauncherAppearance.Line;
        using var path = new GraphicsPath(); using var brush = new SolidBrush(colour);
        path.AddArc(1, y, height, height, 90, 180); path.AddArc(width - height, y, height, height, 270, 180); path.CloseFigure();
        e.Graphics.FillPath(brush, path);
        var inset = LauncherAppearance.Px(this, 3); var diameter = height - inset * 2;
        using var thumb = new SolidBrush(SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White);
        e.Graphics.FillEllipse(thumb, Checked ? width - inset - diameter : inset, y + inset, diameter, diameter);
        var gap = LauncherAppearance.Px(this, 10);
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(width + gap, 0, Math.Max(1, Width - width - gap), Height), Enabled ? ForeColor : SystemColors.GrayText, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, ForeColor, BackColor);
    }
}

internal sealed class ModernTabs : TabControl
{
    private bool modern;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool UseModernStyle
    {
        get => modern;
        set
        {
            if (modern == value) return;
            modern = value;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, value);
            DrawMode = value ? TabDrawMode.OwnerDrawFixed : TabDrawMode.Normal;
            Padding = new Point(LauncherAppearance.Px(this, value ? 14 : 6), LauncherAppearance.Px(this, value ? 9 : 3));
            Invalidate();
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (!modern) { base.OnPaint(e); return; }
        e.Graphics.Clear(LauncherAppearance.Surface);
        for (var index = 0; index < TabCount; ++index)
            OnDrawItem(new DrawItemEventArgs(e.Graphics, Font, GetTabRect(index), index, index == SelectedIndex && Focused ? DrawItemState.Focus : DrawItemState.None));
        using var pen = new Pen(LauncherAppearance.Line);
        e.Graphics.DrawRectangle(pen, 0, DisplayRectangle.Top - 1, Math.Max(1, Width - 1), Math.Max(1, Height - DisplayRectangle.Top));
    }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (!modern || e.Index < 0) { base.OnDrawItem(e); return; }
        var selected = e.Index == SelectedIndex;
        using var brush = new SolidBrush(LauncherAppearance.Surface); e.Graphics.FillRectangle(brush, e.Bounds);
        TextRenderer.DrawText(e.Graphics, TabPages[e.Index].Text, Font, e.Bounds, selected ? LauncherAppearance.Accent : LauncherAppearance.Ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (selected)
        {
            using var pen = new Pen(LauncherAppearance.Accent, LauncherAppearance.Px(this, 3));
            e.Graphics.DrawLine(pen, e.Bounds.Left + 6, e.Bounds.Bottom - 2, e.Bounds.Right - 6, e.Bounds.Bottom - 2);
        }
        if (Focused && selected) e.DrawFocusRectangle();
    }
}
