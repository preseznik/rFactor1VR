#include "common.h"
#include <MinHook.h>
#include <dbghelp.h>
#include <cstdio>
#include <cwchar>

// Diagnostic logging from the launcher's Logs tab (RF1VR_ACTIVE=1 only):
//  - RF1VR_FILE_OPENS=1: a ring of the last kOpens files opened through CreateFileA/W in the whole
//    process (the game, its CRT, the drivers), logged when rFactor crashes and when it closes. Loose
//    track files (GMT, AIW, SCN) show by name; a file read from inside a MAS archive shows as the MAS.
//  - RF1VR_FULL_DUMP=1: a full-memory minidump (<log dir>\rFactor-<pid>.dmp) when rFactor crashes.
// "Crashes" means an exception nothing handled: the top-level exception filter. This filter stays
// ours: the game's own SetUnhandledExceptionFilter calls (its CRT, Steam's tier0) are kept and called
// after it. First-chance faults the game or the renderer handle themselves (early_watch.cpp logs
// those) write nothing.
namespace rf1vr {
namespace {

// ---- the last files opened ----
constexpr unsigned kOpens = 64;
constexpr DWORD kPending = 0xFFFFFFFF;

struct PathTail {
    wchar_t text[180];
    bool truncated;         // the path's start was cut (the end, with the file name, is kept)
};

struct OpenEntry {
    volatile LONG sequence; // 1-based entry number; 0 while the entry is being written
    DWORD thread;
    DWORD millis;           // since the ring started
    volatile DWORD lastMillis; // the last repeat
    volatile LONG repeats;  // the same open again right after it (rFactor's trace rewrites tracedyn.txt every second)
    DWORD access, disposition;
    volatile DWORD result;  // kPending inside CreateFile, 0 opened, else the error code (of the last repeat)
    char api;               // 'A' or 'W'
    PathTail path;
};

OpenEntry opens[kOpens];
volatile LONG openCount = 0;  // entries
volatile LONG totalOpens = 0; // opens, repeats included
ULONGLONG ringStart = 0;
bool ringOn = false;
thread_local int insideCreateFile = 0; // CreateFileA may call CreateFileW: one entry per open

using CreateFileAFn = HANDLE(WINAPI*)(LPCSTR, DWORD, DWORD, LPSECURITY_ATTRIBUTES, DWORD, DWORD, HANDLE);
using CreateFileWFn = HANDLE(WINAPI*)(LPCWSTR, DWORD, DWORD, LPSECURITY_ATTRIBUTES, DWORD, DWORD, HANDLE);
CreateFileAFn realCreateFileA{};
CreateFileWFn realCreateFileW{};

// Device paths (\\.\pipe, \\?\hid#...) are not game files: controller polling must not push the
// game's files out of the ring.
bool IsDevicePath(const wchar_t* path) {
    if(path[0] != L'\\' || path[1] != L'\\' || (path[2] != L'.' && path[2] != L'?') || path[3] != L'\\') return false;
    return !(path[2] == L'?' && path[4] && path[5] == L':'); // \\?\C:\... is a file
}

// The path's end (SEH: a bad pointer from the caller only loses the name).
void CopyPath(PathTail& out, const wchar_t* path) {
    __try {
        const size_t length = wcslen(path);
        const size_t room = _countof(out.text) - 1;
        const wchar_t* from = length > room ? path + (length - room) : path;
        out.truncated = length > room;
        wmemcpy(out.text, from, (length > room ? room : length));
        out.text[length > room ? room : length] = 0;
    } __except(EXCEPTION_EXECUTE_HANDLER) {
        wcscpy_s(out.text, L"(unreadable name)");
        out.truncated = false;
    }
}

LONG RecordOpen(char api, const wchar_t* path, DWORD access, DWORD disposition) {
    if(!path) return 0;
    bool device = false;
    __try {
        device = IsDevicePath(path);
    } __except(EXCEPTION_EXECUTE_HANDLER) {
        return 0;
    }
    if(device) return 0;
    PathTail tail;
    CopyPath(tail, path);
    InterlockedIncrement(&totalOpens);
    const DWORD now = DWORD(GetTickCount64() - ringStart);
    const DWORD thread = GetCurrentThreadId();
    // The same open as the newest entry, by the same thread: counted there, so a file rewritten over
    // and over does not push everything else out of the ring.
    const LONG newest = openCount;
    if(newest > 0) {
        OpenEntry& last = opens[unsigned(newest - 1) % kOpens];
        if(last.sequence == newest && last.thread == thread && last.api == api && last.access == access &&
           last.disposition == disposition && last.path.truncated == tail.truncated && wcscmp(last.path.text, tail.text) == 0) {
            InterlockedIncrement(&last.repeats);
            last.lastMillis = now;
            last.result = kPending;
            return newest;
        }
    }
    const LONG number = InterlockedIncrement(&openCount);
    OpenEntry& entry = opens[unsigned(number - 1) % kOpens];
    InterlockedExchange(&entry.sequence, 0);
    entry.thread = thread;
    entry.millis = now;
    entry.lastMillis = now;
    entry.repeats = 0;
    entry.access = access;
    entry.disposition = disposition;
    entry.result = kPending;
    entry.api = api;
    entry.path = tail;
    InterlockedExchange(&entry.sequence, number);
    return number;
}

void FinishOpen(LONG number, HANDLE handle) {
    if(!number) return;
    OpenEntry& entry = opens[unsigned(number - 1) % kOpens];
    if(entry.sequence == number) entry.result = handle == INVALID_HANDLE_VALUE ? GetLastError() : 0;
}

HANDLE WINAPI HookCreateFileW(LPCWSTR path, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES security, DWORD disposition,
                              DWORD flags, HANDLE templateFile) {
    if(insideCreateFile) return realCreateFileW(path, access, share, security, disposition, flags, templateFile);
    const LONG number = RecordOpen('W', path, access, disposition);
    ++insideCreateFile;
    const HANDLE handle = realCreateFileW(path, access, share, security, disposition, flags, templateFile);
    --insideCreateFile;
    const DWORD error = GetLastError();
    FinishOpen(number, handle);
    SetLastError(error);
    return handle;
}

HANDLE WINAPI HookCreateFileA(LPCSTR path, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES security, DWORD disposition,
                              DWORD flags, HANDLE templateFile) {
    if(insideCreateFile) return realCreateFileA(path, access, share, security, disposition, flags, templateFile);
    LONG number = 0;
    if(path) {
        wchar_t wide[512];
        int converted = 0;
        __try {
            converted = MultiByteToWideChar(CP_ACP, 0, path, -1, wide, _countof(wide));
        } __except(EXCEPTION_EXECUTE_HANDLER) {
            converted = 0;
        }
        if(!converted) {
            // Longer than the buffer (or unreadable): keep the end, where the file name is.
            __try {
                const size_t length = strlen(path);
                const char* tail = length > 400 ? path + (length - 400) : path;
                converted = MultiByteToWideChar(CP_ACP, 0, tail, -1, wide, _countof(wide));
            } __except(EXCEPTION_EXECUTE_HANDLER) {
                converted = 0;
            }
        }
        if(converted) number = RecordOpen('A', wide, access, disposition);
    }
    ++insideCreateFile;
    const HANDLE handle = realCreateFileA(path, access, share, security, disposition, flags, templateFile);
    --insideCreateFile;
    const DWORD error = GetLastError();
    FinishOpen(number, handle);
    SetLastError(error);
    return handle;
}

const char* DispositionName(DWORD disposition) {
    switch(disposition) {
    case CREATE_NEW: return "create-new";
    case CREATE_ALWAYS: return "create";
    case OPEN_EXISTING: return "open";
    case OPEN_ALWAYS: return "open-always";
    case TRUNCATE_EXISTING: return "truncate";
    default: return "?";
    }
}

// ---- the crash: top-level exception filter ----
LPTOP_LEVEL_EXCEPTION_FILTER chained{}; // what the game last set (it believes that is the filter)
using SetFilterFn = LPTOP_LEVEL_EXCEPTION_FILTER(WINAPI*)(LPTOP_LEVEL_EXCEPTION_FILTER);
SetFilterFn realSetFilter{};
using MiniDumpWriteDumpFn = BOOL(WINAPI*)(HANDLE, DWORD, HANDLE, MINIDUMP_TYPE, PMINIDUMP_EXCEPTION_INFORMATION,
                                          PMINIDUMP_USER_STREAM_INFORMATION, PMINIDUMP_CALLBACK_INFORMATION);
MiniDumpWriteDumpFn writeDump{};
volatile LONG crashHandled = 0;
HANDLE crashDone{}; // set once the first crash is logged and dumped: other crashing threads wait for it

struct CrashWork {
    EXCEPTION_POINTERS* info;
    DWORD thread;
};

void WriteDump(const CrashWork& work) {
    const Config& config = GetConfig();
    if(!writeDump || !config.logDir[0]) {
        Log("crash dump: not written (%s)", writeDump ? "no log folder" : "dbghelp.dll unavailable");
        return;
    }
    wchar_t path[MAX_PATH]{};
    swprintf_s(path, L"%s\\rFactor-%lu.dmp", config.logDir, GetCurrentProcessId());
    Log("crash dump: writing a full-memory dump to %ls", path);
    LogFlush();
    const HANDLE file = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if(file == INVALID_HANDLE_VALUE) {
        Log("crash dump: could not create the file: error %lu", GetLastError());
        return;
    }
    MINIDUMP_EXCEPTION_INFORMATION exception{work.thread, work.info, FALSE};
    const auto type = static_cast<MINIDUMP_TYPE>(MiniDumpWithFullMemory | MiniDumpWithFullMemoryInfo | MiniDumpWithHandleData |
                                                 MiniDumpWithThreadInfo | MiniDumpWithUnloadedModules);
    const ULONGLONG started = GetTickCount64();
    const BOOL ok = writeDump(GetCurrentProcess(), GetCurrentProcessId(), file, type, &exception, nullptr, nullptr);
    const DWORD error = ok ? 0 : GetLastError();
    LARGE_INTEGER size{};
    GetFileSizeEx(file, &size);
    CloseHandle(file);
    if(ok)
        Log("crash dump: written, %.0f MB in %.1f s", double(size.QuadPart) / 1048576.0, double(GetTickCount64() - started) / 1000.0);
    else
        Log("crash dump: MiniDumpWriteDump failed: error %08lx", error);
}

// On its own thread: the crashing thread may have no stack left (stack overflow), and a dump of the
// process is best written from a thread other than the one it describes.
DWORD WINAPI CrashThread(void* parameter) {
    const CrashWork& work = *static_cast<const CrashWork*>(parameter);
    const EXCEPTION_RECORD& record = *work.info->ExceptionRecord;
    Log("CRASH: unhandled exception %08lx at %p on thread %lu", record.ExceptionCode, record.ExceptionAddress, work.thread);
    if(ringOn) LogFileOpens("at the crash");
    if(GetConfig().fullDump) WriteDump(work);
    LogFlush();
    return 0;
}

LONG WINAPI OnUnhandled(EXCEPTION_POINTERS* info) {
    if(InterlockedExchange(&crashHandled, 1) == 0) {
        CrashWork work{info, GetCurrentThreadId()};
        if(HANDLE thread = CreateThread(nullptr, 256 * 1024, CrashThread, &work, 0, nullptr)) {
            WaitForSingleObject(thread, 180000);
            CloseHandle(thread);
        }
        if(crashDone) SetEvent(crashDone);
    } else if(crashDone) {
        WaitForSingleObject(crashDone, 180000); // a second thread crashing: the dump of the first comes first
    }
    // Then whatever the game set (Steam's crash reporter, the CRT): Windows Error Reporting runs after it
    // only if it returns EXCEPTION_CONTINUE_SEARCH.
    const LPTOP_LEVEL_EXCEPTION_FILTER next = chained;
    const bool overflow = info->ExceptionRecord->ExceptionCode == EXCEPTION_STACK_OVERFLOW; // no stack for logging
    if(!next) {
        if(!overflow) { Log("crash: no earlier exception filter; Windows Error Reporting next"); LogFlush(); }
        return EXCEPTION_CONTINUE_SEARCH;
    }
    if(!overflow) {
        HMODULE module{};
        wchar_t name[MAX_PATH]{};
        if(GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                              reinterpret_cast<LPCWSTR>(next), &module))
            GetModuleFileNameW(module, name, MAX_PATH);
        const wchar_t* leaf = wcsrchr(name, L'\\');
        Log("crash: calling the earlier exception filter %p (%ls+%x)", reinterpret_cast<void*>(next), leaf ? leaf + 1 : name,
            unsigned(reinterpret_cast<uintptr_t>(next) - reinterpret_cast<uintptr_t>(module)));
        LogFlush();
    }
    const LONG result = next(info);
    if(!overflow) {
        Log("crash: it returned %ld (%s)", result, result == EXCEPTION_CONTINUE_SEARCH ? "Windows Error Reporting next" :
                                                  result == EXCEPTION_EXECUTE_HANDLER ? "the process ends without Windows Error Reporting" : "execution continues");
        LogFlush();
    }
    return result;
}

LPTOP_LEVEL_EXCEPTION_FILTER WINAPI HookSetFilter(LPTOP_LEVEL_EXCEPTION_FILTER filter) {
    if(filter == OnUnhandled) return chained;
    return reinterpret_cast<LPTOP_LEVEL_EXCEPTION_FILTER>(
        InterlockedExchangePointer(reinterpret_cast<void* volatile*>(&chained), reinterpret_cast<void*>(filter)));
}

template <typename T> MH_STATUS Hook(const wchar_t* module, const char* name, T detour, T* original) {
    HMODULE handle = GetModuleHandleW(module);
    void* target = handle ? reinterpret_cast<void*>(GetProcAddress(handle, name)) : nullptr;
    MH_STATUS status = target ? MH_CreateHook(target, reinterpret_cast<void*>(detour), reinterpret_cast<void**>(original))
                              : MH_ERROR_FUNCTION_NOT_FOUND;
    if(status == MH_OK) status = MH_EnableHook(target);
    return status;
}

} // namespace

void LogFileOpens(const char* when) noexcept {
    if(!ringOn) return;
    const LONG total = openCount;
    const LONG first = total > LONG(kOpens) ? total - LONG(kOpens) + 1 : 1;
    Log("last %ld files opened (%s; %ld opens in all), oldest first, an open repeated right after itself on one line:",
        total - first + 1, when, totalOpens);
    for(LONG number = first; number <= total; ++number) {
        const OpenEntry& entry = opens[unsigned(number - 1) % kOpens];
        if(entry.sequence != number) {
            Log("  #%ld (being written)", number);
            continue;
        }
        char result[32];
        if(entry.result == kPending) strcpy_s(result, "inside CreateFile");
        else if(entry.result == 0) strcpy_s(result, "ok");
        else sprintf_s(result, "error %lu", entry.result);
        char repeats[64]{};
        if(entry.repeats > 0) sprintf_s(repeats, " (and %ld more times until %.3f s)", entry.repeats, entry.lastMillis / 1000.0);
        Log("  #%-5ld %8.3f s thread %5lu %c %-11s %s%s%ls -> %s%s", number, entry.millis / 1000.0, entry.thread, entry.api,
            DispositionName(entry.disposition), (entry.access & GENERIC_WRITE) ? "write " : "", entry.path.truncated ? "..." : "",
            entry.path.text, result, repeats);
    }
    LogFlush();
}

// Dev tests only (RF1VR_CRASH_TEST=N): N s after the first present, an access violation on the
// render thread that nothing in the renderer handles, to check the crash log and dump.
void CrashTestTick(double seconds) noexcept {
    static bool done = false;
    const unsigned at = GetConfig().crashTest;
    if(done || !at || seconds < at) return;
    done = true;
    Log("crash test: writing to address 0x10 now");
    LogFlush();
    *reinterpret_cast<volatile int*>(uintptr_t(0x10)) = 1;
}

void StartCrashWatch() noexcept {
    const Config& config = GetConfig();
    if(!config.fullDump && !config.fileOpens) return;
    if(config.fullDump) {
        // Loaded now: loading a DLL inside a crash can deadlock on the loader lock.
        if(HMODULE dbghelp = LoadLibraryExW(L"dbghelp.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32))
            writeDump = reinterpret_cast<MiniDumpWriteDumpFn>(GetProcAddress(dbghelp, "MiniDumpWriteDump"));
        Log("crash watch: full-memory dump on a crash, into %ls (dbghelp %s)", config.logDir, writeDump ? "ok" : "MISSING");
    }
    if(config.fileOpens) {
        ringStart = GetTickCount64();
        ringOn = true;
        // KernelBase: every caller's CreateFile ends there (kernel32's are stubs that jump to it).
        const MH_STATUS w = Hook(L"kernelbase.dll", "CreateFileW", &HookCreateFileW, &realCreateFileW);
        const MH_STATUS a = Hook(L"kernelbase.dll", "CreateFileA", &HookCreateFileA, &realCreateFileA);
        Log("crash watch: last %u file opens kept (CreateFileW %s, CreateFileA %s)", kOpens, MH_StatusToString(w), MH_StatusToString(a));
        if(w != MH_OK && a != MH_OK) ringOn = false;
    }
    crashDone = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    // The hook, then ours: whatever the game sets from now on is chained behind ours.
    const MH_STATUS set = Hook(L"kernelbase.dll", "SetUnhandledExceptionFilter", &HookSetFilter, &realSetFilter);
    if(set == MH_OK) {
        const LPTOP_LEVEL_EXCEPTION_FILTER previous = realSetFilter(OnUnhandled);
        // A filter the game set in between went to the hook (chained) already and is newer than previous.
        if(previous && previous != OnUnhandled)
            InterlockedCompareExchangePointer(reinterpret_cast<void* volatile*>(&chained), reinterpret_cast<void*>(previous), nullptr);
    } else {
        chained = SetUnhandledExceptionFilter(OnUnhandled); // the game can still replace it
    }
    Log("crash watch: top-level exception filter %s (earlier filter %p)", set == MH_OK ? "kept first" : MH_StatusToString(set),
        reinterpret_cast<void*>(chained));
    LogFlush();
}

} // namespace rf1vr
