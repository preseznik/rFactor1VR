#pragma once
#include "common.h"

namespace rf1vr {
void InstallVideoMode() noexcept;
void DetectFullscreenMode(IDirect3D9* api) noexcept;
void ApplyVideoSamples(IDirect3D9* api, UINT adapter, D3DDEVTYPE deviceType, D3DPRESENT_PARAMETERS* params) noexcept;
void ApplyWindowedVideo(D3DPRESENT_PARAMETERS* params) noexcept;
bool ManagedWindowedVideo() noexcept;
bool PresentWindow(IDirect3DDevice9* device) noexcept;
void ResetWindowPresent() noexcept;
bool BlocksVideoSetup(const char* application, const char* command) noexcept;
}
