#include "seat_panel.h"
#include "apps.h"
#include "live_bindings.h"
#define DIRECTINPUT_VERSION 0x0800
#include <dinput.h>
#include <MinHook.h>
#include <cstring>
#include <cwchar>
#include <iterator>
#include <algorithm>
#include <cmath>

// What rFactor must not see while the in-game seat panel is open (seat_panel.cpp decides: its keys,
// the open key in the cockpit, controller buttons and hats). rFactor reads the keyboard and its
// controllers through DirectInput 8 (the keyboard reader 0x4ADC80 polls GetDeviceState; controllers
// likewise), and the menus also through GetKeyboardState and window messages (window_focus.cpp).
//
// DirectInput's devices share one implementation, so its GetDeviceState and GetDeviceData are hooked
// where they live, found from a keyboard device made here once (ANSI and Unicode interfaces). In them:
//   keyboard (256-byte state): suppress panel keys, apply session bindings to state and events.
//   mouse: over an app, keep movement but withhold the buttons and wheel.
//   controllers (DIJOYSTATE / DIJOYSTATE2): while blocked, buttons read as up and hats as centred;
//     an Xbox controller (XInput, "IG_" in its device path) also keeps its sticks and triggers where
//     they were when the panel opened, so the triggers that size the HUD do not reach the pedals.
namespace rf1vr::panel {
namespace {

using GetStateFn = HRESULT(STDMETHODCALLTYPE*)(IDirectInputDevice8A*, DWORD, LPVOID);
using GetDataFn = HRESULT(STDMETHODCALLTYPE*)(IDirectInputDevice8A*, DWORD, LPDIDEVICEOBJECTDATA, LPDWORD, DWORD);
using KeyboardStateFn = BOOL(WINAPI*)(PBYTE);
GetStateFn realGetState[2]{};
GetDataFn realGetData[2]{};
KeyboardStateFn realKeyboardState{};
BYTE dikOf[256][2]{}; // DirectInput key codes of each virtual key (0 none)

enum Kind : BYTE { Unknown, Keyboard, Controller, XboxController, Mouse, Other };
struct Device {
    void* device;
    Kind kind;
    bool frozen;
    BYTE axes[32];  // DIJOYSTATE lX..rglSlider[2] when the panel opened (Xbox controllers)
    LONG steerMin, steerMax;
};
Device devices[24]{};
SRWLOCK devicesLock = SRWLOCK_INIT;

Device* Find(IDirectInputDevice8A* device) {
    AcquireSRWLockExclusive(&devicesLock);
    Device* found = nullptr;
    Device* empty = nullptr;
    for(Device& d : devices) {
        if(d.device == device) { found = &d; break; }
        if(!d.device && !empty) empty = &d;
    }
    if(!found && empty) {
        empty->device = device;
        empty->kind = Unknown;
        found = empty;
    }
    ReleaseSRWLockExclusive(&devicesLock);
    if(!found || found->kind != Unknown) return found;
    DIDEVCAPS caps{sizeof caps};
    Kind kind = Other;
    if(SUCCEEDED(device->GetCapabilities(&caps))) {
        const BYTE type = GET_DIDEVICE_TYPE(caps.dwDevType);
        if(type == DI8DEVTYPE_KEYBOARD) kind = Keyboard;
        else if(type == DI8DEVTYPE_MOUSE) kind = Mouse;
        else if(type != DI8DEVTYPE_SCREENPOINTER) kind = Controller;
    }
    if(kind == Controller) {
        DIPROPGUIDANDPATH path{};
        path.diph.dwSize = sizeof path;
        path.diph.dwHeaderSize = sizeof path.diph;
        path.diph.dwHow = DIPH_DEVICE;
        if(SUCCEEDED(device->GetProperty(DIPROP_GUIDANDPATH, &path.diph))) {
            _wcsupr_s(path.wszPath);
            if(wcsstr(path.wszPath, L"IG_")) kind = XboxController;
        }
    }
    const Config& config = GetConfig();
    if((kind == Controller || kind == XboxController) && config.steerGain > 1.f) {
        DIDEVICEINSTANCEA instance{sizeof instance};
        IDirectInputDevice8A* ansi = nullptr;
        if(SUCCEEDED(device->QueryInterface(IID_IDirectInputDevice8A, reinterpret_cast<void**>(&ansi)))) {
            ansi->GetDeviceInfo(&instance);
            ansi->Release();
        }
        if(IsEqualGUID(instance.guidInstance, config.steerDevice)) {
            DIPROPRANGE range{};
            range.diph.dwSize = sizeof range;
            range.diph.dwHeaderSize = sizeof range.diph;
            range.diph.dwHow = DIPH_BYOFFSET;
            range.diph.dwObj = config.steerAxis * sizeof(LONG);
            if(SUCCEEDED(device->GetProperty(DIPROP_RANGE, &range.diph)) && range.lMin < range.lMax &&
               range.lMin != DIPROPRANGE_NOMIN && range.lMax != DIPROPRANGE_NOMAX) {
                found->steerMin = range.lMin;
                found->steerMax = range.lMax;
                Log("steering input: axis %u, %ld..%ld, gain %.3f", config.steerAxis, range.lMin, range.lMax, config.steerGain);
            }
        }
    }
    found->kind = kind;
    static const char* names[] = {"unknown", "keyboard", "controller", "Xbox controller", "mouse", "other"};
    Log("input filter: device %p is a %s (type %02x)", static_cast<void*>(device), names[kind], unsigned(GET_DIDEVICE_TYPE(caps.dwDevType)));
    return found;
}

void MaskPanel(BYTE* state) {
    for(unsigned vk = 1; vk < 256; ++vk)
        if(BlocksKey(vk))
            for(BYTE dik : dikOf[vk])
                if(dik) state[dik] = 0;
}

bool BlockedDik(DWORD dik) {
    if(dik > 255) return false;
    for(unsigned vk = 1; vk < 256; ++vk)
        if((dikOf[vk][0] == dik || dikOf[vk][1] == dik) && BlocksKey(vk)) return true;
    return false;
}

void FilterController(Device& d, BYTE* data, DWORD size) {
    if(!BlocksControllers()) { d.frozen = false; return; }
    auto* state = reinterpret_cast<DIJOYSTATE*>(data);
    for(DWORD& pov : state->rgdwPOV) pov = 0xFFFFFFFF;
    memset(data + offsetof(DIJOYSTATE, rgbButtons), 0, size == sizeof(DIJOYSTATE2) ? 128 : 32);
    if(d.kind != XboxController) return;
    if(!d.frozen) {
        memcpy(d.axes, data, sizeof d.axes);
        d.frozen = true;
    }
    memcpy(data, d.axes, sizeof d.axes);
}

void ScaleSteering(const Device& device, BYTE* data) {
    if(device.steerMin >= device.steerMax) return;
    const Config& config = GetConfig();
    auto axis = reinterpret_cast<LONG*>(data + config.steerAxis * sizeof(LONG));
    const double center = (double(device.steerMin) + device.steerMax) * 0.5;
    const double value = center + (*axis - center) * config.steerGain;
    *axis = static_cast<LONG>(std::lround(std::clamp(value, double(device.steerMin), double(device.steerMax))));
}

template<int Wide> HRESULT STDMETHODCALLTYPE HookGetState(IDirectInputDevice8A* self, DWORD size, LPVOID data) {
    const HRESULT result = realGetState[Wide](self, size, data);
    if(FAILED(result) || !data) return result;
    const bool joystick = size == sizeof(DIJOYSTATE) || size == sizeof(DIJOYSTATE2);
    const bool mouse = (size == sizeof(DIMOUSESTATE) || size == sizeof(DIMOUSESTATE2)) && GetConfig().appsEdge;
    if(size == 256 || joystick || mouse) {
        if(Device* d = Find(self)) {
            if(d->kind == Keyboard && size == 256) {
                auto* state = static_cast<BYTE*>(data);
                bindings::FilterState(state,MaskPanel);
                if(apps::BlocksEscape()) state[DIK_ESCAPE] = 0;
            } else if(d->kind == Mouse && mouse && apps::PointerOver()) {
                constexpr auto wheel = offsetof(DIMOUSESTATE,lZ);
                memset(static_cast<BYTE*>(data)+wheel,0,size-wheel);
            } else if((d->kind == Controller || d->kind == XboxController) && joystick) {
                ScaleSteering(*d, static_cast<BYTE*>(data));
                FilterController(*d, static_cast<BYTE*>(data), size);
            }
        }
    }
    return result;
}

// Compact the caller's buffer, preserving its stride, timestamps and sequence numbers.
template<int Wide> HRESULT STDMETHODCALLTYPE HookGetData(IDirectInputDevice8A* self, DWORD objectSize, LPDIDEVICEOBJECTDATA events,
                                                         LPDWORD count, DWORD flags) {
    const HRESULT result = realGetData[Wide](self, objectSize, events, count, flags);
    if(FAILED(result) || !events || !count || !*count || objectSize < sizeof(DIDEVICEOBJECTDATA_DX3)) return result;
    if((flags & DIGDD_PEEK) && !GetConfig().appsEdge) return result;
    Device* d = Find(self);
    if(!d || (d->kind != Keyboard && !(d->kind == Mouse && apps::PointerOver()))) return result;
    auto* bytes = reinterpret_cast<BYTE*>(events);
    DWORD kept = 0;
    for(DWORD i = 0; i < *count; ++i) {
        auto* event = reinterpret_cast<DIDEVICEOBJECTDATA*>(bytes + size_t(i) * objectSize);
        if(d->kind == Keyboard) {
            const auto key = bindings::FilterEvent(event->dwOfs,(event->dwData & 128) != 0,
                                                    (flags & DIGDD_PEEK) != 0,event->dwTimeStamp);
            if(!key || BlockedDik(event->dwOfs) || (key == DIK_ESCAPE && apps::BlocksEscape())) continue;
            event->dwOfs = key;
        } else if(event->dwOfs == DIMOFS_Z || (event->dwOfs >= DIMOFS_BUTTON0 && event->dwOfs <= DIMOFS_BUTTON7)) continue;
        if(kept != i) memmove(bytes + size_t(kept) * objectSize, event, objectSize);
        ++kept;
    }
    *count = kept;
    return result;
}

BOOL WINAPI HookKeyboardState(PBYTE state) {
    const BOOL result = realKeyboardState(state);
    if(result && state)
        for(unsigned vk = 1; vk < 256; ++vk)
            if(BlocksKey(vk) || bindings::BlocksKey(vk) || (vk == VK_ESCAPE && apps::BlocksEscape())) state[vk] = 0;
    return result;
}

void MapKeys() {
    for(unsigned vk = 1; vk < 256; ++vk) {
        const UINT scan = MapVirtualKeyW(vk, MAPVK_VK_TO_VSC_EX);
        if(!scan) continue;
        dikOf[vk][0] = BYTE((scan & 0xFF) | ((scan >> 8) == 0xE0 ? 0x80 : 0));
    }
    dikOf[VK_SHIFT][0] = DIK_LSHIFT;  dikOf[VK_SHIFT][1] = DIK_RSHIFT;
    dikOf[VK_RETURN][0] = DIK_RETURN; dikOf[VK_RETURN][1] = DIK_NUMPADENTER;
    dikOf[VK_LSHIFT][0] = DIK_LSHIFT; dikOf[VK_RSHIFT][0] = DIK_RSHIFT;
}

bool Hook(void* target, void* detour, void** original) {
    MH_STATUS status = MH_CreateHook(target, detour, original);
    if(status == MH_ERROR_ALREADY_CREATED) return true; // ANSI and Unicode share it
    return status == MH_OK && MH_EnableHook(target) == MH_OK;
}

} // namespace

void InstallInputFilter() noexcept {
    MapKeys();
    HMODULE dinput = LoadLibraryExW(L"dinput8.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    using CreateFn = HRESULT(WINAPI*)(HINSTANCE, DWORD, REFIID, LPVOID*, LPUNKNOWN);
    const auto create = dinput ? reinterpret_cast<CreateFn>(GetProcAddress(dinput, "DirectInput8Create")) : nullptr;
    unsigned hooked = 0;
    void* states[2]{};
    for(int wide = 0; wide < 2 && create; ++wide) {
        IDirectInput8A* input = nullptr;
        if(FAILED(create(GetModuleHandleW(nullptr), DIRECTINPUT_VERSION, wide ? IID_IDirectInput8W : IID_IDirectInput8A,
                         reinterpret_cast<void**>(&input), nullptr)) || !input)
            continue;
        IDirectInputDevice8A* keyboard = nullptr;
        if(SUCCEEDED(input->CreateDevice(GUID_SysKeyboard, &keyboard, nullptr)) && keyboard) {
            void** table = *reinterpret_cast<void***>(keyboard);
            states[wide] = table[9];
            const bool state = Hook(table[9], wide ? reinterpret_cast<void*>(&HookGetState<1>) : reinterpret_cast<void*>(&HookGetState<0>),
                                    reinterpret_cast<void**>(&realGetState[wide]));
            const bool data = Hook(table[10], wide ? reinterpret_cast<void*>(&HookGetData<1>) : reinterpret_cast<void*>(&HookGetData<0>),
                                   reinterpret_cast<void**>(&realGetData[wide]));
            hooked += unsigned(state) + unsigned(data);
            keyboard->Release();
        }
        input->Release();
    }
    // Shared code: the Unicode interface's hooks were not made, so it goes through the ANSI ones.
    if(states[0] && states[0] == states[1]) { realGetState[1] = realGetState[0]; realGetData[1] = realGetData[0]; }
    const auto keyboardState = reinterpret_cast<void*>(GetProcAddress(GetModuleHandleW(L"user32.dll"), "GetKeyboardState"));
    const bool keys = keyboardState && Hook(keyboardState, reinterpret_cast<void*>(&HookKeyboardState), reinterpret_cast<void**>(&realKeyboardState));
    Log("input filter: %u DirectInput hooks (%s), GetKeyboardState %s", hooked,
        states[0] && states[0] == states[1] ? "ANSI and Unicode share them" : "ANSI and Unicode", keys ? "hooked" : "NOT hooked");
    if(hooked) bindings::Start();
}

} // namespace rf1vr::panel
