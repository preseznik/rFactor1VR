#include "common.h"
#include "chase_camera.h"
#include "vr_screen.h"
#include "neural.h"
#include "stereo.h"
#include "seat_panel.h"
#include "pad_rumble.h"
#include "video_mode.h"
#include <MinHook.h>
#include <d3d9on12.h>
#include <filesystem>
#include <mutex>

// rFactor1VR d3d9.dll proxy. Every export of the 32-bit system d3d9.dll is forwarded; only
// Direct3DCreate9 is intercepted. Without RF1VR_ACTIVE=1 that call goes straight to Windows.

static HMODULE RealModule() {
    // Resolved by absolute path only, never from the game folder, outside the loader lock.
    static HMODULE real = [] {
        wchar_t system[MAX_PATH]{};
        const UINT length = GetSystemDirectoryW(system, MAX_PATH);
        if(!length || length >= MAX_PATH) return HMODULE{};
        return LoadLibraryExW((std::filesystem::path(system) / L"d3d9.dll").c_str(), nullptr,
                              LOAD_LIBRARY_SEARCH_SYSTEM32);
    }();
    return real;
}

static FARPROC RealProc(const char* name) {
    const HMODULE real = RealModule();
    FARPROC proc = real ? GetProcAddress(real, name) : nullptr;
    if(!proc) __fastfail(FAST_FAIL_FATAL_APP_EXIT);
    return proc;
}

static FARPROC RealOrdinal(unsigned short ordinal) {
    const HMODULE real = RealModule();
    FARPROC proc = real ? GetProcAddress(real, MAKEINTRESOURCEA(ordinal)) : nullptr;
    if(!proc) __fastfail(FAST_FAIL_FATAL_APP_EXIT);
    return proc;
}

using ExitProcessFn = void(WINAPI*)(UINT);
static ExitProcessFn realExitProcess{};
static void WINAPI HookExitProcess(UINT code) {
    rf1vr::LogFileOpens("as rFactor closes");
    rf1vr::rumble::Stop();
    if(rf1vr::GetConfig().vr) rf1vr::vr::Shutdown();
    else if(rf1vr::neural::Enabled()) rf1vr::neural::OnReset();
    realExitProcess(code);
}

// Runs once, on the game's thread, at its first Direct3DCreate9 call. By then SteamStub has
// unpacked the game's code, so its imports can be patched.
static void OnGameCodeReady() {
    using namespace rf1vr;
    const Config& config = GetConfig();
    const Host& host = GetHost();
    Log("rFactor1VR renderer (d3d9.dll), built " __DATE__ " " __TIME__);
    Log("host %ls game=%d supported=%d (%s) sha256=%s image %08x-%08x text %08x-%08x", host.path, host.isGame,
        host.supported, host.supported ? build::kKnownBuilds[host.build].name : "unknown build", host.sha256,
        unsigned(host.imageBase), unsigned(host.imageEnd), unsigned(host.textBegin), unsigned(host.textEnd));
    Log("config vr=%d on12=%d skipIntro=%d start=%u dump=%d traceFrame=%u x%u shots=%u log=%ls", config.vr, config.on12,
        config.skipIntro, config.startMode, config.dumpImage, config.traceFrame, config.traceFrames, config.shotCount, config.logDir);
    Log("config seat (%.2f %.2f %.2f) m, hud %.2f m ahead, %.2f m down, %.2f m wide, %.2f m right; recenter key %02x mods %u%s, mirrors once %d, shadows once %d, near clip %.3f m, VR resolution %u%%, pad rumble %u%% (engine %u%%, braking %u%%)",
        config.seat[0], config.seat[1], config.seat[2], config.hudDistance, config.hudDrop, config.hudWidth, config.hudRight, config.recenterKey,
        config.recenterMods, config.recenterEvent[0] ? " + controller button" : "",
        config.rearviewOnce, config.shadowsOnce, config.nearClip, config.eyePercent, config.padRumble, config.padEngine, config.padBraking);
    if(config.vr)
        Log("config seat panel: keys %u %u %u %u %u %u %u %u %u %u, controller %lx %lx %lx %lx %lx %lx %lx %lx %lx %lx %lx %lx %lx, wheel %d; seat for '%ls', HUD for '%ls'",
            config.panelKeys[0], config.panelKeys[1], config.panelKeys[2], config.panelKeys[3], config.panelKeys[4], config.panelKeys[5],
            config.panelKeys[6], config.panelKeys[7], config.panelKeys[8], config.panelKeys[9], config.panelPad[0], config.panelPad[1],
            config.panelPad[2], config.panelPad[3], config.panelPad[4], config.panelPad[5], config.panelPad[6], config.panelPad[7],
            config.panelPad[8], config.panelPad[9], config.panelPad[10], config.panelPad[11], config.panelPad[12], config.panelWheel,
            config.seatFor, config.hudFor);
    // The original game's command line can include a private multiplayer password.
    const MH_STATUS status = MH_Initialize();
    if(status != MH_OK && status != MH_ERROR_ALREADY_INITIALIZED) Log("MinHook init failed: %d", status);
    if(config.vr || neural::Enabled() || (config.padRumble && host.isGame) || (config.fileOpens && host.isGame)) {
        void* target = reinterpret_cast<void*>(GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "ExitProcess"));
        MH_STATUS hook = MH_CreateHook(target, reinterpret_cast<void*>(&HookExitProcess), reinterpret_cast<void**>(&realExitProcess));
        if(hook == MH_OK) hook = MH_EnableHook(target);
        Log("ExitProcess hook for the VR shutdown, the rumble motors and the file-open log: %s", MH_StatusToString(hook));
    }
    if(!host.isGame) {
        Log("not rFactor.exe: observing D3D9 only");
        return;
    }
    if(config.dumpImage) DumpGameImage();
    InstallD3DXHooks();
    WatchD3DXTextures();
    if(config.raceWatch) InstallRaceWatch();
    if(config.autoDrive) InstallAutoDrive();
    InstallGameStart();
    InstallVideoMode();
    InstallGameClose();
    chase::Install();
    if(config.traceFrame || config.traceSecond || config.stereoTest || config.vr) InstallViewWatch();
    stereo::Install();
    if(config.vr || config.appsEdge || config.steerGain > 1.f) panel::InstallInputFilter();
    rumble::Install();
    LogFlush();
}

extern "C" IDirect3D9* WINAPI ProxyDirect3DCreate9(UINT sdkVersion) {
    using namespace rf1vr;
    using Create9 = IDirect3D9*(WINAPI*)(UINT);
    const Config& config = GetConfig();
    if(!config.active) return reinterpret_cast<Create9>(RealProc("Direct3DCreate9"))(sdkVersion);
    static std::once_flag once;
    std::call_once(once, OnGameCodeReady);
    IDirect3D9* d3d = nullptr;
    if(config.on12) {
        D3D9ON12_ARGS args[2]{};
        args[0].Enable9On12 = args[1].Enable9On12 = TRUE;
        IUnknown* device12 = nullptr;
        IUnknown* queue12 = nullptr;
        const auto create = reinterpret_cast<PFN_Direct3DCreate9On12>(GetProcAddress(RealModule(), "Direct3DCreate9On12"));
        if(config.vr ? vr::Prepare(&device12, &queue12) : create && PrepareDesktop(RealModule(), &device12, &queue12)) {
            args[0].pD3D12Device = device12;
            args[0].ppD3D12Queues[0] = queue12;
            args[0].NumQueues = 1;
        }
        // Keep the normal D3D9On12 override for other desktop adapters.
        const bool desktop = device12 && !config.vr;
        if(create) d3d = create(sdkVersion, args, desktop ? 2 : 1);
        const char* mode = !device12 ? "own" : config.vr ? "VR" : "desktop";
        if(!d3d && desktop) {
            mode = "own";
            d3d = create(sdkVersion, &args[1], 1);
        }
        Log("Direct3DCreate9On12(sdk %u, %s device) -> %p", sdkVersion, mode, static_cast<void*>(d3d));
        if(device12) device12->Release();
        if(queue12) queue12->Release();
        if(!d3d) Log("D3D9On12 unavailable; falling back to the normal D3D9 runtime");
    }
    if(!d3d) {
        d3d = reinterpret_cast<Create9>(RealProc("Direct3DCreate9"))(sdkVersion);
        Log("Direct3DCreate9(sdk %u) -> %p", sdkVersion, static_cast<void*>(d3d));
    }
    DetectFullscreenMode(d3d);
    return ObserveDirect3D(d3d, config.on12);
}

extern "C" BOOL __cdecl RF1VRGetStatus(RF1VRStatus* status, UINT size) {
    if(!status || size != sizeof(RF1VRStatus)) return FALSE;
    const auto& c = rf1vr::GetCounters();
    *status = {};
    status->active = rf1vr::GetConfig().active;
    status->supportedHost = status->active && rf1vr::GetHost().supported;
    status->on12 = static_cast<uint32_t>(c.on12Active);
    status->direct3dCreates = static_cast<uint32_t>(c.direct3dCreates);
    status->deviceCreates = static_cast<uint32_t>(c.deviceCreates);
    status->presents = static_cast<uint32_t>(c.presents);
    status->resets = static_cast<uint32_t>(c.resets);
    return TRUE;
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) {
    if(reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(instance);
        rf1vr::LoadSessionFile();
        rf1vr::StartEarlyWatch();
    }
    return TRUE;
}

#include "forwarders.inc"
