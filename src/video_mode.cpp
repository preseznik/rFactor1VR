#include "video_mode.h"
#include <MinHook.h>
#include <cstring>
#include <cstdio>
#include <initializer_list>

namespace rf1vr {
namespace {

// The game's video start-up, after it has enumerated and selected a display: the hook replaces its
// check of Config.ini's VideoGUID and VideoMode (which starts rF Config.exe on a mismatch) and
// resumes either in the stock path that reads the selected mode's record, or where the window is
// created with the dimensions already chosen. The video state object (+4 the mode table, +8 the
// adapter, +0x18..+0x24 width, height, format, refresh) is the same in both builds.
struct Game {
    build::Site validate;                     // hooked: mov ecx,[VideoGUID]; ...
    build::Site fullscreenResume, windowResume;
    bool windowOnStack;                       // the window path reads width, height, format and refresh from stack slots
    uintptr_t videoState, videoMode, windowedMode;
    build::Site findMode, getMode, addMode;   // the mode table's
};
constexpr Game kGame[build::Count] = {
    { // Steam 1.255: the window path takes width, height, format and refresh in esi, edi, ebx, ebp
        .validate = {0x4912BC, "8B 0D 38 6B AF 00 3B CD"},                // mov ecx,[0AF6B38h]; cmp ecx,ebp
        .fullscreenResume = {0x4914B0, "8B 0D 24 A9 77 00 BE 80 02 00 00"}, // mov ecx,[77A924h]; mov esi,280h
        .windowResume = {0x4914E6, "0F B6 05 58 6B AF 00 50 57 56"},        // movzx eax,[WindowedMode]; push eax; push edi; push esi
        .windowOnStack = false,
        .videoState = 0x77A920, .videoMode = 0xAF6B44, .windowedMode = 0xAF6B58,
        .findMode = {0x6167D0, "53 55 56 8D B1 20 01 00 00 57 8B CE"},
        .getMode = {0x6167C0, "81 C1 20 01 00 00"},
        .addMode = {0x616A00, "51 56 57 8B F9 8D B7 20 01 00 00 8B"},
    },
    { // 1.255 (2007): the window path reads them from [esp+14h], [esp+18h], [esp+0Ch], [esp+10h]
        .validate = {0x4798A1, "8B 0D 48 BF A6 00 85 C9 75 05"},          // mov ecx,[0A6BF48h]; test ecx,ecx; jne
        .fullscreenResume = {0x479AAF, "8D 54 24 10 52 8D 44 24 10 50"},  // the mode record into those slots
        .windowResume = {0x479AF3, "0F B6 0D 68 BF A6 00 8B 74 24 18 8B 7C 24 14"}, // movzx ecx,[WindowedMode]; mov esi,[esp+18h]; mov edi,[esp+14h]
        .windowOnStack = true,
        .videoState = 0x9943B8, .videoMode = 0xA6BF54, .windowedMode = 0xA6BF68,
        .findMode = {0x5C2FB0, "53 55 56 8D B1 20 01 00 00 57 8B CE"},
        .getMode = {0x5C2FA0, "81 C1 20 01 00 00"},
        .addMode = {0x5C31D0, "51 56 57 8B F9 8D B7 20 01 00 00 8B"},
    },
};
const Game* game{};
uintptr_t fullscreenResume, windowResume; // read by the naked hooks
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
    auto modes = *reinterpret_cast<void* const*>(game->videoState + 0x04);
    const auto find = reinterpret_cast<FindMode>(game->findMode.at);
    const auto get = reinterpret_cast<GetMode>(game->getMode.at);
    const auto add = reinterpret_cast<AddMode>(game->addMode.at);
    if(!windowed && modes) {
        const auto formats = config.videoBits == 32 ? std::initializer_list<int>{8, 14, 15}
                                                    : std::initializer_list<int>{6, 5};
        const auto selectFullscreen = [&](int format, unsigned refresh) {
            const int index = find(modes, videoWidth, videoHeight, format, refresh);
            const int* selected = get(modes, index);
            if(!selected || selected[2] != int(videoWidth) || selected[3] != int(videoHeight) ||
               selected[5] != format || (refresh && selected[6] != int(refresh))) return false;
            *reinterpret_cast<int*>(game->videoMode) = index;
            active = true;
            Log("video: selected fullscreen %ux%u %u bit @%d (game mode %d)", videoWidth, videoHeight,
                config.videoBits, selected[6], index);
            return true;
        };
        for(const int format : formats)
            if(selectFullscreen(format, config.videoRefresh)) return false;

        // gMotor omits some modes the driver reports. Add only a mode confirmed on this adapter.
        if(supportedFullscreenRefresh && *reinterpret_cast<const unsigned*>(game->videoState + 0x08) == config.videoAdapter) {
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
    *reinterpret_cast<BYTE*>(game->windowedMode) = 1; // the game's WindowedMode
    active = true;
    if(modes) {
        // Register the window size so gMotor initialises its UI and viewports for it.
        const int format = *reinterpret_cast<const int*>(game->videoState + 0x20);
        add(modes, videoWidth, videoHeight, format, 0);
        const int index = find(modes, videoWidth, videoHeight, format, 0);
        const int* selected = get(modes, index);
        if(selected && selected[2] == int(videoWidth) && selected[3] == int(videoHeight) && selected[5] == format) {
            *reinterpret_cast<int*>(game->videoMode) = index;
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

// 1.255 (2007): the window path's width, height, format and refresh go into its stack slots
// (offsets from esp once ebx is pushed, as at the resume point).
__declspec(naked) void SelectModeHookStack() {
    __asm {
        pushfd
        pushad
        call SelectMode
        test al, al
        jz fullscreen
        popad
        popfd
        push ebx             // saved before the validation branch, as in the stock code
        push eax
        mov eax, videoWidth
        mov dword ptr [esp + 18h], eax  // [esp+14h] once eax is popped
        mov eax, videoHeight
        mov dword ptr [esp + 1Ch], eax  // [esp+18h]
        mov dword ptr [esp + 10h], 0FFh // [esp+0Ch]: the game's desktop-format sentinel
        mov dword ptr [esp + 14h], 60   // [esp+10h]: refresh
        pop eax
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
    if(!api || !ForBuild(kGame) || !config.videoWidth || config.videoWindowed || supportedFullscreenRefresh ||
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
    game = ForBuild(kGame);
    if(!game || !GetConfig().videoWidth) return;
    const build::Site sites[] = {game->validate, game->fullscreenResume, game->windowResume, game->findMode, game->getMode,
                                 game->addMode};
    if(!build::MatchesAll("video", sites)) {
        Log("video: the game's video start-up is not the expected code; the launcher's mode is not applied");
        game = nullptr;
        return;
    }
    fullscreenResume = game->fullscreenResume.at;
    windowResume = game->windowResume.at;
    auto target = reinterpret_cast<void*>(game->validate.at);
    auto result = MH_CreateHook(target, game->windowOnStack ? reinterpret_cast<void*>(&SelectModeHookStack)
                                                            : reinterpret_cast<void*>(&SelectModeHook), nullptr);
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
    if(!GetConfig().videoWidth || !ForBuild(kGame) || (!VideoSetupName(application) && !VideoSetupName(command))) return false;
    MarkVideoOutcome(L"video-setup-blocked.txt");
    Log("video: blocked legacy Video Setup; the launcher will report the failed mode");
    LogFlush();
    return true;
}

} // namespace rf1vr
