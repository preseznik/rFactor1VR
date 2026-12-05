// The in-game seat panel's picture, GRIDAUTOSPORTVR's layout (bridge/seat_panel.cpp there) in
// rFactor 1 VR's blue: a 768x1024 premultiplied BGRA image with the title, what the values apply to,
// a side view of the seat with arrows (UP / DOWN / BACK / FORWARD, or LEFT / RIGHT while Shift is
// held), the values and the keys. Its HUD page shows the HUD as a frame with the same arrows
// (CLOSER / FURTHER). vr_screen.cpp uploads it to the panel's OpenXR quad whenever View.version changes.
#include "seat_panel.h"
#include <algorithm>
#include <cwchar>
#include <objidl.h>
namespace Gdiplus { using std::min; using std::max; }
#include <gdiplus.h>

namespace rf1vr::panel {
namespace {
ULONG_PTR gdiplusToken;
bool gdiplusReady;

// A short name for a Windows virtual-key code.
void KeyName(unsigned vk, wchar_t (&out)[32]) {
    switch(vk) {
    case 0: wcscpy_s(out, L"\x2013"); return;
    case VK_TAB: wcscpy_s(out, L"Tab"); return;
    case VK_UP: wcscpy_s(out, L"Up"); return;
    case VK_DOWN: wcscpy_s(out, L"Down"); return;
    case VK_LEFT: wcscpy_s(out, L"Left"); return;
    case VK_RIGHT: wcscpy_s(out, L"Right"); return;
    case VK_PRIOR: wcscpy_s(out, L"Page Up"); return;
    case VK_NEXT: wcscpy_s(out, L"Page Down"); return;
    case VK_HOME: wcscpy_s(out, L"Home"); return;
    case VK_END: wcscpy_s(out, L"End"); return;
    case VK_INSERT: wcscpy_s(out, L"Insert"); return;
    case VK_DELETE: wcscpy_s(out, L"Delete"); return;
    case VK_SPACE: wcscpy_s(out, L"Space"); return;
    case VK_OEM_MINUS: wcscpy_s(out, L"-"); return;
    case VK_OEM_PLUS: wcscpy_s(out, L"+"); return;
    default: break;
    }
    if(vk >= VK_NUMPAD0 && vk <= VK_NUMPAD9) { swprintf_s(out, L"Num %u", vk - VK_NUMPAD0); return; }
    if(vk >= VK_F1 && vk <= VK_F24) { swprintf_s(out, L"F%u", vk - VK_F1 + 1); return; }
    const UINT scan = MapVirtualKeyW(vk, MAPVK_VK_TO_VSC);
    if(scan && GetKeyNameTextW(LONG(scan << 16), out, 32) > 0) return;
    swprintf_s(out, L"Key %u", vk);
}

void Centimetres(int value, wchar_t (&out)[16]) { swprintf_s(out, L"%+d cm", value); }

// A controller mask's buttons (XINPUT_GAMEPAD, 0x10000 / 0x20000 the triggers), or a dash for none.
void PadName(unsigned long mask, wchar_t (&out)[40]) {
    static const struct { unsigned long bit; const wchar_t* name; } buttons[] = {
        {0x0001, L"D-pad \x2191"}, {0x0002, L"D-pad \x2193"}, {0x0004, L"D-pad \x2190"}, {0x0008, L"D-pad \x2192"},
        {0x0010, L"Menu"}, {0x0020, L"View"}, {0x0040, L"L-stick"}, {0x0080, L"R-stick"}, {0x0100, L"LB"}, {0x0200, L"RB"},
        {0x1000, L"A"}, {0x2000, L"B"}, {0x4000, L"X"}, {0x8000, L"Y"}, {0x10000, L"LT"}, {0x20000, L"RT"}};
    out[0] = 0;
    for(const auto& b : buttons) {
        if(!(mask & b.bit)) continue;
        if(out[0]) wcscat_s(out, L"+");
        wcscat_s(out, b.name);
    }
    if(!out[0]) wcscpy_s(out, L"\x2013");
}
} // namespace

bool Paint(const View& view, BYTE* pixels, UINT width, UINT height) noexcept {
    using namespace Gdiplus;
    if(!gdiplusReady) {
        GdiplusStartupInput startup;
        if(GdiplusStartup(&gdiplusToken, &startup, nullptr) != Ok) return false;
        gdiplusReady = true;
    }
    Bitmap bitmap(INT(width), INT(height), INT(width * 4), PixelFormat32bppPARGB, pixels);
    if(bitmap.GetLastStatus() != Ok) return false;
    Graphics g(&bitmap);
    g.ScaleTransform(width / 768.f, height / 1024.f); // drawn in 768x1024 coordinates
    g.SetSmoothingMode(SmoothingModeAntiAlias);
    g.SetTextRenderingHint(TextRenderingHintAntiAliasGridFit);
    g.Clear(Color(238, 25, 27, 31));
    const Color accentColor(255, 110, 168, 255); // the launcher's dark-theme accent
    SolidBrush white(Color(255, 236, 240, 246)), accent(accentColor);
    Font title(L"Segoe UI", 43, FontStyleBold, UnitPixel), normal(L"Segoe UI", 29, FontStyleRegular, UnitPixel),
        bold(L"Segoe UI", 32, FontStyleBold, UnitPixel);
    auto label = [&](const wchar_t* text, float x, float y, float w, float h, Font& font, Brush& brush) {
        g.DrawString(text, -1, &font, RectF(x, y, w, h), nullptr, &brush);
    };
    wchar_t key[KeyCount][32];
    for(int i = 0; i < KeyCount; ++i) KeyName(view.keys[i], key[i]);
    wchar_t pad[ActionCount][40];
    for(int i = 0; i < ActionCount; ++i) PadName(view.pad[i], pad[i]);
    wchar_t line[256];
    auto arrow = [&](float x, float y, float dx, float dy) {
        Pen pen(accentColor, 9);
        g.DrawLine(&pen, x - dx * 23, y - dy * 23, x + dx * 23, y + dy * 23);
        const PointF triangle[] = {{x + dx * 40, y + dy * 40}, {x + dx * 12 - dy * 20, y + dy * 12 + dx * 20},
                                   {x + dx * 12 + dy * 20, y + dy * 12 - dx * 20}};
        g.FillPolygon(&accent, triangle, 3);
    };
    const bool hud = view.hudPage;
    label(hud ? L"HUD POSITION" : L"SEAT POSITION", 40, 30, 690, 65, title, white);
    label(hud ? view.hudFor : view.seatFor, 40, 98, 690, 80, normal, white);
    if(view.padSeen && view.pad[Save]) swprintf_s(line, L"%s or %s: save & close", key[Open], pad[Save]);
    else swprintf_s(line, L"%s or Enter: save & close", key[Open]);
    label(line, 40, 174, 690, 45, normal, accent);
    if(hud) {
        Pen framePen(Color(255, 236, 240, 246), 10); // the HUD as a frame with a dial in its corner
        g.DrawRectangle(&framePen, 270.f, 350.f, 228.f, 128.f);
        g.DrawEllipse(&framePen, 430.f, 410.f, 52.f, 52.f);
    } else {
        Pen seatPen(Color(255, 236, 240, 246), 24); // the seat from the side, facing right (the car's front)
        seatPen.SetLineJoin(LineJoinRound);
        seatPen.SetStartCap(LineCapRound);
        seatPen.SetEndCap(LineCapRound);
        const PointF seatPoints[] = {{330, 315}, {347, 426}, {364, 480}, {445, 480}, {480, 520}};
        g.DrawLines(&seatPen, seatPoints, 5);
    }
    arrow(384, 254, 0, -1);
    arrow(384, 555, 0, 1);
    arrow(126, 406, -1, 0);
    arrow(642, 406, 1, 0);
    label(L"UP", 356, 286, 90, 45, bold, white);
    label(L"DOWN", 335, 597, 130, 45, bold, white);
    label(view.sideways ? L"LEFT" : hud ? L"CLOSER" : L"BACK", 55, 451, 180, 45, bold, white);
    label(view.sideways ? L"RIGHT" : hud ? L"FURTHER" : L"FORWARD", 550, 451, 205, 45, bold, white);
    const Placement& p = view.live;
    wchar_t a[16], b[16], c[16];
    if(hud) {
        Centimetres(-p.hudDrop, a);
        Centimetres(p.hudRight, b);
        swprintf_s(line, L"Distance   %d cm\nWidth        %d cm\nHeight      %s\nSideways   %s", p.hudDistance, p.hudWidth, a, b);
        label(line, 175, 644, 550, 176, bold, white);
    } else {
        Centimetres(p.seatUp, a);
        Centimetres(p.seatForward, b);
        Centimetres(p.seatRight, c);
        swprintf_s(line, L"Height      %s\nDepth       %s\nSideways   %s", a, b, c);
        label(line, 175, 668, 550, 145, bold, white);
    }
    // The keys and buttons, small: keyboard, then the controller (once one is seen), then the wheel.
    Font fine(L"Segoe UI", 26, FontStyleRegular, UnitPixel);
    const wchar_t* depth = hud ? L"distance" : L"depth";
    float y = 822;
    auto row = [&](const wchar_t* text) { label(text, 40, y, 700, 36, fine, white); y += 34; };
    swprintf_s(line, L"%s / %s height \x00b7 %s / %s %s \x00b7 Shift: sideways", key[Up], key[Down], key[Back], key[Forward], depth);
    row(line);
    if(hud) swprintf_s(line, L"%s / %s width \x00b7 Enter save \x00b7 Esc cancel \x00b7 %s seat", key[Smaller], key[Larger], key[Page]);
    else swprintf_s(line, L"Enter save \x00b7 Esc cancel \x00b7 Backspace reset \x00b7 %s HUD", key[Page]);
    row(line);
    if(view.padSeen) {
        auto pair = [&](int first, int second, wchar_t (&out)[96]) {
            const bool dpad = !wcsncmp(pad[first], L"D-pad ", 6) && !wcsncmp(pad[second], L"D-pad ", 6) && !wcschr(pad[first], L'+') &&
                              !wcschr(pad[second], L'+');
            if(dpad) swprintf_s(out, L"D-pad %s / %s", pad[first] + 6, pad[second] + 6);
            else swprintf_s(out, L"%s / %s", pad[first], pad[second]);
        };
        wchar_t vertical[96], depthPair[96], side[96], size[96];
        pair(Up, Down, vertical);
        pair(Back, Forward, depthPair);
        pair(Left, Right, side);
        pair(Smaller, Larger, size);
        y += 6;
        swprintf_s(line, L"%s height \x00b7 %s %s", vertical, depthPair, depth);
        row(line);
        if(hud) swprintf_s(line, L"%s sideways \x00b7 %s width", side, size);
        else swprintf_s(line, L"%s sideways \x00b7 %s save \x00b7 %s cancel", side, pad[Save], pad[Cancel]);
        row(line);
        if(hud) swprintf_s(line, L"%s save \x00b7 %s cancel \x00b7 %s reset \x00b7 %s seat", pad[Save], pad[Cancel], pad[Reset], pad[Page]);
        else swprintf_s(line, L"%s reset \x00b7 %s HUD", pad[Reset], pad[Page]);
        row(line);
    }
    if(view.wheel && y < 990) row(L"Wheel: the buttons set in the launcher");
    return g.GetLastStatus() == Ok;
}

} // namespace rf1vr::panel
