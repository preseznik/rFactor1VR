/* SPDX-License-Identifier: GPL-3.0-or-later
   Visual weather and reflection inputs. Only the renderer consumes these overrides.
   Retain the session's daylight value used by the headlight rule. */
#include "track.h"
#include "common.h"
#include "mat4.h"
#include "matreg.h"
#include "physics.h"
#include "glview.h"
#include "gmt.h"
#include "hat.h"
#include "mas.h"
#include "objects.h"
#include "omni.h"
#include "occl.h"
#include "particles.h"
#include "shaders.h"
#include "shadows.h"
#include "sky.h"
#include "spin.h"
#include "texanim.h"
#include "water.h"
#include "weather.h"
#include "cockpit.h"
#include "rf_filter.h"
#include "rf_xr.h"
#include "rf_view.h"
#include "track_internal.h"
#include <string.h>

static struct {
    unsigned frame, tex;
    float pv[16];
} rear;
static struct {
    float pv[16], z[2];
    unsigned frame;
} history[2];

void rf_view_time(void) {
    static int overridden;
    int live = rf_weather.mode && rf_weather.minutes >= 0;
    if (live || overridden) {
        float race_light = g_bright;
        track_set_time(live ? rf_weather.minutes / 60.f : weather_day_hours(), track_day_of_year());
        g_bright = race_light;
        sky_publish();
    }
    overridden = live;
}

static int reflections(void) {
    return rf_mat[RM_ON] && (rf_mat[RM_REFLECT] > 0 || rf_sky_reflections > 0);
}

void rf_mirror_view(const float *proj, const float *view) {
    if (!g_in_mirror || !reflections()) return;
    rear.tex = cockpit_mirror_tex();
    rear.frame = gfx_frame_number();
    m4_mul(rear.pv, proj, view);
}

void rf_save_eye(int eye) {
    if (!g_hist.have) return;
    m4_mul(history[eye].pv, g_hist.proj, g_hist.view);
    history[eye].z[0] = g_hist.proj[10];
    history[eye].z[1] = g_hist.proj[14];
    history[eye].frame = gfx_frame_number();
}

/* Stock wet roads already capture the scene. Dry car paint also needs a copy. */
void rf_scene_copy(int views, const float *rect) {
    if (!reflections() || views < 1 || !rect || (g_hist.depth && g_hist.frame == gfx_frame_number())) return;
    unsigned color = gfx_screen_copy();
    unsigned depth = color ? gfx_screen_depth_copy() : 0;
    if (!depth) return;
    gfx_screen_size(&g_hist.sw, &g_hist.sh);
    memcpy(g_hist.pview, g_hist.view, sizeof(g_hist.pview));
    memcpy(g_hist.pproj, g_hist.proj, sizeof(g_hist.pproj));
    g_hist.color = color;
    g_hist.depth = depth;
    g_hist.frame = gfx_frame_number();
    g_hist.rview[0] = rect[0] / g_hist.sw;
    g_hist.rview[1] = 1.f - (rect[1] + rect[3]) / g_hist.sh;
    g_hist.rview[2] = rect[2] / g_hist.sw;
    g_hist.rview[3] = rect[3] / g_hist.sh;
}

void rf_surface_light(struct GfxSunShadow *s) {
    if (rf_weather.mode) s->cl[0] *= rf_weather.shadows * .01f;
    if (rf_weather.dry) {
        s->wet[0] = s->wet[1] = s->wet[3] = 0;
        s->mref[0] = 0;
    }
    if (rf_mat[RM_ON] && rf_mat[RM_WET]) s->wet[3] = 1.f + .01f * rf_mat[RM_WET];
    s->material_reflections = reflections();
    s->scene_percent = rf_mat[RM_REFLECT];
    s->sky_percent = rf_sky_reflections;
    if (!g_hist.have || (!s->material_reflections && !s->refl[0])) return;

    float inv[16] = {0}, pv[16];
    for (int i = 0; i < 3; i++) {
        inv[12 + i] = s->cam[i];
        for (int j = 0; j < 3; j++) inv[i*4 + j] = g_hist.view[j*4 + i];
    }
    inv[15] = 1.f;
    if (s->material_reflections && s->scene_percent && rear.tex && rear.frame == gfx_frame_number()) {
        m4_mul(s->rear_projection, rear.pv, inv);
        s->rear_tex = rear.tex;
    }
    int w, h;
    gfx_screen_size(&w, &h);
    if (!g_hist.depth || g_hist.frame + 1 != gfx_frame_number() || g_hist.sw != w || g_hist.sh != h) return;
    if (rf_xr_tangents()) {
        int eye = rf_xr_second_eye();
        if (history[eye].frame != g_hist.frame) { s->refl[0] = 0; return; }
        m4_mul(s->reproj, history[eye].pv, inv);
        memcpy(s->refl + 1, history[eye].z, sizeof(history[eye].z));
        s->rview[0] = eye * .5f;
        s->rview[1] = 0;
        s->rview[2] = .5f;
        s->rview[3] = 1;
    } else {
        m4_mul(pv, g_hist.pproj, g_hist.pview);
        m4_mul(s->reproj, pv, inv);
        s->refl[1] = g_hist.pproj[10];
        s->refl[2] = g_hist.pproj[14];
        memcpy(s->rview, g_hist.rview, sizeof(s->rview));
    }
    s->refl[0] = s->refl[3] = 1;
    s->hist_color = g_hist.color;
    s->hist_depth = g_hist.depth;
}
