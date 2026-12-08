#include "common.h"
#include "chase_camera.h"
#include "vr_screen.h"
#include "seat_panel.h"
#include "pad_rumble.h"
#include <MinHook.h>
#include <cstring>

// The game window (Steam 1.255): closing it, and focus loss in VR sessions.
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

constexpr uintptr_t gameState = 0x779A0C, pump = 0x464490, shutdown = 0x4622C0, shutdownThis = 0x779A08,
                    crtExit = 0x67649A, closeCheck = 0x463C0A, introPending = 0x85EF42;
constexpr int menus = 2; // game state [0x779A0C]: 2 the menus, 5 a session on the track, 7 shutting down
constexpr uintptr_t steward = 0xAF5728, stewardOpen = 0x120, writeSession = 0x48E990, writeResults = 0x48D9E0,
                    stewardCalls = 0x54E9B9;
constexpr uintptr_t replaySystem = 0x8715D0, endReplaySession = 0x442FF0, sessionEndCall = 0x460B7D, replayRule = 0x443034,
                    recordingOpen = 0x8715DC + 0xD88, recordReplays = 0x876094, saveAllReplays = 0x8760B8, sessionKind = 0x779A14,
                    sessionTime = 0x77A9A4;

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

int State() { return *reinterpret_cast<const volatile int*>(gameState); }

// SEH apart from anything with a destructor. False if the game's code faulted.
bool CallSteward(uintptr_t function) {
    __try {
        reinterpret_cast<ShutdownFn>(function)(reinterpret_cast<void*>(steward), nullptr);
        return true;
    } __except(EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

// Has rFactor write the results of the weekend so far, as leaving the track would.
void WriteResults() {
    if(!resultsInstalled) return;
    if(!*reinterpret_cast<const volatile int*>(steward + stewardOpen)) {
        Log("window: no results to write (the steward's results are closed)");
        return;
    }
    const ULONGLONG start = GetTickCount64();
    const bool written = CallSteward(writeSession) && CallSteward(writeResults);
    Log("window: %s (%llu ms)", written ? "rFactor wrote the session's results" : "writing the results faulted",
        GetTickCount64() - start);
    LogFlush();
}

bool CallEndReplay() {
    __try {
        reinterpret_cast<EndReplayFn>(endReplaySession)(reinterpret_cast<void*>(replaySystem), nullptr, 0);
        return true;
    } __except(EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

// Ends the session's replay as leaving the track would: saved or dropped by the profile's rule.
void SaveReplay(int state) {
    if(!replayInstalled || (state != 4 && state != 5)) return;
    const bool open = *reinterpret_cast<const volatile int*>(recordingOpen) != 0;
    if(!open) {
        Log("window: no replay to save (nothing is being recorded)");
        return;
    }
    const int kind = *reinterpret_cast<const volatile int*>(sessionKind);
    const bool record = *reinterpret_cast<const volatile int*>(recordReplays) != 0;
    const bool saveAll = *reinterpret_cast<const volatile BYTE*>(saveAllReplays) != 0;
    const double seconds = *reinterpret_cast<const volatile double*>(sessionTime);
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
        if(state == menus && !*reinterpret_cast<const volatile BYTE*>(introPending)) {
            Log("window: closing from the menus: the game's shutdown, then exit(0)");
            LogFlush();
            reinterpret_cast<ShutdownFn>(shutdown)(reinterpret_cast<void*>(shutdownThis), nullptr);
            Log("window: shutdown done");
            LogFlush();
            reinterpret_cast<ExitFn>(crtExit)(0); // does not return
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

LRESULT CALLBACK GameWindowProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam) {
    if(chase::HandleMouse(hwnd, message, wParam, lParam)) return 0;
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
        if(GetConfig().vr && panel::BlocksKey(unsigned(wParam))) {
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

bool Matches(uintptr_t address, const BYTE* expect, size_t size) {
    return memcmp(reinterpret_cast<const void*>(address), expect, size) == 0;
}

} // namespace

void InstallGameClose() noexcept {
    if(!GetHost().supported) return;
    static const BYTE pumpBytes[] = {0xA1, 0xA8, 0x8E, 0xAE, 0x00, 0x83, 0xEC, 0x1C, 0x53, 0x55, 0x56};   // mov eax,[0AE8EA8h]; sub esp,1Ch; ...
    static const BYTE shutdownBytes[] = {0xB8, 0x07, 0x00, 0x00, 0x00, 0x39, 0x41, 0x04, 0x74, 0x0E};    // mov eax,7; cmp [ecx+4],eax; je
    static const BYTE exitBytes[] = {0x8B, 0xFF, 0x55, 0x8B, 0xEC, 0x6A, 0x00, 0x6A, 0x00, 0xFF, 0x75, 0x08}; // exit(code): doexit(code, 0, 0)
    static const BYTE closeBytes[] = {0x83, 0x3D, 0x0C, 0x9A, 0x77, 0x00, 0x07};                          // WM_CLOSE: cmp [779A0Ch],7
    MH_STATUS status = MH_ERROR_UNSUPPORTED_FUNCTION;
    if(Matches(pump, pumpBytes, sizeof pumpBytes) && Matches(shutdown, shutdownBytes, sizeof shutdownBytes) &&
       Matches(crtExit, exitBytes, sizeof exitBytes) && Matches(closeCheck, closeBytes, sizeof closeBytes)) {
        const auto target = reinterpret_cast<void*>(pump);
        status = MH_CreateHook(target, reinterpret_cast<void*>(&HookPump), reinterpret_cast<void**>(&realPump));
        if(status == MH_OK) status = MH_EnableHook(target);
    }
    closeInstalled = status == MH_OK;
    Log("window close: %s", closeInstalled ? "Alt+F4 and the X button quit rFactor" : MH_StatusToString(status));
    if(!closeInstalled) return;
    // mov ecx,0AF5728h; call 48E990h; mov ecx,0AF5728h; call 48D9E0h (the game's own call site)
    static const BYTE callBytes[] = {0xB9, 0x28, 0x57, 0xAF, 0x00, 0xE8, 0xCD, 0xFF, 0xF3, 0xFF,
                                     0xB9, 0x28, 0x57, 0xAF, 0x00, 0xE8, 0x13, 0xF0, 0xF3, 0xFF};
    // push ebp; mov ebp,esp; and esp,..; push -1; push (handler): each one's frame
    static const BYTE sessionBytes[] = {0x55, 0x8B, 0xEC, 0x83, 0xE4, 0xC0, 0x6A, 0xFF, 0x68, 0x03, 0x78, 0x69, 0x00};
    static const BYTE resultsBytes[] = {0x55, 0x8B, 0xEC, 0x83, 0xE4, 0xF8, 0x6A, 0xFF, 0x68, 0xA7, 0x77, 0x69, 0x00};
    resultsInstalled = Matches(stewardCalls, callBytes, sizeof callBytes) &&
                       Matches(writeSession, sessionBytes, sizeof sessionBytes) &&
                       Matches(writeResults, resultsBytes, sizeof resultsBytes);
    Log("window close: %s", resultsInstalled ? "on the track, rFactor writes its results first"
                                             : "the game's results code is not as expected: an on-track close loses them");
    // push 0; mov ecx,8715D0h; call 442FF0h (the game's end of session, 0x460B7D)
    static const BYTE endCallBytes[] = {0x6A, 0x00, 0xB9, 0xD0, 0x15, 0x87, 0x00, 0xE8, 0x67, 0x24, 0xFE, 0xFF};
    // push -1; push (handler); mov eax,fs:[0]
    static const BYTE endReplayBytes[] = {0x6A, 0xFF, 0x68, 0xC9, 0x3D, 0x69, 0x00, 0x64, 0xA1, 0x00, 0x00, 0x00, 0x00};
    // cmp [8760B8h],bl; jne; cmp [779A14h],7: the rule's Save All Replay Sessions and race checks
    static const BYTE ruleBytes[] = {0x38, 0x1D, 0xB8, 0x60, 0x87, 0x00, 0x75, 0x0D, 0x83, 0x3D, 0x14, 0x9A, 0x77, 0x00, 0x07};
    replayInstalled = Matches(sessionEndCall, endCallBytes, sizeof endCallBytes) &&
                      Matches(endReplaySession, endReplayBytes, sizeof endReplayBytes) &&
                      Matches(replayRule, ruleBytes, sizeof ruleBytes);
    Log("window close: %s", replayInstalled ? "on the track, rFactor saves its replay first, as leaving the track would"
                                            : "the game's replay code is not as expected: an on-track close loses the replay");
}

void WatchGameWindow(HWND hwnd) noexcept {
    if(!hwnd || window) return;
    window = hwnd;
    if(!closeInstalled && !GetConfig().keepActive) return;
    unicode = IsWindowUnicode(hwnd) != FALSE;
    const auto proc = reinterpret_cast<LONG_PTR>(&GameWindowProc);
    stockProc = reinterpret_cast<WNDPROC>(unicode ? SetWindowLongPtrW(hwnd, GWLP_WNDPROC, proc)
                                                  : SetWindowLongPtrA(hwnd, GWLP_WNDPROC, proc));
    if(!stockProc) {
        Log("window: could not subclass %p (%lu); focus loss pauses the game and closing it does nothing",
            static_cast<void*>(hwnd), GetLastError());
        return;
    }
    Log("window: %p subclassed (%s, stock procedure %p): %s%s", static_cast<void*>(hwnd), unicode ? "unicode" : "ansi",
        reinterpret_cast<void*>(stockProc), closeInstalled ? "closing quits rFactor" : "closing does nothing",
        GetConfig().keepActive ? ", focus loss is withheld" : "");
}

HWND GameWindow() noexcept { return window; } // the device's focus window, subclassed or not

} // namespace rf1vr
