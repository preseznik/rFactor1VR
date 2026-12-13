#pragma once
#include "common.h"

namespace rf1vr::hdr {
// Only the main scene between its world clear and the pre-HUD resolve.
inline IDirect3DDevice9* pending{};
void Begin(int eye, IDirect3DSurface9* output) noexcept;
void Cleared(IDirect3DDevice9* device, DWORD colour, const D3DRECT* area) noexcept;
IDirect3DSurface9* Route(IDirect3DSurface9* target) noexcept;
bool IsLayer(IDirect3DSurface9* target) noexcept;
bool Bound(IDirect3DDevice9* device) noexcept;
bool WorldDraw(IDirect3DDevice9* device) noexcept;
void BeforeDraw(IDirect3DDevice9* device, bool linear) noexcept;
void AfterDraw(IDirect3DDevice9* device) noexcept;
void End(IDirect3DDevice9* device) noexcept;
bool Ready(unsigned eye) noexcept;
bool Failed() noexcept;
IDirect3DSurface9* DesktopInput(IDirect3DSurface9* normal) noexcept;
IDirect3DTexture9* EyeInput(unsigned eye, IDirect3DTexture9* normal) noexcept;
void Resolve(IDirect3DDevice9* device, unsigned eye, bool inside = false) noexcept;
IDirect3DSurface9* Read(IDirect3DDevice9* device, IDirect3DSurface9* source, bool inside) noexcept;
DWORD LinearColour(DWORD colour) noexcept;
void OnReset() noexcept;
}
