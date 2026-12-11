#pragma once
#include "common.h"

// Draws the main 3D scene once per eye (Steam 1.255). See stereo.cpp.
//   - VR (RF1VR_VR): in the cockpit, each eye goes into the VR module's eye targets with the
//     OpenXR head pose and field of view (Phase 1).
//   - RF1VR_STEREO_TEST=1|2: the Gates 4-5 harness (identical / IPD-separated eyes into the back
//     buffer, compared on timed shots).
namespace rf1vr::stereo {

void Install() noexcept;                                         // at game code ready
bool Cockpit() noexcept;

// Hooks elsewhere call these (all on the game thread).
void BeforeViewUpdate(BYTE* view, unsigned bits) noexcept;       // around 0x5FCB40
void AfterViewUpdate(BYTE* view, unsigned bits) noexcept;
void AfterBuildProjection(BYTE* view, float* projection) noexcept; // after 0x5FA0A0 built it
const float* EyeProjection(int index) noexcept; // current VR world projection, null on unsupported or ambiguous passes
bool WorldTarget(IDirect3DDevice9* device) noexcept; // validated main camera, target, depth and full viewport
bool WorldOrigin(float* origin) noexcept;
// IDirect3DDevice9 arguments, swapped for the eye's own during an eye pass.
IDirect3DSurface9* FilterRenderTarget(DWORD index, IDirect3DSurface9* surface) noexcept;
IDirect3DSurface9* FilterDepth(IDirect3DSurface9* surface) noexcept;
const D3DVIEWPORT9* FilterViewport(const D3DVIEWPORT9* viewport, D3DVIEWPORT9& scratch) noexcept;
const D3DRECT* FilterClearRects(DWORD count, const D3DRECT* rects, D3DRECT (&scratch)[8], DWORD flags, float z) noexcept; // null result: whole target

void OnTimedShot(IDirect3DDevice9* device, unsigned frameNumber) noexcept; // render thread, Present
void OnReset() noexcept;                                         // before IDirect3DDevice9::Reset

} // namespace rf1vr::stereo
