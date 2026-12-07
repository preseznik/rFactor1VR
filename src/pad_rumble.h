#pragma once

// Xbox controller rumble from rFactor's force feedback (pad_rumble.cpp, RF1VR_PAD_RUMBLE).
namespace rf1vr::rumble {
void Install() noexcept; // at the game's first Direct3DCreate9, before it opens its controllers
void Stop() noexcept;    // the motors off (the game is exiting)
void OnFrame() noexcept; // each Present, on the game thread: the telemetry for engine and braking rumble
}
