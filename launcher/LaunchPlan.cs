namespace RFactor1VR;

// Builds a session request from the player's choices: the window's Launch / Launch VR and the
// command line (rFactor1VR.exe --launch) go through here, so both start exactly the same session.
internal static class LaunchPlan
{
    internal static SessionRequest Network(Multiplayer lobby, string game, string profile, bool vr, DriveContent content,
        string series, string? car, string? track, Choices choices, IReadOnlyList<ModPreset> presets, DrivingControls controls)
    {
        if (lobby.Round is { } round) (series, car, track) = (round.Series, round.Car, round.Track);
        if (!lobby.Host && lobby.Assigned is { } assigned)
            (series,car,track) = (assigned.Series,assigned.Car,assigned.Track);
        if (lobby.CarFilter is { } filter && (!Multiplayer.ValidFilter(filter) || car == null ||
            content.FindCar(car) is not { Drivable:true } picked || !RfFilter.Compile(filter).Matches(RfFilter.Words(picked.Classes))))
            throw new IOException("Choose a car allowed by this server.");
        var request = Request(game, profile, vr, content, series, car, track, choices with { Start = StartModes.Menu }, presets, driving: controls, lobby: lobby);
        // Direct IP and legacy listings carry no trusted list of cars.
        if (!lobby.Host && lobby.Assigned == null) request = request with { Selection = [], CareerFile = null, CareerVehicle = null, QuickRfm = null, QuickRfmName = null };
        return request;
    }

    public static SessionRequest Request(string game, string profile, bool vr, DriveContent content, string rfm, string? vehicle, string? track,
        Choices choices, IReadOnlyList<ModPreset> presets, IReadOnlyDictionary<string, string>? extraProxyEnvironment = null, DrivingControls? driving = null,
        IReadOnlyDictionary<string, string>? raceKeys = null, Multiplayer? lobby = null)
    {
        driving ??= DrivingControls.Load(); // the Controls tab's saved bindings and steering
        var preset = ModPresets.Resolve(presets, rfm, vehicle);
        var plan = content.Plan(rfm, vehicle, track, profile, choices.Start);
        var environment = preset.ProxyEnvironment();
        (choices.ChaseCamera ?? new ChaseCameraSettings()).AddTo(environment);
        SeatPanelTarget? seatPanel = null;
        DrivingBinding?[]? seatPanelWheel = null;
        if (vr || choices.Apps)
        {
            if (vr)
            {
                environment["RF1VR_NEAR_CM"] = choices.CockpitNearCm.ToString(System.Globalization.CultureInfo.InvariantCulture);
                environment["RF1VR_EYE_PERCENT"] = choices.VrResolutionPercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            // The in-game seat and HUD panel: its controls, and what its saves apply to.
            var modLabel = content.Mods.FirstOrDefault(m => m.File.Equals(rfm, StringComparison.OrdinalIgnoreCase))?.Label ?? rfm;
            var carLabel = vehicle is null ? null : content.Cars(rfm).FirstOrDefault(c => c.Path.Equals(vehicle, StringComparison.OrdinalIgnoreCase))?.Label;
            seatPanel = SeatPanelTarget.For(presets, rfm, vehicle, modLabel, carLabel);
            var wheel = PanelWheel.Parse(choices.SeatPanelWheel);
            seatPanelWheel = wheel.Any(b => b is not null) ? wheel : null;
            environment["RF1VR_PANEL_KEYS"] = PanelKeys.Format(PanelKeys.Parse(choices.SeatPanelKeys));
            environment["RF1VR_PANEL_PAD"] = PanelPad.RendererValue(choices.SeatPanelPad);
            environment["RF1VR_PANEL_WHEEL"] = seatPanelWheel is null ? "0" : "1";
            environment["RF1VR_SEAT_FOR"] = SeatPanelTarget.Text(seatPanel.SeatFor);
            environment["RF1VR_HUD_FOR"] = SeatPanelTarget.Text(seatPanel.HudFor);
        }
        foreach (var (name, value) in extraProxyEnvironment ?? new Dictionary<string, string>())
        {
            if (!name.StartsWith("RF1VR_", StringComparison.Ordinal) || name == "RF1VR_LOG_DIR") throw new ArgumentException($"Only RF1VR_ settings can be passed to the renderer, not {name}.");
            environment[name] = value;
        }
        var video = choices.For(game).Video ?? VideoSettings.Read(game);
        if (choices.Apps && choices.AppsEdge is >= 0 and <= 3 && environment.GetValueOrDefault("RF1VR_SHOWROOM_PREVIEW") != "1" &&
            environment.GetValueOrDefault("RF1VR_STEREO_TEST", "0") == "0")
        {
            environment["RF1VR_APPS"] = (1 + choices.AppsEdge).ToString(System.Globalization.CultureInfo.InvariantCulture);
            environment["RF1VR_FLOATING_APPS"] = choices.FloatingApps ? "1" : "0";
            environment["RF1VR_D3D9ON12"] = "1";
        }
        if (lobby != null)
        {
            environment["RF1VR_RACE_SKY"] = "1";
            // Only a Ready guest may confirm the exact car staged in the player file.
            if (lobby is { Host:false, AutoLoadCircuit:true, Assigned:not null } &&
                plan.Selection.TryGetValue("Vehicle File",out var readyCar))
                environment["RF1VR_READY_VEHICLE"] = readyCar;
            video = vr ? video with { VrDepth = lobby.RaceSky(video.VrDepth ?? new()) }
                       : video with { DesktopDepth = lobby.RaceSky(video.DesktopDepth ?? new()) };
        }
        DepthSettings.Apply(video, vr, environment);
        NeuralRendering.Apply(video.Neural, vr, environment);
        var filter = Filters.Apply(FilterSaves.ForTrack(video,game,plan.Selection,vr), vr, environment);
        return new SessionRequest(game, profile, vr, plan.Selection, plan.CareerFile, plan.CareerVehicle, plan.QuickRfmName, plan.QuickRfm,
            preset.Mirrors ?? choices.Mirrors, choices.VrComfort, choices.MirrorsOnce, choices.ShadowsOnce, choices.DesktopMirror,
            choices.RecenterKey, choices.Runtime, choices.DiagnosticLogging, environment, choices.SkipIntro,
            choices.Start, choices.RecenterModifiers, choices.RecenterButton, driving.AppliesTo(vr) ? driving.Copy() : null, seatPanel, seatPanelWheel,
            choices.PadRumble, video, choices.PadEngine, choices.PadBraking,
            choices.DiagnosticLogging && choices.TraceRFactor, choices.DiagnosticLogging && choices.CrashDump, choices.DiagnosticLogging && choices.FileOpenLog,
            raceKeys is { Count: > 0 } ? new Dictionary<string, string>(raceKeys) : null, Filter: filter, Lobby: lobby);
    }

    // A car or track named on the command line: its player-file path, or just its file name.
    public static string? Resolve(IEnumerable<DriveContent.Item> items, string name)
    {
        var list = items.ToList();
        var exact = list.FirstOrDefault(i => i.Path.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact.Path;
        var byFile = list.Where(i => Path.GetFileName(i.Path).Equals(name, StringComparison.OrdinalIgnoreCase) ||
                                     Path.GetFileNameWithoutExtension(i.Path).Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return byFile.Count == 1 ? byFile[0].Path : null;
    }
}
