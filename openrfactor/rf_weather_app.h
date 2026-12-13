/* SPDX-License-Identifier: GPL-3.0-or-later
   Visual overrides for the driving Weather app. The simulation owns its clock and weather. */
static const char *const rf_sky_names[] = {"Original", "Clear", "Broken cloud", "Overcast", "Changing"};
RfWeather rf_weather = {0, -1, 0, 55, 0, 0};
static RfWeather rf_launch_weather;
static int rf_drag_time;
enum { RF_RAIL_LEFT = 42, RF_RAIL_RIGHT = 318 };

static int rf_weather_setting(const char *key, int fallback, int low, int high) {
    int value = pc_setting_int(key, fallback);
    return value >= low && value <= high ? value : fallback;
}

static void rf_weather_init(void) {
    rf_weather.dry = 0;
    rf_weather.mode = rf_weather_setting("RF1VRSkyMode", 0, 0, 4);
    rf_weather.minutes = rf_weather_setting("RF1VRSkyMinutes", -1, -1, 1439);
    if (!rf_weather.mode) rf_weather.minutes = -1;
    rf_weather.layered = rf_weather_setting("RF1VRSkyLayered", 0, 0, 1);
    rf_weather.scattering = rf_weather_setting("RF1VRSkyScattering", 55, 0, 100);
    rf_weather.shadows = rf_weather_setting("RF1VRSkyShadows", 0, 0, 100);
    rf_launch_weather = rf_weather;
}

static int rf_race_minutes(void) {
    int minutes = (int)floor(weather_day_seconds() / 60.0) % 1440;
    return minutes < 0 ? minutes + 1440 : minutes;
}

static int rf_time_available(void) {
    float lat, north, year;
    return track_sun_frame(&lat, &north, &year);
}

static void rf_weather_changed(void) {
    if (rf_stats) {
        char msg[200];
        snprintf(msg, sizeof(msg), "Weather app: mode %d sky %d race %d layers %d scatter %d shadows %d rain %.2f wet %.2f visual rain %.2f wet %.2f",
                 rf_weather.mode, rf_weather.minutes, rf_race_minutes(), rf_weather.layered,
                 rf_weather.scattering, rf_weather.shadows, weather_rain(), weather_wet_on(), rf_visual_rain(), rf_visual_wet());
        log_line(msg);
    }
}

static void rf_set_sky_minutes(int minutes) {
    minutes = (minutes % 1440 + 1440) % 1440;
    if (rf_weather.minutes == minutes && rf_weather.mode) return;
    if (!rf_weather.mode) rf_weather.mode = 1;
    rf_weather.minutes = minutes;
    rf_weather_changed();
}

/* Keep dragging outside the rail until release. Wheel and end buttons allow fine adjustment. */
static int rf_weather_slider(float x, float y, int click, int held, int wheel) {
    int on_row = y >= 90 && y < 120;
    int on_rail = on_row && x >= RF_RAIL_LEFT-6 && x <= RF_RAIL_RIGHT+6;
    if (!rf_drag_time && !(on_rail && (click || wheel))) return 0;
    if (!rf_time_available()) return 0;
    if (click) rf_drag_time = 1;
    if (rf_drag_time) {
        float t = (x-RF_RAIL_LEFT)/(RF_RAIL_RIGHT-RF_RAIL_LEFT);
        rf_set_sky_minutes((int)lroundf(1439.f*fminf(1.f,fmaxf(0.f,t))));
        if (!held) rf_drag_time = 0;
    } else {
        int now = rf_weather.minutes < 0 ? rf_race_minutes() : rf_weather.minutes;
        rf_set_sky_minutes(now + 5*(wheel % 288));
    }
    return 1;
}

static void rf_weather_click(int row, float x) {
    switch (row) {
    case 1:
        rf_weather.mode = (rf_weather.mode + (x < 32 ? 4 : 1)) % 5;
        /* Only an explicit preset change replaces session precipitation. */
        rf_weather.dry = rf_weather.mode != 0;
        if (!rf_weather.mode) rf_weather.minutes = -1;
        break;
    case 2:
        if (x < 203) return;
        rf_weather.minutes = -1;
        break;
    case 3:
        if (rf_time_available() && (x < RF_RAIL_LEFT-6 || x > RF_RAIL_RIGHT+6)) {
            int now = rf_weather.minutes < 0 ? rf_race_minutes() : rf_weather.minutes;
            rf_set_sky_minutes(now + (x < RF_RAIL_LEFT ? -1 : 1));
        }
        return;
    case 4:
        if (rf_time_available()) rf_set_sky_minutes(360 * (1+(int)(x/90)));
        return;
    case 5:
        if (!rf_weather.mode) return;
        rf_weather.layered = !rf_weather.layered;
        break;
    case 6:
    case 7: {
        if (!rf_weather.mode || (row == 7 && rf_weather.mode == 1)) return;
        int *value = row == 6 ? &rf_weather.scattering : &rf_weather.shadows;
        *value = (int)fminf(100,fmaxf(0,*value + (x < 180 ? -5 : 5)));
        break;
    }
    case 8: rf_weather.dry = !rf_weather.dry; break;
    case 9: rf_weather = rf_launch_weather; break;
    default: return;
    }
    rf_weather_changed();
}
