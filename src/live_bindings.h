#pragma once
#include <string>

namespace rf1vr::bindings {

// Apps UI. The action list is immutable once loaded. Nothing is persisted.
unsigned Count() noexcept;
const wchar_t* Name(unsigned index) noexcept;
std::wstring Key(unsigned index);
std::wstring Status();
bool Capturing() noexcept;
bool BlocksKey(unsigned vk) noexcept;
void Capture(unsigned index) noexcept;
void Cancel() noexcept;
void Reset(unsigned index) noexcept;
void ResetAll() noexcept;

// Input filter. A zero event result means drop it. Peeking must never consume a press.
void Start() noexcept;
void FilterState(unsigned char* state, void (*maskPanel)(unsigned char*)) noexcept;
unsigned FilterEvent(unsigned dik, bool down, bool peek, unsigned timestamp = 0) noexcept;

} // namespace rf1vr::bindings
