#include "video_mode.h"
#include <MinHook.h>
#include <cstring>
#include <cstdio>
#include <initializer_list>

namespace rf1vr {
namespace {

// Steam 1.255. The caller has already enumerated and selected a display.
constexpr uintptr_t kValidateMode = 0x4912bc;
constexpr uintptr_t kVideoState = 0x77a920;
const uintptr_t fullscreenResume = 0x4914b0; // the stock mode-record path
const uintptr_t windowResume = 0x4914e6;     // dimensions are already in registers here
unsigned videoWidth, videoHeight, supportedFullscreenRefresh;
bool windowed{}, active{};

using FindMode = int(__thiscall*)(void*, int, int, int, int);
using GetMode = const int*(__thiscall*)(void*, int);
using AddMode = int(__thiscall*)(void*, int, int, int, int);

void MarkVideoOutcome(const wchar_t* name) {
    wchar_t path[MAX_PATH]{};
    if(swprintf_s(path, L"%ls\\%ls", GetConfig().logDir, name) <= 0) return;
    HANDLE file = CreateFileW(path, GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if(file != INVALID_HANDLE_VALUE) CloseHandle(file);
}

bool __cdecl SelectMode() {
    const Config& config = GetConfig();
    videoWidth = config.videoWidth;
    videoHeight = config.videoHeight;
    windowed = config.videoWindowed;
    auto modes = *reinterpret_cast<void* const*>(kVideoState + 0x04);
    const auto find = reinterpret_cast<FindMode>(0x6167d0);
    const auto get = reinterpret_cast<GetMode>(0x6167c0);
    const auto add = reinterpret_cast<AddMode>(0x616a00);
    if(!windowed && modes) {
        const auto formats = config.videoBits == 32 ? std::initializer_list<int>{8, 14, 15}
                                                    : std::initializer_list<int>{6, 5};
        const auto selectFullscreen = [&](int format, unsigned refresh) {
            const int index = find(modes, videoWidth, videoHeight, format, refresh);
            const int* selected = get(modes, index);
            if(!selected || selected[2] != int(videoWidth) || selected[3] != int(videoHeight) ||
               selected[5] != format || (refresh && selected[6] != int(refresh))) return false;
            *reinterpret_cast<int*>(0xaf6b44) = index;
            active = true;
            Log("video: selected fullscreen %ux%u %u bit @%d (game mode %d)", videoWidth, videoHeight,
                config.videoBits, selected[6], index);
            return true;
        };
        for(const int format : formats)
            if(selectFullscreen(format, config.videoRefresh)) return false;

        // gMotor omits some modes the driver reports. Add only a mode confirmed on this adapter.
        if(supportedFullscreenRefresh && *reinterpret_cast<const unsigned*>(kVideoState + 0x08) == config.videoAdapter) {
            const int format = *formats.begin();
            add(modes, videoWidth, videoHeight, format, supportedFullscreenRefresh);
            if(selectFullscreen(format, supportedFullscreenRefresh)) return false;
        }
    }
    if(!windowed) {
        windowed = true;
        Log("video: selected fullscreen mode unavailable in gMotor; using a window");
        MarkVideoOutcome(L"video-windowed-fallback.txt");
    }
    *reinterpret_cast<BYTE*>(0xaf6b58) = 1; // the game's WindowedMode
    active = true;
    if(modes) {
        // Register the window size so gMotor initialises its UI and viewports for it.
        const int format = *reinterpret_cast<const int*>(kVideoState + 0x20);
        add(modes, videoWidth, videoHeight, format, 0);
        const int index = find(modes, videoWidth, videoHeight, format, 0);
        const int* selected = get(modes, index);
        if(selected && selected[2] == int(videoWidth) && selected[3] == int(videoHeight) && selected[5] == format) {
            *reinterpret_cast<int*>(0xaf6b44) = index;
            Log("video: selected windowed %ux%u (game mode %d)", videoWidth, videoHeight, index);
            return false;
        }
        Log("video: could not register window dimensions in the game mode table");
    }
    Log("video: selected windowed %ux%u", videoWidth, videoHeight);
    return true;
}

__declspec(naked) void SelectModeHook() {
    __asm {
        pushfd
        pushad
        call SelectMode
        test al, al
        jz fullscreen
        popad
        popfd
        push ebx             // normally saved before the legacy validation branch
        mov esi, videoWidth
        mov edi, videoHeight
        mov ebx, 0ffh        // the game's desktop-format sentinel
        mov ebp, 60
        jmp dword ptr [windowResume]
    fullscreen:
        popad
        popfd
        push ebx
        jmp dword ptr [fullscreenResume]
    }
}

bool VideoSetupName(const char* text) {
    if(!text) return false;
    while(*text == ' ' || *text == '\t') ++text;
    const bool quoted = *text == '"';
    const char* start = text + (quoted ? 1 : 0);
    const char* end = quoted ? std::strchr(start, '"') : nullptr;
    if(!end) {
        // The unquoted filename itself contains a space.
        for(const char* part = start; *part; ++part) {
            if(_strnicmp(part, ".exe", 4) == 0) { end = part + 4; break; }
        }
        if(!end) return false;
    }
    for(const char* part = start; part < end; ++part)
        if(*part == '\\' || *part == '/') start = part + 1;
    constexpr char name[] = "rF Config.exe";
    return end - start == sizeof name - 1 && _strnicmp(start, name, sizeof name - 1) == 0;
}

} // namespace

void DetectFullscreenMode(IDirect3D9* api) noexcept {
    const auto& config = GetConfig();
    if(!api || !GetHost().supported || !config.videoWidth || config.videoWindowed || supportedFullscreenRefresh ||
       config.videoAdapter >= api->GetAdapterCount()) return;
    const auto format = config.videoBits == 32 ? D3DFMT_X8R8G8B8 : D3DFMT_R5G6B5;
    const UINT count = api->GetAdapterModeCount(config.videoAdapter, format);
    for(UINT index = 0; index < count; ++index) {
        D3DDISPLAYMODE mode{};
        if(SUCCEEDED(api->EnumAdapterModes(config.videoAdapter, format, index, &mode)) &&
           mode.Width == config.videoWidth && mode.Height == config.videoHeight && mode.RefreshRate &&
           (!config.videoRefresh || mode.RefreshRate == config.videoRefresh)) {
            supportedFullscreenRefresh = mode.RefreshRate;
            return;
        }
    }
}

void InstallVideoMode() noexcept {
    if(!GetHost().supported || !GetConfig().videoWidth) return;
    static const BYTE original[] = {0x8B, 0x0D, 0x38, 0x6B, 0xAF, 0x00, 0x3B, 0xCD};
    auto target = reinterpret_cast<void*>(kValidateMode);
    if(memcmp(target, original, sizeof original) != 0) {
        Log("video: legacy validation address did not match the supported startup");
        return;
    }
    auto result = MH_CreateHook(target, reinterpret_cast<void*>(&SelectModeHook), nullptr);
    if(result == MH_OK) result = MH_EnableHook(target);
    Log("video: launcher mode hook %s", MH_StatusToString(result));
}

bool ManagedWindowedVideo() noexcept { return active && windowed; }

void ApplyWindowedVideo(D3DPRESENT_PARAMETERS* params) noexcept {
    if(!ManagedWindowedVideo() || !params) return;
    params->BackBufferWidth = videoWidth;
    params->BackBufferHeight = videoHeight;
    params->Windowed = TRUE;
    params->FullScreen_RefreshRateInHz = 0;
}

void ApplyVideoSamples(IDirect3D9* api, UINT adapter, D3DDEVTYPE deviceType, D3DPRESENT_PARAMETERS* params) noexcept {
    const auto samples = GetConfig().videoSamples;
    if(!active || !params || samples == 0) return;
    auto format = params->BackBufferFormat;
    D3DDISPLAYMODE display{};
    if(format == D3DFMT_UNKNOWN && SUCCEEDED(api->GetAdapterDisplayMode(adapter, &display))) format = display.Format;
    const auto type = static_cast<D3DMULTISAMPLE_TYPE>(samples);
    if(FAILED(api->CheckDeviceMultiSampleType(adapter, deviceType, format, params->Windowed, type, nullptr)) ||
       (params->EnableAutoDepthStencil && FAILED(api->CheckDeviceMultiSampleType(adapter, deviceType,
           params->AutoDepthStencilFormat, params->Windowed, type, nullptr)))) return;
    params->MultiSampleType = type;
    params->MultiSampleQuality = 0;
    params->SwapEffect = D3DSWAPEFFECT_DISCARD;
}

bool BlocksVideoSetup(const char* application, const char* command) noexcept {
    if(!GetConfig().videoWidth || !GetHost().supported || (!VideoSetupName(application) && !VideoSetupName(command))) return false;
    MarkVideoOutcome(L"video-setup-blocked.txt");
    Log("video: blocked legacy Video Setup; the launcher will report the failed mode");
    LogFlush();
    return true;
}

} // namespace rf1vr
