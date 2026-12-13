#include "scene_hdr.h"
#include "scene_lighting.h"
#include "scene_pass.h"
#include "linear_shader.h"
#include "scene_BloomExtract.h"
#include "scene_BloomBlur.h"
#include "scene_WorldResolve.h"
#include "scene_WorldModulate.h"
#include <algorithm>
#include <iterator>
#ifdef RF1VR_LIGHTING_TESTS
#include <DirectXPackedVector.h>
#endif

using Microsoft::WRL::ComPtr;

namespace rf1vr::hdr {
namespace {
constexpr auto fp16 = D3DFMT_A16B16G16R16F;
struct World {
    scene_pass::Target image;
    ComPtr<IDirect3DSurface9> multisample, output;
    IDirect3DSurface9* Target() const { return multisample ? multisample.Get() : image.surface.Get(); }
    bool ready{};
    unsigned frames{}, materials{}, legacy{}, fixed{}, unsupported{}, switches{}, blended{};
};
struct Program {
    ComPtr<IDirect3DPixelShader9> stock, linear;
};
struct Pipeline {
    World views[2];
    World* current{};
    ComPtr<IDirect3DPixelShader9> modulate, resolve, extract, blur, saved;
    scene_pass::Target bright, scratch;
    ComPtr<IDirect3DStateBlock9> state;
    Program programs[64];
    unsigned next{}, last{};
    UINT width{}, height{};
    DWORD fogColour{};
    bool fog{}, changed{}, failed{}, bloomFailed{};
};
Pipeline p;

void Disable(const char* reason) {
    if(!p.failed) Log("scene HDR: %s, reverting to SDR until Reset",reason);
    p.failed = true;
}

bool Create(IDirect3DDevice9* d, const D3DSURFACE_DESC& desc, D3DFORMAT depth) {
    D3DDISPLAYMODE mode{};
    D3DDEVICE_CREATION_PARAMETERS params{};
    ComPtr<IDirect3D9> api;
    auto shader = [&](const BYTE* code, ComPtr<IDirect3DPixelShader9>& result) {
        return SUCCEEDED(d->CreatePixelShader(reinterpret_cast<const DWORD*>(code),&result));
    };
    if(FAILED(d->GetCreationParameters(&params)) || FAILED(d->GetDirect3D(&api)) ||
       FAILED(d->GetDisplayMode(0,&mode)) ||
       FAILED(api->CheckDeviceFormat(params.AdapterOrdinal,params.DeviceType,mode.Format,
           D3DUSAGE_RENDERTARGET|D3DUSAGE_QUERY_POSTPIXELSHADER_BLENDING,D3DRTYPE_TEXTURE,fp16)) ||
       FAILED(api->CheckDepthStencilMatch(params.AdapterOrdinal,params.DeviceType,mode.Format,fp16,depth)) ||
       !shader(sceneWorldResolve,p.resolve) || !shader(sceneWorldModulate,p.modulate) ||
       FAILED(d->CreateStateBlock(D3DSBT_ALL,&p.state))) return false;
    p.width = desc.Width;
    p.height = desc.Height;
    // Allocate both eyes together. A failed second allocation must never leave a
    // permanent difference between the eyes. Bloom temporaries are shared.
    const unsigned count = GetConfig().vr ? 2 : 1;
    for(unsigned i=0; i<count; ++i) {
        auto& world = p.views[i];
        if(!world.image.Create(d,p.width,p.height,fp16)) return false;
        if(desc.MultiSampleType && FAILED(d->CreateRenderTarget(p.width,p.height,fp16,desc.MultiSampleType,
                desc.MultiSampleQuality,FALSE,&world.multisample,nullptr))) return false;
    }
    if(Effects().hdrBloom > 0) {
        const UINT w = (p.width+3)/4, h = (p.height+3)/4;
        p.bloomFailed = !p.bright.Create(d,w,h,fp16) || !p.scratch.Create(d,w,h,fp16) ||
                        !shader(sceneBloomExtract,p.extract) || !shader(sceneBloomBlur,p.blur);
        if(p.bloomFailed) Log("scene HDR: bloom unavailable, keeping the world resolve");
    }
    Log("scene HDR: full FP16 world %ux%u eyes %u MSAA %u depth %u output %u",p.width,p.height,count,
        desc.MultiSampleType,depth,desc.Format);
    return true;
}

IDirect3DPixelShader9* Convert(IDirect3DDevice9* d, IDirect3DPixelShader9* stock) {
    if(p.programs[p.last].stock.Get() == stock) return p.programs[p.last].linear.Get();
    for(unsigned i=0; i<std::size(p.programs); ++i) {
        if(p.programs[i].stock.Get() == stock) {
            p.last = i;
            return p.programs[i].linear.Get();
        }
    }
    p.last = p.next++ % std::size(p.programs);
    auto& entry = p.programs[p.last];
    entry.stock = stock;
    entry.linear.Reset();
    DWORD code[2048];
    UINT bytes = sizeof code;
    if(FAILED(stock->GetFunction(code,&bytes)) || bytes>sizeof code || bytes%4) return nullptr;
    const unsigned n = LinearOutput(code,bytes/4);
    const HRESULT result = n ? d->CreatePixelShader(code,&entry.linear) : D3DERR_INVALIDCALL;
    if(FAILED(result)) Log("scene HDR: unsupported shader %08lx bytes %u converted %u hr %08lx",code[0],bytes,n,result);
    return entry.linear.Get();
}

bool Modulate(IDirect3DDevice9* d) {
    constexpr D3DTEXTURESTAGESTATETYPE keys[]{D3DTSS_COLOROP,D3DTSS_COLORARG1,D3DTSS_COLORARG2,
                                            D3DTSS_ALPHAOP,D3DTSS_ALPHAARG1,D3DTSS_ALPHAARG2};
    constexpr DWORD values[]{D3DTOP_MODULATE,D3DTA_TEXTURE,D3DTA_CURRENT,D3DTOP_MODULATE,D3DTA_TEXTURE,D3DTA_CURRENT};
    DWORD value{};
    for(unsigned i=0;i<std::size(keys);++i)
        if(FAILED(d->GetTextureStageState(0,keys[i],&value)) || value!=values[i]) return false;
    return SUCCEEDED(d->GetTextureStageState(1,D3DTSS_COLOROP,&value)) && value==D3DTOP_DISABLE;
}

#ifdef RF1VR_LIGHTING_TESTS
void Inspect(IDirect3DDevice9* d, IDirect3DSurface9* surface, unsigned eye) {
    ComPtr<IDirect3DSurface9> copy;
    D3DLOCKED_RECT lock{};
    if(FAILED(d->CreateOffscreenPlainSurface(p.width,p.height,fp16,D3DPOOL_SYSTEMMEM,&copy,nullptr)) ||
       FAILED(d->GetRenderTargetData(surface,copy.Get())) || FAILED(copy->LockRect(&lock,nullptr,D3DLOCK_READONLY))) return;
    unsigned lit{}, above{}, invalid{};
    float peak{};
    for(UINT y=0;y<p.height;++y) {
        auto row = reinterpret_cast<const unsigned short*>(static_cast<const BYTE*>(lock.pBits)+y*lock.Pitch);
        for(UINT x=0;x<p.width;++x,row+=4) {
            unsigned v = 0;
            for(unsigned i=0;i<3;++i) {
                if((row[i]&0x7fff)>=0x7c00) ++invalid;
                else if(row[i]<0x8000) v = (std::max)(v,unsigned(row[i]));
            }
            if(v>0) ++lit;
            if(v>0x3c00) ++above;
            peak = (std::max)(peak,DirectX::PackedVector::XMConvertHalfToFloat(static_cast<unsigned short>(v)));
        }
    }
    copy->UnlockRect();
    Log("scene HDR: eye %u measured %u lit %u above one peak %.5f invalid %u",eye,lit,above,peak,invalid);
}
#endif
} // namespace

void Begin(int eye, IDirect3DSurface9* output) noexcept {
    auto& world = p.views[eye==1];
    world.ready = false;
    world.output.Reset();
    p.current = nullptr;
    if(!Effects().materials || !Effects().sceneHdr || !output || p.failed) return;
    p.current = &world;
    world.output = output;
    world.legacy = world.materials = world.fixed = world.unsupported = world.switches = world.blended = 0;
}

DWORD LinearColour(DWORD c) noexcept {
    auto square = [](DWORD v){ v &= 255; return (v*v+127)/255; };
    return D3DCOLOR_ARGB(c>>24,square(c>>16),square(c>>8),square(c));
}
// Reflection maps, dashboard textures and shadow maps keep their own targets.
// Only a full main-camera depth clear opens the HDR pass.
void Cleared(IDirect3DDevice9* d, DWORD colour, const D3DRECT* area) noexcept {
    if(!p.current || pending || p.failed) return;
    auto& w = *p.current;
    ComPtr<IDirect3DSurface9> target, depth, other;
    D3DSURFACE_DESC desc{}, ds{};
    D3DVIEWPORT9 vp{};
    RECT rect{};
    if(FAILED(d->GetRenderTarget(0,&target)) || target!=w.output || FAILED(target->GetDesc(&desc)) ||
       FAILED(d->GetDepthStencilSurface(&depth)) || !depth || FAILED(depth->GetDesc(&ds)) ||
       ds.Width!=desc.Width || ds.Height!=desc.Height || ds.MultiSampleType!=desc.MultiSampleType ||
       ds.MultiSampleQuality!=desc.MultiSampleQuality || FAILED(d->GetViewport(&vp)) || vp.X || vp.Y ||
       (area && (area->x1 || area->y1 || UINT(area->x2)!=desc.Width || UINT(area->y2)!=desc.Height)) ||
       vp.Width!=desc.Width || vp.Height!=desc.Height || FAILED(d->GetScissorRect(&rect)) ||
       SUCCEEDED(d->GetRenderTarget(1,&other))) return;
    if((!p.resolve && !Create(d,desc,ds.Format)) || desc.Width!=p.width || desc.Height!=p.height ||
       FAILED(d->SetRenderTarget(0,w.Target()))) {
        Disable("incompatible world target");
        return;
    }
    if(FAILED(d->SetScissorRect(&rect)) || FAILED(d->Clear(0,nullptr,D3DCLEAR_TARGET,LinearColour(colour),1,0))) {
        d->SetRenderTarget(0,target.Get());
        d->SetScissorRect(&rect);
        Disable("clear failed");
        return;
    }
    pending = d;
}

IDirect3DSurface9* Route(IDirect3DSurface9* target) noexcept {
    if(target == p.current->output.Get()) {
        ++p.current->switches;
        return p.current->Target();
    }
    return target;
}
bool IsLayer(IDirect3DSurface9* target) noexcept {
    return p.current && target && target == p.current->Target();
}
bool Bound(IDirect3DDevice9* d) noexcept {
    ComPtr<IDirect3DSurface9> target;
    return pending==d && SUCCEEDED(d->GetRenderTarget(0,&target)) && IsLayer(target.Get());
}
// A dependency on display colour ends the FP16 pass before the original draw
// or read. StretchRect for an MSAA surface must be outside BeginScene.
static void FinishEarly(IDirect3DDevice9* d, bool inside, const char* reason) {
    const unsigned eye = p.current == &p.views[1];
    const bool split = inside && p.current->multisample && SUCCEEDED(d->EndScene());
    End(d);
    Resolve(d,eye,inside && !split);
    if(split && FAILED(d->BeginScene())) Disable("failed to resume scene");
    Disable(reason);
}

bool WorldDraw(IDirect3DDevice9* d) noexcept {
    if(!Bound(d)) return false;
    DWORD srgb{}, blend{}, op{}, src{}, dst{};
    bool ok = SUCCEEDED(d->GetRenderState(D3DRS_SRGBWRITEENABLE,&srgb)) && !srgb &&
              SUCCEEDED(d->GetRenderState(D3DRS_ALPHABLENDENABLE,&blend));
    if(ok && blend) {
        ++p.current->blended;
        ok = SUCCEEDED(d->GetRenderState(D3DRS_BLENDOP,&op)) && op==D3DBLENDOP_ADD &&
             SUCCEEDED(d->GetRenderState(D3DRS_SRCBLEND,&src)) && SUCCEEDED(d->GetRenderState(D3DRS_DESTBLEND,&dst)) &&
             ((src==D3DBLEND_SRCALPHA && dst==D3DBLEND_INVSRCALPHA) ||
              (dst==D3DBLEND_ONE && (src==D3DBLEND_INVDESTCOLOR || src==D3DBLEND_ONE || src==D3DBLEND_SRCALPHA)));
    }
#ifdef RF1VR_LIGHTING_TESTS
    if(p.current->frames==120 && !p.current->legacy) {
        wchar_t test[16]{};
        GetEnvironmentVariableW(L"RF1VR_LIGHTING_TEST",test,16);
        if(!wcscmp(test,L"sdr")) ok = false;
    }
#endif
    if(!ok) FinishEarly(d,true,"unsupported world blend or colour space");
    return ok;
}

void BeforeDraw(IDirect3DDevice9* d, bool linear) noexcept {
    if(d!=pending) return;
    auto& w = *p.current;
    if(linear) ++w.materials;
    else {
        IDirect3DPixelShader9* program{};
        if(SUCCEEDED(d->GetPixelShader(&p.saved))) {
            if(p.saved) program = Convert(d,p.saved.Get());
            else if(Modulate(d)) program = p.modulate.Get();
        }
        if(program && SUCCEEDED(d->SetPixelShader(program))) {
            p.changed = true;
            if(p.saved) ++w.legacy;
            else ++w.fixed;
        } else {
            ++w.unsupported;
            p.saved.Reset();
            FinishEarly(d,true,"unrecognised colour output");
            return;
        }
    }
    DWORD fog{};
    if(SUCCEEDED(d->GetRenderState(D3DRS_FOGENABLE,&fog)) && fog &&
       SUCCEEDED(d->GetRenderState(D3DRS_FOGCOLOR,&p.fogColour))) {
        p.fog = SUCCEEDED(d->SetRenderState(D3DRS_FOGCOLOR,LinearColour(p.fogColour)));
    }
}
void AfterDraw(IDirect3DDevice9* d) noexcept {
    if(p.fog && FAILED(d->SetRenderState(D3DRS_FOGCOLOR,p.fogColour))) Disable("fog restore failed");
    if(p.changed && FAILED(d->SetPixelShader(p.saved.Get()))) Disable("shader restore failed");
    p.changed = p.fog = false;
    p.saved.Reset();
}

void End(IDirect3DDevice9* d) noexcept {
    if(!p.current) return;
    auto& w = *p.current;
    if(pending) {
        const bool bound = Bound(d);
        pending = nullptr;
        if(bound && FAILED(d->SetRenderTarget(0,w.output.Get()))) Disable("target restore failed");
        w.ready = true;
    } else w.output.Reset();
    p.current = nullptr;
}

bool Ready(unsigned eye) noexcept { return p.views[eye].ready; }
bool Failed() noexcept { return p.failed; }
IDirect3DSurface9* DesktopInput(IDirect3DSurface9* normal) noexcept {
    return p.views[0].ready ? p.views[0].Target() : normal;
}
IDirect3DTexture9* EyeInput(unsigned eye, IDirect3DTexture9* normal) noexcept {
    return p.views[eye].ready ? p.views[eye].image.texture.Get() : normal;
}

void Resolve(IDirect3DDevice9* d, unsigned eye, bool inside) noexcept {
    auto& w = p.views[eye];
    if(!w.ready) return;
    w.ready = false;
    ComPtr<IDirect3DSurface9> output = std::move(w.output);
    if(w.multisample && FAILED(d->StretchRect(w.multisample.Get(),nullptr,w.image.surface.Get(),nullptr,D3DTEXF_NONE))) {
        Disable("MSAA resolve failed");
        return;
    }
#ifdef RF1VR_LIGHTING_TESTS
    if(!inside && FrameTracing()) Inspect(d,w.image.surface.Get(),eye);
#endif
    scene_pass::Saved saved;
    if(!saved.Capture(d,p.state)) { Disable("state capture failed"); return; }
    bool ok = false;
    float bloom = p.bloomFailed ? 0.f : Effects().hdrBloom;
    if(inside || SUCCEEDED(d->BeginScene())) {
        using scene_pass::Draw;
        ok = scene_pass::Setup(d);
        if(ok && bloom>0) {
            const UINT bw = (p.width+3)/4, bh = (p.height+3)/4;
            if(!Draw(d,p.bright.surface.Get(),p.extract.Get(),w.image.texture.Get(),nullptr,1.f/p.width,1.f/p.height,0,D3DTEXF_POINT) ||
               !Draw(d,p.scratch.surface.Get(),p.blur.Get(),p.bright.texture.Get(),nullptr,1.35f/bw,0) ||
               !Draw(d,p.bright.surface.Get(),p.blur.Get(),p.scratch.texture.Get(),nullptr,0,1.35f/bh)) {
                p.bloomFailed = true;
                bloom = 0;
                Log("scene HDR: bloom failed, keeping the world resolve");
            }
        }
        if(bloom>0) ok = ok && SUCCEEDED(d->SetSamplerState(1,D3DSAMP_MAGFILTER,D3DTEXF_LINEAR));
        ok = ok && Draw(d,output.Get(),p.resolve.Get(),w.image.texture.Get(),bloom>0 ? p.bright.texture.Get() : nullptr,
                        0,0,bloom,D3DTEXF_POINT);
        if(!inside && FAILED(d->EndScene())) ok = false;
    }
    if(!saved.Restore(d,p.state.Get()) || !ok) Disable("world resolve failed");
    if(++w.frames==1 || w.frames%600==0 || FrameTracing())
        Log("scene HDR: eye %u frame %u materials %u legacy %u fixed %u unsupported %u rebinds %u blended %u bloom %.2f resolves %d",
            eye,w.frames,w.materials,w.legacy,w.fixed,w.unsupported,w.switches,w.blended,bloom,ok);
}
// A copy out of the main target is a dependency on the current image. Finish
// now and keep the rest of the frame on the original target in display space.
IDirect3DSurface9* Read(IDirect3DDevice9* d, IDirect3DSurface9* source, bool inside) noexcept {
    if(!source || (source != p.current->output.Get() && !IsLayer(source))) return source;
    auto* output = p.current->output.Get();
    FinishEarly(d,inside,"early world copy");
    return output;
}
void OnReset() noexcept {
    pending = nullptr;
    p = {};
}
} // namespace rf1vr::hdr
