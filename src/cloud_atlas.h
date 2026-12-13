#pragma once
#include "common.h"

extern "C" IMAGE_DOS_HEADER __ImageBase;
namespace rf1vr::cloud {
constexpr unsigned Size = 1024, Levels = 11;
inline const BYTE* Pixels() {
    HMODULE self = reinterpret_cast<HMODULE>(&__ImageBase);
    HRSRC res = FindResourceW(self,MAKEINTRESOURCEW(101),MAKEINTRESOURCEW(10));
    if(!res || SizeofResource(self,res) != (Size*Size*4-1)/3*4) return nullptr;
    return static_cast<const BYTE*>(LockResource(LoadResource(self,res)));
}
struct Params {
    float altitude, density, middle, high, quality, texture, kind, moon;
};
inline Params Settings(bool texture) {
    const auto& c = Effects();
    const auto& p = rf_cloud_presets[c.weather];
    float scale = c.clouds.coverage * .01f;
    return {p.height*c.clouds.altitude*.01f, p.thickness*c.clouds.density*.01f,
            p.middle*scale,p.high*scale,float(c.clouds.quality),texture ? 1.f : 0.f,p.kind,
            c.weather == RF_SKY_NIGHT ? 1.f : 0.f};
}
}
