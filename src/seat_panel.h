#pragma once
#include "common.h"

// The in-game seat and HUD panel (after GRIDAUTOSPORTVR's, bridge/seat.cpp there). In the cockpit
// in VR, the open key or button shows a panel in front of you: the seat page moves your eyepoint
// (right, up, forward) and the HUD page places the HUD (distance, height, sideways, width), live.
// Save keeps both for the launcher's preset; Cancel puts them back. See seat_panel.cpp.
namespace rf1vr::panel {

// The launcher's order (PanelControls.Actions, RF1VR_PANEL_PAD).
enum Action { Open, Up, Down, Back, Forward, Left, Right, Smaller, Larger, Page, Save, Cancel, Reset, ActionCount };
constexpr int KeyCount = 10; // keyboard keys up to Page (RF1VR_PANEL_KEYS); Enter, Esc, Backspace are fixed

// Centimetres, as the launcher's presets: seat offset and HUD placement.
struct Placement {
    int seatRight, seatUp, seatForward;
    int hudDistance, hudDrop, hudWidth, hudRight;
};

// What the panel's picture shows; version changes whenever it does.
struct View {
    unsigned version;
    bool hudPage, sideways, padSeen, wheel;
    Placement live;
    unsigned keys[KeyCount];
    unsigned long pad[ActionCount];
    wchar_t seatFor[96], hudFor[96];
};

// Render thread, each XR frame: keyboard, controllers and wheel; cockpit = in the car in stereo.
void Poll(bool cockpit) noexcept;
Placement Current() noexcept;
void BeginEdit() noexcept;
void Edit(bool hud, Action action) noexcept;
void EndEdit(bool save) noexcept;
bool Shown(View& view) noexcept;                       // false while closed
bool Paint(const View& view, BYTE* pixels, UINT width, UINT height) noexcept; // premultiplied BGRA (seat_panel_paint.cpp)
// The live placement (the launcher's values until the panel changes them), in metres.
void SeatMetres(float (&metres)[3]) noexcept;          // right, up, forward
void HudMetres(float& distance, float& drop, float& width, float& right) noexcept;

// What the game must not see now (input_filter.cpp and the game window): the panel's keys while it
// is open (and until released after it closes), its open key in the cockpit, and controller buttons
// and hats while it is open.
bool BlocksKey(unsigned vk) noexcept;
bool BlocksControllers() noexcept;
void InstallInputFilter() noexcept;                    // input_filter.cpp (at game code ready, VR only)

} // namespace rf1vr::panel
