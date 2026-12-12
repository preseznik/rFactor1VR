/* SPDX-License-Identifier: GPL-3.0-or-later
   Optional desktop Vulkan/D3D11 exchange. Used only on the game's render thread. */
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <vulkan/vulkan_win32.h>
#include "race.h"
#include "rf_filter.h"

int rf_neural_pass; /* -1 tone into single-sample SDR, +1 apply the display filter once to the returned colour */
extern int rf_neural_available;
/* Opt-in benchmark trace. The game clock and lap identify the two timing-line
   crossings even when a long frame makes wall and game time diverge. */
static struct {
    int active, checked, result;
    uint64_t previous, pipeline_us, weather_us, log_us, submit_us, helper_us, grade_us;
} rf_trace;

static void rf_present_trace(unsigned frame, uint64_t before_present, uint64_t after_present) {
    extern uint64_t rf_weather_us, rf_log_us;
    if (!rf_trace.checked) {
        rf_trace.checked = 1;
        if (pc_setting_int("RF1VRFrameTrace", 0)) {
            char path[PATH_CAP + 32];
            snprintf(path, sizeof(path), "%s/frame-times.csv", plat_port_dir());
            rf_trace.active = plat_trace_open(path);
            if (rf_trace.active) {
                plat_trace_line("frame,lap,clock_s,interval_us,present_us,scene_submit_us,helper_us,grade_us,returned,reused,pipeline_us,weather_us,log_us");
            }
        }
    }
    if (!rf_trace.active) return;
    if (race_driving()) {
        if (rf_trace.previous) {
            char row[320];
            snprintf(row, sizeof row, "%u,%d,%.5f,%llu,%llu,%llu,%llu,%llu,%d,%d,%llu,%llu,%llu", frame, race_lap(),
                    race_clock(), (unsigned long long)(after_present-rf_trace.previous),
                    (unsigned long long)(after_present-before_present), (unsigned long long)rf_trace.submit_us,
                    (unsigned long long)rf_trace.helper_us, (unsigned long long)rf_trace.grade_us, rf_trace.result>0, rf_trace.result==2,
                    (unsigned long long)(vk_pipeline_blocked_us()-rf_trace.pipeline_us),
                    (unsigned long long)(rf_weather_us-rf_trace.weather_us), (unsigned long long)(rf_log_us-rf_trace.log_us));
            plat_trace_line(row);
        }
        rf_trace.weather_us = rf_weather_us;
        rf_trace.log_us = rf_log_us;
        rf_trace.pipeline_us = vk_pipeline_blocked_us();
        rf_trace.previous = after_present;
    } else rf_trace.previous = 0;
    rf_trace.submit_us = rf_trace.helper_us = rf_trace.grade_us = 0;
    rf_trace.result = 0;
}
typedef struct {
    VkImage image;
    VkImageView view;
    VkDeviceMemory memory;
    unsigned texture;
    int initialized;
} NrSurface;
static struct {
    HMODULE dll;
    int (*prepare_direct)(LUID,unsigned,unsigned,void(*)(const char*),HANDLE*,HANDLE*);
    int direct, force_copy;
    int (*tune)(int,int,int,int,int);
    unsigned revision;
    NrSurface input,output;
    int (*prepare)(LUID,unsigned,unsigned,void(*)(const char*),HANDLE*);
    int (*process)(unsigned,int), (*process_direct)(unsigned,int);
    void (*close)(void);
    uint32_t w,h;
    int failed,camera;
    LUID luid;
    unsigned last_frame,samples;
    uint64_t times[120];
    VkWin32KeyedMutexAcquireReleaseInfoKHR keys;
    uint64_t acquire,release;
    uint32_t timeout;
} NR;

static void nr_log(const char *s) { pc_log("desktop neural: %s",s); }
static int nr_cmp(const void *a,const void *b) {
    uint64_t x=*(const uint64_t*)a,y=*(const uint64_t*)b;
    return x>y?1:x<y?-1:0;
}
static void nr_record(uint64_t start) {
    NR.times[NR.samples++]=thread_now_us()-start;
    if (NR.samples==120) {
        qsort(NR.times,120,sizeof NR.times[0],nr_cmp);
        pc_log("desktop neural: 120 scene roundtrips p50 %.2f ms p95 %.2f ms p99 %.2f ms",NR.times[59]*.001,NR.times[113]*.001,NR.times[118]*.001);
        NR.samples=0;
    }
}
static void nr_release_images(void) {
    if (VC.device && (NR.input.image || NR.output.image)) vkDeviceWaitIdle(VC.device);
    NrSurface *surfaces[] = {&NR.input,&NR.output};
    for (unsigned i=0;i<2;++i) {
        NrSurface *surface=surfaces[i];
        if (surface->texture) vk_tex_unregister(surface->texture);
        if (!VC.device) continue;
        if (surface->view) vkDestroyImageView(VC.device,surface->view,0);
        if (surface->image) vkDestroyImage(VC.device,surface->image,0);
        if (surface->memory) vkFreeMemory(VC.device,surface->memory,0);
    }
    memset(&NR.input,0,sizeof NR.input);
    memset(&NR.output,0,sizeof NR.output);
}
static void nr_drop(void) {
    nr_release_images();
    if (NR.close) NR.close();
    if (NR.dll) FreeLibrary(NR.dll);
    memset(&NR,0,sizeof NR);
}
static uint64_t nr_retry_at;
static int nr_retried;
static int nr_fail(const char *reason) {
    nr_log(reason);
    NR.failed=1;
    rf_neural_state=-1;
    nr_retry_at=thread_now_us()+2000000;
    return 0;
}
static int nr_import(NrSurface *surface,HANDLE handle,int w,int h) {
    const VkExternalMemoryHandleTypeFlagBits kind=VK_EXTERNAL_MEMORY_HANDLE_TYPE_D3D11_TEXTURE_KMT_BIT;
    PFN_vkGetMemoryWin32HandlePropertiesKHR handle_props=(void*)vkGetDeviceProcAddr(VC.device,"vkGetMemoryWin32HandlePropertiesKHR");
    if(!handle_props) return nr_fail("Vulkan Win32 memory import unavailable");
    VkExternalMemoryImageCreateInfo ext={.sType=VK_STRUCTURE_TYPE_EXTERNAL_MEMORY_IMAGE_CREATE_INFO,.handleTypes=kind};
    VkImageCreateInfo im={.sType=VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,.pNext=&ext,.imageType=VK_IMAGE_TYPE_2D,
        .format=VK_FORMAT_R8G8B8A8_UNORM,.extent={(unsigned)w,(unsigned)h,1},.mipLevels=1,.arrayLayers=1,.samples=VK_SAMPLE_COUNT_1_BIT,
        .usage=VK_IMAGE_USAGE_TRANSFER_SRC_BIT|VK_IMAGE_USAGE_TRANSFER_DST_BIT|VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT|VK_IMAGE_USAGE_SAMPLED_BIT};
    VkPhysicalDeviceExternalImageFormatInfo exf={.sType=VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_EXTERNAL_IMAGE_FORMAT_INFO,.handleType=kind};
    VkPhysicalDeviceImageFormatInfo2 fmt={.sType=VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_IMAGE_FORMAT_INFO_2,.pNext=&exf,
        .type=im.imageType,.format=im.format,.usage=im.usage,.tiling=im.tiling};
    VkExternalImageFormatProperties supports={.sType=VK_STRUCTURE_TYPE_EXTERNAL_IMAGE_FORMAT_PROPERTIES};
    VkImageFormatProperties2 caps={.sType=VK_STRUCTURE_TYPE_IMAGE_FORMAT_PROPERTIES_2,.pNext=&supports};
    if(vkGetPhysicalDeviceImageFormatProperties2(VC.gpu,&fmt,&caps)!=VK_SUCCESS ||
       !(supports.externalMemoryProperties.externalMemoryFeatures & VK_EXTERNAL_MEMORY_FEATURE_IMPORTABLE_BIT))
        return nr_fail("driver does not support importing the shared RGBA8 world surface");
    if (vkCreateImage(VC.device,&im,0,&surface->image)!=VK_SUCCESS) return nr_fail("shared Vulkan colour format unavailable");
    VkMemoryWin32HandlePropertiesKHR supported={.sType=VK_STRUCTURE_TYPE_MEMORY_WIN32_HANDLE_PROPERTIES_KHR};
    if (handle_props(VC.device,kind,handle,&supported)!=VK_SUCCESS) return nr_fail("could not import the D3D11 surface");
    VkMemoryRequirements req; vkGetImageMemoryRequirements(VC.device,surface->image,&req);
    VkMemoryDedicatedAllocateInfo dedicated={.sType=VK_STRUCTURE_TYPE_MEMORY_DEDICATED_ALLOCATE_INFO,.image=surface->image};
    VkImportMemoryWin32HandleInfoKHR import={.sType=VK_STRUCTURE_TYPE_IMPORT_MEMORY_WIN32_HANDLE_INFO_KHR,.pNext=&dedicated,.handleType=kind,.handle=handle};
    VkMemoryAllocateInfo alloc={.sType=VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,.pNext=&import,.allocationSize=req.size,
        .memoryTypeIndex=vk_core_memory_type(req.memoryTypeBits & supported.memoryTypeBits,0,0)};
    if (alloc.memoryTypeIndex==UINT32_MAX || vkAllocateMemory(VC.device,&alloc,0,&surface->memory)!=VK_SUCCESS ||
        vkBindImageMemory(VC.device,surface->image,surface->memory,0)!=VK_SUCCESS) return nr_fail("shared image allocation failed");
    VkImageViewCreateInfo view={.sType=VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO,.image=surface->image,.viewType=VK_IMAGE_VIEW_TYPE_2D,.format=im.format,
        .subresourceRange={VK_IMAGE_ASPECT_COLOR_BIT,0,1,0,1}};
    if (vkCreateImageView(VC.device,&view,0,&surface->view)!=VK_SUCCESS) return nr_fail("shared image view unavailable");
    surface->texture=vk_tex_register(surface->image,surface->view,w,h,0,1);
    if (!surface->texture) return nr_fail("shared image descriptor unavailable");
    return 1;
}
static int nr_ready(int w,int h) {
    if ((NR.w!=(unsigned)w || NR.h!=(unsigned)h) && NR.w) nr_drop();
    if (NR.failed) {
        if (nr_retried || thread_now_us()<nr_retry_at) return 0;
        nr_retried=1;
        nr_log("retrying the configured helper once");
        nr_drop();
    }
    NR.w=w; NR.h=h;
    if (!NR.dll) {
        wchar_t path[32768];
        DWORD n=GetEnvironmentVariableW(L"RF1VR_NEURAL_SURFACE",path,32768);
        if (!n || n>=32768) return nr_fail("missing surface library; continuing with the normal scene");
        NR.dll=LoadLibraryExW(path,0,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!NR.dll) return nr_fail("could not load the desktop GPU surface library");
        NR.prepare=(void*)GetProcAddress(NR.dll,"rfn_prepare");
        NR.process=(void*)GetProcAddress(NR.dll,"rfn_process");
        NR.close=(void*)GetProcAddress(NR.dll,"rfn_close");
        NR.tune=(void*)GetProcAddress(NR.dll,"rfn_tune");
        if (!NR.prepare || !NR.process || !NR.close) return nr_fail("incompatible desktop GPU surface library");
        if (!NR.force_copy && pc_setting_int("RF1VRNeuralDirect",0) && !getenv("RF1VR_NEURAL_PIPELINED") &&
            (!getenv("RF1VR_NEURAL_TRANSPORT") || strcmp(getenv("RF1VR_NEURAL_TRANSPORT"),"2"))) {
            NR.prepare_direct=(void*)GetProcAddress(NR.dll,"rfn_prepare_direct");
            NR.process_direct=(void*)GetProcAddress(NR.dll,"rfn_process_direct");
            NR.direct=NR.prepare_direct && NR.process_direct && !rf_neural.pipeline;
        }
        VkPhysicalDeviceIDProperties id={.sType=VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ID_PROPERTIES};
        VkPhysicalDeviceProperties2 props={.sType=VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2,.pNext=&id};
        vkGetPhysicalDeviceProperties2(VC.gpu,&props);
        if (!id.deviceLUIDValid) return nr_fail("Vulkan adapter LUID unavailable");
        memcpy(&NR.luid,id.deviceLUID,sizeof NR.luid);
    }
    HANDLE handle=0,output=0;
    int prepared=NR.direct ? NR.prepare_direct(NR.luid,w,h,nr_log,&handle,&output)
                           : NR.prepare(NR.luid,w,h,nr_log,&handle);
    if (prepared<0) return nr_fail("helper unavailable; continuing with the normal scene");
    if (!prepared) return 0;
    if (rf_neural_revision && NR.revision!=rf_neural_revision) {
        if (!NR.tune || !NR.tune(rf_neural.strength,rf_neural.tone,rf_neural.detail,rf_neural.blend,rf_neural.pipeline))
            return nr_fail("surface does not support live settings");
        // Both transports use the same helper. Only the imported images
        // change, so the model stays resident when switching modes.
        int direct=NR.prepare_direct && NR.process_direct && !rf_neural.pipeline;
        if (direct!=NR.direct) {
            nr_release_images();
            NR.direct=direct;
        }
        NR.revision=rf_neural_revision;
        NR.last_frame=0;
        // Prepare drains a prior correction before allowing another transfer.
        return 0;
    }
    if (NR.input.texture && (!NR.direct || NR.output.texture)) return 1;
    if (!nr_import(&NR.input,handle,w,h) || (NR.direct && !nr_import(&NR.output,output,w,h))) {
        if (!NR.direct) return 0;
        nr_drop();
        NR.force_copy=1;
        nr_log("direct import unavailable, retrying through the copied shared surface");
        return nr_ready(w,h);
    }
    nr_log(NR.direct ? "direct input and output shared on the same adapter" : "Vulkan and D3D11 share the desktop world on the same adapter");
    return 1;
}
static void nr_barrier(VkCommandBuffer cb,int write,int release) {
    NrSurface *surface=(write || !NR.direct) ? &NR.input : &NR.output;
    VkImageLayout layout=write?VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL:VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
    VkPipelineStageFlags2 stage=write?VK_PIPELINE_STAGE_2_COLOR_ATTACHMENT_OUTPUT_BIT:VK_PIPELINE_STAGE_2_FRAGMENT_SHADER_BIT;
    VkAccessFlags2 access=write?(VK_ACCESS_2_COLOR_ATTACHMENT_WRITE_BIT|VK_ACCESS_2_COLOR_ATTACHMENT_READ_BIT):VK_ACCESS_2_SHADER_SAMPLED_READ_BIT;
    VkImageMemoryBarrier2 b={.sType=VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER_2,.image=surface->image,
        .srcStageMask=release?stage:VK_PIPELINE_STAGE_2_NONE,.dstStageMask=release?VK_PIPELINE_STAGE_2_NONE:stage,
        .srcAccessMask=release?access:0,.dstAccessMask=release?0:access,
        .srcQueueFamilyIndex=release?VC.family:VK_QUEUE_FAMILY_EXTERNAL,.dstQueueFamilyIndex=release?VK_QUEUE_FAMILY_EXTERNAL:VC.family,
        .oldLayout=release?layout:((surface->initialized || !write)?VK_IMAGE_LAYOUT_GENERAL:VK_IMAGE_LAYOUT_UNDEFINED),
        .newLayout=release?VK_IMAGE_LAYOUT_GENERAL:layout,.subresourceRange={VK_IMAGE_ASPECT_COLOR_BIT,0,1,0,1}};
    VkDependencyInfo d={.sType=VK_STRUCTURE_TYPE_DEPENDENCY_INFO,.imageMemoryBarrierCount=1,.pImageMemoryBarriers=&b};
    vkCmdPipelineBarrier2(cb,&d);
    if (release) {
        surface->initialized=1; NR.acquire=NR.direct && !write ? 1 : 0; NR.release=write?1:0; NR.timeout=250;
        NR.keys=(VkWin32KeyedMutexAcquireReleaseInfoKHR){.sType=VK_STRUCTURE_TYPE_WIN32_KEYED_MUTEX_ACQUIRE_RELEASE_INFO_KHR,
            .acquireCount=1,.pAcquireSyncs=&surface->memory,.pAcquireKeys=&NR.acquire,.pAcquireTimeouts=&NR.timeout,
            .releaseCount=1,.pReleaseSyncs=&surface->memory,.pReleaseKeys=&NR.release};
    }
}
