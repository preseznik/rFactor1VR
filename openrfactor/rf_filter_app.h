/* SPDX-License-Identifier: GPL-3.0-or-later
   Included by main.c alongside the integrated session entry points. */
#include "rf_filter.h"
#define RF_SLOTS 64
typedef struct RfLook {
    char name[192];
    int lighting, atlas, twilight, values[2][RF_Count];
} RfLook;
static RfLook rf_library[RF_SLOTS+1], rf_edit, rf_undo;
static int rf_stats, rf_escape_held, rf_period;
static int rf_slot = -1, rf_count, rf_edge, rf_live_keys, rf_bar, rf_checked, rf_previous, rf_compare, rf_can_undo, rf_seq;
static int rf_tuning, rf_group, rf_page;
static float rf_x, rf_y, rf_sun, rf_bias;
static int rf_floating, rf_window_drag;
static uint64_t rf_pointer_until;
static const char *rf_feedback = "";
static float rf_meter_bars[32], rf_meter_ev, rf_meter_weight;
static int rf_meter_ready;
float rf_meter_visibility=-1;
unsigned rf_meter_generation;
float rf_values[RF_Count], rf_curves[2][5], rf_daylight;
unsigned rf_atlas;
int rf_dimension, rf_active, rf_panel;

static int rf_read(const char *file, void *data, int max) {
    char path[PATH_CAP];
    snprintf(path,sizeof(path),"%s/%s",plat_port_dir(),file);
    int fd = plat_open(path,PLAT_O_READ);
    if (fd < 0) return -1;
    int n = (int)plat_seek(fd,0,PLAT_SEEK_END);
    plat_seek(fd,0,PLAT_SEEK_SET);
    if (n < 0 || n > max || plat_read(fd,data,n) != n) n = -1;
    plat_close(fd);
    return n;
}
#include "rf_weather_app.h"
#include "rf_drive_apps.h"
int rf_meter_requested(void) { return rf_stats || rf_panel==RF_FILTERS; }
void rf_meter_update(const float *bins, const float *adapt) {
    float peak=0;
    rf_meter_weight=0;
    for (int i=0;i<32;++i) {
        rf_meter_bars[i]=bins[8*i]+bins[8*i+4];
        peak=fmaxf(peak,rf_meter_bars[i]);
        rf_meter_weight+=rf_meter_bars[i];
    }
    if (peak>0) for(int i=0;i<32;++i) rf_meter_bars[i]/=peak;
    rf_meter_ev=adapt[0]; rf_meter_visibility=adapt[1]; rf_meter_ready=1;
}
static int rf_solar_valid, rf_rising, rf_lamps;
static float rf_cloud, rf_sunlight = 1.f, rf_facing, rf_wet;
RfDepthProfile rf_depth_profile;

/* The four consecutive entries are dawn, noon, dusk and night. */
static float rf_solar_curve(int first, float t) {
    float edge = rf_values[first + (rf_rising ? 0 : 2)];
    return edge + t * (rf_values[first + (rf_sun >= 0 ? 1 : 3)] - edge);
}
static void rf_adjust_value(int field, float delta, float weight, float low, float high) {
    rf_values[field] = fminf(high, fmaxf(low, rf_values[field] + weight * delta));
}
static void rf_apply(void) {
    rf_active = rf_slot > 0 && !rf_compare;
    if (!rf_active) return;
    float t = fmaxf(0,fminf(1,(rf_sun + .08f + rf_edit.twilight*.001f)/.22f));
    rf_daylight = rf_edit.lighting ? (rf_edit.lighting == 1) : t*t*(3-2*t);
    for (int i=0;i<RF_Count;++i) rf_values[i] = rf_edit.values[1][i] +
        rf_daylight*(rf_edit.values[0][i]-rf_edit.values[1][i]);
    const int fields[]={RF_Operator,RF_Toe,RF_Shoulder,RF_Midpoint,RF_Filmic};
    for (int j=0;j<2;++j) for (int k=0;k<5;++k) rf_curves[j][k]=(float)rf_edit.values[j][fields[k]];
    if (!rf_edit.lighting && rf_solar_valid) {
        float u = fminf(1.f, rf_sun >= 0 ? rf_sun/.65f : -rf_sun/.18f);
        float blend = u*u*(3.f-2.f*u);
        rf_values[RF_Bias] += rf_solar_curve(RF_DawnEV, blend);
        float w = rf_values[RF_Adaptive];
        if (w > 0) {
            float shade = (1.f-rf_sunlight)*rf_daylight;
            float visibility = rf_meter_visibility < 0.f ? 1.f : rf_meter_visibility;
            float direct = rf_facing*rf_sunlight*rf_daylight*visibility;
            rf_adjust_value(RF_Bias, rf_values[RF_SunEV]*direct + rf_values[RF_CloudEV]*rf_cloud + rf_values[RF_ShadeEV]*shade, w, -500, 500);
            rf_adjust_value(RF_Temperature, rf_solar_curve(RF_DawnWarmth,blend) + rf_values[RF_CloudWarmth]*rf_cloud, w, -100, 100);
            rf_adjust_value(RF_Saturation, rf_solar_curve(RF_DawnSaturation,blend), w, 0, 200);
            rf_adjust_value(RF_Contrast, rf_solar_curve(RF_DawnContrast,blend) + rf_values[RF_WetContrast]*rf_wet, w, 0, 200);
            rf_adjust_value(RF_Bloom, rf_solar_curve(RF_DawnBloom,blend) + rf_values[RF_LampBloom]*rf_lamps, w, 0, 100);
            rf_adjust_value(RF_Bleach, rf_values[RF_SunBleach]*direct, w, 0, 100);
            rf_adjust_value(RF_Atmosphere, rf_solar_curve(RF_DawnHaze,blend), w, 0, 100);
        }
    }
    rf_values[RF_Bias] += rf_bias;
}
// Publish one decision to the simulation. The renderer owns the solar
// inputs and the live Materials settings.
static _Atomic int rf_lights_requested;
int rf_automatic_headlights(void) { return rf_lights_requested; }
float rf_darkness(void) { return fminf(1.f,fmaxf(0.f,-rf_sun*8.f)); }
int rf_app_visible(void) { return rf_bar || rf_panel; }
void rf_filter_sun(float height, int valid, int rising) {
    rf_sun = height; rf_solar_valid = valid; rf_rising = rising;
    rf_lights_requested = valid && rf_mat[RM_AUTO_LIGHTS] && rf_darkness()>.5f;
    rf_apply();
}
void rf_filter_conditions(float cloud, float sunlight, float facing, float wet, int lamps) {
    rf_cloud = cloud; rf_sunlight = fminf(1.f,fmaxf(0.f,sunlight));
    rf_facing = fminf(1.f,fmaxf(0.f,facing)); rf_wet = wet; rf_lamps = lamps;
    rf_apply();
}
static void rf_select(int slot) {
    rf_tuning=0; rf_page=slot>0 ? slot/7 : 0;
    rf_slot = slot; rf_compare = rf_can_undo = 0;
    ++rf_meter_generation;
    rf_meter_ready=0; rf_meter_visibility=-1;
    rf_edit = rf_library[slot > 0 ? slot : 0];
    if (rf_atlas) glview_free_tex(rf_atlas);
    rf_atlas = rf_dimension = 0;
    if (rf_edit.atlas) {
        char file[48];
        if (slot == 1) strcpy(file,"filter.bgra");
        else snprintf(file,sizeof(file),"filter-%d.bgra",slot-1);
        int n = rf_edit.atlas == 2 ? 64 : 32, len = n*n*n*8;
        unsigned char *data = malloc(len);
        if (data && rf_read(file,data,len) == len) {
            for (int i=0;i<len;i+=4) { unsigned char b=data[i]; data[i]=data[i+2]; data[i+2]=b; }
            rf_atlas=glview_upload_rgba_mips(data,n*n,n*2,0,0).tex;
            if (rf_atlas) rf_dimension=n;
        }
        free(data);
    }
    rf_apply();
    char message[260];
    snprintf(message,sizeof(message),"Filters slot %d: %s (LUT %d)",slot,rf_edit.name,rf_dimension);
    log_line(message);
}
static void rf_load_filters(void) {
    rf_checked = 1;
    rf_panel_bindings();
    rf_materials_init();
    rf_neural_init();
    rf_weather_init();
    rf_depth_profile.density = rf_weather_setting("RF1VRHazeDensity",0,0,100);
    rf_depth_profile.start = rf_weather_setting("RF1VRHazeStart",70,0,2000);
    rf_depth_profile.half_distance = rf_weather_setting("RF1VRHazeDistance",350,10,3000);
    rf_depth_profile.colour = rf_weather_setting("RF1VRHazeColour",0xbecedf,0,0xffffff);
    rf_depth_profile.ao_range = rf_weather_setting("RF1VRAORange",0,0,150);
    rf_depth_profile.ao_steps = rf_weather_setting("RF1VRAOSteps",6,2,6);
    rf_edge=pc_setting_int("RF1VRApps",0);
    rf_floating=pc_setting_int("RF1VRFloatingApps",1);
    rf_live_keys=pc_setting_int("RF1VRLiveKeys",1);
    rf_stats = pc_setting_int("RF1VRStats",0);
    if (!*rf_option("RF1VRFilters")) return;
    char *data = malloc(262145);
    if (!data) return;
    int n = rf_read("filters.live",data,262144), count=0, keys=0;
    if (n <= 0) goto done;
    data[n]=0;
    char *line=strchr(data,'\n');
    if (!line || sscanf(data,"RF1VR1 %d %d",&keys,&count)!=2 || count<0 || count>RF_SLOTS) goto done;
    strcpy(rf_library[0].name,"Original");
    for (int i=1;i<=count;++i) {
        char *p=line+1; line=strchr(p,'\n');
        if (!line) goto done;
        *line=0;
        RfLook *look=&rf_library[i];
        for (int j=0;j<4+2*RF_Count;++j) {
            char *end; long v=strtol(p,&end,10);
            if (end==p || v < -10000 || v > 10000 || *end != (j==3+2*RF_Count?'\t':',')) goto done;
            if (!j && v!=4) goto done;
            if (j==1) look->lighting=(int)v;
            if (j==2) look->atlas=(int)v;
            if (j==3) look->twilight=(int)v;
            if (j>=4) look->values[(j-4)/RF_Count][(j-4)%RF_Count]=(int)v;
            p=end+1;
        }
        snprintf(look->name,sizeof(look->name),"%s",p);
    }
    rf_count=count;
    rf_bias=(float)pc_setting_int("RF1VRBias",0);
    int slot=pc_setting_int("RF1VRFilters",-1);
    rf_select(slot>=-1 && slot<=count ? slot : 0);
done:
    free(data);
}
/* Backend timestamps from completed Vulkan submissions, after startup and LUT upload. */
void rf_filter_timing(unsigned frames, unsigned long long ns) {
    static int last_slot=-100, last_panel=-1;
    static unsigned samples, warm;
    static unsigned long long total;
    if (!rf_stats || !frames || !ns) return;
    if (rf_slot!=last_slot || rf_panel!=last_panel) {
        samples=warm=0; total=0; last_slot=rf_slot; last_panel=rf_panel;
    }
    if (warm<12) { warm+=frames; return; }
    total+=ns; samples+=frames;
    if (samples>=30) {
        char msg[256];
        snprintf(msg,sizeof(msg),"Filters GPU: slot %d panel %d frames %u mean %.3f ms daylight %.3f meter %d EV %.3f weight %.1f solar %.3f rising %d cloud %.2f wet %.2f lamps %d bias %.2f warmth %.2f bloom %.2f haze %.2f",
                 rf_slot,rf_panel,samples,(double)total/(samples*1e6),rf_daylight,rf_active && rf_meter_ready,rf_meter_ev,rf_meter_weight,
                 rf_sun,rf_rising,rf_cloud,rf_wet,rf_lamps,rf_values[RF_Bias],rf_values[RF_Temperature],rf_values[RF_Bloom],rf_values[RF_Atmosphere]);
        log_line(msg); samples=0; total=0;
    }
}

static const int rf_saved_fields[] = {RF_Bias,RF_Contrast,RF_Saturation,RF_Temperature,RF_Sharpness,RF_Gamma,RF_Auto,
    RF_Histogram,RF_Target,RF_TrimLow,RF_TrimHigh,RF_Stability,RF_Bloom,RF_Threshold,RF_Glare,RF_Diffusion,
    RF_Halation,RF_Star,RF_Adaptive,RF_SunEV,RF_CloudEV,RF_ShadeEV,RF_WetContrast,RF_LampBloom};
static void rf_save(int action) {
    if (rf_slot<0 || (action==1 && !rf_slot)) return;
    char msg[768], tmp[PATH_CAP], dst[PATH_CAP];
    int len=snprintf(msg,sizeof(msg),"%d %d %d",++rf_seq,action,rf_slot);
    for (int j=0;j<2;++j) for (int k=0;k<24;++k)
        len+=snprintf(msg+len,sizeof(msg)-len," %d",rf_edit.values[j][rf_saved_fields[k]]);
    int fd=rf_output("filter-save.tmp");
    if (fd<0) return;
    int ok=plat_write(fd,msg,len)==len;
    plat_close(fd);
    snprintf(tmp,sizeof(tmp),"%s/filter-save.tmp",plat_port_dir());
    snprintf(dst,sizeof(dst),"%s/filter-save.txt",plat_port_dir());
    rf_feedback=ok && plat_rename(tmp,dst)>=0 ? "Saving..." : "Save failed";
}
static const struct { const char *name; int field,min,max,step; } rf_controls[] = {
    {"Exposure",RF_Bias,-300,300,5},
    {"Contrast",RF_Contrast,0,200,2},
    {"Saturation",RF_Saturation,0,200,2},
    {"Warmth",RF_Temperature,-100,100,2},
    {"Sharpness",RF_Sharpness,0,100,2},
    {"Gamma",RF_Gamma,50,200,2},
    {"Auto exposure",RF_Auto,0,1,1},
    {"Depth histogram",RF_Histogram,0,1,1},
    {"Target",RF_Target,10,90,1},
    {"Reject dark %",RF_TrimLow,0,45,1},
    {"Reject bright %",RF_TrimHigh,0,45,1},
    {"Stability",RF_Stability,0,100,5},
    {"Bloom",RF_Bloom,0,100,2},
    {"Threshold",RF_Threshold,0,100,2},
    {"Glare",RF_Glare,0,100,2},
    {"Diffusion",RF_Diffusion,0,100,2},
    {"Halation",RF_Halation,0,100,2},
    {"Starburst",RF_Star,0,100,2},
    {"Environment response",RF_Adaptive,0,1,1},
    {"Facing sun",RF_SunEV,-200,200,5},
    {"Overcast",RF_CloudEV,-200,200,5},
    {"Shade",RF_ShadeEV,-200,200,5},
    {"Wet contrast",RF_WetContrast,-100,100,2},
    {"Headlight bloom",RF_LampBloom,-100,100,2},
};
_Static_assert(sizeof(rf_controls)/sizeof(*rf_controls)==24, "Six controls per filter section");
enum { RF_PAGE_SIZE=7 };
static void rf_filter_click(int row, float x, int wheel) {
    if (!rf_tuning) {
        if (row==9 || wheel) {
            int dir=wheel ? (wheel>0?-1:1) : x<180?-1:1;
            rf_page=(int)fmaxf(0,fminf(rf_count/RF_PAGE_SIZE,rf_page+dir));
        } else if (row==1) {
            if (x<90) {
                if (rf_slot>0) { rf_compare=!rf_compare; rf_apply(); }
                else if (rf_count) rf_select(1);
            } else if (x<160) {
                if (rf_slot>0) { rf_tuning=1; rf_compare=0; rf_apply(); }
                else rf_feedback="Pick a filter";
            } else rf_save(x<287?2:3);
        } else if (row>=2 && row<9) {
            int index=rf_page*RF_PAGE_SIZE+row-2;
            if (index<=rf_count) { rf_select(index); rf_feedback=""; }
        }
        return;
    }
    if (row==1 && !wheel) {
        if (x<90) rf_tuning=0;
        else rf_period=(int)(x/90)-1;
    } else if (row==2 && !wheel) rf_group=(int)(x/90);
    else if (row>=3 && row<9 && rf_slot>0) {
        int i=rf_group*6+row-3;
        int toggle=rf_controls[i].max==1;
        if (!wheel && !toggle && x<280) return;
        rf_undo=rf_edit; rf_can_undo=1;
        int delta=(wheel ? (wheel>0?1:-1) : (x<320?-1:1))*rf_controls[i].step;
        int flag=!rf_edit.values[rf_period==2][rf_controls[i].field];
        for (int j=0;j<2;++j) {
            if (rf_period && j!=rf_period-1) continue;
            int *v=&rf_edit.values[j][rf_controls[i].field];
            *v=toggle ? flag : (int)fmaxf(rf_controls[i].min,fminf(rf_controls[i].max,*v+delta));
        }
        rf_feedback=""; rf_compare=0; rf_apply();
        if (rf_stats) { char line[128]; snprintf(line,sizeof(line),"Drive apps: tuned %s day=%d night=%d",rf_controls[i].name,
            rf_edit.values[0][rf_controls[i].field],rf_edit.values[1][rf_controls[i].field]); log_line(line); }
    } else if (row==9 && !wheel) {
        if (x>=180) { rf_save(1); return; }
        if (x<90 && rf_can_undo) {rf_edit=rf_undo;rf_can_undo=0;}
        if (x>=90) {rf_undo=rf_edit;rf_edit=rf_library[rf_slot];rf_can_undo=1;}
        rf_apply();
    }
}
static const struct { int panel; const char *label; } rf_tabs[] = {
    {RF_FILTERS,"Filters"}, {RF_SEAT,"Seat / HUD"}, {RF_MATERIALS,"Graphics"},
    {RF_WEATHER,"Weather"}, {RF_CONTROLS,"Controls"}, {0,"X"}
};
static void rf_tab_bounds(int index, float *x, float *y, float *width) {
    int side = rf_edge >= 3;
    *x = side ? (rf_edge == 4 ? 844 : 8) : 194 + index * 108;
    *y = side ? 176 + index * 32 : rf_edge == 2 ? 506 : 8;
    *width = !side && index == 5 ? 32 : 108;
}
static int rf_hit_tab(void) {
    if (rf_floating && rf_panel) return -1;
    for (int i = 0; i < 6; i++) {
        float x,y,w;
        rf_tab_bounds(i,&x,&y,&w);
        if (rf_x >= x && rf_x < x+w && rf_y >= y && rf_y < y+32) return i;
    }
    return -1;
}
/* Positions are in the same 960 x 544 space as the edge bar. Transform
   drawing and hit testing together, including the time slider. */
typedef struct RfAppWindow { float x,y,scale; } RfAppWindow;
static RfAppWindow rf_windows[6];
static float rf_origin(float *x,float *y) {
    if (rf_floating && rf_panel) {
        RfAppWindow *box=&rf_windows[rf_panel];
        if (!box->scale) {
            box->scale=1;
            box->x=rf_edge==4 ? 476 : rf_edge==3 ? 124 : 300;
            box->y=rf_edge==2 ? 498-30*rf_rows() : rf_edge>=3 ? 272-15*rf_rows() : 48;
        }
        *x=box->x; *y=box->y;
        return box->scale;
    }
    *x = rf_edge==4 ? 476 : rf_edge==3 ? 124 : 300;
    *y = rf_edge==2 ? 498-30*rf_rows() : rf_edge>=3 ? 272-15*rf_rows() : 48;
    return 1;
}
static int rf_drag_window(float x,float y,int click,int held) {
    static RfAppWindow initial;
    static float anchor_x,anchor_y;
    RfAppWindow *box=&rf_windows[rf_panel];
    float height=rf_rows()*30+16;
    if (click && x>=0 && x<360 && y>=0 && y<height) {
        if (y<30 && x<76) { rf_leave_panel(0); rf_bar=1; return 1; }
        if (y<30 && x>=320) { rf_leave_panel(0); return 1; }
        if (y<30 || (x>=332 && y>=height-16)) {
            rf_window_drag=y<30 ? 1 : 2;
            anchor_x=rf_x; anchor_y=rf_y; initial=*box;
        } else if (y>=height-16) return 1;
    }
    if (!rf_window_drag) return 0;
    float dx=rf_x-anchor_x,dy=rf_y-anchor_y;
    if (rf_window_drag==2) {
        float delta=fabsf(dx)>fabsf(dy) ? dx/360 : dy/height;
        box->scale=fmaxf(.75f,fminf(initial.scale+delta,fminf(1.75f,536/height)));
        dx=dy=0;
    }
    box->x=fmaxf(4,fminf(initial.x+dx,956-360*box->scale));
    box->y=fmaxf(4,fminf(initial.y+dy,540-height*box->scale));
    if (!held) {
        rf_window_drag=0;
        if (rf_stats) {
            char msg[100];
            snprintf(msg,sizeof(msg),"Drive apps: window %d at %.1f %.1f scale %.2f",rf_panel,box->x,box->y,box->scale);
            log_line(msg);
        }
    }
    return 1;
}
static void rf_filter_shortcuts(void) {
    static int held;
    unsigned char keys[256];
    plat_keys(keys);
    int chord = (keys[29] || keys[157]) && (keys[42] || keys[54]);
    int command = chord ? (keys[33] ? 1 : keys[46] ? 2 : 0) : 0;
    if (command && command != held && plat_focus() && rf_capture < 0 && rf_count) {
        if (command == 1) rf_select((rf_slot+1)%(rf_count+1));
        else if (rf_slot > 0) { rf_compare=!rf_compare; rf_apply(); }
    }
    held = command;
}
void rf_filter_input(int *escape) {
    if (!rf_checked) rf_load_filters();
    rf_position_context();
    if (rf_live_keys) rf_filter_shortcuts();
    if (!rf_edge || rf_seat_shortcuts(escape)) return;
    PlatMouse m; plat_mouse(&m);
    int w,h; plat_surface_size(&w,&h);
    if (!m.present || !m.inside || (!plat_focus() && !pc_setting_int("RF1VRHidden",0)) || w<1 || h<1) {
        rf_pointer_until=0;
        rf_window_drag=0;
        rf_drag_time=0;
        if (!plat_focus() && rf_capture>=0) { rf_capture=-1; rf_key_status="Cancelled"; }
        rf_previous=m.buttons; return;
    }
    float mx=m.x*960.f/w, my=m.y*544.f/h;
    /* The desktop cursor isn't in the headset. Show motion before the bar opens. */
    if (m.buttons & PLAT_MOUSE_RIGHT) rf_pointer_until=0;
    else if ((mx!=rf_x || my!=rf_y) && rf_xr_size(NULL,NULL)) rf_pointer_until=thread_now_us()+1800000;
    rf_x=mx; rf_y=my;
    int click=(m.buttons & PLAT_MOUSE_LEFT) && !(rf_previous & PLAT_MOUSE_LEFT);
    rf_previous=m.buttons;
    if (!*escape) rf_escape_held=0;
    if (*escape && rf_capture>=0) { rf_capture=-1; rf_key_status="Cancelled"; rf_escape_held=1; *escape=0; return; }
    rf_capture_tick();
    if (*escape && (rf_panel || rf_bar || rf_escape_held)) { rf_escape_held=1; rf_leave_panel(0); *escape=0; return; }
    if (m.buttons & PLAT_MOUSE_RIGHT) return;
    float ox,oy,scale=rf_origin(&ox,&oy);
    int edge=rf_edge==1 ? rf_y<12 : rf_edge==2 ? rf_y>532 : rf_edge==3 ? rf_x<12 : rf_x>948;
    float x=(rf_x-ox)/scale,y=(rf_y-oy)/scale;
    if (rf_panel && rf_floating && rf_drag_window(x,y,click,m.buttons & PLAT_MOUSE_LEFT)) return;
    if (rf_panel==RF_WEATHER && rf_weather_slider(x,y,click,m.buttons & PLAT_MOUSE_LEFT,m.wheel)) return;
    /* A close button can overlap the hot edge. Require leaving it to reopen. */
    static int at_edge;
    if (edge && !at_edge) rf_bar=1;
    at_edge=edge;
    int tab = rf_bar ? rf_hit_tab() : -1;
    if (click && tab>=0) {
        int panel=rf_tabs[tab].panel;
        if (panel && panel==rf_panel) return;
        rf_leave_panel(0);
        if (!panel) return;
        rf_bar=1;
        rf_panel=panel;
        rf_feedback="";
        if(rf_panel==RF_SEAT) { rf_seat_hud=0; memcpy(rf_before_pos,rf_pos,sizeof(rf_pos)); rf_before_car=rf_save_car; }
        if(rf_panel==RF_FILTERS) { rf_tuning=0; rf_page=rf_slot>0 ? rf_slot/RF_PAGE_SIZE : 0; }
        if(rf_panel==RF_WEATHER) rf_cloud_page=0;
        if(rf_panel==RF_CONTROLS) rf_list_keys();
        if(rf_stats){char msg[64];snprintf(msg,sizeof(msg),"Drive apps: opened %d",rf_panel);log_line(msg);}
        return;
    }
    if (!rf_panel) return;
    if (rf_seq && !strcmp(rf_feedback,"Saving...")) {
        char ack[24]; int n=rf_read("filter-ack.txt",ack,23);
        if (n>0) { ack[n]=0; int a=atoi(ack); if (abs(a)==rf_seq) rf_feedback=a>0?"Saved":"Save failed"; }
    }
    if (m.wheel && x>=0 && x<360 && y>=30 && y<rf_rows()*30 && rf_capture<0) {
        int row=(int)y/30;
        if (rf_panel==RF_FILTERS) rf_filter_click(row,x,m.wheel);
        else if (rf_panel==RF_WEATHER && (rf_cloud_page ? row>=2 && row<=6 : row==6 || row==7)) rf_weather_click(row,m.wheel>0?359:0);
        else if (rf_panel==RF_CONTROLS) rf_drive_click(8,m.wheel>0?0:359);
        else if ((rf_panel==RF_SEAT && row<=7) ||
                 (rf_panel==RF_MATERIALS && row>=2 && row<=8 && (rf_mat_page!=2 || (row>=4 && row<=7))))
            rf_drive_click(row,m.wheel>0?359:0);
        return;
    }
    if (!click) return;
    if (x<0 || x>=360 || y<0 || y>=rf_rows()*30) return;
    if (y<28 && x>310) { rf_leave_panel(0); return; }
    int row=(int)y/30;
    if(rf_panel==RF_WEATHER){rf_weather_click(row,x);return;}
    if(rf_panel!=RF_FILTERS){rf_drive_click(row,x);return;}
    rf_filter_click(row,x,0);
}
/* Cache antialiased glyphs once. Resizing changes only the quad coordinates,
   so dragging never allocates a new font or uploads a frame of UI pixels. */
static void rf_label(float x,float y,float sx,float sy,float width,unsigned colour,const char *text) {
    static PlatTtfAtlas font;
    static unsigned texture;
    static int tried;
    if (rf_floating && !tried) {
        tried=1;
        if (plat_ttf_atlas("Segoe UI",27,600,1024,512,127,&font)) {
            for (int i=0;i<font.w*font.h;i++) {
                uint8_t *p=font.bgrx+4*i;
                p[3]=p[1]; p[0]=p[1]=p[2]=255;
            }
            texture=glview_upload_rgba_mips(font.bgrx,font.w,font.h,0,1).tex;
            free(font.bgrx); font.bgrx=NULL;
        }
    }
    if (!rf_floating || !texture) {
        glview_text_scaled(x*sx,y*sy,1.15f*sx,1.35f*sy,colour,text);
        return;
    }
    float unit=14.f/36, end=x+width;
    for (const unsigned char *p=(const unsigned char *)text; *p; ++p) {
        int c=*p;
        if ((c&192)==128) continue;
        if (c<32 || c>=font.last) c='?';
        float w=font.cell[c].w,h=font.cell[c].h;
        if (x+w*unit>end) break;
        float u=font.cell[c].x,v=font.cell[c].y;
        glview_draw_sub(texture,x*sx,(y+7-h*unit*.5f)*sy,w*unit*sx,h*unit*sy,
                        u/font.w,v/font.h,(u+w)/font.w,(v+h)/font.h,colour);
        x+=w*unit;
    }
}
void rf_filter_draw(void) {
    if (!rf_bar && !rf_panel && (!rf_pointer_until || thread_now_us()>=rf_pointer_until)) return;
    int w=(int)SCREEN_W,h=(int)SCREEN_H;
    if (glview_vr_app_begin()) rf_xr_hud_size(&w,&h);
    float sx=w/960.f,sy=h/544.f,x,y,scale=rf_origin(&x,&y);
    if (!rf_bar && !rf_panel) {
        glview_rect((rf_x-3)*sx,(rf_y-3)*sy,7*sx,7*sy,RGBA8(24,25,29,235));
        glview_rect((rf_x-2)*sx,(rf_y-2)*sy,5*sx,5*sy,RGBA8(255,150,55,255));
        glview_vr_hud_end();
        return;
    }
    int hover=rf_hit_tab();
    if (!rf_floating || !rf_panel) for (int i=0;i<6;i++) {
        float tx,ty,tw;
        rf_tab_bounds(i,&tx,&ty,&tw);
        int selected=rf_panel && rf_panel==rf_tabs[i].panel;
        glview_rect(tx*sx,ty*sy,(tw-2)*sx,30*sy,selected ? RGBA8(171,72,17,255) :
                    i==hover ? RGBA8(66,60,56,255) : RGBA8(24,25,29,245));
        rf_label(tx+9,ty+8,sx,sy,tw-12,RGBA8(245,245,245,255),rf_tabs[i].label);
        if (rf_floating) glview_rect(tx*sx,ty*sy,(tw-2)*sx,2*sy,RGBA8(255,132,58,255));
    }
    if (!rf_panel) goto pointer;
    x/=scale; y/=scale; sx*=scale; sy*=scale;
    glview_rect(x*sx,y*sy,360*sx,(rf_rows()*30+(rf_floating?16:0))*sy,RGBA8(24,25,29,245));
    glview_rect(x*sx,y*sy,360*sx,2*sy,RGBA8(255,132,44,255));
    #define LABEL(dx,row,text) rf_label(x+(dx),y+8+(row)*30,sx,sy,355-(dx),RGBA8(245,245,245,255),(text))
    static const char *const titles[]={"","Filters","Seat / HUD","Graphics","Controls","Weather"};
    if (rf_floating) {
        glview_rect((x+4)*sx,(y+4)*sy,68*sx,23*sy,RGBA8(53,55,63,255));
        glview_rect((x+322)*sx,(y+4)*sy,34*sx,23*sy,RGBA8(53,55,63,255));
        LABEL(13,0,"< Apps"); LABEL(105,0,titles[rf_panel]); LABEL(210,0,rf_feedback); LABEL(334,0,"X");
        for(int i=0;i<3;i++)
            glview_rect((x+337+5*i)*sx,(y+rf_rows()*30+11-4*i)*sy,(18-5*i)*sx,2*sy,RGBA8(255,132,58,255));
        for(int i=1;i<rf_rows();++i)
            glview_rect((x+4)*sx,(y+i*30+1)*sy,352*sx,28*sy,RGBA8(44,46,53,255));
    } else {
        LABEL(9,0,titles[rf_panel]);LABEL(170,0,rf_feedback);LABEL(330,0,"X");
        for(int i=1;i<rf_rows();++i)glview_rect(x*sx,(y+i*30)*sy,360*sx,sy,RGBA8(64,65,68,255));
    }
    float px=rf_x/scale-x,py=rf_y/scale-y;
    if (px>=0 && px<360 && py>=30 && py<rf_rows()*30)
        glview_rect(x*sx,(y+30*(int)(py/30))*sy,360*sx,29*sy,RGBA8(66,60,56,255));
    if (rf_panel==RF_FILTERS) {
        char line[100];
        if (!rf_tuning) {
            LABEL(7,1,rf_compare?"Restore":rf_slot>0?"Compare":"Try first");
            LABEL(99,1,"Tune"); LABEL(162,1,"Use on track"); LABEL(292,1,"Unpin");
            for (int i=0;i<RF_PAGE_SIZE;i++) {
                int n=rf_page*RF_PAGE_SIZE+i;
                if (n>rf_count) break;
                if (n==rf_slot) glview_rect(x*sx,(y+30*(i+2))*sy,360*sx,29*sy,RGBA8(171,72,17,255));
                snprintf(line,sizeof(line),"%.35s",rf_library[n].name);
                LABEL(9,i+2,line);
            }
            snprintf(line,sizeof(line),"Page %d of %d",rf_page+1,rf_count/RF_PAGE_SIZE+1);
            LABEL(9,9,"<"); LABEL(122,9,line); LABEL(330,9,">");
        } else {
            const char *sections[]={"Basic","Exposure","Lens","Adaptive"};
            glview_rect((x+90*(rf_period+1))*sx,(y+57)*sy,90*sx,2*sy,RGBA8(255,132,44,255));
            LABEL(8,1,"< List");LABEL(100,1,"Both");LABEL(200,1,"Day");LABEL(276,1,"Night");
            glview_rect((x+90*rf_group)*sx,(y+87)*sy,90*sx,2*sy,RGBA8(255,132,44,255));
            for(int i=0;i<4;i++) LABEL(6+90*i,2,sections[i]);
            for(int i=0;i<6;i++) {
                int k=rf_group*6+i, field=rf_controls[k].field, day=rf_edit.values[0][field], night=rf_edit.values[1][field];
                int value=rf_period==2?night:day;
                LABEL(8,3+i,rf_controls[k].name);
                if (!rf_period && day!=night) snprintf(line,sizeof(line),"%d/%d",day,night);
                else if (rf_controls[k].max==1) strcpy(line,value?"On":"Off");
                else if (k==0 || (k>=19 && k<=21)) snprintf(line,sizeof(line),"%+.2f EV",.01*value);
                else if (k==5) snprintf(line,sizeof(line),"%.2f",.01*value);
                else snprintf(line,sizeof(line),"%d",value);
                LABEL(rf_controls[k].max==1 ? 230 : 192,3+i,line);
                if (rf_controls[k].max!=1) {LABEL(290,3+i,"-"); LABEL(332,3+i,"+");}
            }
            LABEL(9,9,"Undo"); LABEL(99,9,"Reset"); LABEL(213,9,"Save copy");
        }
        if (!rf_active) snprintf(line,sizeof(line),"%.32s",rf_slot<0?"Engine settings":"Original");
        else if (rf_values[RF_Auto]<.5f) strcpy(line,"Auto exposure off");
        else if (!rf_meter_ready) strcpy(line,"Metering...");
        else snprintf(line,sizeof(line),"Exposure  %+.2f EV",rf_meter_ev);
        LABEL(9,10,line);
        if (rf_active && rf_meter_ready) for(int i=0;i<32;++i) {
            float bar=21*rf_meter_bars[i];
            if(bar>=1) glview_rect((x+190+5*i)*sx,(y+326-bar)*sy,4*sx,bar*sy,RGBA8(238,162,94,255));
        }
    } else if (rf_panel==RF_WEATHER && rf_race_sky) {
        int race=rf_race_minutes();
        char line[80];
        LABEL(9,1,"Server controls time and weather");
        snprintf(line,sizeof(line),"Sky   %s",rf_sky_names[rf_weather.mode]);
        LABEL(9,2,line);
        snprintf(line,sizeof(line),"Race time   %02d:%02d",race/60,race%60);
        LABEL(9,3,line);
    } else if (rf_panel==RF_WEATHER && rf_cloud_page) {
        char line[64];
        LABEL(9,1,"< Weather");
        for (int j=0;j<4;j++) {
            snprintf(line,sizeof(line),"%s  %d%%",rf_cloud_labels[j],*rf_cloud_values[j]);
            LABEL(9,j+2,"-"); LABEL(42,j+2,line); LABEL(330,j+2,"+");
        }
        snprintf(line,sizeof(line),"Quality  %s",rf_cloud_quality[rf_weather.clouds.quality]);
        LABEL(9,6,"<"); LABEL(42,6,line); LABEL(330,6,">");
        LABEL(9,7,"Reset cloud controls");
        LABEL(9,9,"100% uses the preset value");
    } else if (rf_panel==RF_WEATHER) {
        char line[80];
        int race=rf_race_minutes(), now=rf_display_minutes();
        LABEL(9,1,"<"); LABEL(42,1,rf_sky_names[rf_weather.mode]); LABEL(330,1,">");
        if (rf_time_available()) {
            snprintf(line,sizeof(line),"Sky %02d:%02d Race %02d:%02d",now/60,now%60,race/60,race%60);
            glview_rect((x+203)*sx,(y+62)*sy,155*sx,26*sy,RGBA8(51,53,58,255));
            LABEL(9,2,line); LABEL(209,2,"Follow race time");
            if (rf_weather.minutes==-1) glview_rect((x+203)*sx,(y+87)*sy,155*sx,2*sy,RGBA8(247,121,45,255));
            if (rf_floating) {
                rf_label(x+12,y+92,sx,sy,18,RGBA8(245,245,245,255),"-");
                rf_label(x+337,y+92,sx,sy,18,RGBA8(245,245,245,255),"+");
            } else { LABEL(9,3,"-"); LABEL(333,3,"+"); }
            float rail=(RF_RAIL_RIGHT-RF_RAIL_LEFT), pos=rail*now/1439.f;
            glview_rect((x+RF_RAIL_LEFT)*sx,(y+98)*sy,rail*sx,3*sy,RGBA8(101,102,108,255));
            glview_rect((x+RF_RAIL_LEFT)*sx,(y+98)*sy,pos*sx,3*sy,RGBA8(247,121,45,255));
            glview_rect((x+RF_RAIL_LEFT+pos-3)*sx,(y+94)*sy,6*sx,11*sy,RGBA8(255,157,72,255));
            for(int i=0;i<5;i++){
                static const char *const times[]={"00:00","06:00","12:00","18:00","23:59"};
                float mark=x+RF_RAIL_LEFT+rail*i/4;
                if (rf_floating) rf_label(mark-17,y+106,sx,sy,43,RGBA8(211,211,214,255),times[i]);
                else glview_text_scaled((mark-14)*sx,(y+108)*sy,sx,sy,RGBA8(211,211,214,255),times[i]);
            }
            if (rf_weather.minutes>=0 && rf_weather.minutes%360==0)
                glview_rect((x+90*((rf_weather.minutes/360+3)%4))*sx,(y+147)*sy,90*sx,2*sy,RGBA8(255,132,44,255));
            LABEL(9,4,"Dawn"); LABEL(99,4,"Noon"); LABEL(189,4,"Dusk"); LABEL(279,4,"Night");
        } else { LABEL(9,2,"Track has no solar coordinates"); }
        if (rf_weather.mode) {
            LABEL(9,5,rf_weather.layered ? "Layered sky on" : "Layered sky off");
            if (rf_weather.mode>1) LABEL(195,5,"Clouds >");
            snprintf(line,sizeof(line),"Scattering  %d%%",rf_weather.scattering);
            LABEL(9,6,"-"); LABEL(42,6,line); LABEL(330,6,"+");
            if (rf_weather.mode>1) {
                snprintf(line,sizeof(line),"Cloud shadows  %d%%",rf_weather.shadows);
                LABEL(9,7,"-"); LABEL(42,7,line); LABEL(330,7,"+");
            }
        } else { LABEL(9,5,"Original keeps the race weather"); }
        LABEL(9,8,rf_weather.dry ? "Rain off  (grip unchanged)" : "Rain from session  (grip unchanged)");
        LABEL(9,9,"Restore launch weather and time");
    } else if(rf_panel){
        char line[120];
        if(rf_panel==RF_SEAT){
            glview_rect(x*sx,(y+(rf_seat_hud?120:30))*sy,3*sx,(rf_seat_hud?120:90)*sy,RGBA8(255,132,44,255));
            for(int i=0;i<POS_COUNT;i++){
                LABEL(9,i+1,"-"); snprintf(line,sizeof(line),"%s  %d cm",rf_pos_fields[i].label,rf_pos[i]);
                LABEL(35,i+1,line); LABEL(330,i+1,"+");
            }
            LABEL(9,8,rf_save_car?"Series":"> Series");LABEL(189,8,rf_save_car?"> This car":"This car");
            LABEL(9,9,"Reset"); LABEL(129,9,"Cancel"); LABEL(249,9,"Save");
        } else if(rf_panel==RF_MATERIALS){
            glview_rect((x+rf_mat_page*(rf_neural_revision?120:180))*sx,(y+57)*sy,(rf_neural_revision?120:180)*sx,2*sy,RGBA8(255,132,44,255));
            LABEL(9,1,rf_mat_page? "Materials":"> Materials");
            if (rf_neural_revision) {
                LABEL(124,1,rf_mat_page==1?"> Road/lights":"Road/lights");
                LABEL(250,1,rf_mat_page==2?"> DLSS 5":"DLSS 5");
            } else { LABEL(170,1,rf_mat_page?"> Road and light":"Road and light"); }
            if (rf_mat_page==2) {
                const char *labels[]={"Strength","Local tone","Detail","Blend"};
                int values[]={rf_neural.strength,rf_neural.tone,rf_neural.detail,rf_neural.blend};
                LABEL(9,2,rf_neural.bypass?"DLSS 5 bypassed":rf_neural_state<0?"Unavailable": "DLSS 5 on");
                snprintf(line,sizeof(line),"%.1f ms  %s",.1*rf_neural_ms10,rf_neural.bypass?"Off":
                         rf_neural_state==2?"Reused":rf_neural_state==1?"Fresh":"Original");
                LABEL(180,2,line);
                LABEL(9,3,rf_neural.pipeline?"Mode   Pipelined":"Mode   Matching");
                for(int j=0;j<4;j++) {
                    snprintf(line,sizeof(line),"%s  %d%%",labels[j],values[j]);
                    LABEL(9,j+4,"-"); LABEL(35,j+4,line); LABEL(330,j+4,"+");
                }
                snprintf(line,sizeof(line),"Fresh %u  Reused %u  Skipped %u",rf_neural_fresh,rf_neural_reused,rf_neural_skipped);
                LABEL(9,8,line);
            } else for(int j=0;j<7;j++){
                int k=(rf_mat_page?7:0)+j;if(k>=RM_COUNT)break;
                if(!rf_material_enabled(k)) {
                    rf_label(x+35,y+8+(j+2)*30,sx,sy,285,RGBA8(152,152,152,255),rf_mat_label[k]);
                    continue;
                }
                if(k==RM_ON || k==RM_AUTO_LIGHTS)snprintf(line,sizeof(line),"%s  %s",rf_mat_label[k],rf_mat[k]?"ON":"OFF");
                else {
                    LABEL(9,j+2,"-"); LABEL(330,j+2,"+");
                    if (k==RM_WET && !rf_mat[k]) snprintf(line,sizeof(line),"Wet road  Auto");
                    else snprintf(line,sizeof(line),"%s  %d%%",rf_mat_label[k],rf_mat[k]);
                }
                LABEL(35,j+2,line);
            }
            LABEL(9,9,"Restore launch settings");
        } else {
            LABEL(9,1,rf_action_count?rf_key_status:"No keyboard bindings");
            for(int j=0;j<6 && rf_key_page*6+j<rf_action_count;j++){
                int i=rf_key_page*6+j,b=rf_base_keys[i];
                snprintf(line,sizeof(line),"%.20s",controls_shown_name(rf_actions[i])); LABEL(9,j+2,line);
                rf_label(x+200,y+8+(j+2)*30,sx,sy,86,RGBA8(245,245,245,255),
                         rf_capture==i?"Press key":rf_key_label(rf_remap[b]?rf_remap[b]:b));
                LABEL(291,j+2,"Reset");
                if (rf_capture==i || rf_remap[b]) glview_rect(x*sx,(y+(j+2)*30)*sy,3*sx,29*sy,RGBA8(255,132,44,255));
            }
            snprintf(line,sizeof(line),"Page %d of %d",rf_key_page+1,(rf_action_count+5)/6>0?(rf_action_count+5)/6:1);
            LABEL(9,8,"<");LABEL(95,8,line);LABEL(330,8,">");LABEL(9,9,"Reset all"); LABEL(160,9,"This drive only");
        }
    }
    #undef LABEL
pointer:
    if (!rf_floating || rf_xr_size(NULL,NULL))
        glview_rect((rf_x-2)*w/960.f,(rf_y-2)*h/544.f,5*w/960.f,5*h/544.f,RGBA8(255,150,55,255));
    glview_vr_hud_end();
}
