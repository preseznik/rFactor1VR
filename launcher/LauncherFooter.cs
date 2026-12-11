// Ported from GRIDAUTOSPORTVR/launcher/LauncherFooter.cs (2026-12-05), via GRID2VR.
namespace RFactor1VR;

// Utility actions on the left, with the two launch actions grouped at the trailing edge.
internal sealed class LauncherFooter : Panel
{
    private readonly Button launch, vr, save, recover, logs;
    private readonly Button? end;
    private bool arranging;
    // end (End session) is shown beside Launch VR only while it is Visible.
    public LauncherFooter(Button desktop, Button headset, Button settings, Button restore, Button openLogs, Button? endSession = null)
    {
        launch = desktop; vr = headset; save = settings; recover = restore; logs = openLogs; end = endSession;
        Dock = DockStyle.Fill; Margin = new Padding(0, 12, 0, 0);
        Controls.AddRange([launch, vr, save, recover, logs]);
        if (end is not null) { Controls.Add(end); end.VisibleChanged += (_, _) => PerformLayout(); }
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (arranging || launch == null) return;
        arranging = true;
        try
        {
            var gap = (int)Math.Round(8 * DeviceDpi / 96.0);
            foreach (var button in Controls.OfType<Button>()) button.Size = button.GetPreferredSize(Size.Empty);
            var row = Controls.OfType<Button>().Max(b => b.Height);
            var ending = end is { Visible: true } ? end.Width + gap : 0;
            var compact = Width < launch.Width + vr.Width + ending + save.Width + (recover.Visible ? recover.Width + gap : 0) + logs.Width + gap * 4;
            save.Location = Point.Empty;
            recover.Location = new Point(save.Right + gap, 0);
            logs.Location = new Point((recover.Visible ? recover.Right : save.Right) + gap, 0);
            var launchRow = compact ? row + gap : 0;
            vr.Location = new Point(Width - vr.Width, launchRow);
            launch.Location = new Point(vr.Left - gap - launch.Width, launchRow);
            if (end is not null) end.Location = new Point(launch.Left - gap - end.Width, launchRow);
            Height = row * (compact ? 2 : 1) + (compact ? gap : 0) + gap / 2;
        }
        finally { arranging = false; }
    }
    public override Size GetPreferredSize(Size proposedSize) => new(Width, Height);
}
