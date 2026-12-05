#include "common.h"
#include <MinHook.h>
#include <cstring>

// Session start-up for the launcher (Steam 1.255 only, every address byte-checked first):
//  - RF1VR_SKIP_INTRO=1: no intro videos. The menu loader (0x527350) plays MovieFiles\ISILogo.bik,
//    the mod's own movie and PreGame.bik only while the byte 0x85EF42 is set (1 in the exe), then
//    clears it; the profile's Play Movies setting is not consulted. Cleared before the first menu.
//  - RF1VR_START_ON_TRACK=1: straight onto the track with the car and track in the player file,
//    using the game's own start rather than menu input: its auto-launch ([AUTOLAUNCH] in
//    Config.ini, object [0xB70B6C]). Its tick (0x5EB1E0, every UI frame) starts a quick race on
//    MAIN MENU after LaunchTime idle seconds with 0x5EAFE0 (__thiscall on the object, mode +0x20
//    1 = QuickRace), which saves and changes the game mode [0xAFCC78] (1 single player -> 2 demo,
//    saved at +0x5C) and [0x87774C] (+0x54) and starts the race weekend (0x4CBC10). We call it
//    once from the same tick, then take the demo out again: mode Off (no in-race demo: TV
//    cameras, music; no second launch) and its "launched" flags +0x14/+0x15 cleared (any key would
//    end the demo, 0x5EB340); [0x87774C] goes back at once (see below), the game mode at the
//    monitor, before the car. (A bare 0x4CBC10 from the menu tick crashes in the monitor page:
//    the race weekend is not set up.)
//    At the monitor (state [0x779A0C] 5, monitor flag [0x855E40], requests not being dropped
//    [0x855E4C] 0) we post the monitor's Drive request (6 to [0x85F3D8], which the realtime UI
//    frame turns into "to the car").
namespace rf1vr {
namespace {

constexpr uintptr_t movieFlag = 0x85EF42;
constexpr uintptr_t idleTick = 0x5EB1E0, pageName = 0x528620, launchQuickRace = 0x5EAFE0, autoLaunch = 0xB70B6C;
constexpr uintptr_t pages = 0xB06630, gameState = 0x779A0C, monitorUp = 0x855E40, dropRequests = 0x855E4C,
                    request = 0x85F3D8, gameMode = 0xAFCC78, launchSetting = 0x87774C, tvCameraSwitch = 0x777537,
                    localDriver = 0x7783DD;

using IdleTickFn = void(__fastcall*)(void*, void*);
using PageNameFn = const char*(__fastcall*)(void*, void*);
using LaunchFn = void(__fastcall*)(BYTE*, void*);
IdleTickFn realIdleTick{};

enum class Stage { Off, MainMenu, Loading, ToCar, Done };
volatile Stage stage = Stage::Off;
ULONGLONG menuSince = 0, startedAt = 0, readySince = 0, postedAt = 0;
int posts = 0;
int savedGameMode = 0; // the game mode the auto-launch saved, put back at the monitor
bool restored = false;

bool Matches(uintptr_t address, const BYTE* expect, size_t size) {
    return memcmp(reinterpret_cast<const void*>(address), expect, size) == 0;
}

bool OnMainMenu() {
    void* manager = *reinterpret_cast<void* const*>(pages);
    if(!manager || *reinterpret_cast<const int*>(gameState) != 2) return false;
    const char* name = reinterpret_cast<PageNameFn>(pageName)(manager, nullptr);
    return name && _stricmp(name, "MAIN MENU") == 0;
}

// The UI tick: once the main menu has been up for two seconds, launch the quick race from here,
// as the auto-launch does, then take its demo out.
void __fastcall HookIdleTick(void* self, void* edx) {
    realIdleTick(self, edx);
    if(stage != Stage::MainMenu) return;
    BYTE* launch = *reinterpret_cast<BYTE* const*>(autoLaunch);
    if(!launch || !OnMainMenu()) { menuSince = 0; return; }
    const ULONGLONG now = GetTickCount64();
    if(!menuSince) { menuSince = now; Log("start on track: main menu up"); LogFlush(); return; }
    if(now - menuSince < 2000) return;
    stage = Stage::Loading;
    startedAt = now;
    auto& mode = *reinterpret_cast<int*>(launch + 0x20);
    Log("start on track: launching (auto-launch mode was %d, game mode %d)", mode, *reinterpret_cast<const int*>(gameMode));
    LogFlush();
    mode = 1;
    reinterpret_cast<LaunchFn>(launchQuickRace)(launch, nullptr);
    mode = 0;
    launch[0x14] = 0;
    launch[0x15] = 0;
    *reinterpret_cast<volatile BYTE*>(tvCameraSwitch) = 0; // the launch's random camera cuts (0x422E50), as 0x5EB150 ends them
    savedGameMode = *reinterpret_cast<const int*>(launch + 0x5C);
    // [0x87774C] = 1 makes the coming load seat nobody in the player's car (0x45C650 clears the
    // local-driver flag [0x7783DD]): the demo's spectator with TV cameras. Back before the load.
    *reinterpret_cast<volatile int*>(launchSetting) = *reinterpret_cast<const int*>(launch + 0x54);
    Log("start on track: race weekend starting, session %d; game mode %d (back to %d at the monitor)",
        *reinterpret_cast<const int*>(0x876880), *reinterpret_cast<const int*>(gameMode), savedGameMode);
    LogFlush();
}

} // namespace

void InstallGameStart() noexcept {
    const Config& config = GetConfig();
    if(!GetHost().supported || (!config.skipIntro && !config.startOnTrack)) return;
    if(config.skipIntro) {
        static const BYTE test[] = {0x80, 0x3D, 0x42, 0xEF, 0x85, 0x00, 0x00};  // cmp byte ptr [85EF42h],0
        static const BYTE clear[] = {0xC6, 0x05, 0x42, 0xEF, 0x85, 0x00, 0x00}; // mov byte ptr [85EF42h],0
        if(Matches(0x5273F5, test, sizeof test) && Matches(0x52754C, clear, sizeof clear)) {
            *reinterpret_cast<volatile BYTE*>(movieFlag) = 0;
            Log("skip intro: intro videos off");
        } else {
            Log("skip intro: the menu loader is not the expected code; intro videos stay on");
        }
    }
    if(config.startOnTrack) {
        static const BYTE tick[] = {0x83, 0xEC, 0x18, 0x56, 0x8B, 0xF1, 0x8B, 0x06, 0x83, 0x78, 0x20, 0x00};
        static const BYTE launch[] = {0x51, 0x53, 0x56, 0x8B, 0xF1, 0x8B, 0x46, 0x38, 0x85, 0xC0};
        static const BYTE name[] = {0x8B, 0x41, 0x18, 0x85, 0xC0, 0x74, 0x18};
        MH_STATUS status = MH_ERROR_UNSUPPORTED_FUNCTION;
        static const BYTE spectator[] = {0x83, 0x3D, 0x4C, 0x77, 0x87, 0x00, 0x00}; // 0x45C650: cmp dword ptr [87774Ch],0
        if(Matches(idleTick, tick, sizeof tick) && Matches(launchQuickRace, launch, sizeof launch) && Matches(pageName, name, sizeof name) &&
           Matches(0x45C650, spectator, sizeof spectator)) {
            const auto target = reinterpret_cast<void*>(idleTick);
            status = MH_CreateHook(target, reinterpret_cast<void*>(&HookIdleTick), reinterpret_cast<void**>(&realIdleTick));
            if(status == MH_OK) status = MH_EnableHook(target);
        }
        if(status == MH_OK) stage = Stage::MainMenu;
        Log("start on track: %s", status == MH_OK ? "waiting for the main menu" : MH_StatusToString(status));
    }
    LogFlush();
}

// Render thread, every present: at the monitor, go to the car (up to three tries).
void GameStartTick() noexcept {
    const Stage now = stage;
    if(now != Stage::Loading && now != Stage::ToCar) return;
    const ULONGLONG time = GetTickCount64();
    auto& pending = *reinterpret_cast<volatile int*>(request);
    const int state = *reinterpret_cast<const int*>(gameState);
    const bool atMonitor = *reinterpret_cast<const BYTE*>(monitorUp) != 0;
    const bool dropping = *reinterpret_cast<const BYTE*>(dropRequests) != 0;
    if(now == Stage::Loading) {
        if(state != 5 || !atMonitor || dropping || (pending != -1 && pending != 0)) {
            readySince = 0;
            if(time - startedAt > 300000) {
                Log("start on track: no monitor 300 s after the start (state %d); left to the player", state);
                stage = Stage::Done;
            }
            return;
        }
        if(!readySince) { readySince = time; return; }
        if(time - readySince < 1500) return;
        if(!restored) {
            restored = true;
            Log("start on track: game mode %d -> %d, local driver %d", *reinterpret_cast<const int*>(gameMode), savedGameMode,
                *reinterpret_cast<const BYTE*>(localDriver));
            *reinterpret_cast<volatile int*>(gameMode) = savedGameMode;
        }
        pending = 6;
        postedAt = time;
        ++posts;
        stage = Stage::ToCar;
        Log("start on track: at the monitor %.1f s after the start; to the car (try %d)", double(time - startedAt) / 1000, posts);
        LogFlush();
        return;
    }
    if(time - postedAt < 3000) return;
    if(!atMonitor) {
        Log("start on track: in the car (state %d)", state);
        stage = Stage::Done;
    } else if(posts < 3) {
        Log("start on track: still at the monitor (state %d, request %d, dropping %d); trying again", state, pending, dropping);
        readySince = 0;
        stage = Stage::Loading;
    } else {
        Log("start on track: still at the monitor after %d tries; left to the player", posts);
        stage = Stage::Done;
    }
    LogFlush();
}

} // namespace rf1vr
