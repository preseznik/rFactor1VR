#include "common.h"
#include <cwchar>

// The launcher's settings for a game that Steam started. SteamStub can refuse a direct start and
// have Steam start rFactor again by itself (steam -applaunch, exit code 53); that copy has none of
// the launcher's environment. So the launcher also writes the session's RF1VR_* and XR_RUNTIME_JSON
// values to RF1VR_Session.env next to rFactor.exe (UTF-16 lines NAME=VALUE, removed when the session
// ends), and when the environment has no RF1VR_ACTIVE they are taken from there: only while the
// launcher process that wrote it (RF1VR_SUPERVISOR) is still running, so a file left behind by a
// crash never turns VR on by itself. Called from DllMain: kernel32 only.

namespace rf1vr {
namespace {

bool fromFile = false;

bool Allowed(const wchar_t* name) {
    return wcsncmp(name, L"RF1VR_", 6) == 0 || wcscmp(name, L"XR_RUNTIME_JSON") == 0;
}

bool LauncherRunning(const wchar_t* pidText) {
    wchar_t* end{};
    const unsigned long pid = wcstoul(pidText, &end, 10);
    if(!pid || end == pidText || *end) return false;
    HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if(!process) return false;
    DWORD code = 0;
    wchar_t image[MAX_PATH]{};
    DWORD size = MAX_PATH;
    const bool alive = GetExitCodeProcess(process, &code) && code == STILL_ACTIVE && QueryFullProcessImageNameW(process, 0, image, &size);
    CloseHandle(process);
    const wchar_t* name = alive ? wcsrchr(image, L'\\') : nullptr;
    return name && _wcsicmp(name + 1, L"rFactor1VR.exe") == 0;
}

} // namespace

bool SessionFromFile() noexcept { return fromFile; }

void LoadSessionFile() noexcept {
    wchar_t probe[4]{};
    if(GetEnvironmentVariableW(L"RF1VR_ACTIVE", probe, 4)) return; // started by the launcher itself
    wchar_t path[MAX_PATH + 32]{};
    const DWORD length = GetModuleFileNameW(nullptr, path, MAX_PATH);
    wchar_t* slash = length && length < MAX_PATH ? wcsrchr(path, L'\\') : nullptr;
    if(!slash) return;
    wcscpy_s(slash + 1, _countof(path) - static_cast<size_t>(slash + 1 - path), L"RF1VR_Session.env");
    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
    if(file == INVALID_HANDLE_VALUE) return;
    static wchar_t text[8192];
    DWORD read = 0;
    const BOOL ok = ReadFile(file, text, sizeof text - sizeof(wchar_t), &read, nullptr);
    CloseHandle(file);
    if(!ok || read < 2 || read % 2 || read >= sizeof text - sizeof(wchar_t)) return; // unreadable or too long
    text[read / 2] = 0;
    wchar_t* cursor = text[0] == 0xFEFF ? text + 1 : text;

    // Split into NAME=VALUE lines in place; the launcher that wrote them must still be running.
    wchar_t* names[64]{};
    wchar_t* values[64]{};
    int count = 0;
    bool launcher = false;
    while(*cursor && count < 64) {
        wchar_t* line = cursor;
        wchar_t* next = wcschr(cursor, L'\n');
        if(next) { *next = 0; cursor = next + 1; }
        else cursor += wcslen(cursor);
        if(wchar_t* cr = wcschr(line, L'\r')) *cr = 0;
        wchar_t* equals = wcschr(line, L'=');
        if(!equals || equals == line) continue;
        *equals = 0;
        if(!Allowed(line)) continue;
        if(wcscmp(line, L"RF1VR_SUPERVISOR") == 0) launcher = LauncherRunning(equals + 1);
        names[count] = line;
        values[count++] = equals + 1;
    }
    if(!launcher) return;
    for(int i = 0; i < count; ++i) SetEnvironmentVariableW(names[i], values[i]);
    fromFile = true;
}

} // namespace rf1vr
