/* SPDX-License-Identifier: GPL-3.0-or-later
   Built into the native game's driving app bar. */
enum { RF_FILTERS = 1, RF_SEAT, RF_MATERIALS, RF_CONTROLS, RF_WEATHER };
enum { POS_RIGHT, POS_UP, POS_FORWARD, HUD_RIGHT, HUD_DROP, HUD_DISTANCE, HUD_WIDTH, POS_COUNT };
static const struct {
    const char *label;
    int lo, hi;
} rf_pos_fields[] = {{"Seat right", -50, 50},  {"Seat height", -50, 50}, {"Seat forward", -50, 50},
                     {"HUD right", -100, 100}, {"HUD drop", -100, 100},  {"HUD distance", 40, 400},
                     {"HUD width", 20, 400}};
int rf_pos[POS_COUNT] = {0, 0, 0, 0, 8, 130, 160};
static int rf_launch_pos[POS_COUNT], rf_before_pos[POS_COUNT], rf_placement_ready, rf_save_car, rf_before_car;
static char rf_car_id[PATH_CAP], rf_series_id[PATH_CAP], rf_position_file[2][80];
static unsigned long long rf_key_hash(unsigned long long h, const char *str) {
    for (; *str; ++str) {
        unsigned char c = (unsigned char)*str;
        if (c == '\\')
            c = '/';
        if (c >= 'A' && c <= 'Z')
            c += 'a' - 'A';
        h = (h ^ c) * 1099511628211ULL;
    }
    return h;
}
static int rf_load_position(const char *file) {
    char buf[192], tail;
    int a[POS_COUNT];
    int n = rf_read(file, buf, sizeof(buf) - 1);
    if (n < 0)
        return 0;
    buf[n] = 0;
    if (sscanf(buf, "RF1POS1 %d %d %d %d %d %d %d %c", &a[0], &a[1], &a[2], &a[3], &a[4], &a[5], &a[6],
               &tail) != POS_COUNT)
        return 0;
    for (int i = 0; i < POS_COUNT; i++)
        if (a[i] < rf_pos_fields[i].lo || a[i] > rf_pos_fields[i].hi)
            return 0;
    memcpy(rf_pos, a, sizeof(a));
    return 1;
}
static void rf_position_context(void) {
    const char *car = apps_vehicle_path(), *series = apps_net_rfm_file();
    if (!car || !series || !*car || !*series)
        return;
    if (rf_placement_ready && !strcmp(car, rf_car_id) && !strcmp(series, rf_series_id))
        return;
    snprintf(rf_car_id, sizeof(rf_car_id), "%s", car);
    snprintf(rf_series_id, sizeof(rf_series_id), "%s", series);
    int base[] = {pc_setting_int("RF1VRSeatRight", 0),   pc_setting_int("RF1VRSeatUp", 0),
                  pc_setting_int("RF1VRSeatForward", 0), pc_setting_int("RF1VRHudRight", 0),
                  -pc_setting_int("RF1VRHudHeight", -8), pc_setting_int("RF1VRHudDistance", 130),
                  pc_setting_int("RF1VRHudWidth", 160)};
    for (int i = 0; i < POS_COUNT; i++)
        rf_pos[i] = (int)fmaxf(rf_pos_fields[i].lo, fminf(rf_pos_fields[i].hi, base[i]));
    unsigned long long mod = rf_key_hash(14695981039346656037ULL, series);
    unsigned long long vehicle = rf_key_hash(rf_key_hash(mod, "|"), car);
    const char *mode = pc_setting_int("RF1VRXR", 0) ? "vr" : "desktop";
    snprintf(rf_position_file[0], 80, "placement-%s-series-%016llx.txt", mode, mod);
    snprintf(rf_position_file[1], 80, "placement-%s-car-%016llx.txt", mode, vehicle);
    rf_load_position(rf_position_file[0]);
    rf_save_car = rf_load_position(rf_position_file[1]);
    memcpy(rf_launch_pos, rf_pos, sizeof(rf_pos));
    rf_placement_ready = 1;
}
static int rf_save_position(void) {
    if (!rf_placement_ready)
        return 0;
    const char *name = rf_position_file[rf_save_car];
    char data[160], tmp[PATH_CAP], dst[PATH_CAP];
    int len = snprintf(data, sizeof(data), "RF1POS1 %d %d %d %d %d %d %d\n", rf_pos[0], rf_pos[1], rf_pos[2],
                       rf_pos[3], rf_pos[4], rf_pos[5], rf_pos[6]);
    int fd = rf_output("placement.tmp");
    if (fd < 0)
        return 0;
    int ok = plat_write(fd, data, len) == len;
    plat_close(fd);
    snprintf(tmp, sizeof(tmp), "%s/placement.tmp", plat_port_dir());
    snprintf(dst, sizeof(dst), "%s/%s", plat_port_dir(), name);
    if (!ok || plat_rename(tmp, dst) < 0)
        return 0;
    if (rf_stats) {
        char msg[240];
        snprintf(msg, sizeof(msg), "Drive apps: saved %s %s", name, data);
        log_line(msg);
    }
    return 1;
}
static void rf_step_position(int field, int d) {
    int step = field == HUD_WIDTH ? 5 : 1, v = rf_pos[field];
    if (field == HUD_DISTANCE)
        step = (d > 0 ? v >= 100 : v > 100) ? 10 : 5;
    rf_pos[field] = (int)fminf(rf_pos_fields[field].hi, fmaxf(rf_pos_fields[field].lo, v + d * step));
}

static const char *const rf_mat_label[RM_COUNT] = {"Enhanced materials",
                                                   "Asphalt",
                                                   "Paint",
                                                   "Environment reflections",
                                                   "Sunlight",
                                                   "Road grain",
                                                   "Metallic paint",
                                                   "Scene reflections",
                                                   "Wet road",
                                                   "Headlight strength",
                                                   "Auto headlights at night",
                                                   "Night lighting",
                                                   "Emissive materials"};
static const int rf_mat_default[RM_COUNT] = {0, 65, 65, 65, 65, 0, 0, 0, 0, 0, 0, 0, 0};
int rf_mat[RM_COUNT], rf_mat_baseline[RM_COUNT], rf_sky_reflections;
static int rf_mat_page;
RfNeuralLook rf_neural;
static RfNeuralLook rf_neural_launch;
unsigned rf_neural_revision, rf_neural_fresh, rf_neural_reused, rf_neural_skipped;
int rf_neural_state, rf_neural_ms10;
static void rf_neural_init(void) {
    const char *args = getenv("RF1VR_NEURAL");
    if (!args || !pc_setting_int("RF1VRNeural",0) || pc_setting_int("RF1VRXR",0)) return;
    if (sscanf(args,"%*d,%d,%d,%d,%*d,%d,", &rf_neural.strength, &rf_neural.tone,
               &rf_neural.detail, &rf_neural.blend) != 4) return;
    const char *pipeline = getenv("RF1VR_NEURAL_PIPELINED");
    rf_neural.pipeline = pipeline && !strcmp(pipeline,"1");
    rf_neural_launch = rf_neural;
    rf_neural_revision = 1;
}
static void rf_neural_edit(int row, int delta) {
    if (row == 2) rf_neural.bypass ^= 1;
    else if (row == 3) rf_neural.pipeline ^= 1;
    else if (row >= 4 && row <= 7) {
        int *fields[] = {&rf_neural.strength,&rf_neural.tone,&rf_neural.detail,&rf_neural.blend};
        int *field = fields[row-4];
        *field = (int)fminf(row==7 ? 100 : 200, fmaxf(0,*field+delta));
    } else if (row == 9) rf_neural = rf_neural_launch;
    else return;
    ++rf_neural_revision;
    if (rf_stats) {
        char msg[168];
        snprintf(msg,sizeof(msg),"Drive apps: neural bypass %d pipeline %d strength %d tone %d detail %d blend %d",
                 rf_neural.bypass,rf_neural.pipeline,rf_neural.strength,rf_neural.tone,rf_neural.detail,rf_neural.blend);
        log_line(msg);
    }
}
static int rf_material_enabled(int field) {
    return rf_mat[RM_ON] || field == RM_ON || (field >= RM_HEAD && field <= RM_NIGHT);
}
static void rf_materials_init(void) {
    rf_sky_reflections=pc_setting_int("RF1VRSkyReflections",0);
    const char *p = rf_option("RF1VRMaterials");
    int a[RM_COUNT];
    memcpy(rf_mat, rf_mat_default, sizeof(rf_mat));
    for (int i = 0; i < RM_COUNT; i++) {
        char *end;
        long v = strtol(p, &end, 10);
        if (p == end || v < 0 || v > ((i == RM_ON || i == RM_AUTO_LIGHTS) ? 1 : 100) ||
            *end != (i + 1 == RM_COUNT ? 0 : ','))
            break;
        a[i] = (int)v;
        if (i + 1 == RM_COUNT)
            memcpy(rf_mat, a, sizeof(a));
        else
            p = end + 1;
    }
    memcpy(rf_mat_baseline, rf_mat, sizeof(rf_mat));
}

/* The controller file remains authoritative. Map keyboard positions only while sampling driving commands. */
int rf_monitored_command = -1;
static int rf_any_remap;
static unsigned char rf_remap[256], rf_key_before[256];
static int rf_actions[256], rf_base_keys[256], rf_occupied[256], rf_action_count, rf_key_page,
    rf_capture = -1, rf_swallow;
static const char *rf_key_status = "Session only";
static void rf_list_keys(void) {
    rf_action_count = 0;
    memset(rf_occupied, 0, sizeof(rf_occupied));
    int count = controls_count();
    for (int c = 0; c < count; c++) {
        int type, key;
        controls_pair(c, &type, &key);
        if (type == 0 && key > 0 && key < 256 && key != 89)
            rf_occupied[key]++;
    }
    for (int c = 0; c < count && rf_action_count < 256; c++) {
        int type, key;
        controls_pair(c, &type, &key);
        if (type == 0 && key > 0 && key < 256 && rf_occupied[key] == 1 && rf_key_allowed(key)) {
            rf_actions[rf_action_count] = c;
            rf_base_keys[rf_action_count++] = key;
        }
    }
    rf_key_page = 0;
    if (rf_stats && rf_action_count > 1) {
        int free_key = 2;
        while (free_key < 256 && (rf_occupied[free_key] || !rf_key_allowed(free_key)))
            free_key++;
        char msg[168];
        snprintf(msg, sizeof(msg), "Drive apps: %d keyboard actions; %s key %d, next %d, free %d",
                 rf_action_count, controls_name(rf_actions[0]), rf_base_keys[0], rf_base_keys[1], free_key);
        log_line(msg);
    }
}
static int rf_seat_keys[13]={15,200,208,203,205,0,0,12,13,35,28,1,14};
static unsigned rf_seat_pad[13];
static int rf_seat_hud,rf_wheel_on;
static void rf_panel_bindings(void) {
    const char *key=rf_option("RF1VRPanelKeys"), *pad=rf_option("RF1VRPanelPad");
    for (int i=0;i<10 && *key;i++) {
        char *end;
        long value=strtol(key,&end,10);
        if (end==key || value<0 || value>255) break;
        rf_seat_keys[i]=(int)value;
        key=end+(*end==',');
    }
    for (int i=0;i<13 && *pad;i++) {
        char *end;
        rf_seat_pad[i]=(unsigned)strtoul(pad,&end,16);
        if (end==pad) break;
        pad=end+(*end==',');
    }
    rf_wheel_on=pc_setting_int("RF1VRPanelWheel",0);
}
void rf_drive_keys(unsigned char keys[256]) {
    if (rf_panel==RF_SEAT)
        for (int i=0;i<13;i++) keys[rf_seat_keys[i]]=0;
    if (rf_capture >= 0) {
        memset(keys, 0, 256);
        return;
    }
    if (rf_swallow)
        keys[rf_swallow] = 0;
    if (!rf_any_remap)
        return;
    unsigned char physical[256];
    memcpy(physical, keys, 256);
    for (int i = 1; i < 256; i++)
        if (rf_remap[i]) {
            keys[i] = physical[rf_remap[i]];
            keys[rf_remap[i]] = 0;
        }
}
static void rf_capture_tick(void) {
    if (rf_capture < 0 && !rf_swallow)
        return;
    unsigned char down[256];
    plat_keys(down);
    if (rf_swallow && !down[rf_swallow])
        rf_swallow = 0;
    if (rf_capture >= 0) {
        int base = rf_base_keys[rf_capture];
        for (int k = 1; k < 256; k++)
            if (down[k] && !rf_key_before[k]) {
                if (k == 1) {
                    rf_capture = -1;
                    rf_key_status = "Cancelled";
                    break;
                }
                if (!rf_key_allowed(k)) {
                    rf_key_status = "Reserved key";
                    break;
                }
                int used = rf_occupied[k] && k != base;
                for (int j = 1; j < 256; j++)
                    if (j != base && rf_remap[j] == k)
                        used = 1;
                if (used) {
                    rf_key_status = "Key already in use";
                    if (rf_stats)
                        log_line("Drive apps: duplicate key refused");
                    break;
                }
                int command = rf_actions[rf_capture];
                rf_any_remap = 1;
                if (rf_stats)
                    rf_monitored_command = command;
                rf_remap[base] = (unsigned char)(k == base ? 0 : k);
                rf_capture = -1;
                rf_swallow = k;
                rf_key_status = "Changed for this drive";
                char msg[170];
                snprintf(msg, sizeof(msg), "Drive apps: bound %s from %d to %d", controls_name(command), base,
                         k);
                log_line(msg);
                break;
            }
    }
    memcpy(rf_key_before, down, 256);
}
static void rf_leave_panel(int keep) {
    if (rf_stats && rf_panel) {
        char msg[100];
        snprintf(msg, sizeof(msg), "Drive apps: closed %d keep %d", rf_panel, keep);
        log_line(msg);
    }
    if (rf_panel == RF_SEAT && !keep) {
        memcpy(rf_pos, rf_before_pos, sizeof(rf_pos));
        rf_save_car = rf_before_car;
    }
    rf_capture = -1;
    rf_drag_time = 0;
    rf_window_drag = 0;
    rf_panel = rf_bar = 0;
}
static int rf_rows(void) { return rf_panel == RF_FILTERS ? 11 : rf_panel == RF_WEATHER ? 9 : rf_panel ? 10 : 1; }
static void rf_drive_click(int row, float x) {
    if (rf_panel == RF_SEAT) {
        if (row >= 1 && row <= 7)
            rf_step_position(row - 1, x < 180 ? -1 : 1);
        if (row == 8)
            rf_save_car = (x >= 180);
        if (row == 9) {
            if (x < 120)
                memcpy(rf_pos, rf_launch_pos, sizeof(rf_pos));
            else if (x < 240)
                rf_leave_panel(0);
            else if (rf_save_position())
                rf_leave_panel(1);
            else
                rf_feedback = "Save failed";
        }
    } else if (rf_panel == RF_MATERIALS) {
        if (row == 1) {
            rf_mat_page = rf_neural_revision ? (int)x/120 : x >= 180;
            return;
        }
        if (rf_mat_page == 2) {
            rf_neural_edit(row, x < 180 ? -5 : 5);
            return;
        }
        if (row >= 2 && row <= 8) {
            int k = (rf_mat_page ? 7 : 0) + row - 2;
            if (k >= RM_COUNT || !rf_material_enabled(k))
                return;
            if (k == RM_ON || k == RM_AUTO_LIGHTS)
                rf_mat[k] = !rf_mat[k];
            else
                rf_mat[k] = (int)fminf(100, fmaxf(0, rf_mat[k] + (x < 180 ? -5 : 5)));
        }
        if (row == 9)
            memcpy(rf_mat, rf_mat_baseline, sizeof(rf_mat));
        if (rf_stats && row >= 2) {
            char msg[160];
            snprintf(msg, sizeof(msg), "Drive apps: materials %d asphalt %d paint %d sun %d wet %d",
                     rf_mat[RM_ON], rf_mat[RM_ASPHALT], rf_mat[RM_PAINT], rf_mat[RM_SUN], rf_mat[RM_WET]);
            log_line(msg);
        }
    } else if (rf_panel == RF_CONTROLS) {
        if (row >= 2 && row < 8) {
            int index = rf_key_page * 6 + row - 2;
            if (index >= rf_action_count)
                return;
            if (x >= 284) {
                rf_remap[rf_base_keys[index]] = 0;
                rf_capture = -1;
                rf_key_status = "Binding reset";
            } else {
                rf_capture = index;
                plat_keys(rf_key_before);
                rf_key_status = "Press free key or Escape";
            }
        }
        if (row == 8) {
            rf_capture = -1;
            if (x < 180 && rf_key_page > 0)
                --rf_key_page;
            if (x >= 180 && (rf_key_page + 1) * 6 < rf_action_count)
                ++rf_key_page;
        }
        if (row == 9) {
            memset(rf_remap, 0, 256);
            rf_any_remap = 0;
            rf_capture = -1;
            rf_key_status = "All bindings reset";
        }
    }
}

/* Same action order as PanelControls.cs. Keep working when the pointer leaves the mirror. */
static int rf_seat_shortcuts(int *escape) {
    static unsigned previous;
    static uint64_t repeat_at, poll_at;
    static unsigned wheel;
    if ((!plat_focus() && !pc_setting_int("RF1VRHidden",0)) || rf_capture>=0 || (rf_panel && rf_panel!=RF_SEAT)) {
        previous=0;
        return 0;
    }
    unsigned char keys[256];
    plat_keys(keys);
    unsigned pad=plat_focus()?rf_pad_buttons():0, held=0;
    uint64_t now=thread_now_us();
    if (rf_wheel_on && now>=poll_at) {
        char data[64]; unsigned sequence;
        int n=rf_read("panel-wheel.state",data,63);
        if (n>0) { data[n]=0; if (sscanf(data,"%u %u",&sequence,&wheel)!=2) wheel=0; }
        poll_at=now+20000;
    }
    for (int i=0;i<13;i++) {
        if (rf_seat_keys[i] && keys[rf_seat_keys[i]]) {
            int side=(keys[42] || keys[54]) && (i==3 || i==4);
            held|=1u<<(side?i+2:i);
        }
        if (pad & rf_seat_pad[i]) held|=1u<<i;
    }
    held|=wheel;
    unsigned pressed=held & ~previous;
    previous=held;
    if (pressed) repeat_at=now+400000;
    else if (now>=repeat_at) { pressed=held & 0x1fe; repeat_at=now+90000; }
    if (!rf_panel) {
        if (!(pressed&1) || !rf_placement_ready) return 0;
        rf_panel=RF_SEAT; rf_bar=1; rf_feedback=""; rf_seat_hud=0;
        memcpy(rf_before_pos,rf_pos,sizeof(rf_pos)); rf_before_car=rf_save_car;
        if (rf_stats) log_line("Drive apps: opened Seat & HUD from shortcut");
        return 1;
    }
    if (*escape || (pressed&(1<<11))) {
        if (*escape) { *escape=0; rf_escape_held=1; }
        rf_leave_panel(0); return 1;
    }
    if (pressed & (1|(1<<10))) { rf_drive_click(9,340); return 1; }
    if (pressed&(1<<9)) rf_seat_hud=!rf_seat_hud;
    if (pressed&(1<<12)) {
        for(int i=0;i<POS_COUNT;i++) if ((i>=HUD_RIGHT)==rf_seat_hud) rf_pos[i]=rf_launch_pos[i];
    }
    for(int i=1;i<=8;i++) if (pressed & (1<<i)) {
        int field=i<=2 ? (rf_seat_hud?HUD_DROP:POS_UP) : i<=4 ? (rf_seat_hud?HUD_DISTANCE:POS_FORWARD) :
                  i<=6 ? (rf_seat_hud?HUD_RIGHT:POS_RIGHT) : HUD_WIDTH;
        if (i<=6 || rf_seat_hud) rf_step_position(field, (i%2 ? -1 : 1)*(field==POS_UP?-1:1));
    }
    return 0;
}
