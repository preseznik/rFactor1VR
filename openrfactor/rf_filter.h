/* SPDX-License-Identifier: GPL-3.0-or-later */
#pragma once
#include "rf_clouds.h"
/* Same numeric order as FilterLook.RendererValues. */
enum RfField {
    RF_Brightness, RF_Contrast, RF_Saturation, RF_Gamma, RF_Temperature, RF_Red, RF_Green,
    RF_Blue, RF_Tint, RF_Sharpness, RF_Bloom, RF_Threshold, RF_Spread, RF_Bias,
    RF_Auto, RF_Target, RF_MinEV, RF_MaxEV, RF_Speed, RF_Darken, RF_Centre,
    RF_Protect, RF_Knee, RF_Halo, RF_Glare, RF_GlowWarmth, RF_Filmic, RF_Black,
    RF_White, RF_Vignette, RF_Operator, RF_Toe, RF_Shoulder, RF_Midpoint, RF_Bleach,
    RF_MeterWidth, RF_MeterHeight, RF_MeterX, RF_MeterY, RF_AdaptGamma, RF_AdaptContrast, RF_AdaptSaturation,
    RF_DawnEV, RF_NoonEV, RF_DuskEV, RF_NightEV, RF_Star, RF_StarLength, RF_Ghost,
    RF_Ring, RF_Dirt, RF_GlowResponse, RF_StarBlades, RF_Rays, RF_RayLength, RF_RayFalloff,
    RF_SunGlow, RF_Atmosphere, RF_Horizon, RF_Desaturate, RF_HeightFog, RF_RayWarmth, RF_Histogram,
    RF_TrimLow, RF_TrimHigh, RF_Cockpit, RF_ExcludeSky, RF_Stability, RF_TunnelIn, RF_TunnelOut,
    RF_NightGuard, RF_Adaptive, RF_SunEV, RF_CloudEV, RF_ShadeEV, RF_CloudWarmth, RF_WetContrast,
    RF_LampBloom, RF_SunBleach, RF_DawnWarmth, RF_NoonWarmth, RF_DuskWarmth, RF_NightWarmth, RF_DawnSaturation,
    RF_NoonSaturation, RF_DuskSaturation, RF_NightSaturation, RF_DawnContrast, RF_NoonContrast, RF_DuskContrast, RF_NightContrast,
    RF_DawnBloom, RF_NoonBloom, RF_DuskBloom, RF_NightBloom, RF_DawnHaze, RF_NoonHaze, RF_DuskHaze,
    RF_NightHaze, RF_Rotation, RF_Softness, RF_Dispersion, RF_Anamorphic, RF_Diffusion, RF_Halation,
    RF_SunFlare, RF_Grain, RF_Aberration, RF_Distortion, RF_FilmicContrast,
    RF_Count
};
extern float rf_values[RF_Count], rf_curves[2][5], rf_daylight;
extern unsigned rf_atlas;
extern int rf_dimension, rf_active, rf_panel;
void rf_filter_timing(unsigned frames, unsigned long long ns);
extern unsigned rf_meter_generation;
extern float rf_meter_visibility;
int rf_meter_requested(void);
void rf_meter_update(const float *bins, const float *adapt);
enum RfMaterial { RM_ON, RM_ASPHALT, RM_PAINT, RM_ENV, RM_SUN, RM_GRAIN, RM_METAL, RM_REFLECT, RM_WET, RM_HEAD, RM_AUTO_LIGHTS, RM_NIGHT, RM_EMISSIVE, RM_COUNT };
extern int rf_mat[RM_COUNT], rf_pos[7], rf_sky_reflections;
typedef struct RfNeuralLook {
    int strength, tone, detail, blend, pipeline, bypass;
} RfNeuralLook;
extern RfNeuralLook rf_neural;
extern unsigned rf_neural_revision;
extern int rf_neural_state, rf_neural_ms10;
extern unsigned rf_neural_fresh, rf_neural_reused, rf_neural_skipped;
typedef struct RfWeather {
    int mode, minutes, layered, scattering, shadows, dry;
    RfCloudControls clouds;
} RfWeather;
extern RfWeather rf_weather;
int rf_visual_minutes(void);
typedef struct RfDepthProfile { int density, start, half_distance, colour, ao_range, ao_steps; } RfDepthProfile;
extern RfDepthProfile rf_depth_profile;
float rf_visual_clouds(float original);
float rf_visual_rain(void);
float rf_visual_wet(void);
float rf_darkness(void);
int rf_automatic_headlights(void);
int rf_app_visible(void);
extern int rf_monitored_command, rf_replay_stereo;
void rf_drive_keys(unsigned char keys[256]);
int rf_key_allowed(int key);
const char *rf_key_label(int key);
void rf_filter_input(int *escape);
void rf_filter_draw(void);
void rf_filter_sun(float height, int valid, int rising);
void rf_filter_conditions(float cloud, float sunlight, float facing, float wet, int lamps);
