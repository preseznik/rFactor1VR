#include "common.h"
#include "live_bindings.h"
#define DIRECTINPUT_VERSION 0x0800
#include <dinput.h>
#include <atomic>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <mutex>

namespace rf1vr::bindings {
namespace {

// Each editable row owns one game scan code for the entire session. A new physical
// key can never be another row's original, so maps cannot chain and reset is safe.
struct Action {
    wchar_t name[64]{};
    unsigned original{}, key{};
};
struct Profile {
    Action actions[256]{};
    bool occupied[256]{};
    unsigned size{};

    bool Read(FILE* file) {
        char line[80]{}, tail{};
        unsigned rows{};
        if(!fgets(line,sizeof line,file) || sscanf_s(line,"RF1KEY1 %3u%c",&rows,&tail,1u) != 2 ||
           tail != '\n' || rows > 255) return false;
        for(unsigned i = 0; i < rows; ++i) {
            unsigned dik{};
            if(!fgets(line,sizeof line,file) || sscanf_s(line,"%3u%c",&dik,&tail,1u) != 2 ||
               tail != '\t' || !dik || dik > 255 || occupied[dik]) return false;
            occupied[dik] = true;
            const char* name = strchr(line,'\t') + 1;
            if(!strcmp(name,"-\n")) continue;
            size_t n = strlen(name);
            if(n < 2 || n > 64 || name[n-1] != '\n' || dik == DIK_ESCAPE || dik == 89) return false;
            auto& a = actions[size++];
            for(size_t j = 0; j < n-1; ++j) {
                if(name[j] < 32 || name[j] > 126) return false;
                a.name[j] = name[j];
            }
            a.original = a.key = dik;
        }
        return fgetc(file) == EOF && !ferror(file);
    }
};

Profile profile;
std::atomic<unsigned> count{};
std::mutex guard;
std::atomic<int> pending{-1};
std::atomic<unsigned> swallowVk{};
unsigned swallowDik{};
DWORD captureStart{}, released[256]{};
BYTE last[256]{}; // physical keys before any remapping
struct Press { bool held; unsigned target; };
Press buffered[256]{}; // keep each key-up paired with its key-down across a reset
wchar_t status[112] = L"No unique keyboard bindings in this profile.";

unsigned VirtualKey(unsigned dik) {
    if(dik == DIK_PAUSE) return VK_PAUSE;
    if(dik == DIK_NUMLOCK) return VK_NUMLOCK;
    if(dik == DIK_SYSRQ) return VK_SNAPSHOT;
    return MapVirtualKeyW((dik & 127) | (dik & 128 ? 0xe000 : 0),MAPVK_VSC_TO_VK);
}

void Release() {
    swallowDik = 0;
    swallowVk = 0;
}

void Take(unsigned dik) {
    DWORD pid{};
    GetWindowThreadProcessId(GetForegroundWindow(),&pid);
    if(pid != GetCurrentProcessId()) {
        pending = -1;
        wcscpy_s(status,L"Capture cancelled. Focus the game first.");
        return;
    }
    auto& action = profile.actions[pending.load()];
    swallowDik = dik;
    swallowVk = VirtualKey(dik);
    pending = -1;
    if(dik == DIK_ESCAPE) { wcscpy_s(status,L"Capture cancelled."); return; }
    for(unsigned i = 0; i < profile.size; ++i) {
        const auto& other = profile.actions[i];
        if(&other != &action && (other.original == dik || other.key == dik)) {
            swprintf_s(status,L"Key reserved for %ls.",other.name);
            return;
        }
    }
    const auto vk = swallowVk.load();
    if(dik != action.original && (profile.occupied[dik] || dik == 89 || !vk ||
       vk == VK_LWIN || vk == VK_RWIN || vk == VK_APPS || vk == VK_MENU || vk == VK_CONTROL ||
       vk == VK_SHIFT || vk == VK_BACK || vk == VK_RETURN || vk == VK_TAB)) {
        wcscpy_s(status,L"Key reserved by the game or a shortcut.");
        return;
    }
    action.key = dik;
    Log("apps: rebound %ls for this session",action.name);
    swprintf_s(status,L"%ls changed for this session.",action.name);
}

} // namespace

void Start() noexcept {
    const auto& config = GetConfig();
    if(!config.appsEdge || config.showroomPreview || !config.logDir[0]) return;
    wchar_t path[MAX_PATH+32]{};
    swprintf_s(path,L"%ls\\bindings.live",config.logDir);
    FILE* file{};
    if(_wfopen_s(&file,path,L"rb")) return;
    const bool ok = profile.Read(file);
    fclose(file);
    if(!ok) { Log("apps: rejected invalid keyboard snapshot"); return; }
    std::lock_guard lock(guard);
    if(profile.size) wcscpy_s(status,L"Changes last for this session only.");
    count = profile.size;
    Log("apps: %u unique keyboard bindings",profile.size);
}

unsigned Count() noexcept { return count.load(); }
const wchar_t* Name(unsigned i) noexcept { return i < Count() ? profile.actions[i].name : L""; }
std::wstring Key(unsigned i) {
    if(i >= Count()) return {};
    std::lock_guard lock(guard);
    const auto dik = profile.actions[i].key;
    if(dik == DIK_PAUSE) return L"Pause";
    if(dik == DIK_NUMLOCK) return L"Num Lock";
    wchar_t text[64]{};
    if(GetKeyNameTextW(LONG((dik & 127) << 16 | (dik & 128) << 17),text,64)) return text;
    return L"Key " + std::to_wstring(dik);
}
std::wstring Status() { std::lock_guard lock(guard); return status; }
bool Capturing() noexcept { return pending >= 0; }
bool BlocksKey(unsigned vk) noexcept { return vk && (Capturing() || vk == swallowVk.load()); }

void Capture(unsigned i) noexcept {
    if(i >= Count()) return;
    std::lock_guard lock(guard);
    if(swallowDik) { wcscpy_s(status,L"Release the previous key first."); return; }
    captureStart = GetTickCount();
    pending = int(i);
    wcscpy_s(status,L"Press a free key. Esc cancels.");
}
void Cancel() noexcept {
    std::lock_guard lock(guard);
    if(pending.exchange(-1) >= 0) wcscpy_s(status,L"Capture cancelled.");
}
void Reset(unsigned i) noexcept {
    if(i >= Count()) return;
    std::lock_guard lock(guard);
    pending = -1;
    auto& action = profile.actions[i];
    action.key = action.original;
    swprintf_s(status,L"%ls restored.",action.name);
}
void ResetAll() noexcept {
    std::lock_guard lock(guard);
    pending = -1;
    for(unsigned i = 0; i < Count(); ++i) profile.actions[i].key = profile.actions[i].original;
    wcscpy_s(status,L"Original session keys restored.");
}

void FilterState(BYTE* state, void (*maskPanel)(BYTE*)) noexcept {
    if(!Count()) { maskPanel(state); return; }
    std::lock_guard lock(guard);
    if(Capturing())
        for(unsigned dik = 1; dik < 256; ++dik)
            if((state[dik] & 128) && !(last[dik] & 128)) { Take(dik); break; }
    memcpy(last,state,sizeof last);
    if(swallowDik) {
        if(state[swallowDik] & 128) state[swallowDik] = 0;
        else {
            // A buffered copy of this press can still be waiting after the polled release.
            released[swallowDik] = GetTickCount();
            Release();
        }
    }
    // Capture sees raw physical keys. Mask the seat panel's inputs before rerouting them.
    maskPanel(state);
    for(unsigned i = 0; i < profile.size; ++i) {
        const auto& a = profile.actions[i];
        if(a.original == a.key) continue;
        state[a.original] = state[a.key];
        state[a.key] = 0;
    }
}

unsigned FilterEvent(unsigned dik, bool down, bool peek, unsigned timestamp) noexcept {
    if(!Count() || !dik || dik > 255) return dik;
    std::lock_guard lock(guard);
    auto& press = buffered[dik];
    // DirectInput event times use the GetTickCount clock. Signed differences handle wrap.
    if(timestamp && released[dik] && !press.held) {
        if(LONG(timestamp - released[dik]) <= 0) return 0;
        if(!peek) released[dik] = 0;
    }
    const bool fresh = down && !(last[dik] & 128) && (!timestamp || LONG(timestamp - captureStart) >= 0);
    if(!peek && Capturing() && fresh) Take(dik);
    unsigned target = dik;
    if(press.held) target = press.target;
    else if(dik == swallowDik || (Capturing() && fresh)) target = 0;
    else for(unsigned i = 0; i < profile.size; ++i) {
        const auto& a = profile.actions[i];
        if(dik == a.key) { target = a.original; break; }
        if(dik == a.original) { target = 0; break; }
    }
    if(!peek) {
        last[dik] = down ? 128 : 0;
        press = {down,target};
        if(!down && dik == swallowDik) Release();
    }
    return target;
}

} // namespace rf1vr::bindings
