/* SPDX-License-Identifier: GPL-3.0-or-later
   Open-rFactor PC integration. Accessed on the render thread only. */
#pragma once

unsigned rf_pad_buttons(void);
int rf_xr_paced(void);
int rf_xr_second_eye(void);
int rf_xr_driving(void);
int rf_xr_tracking(void);
int rf_xr_stereo_drawn(void);
int rf_xr_hud_enabled(void);
int rf_xr_hud_size(int *w, int *h);
int rf_xr_app_layer(void);
void rf_xr_set_app_target(unsigned fbo);
unsigned rf_xr_app_target(void);
void rf_xr_set_hud_target(unsigned fbo);
unsigned rf_xr_hud_target(void);
void rf_xr_eye(int eye, const float origin[3], const float forward[3], const float right[3], const float up[3],
               float position[3], float target[3], float vertical[3]);
void rf_xr_eye_done(void);
const float *rf_xr_tangents(void);

int rf_xr_size(int *width, int *height);

#ifdef VK_VERSION_1_0
VkResult rf_xr_instance(PFN_vkGetInstanceProcAddr proc, const VkInstanceCreateInfo *ci);
int rf_xr_gpu(VkPhysicalDevice gpu);
VkResult rf_xr_device(const VkDeviceCreateInfo *ci);
void rf_xr_session(void);
void rf_xr_begin(void);
void rf_xr_copy(VkCommandBuffer cb, VkImage source, VkImage hud, VkImage app);
void rf_xr_end(void);
void rf_xr_close(void);
void rf_xr_fatal(const char *why, int code);
#endif
