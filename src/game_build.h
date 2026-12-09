#pragma once
#include <cstdint>

// Builds of rFactor.exe the mod knows. Every game address the mod uses is listed per build, each
// code address with the bytes that must be found there before anything is hooked or called. An
// unknown build runs unmodified; on a known build, a feature whose addresses are not known for it
// (zero) or whose bytes differ stays off.
namespace rf1vr::build {

enum Id : int {
    // Steam app 339790, depot 339791, build 542625: rFactor 1.255 rebuilt in 2015, SteamStub v3
    // x86 wrapped, large address aware. .text is encrypted on disk and unpacked at start.
    Steam1255,
    // rFactor 1.255 as released in 2007 (boxed and ISI store copies): built 2007-08-21, not
    // wrapped, not large address aware. A different compile: no code shares an address with Steam's.
    Retail1255,
    Count
};

struct KnownBuild {
    const char* sha256;
    const char* name;
};

// Both: ImageBase 0x400000, no relocations.
inline constexpr KnownBuild kKnownBuilds[Count] = {
    {"84cb37a9e8e63abaf057af6e4aa2011125a9e915bfbe1f160afc2da0d19d1466", "Steam 1.255"},
    {"0d7e79b03036952175fbbf1a4fd81e7347e2e207815389a02d096533830686c7", "1.255 (2007)"},
};

// Steam build's dedicated server. Not wrapped; used for static analysis only.
inline constexpr char kDedicatedSha256[] = "51b40f64d131852513bfe6a4f0261af71bc78015804811e523472eae7c8f0190";

// Game data several modules read. Zero: not known for the build (what reads it stays off).
struct Globals {
    uintptr_t gameState; // int: 2 the menus, 4 loading a session, 5 a session on the track, 7 shutting down
    uintptr_t paused;    // byte: the session is paused
    uintptr_t monitorUp; // byte: the monitor page is up (not in the car)
    uintptr_t scene;     // the 3D scene object's pointer
};
inline constexpr Globals kGlobals[Count] = {
    {.gameState = 0x779A0C, .paused = 0x779A1C, .monitorUp = 0x855E40, .scene = 0x77A990},
    // 1.255 (2007): the game-state object 0x986960 (+4 the state, +0x14 the pause flag), the UI object
    // 0xA7728C (+8 the monitor flag) and the scene pointer, each read by the same code as Steam's.
    {.gameState = 0x986964, .paused = 0x986974, .monitorUp = 0xA77294, .scene = 0x99442C},
};

// A code address and the bytes expected there: hex pairs, spaces between them ignored, "??" any byte.
struct Site {
    uintptr_t at;
    const char* bytes;
};

// The game's bytes at site.at match (false for an unknown site, at 0, or one outside the image).
bool Matches(const Site& site) noexcept;
// The same check for several sites; logs the first that differs, with `what`.
bool MatchesAll(const char* what, const Site* sites, unsigned count) noexcept;
template <unsigned N> bool MatchesAll(const char* what, const Site (&sites)[N]) noexcept {
    return MatchesAll(what, sites, N);
}

} // namespace rf1vr::build
