#pragma once
#include "common.h"

struct ID3D12Device;
struct ID3D12CommandQueue;

namespace rf1vr {
bool PrepareDesktop(HMODULE d3d9, IUnknown** device, IUnknown** queue) noexcept;
HRESULT RenderQueue(ID3D12Device* device, ID3D12CommandQueue** queue) noexcept;
void InstallVideoMode() noexcept;
void DetectFullscreenMode(IDirect3D9* api) noexcept;
void ApplyVideoSamples(IDirect3D9* api, UINT adapter, D3DDEVTYPE deviceType, D3DPRESENT_PARAMETERS* params) noexcept;
void ApplyWindowedVideo(D3DPRESENT_PARAMETERS* params) noexcept;
bool ManagedWindowedVideo() noexcept;
bool PresentWindow(IDirect3DDevice9* device) noexcept;
void ResetWindowPresent() noexcept;
bool BlocksVideoSetup(const char* application, const char* command) noexcept;
}
