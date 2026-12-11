#include "common.h"
#include "video_mode.h"
#include "stereo.h"
#include "scene_lighting.h"
#include <MinHook.h>
#include <intrin.h>
#include <shellapi.h>
#include <cstdio>
#include <cwchar>
#include <cstring>

// Phase 0 diagnostics that must run before the game's first Direct3DCreate9 (RF1VR_ACTIVE=1 only):
//  - a vectored exception handler that logs faults (address, module, registers, game call chain);
//  - hooks on CreateProcessA/ShellExecuteA, the two ways rFactor.exe can start another program
//    (rF Config.exe, the updater), logging the command and the game's call chain.
// DllMain only registers the handler and starts a thread; everything else runs on that thread,
// outside the loader lock.
namespace rf1vr {
namespace {

volatile LONG faultsLogged = 0;

// The diagnostics below (race watch, auto drive, mirror research, the video check log) know Steam
// 1.255's addresses only; the view watch, which VR needs, knows every build's (kViews).
bool SteamBuild() { return GetHost().supported && GetHost().build == build::Steam1255; }

struct Views {
    build::Site buildProjection, updateView;
};
constexpr Views kViews[build::Count] = {
    {.buildProjection = {0x5FA0A0, "83 EC 1C 53 55 56 8B 74 24 2C"}, // sub esp,1Ch; push ebx; push ebp; push esi; mov esi,[esp+2Ch]
     .updateView = {0x5FCB40, "83 EC 40 53 8B 5C 24 48 F6 C3 02"}},  // sub esp,40h; push ebx; mov ebx,[esp+48h]; test bl,2
    {.buildProjection = {0x5A6A60, "83 EC 1C 53 55 56 8B 74 24 2C"},
     .updateView = {0x5A9680, "83 EC 40 53 8B 5C 24 48 F6 C3 02"}},
};

void DescribeAddress(uintptr_t address, char* out, size_t size) {
    HMODULE module{};
    wchar_t name[MAX_PATH]{};
    if(GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                          reinterpret_cast<LPCWSTR>(address), &module) &&
       GetModuleFileNameW(module, name, MAX_PATH)) {
        const wchar_t* leaf = wcsrchr(name, L'\\');
        sprintf_s(out, size, "%08x (%ls+%x)", unsigned(address), leaf ? leaf + 1 : name,
                  unsigned(address - reinterpret_cast<uintptr_t>(module)));
    } else {
        sprintf_s(out, size, "%08x (no module)", unsigned(address));
    }
}

bool IsFault(DWORD code) {
    switch(code) {
    case EXCEPTION_ACCESS_VIOLATION: case EXCEPTION_ILLEGAL_INSTRUCTION: case EXCEPTION_PRIV_INSTRUCTION:
    case EXCEPTION_INT_DIVIDE_BY_ZERO: case EXCEPTION_STACK_OVERFLOW: case EXCEPTION_ARRAY_BOUNDS_EXCEEDED:
    case 0xC0000409: /* STATUS_STACK_BUFFER_OVERRUN / fast fail */
        return true;
    default:
        return false;
    }
}

// Race watch: hardware write watchpoints (Dr0-Dr2) on the game's main thread: the Rearview
// setting's value (0x8751E0) and the track object's scene and AIW name pointers (0x8732D0 +
// 0x15C, +0x1A4). Each hit logs the writer.
constexpr uintptr_t watchSlots[3] = {0x8751E0, 0x87342C, 0x873474};
constexpr bool watchText[3] = {false, true, true};
volatile LONG watchHitsLogged = 0;

void CopyGameText(const char* value, char* out, size_t size) {
    __try {
        if(value) strncpy_s(out, size, value, _TRUNCATE);
    } __except(EXCEPTION_EXECUTE_HANDLER) {
        strcpy_s(out, size, "(unreadable)");
    }
}

bool OnWatchpoint(EXCEPTION_POINTERS* info) {
    CONTEXT& c = *info->ContextRecord;
    const DWORD hit = c.Dr6 & 7;
    if(!hit) return false;
    c.Dr6 = 0;
    if(InterlockedIncrement(&watchHitsLogged) > 60) return true;
    for(int i = 0; i < 3; ++i) {
        if(!(hit & (1u << i))) continue;
        const char* value = *reinterpret_cast<const char* const*>(watchSlots[i]);
        char text[160]{};
        if(watchText[i]) CopyGameText(value, text, sizeof text);
        uintptr_t chain[16]{};
        const unsigned count = ScanCallers(reinterpret_cast<void* const*>(c.Esp), chain, 16);
        char callers[400]{};
        FormatChain(chain, count, callers, sizeof callers);
        Log("watch %08x <- %p \"%s\" at %08x from %s", unsigned(watchSlots[i]), value, text, unsigned(c.Eip),
            count ? callers : "(none)");
    }
    return true;
}

LONG CALLBACK OnException(EXCEPTION_POINTERS* info) {
    const EXCEPTION_RECORD& record = *info->ExceptionRecord;
    if(record.ExceptionCode == EXCEPTION_SINGLE_STEP && OnWatchpoint(info)) return EXCEPTION_CONTINUE_EXECUTION;
    if(!IsFault(record.ExceptionCode)) return EXCEPTION_CONTINUE_SEARCH;
    if(InterlockedIncrement(&faultsLogged) > 6) return EXCEPTION_CONTINUE_SEARCH;
    const CONTEXT& c = *info->ContextRecord;
    const auto at = reinterpret_cast<uintptr_t>(record.ExceptionAddress);
    char where[160]{};
    DescribeAddress(at, where, sizeof where);
    char access[64]{};
    if(record.ExceptionCode == EXCEPTION_ACCESS_VIOLATION && record.NumberParameters >= 2)
        sprintf_s(access, " %s %08x", record.ExceptionInformation[0] == 0 ? "read" : record.ExceptionInformation[0] == 1 ? "write" : "execute",
                  unsigned(record.ExceptionInformation[1]));
    Log("FAULT %08x%s at %s thread %lu", unsigned(record.ExceptionCode), access, where, GetCurrentThreadId());
    Log("  eax=%08x ebx=%08x ecx=%08x edx=%08x esi=%08x edi=%08x ebp=%08x esp=%08x", unsigned(c.Eax),
        unsigned(c.Ebx), unsigned(c.Ecx), unsigned(c.Edx), unsigned(c.Esi), unsigned(c.Edi), unsigned(c.Ebp),
        unsigned(c.Esp));
    uintptr_t chain[16]{};
    const unsigned count = ScanCallers(reinterpret_cast<void* const*>(c.Esp), chain, 16);
    char text[400]{};
    FormatChain(chain, count, text, sizeof text);
    Log("  game callers: %s", count ? text : "(none)");
    const auto stack = reinterpret_cast<const uint32_t*>(c.Esp);
    char raw[400]{};
    size_t used = 0;
    for(unsigned i = 0; i < 24 && used + 10 < sizeof raw; ++i) {
        MEMORY_BASIC_INFORMATION mbi{};
        if(!VirtualQuery(stack + i, &mbi, sizeof mbi) || mbi.State != MEM_COMMIT) break;
        used += sprintf_s(raw + used, sizeof raw - used, "%08x ", stack[i]);
    }
    Log("  stack: %s", raw);
    if(InGameText(at) || count) DumpGameImage(); // no-op unless a local analysis build
    LogFlush();
    return EXCEPTION_CONTINUE_SEARCH;
}

using CreateProcessAFn = BOOL(WINAPI*)(LPCSTR, LPSTR, LPSECURITY_ATTRIBUTES, LPSECURITY_ATTRIBUTES, BOOL, DWORD,
                                      LPVOID, LPCSTR, LPSTARTUPINFOA, LPPROCESS_INFORMATION);
using ShellExecuteAFn = HINSTANCE(WINAPI*)(HWND, LPCSTR, LPCSTR, LPCSTR, LPCSTR, INT);
CreateProcessAFn realCreateProcessA{};
ShellExecuteAFn realShellExecuteA{};

// Steam 1.255 only (SteamBuild()): the video check at 0x491230 compares the adapter GUID string
// with Config.ini VideoGUID, then validates VideoMode; on a mismatch it starts rF Config.exe.
void LogVideoCheck() {
    if(!SteamBuild()) return;
    __try {
        const char* configGuid = *reinterpret_cast<const char* const*>(0xAF6B38);
        const int driver = *reinterpret_cast<const int*>(0xAF6B40);
        const int mode = *reinterpret_cast<const int*>(0xAF6B44);
        Log("video check: config VideoGUID=\"%s\" VideoDriver=%d VideoMode=%d", configGuid ? configGuid : "(null)",
            driver, mode);
        void* hw = *reinterpret_cast<void* const*>(0xB71C78);
        if(!hw) return;
        using AdapterFn = BYTE*(__thiscall*)(void*, int);
        const auto adapter = reinterpret_cast<AdapterFn>((*reinterpret_cast<void* const* const*>(hw))[0xD4 / 4]);
        BYTE* record = adapter(hw, driver);
        Log("video check: adapter record %p", record);
        if(!record) return;
        char hex[3 * 64 + 1]{};
        for(int i = 0; i < 64; ++i) sprintf_s(hex + 3 * i, 4, "%02x ", record[i]);
        Log("video check: record bytes %s", hex);
        const GUID& g = *reinterpret_cast<const GUID*>(record + 8);
        Log("video check: game GUID %.8X-%.4X-%.4X-%.2X%.2X-%.2X%.2X%.2X%.2X%.2X%.2X", g.Data1, g.Data2, g.Data3,
            g.Data4[0], g.Data4[1], g.Data4[2], g.Data4[3], g.Data4[4], g.Data4[5], g.Data4[6], g.Data4[7]);
    } __except(EXCEPTION_EXECUTE_HANDLER) {
        Log("video check: fault while reading game state");
    }
}

void LogLaunch(const char* api, const char* a, const char* b, void* const* returnSlot) {
    uintptr_t chain[16]{};
    const unsigned count = ScanCallers(returnSlot, chain, 16);
    char text[400]{};
    FormatChain(chain, count, text, sizeof text);
    Log("%s(\"%s\", \"%s\") from %s", api, a ? a : "", b ? b : "", count ? text : "(no game callers)");
    LogVideoCheck();
    DumpGameImage();
    LogFlush();
}

BOOL WINAPI HookCreateProcessA(LPCSTR application, LPSTR command, LPSECURITY_ATTRIBUTES pa, LPSECURITY_ATTRIBUTES ta,
                               BOOL inherit, DWORD flags, LPVOID environment, LPCSTR directory,
                               LPSTARTUPINFOA startup, LPPROCESS_INFORMATION process) {
    LogLaunch("CreateProcessA", application, command, static_cast<void* const*>(_AddressOfReturnAddress()));
    if(BlocksVideoSetup(application, command)) { SetLastError(ERROR_CANCELLED); return FALSE; }
    return realCreateProcessA(application, command, pa, ta, inherit, flags, environment, directory, startup, process);
}

HINSTANCE WINAPI HookShellExecuteA(HWND window, LPCSTR operation, LPCSTR file, LPCSTR parameters, LPCSTR directory,
                                   INT show) {
    LogLaunch("ShellExecuteA", file, parameters, static_cast<void* const*>(_AddressOfReturnAddress()));
    if(BlocksVideoSetup(file, nullptr)) return reinterpret_cast<HINSTANCE>(SE_ERR_ACCESSDENIED);
    return realShellExecuteA(window, operation, file, parameters, directory, show);
}

template <typename T> void HookExport(const wchar_t* module, const char* name, T detour, T* original) {
    HMODULE handle = GetModuleHandleW(module);
    if(!handle) handle = LoadLibraryExW(module, nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    void* target = handle ? reinterpret_cast<void*>(GetProcAddress(handle, name)) : nullptr;
    MH_STATUS status = target ? MH_CreateHook(target, reinterpret_cast<void*>(detour), reinterpret_cast<void**>(original))
                              : MH_ERROR_FUNCTION_NOT_FOUND;
    if(status == MH_OK) status = MH_EnableHook(target);
    Log("early hook %ls!%s: %s", module, name, status == MH_OK ? "ok" : MH_StatusToString(status));
}

DWORD WINAPI EarlyThread(void*) {
    const Host& host = GetHost();
    Log("early watch: host %ls game=%d supported=%d", host.path, host.isGame, host.supported);
    if(SessionFromFile()) Log("settings from RF1VR_Session.env: Steam started the game, not the launcher");
    if(!host.isGame) return 0;
    const MH_STATUS status = MH_Initialize();
    if(status != MH_OK && status != MH_ERROR_ALREADY_INITIALIZED) {
        Log("early watch: MinHook init failed: %d", status);
        return 0;
    }
    HookExport(L"kernel32.dll", "CreateProcessA", &HookCreateProcessA, &realCreateProcessA);
    HookExport(L"shell32.dll", "ShellExecuteA", &HookShellExecuteA, &realShellExecuteA);
    StartCrashWatch();
    LogFlush();
    return 0;
}

// Steam 1.255 only. Auto quick race diagnostics: the AI path loader (0x404580, __thiscall on the
// path object 0x777008, argument = AIW file name) and the game's file open (0x63D360,
// __thiscall(file, name, flags) -> bool), whose failures are logged (capped).
using LoadAiwFn = void(__fastcall*)(void*, void*, const char*);
using OpenFileFn = bool(__fastcall*)(void*, void*, const char*, unsigned);
LoadAiwFn realLoadAiw{};
OpenFileFn realOpenFile{};
volatile LONG openFailuresLogged = 0;

const char* GameString(uintptr_t slot) {
    const char* text = *reinterpret_cast<const char* const*>(slot);
    return text ? text : "(null)";
}

void __fastcall HookLoadAiw(void* self, void* edx, const char* name) {
    uintptr_t chain[16]{};
    const unsigned count = ScanCallers(static_cast<void* const*>(_AddressOfReturnAddress()), chain, 16);
    char text[400]{};
    FormatChain(chain, count, text, sizeof text);
    const DWORD attributes = name ? GetFileAttributesA(name) : INVALID_FILE_ATTRIBUTES;
    __try {
        Log("AIW load \"%s\" (on disk: %s) scene \"%s\" from %s", name ? name : "(null)",
            attributes == INVALID_FILE_ATTRIBUTES ? "no" : "yes", GameString(0x87342C), count ? text : "(none)");
    } __except(EXCEPTION_EXECUTE_HANDLER) {
        Log("AIW load: fault reading names");
    }
    LogFlush();
    realLoadAiw(self, edx, name);
    __try {
        Log("AIW load done: %d waypoints", *reinterpret_cast<const int*>(reinterpret_cast<BYTE*>(self) + 0x1A0));
    } __except(EXCEPTION_EXECUTE_HANDLER) {}
    LogFlush();
}

bool __fastcall HookOpenFile(void* self, void* edx, const char* name, unsigned flags) {
    const bool ok = realOpenFile(self, edx, name, flags);
    if(!ok && InterlockedIncrement(&openFailuresLogged) <= 40) {
        uintptr_t chain[16]{};
        const unsigned count = ScanCallers(static_cast<void* const*>(_AddressOfReturnAddress()), chain, 16);
        char text[400]{};
        FormatChain(chain, count, text, sizeof text);
        Log("file open failed: \"%s\" flags %x from %s", name ? name : "(null)", flags, count ? text : "(none)");
    }
    return ok;
}

// Gate 4 map, logged only inside traced frames: every projection build (0x5FA0A0, __thiscall on
// the video object, args view*, D3DXMATRIX* out) and view update (0x5FCB40, __thiscall on the
// view, arg = dirty bits). View layout: flags +0, near/far +0x24/+0x28, viewport +0x7C..0x90,
// view matrix +0x174, camera world matrix +0x24C (its inverse: rows right/up/forward/position),
// projection +0x290.
using BuildProjectionFn = void(__fastcall*)(void*, void*, BYTE*, float*);
using UpdateViewFn = void(__fastcall*)(BYTE*, void*, unsigned);
BuildProjectionFn realBuildProjection{};
UpdateViewFn realUpdateView{};

void ViewChain(void* const* from, char* out, size_t size) {
    uintptr_t chain[12]{};
    const unsigned count = ScanCallers(from, chain, 12);
    FormatChain(chain, count, out, size);
}

void __fastcall HookBuildProjection(void* self, void* edx, BYTE* view, float* out) {
    realBuildProjection(self, edx, view, out);
    stereo::AfterBuildProjection(view, out);
    if(!FrameTracing()) return;
    char chain[300]{};
    ViewChain(static_cast<void* const*>(_AddressOfReturnAddress()), chain, sizeof chain);
    const auto i = reinterpret_cast<const int*>(view + 0x7C);
    const auto f = reinterpret_cast<const float*>(view);
    Log("T   projection view %p flags %08x vp %d %d %d %d %d %d near %g far %g -> m00 %g m11 %g m20 %g m21 %g m22 %g m32 %g from %s",
        view, *reinterpret_cast<const unsigned*>(view), i[0], i[1], i[2], i[3], i[4], i[5], f[0x24 / 4], f[0x28 / 4],
        out[0], out[5], out[8], out[9], out[10], out[14], chain);
}

BYTE* rearView{};                // REARVIEW view once created
volatile LONG rearUpdates = 0;   // its 0x5FCB40 updates (rendered or prepared)
void __fastcall HookUpdateView(BYTE* view, void* edx, unsigned bits) {
    if(view == rearView && rearView) InterlockedIncrement(&rearUpdates);
    stereo::BeforeViewUpdate(view, bits);
    realUpdateView(view, edx, bits);
    stereo::AfterViewUpdate(view, bits);
    if(lighting::activeDevice) lighting::View(view, bits, reinterpret_cast<uintptr_t>(_ReturnAddress()));
    if(!FrameTracing()) return;
    char chain[300]{};
    ViewChain(static_cast<void* const*>(_AddressOfReturnAddress()), chain, sizeof chain);
    const auto m = reinterpret_cast<const float*>(view + 0x24C); // camera world matrix rows (inverse of +0x170)
    Log("T   view update %p bits %x pos (%.3f %.3f %.3f) fwd (%.3f %.3f %.3f) from %s", view, bits, m[12], m[13], m[14],
        m[8], m[9], m[10], chain);
}

template <typename T> void HookGame(uintptr_t address, const BYTE* expect, size_t expectSize, T detour, T* original,
                                    const char* label) {
    const auto target = reinterpret_cast<void*>(address);
    MH_STATUS status = memcmp(target, expect, expectSize) == 0 ? MH_CreateHook(target, reinterpret_cast<void*>(detour),
                                                                               reinterpret_cast<void**>(original))
                                                               : MH_ERROR_UNSUPPORTED_FUNCTION;
    if(status == MH_OK) status = MH_EnableHook(target);
    Log("race watch hook %s at %08x: %s", label, unsigned(address), status == MH_OK ? "ok" : MH_StatusToString(status));
}

template <typename T> void HookSite(const build::Site& site, T detour, T* original, const char* label) {
    MH_STATUS status = build::Matches(site) ? MH_CreateHook(reinterpret_cast<void*>(site.at), reinterpret_cast<void*>(detour),
                                                            reinterpret_cast<void**>(original))
                                            : MH_ERROR_UNSUPPORTED_FUNCTION;
    if(status == MH_OK) status = MH_EnableHook(reinterpret_cast<void*>(site.at));
    Log("view watch hook %s at %08x: %s", label, unsigned(site.at), status == MH_OK ? "ok" : MH_StatusToString(status));
}

// Mirror research (with RF1VR_RACE_WATCH): the cockpit's rear-view setup 0x4286D0 (__thiscall,
// one argument, ret 4) looks up the texture "MIRROR.BMP" (texture manager at 0xB71CA8,
// find 0x60A220) and creates the REARVIEW view only if that texture has flag 0x40 (a dynamic
// texture of the scene's +0x1F4 list); otherwise it fills the texture once (the grey mirror).
// It returns -1 while the texture is missing, and is retried every frame until it returns 0.
using RearviewInitFn = int(__fastcall*)(BYTE*, void*, int);
RearviewInitFn realRearviewInit{};
int __fastcall HookRearviewInit(BYTE* self, void* edx, int arg) {
    using FindTextureFn = DWORD*(__fastcall*)(void*, void*, const char*);
    DWORD* texture = reinterpret_cast<FindTextureFn>(0x60A220)(reinterpret_cast<void*>(0xB71CA8), nullptr, "MIRROR.BMP");
    const DWORD flags = texture ? texture[0] : 0;
    const int result = realRearviewInit(self, edx, arg);
    static unsigned calls = 0;
    static int lastResult = 2;
    ++calls;
    if(result != lastResult || calls <= 3 || calls % 600 == 0) {
        void* view = *reinterpret_cast<void**>(self + 8);
        if(view) rearView = static_cast<BYTE*>(view);
        char chain[300]{};
        ViewChain(static_cast<void* const*>(_AddressOfReturnAddress()), chain, sizeof chain);
        Log("mirror watch: rearview init #%u this %p arg %d: MIRROR.BMP %p flags %08lx -> %d, REARVIEW view %p, from %s", calls,
            self, arg, static_cast<void*>(texture), flags, result, view, chain);
        lastResult = result;
    }
    return result;
}
DWORD WINAPI ArmWatchpoints(void* parameter) {
    const DWORD threadId = static_cast<DWORD>(reinterpret_cast<uintptr_t>(parameter));
    HANDLE thread = OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT | THREAD_SET_CONTEXT, FALSE, threadId);
    if(!thread) {
        Log("race watch: OpenThread %lu failed: %lu", threadId, GetLastError());
        return 0;
    }
    bool ok = false;
    if(SuspendThread(thread) != DWORD(-1)) {
        CONTEXT c{};
        c.ContextFlags = CONTEXT_DEBUG_REGISTERS;
        if(GetThreadContext(thread, &c)) {
            c.Dr0 = watchSlots[0];
            c.Dr1 = watchSlots[1];
            c.Dr2 = watchSlots[2];
            c.Dr6 = 0;
            // L0..L2 enabled; each: RW = 01 (write), LEN = 11 (4 bytes).
            c.Dr7 = (c.Dr7 & ~0x0FFF003Fu) | 0x15u | (0xDu << 16) | (0xDu << 20) | (0xDu << 24);
            ok = SetThreadContext(thread, &c) != FALSE;
        }
        ResumeThread(thread);
    }
    Log("race watch: watchpoints on thread %lu %s", threadId, ok ? "armed" : "FAILED");
    CloseHandle(thread);
    return 0;
}

} // namespace

void InstallRaceWatch() noexcept {
    if(!SteamBuild()) return;
    for(int i = 0; i < 3; ++i) {
        const char* value = *reinterpret_cast<const char* const*>(watchSlots[i]);
        char text[160]{};
        if(watchText[i]) CopyGameText(value, text, sizeof text);
        Log("race watch: %08x = %p \"%s\"", unsigned(watchSlots[i]), value, text);
    }
    if(HANDLE thread = CreateThread(nullptr, 0, ArmWatchpoints,
                                    reinterpret_cast<void*>(static_cast<uintptr_t>(GetCurrentThreadId())), 0, nullptr)) {
        WaitForSingleObject(thread, 2000);
        CloseHandle(thread);
    }
    static const BYTE rearviewInit[] = {0x56, 0x57, 0x8B, 0xF1, 0x68, 0x90, 0x80, 0x6A, 0x00}; // push esi; push edi; mov esi,ecx; push 6A8090h
    HookGame(0x4286D0, rearviewInit, sizeof rearviewInit, &HookRearviewInit, &realRearviewInit, "RearviewInit");
    static const BYTE loadAiw[] = {0x6A, 0xFF, 0x68, 0x10, 0x2B, 0x69, 0x00}; // push -1; push 692B10h
    HookGame(0x404580, loadAiw, sizeof loadAiw, &HookLoadAiw, &realLoadAiw, "LoadAIW");
    BYTE openFile[8]{};
    memcpy(openFile, reinterpret_cast<const void*>(0x63D360), sizeof openFile);
    char hex[32]{};
    for(int i = 0; i < 8; ++i) sprintf_s(hex + 3 * i, 4, "%02x ", openFile[i]);
    Log("race watch: file open starts %s", hex);
    HookGame(0x63D360, openFile, sizeof openFile, &HookOpenFile, &realOpenFile, "OpenFile");
}

// Dev tests only (RF1VR_AUTO_DRIVE, Steam 1.255): presses the track page's RACE button.
// Its click handler (0x4D16B0, Options_ToRealtimeButton vtable slot 39) posts transition request 2
// to [0x85F3D8] inside the UI frame 0x501780, whose closing switch (0x501AB8) runs 0x4CBCB0 and
// leaves the monitor for the cockpit. Outside that frame we post 6 instead: 0x501780 turns a
// pending 6 into 2 on entry (any other pending value becomes 5 = cancel). The realtime UI tick
// 0x4CCD90 (object 0x855E38) runs that frame only while the monitor is up ([0x855E40]); a nonzero
// [0x855E4C] makes the frame drop every request. Logs the outcome 3 s later.
// Every 300 frames once the REARVIEW view exists: its state and the scene's camera list (+0x1AC).
// The three global settings next to the rear-view enable (0x8751CC mode 0..3, 0x8751F0 and
// 0x875208 flags): name at +0xC, comment at +4, value at +0x14.
static void LogMirrorSettings(unsigned frame) noexcept {
    static const uintptr_t settings[] = {0x8751CC, 0x8751F0, 0x875208};
    for(uintptr_t s : settings) {
        __try {
            Log("mirror watch f%u: setting %08x vtable %08x name \"%.60s\" comment \"%.120s\" value %08x default %08x",
                frame, unsigned(s), *reinterpret_cast<const unsigned*>(s), GameString(s + 0xC), GameString(s + 4),
                *reinterpret_cast<const unsigned*>(s + 0x14), *reinterpret_cast<const unsigned*>(s + 0x18));
        } __except(EXCEPTION_EXECUTE_HANDLER) {
            Log("mirror watch f%u: setting %08x unreadable", frame, unsigned(s));
        }
    }
}

void MirrorWatchTick(unsigned frame) noexcept {
    if(!SteamBuild()) return;
    if(frame == 60 || frame % 900 == 0) LogMirrorSettings(frame);
    if(!rearView || frame % 300) return;
    const auto u = reinterpret_cast<const unsigned*>(rearView);
    Log("mirror watch f%u: REARVIEW %p flags %08x vp %dx%d target %08x callback %08x/%08x, %ld updates", frame, rearView, u[0],
        int(u[0x7C / 4]), int(u[0x80 / 4]), u[0x318 / 4], u[0x324 / 4], u[0x328 / 4], rearUpdates);
    const BYTE* scene = *reinterpret_cast<BYTE* const*>(0x77A990);
    if(!scene) return;
    const auto begin = *reinterpret_cast<BYTE* const* const*>(scene + 0x1AC + 4);
    const auto end = *reinterpret_cast<BYTE* const* const*>(scene + 0x1AC + 8);
    char text[400]{};
    size_t used = 0;
    for(auto it = begin; it && it < end && it < begin + 12; ++it) {
        const unsigned flags = *it ? *reinterpret_cast<const unsigned*>(*it) : 0;
        used += snprintf(text + used, sizeof text - used, " %p:%08x", static_cast<const void*>(*it), flags);
        if(used >= sizeof text) break;
    }
    Log("mirror watch f%u: scene %p cameras (+0x1AC: %p..%p)%s", frame, scene, static_cast<const void*>(begin),
        static_cast<const void*>(end), text);
}

void AutoDriveTick(double seconds) noexcept {
    static int stage = 0;
    static double pressedAt = 0;
    if(!SteamBuild() || stage == 2 || seconds < GetConfig().autoDrive) return;
    auto& request = *reinterpret_cast<volatile int*>(0x85F3D8);
    const int state = *reinterpret_cast<const int*>(0x779A0C);
    const int atMonitor = *reinterpret_cast<const BYTE*>(0x855E40);
    const int dropRequests = *reinterpret_cast<const BYTE*>(0x855E4C);
    if(stage == 0) {
        if(state != 5 || !atMonitor || (request != -1 && request != 0)) return;
        Log("auto drive: state %d, request %d, monitor flag %d, drop flag %d -> posting request 6 (RACE)", state, request,
            atMonitor, dropRequests);
        request = 6;
        pressedAt = seconds;
        stage = 1;
    } else if(seconds >= pressedAt + 3) {
        Log("auto drive: 3 s later state %d, request %d, monitor flag %d, drop flag %d", state, request, atMonitor,
            dropRequests);
        stage = 2;
    }
}

namespace {
// The auto quick race ([AUTOLAUNCH] in rFactor.ini) starts after LaunchTime seconds of idle time
// on the MAIN MENU page. The idle tick (0x5EB1E0) keeps counting only while 0x5EAE60 (its only
// caller) finds the input snapshot (cursor 0xAFD6C8/CC, buttons 0xAFD768..70) unchanged, so any
// mouse movement on the PC restarts the countdown. Dev runs report "unchanged" every time.
using InputUnchangedFn = int(__fastcall*)(void*, void*, void*);
InputUnchangedFn realInputUnchanged{};
int __fastcall HookInputUnchanged(void*, void*, void*) { return 1; }

} // namespace

void InstallAutoDrive() noexcept {
    if(!SteamBuild()) return;
    static const BYTE inputUnchanged[] = {0x8B, 0x11, 0x8B, 0x44, 0x24, 0x04, 0x3B, 0x10, 0x75, 0x28};
    HookGame(0x5EAE60, inputUnchanged, sizeof inputUnchanged, &HookInputUnchanged, &realInputUnchanged, "MenuIdleInput");
}

void InstallViewWatch() noexcept {
    const Views* views = ForBuild(kViews);
    if(!views || realBuildProjection) return; // desktop depth and frame tracing can both request this hook
    HookSite(views->buildProjection, &HookBuildProjection, &realBuildProjection, "BuildProjection");
    HookSite(views->updateView, &HookUpdateView, &realUpdateView, "UpdateView");
}

void StartEarlyWatch() noexcept {
    // Called from DllMain: kernel32 only. The flag is read again (fully) by GetConfig later.
    wchar_t value[4]{};
    if(GetEnvironmentVariableW(L"RF1VR_ACTIVE", value, 4) != 1 || value[0] != L'1') return;
    AddVectoredExceptionHandler(1, OnException);
    if(HANDLE thread = CreateThread(nullptr, 0, EarlyThread, nullptr, 0, nullptr)) CloseHandle(thread);
}

} // namespace rf1vr
