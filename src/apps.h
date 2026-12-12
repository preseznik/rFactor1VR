#pragma once
#include "common.h"
#include <string>
#include <vector>

namespace rf1vr::apps {
bool BlocksEscape() noexcept;
bool PointerOver() noexcept;
bool Message(UINT message, WPARAM key, LPARAM point) noexcept;
void BeginHud(IDirect3DDevice9* device) noexcept;
void BeforePresent(IDirect3DDevice9* device) noexcept;
void Draw(IDirect3DDevice9* device) noexcept;
void OnReset() noexcept;

// The same premultiplied picture is used by the game window and the OpenXR panel.
constexpr int Width = 460, Height = 438, Bar = 62, Side = 128, TextureWidth = Width + Side;
constexpr int AtlasWidth = 2*TextureWidth, AtlasHeight = 2*Height;
enum class Style { Caption, Text, Title, Grip, BarGraph, Rail, Thumb, Button, Active, Hover };
struct Item {
    int x, y, width, height;
    std::wstring label;
    Style style;
    bool operator==(const Item&) const = default;
};
struct Card {
    int width{}, height{}, mouseX{}, mouseY{};
    std::vector<Item> items;
    bool operator==(const Card&) const = default;
};
struct Picture {
    unsigned version{};
    int width{}, height{};
    float scale{1}, right{}, up{};
    std::vector<BYTE> pixels;
};
const Picture* Current() noexcept;
void Update(Card&& card, RECT destination, float scale = 1, float right = 0, float up = 0);
void Hide() noexcept;
}
