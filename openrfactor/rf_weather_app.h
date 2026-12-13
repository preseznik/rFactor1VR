/* SPDX-License-Identifier: GPL-3.0-or-later
   Visual overrides for the driving Weather app. The simulation owns its clock and weather. */
static const char *const rf_sky_names[] = {"Original", "Clear", "Broken clouds", "Overcast", "Changing", "Fair weather", "High cirrus", "Approaching storm", "Golden hour", "Sunset through broken clouds", "Blue hour", "Moonlit night"};
RfWeather rf_weather = {0, -1, 0, 55, 0, 0, {100,100,100,100,1}};
static RfWeather rf_launch_weather;
static int rf_drag_time, rf_cloud_page, rf_race_sky;
static int *rf_cloud_values[] = {&rf_weather.clouds.coverage, &rf_weather.clouds.density,
    &rf_weather.clouds.altitude, &rf_weather.clouds.wind};
static const char *const rf_cloud_labels[] = {"Coverage", "Density", "Altitude", "Wind speed"};
static const char *const rf_cloud_quality[] = {"Low", "Balanced", "High"};
enum { RF_RAIL_LEFT = 42, RF_RAIL_RIGHT = 318 };

static int rf_weather_setting(const char *key, int fallback, int low, int high) {
    int value = pc_setting_int(key, fallback);
    return value >= low && value <= high ? value : fallback;
}

static void rf_weather_init(void) {
    const char *session = pc_setting("RF1VRSession", "");
    rf_race_sky = !strcmp(session, "host") || !strcmp(session, "join");
    rf_weather.dry = 0;
    rf_weather.mode = rf_weather_setting("RF1VRSkyMode", 0, 0, RF_SKY_COUNT-1);
    rf_weather.minutes = rf_race_sky ? -1 : rf_weather_setting("RF1VRSkyMinutes", -1, rf_weather.mode >= RF_SKY_GOLDEN ? RF_SKY_AUTO : -1, 1439);
    rf_weather.clouds = (RfCloudControls){
        rf_weather_setting("RF1VRSkyCoverage",100,0,200), rf_weather_setting("RF1VRSkyDensity",100,0,200),
        rf_weather_setting("RF1VRSkyAltitude",100,50,200), rf_weather_setting("RF1VRSkyWind",100,0,200),
        rf_weather_setting("RF1VRSkyQuality",1,0,2)};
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

int rf_visual_minutes(void) {
    if (rf_weather.minutes != RF_SKY_AUTO) return rf_weather.minutes;
    float lat, north, year;
    if (!track_sun_frame(&lat, &north, &year)) return -1;
    float decl = .41015238f * cosf(6.283185307f * (year - .47f));
    return rf_cloud_time(rf_weather.mode, sinf(lat)*sinf(decl), 0.f, -cosf(lat)*cosf(decl));
}

static int rf_display_minutes(void) {
    int t = rf_visual_minutes();
    return t < 0 ? rf_race_minutes() : t;
}

static void rf_weather_changed(void) {
    if (rf_stats) {
        char msg[200];
        snprintf(msg, sizeof(msg), "Weather app: mode %d sky %d race %d layers %d scatter %d shadows %d rain %.2f wet %.2f visual rain %.2f wet %.2f",
                 rf_weather.mode, rf_visual_minutes(), rf_race_minutes(), rf_weather.layered,
                 rf_weather.scattering, rf_weather.shadows, weather_rain(), weather_wet_on(), rf_visual_rain(), rf_visual_wet());
        log_line(msg);
        const RfCloudControls *c = &rf_weather.clouds;
        snprintf(msg,sizeof(msg),"Cloud controls: coverage %d density %d altitude %d wind %d quality %d",
                 c->coverage,c->density,c->altitude,c->wind,c->quality);
        log_line(msg);
    }
}

static void rf_set_sky_minutes(int minutes) {
    minutes = (minutes % 1440 + 1440) % 1440;
    if (rf_weather.minutes == minutes) return;
    rf_weather.minutes = minutes;
    rf_weather_changed();
}

/* Keep dragging outside the rail until release. Wheel and end buttons allow fine adjustment. */
static int rf_weather_slider(float x, float y, int click, int held, int wheel) {
    if (rf_race_sky) return 0;
    int on_row = y >= 90 && y < 120;
    int on_rail = on_row && x >= RF_RAIL_LEFT-6 && x <= RF_RAIL_RIGHT+6;
    if (!rf_drag_time && !(on_rail && (click || wheel))) return 0;
    if (rf_cloud_page || !rf_time_available()) return 0;
    if (click) rf_drag_time = 1;
    if (rf_drag_time) {
        float t = (x-RF_RAIL_LEFT)/(RF_RAIL_RIGHT-RF_RAIL_LEFT);
        rf_set_sky_minutes((int)lroundf(1439.f*fminf(1.f,fmaxf(0.f,t))));
        if (!held) rf_drag_time = 0;
    } else {
        int now = rf_display_minutes();
        rf_set_sky_minutes(now + 5*(wheel % 288));
    }
    return 1;
}

static void rf_weather_click(int row, float x) {
    if (rf_race_sky) return;
    if (rf_cloud_page) {
        int step = x < 180 ? -1 : 1;
        if (row == 1) rf_cloud_page = 0;
        else if (row >= 2 && row <= 5) {
            int *v = rf_cloud_values[row-2];
            *v = (int)fminf(200, fmaxf(row == 4 ? 50 : 0, *v + 10*step));
        } else if (row == 6) rf_weather.clouds.quality = (rf_weather.clouds.quality + 3 + step) % 3;
        else if (row == 7) rf_weather.clouds = (RfCloudControls){100,100,100,100,1};
        else return;
        rf_weather_changed();
        return;
    }
    switch (row) {
    case 1:
        rf_weather.mode = (rf_weather.mode + (x < 32 ? RF_SKY_COUNT-1 : 1)) % RF_SKY_COUNT;
        if (rf_weather.mode >= RF_SKY_GOLDEN) rf_weather.minutes = RF_SKY_AUTO;
        else if (rf_weather.minutes == RF_SKY_AUTO) rf_weather.minutes = -1;
        if (rf_weather.mode == 2 || rf_weather.mode >= 5) rf_weather.layered = 1;
        /* Only an explicit preset change replaces session precipitation. */
        rf_weather.dry = rf_weather.mode != 0;
        break;
    case 2:
        if (x < 203) {
            if (rf_weather.mode < RF_SKY_GOLDEN) return;
            rf_weather.minutes = RF_SKY_AUTO;
            break;
        }
        rf_weather.minutes = -1;
        break;
    case 3:
        if (rf_time_available() && (x < RF_RAIL_LEFT-6 || x > RF_RAIL_RIGHT+6)) {
            int now = rf_display_minutes();
            rf_set_sky_minutes(now + (x < RF_RAIL_LEFT ? -1 : 1));
        }
        return;
    case 4:
        if (rf_time_available()) rf_set_sky_minutes(360 * (1+(int)(x/90)));
        return;
    case 5:
        if (!rf_weather.mode) return;
        if (x >= 188 && rf_weather.mode > 1) rf_cloud_page = 1;
        else rf_weather.layered = !rf_weather.layered;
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
