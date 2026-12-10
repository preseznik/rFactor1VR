using System.Text.Json;

namespace RFactor1VR;

internal static class FilterTests
{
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
        check(Filters.BuiltIns.Length == 9 && Filters.BuiltIns.All(p => p.RendererValue().Split(',').Length == 64),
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
        check(env["RF1VR_FILTER"] == edited.RendererValue() && env["RF1VR_FILTER"].StartsWith("2,2,0,0,"), "Desktop uses the custom night lock");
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
        check(legacy.Version == 2 && !legacy.NeedsAtlas && legacy.Day == new FilterLook(Speed:95) &&
            legacy.Day.RendererValues[19] == 95 && legacy.Night == new FilterLook(), "Version 1 retains its original exposure speed and neutral grade");
        foreach (var bad in new[] { "{}", json.Replace("\"Version\": 2", "\"Version\": 3"),
            json.Insert(1, "\"Shader\":\"foo\","), json.Replace("\"Contrast\": 108", "\"Contrast\": 500"), new string('x', 65537) })
        {
            File.WriteAllText(file, bad);
            check(Refused(() => Filters.Import(file)), "Malformed, unsupported and oversized imports are refused");
        }
        File.WriteAllText(file, "[COLOR]\nSATURATION=1.55 ; movie\nCONTRAST=1.05\nSEPIA=0.5\nCOLOR_TEMP=6400\nWHITE_BALANCE=6400\n" +
            "[GLARE]\nENABLED=1\nTHRESHOLD=2\n[VIGNETTING]\nSTRENGTH=0.25 // old comment\n[EXT_COLOR_GRADING]\nFILE=..\\absent.lua");
        var (movie, report) = AcFilter.Read(file);
        check(movie.Day is { Saturation:155, Contrast:105, Sepia:50, Kelvin:6500, Vignette:25, Bloom:>0 } &&
            movie.Day == movie.Night && report.Contains("EXT_COLOR_GRADING") && movie.Lut == null, "AC colour import maps values and discloses ignored script settings");
        File.WriteAllText(file, "[COLOR]\nHUE=NaN");
        check(Refused(() => AcFilter.Read(file)), "Non-finite AC settings are refused");
        File.WriteAllText(file, "[EXT_HDR]\nENABLED=1");
        check(Refused(() => AcFilter.Read(file)), "Unrelated INIs never silently create a neutral preset");
        const string cube = "TITLE \"Swap red and blue\"\nLUT_3D_SIZE 2\nDOMAIN_MIN 0 0 0\nDOMAIN_MAX 1 1 1\n" +
            "0 0 0\n0 0 1\n0 1 0\n0 1 1\n1 0 0\n1 0 1\n1 1 0\n1 1 1\n";
        File.WriteAllText(file, cube);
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
            check(Find<TabControl>("FilterTabs").TabCount == 5 && Find<NumericUpDown>("FilterKelvin").Value == 6500 &&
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
            editor.Close();
        }
        finally { LauncherAppearance.Modern = previousStyle; }
        Filters.Delete(edited.Id);
        check(Refused(() => Filters.Load(edited.Id)) && Filters.Library(out _).Count == Filters.BuiltIns.Length, "Removal leaves the built-ins intact");
    }
}
