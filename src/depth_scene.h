#pragma once
#include <cmath>
#include <cstring>
#include <initializer_list>

namespace rf1vr::stereo {

// Invert the translation of the game's rigid row-vector world-to-view matrix.
inline bool CameraOrigin(const float* view, float* origin) noexcept {
    if(!view) return false;
    for(int i = 0; i < 3; ++i) {
        const auto* row = view + 4*i;
        const float length = row[0]*row[0] + row[1]*row[1] + row[2]*row[2];
        const float position = -(row[0]*view[12] + row[1]*view[13] + row[2]*view[14]);
        if(!(length > .98f && length < 1.02f && std::abs(position) < 100000.f)) return false;
        origin[i] = position;
    }
    return true;
}

// Only close cameras get the VR near-clip adjustment. Swingman and other
// external views keep their real near plane for both rendering and depth sampling.
inline float EyeNear(float gameNear, float nearClip) noexcept {
    return gameNear < .5f && gameNear > nearClip ? nearClip : gameNear;
}

// The game can build the main camera projection several times in a single pass.
// Keep the exact unmodified world range when a draw temporarily biases both planes.
struct DepthScene {
    const void* camera{};
    float matrix[16]{};
    float nearZ{}, farZ{};
    bool cleared{}, invalid{};

    void World(const void* view, const float* m, float zn, float zf, float effectiveNear) noexcept {
        if(invalid) return;
        // The caller already excludes sky and auxiliary views. A valid world
        // projection can start at 0.5 m or farther, including its biased passes.
        if(!(zn > 0 && zf > zn && std::isfinite(zf) && effectiveNear > 0 && effectiveNear <= zn &&
             m[0] > 0 && m[5] > 0 && m[10] >= 1 && m[11] == 1 && m[14] < 0 && m[15] == 0) ||
           m[1] != 0 || m[2] != 0 || m[3] != 0 || m[4] != 0 || m[6] != 0 || m[7] != 0 || m[12] != 0 || m[13] != 0) {
            invalid = true;
            return;
        }
        for(int i : {0, 5, 8, 9, 10, 14})
            if(!std::isfinite(m[i])) { invalid = true; return; }
        const float scale = zf / (zf - effectiveNear);
        if(std::abs(m[10] - scale) > 1e-6f || std::abs(m[14] + effectiveNear * scale) > 1e-6f) {
            invalid = true;
            return;
        }
        if(camera) {
            const float dn = zn - nearZ, df = zf - farZ;
            // The ordinary decal pass shifts the near plane by 0.4 mm. The
            // additional night pass uses 0.8 mm with the same 1 cm far bias.
            // Round that bias at the track's far distance before comparing.
            // On Targa Florio (10,000,000 m) it disappears entirely in a float.
            const float expectedFar = farZ + std::copysign(.01f,dn);
            const bool bias = (std::abs(std::abs(dn) - .0004f) < 1e-6f ||
                               std::abs(std::abs(dn) - .0008f) < 1e-6f) &&
                              std::abs(zf - expectedFar) < .001f;
            if(view != camera || m[0] != matrix[0] || m[5] != matrix[5] || m[8] != matrix[8] || m[9] != matrix[9] ||
               (!bias && (dn != 0 || df != 0 || m[10] != matrix[10] || m[14] != matrix[14]))) {
                invalid = true;
                return;
            }
            if(dn >= 0) return;
        }
        camera = view;
        nearZ = zn;
        farZ = zf;
        std::memcpy(matrix, m, sizeof matrix);
    }

    const float* Projection() const noexcept { return camera && cleared && !invalid ? matrix : nullptr; }
};

} // namespace rf1vr::stereo
