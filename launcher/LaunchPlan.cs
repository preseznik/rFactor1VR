namespace RFactor1VR;

// Builds a session request from the player's choices: the window's Launch / Launch VR and the
// command line (rFactor1VR.exe --launch) go through here, so both start exactly the same session.
internal static class LaunchPlan
{
    public static SessionRequest Request(string game, string profile, bool vr, DriveContent content, string rfm, string? vehicle, string? track,
        Choices choices, IReadOnlyList<ModPreset> presets, IReadOnlyDictionary<string, string>? extraProxyEnvironment = null, DrivingControls? driving = null)
    {
        driving ??= DrivingControls.Load(); // the Controls tab's saved bindings and steering
        var preset = ModPresets.Resolve(presets, rfm, vehicle);
        var plan = content.Plan(rfm, vehicle, track, profile);
        var environment = preset.ProxyEnvironment();
        foreach (var (name, value) in extraProxyEnvironment ?? new Dictionary<string, string>())
        {
            if (!name.StartsWith("RF1VR_", StringComparison.Ordinal) || name == "RF1VR_LOG_DIR") throw new ArgumentException($"Only RF1VR_ settings can be passed to the renderer, not {name}.");
            environment[name] = value;
        }
        return new SessionRequest(game, profile, vr, plan.Selection, plan.CareerFile, plan.CareerVehicle, plan.QuickRfmName, plan.QuickRfm,
            preset.Mirrors ?? choices.Mirrors, choices.VrComfort, choices.MirrorsOnce, choices.ShadowsOnce, choices.DesktopMirror,
            choices.RecenterKey, choices.Runtime, choices.DiagnosticLogging, environment, choices.SkipIntro,
            choices.Start, choices.RecenterModifiers, choices.RecenterButton, driving.AppliesTo(vr) ? driving.Copy() : null);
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
