#include "scene_hdr.h"
#include "scene_lighting.h"
#include "scene_pass.h"
#include "scene_BloomExtract.h"
#include "scene_BloomBlur.h"
#include "scene_BloomCombine.h"
#include "lighting_resolve.h"
#include <wrl/client.h>
#include <algorithm>
#include <cmath>
#ifdef RF1VR_LIGHTING_TESTS
#include <DirectXPackedVector.h>
#endif

using Microsoft::WRL::ComPtr;

namespace rf1vr::hdr {
namespace {
struct Layer {
    ComPtr<IDirect3DTexture9> texture;
    ComPtr<IDirect3DSurface9> surface, back;
    ComPtr<IDirect3DPixelShader9> resolve;
    ComPtr<IDirect3DStateBlock9> state;
    scene_pass::Target visible, bright, scratch;
    ComPtr<IDirect3DPixelShader9> extract, blur, combine;
    bool bloomFailed{}, bloomLogged{};
    UINT width{}, height{};
    bool failed{}, fog{};
    DWORD fogColour{};
    unsigned frames{}, batches{}, draws{};
};
Layer p;

void Disable(const char* reason) {
    if(!p.failed) Log("scene HDR: %s, use SDR materials until Reset", reason);
    p.failed = true;
}

bool Create(IDirect3DDevice9* device, const D3DSURFACE_DESC& desc) {
    ComPtr<IDirect3DSurface9> depth;
    D3DSURFACE_DESC ds{};
    D3DDISPLAYMODE mode{};
    D3DDEVICE_CREATION_PARAMETERS params{};
    ComPtr<IDirect3D9> api;
    constexpr auto format = D3DFMT_A16B16G16R16F;
    if(FAILED(device->GetCreationParameters(&params)) || FAILED(device->GetDirect3D(&api)) ||
       FAILED(device->GetDisplayMode(0,&mode)) || FAILED(device->GetDepthStencilSurface(&depth)) || !depth ||
       FAILED(depth->GetDesc(&ds)) || ds.MultiSampleType != D3DMULTISAMPLE_NONE ||
       FAILED(api->CheckDeviceFormat(params.AdapterOrdinal,params.DeviceType,mode.Format,
                                     D3DUSAGE_RENDERTARGET,D3DRTYPE_TEXTURE,format)) ||
       FAILED(api->CheckDepthStencilMatch(params.AdapterOrdinal,params.DeviceType,mode.Format,format,ds.Format)) ||
       FAILED(device->CreateTexture(desc.Width,desc.Height,1,D3DUSAGE_RENDERTARGET,format,D3DPOOL_DEFAULT,&p.texture,nullptr)) ||
       FAILED(p.texture->GetSurfaceLevel(0,&p.surface)) ||
       FAILED(device->CreatePixelShader(reinterpret_cast<const DWORD*>(lightingResolve),&p.resolve)) ||
       FAILED(device->CreateStateBlock(D3DSBT_ALL,&p.state))) return false;
    p.width = desc.Width;
    p.height = desc.Height;
    Log("scene HDR: linear FP16 layer %ux%u depth %d, SDR output %d",p.width,p.height,ds.Format,desc.Format);
    return true;
}

#ifdef RF1VR_LIGHTING_TESTS
// One traced frame only. Measure actual visible fragments before the SDR curve.
void Inspect(IDirect3DDevice9* device) {
    ComPtr<IDirect3DSurface9> copy;
    D3DLOCKED_RECT lock{};
    if(FAILED(device->CreateOffscreenPlainSurface(p.width,p.height,D3DFMT_A16B16G16R16F,D3DPOOL_SYSTEMMEM,&copy,nullptr)) ||
       FAILED(device->GetRenderTargetData(p.surface.Get(),copy.Get())) ||
       FAILED(copy->LockRect(&lock,nullptr,D3DLOCK_READONLY))) return;
    unsigned covered{}, bright{}, invalid{};
    float peak{};
    for(UINT y = 0; y < p.height; ++y) {
        auto row = reinterpret_cast<const unsigned short*>(static_cast<BYTE*>(lock.pBits) + y * lock.Pitch);
        for(UINT x = 0; x < p.width; ++x, row += 4) {
            if(DirectX::PackedVector::XMConvertHalfToFloat(row[3]) < Marker()-.5f) continue;
            ++covered;
            const auto value = (std::max)({row[0],row[1],row[2]});
            if(value >= 0x7c00) ++invalid;
            else {
                if(value > 0x3c00) ++bright;
                peak = (std::max)(peak, DirectX::PackedVector::XMConvertHalfToFloat(value));
            }
        }
    }
    copy->UnlockRect();
    Log("scene HDR: measured %u covered %u above one peak %.5f invalid %u",covered,bright,peak,invalid);
}
#endif

bool Composite(IDirect3DDevice9* d) {
    struct Vertex { float x,y,z,w,u,v; };
    const float w = p.width - .5f, h = p.height - .5f;
    const Vertex quad[] = {{-.5f,-.5f,0,1,0,0},{w,-.5f,0,1,1,0},{-.5f,h,0,1,0,1},{w,h,0,1,1,1}};
    const float batch[4]{Marker()};
    if(FAILED(d->SetPixelShaderConstantF(0,batch,1)) ||
       FAILED(d->SetVertexShader(nullptr)) || FAILED(d->SetFVF(D3DFVF_XYZRHW | D3DFVF_TEX1)) ||
       FAILED(d->SetPixelShader(p.resolve.Get())) || FAILED(d->SetTexture(0,p.texture.Get()))) return false;
    for(auto key : {D3DRS_ZENABLE,D3DRS_ZWRITEENABLE,D3DRS_STENCILENABLE,D3DRS_ALPHABLENDENABLE,D3DRS_ALPHATESTENABLE,
                    D3DRS_FOGENABLE,D3DRS_SCISSORTESTENABLE,D3DRS_CLIPPLANEENABLE,D3DRS_SRGBWRITEENABLE})
        if(FAILED(d->SetRenderState(key,FALSE))) return false;
    return SUCCEEDED(d->SetRenderState(D3DRS_CULLMODE,D3DCULL_NONE)) &&
           SUCCEEDED(d->SetRenderState(D3DRS_FILLMODE,D3DFILL_SOLID)) &&
           SUCCEEDED(d->SetRenderState(D3DRS_COLORWRITEENABLE,15)) &&
           SUCCEEDED(d->SetSamplerState(0,D3DSAMP_SRGBTEXTURE,FALSE)) &&
           SUCCEEDED(d->SetSamplerState(0,D3DSAMP_MINFILTER,D3DTEXF_POINT)) &&
           SUCCEEDED(d->SetSamplerState(0,D3DSAMP_MAGFILTER,D3DTEXF_POINT)) &&
           SUCCEEDED(d->SetSamplerState(0,D3DSAMP_MIPFILTER,D3DTEXF_NONE)) &&
           SUCCEEDED(d->DrawPrimitiveUP(D3DPT_TRIANGLESTRIP,2,quad,sizeof(Vertex)));
}
// Retain visible FP16 lighting across the normal colour resolves. Each new
// batch gets a disjoint alpha interval, so old pixels never overwrite a later
// legacy draw. Bound the marker to keep adequate half-float precision.
constexpr unsigned maxBatches = 64;
bool Retain() { return GetConfig().hdrBloom > 0 && !p.bloomFailed && p.batches < maxBatches; }

bool Bloom(IDirect3DDevice9* d) {
    const UINT w = (p.width+3)/4, h = (p.height+3)/4;
    ComPtr<IDirect3DSurface9> back;
    if(FAILED(d->GetBackBuffer(0,0,D3DBACKBUFFER_TYPE_MONO,&back))) return false;
    if(!p.combine) {
        D3DSURFACE_DESC desc{};
        if(FAILED(back->GetDesc(&desc)) || !p.visible.Create(d,p.width,p.height,desc.Format) ||
           !p.bright.Create(d,w,h,D3DFMT_A16B16G16R16F) || !p.scratch.Create(d,w,h,D3DFMT_A16B16G16R16F) ||
           FAILED(d->CreatePixelShader(reinterpret_cast<const DWORD*>(sceneBloomExtract),&p.extract)) ||
           FAILED(d->CreatePixelShader(reinterpret_cast<const DWORD*>(sceneBloomBlur),&p.blur)) ||
           FAILED(d->CreatePixelShader(reinterpret_cast<const DWORD*>(sceneBloomCombine),&p.combine))) return false;
    }
    if(FAILED(d->StretchRect(back.Get(),nullptr,p.visible.surface.Get(),nullptr,D3DTEXF_NONE))) return false;
    scene_pass::Saved saved;
    if(!saved.Capture(d,p.state)) return false;
    bool ok = false;
    if(SUCCEEDED(d->BeginScene())) {
        using scene_pass::Draw;
        ok = scene_pass::Setup(d) &&
            Draw(d,p.bright.surface.Get(),p.extract.Get(),p.texture.Get(),p.visible.texture.Get(),1.f/p.width,1.f/p.height,0,D3DTEXF_POINT) &&
            Draw(d,p.scratch.surface.Get(),p.blur.Get(),p.bright.texture.Get(),nullptr,1.35f/w,0) &&
            Draw(d,p.bright.surface.Get(),p.blur.Get(),p.scratch.texture.Get(),nullptr,0,1.35f/h) &&
            Draw(d,back.Get(),p.combine.Get(),p.bright.texture.Get(),p.visible.texture.Get(),0,0,GetConfig().hdrBloom);
        if(FAILED(d->EndScene())) ok = false;
    }
    if(!saved.Restore(d,p.state.Get())) {
        Disable("bloom state restore failed");
        return false;
    }
    if(ok && (!p.bloomLogged || FrameTracing())) {
        Log("scene HDR: bloom %.2f from FP16 %ux%u, %u batches",GetConfig().hdrBloom,w,h,p.batches);
        p.bloomLogged = true;
    }
    return ok;
}
} // namespace

float Marker() noexcept { return Retain() ? 1.f+2.f*p.batches : 1.f; }

bool IsLayer(IDirect3DSurface9* target) noexcept {
    return pending && target == p.surface.Get();
}

bool Start(IDirect3DDevice9* d) noexcept {
    if(p.failed) return false;
    DWORD mask{}, srgb{}, scissor{}, fog{};
    if(FAILED(d->GetRenderState(D3DRS_COLORWRITEENABLE,&mask)) || mask != 15 ||
       FAILED(d->GetRenderState(D3DRS_SRGBWRITEENABLE,&srgb)) || srgb ||
       FAILED(d->GetRenderState(D3DRS_SCISSORTESTENABLE,&scissor)) || scissor ||
       FAILED(d->GetRenderState(D3DRS_FOGENABLE,&fog))) return false;
    if(!pending) {
        D3DSURFACE_DESC desc{};
        RECT rect{};
        ComPtr<IDirect3DSurface9> other, back;
        if(FAILED(d->GetRenderTarget(0,&back)) || !back || FAILED(back->GetDesc(&desc)) ||
           FAILED(d->GetScissorRect(&rect)) ||
           SUCCEEDED(d->GetRenderTarget(1,&other))) return false;
        if(desc.MultiSampleType != D3DMULTISAMPLE_NONE) {
            Disable("requires desktop MSAA off");
            return false;
        }
        if((!p.surface && !Create(d,desc)) || desc.Width != p.width || desc.Height != p.height ||
           FAILED(d->SetRenderTarget(0,p.surface.Get()))) {
            Disable("FP16 target unavailable");
            return false;
        }
        // WorldTarget required the full viewport. Restore the game's scissor even
        // when disabled because SetRenderTarget resets it. Keep depth and stencil.
        if(FAILED(d->SetScissorRect(&rect)) ||
           ((!p.batches || !Retain()) && FAILED(d->Clear(0,nullptr,D3DCLEAR_TARGET,0,1,0)))) {
            d->SetRenderTarget(0,back.Get());
            d->SetScissorRect(&rect);
            Disable("layer clear failed");
            return false;
        }
        p.back = std::move(back);
        pending = d;
    }
    if(fog) {
        if(FAILED(d->GetRenderState(D3DRS_FOGCOLOR,&p.fogColour))) return false;
        auto linear = [](DWORD x) { x &= 255; return (x*x+127)/255; };
        const auto c = p.fogColour;
        if(FAILED(d->SetRenderState(D3DRS_FOGCOLOR,D3DCOLOR_ARGB(c>>24,linear(c>>16),linear(c>>8),linear(c))))) return false;
        p.fog = true;
    }
    ++p.draws;
    return true;
}

void AfterDraw(IDirect3DDevice9* d) noexcept {
    if(p.fog && FAILED(d->SetRenderState(D3DRS_FOGCOLOR,p.fogColour))) Disable("fog restore failed");
    p.fog = false;
}

void Flush(IDirect3DDevice9* d) noexcept {
    if(d != pending || !d) return;
    pending = nullptr;
    auto* previous = lighting::activeDevice;
    lighting::activeDevice = nullptr; // the resolve is never part of the game's scene
    D3DVIEWPORT9 viewport{};
    RECT scissor{};
    const bool captured = SUCCEEDED(d->GetViewport(&viewport)) && SUCCEEDED(d->GetScissorRect(&scissor)) &&
                          SUCCEEDED(p.state->Capture());
    const bool restored = SUCCEEDED(d->SetRenderTarget(0,p.back.Get()));
#ifdef RF1VR_LIGHTING_TESTS
    if(FrameTracing()) Inspect(d);
#endif
    bool ok = captured && restored && Composite(d);
    if(captured) {
        if(FAILED(p.state->Apply())) ok = false;
        if(FAILED(d->SetViewport(&viewport))) ok = false;
        if(FAILED(d->SetScissorRect(&scissor))) ok = false;
    }
    p.back.Reset();
    lighting::activeDevice = previous;
    if(!ok) Disable("resolve or state restore failed");
    ++p.batches;
}

void End(IDirect3DDevice9* device) noexcept {
    if(!p.failed && p.batches && Retain() && !Bloom(device)) {
        p.bloomFailed = true;
        Log("scene HDR: bloom unavailable, retaining normal resolve until Reset");
    }
    if(!p.failed && (++p.frames == 1 || p.frames % 600 == 0 || FrameTracing()))
        Log("scene HDR: frame %u linear draws %u resolves %u",p.frames,p.draws,p.batches);
    p.draws = p.batches = 0;
}

void OnReset() noexcept {
    pending = nullptr;
    p = {};
}

} // namespace rf1vr::hdr
