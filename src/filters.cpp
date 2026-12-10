#include "filters.h"
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdio>
#include <cwchar>
#include <utility>
#include "filter_Meter.h"
#include "filter_Adapt.h"
#include "filter_Highlights.h"
#include "filter_Blur.h"
#include "filter_Grade.h"

using Microsoft::WRL::ComPtr;

namespace rf1vr::filters {
namespace {

// RF1VR_FILTER: version, lighting (0 auto, 1 day, 2 night), then two sets of
// whole numbers in the order of FilterLook.RendererValues in the launcher.
enum Field { Brightness, Contrast, Saturation, Gamma, Temperature, Red, Green, Blue, Tint, Sharpness,
             Bloom, Threshold, Spread, Bias, Auto, Target, MinEV, MaxEV, Speed,
             Darken, Centre, Protect, Knee, Halo, Glare, GlowWarmth, Filmic, Black, White, Vignette, Count };
using Values = std::array<float, Count>;
struct Settings {
    bool enabled{};
    int lighting{}, atlas{}, twilight{};
    Values day{}, night{};
};
Settings ReadSettings() {
    wchar_t text[512]{};
    DWORD n = GetEnvironmentVariableW(L"RF1VR_FILTER", text, _countof(text));
    if(!n || n >= _countof(text) || GetConfig().showroomPreview) return {};
    const int low[] = {-100,0,0,50,-100,0,0,0,0,0,0,0,25,-300,0,10,-300,-300,10, 1,0,0,1,0,0,-100,0,-25,60,0};
    const int high[] = {100,200,200,200,100,255,255,255,100,100,100,100,300,300,1,90,300,300,500,
                        500,100,100,50,100,100,100,100,25,150,100};
    static_assert(std::size(low) == Count && std::size(high) == Count);
    Settings s;
    wchar_t* cursor = text;
    auto number = [&](int min, int max, bool last = false) {
        wchar_t* end{};
        long v = wcstol(cursor, &end, 10);
        if(cursor == end || *end != (last ? 0 : L',') || v < min || v > max) return LONG_MIN;
        cursor = end + (last ? 0 : 1);
        return v;
    };
    const long version = number(1,2);
    if(version < 1 || (s.lighting = number(0,2)) < 0) return {};
    if(version == 2 && ((s.atlas = number(0,1)) < 0 || (s.twilight = number(-100,100)) == LONG_MIN)) return {};
    const int count = version == 1 ? Darken : Count;
    for(Values* set : {&s.day, &s.night}) {
        for(int i = 0; i < count; ++i) {
            long value = number(low[i], high[i], set == &s.night && i == count - 1);
            if(value == LONG_MIN) return {};
            (*set)[i] = float(value);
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
const Settings& Configured() {
    static const Settings config = ReadSettings();
    return config;
}

// The weather update stores simulated seconds into the day and uses the track's
// sun orbit and sky blend limits. Read its data only on verified 1.255 builds.
struct Weather { build::Site update; uintptr_t base; };
constexpr Weather weather[build::Count] = {
    {{0x461b23, "B9 30 14 B7 00 E8 E3 28 19 00"}, 0xb71430},
    {{0x450af3, "B9 98 2C AE 00 E8 43 0F 15 00"}, 0xae2c98},
};
float Daylight(bool report) {
    if(Configured().lighting) return Configured().lighting == 1 ? 1.f : 0.f;
    static const Weather* w = ForBuild(weather);
    static const bool valid = w && build::Matches(w->update);
    if(valid) {
        auto read = [](int offset) { return *reinterpret_cast<const float*>(w->base + offset); };
        float time = read(0x64), lower = read(0x3a0), upper = read(0x3ac);
        if(time >= 0 && time < 86400 && lower >= -1 && upper <= 1 && lower < upper) {
            const float angle = time * (6.283185307f / 86400.f);
            const float sine = std::sin(angle), cosine = std::cos(angle);
            auto axis = [&](int n) {
                return read(0x1dc + 12 + n) + sine * read(0x1dc + 24 + n) + cosine * read(0x1dc + 36 + n);
            };
            const float x = axis(0), y = axis(4), z = axis(8), length = std::sqrt(x*x + y*y + z*z);
            if(length > .0001f && std::isfinite(length)) {
                const float t = std::clamp((y / length - lower) / (upper - lower), 0.f, 1.f);
                const float u = t + Configured().twilight * .01f * t * (1-t);
                const float blend = u * u * (3 - 2*u);
                if(report) Log("filters: time %.1f s, sun y %.4f, sky %.3f..%.3f, day %.3f", time, y/length, lower, upper, blend);
                return blend;
            }
        }
        if(report) Log("filters: invalid weather time %.1f sky %.4f..%.4f", time, lower, upper);
    }
    if(report) Log("filters: lighting unavailable, using Day");
    return 1.f;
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
    ComPtr<IDirect3DPixelShader9> meter, adapt, highlights, blur, grade;
    Texture desktop, eyes[2], bloom[3], sample, history[2];
    ComPtr<IDirect3DTexture9> atlas;
    UINT width{}, height{};
    D3DFORMAT format{};
    bool failed{}, haveExposure{};
    unsigned frames{};
    LARGE_INTEGER last{}, lastReport{}, frequency{};
    // Sample GPU work asynchronously. Skip on drivers without timestamp queries.
    ComPtr<IDirect3DQuery9> begin, end, hz;
    bool pending{};
    unsigned samples{};
    double gpuMs{};
};
Pipeline& p = *new Pipeline; // as in vr_screen.cpp, never release COM objects during DLL detach

bool LoadAtlas(IDirect3DDevice9* device) {
    // Fixed size, session-local data. Presets cannot supply paths to the renderer.
    constexpr UINT width = 1024, height = 64;
    wchar_t path[1024]{};
    if(swprintf_s(path, L"%ls\\filter.bgra", GetConfig().logDir) < 0) return false;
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
    const bool halo = cfg.day[Halo] || cfg.night[Halo];
    if(cfg.day[Bloom] || cfg.night[Bloom] || cfg.day[Glare] || cfg.night[Glare] || halo) {
        if(!shader(p.highlights,filterHighlights) || !shader(p.blur,filterBlur)) return false;
        for(int i = 0; i < (halo ? 3 : 2); ++i)
            if(!p.bloom[i].Create(device,(d.Width+3)/4,(d.Height+3)/4)) return false;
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
};
Constants Parameters(bool vr) {
    LARGE_INTEGER now{};
    QueryPerformanceCounter(&now);
    double dt = double(now.QuadPart - p.last.QuadPart) / p.frequency.QuadPart;
    p.last = now;
    if(dt > .5) p.haveExposure = false;
    const Settings& cfg = Configured();
    const bool report = !p.frames || now.QuadPart - p.lastReport.QuadPart >= 5 * p.frequency.QuadPart;
    if(report) p.lastReport = now;
    const float daylight = Daylight(report);
    Values v{};
    for(size_t i = 0; i < Count; ++i) v[i] = std::lerp(cfg.night[i], cfg.day[i], daylight);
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
        {cfg.atlas ? 1.f : 0.f}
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
    for(DWORD i = 0; i < 5; ++i) device->SetTexture(i,nullptr);
    return SUCCEEDED(device->SetRenderTarget(0,target)) &&
           SUCCEEDED(device->SetPixelShader(shader)) &&
           SUCCEEDED(device->SetTexture(0,source)) &&
           SUCCEEDED(device->SetTexture(1,other)) &&
           SUCCEEDED(device->SetTexture(2,prior)) &&
           SUCCEEDED(device->SetTexture(3,shader == p.grade.Get() ? p.atlas.Get() : nullptr)) &&
           SUCCEEDED(device->SetTexture(4,shader == p.grade.Get() ? p.bloom[2].image.Get() : nullptr)) &&
           SUCCEEDED(device->DrawPrimitiveUP(D3DPT_TRIANGLESTRIP,2,quad,sizeof(Vertex)));
}

bool Passes(IDirect3DDevice9* device, IDirect3DTexture9* left, IDirect3DTexture9* right, IDirect3DSurface9* back) {
    const Constants c = Parameters(right != nullptr);
    static_assert(sizeof c == 10 * 4 * sizeof(float));
    if(FAILED(device->SetPixelShaderConstantF(0,c.colour,10))) return false;
    if(p.adapt) {
        if(!Draw(device,p.sample.surface.Get(),p.meter.Get(),left,right ? right : left) ||
           !Draw(device,p.history[1].surface.Get(),p.adapt.Get(),p.sample.image.Get(),nullptr,p.history[0].image.Get())) return false;
        std::swap(p.history[0],p.history[1]);
        p.haveExposure = true;
    }
    for(unsigned i = 0; i < (right ? 2u : 1u); ++i) {
        auto source = i ? right : left;
        if(c.glow[0] > 0 || c.optics[0] > 0 || c.optics[1] > 0) {
            if(!Draw(device,p.bloom[0].surface.Get(),p.highlights.Get(),source)) return false;
            auto blur = [&](int from, int to, float x, float y) {
                float param[] = {c.glow[0],c.glow[1],x/((p.width+3)/4),y/((p.height+3)/4)};
                return SUCCEEDED(device->SetPixelShaderConstantF(3,param,1)) &&
                       Draw(device,p.bloom[to].surface.Get(),p.blur.Get(),p.bloom[from].image.Get());
            };
            const float step = c.glow[2];
            if(!blur(0,1,step,0) || !blur(1,0,0,step)) return false;
            if(c.optics[0] > 0 && (!blur(0,1,3*step,0) || !blur(1,2,0,3*step))) return false;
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
        for(DWORD i = 0; i < 5; ++i) {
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
    Log("filters: pass unavailable, using Original until device reset");
    p = {};
    p.failed = true;
}
} // namespace

bool Enabled() noexcept { return Configured().enabled && !p.failed; }
void OnReset() noexcept { p = {}; }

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
