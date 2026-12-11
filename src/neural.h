#pragma once
#include "common.h"
#include "desktop_bridge_protocol.h"

namespace rf1vr::neural {
// Desktop only, after Scene::Render and before the artistic filter and HUD.
bool Enabled() noexcept;
bool Transport() noexcept;
bridge::NeuralSettings& Look() noexcept;
bool& Bypass() noexcept;
void Desktop(IDirect3DDevice9* device) noexcept;
void OnReset() noexcept;
}
