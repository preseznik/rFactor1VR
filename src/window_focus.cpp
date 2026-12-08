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
// ended and the process with it.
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

HWND window{};
WNDPROC stockProc{};
bool unicode{};
unsigned withheld{};
bool swallowChar{};
bool closeInstalled{};
volatile LONG closeRequested{}; // 1 asked, 2 closing

using PumpFn = int(__fastcall*)(void*, void*);
using ShutdownFn = void(__fastcall*)(void*, void*);
using ExitFn = void(__cdecl*)(int);
PumpFn realPump{};

int State() { return *reinterpret_cast<const volatile int*>(gameState); }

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
