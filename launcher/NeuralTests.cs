using System.Text.Json;

namespace RFactor1VR;

internal static class NeuralTests
{
    internal static void Run(string output, Action<bool, string> check)
    {
        static bool Refused(Action action)
        {
            try { action(); return false; }
            catch (Exception error) when (error is IOException or ArgumentException) { return true; }
        }

        var disabled = JsonSerializer.Deserialize<VideoSettings>("{}")!;
        var env = new Dictionary<string, string>();
        NeuralRendering.Apply(disabled.Neural, false, env);
        NeuralRendering.Apply(new(), false, env);
        check(env.Count == 0 && disabled.Neural is null, "Legacy settings and defaults keep ordinary desktop D3D9");
        check(!JsonSerializer.Deserialize<NeuralSettings>("{\"Live\":true}")!.Pipelined &&
            Refused(() => NeuralRendering.Apply(null, false, new() { ["RF1VR_NEURAL_PIPELINED"] = "1" })),
            "Legacy live sessions match frames and --env cannot opt into pipelining");
        var live = new NeuralSettings(Live: true);
        NeuralRendering.Apply(live, true, env);
        env["RF1VR_SHOWROOM_PREVIEW"] = "1";
        NeuralRendering.Apply(live, false, env);
        var video = disabled with { Neural = live };
        check(env.Count == 1 && video.ForSession(true, false).Neural is null && video.ForSession(false, true).Neural is null,
            "VR and showroom bypass DLSS 5 without touching a runtime");
        check(Refused(() => NeuralRendering.Apply(null, false, new() { ["RF1VR_neural_helper"] = "other.exe" })) &&
            Refused(() => NeuralRendering.Apply(null, true, new() { ["RF1VR_NEURAL_TRANSPORT"] = "1" })),
            "A manual renderer override cannot supply an executable or enable transport in VR");
        check(live.Parameters() == "1,100,100,100,1,100,100,0" &&
            new NeuralSettings(Style: 4, Strength: 234, Tone: -1, Detail: 202, Passes: 4, Mix: 110, Resolution: 0, Foveation: 1)
                .Parameters() == "2,200,0,200,3,100,50,30", "DLSS 5 helper arguments use bounded whole percentages in protocol order");
        var folder = Directory.CreateDirectory(Path.Combine(output, "data", "neural fixture")).FullName;
        var runtime = Path.Combine(folder, NeuralRendering.RuntimeFile);
        var helper = Path.Combine(folder, NeuralRendering.HelperFile);
        var shim = Path.Combine(folder, NeuralRendering.ShimFile);
        var previous = LauncherSettings.Load();
        try
        {
            // Static inspection only. A Windows DLL has the right machine type and the wrong publisher.
            File.WriteAllText(runtime, "not a DLL");
            check(Refused(() => NeuralRendering.Inspect(folder)), "A text file cannot become a neural runtime by being renamed");
            File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), runtime, true);
            var (hash, warning) = NeuralRendering.Inspect(folder);
            live = live with { Folder = folder, Sha256 = hash };
            env.Clear();
            File.WriteAllBytes(helper, []);
            File.WriteAllBytes(shim, []);
            check(warning is not null && hash == SafeFiles.Sha256(runtime) && Refused(() => NeuralRendering.Apply(live, false, env, folder)),
                "An unverified or foreign publisher needs explicit approval even if the hash matches");
            live = live with { AllowUnverified = true };
            check(Refused(() => NeuralRendering.Apply(live with { Sha256 = new string('0', 64) }, false, env, folder)) && env.Count == 0,
                "A changed SHA-256 cannot reuse earlier consent or partially enable rendering");
            NeuralRendering.Apply(live, false, env, folder);
            check(env.Count == 5 && env["RF1VR_NEURAL_HELPER"] == helper && env["RF1VR_NEURAL_SHA256"] == hash &&
                env["RF1VR_NEURAL_RUNTIME"] == folder && env["RF1VR_NEURAL"] == live.Parameters() && env["RF1VR_D3D9ON12"] == "1",
                "Live desktop passes the pinned runtime, settings, renderer helper and D3D9On12");
            var request = new SessionRequest(folder, "Tester", false, [], ProxyEnvironment: env, Video: new(Neural: live));
            check(NeuralRendering.Problem(request, folder) is not null, "A session request cannot approve its own runtime");
            LauncherSettings.Save(previous.With(new InstallChoice(folder, Video: request.Video)));
            check(LauncherSettings.Load().For(folder).Video?.Neural == live && NeuralRendering.Problem(request, folder) is null &&
                NeuralRendering.Problem(request with { Vr = true }, folder) is not null, "Per-install runtime approval applies to desktop only");
            var overlap = live with { Pipelined = true };
            env.Clear();
            NeuralRendering.Apply(overlap, false, env, folder);
            check(env["RF1VR_NEURAL_PIPELINED"] == "1" && env["RF1VR_NEURAL"] == live.Parameters() &&
                NeuralRendering.Problem(request, folder) is not null, "Pipelining is opt-in and does not change the still image protocol");
            LauncherSettings.Save(previous.With(new InstallChoice(folder, Video: new(Neural: overlap))));
            check(NeuralRendering.Problem(request, folder) is null, "The saved pipelining choice reaches only approved live desktop sessions");
            env["RF1VR_NEURAL_HELPER"] = "other.exe";
            check(NeuralRendering.Problem(request, folder) is not null, "The supervisor refuses a substituted helper");
            env.Clear();
            env["RF1VR_NEURAL_TRANSPORT"] = "1";
            NeuralRendering.Apply(live, false, env, folder);
            check(env.Count == 3 && env["RF1VR_NEURAL_HELPER"] == helper && env["RF1VR_D3D9ON12"] == "1" &&
                NeuralRendering.Problem(request, folder) is null, "The transport diagnostic does not load a runtime, even with live enabled");
            env.Clear();
            env["RF1VR_NEURAL_TRANSPORT"] = "2";
            NeuralRendering.Apply(overlap, false, env, folder);
            check(env.Count == 3 && NeuralRendering.Problem(request, folder) is null &&
                !env.ContainsKey("RF1VR_NEURAL_RUNTIME"), "The pipelined transport diagnostic never loads the selected runtime");

            var input = Path.Combine(folder, "Ž test.jpg");
            File.WriteAllText(input, "source");
            File.WriteAllText(Path.Combine(folder, "Ž test - DLSS 5.png"), "previous");
            var (start, copy, log) = NeuralRendering.StillPlan(live with { Live = false }, input, folder);
            check(!start.UseShellExecute && start.FileName == helper && !File.Exists(copy) && copy.EndsWith("Ž test - DLSS 5 (2).png") &&
                start.ArgumentList.SequenceEqual(["--still", folder, input, copy, live.Parameters(), log, hash]) &&
                File.ReadAllText(input) == "source", "A still uses separate arguments and a new PNG without overwriting either file");
            SafeFiles.WriteAtomically(log, "DLSS 5\r\nStill failed: unsupported GPU\r\n");
            check(NeuralRendering.Diagnostic(log) == "Still failed: unsupported GPU", "A still failure names the helper's last diagnostic");
            var sessionLog = Path.Combine(folder, "neural-helper.log");
            SafeFiles.WriteAtomically(sessionLog, "neural failed: CreateFeature (NGX 0xBAD00001)\n");
            check(NeuralRendering.SessionWarning(folder).Contains("0xBAD00001"), "Live inference errors reach the session summary");
            SafeFiles.WriteAtomically(sessionLog, "neural ready\nneural frame ms=8\n");
            check(NeuralRendering.SessionWarning(folder) == "", "Successful neural sessions leave the end message alone");
            SafeFiles.WriteAtomically(Path.Combine(folder, "proxy.log"), "neural: pipeline deadline missed, switching to matching frames\n");
            check(NeuralRendering.SessionWarning(folder).Contains("matching frames"), "Pipeline fallback is visible in the session summary");

            using var editor = new MainForm.NeuralEditor(live)
            {
                ShowInactive = true, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000)
            };
            editor.Show();
            Application.DoEvents();
            check(editor.Settings == live, "The shared DLSS 5 editor preserves all existing controls and consent");
            using var image = new Bitmap(editor.Width, editor.Height);
            editor.DrawToBitmap(image, new Rectangle(Point.Empty, editor.Size));
            image.Save(Path.Combine(output, "neural.png"));
            var centre = editor.Controls.Find("NeuralFoveation", true).Single();
            var preset = (ComboBox)editor.Controls.Find("NeuralPreset", true).Single();
            var pipeline = (CheckBox)editor.Controls.Find("NeuralPipelined", true).Single();
            pipeline.Checked = true;
            check(preset.SelectedIndex == 4 && editor.Settings == overlap, "Native processing and pipeline choice are independent");
            var full = !centre.Enabled;
            ((ValueSlider)editor.Controls.Find("NeuralResolution", true).Single()).Value = 80;
            check(full && centre.Enabled && editor.Settings.Resolution == 80 && preset.SelectedIndex == 0,
                "A full-resolution centre is available only at reduced resolution and manual values use Custom");
            ((ComboBox)centre).SelectedIndex = 11;
            ((ValueSlider)editor.Controls.Find("NeuralPasses", true).Single()).Value = 2;
            foreach (var (index, scale) in new[] { (1, 50), (2, 67), (3, 85), (4, 100) })
            {
                preset.SelectedIndex = index;
                check(editor.Settings == (overlap with { Resolution = scale }) && preset.SelectedIndex == index,
                    $"The {scale}% preset restores one pass and keeps look, trust and timing settings");
            }
            ((Button)editor.Controls.Find("RemoveNeuralRuntime", true).Single()).PerformClick();
            check(!pipeline.Enabled && editor.Settings is { Live: false, Folder: null, Sha256: null, AllowUnverified: false },
                "Removing the runtime turns off live rendering and clears trust");
        }
        finally
        {
            LauncherSettings.Save(previous);
            File.Delete(runtime);
            File.Delete(helper);
            File.Delete(shim);
        }
    }
}
