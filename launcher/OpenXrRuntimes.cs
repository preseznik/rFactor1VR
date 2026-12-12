// OpenXR runtime choice (VR → Headset → VR runtime), as GRIDAUTOSPORTVR: Default uses this PC's
// OpenXR runtime for the selected engine. Overrides are scoped to the game session.
// The system default is never changed. rFactor is started by the launcher itself, so the choice
// goes to the game process as XR_RUNTIME_JSON. With Default, an XR_RUNTIME_JSON already in the
// launcher's environment (developer runs on xr-sim) is passed on unchanged.
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace RFactor1VR;

internal static class OpenXrRuntimes
{
    public const string Default = "Default", Vdxr = "VDXR", SteamVr = "SteamVR";
    public static readonly string[] Choices = [Default, Vdxr, SteamVr];
    public const string DefaultLabel = "OpenXR (system Default)";
    public static bool Valid(string choice) => Choices.Contains(choice);

    public static string Label(string choice) => choice == Default ? DefaultLabel : choice;

    // The manifest a choice uses, or null for Default (the loader then finds the system runtime).
    public static string? Manifest(string choice, bool x64 = false) => choice switch
    {
        Vdxr => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Virtual Desktop Streamer", "OpenXR",
            x64 ? "virtualdesktop-openxr.json" : "virtualdesktop-openxr-32.json"),
        SteamVr => SteamLibrary.SteamLibraries().Select(root => Path.Combine(root, "steamapps", "common", "SteamVR",
                       x64 ? "steamxr_win64.json" : "steamxr_win32.json"))
                       .FirstOrDefault(File.Exists),
        _ => null,
    };

    public static string? SystemManifest(bool x64 = false)
    {
        try
        {
            using var registry = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, x64 ? RegistryView.Registry64 : RegistryView.Registry32);
            using var key = registry.OpenSubKey(@"SOFTWARE\Khronos\OpenXR\1");
            return key?.GetValue("ActiveRuntime") is string path ? Environment.ExpandEnvironmentVariables(path.Trim()) : null;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    // The manifest the game loads for a choice: Default's is an inherited XR_RUNTIME_JSON, else this PC's runtime.
    public static string? EffectiveManifest(string choice, bool x64 = false) =>
        choice == Default ? Environment.GetEnvironmentVariable("XR_RUNTIME_JSON") is { Length: > 0 } inherited ? inherited : SystemManifest(x64) : Manifest(choice, x64);

    // SteamVR's folder when a manifest is SteamVR's (steamxr_win32.json and steamxr_win64.json, in its
    // folder, or one that says VALVE_runtime_is_steamvr), else null.
    public static string? SteamVrFolder(string? manifest)
    {
        if (manifest is null || !File.Exists(manifest)) return null;
        var steamVr = Path.GetFileName(manifest).StartsWith("steamxr_", StringComparison.OrdinalIgnoreCase);
        if (!steamVr)
        {
            try
            {
                if (new FileInfo(manifest).Length > 65536) return null;
                using var document = JsonDocument.Parse(File.ReadAllText(manifest));
                steamVr = document.RootElement.TryGetProperty("runtime", out var runtime) &&
                    runtime.TryGetProperty("VALVE_runtime_is_steamvr", out var flag) && flag.ValueKind == JsonValueKind.True;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
        }
        return steamVr ? Path.GetDirectoryName(Path.GetFullPath(manifest)) : null;
    }

    // Why a choice cannot be used, or null when it can.
    public static string? Problem(string choice, bool x64 = false)
    {
        if (!Valid(choice)) return "Choose OpenXR (system Default), VDXR or SteamVR as the VR runtime.";
        var bits = x64 ? 64 : 32;
        var manifest = EffectiveManifest(choice, x64);
        if (choice == Default && manifest is null)
            return $"No {bits}-bit OpenXR runtime is set as this PC's default. Install or start your headset's PC software (Meta Quest Link, SteamVR or Virtual Desktop), or choose VDXR or SteamVR.";
        if (manifest is null || !File.Exists(manifest))
            return choice switch
            {
                Vdxr => $"Virtual Desktop Streamer's {bits}-bit OpenXR runtime was not found. Install Virtual Desktop Streamer or choose another VR runtime.",
                SteamVr => "SteamVR is not installed in a Steam library. Install SteamVR or choose another VR runtime.",
                _ => $"The default {bits}-bit OpenXR runtime manifest is missing at {manifest}.",
            };
        try
        {
            var file = new FileInfo(manifest);
            if (file.Length > 65536 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return $"The {Label(choice)} runtime manifest is not usable: {manifest}";
            using var document = JsonDocument.Parse(File.ReadAllText(manifest));
            var library = document.RootElement.GetProperty("runtime").GetProperty("library_path").GetString() ?? "";
            if (!Path.IsPathRooted(library)) library = Path.Combine(file.DirectoryName!, library);
            if (!File.Exists(library)) return $"The {Label(choice)} runtime is incomplete; its library is missing: {library}";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        { return $"The {Label(choice)} runtime manifest could not be read: {error.Message}"; }
        return null;
    }

    public static string Describe(string choice, bool x64 = false) => choice switch
    {
        Default when Environment.GetEnvironmentVariable("XR_RUNTIME_JSON") is { Length: > 0 } inherited => $"XR_RUNTIME_JSON from the launcher's environment: {inherited}",
        Default => SystemManifest(x64) is { } system ? $"This PC's {(x64 ? 64 : 32)}-bit OpenXR runtime: {system}" : $"No {(x64 ? 64 : 32)}-bit OpenXR runtime is set as this PC's default.",
        _ => Problem(choice, x64) ?? $"{choice}: {Manifest(choice, x64)}",
    };

    public static void Apply(ProcessStartInfo start, string choice, bool x64 = false)
    {
        if (choice != Default && Manifest(choice, x64) is { } manifest) start.Environment["XR_RUNTIME_JSON"] = manifest;
    }
}
