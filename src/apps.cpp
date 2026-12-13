#include "apps.h"
#include "filters.h"
#include "live_bindings.h"
#include "neural.h"
#include "scene_hdr.h"
#include "seat_panel.h"
#include "stereo.h"
#include <windowsx.h>
#include <algorithm>
#include <atomic>
#include <cmath>

namespace rf1vr::apps {
namespace {
enum Tab { Closed, Menu, Filters, Seat, Graphics, Weather, Controls };
Tab tab = Closed;
unsigned page{}, graphics{}, compare{}, capturing{};
std::atomic<bool> visible{}, over{}, escape{}, pressed{}, dismiss{}, cancelCapture{};
std::atomic<int> scroll{};
std::atomic<LPARAM> click{-1}, releasePoint{-1};
ULONGLONG entered{};
bool cloudPage{}, draggingTime{}, armed = true, editing{}, nightLook{}, showMeter{true};
unsigned section{};
constexpr unsigned rows = 7;
// Each app remembers its own size and position for the drive. Store the position
// as a fraction of free space so the title and grip survive display mode changes.
struct Placement { float x{.5f}, y{.5f}, scale{1}; };
Placement windows[Controls+1];
enum class Drag { None, Title, Corner };
Drag drag{};
POINT anchor{};
RECT initial{};

void Select(Tab next, bool save = false) {
    if(tab == Seat) panel::EndEdit(save);
    if(tab == Controls) bindings::Cancel();
    editing = false;
    drag = Drag::None;
    draggingTime = false;
    cloudPage = false;
    tab = next;
    visible = tab != Closed;
    page = tab == Filters ? filters::Selected()/rows : 0;
    if(tab == Seat) panel::BeginEdit();
    if(tab == Closed) {
        over = false;
        Hide();
    }
    static const char* names[] = {"closed","menu","filters","seat and HUD","graphics","weather","controls"};
    Log("apps: %s",names[tab]);
}

struct Ui {
    Card card;
    int body, wheel;
    bool clicked;
    int offset{};

    bool Button(int x, int y, int w, std::wstring title, bool active = false, int height = 35) {
        x += offset;
        const bool hover = card.mouseX >= x && card.mouseX < x+w && card.mouseY >= y && card.mouseY < y+height;
        card.items.push_back({x,y,w,height,std::move(title),hover ? Style::Hover : active ? Style::Active : Style::Button});
        if(!clicked || !hover) return false;
        clicked = false;
        return true;
    }

    void Label(int y, std::wstring text, bool hint = false, int width = Width-32, int x = 16) {
        card.items.push_back({x+offset,y,width,35,std::move(text),hint ? Style::Caption : Style::Text});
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

    void EditFilter() {
        if(Button(16,body,92,L"\u2039 Looks")) { editing = false; return; }
        if(Button(114,body,92,nightLook ? L"Night" : L"Day",true)) nightLook = !nightLook;
        if(Button(212,body,106,L"Compare")) { filters::Choose(0); editing = false; return; }
        if(Button(324,body,118,L"Save as")) filters::Save(1);
        const wchar_t* titles[] = {L"Basic",L"Exposure",L"Lens",L"Adaptive"};
        for(unsigned i=0;i<4;++i)
            if(Button(16+i*108,body+40,102,titles[i],section==i)) section=i;
        for(unsigned row=0; row<6; ++row) {
            const unsigned index = section*6+row;
            const auto c = filters::Adjustment(index,nightLook);
            int y = body+81+row*39;
            if(c.max==1) {
                if(Button(16,y,426,std::wstring(c.label)+(c.value ? L"   On" : L"   Off"),c.value!=0))
                    filters::Adjust(index,nightLook,c.value ? -1 : 1);
            } else {
                const bool ev = index==0 || (index>=19 && index<=21);
                wchar_t value[32]{};
                if(ev) swprintf_s(value,L"%+.2f EV",c.value*.01);
                else if(index==5) swprintf_s(value,L"%.2f",c.value*.01);
                else swprintf_s(value,L"%d",c.value);
                Label(y,c.label,false,220);
                Label(y,value,false,98,239);
                const int delta = Button(340,y,48,L"\u2212") ? -1 : Button(394,y,48,L"+") ? 1 :
                    card.mouseY>=y && card.mouseY<y+35 ? wheel : 0;
                if(delta) filters::Adjust(index,nightLook,delta);
            }
        }
        if(Button(16,body+318,82,L"Undo")) filters::Revert(true);
        if(Button(104,body+318,82,L"Reset")) filters::Revert(false);
        const auto* message = filters::SaveStatus();
        if(message) { Label(body+318,message,true,250,192); return; }
        float bins[24]{}, ev{};
        const bool available = filters::HistogramDisplay(ev,bins);
        if(showMeter && available) {
            for(int i=0;i<24;++i) {
                int bar = std::max(1,int(30*bins[i]));
                card.items.push_back({offset+195+6*i,body+350-bar,5,bar,{},Style::BarGraph});
            }
            wchar_t text[32]{};
            swprintf_s(text,L"%+.2f EV",ev);
            if(Button(343,body+318,99,text)) showMeter=false;
        } else if(Button(192,body+318,250,showMeter ? L"Histogram inactive" : L"Show histogram")) showMeter=!showMeter;
    }

    void FilterList() {
        if(!filters::Count()) { Label(body,L"No live filters loaded for this drive."); return; }
        const unsigned selected = filters::Selected();
        if(selected) compare = selected;
        if(editing && selected) { EditFilter(); return; }
        editing = false;
        if(Button(16,body,128,selected ? L"Compare" : compare ? L"Restore" : L"Try first")) {
            filters::Choose(selected ? 0 : compare ? compare : 1);
            page = filters::Selected()/rows;
        }
        if(selected && Button(150,body,75,L"Tune")) { editing=true; nightLook=filters::IsNight(); }
        if(Button(231,body,118,L"Use on track")) filters::Save(2);
        if(Button(355,body,87,L"Unpin")) filters::Save(3);
        for(unsigned i = 0; i < rows && page*rows+i <= filters::Count(); ++i) {
            const unsigned index = page*rows+i;
            wchar_t name[257]{};
            MultiByteToWideChar(CP_UTF8,0,filters::Name(index),-1,name,257);
            if(Button(16,body+41+40*i,426,name,index == selected)) filters::Choose(index);
        }
        if(auto message=filters::SaveStatus()) Label(body+323,message,true);
        else Pager(filters::Count()+1);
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
            if(c.materials && c.sceneHdr) {
                if(hdr::Failed()) Label(y,L"Emissive materials unavailable in SDR",true);
                else percent(L"Emissive materials",c.emissive);
            }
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
        if(Button(16,body+323,426,L"Restore materials and lighting")) {
            auto defaults = GetConfig();
            CopyWeather(defaults,c);
            c = defaults;
        }
    }

    static void CopyWeather(Config& to, const Config& from) {
        to.weather = from.weather;
        to.clouds = from.clouds;
        to.visualTime = from.visualTime;
        to.layeredSky = from.layeredSky;
        to.scattering = from.scattering;
        to.cloudShadows = from.cloudShadows;
        to.skyReflections = from.skyReflections;
    }

    int TimeSlider(int y, int time) {
        constexpr int start = 76, span = 306;
        const int x = card.mouseX-offset;
        const bool hover = x >= start-6 && x <= start+span+6 && card.mouseY >= y && card.mouseY < y+40;
        if(clicked && hover) {
            clicked = false;
            draggingTime = true;
        }
        int minutes = -1;
        if(draggingTime) {
            minutes = MulDiv(std::clamp(x-start,0,span),1439,span);
            draggingTime = pressed;
        } else {
            const int step = Button(16,y,48,L"\u2212") ? -1 : Button(394,y,48,L"+") ? 1 : hover ? wheel*5 : 0;
            if(step) minutes = (time+step+1440)%1440;
        }
        const int left = offset+start, pos = MulDiv(minutes >= 0 ? minutes : time,span,1439);
        card.items.push_back({left,y+15,span,6,{},Style::Rail});
        if(pos) card.items.push_back({left,y+15,pos,6,{},Style::BarGraph});
        const wchar_t* labels[] = {L"00:00",L"06:00",L"12:00",L"18:00",L"23:59"};
        for(int i=0;i<=4;++i) {
            const int mark = start+MulDiv(i,span,4);
            card.items.push_back({offset+mark-1,y+24,2,5,{},Style::Rail});
            Label(y+30,labels[i],true,58,mark-22);
        }
        card.items.push_back({left+pos-9,y+9,18,18,{},Style::Thumb});
        return minutes;
    }

    void WeatherPage() {
        auto& c = Effects();
        static const wchar_t* modes[RF_SKY_COUNT] = {L"Original", L"Clear", L"Broken clouds", L"Overcast", L"Changing", L"Fair weather", L"High cirrus", L"Approaching storm", L"Golden hour", L"Sunset through broken clouds", L"Blue hour", L"Moonlit night"};
        if(GetConfig().raceSky) {
            Label(body,L"Server controls time and weather");
            Label(body+40,std::wstring(L"Sky   ")+modes[c.weather]);
            const int race = filters::TrackMinutes();
            if(race >= 0) {
                wchar_t time[40]{};
                swprintf_s(time,L"Race time   %02d:%02d",race/60,race%60);
                Label(body+80,time);
            }
            return;
        }
        if(cloudPage) {
            if(Button(16,body,426,L"< Weather")) cloudPage = false;
            auto slider = [&](int row, const wchar_t* name, int& v, int lo = 0) {
                v = std::clamp(v+10*Step(body+row*40,name,v,L"%"),lo,200);
            };
            slider(1,L"Coverage",c.clouds.coverage);
            slider(2,L"Density",c.clouds.density);
            slider(3,L"Altitude",c.clouds.altitude,50);
            slider(4,L"Wind speed",c.clouds.wind);
            const wchar_t* quality[] = {L"Low",L"Balanced",L"High"};
            Label(body+200,L"Cloud quality",false,178);
            if(Button(199,body+200,243,quality[c.clouds.quality])) c.clouds.quality = (c.clouds.quality+1)%3;
            Label(body+245,L"100% uses the preset value.",true);
            if(Button(16,body+323,426,L"Reset cloud controls")) c.clouds = {100,100,100,100,1};
            return;
        }
        const bool back = Button(16,body,48,L"\u2039");
        if(back || Button(70,body,318,modes[c.weather],c.weather != 0) || Button(394,body,48,L"\u203a")) {
            c.weather = (c.weather + (back ? RF_SKY_COUNT-1 : 1)) % RF_SKY_COUNT;
            if(c.weather >= RF_SKY_GOLDEN) c.visualTime = RF_SKY_AUTO;
            else if(c.visualTime == RF_SKY_AUTO) c.visualTime = -1;
            if(c.weather == 2 || c.weather >= 5) c.layeredSky = true;
        }
        const int race = filters::TrackMinutes();
        if(race >= 0) {
            if(Button(264,body+40,178,L"Follow race time",c.visualTime == -1)) c.visualTime = -1;
            if(c.weather >= RF_SKY_GOLDEN && clicked && card.mouseX-offset < 260 &&
               card.mouseY >= body+40 && card.mouseY < body+75) c.visualTime = RF_SKY_AUTO;
            const int current = c.visualTime == RF_SKY_AUTO ? filters::SkyMinutes() : c.visualTime < 0 ? race : c.visualTime;
            auto setTime = [&](int minutes) {
                c.visualTime = (minutes+1440)%1440;
            };
            const wchar_t* presets[] = {L"Dawn",L"Noon",L"Dusk",L"Night"};
            for(int i=0;i<4;++i)
                if(Button(16+i*108,body+160,102,presets[i])) setTime((i+1)*360);
            const int minutes = TimeSlider(body+80,current);
            if(minutes >= 0) setTime(minutes);
            const int time = c.visualTime >= 0 ? c.visualTime : current;
            wchar_t title[64]{};
            swprintf_s(title,L"Sky %02d:%02d    Race %02d:%02d",time/60,time%60,race/60,race%60);
            Label(body+40,title,false,246);
        } else Label(body+40,L"Track time unavailable for this session.",true);
        if(c.weather) {
            if(c.weather > 1 && Button(249,body+200,193,L"Clouds >")) cloudPage = true;
            if(Button(16,body+200,c.weather > 1 ? 227 : 426,c.layeredSky ? L"Layered sky on" : L"Layered sky off",c.layeredSky))
                c.layeredSky = !c.layeredSky;
            auto strength = [&](int y, const wchar_t* name, float& value) {
                const int percent = int(std::lround(value*100));
                if(int step = Step(y,name,percent,L"%")) value = std::clamp(percent+5*step,0,100)*.01f;
            };
            strength(body+240,L"Scattering",c.scattering);
            if(c.weather > 1) strength(body+280,L"Cloud shadows",c.cloudShadows);
        } else Label(body+200,L"Original keeps the track's own sky.",true);
        if(Button(16,body+323,426,L"Restore launch weather and time")) CopyWeather(c,GetConfig());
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

RECT AppRect(POINT pixel, LONG screenW, LONG screenH, float base, bool clicked, bool released) {
    auto& place = windows[tab];
    const LONG roomX = screenW-8, roomY = screenH-8;
    auto rect = [&] {
        const float scale = std::min({base*place.scale,float(roomX)/Width,float(roomY)/Height});
        LONG w = LONG(Width*scale), h = LONG(Height*scale);
        LONG x = 4+LONG((roomX-w)*place.x), y = 4+LONG((roomY-h)*place.y);
        return RECT{x,y,x+w,y+h};
    };
    auto box = rect();
    if(clicked && PtInRect(&box,pixel)) {
        const int x = MulDiv(pixel.x-box.left,Width,box.right-box.left);
        const int y = MulDiv(pixel.y-box.top,Height,box.bottom-box.top);
        if(y < 50 && x >= 100 && x < 404) drag = Drag::Title;
        if(y >= Height-24 && x >= Width-32) drag = Drag::Corner;
        anchor = pixel;
        initial = box;
    }
    if(drag != Drag::None) {
        const LONG dx = pixel.x-anchor.x, dy = pixel.y-anchor.y;
        const LONG w = initial.right-initial.left, h = initial.bottom-initial.top;
        LONG x = initial.left, y = initial.top;
        if(drag == Drag::Title) { x += dx; y += dy; }
        else {
            const float size = std::abs(dx) >= std::abs(dy) ? float(w+dx)/Width : float(h+dy)/Height;
            place.scale = std::clamp(size/base,.75f,std::min({1.75f,roomX/(Width*base),roomY/(Height*base)}));
        }
        box = rect();
        const LONG freeX = roomX-(box.right-box.left), freeY = roomY-(box.bottom-box.top);
        if(freeX > 0) place.x = std::clamp(float(x-4)/freeX,0.f,1.f);
        if(freeY > 0) place.y = std::clamp(float(y-4)/freeY,0.f,1.f);
        if(released || !pressed) drag = Drag::None;
    }
    return rect();
}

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
    }
    const LPARAM mouse = click.exchange(-1);
    if(mouse != -1) point = {GET_X_LPARAM(mouse),GET_Y_LPARAM(mouse)};
    const LPARAM released = releasePoint.exchange(-1);
    if((draggingTime || drag != Drag::None) && released != -1 && mouse == -1)
        point = {GET_X_LPARAM(released),GET_Y_LPARAM(released)};
    const int wheel = scroll.exchange(0);
    const bool side = edge == 3 || edge == 4;
    const bool floating = GetConfig().floatingApps && tab != Menu;
    const int width = floating ? Width : side && tab == Menu ? Side : TextureWidth;
    const int h = floating ? Height : side ? (tab == Menu ? 255 : Height-Bar) : (tab == Menu ? Bar : Height);
    // Scale for the expanded panel so the bar stays under the pointer on open.
    const float scale = std::min({std::max(1.f,d.Height/900.f), (d.Width-8.f)/TextureWidth,(d.Height-8.f)/Height});
    const POINT pixel{MulDiv(point.x,d.Width,client.right),MulDiv(point.y,d.Height,client.bottom)};
    LONG w = LONG(width*scale), height = LONG(h*scale);
    LONG x = edge == 3 ? 4 : edge == 4 ? LONG(d.Width)-w-4 : (LONG(d.Width)-w)/2;
    LONG y = edge == 1 ? 4 : edge == 2 ? LONG(d.Height)-height-4 : (LONG(d.Height)-height)/2;
    RECT destination{x,y,x+w,y+height};
    if(floating) {
        destination = AppRect(pixel,d.Width,d.Height,scale,mouse != -1,released != -1);
        x = destination.left; y = destination.top;
        w = destination.right-x; height = destination.bottom-y;
    }
    const bool inside = PtInRect(&destination,pixel);
    over = inside || drag != Drag::None;
    const bool bottom = edge == 2;
    // The game's mouse can be hidden in the cockpit. Keep a position marker on
    // the nearest border until the pointer reaches the controls, including in VR.
    Ui ui{{width,h,std::clamp(MulDiv(pixel.x-x,width,w),0,width-5),std::clamp(MulDiv(pixel.y-y,h,height),0,h-5),{}},
          floating ? 54 : bottom || side ? 10 : Bar+4,inside && drag == Drag::None ? (wheel>0)-(wheel<0) : 0,inside && mouse != -1};
    const auto current = tab;
    const struct { Tab target; const wchar_t* label; int size; } buttons[] = {
        {Filters,L"Filters",92},{Seat,L"Seat & HUD",116},{Graphics,L"Graphics",99},
        {Weather,L"Weather",99},{Controls,L"Controls",100},{Closed,L"\u00d7",36}
    };
    int left = edge == 4 ? width-Side+8 : 8;
    int top = side ? (h-235)/2 : bottom ? h-Bar+13 : 13;
    if(floating) {
        if(ui.Button(14,10,86,L"\u2039  Apps")) { Select(Menu); return; }
        if(ui.Button(404,10,42,L"\u00d7")) { Select(Closed); return; }
        ui.card.items.push_back({112,8,280,38,buttons[tab-Filters].label,Style::Title});
        ui.card.items.push_back({Width-26,Height-22,22,18,{},Style::Grip});
    } else for(auto& button : buttons) {
        if(ui.Button(left,top,side ? Side-16 : button.size,button.label,tab==button.target) && tab != button.target) {
            Select(button.target);
            return;
        }
        if(side) top += 40;
        else left += button.size+6;
    }
    if(tab != Menu) {
        ui.offset = floating ? 0 : side ? (edge == 3 ? Side : 0) : (width-Width)/2;
        if(ui.card.mouseX < ui.offset || ui.card.mouseX >= ui.offset+Width ||
           ui.card.mouseY < ui.body || ui.card.mouseY >= ui.body+360) ui.wheel = 0;
        switch(tab) {
        case Filters: ui.FilterList(); break;
        case Seat: ui.Placement(); break;
        case Graphics: ui.EffectsPage(); break;
        case Weather: ui.WeatherPage(); break;
        case Controls: ui.Keys(); break;
        default: break;
        }
    }
    if(tab == current) {
        if(floating) Update(std::move(ui.card),destination,w/(scale*Width),
            (x+.5f*w)/d.Width-.5f,.5f-(y+.5f*height)/d.Height);
        else Update(std::move(ui.card),destination);
    }
}
} // namespace

bool BlocksEscape() noexcept { return visible || escape; }
bool PointerOver() noexcept { return over || pressed; }

bool Message(UINT message, WPARAM key, LPARAM point) noexcept {
    if(message == WM_KILLFOCUS) { cancelCapture = true; pressed = false; escape = false; }
    if(message == WM_LBUTTONUP && pressed.exchange(false)) { releasePoint = point; return true; }
    if(message == WM_CANCELMODE || message == WM_CAPTURECHANGED ||
       (message == WM_MOUSEMOVE && !(key & MK_LBUTTON))) pressed = false;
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
    if(over && (message == WM_LBUTTONDOWN || message == WM_LBUTTONDBLCLK)) {
        releasePoint = -1;
        pressed = true;
        click = point;
        return true;
    }
    if(message == WM_MOUSEWHEEL && over) { scroll += GET_WHEEL_DELTA_WPARAM(key); return true; }
    return message == WM_MOUSEMOVE && (over || pressed);
}

void BeforePresent(IDirect3DDevice9* device) noexcept {
    const HWND window = GameWindow();
    RECT client{};
    POINT point{};
    panel::View legacy{};
    if(cancelCapture.exchange(false)) bindings::Cancel();
    if(dismiss.exchange(false)) Select(Closed);
    if(!stereo::Cockpit() || !window || GetForegroundWindow() != window ||
       panel::Shown(legacy) || !GetClientRect(window,&client) || !client.right || !client.bottom ||
       !GetCursorPos(&point) || !ScreenToClient(window,&point)) {
        // Suspend input while the game is in a menu or another window has
        // focus. Resume the same app, including unsaved edits, on return.
        if(visible.exchange(false)) {
            bindings::Cancel();
            Hide();
        }
        drag = Drag::None;
        draggingTime = false;
        over = false;
        pressed = false;
        releasePoint = -1;
        entered = 0;
        click = -1;
        scroll = 0;
        return;
    }
    visible = tab != Closed;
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
