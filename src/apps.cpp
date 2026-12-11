#include "apps.h"
#include "filters.h"
#include "live_bindings.h"
#include "neural.h"
#include "seat_panel.h"
#include "stereo.h"
#include <windowsx.h>
#include <algorithm>
#include <atomic>
#include <cmath>

namespace rf1vr::apps {
namespace {
enum Tab { Closed, Menu, Filters, Seat, Graphics, Controls };
Tab tab = Closed;
unsigned page{}, graphics{}, compare{}, capturing{};
std::atomic<bool> visible{}, over{}, escape{}, pressed{}, dismiss{}, cancelCapture{};
std::atomic<int> scroll{};
std::atomic<LPARAM> click{-1};
ULONGLONG entered{}, lastOver{};
bool armed = true;
constexpr unsigned rows = 7;

void Select(Tab next, bool save = false) {
    if(tab == Seat) panel::EndEdit(save);
    if(tab == Controls) bindings::Cancel();
    tab = next;
    visible = tab != Closed;
    page = tab == Filters ? filters::Selected()/rows : 0;
    if(tab == Seat) panel::BeginEdit();
    if(tab == Closed) {
        over = false;
        Hide();
    }
    static const char* names[] = {"closed","menu","filters","seat and HUD","graphics","controls"};
    Log("apps: %s",names[tab]);
}

struct Ui {
    Card card;
    int body, wheel;
    bool clicked;

    bool Button(int x, int y, int w, std::wstring title, bool active = false, int height = 35) {
        const bool hover = card.mouseX >= x && card.mouseX < x+w && card.mouseY >= y && card.mouseY < y+height;
        card.items.push_back({x,y,w,height,std::move(title),hover ? Style::Hover : active ? Style::Active : Style::Button});
        if(!clicked || !hover) return false;
        clicked = false;
        return true;
    }

    void Label(int y, std::wstring text, bool hint = false, int width = Width-32, int x = 16) {
        card.items.push_back({x,y,width,35,std::move(text),hint ? Style::Caption : Style::Text});
    }

    int Step(int y, const wchar_t* label, int value, const wchar_t* unit) {
        Label(y,label,false,228);
        Label(y,std::to_wstring(value)+unit,false,88,248);
        if(Button(340,y,48,L"\u2212")) return -1;
        if(Button(394,y,48,L"+")) return 1;
        if(card.mouseY >= y && card.mouseY < y+35) return wheel;
        return 0;
    }

    void Pager(unsigned total) {
        const unsigned pages = (total+rows-1)/rows;
        if(!pages) return;
        const int y = body + 323;
        Label(y,L"Page "+std::to_wstring(page+1)+L" of "+std::to_wstring(pages),true,140);
        if(Button(238,y,98,L"Previous") || wheel>0) page = (page+pages-1)%pages;
        if(Button(342,y,100,L"Next") || wheel<0) page = (page+1)%pages;
    }

    void FilterList() {
        if(!filters::Count()) { Label(body,L"No live filters loaded for this drive."); return; }
        const unsigned selected = filters::Selected();
        if(selected) compare = selected;
        if(Button(16,body,426,selected ? L"Compare with Original" : compare ? L"Restore filter" : L"Try first filter")) {
            filters::Choose(selected ? 0 : compare ? compare : 1);
            page = filters::Selected()/rows;
        }
        for(unsigned i = 0; i < rows && page*rows+i <= filters::Count(); ++i) {
            const unsigned index = page*rows+i;
            wchar_t name[257]{};
            MultiByteToWideChar(CP_UTF8,0,filters::Name(index),-1,name,257);
            if(Button(16,body+41+40*i,426,name,index == selected)) filters::Choose(index);
        }
        Pager(filters::Count()+1);
    }

    void Placement() {
        const auto p = panel::Current();
        auto move = [&](int row, const wchar_t* name, int value, panel::Action minus, panel::Action plus) {
            const int delta = Step(body+row*40,name,value,L" cm");
            if(delta) panel::Edit(row>=3,delta>0 ? plus : minus);
        };
        move(0,L"Seat right",p.seatRight,panel::Left,panel::Right);
        move(1,L"Seat height",p.seatUp,panel::Down,panel::Up);
        move(2,L"Seat forward",p.seatForward,panel::Back,panel::Forward);
        move(3,L"HUD right",p.hudRight,panel::Left,panel::Right);
        move(4,L"HUD drop",p.hudDrop,panel::Up,panel::Down);
        move(5,L"HUD distance",p.hudDistance,panel::Back,panel::Forward);
        move(6,L"HUD width",p.hudWidth,panel::Smaller,panel::Larger);
        Label(body+282,GetConfig().seatFor[0] ? GetConfig().seatFor : L"This session",true);
        if(Button(16,body+323,136,L"Reset")) { panel::Edit(false,panel::Reset); panel::Edit(true,panel::Reset); }
        if(Button(158,body+323,136,L"Cancel")) Select(Menu);
        if(Button(300,body+323,142,L"Save",true)) Select(Menu,true);
    }

    void EffectsPage() {
        auto& c = Effects();
        if(Button(16,body,136,L"Materials",graphics == 0)) graphics = 0;
        if(Button(158,body,136,L"Road & light",graphics == 1)) graphics = 1;
        if(Button(300,body,142,L"DLSS 5",graphics == 2)) graphics = 2;
        int y = body + 43;
        auto percent = [&](const wchar_t* name, float& field, int limit = 100) {
            const int value = int(std::lround(field*100));
            const int delta = Step(y,name,value,L"%");
            if(delta) field = std::clamp(value+5*delta,0,limit)*.01f;
            y += 39;
        };
        if(graphics == 0) {
            if(Button(16,y,426,c.materials ? L"Enhanced materials on" : L"Enhanced materials off",c.materials)) {
                c.materials = !c.materials;
            }
            y += 39;
            if(c.materials) {
                percent(L"Asphalt",c.materialStrength[0]);
                percent(L"Paint",c.materialStrength[1]);
                percent(L"Environment reflections",c.materialStrength[2]);
                percent(L"Sunlight",c.materialStrength[3]);
                percent(L"Road grain",c.roadGrain);
                percent(L"Metallic paint",c.metallicPaint);
            } else Label(y,L"Enable materials to edit road and paint settings.",true);
        } else if(graphics == 1) {
            if(c.materials) {
                percent(L"Scene reflections",c.sceneReflections);
                percent(L"Wet road",c.wetRoad);
            } else {
                Label(y,L"Enable materials for reflections and wet roads.",true);
                y += 78;
            }
            percent(L"Headlight strength",c.headlights);
            if(Button(16,y,426,c.followHeadlights ? L"Follow car headlights" : L"Automatic at night",c.followHeadlights))
                c.followHeadlights = !c.followHeadlights;
            y += 39;
            percent(L"Night lighting",c.nightLighting);
        } else {
            if(GetConfig().vr || !neural::Enabled() || neural::Transport()) {
                Label(y,L"DLSS 5 requires a desktop drive.");
                Label(y+38,L"Enable live DLSS 5 in Video before launching.",true);
                return;
            }
            auto& look = neural::Look();
            static const auto original = look;
            auto& bypass = neural::Bypass();
            if(Button(16,y,426,bypass ? L"DLSS 5 bypassed" : L"DLSS 5 enabled",!bypass)) {
                bypass = !bypass;
                Log("apps: DLSS 5 %s",bypass ? "bypassed" : "resumed");
            }
            y += 39;
            percent(L"Strength",look.intensity,200);
            percent(L"Local tone",look.tone,200);
            percent(L"Detail",look.structure,200);
            percent(L"Blend",look.mix);
            if(Button(16,body+323,426,L"Restore launch settings")) { look = original; bypass = false; }
            return;
        }
        if(Button(16,body+323,426,L"Restore materials and lighting")) c = GetConfig();
    }

    void Keys() {
        const unsigned total = bindings::Count();
        Label(body,bindings::Status(),true);
        if(!total) return;
        for(unsigned i = 0; i < rows && page*rows+i < total; ++i) {
            const unsigned index = page*rows+i;
            const int y = body+41+i*40;
            Label(y,bindings::Name(index),false,235);
            const bool waiting = bindings::Capturing() && capturing == index;
            if(Button(255,y,113,waiting ? L"Press key" : bindings::Key(index),waiting)) {
                capturing = index;
                bindings::Capture(index);
            }
            if(Button(374,y,68,L"Reset")) bindings::Reset(index);
        }
        const unsigned old = page;
        Pager(total);
        if(page != old) bindings::Cancel();
        if(Button(133,body+323,99,L"Reset all")) bindings::ResetAll();
    }
};

void Frame(POINT point, RECT client, const D3DSURFACE_DESC& d) {
    const unsigned edge = GetConfig().appsEdge;
    const ULONGLONG now = GetTickCount64();
    const bool hot = PtInRect(&client,point) && (edge == 1 ? point.y < 8 : edge == 2 ? point.y >= client.bottom-8 :
                                                edge == 3 ? point.x < 8 : point.x >= client.right-8);
    if(!hot) { entered = 0; armed = true; }
    if(tab == Closed) {
        if(!armed || !hot) return;
        if(!entered) entered = now;
        if(now-entered < 160) return;
        Select(Menu);
        armed = false;
        lastOver = now;
    }
    const LPARAM mouse = click.exchange(-1);
    if(mouse != -1) point = {GET_X_LPARAM(mouse),GET_Y_LPARAM(mouse)};
    const int wheel = scroll.exchange(0);
    const int h = tab == Menu ? Bar : Height;
    const float scale = std::min({std::max(1.f,d.Height/900.f), (d.Width-8.f)/Width,(d.Height-8.f)/Height});
    const LONG w = LONG(Width*scale), height = LONG(h*scale);
    const LONG x = edge == 3 ? 4 : edge == 4 ? LONG(d.Width)-w-4 : (LONG(d.Width)-w)/2;
    const LONG y = edge == 1 ? 4 : edge == 2 ? LONG(d.Height)-height-4 : (LONG(d.Height)-height)/2;
    const RECT destination{x,y,x+w,y+height};
    const POINT pixel{MulDiv(point.x,d.Width,client.right),MulDiv(point.y,d.Height,client.bottom)};
    const bool inside = PtInRect(&destination,pixel);
    over = inside;
    if(inside || hot) lastOver = now;
    if((!inside && mouse != -1) || (tab == Menu && now-lastOver > 2600)) { Select(Closed); return; }
    const bool bottom = edge == 2;
    // The game's mouse can be hidden in the cockpit. Keep a position marker on
    // the nearest border until the pointer reaches the controls, including in VR.
    Ui ui{{h,std::clamp(MulDiv(pixel.x-x,Width,w),0,Width-5),std::clamp(MulDiv(pixel.y-y,h,height),0,h-5),{}},
          bottom ? 10 : Bar+4,inside ? (wheel>0)-(wheel<0) : 0,mouse != -1};
    const int top = bottom ? h-Bar+11 : 12;
    const auto current = tab;
    if(ui.Button(13,top,83,L"Filters",tab==Filters) && tab != Filters) Select(Filters);
    if(ui.Button(101,top,111,L"Seat & HUD",tab==Seat) && tab != Seat) Select(Seat);
    if(ui.Button(217,top,94,L"Graphics",tab==Graphics) && tab != Graphics) Select(Graphics);
    if(ui.Button(316,top,91,L"Controls",tab==Controls) && tab != Controls) Select(Controls);
    if(ui.Button(412,top,35,L"\u00d7")) { Select(Closed); return; }
    if(tab == current) {
        switch(tab) {
        case Filters: ui.FilterList(); break;
        case Seat: ui.Placement(); break;
        case Graphics: ui.EffectsPage(); break;
        case Controls: ui.Keys(); break;
        default: break;
        }
    }
    if(tab == current) Update(std::move(ui.card),destination);
}
} // namespace

bool BlocksEscape() noexcept { return visible || escape; }
bool PointerOver() noexcept { return over || pressed; }

bool Message(UINT message, WPARAM key, LPARAM point) noexcept {
    if(message == WM_KILLFOCUS) { dismiss = true; pressed = false; escape = false; }
    if(message == WM_LBUTTONUP && pressed.exchange(false)) return true;
    if(message == WM_KEYUP && key == VK_ESCAPE && escape.exchange(false)) return true;
    if(!visible) return false;
    if(message == WM_KEYDOWN && key == VK_ESCAPE) {
        if(!(point & (1L << 30))) {
            if(bindings::Capturing()) cancelCapture = true;
            else if(!bindings::BlocksKey(VK_ESCAPE)) dismiss = true;
        }
        escape = true;
        return true;
    }
    if(message == WM_LBUTTONDOWN || message == WM_LBUTTONDBLCLK) {
        pressed = true;
        click = point;
        return true;
    }
    if(message == WM_MOUSEWHEEL && over) { scroll += GET_WHEEL_DELTA_WPARAM(key); return true; }
    return message == WM_MOUSEMOVE && over;
}

void BeforePresent(IDirect3DDevice9* device) noexcept {
    const HWND window = GameWindow();
    RECT client{};
    POINT point{};
    panel::View legacy{};
    if(cancelCapture.exchange(false)) bindings::Cancel();
    if(dismiss.exchange(false) || !stereo::Cockpit() || !window || GetForegroundWindow() != window ||
       panel::Shown(legacy) || !GetClientRect(window,&client) || !client.right || !client.bottom ||
       !GetCursorPos(&point) || !ScreenToClient(window,&point)) {
        if(tab != Closed) Select(Closed);
        entered = 0;
        click = -1;
        scroll = 0;
        return;
    }
    if(tab == Closed && point.x >= 8 && point.y >= 8 && point.x < client.right-8 && point.y < client.bottom-8) {
        entered = 0;
        armed = true;
        return;
    }
    Microsoft::WRL::ComPtr<IDirect3DSurface9> back;
    D3DSURFACE_DESC d{};
    if(FAILED(device->GetBackBuffer(0,0,D3DBACKBUFFER_TYPE_MONO,&back)) || FAILED(back->GetDesc(&d)) ||
       d.Width < 64 || d.Height < 64) return;
    try { Frame(point,client,d); }
    catch(...) { Select(Closed); }
}
} // namespace rf1vr::apps
