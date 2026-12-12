/* SPDX-License-Identifier: GPL-3.0-or-later
   rFactor1VR for Open-rFactor. One simulation, two independently culled views.
   All OpenXR and Vulkan queue calls stay on the engine's render thread. */
#include "vk_int.h"
#include "rf_xr.h"
#include "rf_filter.h"
#include "plat.h"
#include "../platform/pc.h"
#define XR_NO_PROTOTYPES
#define XR_USE_GRAPHICS_API_VULKAN
#include "openxr/openxr.h"
#include "openxr/openxr_platform.h"
#include <windows.h>
#include <xinput.h>

/* Poll connected pads each frame. Avoid repeated slow lookups for empty slots. */
unsigned rf_pad_buttons(void) {
    static DWORD (WINAPI *read_state)(DWORD,XINPUT_STATE *);
    static int loaded;
    static ULONGLONG retry[4];
    if (!loaded) {
        HMODULE dll=LoadLibraryExW(L"xinput1_4.dll",NULL,LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!dll) dll=LoadLibraryExW(L"xinput9_1_0.dll",NULL,LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (dll) read_state=(DWORD (WINAPI *)(DWORD,XINPUT_STATE *))GetProcAddress(dll,"XInputGetState");
        loaded=1;
    }
    unsigned held=0;
    ULONGLONG now=GetTickCount64();
    for (DWORD i=0;read_state && i<4;i++) {
        XINPUT_STATE state;
        if (now<retry[i]) continue;
        if (read_state(i,&state)!=ERROR_SUCCESS) { retry[i]=now+2000; continue; }
        held |= state.Gamepad.wButtons;
        if (state.Gamepad.bLeftTrigger>128) held |= 0x10000;
        if (state.Gamepad.bRightTrigger>128) held |= 0x20000;
    }
    return held;
}
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define XR_FUNCTIONS(X) \
    X(DestroyInstance) X(GetSystem) X(GetSystemProperties) X(GetVulkanGraphicsRequirements2KHR) \
    X(CreateVulkanInstanceKHR) X(GetVulkanGraphicsDevice2KHR) X(CreateVulkanDeviceKHR) \
    X(EnumerateViewConfigurationViews) X(CreateSession) X(DestroySession) X(BeginSession) X(EndSession) \
    X(CreateReferenceSpace) X(DestroySpace) X(LocateSpace) X(PollEvent) X(WaitFrame) X(BeginFrame) X(EndFrame) \
    X(LocateViews) X(EnumerateSwapchainFormats) X(CreateSwapchain) X(DestroySwapchain) \
    X(EnumerateSwapchainImages) X(AcquireSwapchainImage) X(WaitSwapchainImage) X(ReleaseSwapchainImage)

typedef struct {
    XrSwapchain handle;
    XrSwapchainImageVulkanKHR *images;
    uint32_t count;
    int w, h;
} EyeSurface;

static struct {
#define FIELD(name) PFN_xr##name name;
    XR_FUNCTIONS(FIELD)
#undef FIELD
    HMODULE loader;
    PFN_vkGetInstanceProcAddr vkProc;
    VkPhysicalDevice gpu;
    XrInstance instance;
    XrSystemId system;
    XrSession session;
    XrSpace local, head;
    EyeSurface scene, hud, app;
    unsigned hudTarget, appTarget;
    int appCopied;
    int hudEnabled, hudCopied, overlayLogged;
    float hudDistance, hudHeight, hudWidth;
    XrQuaternionf seatedYaw;
    int w, h, running, begun, located, driving, drawn, copied;
    int centered, keyDown, stereoLogged;
    HANDLE recenterEvent;
    XrFrameState frame;
    XrView views[2];
    XrVector3f center;
    float ca, sa, tangents[4];
    int inEye;
} xr;

void rf_xr_fatal(const char *why, int code) {
    char text[512], path[1024];
    snprintf(text, sizeof(text), "Error: OpenXR %s (%d). Check the active x64 runtime, headset and log.txt.", why, code);
    pc_log("%s", text);
    snprintf(path, sizeof(path), "%s/rf1vr-status.txt", plat_port_dir());
    int fd = plat_open(path, PLAT_O_CREATE | PLAT_O_WRITE | PLAT_O_TRUNC);
    if (fd >= 0) {
        plat_write(fd, text, strlen(text));
        plat_close(fd);
    }
    plat_exit();
}

static void check(XrResult result, const char *name) {
    if (XR_FAILED(result) || result == XR_SESSION_LOSS_PENDING)
        rf_xr_fatal(result == XR_ERROR_FORM_FACTOR_UNAVAILABLE ? "headset unavailable" : name, result);
}
#define CALL(name, ...) check(xr.name(__VA_ARGS__), "xr" #name)

VkResult rf_xr_instance(PFN_vkGetInstanceProcAddr proc, const VkInstanceCreateInfo *ci) {
    char file[1024];
    snprintf(file, sizeof(file), "%s/openxr_loader.dll", pc_exe_dir());
    wchar_t *path = pc_wide(file);
    xr.loader = path ? LoadLibraryExW(path, NULL, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32) : NULL;
    free(path);
    if (!xr.loader) rf_xr_fatal("could not load the engine's openxr_loader.dll", GetLastError());
    PFN_xrGetInstanceProcAddr get = (PFN_xrGetInstanceProcAddr)GetProcAddress(xr.loader, "xrGetInstanceProcAddr");
    if (!get) rf_xr_fatal("invalid loader", GetLastError());
    PFN_xrCreateInstance create = NULL;
    check(get(XR_NULL_HANDLE, "xrCreateInstance", (PFN_xrVoidFunction *)&create), "loader initialization");
    const char *ext = XR_KHR_VULKAN_ENABLE2_EXTENSION_NAME;
    XrInstanceCreateInfo info = {XR_TYPE_INSTANCE_CREATE_INFO};
    strcpy(info.applicationInfo.applicationName, "rFactor1VR");
    strcpy(info.applicationInfo.engineName, "Open-rFactor");
    info.applicationInfo.apiVersion = XR_MAKE_VERSION(1, 0, 0);
    info.enabledExtensionCount = 1;
    info.enabledExtensionNames = &ext;
    check(create(&info, &xr.instance), "initialization with XR_KHR_vulkan_enable2 failed");
#define GET(name) check(get(xr.instance, "xr" #name, (PFN_xrVoidFunction *)&xr.name), "entry point xr" #name);
    XR_FUNCTIONS(GET)
#undef GET
    XrSystemGetInfo system = {XR_TYPE_SYSTEM_GET_INFO};
    system.formFactor = XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY;
    CALL(GetSystem, xr.instance, &system, &xr.system);
    XrGraphicsRequirementsVulkan2KHR req = {XR_TYPE_GRAPHICS_REQUIREMENTS_VULKAN2_KHR};
    CALL(GetVulkanGraphicsRequirements2KHR, xr.instance, xr.system, &req);
    XrVersion api = XR_MAKE_VERSION(VK_API_VERSION_MAJOR(ci->pApplicationInfo->apiVersion),
                                    VK_API_VERSION_MINOR(ci->pApplicationInfo->apiVersion), 0);
    if (api < req.minApiVersionSupported) rf_xr_fatal("runtime requires a newer Vulkan API", 0);
    if (api > req.maxApiVersionSupported)
        pc_log("OpenXR: Vulkan 1.3 exceeds the runtime's tested version, requesting it through enable2");
    XrVulkanInstanceCreateInfoKHR vk = {XR_TYPE_VULKAN_INSTANCE_CREATE_INFO_KHR};
    vk.systemId = xr.system;
    vk.pfnGetInstanceProcAddr = xr.vkProc = proc;
    vk.vulkanCreateInfo = ci;
    VkResult result = VK_ERROR_INITIALIZATION_FAILED;
    CALL(CreateVulkanInstanceKHR, xr.instance, &vk, &VC.instance, &result);
    if (result != VK_SUCCESS) rf_xr_fatal("Vulkan instance creation failed", result);
    XrVulkanGraphicsDeviceGetInfoKHR select = {XR_TYPE_VULKAN_GRAPHICS_DEVICE_GET_INFO_KHR};
    select.systemId = xr.system;
    select.vulkanInstance = VC.instance;
    CALL(GetVulkanGraphicsDevice2KHR, xr.instance, &select, &xr.gpu);
    return result;
}

int rf_xr_gpu(VkPhysicalDevice gpu) { return !xr.instance || xr.gpu == gpu; }

VkResult rf_xr_device(const VkDeviceCreateInfo *ci) {
    XrVulkanDeviceCreateInfoKHR vk = {XR_TYPE_VULKAN_DEVICE_CREATE_INFO_KHR};
    vk.systemId = xr.system;
    vk.pfnGetInstanceProcAddr = xr.vkProc;
    vk.vulkanPhysicalDevice = VC.gpu;
    vk.vulkanCreateInfo = ci;
    VkResult result = VK_ERROR_INITIALIZATION_FAILED;
    CALL(CreateVulkanDeviceKHR, xr.instance, &vk, &VC.device, &result);
    if (result != VK_SUCCESS) rf_xr_fatal("Vulkan device creation failed", result);
    return result;
}

static void make_surface(EyeSurface *surface, const XrSwapchainCreateInfo *swap) {
    surface->w = swap->width;
    surface->h = swap->height;
    CALL(CreateSwapchain, xr.session, swap, &surface->handle);
    CALL(EnumerateSwapchainImages, surface->handle, 0, &surface->count, NULL);
    surface->images = calloc(surface->count, sizeof(*surface->images));
    if (!surface->images || !surface->count) rf_xr_fatal("no swapchain images", 0);
    for (uint32_t i = 0; i < surface->count; i++) surface->images[i].type = XR_TYPE_SWAPCHAIN_IMAGE_VULKAN_KHR;
    CALL(EnumerateSwapchainImages, surface->handle, surface->count, &surface->count, (XrSwapchainImageBaseHeader *)surface->images);
}

void rf_xr_session(void) {
    if (!xr.instance) return;
    char name[96];
    DWORD length = GetEnvironmentVariableA("RF1VR_RECENTER_EVENT", name, sizeof(name));
    if (length && length < sizeof(name)) xr.recenterEvent = OpenEventA(SYNCHRONIZE, FALSE, name);
    XrGraphicsBindingVulkan2KHR graphics = {XR_TYPE_GRAPHICS_BINDING_VULKAN2_KHR};
    graphics.instance = VC.instance;
    graphics.physicalDevice = VC.gpu;
    graphics.device = VC.device;
    graphics.queueFamilyIndex = VC.family;
    XrSessionCreateInfo session = {XR_TYPE_SESSION_CREATE_INFO};
    session.next = &graphics;
    session.systemId = xr.system;
    CALL(CreateSession, xr.instance, &session, &xr.session);
    XrReferenceSpaceCreateInfo space = {XR_TYPE_REFERENCE_SPACE_CREATE_INFO};
    space.poseInReferenceSpace.orientation.w = 1;
    space.referenceSpaceType = XR_REFERENCE_SPACE_TYPE_LOCAL;
    CALL(CreateReferenceSpace, xr.session, &space, &xr.local);
    space.referenceSpaceType = XR_REFERENCE_SPACE_TYPE_VIEW;
    CALL(CreateReferenceSpace, xr.session, &space, &xr.head);

    XrSystemProperties props = {XR_TYPE_SYSTEM_PROPERTIES};
    CALL(GetSystemProperties, xr.instance, xr.system, &props);
    XrViewConfigurationView cfg[2] = {{XR_TYPE_VIEW_CONFIGURATION_VIEW}, {XR_TYPE_VIEW_CONFIGURATION_VIEW}};
    uint32_t count = 0;
    CALL(EnumerateViewConfigurationViews, xr.instance, xr.system, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, 2, &count, cfg);
    if (count != 2) rf_xr_fatal("requires a stereo headset", count);
    /* A single double-wide image with two disjoint subrects also holds the full menu quad. */
    float scale = pc_setting_int("RF1VRResolution", 100) / 100.0f;
    if (scale < .5f || scale > 1.5f) rf_xr_fatal("invalid resolution", 0);
    float w = fmaxf(cfg[0].recommendedImageRectWidth, cfg[1].recommendedImageRectWidth);
    float h = fmaxf(cfg[0].recommendedImageRectHeight, cfg[1].recommendedImageRectHeight);
    if (!(w > 0 && h > 0)) rf_xr_fatal("invalid stereo view size", 0);
    scale = fminf(scale, props.graphicsProperties.maxSwapchainImageWidth / (2 * w));
    scale = fminf(scale, props.graphicsProperties.maxSwapchainImageHeight / h);
    for (int i = 0; i < 2; i++) {
        scale = fminf(scale, cfg[i].maxImageRectWidth / w);
        scale = fminf(scale, cfg[i].maxImageRectHeight / h);
    }
    xr.w = (int)(w * scale) & ~1;
    xr.h = (int)(h * scale) & ~1;
    if (xr.w < 8 || xr.h < 8) rf_xr_fatal("unsupported stereo view size", 0);
    XrSwapchainCreateInfo swap = {XR_TYPE_SWAPCHAIN_CREATE_INFO};
    swap.usageFlags = XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT;
    swap.width = 2 * xr.w;
    swap.height = xr.h;
    swap.sampleCount = swap.faceCount = swap.arraySize = swap.mipCount = 1;
    int64_t formats[128];
    CALL(EnumerateSwapchainFormats, xr.session, 128, &count, formats);
    /* The game's final RGBA8 bytes are already display encoded. Copy them verbatim to sRGB. */
    for (uint32_t i = 0; i < count; i++) {
        if (formats[i] == VK_FORMAT_R8G8B8A8_SRGB) { swap.format = formats[i]; break; }
        if (formats[i] == VK_FORMAT_R8G8B8A8_UNORM) swap.format = formats[i];
    }
    if (!swap.format) rf_xr_fatal("requires an RGBA8 swapchain", 0);
    make_surface(&xr.scene, &swap);
    if (props.graphicsProperties.maxLayerCount >= 2) {
        /* A fixed-aspect UI canvas, independent of headset resolution and mirror window size. */
        int units = (int)fminf(80, fminf(props.graphicsProperties.maxSwapchainImageWidth / 16u,
                                        props.graphicsProperties.maxSwapchainImageHeight / 9u));
        if (units < 1) rf_xr_fatal("invalid HUD dimensions", 0);
        swap.width = units * 16;
        swap.height = units * 9;
        make_surface(&xr.hud, &swap);
        if(props.graphicsProperties.maxLayerCount>=3 && pc_setting_int("RF1VRApps",0)) make_surface(&xr.app,&swap);
        xr.hudEnabled = pc_setting_int("RF1VRHud", 1) != 0;
        xr.hudDistance = fminf(250, fmaxf(60, pc_setting_int("RF1VRHudDistance", 130))) / 100;
        xr.hudWidth = fminf(220, fmaxf(60, pc_setting_int("RF1VRHudWidth", 160))) / 100;
        xr.hudHeight = fminf(60, fmaxf(-60, pc_setting_int("RF1VRHudHeight", -8))) / 100;
    } else pc_log("OpenXR: compositor supports only one layer, driving HUD unavailable");
    pc_log("OpenXR: %s, %dx%d per eye, %u images, format %d", props.systemName, xr.w, xr.h, xr.scene.count, (int)swap.format);
}

int rf_xr_size(int *width, int *height) {
    if (!xr.session) return 0;
    if (width) *width = 2 * xr.w;
    if (height) *height = xr.h;
    return 1;
}

static void events(void) {
    for (;;) {
        XrEventDataBuffer event = {XR_TYPE_EVENT_DATA_BUFFER};
        XrResult result = xr.PollEvent(xr.instance, &event);
        if (result == XR_EVENT_UNAVAILABLE) return;
        check(result, "xrPollEvent");
        if (event.type == XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING) rf_xr_fatal("runtime disconnected", 0);
        if (event.type == XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING) xr.centered = 0;
        if (event.type != XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED) continue;
        XrSessionState state = ((XrEventDataSessionStateChanged *)&event)->state;
        pc_log("OpenXR: session state %d", state);
        if (state == XR_SESSION_STATE_READY && !xr.running) {
            XrSessionBeginInfo begin = {XR_TYPE_SESSION_BEGIN_INFO};
            begin.primaryViewConfigurationType = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
            CALL(BeginSession, xr.session, &begin);
            xr.running = 1;
            xr.centered = 0;
        } else if (state == XR_SESSION_STATE_STOPPING && xr.running) {
            CALL(EndSession, xr.session);
            xr.running = 0;
        } else if (state == XR_SESSION_STATE_LOSS_PENDING) rf_xr_fatal("session lost", state);
        else if (state == XR_SESSION_STATE_EXITING) plat_exit();
    }
}

void rf_xr_begin(void) {
    if (!xr.session) return;
    /* The engine can restart drawing a loading screen without presenting the previous one. */
    if (xr.begun) rf_xr_end();
    xr.driving = xr.located = xr.drawn = xr.copied = xr.hudCopied = 0;
    xr.hudTarget=xr.appTarget=0;
    xr.appCopied=0;
    events();
    if (!xr.running) return;
    int shortcut = pc_setting_int("RF1VRRecenter", VK_DELETE);
    int modifiers = (GetAsyncKeyState(VK_CONTROL) & 0x8000 ? 1 : 0) |
                    (GetAsyncKeyState(VK_MENU) & 0x8000 ? 2 : 0) |
                    (GetAsyncKeyState(VK_SHIFT) & 0x8000 ? 4 : 0);
    int key = shortcut > 0 && shortcut < 256 && modifiers == pc_setting_int("RF1VRModifiers", 1) &&
              (GetAsyncKeyState(shortcut) & 0x8000);
    if ((key && !xr.keyDown) || (xr.recenterEvent && WaitForSingleObject(xr.recenterEvent, 0) == WAIT_OBJECT_0))
        xr.centered = 0;
    xr.keyDown = key;
    xr.frame.type = XR_TYPE_FRAME_STATE;
    CALL(WaitFrame, xr.session, NULL, &xr.frame);
    CALL(BeginFrame, xr.session, NULL);
    xr.begun = 1;
    if (!xr.frame.shouldRender) return;
    XrViewLocateInfo locate = {XR_TYPE_VIEW_LOCATE_INFO};
    locate.viewConfigurationType = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
    locate.displayTime = xr.frame.predictedDisplayTime;
    locate.space = xr.local;
    XrViewState state = {XR_TYPE_VIEW_STATE};
    uint32_t count = 0;
    xr.views[0].type = xr.views[1].type = XR_TYPE_VIEW;
    CALL(LocateViews, xr.session, &locate, &state, 2, &count, xr.views);
    const XrViewStateFlags valid = XR_VIEW_STATE_ORIENTATION_VALID_BIT | XR_VIEW_STATE_POSITION_VALID_BIT;
    if (count != 2 || (state.viewStateFlags & valid) != valid) return;
    if (!xr.centered) {
        XrSpaceLocation head = {XR_TYPE_SPACE_LOCATION};
        CALL(LocateSpace, xr.head, xr.local, locate.displayTime, &head);
        const XrSpaceLocationFlags flags = XR_SPACE_LOCATION_ORIENTATION_VALID_BIT | XR_SPACE_LOCATION_POSITION_VALID_BIT;
        if ((head.locationFlags & flags) != flags) return;
        xr.center = head.pose.position;
        XrQuaternionf q = head.pose.orientation;
        float yaw = atan2f(2 * (q.x*q.z + q.w*q.y), 1 - 2 * (q.x*q.x + q.y*q.y));
        xr.ca = cosf(yaw);
        xr.sa = sinf(yaw);
        xr.seatedYaw = (XrQuaternionf){0, sinf(yaw * .5f), 0, cosf(yaw * .5f)};
        xr.centered = 1;
        pc_log("OpenXR: seated origin reset");
    }
    xr.located = 1;
}

int rf_xr_paced(void) { return xr.running; }
int rf_xr_second_eye(void) { return xr.inEye == 2; }

int rf_xr_tracking(void) { return xr.session && xr.located; }
int rf_xr_driving(void) {
    if (!xr.session) return 0;
    xr.driving = 1;
    return xr.located;
}

/* Inverse seated yaw, then OpenXR right/up/-Z into the car camera's right/up/forward basis.
   Keep the runtime poses untouched for projection submission and late reprojection. */
static void transform(float out[3], XrVector3f v, const float f[3], const float r[3], const float u[3]) {
    float x = xr.ca * v.x - xr.sa * v.z, z = xr.sa * v.x + xr.ca * v.z;
    for (int i = 0; i < 3; i++) out[i] = r[i]*x + u[i]*v.y - f[i]*z;
}

void rf_xr_eye(int eye, const float origin[3], const float f[3], const float r[3], const float u[3],
               float position[3], float target[3], float vertical[3]) {
    XrPosef pose = xr.views[eye].pose;
    XrQuaternionf q = pose.orientation;
    XrVector3f p = {pose.position.x - xr.center.x, pose.position.y - xr.center.y, pose.position.z - xr.center.z};
    XrVector3f forward = {-2*(q.x*q.z + q.w*q.y), -2*(q.y*q.z - q.w*q.x), 2*(q.x*q.x + q.y*q.y) - 1};
    XrVector3f up = {2*(q.x*q.y - q.w*q.z), 1 - 2*(q.x*q.x + q.z*q.z), 2*(q.y*q.z + q.w*q.x)};
    transform(position, p, f, r, u);
    transform(target, forward, f, r, u);
    transform(vertical, up, f, r, u);
    for (int i = 0; i < 3; i++) {
        position[i] += origin[i];
        target[i] += position[i];
    }
    XrFovf a = xr.views[eye].fov;
    xr.tangents[0] = tanf(a.angleLeft);
    xr.tangents[1] = tanf(a.angleRight);
    xr.tangents[2] = tanf(a.angleDown);
    xr.tangents[3] = tanf(a.angleUp);
    xr.inEye = eye + 1;
}

const float *rf_xr_tangents(void) { return xr.inEye ? xr.tangents : NULL; }
void rf_xr_eye_done(void) {
    xr.drawn |= xr.inEye;
    xr.inEye = 0;
}
int rf_xr_stereo_drawn(void) { return xr.drawn == 3; }

int rf_xr_hud_enabled(void) { return xr.hudEnabled; }
int rf_xr_hud_size(int *w, int *h) {
    if (!xr.hud.handle) return 0;
    *w = xr.hud.w;
    *h = xr.hud.h;
    return 1;
}
int rf_xr_app_layer(void) { return xr.app.handle!=XR_NULL_HANDLE; }
unsigned rf_xr_app_target(void) { return xr.appTarget; }
void rf_xr_set_app_target(unsigned fbo) { xr.appTarget=fbo; }
void rf_xr_set_hud_target(unsigned fbo) { xr.hudTarget = fbo; }
unsigned rf_xr_hud_target(void) { return xr.hudTarget; }

static void copy_surface(VkCommandBuffer cb, VkImage source, EyeSurface *surface) {
    uint32_t index;
    CALL(AcquireSwapchainImage, surface->handle, NULL, &index);
    XrSwapchainImageWaitInfo wait = {XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO};
    wait.timeout = XR_INFINITE_DURATION;
    CALL(WaitSwapchainImage, surface->handle, &wait);
    if (index >= surface->count) rf_xr_fatal("invalid swapchain image", index);
    VkImage dst = surface->images[index].image;
    vk_barrier(cb, dst, VK_IMAGE_ASPECT_COLOR_BIT, 1, 1, VK_IMAGE_LAYOUT_UNDEFINED, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
               VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT, 0, VK_PIPELINE_STAGE_2_ALL_TRANSFER_BIT, VK_ACCESS_2_TRANSFER_WRITE_BIT);
    VkImageCopy copy = {0};
    copy.srcSubresource.aspectMask = VK_IMAGE_ASPECT_COLOR_BIT;
    copy.srcSubresource.layerCount = 1;
    copy.dstSubresource = copy.srcSubresource;
    copy.extent = (VkExtent3D){surface->w, surface->h, 1};
    vkCmdCopyImage(cb, source, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, dst, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &copy);
    vk_barrier(cb, dst, VK_IMAGE_ASPECT_COLOR_BIT, 1, 1, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
               VK_PIPELINE_STAGE_2_ALL_TRANSFER_BIT, VK_ACCESS_2_TRANSFER_WRITE_BIT,
               VK_PIPELINE_STAGE_2_COLOR_ATTACHMENT_OUTPUT_BIT, VK_ACCESS_2_COLOR_ATTACHMENT_READ_BIT | VK_ACCESS_2_COLOR_ATTACHMENT_WRITE_BIT);
}

void rf_xr_copy(VkCommandBuffer cb, VkImage source, VkImage hud, VkImage app) {
    if (!xr.begun || !xr.frame.shouldRender || (xr.driving && xr.drawn != 3)) return;
    if (xr.driving && hud && xr.hud.handle) {
        copy_surface(cb, hud, &xr.hud);
        xr.hudCopied = 1;
    }
    if(xr.driving && app && xr.app.handle){copy_surface(cb,app,&xr.app);xr.appCopied=1;}
    copy_surface(cb, source, &xr.scene);
    xr.copied = 1;
}

void rf_xr_end(void) {
    if (!xr.begun) return;
    XrCompositionLayerProjectionView eyes[2] = {0};
    XrCompositionLayerProjection projection = {XR_TYPE_COMPOSITION_LAYER_PROJECTION};
    XrCompositionLayerQuad quad = {XR_TYPE_COMPOSITION_LAYER_QUAD};
    const XrCompositionLayerBaseHeader *layer = NULL;
    XrCompositionLayerQuad appQuad = {XR_TYPE_COMPOSITION_LAYER_QUAD};
    const XrCompositionLayerBaseHeader *layers[3];
    unsigned n = 0;
    if (xr.copied) {
        /* The engine has submitted the copy on the same queue given to the runtime. */
        CALL(ReleaseSwapchainImage, xr.scene.handle, NULL);
        if (xr.driving) {
            for (int i = 0; i < 2; i++) {
                eyes[i].type = XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW;
                eyes[i].pose = xr.views[i].pose;
                eyes[i].fov = xr.views[i].fov;
                eyes[i].subImage.swapchain = xr.scene.handle;
                eyes[i].subImage.imageRect = (XrRect2Di){{i * xr.w, 0}, {xr.w, xr.h}};
            }
            projection.space = xr.local;
            projection.viewCount = 2;
            projection.views = eyes;
            layer = (const XrCompositionLayerBaseHeader *)&projection;
        } else {
            quad.space = xr.head;
            quad.eyeVisibility = XR_EYE_VISIBILITY_BOTH;
            quad.subImage.swapchain = xr.scene.handle;
            quad.subImage.imageRect.extent = (XrExtent2Di){2 * xr.w, xr.h};
            quad.pose.orientation.w = 1;
            quad.pose.position.z = -2;
            quad.size = (XrExtent2Df){3.0f, 1.5f * xr.h / xr.w};
            layer = (const XrCompositionLayerBaseHeader *)&quad;
        }
    }
    if (layer) layers[n++] = layer;
    if (xr.hudCopied) {
        CALL(ReleaseSwapchainImage, xr.hud.handle, NULL);
        /* Anchor the HUD at the seated origin so turning the head lets the driver look away. */
        quad.layerFlags = XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT;
        quad.space = xr.local;
        quad.eyeVisibility = XR_EYE_VISIBILITY_BOTH;
        quad.pose.orientation = xr.seatedYaw;
        xr.hudDistance=rf_pos[5]*.01f; xr.hudHeight=-rf_pos[4]*.01f; xr.hudWidth=rf_pos[6]*.01f;
        float right=rf_pos[3]*.01f;
        quad.pose.position = (XrVector3f){xr.center.x + xr.ca*right - xr.sa*xr.hudDistance,
                                         xr.center.y+xr.hudHeight, xr.center.z - xr.sa*right - xr.ca*xr.hudDistance};
        quad.size = (XrExtent2Df){xr.hudWidth, xr.hudWidth * xr.hud.h / xr.hud.w};
        if (!xr.app.handle && rf_app_visible()) {
            quad.space = xr.head;
            quad.pose = (XrPosef){{0,0,0,1},{0,0,-1.15f}};
            quad.size = (XrExtent2Df){1.5f,1.5f*xr.hud.h/xr.hud.w};
        }
        quad.subImage.swapchain = xr.hud.handle;
        quad.subImage.imageRect.extent = (XrExtent2Di){xr.hud.w, xr.hud.h};
        layers[n++] = (const XrCompositionLayerBaseHeader *)&quad;
    }
    if(xr.appCopied){
        CALL(ReleaseSwapchainImage,xr.app.handle,NULL);
        appQuad.layerFlags=XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT;
        appQuad.space=xr.head; appQuad.eyeVisibility=XR_EYE_VISIBILITY_BOTH;
        appQuad.pose=(XrPosef){{0,0,0,1},{0,0,-1.15f}};
        appQuad.size=(XrExtent2Df){1.5f,1.5f*xr.app.h/xr.app.w};
        appQuad.subImage.swapchain=xr.app.handle;
        appQuad.subImage.imageRect.extent=(XrExtent2Di){xr.app.w,xr.app.h};
        layers[n++]=(const XrCompositionLayerBaseHeader*)&appQuad;
    }
    XrFrameEndInfo end = {XR_TYPE_FRAME_END_INFO};
    end.displayTime = xr.frame.predictedDisplayTime;
    end.environmentBlendMode = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
    end.layerCount = n;
    end.layers = n ? layers : NULL;
    xr.begun = 0;
    CALL(EndFrame, xr.session, &end);
    if (xr.hudCopied && !xr.overlayLogged) {
        pc_log("OpenXR: driving overlay submitted %dx%d, width %.2f m, distance %.2f m, height %.2f m",
               xr.hud.w, xr.hud.h, xr.hudWidth, xr.hudDistance, xr.hudHeight);
        xr.overlayLogged = 1;
    }
    if (layer && xr.driving && !xr.stereoLogged) {
        pc_log("OpenXR: first stereo projection submitted, eye X %.4f / %.4f m", eyes[0].pose.position.x, eyes[1].pose.position.x);
        xr.stereoLogged = 1;
    }
    xr.drawn = 0;
}

void rf_xr_close(void) {
    if (xr.recenterEvent) { CloseHandle(xr.recenterEvent); xr.recenterEvent = NULL; }
    if (!xr.loader) return;
    if (xr.app.handle) xr.DestroySwapchain(xr.app.handle);
    if (xr.hud.handle) xr.DestroySwapchain(xr.hud.handle);
    if (xr.scene.handle) xr.DestroySwapchain(xr.scene.handle);
    if (xr.head) xr.DestroySpace(xr.head);
    if (xr.local) xr.DestroySpace(xr.local);
    if (xr.session) xr.DestroySession(xr.session);
    if (xr.instance && xr.DestroyInstance) xr.DestroyInstance(xr.instance);
    free(xr.app.images);
    free(xr.hud.images);
    free(xr.scene.images);
    FreeLibrary(xr.loader);
    memset(&xr, 0, sizeof(xr));
}
