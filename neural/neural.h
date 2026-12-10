#pragma once
#include "../src/desktop_bridge_protocol.h"
#include <cstdio>
#include <filesystem>

// Serves frames through DLSS 5 Neural Rendering until stopped. The runtime folder
// holds the player's nvngx_dlssnr.dll; the caller shim sits next to this helper.
int RunNeural(rf1vr::bridge::Shared& shared,HANDLE request,HANDLE done,HANDLE stop,const std::filesystem::path& runtime,FILE* log);
int RunStill(const wchar_t* runtime,const wchar_t* input,const wchar_t* output,const rf1vr::bridge::NeuralSettings& settings,FILE* log);
void ProcessStill(const wchar_t* runtime,BYTE* bgra,UINT width,UINT height,const rf1vr::bridge::NeuralSettings& settings,FILE* log);
