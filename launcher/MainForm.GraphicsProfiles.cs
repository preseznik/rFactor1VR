namespace RFactor1VR;

internal sealed partial class MainForm
{
    // Shared by the Classic and Modern video pages, like the effects editor.
    internal sealed class GraphicsProfiles : LauncherForm
    {
        private readonly ListBox list = new() { Name = "GraphicsProfileList", Dock = DockStyle.Fill, IntegralHeight = false };
        private readonly Label details = TextLabel("");
        private readonly Button load = Button("Load", "LoadGraphicsProfile");
        private readonly Button replace = Button("Update", "UpdateGraphicsProfile");
        private readonly Button remove = Button("Delete", "DeleteGraphicsProfile");
        private readonly VideoSettings video;
        private readonly Choices settings;
        private readonly VulkanGraphics? vulkan;
        internal GraphicsProfile Selected => (GraphicsProfile)list.SelectedItem!;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal VideoSettings Restored { get; private set; }

        internal GraphicsProfiles(VideoSettings video, Choices settings, VulkanGraphics? vulkan = null)
        {
            this.video = Restored = video;
            this.settings = settings;
            this.vulkan = vulkan;
            Text = "Graphics profiles";
            Font = new Font("Segoe UI", 10);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MinimumSize = new Size(520, 415);
            ClientSize = new Size(680, 520);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(14) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,50));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,50));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var help = Hint("Save Video, VR graphics and Apps together. After loading, save settings or launch a drive to keep your changes.");
            help.Dock = DockStyle.Fill;
            layout.Controls.Add(help,0,0);
            layout.Controls.Add(list,0,1);
            var summary = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            summary.Controls.Add(new VerticalStack { Controls = { details } });
            layout.Controls.Add(summary,0,2);
            var save = Button("Save as…","SaveGraphicsProfile");
            var close = Button("Close","CloseGraphicsProfiles");
            close.DialogResult = DialogResult.Cancel;
            layout.Controls.Add(Row(load,save,replace,remove,close),0,3);
            Controls.Add(layout);
            CancelButton = close;
            AcceptButton = load;
            list.SelectedIndexChanged += (_, _) =>
            {
                load.Enabled = replace.Enabled = remove.Enabled = list.SelectedItem != null;
                details.Text = list.SelectedItem is GraphicsProfile profile ? profile.Describe() : "";
            };
            list.MouseDoubleClick += (_, e) => { if (list.IndexFromPoint(e.Location) >= 0) load.PerformClick(); };
            load.Click += (_, _) => Try(() =>
            {
                Restored = Selected.Restore(video);
                DialogResult = DialogResult.OK;
            });
            save.Click += (_, _) =>
            {
                using var prompt = new NamePrompt("Save graphics profile", "Profile name", "");
                if (prompt.ShowDialog(this) == DialogResult.OK) Try(() => SaveProfile(prompt.Value));
            };
            replace.Click += (_, _) => Try(() => SaveProfile(Selected.Name));
            remove.Click += (_, _) => Try(() =>
            {
                if (!Confirm($"Delete graphics profile “{Selected.Name}”?")) return;
                Selected.Delete();
                Reload();
            });
            Try(() => Reload());
        }

        private bool Confirm(string question) => MessageBox.Show(this,question,Text,MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2) == DialogResult.Yes;

        private void Try(Action action)
        {
            try { action(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this,e.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
        }

        internal void SaveProfile(string name)
        {
            if (GraphicsProfile.Exists(name) && !Confirm($"Replace “{name}” with the current settings?")) return;
            var saved = GraphicsProfile.Capture(name, video, settings);
            var previous = list.Items.OfType<GraphicsProfile>().FirstOrDefault(p =>
                p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            saved.ForEngine(vulkan, previous).Save();
            Reload(name);
        }

        private void Reload(string? selected = null)
        {
            var items = GraphicsProfile.Library(out int skipped);
            list.Items.Clear();
            list.Items.AddRange(items.ToArray());
            load.Enabled = replace.Enabled = remove.Enabled = items.Count > 0;
            if (items.Count > 0) list.SelectedIndex = Math.Max(0,items.FindIndex(p => p.Name == selected));
            else details.Text = "No profiles yet. Choose Save as to store your current settings.";
            if (skipped != 0) details.Text += $"\nSkipped {skipped} unreadable profile(s).";
        }
    }
}
