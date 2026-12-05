#include "common.h"
#include <intrin.h>
#include <cstdio>
#include <iterator>
#include <mutex>

// Observes the D3DX matrix helpers rFactor.exe imports from d3dx9_30.dll by swapping their
// import-table slots. The game builds its projection matrices with these, so the call sites
// (return addresses) identify the main view, cockpit, mirrors, shadows and 2D passes. Phase 0
// only records callers and arguments; results are returned unchanged.
namespace rf1vr {
namespace {

struct Matrix { float m[16]; };
struct Plane { float a, b, c, d; };

enum Kind : unsigned { kFov, kOffCenter, kOrtho, kReflect, kPlaneTransform, kMultiply, kKindCount };
const char* const kKindNames[kKindCount] = {
    "PerspectiveFovLH", "PerspectiveOffCenterLH", "OrthoLH", "Reflect", "PlaneTransform", "Multiply"};

struct Site {
    unsigned kind;
    uintptr_t caller;
    unsigned long long calls;
    float args[6];
    uintptr_t chain[8];
    unsigned chainCount;
};

constexpr unsigned kMaxSites = 256;
Site sites[kMaxSites];
unsigned siteCount = 0;
bool siteOverflow = false;
SRWLOCK siteLock = SRWLOCK_INIT;

void Record(unsigned kind, uintptr_t caller, void* const* stack, const float* args, unsigned argCount) {
    AcquireSRWLockExclusive(&siteLock);
    Site* site = nullptr;
    for(unsigned i = 0; i < siteCount; ++i)
        if(sites[i].kind == kind && sites[i].caller == caller) { site = &sites[i]; break; }
    if(!site && siteCount < kMaxSites) {
        site = &sites[siteCount++];
        *site = {};
        site->kind = kind;
        site->caller = caller;
        site->chainCount = ScanCallers(stack, site->chain, 8);
    } else if(!site) {
        siteOverflow = true;
    }
    if(site) {
        ++site->calls;
        for(unsigned i = 0; i < argCount && i < 6; ++i) site->args[i] = args[i];
    }
    ReleaseSRWLockExclusive(&siteLock);
}

using FovFn = Matrix*(WINAPI*)(Matrix*, float, float, float, float);
using OffCenterFn = Matrix*(WINAPI*)(Matrix*, float, float, float, float, float, float);
using OrthoFn = Matrix*(WINAPI*)(Matrix*, float, float, float, float);
using ReflectFn = Matrix*(WINAPI*)(Matrix*, const Plane*);
using PlaneTransformFn = Plane*(WINAPI*)(Plane*, const Plane*, const Matrix*);
using MultiplyFn = Matrix*(WINAPI*)(Matrix*, const Matrix*, const Matrix*);

FovFn realFov{};
OffCenterFn realOffCenter{};
OrthoFn realOrtho{};
ReflectFn realReflect{};
PlaneTransformFn realPlaneTransform{};
MultiplyFn realMultiply{};

Matrix* WINAPI HookFov(Matrix* out, float fovy, float aspect, float zn, float zf) {
    const float args[] = {fovy, aspect, zn, zf};
    Record(kFov, reinterpret_cast<uintptr_t>(_ReturnAddress()), static_cast<void* const*>(_AddressOfReturnAddress()), args, 4);
    return realFov(out, fovy, aspect, zn, zf);
}
Matrix* WINAPI HookOffCenter(Matrix* out, float l, float r, float b, float t, float zn, float zf) {
    const float args[] = {l, r, b, t, zn, zf};
    Record(kOffCenter, reinterpret_cast<uintptr_t>(_ReturnAddress()), static_cast<void* const*>(_AddressOfReturnAddress()), args, 6);
    return realOffCenter(out, l, r, b, t, zn, zf);
}
Matrix* WINAPI HookOrtho(Matrix* out, float w, float h, float zn, float zf) {
    const float args[] = {w, h, zn, zf};
    Record(kOrtho, reinterpret_cast<uintptr_t>(_ReturnAddress()), static_cast<void* const*>(_AddressOfReturnAddress()), args, 4);
    return realOrtho(out, w, h, zn, zf);
}
Matrix* WINAPI HookReflect(Matrix* out, const Plane* plane) {
    const float args[] = {plane ? plane->a : 0, plane ? plane->b : 0, plane ? plane->c : 0, plane ? plane->d : 0};
    Record(kReflect, reinterpret_cast<uintptr_t>(_ReturnAddress()), static_cast<void* const*>(_AddressOfReturnAddress()), args, 4);
    return realReflect(out, plane);
}
Plane* WINAPI HookPlaneTransform(Plane* out, const Plane* plane, const Matrix* m) {
    Record(kPlaneTransform, reinterpret_cast<uintptr_t>(_ReturnAddress()), static_cast<void* const*>(_AddressOfReturnAddress()), nullptr, 0);
    return realPlaneTransform(out, plane, m);
}
Matrix* WINAPI HookMultiply(Matrix* out, const Matrix* a, const Matrix* b) {
    Record(kMultiply, reinterpret_cast<uintptr_t>(_ReturnAddress()), static_cast<void* const*>(_AddressOfReturnAddress()), nullptr, 0);
    return realMultiply(out, a, b);
}

struct Target { const char* name; void* hook; void** real; };

bool SwapSlot(void** slot, void* replacement, void** original) {
    DWORD old = 0;
    if(!VirtualProtect(slot, sizeof(void*), PAGE_READWRITE, &old)) return false;
    *original = *slot;
    InterlockedExchangePointer(reinterpret_cast<PVOID volatile*>(slot), replacement);
    VirtualProtect(slot, sizeof(void*), old, &old);
    FlushInstructionCache(GetCurrentProcess(), slot, sizeof(void*));
    return true;
}

} // namespace

void InstallD3DXHooks() noexcept {
    const Host& host = GetHost();
    if(!host.isGame) return;
    const Target targets[] = {
        {"D3DXMatrixPerspectiveFovLH", reinterpret_cast<void*>(&HookFov), reinterpret_cast<void**>(&realFov)},
        {"D3DXMatrixPerspectiveOffCenterLH", reinterpret_cast<void*>(&HookOffCenter), reinterpret_cast<void**>(&realOffCenter)},
        {"D3DXMatrixOrthoLH", reinterpret_cast<void*>(&HookOrtho), reinterpret_cast<void**>(&realOrtho)},
        {"D3DXMatrixReflect", reinterpret_cast<void*>(&HookReflect), reinterpret_cast<void**>(&realReflect)},
        {"D3DXPlaneTransform", reinterpret_cast<void*>(&HookPlaneTransform), reinterpret_cast<void**>(&realPlaneTransform)},
        {"D3DXMatrixMultiply", reinterpret_cast<void*>(&HookMultiply), reinterpret_cast<void**>(&realMultiply)},
    };
    const auto base = reinterpret_cast<BYTE*>(host.imageBase);
    const auto nt = reinterpret_cast<IMAGE_NT_HEADERS32*>(base + reinterpret_cast<IMAGE_DOS_HEADER*>(base)->e_lfanew);
    const auto& directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if(!directory.VirtualAddress) { Log("d3dx hooks: no import directory"); return; }
    unsigned installed = 0;
    for(auto d = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + directory.VirtualAddress); d->Name; ++d) {
        if(_stricmp(reinterpret_cast<const char*>(base + d->Name), "d3dx9_30.dll") != 0) continue;
        if(!d->OriginalFirstThunk) { Log("d3dx hooks: d3dx9_30 import has no name table"); return; }
        auto names = reinterpret_cast<IMAGE_THUNK_DATA32*>(base + d->OriginalFirstThunk);
        auto slots = reinterpret_cast<void**>(base + d->FirstThunk);
        for(unsigned i = 0; names[i].u1.AddressOfData; ++i) {
            if(IMAGE_SNAP_BY_ORDINAL32(names[i].u1.Ordinal)) continue;
            const auto byName = reinterpret_cast<IMAGE_IMPORT_BY_NAME*>(base + names[i].u1.AddressOfData);
            for(const Target& target : targets) {
                if(strcmp(reinterpret_cast<const char*>(byName->Name), target.name) != 0 || *target.real) continue;
                if(SwapSlot(&slots[i], target.hook, target.real)) {
                    ++installed;
                    Log("d3dx hook: %s slot %p (was %p)", target.name, static_cast<void*>(&slots[i]), *target.real);
                }
            }
        }
    }
    Log("d3dx hooks: %u of %zu installed", installed, std::size(targets));
}

void ReportD3DX(const char* reason) noexcept {
    AcquireSRWLockShared(&siteLock);
    Log("---- D3DX call sites (%s): %u sites%s ----", reason, siteCount, siteOverflow ? ", table full" : "");
    for(unsigned i = 0; i < siteCount; ++i) {
        const Site& s = sites[i];
        char chain[128];
        FormatChain(s.chain, s.chainCount, chain, sizeof chain);
        if(s.kind == kPlaneTransform || s.kind == kMultiply) {
            Log("  %-23s caller %08x calls %llu chain [%s]", kKindNames[s.kind], unsigned(s.caller), s.calls, chain);
        } else {
            Log("  %-23s caller %08x calls %llu last (%g, %g, %g, %g, %g, %g) chain [%s]", kKindNames[s.kind],
                unsigned(s.caller), s.calls, s.args[0], s.args[1], s.args[2], s.args[3], s.args[4], s.args[5], chain);
        }
    }
    ReleaseSRWLockShared(&siteLock);
    LogFlush();
}

} // namespace rf1vr
