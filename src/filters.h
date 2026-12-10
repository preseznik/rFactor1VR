#pragma once
#include "common.h"
#include <wrl/client.h>

namespace rf1vr::filters {
bool Enabled() noexcept;
void Desktop(IDirect3DDevice9* device) noexcept;
void Stereo(IDirect3DDevice9* device,
            Microsoft::WRL::ComPtr<IDirect3DTexture9>& left, Microsoft::WRL::ComPtr<IDirect3DSurface9>& leftSurface,
            Microsoft::WRL::ComPtr<IDirect3DTexture9>& right, Microsoft::WRL::ComPtr<IDirect3DSurface9>& rightSurface) noexcept;
void OnReset() noexcept;
}
