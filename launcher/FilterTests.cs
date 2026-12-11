using System.Text.Json;

namespace RFactor1VR;

internal static class FilterTests
{
    internal static void Live(string output, Action<bool, string> check)
    {
        var game = Path.Combine(output, "data", "live-filters");
        var controller = Path.Combine(game, "UserData", "Tester", "Controller.ini");
        SafeFiles.WriteAtomically(Installations.PlayerFilePath(game, "Tester"), "[ Controls ]\n");
        SafeFiles.WriteAtomically(controller, "[ Input ]\nControl - Brake=\"(0, 44)\"\n");
        var env = new Dictionary<string, string?>();
        var warnings = new List<string>();
        var video = new VideoSettings(LiveFilters: true, VrFilter: "golden-hour");
        string[] Stage(string name, bool vr, VideoSettings settings, bool showroom = false, bool apps = false)
        {
            var proxy = new Dictionary<string, string>();
            if (showroom) proxy["RF1VR_SHOWROOM_PREVIEW"] = "1";
            if (apps) proxy["RF1VR_APPS"] = "1";
            var filter = Filters.Apply(settings, vr, proxy);
            var request = new SessionRequest(game, "Tester", vr, [], Video: settings, Filter: filter, ProxyEnvironment: proxy);
            var folder = Path.Combine(game, name);
            env.Clear();
            foreach (var (key, value) in proxy) env[key] = value;
            warnings.Clear();
            LiveFilters.Stage(request, folder, env, _ => { }, warnings);
            var file = Path.Combine(folder, LiveFilters.Manifest);
            return File.Exists(file) ? File.ReadAllLines(file) : [];
        }
        check(Stage("static", true, video with { LiveFilters = false }).Length == 0 && !env.ContainsKey(LiveFilters.Flag) &&
            File.Exists(Path.Combine(game, "static", "filter.bgra")), "Static filters keep the original atlas and do not stage a library");
        check(Stage("showroom", false, video, true).Length == 0 && !env.ContainsKey(LiveFilters.Flag), "Showroom captures have no live filters");
        var appRows = Stage("apps", false, new VideoSettings(), apps: true);
        check(appRows.Length > 1 && appRows[0] == $"RF1VR1 0 {appRows.Length-1}" && env[LiveFilters.Flag] == "1",
            "Apps can browse the library from Original with filter hotkeys disabled");
        var custom = new FilterPreset(Guid.NewGuid().ToString("N"), "Ž test", new(), new(), Lut: Convert.ToBase64String(new byte[16*16*16*3]));
        Filters.Save(custom);
        try
        {
            var rows = Stage("desktop", false, video);
            check(rows[0] == $"RF1VR1 3 {rows.Length-1}" && rows[1].EndsWith("\tNatural") &&
                !env.ContainsKey("RF1VR_FILTER") && env[LiveFilters.Flag] == "1", "Original stays unfiltered until switching to Natural");
            var index = Array.FindIndex(rows, x => x == custom.RendererValue() + "\t" + custom.Name) - 1;
            check(index > 0 && File.ReadAllBytes(Path.Combine(game, "desktop", $"filter-{index}.bgra")).SequenceEqual(FilterGrade.Atlas(custom)),
                "A custom filter has a matching numbered, pre-baked session atlas");
            var vr = Stage("vr", true, video);
            check(vr[1] == env["RF1VR_FILTER"] + "\tGolden Hour" && vr.Count(x => x.EndsWith("\tGolden Hour")) == 1 &&
                vr[2].EndsWith("\tNatural") && vr.SequenceEqual(Stage("repeat", true, video)), "VR starts with its own selection in a stable cycle");
            SafeFiles.WriteAtomically(controller, $"[ Input ]\nControl - Brake=\"(0, {ControllerCodes.KeyFromVirtualKey((int)Keys.F)})\"\n");
            check(Stage("conflict", false, video)[0].StartsWith("RF1VR1 2 ") && warnings.Single().Contains("Ctrl+Shift+F"),
                "An rFactor binding on F disables only the next-filter shortcut and tells the player");
            var chosen = Stage("custom", false, video with { DesktopFilter = custom.Id });
            check(chosen[1].EndsWith("\t" + custom.Name) && File.ReadAllBytes(Path.Combine(game, "custom", "filter.bgra")).SequenceEqual(FilterGrade.Atlas(custom)),
                "The launch selection comes first and reuses its static colour table");
        }
        finally { Filters.Delete(custom.Id); }
    }

    public static void Run(string output, Action<bool, string> check)
    {
        static bool Refused(Action action)
        {
            try { action(); return false; }
            catch (IOException) { return true; }
        }
        var original = JsonSerializer.Deserialize<VideoSettings>("{}")!;
        var env = new Dictionary<string, string>();
        Filters.Apply(original, false, env);
        Filters.Apply(original, true, env);
        check(original is { DesktopFilter: "original", VrFilter: "original" } && env.Count == 0, "Existing settings bypass filters");
        check(Filters.BuiltIns.Length == 19 && Filters.BuiltIns.All(p => p.RendererValue().Split(',').Length == 224),
            "All built-ins validate and provide two complete looks");
        var cinematic = Filters.Load("cinematic");
        check(Refused(() => Filters.Save(cinematic)) && Refused(() => Filters.Delete("original")) &&
            Refused(() => Filters.Load("../bad")), "Built-ins and paths outside the library are protected");
        var file = Path.Combine(output, "data", "example" + Filters.Extension);
        Filters.Export(file, cinematic);
        var imported = Filters.Import(file);
        var other = Filters.Import(file);
        check(imported.Id != other.Id && imported.Name != other.Name && imported.RendererValue() == cinematic.RendererValue(),
            "Import makes independent editable copies");
        Filters.Delete(other.Id);
        var edited = imported with { Name = "My evening", Lighting = 2, Night = imported.Night with { Bias = -15 } };
        Filters.Save(edited);
        check(Filters.Load(edited.Id) == edited && Filters.Library(out var warning).Count == Filters.BuiltIns.Length + 1 && warning.Length == 0,
            "A renamed filter retains both looks and its stable identity");
        var video = new VideoSettings(DesktopFilter: edited.Id, VrFilter: "natural");
        var choices = new Choices().With(new InstallChoice("first", Video: video)).With(new InstallChoice("second", Video: original));
        var restored = JsonSerializer.Deserialize<Choices>(JsonSerializer.Serialize(choices))!;
        check(restored.For("first").Video == video && restored.For("second").Video == original, "Filter selections belong to each game folder");
        Filters.Apply(video, false, env);
        check(env["RF1VR_FILTER"] == edited.RendererValue() && env["RF1VR_FILTER"].StartsWith("4,2,0,0,"), "Desktop uses the custom night lock");
        env.Clear();
        Filters.Apply(video, true, env);
        check(env["RF1VR_FILTER"] == Filters.Load("natural").RendererValue(), "VR has its own selection");
        var showroom = new Dictionary<string, string> { ["RF1VR_SHOWROOM_PREVIEW"] = "1" };
        Filters.Apply(video, false, showroom);
        check(!showroom.ContainsKey("RF1VR_FILTER"), "Showroom renders bypass filters");
        check(Refused(() => Filters.Save(edited with { Day = new(Gamma: 0) })) &&
            Refused(() => Filters.Save(edited with { Night = new(MinEV: 50, MaxEV: 25) })) && Filters.Load(edited.Id) == edited,
            "Invalid adjustments leave the last valid preset intact");
        var json = File.ReadAllText(file);
        File.WriteAllText(file, """{"Format":"rFactor1VR.Filter","Version":1,"Id":"natural","Name":"Old","Day":{"Speed":95},"Night":{}}""");
        var legacy = Filters.Read(file);
        check(legacy.Version == 4 && !legacy.NeedsAtlas && legacy.Day == new FilterLook(Speed:95) &&
            legacy.Day.RendererValues[19] == 95 && legacy.Night == new FilterLook(), "Version 1 retains its original exposure speed and neutral grade");
        File.WriteAllText(file, """{"Format":"rFactor1VR.Filter","Version":2,"Id":"endurance","Name":"Old","Day":{"Halo":8},"Night":{}}""");
        check(Filters.Read(file) is { Version: 4, Day: { Halo: 8, Operator: 0, MeterWidth: 100 }, NeedsDepth: false },
            "A version 2 preset keeps its glow with a full meter and the original tone curve");
        foreach (var bad in new[] { "{}", json.Replace("\"Version\": 4", "\"Version\": 5"),
            json.Insert(1, "\"Shader\":\"foo\","), json.Replace("\"Contrast\": 108", "\"Contrast\": 500"), new string('x', Filters.MaxBytes+1) })
        {
            File.WriteAllText(file, bad);
            check(Refused(() => Filters.Import(file)), "Malformed, unsupported and oversized imports are refused");
        }
        File.WriteAllText(file, "[COLOR]\nSATURATION=1.55 ; movie\nCONTRAST=1.05\nSEPIA=0.5\nCOLOR_TEMP=6400\nWHITE_BALANCE=6400\n" +
            "[GLARE]\nENABLED=1\nTHRESHOLD=2\n[VIGNETTING]\nSTRENGTH=0.25 // old comment\n[EXT_COLOR_GRADING]\nFILE=..\\absent.lua");
        var (movie, report) = AcFilter.Read(file);
        check(movie.Day is { Saturation:155, Contrast:105, Sepia:50, Kelvin:6500, Vignette:25, Bloom:>0 } &&
            movie.Day == movie.Night && report.Contains("EXT_COLOR_GRADING") && movie.Lut == null, "AC colour import maps values and discloses ignored script settings");
        File.WriteAllText(file, "[AUTO_EXPOSURE]\nENABLED=1\nMIN=.14\nMAX=.56\nDELAY=.5\nMETERING_WIDTH=75\nMETERING_OFFSET_Y=-12\n" +
            "[TONEMAPPING]\nFUNCTION=5\nMAPPING_FACTOR=1.2\n[GLARE]\nENABLED=1\nLUMINANCE=2.8\nSHAPE_STAR_LUMINANCE=.045\n" +
            "[GODRAYS]\nENABLED=1\nGLARE_RATIO=.01\nLENGTH=12\n[EXT]\nSCRIPT=never-run.lua");
        var (camera, details) = AcFilter.Read(file);
        check(camera.Day is { Operator: 4, MinEV: -100, MaxEV: 100, MeterWidth: 75, MeterY: -12,
            Speed: 60, Star: > 0, Rays: 30, RayLength: 48 } && details.Contains("EXT.SCRIPT") &&
            details.Contains("GLARE.LUMINANCE"), "AC metering, stop bounds, Hable, star and shaft settings are translated and reported");
        File.WriteAllText(file, "[AUTO_EXPOSURE]\nENABLED=1\nMIN=0\nMAX=0");
        check(AcFilter.Read(file).Preset.Day is { MinEV: -60, MaxEV: 60 },
            "Script-controlled zero limits keep a usable automatic exposure range");
        File.WriteAllText(file, "[COLOR]\nHUE=NaN");
        check(Refused(() => AcFilter.Read(file)), "Non-finite AC settings are refused");
        File.WriteAllText(file, "[EXT_HDR]\nENABLED=1");
        check(Refused(() => AcFilter.Read(file)), "Unrelated INIs never silently create a neutral preset");
        const string cube = "TITLE \"Swap red and blue\"\nLUT_3D_SIZE 2\nDOMAIN_MIN 0 0 0\nDOMAIN_MAX 1 1 1\n" +
            "0 0 0\n0 0 1\n0 1 0\n0 1 1\n1 0 0\n1 0 1\n1 1 0\n1 1 1\n";
        File.WriteAllText(file, cube);
        var high = FilterGrade.ImportCube(file,64);
        var highLook = new FilterPreset(edited.Id,"Large",new(),new(),Lut:high);
        Filters.Export(file,highLook);
        check(Filters.Read(file) == highLook && FilterGrade.Atlas(highLook).Length == 4096*128*4 &&
            highLook.RendererValue().StartsWith("4,0,2,0,"), "64³ tables survive export and select the large atlas");
        File.WriteAllText(file,cube);
        var table = new FilterPreset(edited.Id,"Swap",new(),new(LutMix:0),Lut:FilterGrade.ImportCube(file));
        Filters.Export(file, table);
        var atlas = FilterGrade.Atlas(Filters.Read(file));
        const int red = 31*4, nightRed = 1024*32*4 + red;
        check(atlas.Length == 1024*64*4 && atlas[red] == 255 && atlas[red+2] == 0 &&
            atlas[nightRed] == 0 && atlas[nightRed+2] == 255 && Filters.Read(file) == table,
            "Portable cube survives export and bakes separate day and night strengths in BGRA order");
        foreach (var bad in new[] { cube + "1 0 0", cube.Replace("SIZE 2","SIZE 66"), cube.Replace("0 1 0","0 NaN 0"), cube[..^7] })
        {
            File.WriteAllText(file,bad);
            check(Refused(() => FilterGrade.ImportCube(file)), "Invalid 3D colour tables are refused");
        }
        check(Refused(() => Filters.Export(file,table with { Lut = "../file.cube" })) &&
            Refused(() => Filters.Export(file,table with { Night = new(Kelvin:12001) })), "Embedded table and grade limits are checked");
        var masks = Path.Combine(output,"data","dirt.png");
        using (var mask = new Bitmap(4,4))
        {
            using var g = Graphics.FromImage(mask);
            g.Clear(Color.White);
            mask.Save(masks);
        }
        var dirt = table with { DirtMap = FilterGrade.ReadDirt(masks), Day = table.Day with { Dirt = 72 } };
        Filters.Export(file,dirt);
        check(Filters.Read(file) == dirt && FilterGrade.Atlas(dirt)[3] == 255 &&
            Refused(() => (dirt with { DirtMap = "bogus" }).Validate()), "Mask and LUT round-trip together with fixed mask dimensions");
        foreach (string id in new[] { "pure-natural", "photographic", "golden-sunset", "endurance-pro", "crystal-vr",
            "pure-dynamic", "nordschleife", "motorsport-tv", "midnight-racing", "crystal-vr-plus" })
        {
            var example = Filters.Load(id);
            Filters.Export(file,example);
            var scene = new Dictionary<string,string>();
            Filters.Apply(new(DesktopFilter:id),false,scene);
            check(Filters.Read(file) == example && scene["RF1VR_D3D9ON12"] == "1" &&
                scene["RF1VR_FILTER"].Length < 1024, example.Name + " loads its scene effects with a bounded v4 payload");
        }
        check(Refused(() => new FilterLook(Operator:6).Validate()) && Refused(() => new FilterLook(MeterWidth:0).Validate())
            && Refused(() => new FilterLook(Rays:101).Validate()), "Unknown curves and out-of-range effects are refused");
        check(Refused(() => new FilterLook { TrimLow=46 }.Validate()) &&
            Refused(() => new FilterLook { DuskWarmth=-101 }.Validate()),"Filter curve and trim limits");
        using (var png = new Bitmap(4,2))
        {
            png.SetPixel(1,0,Color.Blue);
            using var encoded = new MemoryStream();
            png.Save(encoded,System.Drawing.Imaging.ImageFormat.Png);
            File.WriteAllText(file,"[AUTO_EXPOSURE]\nENABLED=1\n[EXT_AUTO_EXPOSURE]\nMETERING_AREA_SIZE=0.8,0.65\n" +
                "METERING_AREA_OFFSET=0,0.11\n[EXT_HDR]\nFILMIC_CONTRAST=0.64\n[EXT_COLOR_GRADING]\nENABLED=1\n" +
                "STRENGTH=.75\nFILE=data:image/png;base64,"+Convert.ToBase64String(encoded.ToArray()));
            var ac = AcFilter.Read(file).Preset;
            check(ac.Day is { MeterWidth:80, MeterHeight:65, MeterY:11, FilmicContrast:64, Histogram:1, LutMix:75, Bias:-30 } &&
                FilterGrade.Dimension(ac.Lut)==32 && FilterGrade.Decode(ac.Lut!)[31].Z == 1, "AC extended settings and inline PNG");
            File.WriteAllText(file,"[AUTO_EXPOSURE]\nENABLED=1\nMIN=0\nMAX=2\nTARGET=1\n[EXT_AUTO_EXPOSURE]\nMETERING_AREA_SIZE=1,1");
            var (hdr, hdrReport) = AcFilter.Read(file);
            check(hdr.Day is { Target:35, MinEV:-60, MaxEV:45 } && hdrReport.Contains("Adapted HDR metering"),
                "Scripted HDR exposure targets stay within a usable display range");
            File.WriteAllText(file,"[COLOR]\nHUE=1\n[EXT_COLOR_GRADING]\nENABLED=1\nFILE=..\\outside.cube");
            check(AcFilter.Read(file).Preset.Lut==null, "INI outside the AC installation cannot select external files");
        }
        var pin = new SessionRequest(output,"Tester",false,new() { ["Scene File"]="a.scn" });
        using (var saves = new FilterSaves(pin,Path.Combine(output,"app-test"),[table],_ => {}))
        {
            const string look = " 10 100 100 0 0 100 1 1 40 5 5 20 8 80 0 15 0 0 1 -15 0 10 2 3";
            saves.Save("2 1"+look+look);
            var track = FilterSaves.ForTrack(original,output,pin.Selection,false);
            var copy = Filters.Load(track.DesktopFilter);
            check(copy.Id != table.Id && copy.Lut == table.Lut && copy.Day is { Bias:10, Histogram:1, Adaptive:1, Diffusion:15 } &&
                copy.Night.SunEV == -15 && FilterSaves.ForTrack(original,output,pin.Selection,true) == original &&
                FilterSaves.ForTrack(original,output,new() { ["Scene File"]="b.scn" },false) == original,
                "Live copies preserve LUTs and bind only the current track and mode");
            check(Refused(() => saves.Save("2 1"+look.Replace(" 10 "," 999 ")+look)) &&
                Refused(() => saves.Save("1 2"+look+look)), "Invalid live values and unknown slots are rejected");
            saves.Save("3 0"+look+look);
            check(FilterSaves.ForTrack(original,output,pin.Selection,false) == original,"Unpin restores the installation look");
            Filters.Delete(copy.Id);
        }
        Live(output, check);
        File.Delete(file);

        using var bitmap = new Bitmap(33, 23);
        using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.SteelBlue);
        using var preview = new FilterPreview(bitmap);
        preview.Render(new());
        var pixel = preview.Original.GetPixel(0, 0).ToArgb();
        check(preview.Processed.GetPixel(0, 0).ToArgb() == pixel, "Neutral preview preserves the original");
        preview.Render(table.Day,table.Lut);
        var swapped = preview.Processed.GetPixel(0,0);
        check(swapped.R == Color.SteelBlue.B && swapped.B == Color.SteelBlue.R, "Preview samples the same red-fastest cube");
        preview.Render(Filters.Load("endurance").Night);
        check(preview.Processed.GetPixel(0,0).ToArgb() != pixel, "Night film, glow and metering work together");
        preview.Render(cinematic.Day);
        check(preview.Processed.GetPixel(0, 0).ToArgb() != pixel && preview.Original.GetPixel(0, 0).ToArgb() == pixel,
            "The still preview processes odd dimensions without modifying the source");

        bool previousStyle = LauncherAppearance.Modern;
        LauncherAppearance.Modern = true;
        try
        {
            using var editor = new MainForm.FilterEditor(null, video, choices)
            {
                ShowInactive = true, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000)
            };
            editor.Show();
            Application.DoEvents();
            T Find<T>(string name) where T : Control => (T)editor.Controls.Find(name, true).Single();
            var brightness = Find<NumericUpDown>("FilterBrightness");
            check(Find<TabControl>("FilterTabs").TabCount == 12 && Find<NumericUpDown>("FilterKelvin").Value == 6500 &&
                Find<Button>("ImportAcFilter").Enabled && !Find<Button>("ClearFilterLut").Enabled,
                "Grade editor exposes AC import and disables removal when no table is loaded");
            var period = Find<ComboBox>("FilterPeriod");
            var slider = brightness.Parent!.Controls.OfType<TrackBar>().Single(c => c.AccessibleName == "Brightness");
            slider.Value = 22;
            check(brightness.Value == 22, "Dragging an adjustment synchronizes its numeric value");
            period.SelectedIndex = 1;
            check(brightness.Value == edited.Night.Brightness, "Day edits do not change the night values");
            period.SelectedIndex = 0;
            check(brightness.Value == 22 && Find<Button>("SaveFilter").Enabled, "Day edits survive switching");
            Find<Button>("ResetFilter").PerformClick();
            check(brightness.Value == edited.Day.Brightness && !Find<Button>("SaveFilter").Enabled, "Reset restores the saved values");
            Find<Button>("UseVr").PerformClick();
            check(editor.Vr == edited.Id && editor.Desktop == edited.Id, "The shared editor assigns the selected preset");
            Find<ComboBox>("FilterPreset").SelectedItem = cinematic;
            check(editor.Vr == edited.Id && editor.Desktop == edited.Id && !Find<Button>("DeleteFilter").Enabled,
                "Browsing a built-in leaves both selections alone and prevents deletion");
            Find<Button>("UseDesktop").PerformClick();
            check(editor.Vr == edited.Id && editor.Desktop == cinematic.Id, "Desktop assignment preserves VR");
            using var shot = new Bitmap(editor.Width, editor.Height);
            editor.DrawToBitmap(shot, new Rectangle(Point.Empty, editor.Size));
            shot.Save(Path.Combine(output, "filters.png"));
            Find<ComboBox>("FilterPreset").SelectedItem = Filters.Load("golden-sunset");
            check(Find<ComboBox>("FilterOperator").SelectedIndex == 4 && Find<NumericUpDown>("FilterRays").Value == 55,
                "Golden Sunset opens on Hable with its sun settings");
            var tabs = Find<TabControl>("FilterTabs");
            foreach (int tab in new[] { 1, 5, 6, 7, 8, 9, 10, 11 })
            {
                tabs.SelectedIndex = tab;
                Application.DoEvents();
                editor.DrawToBitmap(shot, new Rectangle(Point.Empty, editor.Size));
                shot.Save(Path.Combine(output, $"filters-tab-{tab}.png"));
            }
            editor.Close();
        }
        finally { LauncherAppearance.Modern = previousStyle; }
        Filters.Delete(edited.Id);
        check(Refused(() => Filters.Load(edited.Id)) && Filters.Library(out _).Count == Filters.BuiltIns.Length, "Removal leaves the built-ins intact");
    }
}
