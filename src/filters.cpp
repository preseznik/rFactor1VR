#include "filters.h"
#include "exposure_meter.h"
#include "seat_panel.h"
#include "live_bindings.h"
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <utility>
#include "filter_Meter.h"
#include "filter_Adapt.h"
#include "filter_Highlights.h"
#include "filter_Blur.h"
#include "filter_Grade.h"
#include "filter_Lens.h"

using Microsoft::WRL::ComPtr;

namespace rf1vr::filters {
namespace {

// RF1VR_FILTER: version, lighting (0 auto, 1 day, 2 night), then two sets of
// whole numbers in the order of FilterLook.RendererValues in the launcher.
enum Field { Brightness, Contrast, Saturation, Gamma, Temperature, Red, Green, Blue, Tint, Sharpness,
             Bloom, Threshold, Spread, Bias, Auto, Target, MinEV, MaxEV, Speed,
             Darken, Centre, Protect, Knee, Halo, Glare, GlowWarmth, Filmic, Black, White, Vignette,
             Operator, Toe, Shoulder, Midpoint, Bleach, MeterWidth, MeterHeight, MeterX,
             MeterY, AdaptGamma, AdaptContrast, AdaptSaturation, DawnEV, NoonEV, DuskEV, NightEV,
             Star, StarLength, Ghost, Ring, Dirt, GlowResponse, StarBlades, Rays,
             RayLength, RayFalloff, SunGlow, Atmosphere, Horizon, Desaturate, HeightFog, RayWarmth,
    Histogram, TrimLow, TrimHigh, Cockpit, ExcludeSky, Stability, TunnelIn, TunnelOut,
    NightGuard, Adaptive, SunEV, CloudEV, ShadeEV, CloudWarmth, WetContrast, LampBloom,
    SunBleach, DawnWarmth, NoonWarmth, DuskWarmth, NightWarmth, DawnSaturation, NoonSaturation, DuskSaturation,
    NightSaturation, DawnContrast, NoonContrast, DuskContrast, NightContrast, DawnBloom, NoonBloom, DuskBloom,
    NightBloom, DawnHaze, NoonHaze, DuskHaze, NightHaze, Rotation, Softness, Dispersion,
    Anamorphic, Diffusion, Halation, SunFlare, Grain, Aberration, Distortion, FilmicContrast, Count };
using Values = std::array<float, Count>;
struct Settings {
    bool enabled{};
    int lighting{}, atlas{}, twilight{};
    Values day{}, night{};
    bool operator==(const Settings&) const = default;
};
Settings Parse(const wchar_t* text) {
    const int low[] = {-100,0,0,50,-100,0,0,0,0,0,0,0,25,-300,0,10,-300,-300,10, 1,0,0,1,0,0,-100,0,-25,60,0,
                       0,0,0,0,0,10,10,-50,-50,-50,-50,-50,-200,-200,-200,-200,0,0,0,0,0,0,2,0,0,0,0,0,0,0,0,-100,
                       0,0,0,0,0,0,0,0,0,0,-200,-200,-200,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-100,-180,0,0,0,0,0,0,0,0,-100,0};
    const int high[] = {100,200,200,200,100,255,255,255,100,100,100,100,300,300,1,90,300,300,500,
                        500,100,100,50,100,100,100,100,25,150,100,
                        5,100,100,100,100,100,100,50,50,50,50,50,200,200,200,200,100,100,100,100,100,100,8,100,100,100,100,100,100,100,100,100,
                        1,45,45,100,100,100,500,500,100,1,200,200,200,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,180,100,100,100,100,100,100,100,100,100,100};
    static_assert(std::size(low) == Count && std::size(high) == Count);
    Settings s;
    const wchar_t* cursor = text;
    auto number = [&](int min, int max, bool last = false) {
        wchar_t* end{};
        long v = wcstol(cursor, &end, 10);
        if(cursor == end || *end != (last ? 0 : L',') || v < min || v > max) return LONG_MIN;
        cursor = end + (last ? 0 : 1);
        return v;
    };
    const long version = number(1,4);
    if(version < 1 || (s.lighting = number(0,2)) < 0) return {};
    if(version >= 2 && ((s.atlas = number(0,version == 4 ? 2 : 1)) < 0 || (s.twilight = number(-100,100)) == LONG_MIN)) return {};
    const int count = version == 1 ? Darken : version == 2 ? Operator : version == 3 ? Histogram : Count;
    for(Values* set : {&s.day, &s.night}) {
        for(int i = 0; i < count; ++i) {
            long value = number(low[i], high[i], set == &s.night && i == count - 1);
            if(value == LONG_MIN) return {};
            (*set)[i] = float(value);
        }
        if(version < 3) {
            (*set)[MeterWidth] = (*set)[MeterHeight] = 100;
            (*set)[StarBlades] = 6;
        }
        if(version == 1) {
            (*set)[Darken] = (*set)[Speed];
            (*set)[Knee] = 8;
            (*set)[White] = 100;
        }
        if((*set)[MinEV] > (*set)[MaxEV]) return {};
    }
    s.enabled = true;
    return s;
}
Settings ReadSettings() {
    wchar_t text[2048]{};
    DWORD n = GetEnvironmentVariableW(L"RF1VR_FILTER", text, _countof(text));
    return n && n < _countof(text) && !GetConfig().showroomPreview ? Parse(text) : Settings{};
}
Settings& Configured() {
    static Settings config = ReadSettings();
    return config;
}

bool Live() {
    static const bool live = [] {
        wchar_t flag[2]{};
        return !GetConfig().showroomPreview && GetEnvironmentVariableW(L"RF1VR_LIVE_FILTERS",flag,2) == 1 && flag[0] == L'1';
    }();
    return live;
}

enum Command : unsigned { None, Next, Compare };
struct LiveState {
    struct Entry { Settings settings, initial, undo; char name[257]{}; };
    std::array<Entry,64> entries{};
    unsigned count{}, keys{}, index{}, frame{}, testStep{};
    bool started{}, selected{}, bypass{}, held{true};

    // The manifest is a bounded UTF-8 snapshot, never a path or a command. A malformed or
    // truncated list leaves the launcher's RF1VR_FILTER and its original atlas intact.
    bool Read(FILE* file) {
        char line[2340]{}, tail{};
        unsigned size{};
        if(!fgets(line,sizeof line,file) || sscanf_s(line,"RF1VR1 %u %u%c",&keys,&size,&tail,1u) != 3 ||
           tail != '\n' || keys > 3 || !size || size > entries.size()) return false;
        for(unsigned i = 0; i < size; ++i) {
            if(!fgets(line,sizeof line,file)) return false;
            char* tab = strchr(line,'\t');
            char* end = strchr(line,'\n');
            if(!tab || !end || end <= tab+1 || end-tab > 257 || tab-line >= 2048) return false;
            *end = 0;
            for(auto c = tab+1; c != end; ++c) if((unsigned char)*c < 32) return false;
            strcpy_s(entries[i].name,tab+1);
            wchar_t values[2048]{};
            for(auto c = line; c != tab; ++c) {
                if((*c < '0' || *c > '9') && *c != ',' && *c != '-') return false;
                values[c-line] = *c;
            }
            entries[i].initial = entries[i].undo = entries[i].settings = Parse(values);
            if(!entries[i].settings.enabled) return false;
        }
        if(fgetc(file) != EOF || ferror(file) || (Configured().enabled && entries[0].settings != Configured())) return false;
        count = size;
        selected = Configured().enabled;
        return true;
    }

    void Start() {
        started = true;
        wchar_t path[512]{};
        FILE* file{};
        if(GetConfig().logDir[0] && swprintf_s(path,L"%ls\\filters.live",GetConfig().logDir) > 0 && !_wfopen_s(&file,path,L"rb")) {
            Read(file);
            fclose(file);
        }
        if(!count) { Log("filters: invalid live snapshot, retaining launch selection"); return; }
        const auto& config = GetConfig();
        if(config.vr) {
            for(unsigned key : {'F','C'}) {
                if((config.recenterKey == key && config.recenterMods == 5) || config.panelKeys[panel::Open] == key)
                    keys &= ~(key == 'F' ? Next : Compare);
            }
        }
        // Explicit diagnostic only. Exercise the same switch at fixed cockpit frames without
        // synthesising input or requiring a focused game window.
        wchar_t test[12]{};
        DWORD n = GetEnvironmentVariableW(L"RF1VR_FILTER_TEST_STEP",test,_countof(test));
        if(n && n < _countof(test)) {
            wchar_t* end{};
            unsigned value = wcstoul(test,&end,10);
            if(!*end && value <= 100000) testStep = value;
        }
        Log("filters: live %u presets, keys %u, test step %u, start %s",count,keys,testStep,selected ? entries[0].name : "Original");
    }

    Command Press(bool allowed, bool next, bool compare) {
        const bool wasHeld = held;
        held = next || compare;
        if(!allowed || wasHeld || next == compare) return None;
        return next && (keys & Next) ? Next : compare && (keys & Compare) ? Compare : None;
    }

    Command Poll() {
        ++frame;
        if(testStep) return frame % testStep ? None : (frame/testStep % 3 == 1 ? Next : Compare);
        if(!keys || bindings::Capturing()) return None;
        const auto down = [](int key) { return GetAsyncKeyState(key) < 0; };
        const bool next = down('F'), compare = down('C');
        if(!next && !compare) { held = false; return None; }
        DWORD process{};
        if(auto foreground = GetForegroundWindow()) GetWindowThreadProcessId(foreground,&process);
        return Press(process == GetCurrentProcessId() && down(VK_CONTROL) && down(VK_SHIFT) && !down(VK_MENU) &&
            !down(VK_LWIN) && !down(VK_RWIN) && !panel::BlocksKey(VK_SHIFT),next,compare);
    }

    void Select(Command command) {
        if(command == Next || !selected) {
            index = selected ? (index+1)%count : 0;
            selected = true;
            bypass = false;
        } else bypass = !bypass;
        Configured() = bypass ? Settings{} : entries[index].settings;
        Log("filters: live frame %u, %s, slot %u, %s",frame,command == Next ? "next" : "compare",index,
            bypass ? "Original" : entries[index].name);
    }
};
LiveState live;

// The weather update stores simulated seconds into the day and uses the track's
// sun orbit and sky blend limits. Read its data only on verified 1.255 builds.
struct Weather { build::Site update; uintptr_t base; };
constexpr Weather weather[build::Count] = {
    {{0x461b23, "B9 30 14 B7 00 E8 E3 28 19 00"}, 0xb71430},
    {{0x450af3, "B9 98 2C AE 00 E8 43 0F 15 00"}, 0xae2c98},
};
struct Lighting {
    float x{}, y{}, z{}, day{1};
    bool rising{};
    float time{};
};
Lighting sky;
int trackMinutes = -1, skyMinutes = -1;
float dayShift{};
Atmospherics weatherSky;
float directLight[3]{1,1,1};
Values active;
ExposureMeter meter;
unsigned generation{};
float sunU{}, sunV{}, facing{};
int lampState = -1;
ULONGLONG lastSample{};
void ResetMeter() {
    ++generation;
    meter = {};
    lastSample = 0;
    facing = 0;
    lampState = -1;
}
Lighting Daylight(bool report, int visualTime = -1) {
    static const Weather* w = ForBuild(weather);
    static const bool valid = w && build::Matches(w->update);
    if(valid) {
        auto read = [](int offset) { return *reinterpret_cast<const float*>(w->base + offset); };
        float time = read(0x64), lower = read(0x3a0), upper = read(0x3ac);
        if(time >= 0 && time < 86400 && lower >= -1 && upper <= 1 && lower < upper) {
            if(visualTime == RF_SKY_AUTO) {
                // rFactor stores positions on its sun orbit. Normalise by the
                // orbit radius before comparing height with sin(elevation).
                auto noon = [&](int n) { return read(0x1dc+12+n)-read(0x1dc+36+n); };
                const float radius = std::hypot(noon(0),noon(4),noon(8));
                if(!std::isfinite(radius) || radius < .0001f) return {};
                visualTime = rf_cloud_time(Effects().weather,read(0x1dc+16)/radius,
                                          read(0x1dc+28)/radius,read(0x1dc+40)/radius);
            }
            skyMinutes = visualTime >= 0 ? visualTime : int(time/60);
            const float seconds = visualTime >= 0 ? visualTime*60.f : time;
            const float angle = seconds * (6.283185307f / 86400.f);
            const float sine = std::sin(angle), cosine = std::cos(angle);
            auto axis = [&](int n) {
                return read(0x1dc + 12 + n) + sine * read(0x1dc + 24 + n) + cosine * read(0x1dc + 36 + n);
            };
            const float x = axis(0), y = axis(4), z = axis(8), length = std::sqrt(x*x + y*y + z*z);
            if(length > .0001f && std::isfinite(length)) {
                const float t = std::clamp((y / length - lower) / (upper - lower), 0.f, 1.f);
                const float u = t + Configured().twilight * .01f * t * (1-t);
                const float blend = u * u * (3 - 2*u);
                if(report) Log("filters: time %.1f s, sun y %.4f, sky %.3f..%.3f, day %.3f", seconds, y/length, lower, upper, blend);
                return {x/length,y/length,z/length,blend,cosine*read(0x1dc+28) > sine*read(0x1dc+40),time};
            }
        }
        if(report) Log("filters: invalid weather time %.1f sky %.4f..%.4f", time, lower, upper);
    }
    if(report) Log("filters: lighting unavailable, using Day");
    return {};
}

// Wind and changing cover follow simulated time, with continuous midnight wraps.
// Sample the same broad cloud field as the sky shader at the track's sun direction.
void WeatherLighting(bool report) {
    weatherSky = {};
    directLight[0] = directLight[1] = directLight[2] = 1;
    const auto mode = Effects().weather;
    if(!mode || !(sky.x || sky.y || sky.z)) return;
    auto& a = weatherSky;
    a.x = sky.x; a.y = sky.y; a.z = sky.z;
    const auto& controls = Effects().clouds;
    const auto& preset = rf_cloud_presets[mode];
    static float previous, windSeconds;
    float dt = sky.time - previous;
    if(dt < -43200.f) dt += 86400.f;
    if(dt < 0 || dt > 60) windSeconds = sky.time;
    else windSeconds += dt * controls.wind * .01f;
    previous = sky.time;
    const float phase = windSeconds * (6.283185307f/1800.f);
    a.windX = 2.7f*std::sin(phase);
    a.windZ = 2.7f*std::cos(phase);
    const float cover = preset.low + (mode == 4 ? .43f*std::sin(sky.time*(6.283185307f/600.f)) : 0.f);
    a.clouds = controls.density ? std::min(1.f,cover*controls.coverage*.01f) : 0.f;
    // Match the dome intersection and horizon fade in sky.hlsli.
    const float y = std::max(0.f,sky.y);
    const float scale = preset.height*controls.altitude*.01f*41.f/(std::sqrt(400*y*y+41)+20*y);
    const float x = sky.x*scale+a.windX, z = sky.z*scale+a.windZ;
    const float field = .18f*std::sin(2.7f*x+1.6f*z)+.13f*std::cos(4.1f*z-1.2f*x);
    const float t = std::clamp((a.clouds+field-.22f)/.56f,0.f,1.f);
    const float h = std::min(1.f,y*10);
    a.obscured = std::min(1.f,t*t*(3-2*t)*h*h*(3-2*h)*preset.thickness*controls.density*.01f);
    const float day = std::clamp((sky.y+.09f)*7.f,0.f,1.f);
    const float warm = day*(1-std::clamp(sky.y*2.f,0.f,1.f))*(1-a.obscured);
    const float dim = day*a.obscured;
    directLight[0] = 1 + .11f*warm - .46f*dim;
    directLight[1] = 1 - .10f*warm - .41f*dim;
    directLight[2] = 1 - .29f*warm - .34f*dim;
    if(report) Log("weather: mode %u time %.1f sun %.4f cover %.3f obscured %.3f direct %.3f %.3f %.3f",
        mode,sky.time,sky.y,a.clouds,a.obscured,directLight[0],directLight[1],directLight[2]);
}

// Evaluate the sun once for the frame, before either eye. A lock only changes the
// grade: the physical sun is always the track's, and cannot move with the preset.
void Evaluate(bool report) {
    const auto& cfg = Configured();
    const auto& effects = Effects();
    const int minutes = effects.visualTime;
    // Keep cloud motion tied to the race clock, even with a fixed visual sun.
    const auto track = Daylight(report && minutes == -1);
    trackMinutes = (track.x || track.y || track.z) ? int(track.time/60) : -1;
    sky = minutes == -1 ? track : Daylight(report,minutes);
    dayShift = sky.day - track.day;
    WeatherLighting(report);
    if(cfg.lighting) sky.day = cfg.lighting == 1 ? 1.f : 0.f;
    for(size_t i=0; i<Count; ++i) active[i] = std::lerp(cfg.night[i],cfg.day[i],sky.day);
    if(lastSample && GetTickCount64()-lastSample > 500) ResetMeter();
    if(!cfg.lighting && (sky.x || sky.y || sky.z)) {
        const float edge = active[sky.rising ? DawnEV : DuskEV];
        const float t = std::clamp(sky.y >= 0 ? sky.y/.65f : -sky.y/.18f,0.f,1.f);
        const float f = t*t*(3-2*t);
        active[Bias] += std::lerp(edge,active[sky.y >= 0 ? NoonEV : NightEV],f);
        const float mix = active[Adaptive];
        if(mix>0) {
            // Four solar anchors are offsets on top of each look, with zero slope at the knots.
            auto curve = [&](Field dawn) {
                return std::lerp(active[dawn+(sky.rising ? 0 : 2)], active[dawn+(sky.y>=0 ? 1 : 3)],f);
            };
            const float shade = (meter.frames ? meter.shade : weatherSky.obscured)*sky.day;
            const float sun = facing*meter.visible*(1-shade);
            const auto adjust = [&](Field field,float delta,float lo=0.f,float hi=100.f) {
                active[field] = std::clamp(active[field]+mix*delta,lo,hi);
            };
            adjust(Bias,active[SunEV]*sun+active[CloudEV]*weatherSky.clouds+active[ShadeEV]*shade,-500,500);
            adjust(Temperature,curve(DawnWarmth)+active[CloudWarmth]*weatherSky.clouds,-100);
            adjust(Saturation,curve(DawnSaturation),0,200);
            adjust(Contrast,curve(DawnContrast)+active[WetContrast]*(Effects().materials ? Effects().wetRoad : 0),0,200);
            adjust(Bloom,curve(DawnBloom)+active[LampBloom]*(lampState<0 ? 1-sky.day : float(lampState)));
            adjust(Bleach,active[SunBleach]*sun);
            adjust(Atmosphere,curve(DawnHaze));
        }
    }
}

struct Texture {
    ComPtr<IDirect3DTexture9> image;
    ComPtr<IDirect3DSurface9> surface;
    bool Create(IDirect3DDevice9* device, UINT width, UINT height, D3DFORMAT format = D3DFMT_A8R8G8B8) {
        return SUCCEEDED(device->CreateTexture(width, height, 1, D3DUSAGE_RENDERTARGET, format, D3DPOOL_DEFAULT, &image, nullptr)) &&
               SUCCEEDED(image->GetSurfaceLevel(0, &surface));
    }
};
struct Pipeline {
    ComPtr<IDirect3DStateBlock9> state;
    ComPtr<IDirect3DPixelShader9> meter, adapt, highlights, blur, grade, lens;
    Texture desktop, eyes[2], bloom[3], flare, sample, history[2];
    ComPtr<IDirect3DTexture9> atlas;
    UINT width{}, height{};
    D3DFORMAT format{};
    bool failed{}, haveExposure{};
    unsigned frames{};
    LARGE_INTEGER last{}, frequency{};
    ULONGLONG lastReport{};
    // Sample GPU work asynchronously. Skip on drivers without timestamp queries.
    ComPtr<IDirect3DQuery9> begin, end, hz;
    bool pending{};
    unsigned samples{};
    double gpuMs{};
};
Pipeline& p = *new Pipeline; // as in vr_screen.cpp, never release COM objects during DLL detach

bool LoadAtlas(IDirect3DDevice9* device) {
    // Fixed size, session-local data. Presets cannot supply paths to the renderer.
    const UINT n = Configured().atlas == 2 ? 64 : 32;
    const UINT width = n*n, height = 2*n;
    wchar_t path[1024]{};
    if(live.index) {
        if(swprintf_s(path, L"%ls\\filter-%u.bgra", GetConfig().logDir, live.index) < 0) return false;
    } else if(swprintf_s(path, L"%ls\\filter.bgra", GetConfig().logDir) < 0) return false;
    ComPtr<IDirect3DTexture9> staging;
    if(FAILED(device->CreateTexture(width,height,1,0,D3DFMT_A8R8G8B8,D3DPOOL_SYSTEMMEM,&staging,nullptr)) ||
       FAILED(device->CreateTexture(width,height,1,0,D3DFMT_A8R8G8B8,D3DPOOL_DEFAULT,&p.atlas,nullptr))) return false;
    FILE* file{};
    if(_wfopen_s(&file,path,L"rb")) return false;
    D3DLOCKED_RECT lock{};
    bool ok = SUCCEEDED(staging->LockRect(0,&lock,nullptr,0));
    if(ok) {
        for(UINT y = 0; ok && y < height; ++y)
            ok = fread(static_cast<BYTE*>(lock.pBits) + y*lock.Pitch,width*4,1,file) == 1;
        ok = SUCCEEDED(staging->UnlockRect(0)) && ok && fgetc(file) == EOF && !ferror(file);
    }
    fclose(file);
    return ok && SUCCEEDED(device->UpdateTexture(staging.Get(),p.atlas.Get()));
}

bool Init(IDirect3DDevice9* device, const D3DSURFACE_DESC& d, bool vr) {
    if(p.width == d.Width && p.height == d.Height && p.format == d.Format && p.state && !!p.eyes[0].image == vr) return true;
    p = {};
    p.width = d.Width;
    p.height = d.Height;
    p.format = d.Format;
    QueryPerformanceFrequency(&p.frequency);
    auto shader = [&](auto& result, const BYTE* code) {
        return SUCCEEDED(device->CreatePixelShader(reinterpret_cast<const DWORD*>(code), &result));
    };
    const Settings& cfg = Configured();
    if(!shader(p.grade, filterGrade) || FAILED(device->CreateStateBlock(D3DSBT_ALL, &p.state))) return false;
    if(vr) {
        for(auto& eye : p.eyes) if(!eye.Create(device,d.Width,d.Height)) return false;
    } else if(!p.desktop.Create(device,d.Width,d.Height,d.Format)) return false;
    if(cfg.atlas && !LoadAtlas(device)) {
        Log("filters: unable to load session colour table");
        return false;
    }
    const bool halo = cfg.day[Halo] || cfg.night[Halo] || cfg.day[Diffusion] || cfg.night[Diffusion] ||
                      cfg.day[Halation] || cfg.night[Halation];
    const bool lens = cfg.day[Star] || cfg.night[Star] || (!vr && (cfg.day[SunFlare] || cfg.night[SunFlare] || cfg.day[Ghost] || cfg.night[Ghost] ||
                      cfg.day[Ring] || cfg.night[Ring] || cfg.day[Dirt] || cfg.night[Dirt]));
    if(lens && (!shader(p.lens,filterLens) || !p.flare.Create(device,(d.Width+3)/4,(d.Height+3)/4))) return false;
    if(lens || cfg.day[Adaptive] || cfg.night[Adaptive] || cfg.day[Bloom] || cfg.night[Bloom] || cfg.day[Glare] || cfg.night[Glare] || halo) {
        if(!shader(p.highlights,filterHighlights) || !shader(p.blur,filterBlur)) return false;
        for(int i = 0; i < (halo ? 3 : 2); ++i) {
            const UINT div = i == 2 && (cfg.day[Diffusion] || cfg.night[Diffusion] || cfg.day[Halation] || cfg.night[Halation]) ? 8 : 4;
            if(!p.bloom[i].Create(device,(d.Width+div-1)/div,(d.Height+div-1)/div)) return false;
        }
    }
    if(cfg.day[Auto] || cfg.night[Auto]) {
        if(!shader(p.meter,filterMeter) || !shader(p.adapt,filterAdapt) || !p.sample.Create(device,4,4)) return false;
        for(auto& h : p.history) if(!h.Create(device,1,1)) return false;
    }
    if(SUCCEEDED(device->CreateQuery(D3DQUERYTYPE_TIMESTAMPFREQ, &p.hz)) &&
       SUCCEEDED(device->CreateQuery(D3DQUERYTYPE_TIMESTAMP, &p.begin)))
        device->CreateQuery(D3DQUERYTYPE_TIMESTAMP, &p.end);
    Log("filters: ready %s %ux%u fmt %d MSAA %u, bloom %d, auto exposure %d, lighting %d, GPU timing %d, LUT %d, halo %d",
        vr ? "stereo" : "desktop", d.Width, d.Height, d.Format, d.MultiSampleType, !!p.blur, !!p.adapt, cfg.lighting,
        !!p.end, !!p.atlas, halo);
    return true;
}

bool StartTimer() {
    if(!p.end || p.frames > 2400) return false;
    if(p.pending) {
        UINT64 start{}, end{}, hz{};
        if(p.end->GetData(&end,sizeof end,0) != S_OK || p.begin->GetData(&start,sizeof start,0) != S_OK ||
           p.hz->GetData(&hz,sizeof hz,0) != S_OK) return false;
        p.pending = false;
        if(end >= start && hz) {
            p.gpuMs += 1000.0 * (end - start) / hz;
            if(++p.samples == 60) {
                Log("filters: GPU %.3f ms/frame over 60 samples", p.gpuMs / p.samples);
                p.gpuMs = 0;
                p.samples = 0;
            }
        }
    }
    return p.frames % 8 == 0 && SUCCEEDED(p.hz->Issue(D3DISSUE_END)) && SUCCEEDED(p.begin->Issue(D3DISSUE_END));
}

struct Constants {
    float colour[4], detail[4], tint[4], glow[4], exposure[4], limits[4], meter[4], optics[4], curve[4], lookup[4];
    float zone[4], response[4], tone[4], stars[4], lens[4], nightTone[4];
    float shape[4], film[4], diffusion[4], solar[4], measured[4];
};
Constants Parameters(bool vr) {
    LARGE_INTEGER now{};
    QueryPerformanceCounter(&now);
    double dt = double(now.QuadPart - p.last.QuadPart) / p.frequency.QuadPart;
    p.last = now;
    if(dt > .5) p.haveExposure = false;
    const Settings& cfg = Configured();
    const float daylight = sky.day;
    const Values& v = active;
    const bool histogram = meter.valid && v[Histogram] >= .5f && v[Auto] > 0;
    if(histogram) {
        meter.Adapt(float(dt),v[Speed]/100,v[Darken]/100,v[TunnelIn]/100,v[TunnelOut]/100,v[Stability]/100);
        meter.ev = std::clamp(meter.ev,v[MinEV]/100,v[MaxEV]/100);
    }
    return {
        {v[Brightness]/500, v[Contrast]/100, v[Saturation]/100, 100/v[Gamma]},
        {1.f/p.width, 1.f/p.height, v[Sharpness]/100, v[Temperature]/400},
        {v[Red]/255, v[Green]/255, v[Blue]/255, v[Tint]/100},
        {v[Bloom]/100, v[Threshold]/100, v[Spread]/100, 0},
        {v[Bias]/100, v[Auto], v[Target]/100, float(1 - std::exp(-dt*v[Speed]/100))},
        {v[MinEV]/100, v[MaxEV]/100, p.haveExposure ? 1.f : 0.f, vr ? 1.f : 0.f},
        {v[Centre]/100, v[Protect]/100, float(1 - std::exp(-dt*v[Darken]/100)), v[Knee]/100},
        {v[Halo]/100, v[Glare]/100, v[GlowWarmth]/200, vr ? 0.f : v[Vignette]/100},
        {v[Black]/100, 100/(v[White]-v[Black]), v[Filmic]/100, daylight},
        {cfg.atlas ? 1.f : 0.f, v[Bleach]/100, p.lens ? 1.f : 0.f, v[GlowResponse]/100},
        {v[MeterWidth]/100, v[MeterHeight]/100, v[MeterX]/100, v[MeterY]/100},
        {v[AdaptGamma]/100, v[AdaptContrast]/100, v[AdaptSaturation]/100, cfg.day[Operator]},
        {cfg.day[Toe]/100, cfg.day[Shoulder]/100, cfg.day[Midpoint]/100, cfg.night[Operator]},
        {v[Star]/100, v[StarLength]/100, std::round(v[StarBlades]), float(p.width)/p.height},
        {vr ? 0.f : v[Ghost]/100, vr ? 0.f : v[Ring]/100, vr ? 0.f : v[Dirt]/100, 0},
        {cfg.night[Toe]/100, cfg.night[Shoulder]/100, cfg.night[Midpoint]/100, 0},
        {v[Rotation]*.017453293f,v[Softness]/100,v[Dispersion]/100,v[Anamorphic]/100},
        {vr ? 0.f : v[Grain]/100,vr ? 0.f : v[Aberration]/100,vr ? 0.f : v[Distortion]/100,float(p.frames%1024)},
        {v[Diffusion]/100,v[Halation]/100,v[FilmicContrast]/100,cfg.atlas==2 ? 64.f : 32.f},
        {sunU,sunV,vr ? 0.f : v[SunFlare]*.01f*facing*meter.visible*(1-meter.shade),0},
        {histogram ? 1.f : 0.f,meter.ev,0,0}
    };
}

// Draw only after rFactor has ended its scene. Never sample a bound render target.
bool Draw(IDirect3DDevice9* device, IDirect3DSurface9* target, IDirect3DPixelShader9* shader,
          IDirect3DTexture9* source, IDirect3DTexture9* other = nullptr, IDirect3DTexture9* prior = nullptr) {
    D3DSURFACE_DESC desc{};
    if(FAILED(target->GetDesc(&desc))) return false;
    const float x = float(desc.Width)-.5f, y = float(desc.Height)-.5f;
    struct Vertex { float x, y, z, rhw, u, v; };
    const Vertex quad[] = {{-.5f,-.5f,0,1,0,0}, {x,-.5f,0,1,1,0}, {-.5f,y,0,1,0,1}, {x,y,0,1,1,1}};
    for(DWORD i = 0; i < 6; ++i) device->SetTexture(i,nullptr);
    return SUCCEEDED(device->SetRenderTarget(0,target)) &&
           SUCCEEDED(device->SetPixelShader(shader)) &&
           SUCCEEDED(device->SetTexture(0,source)) &&
           SUCCEEDED(device->SetTexture(1,other)) &&
           SUCCEEDED(device->SetTexture(2,prior)) &&
           SUCCEEDED(device->SetTexture(3,(shader == p.grade.Get() || shader == p.lens.Get()) ? p.atlas.Get() : nullptr)) &&
           SUCCEEDED(device->SetTexture(4,shader == p.grade.Get() ? p.bloom[2].image.Get() : nullptr)) &&
           SUCCEEDED(device->SetTexture(5,shader == p.grade.Get() ? p.flare.image.Get() : nullptr)) &&
           SUCCEEDED(device->DrawPrimitiveUP(D3DPT_TRIANGLESTRIP,2,quad,sizeof(Vertex)));
}

bool Passes(IDirect3DDevice9* device, IDirect3DTexture9* left, IDirect3DTexture9* right, IDirect3DSurface9* back) {
    const Constants c = Parameters(right != nullptr);
    static_assert(sizeof c == 21 * 4 * sizeof(float));
    if(FAILED(device->SetPixelShaderConstantF(0,c.colour,21))) return false;
    if(p.adapt && !c.measured[0]) {
        if(!Draw(device,p.sample.surface.Get(),p.meter.Get(),left,right ? right : left) ||
           !Draw(device,p.history[1].surface.Get(),p.adapt.Get(),p.sample.image.Get(),nullptr,p.history[0].image.Get())) return false;
        std::swap(p.history[0],p.history[1]);
        p.haveExposure = true;
    }
    for(unsigned i = 0; i < (right ? 2u : 1u); ++i) {
        auto source = i ? right : left;
        if(c.diffusion[0] || c.diffusion[1] || p.lens || c.glow[0] > 0 || c.optics[0] > 0 || c.optics[1] > 0) {
            if(!Draw(device,p.bloom[0].surface.Get(),p.highlights.Get(),source,nullptr,p.history[0].image.Get())) return false;
            auto blur = [&](int from, int to, float x, float y) {
                float param[] = {c.glow[0],c.glow[1],x/((p.width+3)/4),y/((p.height+3)/4)};
                return SUCCEEDED(device->SetPixelShaderConstantF(3,param,1)) &&
                       Draw(device,p.bloom[to].surface.Get(),p.blur.Get(),p.bloom[from].image.Get());
            };
            const float step = c.glow[2];
            if(!blur(0,1,step,0) || !blur(1,0,0,step)) return false;
            if((c.optics[0] > 0 || c.diffusion[0] || c.diffusion[1]) && (!blur(0,1,3*step,0) || !blur(1,2,0,3*step))) return false;
            if(p.lens && !Draw(device,p.flare.surface.Get(),p.lens.Get(),p.bloom[0].image.Get())) return false;
        }
        if(!Draw(device,back ? back : p.eyes[i].surface.Get(),p.grade.Get(),source,
                 p.bloom[0].image.Get(),p.history[0].image.Get())) return false;
    }
    return true;
}

bool Run(IDirect3DDevice9* device, IDirect3DTexture9* left, IDirect3DTexture9* right, IDirect3DSurface9* back) {
    ComPtr<IDirect3DSurface9> target, depth;
    D3DVIEWPORT9 viewport{};
    if(FAILED(device->GetRenderTarget(0,&target)) || FAILED(device->GetViewport(&viewport)) ||
       FAILED(p.state->Capture())) return false;
    device->GetDepthStencilSurface(&depth);
    bool ok = false;
    const bool timing = StartTimer();
    // Resolve outside BeginScene, and include the resolve in the desktop GPU time.
    if(back && FAILED(device->StretchRect(back,nullptr,p.desktop.surface.Get(),nullptr,D3DTEXF_NONE))) return false;
    if(SUCCEEDED(device->BeginScene())) {
        device->SetDepthStencilSurface(nullptr);
        device->SetVertexShader(nullptr);
        device->SetFVF(D3DFVF_XYZRHW | D3DFVF_TEX1);
        for(auto state : {D3DRS_ZENABLE,D3DRS_STENCILENABLE,D3DRS_ALPHABLENDENABLE,D3DRS_ALPHATESTENABLE,
                          D3DRS_FOGENABLE,D3DRS_SCISSORTESTENABLE,D3DRS_CLIPPLANEENABLE,D3DRS_SRGBWRITEENABLE})
            device->SetRenderState(state,FALSE);
        device->SetRenderState(D3DRS_CULLMODE,D3DCULL_NONE);
        device->SetRenderState(D3DRS_FILLMODE,D3DFILL_SOLID);
        device->SetRenderState(D3DRS_MULTISAMPLEMASK,0xffffffff);
        device->SetRenderState(D3DRS_COLORWRITEENABLE,0xf);
        for(DWORD i = 0; i < 6; ++i) {
            device->SetSamplerState(i,D3DSAMP_ADDRESSU,D3DTADDRESS_CLAMP);
            device->SetSamplerState(i,D3DSAMP_ADDRESSV,D3DTADDRESS_CLAMP);
            device->SetSamplerState(i,D3DSAMP_MINFILTER,D3DTEXF_LINEAR);
            device->SetSamplerState(i,D3DSAMP_MAGFILTER,D3DTEXF_LINEAR);
            device->SetSamplerState(i,D3DSAMP_MIPFILTER,D3DTEXF_NONE);
            device->SetSamplerState(i,D3DSAMP_SRGBTEXTURE,FALSE);
        }
        ok = Passes(device,left,right,back);
        if(FAILED(device->EndScene())) ok = false;
    }
    if(timing) p.pending = SUCCEEDED(p.end->Issue(D3DISSUE_END));
    device->SetRenderTarget(0,target.Get());
    device->SetDepthStencilSurface(depth.Get());
    p.state->Apply();
    device->SetViewport(&viewport);
    if(ok && ++p.frames == 1) Log("filters: first %s frame processed", right ? "stereo" : "desktop");
    return ok;
}

void Disable() {
    Log("filters: pass unavailable, using Original until %s", Live() ? "another look or device reset" : "device reset");
    p = {};
    p.failed = true;
}
} // namespace

bool Enabled() noexcept { return Configured().enabled && !p.failed; }
bool Required() noexcept { return Enabled() || Live(); }
bool CanSwitch() noexcept { return Live(); }
unsigned Count() noexcept { return live.count; }
unsigned Selected() noexcept { return live.selected && !live.bypass ? live.index + 1 : 0; }
const char* Name(unsigned index) noexcept {
    return index && index <= live.count ? live.entries[index-1].name : "Original";
}
void Choose(unsigned index) noexcept {
    if(!live.count || index > live.count || index == Selected()) return;
    if(index) {
        live.index = index-1;
        live.selected = true;
    }
    live.bypass = !index;
    Configured() = index ? live.entries[live.index].settings : Settings{};
    p = {};
    ResetMeter();
    Log("apps: filter %u %s",index,Name(index));
}
namespace {
struct Slider { const wchar_t* label; Field field; int min, max, step; };
constexpr Slider controls[] = {
    {L"Exposure",Bias,-300,300,5},
    {L"Contrast",Contrast,0,200,2},
    {L"Saturation",Saturation,0,200,2},
    {L"Warmth",Temperature,-100,100,2},
    {L"Sharpness",Sharpness,0,100,2},
    {L"Gamma",Gamma,50,200,2},
    {L"Auto exposure",Auto,0,1,1},
    {L"Depth histogram",Histogram,0,1,1},
    {L"Target",Target,10,90,1},
    {L"Reject dark %",TrimLow,0,45,1},
    {L"Reject bright %",TrimHigh,0,45,1},
    {L"Stability",Stability,0,100,5},
    {L"Bloom",Bloom,0,100,2},
    {L"Threshold",Threshold,0,100,2},
    {L"Glare",Glare,0,100,2},
    {L"Diffusion",Diffusion,0,100,2},
    {L"Halation",Halation,0,100,2},
    {L"Starburst",Star,0,100,2},
    {L"Environment response",Adaptive,0,1,1},
    {L"Facing sun",SunEV,-200,200,5},
    {L"Overcast",CloudEV,-200,200,5},
    {L"Shade",ShadeEV,-200,200,5},
    {L"Wet contrast",WetContrast,-100,100,2},
    {L"Headlight bloom",LampBloom,-100,100,2},
};
static_assert(std::size(controls)==24);
int saveSequence{};
ULONGLONG requested{}, checkedAt{};
const wchar_t* status{};
wchar_t ackFile[512]{};
void ApplyEdit(const Settings& next) {
    auto& slot = live.entries[live.index];
    slot.undo = slot.settings;
    slot.settings = Configured() = next;
    // Only allocate on first use of an effect. Normal nudges retain exposure and textures.
    if((!p.adapt && (next.day[Auto] || next.night[Auto])) ||
       (!p.lens && (next.day[Star] || next.night[Star])) ||
       (!p.blur && (next.day[Bloom] || next.night[Bloom] || next.day[Glare] || next.night[Glare] ||
                    next.day[Adaptive] || next.night[Adaptive])) ||
       (!p.bloom[2].image && (next.day[Diffusion] || next.night[Diffusion] || next.day[Halation] || next.night[Halation])))
        p = {};
}
}
bool IsNight() noexcept { return sky.day<.5f; }
Control Adjustment(unsigned index,bool night) noexcept {
    if(index>=std::size(controls)) return {};
    const auto& c = controls[index];
    return {c.label,int((night ? Configured().night : Configured().day)[c.field]),c.min,c.max};
}
void Adjust(unsigned index,bool night,int direction) noexcept {
    if(!Selected() || index>=std::size(controls) || !direction) return;
    const auto& c = controls[index];
    auto next = Configured();
    auto& value = (night ? next.night : next.day)[c.field];
    value = float(std::clamp(int(value)+direction*c.step,c.min,c.max));
    if(next != Configured()) ApplyEdit(next);
}
void Revert(bool undo) noexcept {
    if(!Selected()) return;
    auto& slot = live.entries[live.index];
    const auto next = undo ? slot.undo : slot.initial;
    ApplyEdit(next);
    ResetMeter();
}
bool HistogramDisplay(float& ev,float (&bins)[24]) noexcept {
    if(!meter.valid || !Metering() || (active[Auto] && active[Histogram]<.5f)) return false;
    ev = active[Bias]/100 + (active[Auto] && active[Histogram]>=.5f ? meter.ev*active[Auto] : 0);
    float peak = 1;
    for(int i=0;i<256;++i) {
        auto& b = bins[i*24/256];
        b += meter.bins[i];
        peak = std::max(peak,b);
    }
    for(float& b : bins) b = std::sqrt(b/peak);
    return true;
}

void Save(unsigned action) noexcept {
    if(requested || !GetConfig().appsEdge || !GetConfig().logDir[0] || (action==1 && !Selected())) return;
    wchar_t path[512]{}, temp[512]{};
    status = L"Could not send filter save";
    const auto dir = GetConfig().logDir;
    if(swprintf_s(path,L"%ls\\filter-save.txt",dir)<0 || swprintf_s(temp,L"%ls\\filter-save.tmp",dir)<0 ||
       swprintf_s(ackFile,L"%ls\\filter-ack.txt",dir)<0) return;
    FILE* f{};
    if(_wfopen_s(&f,temp,L"wb")) return;
    fprintf(f,"%d %u %u",++saveSequence,action,Selected());
    for(auto* look : {&Configured().day,&Configured().night})
        for(const auto& c : controls) fprintf(f," %d",int((*look)[c.field]));
    const bool ok = !ferror(f);
    if(fclose(f) || !ok || !MoveFileExW(temp,path,MOVEFILE_REPLACE_EXISTING)) return;
    requested = GetTickCount64();
    status = L"Saving...";
    Log("apps: filter save %d action %u slot %u",saveSequence,action,Selected());
}
const wchar_t* SaveStatus() noexcept {
    const auto now = GetTickCount64();
    if(requested && now-checkedAt >= 200) {
        checkedAt = now;
        FILE* f{};
        if(!_wfopen_s(&f,ackFile,L"rb")) {
            int sequence{};
            if(fscanf_s(f,"%d",&sequence)==1 && (sequence==saveSequence || sequence==-saveSequence)) {
                status = sequence>0 ? L"Saved in launcher" : L"Save failed. See session log";
                requested = 0;
            }
            fclose(f);
        }
        if(requested && now-requested>5000) { requested = 0; status = L"No reply from launcher"; }
    }
    if(!requested && now-checkedAt>3200) status = nullptr;
    return status;
}

unsigned MeterGeneration() noexcept { return generation; }
bool Metering() noexcept {
    return Enabled() && (active[Histogram] >= .5f || active[Adaptive] || active[SunFlare]);
}
bool MayMeter() noexcept {
    const auto& s = Configured();
    return Live() || s.day[Histogram] || s.night[Histogram] || s.day[Adaptive] || s.night[Adaptive] ||
           s.day[SunFlare] || s.night[SunFlare];
}
void View(float u,float v,float strength,int lamps) noexcept {
    sunU = u;
    sunV = v;
    facing = strength;
    lampState = lamps;
}
void MeterFrame(const BYTE* data, unsigned eyes) noexcept {
    const auto& v = active;
    lastSample = GetTickCount64();
    meter.Sample(data,eyes,v[MeterWidth]*.01f,v[MeterHeight]*.01f,v[MeterX]*.01f,v[MeterY]*.01f,
                 v[Centre]*.01f,v[Cockpit]*.01f,v[ExcludeSky]*.01f);
    const float night = (1-sky.day)*v[NightGuard]*.01f;
    const bool ok = meter.Measure(v[TrimLow]*.01f,std::max(v[TrimHigh]*.01f,night*.14f),
        v[Target]*.01f,v[Protect]*.01f*(1-night),v[MinEV]*.01f,v[MaxEV]*.01f);
    if(ok && !meter.valid) meter.ev = meter.target;
    // A completely masked view (e.g. looking straight up) holds the last valid reading.
    meter.valid |= ok;
    if(meter.frames++ % 300 == 0)
        Log("filters: histogram eyes %u samples %.1f sky %.2f shade %.2f sun %.2f target %.3f EV %.3f bias %.2f bloom %.2f",
            eyes,meter.total,meter.skyFraction,meter.shade,meter.visible,meter.target,meter.ev,v[Bias]/100,v[Bloom]);
}
bool MayUseShafts() noexcept {
    const auto& s = Configured();
    return Live() || s.day[Rays] || s.night[Rays] || s.day[SunGlow] || s.night[SunGlow];
}
bool MayDesaturate() noexcept {
    return Live() || Configured().day[Desaturate] || Configured().night[Desaturate];
}
bool UsesDepth() noexcept {
    const auto& effects = Effects();
    if(effects.weather || effects.visualTime >= 0 || (effects.materials && (effects.sceneReflections || effects.wetRoad)) ||
       effects.headlights || effects.nightLighting) return true;
    const auto& cfg = Configured();
    if(!Enabled()) return false;
    for(auto field : {Rays,SunGlow,Atmosphere,Horizon,Desaturate,HeightFog,Histogram,Adaptive,SunFlare})
        if(cfg.day[field] || cfg.night[field]) return true;
    return false;
}
const float* Sunlight() noexcept { return directLight; }
int SkyMinutes() noexcept { return skyMinutes; }
int TrackMinutes() noexcept { return trackMinutes; }
float DayShift() noexcept { return dayShift; }
Atmospherics Sky() noexcept {
    if(!UsesDepth()) return {};
    if(!Enabled()) {
        if(Effects().weather) return weatherSky;
        return {sky.x,sky.y,sky.z};
    }
    const float visible = 1-.92f*weatherSky.obscured;
    return {sky.x,sky.y,sky.z,active[Rays]*.01f*visible,active[RayLength]*.01f,active[RayFalloff]*.01f,
            active[SunGlow]*.01f*visible,active[Atmosphere]*.01f,active[Horizon]*.01f,active[Desaturate]*.01f,
            active[HeightFog]*.01f,active[RayWarmth]*.01f,
            weatherSky.windX,weatherSky.windZ,weatherSky.clouds,weatherSky.obscured};
}
void Update() noexcept {
    if(Live()) {
        if(!live.started) live.Start();
        if(live.count) if(auto command = live.Poll(); command != None) {
            live.Select(command);
            ResetMeter();
            p = {}; // Discard exposure history and the old atlas.
        }
    }
    const auto& effects = Effects();
    if(!Enabled() && !UsesDepth() && !effects.appsEdge) return;
    static unsigned lastWeather{};
    static bool weatherChanged{};
    static int lastTime = -1;
    if(effects.weather != lastWeather || effects.visualTime != lastTime) {
        lastWeather = effects.weather;
        lastTime = effects.visualTime;
        ResetMeter();
        weatherChanged = true;
    }
    const auto now = GetTickCount64();
    // A time slider can change every frame. Bound reporting while dragging.
    const bool report = !p.lastReport || now - p.lastReport >= (weatherChanged ? 250 : 5000);
    if(report && weatherChanged) {
        Log("weather: mode %u visual minutes %d (-1 follows race)",lastWeather,lastTime);
        weatherChanged = false;
    }
    if(report) p.lastReport = now;
    Evaluate(report);
}
void OnReset() noexcept { p = {}; ResetMeter(); }

void Desktop(IDirect3DDevice9* device) noexcept {
    D3DSURFACE_DESC d{};
    ComPtr<IDirect3DSurface9> back;
    if(FAILED(device->GetBackBuffer(0,0,D3DBACKBUFFER_TYPE_MONO,&back)) || FAILED(back->GetDesc(&d)) ||
       !Init(device,d,false) || !Run(device,p.desktop.image.Get(),nullptr,back.Get())) Disable();
}

void Stereo(IDirect3DDevice9* device, ComPtr<IDirect3DTexture9>& left, ComPtr<IDirect3DSurface9>& leftSurface,
            ComPtr<IDirect3DTexture9>& right, ComPtr<IDirect3DSurface9>& rightSurface) noexcept {
    D3DSURFACE_DESC d{};
    if(FAILED(leftSurface->GetDesc(&d)) || !Init(device,d,true) || !Run(device,left.Get(),right.Get(),nullptr)) {
        Disable();
        return;
    }
    // Publish only a complete pair. Reuse the original targets as scratch on the next frame.
    p.eyes[0].image.Swap(left);
    p.eyes[0].surface.Swap(leftSurface);
    p.eyes[1].image.Swap(right);
    p.eyes[1].surface.Swap(rightSurface);
}
} // namespace rf1vr::filters
