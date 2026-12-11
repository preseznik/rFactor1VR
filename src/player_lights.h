#pragma once

namespace rf1vr::lights {

// The local car's effective headlights. 1 on, 0 off, -1 when unavailable.
int State() noexcept;

} // namespace rf1vr::lights
