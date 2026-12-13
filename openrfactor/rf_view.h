/* SPDX-License-Identifier: GPL-3.0-or-later */
#pragma once
void race_rf_track_day(void);
extern int rf_chase_pointer;
int race_chase_input(int rx, int ry, int blocked);
void rf_camera_cycle(int *driving, int *swing);
int rf_headlight_input(int manual);
void rf_prepare_view(int monitor);
void rf_draw_view(void);
void rf_mirrors(void);
struct GfxSunShadow;
void rf_view_time(void);
void rf_finish_track_sky(void);
void rf_mirror_view(const float *proj, const float *view);
void rf_save_eye(int eye);
void rf_scene_copy(int views, const float *rect);
void rf_surface_light(struct GfxSunShadow *s);
