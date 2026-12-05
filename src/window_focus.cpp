#include "common.h"

// Keeps rFactor from noticing that its window lost focus (VR sessions; RF1VR_KEEP_ACTIVE=0 opts out).
//
// rFactor's window procedure (0x463A80, Steam 1.255):
//   WM_ACTIVATE / WA_INACTIVE (0x463AD4): in a realtime session (state 5) that is not multiplayer
//     it pauses the game (0x460BC0(1) on 0x779A08: pause flag [0x779A1C], "paused by focus"
//     [0xAE8EB2]); reactivation unpauses it.
//   WM_SETFOCUS / WM_KILLFOCUS set / clear [0x779C9D]; the keyboard reader (0x4ADC80) skips
//     GetDeviceState while it is clear.
// A headset player rarely has the game window focused, and test runs share the desktop, so VR
// sessions withhold both deactivations; every activation change is logged.
namespace rf1vr {
namespace {

HWND window{};
WNDPROC stockProc{};
bool unicode{};
unsigned withheld{};

LRESULT CALLBACK KeepActiveProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam) {
    switch(message) {
    case WM_ACTIVATE:
        if(LOWORD(wParam) == WA_INACTIVE) {
            if(++withheld <= 20) Log("window: WM_ACTIVATE inactive (withheld)");
            return 0;
        }
        Log("window: WM_ACTIVATE state %u minimized %u", unsigned(LOWORD(wParam)), unsigned(HIWORD(wParam) != 0));
        break;
    case WM_KILLFOCUS:
        if(++withheld <= 20) Log("window: WM_KILLFOCUS (withheld)");
        return 0;
    case WM_ACTIVATEAPP:
        Log("window: WM_ACTIVATEAPP active %u", unsigned(wParam != 0));
        break;
    default:
        break;
    }
    return unicode ? CallWindowProcW(stockProc, hwnd, message, wParam, lParam)
                   : CallWindowProcA(stockProc, hwnd, message, wParam, lParam);
}

} // namespace

void KeepWindowActive(HWND hwnd) noexcept {
    if(!hwnd || window || !GetConfig().keepActive) return;
    unicode = IsWindowUnicode(hwnd) != FALSE;
    const auto proc = reinterpret_cast<LONG_PTR>(&KeepActiveProc);
    stockProc = reinterpret_cast<WNDPROC>(unicode ? SetWindowLongPtrW(hwnd, GWLP_WNDPROC, proc)
                                                  : SetWindowLongPtrA(hwnd, GWLP_WNDPROC, proc));
    if(!stockProc) {
        Log("window: could not subclass %p (%lu); focus loss will pause the game", static_cast<void*>(hwnd), GetLastError());
        return;
    }
    window = hwnd;
    Log("window: %p subclassed (%s, stock procedure %p): focus loss is withheld", static_cast<void*>(hwnd),
        unicode ? "unicode" : "ansi", reinterpret_cast<void*>(stockProc));
}

} // namespace rf1vr
