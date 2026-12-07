#include "common.h"
#include <MinHook.h>
#include <cstring>

// Session start-up for the launcher (Steam 1.255 only, every address byte-checked first):
//  - RF1VR_SKIP_INTRO=1: no intro videos. The menu loader (0x527350) plays MovieFiles\ISILogo.bik,
//    the mod's own movie and PreGame.bik only while the byte 0x85EF42 is set (1 in the exe), then
//    clears it; the profile's Play Movies setting is not consulted. Cleared before the first menu.
//  - RF1VR_START=1|2: straight onto the track with the car and track in the player file, alone
//    (1, the game mode PRACT: testing) or in a quick race (2, QUICK, with the profile's QUICK
//    settings: opponents, laps), with the game's own start rather than menu input. The game mode
//    [0x876880] indexes the player file's prefixes CURNT, PRACT, QUICK, GPRIX, CHAMP, MULTI, RPLAY
//    (clamped to [0x876888]..[0x87688C]). The game's auto-launch ([AUTOLAUNCH] in Config.ini)
//    starts its quick race from the MAIN MENU tick (0x5EB1E0) like this (0x5EAFE0, mode 1): game
//    mode 2, the menu loop's leave flag [0x855E49] (+0x11 of the UI object 0x855E38, read right
//    after that tick at 0x4CB2CF), then the race-weekend start 0x4CBC10 (__thiscall on 0xB05EF1),
//    which shows the monitor. Its demo settings (spectator, AI cars only, TV cameras, short race)
//    are left out. (0x4CBC10 without the leave flag crashes: the menu loop draws the monitor page
//    before anything is loaded.) At the monitor (state [0x779A0C] 5, monitor flag [0x855E40],
//    requests not being dropped [0x855E4C] 0) we post the monitor's Drive request (6 to
//    [0x85F3D8], which the realtime UI frame turns into "to the car").
namespace rf1vr {
namespace {

constexpr uintptr_t movieFlag = 0x85EF42;
constexpr uintptr_t idleTick = 0x5EB1E0, pageName = 0x528620, raceStart = 0x4CBC10, raceStartThis = 0xB05EF1;
constexpr uintptr_t pages = 0xB06630, gameState = 0x779A0C, monitorUp = 0x855E40, dropRequests = 0x855E4C,
                    request = 0x85F3D8, gameModeSetting = 0x876880, gameModeMin = 0x876888, gameModeMax = 0x87688C,
                    leaveMenus = 0x855E49;

using IdleTickFn = void(__fastcall*)(void*, void*);
using PageNameFn = const char*(__fastcall*)(void*, void*);
using RaceStartFn = int(__fastcall*)(void*, void*);
IdleTickFn realIdleTick{};

enum class Stage { Off, MainMenu, Loading, ToCar, Done };
volatile Stage stage = Stage::Off;
ULONGLONG menuSince = 0, startedAt = 0, readySince = 0, postedAt = 0;
int posts = 0;

bool Matches(uintptr_t address, const BYTE* expect, size_t size) {
    return memcmp(reinterpret_cast<const void*>(address), expect, size) == 0;
}

bool OnMainMenu() {
    void* manager = *reinterpret_cast<void* const*>(pages);
    if(!manager || *reinterpret_cast<const int*>(gameState) != 2) return false;
    const char* name = reinterpret_cast<PageNameFn>(pageName)(manager, nullptr);
    return name && _stricmp(name, "MAIN MENU") == 0;
}

// The menu tick: once the main menu has been up for two seconds, start from here as the
// auto-launch does, in the chosen game mode.
void __fastcall HookIdleTick(void* self, void* edx) {
    realIdleTick(self, edx);
    if(stage != Stage::MainMenu) return;
    if(!OnMainMenu()) { menuSince = 0; return; }
    const ULONGLONG now = GetTickCount64();
    if(!menuSince) { menuSince = now; Log("start on track: main menu up"); LogFlush(); return; }
    if(now - menuSince < 2000) return;
    stage = Stage::Loading;
    startedAt = now;
    auto& mode = *reinterpret_cast<volatile int*>(gameModeSetting);
    const int was = mode, low = *reinterpret_cast<const int*>(gameModeMin), high = *reinterpret_cast<const int*>(gameModeMax);
    const int wanted = int(GetConfig().startMode);
    mode = wanted < low ? low : wanted > high ? high : wanted;
    *reinterpret_cast<volatile BYTE*>(leaveMenus) = 1;
    Log("start on track: game mode %d -> %d (%s; allowed %d..%d), starting", was, mode, wanted == 1 ? "practice" : "quick race", low, high);
    LogFlush();
    reinterpret_cast<RaceStartFn>(raceStart)(reinterpret_cast<void*>(raceStartThis), nullptr);
}

} // namespace

void InstallGameStart() noexcept {
    const Config& config = GetConfig();
    if(!GetHost().supported || (!config.skipIntro && !config.startMode)) return;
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
    if(config.startMode) {
        static const BYTE tick[] = {0x83, 0xEC, 0x18, 0x56, 0x8B, 0xF1, 0x8B, 0x06, 0x83, 0x78, 0x20, 0x00};
        static const BYTE start[] = {0x53, 0x6A, 0x00, 0x6A, 0x00, 0xE8, 0x36, 0xF0, 0xFF, 0xFF, 0xA1, 0x80, 0x68, 0x87, 0x00}; // ... mov eax,[876880h]
        static const BYTE name[] = {0x8B, 0x41, 0x18, 0x85, 0xC0, 0x74, 0x18};
        static const BYTE leave[] = {0x80, 0x7E, 0x11, 0x00}; // 0x4CB2CF: cmp byte ptr [esi+11h],0 (after the tick)
        static const BYTE launchMode[] = {0xC7, 0x05, 0x80, 0x68, 0x87, 0x00, 0x02, 0x00, 0x00, 0x00}; // 0x5EB066: mov [876880h],2
        static const BYTE launchLeave[] = {0x88, 0x1D, 0x49, 0x5E, 0x85, 0x00};                         // 0x5EB089: mov [855E49h],bl
        MH_STATUS status = MH_ERROR_UNSUPPORTED_FUNCTION;
        if(Matches(idleTick, tick, sizeof tick) && Matches(raceStart, start, sizeof start) && Matches(pageName, name, sizeof name) &&
           Matches(0x4CB2CF, leave, sizeof leave) && Matches(0x5EB066, launchMode, sizeof launchMode) &&
           Matches(0x5EB089, launchLeave, sizeof launchLeave)) {
            const auto target = reinterpret_cast<void*>(idleTick);
            status = MH_CreateHook(target, reinterpret_cast<void*>(&HookIdleTick), reinterpret_cast<void**>(&realIdleTick));
            if(status == MH_OK) status = MH_EnableHook(target);
        }
        if(status == MH_OK) stage = Stage::MainMenu;
        Log("start on track (%s): %s", config.startMode == 1 ? "practice" : "quick race",
            status == MH_OK ? "waiting for the main menu" : MH_StatusToString(status));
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
        pending = 6;
        postedAt = time;
        ++posts;
        stage = Stage::ToCar;
        Log("start on track: at the monitor %.1f s after the start (game mode %d); to the car (try %d)",
            double(time - startedAt) / 1000, *reinterpret_cast<const int*>(gameModeSetting), posts);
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

bool ShowroomPreviewReady() noexcept {
    static const BYTE name[] = {0x8B, 0x41, 0x18, 0x85, 0xC0, 0x74, 0x18};
    static const bool supported = GetHost().supported && Matches(pageName, name, sizeof name);
    static ULONGLONG since = 0;
    static bool requested = false;
    if(!supported || requested) return false;
    if(!OnMainMenu()) { since = 0; return false; }
    const auto now = GetTickCount64();
    if(!since) since = now;
    if(now - since < 1500) return false;
    requested = true;
    return true;
}

} // namespace rf1vr
