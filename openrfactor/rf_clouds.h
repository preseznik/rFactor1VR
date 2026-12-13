/* Shared rendering presets. Keep the saved weather IDs 0..4 stable. */
#pragma once
#include <math.h>

typedef struct RfCloudControls {
    int coverage, density, altitude, wind, quality;
} RfCloudControls;
typedef struct RfCloudPreset {
    float low, middle, high, thickness, height, kind, sunDegrees;
} RfCloudPreset;
enum { RF_SKY_GOLDEN = 8, RF_SKY_NIGHT = 11, RF_SKY_COUNT = 12, RF_SKY_AUTO = -2 };
static const RfCloudPreset rf_cloud_presets[RF_SKY_COUNT] = {
    {0,0,0,1,1,0,0}, {0,0,0,1,1,0,0},                    /* Original, clear */
    {.51f,.28f,.22f,1,1,.46f,0},                          /* Broken clouds */
    {.97f,.72f,.24f,1.35f,.86f,.86f,0},                   /* Overcast */
    {.50f,.32f,.25f,1,1,.54f,0},                          /* Changing */
    {.30f,.08f,.12f,.88f,1.18f,.24f,0},                   /* Fair weather */
    {.04f,.04f,.83f,.72f,1.38f,.16f,0},                   /* High cirrus */
    {.79f,.70f,.41f,1.62f,.72f,.12f,0},                   /* Approaching storm */
    {.25f,.19f,.43f,.85f,1.12f,.34f,7},                   /* Golden hour */
    {.48f,.32f,.52f,1.08f,1,.40f,1.5f},                   /* Sunset through broken clouds */
    {.29f,.22f,.62f,.90f,1.22f,.60f,-5},                  /* Blue hour */
    {.36f,.16f,.18f,.85f,1.10f,.52f,-24}                  /* Moonlit night */
};

/* Solve the descending crossing of bias + sin(t)*s + cos(t)*c. At polar
   latitudes use the nearest reachable elevation. Nothing sets the race clock. */
static inline int rf_cloud_time(int mode, float bias, float s, float c) {
    if (mode == RF_SKY_NIGHT) return 0;
    float target = sinf(rf_cloud_presets[mode].sunDegrees * .017453293f);
    float amplitude = sqrtf(s*s+c*c);
    if (amplitude < .0001f) return 1080;
    float angle = atan2f(s,c) + acosf(fminf(1.f,fmaxf(-1.f,(target-bias)/amplitude)));
    return ((int)lroundf(angle * 229.183118f) + 1440) % 1440;
}
