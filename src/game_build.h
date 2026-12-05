#pragma once

// Builds of rFactor.exe the mod knows. Every game address the mod uses must be listed per build,
// each with the original bytes that are checked before anything is hooked. An unknown build
// runs unmodified.
namespace rf1vr::build {

struct KnownBuild {
    const char* sha256;
    const char* name;
};

inline constexpr KnownBuild kKnownBuilds[] = {
    // Steam app 339790, depot 339791, build 542625. rFactor 1.255, SteamStub v3 x86 wrapped,
    // ImageBase 0x400000, no relocations. .text is encrypted on disk and unpacked at start.
    {"84cb37a9e8e63abaf057af6e4aa2011125a9e915bfbe1f160afc2da0d19d1466", "Steam 1.255"},
};

// Same build's dedicated server. Not wrapped; used for static analysis only.
inline constexpr char kDedicatedSha256[] = "51b40f64d131852513bfe6a4f0261af71bc78015804811e523472eae7c8f0190";

} // namespace rf1vr::build
