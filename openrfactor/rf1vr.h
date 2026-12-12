/* SPDX-License-Identifier: GPL-3.0-or-later
   rFactor1VR desktop integration for Open-rFactor 0.8.0. Included by game/main.c.
   Selection is a single normal menu request. No autotest file, input playback or changes to the game root. */
#pragma once

extern const char *pc_setting(const char *key, const char *def);
extern int pc_setting_int(const char *key, int def);
extern int apps_launch_pick(const char *vehicle, const char *track);

static int rf_pending, rf_preview_frame;
static const char *rf_option(const char *name) { return pc_setting(name, ""); }

/* 2 exports both entries to the launcher. 1 prefers the selected path on launch. */
int rf_content_choice(const char *path, int track) {
    char text[PATH_CAP * 3];
    if (!strcmp(rf_option("RF1VRSession"), "catalog")) return 2;
    return rf_pending == 1 && !strcmp(path_to_system(path, text, sizeof(text)),
                                      rf_option(track ? "RF1VRTrack" : "RF1VRCar"));
}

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

/* Export artwork through the active mod mount. Only numbered, content-addressed images
   are written below the isolated run directory. Loose stock art is read by the launcher. */
static void rf_content_row(int fd, char kind, const CatalogItem *item, const char *series) {
    char path[PATH_CAP * 3], label[PATH_CAP * 3], meta[PATH_CAP * 3], mount[PATH_CAP], team[PATH_CAP * 3], art[64] = "";
    char raw[PATH_CAP * 3], classes[PATH_CAP * 3], line[PATH_CAP * 16];
    const char *issue = "";
    const char *virtual_path = item->path;
    int mounted = modfs_from_archive(virtual_path) || modfs_from_folder(virtual_path);
    snprintf(raw, sizeof(raw), "%s %s %s", item->team ? item->team : "", item->classes ? item->classes : "", item->category ? item->category : "");
    snprintf(meta, sizeof(meta), "%s", path_to_system(raw, line, sizeof(line)));
    snprintf(label, sizeof(label), "%s", path_to_system(item->label, line, sizeof(line)));
    snprintf(path, sizeof(path), "%s", path_to_system(virtual_path, line, sizeof(line)));
    snprintf(team,sizeof(team),"%s",path_to_system(item->team ? item->team : "",line,sizeof(line)));
    snprintf(classes,sizeof(classes),"%s",path_to_system(item->classes ? item->classes : "",line,sizeof(line)));
    if (mounted) {
        int in = plat_open(virtual_path, PLAT_O_READ);
        if (in < 0) issue = "Mounted file is unreadable";
        else {
            if (plat_seek(in,0,PLAT_SEEK_END) <= 0) issue = "Mounted file is empty or unreadable";
            plat_close(in);
        }
        if (!*issue && kind == 'T') {
            const char *dot = strrchr(virtual_path,'.');
            if (dot && (size_t)(dot-virtual_path)+5 <= sizeof(raw)) {
                snprintf(raw,sizeof(raw),"%.*s.aiw",(int)(dot-virtual_path),virtual_path);
                in = plat_open(raw,PLAT_O_READ);
                if (in < 0) issue = "No matching AIW in the active mount";
                else plat_close(in);
            }
        }
    }
    snprintf(mount, sizeof(mount), "%s", mounted ? series : "");
    if (strpbrk(path, "\t\r\n")) rf_fail("Invalid content path.");
    for (char *fields[] = {label, meta, mount, team, classes, NULL}, **p = fields; *p; ++p)
        for (char *c = *p; *c; ++c) if (*c == '\t' || *c == '\n' || *c == '\r') *c = ' ';
    if (mounted) {
        const char *suffix[] = {"_preview","preview","_loading","loading","thmb","_thumb","mini","_showroom","_icon","icon","","team icon"};
        const char *ext[] = {"png","jpg","tga","bmp","jpeg"};
        const char *dot = strrchr(virtual_path, '.');
        for (int i = 0; dot && !art[0] && i < (int)(sizeof(suffix)/sizeof(*suffix)); ++i)
            for (int j = 0; !art[0] && j < (int)(sizeof(ext)/sizeof(*ext)); ++j) {
                char candidate[PATH_CAP], dest[PATH_CAP];
                snprintf(candidate, sizeof(candidate), "%.*s%s.%s", (int)(dot-virtual_path), virtual_path, suffix[i], ext[j]);
                if (!strcmp(suffix[i],"team icon")) {
                    const char *slash = strrchr(virtual_path,'/');
                    if (!slash || !item->team || !*item->team || strpbrk(item->team,"/\\:")) continue;
                    snprintf(candidate,sizeof(candidate),"%.*s/%sicon.%s",(int)(slash-virtual_path),virtual_path,item->team,ext[j]);
                }
                int in = plat_open(candidate, PLAT_O_READ);
                if (in < 0) continue;
                int bytes = (int)plat_seek(in,0,PLAT_SEEK_END);
                if (bytes > 0 && bytes <= 32*1024*1024) {
                    unsigned char *data = malloc(bytes);
                    plat_seek(in,0,PLAT_SEEK_SET);
                    if (data && plat_read(in,data,bytes) == bytes) {
                        unsigned hash = 2166136261u;
                        for (int k = 0; k < bytes; ++k) hash = (hash ^ data[k])*16777619u;
                        snprintf(art,sizeof(art),"art-%08x-%x.%s",hash,bytes,ext[j]);
                        snprintf(dest,sizeof(dest),"%s/%s",plat_port_dir(),art);
                        int out = plat_open(dest,PLAT_O_READ);
                        if (out >= 0) plat_close(out);
                        else {
                            out = rf_output(art);
                            if (out < 0 || plat_write(out,data,bytes) != bytes) art[0] = 0;
                            if (out >= 0) plat_close(out);
                        }
                    }
                    free(data);
                }
                plat_close(in);
            }
    }
    int n = snprintf(line,sizeof(line),"%c\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\n",kind,path,label,meta,art,mount,team,classes,issue);
    if (n < 0 || (size_t)n >= sizeof(line) || plat_write(fd,line,n) != n) rf_fail("Catalog export failed.");
}

static void rf_catalog(const char *root) {
    static RfmList list;
    Catalog *cat;
    int i, j, fd = rf_output("rf1vr-catalog.tsv");
    if (fd < 0) rf_fail("Cannot create the Open-rFactor catalog.");
    rf_row(fd, 'V', "2", PROJECT_MODIFIED);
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
            rf_content_row(fd, 'C', car, series->file);
        }
        for (j = 0; j < cat->visible_track_count; ++j) {
            const CatalogItem *track = &cat->tracks[cat->visible_tracks[j]];
            rf_content_row(fd, 'T', track, series->file);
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
    if (strcmp(mode, "menu") && strcmp(mode, "practice") && strcmp(mode, "race") && strcmp(mode, "replay") && strcmp(mode,"preview")) rf_fail("Unknown session.");
    if (*player) {
        int i, count = profile_scan(root);
        char name[PATH_CAP * 3];
        for (i = 0; i < count && strcmp(path_to_system(profile_name(i), name, sizeof(name)), player); ++i) {}
        if (i == count || strlen(profile_name(i)) >= 64) rf_fail("Profile unavailable. Refresh content.");
        apps_profile_want(profile_name(i));
    } else if (strcmp(mode, "menu") && strcmp(mode, "replay")) rf_fail("Create a profile in the main menu first.");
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
    if (pc_setting_int("RF1VRXR", 0) && pc_setting_int("RF1VRComfort", 0)) {
        static const char *keys[] = {"Head Physics", "Head Rotation", "Exaggerate Yaw", "Cockpit Vibration Mult1",
                                     "Cockpit Vibration Mult2", "Lookahead Angle", "Leanahead Angle"};
        for (int i = 0; i < 7; ++i) settings_test_value(keys[i], 0);
    }
    if (!strcmp(mode, "menu")) {
        rf_pending = 0;
        rf_status("Menu");
        return 0;
    }
    if (!strcmp(mode, "replay")) {
        const char *name = rf_option("RF1VRReplay");
        if (!apps_replay_select(name)) rf_fail("Replay unavailable in this installation.");
        rf_pending = 0;
        return APPS_REQ_PLAY_REPLAY;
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
    if (!strcmp(mode,"preview")) {
        const char *name=rf_option("RF1VRPreview");
        if(strlen(name)!=40 || strncmp(name,"preview-",8) || strspn(name+8,"0123456789abcdef")!=32)
            rf_fail("Invalid preview name.");
        if(!spin_sync(apps_vehicle_path(),NULL,0)) rf_fail("Showroom car could not be loaded.");
        rf_preview_frame=1; rf_pending=0; return 0;
    }
    rf_number("RF1VRTime", "QUICK RaceStartingTime", -3, 1439);
    if (*rf_option("RF1VRDamage")) rf_number("RF1VRDamage", "QUICK Damage Multiplier", 0, 200);
    if (*rf_option("RF1VRFailures")) rf_number("RF1VRFailures", "QUICK Failure Rate", 0, 2);
    if (*rf_option("RF1VRFuel")) rf_number("RF1VRFuel", "QUICK Fuel Consumption Multiplier", 0, 10);
    if (*rf_option("RF1VRTires")) rf_number("RF1VRTires", "QUICK Tire Wear Multiplier", 0, 10);
    rf_number("RF1VRWeather", "QUICK Weather", 0, 4);
    rf_number("RF1VRScale", "QUICK RaceTimeScale", 0, 60);
    if (race) {
        rf_number("RF1VRLaps", "QUICK Race Laps", 1, 1500);
        rf_number("RF1VROpponents", "QUICK Opponents", 0, 103);
        if (*rf_option("RF1VRFinish")) rf_number("RF1VRFinish", "QUICK Race Finish Criteria", 0, 3);
        else settings_test_value("QUICK Race Finish Criteria", 1);
        if (*rf_option("RF1VRDuration")) rf_number("RF1VRDuration", "QUICK Race Time", 1, 1440);
        if (*rf_option("RF1VRStrength")) rf_number("RF1VRStrength", "QUICK AI Driver Strength", 50, 120);
        if (*rf_option("RF1VRFormation")) rf_number("RF1VRFormation", "QUICK Formation Lap", 0, 4);
        if (*rf_option("RF1VRFlags")) rf_number("RF1VRFlags", "QUICK Flag Rules", 0, 2);
    } else settings_test_value("Private Test Day", 1);
    char line[512];
    snprintf(line, sizeof(line), "rFactor1VR %s: %s, %s, %s, %s, minute %.0f, weather %.0f, exposure %.2f, bloom %d",
             mode, apps_player_name(), apps_rfm()->file, apps_vehicle_path(), apps_track_path(),
             settings_value("RaceStartingTime", -1), settings_value("Weather", -1), port_value(PORT_TONE_EXPOSURE), port_on(PORT_BLOOM));
    log_line(line);
    rf_pending = 2;
    return APPS_REQ_LOAD_TRACK;
}

static void rf_showroom_frame(void) {
    const char *name=rf_option("RF1VRPreview");
    if (rf_preview_frame==5) {
        int fd=rf_output("capture.txt");
        if(fd<0) rf_fail("Cannot request showroom capture.");
        plat_write(fd,name,strlen(name)); plat_close(fd);
    }
    if (!spin_draw(0,0,SCREEN_W,SCREEN_H)) rf_fail("Showroom renderer unavailable.");
    glview_swap();
    if (++rf_preview_frame>7) {
        char file[PATH_CAP]; snprintf(file,sizeof(file),"%s/captures/%s.png",plat_port_dir(),name);
        int fd=plat_open(file,PLAT_O_READ);
        if(fd>=0) {plat_close(fd); rf_status("Showroom preview"); plat_exit();}
        if(rf_preview_frame>300) rf_fail("Showroom capture timed out.");
    }
}
