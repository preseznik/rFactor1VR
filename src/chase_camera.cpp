#include "chase_camera.h"
#include "common.h"
#include "seat_panel.h"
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

// Steam 1.255 isiLocalCam. Swingman uses the native yaw/pitch adjustments and radius limits.
constexpr uintptr_t updateCamera = 0x42c0f0, adjustYaw = 0x42bfb0, adjustPitch = 0x42eeb0, setRadius = 0x42efb0;
constexpr uintptr_t gameState = 0x779a0c, monitorOpen = 0x855e40;
constexpr uintptr_t selectCamera = 0x4276b0, drivingBindingReturn = 0x42a371;
constexpr uintptr_t playerVehicle = 0x87775c, allowSwingmanInPits = 0x875d2c;
constexpr int drivingCommand = 0xb, swingmanCommand = 0xe;
constexpr int lastDrivingCamera = 2, swingmanCamera = 3;
using UpdateFn = uintptr_t(__fastcall*)(void*, void*, uintptr_t, uintptr_t, uintptr_t, float, uintptr_t);
using SelectFn = int(__fastcall*)(const BYTE*, void*, int, int);
using RotateFn = void(__thiscall*)(void*, int, int, float);
using RadiusFn = void(__thiscall*)(void*, float);
using ReadPadFn = DWORD(WINAPI*)(DWORD, XINPUT_STATE*);
UpdateFn realUpdate{};
SelectFn realSelect{};
ReadPadFn readPad{};
ULONGLONG lastSwingmanFrame{};
bool mouseAnchored{};
POINT lastMouse{};
float mouseX{}, mouseY{}, wheel{};

bool Driving() {
    return *reinterpret_cast<const int*>(gameState) == 5 && *reinterpret_cast<const BYTE*>(monitorOpen) == 0;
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
                const auto player = *reinterpret_cast<const BYTE* const*>(playerVehicle);
                if(player && (*reinterpret_cast<const BYTE*>(allowSwingmanInPits) || !player[0x27a8]))
                    return realSelect(manager, edx, swingmanCommand, 0);
            }
        }
    }
    return realSelect(manager, edx, command, advance);
}

void ResetMouse() {
    mouseAnchored = false;
    mouseX = mouseY = wheel = 0;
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
        reinterpret_cast<RadiusFn>(setRadius)(camera, requested);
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
    if(!foreground || panelOpen || since > 150) ResetMouse();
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
    if(yaw != 0.f) reinterpret_cast<RotateFn>(adjustYaw)(camera, 1, 0, yaw * 5.f);
    if(pitch != 0.f && !config.chaseHorizontalOnly)
        reinterpret_cast<RotateFn>(adjustPitch)(camera, 1, 0, pitch * (config.chaseInvertVertical ? -5.f : 5.f));
}

uintptr_t __fastcall HookUpdate(void* camera, void* edx, uintptr_t position, uintptr_t orientation,
                                uintptr_t velocity, float step, uintptr_t flags) {
    const auto name = *reinterpret_cast<const char* const*>(static_cast<const BYTE*>(camera) + 4);
    if(Driving() && name && _stricmp(name, "SWINGMAN") == 0) UpdateOrbit(camera);
    return realUpdate(camera, edx, position, orientation, velocity, step, flags);
}

} // namespace

bool HandleMouse(HWND window, UINT message, WPARAM wParam, LPARAM lParam) noexcept {
    if(!realUpdate || (message != WM_MOUSEMOVE && message != WM_MOUSEWHEEL && message != WM_RBUTTONDOWN &&
                       message != WM_RBUTTONUP && message != WM_LBUTTONDOWN && message != WM_LBUTTONUP &&
                       message != WM_MOUSELEAVE && message != WM_KILLFOCUS)) return false;
    if(message == WM_MOUSELEAVE) {
        mouseAnchored = false;
        return false;
    }
    if(message == WM_KILLFOCUS || GetForegroundWindow() != window || !Driving() || GetTickCount64() - lastSwingmanFrame > 150 ||
       (GetConfig().vr && panel::BlocksControllers())) {
        ResetMouse();
        return false;
    }
    if(message == WM_MOUSEWHEEL) {
        wheel += static_cast<float>(GET_WHEEL_DELTA_WPARAM(wParam)) / WHEEL_DELTA;
        return true;
    }
    const POINT mouse{GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam)};
    const ChaseMouse mode = GetConfig().chaseMouse;
    const UINT button = mode == ChaseMouse::Left ? MK_LBUTTON : MK_RBUTTON;
    const bool orbiting = mode == ChaseMouse::Always || (wParam & button) != 0;
    if(message == WM_MOUSEMOVE && mouseAnchored && orbiting) {
        mouseX += static_cast<float>(mouse.x - lastMouse.x);
        mouseY += static_cast<float>(mouse.y - lastMouse.y);
    }
    if(!mouseAnchored && orbiting) {
        TRACKMOUSEEVENT tracking{sizeof tracking, TME_LEAVE, window, 0};
        TrackMouseEvent(&tracking);
    }
    mouseAnchored = orbiting;
    lastMouse = mouse;
    return false;
}

void Install() noexcept {
    if(!GetHost().supported) return;
    const Config& config = GetConfig();
    Log("chase settings: mouse mode %u, mouse %.2fx, stick %.2fx, invert vertical %d, horizontal only %d, max distance %.0f m",
        unsigned(config.chaseMouse), config.chaseMouseSensitivity, config.chaseStickSensitivity,
        config.chaseInvertVertical, config.chaseHorizontalOnly, config.chaseMaxDistance);
    const BYTE selectBytes[] = {0x51, 0x53, 0x55, 0x56, 0x57, 0x33, 0xff};
    const BYTE drivingCall[] = {0x57, 0x6a, 0x0b, 0xe8, 0x3f, 0xd3, 0xff, 0xff};
    auto* selector = reinterpret_cast<void*>(selectCamera);
    MH_STATUS cycleStatus = MH_ERROR_UNSUPPORTED_FUNCTION;
    if(std::memcmp(selector, selectBytes, sizeof selectBytes) == 0 &&
       std::memcmp(reinterpret_cast<const void*>(drivingBindingReturn - sizeof drivingCall), drivingCall, sizeof drivingCall) == 0) {
        cycleStatus = MH_CreateHook(selector, reinterpret_cast<void*>(&HookSelect), reinterpret_cast<void**>(&realSelect));
        if(cycleStatus == MH_OK) cycleStatus = MH_EnableHook(selector);
    }
    Log("driving camera cycle: %s", MH_StatusToString(cycleStatus));

    const BYTE updateBytes[] = {0x81, 0xec, 0xb4, 0x00, 0x00, 0x00, 0x56, 0x8b, 0xf1};
    auto* target = reinterpret_cast<void*>(updateCamera);
    if(std::memcmp(target, updateBytes, sizeof updateBytes) != 0) return;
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
