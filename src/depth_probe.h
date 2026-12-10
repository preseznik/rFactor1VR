#pragma once
#include "common.h"

struct ID3D12Device;
struct ID3D12CommandQueue;
struct IDirect3DDevice9On12;

// RF1VR_DEPTH_PROBE=1: synchronous diagnostics at selected stereo frames on the render thread.
namespace rf1vr::depth_probe {

void BeginFrame(unsigned frame, unsigned submitted) noexcept;
void Projection(int eye, const float* matrix, bool sky, float nearZ, float farZ) noexcept;
void Clear(int eye, DWORD rects, float z) noexcept;
void Viewport(int eye, const D3DVIEWPORT9& viewport) noexcept;
void Capture(IDirect3DDevice9On12* interop, ID3D12Device* device, ID3D12CommandQueue* queue,
             IDirect3DSurface9* left, IDirect3DSurface9* right) noexcept;

} // namespace rf1vr::depth_probe
