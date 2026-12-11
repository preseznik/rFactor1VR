using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace RFactor1VR;

// Per install. Choosing a runtime for screenshots never enables live rendering.
internal sealed record NeuralSettings(string? Folder = null, string? Sha256 = null, bool AllowUnverified = false,
    bool Live = false, int Style = 1, int Strength = 100, int Tone = 100, int Detail = 100, int Passes = 1,
    int Mix = 100, int Resolution = 100, int Foveation = 0, bool Pipelined = false)
{
    // These are processing budgets. Preserve the player's style and colour controls.
    internal static readonly (string Label, int Resolution)[] Presets =
        [("Performance", 50), ("Balanced", 67), ("Quality", 85), ("Native", 100)];

    internal NeuralSettings Normalized() => this with
    {
        Style = Math.Clamp(Style, 0, 2), Strength = Math.Clamp(Strength, 0, 200), Tone = Math.Clamp(Tone, 0, 200),
        Detail = Math.Clamp(Detail, 0, 200), Passes = Math.Clamp(Passes, 1, 3), Mix = Math.Clamp(Mix, 0, 100),
        Resolution = Math.Clamp(Resolution, 50, 100), Foveation = Foveation <= 0 ? 0 : Math.Clamp(Foveation, 30, 80)
    };

    internal string Parameters()
    {
        var s = Normalized();
        return FormattableString.Invariant($"{s.Style},{s.Strength},{s.Tone},{s.Detail},{s.Passes},{s.Mix},{s.Resolution},{s.Foveation}");
    }

    internal static string Summary(NeuralSettings? settings) => settings?.Folder is null
        ? "Off. Choose your own NVIDIA runtime to process screenshots or enable live desktop rendering."
        : (settings.Live ? settings.Pipelined ? "Pipelined on desktop and available for screenshots."
            : "Live on desktop and available for screenshots." : "Screenshots only. Live desktop rendering is off.") +
          (settings.AllowUnverified ? " You approved an unverified runtime." : "");
}

internal static class NeuralRendering
{
    internal const string RuntimeFile = "nvngx_dlssnr.dll", HelperFile = "rFactor1VR-neural.exe", ShimFile = "nvngx.dll_rfactor1vr.dll";

    // Read the PE header, signature and digest from one locked file. Never load it in the launcher.
    internal static (string Sha256, string? Warning) Inspect(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || folder.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
            throw new IOException($"Choose {RuntimeFile} in Video → DLSS 5.");
        var path = Path.Combine(folder, RuntimeFile);
        if (!File.Exists(path)) throw new IOException($"DLSS 5 could not find {path}. Choose the runtime again or turn off live rendering.");
        using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            using var pe = new PEReader(file, PEStreamOptions.LeaveOpen);
            if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || !pe.PEHeaders.IsDll) throw new BadImageFormatException();
        }
        catch (BadImageFormatException) { throw new IOException($"DLSS 5 needs the 64-bit Windows version of {RuntimeFile}."); }
        file.Position = 0;
        return (Convert.ToHexString(SHA256.HashData(file)), NeuralSignature.Warning(file));
    }

    private static string Check(NeuralSettings settings, string? renderer)
    {
        var (hash, warning) = Inspect(settings.Folder);
        if (!hash.Equals(settings.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The DLSS 5 runtime has changed. Choose the file again in Video → DLSS 5 to review it.");
        if (warning is not null && !settings.AllowUnverified)
            throw new IOException(warning + " Choose the file again in Video → DLSS 5 to review it.");
        renderer ??= Path.Combine(AppContext.BaseDirectory, "renderer");
        var helper = Path.Combine(renderer, HelperFile);
        if (!File.Exists(helper) || !File.Exists(Path.Combine(renderer, ShimFile)))
            throw new IOException("The DLSS 5 helper or shim is missing. Reinstall rFactor 1 VR or turn off live rendering.");
        return helper;
    }

    private const string Transport = "RF1VR_NEURAL_TRANSPORT";
    private static bool IsNeural(string name) => name.StartsWith("RF1VR_NEURAL", StringComparison.OrdinalIgnoreCase);
    private static bool Desktop(bool vr, Dictionary<string, string> environment) => !vr &&
        !environment.Any(e => e.Value != "0" && (e.Key.Equals("RF1VR_SHOWROOM_PREVIEW", StringComparison.OrdinalIgnoreCase) ||
            e.Key.Equals("RF1VR_VR", StringComparison.OrdinalIgnoreCase) || e.Key.Equals("RF1VR_STEREO_TEST", StringComparison.OrdinalIgnoreCase)));

    internal static void Apply(NeuralSettings? settings, bool vr, Dictionary<string, string> environment, string? renderer = null)
    {
        if (environment.Any(e => IsNeural(e.Key) && (e.Key != Transport || e.Value is not ("1" or "2"))))
            throw new ArgumentException("Choose the DLSS 5 runtime and settings in Video. Neural rendering cannot be enabled with --env.");
        if (environment.ContainsKey(Transport))
        {
            // Diagnostic echo only (1 matching, 2 pipelined). Never pass a runtime to this test.
            if (!Desktop(vr, environment)) throw new ArgumentException("DLSS 5 transport testing requires desktop mode.");
            var exe = Path.Combine(renderer ?? Path.Combine(AppContext.BaseDirectory, "renderer"), HelperFile);
            if (!File.Exists(exe)) throw new IOException("The DLSS 5 helper is missing.");
            environment["RF1VR_NEURAL_HELPER"] = exe;
            environment["RF1VR_D3D9ON12"] = "1";
            return;
        }
        if (settings is not { Live: true } || !Desktop(vr, environment)) return;
        var helper = Check(settings, renderer);
        environment["RF1VR_NEURAL_HELPER"] = helper;
        environment["RF1VR_NEURAL_RUNTIME"] = settings.Folder!;
        environment["RF1VR_NEURAL_SHA256"] = settings.Sha256!;
        environment["RF1VR_NEURAL"] = settings.Parameters();
        if (settings.Pipelined) environment["RF1VR_NEURAL_PIPELINED"] = "1";
        environment["RF1VR_D3D9ON12"] = "1";
    }

    // --play accepts a serialized request. It cannot grant consent, select another executable
    // or replace the runtime: reconstruct the allowed values from the player's saved choices.
    internal static string? Problem(SessionRequest request, string? renderer = null)
    {
        if (request.ProxyEnvironment is not { } env) return null;
        if (env.Keys.Any(k => k.AsSpan().IndexOfAny("\r\n\0=") >= 0)) return "Invalid renderer setting name.";
        if (!env.Keys.Any(IsNeural)) return null;
        const string refused = "The DLSS 5 request does not match the saved desktop settings. Review Video → DLSS 5.";
        if (!Desktop(request.Vr, env)) return refused;
        var expected = new Dictionary<string, string>();
        if (env.TryGetValue(Transport, out var mode)) expected[Transport] = mode;
        try { Apply(LauncherSettings.Load().For(request.Game).Video?.Neural, false, expected, renderer); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return error.Message; }
        return expected.Any(e => env.GetValueOrDefault(e.Key) != e.Value) ||
               env.Keys.Any(k => IsNeural(k) && !expected.ContainsKey(k)) ? refused : null;
    }

    internal static (ProcessStartInfo Start, string Output, string Log) StillPlan(NeuralSettings settings, string input, string? renderer = null)
    {
        var helper = Check(settings, renderer);
        var stem = Path.Combine(Path.GetDirectoryName(input)!, Path.GetFileNameWithoutExtension(input)) + " - DLSS 5";
        var output = stem + ".png";
        for (var n = 2; File.Exists(output); n++) output = $"{stem} ({n}).png";
        var log = Path.Combine(LauncherSettings.DataDirectory, "neural", $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.log");
        var start = new ProcessStartInfo(helper) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(helper)! };
        foreach (var arg in new[] { "--still", settings.Folder!, input, output, settings.Parameters(), log, settings.Sha256! })
            start.ArgumentList.Add(arg);
        return (start, output, log);
    }

    internal static string SaveCopy(NeuralSettings settings, string input)
    {
        var (start, output, log) = StillPlan(settings, input);
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        using var process = Process.Start(start) ?? throw new IOException("The DLSS 5 helper could not start.");
        if (!process.WaitForExit(120_000))
        {
            process.Kill();
            throw new IOException($"The DLSS 5 helper timed out. See {log}");
        }
        if (process.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length == 0)
            throw new IOException($"DLSS 5 could not save the copy (exit {process.ExitCode}).\n{Diagnostic(log)}\n\nLog: {log}");
        return output;
    }

    internal static string Diagnostic(string log)
    {
        try
        {
            using var stream = File.OpenRead(log);
            if (stream.Length is > 0 and <= 65536)
            {
                using var reader = new StreamReader(stream);
                var line = reader.ReadToEnd().Trim().Split('\n')[^1];
                if (line.Length > 0) return line[..Math.Min(500, line.Length)];
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return "Check GPU and runtime compatibility.";
    }

    internal static string SessionWarning(string folder)
    {
        // A failed extension must never turn successful session recovery into a launch error.
        var message = Diagnostic(Path.Combine(folder, "neural-helper.log"));
        if (message.StartsWith("neural failed:", StringComparison.Ordinal))
            return " DLSS 5 stopped. " + message["neural failed:".Length..].Trim();
        try
        {
            var proxy = Path.Combine(folder, "proxy.log");
            if (File.Exists(proxy))
            {
                var fallback = false;
                foreach (var line in File.ReadLines(proxy))
                {
                    if (line.Contains("neural: disabled until device reset"))
                        return " DLSS 5 stopped during this session. See proxy.log in the session folder.";
                    if (line.Contains("neural: pipeline") && line.Contains("matching frames")) fallback = true;
                }
                if (fallback) return " DLSS 5 switched to matching frames. Check proxy.log or try a lower processing preset.";
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return "";
    }
}
