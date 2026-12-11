#pragma once
#include <d3d9.h>
#include <cstdint>

namespace rf1vr::emissive {
// The same light can have several top-level sizes depending on texture detail.
// Identify its complete 32-wide DXT5 mip on upload, before the CPU copy goes
// away. The tag belongs to the destination texture and dies with it.
enum class Light : DWORD { None, Bulb, Signal, Vehicle };
inline constexpr GUID tag{0x2398da98,0xf271,0x4a05,{0xb5,0xab,0x4a,0xb2,0x35,0xdc,0xb0,0x87}};

inline Light Identify(const D3DLOCKED_RECT& data, UINT height) noexcept {
    if(!data.pBits || data.Pitch < 128 || (height!=32 && height!=64)) return Light::None;
    uint64_t hash = 14695981039346656037ull;
    for(UINT y=0; y<height/4; ++y) {
        const auto* row = static_cast<const BYTE*>(data.pBits)+y*data.Pitch;
        for(UINT x=0; x<128; ++x) hash = (hash ^ row[x])*1099511628211ull;
    }
    // Only illuminated variants. Exclude the corresponding 00 textures,
    // gauges, brake discs and the projected headlight beam.
    switch(hash) {
    case 0xd3ce70e55f36dca7ull: // BULBGLO
    case 0x32bdf1dc7876023aull: // BULBGLO_LONG
    case 0x95d73fb779209955ull: // BULBGLOWLONG
        return Light::Bulb;
    case 0x62c5c3c10d86cae0ull: case 0x7816bedcab18abb6ull: // RDGLOW01
    case 0x546d1eff34fbb3eaull: case 0x7fe7b41c9604e360ull: // YLOGLOW01
    case 0x8fd875fe90889271ull: case 0x45cfac37ba7b60b3ull: // GRNGLOW01
        return Light::Signal;
    case 0x31fbf97b2d587371ull: case 0x5f3671d5c5d7e071ull: // Howston headlights
    case 0x1d87a66672741933ull: case 0x4895f40381d10f46ull: // Howston rear lights
    case 0x0d071391b88043b3ull: // Rhez headlights
    case 0x238362a3dd295bdfull: case 0xbc8ffc078238b537ull: // Rhez rear lights
        return Light::Vehicle;
    default: return Light::None;
    }
}

inline void Uploaded(IDirect3DBaseTexture9* src, IDirect3DBaseTexture9* dst) noexcept {
    if(!src || !dst || src->GetType()!=D3DRTYPE_TEXTURE || dst->GetType()!=D3DRTYPE_TEXTURE) return;
    auto* texture = static_cast<IDirect3DTexture9*>(src);
    D3DSURFACE_DESC desc{};
    if(FAILED(texture->GetLevelDesc(0,&desc)) || desc.Format!=D3DFMT_DXT5 ||
       (desc.Height!=desc.Width && desc.Height!=2*desc.Width)) return;
    dst->FreePrivateData(tag);
    UINT level = 0;
    while(desc.Width>32) {
        if(++level>=texture->GetLevelCount() || FAILED(texture->GetLevelDesc(level,&desc))) return;
    }
    D3DLOCKED_RECT data{};
    if(desc.Width!=32 || FAILED(texture->LockRect(level,&data,nullptr,D3DLOCK_READONLY))) return;
    const Light light = Identify(data,desc.Height);
    if(SUCCEEDED(texture->UnlockRect(level)) && light!=Light::None)
        dst->SetPrivateData(tag,&light,sizeof light,0);
}

inline Light Bound(IDirect3DDevice9* d) noexcept {
    DWORD v{};
    auto state = [&](D3DRENDERSTATETYPE key, DWORD expected) {
        return SUCCEEDED(d->GetRenderState(key,&v)) && v==expected;
    };
    if(!state(D3DRS_ALPHABLENDENABLE,TRUE) || !state(D3DRS_SRCBLEND,D3DBLEND_SRCALPHA) ||
       !state(D3DRS_DESTBLEND,D3DBLEND_INVSRCALPHA) || !state(D3DRS_BLENDOP,D3DBLENDOP_ADD) ||
       !state(D3DRS_ZENABLE,D3DZB_TRUE) || !state(D3DRS_ZWRITEENABLE,FALSE) ||
       !state(D3DRS_ALPHATESTENABLE,FALSE) || !state(D3DRS_COLORWRITEENABLE,15)) return Light::None;
    IDirect3DBaseTexture9* texture{};
    if(FAILED(d->GetTexture(0,&texture)) || !texture) return Light::None;
    Light light{};
    DWORD size = sizeof light;
    const HRESULT hr = texture->GetPrivateData(tag,&light,&size);
    texture->Release();
    return SUCCEEDED(hr) && size==sizeof light && light<=Light::Vehicle ? light : Light::None;
}
} // namespace rf1vr::emissive
