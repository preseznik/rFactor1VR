#include "common.h"
#include <MinHook.h>
#include <cstring>

// Session start-up for the launcher (every address byte-checked first; those below are Steam 1.255's,
// each build's are in kGame):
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

struct Game {
    uintptr_t movieFlag;
    build::Site movieTest, movieClear;   // the menu loader's test and clear of the movie flag
    build::Site idleTick, raceStart, pageName;
    build::Site leave, launchMode, launchLeave; // the menu loop's leave test, the auto-launch's mode and leave writes
    uintptr_t raceStartThis, pages, dropRequests, request, gameModeSetting, gameModeMin, gameModeMax, leaveMenus;
};
constexpr Game kGame[build::Count] = {
    { // Steam 1.255
        .movieFlag = 0x85EF42,
        .movieTest = {0x5273F5, "80 3D 42 EF 85 00 00"},  // cmp byte ptr [85EF42h],0
        .movieClear = {0x52754C, "C6 05 42 EF 85 00 00"}, // mov byte ptr [85EF42h],0
        .idleTick = {0x5EB1E0, "83 EC 18 56 8B F1 8B 06 83 78 20 00"},
        .raceStart = {0x4CBC10, "53 6A 00 6A 00 E8 36 F0 FF FF A1 80 68 87 00"}, // ... mov eax,[876880h]
        .pageName = {0x528620, "8B 41 18 85 C0 74 18"},
        .leave = {0x4CB2CF, "80 7E 11 00"},                       // cmp byte ptr [esi+11h],0 (after the tick)
        .launchMode = {0x5EB066, "C7 05 80 68 87 00 02 00 00 00"}, // mov [876880h],2
        .launchLeave = {0x5EB089, "88 1D 49 5E 85 00"},           // mov [855E49h],bl
        .raceStartThis = 0xB05EF1, .pages = 0xB06630, .dropRequests = 0x855E4C, .request = 0x85F3D8,
        .gameModeSetting = 0x876880, .gameModeMin = 0x876888, .gameModeMax = 0x87688C, .leaveMenus = 0x855E49,
    },
    { // 1.255 (2007): the UI object (0xA7728C) has its leave flag at +0x12, not +0x11, and the
      // auto-launch sets the game mode through its object's clamping setter (the object 0x714394:
      // +0x14 the mode, +0x1C and +0x20 its bounds, as in Steam's 0x87686C)
        .movieFlag = 0x6FD230,
        .movieTest = {0x4F3069, "80 3D 30 D2 6F 00 00"},  // cmp byte ptr [6FD230h],0
        .movieClear = {0x4F31A6, "C6 05 30 D2 6F 00 00"}, // mov byte ptr [6FD230h],0
        .idleTick = {0x59AC20, "83 EC 18 56 8B F1 8B 06 83 78 20 00"},
        .raceStart = {0x4A6C00, "6A 00 6A 00 E8 D7 F1 FF FF A1 A8 43 71 00"}, // ... mov eax,[7143A8h]
        .pageName = {0x4F3D80, "8B 41 18 85 C0 74 18"},
        .leave = {0x4A6417, "80 7E 12 00"},                                  // cmp byte ptr [esi+12h],0
        .launchMode = {0x59AAC7, "B9 94 43 71 00 C7 44 24 0C 02 00 00 00"}, // mov ecx,714394h; mov [esp+0Ch],2
        .launchLeave = {0x59AAE1, "88 1D 9E 72 A7 00"},                      // mov [0A7729Eh],bl
        .raceStartThis = 0xA77271, .pages = 0xA779D8, .dropRequests = 0xA772A1, .request = 0x6FD6C8,
        .gameModeSetting = 0x7143A8, .gameModeMin = 0x7143B0, .gameModeMax = 0x7143B4, .leaveMenus = 0xA7729E,
    },
};
const Game* game{};
const build::Globals* globals{};

using IdleTickFn = void(__fastcall*)(void*, void*);
using PageNameFn = const char*(__fastcall*)(void*, void*);
using RaceStartFn = int(__fastcall*)(void*, void*);
IdleTickFn realIdleTick{};

enum class Stage { Off, MainMenu, Loading, ToCar, Done };
volatile Stage stage = Stage::Off;
ULONGLONG menuSince = 0, startedAt = 0, readySince = 0, postedAt = 0;
int posts = 0;

bool OnMainMenu() {
    void* manager = *reinterpret_cast<void* const*>(game->pages);
    if(!manager || *reinterpret_cast<const int*>(globals->gameState) != 2) return false;
    const char* name = reinterpret_cast<PageNameFn>(game->pageName.at)(manager, nullptr);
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
    auto& mode = *reinterpret_cast<volatile int*>(game->gameModeSetting);
    const int was = mode, low = *reinterpret_cast<const int*>(game->gameModeMin), high = *reinterpret_cast<const int*>(game->gameModeMax);
    const int wanted = int(GetConfig().startMode);
    mode = wanted < low ? low : wanted > high ? high : wanted;
    *reinterpret_cast<volatile BYTE*>(game->leaveMenus) = 1;
    Log("start on track: game mode %d -> %d (%s; allowed %d..%d), starting", was, mode, wanted == 1 ? "practice" : "quick race", low, high);
    LogFlush();
    reinterpret_cast<RaceStartFn>(game->raceStart.at)(reinterpret_cast<void*>(game->raceStartThis), nullptr);
}

} // namespace

void InstallGameStart() noexcept {
    const Config& config = GetConfig();
    game = ForBuild(kGame);
    globals = ForBuild(build::kGlobals);
    if(!game || (!config.skipIntro && !config.startMode)) return;
    if(config.skipIntro) {
        const build::Site movie[] = {game->movieTest, game->movieClear};
        if(build::MatchesAll("skip intro", movie)) {
            *reinterpret_cast<volatile BYTE*>(game->movieFlag) = 0;
            Log("skip intro: intro videos off");
        } else {
            Log("skip intro: the menu loader is not the expected code; intro videos stay on");
        }
    }
    if(config.startMode) {
        MH_STATUS status = MH_ERROR_UNSUPPORTED_FUNCTION;
        const build::Site start[] = {game->idleTick, game->raceStart, game->pageName, game->leave, game->launchMode, game->launchLeave};
        if(globals->gameState && build::MatchesAll("start on track", start)) {
            const auto target = reinterpret_cast<void*>(game->idleTick.at);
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
    auto& pending = *reinterpret_cast<volatile int*>(game->request);
    const int state = *reinterpret_cast<const int*>(globals->gameState);
    const bool atMonitor = *reinterpret_cast<const BYTE*>(globals->monitorUp) != 0;
    const bool dropping = *reinterpret_cast<const BYTE*>(game->dropRequests) != 0;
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
            double(time - startedAt) / 1000, *reinterpret_cast<const int*>(game->gameModeSetting), posts);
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
    static const bool supported = [] {
        game = ForBuild(kGame);
        globals = ForBuild(build::kGlobals);
        return game && globals->gameState && build::Matches(game->pageName);
    }();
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
