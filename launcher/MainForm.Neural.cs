namespace RFactor1VR;

internal sealed partial class MainForm
{
    // Both interfaces use this dialog. Only an explicit screenshot action runs the helper here.
    internal sealed class NeuralEditor : LauncherForm
    {
        private readonly Label status = TextLabel("");
        private readonly CheckBox live = Check("NeuralLive", "Enable live rendering while driving on desktop");
        private readonly CheckBox pipelined = Check("NeuralPipelined", "Overlap processing with the next game frame (experimental)");
        private readonly ComboBox preset = Combo("NeuralPreset");
        private readonly Button clear = Button("Remove runtime", "RemoveNeuralRuntime");
        private readonly ComboBox style = Combo("NeuralStyle"), foveation = Combo("NeuralFoveation");
        private readonly ValueSlider strength = new("NeuralStrength", "Strength", 0, 200, suffix: "%");
        private readonly ValueSlider tone = new("NeuralTone", "Local tone", 0, 200, suffix: "%");
        private readonly ValueSlider detail = new("NeuralDetail", "Local detail", 0, 200, suffix: "%");
        private readonly ValueSlider passes = new("NeuralPasses", "Passes", 1, 3);
        private readonly ValueSlider mix = new("NeuralMix", "Mix", 0, 100, suffix: "%");
        private readonly ValueSlider resolution = new("NeuralResolution", "Resolution", 50, 100, suffix: "%");
        private NeuralSettings draft;
        internal string? Output { get; private set; }

        internal NeuralSettings Settings => draft with
        {
            Live = live.Checked, Pipelined = pipelined.Checked, Style = style.SelectedIndex, Strength = strength.Value, Tone = tone.Value,
            Detail = detail.Value, Passes = passes.Value, Mix = mix.Value, Resolution = resolution.Value,
            Foveation = foveation.SelectedIndex == 0 ? 0 : foveation.SelectedIndex + 29
        };

        internal NeuralEditor(NeuralSettings? settings, string? input = null, bool matchingOnly = false)
        {
            draft = (settings ?? new()).Normalized();
            Text = "DLSS 5 Neural Rendering · Desktop";
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.Dpi;
            ShowInTaskbar = false;
            Font = new Font("Segoe UI", 10);
            var work = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(Math.Min(work.Width, 480), Math.Min(work.Height, 360));
            ClientSize = new Size(Math.Min(LauncherAppearance.Px(this, 740), work.Width - 32),
                Math.Min(LauncherAppearance.Px(this, input is null ? 820 : 740), work.Height - 70));
            Padding = new Padding(16);
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            var page = new VerticalStack { Padding = new Padding(0, 0, 8, 0) };
            scroll.Controls.Add(page);
            var ok = Button(input is null ? "Apply" : "Save PNG copy", "ApplyNeural");
            var cancel = Button("Cancel", "CancelNeural");
            cancel.DialogResult = DialogResult.Cancel;
            CancelButton = cancel;
            var actions = Row(ok, cancel);
            actions.Dock = DockStyle.Bottom;
            actions.Padding = new Padding(0, 8, 0, 0);
            Controls.Add(scroll);
            Controls.Add(actions);

            page.Controls.Add(Hint(input is null
                ? "Experimental. Supply your own 64-bit NVIDIA runtime. Compatibility depends on your GPU and driver."
                : $"Save a new PNG next to {Path.GetFileName(input)}. The original stays unchanged."));
            var choose = Button("Choose nvngx_dlssnr.dll…", "ChooseNeuralRuntime");
            choose.Click += (_, _) => ChooseRuntime();
            clear.Click += (_, _) => SetRuntime(null, null, false);
            page.Controls.Add(Row(choose, clear));
            status.Name = "NeuralRuntimeStatus";
            page.Controls.Add(status);
            page.Controls.Add(live);
            live.Checked = draft.Live;
            pipelined.Checked = !matchingOnly && draft.Pipelined;
            pipelined.Enabled = live.Checked;
            live.CheckedChanged += (_, _) => pipelined.Enabled = live.Checked;
            ShowRuntime();
            if (input is null)
            {
                if (!matchingOnly) page.Controls.Add(pipelined);
                page.Controls.Add(Hint(matchingOnly ? "Open-rFactor processes the current desktop driving frame before the PP display grade and HUD. Processing can lower frame rate and add latency." :
                    "Live rendering can lower frame rate and add latency. Overlap uses the last frame’s lighting on unchanged areas. Fast motion can weaken the effect. VR and showroom captures bypass it."));
            }
            else VerticalStack.SetShown(live, false);

            style.Items.AddRange(["Standard", "Natural", "Cinematic"]);
            style.SelectedIndex = draft.Style;
            strength.Value = draft.Strength;
            tone.Value = draft.Tone;
            detail.Value = draft.Detail;
            passes.Value = draft.Passes;
            mix.Value = draft.Mix;
            resolution.Value = draft.Resolution;
            foveation.Items.Add("Off");
            for (var n = 30; n <= 80; n++) foveation.Items.Add(n + "%");
            foveation.SelectedIndex = draft.Foveation == 0 ? 0 : draft.Foveation - 29;
            preset.Items.Add("Custom");
            foreach (var p in NeuralSettings.Presets) preset.Items.Add($"{p.Label} · {p.Resolution}%");
            bool refreshing = false;
            void RefreshPreset()
            {
                foveation.Enabled = resolution.Value < 100;
                refreshing = true;
                preset.SelectedIndex = passes.Value == 1 && foveation.SelectedIndex == 0
                    ? 1 + Array.FindIndex(NeuralSettings.Presets, p => p.Resolution == resolution.Value) : 0;
                refreshing = false;
            }
            preset.SelectedIndexChanged += (_, _) =>
            {
                if (refreshing || preset.SelectedIndex <= 0) return;
                var selected = NeuralSettings.Presets[preset.SelectedIndex - 1];
                passes.Value = 1;
                foveation.SelectedIndex = 0;
                resolution.Value = selected.Resolution;
                RefreshPreset();
            };
            passes.ValueChanged += (_, _) => RefreshPreset();
            resolution.ValueChanged += (_, _) => RefreshPreset();
            foveation.SelectedIndexChanged += (_, _) => RefreshPreset();
            RefreshPreset();
            Field(page, "Processing preset", preset);
            Field(page, "Style", style);
            Field(page, "Strength", strength);
            Field(page, "Local tone", tone);
            Field(page, "Local detail", detail);
            Field(page, "Passes", passes);
            Field(page, "Mix with original", mix);
            Field(page, "Resolution", resolution);
            Field(page, "Foveated centre", foveation);
            page.Controls.Add(Hint("Presets use one pass. Lower resolution reduces GPU work. Below 100%, you can render the centre again at full resolution for more detail."));

            FormClosing += (_, e) => { if (!ok.Enabled && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
            ok.Click += async (_, _) =>
            {
                if (input is not null)
                {
                    if (draft.Folder is null && !ChooseRuntime()) return;
                    var selected = Settings;
                    ok.Enabled = cancel.Enabled = scroll.Enabled = false;
                    ok.Text = "Processing…";
                    try { Output = await Task.Run(() => NeuralRendering.SaveCopy(selected, input)); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                        InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                        MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    finally { ok.Enabled = cancel.Enabled = scroll.Enabled = true; ok.Text = "Save PNG copy"; }
                }
                DialogResult = DialogResult.OK;
            };
        }

        private void ShowRuntime()
        {
            if (draft.Folder is null) live.Checked = false;
            clear.Enabled = live.Enabled = draft.Folder is not null;
            status.Text = draft.Folder is null ? "No runtime selected."
                : $"{(draft.AllowUnverified ? "Unverified runtime approved" : "NVIDIA signature verified at selection")} · {draft.Folder}\nSHA-256  {draft.Sha256}";
        }

        private void SetRuntime(string? folder, string? hash, bool unverified)
        {
            if (hash != draft.Sha256 || folder != draft.Folder) live.Checked = false;
            draft = draft with { Folder = folder, Sha256 = hash, AllowUnverified = unverified };
            ShowRuntime();
        }

        private bool ChooseRuntime()
        {
            using var file = new OpenFileDialog { Title = "Choose your 64-bit DLSS 5 runtime", Filter = "NVIDIA DLSS 5 runtime|nvngx_dlssnr.dll",
                InitialDirectory = draft.Folder ?? "", RestoreDirectory = true };
            if (file.ShowDialog(this) != DialogResult.OK) return false;
            try
            {
                if (!Path.GetFileName(file.FileName).Equals(NeuralRendering.RuntimeFile, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"Choose {NeuralRendering.RuntimeFile}.");
                var folder = Path.GetDirectoryName(file.FileName)!;
                var (hash, warning) = NeuralRendering.Inspect(folder);
                if (warning is not null && MessageBox.Show(this,
                    $"{warning}\n\n{file.FileName}\nSHA-256  {hash}\n\nThis DLL can run code with your Windows account’s permissions. " +
                    "Only proceed if you trust its source. Allow this exact file for DLSS 5?",
                    "Unverified DLSS 5 runtime", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return false;
                SetRuntime(folder, hash, warning is not null);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
    }
}
