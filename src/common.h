#pragma once
#include <windows.h>
#include <d3d9.h>
#include <cstdint>
#include "game_build.h"
#include "../openrfactor/rf_clouds.h"

// Shared declarations for the rFactor1VR d3d9.dll proxy.
//
// Phase 0 (go/no-go spike): the proxy only observes. It changes nothing in the game unless
// RF1VR_ACTIVE=1, and even then it only logs, optionally swaps the D3D9 runtime for D3D9On12
// (RF1VR_D3D9ON12=1) and saves screenshots.

namespace rf1vr {

struct Config {
    bool active{};          // RF1VR_ACTIVE=1: the proxy does anything at all
    bool on12{};            // RF1VR_D3D9ON12=1: create the D3D9 object through Direct3DCreate9On12
    bool vr{};              // RF1VR_VR=1: OpenXR virtual screen (Gate 3); implies on12
    bool dumpImage{};       // RF1VR_DUMP_IMAGE=1: local analysis builds only; no effect otherwise
    unsigned traceFrame{};  // RF1VR_TRACE_FRAME=N: log every D3D9 call of frame N (0 = off)
    unsigned traceFrames{1};// RF1VR_TRACE_COUNT=N: number of consecutive frames to trace
    unsigned shotFrames[8]{};// RF1VR_SHOT_FRAMES=a,b,...: save the back buffer before these presents
    unsigned shotCount{};
    unsigned shotSeconds[8]{};// RF1VR_SHOT_SECONDS=a,b,...: also save at the first present after these seconds
    unsigned shotSecondCount{};
    unsigned depthFrames[8]{}, depthFrameCount{}; // RF1VR_DEPTH_PROBE=1: stereo frame numbers (RF1VR_DEPTH_FRAMES, default 30)
    unsigned stereoTest{};  // RF1VR_STEREO_TEST=1|2: Gates 4-5 harness (render the scene twice: same / separated eyes)
    unsigned autoDrive{};   // RF1VR_AUTO_DRIVE=N: N s after the first present, once at the track, press Race (dev tests)
    wchar_t readyVehicle[MAX_PATH]{}; // RF1VR_READY_VEHICLE: a Ready guest's player-file vehicle path
    bool pointerCovered{};  // RF1VR_POINTER_COVERED=1: draw the mouse pointer over the game window even where another window covers it (dev tests)
    bool skipIntro{};       // RF1VR_SKIP_INTRO=1: no intro videos (Steam 1.255)
    bool showroomPreview{}; // RF1VR_SHOWROOM_PREVIEW=1: one back-buffer capture at the main menu
    unsigned videoAdapter{}, videoWidth{}, videoHeight{}, videoRefresh{}, videoBits{}, videoSamples{};
    bool videoWindowed{};   // RF1VR_VIDEO_MODE, from the launcher's Video tab
    bool windowVsync{};     // RF1VR_WINDOW_VSYNC for desktop DXGI presentation
    unsigned startMode{};   // RF1VR_START=1|2: from the main menu straight into the car, alone (1) or in a quick race (2)
    bool raceWatch{};       // RF1VR_RACE_WATCH=1: log AIW loads and failed game file opens (Steam 1.255)
    bool fullDump{};        // RF1VR_FULL_DUMP=1: a full-memory dump into the log folder when rFactor crashes (crash_watch.cpp)
    bool fileOpens{};       // RF1VR_FILE_OPENS=1: the last files opened, logged when rFactor crashes or closes (crash_watch.cpp)
    unsigned crashTest{};   // RF1VR_CRASH_TEST=N: dev tests only, crash on purpose N s after the first present
    bool keepActive{};      // RF1VR_KEEP_ACTIVE (default: on with RF1VR_VR): withhold window focus loss
    bool shadowsOnce{true}; // RF1VR_SHADOWS_ONCE (default 1): stereo draws the shadow maps in the first eye only
    bool softLighting{}, detailedShadows{}; // opt-in opaque diffuse lighting and 2x dynamic shadow masks
    bool materials{}, sceneHdr{};
    float materialStrength[4]{}; // road detail, clear coat, environment reflections, sunlight
    unsigned weather{}; // Shared visual presets in rf_clouds.h
    RfCloudControls clouds{100,100,100,100,1};
    int visualTime{-1}; // Minutes after midnight, -1 follows the race clock.
    bool raceSky{}; // Multiplayer follows server time and conditions.
    float scattering{}, shadowSoftness{}, hdrBloom{}, emissive{};
    bool layeredSky{};
    float cloudShadows{}, skyReflections{}, roadGrain{}, metallicPaint{};
    float sceneReflections{}, wetRoad{}, headlights{}, nightLighting{};
    unsigned appsEdge{};   // 0 disabled, 1 top, 2 bottom, 3 left, 4 right
    bool floatingApps{};
    bool followHeadlights{};
    bool rearviewOnce{true}; // RF1VR_REARVIEW_ONCE (default 1): stereo draws the rear-view mirror in the first eye only
    bool mirror{true};      // RF1VR_MIRROR (default 1): the game window shows the left eye in the cockpit
    float chaseMouseSensitivity{1.f}, chaseStickSensitivity{1.f};
    bool chaseInvertVertical{}, chaseHorizontalOnly{};
    float chaseMaxDistance{}; // metres; zero uses the car's Swingman radius limit
    unsigned padRumble{};   // RF1VR_PAD_RUMBLE=PERCENT (100-400): Xbox controller rumble from rFactor's force feedback (pad_rumble.cpp); unset or 0 off
    unsigned padEngine{40}, padBraking{60}; // RF1VR_PAD_ENGINE / RF1VR_PAD_BRAKING=PERCENT (0-100): with pad rumble, engine and braking rumble from telemetry
    GUID steerDevice{};
    unsigned steerAxis{};
    float steerGain{1.f};  // RF1VR_STEER_INPUT={instance GUID},axis index,linear gain
    float nearClip{0.01f};  // RF1VR_NEAR_CM (default 1, 1..50): VR cockpit near plane, capped at the game's own distance
    unsigned eyePercent{100}; // RF1VR_EYE_PERCENT (50..150, default 100): VR eye images at this share of the runtime's size, per side
    unsigned recenterKey{}; // RF1VR_RECENTER_KEY: virtual-key code that recentres (default VK_DELETE, 0 = none)
    unsigned recenterMods{1}; // RF1VR_RECENTER_MODS: modifiers held with it, exactly: Ctrl 1, Alt 2, Shift 4 (default Ctrl)
    wchar_t recenterEvent[64]{}; // RF1VR_RECENTER_EVENT: a named event the launcher signals for its controller button
    float seat[3]{};        // RF1VR_SEAT_CM=right,up,forward: eyepoint offset in the cockpit, centimetres (launcher preset)
    float hudDistance{1.2f}, hudDrop{0.05f}, hudWidth{1.2f}, hudRight{}; // RF1VR_HUD_CM=distance,drop,width[,right] (centimetres)
    // The in-game seat and HUD panel (seat_panel.cpp): RF1VR_PANEL_KEYS (ten virtual-key codes: open, up,
    // down, back, forward, left, right, smaller, larger, page; 0 none for the last five), RF1VR_PANEL_PAD
    // (thirteen hex XInput masks, one per panel action; 10000 / 20000 the triggers), RF1VR_PANEL_WHEEL=1
    // (the launcher writes the wheel buttons held to <log dir>\panel-wheel.state), RF1VR_SEAT_FOR and
    // RF1VR_HUD_FOR (what the saved values apply to, as the panel says it).
    unsigned panelKeys[10]{};
    unsigned long panelPad[13]{};
    bool panelWheel{};
    wchar_t seatFor[96]{}, hudFor[96]{};
    unsigned traceSecond{}; // RF1VR_TRACE_SECOND=N: trace RF1VR_TRACE_COUNT frames from the first present after N s
    wchar_t logDir[MAX_PATH]{}; // RF1VR_LOG_DIR, else %LOCALAPPDATA%\rFactor1VR\logs\proxy-<time>
};
const Config& GetConfig() noexcept;
Config& Effects() noexcept; // Render-thread copy, edited only between frames.

void Log(const char* format, ...) noexcept;
void LogFlush() noexcept;

// The process this DLL was loaded into.
struct Host {
    bool isGame{};          // main module is named rFactor.exe
    bool supported{};       // its SHA-256 is a build listed in game_build.h
    int build = -1;         // which one (build::Id), -1 none
    char sha256[65]{};
    uintptr_t imageBase{}, imageEnd{};
    uintptr_t textBegin{}, textEnd{};
    wchar_t path[MAX_PATH]{};
};
const Host& GetHost() noexcept;
// The running build's entry of a per-build table (null when the build is unknown or not the game).
template <class T> const T* ForBuild(const T (&table)[build::Count]) noexcept {
    const Host& host = GetHost();
    return host.supported ? &table[host.build] : nullptr;
}
bool InGameText(uintptr_t address) noexcept;
// Heuristic call chain: scans the stack from `from` for values that point just after a CALL
// instruction inside the game's .text. Works without frame pointers. Returns the count.
unsigned ScanCallers(void* const* from, uintptr_t* out, unsigned max) noexcept;
void FormatChain(const uintptr_t* chain, unsigned count, char* out, size_t size) noexcept;

#ifdef RF1VR_IMAGE_DUMP
void DumpGameImage() noexcept;          // local analysis builds only (writes once per process)
#else
inline void DumpGameImage() noexcept {} // published builds write no image of the game
#endif
void LoadSessionFile() noexcept;        // session_file.cpp (from DllMain): RF1VR_Session.env for a game Steam started
bool SessionFromFile() noexcept;
void StartEarlyWatch() noexcept;        // early_watch.cpp (from DllMain)
void StartCrashWatch() noexcept;        // crash_watch.cpp (early thread): RF1VR_FULL_DUMP, RF1VR_FILE_OPENS
void LogFileOpens(const char* when) noexcept; // crash_watch.cpp: the last files opened (RF1VR_FILE_OPENS)
void CrashTestTick(double secondsSinceFirstPresent) noexcept; // crash_watch.cpp (render thread, RF1VR_CRASH_TEST, dev tests)
void InstallViewWatch() noexcept;       // early_watch.cpp (Gate 4: views in traced frames)
void AutoDriveTick(double secondsSinceFirstPresent) noexcept; // early_watch.cpp (render thread)
void MirrorWatchTick(unsigned frame) noexcept;                 // early_watch.cpp (render thread, raceWatch only)
void InstallAutoDrive() noexcept;       // early_watch.cpp (menu idle ignores input, RF1VR_AUTO_DRIVE)
void InstallGameStart() noexcept;       // game_start.cpp (RF1VR_SKIP_INTRO, RF1VR_START)
void GameStartTick() noexcept;          // game_start.cpp (render thread, every present)
bool ShowroomPreviewReady() noexcept;   // game_start.cpp: one capture once the main menu is rendered
void InstallRaceWatch() noexcept;       // early_watch.cpp (auto-race diagnostics, RF1VR_RACE_WATCH=1)
void InstallD3DXHooks() noexcept;       // d3dx_hooks.cpp
void InstallGameClose() noexcept;       // window_focus.cpp (Alt+F4 / X quit through the game's own shutdown)
void WatchGameWindow(HWND window) noexcept; // window_focus.cpp (subclass the game window: closing, keepActive)
HWND GameWindow() noexcept;             // window_focus.cpp: the game window (the device's focus window), or null
void StallWatchPresent() noexcept;      // perf_watch.cpp (render thread, every present): samples the game thread when it stalls
void LogSystemReport() noexcept;        // perf_watch.cpp: once, what on this PC makes frames cost more
void WidenAffinity() noexcept;          // perf_watch.cpp: every CPU for a game started without +fullproc
void AddSceneTicks(LONGLONG ticks) noexcept; // d3d9_trace.cpp: time in Scene::Render this frame (stereo.cpp)
void WatchDirect3D(IDirect3D9* d3d) noexcept;            // resource_watch.cpp: CheckDeviceFormat answers
void WatchDeviceResources(IDirect3DDevice9* device) noexcept; // resource_watch.cpp: failed Create* calls
void WatchD3DXTextures() noexcept;                       // resource_watch.cpp: failed D3DX texture loads
void ReportResources(const char* reason) noexcept;
void ReportD3DX(const char* reason) noexcept;
IDirect3D9* ObserveDirect3D(IDirect3D9* d3d, bool on12) noexcept; // d3d9_trace.cpp
IDirect3DDevice9* ObservedDevice() noexcept;  // d3d9_trace.cpp: the game's device (render thread)
bool FrameTracing() noexcept;            // d3d9_trace.cpp: inside a traced frame (render thread)

struct Counters {
    volatile LONG direct3dCreates;
    volatile LONG deviceCreates;
    volatile LONG presents;
    volatile LONG resets;
    volatile LONG on12Active;
};
Counters& GetCounters() noexcept;

} // namespace rf1vr

// Versioned status for local diagnostics (exported as RF1VRGetStatus).
struct RF1VRStatus {
    uint32_t size = sizeof(RF1VRStatus);
    uint32_t version = 1;
    uint32_t active{};
    uint32_t supportedHost{};
    uint32_t on12{};
    uint32_t direct3dCreates{};
    uint32_t deviceCreates{};
    uint32_t presents{};
    uint32_t resets{};
};
