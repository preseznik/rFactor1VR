#pragma once
#include "common.h"
#include "scene_hdr.h"

namespace rf1vr::lighting {

bool Requested() noexcept;
void HooksReady(bool ready) noexcept;
void Recording(IDirect3DDevice9* device, bool active) noexcept;
void Begin(IDirect3DDevice9* device, int eye, IDirect3DSurface9* output) noexcept; // -1 desktop, 0/1 OpenXR
void End() noexcept;
IDirect3DSurface9* SurfaceMask(unsigned eye) noexcept;
inline bool bindingMask{};
void View(const BYTE* view, unsigned bits, uintptr_t caller) noexcept;
void Target(IDirect3DSurface9* target) noexcept;
void Cleared(IDirect3DDevice9* device, DWORD count, DWORD flags, D3DCOLOR colour) noexcept;
void OnReset() noexcept;

// The disabled path and everything outside the game world bypass the draw checks.
inline IDirect3DDevice9* activeDevice{};
enum class Change { None, Diffuse, Linear, Caster, Receiver };
Change Prepare(IDirect3DDevice9* device, bool buffered) noexcept;
bool Restore(IDirect3DDevice9* device, Change change, HRESULT result) noexcept;

template<class Draw>
HRESULT Submit(IDirect3DDevice9* device, bool buffered, Draw draw) {
    if(device != activeDevice) return draw();
    const bool world = hdr::WorldDraw(device);
    const Change change = Prepare(device, buffered);
    if(!activeDevice) return D3DERR_INVALIDCALL; // a failed restore left an unknown target
    auto submit = [&](bool linear) {
        if(world) hdr::BeforeDraw(device,linear);
        const HRESULT hr = draw();
        if(world) hdr::AfterDraw(device);
        return hr;
    };
    const HRESULT result = submit(change==Change::Linear);
    if(change == Change::None) return result;
    const bool retry = Restore(device, change, result);
    // The extra caster draw went into a private texture. Keep the game's map current too.
    if(!activeDevice) return FAILED(result) ? result : D3DERR_INVALIDCALL;
    if(retry) return submit(false);
    return change == Change::Caster ? draw() : result;
}

} // namespace rf1vr::lighting
