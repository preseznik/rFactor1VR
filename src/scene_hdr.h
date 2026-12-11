#pragma once
#include "common.h"

// Desktop only. Accumulate adjacent supported opaque draws in linear FP16 with
// the game's depth, then resolve before a legacy draw, target change or scene end.
namespace rf1vr::hdr {
inline IDirect3DDevice9* pending{};
bool IsLayer(IDirect3DSurface9* target) noexcept;
bool Start(IDirect3DDevice9* device) noexcept;
float Marker() noexcept;
void AfterDraw(IDirect3DDevice9* device) noexcept;
void Flush(IDirect3DDevice9* device) noexcept;
void End(IDirect3DDevice9* device) noexcept;
void OnReset() noexcept;
}
