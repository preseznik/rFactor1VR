#pragma once
#include "common.h"
#include <wrl/client.h>

namespace rf1vr::filters {
struct Atmospherics {
    float x{}, y{}, z{}, rays{}, length{}, falloff{}, glow{}, amount{}, horizon{}, desaturate{}, height{}, warmth{};
    float windX{}, windZ{}, clouds{}, obscured{};
};
// Directional RGB multiplier, shared by the two eyes even with the Original filter.
const float* Sunlight() noexcept;
int SkyMinutes() noexcept;
int TrackMinutes() noexcept; // -1 if the track clock is unavailable.
float DayShift() noexcept;
Atmospherics Sky() noexcept;
bool UsesDepth() noexcept;
bool CanSwitch() noexcept;
unsigned Count() noexcept;
unsigned Selected() noexcept;
const char* Name(unsigned index) noexcept;
void Choose(unsigned index) noexcept;
// 64 x 32 RGBA8 samples per eye. A frame is consumed only when its GPU fence has passed.
struct Control { const wchar_t* label; int value, min, max; };
Control Adjustment(unsigned index,bool night) noexcept;
void Adjust(unsigned index,bool night,int direction) noexcept;
void Revert(bool undo) noexcept;
bool IsNight() noexcept;
void Save(unsigned action) noexcept;
const wchar_t* SaveStatus() noexcept;
bool HistogramDisplay(float& ev,float (&bins)[24]) noexcept;
bool MayMeter() noexcept;
bool Metering() noexcept;
unsigned MeterGeneration() noexcept;
void MeterFrame(const BYTE* grid, unsigned eyes) noexcept;
void View(float u, float v, float facing, int lamps) noexcept;
bool MayUseShafts() noexcept;
bool MayDesaturate() noexcept;
bool Required() noexcept; // Install the scene hook even when live switching starts on Original.
void Update() noexcept;   // Once per cockpit frame before either eye.
bool Enabled() noexcept;
void Desktop(IDirect3DDevice9* device) noexcept;
void Stereo(IDirect3DDevice9* device,
            Microsoft::WRL::ComPtr<IDirect3DTexture9>& left, Microsoft::WRL::ComPtr<IDirect3DSurface9>& leftSurface,
            Microsoft::WRL::ComPtr<IDirect3DTexture9>& right, Microsoft::WRL::ComPtr<IDirect3DSurface9>& rightSurface) noexcept;
void OnReset() noexcept;
}
