// OpenXR runtime choice (VR → Headset → VR runtime), as GRIDAUTOSPORTVR: Default uses this PC's
// 32-bit OpenXR runtime; VDXR and SteamVR use that runtime's own manifest for the game session only.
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
    public static string? Manifest(string choice) => choice switch
    {
        Vdxr => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Virtual Desktop Streamer", "OpenXR", "virtualdesktop-openxr-32.json"),
        SteamVr => SteamLibrary.SteamLibraries().Select(root => Path.Combine(root, "steamapps", "common", "SteamVR", "steamxr_win32.json"))
                       .FirstOrDefault(File.Exists),
        _ => null,
    };

    // The 32-bit system runtime (what Default uses), for display.
    public static string? SystemManifest()
    {
        try
        {
            using var registry = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
            using var key = registry.OpenSubKey(@"SOFTWARE\Khronos\OpenXR\1");
            return key?.GetValue("ActiveRuntime") is string path ? Environment.ExpandEnvironmentVariables(path.Trim()) : null;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    // Why a choice cannot be used, or null when it can.
    public static string? Problem(string choice)
    {
        if (!Valid(choice)) return "Choose OpenXR (system Default), VDXR or SteamVR as the VR runtime.";
        var manifest = choice == Default ? Environment.GetEnvironmentVariable("XR_RUNTIME_JSON") is { Length: > 0 } inherited ? inherited : SystemManifest() : Manifest(choice);
        if (choice == Default && manifest is null)
            return "No 32-bit OpenXR runtime is set as this PC's default. Install or start your headset's PC software (Meta Quest Link, SteamVR or Virtual Desktop), or choose VDXR or SteamVR.";
        if (manifest is null || !File.Exists(manifest))
            return choice switch
            {
                Vdxr => "VDXR is not installed: Virtual Desktop Streamer's 32-bit OpenXR runtime was not found. Install Virtual Desktop Streamer or choose another VR runtime.",
                SteamVr => "SteamVR is not installed in a Steam library. Install SteamVR or choose another VR runtime.",
                _ => $"The default 32-bit OpenXR runtime's manifest is missing: {manifest}",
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

    public static string Describe(string choice) => choice switch
    {
        Default when Environment.GetEnvironmentVariable("XR_RUNTIME_JSON") is { Length: > 0 } inherited => $"XR_RUNTIME_JSON from the launcher's environment: {inherited}",
        Default => SystemManifest() is { } system ? $"This PC's 32-bit OpenXR runtime: {system}" : "No 32-bit OpenXR runtime is set as this PC's default.",
        _ => Problem(choice) ?? $"{choice}: {Manifest(choice)}",
    };

    public static void Apply(ProcessStartInfo start, string choice)
    {
        if (choice != Default && Manifest(choice) is { } manifest) start.Environment["XR_RUNTIME_JSON"] = manifest;
    }
}
