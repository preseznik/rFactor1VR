#pragma once
#include "common.h"

namespace rf1vr::neural {
// Desktop only, after Scene::Render and before the artistic filter and HUD.
bool Enabled() noexcept;
void Desktop(IDirect3DDevice9* device) noexcept;
void OnReset() noexcept;
}
