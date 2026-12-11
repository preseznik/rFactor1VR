#include "seat_panel.h"
#include "live_bindings.h"
#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <iterator>

// The in-game seat and HUD panel (after GRIDAUTOSPORTVR's bridge/seat.cpp; its picture is
// seat_panel_paint.cpp, its OpenXR quad vr_screen.cpp, its input filter input_filter.cpp).
//
// It opens only in the cockpit in VR. Seat page: up / down move the eyepoint up and down, back /
// forward back and forward, left / right sideways, 1 cm a press, at most 50 cm each way. HUD page
// (page key or button): up / down move the HUD 1 cm, back / forward bring it closer or further (5 cm
// within 1 m, else 10 cm; 40-400 cm), left / right 1 cm sideways (at most 1 m), smaller / larger its
// width by 5 cm (20-400 cm). Changes show at once. Save (or open again) closes and keeps both pages;
// Cancel puts back what the panel opened with; Reset puts the page shown back to the launch's values.
// Held directions and sizes repeat (after 350 ms, then every 90 ms).
//
// Three inputs work at once, each set on the launcher's Controls tab: keyboard keys
// (RF1VR_PANEL_KEYS; Shift with back / forward is left / right; Enter saves, Esc cancels, Backspace
// resets, numpad + / - size), Xbox controllers (RF1VR_PANEL_PAD, read through XInput here), and
// wheel or other controller buttons, which the launcher watches and writes to
// <log dir>\panel-wheel.state ("SEQUENCE MASK", a bit per action held; RF1VR_PANEL_WHEEL=1).
// Keys count only while the game window is in front, as rFactor's own.
//
// Saving writes <log dir>\seat-panel.txt; the launcher's session supervisor puts the values into the
// launcher's presets (the car's or the mod's, as the launch's values came from: RF1VR_SEAT_FOR /
// RF1VR_HUD_FOR say which), so the next launch starts with them. A page goes into the file once a
// save changed it during the session.
namespace rf1vr::panel {
namespace {

constexpr int seatLimit = 50, hudDistanceMin = 40, hudDistanceMax = 400, hudDropLimit = 100, hudWidthMin = 20,
              hudWidthMax = 400, hudRightLimit = 100, widthStep = 5;

// Render thread only, except the blocking flags below.
bool configured{}, open{}, hudPage{}, sideways{}, padSeen{}, seatTouched{}, hudTouched{}, appEditing{};
Placement initial{}, live{}, before{}, saved{};
unsigned version = 1;
unsigned held{};                        // actions held at the last poll (all inputs)
unsigned padHeld{};                     // controller and wheel actions held in this poll
ULONGLONG repeatAt[ActionCount]{};
std::atomic<bool> blockedKeys[256]{};   // read by the input filter and the window procedure
std::atomic<bool> blockControllers{};
bool swallowKeys[256]{};                // panel keys still held after it closed
bool swallowPad{};                      // controller / wheel panel buttons still held after it closed
unsigned saves{};

int Clamp(int value, int low, int high) { return value < low ? low : value > high ? high : value; }
int Centimetres(float metres) { return int(std::lround(metres * 100)); }

void Configure() {
    if(configured) return;
    configured = true;
    const Config& c = GetConfig();
    initial = {Clamp(Centimetres(c.seat[0]), -seatLimit, seatLimit), Clamp(Centimetres(c.seat[1]), -seatLimit, seatLimit),
               Clamp(Centimetres(c.seat[2]), -seatLimit, seatLimit), Clamp(Centimetres(c.hudDistance), hudDistanceMin, hudDistanceMax),
               Clamp(Centimetres(c.hudDrop), -hudDropLimit, hudDropLimit), Clamp(Centimetres(c.hudWidth), hudWidthMin, hudWidthMax),
               Clamp(Centimetres(c.hudRight), -hudRightLimit, hudRightLimit)};
    live = before = saved = initial;
}

bool SameSeat(const Placement& a, const Placement& b) {
    return a.seatRight == b.seatRight && a.seatUp == b.seatUp && a.seatForward == b.seatForward;
}
bool SameHud(const Placement& a, const Placement& b) {
    return a.hudDistance == b.hudDistance && a.hudDrop == b.hudDrop && a.hudWidth == b.hudWidth && a.hudRight == b.hudRight;
}

// <log dir>\seat-panel.txt, replaced whole (written beside it, then moved over it).
bool Store() {
    const Config& c = GetConfig();
    if(!c.logDir[0]) return false;
    wchar_t path[MAX_PATH], temp[MAX_PATH];
    swprintf_s(path, L"%s\\seat-panel.txt", c.logDir);
    swprintf_s(temp, L"%s\\seat-panel.txt.tmp", c.logDir);
    FILE* file = _wfsopen(temp, L"wb", _SH_DENYWR);
    if(!file) return false;
    fprintf(file, "# rFactor 1 VR in-game seat and HUD panel, save %u: seat right up forward; hud distance drop width right (centimetres)\n",
            saves);
    if(seatTouched) fprintf(file, "seat %d %d %d\n", saved.seatRight, saved.seatUp, saved.seatForward);
    if(hudTouched) fprintf(file, "hud %d %d %d %d\n", saved.hudDistance, saved.hudDrop, saved.hudWidth, saved.hudRight);
    const bool closed = fclose(file) == 0;
    return closed && MoveFileExW(temp, path, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH);
}

// Closing: keys and buttons still held stay away from the game until released.
void Close() {
    open = false;
    for(int vk = 1; vk < 256; ++vk)
        if(blockedKeys[vk] && (GetAsyncKeyState(vk) & 0x8000)) swallowKeys[vk] = true;
    if(padHeld) swallowPad = true;
    ++version;
}

void StepHudDistance(int direction) {
    int step = 0;
    if(direction > 0) step = live.hudDistance < 100 ? 5 : 10;
    else if(direction < 0) step = live.hudDistance <= 100 ? -5 : -10;
    live.hudDistance = Clamp(live.hudDistance + step, hudDistanceMin, hudDistanceMax);
}

bool Repeats(int action) { return action >= Up && action <= Larger; }

void Act(int action, bool repeat) {
    if(!open) {
        if(action != Open || repeat) return;
        open = true;
        hudPage = false;
        before = live;
        ++version;
        Log("seat panel: opened (seat %d %d %d cm, HUD %d cm ahead, %d cm down, %d cm wide, %d cm right)", live.seatRight, live.seatUp,
            live.seatForward, live.hudDistance, live.hudDrop, live.hudWidth, live.hudRight);
        return;
    }
    switch(action) {
    case Page:
        if(!repeat) hudPage = !hudPage;
        break;
    case Cancel:
        if(repeat) return;
        live = before;
        Log("seat panel: cancelled");
        Close();
        return;
    case Open:
    case Save: {
        if(repeat) return;
        seatTouched = seatTouched || !SameSeat(live, saved);
        hudTouched = hudTouched || !SameHud(live, saved);
        saved = live;
        ++saves;
        const bool stored = (!seatTouched && !hudTouched) || Store();
        Log("seat panel: saved%s: seat %d %d %d cm (for %ls), HUD %d cm ahead, %d cm down, %d cm wide, %d cm right (for %ls)",
            stored ? "" : " (seat-panel.txt NOT written)", live.seatRight, live.seatUp, live.seatForward, GetConfig().seatFor,
            live.hudDistance, live.hudDrop, live.hudWidth, live.hudRight, GetConfig().hudFor);
        Close();
        return;
    }
    default:
        if(hudPage) {
            switch(action) {
            case Up: live.hudDrop = Clamp(live.hudDrop - 1, -hudDropLimit, hudDropLimit); break;
            case Down: live.hudDrop = Clamp(live.hudDrop + 1, -hudDropLimit, hudDropLimit); break;
            case Back: StepHudDistance(-1); break;
            case Forward: StepHudDistance(1); break;
            case Left: live.hudRight = Clamp(live.hudRight - 1, -hudRightLimit, hudRightLimit); break;
            case Right: live.hudRight = Clamp(live.hudRight + 1, -hudRightLimit, hudRightLimit); break;
            case Smaller: live.hudWidth = Clamp(live.hudWidth - widthStep, hudWidthMin, hudWidthMax); break;
            case Larger: live.hudWidth = Clamp(live.hudWidth + widthStep, hudWidthMin, hudWidthMax); break;
            case Reset:
                if(repeat) return;
                live.hudDistance = initial.hudDistance; live.hudDrop = initial.hudDrop;
                live.hudWidth = initial.hudWidth; live.hudRight = initial.hudRight;
                break;
            default: return;
            }
        } else {
            switch(action) {
            case Up: live.seatUp = Clamp(live.seatUp + 1, -seatLimit, seatLimit); break;
            case Down: live.seatUp = Clamp(live.seatUp - 1, -seatLimit, seatLimit); break;
            case Back: live.seatForward = Clamp(live.seatForward - 1, -seatLimit, seatLimit); break;
            case Forward: live.seatForward = Clamp(live.seatForward + 1, -seatLimit, seatLimit); break;
            case Left: live.seatRight = Clamp(live.seatRight - 1, -seatLimit, seatLimit); break;
            case Right: live.seatRight = Clamp(live.seatRight + 1, -seatLimit, seatLimit); break;
            case Reset:
                if(repeat) return;
                live.seatRight = initial.seatRight; live.seatUp = initial.seatUp; live.seatForward = initial.seatForward;
                break;
            default: return; // smaller / larger size the HUD only
            }
        }
    }
    ++version;
}

// ---- inputs ----
bool KeyDown(unsigned vk) { return vk && !bindings::BlocksKey(vk) && (GetAsyncKeyState(int(vk)) & 0x8000) != 0; }

bool GameInFront() {
    DWORD process = 0;
    const HWND foreground = GetForegroundWindow();
    if(foreground) GetWindowThreadProcessId(foreground, &process);
    return process == GetCurrentProcessId();
}

// The keyboard's actions held now. Shift turns back / forward into left / right.
unsigned KeyboardActions(bool shift) {
    const unsigned* keys = GetConfig().panelKeys;
    unsigned actions = 0;
    for(int i = 0; i < KeyCount; ++i) {
        if(!KeyDown(keys[i])) continue;
        int action = i;
        if(shift && i == Back) action = Left;
        else if(shift && i == Forward) action = Right;
        actions |= 1u << action;
    }
    if(KeyDown(VK_RETURN)) actions |= 1u << Save;
    if(KeyDown(VK_ESCAPE)) actions |= 1u << Cancel;
    if(KeyDown(VK_BACK)) actions |= 1u << Reset;
    if(KeyDown(VK_ADD)) actions |= 1u << Larger;
    if(KeyDown(VK_SUBTRACT)) actions |= 1u << Smaller;
    return actions;
}

// XInput, loaded when first needed. A disconnected slot is asked again only every 2 s (asking an
// empty slot is slow).
struct PadState { DWORD packet; WORD buttons; BYTE leftTrigger, rightTrigger; SHORT lx, ly, rx, ry; };
using XInputGetStateFn = DWORD(WINAPI*)(DWORD, PadState*);
XInputGetStateFn xinputGetState{};
bool xinputTried{};
ULONGLONG padRetry[4]{};

unsigned PadActions(ULONGLONG now) {
    if(!xinputTried) {
        xinputTried = true;
        HMODULE module = LoadLibraryExW(L"xinput1_4.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if(!module) module = LoadLibraryExW(L"xinput9_1_0.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if(module) xinputGetState = reinterpret_cast<XInputGetStateFn>(GetProcAddress(module, "XInputGetState"));
        Log("seat panel: XInput %s", xinputGetState ? "ready" : "not available (Xbox controller buttons do nothing)");
    }
    if(!xinputGetState) return 0;
    const unsigned long* pad = GetConfig().panelPad;
    unsigned actions = 0;
    for(DWORD user = 0; user < 4; ++user) {
        if(now < padRetry[user]) continue;
        PadState state{};
        if(xinputGetState(user, &state) != ERROR_SUCCESS) { padRetry[user] = now + 2000; continue; }
        padRetry[user] = 0;
        if(!padSeen) { padSeen = true; ++version; }
        const unsigned long mask = state.buttons | (state.leftTrigger > 64 ? 0x10000ul : 0) | (state.rightTrigger > 64 ? 0x20000ul : 0);
        for(int i = 0; i < ActionCount; ++i)
            if(pad[i] && (mask & pad[i]) == pad[i]) actions |= 1u << i;
    }
    return actions;
}

// The launcher's wheel buttons, read at most every 20 ms.
unsigned WheelActions(ULONGLONG now) {
    static ULONGLONG checked;
    static unsigned actions;
    static wchar_t path[MAX_PATH];
    const Config& c = GetConfig();
    if(!c.panelWheel || !c.logDir[0]) return 0;
    if(now - checked < 20) return actions;
    checked = now;
    if(!path[0]) swprintf_s(path, L"%s\\panel-wheel.state", c.logDir);
    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
    if(file == INVALID_HANDLE_VALUE) return actions = 0;
    char text[48]{};
    DWORD read = 0;
    ReadFile(file, text, sizeof text - 1, &read, nullptr);
    CloseHandle(file);
    unsigned sequence = 0, mask = 0;
    if(sscanf_s(text, "%u %u", &sequence, &mask) == 2) actions = mask & ((1u << ActionCount) - 1);
    return actions;
}

// Which keys the game must not see now, for the input filter and the game window.
void UpdateBlocking(bool cockpit) {
    const Config& c = GetConfig();
    bool block[256]{};
    if(open) {
        for(unsigned vk : c.panelKeys)
            if(vk) block[vk] = true;
        for(unsigned vk : {VK_RETURN, VK_ESCAPE, VK_BACK, VK_ADD, VK_SUBTRACT, VK_SHIFT, VK_LSHIFT, VK_RSHIFT}) block[vk] = true;
    } else if(cockpit && c.panelKeys[Open]) {
        block[c.panelKeys[Open]] = true; // it opens the panel here, not rFactor's control on the same key
    }
    for(int vk = 1; vk < 256; ++vk) {
        if(swallowKeys[vk] && !(GetAsyncKeyState(vk) & 0x8000)) swallowKeys[vk] = false;
        blockedKeys[vk] = block[vk] || swallowKeys[vk];
    }
    blockControllers = open || swallowPad;
}

} // namespace

Placement Current() noexcept { Configure(); return live; }

void BeginEdit() noexcept {
    Configure();
    if(open) return;
    appEditing = true;
    Act(Open, false);
}

void Edit(bool hud, Action action) noexcept {
    if(!appEditing) return;
    hudPage = hud;
    Act(action, false);
}

void EndEdit(bool save) noexcept {
    if(appEditing) Act(save ? Save : Cancel, false);
    appEditing = false;
}

void Poll(bool cockpit) noexcept {
    if(appEditing || bindings::Capturing()) return;
    Configure();
    const ULONGLONG now = GetTickCount64();
    if(open && !cockpit) {
        live = before;
        Log("seat panel: closed without saving (left the cockpit)");
        Close();
    }
    const bool front = GameInFront();
    const bool shift = front && (KeyDown(VK_SHIFT));
    if(open && shift != sideways) { sideways = shift; ++version; }
    const unsigned controller = PadActions(now), wheel = WheelActions(now);
    const unsigned pad = controller | wheel;
    padHeld = pad;
    const unsigned keys = front ? KeyboardActions(shift) : 0;
    const unsigned actions = keys | pad;
    for(int i = 0; i < ActionCount; ++i) {
        const unsigned bit = 1u << i;
        if(!(actions & bit)) continue;
        if(!(held & bit)) {
            repeatAt[i] = now + 350;
            if(cockpit && open) {
                static const char* names[ActionCount] = {"open / save", "up", "down", "back", "forward", "left", "right", "narrower",
                                                         "wider", "page", "save", "cancel", "reset"};
                Log("seat panel: %s (%s)", names[i], (keys & bit) ? "keyboard" : (controller & bit) ? "controller" : "wheel");
            }
            if(cockpit) Act(i, false);
        } else if(open && Repeats(i) && now >= repeatAt[i]) {
            repeatAt[i] = now + 90;
            Act(i, true);
        }
    }
    held = actions;
    if(swallowPad && !pad) swallowPad = false;
    UpdateBlocking(cockpit);
}

bool Shown(View& view) noexcept {
    if(!open || appEditing) return false;
    const Config& c = GetConfig();
    view.version = version;
    view.hudPage = hudPage;
    view.sideways = sideways;
    view.padSeen = padSeen;
    view.wheel = c.panelWheel;
    view.live = live;
    std::copy(std::begin(c.panelKeys), std::end(c.panelKeys), view.keys);
    std::copy(std::begin(c.panelPad), std::end(c.panelPad), view.pad);
    wcscpy_s(view.seatFor, c.seatFor[0] ? c.seatFor : L"This session");
    wcscpy_s(view.hudFor, c.hudFor[0] ? c.hudFor : L"This session");
    return true;
}

void SeatMetres(float (&metres)[3]) noexcept {
    Configure();
    metres[0] = float(live.seatRight) / 100;
    metres[1] = float(live.seatUp) / 100;
    metres[2] = float(live.seatForward) / 100;
}

void HudMetres(float& distance, float& drop, float& width, float& right) noexcept {
    Configure();
    distance = float(live.hudDistance) / 100;
    drop = float(live.hudDrop) / 100;
    width = float(live.hudWidth) / 100;
    right = float(live.hudRight) / 100;
}

bool BlocksKey(unsigned vk) noexcept { return vk < 256 && blockedKeys[vk]; }
bool BlocksControllers() noexcept { return blockControllers; }

} // namespace rf1vr::panel
