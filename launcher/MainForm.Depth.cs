namespace RFactor1VR;

internal sealed partial class MainForm
{
    internal sealed class DepthEditor : LauncherForm
    {
        private readonly CheckBox lighting = Check("SoftLighting", "Soft diffuse lighting · Experimental");
        private readonly CheckBox materials = Check("EnhancedMaterials", "Enhanced materials · Experimental");
        private readonly CheckBox hdr = Check("SceneHdr", "Scene-linear HDR · Experimental");
        private readonly ComboBox weather = Combo("VisualWeather");
        private readonly CheckBox presetTime = Check("PresetTime", "Use preset time for this track");
        private readonly ValueSlider cloudCoverage = new("CloudCoverage", "Coverage", 0, 200, suffix: "%");
        private readonly ValueSlider cloudDensity = new("CloudDensity", "Density", 0, 200, suffix: "%");
        private readonly ValueSlider cloudAltitude = new("CloudAltitude", "Altitude", 50, 200, suffix: "%");
        private readonly ValueSlider cloudWind = new("CloudWind", "Wind speed", 0, 200, suffix: "%");
        private readonly ComboBox cloudQuality = Combo("CloudQuality");
        private readonly CheckBox layered = Check("LayeredSky", "Layered sky");
        private readonly ValueSlider cloudShadows = new("CloudShadows", "Cloud shadows", 0, 100, suffix: "%");
        private readonly ValueSlider skyReflections = new("SkyReflections", "Live sky reflections", 0, 100, suffix: "%");
        private readonly ValueSlider grain = new("RoadGrain", "Road grain", 0, 100, suffix: "%");
        private readonly ValueSlider metallic = new("MetallicPaint", "Metallic paint", 0, 100, suffix: "%");
        private readonly ValueSlider sceneReflections = new("SceneReflections", "Scene reflections", 0, 100, suffix: "%");
        private readonly ValueSlider wetRoad = new("WetRoad", "Wet road", 0, 100, suffix: "%");
        private readonly ValueSlider headlights = new("Headlights", "Driving beams", 0, 100, suffix: "%");
        private readonly CheckBox followLights = Check("FollowHeadlights", "Follow the car’s headlight switch");
        private readonly ValueSlider nightLighting = new("NightLighting", "Night lighting", 0, 100, suffix: "%");
        private readonly ValueSlider scattering = new("Scattering", "Atmospheric scattering", 0, 100, suffix: "%");
        private readonly ValueSlider softness = new("ShadowSoftness", "Shadow softness", 0, 100, suffix: "%");
        private readonly ValueSlider emissive = new("Emissive", "Emissive materials", 0, 100, suffix: "%");
        private readonly ValueSlider bloom = new("HdrBloom", "HDR bloom", 0, 100, suffix: "%");
        private readonly ValueSlider asphalt = new("Asphalt", "Asphalt detail", 0, 100, suffix: "%");
        private readonly ValueSlider paint = new("Paint", "Paint clear coat", 0, 100, suffix: "%");
        private readonly ValueSlider reflections = new("Reflections", "Reflections", 0, 100, suffix: "%");
        private readonly ValueSlider sunlight = new("Sunlight", "Sunlight", 0, 100, suffix: "%");
        private readonly CheckBox shadows = Check("DetailedShadows", "2× dynamic shadows · Experimental");
        private readonly CheckBox occlusion = Check("DepthOcclusion", "Ambient occlusion");
        private readonly CheckBox haze = Check("DepthHaze", "Atmospheric haze");
        private readonly ValueSlider strength = new("DepthStrength","Strength",0,100,suffix:"%");
        private readonly ValueSlider radius = new("DepthRadius","Radius",5,200,suffix:" cm");
        private readonly ValueSlider range = new("DepthRange","Fade out",2,150,suffix:" m");
        private readonly CheckBox followTime = Check("FollowRaceTime", "Follow race time");
        private readonly ValueSlider visualTime = new("VisualTime","Visual time of day",0,1439,tickEvery: 180,format: RaceSettings.TimeOfDay);
        private readonly ComboBox quality = Combo("DepthQuality");
        private readonly ValueSlider density = new("HazeDensity","Amount",0,100,suffix:"%");
        private readonly ValueSlider start = new("HazeStart","Starts at",0,2000,suffix:" m");
        private readonly ValueSlider halfDistance = new("HazeHalf","Half strength after",10,3000,suffix:" m");
        private readonly Button tint = Button("Colour…","HazeColour");
        private int colour;
        internal DepthSettings Settings => new(occlusion.Checked,strength.Value,radius.Value,range.Value,
            quality.SelectedIndex,haze.Checked,density.Value,start.Value,halfDistance.Value,colour,
            lighting.Checked,shadows.Checked,materials.Checked,asphalt.Value,paint.Value,reflections.Value,
            sunlight.Value,hdr.Checked,weather.SelectedIndex,scattering.Value,softness.Value,bloom.Value,
            layered.Checked,cloudShadows.Value,skyReflections.Value,grain.Value,metallic.Value,
            sceneReflections.Value,wetRoad.Value,headlights.Value,nightLighting.Value,followLights.Checked,emissive.Value,
            presetTime.Checked ? DepthSettings.PresetTime : followTime.Checked ? -1 : visualTime.Value,
            cloudCoverage.Value, cloudDensity.Value, cloudAltitude.Value, cloudWind.Value, cloudQuality.SelectedIndex);

        internal DepthEditor(bool vr, DepthSettings? settings)
        {
            Text = "Materials, lighting and shadows · " + (vr ? "VR" : "Desktop");
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.Dpi;
            ShowInTaskbar = false;
            Font = new Font("Segoe UI", 10);
            var area = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(Math.Min(area.Width,480),Math.Min(area.Height,380));
            ClientSize = new Size(Math.Min(LauncherAppearance.Px(this,715),area.Width-32),
                Math.Min(LauncherAppearance.Px(this,655),area.Height-70));
            Padding = new Padding(16);
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            var page = new VerticalStack { Padding = new Padding(0,0,8,0) };
            scroll.Controls.Add(page);
            var reset = Button("Reset defaults","ResetDepth");
            var ok = Button("Apply","ApplyDepth");
            var cancel = Button("Cancel","CancelDepth");
            ok.DialogResult = DialogResult.OK;
            cancel.DialogResult = DialogResult.Cancel;
            CancelButton = cancel;
            var actions = Row(reset,ok,cancel);
            actions.Dock = DockStyle.Bottom;
            actions.Padding = new Padding(0,8,0,0);
            Controls.Add(scroll);
            Controls.Add(actions);

            weather.Items.AddRange(DepthSettings.WeatherNames);
            Field(page,"Sky and weather",weather);
            page.Controls.Add(Row(followTime,presetTime));
            presetTime.CheckedChanged += (_, _) => { if (presetTime.Checked) followTime.Checked = false; };
            followTime.CheckedChanged += (_, _) => { if (followTime.Checked) presetTime.Checked = false; };
            Field(page,"Visual time of day",visualTime);
            visualTime.ValueChanged += (_, _) => presetTime.Checked = followTime.Checked = false;
            page.Controls.Add(Hint("Drag to set the visual time with any sky, including Original. Race timing, headlight rules and grip stay unchanged."));
            Field(page,"Atmospheric scattering",scattering);
            page.Controls.Add(layered);
            Field(page,"Cloud shadows",cloudShadows);
            cloudQuality.Items.AddRange(["Low", "Balanced", "High"]);
            Field(page,"Cloud quality",cloudQuality);
            Field(page,"Coverage",cloudCoverage);
            Field(page,"Density",cloudDensity);
            Field(page,"Altitude",cloudAltitude);
            Field(page,"Wind speed",cloudWind);
            page.Controls.Add(Hint("100% uses the preset value. Layered sky adds middle and high clouds. Sky changes leave race time and grip unchanged."));
            page.Controls.Add(materials);
            page.Controls.Add(Hint("Adjusts supported roads, paint and lighting before filters. Turn this off to use soft diffuse lighting."));
            Field(page,"Asphalt detail",asphalt);
            Field(page,"Road grain",grain);
            Field(page,"Wet road",wetRoad);
            page.Controls.Add(Hint("Darkens supported asphalt and reflects visible scenery. This visual effect leaves grip and race weather unchanged."));
            Field(page,"Paint clear coat",paint);
            Field(page,"Metallic paint",metallic);
            Field(page,"Reflections",reflections);
            Field(page,"Live sky reflections",skyReflections);
            Field(page,"Scene reflections",sceneReflections);
            page.Controls.Add(Hint("Choose a sky for sun and cloud reflections. Scene reflections use the current view and, when available, the rear mirror. Both can reduce frame rate."));
            Field(page,"Sunlight",sunlight);
            page.Controls.Add(hdr);
            Field(page,"Emissive materials",emissive);
            Field(page,"HDR bloom",bloom);
            page.Controls.Add(Hint("Preserves bright highlights until the world is mapped to SDR. Emissive materials boost supported lights. Bloom spreads bright light. HDR uses extra GPU memory, especially in VR or with MSAA."));
            Field(page,"Driving beams",headlights);
            page.Controls.Add(followLights);
            Field(page,"Night lighting",nightLighting);
            page.Controls.Add(Hint("With the switch linked, beams follow the car’s lights even in daylight. Leave it off for automatic dusk lighting on cars without headlights. Night lighting follows the sun."));
            page.Controls.Add(lighting);
            page.Controls.Add(shadows);
            Field(page,"Shadow softness",softness);
            page.Controls.Add(Hint("Smooths the edges of supported vehicle shadows. Set to 0% for sharp edges. Requires in-game shadows."));
            page.Controls.Add(Hint(vr ? "Ambient occlusion and haze use each eye’s scene depth."
                : "Ambient occlusion and haze use D3D9On12 for desktop driving."));
            page.Controls.Add(occlusion);
            page.Controls.Add(Hint("Adds contact shading around nearby surfaces. Radius controls its reach."));
            quality.Items.AddRange(["Low · 8 samples","Medium · 12 samples","High · 16 samples"]);
            Field(page,"Quality",quality);
            Field(page,"Strength",strength);
            Field(page,"Radius",radius);
            Field(page,"Fade out",range);
            page.Controls.Add(haze);
            page.Controls.Add(Hint("Distant scenery fades towards the chosen colour. Sky pixels are excluded."));
            Field(page,"Amount",density);
            Field(page,"Starts at",start);
            Field(page,"Half strength after",halfDistance);
            page.Controls.Add(Row(tint));
            tint.Click += (_, _) =>
            {
                using var dialog = new ColorDialog { FullOpen = true, Color = Color.FromArgb(colour | unchecked((int)0xff000000)) };
                if (dialog.ShowDialog(this) == DialogResult.OK) SetColour(dialog.Color.ToArgb() & 0xffffff);
            };
            materials.CheckedChanged += (_, _) => EnableFields();
            hdr.CheckedChanged += (_, _) => EnableFields();
            shadows.CheckedChanged += (_, _) => EnableFields();
            weather.SelectedIndexChanged += (_, _) =>
            {
                if (presetTime.Checked) followTime.Checked = true;
                presetTime.Checked = DepthSettings.TimedSky(weather.SelectedIndex);
                if (weather.SelectedIndex is 2 or >= 5) layered.Checked = true;
                EnableFields();
            };
            occlusion.CheckedChanged += (_, _) => EnableFields();
            haze.CheckedChanged += (_, _) => EnableFields();
            reset.Click += (_, _) => Fill(new());
            Fill((settings ?? new()).Normalized());
        }

        private void Fill(DepthSettings settings)
        {
            lighting.Checked = settings.SoftLighting;
            materials.Checked = settings.EnhancedMaterials;
            asphalt.Value = settings.Asphalt;
            paint.Value = settings.Paint;
            reflections.Value = settings.Reflections;
            grain.Value = settings.RoadGrain;
            metallic.Value = settings.MetallicPaint;
            sceneReflections.Value = settings.SceneReflections;
            wetRoad.Value = settings.WetRoad;
            headlights.Value = settings.Headlights;
            followLights.Checked = settings.FollowHeadlights;
            nightLighting.Value = settings.NightLighting;
            cloudShadows.Value = settings.CloudShadows;
            skyReflections.Value = settings.SkyReflections;
            sunlight.Value = settings.Sunlight;
            hdr.Checked = settings.SceneHdr;
            bloom.Value = settings.HdrBloom;
            emissive.Value = settings.Emissive;
            weather.SelectedIndex = settings.Weather;
            visualTime.Value = settings.VisualTime < 0 ? 720 : settings.VisualTime;
            followTime.Checked = settings.VisualTime == -1;
            presetTime.Checked = settings.VisualTime == DepthSettings.PresetTime;
            layered.Checked = settings.LayeredSky;
            cloudCoverage.Value = settings.CloudCoverage;
            cloudDensity.Value = settings.CloudDensity;
            cloudAltitude.Value = settings.CloudAltitude;
            cloudWind.Value = settings.CloudWind;
            cloudQuality.SelectedIndex = settings.CloudQuality;
            scattering.Value = settings.Scattering;
            softness.Value = settings.ShadowSoftness;
            shadows.Checked = settings.DetailedShadows;
            occlusion.Checked = settings.Occlusion;
            strength.Value = settings.Strength;
            radius.Value = settings.RadiusCm;
            range.Value = settings.Range;
            quality.SelectedIndex = settings.Quality;
            haze.Checked = settings.Haze;
            density.Value = settings.Density;
            start.Value = settings.Start;
            halfDistance.Value = settings.HalfDistance;
            SetColour(settings.Colour);
            EnableFields();
        }
        private void SetColour(int rgb)
        {
            colour = rgb;
            tint.Text = $"Haze colour   #{colour:X6}…";
        }
        private void EnableFields()
        {
            lighting.Enabled = !materials.Checked;
            scattering.Enabled = layered.Enabled = weather.SelectedIndex > 0;
            presetTime.Visible = DepthSettings.TimedSky(weather.SelectedIndex);
            cloudQuality.Enabled = cloudCoverage.Enabled = cloudDensity.Enabled = cloudAltitude.Enabled =
                cloudWind.Enabled = cloudShadows.Enabled = weather.SelectedIndex > 1;
            skyReflections.Enabled = materials.Checked && weather.SelectedIndex > 0;
            sceneReflections.Enabled = wetRoad.Enabled = grain.Enabled = metallic.Enabled = materials.Checked;
            softness.Enabled = shadows.Checked;
            emissive.Enabled = bloom.Enabled = materials.Checked && hdr.Checked;
            asphalt.Enabled = paint.Enabled = reflections.Enabled = sunlight.Enabled = hdr.Enabled = materials.Checked;
            strength.Enabled = radius.Enabled = range.Enabled = quality.Enabled = occlusion.Checked;
            density.Enabled = start.Enabled = halfDistance.Enabled = tint.Enabled = haze.Checked;
        }
    }
}
