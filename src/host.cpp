#include "common.h"
#include "game_build.h"
#include <bcrypt.h>
#include <shlobj.h>
#include <algorithm>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <cwchar>
#include <iterator>
#include <mutex>

namespace rf1vr {
namespace {

bool EnvFlag(const wchar_t* name) {
    wchar_t value[8]{};
    const DWORD n = GetEnvironmentVariableW(name, value, 8);
    return n == 1 && value[0] == L'1';
}

unsigned EnvNumber(const wchar_t* name, unsigned fallback) {
    wchar_t value[16]{};
    const DWORD n = GetEnvironmentVariableW(name, value, 16);
    if(!n || n >= 16) return fallback;
    wchar_t* end{};
    const unsigned long parsed = wcstoul(value, &end, 10);
    return end && *end == 0 ? static_cast<unsigned>(parsed) : fallback;
}

// "a,b,c" decimal numbers (invariant: '.' decimal point); false unless all `count` parse.
bool EnvFloats(const wchar_t* name, float* out, int count) {
    wchar_t text[96]{};
    const DWORD n = GetEnvironmentVariableW(name, text, 96);
    if(!n || n >= 96) return false;
    float values[5]{};
    if(count > 5) return false;
    wchar_t* cursor = text;
    for(int i = 0; i < count; ++i) {
        wchar_t* end{};
        values[i] = wcstof(cursor, &end);
        if(end == cursor || !std::isfinite(values[i])) return false;
        if(i + 1 < count) {
            if(*end != L',') return false;
            cursor = end + 1;
        } else if(*end) {
            return false;
        }
    }
    for(int i = 0; i < count; ++i) out[i] = values[i];
    return true;
}

template<size_t N> void EnvText(const wchar_t* name, wchar_t (&out)[N]) {
    const DWORD n = GetEnvironmentVariableW(name, out, DWORD(N));
    if(!n || n >= N) out[0] = 0;
}

// RF1VR_PANEL_KEYS: ten virtual-key codes (open, up, down, back, forward, left, right, smaller, larger,
// page), the first five bound, none twice and none of the panel's own Enter / Esc / Backspace or a
// modifier; anything else keeps the defaults (Tab, the arrows, none, none, -, +, H), as GRIDAUTOSPORTVR.
void PanelKeys(unsigned (&keys)[10]) {
    static constexpr unsigned defaults[10] = {VK_TAB, VK_UP, VK_DOWN, VK_LEFT, VK_RIGHT, 0, 0, VK_OEM_MINUS, VK_OEM_PLUS, 'H'};
    std::copy(std::begin(defaults), std::end(defaults), keys);
    wchar_t text[96]{};
    const DWORD n = GetEnvironmentVariableW(L"RF1VR_PANEL_KEYS", text, 96);
    if(!n || n >= 96) return;
    unsigned v[10]{};
    wchar_t* cursor = text;
    for(int i = 0; i < 10; ++i) {
        wchar_t* end{};
        const unsigned long value = wcstoul(cursor, &end, 10);
        if(end == cursor || value > 254 || (i < 9 ? *end != L',' : *end != 0)) return;
        v[i] = unsigned(value);
        cursor = end + 1;
    }
    for(int i = 0; i < 10; ++i) {
        if(!v[i]) { if(i < 5) return; continue; }
        if(v[i] == VK_RETURN || v[i] == VK_ESCAPE || v[i] == VK_BACK || v[i] == VK_SHIFT || v[i] == VK_CONTROL || v[i] == VK_MENU ||
           v[i] == VK_LSHIFT || v[i] == VK_RSHIFT || v[i] == VK_LWIN || v[i] == VK_RWIN)
            return;
        for(int j = 0; j < i; ++j)
            if(v[j] == v[i]) return;
    }
    std::copy(std::begin(v), std::end(v), keys);
}

// RF1VR_PANEL_PAD: thirteen hex masks (XINPUT_GAMEPAD buttons, 10000 / 20000 the triggers, 0 none).
void PanelPad(unsigned long (&pad)[13]) {
    static constexpr unsigned long defaults[13] = {0x0040, 0x0001, 0x0002, 0x0004, 0x0008, 0x0100, 0x0200,
                                                   0x10000, 0x20000, 0x4000, 0x1000, 0x2000, 0x8000};
    std::copy(std::begin(defaults), std::end(defaults), pad);
    wchar_t text[160]{};
    const DWORD n = GetEnvironmentVariableW(L"RF1VR_PANEL_PAD", text, 160);
    if(!n || n >= 160) return;
    unsigned long v[13]{};
    wchar_t* cursor = text;
    for(int i = 0; i < 13; ++i) {
        wchar_t* end{};
        v[i] = wcstoul(cursor, &end, 16);
        if(end == cursor || v[i] > 0x3FFFF || (i < 12 ? *end != L',' : *end != 0)) return;
        cursor = end + 1;
    }
    std::copy(std::begin(v), std::end(v), pad);
}

Config LoadConfig() {
    Config c{};
    c.active = EnvFlag(L"RF1VR_ACTIVE");
    if(!c.active) return c;
    c.on12 = EnvFlag(L"RF1VR_D3D9ON12");
    c.windowVsync = EnvFlag(L"RF1VR_WINDOW_VSYNC");
    c.vr = EnvFlag(L"RF1VR_VR");
    c.softLighting = EnvFlag(L"RF1VR_SOFT_LIGHTING");
    c.detailedShadows = EnvFlag(L"RF1VR_DETAILED_SHADOWS");
    if(EnvFloats(L"RF1VR_MATERIALS", c.materialStrength, 4)) {
        c.materials = true;
        for(auto& value : c.materialStrength) {
            if(value < 0 || value > 100) c.materials = false;
            value *= .01f;
        }
        c.sceneHdr = c.materials && EnvFlag(L"RF1VR_SCENE_HDR");
    }
    if(c.vr) c.on12 = true;
    const auto percent = [](const wchar_t* name) {
        const unsigned n = EnvNumber(name,0);
        return n <= 100 ? n * .01f : 0.f;
    };
    const auto weatherMode = EnvNumber(L"RF1VR_WEATHER",0);
    c.raceSky = EnvFlag(L"RF1VR_RACE_SKY");
    if(c.on12 && !c.raceSky) {
        const unsigned minutes = EnvNumber(L"RF1VR_VISUAL_TIME",1440);
        if(minutes < 1440) c.visualTime = int(minutes);
    }
    if(c.on12 && weatherMode && weatherMode < RF_SKY_COUNT) {
        c.weather = weatherMode;
        if(!c.raceSky && weatherMode >= RF_SKY_GOLDEN && EnvFlag(L"RF1VR_PRESET_TIME")) c.visualTime = RF_SKY_AUTO;
        float v[5]{};
        if(EnvFloats(L"RF1VR_CLOUDS",v,5)) {
            auto percentValue = [](float x) { return int(std::clamp(x,0.f,200.f)); };
            c.clouds = {percentValue(v[0]),percentValue(v[1]),std::max(50,percentValue(v[2])),
                        percentValue(v[3]),int(std::clamp(v[4],0.f,2.f))};
        }
        c.scattering = percent(L"RF1VR_SCATTERING");
        c.layeredSky = EnvFlag(L"RF1VR_LAYERED_SKY");
        if(weatherMode != 1) c.cloudShadows = percent(L"RF1VR_CLOUD_SHADOWS");
        if(c.materials) c.skyReflections = percent(L"RF1VR_SKY_REFLECTIONS");
    }
    if(c.materials) {
        c.roadGrain = percent(L"RF1VR_ROAD_GRAIN");
        c.metallicPaint = percent(L"RF1VR_METALLIC_PAINT");
    }
    if(c.on12) {
        c.headlights = percent(L"RF1VR_HEADLIGHTS");
        c.nightLighting = percent(L"RF1VR_NIGHT_LIGHTING");
        if(c.materials) {
            c.sceneReflections = percent(L"RF1VR_SCENE_REFLECTIONS");
            c.wetRoad = percent(L"RF1VR_WET_ROAD");
        }
    }
    if(c.detailedShadows) c.shadowSoftness = percent(L"RF1VR_SHADOW_SOFTNESS");
    if(c.sceneHdr) {
        c.hdrBloom = percent(L"RF1VR_HDR_BLOOM");
        c.emissive = percent(L"RF1VR_EMISSIVE");
    }
    c.dumpImage = EnvFlag(L"RF1VR_DUMP_IMAGE");
    c.traceFrame = EnvNumber(L"RF1VR_TRACE_FRAME", 0);
    c.traceFrames = EnvNumber(L"RF1VR_TRACE_COUNT", 1);
    if(c.traceFrames == 0 || c.traceFrames > 16) c.traceFrames = 1;
    auto list = [](const wchar_t* name, unsigned (&out)[8], unsigned& count) {
        wchar_t text[128]{};
        const DWORD n = GetEnvironmentVariableW(name, text, 128);
        if(!n || n >= 128) return;
        wchar_t* cursor = text;
        while(*cursor && count < 8) {
            wchar_t* end{};
            const unsigned long value = wcstoul(cursor, &end, 10);
            if(end == cursor) break;
            if(value) out[count++] = static_cast<unsigned>(value);
            cursor = *end == L',' ? end + 1 : end;
        }
    };
    list(L"RF1VR_SHOT_FRAMES", c.shotFrames, c.shotCount);
    list(L"RF1VR_SHOT_SECONDS", c.shotSeconds, c.shotSecondCount);
    if(c.vr && EnvFlag(L"RF1VR_DEPTH_PROBE")) {
        if(GetEnvironmentVariableW(L"RF1VR_DEPTH_FRAMES", nullptr, 0) > 1)
            list(L"RF1VR_DEPTH_FRAMES", c.depthFrames, c.depthFrameCount);
        else
            c.depthFrames[c.depthFrameCount++] = 30; // allow the cockpit to settle
    }
    c.showroomPreview = EnvNumber(L"RF1VR_SHOWROOM_PREVIEW", 0) != 0;
    wchar_t video[80]{};
    EnvText(L"RF1VR_VIDEO_MODE", video);
    unsigned adapter{}, width{}, height{}, refresh{}, bits{}, windowed{}, samples{};
    if(swscanf_s(video, L"%u,%u,%u,%u,%u,%u,%u", &adapter, &width, &height, &refresh, &bits, &windowed, &samples) == 7 &&
       adapter < 32 && width >= 640 && width <= 7680 && height >= 480 && height <= 4320 && refresh <= 1000 &&
       (bits == 16 || bits == 32) && windowed <= 1 && (samples == 0 || samples == 2 || samples == 4 || samples == 8)) {
        c.videoAdapter = adapter;
        c.videoWidth = width;
        c.videoHeight = height;
        c.videoRefresh = refresh;
        c.videoBits = bits;
        c.videoWindowed = windowed != 0;
        c.videoSamples = samples;
    }
    c.traceSecond = EnvNumber(L"RF1VR_TRACE_SECOND", 0);
    c.raceWatch = EnvFlag(L"RF1VR_RACE_WATCH");
    c.fullDump = EnvFlag(L"RF1VR_FULL_DUMP");
    c.fileOpens = EnvFlag(L"RF1VR_FILE_OPENS");
    c.crashTest = EnvNumber(L"RF1VR_CRASH_TEST", 0);
    c.keepActive = c.showroomPreview || EnvNumber(L"RF1VR_KEEP_ACTIVE", c.vr ? 1 : 0) != 0;
    c.shadowsOnce = EnvNumber(L"RF1VR_SHADOWS_ONCE", 1) != 0;
    c.rearviewOnce = EnvNumber(L"RF1VR_REARVIEW_ONCE", 1) != 0;
    c.mirror = EnvNumber(L"RF1VR_MIRROR", 1) != 0;
    c.chaseMouseSensitivity = std::clamp(EnvNumber(L"RF1VR_CHASE_MOUSE_SENS", 100), 25u, 300u) / 100.f;
    c.chaseStickSensitivity = std::clamp(EnvNumber(L"RF1VR_CHASE_STICK_SENS", 100), 25u, 300u) / 100.f;
    c.chaseInvertVertical = EnvFlag(L"RF1VR_CHASE_INVERT_Y");
    c.chaseHorizontalOnly = EnvFlag(L"RF1VR_CHASE_HORIZONTAL");
    c.chaseMaxDistance = static_cast<float>(std::min(EnvNumber(L"RF1VR_CHASE_MAX_M", 0), 100u));
    c.recenterKey = EnvNumber(L"RF1VR_RECENTER_KEY", VK_DELETE) & 0xFF;
    c.recenterMods = EnvNumber(L"RF1VR_RECENTER_MODS", 1) & 7;
    {
        const DWORD length = GetEnvironmentVariableW(L"RF1VR_RECENTER_EVENT", c.recenterEvent, _countof(c.recenterEvent));
        if(length >= _countof(c.recenterEvent) || wcsncmp(c.recenterEvent, L"Local\\rFactor1VR.", 17) != 0) c.recenterEvent[0] = 0;
    }
    c.padRumble = EnvNumber(L"RF1VR_PAD_RUMBLE", 0);
    if(c.padRumble) c.padRumble = std::clamp(c.padRumble, 100u, 400u);
    c.padEngine = (std::min)(EnvNumber(L"RF1VR_PAD_ENGINE", c.padEngine), 100u);
    c.padBraking = (std::min)(EnvNumber(L"RF1VR_PAD_BRAKING", c.padBraking), 100u);
    wchar_t steer[80]{};
    EnvText(L"RF1VR_STEER_INPUT", steer);
    if(wchar_t* axis = wcschr(steer, L',')) {
        *axis++ = 0;
        wchar_t* gain = nullptr;
        const unsigned long index = wcstoul(axis, &gain, 10);
        if(gain != axis && *gain == L',' && index < 8 && SUCCEEDED(CLSIDFromString(steer, &c.steerDevice))) {
            wchar_t* end = nullptr;
            const float scale = wcstof(gain + 1, &end);
            if(end != gain + 1 && !*end && scale >= 1.f && scale <= 20.f) {
                c.steerAxis = index;
                c.steerGain = scale;
            }
        }
    }
    float nearClip = 0;
    if(EnvFloats(L"RF1VR_NEAR_CM", &nearClip, 1)) c.nearClip = std::clamp(nearClip, 1.0f, 50.0f) / 100;
    c.eyePercent = std::clamp(EnvNumber(L"RF1VR_EYE_PERCENT", 100), 50u, 150u);
    float seat[3]{};
    if(EnvFloats(L"RF1VR_SEAT_CM", seat, 3))
        for(int i = 0; i < 3; ++i) c.seat[i] = std::clamp(seat[i], -50.0f, 50.0f) / 100;
    float hud[4]{};
    if(EnvFloats(L"RF1VR_HUD_CM", hud, 4) || EnvFloats(L"RF1VR_HUD_CM", hud, 3)) {
        c.hudDistance = std::clamp(hud[0], 40.0f, 400.0f) / 100;
        c.hudDrop = std::clamp(hud[1], -100.0f, 100.0f) / 100;
        c.hudWidth = std::clamp(hud[2], 20.0f, 400.0f) / 100;
        c.hudRight = std::clamp(hud[3], -100.0f, 100.0f) / 100;
    }
    PanelKeys(c.panelKeys);
    PanelPad(c.panelPad);
    c.panelWheel = EnvFlag(L"RF1VR_PANEL_WHEEL");
    EnvText(L"RF1VR_SEAT_FOR", c.seatFor);
    EnvText(L"RF1VR_HUD_FOR", c.hudFor);
    c.autoDrive = EnvNumber(L"RF1VR_AUTO_DRIVE", 0);
    EnvText(L"RF1VR_READY_VEHICLE", c.readyVehicle);
    c.pointerCovered = EnvFlag(L"RF1VR_POINTER_COVERED");
    c.skipIntro = EnvFlag(L"RF1VR_SKIP_INTRO");
    c.startMode = EnvNumber(L"RF1VR_START", 0);
    if(c.startMode > 2) c.startMode = 0;
    c.stereoTest = EnvNumber(L"RF1VR_STEREO_TEST", 0);
    if(c.on12 && !c.showroomPreview && !c.stereoTest) {
        c.appsEdge = EnvNumber(L"RF1VR_APPS",0);
        c.floatingApps = EnvNumber(L"RF1VR_FLOATING_APPS",1) != 0;
        if(c.appsEdge > 4) c.appsEdge = 0;
        if(c.appsEdge && !c.weather) c.scattering = .55f;
        if(c.appsEdge && !c.materials)
            for(auto& strength : c.materialStrength) strength = .65f;
        c.followHeadlights = EnvFlag(L"RF1VR_FOLLOW_HEADLIGHTS");
    }
    const DWORD dirLength = GetEnvironmentVariableW(L"RF1VR_LOG_DIR", c.logDir, MAX_PATH);
    if(!dirLength || dirLength >= MAX_PATH) {
        c.logDir[0] = 0;
        PWSTR local{};
        if(SUCCEEDED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &local))) {
            SYSTEMTIME t{}; GetLocalTime(&t);
            swprintf_s(c.logDir, L"%s\\rFactor1VR\\logs\\proxy-%04u%02u%02u-%02u%02u%02u", local,
                       t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute, t.wSecond);
            CoTaskMemFree(local);
        }
    }
    if(c.logDir[0]) SHCreateDirectoryExW(nullptr, c.logDir, nullptr);
    return c;
}

std::mutex logLock;
HANDLE logFile = INVALID_HANDLE_VALUE;
LARGE_INTEGER logStart{}, logFrequency{};

bool Sha256File(const wchar_t* path, char (&hex)[65]) {
    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE, nullptr,
                              OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, nullptr);
    if(file == INVALID_HANDLE_VALUE) return false;
    BCRYPT_ALG_HANDLE algorithm{};
    BCRYPT_HASH_HANDLE hash{};
    bool ok = BCryptOpenAlgorithmProvider(&algorithm, BCRYPT_SHA256_ALGORITHM, nullptr, 0) >= 0 &&
              BCryptCreateHash(algorithm, &hash, nullptr, 0, nullptr, 0, 0) >= 0;
    static unsigned char buffer[1 << 16];
    DWORD read = 0;
    while(ok && ReadFile(file, buffer, sizeof buffer, &read, nullptr) && read)
        ok = BCryptHashData(hash, buffer, read, 0) >= 0;
    unsigned char digest[32]{};
    ok = ok && BCryptFinishHash(hash, digest, 32, 0) >= 0;
    if(hash) BCryptDestroyHash(hash);
    if(algorithm) BCryptCloseAlgorithmProvider(algorithm, 0);
    CloseHandle(file);
    if(!ok) return false;
    for(int i = 0; i < 32; ++i) sprintf_s(hex + i * 2, 3, "%02x", digest[i]);
    return true;
}

Host LoadHost() {
    Host h{};
    GetModuleFileNameW(nullptr, h.path, MAX_PATH);
    const wchar_t* name = wcsrchr(h.path, L'\\');
    name = name ? name + 1 : h.path;
    h.isGame = _wcsicmp(name, L"rFactor.exe") == 0;
    if(Sha256File(h.path, h.sha256)) {
        for(int i = 0; i < build::Count; ++i)
            if(strcmp(build::kKnownBuilds[i].sha256, h.sha256) == 0 && h.isGame) {
                h.supported = true;
                h.build = i;
            }
    }
    const auto base = reinterpret_cast<const BYTE*>(GetModuleHandleW(nullptr));
    const auto dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
    const auto nt = reinterpret_cast<const IMAGE_NT_HEADERS32*>(base + dos->e_lfanew);
    h.imageBase = reinterpret_cast<uintptr_t>(base);
    h.imageEnd = h.imageBase + nt->OptionalHeader.SizeOfImage;
    const IMAGE_SECTION_HEADER* section = IMAGE_FIRST_SECTION(nt);
    for(unsigned i = 0; i < nt->FileHeader.NumberOfSections; ++i, ++section) {
        if(memcmp(section->Name, ".text", 6) == 0) {
            h.textBegin = h.imageBase + section->VirtualAddress;
            h.textEnd = h.textBegin + section->Misc.VirtualSize;
        }
    }
    return h;
}

bool LooksLikeReturn(uintptr_t r, uintptr_t begin) {
    if(r < begin + 6) return false;
    const auto b = reinterpret_cast<const BYTE*>(r);
    if(b[-5] == 0xE8) return true;                                   // call rel32
    if(b[-6] == 0xFF && (b[-5] & 0x38) == 0x10) return true;         // call [disp32] / [reg+disp32]
    if(b[-3] == 0xFF && (b[-2] & 0x38) == 0x10 && (b[-2] & 0xC0) == 0x40) return true; // [reg+disp8]
    if(b[-2] == 0xFF && (b[-1] & 0x38) == 0x10 && (b[-1] & 0xC0) != 0x40) return true; // reg / [reg]
    return false;
}

} // namespace

const Config& GetConfig() noexcept {
    static const Config config = LoadConfig();
    return config;
}

Config& Effects() noexcept {
    static Config values = GetConfig();
    return values;
}

const Host& GetHost() noexcept {
    static const Host host = LoadHost();
    return host;
}

Counters& GetCounters() noexcept {
    static Counters counters{};
    return counters;
}

void Log(const char* format, ...) noexcept {
    const Config& config = GetConfig();
    if(!config.active || !config.logDir[0]) return;
    std::lock_guard lock(logLock);
    if(logFile == INVALID_HANDLE_VALUE) {
        wchar_t path[MAX_PATH]{};
        swprintf_s(path, L"%s\\proxy.log", config.logDir);
        logFile = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ, nullptr, OPEN_ALWAYS,
                              FILE_ATTRIBUTE_NORMAL, nullptr);
        QueryPerformanceFrequency(&logFrequency);
        QueryPerformanceCounter(&logStart);
        if(logFile == INVALID_HANDLE_VALUE) return;
    }
    char line[2048];
    LARGE_INTEGER now{}; QueryPerformanceCounter(&now);
    const double seconds = double(now.QuadPart - logStart.QuadPart) / double(logFrequency.QuadPart);
    int length = sprintf_s(line, "%9.3f [%5lu] ", seconds, GetCurrentThreadId());
    va_list args;
    va_start(args, format);
    const int body = vsnprintf(line + length, sizeof line - length - 2, format, args);
    va_end(args);
    length = body < 0 ? int(sizeof line - 3) : (std::min)(length + body, int(sizeof line - 3));
    line[length++] = '\r';
    line[length++] = '\n';
    DWORD written = 0;
    WriteFile(logFile, line, length, &written, nullptr);
}

void LogFlush() noexcept {
    std::lock_guard lock(logLock);
    if(logFile != INVALID_HANDLE_VALUE) FlushFileBuffers(logFile);
}

namespace {
int HexDigit(char c) {
    return c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
}
} // namespace

bool build::Matches(const Site& site) noexcept {
    const Host& h = GetHost();
    if(!site.at || !site.bytes || site.at < h.imageBase || site.at >= h.imageEnd) return false;
    auto p = reinterpret_cast<const BYTE*>(site.at);
    for(const char* c = site.bytes; *c;) {
        if(*c == ' ') { ++c; continue; }
        if(reinterpret_cast<uintptr_t>(p) >= h.imageEnd) return false;
        if(c[0] == '?' && c[1] == '?') { ++p; c += 2; continue; }
        const int high = HexDigit(c[0]), low = high < 0 ? -1 : HexDigit(c[1]);
        if(low < 0 || *p++ != BYTE(high << 4 | low)) return false;
        c += 2;
    }
    return true;
}

bool build::MatchesAll(const char* what, const Site* sites, unsigned count) noexcept {
    for(unsigned i = 0; i < count; ++i)
        if(!Matches(sites[i])) {
            if(sites[i].at) Log("%s: the game's code at %08x is not as expected", what, unsigned(sites[i].at));
            else Log("%s: not known for %s", what, GetHost().supported ? kKnownBuilds[GetHost().build].name : "this build");
            return false;
        }
    return true;
}

bool InGameText(uintptr_t address) noexcept {
    const Host& h = GetHost();
    return address >= h.textBegin && address < h.textEnd;
}

unsigned ScanCallers(void* const* from, uintptr_t* out, unsigned max) noexcept {
    const Host& h = GetHost();
    if(!h.textBegin) return 0;
    const auto tib = reinterpret_cast<const NT_TIB*>(NtCurrentTeb());
    const auto limit = reinterpret_cast<uintptr_t>(tib->StackBase);
    auto p = reinterpret_cast<const uintptr_t*>(from);
    unsigned count = 0;
    for(unsigned i = 0; i < 512 && count < max && reinterpret_cast<uintptr_t>(p + i + 1) <= limit; ++i) {
        const uintptr_t value = p[i];
        if(value >= h.textBegin && value < h.textEnd && LooksLikeReturn(value, h.textBegin))
            out[count++] = value;
    }
    return count;
}

void FormatChain(const uintptr_t* chain, unsigned count, char* out, size_t size) noexcept {
    size_t used = 0;
    out[0] = 0;
    for(unsigned i = 0; i < count && used + 12 < size; ++i)
        used += sprintf_s(out + used, size - used, i ? " %08x" : "%08x", static_cast<unsigned>(chain[i]));
}

} // namespace rf1vr
