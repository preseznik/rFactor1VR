#pragma once
#include "common.h"

namespace rf1vr::depth_effects {
bool Enabled() noexcept;
void ObserveRear(IDirect3DDevice9* device, UINT width, UINT height, const float* view, const float* projection) noexcept;
void FinishRear(IDirect3DDevice9* device, unsigned eye, bool reuse) noexcept;
void Camera(unsigned eye, const float* view, const float* drivingView = nullptr) noexcept;
void Desktop(IDirect3DDevice9* device, IDirect3DSurface9* back, IDirect3DSurface9* depth, const float* projection) noexcept;
void Stereo(IDirect3DDevice9* device, IDirect3DTexture9* left, IDirect3DSurface9* leftDepth, const float* leftProjection,
            IDirect3DTexture9* right, IDirect3DSurface9* rightDepth, const float* rightProjection) noexcept;
void OnReset() noexcept;
}
