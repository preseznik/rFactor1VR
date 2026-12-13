/* SPDX-License-Identifier: GPL-3.0-or-later
   rFactor1VR desktop integration for Open-rFactor 0.8.1. Included by game/main.c.
   Selection is a single normal menu request. No autotest file, input playback or changes to the game root. */
#pragma once
#include <stdlib.h>

extern void rf_net_launch(const char *name, const char *password, int port, int players, int ai, int practice, int qualifying);
extern const char *pc_setting(const char *key, const char *def);
extern int pc_setting_int(const char *key, int def);
extern int apps_launch_pick(const char *vehicle, const char *track);
extern void apps_rf_driver_name(const char *name);
extern void race_rf_track_day(void);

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
    int mounted = modfs_from_archive(virtual_path);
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
    char source[PATH_CAP] = "";
    if (mounted) modfs_archive_of(virtual_path,source,sizeof(source));
    if (strpbrk(source,"\t\r\n")) rf_fail("Invalid archive name.");
    int n = snprintf(line,sizeof(line),"%c\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\n",kind,path,label,meta,art,mount,team,classes,issue,
                     path_to_system(source,raw,sizeof(raw)));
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
        if (*modfs_selected()) rf_row(fd, 'A', modfs_selected(), "");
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
    if (strcmp(mode, "menu") && strcmp(mode, "practice") && strcmp(mode, "race") && strcmp(mode, "replay") &&
        strcmp(mode, "host") && strcmp(mode, "join") && strcmp(mode,"preview")) rf_fail("Unknown session.");
    if (*player) {
        int i, count = profile_scan(root);
        char name[PATH_CAP * 3];
        for (i = 0; i < count && strcmp(path_to_system(profile_name(i), name, sizeof(name)), player); ++i) {}
        if (i == count || strlen(profile_name(i)) >= 64) rf_fail("Profile unavailable. Refresh content.");
        apps_profile_want(profile_name(i));
    } else if (strcmp(mode, "menu") && strcmp(mode, "replay")) rf_fail("Create a profile in the main menu first.");
    rf_pending = 1;
}

static int rf_int(const char *option, int low, int high) {
    int n = pc_setting_int(option, -1);
    if (n < low || n > high) rf_fail("Session setting out of range.");
    return n;
}

static void rf_number(const char *option, const char *key, int low, int high) {
    char multi[64];
    if (!strncmp(key, "QUICK ", 6) && !strcmp(rf_option("RF1VRSession"), "host")) {
        snprintf(multi, sizeof(multi), "MULTI %s", key + 6);
        key = multi;
    }
    settings_test_value(key, (float)rf_int(option, low, high));
}

/* Use the normal network handshake, team picker and monitor. Never save a room password in Multiplayer.ini. */
static void rf_multiplayer(int host) {
    char dir[PATH_CAP];
    const char *password = getenv("RF1VR_ROOM_PASSWORD");
    const char *driver = rf_option("RF1VRPlayerName");
    if (strlen(driver) > 16 || driver[strspn(driver, "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789")])
        rf_fail("Invalid multiplayer player name.");
    apps_rf_driver_name(driver);
    int practice = host ? rf_int("RF1VRPractice", 0, 165) : 0;
    if (host && pc_setting_int("RF1VRTrackDay", 0)) practice = 165;
    int qualify = host ? rf_int("RF1VRQualify", 0, 165) : 0;
    if (!plat_net_available()) rf_fail("The network is unavailable.");
    net_profile_dir(dir, sizeof(dir));
    net_options_load(dir);
    apps_test_game_mode(GAME_MODE_MULTIPLAYER);
    settings_multi(1);
    apps_mods_online(1);
    const char *classes = rf_option("RF1VRClasses");
    if (*classes) {
        if (strlen(classes) >= sizeof(rf_mp_classes) || classes[0] != '|' ||
            classes[strspn(classes, "|ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_.-")])
            rf_fail("Invalid multiplayer vehicle classes.");
        str_copy(rf_mp_classes,sizeof(rf_mp_classes),classes);
        if (host) apps_test_filter(classes);
        char line[160];
        snprintf(line,sizeof(line),"Multiplayer vehicle classes: %s",classes);
        log_line(line);
    }
    rf_net_launch(host ? rf_option("RF1VRRoom") : NULL, password ? password : "",
                  host ? rf_int("RF1VRPort", 1125, 65526) : 0, host ? rf_int("RF1VRPlayers", 2, 104) : 0,
                  host ? rf_int("RF1VROpponents", 0, 32) : 0, practice, qualify);
    if (!host) {
        nav_open("MPLOBBY");
        if (!net_join_start(rf_option("RF1VRAddress"))) rf_fail("Could not start the connection.");
        apps_mp_join_begin();
        rf_pending = 4;
        rf_status("Joining");
        return;
    }
    settings_test_value("Run Practice1", practice > 0);
    settings_test_value("Run Practice2", 0);
    settings_test_value("Run Practice3", 0);
    settings_test_value("Run Practice4", 0);
    settings_test_value("Run Qualify", qualify > 0);
    /* A new driver cannot take a slot once the race session itself is loaded. */
    settings_test_value("Run Warmup", !practice && !qualify);
    rf_number("RF1VRTime", "Practice1StartingTime", 0, 1439);
    rf_number("RF1VRTime", "QualifyingStartingTime", 0, 1439);
    rf_number("RF1VRTime", "WarmupStartingTime", 0, 1439);
}

/* Called once after normal profile and menu initialisation. */
static int rf_request(void) {
    const char *mode = rf_option("RF1VRSession");
    int host = !strcmp(mode, "host");
    if (rf_pending == 4) {
        /* The normal join path opens the team's page after the server's content is mounted.
           Leave the picker open when the requested car is taken, unavailable or ambiguous. */
        const char *page = nav_page() ? nav_page()->name : "";
        if (str_eq(page, "CLIENT TEAM SELECT")) {
            const char *car = rf_option("RF1VRJoinCar");
            const char *base = strrchr(car, '/');
            char selected[PATH_CAP * 3];
            rf_pending = 0;
            rf_status("Joined");
            if (*car && apps_test_vehicle_click(base ? base + 1 : car) && !apps_mp_used_chosen() &&
                !strcmp(path_to_system(apps_vehicle_path(), selected, sizeof(selected)), car))
                apps_button("APP_BUTTON_TEAMDRIVER");
        } else if (str_eq(page, "JOIN FAILURE PAGE") || str_eq(page, "NO_PLAYER_CARS_PAGE") ||
                   net_join_state(NULL, 0) == NET_JOIN_FAILED) {
            char reason[192] = "", line[240];
            net_join_state(reason, sizeof(reason));
            snprintf(line, sizeof(line), "Error: %s", *reason ? reason : "Could not join this session.");
            rf_pending = 0;
            rf_status(line);
        }
        return 0;
    }
    if (rf_pending == 2) {
        if (!race_active()) rf_fail("The selected session did not load.");
        if (host) {
            int port;
            if (pc_setting_int("RF1VRTrackDay", 0)) {
                race_rf_track_day();
                log_line("Track Day: untimed practice only");
            }
            if (!net_host_start()) rf_fail("Could not open the multiplayer server.");
            net_host_ports(&port, NULL);
            if (port != pc_setting_int("RF1VRPort", 0)) {
                net_close("Port in use");
                rf_fail("Game port in use. Choose another port in Multiplayer.");
            }
            rf_pending = 0;
            rf_status("Hosting");
            return 0;
        }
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
    if (host || !strcmp(mode, "join")) {
        rf_multiplayer(host);
        if (!host) return 0;
    }
    int race = host || !strcmp(mode, "race");
    const RfmList *series = apps_rfm_list();
    char name[PATH_CAP * 3];
    int i;
    for (i = 0; i < series->count; ++i)
        if (!strcmp(path_to_system(series->items[i].file, name, sizeof(name)), rf_option("RF1VRSeries"))) break;
    if (i == series->count || !apps_test_series(series->items[i].file)) rf_fail("Series unavailable. Refresh content.");
    if (!host) apps_test_game_mode(race ? GAME_MODE_QUICKRACE : GAME_MODE_PRACTICE);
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
        else settings_test_value(host ? "MULTI Race Finish Criteria" : "QUICK Race Finish Criteria", 1);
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
