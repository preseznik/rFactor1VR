#pragma once

#include <windows.h>

namespace rf1vr::chase {
void Install() noexcept;
void UpdateCursor() noexcept;
bool HandleMouse(HWND window, UINT message, WPARAM wParam, LPARAM lParam) noexcept;
}
