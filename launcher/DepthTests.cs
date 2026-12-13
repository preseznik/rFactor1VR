using System.Text.Json;

namespace RFactor1VR;

internal static class DepthTests
{
    internal static void Run(string output, Action<bool, string> check)
    {
        var legacy = JsonSerializer.Deserialize<VideoSettings>("{}")!;
        var env = new Dictionary<string, string>();
        DepthSettings.Apply(legacy, false, env);
        DepthSettings.Apply(new(DesktopDepth: new(true, 0, Haze: true, Density: 0)), false, env);
        check(env.Count == 0 && !legacy.LiveFilters && legacy.VrDepth is null && legacy.DesktopDepth is null,
            "Old settings and zero-strength effects keep the existing renderer");

        var desktop = new DepthSettings(true, 70, 65, 30, 2, Colour: 0x123456);
        var vr = new DepthSettings(Haze: true, Density: 65, Start: 100, HalfDistance: 240, Colour: 0xabcdef);
        var video = new VideoSettings(DesktopDepth: desktop, VrDepth: vr, LiveFilters: true);
        check(JsonSerializer.Deserialize<VideoSettings>(JsonSerializer.Serialize(video)) == video,
            "Desktop and VR effects round-trip independently");
        DepthSettings.Apply(video, false, env);
        check(env["RF1VR_D3D9ON12"] == "1" && env["RF1VR_DEPTH_EFFECTS"] == "1,70,65,30,2,0,70,350,1193046",
            "Desktop applies only ambient occlusion and requests D3D9On12");
        env.Clear();
        DepthSettings.Apply(video, true, env);
        check(env["RF1VR_DEPTH_EFFECTS"] == "1,0,50,40,1,65,100,240,11259375", "VR applies only its haze");
        foreach (var key in new[] { "RF1VR_SHOWROOM_PREVIEW", "RF1VR_STEREO_TEST", "RF1VR_DEPTH_EFFECTS" })
        {
            env.Clear();
            env[key] = "1";
            DepthSettings.Apply(video, true, env);
            check(env.Count == 1 && env[key] == "1", key + " takes priority over the depth settings");
        }
        check(new DepthSettings(true, 500, -1, 999, 4, true, -1, 3000, 0, -3).Normalized() ==
            new DepthSettings(true, 100, 5, 150, 2, true, 0, 2000, 10, 0), "Out-of-range depth settings are bounded");

        var lit = new VideoSettings(DesktopDepth: new(SoftLighting: true), VrDepth: new(DetailedShadows: true));
        check(JsonSerializer.Deserialize<VideoSettings>(JsonSerializer.Serialize(lit)) == lit,
            "Lighting and shadow settings round-trip independently");
        env.Clear();
        DepthSettings.Apply(lit, false, env);
        check(env.Count == 1 && env["RF1VR_SOFT_LIGHTING"] == "1", "Soft lighting works on native desktop D3D9");
        env.Clear();
        DepthSettings.Apply(lit, true, env);
        check(env.Count == 1 && env["RF1VR_DETAILED_SHADOWS"] == "1", "Only VR requests detailed shadows");
        var combined = new VideoSettings(DesktopDepth: desktop with { SoftLighting = true, DetailedShadows = true });
        foreach (var key in new[] { "RF1VR_STEREO_TEST", "RF1VR_SHOWROOM_PREVIEW" })
        {
            env.Clear();
            env[key] = "1";
            DepthSettings.Apply(combined, false, env);
            check(env.Count == 1, "No scene lighting in " + key);
        }
        env.Clear();
        env["RF1VR_SOFT_LIGHTING"] = "0";
        DepthSettings.Apply(combined, false, env);
        check(env["RF1VR_SOFT_LIGHTING"] == "0" && env["RF1VR_DETAILED_SHADOWS"] == "1" &&
            env.ContainsKey("RF1VR_DEPTH_EFFECTS"), "Explicit renderer options take precedence individually");

        var material = new DepthSettings(SoftLighting: true, EnhancedMaterials: true, Asphalt: 30, Paint: 45,
            Reflections: 70, Sunlight: 100, SceneHdr: true);
        var enhanced = new VideoSettings(DesktopDepth: material, VrDepth: material with { Asphalt = 20 });
        check(JsonSerializer.Deserialize<VideoSettings>(JsonSerializer.Serialize(enhanced)) == enhanced,
            "Material controls and the HDR preference round-trip");
        env.Clear();
        DepthSettings.Apply(enhanced, false, env);
        check(env.Count == 2 && env["RF1VR_MATERIALS"] == "30,45,70,100" && env["RF1VR_SCENE_HDR"] == "1",
            "Enhanced materials take priority over soft lighting and allow desktop HDR");
        env.Clear();
        DepthSettings.Apply(enhanced, true, env);
        check(env.Count == 2 && env["RF1VR_MATERIALS"] == "20,45,70,100" && env["RF1VR_SCENE_HDR"] == "1",
            "VR enables scene HDR with its own materials");
        env.Clear();
        DepthSettings.Apply(enhanced with { Samples = 4 }, false, env);
        check(env.Count == 2 && env.ContainsKey("RF1VR_MATERIALS") && env["RF1VR_SCENE_HDR"] == "1" &&
            DepthSettings.Summary(material, material) == "Desktop — materials + HDR      VR — materials + HDR",
            "MSAA preserves HDR and both modes report their own HDR setting");
        env.Clear();
        DepthSettings.Apply(new(DesktopDepth: material with { SceneHdr = false, Emissive = 70, HdrBloom = 45 }), false, env);
        check(env.Count == 1 && env.ContainsKey("RF1VR_MATERIALS"), "HDR controls stay inactive in SDR");
        env.Clear();
        DepthSettings.Apply(new(VrDepth: material with { Emissive = 112 }), true, env);
        check(env["RF1VR_EMISSIVE"] == "100" && (material with { Emissive = -10 }).Normalized().Emissive == 0,
            "Emissive lighting stays within its slider bounds");
        env.Clear();
        DepthSettings.Apply(new(DesktopDepth: material with { Asphalt = -1, Paint = 101, Reflections = -5, Sunlight = 999 }), false, env);
        check(env["RF1VR_MATERIALS"] == "0,100,0,100", "Renderer gets bounded material values");
        var rain = material with { WetRoad = 72, SceneReflections = 81, Headlights = 45, NightLighting = 23, FollowHeadlights = true };
        var roadVideo = new VideoSettings(DesktopDepth: rain, VrDepth: rain with { WetRoad = 34, Headlights = 0, SceneHdr = false });
        check(JsonSerializer.Deserialize<VideoSettings>(JsonSerializer.Serialize(roadVideo)) == roadVideo,
            "Reflection, road and night settings round-trip separately for desktop and VR");
        env.Clear();
        DepthSettings.Apply(roadVideo,false,env);
        check(env["RF1VR_D3D9ON12"] == "1" && env["RF1VR_SCENE_REFLECTIONS"] == "81" && env["RF1VR_WET_ROAD"] == "72" &&
            env["RF1VR_HEADLIGHTS"] == "45" && env["RF1VR_FOLLOW_HEADLIGHTS"] == "1" && env["RF1VR_NIGHT_LIGHTING"] == "23" && !env.ContainsKey("RF1VR_WEATHER"),
            "Original sky supports the driving effects without forcing a weather mode");
        env.Clear();
        env["RF1VR_SCENE_REFLECTIONS"] = "10";
        DepthSettings.Apply(roadVideo,true,env);
        check(env["RF1VR_SCENE_REFLECTIONS"] == "10" && env["RF1VR_WET_ROAD"] == "34" &&
            !env.ContainsKey("RF1VR_HEADLIGHTS") && !env.ContainsKey("RF1VR_FOLLOW_HEADLIGHTS") && !env.ContainsKey("RF1VR_SCENE_HDR"),
            "VR uses its own driving controls and respects explicit reflection overrides");
        env.Clear();
        DepthSettings.Apply(new(DesktopDepth: new(WetRoad: 90, SceneReflections: 100)), false, env);
        check(env.Count == 0, "Inactive material effects leave D3D9 alone");
        DepthSettings.Apply(new(DesktopDepth: new(Headlights: 125, NightLighting: -20)), false, env);
        check(env.Count == 2 && env["RF1VR_HEADLIGHTS"] == "100" && env["RF1VR_D3D9ON12"] == "1" &&
            (rain with { SceneReflections = -1, WetRoad = 200 }).Normalized() == (rain with { SceneReflections = 0, WetRoad = 100 }),
            "Driving light works independently with bounded values");
        foreach (var key in new[] { "RF1VR_STEREO_TEST", "RF1VR_SHOWROOM_PREVIEW" })
        {
            env.Clear();
            env[key] = "1";
            DepthSettings.Apply(roadVideo,false,env);
            check(env.Count == 1, "Driving effects bypass " + key);
        }
        var sky = material with { Weather = 4, Scattering = 65, DetailedShadows = true, ShadowSoftness = 60, HdrBloom = 45, Emissive = 73,
            LayeredSky = true, CloudShadows = 80, SkyReflections = 70, RoadGrain = 55, MetallicPaint = 40 };
        var skyVideo = new VideoSettings(DesktopDepth: sky, VrDepth: sky with { Weather = 2, SkyReflections = 35, Emissive = 21, HdrBloom = 16 });
        check(JsonSerializer.Deserialize<VideoSettings>(JsonSerializer.Serialize(skyVideo)) == skyVideo,
            "Sky, scattering, shadow softness and bloom round-trip per mode");
        env.Clear();
        DepthSettings.Apply(skyVideo, false, env);
        check(env["RF1VR_WEATHER"] == "4" && env["RF1VR_SCATTERING"] == "65" && env["RF1VR_D3D9ON12"] == "1" &&
            env["RF1VR_SHADOW_SOFTNESS"] == "60" && env["RF1VR_HDR_BLOOM"] == "45",
            "Changing weather requests scene depth independently of AO and the selected filter");
        check(env["RF1VR_LAYERED_SKY"] == "1" && env["RF1VR_CLOUD_SHADOWS"] == "80" &&
            env["RF1VR_SKY_REFLECTIONS"] == "70" && env["RF1VR_ROAD_GRAIN"] == "55" && env["RF1VR_METALLIC_PAINT"] == "40",
            "The desktop renderer gets all five sky and surface controls");
        env.Clear();
        DepthSettings.Apply(skyVideo, true, env);
        check(env["RF1VR_WEATHER"] == "2" && env["RF1VR_SKY_REFLECTIONS"] == "35" &&
            env["RF1VR_HDR_BLOOM"] == "16" && env["RF1VR_SCENE_HDR"] == "1" && env["RF1VR_EMISSIVE"] == "21",
            "Stereo uses its own sky, bloom and emissive settings");
        env.Clear();
        env["RF1VR_SKY_REFLECTIONS"] = "12";
        DepthSettings.Apply(new(DesktopDepth: sky with { Weather = 1 }), false, env);
        check(!env.ContainsKey("RF1VR_CLOUD_SHADOWS") && env["RF1VR_SKY_REFLECTIONS"] == "12",
            "Clear skies skip cloud shadows and explicit reflection overrides take priority");
        env.Clear();
        DepthSettings.Apply(new(DesktopDepth: sky with { Weather = 0, MetallicPaint = 999, RoadGrain = -1 }), false, env);
        check(env["RF1VR_METALLIC_PAINT"] == "100" && !env.ContainsKey("RF1VR_ROAD_GRAIN") &&
            !env.ContainsKey("RF1VR_SKY_REFLECTIONS") && !env.ContainsKey("RF1VR_D3D9ON12") && !env.ContainsKey("RF1VR_LAYERED_SKY"),
            "Material finishes work without weather and clamp invalid strengths");
        env.Clear();
        DepthSettings.Apply(new(DesktopDepth: sky with { EnhancedMaterials = false, CloudShadows = 133 }), false, env);
        check(env["RF1VR_CLOUD_SHADOWS"] == "100" && !env.ContainsKey("RF1VR_METALLIC_PAINT") &&
            !env.ContainsKey("RF1VR_SKY_REFLECTIONS") && !env.ContainsKey("RF1VR_ROAD_GRAIN") &&
            (sky with { SkyReflections = -10 }).Normalized().SkyReflections == 0,
            "Moving shadows can run alone and inactive material options are omitted");
        env.Clear();
        DepthSettings.Apply(skyVideo with { Samples = 4 }, false, env);
        check(env["RF1VR_HDR_BLOOM"] == "45" && env["RF1VR_SHADOW_SOFTNESS"] == "60" && env["RF1VR_EMISSIVE"] == "73",
            "MSAA keeps bloom, emissive materials and softened shadows");
        env.Clear();
        DepthSettings.Apply(new(DesktopDepth: new(Weather: 99, Scattering: 45, HdrBloom: 80, ShadowSoftness: 56)), false, env);
        check(env.Count == 0 && (sky with { Weather = -2, Scattering = -1, HdrBloom = -1, ShadowSoftness = 112 }).Normalized()
            == (sky with { Weather = 0, Scattering = 0, HdrBloom = 0, ShadowSoftness = 100 }),
            "Unknown weather is off, strengths are bounded and inactive sliders stay dormant");
        var timed = skyVideo with { DesktopDepth = sky with { VisualTime = 0 }, VrDepth = vr with { Weather = 2, VisualTime = 1439 } };
        var sunset = new DepthSettings(Weather: 9, VisualTime: -2, LayeredSky: true, CloudQuality: 2,
            CloudCoverage: 128, CloudAltitude: 85, CloudWind: 0, CloudDensity: 72);
        env.Clear();
        DepthSettings.Apply(new(VrDepth: sunset), true, env);
        check(env["RF1VR_CLOUDS"] == "128,72,85,0,2" && env["RF1VR_WEATHER"] == "9" &&
            env["RF1VR_PRESET_TIME"] == "1" && !env.ContainsKey("RF1VR_VISUAL_TIME"),
            "VR sends independent cloud controls and leaves sunset calculation to the track");
        check((sunset with {Weather=2,CloudDensity=500,CloudAltitude=0,CloudQuality=-4}).Normalized() is
            {VisualTime:-1,CloudDensity:200,CloudAltitude:50,CloudQuality:0}, "Cloud ranges and preset time validation");
        env.Clear();
        DepthSettings.Apply(timed,false,env);
        check(env["RF1VR_VISUAL_TIME"] == "0", "Midnight is a valid visual time");
        env.Clear();
        DepthSettings.Apply(timed,true,env);
        check(env["RF1VR_VISUAL_TIME"] == "1439", "VR has a separate visual time");
        env.Clear();
        DepthSettings.Apply(new(DesktopDepth: new(VisualTime: 60)),false,env);
        check(env["RF1VR_VISUAL_TIME"] == "60" && env["RF1VR_D3D9ON12"] == "1" && !env.ContainsKey("RF1VR_WEATHER"),
            "A fixed visual time can use the original sky without a weather override");
        foreach (var inactive in new[] { sky, sky with { VisualTime = 1440 }, new DepthSettings() })
        {
            env.Clear();
            DepthSettings.Apply(new(DesktopDepth: inactive),false,env);
            check(!env.ContainsKey("RF1VR_VISUAL_TIME"), "Automatic and invalid times follow the race");
        }
        TestGraphicsProfiles(timed,output,check);
        using var desktopEditor = new MainForm.DepthEditor(false, sky)
        {
            ShowInactive = true, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000)
        };
        desktopEditor.Show();
        Application.DoEvents();
        T Desktop<T>(string name) where T : Control => (T)desktopEditor.Controls.Find(name, true).Single();
        check(desktopEditor.Settings == sky && Desktop<CheckBox>("SceneHdr").Enabled &&
            Desktop<ValueSlider>("HdrBloom").Enabled && Desktop<ValueSlider>("Scattering").Enabled &&
            Desktop<ValueSlider>("ShadowSoftness").Enabled && !Desktop<CheckBox>("SoftLighting").Enabled,
            "Desktop editor restores all scene effects");
        using (var screenshot = new Bitmap(desktopEditor.Width, desktopEditor.Height))
        {
            desktopEditor.DrawToBitmap(screenshot, new Rectangle(Point.Empty, desktopEditor.Size));
            screenshot.Save(Path.Combine(output, "materials.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        var time = Desktop<ValueSlider>("VisualTime");
        var follow = Desktop<CheckBox>("FollowRaceTime");
        check(time.Enabled && follow.Checked, "Visual time follows the race by default");
        time.Track.Value = 1439;
        check(!follow.Checked && desktopEditor.Settings.VisualTime == 1439 && Desktop<Label>("VisualTimeValue").Text == "23:59",
            "Moving the time slider displays hours and minutes and overrides the race");
        time.Track.Value = 0;
        check(desktopEditor.Settings.VisualTime == 0, "The slider reaches midnight");
        follow.Checked = true;
        check(desktopEditor.Settings.VisualTime == -1, "Follow race time removes the fixed time");
        Desktop<ComboBox>("VisualWeather").SelectedIndex = 1;
        check(Desktop<CheckBox>("LayeredSky").Enabled && !Desktop<ValueSlider>("CloudShadows").Enabled &&
            Desktop<ValueSlider>("SkyReflections").Enabled && Desktop<ValueSlider>("CloudShadows").Value == 80,
            "Clear leaves the shadow value saved and allows live sky reflections");
        Desktop<ComboBox>("VisualWeather").SelectedIndex = 0;
        check(Desktop<ValueSlider>("WetRoad").Enabled && Desktop<ValueSlider>("SceneReflections").Enabled,
            "Scene reflections and wet roads work with the original sky");
        Desktop<CheckBox>("DetailedShadows").Checked = false;
        check(time.Enabled && follow.Enabled && !Desktop<ValueSlider>("Scattering").Enabled && !Desktop<ValueSlider>("ShadowSoftness").Enabled &&
            !Desktop<CheckBox>("LayeredSky").Enabled && !Desktop<ValueSlider>("SkyReflections").Enabled &&
            Desktop<ValueSlider>("RoadGrain").Enabled && Desktop<ValueSlider>("MetallicPaint").Enabled,
            "Weather and shadow controls follow their parent settings");
        Desktop<ValueSlider>("Paint").Value = 80;
        Desktop<CheckBox>("EnhancedMaterials").Checked = false;
        check(!Desktop<ValueSlider>("WetRoad").Enabled && !Desktop<ValueSlider>("SceneReflections").Enabled &&
            Desktop<ValueSlider>("Headlights").Enabled && Desktop<ValueSlider>("NightLighting").Enabled,
            "Only the two material controls depend on enhanced materials");
        env.Clear();
        DepthSettings.Apply(new(DesktopDepth: desktopEditor.Settings), false, env);
        check(desktopEditor.Settings == (sky with { Paint = 80, EnhancedMaterials = false, Weather = 0, DetailedShadows = false }) &&
            !Desktop<ValueSlider>("HdrBloom").Enabled && !Desktop<ValueSlider>("Emissive").Enabled &&
            !Desktop<CheckBox>("SceneHdr").Enabled && !Desktop<ValueSlider>("Paint").Enabled &&
            env.Count == 1 && env["RF1VR_SOFT_LIGHTING"] == "1", "Turning materials off restores soft lighting and retains slider values");
        desktopEditor.Close();

        using var editor = new MainForm.DepthEditor(true, vr)
        {
            ShowInactive = true, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000)
        };
        editor.Show();
        Application.DoEvents();
        T Find<T>(string name) where T : Control => (T)editor.Controls.Find(name, true).Single();
        var radius = Find<ValueSlider>("DepthRadius");
        check(editor.Settings == vr && !radius.Enabled && Find<Button>("HazeColour").Enabled,
            "The depth editor opens with only the requested effects active");
        Find<CheckBox>("DepthOcclusion").Checked = true;
        radius.Value = 40;
        check(radius.Enabled && editor.Settings == (vr with { Occlusion = true, RadiusCm = 40 }),
            "Changing AO leaves the haze and its colour alone");
        Find<CheckBox>("SoftLighting").Checked = true;
        Find<CheckBox>("DetailedShadows").Checked = true;
        check(editor.Settings == (vr with { Occlusion = true, RadiusCm = 40, SoftLighting = true, DetailedShadows = true }),
            "Lighting options retain the chosen AO and haze values");
        using var bitmap = new Bitmap(editor.Width, editor.Height);
        editor.DrawToBitmap(bitmap, new Rectangle(Point.Empty, editor.Size));
        bitmap.Save(Path.Combine(output, "depth.png"), System.Drawing.Imaging.ImageFormat.Png);
        Find<CheckBox>("DepthHaze").Checked = false;
        Find<ComboBox>("VisualWeather").SelectedIndex = 9;
        check(editor.Settings is { Weather:9, VisualTime:-2, LayeredSky:true }, "Sunset uses the descending sun by default");
        Find<ValueSlider>("VisualTime").Value = 805;
        check(editor.Settings.VisualTime == 805, "Manual visual time overrides the preset");
        Find<CheckBox>("EnhancedMaterials").Checked = true;
        Find<ComboBox>("VisualWeather").SelectedIndex = 3;
        Find<CheckBox>("LayeredSky").Checked = true;
        Find<ValueSlider>("CloudShadows").Value = 48;
        Find<ValueSlider>("SkyReflections").Value = 64;
        Find<ValueSlider>("RoadGrain").Value = 59;
        Find<ValueSlider>("MetallicPaint").Value = 73;
        Find<ValueSlider>("WetRoad").Value = 52;
        Find<ValueSlider>("SceneReflections").Value = 70;
        Find<ValueSlider>("Headlights").Value = 60;
        Find<ValueSlider>("NightLighting").Value = 32;
        Find<CheckBox>("FollowHeadlights").Checked = true;
        check(editor.Settings is { WetRoad: 52, SceneReflections: 70, Headlights: 60, NightLighting: 32, FollowHeadlights: true },
            "VR driving effects retain their slider values");
        check(editor.Settings is { LayeredSky: true, CloudShadows: 48, SkyReflections: 64, RoadGrain: 59, MetallicPaint: 73 },
            "VR editor saves weather and material changes independently");
        check(Find<ValueSlider>("Asphalt").Enabled && Find<ValueSlider>("Scattering").Enabled &&
            Find<CheckBox>("SceneHdr").Enabled && !Find<ValueSlider>("HdrBloom").Enabled && !Find<ValueSlider>("Emissive").Enabled,
            "VR keeps bloom and emissive lighting off until HDR is checked");
        Find<CheckBox>("SceneHdr").Checked = true;
        Find<ValueSlider>("Emissive").Value = 82;
        check(Find<ValueSlider>("HdrBloom").Enabled && Find<ValueSlider>("Emissive").Enabled &&
            editor.Settings is { SceneHdr: true, Emissive: 82 }, "VR saves its own HDR settings");
        check(!Find<ValueSlider>("HazeStart").Enabled && editor.Settings.Density == 65,
            "Disabling haze retains the chosen amount");
        Find<Button>("ResetDepth").PerformClick();
        check(editor.Settings == new DepthSettings(), "Reset turns all scene effects off");
    }

    private static void TestGraphicsProfiles(VideoSettings timed, string output, Action<bool, string> check)
    {
        var look = Filters.Import(Filters.Load("natural") with { Twilight = 27 });
        var source = timed with { Width = 1920, Height = 1080, Samples = 4, DesktopFilter = look.Id, VrFilter = "vivid",
            LiveFilters = true, Neural = new("source-runtime","source-hash",true,true,Strength: 87) };
        var settings = new Choices(Apps: true, AppsEdge: 2, VrResolutionPercent: 115, CockpitNearCm: 3, Mirrors: 2);
        using var dialog = new MainForm.GraphicsProfiles(source,settings)
        {
            ShowInactive = true, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000)
        };
        dialog.Show();
        dialog.SaveProfile("Night race");
        Application.DoEvents();
        using (var shot = new Bitmap(dialog.Width, dialog.Height))
        {
            dialog.DrawToBitmap(shot, new Rectangle(Point.Empty, dialog.Size));
            shot.Save(Path.Combine(output, "graphics-profiles.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        ((Button)dialog.Controls.Find("LoadGraphicsProfile",true).Single()).PerformClick();
        var saved = dialog.Selected;
        check(dialog.DialogResult == DialogResult.OK && dialog.Restored == source &&
            saved is { EyeScale: 115, NearCm: 3, Mirrors: 2, Apps: true, AppsEdge: 2 } &&
            saved.Video.Neural is { Folder: null, Sha256: null, AllowUnverified: false },
            "The graphics profile dialog restores both modes, VR and Apps without storing DLL approval");
        dialog.Close();
        var current = new VideoSettings(Neural: new("local","local-hash"), Language: "LOCAL.DIC");
        var restored = saved.Restore(current);
        check(restored.Neural is { Folder: "local", Sha256: "local-hash", AllowUnverified: false, Strength: 87, Live: true }
            && restored.Language == current.Language, "Loading keeps local DLSS trust and language");
        bool blocked = false;
        try { saved.Restore(new()); } catch (IOException) { blocked = true; }
        check(blocked, "A live profile needs a configured local runtime");
        Filters.Save(look with { Twilight = 35 });
        var recovered = saved.Restore(current);
        check(recovered.DesktopFilter != look.Id && Filters.Load(look.Id).Twilight == 35 &&
            Filters.Load(recovered.DesktopFilter).Twilight == 27 && saved.Restore(current) == recovered,
            "An edited custom filter is recovered once without overwriting newer edits");
        Filters.Delete(look.Id);
        Filters.Delete(recovered.DesktopFilter);
        var fresh = saved.Restore(current);
        check(Filters.Load(fresh.DesktopFilter).Twilight == 27, "Deleted custom filters are recoverable");
        Filters.Delete(fresh.DesktopFilter);
        GraphicsProfile.Capture("NIGHT RACE",timed,settings).Save();
        var bad = Path.Combine(LauncherSettings.DataDirectory,"graphics-profiles","bad.json");
        File.WriteAllText(bad,"{");
        var library = GraphicsProfile.Library(out int skipped);
        check(skipped == 1 && library.Single().Video == timed, "Updating ignores case and malformed profiles are skipped");
        File.Delete(bad);
        saved.Delete();
        check(!GraphicsProfile.Exists(saved.Name), "Deleting removes only the selected graphics profile");
    }

    internal static void CheckProfileUi(string game, Func<Choices> read, Action<GraphicsProfile, VideoSettings> apply,
        Action<bool, string> check)
    {
        var original = read();
        var video = original.For(game).Video!;
        var profile = GraphicsProfile.Capture("Morning", video with { DesktopDepth = new(Weather: 2, VisualTime: 375),
            VrDepth = new(EnhancedMaterials: true, Paint: 55), VrFilter = "original" },
            original with { Apps = true, AppsEdge = 3, VrResolutionPercent = 90, Mirrors = 3, CockpitNearCm = 4 });
        apply(profile,profile.Restore(video));
        var loaded = read();
        check(loaded is { Apps: true, AppsEdge: 3, VrResolutionPercent: 90, Mirrors: 3, CockpitNearCm: 4 } &&
            loaded.For(game).Video == profile.Video && loaded.Start == original.Start,
            "Loading graphics updates the Video, VR and Apps controls independently of the drive setup");
        apply(GraphicsProfile.Capture("Before",video,original),video);
    }
}
