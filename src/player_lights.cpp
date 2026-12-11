#include "player_lights.h"
#include "common.h"

namespace rf1vr::lights {
namespace {

// The player pointer used by the game's telemetry addresses a vehicle slot. The
// physics object starts four bytes into that slot. Its update copies the switch
// (+3CBA) to the effective flag (+17A9) checked by the night-driving rule.
struct Game {
    uintptr_t active, player, vehicles;
    build::Site checks[3]; // player predicate, slot selection, effective flag write
};
constexpr Game kGame[build::Count] = {
    { // Steam 1.255
        0x7783DD, 0x877764, 0x877990, {
            {0x401220, "80 3D DD 83 77 00 00 74 1F A1 64 77 87 00 85 C0 74 16 8B 80 B4 1F 00 00 83 F8 FF 74 0B 83 F8 02"},
            {0x45C674, "69 C9 48 5F 00 00 81 C1 90 79 87 00 89 0D 64 77 87 00"},
            {0x5D200D, "8A 8B BA 3C 00 00 88 8B A9 17 00 00"},
        },
    },
    { // 1.255 (2007)
        0x6F3805, 0x71528C, 0x7154C0, {
            {0x4011F0, "80 3D 05 38 6F 00 00 74 1F A1 8C 52 71 00 85 C0 74 16 8B 80 B4 1F 00 00 83 F8 FF 74 0B 83 F8 02"},
            {0x44BE24, "69 C9 48 5F 00 00 81 C1 C0 54 71 00 89 0D 8C 52 71 00"},
            {0x58522A, "8A 8B BA 3C 00 00 88 8B A9 17 00 00"},
        },
    },
};

const Game* CheckedGame() noexcept {
    const Game* game = ForBuild(kGame);
    return game && build::MatchesAll("player headlights", game->checks) ? game : nullptr;
}

} // namespace

int State() noexcept {
    static const Game* const game = CheckedGame();
    if(!game) return -1;
    const auto* globals = ForBuild(build::kGlobals);
    if(*reinterpret_cast<const int*>(globals->gameState) != 5 ||
       *reinterpret_cast<const BYTE*>(globals->monitorUp) || !*reinterpret_cast<const BYTE*>(game->active)) return -1;

    // Only accept a complete slot in the game's fixed vehicle array. Never
    // dereference a null, stale heap or spectator pointer as a player vehicle.
    constexpr uintptr_t stride = 0x5F48, slots = 105;
    const uintptr_t vehicle = *reinterpret_cast<const uintptr_t*>(game->player);
    const uintptr_t offset = vehicle - game->vehicles;
    if(offset >= slots * stride || offset % stride) return -1;
    const int mode = *reinterpret_cast<const int*>(vehicle + 0x1FB4);
    if(mode == -1 || mode == 2) return -1;
    const BYTE flag = *reinterpret_cast<const BYTE*>(vehicle + 4 + 0x17A9);
    return flag <= 1 ? flag : -1;
}

} // namespace rf1vr::lights
