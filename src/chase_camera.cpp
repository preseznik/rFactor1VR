#include "chase_camera.h"
#include "common.h"
#include "seat_panel.h"
#include "apps.h"
#include <MinHook.h>
#include <Xinput.h>
#include <intrin.h>
#include <windowsx.h>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <utility>

namespace rf1vr::chase {
namespace {

// isiLocalCam (the vtable's slots 6, 4 and 3 are its update, yaw and pitch steps). Swingman uses
// the native yaw/pitch adjustments and radius limits. The camera (+4 its name, +0x3C its mode,
// +0x80/+0x84 the radius limits, +0xB4 the radius), the camera manager (+0x0C the active camera,
// +0x1C the attached one) and the vehicle's in-pits byte (+0x27A8) are the same in both builds.
struct Game {
    build::Site update, adjustYaw, adjustPitch, setRadius;
    build::Site select;       // the camera manager's command handler
    build::Site drivingCall;  // its call for the Driving Cameras binding: push 1; push 0Bh; call
    uintptr_t playerVehicle, allowSwingmanInPits;
    build::Site commands, readMouse;
    uintptr_t mouseMotion;
};
constexpr Game kGame[build::Count] = {
    { // Steam 1.255 (vtable 0x6A8650)
        .update = {0x42C0F0, "81 EC B4 00 00 00 56 8B F1"},
        .adjustYaw = {0x42BFB0, "83 EC 08 83 7C 24 10 01 D9 05 94 81"},
        .adjustPitch = {0x42EEB0, "83 EC 08 83 7C 24 10 01 D9 05 88 30"},
        .setRadius = {0x42EFB0, "51 D9 44 24 08 D9 99 B4 00 00 00"},
        .select = {0x4276B0, "51 53 55 56 57 33 FF"},
        .drivingCall = {0x42A369, "57 6A 0B E8 3F D3 FF FF"},
        .playerVehicle = 0x87775C, .allowSwingmanInPits = 0x875D2C,
        .commands = {0x42A2F0, "81 EC 84 00 00 00 55 8B E9 80 7D 24 00"},
        .readMouse = {0x42A841, "8B 35 D0 D6 AF 00 8B 3D D4 D6 AF 00"},
        .mouseMotion = 0xAFD6D0,
    },
    { // 1.255 (2007) (vtable 0x6452F8): the rotation steps keep no frame, the radius setter clamps without one
        .update = {0x423450, "81 EC B4 00 00 00 56 8B F1"},
        .adjustYaw = {0x423370, "83 7C 24 08 01 D9 05 54 4E 64 00 56"},
        .adjustPitch = {0x425C90, "83 7C 24 08 01 D9 05 20 F8 63 00 56"},
        .setRadius = {0x425D50, "D9 44 24 04 D9 99 B4 00 00 00"},
        .select = {0x41FB70, "53 55 56 57 6A 00 8B F1"},
        .drivingCall = {0x421C4E, "56 6A 0B E8 1A DF FF FF"},
        .playerVehicle = 0x715284, .allowSwingmanInPits = 0x713854,
        .commands = {0x421BF0, "81 EC 80 00 00 00 55 8B E9 80 7D 24 00"},
        .readMouse = {0x4220F3, "8B 15 D8 0E A7 00 A1 DC 0E A7 00"},
        .mouseMotion = 0xA70ED8,
    },
};
const Game* game{};
const build::Globals* globals{};
uintptr_t drivingBindingReturn{};
constexpr int drivingCommand = 0xb, swingmanCommand = 0xe;
constexpr int lastDrivingCamera = 2, swingmanCamera = 3;
using UpdateFn = uintptr_t(__fastcall*)(void*, void*, uintptr_t, uintptr_t, uintptr_t, float, uintptr_t);
using SelectFn = int(__fastcall*)(const BYTE*, void*, int, int);
using RotateFn = void(__thiscall*)(void*, int, int, float);
using RadiusFn = void(__thiscall*)(void*, float);
using ReadPadFn = DWORD(WINAPI*)(DWORD, XINPUT_STATE*);
UpdateFn realUpdate{};
SelectFn realSelect{};
int (__fastcall* realCommands)(BYTE*, void*){};
ReadPadFn readPad{};
ULONGLONG lastSwingmanFrame{};
bool dragging{}, freeMove{};
int cursorShows{};
POINT lastMouse{};
float mouseX{}, mouseY{}, wheel{};

bool Driving() {
    return *reinterpret_cast<const int*>(globals->gameState) == 5 && *reinterpret_cast<const BYTE*>(globals->monitorUp) == 0;
}

int __fastcall HookSelect(const BYTE* manager, void* edx, int command, int advance) {
    // This call site handles the resolved Driving Cameras binding. The same selector also
    // handles internal camera changes, which must keep their original sequence.
    if(command == drivingCommand && advance == 1 &&
       reinterpret_cast<uintptr_t>(_ReturnAddress()) == drivingBindingReturn && Driving()) {
        const auto attached = *reinterpret_cast<const BYTE* const*>(manager + 0x1c);
        const auto active = *reinterpret_cast<const BYTE* const*>(manager + 0x0c);
        if(attached && active == attached) {
            const int mode = *reinterpret_cast<const int*>(attached + 0x3c);
            if(mode == swingmanCamera) return realSelect(manager, edx, drivingCommand, 0);
            if(mode == lastDrivingCamera) {
                const auto player = *reinterpret_cast<const BYTE* const*>(game->playerVehicle);
                if(player && (*reinterpret_cast<const BYTE*>(game->allowSwingmanInPits) || !player[0x27a8]))
                    return realSelect(manager, edx, swingmanCommand, 0);
            }
        }
    }
    return realSelect(manager, edx, command, advance);
}

void ResetMouse() {
    dragging = false;
    mouseX = mouseY = wheel = 0;
}

bool PointerBusy() {
    const Config& config = GetConfig();
    return (config.appsEdge && apps::PointerOver()) || (config.vr && panel::BlocksControllers());
}

// Free Move (+45h) reads accumulated mouse motion relative to the camera
// manager's previous sample (+60h, +64h). Supply only the displacement
// since the right click, leaving sensitivity and keyboard movement to rFactor.
int __fastcall HookCommands(BYTE* manager, void* edx) {
    const bool driving = Driving();
    if(driving) {
        POINT sample;
        std::memcpy(&sample, reinterpret_cast<const void*>(game->mouseMotion), sizeof sample);
        if(freeMove && dragging) {
            if(PointerBusy() || GetForegroundWindow() != GameWindow() || !(GetKeyState(VK_RBUTTON) & 0x8000))
                ResetMouse();
            sample.x -= LONG(std::exchange(mouseX, 0.f));
            sample.y -= LONG(std::exchange(mouseY, 0.f));
        }
        std::memcpy(manager+0x60, &sample, sizeof sample);
    }
    const int result = realCommands(manager, edx);
    const bool active = driving && manager[0x45] == 1;
    if(active != freeMove) ResetMouse();
    freeMove = active;
    return result;
}

bool MouseCamera() {
    return freeMove || (realUpdate && GetTickCount64() - lastSwingmanFrame <= 150);
}

// ShowCursor is a per-thread counter. Undo only the increments we made to
// counter rFactor hiding the cursor on track. Menus manage their own cursor.
void RestoreCursorCount() {
    while(cursorShows > 0) {
        ShowCursor(FALSE);
        --cursorShows;
    }
}

float CameraAxis(SHORT raw) {
    const float value = std::clamp(raw / 32767.f, -1.f, 1.f);
    const float deadZone = XINPUT_GAMEPAD_RIGHT_THUMB_DEADZONE / 32767.f;
    return std::copysign(std::max(0.f, (std::abs(value) - deadZone) / (1.f - deadZone)), value);
}

void UpdateZoom(void* camera, float detents, float maxDistance) {
    if(detents == 0.f && maxDistance == 0.f) return;
    auto* data = static_cast<BYTE*>(camera);
    auto& radius = *reinterpret_cast<float*>(data + 0xb4);
    const float requested = radius * std::pow(0.88f, std::clamp(detents, -60.f, 60.f));
    if(maxDistance == 0.f) {
        reinterpret_cast<RadiusFn>(game->setRadius.at)(camera, requested);
        return;
    }
    // Replace the far limit on the current side of the car and retain the native near limit.
    const float minimum = *reinterpret_cast<const float*>(data + 0x80);
    const float maximum = *reinterpret_cast<const float*>(data + 0x84);
    if(!std::isfinite(minimum) || !std::isfinite(maximum) || minimum > maximum || !std::isfinite(radius)) return;
    if(radius < 0.f) radius = std::clamp(requested, std::min(maximum, -maxDistance), maximum);
    else radius = std::clamp(requested, minimum, std::max(minimum, maxDistance));
}

void UpdateOrbit(void* camera) {
    const ULONGLONG now = GetTickCount64();
    const ULONGLONG since = now - std::exchange(lastSwingmanFrame, now);
    const float elapsed = std::min(since, 50ULL) * .001f;
    const HWND window = GameWindow();
    const bool foreground = window && window == GetForegroundWindow();
    const Config& config = GetConfig();
    const bool panelOpen = config.vr && panel::BlocksControllers();
    if(dragging && (!foreground || since > 150 || PointerBusy() || !(GetKeyState(VK_RBUTTON) & 0x8000))) ResetMouse();
    UpdateZoom(camera, std::exchange(wheel, 0.f), config.chaseMaxDistance);
    if(panelOpen || (!foreground && !(config.vr && config.keepActive))) return;

    const float radiansPerPixel = .006f * config.chaseMouseSensitivity;
    float yaw = std::exchange(mouseX, 0.f) * radiansPerPixel;
    float pitch = std::exchange(mouseY, 0.f) * radiansPerPixel;
    for(DWORD i = 0; readPad && i < XUSER_MAX_COUNT; ++i) {
        XINPUT_STATE state{};
        if(readPad(i, &state) != ERROR_SUCCESS) continue;
        yaw += CameraAxis(state.Gamepad.sThumbRX) * elapsed * 2.4f * config.chaseStickSensitivity;
        pitch -= CameraAxis(state.Gamepad.sThumbRY) * elapsed * 1.6f * config.chaseStickSensitivity;
        break;
    }
    // Scale the input passed to the native rotation steps, which also enforce their own limits.
    if(yaw != 0.f) reinterpret_cast<RotateFn>(game->adjustYaw.at)(camera, 1, 0, yaw * 5.f);
    if(pitch != 0.f && !config.chaseHorizontalOnly)
        reinterpret_cast<RotateFn>(game->adjustPitch.at)(camera, 1, 0, pitch * (config.chaseInvertVertical ? -5.f : 5.f));
}

uintptr_t __fastcall HookUpdate(void* camera, void* edx, uintptr_t position, uintptr_t orientation,
                                uintptr_t velocity, float step, uintptr_t flags) {
    const auto name = *reinterpret_cast<const char* const*>(static_cast<const BYTE*>(camera) + 4);
    if(!freeMove && Driving() && name && _stricmp(name, "SWINGMAN") == 0) UpdateOrbit(camera);
    return realUpdate(camera, edx, position, orientation, velocity, step, flags);
}

} // namespace

// Run on the window thread each frame, including when the mouse is stationary.
// rFactor hides the pointer when switching from the monitor to the car.
void UpdateCursor() noexcept {
    const HWND window = GameWindow();
    if(!globals || !globals->gameState || !window || GetForegroundWindow() != window || !Driving()) {
        ResetMouse();
        RestoreCursorCount();
        return;
    }
    if(dragging && (!MouseCamera() || PointerBusy() ||
                    !(GetKeyState(VK_RBUTTON) & 0x8000))) ResetMouse();

    CURSORINFO info{sizeof info};
    RECT client{};
    if(!GetCursorInfo(&info) || !GetClientRect(window, &client)) return;
    POINT point = info.ptScreenPos;
    if(!ScreenToClient(window, &point) || !PtInRect(&client, point) ||
       GetAncestor(WindowFromPoint(info.ptScreenPos), GA_ROOT) != window) {
        ResetMouse();
        RestoreCursorCount();
        return;
    }
    if(dragging) {
        if(info.hCursor) SetCursor(nullptr);
        return;
    }
    static const HCURSOR arrow = LoadCursor(nullptr, IDC_ARROW);
    // SetCursor changes the shape, not the ShowCursor count. Reusing the
    // returned CURSORINFO fails on WOW64 because cbSize can come back zero.
    if(info.hCursor != arrow) SetCursor(arrow);
    if(!(info.flags & CURSOR_SHOWING) && !(info.flags & CURSOR_SUPPRESSED) && cursorShows < 8) {
        if(ShowCursor(TRUE) <= 0) ++cursorShows;
        else ShowCursor(FALSE);
    }
}

bool HandleMouse(HWND window, UINT message, WPARAM wParam, LPARAM lParam) noexcept {
    if(!globals || !globals->gameState) return false;
    switch(message) {
    case WM_KILLFOCUS:
    case WM_MOUSELEAVE:
    case WM_CANCELMODE:
    case WM_CAPTURECHANGED:
    case WM_RBUTTONUP:
        ResetMouse();
        if(message == WM_KILLFOCUS || message == WM_MOUSELEAVE) RestoreCursorCount();
        else UpdateCursor();
        return false;
    case WM_SETCURSOR:
        if(LOWORD(lParam) != HTCLIENT || GetForegroundWindow() != window || !Driving()) return false;
        UpdateCursor();
        return true;
    case WM_RBUTTONDOWN:
    case WM_RBUTTONDBLCLK:
    case WM_MOUSEMOVE:
    case WM_MOUSEWHEEL:
        break;
    default:
        return false;
    }

    if(!MouseCamera() || !(wParam & MK_RBUTTON) || GetForegroundWindow() != window || !Driving() || PointerBusy()) {
        ResetMouse();
        // Free Move wraps the native cursor at the edges. Leave it available for the app bar.
        return freeMove && message == WM_MOUSEMOVE && Driving();
    }
    // Require a fresh press. Entering the window with a button
    // already held, or moving off an app, must not jump the camera.
    if(message == WM_RBUTTONDOWN || message == WM_RBUTTONDBLCLK) {
        ResetMouse();
        dragging = true;
        lastMouse = {GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam)};
        // UpdateCursor checks the client area each frame. Tracking the parent
        // here sends WM_MOUSELEAVE as soon as the pointer is over CUBERealtime.
        SetCursor(nullptr);
    } else if(!freeMove && dragging && message == WM_MOUSEWHEEL) {
        wheel += static_cast<float>(GET_WHEEL_DELTA_WPARAM(wParam)) / WHEEL_DELTA;
        return true;
    } else if(dragging && message == WM_MOUSEMOVE) {
        const POINT mouse{GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam)};
        mouseX += static_cast<float>(mouse.x - lastMouse.x);
        mouseY += static_cast<float>(mouse.y - lastMouse.y);
        lastMouse = mouse;
    }
    return freeMove && message == WM_MOUSEMOVE;
}

void Install() noexcept {
    game = ForBuild(kGame);
    globals = ForBuild(build::kGlobals);
    if(!game || !globals->gameState) return;
    const Config& config = GetConfig();
    Log("chase settings: hold right mouse button, mouse %.2fx, stick %.2fx, invert vertical %d, horizontal only %d, max distance %.0f m",
        config.chaseMouseSensitivity, config.chaseStickSensitivity,
        config.chaseInvertVertical, config.chaseHorizontalOnly, config.chaseMaxDistance);
    drivingBindingReturn = game->drivingCall.at + 8;
    auto* selector = reinterpret_cast<void*>(game->select.at);
    MH_STATUS cycleStatus = MH_ERROR_UNSUPPORTED_FUNCTION;
    const build::Site cycle[] = {game->select, game->drivingCall};
    if(build::MatchesAll("driving camera cycle", cycle)) {
        cycleStatus = MH_CreateHook(selector, reinterpret_cast<void*>(&HookSelect), reinterpret_cast<void**>(&realSelect));
        if(cycleStatus == MH_OK) cycleStatus = MH_EnableHook(selector);
    }
    Log("driving camera cycle: %s", MH_StatusToString(cycleStatus));

    const build::Site commands[] = {game->commands, game->readMouse};
    if(build::MatchesAll("Free Move mouse", commands)) {
        auto* entry = reinterpret_cast<void*>(game->commands.at);
        auto result = MH_CreateHook(entry, reinterpret_cast<void*>(&HookCommands), reinterpret_cast<void**>(&realCommands));
        if(result == MH_OK) result = MH_EnableHook(entry);
        Log("Free Move mouse: %s", MH_StatusToString(result));
    }

    const build::Site orbit[] = {game->update, game->adjustYaw, game->adjustPitch, game->setRadius};
    if(!build::MatchesAll("chase camera", orbit)) return;
    auto* target = reinterpret_cast<void*>(game->update.at);
    MH_STATUS status = MH_CreateHook(target, reinterpret_cast<void*>(&HookUpdate), reinterpret_cast<void**>(&realUpdate));
    if(status == MH_OK) status = MH_EnableHook(target);
    if(status != MH_OK) realUpdate = nullptr;
    if(realUpdate) {
        HMODULE xinput = LoadLibraryExW(L"xinput1_4.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if(xinput) readPad = reinterpret_cast<ReadPadFn>(GetProcAddress(xinput, "XInputGetState"));
    }
    Log("chase camera: %s, XInput %s", MH_StatusToString(status), readPad ? "ready" : "unavailable");
}

} // namespace rf1vr::chase
