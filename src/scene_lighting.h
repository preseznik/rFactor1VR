#pragma once
#include "common.h"
#include "scene_hdr.h"

namespace rf1vr::lighting {

bool Requested() noexcept;
void HooksReady(bool ready) noexcept;
void Recording(IDirect3DDevice9* device, bool active) noexcept;
void Begin(IDirect3DDevice9* device, int eye) noexcept; // -1 desktop, 0/1 OpenXR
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
    const Change change = Prepare(device, buffered);
    if(device == hdr::pending && change != Change::Linear) hdr::Flush(device);
    if(!activeDevice) return D3DERR_INVALIDCALL; // a failed restore left an unknown target
    const HRESULT result = draw();
    if(change == Change::None) return result;
    const bool retry = Restore(device, change, result);
    if(retry && device == hdr::pending) hdr::Flush(device);
    // The extra caster draw went into a private texture. Keep the game's map current too.
    if(!activeDevice) return FAILED(result) ? result : D3DERR_INVALIDCALL;
    return retry || change == Change::Caster ? draw() : result;
}

} // namespace rf1vr::lighting
