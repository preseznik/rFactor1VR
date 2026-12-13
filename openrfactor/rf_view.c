/* SPDX-License-Identifier: GPL-3.0-or-later
   rFactor1VR presentation for Open-rFactor. The simulation owns the cameras and
   net rules. Render a stereo pair from its prepared view on the render thread. */
#include "race.h"
#include "ai.h"
#include "apps.h"
#include "cockpit.h"
#include "common.h"
#include "controls.h"
#include "crew.h"
#include "display.h"
#include "glview.h"
#include "hud.h"
#include "lights.h"
#include "net.h"
#include "objects.h"
#include "sound.h"
#include "vfx.h"
#include "physics.h"
#include "prof.h"
#include "replay.h"
#include "rearview.h"
#include "settings.h"
#include "sky.h"
#include "spin.h"
#include "track.h"
#include "weather.h"
#include "camera.h"
#include "plat.h"
#include "port.h"
#include "rf_filter.h"
#include "rf_xr.h"
#include <math.h>
#include <string.h>
#include "race_internal.h"
#include "rf_view.h"

extern int pc_setting_int(const char *key, int def);

/* Set the host's session list after loading and before net_host_start publishes it. */
void race_rf_track_day(void) {
    if (!g_session_count || g_session || g_sessions[0].kind != SES_P1) return;
    g_sessions[0].seconds = g_sessions[0].laps = 0;
    g_session_count = 1;
}

static struct {
    int configured, enabled, invert, horizontal, hidden, button, dragging, x, y, wheel;
    float mouse, stick, limit, dx, dy, rx, ry;
} chase;

static float chase_axis(int raw) {
    const float dead = 8689.0f / 32767.0f;
    float v = fmaxf(-1, (raw - 128) / 127.0f);
    if (v > dead) return (v - dead) / (1 - dead);
    if (v < -dead) return (v + dead) / (1 - dead);
    return 0;
}

int race_chase_input(int rx, int ry, int blocked) {
    PlatMouse m;
    int active, down;
    if (!chase.configured) {
        int mouse = pc_setting_int("RF1VR_CHASE_MOUSE_SENS", 0);
        chase.configured = 1;
        chase.enabled = mouse > 0;
        chase.mouse = fminf(300, fmaxf(25, (float)mouse)) * 0.00006f;
        chase.stick = fminf(300, fmaxf(25, (float)pc_setting_int("RF1VR_CHASE_STICK_SENS", 100))) * 0.01f;
        chase.invert = pc_setting_int("RF1VR_CHASE_INVERT_Y", 0);
        chase.horizontal = pc_setting_int("RF1VR_CHASE_HORIZONTAL", 0);
        chase.limit = fminf(100, (float)pc_setting_int("RF1VR_CHASE_MAX_M", 0));
        chase.hidden = pc_setting_int("RF1VRHidden", 0);
    }
    if (!chase.enabled && !g_free) return -1;
    active = g_driving && (g_free || view_cam() == CAM_SWINGMAN) && !g_rp_instant && !g_rp_replay_mode && !camera_director_armed();
    plat_mouse(&m);
    down = !!(m.buttons & PLAT_MOUSE_RIGHT);
    chase.dx = chase.dy = chase.rx = chase.ry = 0;
    chase.wheel = 0;
    if (!active || blocked || (!plat_focus() && !chase.hidden)) {
        chase.dragging = 0;
    } else {
        chase.rx = chase_axis(rx);
        chase.ry = chase_axis(ry);
        if (!down || !m.present || !m.inside) chase.dragging = 0;
        else if (!chase.button) chase.dragging = 1;
        else if (chase.dragging && !g_free) {
            chase.dx = (m.x - chase.x) * chase.mouse;
            chase.dy = (m.y - chase.y) * chase.mouse;
            chase.wheel = m.wheel;
        }
    }
    static uint64_t previous;
    uint64_t now = thread_now_us();
    if (active && !blocked && !g_free && (chase.dx || chase.dy || chase.rx || chase.ry || chase.wheel)) {
        float elapsed = fminf((now - previous) * .000001f, .05f) * chase.stick;
        float dh = -chase.dx - chase.rx * elapsed * 2.4f;
        float dp = chase.horizontal ? 0 : (chase.dy + chase.ry * elapsed * 1.6f) * (chase.invert ? -1 : 1);
        unsigned char on[CTL_COUNT] = {0};
        on[dh < 0 ? CTL_SWINGMAN_RIGHT : CTL_SWINGMAN_LEFT] = 1;
        swingman_adjust(on, fabsf(dh) * .5f);
        memset(on, 0, sizeof(on));
        on[dp < 0 ? CTL_SWINGMAN_UP : CTL_SWINGMAN_DOWN] = 1;
        swingman_adjust(on, fabsf(dp) * 2.f);
        if (chase.wheel) g_swing_r *= powf(.88f, fminf(60, fmaxf(-60, (float)chase.wheel)));
        if (chase.limit > 0) g_swing_r = fminf(g_swing_r, chase.limit);
    }
    previous = now;
    chase.button = down;
    chase.x = m.x;
    chase.y = m.y;
    return active ? chase.dragging : -1;
}

/* Keep camera changes on the normal input path, including any server restrictions. */
void rf_camera_cycle(int *driving, int *swing) {
    if (!*driving || !chase.enabled || g_rear_look || g_spectator || g_free || g_net_forced_view ||
        camera_director_armed()) return;
    if (g_camera == CAM_TV_COCKPIT && (!g_in_pits || settings_value("Allow Swingman in Pitlane", 1) >= .5f)) {
        *driving = 0;
        *swing = 1;
    } else if (g_camera == CAM_SWINGMAN) g_drive_k = 0;
}

/* Use the normal driver command offline. Only switch off lamps we switched on. */
int rf_headlight_input(int manual) {
    static int automatic;
    if (manual || g_net_mode || g_rp_replay_mode || g_rp_instant || !g_driving) {
        automatic = 0;
        return manual;
    }
    if (rf_automatic_headlights()) {
        if (race_headlights_shown()) return 0;
        automatic = 1;
        return 1;
    }
    if (!automatic) return 0;
    automatic = 0;
    return g_headlights != 0;
}

static void offset_seat(float eye[3], float target[3]) {
    float f[3], r[3], u[3];
    view_axes(g_dp.eye, g_dp.target, g_dp.have_up ? g_dp.up : NULL, f, r, u);
    for (int j = 0; j < 3; j++) {
        float offset = .01f * (r[j] * rf_pos[0] + u[j] * rf_pos[1] + f[j] * rf_pos[2]);
        eye[j] += offset;
        target[j] += offset;
    }
}

void rf_prepare_view(int monitor) {
    race_draw_prepare(0, 0, display_screen_w(), display_screen_h(), monitor);
    if (!g_dp.view) return;
    rf_view_time();
    if (g_dp.cockpit_view) {
        offset_seat(g_dp.eye, g_dp.target);
        if (g_dp.mirror) offset_seat(g_dp.mirror_eye, g_dp.mirror_target);
        if (rf_xr_size(NULL, NULL)) {
            int cm = pc_setting_int("RF1VRNearCm", 0);
            if (cm >= 1 && cm <= 10) g_dp.lens[1] = cm * .01f;
        }
    }
    if (pc_setting_int("RF1VRMirrors", -1) == 1) g_dp.vmirror = 0;
}

static void reflected_cars(void *ctx) {
    (void)ctx;
    draw_ai_exec(1);
    spin_set_car_state(&g_dp.player_state);
    spin_set_watched(g_dp.player_watched);
    if (g_dp.player_watched) spin_set_display(g_dp.disp_mode, g_dp.look_rear);
    spin_set_parts_gone(g_dp.player_gone);
    if (g_dp.player_vis) draw_posed(g_dp.player_pos, g_dp.player_rot, &g_dp.player_wheels, 0);
    spin_set_parts_gone(0);
    spin_set_display(-1, 0);
    spin_set_watched(0);
}

void rf_draw_view(void) {
    float f[3], r[3], u[3], eye[3], target[3], up[3], rect[8];
    if (!g_dp.view || !(g_dp.mon_watch == -2 || (rf_replay_stereo && replay_file_active())) || !rf_xr_driving()) {
        race_draw_execute();
        return;
    }
    shadow_maps_exec();
    view_axes(g_dp.eye, g_dp.target, g_dp.have_up ? g_dp.up : NULL, f, r, u);
    if (track_mappers())
        track_mappers_frame(g_dp.eye, g_dp.target, u, track_lens_fov(g_dp.lens[0]),
                            g_dp.lens[1] > 0 ? g_dp.lens[1] : .5f, g_dp.range[0] > 0 ? g_dp.range[0] : 1000.f);
    g_dp.view = 0;
    sky_cabin(g_dp.mon_watch == -2 && g_dp.cockpit_view && spin_car_kind() == 0);
    if (port_on(PORT_WET_MIRROR_VIEW) && port_on(PORT_WET_REFLECTIONS) && !rf_weather.dry) {
        if (g_dp.cockpit_view) spin_set_view(SPIN_VIEW_COCKPIT);
        g_x_eye = g_dp.eye;
        g_x_target = g_dp.target;
        track_wet_view(g_dp.eye, g_dp.target, u, g_dp.lens[0], g_dp.lens[1], g_dp.range[0], g_dp.range[1],
                       g_fpos[1] - .3f, g_dp.w * .5f, g_dp.h, reflected_cars, NULL);
        g_x_eye = g_x_target = NULL;
    }
    glview_world(1, g_dp.x, g_dp.y, g_dp.w, g_dp.h);
    for (int k = 0; k < 2; k++) {
        float *box = rect + k * 4;
        box[0] = k * g_dp.w * .5f;
        box[1] = 0;
        box[2] = g_dp.w * .5f;
        box[3] = g_dp.h;
        rf_xr_eye(k, g_dp.eye, f, r, u, eye, target, up);
        view_draw(box[0], box[1], box[2], box[3], eye, target, up);
        rf_save_eye(k);
        rf_xr_eye_done();
    }
    if (g_dp.attached) spin_set_view(SPIN_VIEW_OUTSIDE);
    gfx_gpu_zone(GFX_ZONE_COPIES);
    lights_air_draw(2, rect);
    track_scene_copy(g_dp.x, g_dp.y, g_dp.w, g_dp.h, 0);
    sky_post_frame(2, rect, race_camera_inside());
    glview_world(0, 0, 0, 0, 0);
    gfx_gpu_zone(GFX_ZONE_HUD);
}

void rf_mirrors(void) {
    if (!rf_xr_stereo_drawn()) {
        race_virtual_mirrors();
        return;
    }
    int w, h;
    unsigned tex = cockpit_mirror_tex();
    if (!rf_xr_hud_enabled() && !(g_dp.vmirror && tex)) return;
    if (!glview_vr_hud_begin()) return;
    if (g_dp.vmirror && tex && rf_xr_hud_size(&w, &h)) {
        UiZone z;
        RvQuad frame[3], pic[3];
        display_zone_for(w, h, display_keys()->widescreen_ui, &z);
        int n = rv_virtual_quads(z.x, z.y, z.w, z.h, g_dp.vmirror, 1, frame);
        rv_virtual_quads(z.x, z.y, z.w, z.h, g_dp.vmirror, 0, pic);
        for (int i = 0; i < n; i++) glview_draw_quad_flat(frame[i].xy, 0xFF000000u);
        for (int i = 0; i < n; i++) glview_draw_quad(tex, pic[i].xy, pic[i].uv, 0xFFFFFFFFu);
    }
    if (!rf_xr_hud_enabled()) glview_vr_hud_end();
}
