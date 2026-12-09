#include "common.h"
#include <psapi.h>
#include <algorithm>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <iterator>

// Performance diagnostics (RF1VR_ACTIVE=1), for reports such as "it lags on my other PC":
//  - The stall watch: a thread that watches the game thread's Present calls. When none comes for
//    kStallMs, it samples where the game thread is (its instruction pointer and the return addresses
//    on its stack, as module!export+offset) until the next Present, then logs the stall's length and
//    the places it was seen most. While the game thread is suspended for a sample, the watch only
//    reads its context and stack (system calls, no locks); everything else happens after it resumes.
//  - LogSystemReport: once per session, the things on a PC that make the same frames cost more: the
//    Windows build, the CPU, the power plan, GPU scheduling, memory integrity, the process's affinity,
//    the graphics DLLs' versions, and every DLL loaded from outside Windows (overlays inject one).
namespace rf1vr {
namespace {

constexpr DWORD kStallMs = 120;       // no Present for this long: a stall
constexpr unsigned kSamples = 48;      // per stall: every 25 ms for the first 32, then every 250 ms
constexpr unsigned kStackWords = 4096; // 16 KB of the game thread's stack per sample
constexpr unsigned kChain = 10;        // return addresses kept per sample
constexpr unsigned kReports = 60;      // stalls logged per session

HANDLE gameThread{};
volatile LONG heartbeat{};             // Present calls, counted on the game thread

// ---- modules: code ranges and export names ----
struct Module {
    uintptr_t base, end;
    uintptr_t code[4][2];
    unsigned codeRanges;
    char name[64];
};
Module modules[320];
unsigned moduleCount{};
uintptr_t ownBase{};

const IMAGE_NT_HEADERS* Headers(uintptr_t base) {
    const auto dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
    if(dos->e_magic != IMAGE_DOS_SIGNATURE) return nullptr;
    const auto nt = reinterpret_cast<const IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
    return nt->Signature == IMAGE_NT_SIGNATURE ? nt : nullptr;
}

void RefreshModules() {
    HMODULE handles[std::size(modules)]{};
    DWORD needed = 0;
    if(!K32EnumProcessModules(GetCurrentProcess(), handles, sizeof handles, &needed)) return;
    if(!ownBase) {
        HMODULE own{};
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                           reinterpret_cast<LPCWSTR>(&RefreshModules), &own);
        ownBase = reinterpret_cast<uintptr_t>(own);
    }
    const unsigned count = (std::min)(unsigned(needed / sizeof(HMODULE)), unsigned(std::size(modules)));
    moduleCount = 0;
    for(unsigned i = 0; i < count; ++i) {
        const auto base = reinterpret_cast<uintptr_t>(handles[i]);
        const IMAGE_NT_HEADERS* nt = Headers(base);
        if(!nt) continue;
        Module& m = modules[moduleCount];
        m = {};
        m.base = base;
        m.end = base + nt->OptionalHeader.SizeOfImage;
        const IMAGE_SECTION_HEADER* section = IMAGE_FIRST_SECTION(nt);
        for(WORD s = 0; s < nt->FileHeader.NumberOfSections && m.codeRanges < 4; ++s, ++section)
            if(section->Characteristics & IMAGE_SCN_MEM_EXECUTE) {
                m.code[m.codeRanges][0] = base + section->VirtualAddress;
                m.code[m.codeRanges][1] = base + section->VirtualAddress + (std::max)(section->Misc.VirtualSize, section->SizeOfRawData);
                ++m.codeRanges;
            }
        wchar_t path[MAX_PATH]{};
        GetModuleFileNameW(handles[i], path, MAX_PATH);
        const wchar_t* file = wcsrchr(path, L'\\');
        sprintf_s(m.name, "%s%ls", base == ownBase ? "rF1VR " : "", file ? file + 1 : path);
        ++moduleCount;
    }
}

const Module* FindModule(uintptr_t address, uintptr_t* codeBegin = nullptr) {
    for(unsigned i = 0; i < moduleCount; ++i) {
        const Module& m = modules[i];
        if(address < m.base || address >= m.end) continue;
        for(unsigned r = 0; r < m.codeRanges; ++r)
            if(address >= m.code[r][0] && address < m.code[r][1]) {
                if(codeBegin) *codeBegin = m.code[r][0];
                return &m;
            }
        return codeBegin ? nullptr : &m;
    }
    return nullptr;
}

bool CallBefore(const BYTE* b);

// A stack value that points just after a CALL in some module's code (works without frame pointers).
// SEH: a DLL unloaded since the module list was made only loses the value.
bool AfterCall(uintptr_t value) {
    uintptr_t begin = 0;
    if(!FindModule(value, &begin) || value < begin + 7) return false;
    __try {
        return CallBefore(reinterpret_cast<const BYTE*>(value));
    } __except(EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

bool CallBefore(const BYTE* b) {
    if(b[-5] == 0xE8) return true;                                                       // call rel32
    if(b[-6] == 0xFF && (b[-5] & 0x38) == 0x10 && ((b[-5] & 0xC7) == 0x05 || (b[-5] & 0xC0) == 0x80)) return true; // [disp32] / [reg+disp32]
    if(b[-7] == 0xFF && (b[-6] & 0x38) == 0x10 && (b[-6] & 0xC7) == 0x84) return true;   // [sib+disp32]
    if(b[-3] == 0xFF && (b[-2] & 0x38) == 0x10 && (b[-2] & 0xC0) == 0x40) return true;   // [reg+disp8]
    if(b[-4] == 0xFF && (b[-3] & 0x38) == 0x10 && (b[-3] & 0xC7) == 0x44) return true;   // [sib+disp8]
    if(b[-2] == 0xFF && (b[-1] & 0x38) == 0x10 && ((b[-1] & 0xC0) == 0xC0 || ((b[-1] & 0xC0) == 0 && (b[-1] & 7) != 4 && (b[-1] & 7) != 5)))
        return true;                                                                     // reg / [reg]
    return false;
}

// The export at or before address in its module, if within 64 KB (else just module+offset).
void ExportName(const Module& m, uintptr_t address, char* out, size_t size) {
    const DWORD rva = DWORD(address - m.base);
    const char* best = nullptr;
    DWORD bestRva = 0;
    __try {
        const IMAGE_NT_HEADERS* nt = Headers(m.base);
        const IMAGE_DATA_DIRECTORY& dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXPORT];
        if(dir.VirtualAddress && dir.Size) {
            const auto exports = reinterpret_cast<const IMAGE_EXPORT_DIRECTORY*>(m.base + dir.VirtualAddress);
            const auto names = reinterpret_cast<const DWORD*>(m.base + exports->AddressOfNames);
            const auto ordinals = reinterpret_cast<const WORD*>(m.base + exports->AddressOfNameOrdinals);
            const auto functions = reinterpret_cast<const DWORD*>(m.base + exports->AddressOfFunctions);
            for(DWORD i = 0; i < exports->NumberOfNames; ++i) {
                if(ordinals[i] >= exports->NumberOfFunctions) continue;
                const DWORD function = functions[ordinals[i]];
                if(function >= dir.VirtualAddress && function < dir.VirtualAddress + dir.Size) continue; // a forwarder
                if(function <= rva && function >= bestRva && rva - function < 0x10000) {
                    bestRva = function;
                    best = reinterpret_cast<const char*>(m.base + names[i]);
                }
            }
        }
        if(best) sprintf_s(out, size, "%s!%.60s+%lx", m.name, best, rva - bestRva);
    } __except(EXCEPTION_EXECUTE_HANDLER) {
        best = nullptr;
    }
    if(!best) sprintf_s(out, size, "%s+%lx", m.name, rva);
}

void Describe(uintptr_t address, char* out, size_t size) {
    const Host& host = GetHost();
    if(address >= host.imageBase && address < host.imageEnd) { sprintf_s(out, size, "rFactor.exe@%08x", unsigned(address)); return; }
    if(const Module* m = FindModule(address)) ExportName(*m, address, out, size);
    else sprintf_s(out, size, "%08x", unsigned(address));
}

// ---- the stall watch ----
struct Sample {
    uintptr_t at;
    unsigned chainCount;
    uintptr_t chain[kChain];
};
DWORD stack[kStackWords];

bool TakeSample(Sample& sample) {
    if(SuspendThread(gameThread) == DWORD(-1)) return false;
    CONTEXT context{};
    context.ContextFlags = CONTEXT_CONTROL | CONTEXT_INTEGER;
    SIZE_T read = 0;
    const bool ok = GetThreadContext(gameThread, &context) != FALSE;
    if(ok) {
        size_t bytes = sizeof stack;
        MEMORY_BASIC_INFORMATION region{};
        if(VirtualQuery(reinterpret_cast<void*>(uintptr_t(context.Esp)), &region, sizeof region))
            bytes = (std::min)(bytes, size_t(uintptr_t(region.BaseAddress) + region.RegionSize - context.Esp));
        if(!ReadProcessMemory(GetCurrentProcess(), reinterpret_cast<void*>(uintptr_t(context.Esp)), stack, bytes, &read)) read = 0;
    }
    ResumeThread(gameThread);
    if(!ok) return false;
    sample.at = context.Eip;
    sample.chainCount = 0;
    for(size_t i = 0; i < read / sizeof(DWORD) && sample.chainCount < kChain; ++i)
        if(AfterCall(stack[i])) sample.chain[sample.chainCount++] = stack[i];
    return true;
}

bool SameSpot(const Sample& a, const Sample& b) {
    if(a.at != b.at) return false;
    const unsigned n = (std::min)({a.chainCount, b.chainCount, 3u});
    for(unsigned i = 0; i < n; ++i)
        if(a.chain[i] != b.chain[i]) return false;
    return a.chainCount >= 3 || a.chainCount == b.chainCount;
}

void Report(unsigned reports, double ms, LONG frame, const Sample* samples, unsigned count) {
    RefreshModules(); // a DLL loaded since the last stall
    unsigned group[kSamples]{}, groupCount[kSamples]{}, groups = 0;
    for(unsigned i = 0; i < count; ++i) {
        unsigned g = 0;
        while(g < groups && !SameSpot(samples[group[g]], samples[i])) ++g;
        if(g == groups) group[groups++] = i;
        ++groupCount[g];
    }
    // Most seen first.
    unsigned order[kSamples]{};
    for(unsigned g = 0; g < groups; ++g) order[g] = g;
    std::stable_sort(order, order + groups, [&](unsigned a, unsigned b) { return groupCount[a] > groupCount[b]; });
    Log("stall %u: %.0f ms without a frame after present %ld; %u samples of the game thread in %u places%s", reports, ms, frame, count, groups,
        reports == kReports ? " (the last stall logged this session)" : "");
    for(unsigned k = 0; k < groups && k < 3; ++k) {
        const Sample& s = samples[group[order[k]]];
        char line[1600];
        size_t used = 0;
        Describe(s.at, line, sizeof line);
        used = strlen(line);
        for(unsigned i = 0; i < s.chainCount && used + 140 < sizeof line; ++i) {
            char name[140];
            Describe(s.chain[i], name, sizeof name);
            used += sprintf_s(line + used, sizeof line - used, " <- %s", name);
        }
        Log("stall %u:   %ux at %s", reports, groupCount[order[k]], line);
    }
    LogFlush();
}

DWORD WINAPI StallWatch(void*) {
    RefreshModules();
    static Sample samples[kSamples];
    LONG seen = heartbeat;
    ULONGLONG since = GetTickCount64();
    unsigned reports = 0;
    for(;;) {
        Sleep(10);
        const LONG now = heartbeat;
        if(now != seen) { seen = now; since = GetTickCount64(); continue; }
        if(GetTickCount64() - since < kStallMs) continue;
        // Stalled: sample until the game thread presents again.
        unsigned count = 0;
        const LONG frame = seen;
        while(heartbeat == seen) {
            if(count < kSamples && TakeSample(samples[count])) ++count;
            Sleep(count < 32 ? 25 : 250);
        }
        const double ms = double(GetTickCount64() - since);
        seen = heartbeat;
        since = GetTickCount64();
        if(count && reports < kReports) Report(++reports, ms, frame, samples, count);
    }
}

// ---- the system report ----
bool RegText(HKEY root, const wchar_t* key, const wchar_t* value, wchar_t* out, DWORD chars) {
    DWORD bytes = chars * sizeof(wchar_t);
    out[0] = 0;
    return RegGetValueW(root, key, value, RRF_RT_REG_SZ, nullptr, out, &bytes) == ERROR_SUCCESS;
}

bool RegNumber(HKEY root, const wchar_t* key, const wchar_t* value, DWORD& out) {
    DWORD bytes = sizeof out;
    return RegGetValueW(root, key, value, RRF_RT_REG_DWORD, nullptr, &out, &bytes) == ERROR_SUCCESS;
}

// The file version of a loaded module, from its own version resource.
bool ModuleVersion(HMODULE module, char* out, size_t size) {
    out[0] = 0;
    HRSRC found = FindResourceW(module, MAKEINTRESOURCEW(VS_VERSION_INFO), MAKEINTRESOURCEW(16 /* RT_VERSION */));
    HGLOBAL loaded = found ? LoadResource(module, found) : nullptr;
    const auto data = loaded ? static_cast<const BYTE*>(LockResource(loaded)) : nullptr;
    const DWORD length = found ? SizeofResource(module, found) : 0;
    for(DWORD i = 0; data && i + sizeof(VS_FIXEDFILEINFO) <= length; i += 4) {
        const auto info = reinterpret_cast<const VS_FIXEDFILEINFO*>(data + i);
        if(info->dwSignature != 0xFEEF04BD) continue;
        sprintf_s(out, size, "%u.%u.%u.%u", HIWORD(info->dwFileVersionMS), LOWORD(info->dwFileVersionMS),
                  HIWORD(info->dwFileVersionLS), LOWORD(info->dwFileVersionLS));
        return true;
    }
    return false;
}

const char* PlanName(const wchar_t* guid) {
    static const struct { const wchar_t* guid; const char* name; } plans[] = {
        {L"381b4222-f694-41f0-9685-ff5bb260df2e", "Balanced"},
        {L"8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "High performance"},
        {L"a1841308-3541-4fab-bc81-f71556f20b4a", "Power saver"},
        {L"e9a42b02-d5df-448d-aa00-03f14749eb61", "Ultimate Performance"},
    };
    for(const auto& plan : plans)
        if(_wcsicmp(plan.guid, guid) == 0) return plan.name;
    return nullptr;
}

} // namespace

void StallWatchPresent() noexcept {
    InterlockedIncrement(&heartbeat);
    if(gameThread) return;
    // First Present: watch this thread from now on.
    if(!DuplicateHandle(GetCurrentProcess(), GetCurrentThread(), GetCurrentProcess(), &gameThread,
                        THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT | THREAD_QUERY_LIMITED_INFORMATION, FALSE, 0)) {
        gameThread = INVALID_HANDLE_VALUE;
        Log("stall watch: off (no handle to the game thread: %lu)", GetLastError());
        return;
    }
    if(HANDLE thread = CreateThread(nullptr, 256 * 1024, StallWatch, nullptr, 0, nullptr)) {
        SetThreadPriority(thread, THREAD_PRIORITY_ABOVE_NORMAL); // to sample a thread that holds the CPU
        CloseHandle(thread);
        Log("stall watch: on (the game thread is sampled when it goes %lu ms without a frame)", kStallMs);
    }
}

// rFactor keeps its process on the first CPU unless started with +fullproc (the launcher passes it).
// A start without it (Steam restarting the game without the launcher's arguments) gets every CPU here,
// before the graphics device and its threads exist.
void WidenAffinity() noexcept {
    static bool done;
    if(done) return;
    done = true;
    DWORD_PTR process = 0, system = 0;
    if(!GetProcessAffinityMask(GetCurrentProcess(), &process, &system)) return;
    const bool single = process && !(process & (process - 1)) && (system & (system - 1));
    if(!single) return;
    const char* line = GetCommandLineA();
    if(line && strstr(line, "+fullproc")) return;
    const bool widened = SetProcessAffinityMask(GetCurrentProcess(), system) != FALSE;
    Log("affinity: rFactor kept itself to one CPU (%08lx, started without +fullproc); %s", unsigned(process),
        widened ? "now on every CPU" : "could not widen it");
}

void LogSystemReport() noexcept {
    static bool done;
    if(done) return;
    done = true;
    using RtlGetVersionFn = LONG(WINAPI*)(OSVERSIONINFOW*);
    OSVERSIONINFOW os{sizeof os};
    if(auto get = reinterpret_cast<RtlGetVersionFn>(GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "RtlGetVersion"))) get(&os);
    DWORD ubr = 0, hags = 0, hvci = 0, mhz = 0;
    RegNumber(HKEY_LOCAL_MACHINE, L"SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion", L"UBR", ubr);
    const bool hagsKnown = RegNumber(HKEY_LOCAL_MACHINE, L"SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers", L"HwSchMode", hags);
    const bool hvciKnown = RegNumber(HKEY_LOCAL_MACHINE, L"SYSTEM\\CurrentControlSet\\Control\\DeviceGuard\\Scenarios\\HypervisorEnforcedCodeIntegrity", L"Enabled", hvci);
    wchar_t cpu[96]{}, plan[64]{};
    RegText(HKEY_LOCAL_MACHINE, L"HARDWARE\\DESCRIPTION\\System\\CentralProcessor\\0", L"ProcessorNameString", cpu, 96);
    RegNumber(HKEY_LOCAL_MACHINE, L"HARDWARE\\DESCRIPTION\\System\\CentralProcessor\\0", L"~MHz", mhz);
    RegText(HKEY_LOCAL_MACHINE, L"SYSTEM\\CurrentControlSet\\Control\\Power\\User\\PowerSchemes", L"ActivePowerScheme", plan, 64);
    const char* planName = PlanName(plan);
    wchar_t* trimmed = cpu;
    while(*trimmed == L' ') ++trimmed;
    for(size_t n = wcslen(trimmed); n && trimmed[n - 1] == L' '; --n) trimmed[n - 1] = 0;
    SYSTEM_INFO info{};
    GetNativeSystemInfo(&info);
    DWORD_PTR processMask = 0, systemMask = 0;
    GetProcessAffinityMask(GetCurrentProcess(), &processMask, &systemMask);
    Log("system: Windows %lu.%lu.%lu.%lu; CPU %ls (%lu MHz), %lu logical processors; power plan %s%ls; GPU scheduling %s; memory integrity %s; "
        "rFactor priority class %lx, affinity %08lx of %08lx",
        os.dwMajorVersion, os.dwMinorVersion, os.dwBuildNumber, ubr, trimmed, mhz, info.dwNumberOfProcessors,
        planName ? planName : "", planName ? L"" : plan, hagsKnown ? (hags == 2 ? "on" : "off") : "not set (Windows default)",
        hvciKnown ? (hvci ? "on" : "off") : "unknown", GetPriorityClass(GetCurrentProcess()), unsigned(processMask), unsigned(systemMask));

    // Graphics and VR DLLs' versions; then every DLL from outside Windows.
    char line[1900];
    size_t used = sprintf_s(line, "system: graphics");
    for(const wchar_t* name : {L"d3d9on12.dll", L"d3d12.dll", L"D3D12Core.dll", L"d3d11.dll", L"dxgi.dll", L"nvldumd.dll", L"nvwgf2um.dll",
                               L"nvd3dum.dll", L"amdxc32.dll", L"igd12um32xe.dll", L"vrclient.dll"}) {
        HMODULE module = GetModuleHandleW(name);
        if(!module) continue;
        char version[32];
        if(!ModuleVersion(module, version, sizeof version)) strcpy_s(version, "?");
        used += sprintf_s(line + used, sizeof line - used, " %ls %s", name, version);
    }
    Log("%s", line);
    HMODULE handles[std::size(modules)]{};
    DWORD needed = 0;
    wchar_t windows[MAX_PATH]{};
    const UINT windowsLength = GetWindowsDirectoryW(windows, MAX_PATH);
    unsigned outside = 0, total = 0;
    used = 0;
    if(K32EnumProcessModules(GetCurrentProcess(), handles, sizeof handles, &needed)) {
        total = (std::min)(unsigned(needed / sizeof(HMODULE)), unsigned(std::size(handles)));
        for(unsigned i = 1; i < total; ++i) { // [0] is rFactor.exe
            wchar_t path[MAX_PATH]{};
            if(!GetModuleFileNameW(handles[i], path, MAX_PATH)) continue;
            if(windowsLength && _wcsnicmp(path, windows, windowsLength) == 0 && path[windowsLength] == L'\\') continue;
            char version[32];
            ModuleVersion(handles[i], version, sizeof version);
            if(used + MAX_PATH + 40 > sizeof line) { Log("system: DLLs from outside Windows:%s", line); used = 0; }
            used += sprintf_s(line + used, sizeof line - used, " %ls%s%s;", path, version[0] ? " " : "", version);
            ++outside;
        }
    }
    if(used) Log("system: DLLs from outside Windows:%s", line);
    Log("system: %u DLLs loaded, %u of them from outside Windows", total, outside);
    LogFlush();
}

} // namespace rf1vr
