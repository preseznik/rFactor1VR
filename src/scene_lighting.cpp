#include "scene_lighting.h"
#include "cloud_atlas.h"
#include "emissive.h"
#include "filters.h"
#include "scene_pass.h"
#include "scene_Shadow.h"
#include "scene_Hemisphere.h"
#include "stereo.h"
#include <bcrypt.h>
#include <wrl/client.h>
#include <cstdio>
#include <cstring>
#include <cmath>
#include <iterator>
#include <span>
#include "lighting_programs.h"

using Microsoft::WRL::ComPtr;

namespace rf1vr::lighting {
namespace {

// Each variant is a full GetFunction SHA-256 on both supported builds. The size
// check only limits hashing. Cached interfaces are held until eviction or Reset.
enum class Kind { Other, Caster, Receiver, Unlit, FixedCoat, Diffuse, Specular, Layered, Bump,
                  Coat, CoatMap, Reflect, BumpCoat, BumpReflect, AddCoat, SpecMapCoat };
constexpr unsigned materialCount = unsigned(Kind::SpecMapCoat) - unsigned(Kind::Diffuse) + 1;
static_assert(std::size(kEnhanced) == materialCount && std::size(kLinear) == materialCount);
constexpr unsigned firstCoat = unsigned(Kind::Coat) - unsigned(Kind::Diffuse);
static_assert(std::size(kReflectSky) == materialCount-firstCoat && std::size(kLinearSky) == std::size(kReflectSky));
struct Signature { UINT bytes; Kind kind; const char* digest; };
constexpr Signature pixels[] = {
    {32, Kind::Unlit, "3b9ec4e357dc46e371938759e09b122ae61d9e4002a162d58de106e7ae7e331d"},
    {832, Kind::Coat, "deec531d82dc034fd9333eebdb95c3fed78fca12bca6f82c573f1b6e462ecbf7"},
    {928, Kind::CoatMap, "3befdd37f6857a452d934730d56249aa583b890360f0fa992e490299ae3353b9"},
    {640, Kind::Reflect, "b36cda36c8d70cb64c65b27bf589fdc42ceaa8044f69b99c0440643c9ef2016a"},
    {1088, Kind::BumpCoat, "84877544fb08e0cb8cc827fd92703c10787d69f87c1405a97c7ae1a8e827aae1"},
    {812, Kind::BumpReflect, "e8953fcc45636ce60b0ef4630843e11d4d31e5cde0c2514bc6b5336a13281fe5"},
    {788, Kind::AddCoat, "90e0939699f72504131fd9bf1297b65424ea01adc655fd075d8b3f3cd9a5e3a1"},
    {928, Kind::SpecMapCoat, "a23dd41e0fd65756cc5b396cad94d815ace8579a44eb29e64d2687c42af78aef"},
    {712, Kind::Specular, "58285e4a5d0fd0c22a23da3cb0d93cc273bcfddc71613e2a3442ec8a66c1ba4c"},
    {876, Kind::Layered, "297f0e941961e24d143a6af07d71375b5688622053f69e9c658e5367a0d33800"},
    {856, Kind::Bump, "488f83c1ac01aa2b9055927a0cb9ee65b28bf3983ccd2d15283c9d66587acd5f"},
    {468, Kind::Diffuse, "76605f81445375acdc7b43b0ffc84b32e99ee11754dc7b844ec5af79506a2155"},
    {44, Kind::Caster, "ee1a0faf94732ee8bc7fe72872ab117cb9d20b89664fd289fd9bc478398bd183"},
    {104, Kind::Receiver, "263f526b4d23847b76f89a4c59f8e1d62ea419c041dc83bd908ca1d34908767e"},
};
constexpr Signature vertices[] = {
    {892, Kind::FixedCoat, "7193e6ab4a726ef66dc6c2ce126d71e9e885181cc557cf499fdef3e8fa91d909"},
    {2452, Kind::FixedCoat, "005cf20cfebb4ab6e3cb5191c6d1f4d5453605d5fb33b18f6c143976897b4497"},
    {548, Kind::Unlit, "b32d6df61ccc959ce1a03562e3f9fd7dce1be88f2c1a414fee09d2f098c3d6ae"},
    {1124, Kind::Coat, "4c4e366f4eacf5e1b37a4db294d34da4121b84d07a2e14cf49224c697b5e1e7e"},
    {1148, Kind::CoatMap, "b2dc5e70121f4baacd5d2864c72ecff44c65959c40654b2489f3b4f6de0324ac"},
    {1108, Kind::Reflect, "ee7423f7b9e85ff2f62a2175c46276c137d16fc0ade98a428555f017746dfd36"},
    {1512, Kind::BumpCoat, "3ba4b9fba753143aab815565edd214c7d790e949255d92cb83efe66b9da466e8"},
    {1484, Kind::BumpReflect, "52483990a5c584c6675ac9952bca3e62c3685e016e4083f289fe056e24f0047f"},
    {1148, Kind::Specular, "277c3905699379849691bdb196d9331579033c4d09728f25dc3c69263f133e92"},
    {1196, Kind::Layered, "c5fd62c4603b030d4f41f6c21c633695565cc982c913a1105a33ead1325672fb"},
    {1424, Kind::Bump, "6e954bc011332ee23ac249016c8f827e7e6f18915a404bbe62e1e8149cbaaa55"},
    {1096, Kind::Diffuse, "f493575853651236ad289f15fb44fd5d0daa242d5063ca94ac6f2ed3687203c2"},
    {248, Kind::Caster, "6ef9a7021c2ee42a5363cbbd55c6ca12b6ebc269722a61c96c3ff3ee2522080d"},
    {904, Kind::Receiver, "5b94f74bebfea56c9a76cebf67015017bbb6aa60439ef96d1d368f912bb8b608"},
};

template<class T>
Kind Identify(T* shader, std::span<const Signature> table) {
    UINT size{};
    if(FAILED(shader->GetFunction(nullptr, &size))) return Kind::Other;
    for(const auto& item : table) {
        if(item.bytes != size) continue;
        BYTE code[2452], digest[32];
        if(size > sizeof code || FAILED(shader->GetFunction(code, &size)) || size != item.bytes ||
           BCryptHash(BCRYPT_SHA256_ALG_HANDLE, nullptr, 0, code, size, digest, sizeof digest) < 0)
            return Kind::Other;
        char hex[65];
        for(unsigned i = 0; i < 32; ++i) sprintf_s(hex + 2*i, 3, "%02x", digest[i]);
        if(!strcmp(hex, item.digest)) {
            static unsigned logged{};
            const unsigned bit = 1u << unsigned(item.kind);
            if(!(logged & bit)) Log("lighting: verified %u bytes SHA256 %s", size, hex);
            logged |= bit;
            return item.kind;
        }
    }
    return Kind::Other;
}

template<class T>
struct ShaderCache {
    struct Entry { ComPtr<T> shader; Kind kind; };
    Entry entries[48]{};
    unsigned next{}, last{};
    Kind Lookup(T* shader, std::span<const Signature> table) {
        if(!shader) return Kind::Other;
        if(entries[last].shader.Get() != shader) {
            for(unsigned i = 0; i < std::size(entries); ++i) {
                if(entries[i].shader.Get() == shader) { last = i; return entries[i].kind; }
            }
            last = next++ % std::size(entries);
            entries[last].shader = shader;
            entries[last].kind = Identify(shader, table);
        }
        return entries[last].kind;
    }
};

// Retain the stock map only for this scene (both eyes if shared). The private
// texture can be reused, but its contents never carry over to another frame.
struct Shadow {
    ComPtr<IDirect3DTexture9> stock, large;
    scene_pass::Target soft;
    ComPtr<IDirect3DSurface9> original, surface;
    UINT size{};
    unsigned draws{};
    bool valid{}, sampled{}, unavailable{}, filtered{};
    void ReleaseSource() {
        stock.Reset();
        original.Reset();
        draws = 0;
        valid = sampled = filtered = false;
    }
};
struct Counts { unsigned glow[3]{}, candidates{}, lit{}, road{}, reflected{}, live{}, maps{}, casters{}, receivers{}, skipped{}; };
struct Hemisphere {
    scene_pass::Target map;
    ComPtr<IDirect3DPixelShader9> shader;
    ComPtr<IDirect3DBaseTexture9> previous;
    DWORD sampler[4]{};
    ComPtr<IDirect3DTexture9> atlas;
    float params[20]{};
    unsigned frame{}, updates{};
    bool bound{}, failed{}, valid{};
};
struct SurfaceData {
    ComPtr<IDirect3DSurface9> target;
    unsigned frame{}, roads{}, coats{};
    bool failed{}, bound{};
};
struct State {
    IDirect3DDevice9* owner{};
    ShaderCache<IDirect3DPixelShader9> ps;
    ShaderCache<IDirect3DVertexShader9> vs;
    ComPtr<IDirect3DPixelShader9> programs[9][materialCount], glow[2], fixedCoat, saved;
    float savedStrength[12]{};
    bool failed{}, noLight[9][materialCount]{}, internal{};
    Hemisphere sky;
    SurfaceData surfaces[2];
    unsigned frames{};
    int eye{};
    Counts count;
    unsigned unlit[2]{};
    Shadow maps[8]; // 8 MiB of private maps at most, plus up to 8 MiB when softened
    ComPtr<IDirect3DPixelShader9> soften;
    ComPtr<IDirect3DStateBlock9> shadowState;
    bool filterFailed{};
    Shadow* caster{};
    Shadow* receiver{};
    const BYTE* mainView{};
    UINT pendingSize{};
    D3DVIEWPORT9 viewport{};
    RECT scissor{};
    float offset[4]{};
};
State s;
bool ready{};
IDirect3DDevice9* recording{};

void Disable(const char* why) {
    Log("lighting: disabled until Reset (%s)", why);
    s.failed = true;
    activeDevice = nullptr;
}

// Generate on the first eligible draw, when the actual camera is available.
// Both eyes use the same map. Skip sub-texel changes when parked or paused.
bool UploadClouds(IDirect3DDevice9* d, Hemisphere& sky) {
    const BYTE* p = cloud::Pixels();
    ComPtr<IDirect3DTexture9> staging;
    auto create = [&](D3DPOOL pool, IDirect3DTexture9** out) {
        return SUCCEEDED(d->CreateTexture(cloud::Size,cloud::Size,cloud::Levels,0,D3DFMT_A8R8G8B8,pool,out,nullptr));
    };
    if(!p || !create(D3DPOOL_SYSTEMMEM,&staging)) return false;
    for(unsigned i=0,n=cloud::Size;i<cloud::Levels;++i,n/=2) {
        D3DLOCKED_RECT r{};
        if(FAILED(staging->LockRect(i,&r,nullptr,0))) return false;
        for(unsigned y=0;y<n;++y,p+=4*n) memcpy(static_cast<BYTE*>(r.pBits)+r.Pitch*y,p,n*4);
        if(FAILED(staging->UnlockRect(i))) return false;
    }
    return create(D3DPOOL_DEFAULT,&sky.atlas) && SUCCEEDED(d->UpdateTexture(staging.Get(),sky.atlas.Get()));
}

bool UpdateHemisphere(IDirect3DDevice9* d) {
    auto& h = s.sky;
    if(h.failed) return false;
    if(h.frame == s.frames) return h.valid;
    h.frame = s.frames;
    h.valid = false;
    const auto a = filters::Sky();
    const auto& cfg = Effects();
    if(!(a.x || a.y || a.z)) return false;
    if(!h.updates) {
        if(!UploadClouds(d,h)) h.atlas.Reset();
        Log("cloud reflections: %s",h.atlas ? "1024 RGBA atlas" : "procedural fallback");
    }
    const auto clouds = cloud::Settings(h.atlas != nullptr);
    float params[20] = {a.x,a.y,a.z,cfg.layeredSky ? 1.f : 0.f,
        a.windX,a.windZ,a.clouds,cfg.scattering,0.f,0.f,0.f,a.obscured};
    memcpy(params+12,&clouds,sizeof clouds);
    if((cfg.layeredSky || cfg.cloudShadows) && !stereo::WorldOrigin(params+8)) return false;
    bool update = !h.updates;
    for(unsigned i=0; i<std::size(params); ++i)
        if(std::abs(params[i]-h.params[i]) > (i>=8 && i<11 ? 1.f : .0015f)) update = true;
    if(update) {
        scene_pass::Saved saved;
        bool ok = (h.shader || SUCCEEDED(d->CreatePixelShader(reinterpret_cast<const DWORD*>(sceneHemisphere),&h.shader))) &&
            (h.map.surface || h.map.Create(d,256,256,D3DFMT_A8R8G8B8)) && saved.Capture(d,s.shadowState);
        if(ok) {
            ok = scene_pass::Setup(d) && SUCCEEDED(d->SetPixelShaderConstantF(1,params,5)) &&
                SUCCEEDED(d->SetTexture(2,h.atlas.Get())) &&
                SUCCEEDED(d->SetSamplerState(2,D3DSAMP_ADDRESSU,D3DTADDRESS_WRAP)) &&
                SUCCEEDED(d->SetSamplerState(2,D3DSAMP_ADDRESSV,D3DTADDRESS_WRAP)) &&
                SUCCEEDED(d->SetSamplerState(2,D3DSAMP_MAXMIPLEVEL,0)) &&
                SUCCEEDED(d->SetSamplerState(2,D3DSAMP_SRGBTEXTURE,FALSE)) &&
                SUCCEEDED(d->SetSamplerState(2,D3DSAMP_MINFILTER,D3DTEXF_LINEAR)) &&
                SUCCEEDED(d->SetSamplerState(2,D3DSAMP_MAGFILTER,D3DTEXF_LINEAR)) &&
                SUCCEEDED(d->SetSamplerState(2,D3DSAMP_MIPFILTER,D3DTEXF_LINEAR)) &&
                scene_pass::Draw(d,h.map.surface.Get(),h.shader.Get(),nullptr,nullptr,0,0);
            if(!saved.Restore(d,s.shadowState.Get())) {
                Disable("restore reflection pass");
                return false;
            }
        }
        if(!ok) {
            h.failed = true;
            Log("materials: sky reflection unavailable, keeping game environment until Reset");
            return false;
        }
        memcpy(h.params,params,sizeof params);
        ++h.updates;
    }
    h.valid = true;
    return true;
}

constexpr D3DSAMPLERSTATETYPE skyKeys[] = {D3DSAMP_MINFILTER,D3DSAMP_MAGFILTER,D3DSAMP_MIPFILTER,D3DSAMP_SRGBTEXTURE};
void RestoreSky(IDirect3DDevice9* d) {
    auto& h = s.sky;
    if(!h.bound) return;
    bool ok = SUCCEEDED(d->SetTexture(4,h.previous.Get()));
    for(unsigned i=0; i<std::size(skyKeys); ++i)
        if(FAILED(d->SetSamplerState(4,skyKeys[i],h.sampler[i]))) ok = false;
    h.previous.Reset();
    h.bound = false;
    if(!ok) Disable("restore reflection sampler");
}
bool BindSky(IDirect3DDevice9* d) {
    auto& h = s.sky;
    constexpr DWORD values[] = {D3DTEXF_LINEAR,D3DTEXF_LINEAR,D3DTEXF_NONE,FALSE};
    for(unsigned i=0; i<std::size(skyKeys); ++i)
        if(FAILED(d->GetSamplerState(4,skyKeys[i],&h.sampler[i]))) return false;
    if(FAILED(d->GetTexture(4,&h.previous))) return false;
    h.bound = true;
    bool ok = SUCCEEDED(d->SetTexture(4,h.map.texture.Get()));
    for(unsigned i=0; i<std::size(skyKeys); ++i)
        if(FAILED(d->SetSamplerState(4,skyKeys[i],values[i]))) ok = false;
    if(!ok) RestoreSky(d);
    return ok;
}

// The second colour target is private. Attach it only to verified opaque draws
// with a vacant slot, then detach before the next game draw or HDR resolve.
bool MaskReady(IDirect3DDevice9* d) {
    auto& m = s.surfaces[s.eye == 1];
    if(m.failed) return false;
    ComPtr<IDirect3DSurface9> other;
    DWORD write{};
    if(d->GetRenderTarget(1,&other) != D3DERR_NOTFOUND || FAILED(d->GetRenderState(D3DRS_COLORWRITEENABLE1,&write)) ||
       write != 15) return false;
    if(m.frame == s.frames) return true;
    if(!m.target) {
#ifdef RF1VR_LIGHTING_TESTS
        wchar_t test[16]{};
        GetEnvironmentVariableW(L"RF1VR_LIGHTING_TEST",test,16);
        if(!wcscmp(test,L"nomask")) {
            Log("surfaces: testing unavailable mask");
            m.failed = true;
            return false;
        }
#endif
        ComPtr<IDirect3DSurface9> depth;
        D3DSURFACE_DESC z{};
        if(FAILED(d->GetDepthStencilSurface(&depth)) || !depth || FAILED(depth->GetDesc(&z)) ||
           FAILED(d->CreateRenderTarget(z.Width,z.Height,D3DFMT_A8R8G8B8,z.MultiSampleType,z.MultiSampleQuality,
                                        FALSE,&m.target,nullptr))) {
            Log("surfaces: mask allocation unavailable for eye %d",s.eye);
            m.failed = true;
            return false;
        }
        Log("surfaces: eye %d mask %ux%u ms %u",s.eye,z.Width,z.Height,z.MultiSampleType);
    }
    if(FAILED(d->ColorFill(m.target.Get(),nullptr,0))) {
        Log("surfaces: mask clear unavailable for eye %d",s.eye);
        m.failed = true;
        return false;
    }
    m.frame = s.frames;
    m.roads = m.coats = 0;
    return true;
}
bool SetMask(IDirect3DDevice9* d, bool bind) {
    auto& m = s.surfaces[s.eye == 1];
    if(m.bound == bind) return true;
    bindingMask = true;
    const HRESULT hr = d->SetRenderTarget(1,bind ? m.target.Get() : nullptr);
    bindingMask = false;
    if(FAILED(hr)) {
        m.failed = true;
        if(!bind) Disable("restore secondary target");
        else Log("surfaces: mask binding unavailable, error %08lx",hr);
        return false;
    }
    m.bound = bind;
    return true;
}

IDirect3DPixelShader9* Replacement(IDirect3DDevice9* device, Kind kind, bool linear, bool live, bool masked) {
    const unsigned index = unsigned(kind) - unsigned(Kind::Diffuse);
    const unsigned variant = Effects().materials ? 4*masked + 2*live + linear : 8;
    auto& shader = s.programs[variant][index];
    auto& failed = s.noLight[variant][index];
    if(shader || failed) return shader.Get();
    const BYTE* code = linear ? kLinear[index] : Effects().materials ? kEnhanced[index] : kSoftLight[index];
    if(live) code = (linear ? kLinearSky : kReflectSky)[index-firstCoat];
    if(masked) code = live ? (linear ? kMaskedLinearSky : kMaskedSky)[index-firstCoat]
                          : (linear ? kMaskedLinear : kMasked)[index-2];
#ifdef RF1VR_LIGHTING_TESTS
    wchar_t test[16]{};
    GetEnvironmentVariableW(L"RF1VR_LIGHTING_TEST", test, 16);
    if(!linear && !wcscmp(test, L"mark")) code = kMark[index];
    if(!linear && !wcscmp(test, L"identity")) code = kIdentity[index];
    if(!wcscmp(test, L"fail")) code = nullptr;
#endif
    if(!code || FAILED(device->CreatePixelShader(reinterpret_cast<const DWORD*>(code), &shader))) {
        Log("lighting: shader %u unavailable, retaining stock lighting", index);
        failed = true;
        return nullptr;
    }
    Log("lighting: material %u ready, linear %d", index, linear);
    return shader.Get();
}

bool SupportedLayout(const D3DVERTEXELEMENT9* elements, UINT n, Kind kind) {
    static constexpr D3DVERTEXELEMENT9 layout[] = {
        {0, 0, D3DDECLTYPE_FLOAT3, 0, D3DDECLUSAGE_POSITION, 0},
        {0,12, D3DDECLTYPE_FLOAT3, 0, D3DDECLUSAGE_NORMAL, 0},
        {0,24, D3DDECLTYPE_D3DCOLOR, 0, D3DDECLUSAGE_COLOR, 0},
        {0,28, D3DDECLTYPE_D3DCOLOR, 0, D3DDECLUSAGE_COLOR, 1},
        {0,32, D3DDECLTYPE_FLOAT2, 0, D3DDECLUSAGE_TEXCOORD, 0},
        {0,40, D3DDECLTYPE_FLOAT2, 0, D3DDECLUSAGE_TEXCOORD, 1},
        {0,48, D3DDECLTYPE_FLOAT2, 0, D3DDECLUSAGE_TEXCOORD, 2},
        {0,56, D3DDECLTYPE_FLOAT2, 0, D3DDECLUSAGE_TEXCOORD, 3},
        D3DDECL_END()
    };
    if(kind != Kind::Bump && kind != Kind::BumpCoat && kind != Kind::BumpReflect) return n == std::size(layout) && !memcmp(elements, layout, sizeof layout);
    static constexpr D3DVERTEXELEMENT9 tangentSpace[] = {
        layout[0], layout[1], layout[2], layout[3],
        {0,32, D3DDECLTYPE_FLOAT3, 0, D3DDECLUSAGE_TANGENT, 0},
        {0,44, D3DDECLTYPE_FLOAT3, 0, D3DDECLUSAGE_BINORMAL, 0},
        {0,56, D3DDECLTYPE_FLOAT2, 0, D3DDECLUSAGE_TEXCOORD, 0},
        {0,64, D3DDECLTYPE_FLOAT2, 0, D3DDECLUSAGE_TEXCOORD, 1},
        {0,72, D3DDECLTYPE_FLOAT2, 0, D3DDECLUSAGE_TEXCOORD, 2},
        {0,80, D3DDECLTYPE_FLOAT2, 0, D3DDECLUSAGE_TEXCOORD, 3},
        D3DDECL_END()
    };
    return n == std::size(tangentSpace) && !memcmp(elements, tangentSpace, sizeof tangentSpace);
}

bool Opaque(IDirect3DDevice9* device, Kind kind) {
    DWORD blend{}, test{}, z{}, write{}, mask{};
    ComPtr<IDirect3DBaseTexture9> tex;
    if(FAILED(device->GetRenderState(D3DRS_ALPHABLENDENABLE, &blend)) ||
       FAILED(device->GetRenderState(D3DRS_ALPHATESTENABLE, &test)) ||
       FAILED(device->GetRenderState(D3DRS_ZENABLE, &z)) ||
       FAILED(device->GetRenderState(D3DRS_ZWRITEENABLE, &write)) ||
       FAILED(device->GetRenderState(D3DRS_COLORWRITEENABLE, &mask)) ||
       FAILED(device->GetTexture(0, &tex)) || !tex || tex->GetType() != D3DRTYPE_TEXTURE) return false;
    ComPtr<IDirect3DVertexDeclaration9> declaration;
    D3DVERTEXELEMENT9 elements[MAXD3DDECLLENGTH+1];
    UINT n = std::size(elements);
    if(FAILED(device->GetVertexDeclaration(&declaration)) || !declaration ||
       FAILED(declaration->GetDeclaration(elements, &n)) || n > std::size(elements)) return false;
    // Mirrors, gauges and glowing digits share this shader. Reject both generated
    // textures and self-lit materials even when drawn as opaque cockpit geometry.
    D3DSURFACE_DESC desc{};
    float ambient[4]{};
    if(blend || test || z != D3DZB_TRUE || !write || (mask & 7) != 7 || !SupportedLayout(elements, n, kind) ||
       FAILED(device->GetPixelShaderConstantF(0, ambient, 1)) ||
       !(ambient[0] < 1 || ambient[1] < 1 || ambient[2] < 1)) return false;
    const unsigned stages = kind == Kind::Layered || kind == Kind::BumpCoat ? 4 :
        kind == Kind::Bump || kind == Kind::BumpReflect || kind == Kind::CoatMap || kind == Kind::SpecMapCoat ? 3 :
        kind == Kind::Diffuse ? 1 : 2;
    for(unsigned i = 0; i < stages; ++i) {
        if(i && (FAILED(device->GetTexture(i, &tex)) || !tex)) return false;
        if(kind >= Kind::Coat && i + 1 == stages) {
            if(tex->GetType() != D3DRTYPE_CUBETEXTURE ||
               FAILED(static_cast<IDirect3DCubeTexture9*>(tex.Get())->GetLevelDesc(0, &desc))) return false;
        } else if(tex->GetType() != D3DRTYPE_TEXTURE ||
                  FAILED(static_cast<IDirect3DTexture9*>(tex.Get())->GetLevelDesc(0, &desc))) return false;
        if(desc.Usage & D3DUSAGE_RENDERTARGET) return false;
    }
    return true;
}

// Track vertices normally carry a translation and an identity basis. Rotating
// parts, cars and the cockpit use the same bump shader but have a local basis.
bool StaticSurface(IDirect3DDevice9* device) {
    float world[12];
    if(FAILED(device->GetVertexShaderConstantF(4, world, 3))) return false;
    for(unsigned i = 0; i < 12; ++i)
        if(world[i] != (i % 5 == 0 ? 1.f : 0.f)) return false;
    return true;
}

void RejectCaster() {
    if(!s.caster) return;
    ++s.count.skipped;
    s.caster->valid = false;
    s.caster = nullptr;
}

bool CreateMap(IDirect3DDevice9* device, Shadow& map) {
    if(map.surface) return true;
    if(map.unavailable) return false;
    const UINT side = map.size * 2;
    ComPtr<IDirect3DTexture9> texture;
    if(FAILED(device->CreateTexture(side, side, 1, D3DUSAGE_RENDERTARGET, D3DFMT_A8R8G8B8,
                                    D3DPOOL_DEFAULT, &texture, nullptr)) ||
       FAILED(texture->GetSurfaceLevel(0, &map.surface))) {
        map.unavailable = true;
        Log("lighting: %u shadow map allocation failed, keeping stock", side);
        return false;
    }
    map.large = std::move(texture);
    return true;
}

bool RestoreTarget(IDirect3DDevice9* device, const Shadow& map) {
    // SetRenderTarget resets the viewport and scissor even if scissoring is off.
    const HRESULT rt = device->SetRenderTarget(0, map.original.Get());
    const HRESULT vp = device->SetViewport(&s.viewport);
    const HRESULT sc = device->SetScissorRect(&s.scissor);
    s.internal = false;
    if(SUCCEEDED(rt) && SUCCEEDED(vp) && SUCCEEDED(sc)) return true;
    Disable("restore shadow target");
    return false;
}

Change Cast(IDirect3DDevice9* device) {
    auto& map = *s.caster;
    DWORD test{}, scissor{}, blend{}, mask{};
    ComPtr<IDirect3DSurface9> target, depth;
    if(FAILED(device->GetRenderTarget(0, &target)) || target.Get() != map.original.Get() ||
       device->GetDepthStencilSurface(&depth) != D3DERR_NOTFOUND ||
       FAILED(device->GetViewport(&s.viewport)) || s.viewport.X || s.viewport.Y ||
       s.viewport.Width != map.size || s.viewport.Height != map.size ||
       s.viewport.MinZ != 0 || s.viewport.MaxZ != 1 ||
       FAILED(device->GetScissorRect(&s.scissor)) ||
       FAILED(device->GetRenderState(D3DRS_SCISSORTESTENABLE, &scissor)) || scissor ||
       FAILED(device->GetRenderState(D3DRS_ALPHATESTENABLE, &test)) || test ||
       FAILED(device->GetRenderState(D3DRS_ALPHABLENDENABLE, &blend)) || blend ||
       FAILED(device->GetRenderState(D3DRS_COLORWRITEENABLE, &mask)) || !(mask & D3DCOLORWRITEENABLE_ALPHA) ||
       !CreateMap(device, map)) {
        RejectCaster();
        return Change::None;
    }
    s.internal = true;
    const D3DVIEWPORT9 enlarged{0, 0, 2 * map.size, 2 * map.size, 0, 1};
    if(SUCCEEDED(device->SetRenderTarget(0, map.surface.Get()))) {
        if(SUCCEEDED(device->SetViewport(&enlarged)) &&
           (map.draws || SUCCEEDED(device->Clear(0, nullptr, D3DCLEAR_TARGET, 0, 0, 0))))
            return Change::Caster;
        RestoreTarget(device, map);
    }
    s.internal = false;
    RejectCaster();
    return Change::None;
}

#ifdef RF1VR_LIGHTING_TESTS
// A traced development frame can compare the two alpha silhouettes immediately
// before projection. No readback or file output is compiled into player builds.
void CaptureMask(IDirect3DDevice9* device, IDirect3DSurface9* source, UINT size, unsigned index, bool soft=false) {
    ComPtr<IDirect3DSurface9> copy;
    D3DLOCKED_RECT lock{};
    if(FAILED(device->CreateOffscreenPlainSurface(size, size, D3DFMT_A8R8G8B8, D3DPOOL_SYSTEMMEM, &copy, nullptr)) ||
       FAILED(device->GetRenderTargetData(source, copy.Get())) || FAILED(copy->LockRect(&lock, nullptr, D3DLOCK_READONLY))) return;
    wchar_t path[MAX_PATH]{};
    if(swprintf_s(path, soft ? L"%ls\\soft-%u-%u.pgm" : L"%ls\\mask-%u-%u.pgm", GetConfig().logDir, index, size) > 0) {
        FILE* file{};
        if(!_wfopen_s(&file, path, L"wb")) {
            fprintf(file, "P5\n%u %u\n255\n",size,size);
            for(UINT y = 0; y < size; ++y) {
                const auto* row = static_cast<BYTE*>(lock.pBits) + y * lock.Pitch;
                for(UINT x = 0; x < size; ++x) fputc(row[4*x + 3], file);
            }
            fclose(file);
        }
    }
    copy->UnlockRect();
}
#endif

bool Soften(IDirect3DDevice9* device, Shadow& map) {
    const unsigned side = map.size*2;
    if(!s.soften && FAILED(device->CreatePixelShader(reinterpret_cast<const DWORD*>(sceneShadow),&s.soften))) return false;
    if(!map.soft.surface && !map.soft.Create(device,side,side,D3DFMT_A8R8G8B8)) return false;
    scene_pass::Saved saved;
    if(!saved.Capture(device,s.shadowState)) return false;
    const float radius = 2.f*GetConfig().shadowSoftness/side;
    const bool ok = scene_pass::Setup(device) && scene_pass::Draw(device,map.soft.surface.Get(),s.soften.Get(),
        map.large.Get(),nullptr,radius,radius);
    if(!saved.Restore(device,s.shadowState.Get())) {
        Disable("restore shadow filter");
        return false;
    }
    return ok;
}

Change Receive(IDirect3DDevice9* device) {
    ComPtr<IDirect3DBaseTexture9> texture;
    if(FAILED(device->GetTexture(0, &texture)) || !texture) return Change::None;
    for(auto& map : s.maps) {
        if(!map.valid || !map.draws || map.stock.Get() != texture.Get()) continue;
        // c16..19 projects into texture space. Refuse custom matrices and large
        // scenery projections. Change only the native half-texel bias in c18.
        float matrix[16]{};
        if(FAILED(device->GetVertexShaderConstantF(16, matrix, 4))) break;
        const float expected = 0.5f + 0.5f / map.size;
        if(!(matrix[0] > 500 && matrix[0] < 5000 && matrix[5] == -matrix[0]) ||
           matrix[8] != expected || matrix[9] != expected || matrix[10] != 1 || matrix[11] != 1) break;
        memcpy(s.offset, matrix + 8, sizeof s.offset);
        const float offset = 0.5f + 0.25f / map.size;
        matrix[8] = matrix[9] = offset;
        if(GetConfig().shadowSoftness && !map.filtered && !s.filterFailed) {
            map.filtered = Soften(device,map);
            if(!map.filtered) {
                s.filterFailed = true;
                Log("lighting: shadow filter unavailable, keeping hard edges until Reset");
                if(s.failed) return Change::None;
            }
        }
        auto* source = map.filtered ? map.soft.texture.Get() : map.large.Get();
#ifdef RF1VR_LIGHTING_TESTS
        if(FrameTracing() && !map.sampled) {
            const unsigned index = unsigned(&map - s.maps);
            CaptureMask(device, map.original.Get(), map.size, index);
            CaptureMask(device, map.surface.Get(), 2 * map.size, index);
            if(map.filtered) CaptureMask(device,map.soft.surface.Get(),2*map.size,index,true);
        }
#endif
        if(FAILED(device->SetTexture(0, source))) break;
        if(FAILED(device->SetVertexShaderConstantF(18, matrix + 8, 1))) {
            if(FAILED(device->SetTexture(0, map.stock.Get()))) Disable("restore shadow texture");
            break;
        }
        s.receiver = &map;
        if(FrameTracing() && !map.sampled)
            Log("lighting: eye %d consumes %p -> %p size %u -> %u, draws %u c18 %.7f -> %.7f",
                s.eye,map.stock.Get(),source,map.size,2*map.size,map.draws,expected,offset);
        if(map.filtered && !map.sampled && (FrameTracing() || s.frames == 1))
            Log("lighting: eye %d softened %p radius %.2f texels",s.eye,source,2*GetConfig().shadowSoftness);
        map.sampled = true;
        return Change::Receiver;
    }
    return Change::None;
}

} // namespace

bool Requested() noexcept {
    const auto& config = GetConfig();
    return (config.appsEdge || config.softLighting || config.materials || config.detailedShadows) && !config.stereoTest && !config.showroomPreview && GetHost().supported;
}
void HooksReady(bool ok) noexcept {
    ready = ok;
    Log("lighting: draw hooks %s, soft light %d, detailed shadows %d", ok ? "ready" : "incomplete",
        GetConfig().softLighting, GetConfig().detailedShadows);
    if(GetConfig().materials) {
        const auto& values = GetConfig().materialStrength;
        Log("materials: asphalt %.2f paint %.2f reflections %.2f sunlight %.2f, HDR requested %d",
            values[0], values[1], values[2], values[3], GetConfig().sceneHdr);
        const auto& cfg = GetConfig();
        Log("materials: grain %.2f metallic %.2f sky reflection %.2f",cfg.roadGrain,cfg.metallicPaint,cfg.skyReflections);
    }
}
void OnReset() noexcept {
    hdr::OnReset();
    activeDevice = recording = nullptr;
    s = {};
}
IDirect3DSurface9* SurfaceMask(unsigned eye) noexcept {
    const auto& m = s.surfaces[eye];
    return Effects().materials && !s.failed && !m.failed && !m.bound && m.frame == s.frames && (m.roads || m.coats) ? m.target.Get() : nullptr;
}
void Recording(IDirect3DDevice9* device, bool active) noexcept {
    if(active) recording = device;
    else if(recording == device) recording = nullptr;
}
void Begin(IDirect3DDevice9* device, int eye, IDirect3DSurface9* output) noexcept {
    if(!ready || (!Effects().materials && !Effects().softLighting && !Effects().detailedShadows)) return;
    if(s.owner && s.owner != device) OnReset();
    if(s.failed) return;
    s.owner = activeDevice = device;
    hdr::Begin(eye,output);
    s.eye = eye;
    s.count = {};
    if(eye != 1) ++s.frames;
    s.caster = s.receiver = nullptr;
    s.mainView = nullptr;
    s.pendingSize = 0;
    if(eye != 1 || !GetConfig().shadowsOnce)
        for(auto& map : s.maps) map.ReleaseSource();
    else
        for(auto& map : s.maps) map.sampled = false;
}
void End() noexcept {
    hdr::End(activeDevice ? activeDevice : hdr::pending);
    if(!activeDevice) return;
    auto& missed = s.unlit[s.eye == 1];
    if(s.count.candidates && !s.count.lit) ++missed;
    if(s.frames == 1 || s.frames == 120 || s.frames % 600 == 0 || FrameTracing()) {
        const auto& c = s.count;
        Log("lighting: frame %u eye %d candidates %u lit %u maps %u casters %u receivers %u skipped %u stock-only frames %u",
            s.frames,s.eye,c.candidates,c.lit,c.maps,c.casters,c.receivers,c.skipped,missed);
        if(Effects().materials) Log("materials: frame %u eye %d static %u reflective %u", s.frames, s.eye, c.road,c.reflected);
        if(Effects().sceneHdr && Effects().emissive)
            Log("emissive: frame %u eye %d bulbs %u signals %u vehicle %u strength %.2f",
                s.frames,s.eye,c.glow[0],c.glow[1],c.glow[2],Effects().emissive);
        if(GetConfig().skyReflections) Log("reflections: frame %u eye %d updates %u draws %u",
            s.frames,s.eye,s.sky.updates,c.live);
        const auto& m = s.surfaces[s.eye == 1];
        if(m.frame == s.frames) Log("surfaces: frame %u eye %d roads %u coats %u",s.frames,s.eye,m.roads,m.coats);
        missed = 0;
    }
    if(s.eye != 0 || !GetConfig().shadowsOnce)
        for(auto& map : s.maps) map.ReleaseSource();
    activeDevice = nullptr;
}

// These are return addresses inside the two verified game builds, not hooks.
// Only the main camera's dynamic shadow routine may arm a new mask.
void View(const BYTE* view, unsigned bits, uintptr_t caller) noexcept {
    if(!GetConfig().detailedShadows) return;
    struct Calls { uintptr_t begin, bind, end; };
    static constexpr Calls calls[build::Count] = {
        {0x61C493, 0x606904, 0x61C7AF}, {0x5C8953, 0x5B3484, 0x5C8C6F}
    };
    const auto& sites = calls[GetHost().build];
    s.pendingSize = 0;
    if(bits == 6 && caller == sites.begin) s.mainView = view;
    if(!s.mainView) return;
    if(bits == 0x118 && caller == sites.end && s.mainView == view) {
        s.mainView = nullptr;
        s.caster = nullptr;
        return;
    }
    if(bits != 0x18 || caller != sites.bind || *reinterpret_cast<const unsigned*>(view) != 0x80e6) return;
    const auto* dims = reinterpret_cast<const unsigned*>(view + 0x7c);
    const auto nearPlane = *reinterpret_cast<const float*>(view + 0x24);
    if((dims[0] == 128 || dims[0] == 256) && dims[0] == dims[1] && nearPlane > 4990 && nearPlane < 5000)
        s.pendingSize = dims[0];
}

void Target(IDirect3DSurface9* target) noexcept {
    if(s.internal || !GetConfig().detailedShadows) return;
    s.caster = nullptr;
    s.pendingSize = 0;
    // A subsequent bind for writing (including a blur pass) invalidates the copy.
    for(auto& map : s.maps)
        if(map.original.Get() == target) map.valid = false;
}

void Cleared(IDirect3DDevice9* device, DWORD count, DWORD flags, D3DCOLOR colour) noexcept {
    if(s.internal || !GetConfig().detailedShadows) return;
    RejectCaster();
    const UINT side = s.pendingSize;
    s.pendingSize = 0;
    if(!side || device == recording || count || flags != D3DCLEAR_TARGET || colour) return;
    ComPtr<IDirect3DSurface9> surface, level;
    ComPtr<IDirect3DTexture9> texture;
    D3DSURFACE_DESC desc{};
    if(FAILED(device->GetRenderTarget(0, &surface)) || !surface || FAILED(surface->GetDesc(&desc)) ||
       desc.Width != side || desc.Height != side || desc.Format != D3DFMT_A8R8G8B8 ||
       desc.Pool != D3DPOOL_DEFAULT || desc.Usage != D3DUSAGE_RENDERTARGET || desc.MultiSampleType != D3DMULTISAMPLE_NONE ||
       FAILED(surface->GetContainer(IID_PPV_ARGS(&texture))) || !texture || texture->GetLevelCount() != 1 ||
       FAILED(texture->GetSurfaceLevel(0, &level)) || level.Get() != surface.Get()) return;
    Shadow* slot{};
    for(auto& map : s.maps) {
        if(map.stock.Get() == texture.Get()) { map.valid = false; return; }
        if(!map.stock && (!slot || map.size == side)) slot = &map;
    }
    if(!slot) { ++s.count.skipped; return; }
    if(slot->size != side) *slot = {};
    slot->size = side;
    slot->stock = std::move(texture);
    slot->original = std::move(surface);
    slot->valid = true;
    s.caster = slot;
    ++s.count.maps;
    if(FrameTracing()) Log("lighting: %u mask surface %p owned by texture %p", side,slot->original.Get(),slot->stock.Get());
}

// Older cars can use the fixed-function texture combiner with a vertex shader.
// Match the complete base / cube / diffuse chain before replacing it in HDR.
static bool BindFixedCoat(IDirect3DDevice9* d) {
    constexpr D3DTEXTURESTAGESTATETYPE keys[]{D3DTSS_COLOROP,D3DTSS_COLORARG1,D3DTSS_COLORARG2,
        D3DTSS_ALPHAOP,D3DTSS_ALPHAARG1,D3DTSS_ALPHAARG2,D3DTSS_RESULTARG};
    constexpr DWORD stages[][std::size(keys)]{
        {D3DTOP_SELECTARG1,D3DTA_TEXTURE,D3DTA_CURRENT,D3DTOP_SELECTARG1,D3DTA_TEXTURE,D3DTA_CURRENT,D3DTA_CURRENT},
        {D3DTOP_BLENDFACTORALPHA,D3DTA_TEXTURE,D3DTA_CURRENT,D3DTOP_SELECTARG1,D3DTA_CURRENT,D3DTA_CURRENT,D3DTA_CURRENT},
        {D3DTOP_MODULATE,D3DTA_CURRENT,D3DTA_DIFFUSE,D3DTOP_MODULATE,D3DTA_CURRENT,D3DTA_DIFFUSE,D3DTA_CURRENT}
    };
    DWORD value{}, factor{};
    for(unsigned stage=0; stage<std::size(stages); ++stage)
        for(unsigned k=0; k<std::size(keys); ++k)
            if(FAILED(d->GetTextureStageState(stage,keys[k],&value)) || value!=stages[stage][k]) return false;
    ComPtr<IDirect3DBaseTexture9> base, cube;
    if(FAILED(d->GetTextureStageState(3,D3DTSS_COLOROP,&value)) || value!=D3DTOP_DISABLE ||
       FAILED(d->GetTexture(0,&base)) || !base || base->GetType()!=D3DRTYPE_TEXTURE ||
       FAILED(d->GetTexture(1,&cube)) || !cube || cube->GetType()!=D3DRTYPE_CUBETEXTURE ||
       FAILED(d->GetRenderState(D3DRS_TEXTUREFACTOR,&factor))) return false;
    if(!s.fixedCoat) {
        if(FAILED(d->CreatePixelShader(reinterpret_cast<const DWORD*>(kFixedCoat[0]),&s.fixedCoat))) return false;
        Log("scene HDR: fixed-function car reflections ready");
    }
    const float blend[]{(factor >> 24)/255.f,0,0,0};
    if(FAILED(d->GetPixelShaderConstantF(29,s.savedStrength,3)) || FAILED(d->SetPixelShaderConstantF(29,blend,1))) return false;
    if(SUCCEEDED(d->SetPixelShader(s.fixedCoat.Get()))) return true;
    if(FAILED(d->SetPixelShaderConstantF(29,s.savedStrength,1))) Disable("restore cube blend");
    return false;
}

Change Prepare(IDirect3DDevice9* device, bool buffered) noexcept {
    if(s.internal) return Change::None;
    if(device == recording) { RejectCaster(); return Change::None; }
    if(!s.caster && (s.mainView || (!Effects().softLighting && !Effects().materials && !s.count.maps && s.eye != 1))) return Change::None;
    ComPtr<IDirect3DPixelShader9> ps;
    ComPtr<IDirect3DVertexShader9> vs;
    if(FAILED(device->GetPixelShader(&ps))) {
        if(s.caster) RejectCaster();
        return Change::None;
    }
    const auto kind = s.ps.Lookup(ps.Get(), pixels);
    if(s.caster) {
        if(buffered && kind == Kind::Caster && SUCCEEDED(device->GetVertexShader(&vs)) &&
           s.vs.Lookup(vs.Get(), vertices) == Kind::Caster) return Cast(device);
        RejectCaster(); // never display partial silhouettes
        return Change::None;
    }
    const auto& config = Effects();
    if(!ps && device==hdr::pending && SUCCEEDED(device->GetVertexShader(&vs)) &&
       s.vs.Lookup(vs.Get(),vertices)==Kind::FixedCoat && hdr::Bound(device) && BindFixedCoat(device))
        return Change::Linear;
    // Validate the complete shader pair, texture upload and draw state. Never
    // infer a lamp from brightness, texture dimensions or clock time.
    if(config.emissive && device==hdr::pending && (kind==Kind::Unlit || kind==Kind::Diffuse)) {
        const auto light = emissive::Bound(device);
        if(light!=emissive::Light::None && SUCCEEDED(device->GetVertexShader(&vs)) &&
           s.vs.Lookup(vs.Get(),vertices)==kind && hdr::Bound(device) && stereo::WorldTarget(device)) {
            const bool unlit = kind==Kind::Unlit;
            auto& program = s.glow[unlit];
            const BYTE* code = unlit ? kUnlitGlow[0] : kDiffuseGlow[0];
            const float gain[] = {config.emissive*6.f,0,0,0};
            if((program || SUCCEEDED(device->CreatePixelShader(reinterpret_cast<const DWORD*>(code),&program))) &&
               SUCCEEDED(device->GetPixelShaderConstantF(29,s.savedStrength,3)) &&
               SUCCEEDED(device->SetPixelShaderConstantF(29,gain,1))) {
                if(SUCCEEDED(device->SetPixelShader(program.Get()))) {
                    s.saved = std::move(ps);
                    ++s.count.glow[unsigned(light)-1];
                    return Change::Linear;
                }
                if(FAILED(device->SetPixelShaderConstantF(29,s.savedStrength,1))) Disable("restore lamp controls");
            }
            return Change::None;
        }
    }
    const bool diffuse = kind >= Kind::Diffuse && (config.materials || (kind <= Kind::Bump && config.softLighting));
    if(!diffuse && !(kind == Kind::Receiver && GetConfig().detailedShadows)) return Change::None;
    const Kind vertexKind = kind == Kind::AddCoat ? Kind::Coat : kind == Kind::SpecMapCoat ? Kind::CoatMap : kind;
    if(FAILED(device->GetVertexShader(&vs)) || s.vs.Lookup(vs.Get(), vertices) != vertexKind) return Change::None;
    if(diffuse) ++s.count.candidates;
    if(!stereo::WorldTarget(device)) return Change::None;
    if(kind == Kind::Receiver) return Receive(device);
    if(!Opaque(device, kind)) return Change::None;
    const bool road = config.materials && (kind == Kind::Layered || kind == Kind::Bump) && StaticSurface(device);
    const bool live = kind >= Kind::Coat && config.weather && config.skyReflections && UpdateHemisphere(device);
    if(!activeDevice) return Change::None;
    bool masked = ((kind >= Kind::Coat && config.sceneReflections) || (road && config.wetRoad)) && MaskReady(device);
    const bool linear = config.materials && hdr::Bound(device);
    auto* shader = Replacement(device,kind,linear,live,masked);
    if(masked && (!shader || !SetMask(device,true))) {
        masked = false;
        shader = Replacement(device,kind,linear,live,false);
    }
    if(!shader) {
        return Change::None;
    }
    if(config.materials) {
        const float* sun = filters::Sunlight();
        float controls[12] = {road ? config.roadGrain : 0.f,config.metallicPaint,config.skyReflections,road ? 1.f : 0.f,
            0,0,0,0,sun[0],sun[1],sun[2],1.f};
        memcpy(controls+4,config.materialStrength,sizeof config.materialStrength);
        if(!road) controls[4] = 0;
        if((live && !BindSky(device)) || FAILED(device->GetPixelShaderConstantF(29,s.savedStrength,3)) ||
           FAILED(device->SetPixelShaderConstantF(29,controls,3))) {
            if(masked) SetMask(device,false);
            RestoreSky(device);
            return Change::None;
        }
    }
    if(FAILED(device->SetPixelShader(shader))) {
        if(masked) SetMask(device,false);
        RestoreSky(device);
        if(config.materials && FAILED(device->SetPixelShaderConstantF(29,s.savedStrength,3))) Disable("restore material controls");
        return Change::None;
    }
    s.saved = std::move(ps);
    ++s.count.lit;
    if(road) ++s.count.road;
    if(kind >= Kind::Coat) ++s.count.reflected;
    if(live) ++s.count.live;
    if(masked) {
        auto& m = s.surfaces[s.eye == 1];
        if(road) ++m.roads;
        else ++m.coats;
    }
    return linear ? Change::Linear : Change::Diffuse;
}

bool Restore(IDirect3DDevice9* device, Change change, HRESULT result) noexcept {
    bool retry = false;
    if(change == Change::Diffuse || change == Change::Linear) {
        auto& m = s.surfaces[s.eye == 1];
        if(m.bound) {
            SetMask(device,false);
            if(FAILED(result)) {
                m.failed = true;
                // A driver may defer MRT validation to the draw. Retry the
                // rejected geometry with the original shader and target.
                retry = result == D3DERR_INVALIDCALL;
                Log("surfaces: masked draw failed, error %08lx",result);
            }
        }
        RestoreSky(device);
        if(Effects().materials && FAILED(device->SetPixelShaderConstantF(29,s.savedStrength,3))) Disable("restore material controls");
        if(FAILED(device->SetPixelShader(s.saved.Get()))) Disable("restore diffuse shader");
        s.saved.Reset();
    }
    if(change == Change::Caster) {
        if(!RestoreTarget(device, *s.caster) || FAILED(result)) RejectCaster();
        else { ++s.caster->draws; ++s.count.casters; }
    }
    if(change == Change::Receiver) {
        const HRESULT hr = device->SetVertexShaderConstantF(18, s.offset, 1);
        if(FAILED(device->SetTexture(0, s.receiver->stock.Get())) || FAILED(hr)) Disable("restore projection");
        s.receiver = nullptr;
        ++s.count.receivers;
    }
    return retry;
}

} // namespace rf1vr::lighting
