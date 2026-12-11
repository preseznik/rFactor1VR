/* SPDX-License-Identifier: GPL-3.0-or-later
   rFactor1VR desktop integration for Open-rFactor 0.8.0. Included by game/main.c.
   Selection is a single normal menu request. No autotest file, input playback or changes to the game root. */
#pragma once

extern const char *pc_setting(const char *key, const char *def);
extern int pc_setting_int(const char *key, int def);
extern int apps_launch_pick(const char *vehicle, const char *track);

static int rf_pending;
static const char *rf_option(const char *name) { return pc_setting(name, ""); }

static int rf_output(const char *file) {
    char path[PATH_CAP];
    snprintf(path, sizeof(path), "%s/%s", plat_port_dir(), file);
    return plat_open(path, PLAT_O_CREATE | PLAT_O_WRITE | PLAT_O_TRUNC);
}

static void rf_status(const char *message) {
    int fd = rf_output("rf1vr-status.txt");
    log_line(message);
    if (fd >= 0) {
        plat_write(fd, message, strlen(message));
        plat_close(fd);
    }
}

static void rf_fail(const char *why) {
    char line[512];
    snprintf(line, sizeof(line), "Error: %.490s", why);
    rf_status(line);
    plat_exit();
}

/* Values use the engine's UTF-8 paths, including virtual files in Mods. Labels come from mods. */
static void rf_row(int fd, char type, const char *id, const char *label) {
    char line[PATH_CAP * 6 + 16], key[PATH_CAP * 3], text[PATH_CAP * 3];
    id = path_to_system(id, key, sizeof(key));
    label = path_to_system(label, text, sizeof(text));
    int n, i;
    if (strpbrk(id, "\t\r\n")) rf_fail("Invalid content path.");
    n = snprintf(line, sizeof(line), "%c\t%s\t%s\n", type, id, label);
    if (n < 0 || (size_t)n >= sizeof(line)) rf_fail("Catalog entry too long.");
    for (i = 3 + (int)strlen(id); i < n - 1; i++)
        if (line[i] == '\t' || line[i] == '\r' || line[i] == '\n') line[i] = ' ';
    if (plat_write(fd, line, n) != n) rf_fail("Cannot write the Open-rFactor catalog.");
}

static void rf_catalog(const char *root) {
    static RfmList list;
    Catalog *cat;
    int i, j, fd = rf_output("rf1vr-catalog.tsv");
    if (fd < 0) rf_fail("Cannot create the Open-rFactor catalog.");
    rf_row(fd, 'V', "1", PROJECT_MODIFIED);
    int count = profile_scan(root);
    for (i = 0; i < count; ++i) rf_row(fd, 'P', profile_name(i), profile_name(i));
    cat = content_scan(root);
    rfm_scan(root, &list);
    for (i = 0; i < list.count; ++i) {
        const Rfm *series = &list.items[i];
        ModfsChange change = {0};
        modfs_select(series->path, log_line, &change);
        if (change.catalog) cat = content_scan(root);
        rfm_set_current(series);
        content_filter(cat, series, 0, 0);
        rf_row(fd, 'S', series->file, series->name);
        for (j = 0; j < cat->visible_count; ++j) {
            const CatalogItem *car = &cat->vehicles[cat->visible[j]];
            rf_row(fd, 'C', car->path, car->label);
        }
        for (j = 0; j < cat->visible_track_count; ++j) {
            const CatalogItem *track = &cat->tracks[cat->visible_tracks[j]];
            rf_row(fd, 'T', track->path, track->label);
        }
    }
    rf_row(fd, 'E', "1", "");
    plat_close(fd);
    plat_exit();
}

static void rf_prepare(const char *root) {
    const char *mode = rf_option("RF1VRSession"), *player = rf_option("RF1VRProfile");
    if (!*mode) return;
    if (!strcmp(mode, "catalog")) rf_catalog(root);
    if (strcmp(mode, "menu") && strcmp(mode, "practice") && strcmp(mode, "race")) rf_fail("Unknown session.");
    if (*player) {
        int i, count = profile_scan(root);
        char name[PATH_CAP * 3];
        for (i = 0; i < count && strcmp(path_to_system(profile_name(i), name, sizeof(name)), player); ++i) {}
        if (i == count || strlen(profile_name(i)) >= 64) rf_fail("Profile unavailable. Refresh content.");
        apps_profile_want(profile_name(i));
    } else if (strcmp(mode, "menu")) rf_fail("Create a profile in the main menu first.");
    rf_pending = 1;
}

static void rf_number(const char *option, const char *key, int low, int high) {
    int n = pc_setting_int(option, -1);
    if (n < low || n > high) rf_fail("Session setting out of range.");
    settings_test_value(key, (float)n);
}

/* Called once after normal profile and menu initialisation. */
static int rf_request(void) {
    const char *mode = rf_option("RF1VRSession");
    if (rf_pending == 2) {
        if (!race_active()) rf_fail("The selected session did not load.");
        rf_pending = 3;
        return APPS_REQ_DRIVE;
    }
    if (!strcmp(mode, "menu")) {
        rf_pending = 0;
        rf_status("Menu");
        return 0;
    }
    int race = !strcmp(mode, "race");
    const RfmList *series = apps_rfm_list();
    char name[PATH_CAP * 3];
    int i;
    for (i = 0; i < series->count; ++i)
        if (!strcmp(path_to_system(series->items[i].file, name, sizeof(name)), rf_option("RF1VRSeries"))) break;
    if (i == series->count || !apps_test_series(series->items[i].file)) rf_fail("Series unavailable. Refresh content.");
    apps_test_game_mode(race ? GAME_MODE_QUICKRACE : GAME_MODE_PRACTICE);
    if (!apps_launch_pick(rf_option("RF1VRCar"), rf_option("RF1VRTrack")))
        rf_fail("The selected car or layout is not available in this series. Refresh content.");
    rf_number("RF1VRTime", "QUICK RaceStartingTime", 0, 1439);
    rf_number("RF1VRWeather", "QUICK Weather", 0, 4);
    rf_number("RF1VRScale", "QUICK RaceTimeScale", 0, 60);
    if (race) {
        rf_number("RF1VRLaps", "QUICK Race Laps", 1, 1500);
        rf_number("RF1VROpponents", "QUICK Opponents", 0, 103);
        settings_test_value("QUICK Race Finish Criteria", 1);
    } else settings_test_value("Private Test Day", 1);
    char line[512];
    snprintf(line, sizeof(line), "rFactor1VR %s: %s, %s, %s, %s, minute %.0f, weather %.0f, exposure %.2f, bloom %d",
             mode, apps_player_name(), apps_rfm()->file, apps_vehicle_path(), apps_track_path(),
             settings_value("RaceStartingTime", -1), settings_value("Weather", -1), port_value(PORT_TONE_EXPOSURE), port_on(PORT_BLOOM));
    log_line(line);
    rf_pending = 2;
    return APPS_REQ_LOAD_TRACK;
}
