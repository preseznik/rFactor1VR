namespace RFactor1VR;

internal sealed partial class MainForm
{
    // Both launcher windows use the same editor. Browsing the library never changes a game's selections.
    internal sealed class FilterEditor : LauncherForm
    {
        private readonly ComboBox presets = Combo("FilterPreset"), period = Combo("FilterPeriod"), lighting = Combo("FilterLighting");
        private readonly Button save = Button("Save", "SaveFilter"), rename = Button("Rename…", "RenameFilter"),
            delete = Button("Delete", "DeleteFilter"), tint = Button("Tint colour", "FilterColour");
        private readonly Label status = Hint(""), filename = Hint(""), usage = TextLabel("");
        private readonly PictureBox canvas = new() { Dock = DockStyle.Fill, Tag = "preview-canvas", Name = "FilterPreview" };
        private readonly TrackBar split = new() { Minimum = 0, Maximum = 100, Value = 50, TickStyle = TickStyle.None,
            Dock = DockStyle.Fill, AccessibleName = "Before and after split", Name = "FilterSplit", AutoSize = false, Height = 30 };
        private readonly System.Windows.Forms.Timer refresh = new() { Interval = 45 };
        private readonly List<Action<FilterLook>> load = [];
        private readonly Choices choices;
        private FilterPreview? preview;
        private FilterPreset saved = Filters.BuiltIns[0], draft = Filters.BuiltIns[0];
        private bool filling;
        private string warning = "";
        internal string Desktop { get; private set; }
        internal string Vr { get; private set; }

        internal FilterEditor(string? game, VideoSettings video, Choices choices)
        {
            this.choices = choices;
            Desktop = video.DesktopFilter;
            Vr = video.VrFilter;
            Text = "Post-processing filters";
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.Dpi;
            ShowInTaskbar = false;
            Font = new Font("Segoe UI", 10);
            var work = Screen.FromControl(this).WorkingArea;
            var available = work.Size - (Size - ClientSize);
            MinimumSize = new Size(Math.Min(920, work.Width), Math.Min(580, work.Height));
            ClientSize = new Size(Math.Min(LauncherAppearance.Px(this, 1060), available.Width),
                Math.Min(LauncherAppearance.Px(this, 650), available.Height));
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5, Padding = new Padding(16) };
            layout.ColumnStyles.Add(new(SizeType.Percent, 56));
            layout.ColumnStyles.Add(new(SizeType.Percent, 44));
            for (int i = 0; i < 5; ++i) layout.RowStyles.Add(i == 2 ? new(SizeType.Percent, 100) : new(SizeType.AutoSize));
            Controls.Add(layout);
            void Full(Control row, int index)
            {
                layout.Controls.Add(row, 0, index);
                layout.SetColumnSpan(row, 2);
            }
            Button ActionButton(string caption, string name, Action action)
            {
                var button = Button(caption, name);
                button.Click += (_, _) => Try(action);
                return button;
            }
            presets.Width = 224;
            presets.AccessibleName = "Filter preset";
            presets.SelectedIndexChanged += (_, _) =>
            {
                if (filling || presets.SelectedItem is not FilterPreset next || next.Id == saved.Id) return;
                presets.SelectedItem = saved;
                if (FinishEdit()) SelectPreset(next.Id);
            };
            save.Click += (_, _) => Try(() => SavePreset(false));
            rename.Click += (_, _) => Try(() => SavePreset(false, true));
            delete.Click += (_, _) => Try(DeletePreset);
            Full(Row(presets, ActionButton("New…", "NewFilter", NewPreset), save,
                ActionButton("Save as…", "CopyFilter", () => SavePreset(true)), rename, delete,
                ActionButton("Import…", "ImportFilter", ImportPreset), ActionButton("Import AC…", "ImportAcFilter", ImportAc),
                ActionButton("Export…", "ExportFilter", ExportPreset)), 0);
            Full(status, 1);

            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(0, 0, 12, 0) };
            left.ColumnStyles.Add(new(SizeType.Percent, 100));
            left.RowStyles.Add(new(SizeType.Percent, 100));
            for (int i = 1; i <= 3; ++i) left.RowStyles.Add(new(SizeType.AutoSize));
            layout.Controls.Add(left, 0, 2);
            left.Controls.Add(canvas, 0, 0);
            var compare = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
            compare.ColumnStyles.Add(new(SizeType.AutoSize));
            compare.ColumnStyles.Add(new(SizeType.Percent, 100));
            compare.ColumnStyles.Add(new(SizeType.AutoSize));
            compare.Controls.Add(TextLabel("Before"), 0, 0);
            compare.Controls.Add(split, 1, 0);
            compare.Controls.Add(TextLabel("After"), 2, 0);
            left.Controls.Add(compare, 0, 1);
            left.Controls.Add(Row(ActionButton("Choose screenshot…", "FilterScreenshot", ChooseImage), filename), 0, 2);
            left.Controls.Add(Hint("Preview estimates exposure. The in-game HUD stays unchanged."), 0, 3);
            canvas.Paint += PaintPreview;
            canvas.Resize += (_, _) => canvas.Invalidate();
            split.ValueChanged += (_, _) => canvas.Invalidate();
            refresh.Tick += (_, _) => Render();

            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            right.ColumnStyles.Add(new(SizeType.Percent, 100));
            right.RowStyles.Add(new(SizeType.AutoSize));
            right.RowStyles.Add(new(SizeType.Percent, 100));
            right.RowStyles.Add(new(SizeType.AutoSize));
            layout.Controls.Add(right, 1, 2);
            period.Items.AddRange(["Day", "Night"]);
            period.Width = 91;
            period.AccessibleName = "Adjust day or night";
            period.SelectedIndex = 0;
            period.SelectedIndexChanged += (_, _) => LoadLook();
            lighting.Items.AddRange(["Automatic", "Always Day", "Always Night"]);
            lighting.Width = Math.Max(162, TextRenderer.MeasureText("Always Night", Font).Width + 40);
            lighting.AccessibleName = "In-game lighting";
            lighting.SelectedIndexChanged += (_, _) =>
            {
                if (!filling) { draft = draft with { Lighting = lighting.SelectedIndex }; UpdateStatus(); }
            };
            right.Controls.Add(Row(TextLabel("Edit"), period, TextLabel("In game"), lighting), 0, 0);
            right.Controls.Add(Adjustments(), 0, 1);
            right.Controls.Add(Row(ActionButton("Reset changes", "ResetFilter", () => { draft = saved; LoadLook(); }),
                ActionButton("Copy to other time", "CopyPeriod", () =>
                {
                    draft = draft with { Day = Look, Night = Look };
                    UpdateStatus();
                })), 0, 2);
            Full(usage, 3);
            var done = ActionButton("Done", "CloseFilters", Close);
            Full(Row(ActionButton("Use on desktop", "UseDesktop", () => Assign(false)),
                ActionButton("Use in VR", "UseVr", () => Assign(true)), done), 4);
            CancelButton = done;
            FormClosing += (_, e) => { if (e.CloseReason == CloseReason.UserClosing && !FinishEdit()) e.Cancel = true; };
            if (game != null)
            {
                try
                {
                    if (Screenshots.Load(Screenshots.Folder(game)).FirstOrDefault(f => f.CanShow) is { } shot) LoadImage(shot.Path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* use colour chart */ }
            }
            if (preview == null)
            {
                using var chart = Chart();
                preview = new(chart);
                filename.Text = "Colour chart";
            }
            SelectPreset(Desktop == Filters.Original ? Vr : Desktop);
        }

        private FilterLook Look => period.SelectedIndex == 0 ? draft.Day : draft.Night;
        private void Adjust(FilterLook value)
        {
            if (filling) return;
            draft = period.SelectedIndex == 0 ? draft with { Day = value } : draft with { Night = value };
            UpdateStatus();
            // Keep rendering during a continuous drag instead of waiting for the mouse to stop.
            if (!refresh.Enabled) refresh.Start();
        }

        private Control Adjustments()
        {
            var tabs = new ModernTabs { Dock = DockStyle.Fill, Name = "FilterTabs", Multiline = true };
            TableLayoutPanel Group(string title)
            {
                var tab = new TabPage(title) { AutoScroll = true, Padding = new Padding(6) };
                tabs.TabPages.Add(tab);
                var grid = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 3 };
                grid.ColumnStyles.Add(new(SizeType.AutoSize));
                grid.ColumnStyles.Add(new(SizeType.Percent, 100));
                grid.ColumnStyles.Add(new(SizeType.AutoSize));
                tab.Controls.Add(grid);
                return grid;
            }
            void Slider(TableLayoutPanel grid, string caption, string field, int min, int max,
                Func<FilterLook, int> get, Func<FilterLook, int, FilterLook> set, int scale = 1)
            {
                var bar = new TrackBar { Dock = DockStyle.Fill, Minimum = min, Maximum = max, AccessibleName = caption,
                    AutoSize = false, Height = 30, TickStyle = TickStyle.None, SmallChange = 1, LargeChange = 10 };
                var number = Number("Filter" + field, min, max);
                number.Width = 74;
                number.AccessibleName = caption;
                number.DecimalPlaces = scale == 1 ? 0 : 2;
                number.Increment = 1m / scale;
                number.Minimum = (decimal)min / scale;
                number.Maximum = (decimal)max / scale;
                bar.ValueChanged += (_, _) => number.Value = (decimal)bar.Value / scale;
                number.ValueChanged += (_, _) =>
                {
                    int value = (int)(number.Value * scale);
                    bar.Value = value;
                    Adjust(set(Look, value));
                };
                load.Add(v =>
                {
                    bar.Value = get(v);
                    number.Value = (decimal)bar.Value / scale;
                });
                int row = grid.RowCount++;
                grid.Controls.Add(TextLabel(caption), 0, row);
                grid.Controls.Add(bar, 1, row);
                grid.Controls.Add(number, 2, row);
            }
            var colour = Group("Colour");
            Slider(colour, "Brightness", "Brightness", -100, 100, v => v.Brightness, (v,x) => v with { Brightness = x });
            Slider(colour, "Contrast", "Contrast", 0, 200, v => v.Contrast, (v,x) => v with { Contrast = x });
            Slider(colour, "Saturation", "Saturation", 0, 200, v => v.Saturation, (v,x) => v with { Saturation = x });
            Slider(colour, "Gamma", "Gamma", 50, 200, v => v.Gamma, (v,x) => v with { Gamma = x }, 100);
            Slider(colour, "Temperature", "Temperature", -100, 100, v => v.Temperature, (v,x) => v with { Temperature = x });
            Slider(colour, "Tint strength", "Tint", 0, 100, v => v.Tint, (v,x) => v with { Tint = x });
            colour.Controls.Add(tint, 0, colour.RowCount++);
            colour.SetColumnSpan(tint, 3);
            void ColourLabel(FilterLook v) => tint.Text = $"Tint colour   #{v.Red:X2}{v.Green:X2}{v.Blue:X2}…";
            load.Add(ColourLabel);
            tint.Click += (_, _) =>
            {
                using var dialog = new ColorDialog { FullOpen = true, Color = Color.FromArgb(Look.Red, Look.Green, Look.Blue) };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var c = dialog.Color;
                Adjust(Look with { Red = c.R, Green = c.G, Blue = c.B });
                ColourLabel(Look);
            };
            Slider(colour, "Vibrance", "Vibrance", -100, 100, v => v.Vibrance, (v,x) => v with { Vibrance = x });
            Slider(colour, "Kelvin", "Kelvin", 2000, 12000, v => v.Kelvin, (v,x) => v with { Kelvin = x });
            var tone = Group("Tone");
            Slider(tone, "Filmic shoulder", "Filmic", 0, 100, v => v.Filmic, (v,x) => v with { Filmic = x });
            Slider(tone, "Black point", "Black", -25, 25, v => v.Black, (v,x) => v with { Black = x });
            Slider(tone, "White point", "White", 60, 150, v => v.White, (v,x) => v with { White = x });
            Slider(tone, "Shadows", "Shadows", -100, 100, v => v.Shadows, (v,x) => v with { Shadows = x });
            Slider(tone, "Highlights", "Highlights", -100, 100, v => v.Highlights, (v,x) => v with { Highlights = x });
            Slider(tone, "Shadow warmth", "ShadowTint", -100, 100, v => v.ShadowTint, (v,x) => v with { ShadowTint = x });
            Slider(tone, "Light warmth", "LightTint", -100, 100, v => v.LightTint, (v,x) => v with { LightTint = x });
            Slider(tone, "Vignette (desktop)", "Vignette", 0, 100, v => v.Vignette, (v,x) => v with { Vignette = x });
            var table = Group("Grade");
            Slider(table, "Hue (°)", "Hue", -180, 180, v => v.Hue, (v,x) => v with { Hue = x });
            Slider(table, "Sepia", "Sepia", 0, 100, v => v.Sepia, (v,x) => v with { Sepia = x });
            var importLut = Button("Load .cube…", "LoadFilterLut");
            var clearLut = Button("Remove table", "ClearFilterLut");
            var lutRow = Row(importLut,clearLut);
            table.Controls.Add(lutRow,0,table.RowCount++);
            table.SetColumnSpan(lutRow,3);
            load.Add(_ => clearLut.Enabled = draft.Lut != null);
            importLut.Click += (_, _) => Try(() =>
            {
                using var dialog = new OpenFileDialog { Filter = "3D colour tables (*.cube)|*.cube" };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                draft = draft with { Lut = FilterGrade.ImportCube(dialog.FileName) };
                LoadLook();
            });
            clearLut.Click += (_, _) => { draft = draft with { Lut = null }; LoadLook(); };
            Slider(table, "Table strength", "LutMix", 0, 100, v => v.LutMix, (v,x) => v with { LutMix = x });
            var hint = Hint("Day and Night share a table. Adjust its strength separately.");
            table.Controls.Add(hint,0,table.RowCount++);
            table.SetColumnSpan(hint,3);
            var twilight = Number("FilterTwilight",-100,100);
            twilight.Width = 74;
            twilight.AccessibleName = "Twilight day bias";
            load.Add(_ => twilight.Value = draft.Twilight);
            twilight.ValueChanged += (_, _) =>
            {
                if (filling) return;
                draft = draft with { Twilight = (int)twilight.Value };
                UpdateStatus();
            };
            var sun = Row(TextLabel("Twilight day bias"),twilight);
            table.Controls.Add(sun,0,table.RowCount++);
            table.SetColumnSpan(sun,3);
            var sky = Hint("Automatic only. Positive values keep Day longer at dusk.");
            table.Controls.Add(sky,0,table.RowCount++);
            table.SetColumnSpan(sky,3);
            var bloom = Group("Bloom");
            Slider(bloom, "Sharpening", "Sharpness", 0, 100, v => v.Sharpness, (v,x) => v with { Sharpness = x });
            Slider(bloom, "Bloom", "Bloom", 0, 100, v => v.Bloom, (v,x) => v with { Bloom = x });
            Slider(bloom, "Threshold", "Threshold", 0, 100, v => v.Threshold, (v,x) => v with { Threshold = x });
            Slider(bloom, "Spread", "Spread", 25, 300, v => v.Spread, (v,x) => v with { Spread = x }, 100);
            Slider(bloom, "Soft knee", "Knee", 1, 50, v => v.Knee, (v,x) => v with { Knee = x });
            Slider(bloom, "Wide halo", "Halo", 0, 100, v => v.Halo, (v,x) => v with { Halo = x });
            Slider(bloom, "Glare streaks", "Glare", 0, 100, v => v.Glare, (v,x) => v with { Glare = x });
            Slider(bloom, "Glow warmth", "GlowWarmth", -100, 100, v => v.GlowWarmth, (v,x) => v with { GlowWarmth = x });
            var exposure = Group("Exposure");
            Slider(exposure, "Bias (EV)", "Bias", -300, 300, v => v.Bias, (v,x) => v with { Bias = x }, 100);
            var auto = Check("FilterAuto", "Adaptive exposure");
            exposure.Controls.Add(auto, 0, exposure.RowCount++);
            exposure.SetColumnSpan(auto, 3);
            load.Add(v => auto.Checked = v.Auto);
            auto.CheckedChanged += (_, _) => Adjust(Look with { Auto = auto.Checked });
            Slider(exposure, "Target", "Target", 10, 90, v => v.Target, (v,x) => v with { Target = x });
            Slider(exposure, "Minimum EV", "MinEV", -300, 300, v => v.MinEV, (v,x) => v with { MinEV = x }, 100);
            Slider(exposure, "Maximum EV", "MaxEV", -300, 300, v => v.MaxEV, (v,x) => v with { MaxEV = x }, 100);
            Slider(exposure, "Brighten speed", "Speed", 10, 500, v => v.Speed, (v,x) => v with { Speed = x }, 100);
            Slider(exposure, "Darken (0 = same)", "Darken", 0, 500, v => v.Darken, (v,x) => v with { Darken = x }, 100);
            Slider(exposure, "Centre weight", "Centre", 0, 100, v => v.Centre, (v,x) => v with { Centre = x });
            Slider(exposure, "Protect highlights", "Protect", 0, 100, v => v.Protect, (v,x) => v with { Protect = x });
            return tabs;
        }

        private void SelectPreset(string id)
        {
            var library = Filters.Library(out warning);
            filling = true;
            try
            {
                presets.Items.Clear();
                presets.Items.AddRange(library.ToArray());
                saved = draft = library.Find(p => p.Id == id) ?? library[0];
                presets.SelectedItem = saved;
            }
            finally { filling = false; }
            LoadLook();
        }

        private void LoadLook()
        {
            filling = true;
            try
            {
                lighting.SelectedIndex = draft.Lighting;
                foreach (var fill in load) fill(Look);
            }
            finally { filling = false; }
            UpdateStatus();
            Render();
        }

        private void UpdateStatus()
        {
            save.Enabled = !saved.BuiltIn && draft != saved;
            rename.Enabled = delete.Enabled = !saved.BuiltIn;
            bool invalid = draft.Day.MinEV > draft.Day.MaxEV || draft.Night.MinEV > draft.Night.MaxEV;
            status.Text = invalid ? "Minimum EV must be less than or equal to maximum EV for both Day and Night."
                : saved.BuiltIn ? "Built-in preset. Use Save as to keep your adjustments."
                : draft != saved ? "Unsaved changes. Saving updates this preset for every game folder."
                : "Custom preset shared by all game folders.";
            if (warning.Length != 0) status.Text += "   Skipped an invalid preset. " + warning.Split('\n')[0].TrimEnd();
            string Title(string id) => presets.Items.Cast<FilterPreset>().FirstOrDefault(x => x.Id == id)?.Name ?? "Unavailable";
            usage.Text = $"Desktop — {Title(Desktop)}     •     VR — {Title(Vr)}     ·     Applied on next launch";
        }

        private bool Try(Action action)
        {
            try { action(); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        private bool FinishEdit()
        {
            if (draft == saved) return true;
            var answer = MessageBox.Show(this, "Save your changes to " + saved.Name + (saved.BuiltIn ? " as a new preset?" : "?"),
                Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.No) { draft = saved; LoadLook(); return true; }
            return answer == DialogResult.Yes && Try(() => SavePreset(saved.BuiltIn)) && draft == saved;
        }

        private void Assign(bool vr)
        {
            if (draft != saved && !SavePreset(saved.BuiltIn)) return;
            if (vr) Vr = saved.Id;
            else Desktop = saved.Id;
            UpdateStatus();
        }

        private void NewPreset()
        {
            if (!FinishEdit()) return;
            SavePreset(true, blank: true);
        }

        private bool SavePreset(bool copy, bool renameOnly = false, bool blank = false)
        {
            var value = blank ? Filters.BuiltIns[0] : draft;
            if (copy || renameOnly)
            {
                var suggestion = blank ? "New filter" : value.Name + (copy ? " copy" : "");
                using var prompt = new NamePrompt(renameOnly ? "Rename filter" : "Save filter", "Preset name", suggestion[..Math.Min(64, suggestion.Length)], 64);
                if (prompt.ShowDialog(this) != DialogResult.OK) return false;
                value = value with { Name = prompt.Value, Id = copy ? Guid.NewGuid().ToString("N") : value.Id };
                if (presets.Items.Cast<FilterPreset>().Any(p => p.Id != value.Id && p.Name.Equals(value.Name, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("This preset name is already in use. Choose another name.");
            }
            Filters.Save(value);
            SelectPreset(value.Id);
            return true;
        }

        private void DeletePreset()
        {
            bool Used(Choices settings) => (settings.Selections ?? []).Any(s => s.Video?.DesktopFilter == saved.Id || s.Video?.VrFilter == saved.Id);
            if (Desktop == saved.Id || Vr == saved.Id || Used(choices) || Used(LauncherSettings.Load()))
                throw new IOException("This preset is in use. Choose another filter and save settings for each affected game folder first.");
            if (MessageBox.Show(this, $"Delete {saved.Name} from the shared library and discard its edits?", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Filters.Delete(saved.Id);
            SelectPreset(Filters.Original);
        }

        private const string FileTypes = "rFactor1VR filters (*.rf1vrfilter.json)|*.rf1vrfilter.json|JSON files (*.json)|*.json";
        private void ImportPreset()
        {
            if (!FinishEdit()) return;
            using var dialog = new OpenFileDialog { Filter = FileTypes };
            if (dialog.ShowDialog(this) == DialogResult.OK) SelectPreset(Filters.Import(dialog.FileName).Id);
        }

        private void ImportAc()
        {
            if (!FinishEdit()) return;
            using var dialog = new OpenFileDialog { Filter = "Assetto Corsa PP filters (*.ini)|*.ini" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var (preset, report) = AcFilter.Read(dialog.FileName);
            if (MessageBox.Show(this, report, "Import AC look", MessageBoxButtons.OKCancel, MessageBoxIcon.Information)
                == DialogResult.OK) SelectPreset(Filters.Import(preset).Id);
        }

        private void ExportPreset()
        {
            var name = string.Concat(draft.Name.Split(Path.GetInvalidFileNameChars()));
            using var dialog = new SaveFileDialog { Filter = FileTypes, FileName = name + Filters.Extension };
            if (dialog.ShowDialog(this) == DialogResult.OK) Filters.Export(dialog.FileName, draft);
        }

        private void ChooseImage()
        {
            using var dialog = new OpenFileDialog { Filter = "Screenshots|*.jpg;*.jpeg;*.png;*.bmp" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            LoadImage(dialog.FileName);
            Render();
        }

        private void LoadImage(string path)
        {
            try
            {
                using var image = Image.FromFile(path);
                var next = new FilterPreview(image);
                preview?.Dispose();
                preview = next;
                filename.Text = Path.GetFileName(path);
            }
            catch (Exception e) when (e is ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
            {
                throw new IOException("This screenshot could not be opened. Choose a JPG, BMP or PNG file.", e);
            }
        }

        private void Render()
        {
            refresh.Stop();
            if (Look.MinEV > Look.MaxEV) return;
            preview?.Render(Look, draft.Lut);
            canvas.Invalidate();
        }

        private void PaintPreview(object? sender, PaintEventArgs e)
        {
            if (preview == null || canvas.Width == 0 || canvas.Height == 0) return;
            var image = preview.Original;
            double scale = Math.Min((double)canvas.Width / image.Width, (double)canvas.Height / image.Height);
            int w = (int)(image.Width * scale), h = (int)(image.Height * scale);
            var bounds = new Rectangle((canvas.Width - w) / 2, (canvas.Height - h) / 2, w, h);
            int x = bounds.Left + w * split.Value / 100;
            e.Graphics.DrawImage(image, bounds);
            var state = e.Graphics.Save();
            e.Graphics.SetClip(new Rectangle(x, bounds.Top, bounds.Right - x, h));
            e.Graphics.DrawImage(preview.Processed, bounds);
            e.Graphics.Restore(state);
            if (split.Value is > 0 and < 100) e.Graphics.DrawLine(Pens.White, x, bounds.Top, x, bounds.Bottom);
        }

        private static Bitmap Chart()
        {
            var chart = new Bitmap(640, 360);
            using var g = Graphics.FromImage(chart);
            Color[] colours = [Color.White, Color.Red, Color.Gold, Color.LimeGreen, Color.Cyan, Color.RoyalBlue, Color.Magenta, Color.White];
            for (int i = 0; i < colours.Length; i++)
            {
                var bar = new Rectangle(i * 80, 0, 80, chart.Height);
                using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(bar, colours[i], Color.Black, 90f);
                g.FillRectangle(brush, bar);
            }
            return chart;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { refresh.Dispose(); preview?.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
