#pragma once
#include "scene_lighting.h"
#include <wrl/client.h>
#include <cstring>
#include <initializer_list>

// Small private D3D9 passes for the lighting renderer. The caller owns scene
// boundaries. Capture once around the entire chain, including both targets.
namespace rf1vr::scene_pass {
using Microsoft::WRL::ComPtr;
struct Target {
    ComPtr<IDirect3DTexture9> texture;
    ComPtr<IDirect3DSurface9> surface;
    bool Create(IDirect3DDevice9* d, UINT w, UINT h, D3DFORMAT fmt) {
        return SUCCEEDED(d->CreateTexture(w,h,1,D3DUSAGE_RENDERTARGET,fmt,D3DPOOL_DEFAULT,&texture,nullptr)) &&
               SUCCEEDED(texture->GetSurfaceLevel(0,&surface));
    }
};

struct Saved {
    ComPtr<IDirect3DSurface9> target, depth;
    IDirect3DDevice9* previous{};
    D3DVIEWPORT9 viewport{};
    RECT rect{};
    bool Capture(IDirect3DDevice9* d, ComPtr<IDirect3DStateBlock9>& state) {
        const auto hr = d->GetDepthStencilSurface(&depth);
        if((FAILED(hr) && hr != D3DERR_NOTFOUND) || FAILED(d->GetRenderTarget(0,&target)) ||
           FAILED(d->GetViewport(&viewport)) || FAILED(d->GetScissorRect(&rect)) ||
           FAILED(state ? state->Capture() : d->CreateStateBlock(D3DSBT_ALL,&state))) return false;
        previous = lighting::activeDevice;
        lighting::activeDevice = nullptr;
        return true;
    }
    bool Restore(IDirect3DDevice9* d, IDirect3DStateBlock9* state) {
        bool ok = SUCCEEDED(d->SetRenderTarget(0,target.Get()));
        if(FAILED(d->SetDepthStencilSurface(depth.Get()))) ok = false;
        if(FAILED(state->Apply())) ok = false;
        // The D3D9 eye viewport hook scales game coordinates. A restored viewport
        // from the state block is already in target coordinates.
        D3DVIEWPORT9 current{};
        if(FAILED(d->GetViewport(&current)) || memcmp(&current,&viewport,sizeof current)) {
            if(FAILED(d->SetViewport(&viewport))) ok = false;
        }
        if(FAILED(d->SetScissorRect(&rect))) ok = false;
        lighting::activeDevice = previous;
        return ok;
    }
};

inline bool Setup(IDirect3DDevice9* d) {
    if(FAILED(d->SetDepthStencilSurface(nullptr)) || FAILED(d->SetVertexShader(nullptr)) ||
       FAILED(d->SetFVF(D3DFVF_XYZRHW | D3DFVF_TEX1))) return false;
    for(auto key : {D3DRS_ZENABLE,D3DRS_ZWRITEENABLE,D3DRS_STENCILENABLE,D3DRS_ALPHABLENDENABLE,D3DRS_ALPHATESTENABLE,
                    D3DRS_FOGENABLE,D3DRS_SCISSORTESTENABLE,D3DRS_CLIPPLANEENABLE,D3DRS_SRGBWRITEENABLE})
        if(FAILED(d->SetRenderState(key,FALSE))) return false;
    for(unsigned i : {0u,1u}) {
        if(FAILED(d->SetSamplerState(i,D3DSAMP_SRGBTEXTURE,FALSE)) ||
           FAILED(d->SetSamplerState(i,D3DSAMP_ADDRESSU,D3DTADDRESS_CLAMP)) ||
           FAILED(d->SetSamplerState(i,D3DSAMP_ADDRESSV,D3DTADDRESS_CLAMP)) ||
           FAILED(d->SetSamplerState(i,D3DSAMP_MIPFILTER,D3DTEXF_NONE)) ||
           FAILED(d->SetSamplerState(i,D3DSAMP_MINFILTER,D3DTEXF_POINT)) ||
           FAILED(d->SetSamplerState(i,D3DSAMP_MAGFILTER,D3DTEXF_POINT))) return false;
    }
    return SUCCEEDED(d->SetRenderState(D3DRS_CULLMODE,D3DCULL_NONE)) &&
           SUCCEEDED(d->SetRenderState(D3DRS_FILLMODE,D3DFILL_SOLID)) &&
           SUCCEEDED(d->SetRenderState(D3DRS_COLORWRITEENABLE,15));
}

inline bool Draw(IDirect3DDevice9* d, IDirect3DSurface9* out, IDirect3DPixelShader9* shader,
                 IDirect3DTexture9* source, IDirect3DTexture9* other, float dx, float dy, float gain = 0,
                 D3DTEXTUREFILTERTYPE filter = D3DTEXF_LINEAR) {
    D3DSURFACE_DESC desc{};
    if(FAILED(out->GetDesc(&desc))) return false;
    struct Vertex { float x,y,z,w,u,v; };
    const float w = desc.Width-.5f, h = desc.Height-.5f;
    const Vertex quad[] = {{-.5f,-.5f,0,1,0,0},{w,-.5f,0,1,1,0},{-.5f,h,0,1,0,1},{w,h,0,1,1,1}};
    const float params[] = {dx,dy,gain,0};
    return SUCCEEDED(d->SetTexture(0,nullptr)) && SUCCEEDED(d->SetTexture(1,nullptr)) &&
           SUCCEEDED(d->SetRenderTarget(0,out)) && SUCCEEDED(d->SetPixelShader(shader)) &&
           SUCCEEDED(d->SetTexture(0,source)) && SUCCEEDED(d->SetTexture(1,other)) &&
           SUCCEEDED(d->SetSamplerState(0,D3DSAMP_MINFILTER,filter)) &&
           SUCCEEDED(d->SetSamplerState(0,D3DSAMP_MAGFILTER,filter)) &&
           SUCCEEDED(d->SetPixelShaderConstantF(0,params,1)) &&
           SUCCEEDED(d->DrawPrimitiveUP(D3DPT_TRIANGLESTRIP,2,quad,sizeof(Vertex)));
}
} // namespace rf1vr::scene_pass
