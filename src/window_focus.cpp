#include "common.h"
#include "chase_camera.h"
#include "vr_screen.h"
#include "seat_panel.h"
#include "apps.h"
#include "live_bindings.h"
#include "pad_rumble.h"
#include <MinHook.h>
#include <commctrl.h>
#include <dwmapi.h>
#include <cstring>

// The game window: closing it, and focus loss in VR sessions. Addresses below are Steam 1.255's;
// each build's are in kGame.
//
// rFactor's window procedure (0x463A80):
//   WM_CLOSE (0x463C0A) is ignored unless the game is already shutting down (state [0x779A0C] 7),
//     so Alt+F4 and the window's X button do nothing: the game quits only through its menus.
//   WM_ACTIVATE / WA_INACTIVE (0x463AD4): in a realtime session (state 5) that is not multiplayer
//     it pauses the game (0x460BC0(1) on 0x779A08: pause flag [0x779A1C], "paused by focus"
//     [0xAE8EB2]); reactivation unpauses it.
//   WM_SETFOCUS / WM_KILLFOCUS set / clear [0x779C9D]; the keyboard reader (0x4ADC80) skips
//     GetDeviceState while it is clear.
//
// Closing: the window is subclassed whenever the renderer runs on a supported build. WM_CLOSE,
// WM_SYSKEYDOWN F4 with Alt (the stock procedure swallows it, so Windows never turns it into a
// close), and Alt+F4 held while the game window is in front (in case the keyboard is read
// exclusively and no message comes) ask for a close; the next message pump (0x464490, __thiscall
// on 0x779CA0, called between frames by every game loop) then quits. In the menus (state 2) the
// way the game's own Exit does: the shutdown 0x4622C0 (__thiscall on 0x779A08: state 7, every
// subsystem saved and released) and the C runtime's exit(0) (0x67649A), as WinMain's caller does
// after the main loop (0x679C16). On the track that shutdown crashes, so there the VR session is
// ended and the process with it, once the session's replay and results are saved.
//
// Replay: leaving the track ends the session through 0x460B70 (__thiscall on 0x779A08, in state 4
// or 5), which first calls the replay system's end of session, 0x442FF0(false) (__thiscall on
// 0x8715D0, one stack argument, ret 4; the call at 0x460B7D), then the steward's 0x48E990. That
// end of session applies the profile's own rule: a hotlap is saved with Record Hotlaps; the
// recording (ReplayFridge\Replays\_vcr*.tmp, frames only) becomes "<track> <n>.Vcr",
// header first (0x4418E0 -> 0x43D300), when the session is a race ([0x779A14] 7) or Save All Replay
// Sessions ([0x8760B8], a byte) is on, the session ran over 5 seconds ([0x77A9A4]) and Record
// Replays ([0x876094]) is on; otherwise it is dropped. An on-track close makes the same call, so a
// closed race keeps its replay exactly when leaving the track would have.
//
// Results: rFactor's steward (0xAF5728) keeps the weekend's results in a stream ([+0x120] set while
// it is open) and writes UserData\LOG\Results\<date>.xml when the player leaves the track. Before an
// on-track close ends the process, the game's own pair of calls (as at 0x54E9B9, the end of a
// multiplayer race) is made: 0x48E990 adds the current session ([+0x113] set while it is not yet
// written), 0x48D9E0 closes the stream and writes the file if the session ran over 5 seconds. Both
// are __thiscall on the steward, no arguments.
//
// Keys (VR sessions): the in-game seat panel's keys while it is open (seat_panel.cpp) are withheld
// from the game's window procedure too, with the characters they make.
//
// Focus (VR sessions; RF1VR_KEEP_ACTIVE=0 opts out): a headset player rarely has the game window
// focused, and test runs share the desktop, so VR sessions withhold both deactivations; every
// activation change is logged.
namespace rf1vr {
namespace {

struct Game {
    uintptr_t gameState, shutdownThis, introPending;
    build::Site pump, shutdown, crtExit, closeCheck;          // closing
    uintptr_t steward;
    build::Site stewardCalls, writeSession, writeResults;      // its results, on an on-track close
    uintptr_t replaySystem, recordingOpen, recordReplays, saveAllReplays, sessionKind, sessionTime;
    build::Site sessionEndCall, endReplaySession, replayRule; // its replay, on an on-track close
};
constexpr Game kGame[build::Count] = {
    { // Steam 1.255
        .gameState = 0x779A0C, .shutdownThis = 0x779A08, .introPending = 0x85EF42,
        .pump = {0x464490, "A1 A8 8E AE 00 83 EC 1C 53 55 56"},             // mov eax,[0AE8EA8h]; sub esp,1Ch; ...
        .shutdown = {0x4622C0, "B8 07 00 00 00 39 41 04 74 0E"},             // mov eax,7; cmp [ecx+4],eax; je
        .crtExit = {0x67649A, "8B FF 55 8B EC 6A 00 6A 00 FF 75 08"},        // exit(code): doexit(code, 0, 0)
        .closeCheck = {0x463C0A, "83 3D 0C 9A 77 00 07"},                    // WM_CLOSE: cmp [779A0Ch],7
        .steward = 0xAF5728,
        // mov ecx,0AF5728h; call 48E990h; mov ecx,0AF5728h; call 48D9E0h (the game's own call site)
        .stewardCalls = {0x54E9B9, "B9 28 57 AF 00 E8 CD FF F3 FF B9 28 57 AF 00 E8 13 F0 F3 FF"},
        // push ebp; mov ebp,esp; and esp,..; push -1; push (handler): each one's frame
        .writeSession = {0x48E990, "55 8B EC 83 E4 C0 6A FF 68 03 78 69 00"},
        .writeResults = {0x48D9E0, "55 8B EC 83 E4 F8 6A FF 68 A7 77 69 00"},
        .replaySystem = 0x8715D0, .recordingOpen = 0x8715DC + 0xD88, .recordReplays = 0x876094, .saveAllReplays = 0x8760B8,
        .sessionKind = 0x779A14, .sessionTime = 0x77A9A4,
        .sessionEndCall = {0x460B7D, "6A 00 B9 D0 15 87 00 E8 67 24 FE FF"},  // push 0; mov ecx,8715D0h; call 442FF0h
        .endReplaySession = {0x442FF0, "6A FF 68 C9 3D 69 00 64 A1 00 00 00 00"}, // push -1; push (handler); mov eax,fs:[0]
        // cmp [8760B8h],bl; jne; cmp [779A14h],7: the rule's Save All Replay Sessions and race checks
        .replayRule = {0x443034, "38 1D B8 60 87 00 75 0D 83 3D 14 9A 77 00 07"},
    },
    { // 1.255 (2007): the same code but for the shutdown's and the replay end's prologues
        .gameState = 0x986964, .shutdownThis = 0x986960, .introPending = 0x6FD230,
        .pump = {0x453220, "A1 0C 6A 98 00 83 EC 1C 53 55 56"},             // mov eax,[986A0Ch]; sub esp,1Ch; ...
        .shutdown = {0x451430, "56 8B F1 83 7E 04 07 74 07 6A 07"},          // push esi; mov esi,ecx; cmp [esi+4],7; je; push 7
        .crtExit = {0x620EE1, "6A 00 6A 00 FF 74 24 0C E8 11 FF FF FF"},     // exit(code): doexit(code, 0, 0)
        .closeCheck = {0x452B2C, "83 3D 64 69 98 00 07"},                    // WM_CLOSE: cmp [986964h],7
        .steward = 0x993230,
        .stewardCalls = {0x51545E, "B9 30 32 99 00 E8 78 23 F6 FF B9 30 32 99 00 E8 FE 14 F6 FF"},
        .writeSession = {0x4777E0, "55 8B EC 83 E4 C0 81 EC 70 01 00 00"},
        .writeResults = {0x476970, "55 8B EC 83 E4 F8 81 EC 14 03 00 00"},
        .replaySystem = 0x70F0F8, .recordingOpen = 0x70F104 + 0xD88, .recordReplays = 0x713BBC, .saveAllReplays = 0x713BE0,
        .sessionKind = 0x98696C, .sessionTime = 0x994440,
        .sessionEndCall = {0x44FB0D, "6A 00 B9 F8 F0 70 00 E8 A7 EC FE FF"},  // push 0; mov ecx,70F0F8h; call 43E7C0h
        .endReplaySession = {0x43E7C0, "81 EC 30 02 00 00 53 33 DB"},         // sub esp,230h; push ebx; xor ebx,ebx
        .replayRule = {0x43E7F3, "38 1D E0 3B 71 00 75 0D 83 3D 6C 69 98 00 07"},
    },
};
const Game* game{};
constexpr unsigned stewardOpen = 0x120;
constexpr int menus = 2; // game state [0x779A0C]: 2 the menus, 5 a session on the track, 7 shutting down

HWND window{};
WNDPROC stockProc{};
bool unicode{};
unsigned withheld{};
bool swallowChar{};
bool closeInstalled{};
bool resultsInstalled{}; // the steward's results calls are as expected
bool replayInstalled{};  // the replay system's end of session is as expected
volatile LONG closeRequested{}; // 1 asked, 2 closing

using PumpFn = int(__fastcall*)(void*, void*);
using ShutdownFn = void(__fastcall*)(void*, void*);
using ExitFn = void(__cdecl*)(int);
using EndReplayFn = void(__fastcall*)(void*, void*, int); // __thiscall with one argument
PumpFn realPump{};

int State() { return *reinterpret_cast<const volatile int*>(game->gameState); }

// SEH apart from anything with a destructor. False if the game's code faulted.
bool CallSteward(uintptr_t function) {
    __try {
        reinterpret_cast<ShutdownFn>(function)(reinterpret_cast<void*>(game->steward), nullptr);
        return true;
    } __except(EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

// Has rFactor write the results of the weekend so far, as leaving the track would.
void WriteResults() {
    if(!resultsInstalled) return;
    if(!*reinterpret_cast<const volatile int*>(game->steward + stewardOpen)) {
        Log("window: no results to write (the steward's results are closed)");
        return;
    }
    const ULONGLONG start = GetTickCount64();
    const bool written = CallSteward(game->writeSession.at) && CallSteward(game->writeResults.at);
    Log("window: %s (%llu ms)", written ? "rFactor wrote the session's results" : "writing the results faulted",
        GetTickCount64() - start);
    LogFlush();
}

bool CallEndReplay() {
    __try {
        reinterpret_cast<EndReplayFn>(game->endReplaySession.at)(reinterpret_cast<void*>(game->replaySystem), nullptr, 0);
        return true;
    } __except(EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

// Ends the session's replay as leaving the track would: saved or dropped by the profile's rule.
void SaveReplay(int state) {
    if(!replayInstalled || (state != 4 && state != 5)) return;
    const bool open = *reinterpret_cast<const volatile int*>(game->recordingOpen) != 0;
    if(!open) {
        Log("window: no replay to save (nothing is being recorded)");
        return;
    }
    const int kind = *reinterpret_cast<const volatile int*>(game->sessionKind);
    const bool record = *reinterpret_cast<const volatile int*>(game->recordReplays) != 0;
    const bool saveAll = *reinterpret_cast<const volatile BYTE*>(game->saveAllReplays) != 0;
    const double seconds = *reinterpret_cast<const volatile double*>(game->sessionTime);
    const bool saves = record && (kind == 7 || saveAll) && seconds > 5.0;
    Log("window: ending the replay (session %d%s, %.0f s; Record Replays %d, Save All Replay Sessions %d): rFactor %s it",
        kind, kind == 7 ? ", a race" : "", seconds, record ? 1 : 0, saveAll ? 1 : 0, saves ? "saves" : "drops");
    LogFlush();
    const ULONGLONG start = GetTickCount64();
    const bool ended = CallEndReplay();
    Log("window: %s (%llu ms)", ended ? "rFactor ended the replay" : "ending the replay faulted", GetTickCount64() - start);
    LogFlush();
}

void RequestClose(const char* how) {
    if(InterlockedCompareExchange(&closeRequested, 1, 0) != 0) return;
    Log("window: %s (game state %d): rFactor quits at the next message pump", how, State());
    LogFlush();
}

bool AltF4Held() {
    if(!window || GetForegroundWindow() != window) return false;
    return (GetAsyncKeyState(VK_F4) & 0x8000) && (GetAsyncKeyState(VK_MENU) & 0x8000);
}

int __fastcall HookPump(void* self, void* edx) {
    if(closeInstalled && closeRequested == 0 && State() != 7 && AltF4Held()) RequestClose("Alt+F4");
    if(closeRequested == 1 && InterlockedCompareExchange(&closeRequested, 2, 1) == 1) {
        const int state = State();
        // The game also reports state 2 during the intro. Its menu shutdown can fault in the movie thread.
        if(state == menus && !*reinterpret_cast<const volatile BYTE*>(game->introPending)) {
            Log("window: closing from the menus: the game's shutdown, then exit(0)");
            LogFlush();
            reinterpret_cast<ShutdownFn>(game->shutdown.at)(reinterpret_cast<void*>(game->shutdownThis), nullptr);
            Log("window: shutdown done");
            LogFlush();
            reinterpret_cast<ExitFn>(game->crtExit.at)(0); // does not return
        }
        // Elsewhere (on the track, loading) the game's shutdown crashes releasing the session
        // (0x609AC7 under 0x46236B): the game itself always unloads the track first. Quit as a
        // killed process would, after ending the VR session; the launcher restores its files.
        Log("window: closing in game state %d: %sthe process ends", state,
            GetConfig().vr ? "the VR session ends, then " : "");
        SaveReplay(state); // as the game's own end of session: the replay, then the results
        WriteResults();
        LogFileOpens("as rFactor closes"); // TerminateProcess skips the ExitProcess hook
        rumble::Stop();
        vr::Shutdown();
        LogFlush();
        TerminateProcess(GetCurrentProcess(), 0);
    }
    return realPump(self, edx);
}

// The realtime view covers the client area and receives the clicks itself.
LRESULT CALLBACK ViewProc(HWND view, UINT message, WPARAM key, LPARAM point, UINT_PTR id, DWORD_PTR) {
    if(message == WM_NCDESTROY) RemoveWindowSubclass(view, ViewProc, id);
    if(message == WM_SETCURSOR && chase::HandleMouse(window,message,key,point)) return TRUE;
    if(message == WM_MOUSELEAVE || message == WM_CANCELMODE || message == WM_CAPTURECHANGED) {
        if(GetConfig().appsEdge) apps::Message(message,key,point);
        chase::HandleMouse(window,message,key,point);
    }
    if(message >= WM_MOUSEFIRST && message <= WM_MOUSELAST) {
        LPARAM client = point;
        if(message != WM_MOUSEWHEEL && message != WM_MOUSEHWHEEL) {
            POINT p{static_cast<short>(LOWORD(point)),static_cast<short>(HIWORD(point))};
            MapWindowPoints(view,window,&p,1);
            client = MAKELPARAM(p.x,p.y);
        }
        if(GetConfig().appsEdge && apps::Message(message,key,client)) return 0;
        if(chase::HandleMouse(window,message,key,client)) return 0;
    }
    return DefSubclassProc(view,message,key,point);
}

LRESULT CALLBACK GameWindowProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam) {
    if(GetConfig().appsEdge && apps::Message(message, wParam, lParam)) return 0;
    if(chase::HandleMouse(hwnd, message, wParam, lParam)) return message == WM_SETCURSOR ? TRUE : 0;
    const bool keepActive = GetConfig().keepActive;
    switch(message) {
    case WM_CLOSE:
        if(closeInstalled && State() != 7) {
            RequestClose("WM_CLOSE");
            return 0;
        }
        break;
    case WM_SYSKEYDOWN: // the stock procedure swallows it, so Alt+F4 never becomes SC_CLOSE
        if(closeInstalled && wParam == VK_F4 && (lParam & (1 << 29)) && State() != 7) {
            RequestClose("Alt+F4");
            return 0;
        }
        break;
    case WM_KEYDOWN:
    case WM_KEYUP:
        if((GetConfig().vr && panel::BlocksKey(unsigned(wParam))) ||
           (GetConfig().appsEdge && bindings::BlocksKey(unsigned(wParam)))) {
            swallowChar = message == WM_KEYDOWN;
            return 0;
        }
        swallowChar = false;
        break;
    case WM_CHAR:
        if(swallowChar) {
            swallowChar = false;
            return 0;
        }
        break;
    case WM_ACTIVATE:
        if(!keepActive) break;
        if(LOWORD(wParam) == WA_INACTIVE) {
            if(++withheld <= 20) Log("window: WM_ACTIVATE inactive (withheld)");
            return 0;
        }
        Log("window: WM_ACTIVATE state %u minimized %u", unsigned(LOWORD(wParam)), unsigned(HIWORD(wParam) != 0));
        break;
    case WM_KILLFOCUS:
        if(!keepActive) break;
        if(++withheld <= 20) Log("window: WM_KILLFOCUS (withheld)");
        return 0;
    case WM_ACTIVATEAPP:
        if(keepActive) Log("window: WM_ACTIVATEAPP active %u", unsigned(wParam != 0));
        break;
    default:
        break;
    }
    return unicode ? CallWindowProcW(stockProc, hwnd, message, wParam, lParam)
                   : CallWindowProcA(stockProc, hwnd, message, wParam, lParam);
}

// On the showroom UI thread only, keep the D3D window drawable but cloaked.
// HCBT_CREATEWND fires before the HWND is usable by DWM. WM_CREATE is early
// enough to cloak before the first ShowWindow.
LRESULT CALLBACK ShowroomWindow(int code, WPARAM target, LPARAM data) {
    if(code == HC_ACTION) {
        const auto& message = *reinterpret_cast<CWPSTRUCT*>(data);
        if(message.message == WM_CREATE && !(GetWindowLongW(message.hwnd, GWL_STYLE) & WS_CHILD)) {
            const auto ex = GetWindowLongW(message.hwnd, GWL_EXSTYLE);
            SetWindowLongW(message.hwnd, GWL_EXSTYLE, (ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW);
            const BOOL cloak = TRUE;
            const auto hr = DwmSetWindowAttribute(message.hwnd, DWMWA_CLOAK, &cloak, sizeof(cloak));
            Log("showroom: background window %p, cloak %08lx", message.hwnd, hr);
        }
    }
    return CallNextHookEx(nullptr, code, target, data);
}

LRESULT CALLBACK ShowroomFocus(int code, WPARAM target, LPARAM data) {
    if(code == HCBT_ACTIVATE || code == HCBT_SETFOCUS) return 1;
    return CallNextHookEx(nullptr, code, target, data);
}

BOOL WINAPI IgnoreForeground(HWND) { return FALSE; }

} // namespace

void InstallGameClose() noexcept {
    if(GetConfig().showroomPreview) {
        const DWORD thread = GetCurrentThreadId();
        if(!SetWindowsHookExW(WH_CBT, ShowroomFocus, nullptr, thread) ||
           !SetWindowsHookExW(WH_CALLWNDPROC, ShowroomWindow, nullptr, thread))
            Log("showroom: could not install window hooks (%lu)", GetLastError());
        auto foreground = reinterpret_cast<void*>(&SetForegroundWindow);
        auto status = MH_CreateHook(foreground, reinterpret_cast<void*>(&IgnoreForeground), nullptr);
        if(status == MH_OK) status = MH_EnableHook(foreground);
        Log("showroom: foreground guard %s", MH_StatusToString(status));
    }
    game = ForBuild(kGame);
    if(!game) return;
    MH_STATUS status = MH_ERROR_UNSUPPORTED_FUNCTION;
    const build::Site closing[] = {game->pump, game->shutdown, game->crtExit, game->closeCheck};
    if(build::MatchesAll("window close", closing)) {
        const auto target = reinterpret_cast<void*>(game->pump.at);
        status = MH_CreateHook(target, reinterpret_cast<void*>(&HookPump), reinterpret_cast<void**>(&realPump));
        if(status == MH_OK) status = MH_EnableHook(target);
    }
    closeInstalled = status == MH_OK;
    Log("window close: %s", closeInstalled ? "Alt+F4 and the X button quit rFactor" : MH_StatusToString(status));
    if(!closeInstalled) return;
    const build::Site results[] = {game->stewardCalls, game->writeSession, game->writeResults};
    resultsInstalled = build::MatchesAll("window close, results", results);
    Log("window close: %s", resultsInstalled ? "on the track, rFactor writes its results first"
                                             : "the game's results code is not as expected: an on-track close loses them");
    const build::Site replay[] = {game->sessionEndCall, game->endReplaySession, game->replayRule};
    replayInstalled = build::MatchesAll("window close, replay", replay);
    Log("window close: %s", replayInstalled ? "on the track, rFactor saves its replay first, as leaving the track would"
                                            : "the game's replay code is not as expected: an on-track close loses the replay");
}

void WatchGameWindow(HWND hwnd) noexcept {
    if(!hwnd || window) return;
    window = hwnd;
    if(!closeInstalled && !GetConfig().keepActive && !GetConfig().appsEdge) return;
    unicode = IsWindowUnicode(hwnd) != FALSE;
    const auto proc = reinterpret_cast<LONG_PTR>(&GameWindowProc);
    stockProc = reinterpret_cast<WNDPROC>(unicode ? SetWindowLongPtrW(hwnd, GWLP_WNDPROC, proc)
                                                  : SetWindowLongPtrA(hwnd, GWLP_WNDPROC, proc));
    if(!stockProc) {
        Log("window: could not subclass %p (%lu); focus loss pauses the game and closing it does nothing",
            static_cast<void*>(hwnd), GetLastError());
        return;
    }
    if(HWND view=FindWindowExW(hwnd,nullptr,L"CUBERealtime",nullptr))
        if(!SetWindowSubclass(view,ViewProc,1,0)) Log("window: could not route realtime mouse input");
    Log("window: %p subclassed (%s, stock procedure %p): %s%s", static_cast<void*>(hwnd), unicode ? "unicode" : "ansi",
        reinterpret_cast<void*>(stockProc), closeInstalled ? "closing quits rFactor" : "closing does nothing",
        GetConfig().keepActive ? ", focus loss is withheld" : "");
}

HWND GameWindow() noexcept { return window; } // the device's focus window, subclassed or not

} // namespace rf1vr
