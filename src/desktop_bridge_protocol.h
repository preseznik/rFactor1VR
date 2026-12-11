#pragma once
#include <windows.h>
#include <cstdint>
#include <cstddef>
#include <cwchar>

namespace rf1vr::bridge {
constexpr uint32_t Magic=0x42314652; // RF1B
constexpr uint32_t Version=4; // 4: the renderer can invalidate helper history after a missed frame.
enum class Status : LONG { Starting, Ready, Failed, Stopped };
// DLSS 5 Neural Rendering look, read by the helper before each frame.
struct NeuralSettings {
    int32_t style{1};      // NGX DLSSNR.Style: 1 Natural, 0 Standard, 2 Cinematic (changing it recreates the feature).
    int32_t passes{1};     // 1..3; later passes take the previous pass's output.
    float intensity{1};    // 0..2, first pass.
    float tone{1};         // Local tone, 0..2, first pass (later passes use 0).
    float structure{1};    // Local detail, 0..2, first pass (later passes cap it at 1).
    float mix{1};          // 0..1 blend from the original frame to the processed one.
    int32_t resolution{100}; // 50..100: processing resolution in percent (of the edges when foveated).
    int32_t foveation{0};    // 0 off, or 30..80: centre width/height in percent, processed at full resolution.
};

// Fixed-width, pointer-free ABI shared by the Win32 proxy and x64 helper.
// Auto-reset request/completion events transfer ownership of this record.
struct alignas(8) Shared {
    uint32_t magic{Magic}, version{Version}, bytes{sizeof(Shared)}, parent{};
    LUID adapter{};
    uint32_t width{}, height{}, format{}, resetHistory{};
    uint64_t inputHandle{}, outputHandle{}, requested{}, completed{};
    volatile LONG status{static_cast<LONG>(Status::Starting)};
    LONG error{};
    NeuralSettings neural{};
};
static_assert(sizeof(Shared)==112 && offsetof(Shared,requested)==56 && offsetof(Shared,neural)==80);
// The same rules the helper applies, shared so both sides agree.
inline NeuralSettings Clamped(NeuralSettings s) {
    const auto clamp=[](float v,float lo,float hi){return v!=v?lo:v<lo?lo:v>hi?hi:v;};
    s.style=s.style==0||s.style==2?s.style:1;
    s.passes=s.passes<1?1:s.passes>3?3:s.passes;
    s.intensity=clamp(s.intensity,0,2);s.tone=clamp(s.tone,0,2);s.structure=clamp(s.structure,0,2);s.mix=clamp(s.mix,0,1);
    s.resolution=s.resolution<50?50:s.resolution>100?100:s.resolution;
    s.foveation=s.foveation<=0?0:s.foveation<30?30:s.foveation>80?80:s.foveation;
    return s;
}
// Shared by the live renderer environment and the still-image command line.
inline bool ParseLook(const wchar_t* csv, NeuralSettings& s) {
    // Style, strength, tone, detail, passes, mix, resolution and foveation.
    const int low[]  = {0,0,0,0,1,0,50,0};
    const int high[] = {2,200,200,200,3,100,100,80};
    int values[8]{};
    for(int i=0;i<8;++i) {
        wchar_t* end{};
        long value=wcstol(csv,&end,10);
        if(csv==end || *end!=(i==7?0:L',') || value<low[i] || value>high[i]) return false;
        values[i]=value;
        csv=end+1;
    }
    if(values[7] && values[7]<30) return false;
    s={values[0],values[4],values[1]/100.f,values[2]/100.f,values[3]/100.f,values[5]/100.f,values[6],values[7]};
    return true;
}
inline bool Valid(const Shared& s) {
    return s.magic==Magic && s.version==Version && s.bytes==sizeof(Shared) &&
        s.width && s.height && s.width<=8192 && s.height<=8192 &&
        s.inputHandle && s.outputHandle;
}
}
