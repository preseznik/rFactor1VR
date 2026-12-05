#include "common.h"
#include <MinHook.h>
#include <intrin.h>
#include <cstdarg>
#include <cstdio>
#include <iterator>

// Gate 2 in-car (D3D9 vs D3D9On12): logs every failed resource creation, with the game's call
// chain, from the device's Create* methods and the D3DX texture helpers rFactor imports, plus
// each distinct IDirect3D9::CheckDeviceFormat answer. A run under plain D3D9 and one under
// D3D9On12 can then be compared line by line. Results pass through, with one exception:
//
// D3D9On12 fallback for system-memory plain surfaces. rFactor builds its font sheets (e.g.
// 161x353, 281x617) with CreateOffscreenPlainSurface(A4R4G4B4, D3DPOOL_SYSTEMMEM) from its video
// layer (0x624611). D3D9On12 refuses A4R4G4B4 plain surfaces (CheckDeviceFormat: surface
// NOTAVAILABLE, texture OK; the create returns D3DERR_INVALIDCALL), the game keeps a null font,
// and the first on-screen message of a race faults (0x4C4789: [font+0x9C], via 0x4C4710). When
// such a create fails under D3D9On12, the proxy creates a one-level system-memory texture of the
// same size and format instead and returns its level-0 surface: the same CPU-side surface for
// LockRect / UpdateSurface, which keeps the texture alive until the game releases it.
extern "C" {
extern const unsigned rf1vr_slot_d3d9_CheckDeviceFormat, rf1vr_slot_dev_CreateTexture, rf1vr_slot_dev_CreateVolumeTexture,
    rf1vr_slot_dev_CreateCubeTexture, rf1vr_slot_dev_CreateVertexBuffer, rf1vr_slot_dev_CreateIndexBuffer,
    rf1vr_slot_dev_CreateRenderTarget, rf1vr_slot_dev_CreateDepthStencilSurface, rf1vr_slot_dev_CreateOffscreenPlainSurface,
    rf1vr_slot_dev_CreateVertexShader, rf1vr_slot_dev_CreatePixelShader, rf1vr_slot_dev_CreateVertexDeclaration,
    rf1vr_slot_dev_CreateQuery, rf1vr_slot_dev_CreateStateBlock;
}

namespace rf1vr {
namespace {

#define STACK static_cast<void* const*>(_AddressOfReturnAddress())

volatile LONG failures = 0;

void Failure(void* const* stack, HRESULT hr, const char* format, ...) {
    const LONG n = InterlockedIncrement(&failures);
    if(n > 80) {
        if(n == 81) Log("resource watch: more than 80 failures, no longer logged");
        return;
    }
    char text[256];
    va_list args;
    va_start(args, format);
    vsnprintf(text, sizeof text, format, args);
    va_end(args);
    uintptr_t chain[8];
    const unsigned count = ScanCallers(stack, chain, 8);
    char chainText[128];
    FormatChain(chain, count, chainText, sizeof chainText);
    Log("resource watch: FAILED %08lx %s [%s]", static_cast<unsigned long>(hr), text, chainText);
}

template<class T> T Slot(void* object, unsigned index) {
    return reinterpret_cast<T>((*static_cast<void***>(object))[index]);
}

bool Hook(void* target, void* detour, void** original, const char* name) {
    MH_STATUS status = MH_CreateHook(target, detour, original);
    if(status == MH_OK) status = MH_EnableHook(target);
    if(status != MH_OK) Log("resource watch: hook %s FAILED (%s)", name, MH_StatusToString(status));
    return status == MH_OK;
}

// ---- IDirect3D9::CheckDeviceFormat ----
using CheckFormatFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3D9*, UINT, D3DDEVTYPE, D3DFORMAT, DWORD, D3DRESOURCETYPE, D3DFORMAT);
CheckFormatFn realCheckFormat{};
struct FormatAnswer { DWORD usage; D3DRESOURCETYPE type; D3DFORMAT format; HRESULT hr; };
FormatAnswer answers[160];
unsigned answerCount = 0;
SRWLOCK answerLock = SRWLOCK_INIT;

HRESULT STDMETHODCALLTYPE HookCheckFormat(IDirect3D9* d3d, UINT adapter, D3DDEVTYPE type, D3DFORMAT adapterFormat, DWORD usage,
                                          D3DRESOURCETYPE resourceType, D3DFORMAT format) {
    const HRESULT hr = realCheckFormat(d3d, adapter, type, adapterFormat, usage, resourceType, format);
    AcquireSRWLockExclusive(&answerLock);
    bool known = false;
    for(unsigned i = 0; i < answerCount && !known; ++i)
        known = answers[i].usage == usage && answers[i].type == resourceType && answers[i].format == format && answers[i].hr == hr;
    if(!known && answerCount < std::size(answers)) {
        answers[answerCount++] = {usage, resourceType, format, hr};
        Log("resource watch: CheckDeviceFormat usage %08lx type %d format %d (adapter fmt %d) -> %08lx", usage, resourceType,
            format, adapterFormat, static_cast<unsigned long>(hr));
    }
    ReleaseSRWLockExclusive(&answerLock);
    return hr;
}

// ---- device Create* ----
using CreateTextureFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, UINT, UINT, UINT, DWORD, D3DFORMAT, D3DPOOL, IDirect3DTexture9**, HANDLE*);
using CreateVolumeFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, UINT, UINT, UINT, UINT, DWORD, D3DFORMAT, D3DPOOL, IDirect3DVolumeTexture9**, HANDLE*);
using CreateCubeFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, UINT, UINT, DWORD, D3DFORMAT, D3DPOOL, IDirect3DCubeTexture9**, HANDLE*);
using CreateVBFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, UINT, DWORD, DWORD, D3DPOOL, IDirect3DVertexBuffer9**, HANDLE*);
using CreateIBFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, UINT, DWORD, D3DFORMAT, D3DPOOL, IDirect3DIndexBuffer9**, HANDLE*);
using CreateRTFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, UINT, UINT, D3DFORMAT, D3DMULTISAMPLE_TYPE, DWORD, BOOL, IDirect3DSurface9**, HANDLE*);
using CreateOffscreenFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, UINT, UINT, D3DFORMAT, D3DPOOL, IDirect3DSurface9**, HANDLE*);
using CreateShaderFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, const DWORD*, void**);
using CreateDeclFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, const D3DVERTEXELEMENT9*, IDirect3DVertexDeclaration9**);
using CreateQueryFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, D3DQUERYTYPE, IDirect3DQuery9**);
using CreateStateBlockFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, D3DSTATEBLOCKTYPE, IDirect3DStateBlock9**);

CreateTextureFn realCreateTexture{};
CreateVolumeFn realCreateVolume{};
CreateCubeFn realCreateCube{};
CreateVBFn realCreateVB{};
CreateIBFn realCreateIB{};
CreateRTFn realCreateRT{}, realCreateDepth{};
CreateOffscreenFn realCreateOffscreen{};
CreateShaderFn realCreateVS{}, realCreatePS{};
CreateDeclFn realCreateDecl{};
CreateQueryFn realCreateQuery{};
CreateStateBlockFn realCreateStateBlock{};
volatile LONG textures = 0;

HRESULT STDMETHODCALLTYPE HookCreateTexture(IDirect3DDevice9* d, UINT w, UINT h, UINT levels, DWORD usage, D3DFORMAT f, D3DPOOL pool,
                                            IDirect3DTexture9** out, HANDLE* shared) {
    const HRESULT hr = realCreateTexture(d, w, h, levels, usage, f, pool, out, shared);
    InterlockedIncrement(&textures);
    if(FAILED(hr)) Failure(STACK, hr, "CreateTexture %ux%u levels %u usage %08lx format %d pool %d", w, h, levels, usage, f, pool);
    return hr;
}
HRESULT STDMETHODCALLTYPE HookCreateVolume(IDirect3DDevice9* d, UINT w, UINT h, UINT depth, UINT levels, DWORD usage, D3DFORMAT f,
                                           D3DPOOL pool, IDirect3DVolumeTexture9** out, HANDLE* shared) {
    const HRESULT hr = realCreateVolume(d, w, h, depth, levels, usage, f, pool, out, shared);
    if(FAILED(hr)) Failure(STACK, hr, "CreateVolumeTexture %ux%ux%u levels %u usage %08lx format %d pool %d", w, h, depth, levels, usage, f, pool);
    return hr;
}
HRESULT STDMETHODCALLTYPE HookCreateCube(IDirect3DDevice9* d, UINT edge, UINT levels, DWORD usage, D3DFORMAT f, D3DPOOL pool,
                                         IDirect3DCubeTexture9** out, HANDLE* shared) {
    const HRESULT hr = realCreateCube(d, edge, levels, usage, f, pool, out, shared);
    if(FAILED(hr)) Failure(STACK, hr, "CreateCubeTexture %u levels %u usage %08lx format %d pool %d", edge, levels, usage, f, pool);
    return hr;
}
HRESULT STDMETHODCALLTYPE HookCreateVB(IDirect3DDevice9* d, UINT length, DWORD usage, DWORD fvf, D3DPOOL pool,
                                       IDirect3DVertexBuffer9** out, HANDLE* shared) {
    const HRESULT hr = realCreateVB(d, length, usage, fvf, pool, out, shared);
    if(FAILED(hr)) Failure(STACK, hr, "CreateVertexBuffer %u usage %08lx fvf %08lx pool %d", length, usage, fvf, pool);
    return hr;
}
HRESULT STDMETHODCALLTYPE HookCreateIB(IDirect3DDevice9* d, UINT length, DWORD usage, D3DFORMAT f, D3DPOOL pool,
                                       IDirect3DIndexBuffer9** out, HANDLE* shared) {
    const HRESULT hr = realCreateIB(d, length, usage, f, pool, out, shared);
    if(FAILED(hr)) Failure(STACK, hr, "CreateIndexBuffer %u usage %08lx format %d pool %d", length, usage, f, pool);
    return hr;
}
HRESULT STDMETHODCALLTYPE HookCreateRT(IDirect3DDevice9* d, UINT w, UINT h, D3DFORMAT f, D3DMULTISAMPLE_TYPE ms, DWORD quality,
                                       BOOL lockable, IDirect3DSurface9** out, HANDLE* shared) {
    const HRESULT hr = realCreateRT(d, w, h, f, ms, quality, lockable, out, shared);
    if(FAILED(hr)) Failure(STACK, hr, "CreateRenderTarget %ux%u format %d ms %d lockable %d", w, h, f, ms, lockable);
    return hr;
}
HRESULT STDMETHODCALLTYPE HookCreateDepth(IDirect3DDevice9* d, UINT w, UINT h, D3DFORMAT f, D3DMULTISAMPLE_TYPE ms, DWORD quality,
                                          BOOL discard, IDirect3DSurface9** out, HANDLE* shared) {
    const HRESULT hr = realCreateDepth(d, w, h, f, ms, quality, discard, out, shared);
    if(FAILED(hr)) Failure(STACK, hr, "CreateDepthStencilSurface %ux%u format %d ms %d", w, h, f, ms);
    return hr;
}
volatile LONG substitutedSurfaces = 0;

HRESULT STDMETHODCALLTYPE HookCreateOffscreen(IDirect3DDevice9* d, UINT w, UINT h, D3DFORMAT f, D3DPOOL pool, IDirect3DSurface9** out,
                                              HANDLE* shared) {
    const HRESULT hr = realCreateOffscreen(d, w, h, f, pool, out, shared);
    if(FAILED(hr) && GetConfig().on12 && out && !shared && pool == D3DPOOL_SYSTEMMEM && realCreateTexture) {
        IDirect3DTexture9* texture = nullptr;
        if(SUCCEEDED(realCreateTexture(d, w, h, 1, 0, f, pool, &texture, nullptr))) {
            IDirect3DSurface9* surface = nullptr;
            const HRESULT level = texture->GetSurfaceLevel(0, &surface);
            texture->Release(); // the level surface holds the texture
            if(SUCCEEDED(level)) {
                *out = surface;
                if(InterlockedIncrement(&substitutedSurfaces) <= 3)
                    Log("resource watch: D3D9On12 refused CreateOffscreenPlainSurface %ux%u format %d (%08lx); using a "
                        "system-memory texture level instead", w, h, f, static_cast<unsigned long>(hr));
                return D3D_OK;
            }
        }
    }
    if(FAILED(hr)) Failure(STACK, hr, "CreateOffscreenPlainSurface %ux%u format %d pool %d", w, h, f, pool);
    return hr;
}
HRESULT STDMETHODCALLTYPE HookCreateVS(IDirect3DDevice9* d, const DWORD* code, void** out) {
    const HRESULT hr = realCreateVS(d, code, out);
    if(FAILED(hr)) Failure(STACK, hr, "CreateVertexShader version %08lx", code ? code[0] : 0ul);
    return hr;
}
HRESULT STDMETHODCALLTYPE HookCreatePS(IDirect3DDevice9* d, const DWORD* code, void** out) {
    const HRESULT hr = realCreatePS(d, code, out);
    if(FAILED(hr)) Failure(STACK, hr, "CreatePixelShader version %08lx", code ? code[0] : 0ul);
    return hr;
}
HRESULT STDMETHODCALLTYPE HookCreateDecl(IDirect3DDevice9* d, const D3DVERTEXELEMENT9* elements, IDirect3DVertexDeclaration9** out) {
    const HRESULT hr = realCreateDecl(d, elements, out);
    if(FAILED(hr)) Failure(STACK, hr, "CreateVertexDeclaration");
    return hr;
}
HRESULT STDMETHODCALLTYPE HookCreateQuery(IDirect3DDevice9* d, D3DQUERYTYPE type, IDirect3DQuery9** out) {
    const HRESULT hr = realCreateQuery(d, type, out);
    if(FAILED(hr)) Failure(STACK, hr, "CreateQuery type %d%s", type, out ? "" : " (support check)");
    return hr;
}
HRESULT STDMETHODCALLTYPE HookCreateStateBlock(IDirect3DDevice9* d, D3DSTATEBLOCKTYPE type, IDirect3DStateBlock9** out) {
    const HRESULT hr = realCreateStateBlock(d, type, out);
    if(FAILED(hr)) Failure(STACK, hr, "CreateStateBlock type %d", type);
    return hr;
}

// ---- D3DX texture helpers (import-table slots of d3dx9_30.dll) ----
using XCreateTextureFn = HRESULT(WINAPI*)(IDirect3DDevice9*, UINT, UINT, UINT, DWORD, D3DFORMAT, D3DPOOL, IDirect3DTexture9**);
using XCreateVolumeFn = HRESULT(WINAPI*)(IDirect3DDevice9*, UINT, UINT, UINT, UINT, DWORD, D3DFORMAT, D3DPOOL, IDirect3DVolumeTexture9**);
using XFillCubeFn = HRESULT(WINAPI*)(IDirect3DCubeTexture9*, void*, void*);
using XInfoMemoryFn = HRESULT(WINAPI*)(const void*, UINT, void*);
using XInfoFileFn = HRESULT(WINAPI*)(const char*, void*);
using XLoadMemoryFn = HRESULT(WINAPI*)(IDirect3DSurface9*, const PALETTEENTRY*, const RECT*, const void*, UINT, const RECT*, DWORD, D3DCOLOR, void*);
using XLoadSurfaceFn = HRESULT(WINAPI*)(IDirect3DSurface9*, const PALETTEENTRY*, const RECT*, IDirect3DSurface9*, const PALETTEENTRY*, const RECT*, DWORD, D3DCOLOR);

XCreateTextureFn realXCreateTexture{};
XCreateVolumeFn realXCreateVolume{};
XFillCubeFn realXFillCube{};
XInfoMemoryFn realXInfoMemory{};
XInfoFileFn realXInfoFile{};
XLoadMemoryFn realXLoadMemory{};
XLoadSurfaceFn realXLoadSurface{};
volatile LONG surfaceLoads = 0;

HRESULT WINAPI HookXCreateTexture(IDirect3DDevice9* d, UINT w, UINT h, UINT levels, DWORD usage, D3DFORMAT f, D3DPOOL pool, IDirect3DTexture9** out) {
    const HRESULT hr = realXCreateTexture(d, w, h, levels, usage, f, pool, out);
    if(FAILED(hr)) Failure(STACK, hr, "D3DXCreateTexture %ux%u levels %u usage %08lx format %d pool %d", w, h, levels, usage, f, pool);
    return hr;
}
HRESULT WINAPI HookXCreateVolume(IDirect3DDevice9* d, UINT w, UINT h, UINT depth, UINT levels, DWORD usage, D3DFORMAT f, D3DPOOL pool,
                                 IDirect3DVolumeTexture9** out) {
    const HRESULT hr = realXCreateVolume(d, w, h, depth, levels, usage, f, pool, out);
    if(FAILED(hr)) Failure(STACK, hr, "D3DXCreateVolumeTexture %ux%ux%u format %d pool %d", w, h, depth, f, pool);
    return hr;
}
HRESULT WINAPI HookXFillCube(IDirect3DCubeTexture9* cube, void* function, void* data) {
    const HRESULT hr = realXFillCube(cube, function, data);
    if(FAILED(hr)) Failure(STACK, hr, "D3DXFillCubeTexture");
    return hr;
}
HRESULT WINAPI HookXInfoMemory(const void* data, UINT size, void* info) {
    const HRESULT hr = realXInfoMemory(data, size, info);
    if(FAILED(hr)) Failure(STACK, hr, "D3DXGetImageInfoFromFileInMemory %u bytes", size);
    return hr;
}
HRESULT WINAPI HookXInfoFile(const char* file, void* info) {
    const HRESULT hr = realXInfoFile(file, info);
    if(FAILED(hr)) Failure(STACK, hr, "D3DXGetImageInfoFromFileA \"%.120s\"", file ? file : "");
    return hr;
}
HRESULT WINAPI HookXLoadMemory(IDirect3DSurface9* dest, const PALETTEENTRY* palette, const RECT* destRect, const void* data, UINT size,
                               const RECT* srcRect, DWORD filter, D3DCOLOR key, void* info) {
    const HRESULT hr = realXLoadMemory(dest, palette, destRect, data, size, srcRect, filter, key, info);
    InterlockedIncrement(&surfaceLoads);
    if(FAILED(hr)) {
        D3DSURFACE_DESC desc{};
        if(dest) dest->GetDesc(&desc);
        Failure(STACK, hr, "D3DXLoadSurfaceFromFileInMemory %u bytes into %ux%u format %d pool %d filter %08lx", size, desc.Width,
                desc.Height, desc.Format, desc.Pool, filter);
    }
    return hr;
}
HRESULT WINAPI HookXLoadSurface(IDirect3DSurface9* dest, const PALETTEENTRY* destPalette, const RECT* destRect, IDirect3DSurface9* src,
                                const PALETTEENTRY* srcPalette, const RECT* srcRect, DWORD filter, D3DCOLOR key) {
    const HRESULT hr = realXLoadSurface(dest, destPalette, destRect, src, srcPalette, srcRect, filter, key);
    if(FAILED(hr)) {
        D3DSURFACE_DESC a{}, b{};
        if(dest) dest->GetDesc(&a);
        if(src) src->GetDesc(&b);
        Failure(STACK, hr, "D3DXLoadSurfaceFromSurface %ux%u fmt %d pool %d <- %ux%u fmt %d pool %d filter %08lx", a.Width, a.Height,
                a.Format, a.Pool, b.Width, b.Height, b.Format, b.Pool, filter);
    }
    return hr;
}

bool SwapSlot(void** slot, void* replacement, void** original) {
    DWORD old = 0;
    if(!VirtualProtect(slot, sizeof(void*), PAGE_READWRITE, &old)) return false;
    *original = *slot;
    InterlockedExchangePointer(reinterpret_cast<PVOID volatile*>(slot), replacement);
    VirtualProtect(slot, sizeof(void*), old, &old);
    return true;
}

} // namespace

void WatchDirect3D(IDirect3D9* d3d) noexcept {
    static bool done = false;
    if(done || !d3d) return;
    done = true;
    Hook(Slot<void*>(d3d, rf1vr_slot_d3d9_CheckDeviceFormat), reinterpret_cast<void*>(&HookCheckFormat),
         reinterpret_cast<void**>(&realCheckFormat), "CheckDeviceFormat");
}

void WatchDeviceResources(IDirect3DDevice9* device) noexcept {
    static bool done = false;
    if(done || !device) return;
    done = true;
    struct Entry { unsigned slot; void* detour; void** original; const char* name; };
    const Entry entries[] = {
        {rf1vr_slot_dev_CreateTexture, reinterpret_cast<void*>(&HookCreateTexture), reinterpret_cast<void**>(&realCreateTexture), "CreateTexture"},
        {rf1vr_slot_dev_CreateVolumeTexture, reinterpret_cast<void*>(&HookCreateVolume), reinterpret_cast<void**>(&realCreateVolume), "CreateVolumeTexture"},
        {rf1vr_slot_dev_CreateCubeTexture, reinterpret_cast<void*>(&HookCreateCube), reinterpret_cast<void**>(&realCreateCube), "CreateCubeTexture"},
        {rf1vr_slot_dev_CreateVertexBuffer, reinterpret_cast<void*>(&HookCreateVB), reinterpret_cast<void**>(&realCreateVB), "CreateVertexBuffer"},
        {rf1vr_slot_dev_CreateIndexBuffer, reinterpret_cast<void*>(&HookCreateIB), reinterpret_cast<void**>(&realCreateIB), "CreateIndexBuffer"},
        {rf1vr_slot_dev_CreateRenderTarget, reinterpret_cast<void*>(&HookCreateRT), reinterpret_cast<void**>(&realCreateRT), "CreateRenderTarget"},
        {rf1vr_slot_dev_CreateDepthStencilSurface, reinterpret_cast<void*>(&HookCreateDepth), reinterpret_cast<void**>(&realCreateDepth), "CreateDepthStencilSurface"},
        {rf1vr_slot_dev_CreateOffscreenPlainSurface, reinterpret_cast<void*>(&HookCreateOffscreen), reinterpret_cast<void**>(&realCreateOffscreen), "CreateOffscreenPlainSurface"},
        {rf1vr_slot_dev_CreateVertexShader, reinterpret_cast<void*>(&HookCreateVS), reinterpret_cast<void**>(&realCreateVS), "CreateVertexShader"},
        {rf1vr_slot_dev_CreatePixelShader, reinterpret_cast<void*>(&HookCreatePS), reinterpret_cast<void**>(&realCreatePS), "CreatePixelShader"},
        {rf1vr_slot_dev_CreateVertexDeclaration, reinterpret_cast<void*>(&HookCreateDecl), reinterpret_cast<void**>(&realCreateDecl), "CreateVertexDeclaration"},
        {rf1vr_slot_dev_CreateQuery, reinterpret_cast<void*>(&HookCreateQuery), reinterpret_cast<void**>(&realCreateQuery), "CreateQuery"},
        {rf1vr_slot_dev_CreateStateBlock, reinterpret_cast<void*>(&HookCreateStateBlock), reinterpret_cast<void**>(&realCreateStateBlock), "CreateStateBlock"},
    };
    unsigned hooked = 0;
    for(const Entry& e : entries) hooked += Hook(Slot<void*>(device, e.slot), e.detour, e.original, e.name);
    Log("resource watch: %u of %zu device creation hooks installed", hooked, std::size(entries));
}

void WatchD3DXTextures() noexcept {
    const Host& host = GetHost();
    if(!host.isGame) return;
    struct Target { const char* name; void* hook; void** real; };
    const Target targets[] = {
        {"D3DXCreateTexture", reinterpret_cast<void*>(&HookXCreateTexture), reinterpret_cast<void**>(&realXCreateTexture)},
        {"D3DXCreateVolumeTexture", reinterpret_cast<void*>(&HookXCreateVolume), reinterpret_cast<void**>(&realXCreateVolume)},
        {"D3DXFillCubeTexture", reinterpret_cast<void*>(&HookXFillCube), reinterpret_cast<void**>(&realXFillCube)},
        {"D3DXGetImageInfoFromFileInMemory", reinterpret_cast<void*>(&HookXInfoMemory), reinterpret_cast<void**>(&realXInfoMemory)},
        {"D3DXGetImageInfoFromFileA", reinterpret_cast<void*>(&HookXInfoFile), reinterpret_cast<void**>(&realXInfoFile)},
        {"D3DXLoadSurfaceFromFileInMemory", reinterpret_cast<void*>(&HookXLoadMemory), reinterpret_cast<void**>(&realXLoadMemory)},
        {"D3DXLoadSurfaceFromSurface", reinterpret_cast<void*>(&HookXLoadSurface), reinterpret_cast<void**>(&realXLoadSurface)},
    };
    const auto base = reinterpret_cast<BYTE*>(host.imageBase);
    const auto nt = reinterpret_cast<IMAGE_NT_HEADERS32*>(base + reinterpret_cast<IMAGE_DOS_HEADER*>(base)->e_lfanew);
    const auto& directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if(!directory.VirtualAddress) return;
    unsigned installed = 0;
    for(auto d = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + directory.VirtualAddress); d->Name; ++d) {
        if(_stricmp(reinterpret_cast<const char*>(base + d->Name), "d3dx9_30.dll") != 0 || !d->OriginalFirstThunk) continue;
        auto names = reinterpret_cast<IMAGE_THUNK_DATA32*>(base + d->OriginalFirstThunk);
        auto slots = reinterpret_cast<void**>(base + d->FirstThunk);
        for(unsigned i = 0; names[i].u1.AddressOfData; ++i) {
            if(IMAGE_SNAP_BY_ORDINAL32(names[i].u1.Ordinal)) continue;
            const auto byName = reinterpret_cast<IMAGE_IMPORT_BY_NAME*>(base + names[i].u1.AddressOfData);
            for(const Target& t : targets)
                if(strcmp(reinterpret_cast<const char*>(byName->Name), t.name) == 0 && !*t.real && SwapSlot(&slots[i], t.hook, t.real))
                    ++installed;
        }
    }
    Log("resource watch: %u of %zu D3DX texture helpers hooked", installed, std::size(targets));
}

void ReportResources(const char* reason) noexcept {
    Log("resource watch (%s): %ld textures created, %ld D3DX surface loads, %ld failures, %ld plain surfaces substituted", reason,
        textures, surfaceLoads, failures, substitutedSurfaces);
}

} // namespace rf1vr
