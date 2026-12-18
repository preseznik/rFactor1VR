#include "common.h"
#include "vr_screen.h"
#include "stereo.h"
#include "scene_lighting.h"
#include "emissive.h"
#include "filters.h"
#include "depth_effects.h"
#include "neural.h"
#include "apps.h"
#include "chase_camera.h"
#include "video_mode.h"
#include "pad_rumble.h"
#include <MinHook.h>
#include <initguid.h>  // defines IID_IDirect3DDevice9On12 in this file
#include <d3d9on12.h>
#include <intrin.h>
#include <algorithm>
#include <bit>
#include <cmath>
#include <cstdarg>
#include <iterator>
#include <cstdio>
#include <mutex>
#include <vector>

extern "C" {
extern const unsigned rf1vr_slot_d3d9_CreateDevice, rf1vr_slot_dev_Reset, rf1vr_slot_dev_Present,
    rf1vr_slot_dev_UpdateTexture, rf1vr_slot_dev_StretchRect, rf1vr_slot_dev_GetRenderTargetData,
    rf1vr_slot_dev_BeginScene, rf1vr_slot_dev_EndScene, rf1vr_slot_dev_Clear, rf1vr_slot_dev_SetTransform,
    rf1vr_slot_dev_SetViewport, rf1vr_slot_dev_SetRenderTarget, rf1vr_slot_dev_SetDepthStencilSurface,
    rf1vr_slot_dev_SetVertexShader, rf1vr_slot_dev_SetVertexShaderConstantF, rf1vr_slot_dev_SetPixelShader,
    rf1vr_slot_dev_DrawPrimitive, rf1vr_slot_dev_DrawIndexedPrimitive, rf1vr_slot_dev_DrawPrimitiveUP,
    rf1vr_slot_dev_DrawIndexedPrimitiveUP, rf1vr_slot_dev_SetClipPlane, rf1vr_slot_dev_SetTexture,
    rf1vr_slot_dev_SetSamplerState, rf1vr_slot_dev_BeginStateBlock, rf1vr_slot_dev_EndStateBlock;
}

// D3D9 observer. It records device creation, frame timing and, for the frames named by
// RF1VR_TRACE_FRAME, every state change and draw with the game's call site, and saves back-buffer
// screenshots. Stereo redirects the eye surfaces and viewport. Optional scene lighting
// changes local draw state, then restores the game's bindings before returning.
namespace rf1vr {
namespace {

template<class T> T Slot(void* object, unsigned index) {
    return reinterpret_cast<T>((*static_cast<void***>(object))[index]);
}

// Creates and queues a hook; ApplyHooks() enables everything queued in one thread freeze.
bool Hook(void* target, void* detour, void** original, const char* name) {
    if(MH_CreateHook(target, detour, original) != MH_OK || MH_QueueEnableHook(target) != MH_OK) {
        Log("hook %s at %p FAILED", name, target);
        return false;
    }
    return true;
}

bool ApplyHooks() {
    const MH_STATUS status = MH_ApplyQueued();
    if(status != MH_OK) Log("MH_ApplyQueued failed: %d", status);
    return status == MH_OK;
}

// ---- per-frame state (render thread only) ----
struct FrameStats {
    unsigned draws, primitives, setTransform[4], vsConstants, renderTargets, scenes, clears, clipPlanes;
    LONGLONG drawTicks, sceneTicks; // time inside the draw calls; inside Scene::Render (both eyes, in VR)
};
FrameStats frame{}, total{};
struct DrawTimer { // the time inside one draw call
    LARGE_INTEGER start{};
    DrawTimer() { QueryPerformanceCounter(&start); }
    ~DrawTimer() { LARGE_INTEGER end{}; QueryPerformanceCounter(&end); frame.drawTicks += end.QuadPart - start.QuadPart; }
};
unsigned frameIndex = 0;   // number of completed Present calls
bool tracing = false;
IDirect3DDevice9* observedDevice = nullptr; // the game's device, set at its first Present
unsigned timedTraceLeft = 0;     // frames still to trace for RF1VR_TRACE_SECOND
bool timedTraceDone = false;
unsigned shotSecondsDone = 0;    // bit per RF1VR_SHOT_SECONDS entry
LARGE_INTEGER firstPresent{};
unsigned pendingDraws = 0, pendingPrimitives = 0;
LARGE_INTEGER frequency{}, lastPresent{};
double intervalSum = 0, intervalWorst = 0, presentSum = 0;
unsigned intervalCount = 0;

const char* TransformName(D3DTRANSFORMSTATETYPE type) {
    switch(static_cast<int>(type)) {
    case D3DTS_VIEW: return "VIEW";
    case D3DTS_PROJECTION: return "PROJECTION";
    case D3DTS_WORLD: return "WORLD";
    case D3DTS_TEXTURE0: return "TEXTURE0";
    default: return "other";
    }
}

void FlushDraws() {
    if(tracing && pendingDraws) Log("T     .. %u draws, %u primitives", pendingDraws, pendingPrimitives);
    pendingDraws = pendingPrimitives = 0;
}

void TraceLine(void* const* stack, const char* format, ...) {
    FlushDraws();
    char text[1400];
    va_list args;
    va_start(args, format);
    vsnprintf(text, sizeof text, format, args);
    va_end(args);
    uintptr_t chain[6];
    const unsigned count = ScanCallers(stack, chain, 6);
    char chainText[80];
    FormatChain(chain, count, chainText, sizeof chainText);
    Log("T f%u %s [%s]", frameIndex + 1, text, chainText);
}

void MatrixText(const float* m, char* out, size_t size) {
    sprintf_s(out, size, "[%.4g %.4g %.4g %.4g | %.4g %.4g %.4g %.4g | %.4g %.4g %.4g %.4g | %.4g %.4g %.4g %.4g]",
              m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
}

unsigned ShaderHash(IUnknown* shader, bool vertex) {
    if(!shader) return 0;
    UINT size = 0;
    HRESULT hr = vertex ? static_cast<IDirect3DVertexShader9*>(shader)->GetFunction(nullptr, &size)
                        : static_cast<IDirect3DPixelShader9*>(shader)->GetFunction(nullptr, &size);
    if(FAILED(hr) || !size || size > (1u << 20)) return 0;
    static BYTE buffer[1 << 16];
    if(size > sizeof buffer) return 0xFFFFFFFF;
    hr = vertex ? static_cast<IDirect3DVertexShader9*>(shader)->GetFunction(buffer, &size)
                : static_cast<IDirect3DPixelShader9*>(shader)->GetFunction(buffer, &size);
    if(FAILED(hr)) return 0;
    unsigned hash = 2166136261u;
    for(UINT i = 0; i < size; ++i) hash = (hash ^ buffer[i]) * 16777619u;
    return hash;
}

void SurfaceText(IDirect3DSurface9* surface, char* out, size_t size) {
    D3DSURFACE_DESC desc{};
    if(!surface) { sprintf_s(out, size, "null"); return; }
    if(FAILED(surface->GetDesc(&desc))) { sprintf_s(out, size, "%p ?", static_cast<void*>(surface)); return; }
    sprintf_s(out, size, "%p %ux%u fmt %d ms %d usage %lx pool %d", static_cast<void*>(surface), desc.Width,
              desc.Height, desc.Format, desc.MultiSampleType, desc.Usage, desc.Pool);
}

void LogPresentParameters(const char* what, const D3DPRESENT_PARAMETERS* p) {
    if(!p) return;
    Log("%s: back buffer %ux%u fmt %d count %u ms %d/%lu swap %d window %p windowed %d depth %d fmt %d flags %lx refresh %u interval %x",
        what, p->BackBufferWidth, p->BackBufferHeight, p->BackBufferFormat, p->BackBufferCount, p->MultiSampleType,
        p->MultiSampleQuality, p->SwapEffect, static_cast<void*>(p->hDeviceWindow), p->Windowed,
        p->EnableAutoDepthStencil, p->AutoDepthStencilFormat, p->Flags, p->FullScreen_RefreshRateInHz,
        p->PresentationInterval);
}

// VR sessions need alpha in the back buffer: the HUD layer is captured from it (vr_screen.cpp psHud).
// rFactor asks for whichever format its start-up picked, R5G6B5 (23), X8R8G8B8 (22) or A8R8G8B8 (21),
// and without alpha every pixel reads as opaque: the HUD panel showed black (Phase 2 run 1, fmt 23).
// Returns whether it changed the format; original then holds the game's, for a retry if refused.
bool RequestAlphaBackBuffer(const char* what, D3DPRESENT_PARAMETERS* p, D3DFORMAT& original) {
    if((!GetConfig().vr && !GetConfig().appsEdge) || !p || p->BackBufferFormat == D3DFMT_A8R8G8B8) return false;
    original = p->BackBufferFormat;
    Log("%s: back buffer fmt %d -> %d (A8R8G8B8, alpha for the HUD)", what, original, D3DFMT_A8R8G8B8);
    p->BackBufferFormat = D3DFMT_A8R8G8B8;
    return true;
}

bool WriteBmp(const wchar_t* path, const D3DLOCKED_RECT& locked, UINT width, UINT height, D3DFORMAT format) {
    BITMAPFILEHEADER file{};
    BITMAPINFOHEADER info{};
    info.biSize = sizeof info;
    info.biWidth = static_cast<LONG>(width);
    info.biHeight = -static_cast<LONG>(height);
    info.biPlanes = 1;
    info.biBitCount = 32;
    info.biCompression = BI_RGB;
    const DWORD pixels = width * height * 4;
    file.bfType = 0x4D42;
    file.bfOffBits = sizeof file + sizeof info;
    file.bfSize = file.bfOffBits + pixels;
    HANDLE handle = CreateFileW(path, GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if(handle == INVALID_HANDLE_VALUE) return false;
    DWORD written = 0;
    bool ok = WriteFile(handle, &file, sizeof file, &written, nullptr) && WriteFile(handle, &info, sizeof info, &written, nullptr);
    std::vector<DWORD> rgb565;
    if(format == D3DFMT_R5G6B5) rgb565.resize(width);
    for(UINT y = 0; ok && y < height; ++y) {
        const void* row = static_cast<const BYTE*>(locked.pBits) + size_t(y) * locked.Pitch;
        if(!rgb565.empty()) {
            const auto* source = static_cast<const uint16_t*>(row);
            for(UINT x = 0; x < width; ++x) {
                const DWORD r = (source[x] >> 11) & 31, g = (source[x] >> 5) & 63, b = source[x] & 31;
                rgb565[x] = 0xff000000 | ((r * 255 / 31) << 16) | ((g * 255 / 63) << 8) | (b * 255 / 31);
            }
            row = rgb565.data();
        }
        ok = WriteFile(handle, row, width * 4, &written, nullptr) != FALSE;
    }
    CloseHandle(handle);
    return ok;
}

void SaveBackBuffer(IDirect3DDevice9* device, unsigned frameNumber, const wchar_t* name = nullptr) {
    IDirect3DSurface9* back = nullptr;
    if(FAILED(device->GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO, &back))) { Log("shot f%u: no back buffer", frameNumber); return; }
    D3DSURFACE_DESC desc{};
    back->GetDesc(&desc);
    IDirect3DSurface9* source = back;
    IDirect3DSurface9* resolved = nullptr;
    if(desc.MultiSampleType != D3DMULTISAMPLE_NONE &&
       SUCCEEDED(device->CreateRenderTarget(desc.Width, desc.Height, desc.Format, D3DMULTISAMPLE_NONE, 0, FALSE, &resolved, nullptr)) &&
       SUCCEEDED(device->StretchRect(back, nullptr, resolved, nullptr, D3DTEXF_NONE))) {
        source = resolved;
    }
    IDirect3DSurface9* copy = nullptr;
    bool ok = (desc.Format == D3DFMT_X8R8G8B8 || desc.Format == D3DFMT_A8R8G8B8 || desc.Format == D3DFMT_R5G6B5) &&
              SUCCEEDED(device->CreateOffscreenPlainSurface(desc.Width, desc.Height, desc.Format, D3DPOOL_SYSTEMMEM, &copy, nullptr)) &&
              SUCCEEDED(device->GetRenderTargetData(source, copy));
    D3DLOCKED_RECT locked{};
    wchar_t path[MAX_PATH]{};
    if(name) swprintf_s(path, L"%s\\%s", GetConfig().logDir, name);
    else swprintf_s(path, L"%s\\shot-f%05u.bmp", GetConfig().logDir, frameNumber);
    if(ok && SUCCEEDED(copy->LockRect(&locked, nullptr, D3DLOCK_READONLY))) {
        ok = WriteBmp(path, locked, desc.Width, desc.Height, desc.Format);
        copy->UnlockRect();
    } else {
        ok = false;
    }
    Log("shot f%u %ux%u fmt %d: %s %ls", frameNumber, desc.Width, desc.Height, desc.Format, ok ? "saved" : "FAILED", path);
    if(copy) copy->Release();
    if(resolved) resolved->Release();
    back->Release();
}

void ReportFrames(const char* reason) {
    const double frames = intervalCount ? double(intervalCount) : 1.0;
    const double tickMs = 1000.0 / double(frequency.QuadPart ? frequency.QuadPart : 1);
    Log("frames %u (%s): mean %.3f ms (%.1f fps), worst %.3f ms, in Present %.3f ms; per frame: %.0f draws %.0f prims %.1f scenes %.1f RT %.1f clears, SetTransform view %.1f proj %.1f world %.1f, VS const %.1f, clip planes %.1f",
        frameIndex, reason, intervalSum / frames, intervalSum > 0 ? 1000.0 * frames / intervalSum : 0.0, intervalWorst,
        presentSum / frames, total.draws / frames, total.primitives / frames, total.scenes / frames,
        total.renderTargets / frames, total.clears / frames, total.setTransform[1] / frames,
        total.setTransform[2] / frames, total.setTransform[0] / frames, total.vsConstants / frames,
        total.clipPlanes / frames);
    // Where the game thread's time goes: the 3D scene (both eyes in VR), and the D3D9 draw calls
    // (D3D9On12 turns each into D3D12 work on this thread: their cost is the graphics stack's).
    Log("frames %u (%s): per frame %.2f ms in Scene::Render, %.2f ms in draw calls (%.2f us per draw)", frameIndex, reason,
        double(total.sceneTicks) * tickMs / frames, double(total.drawTicks) * tickMs / frames,
        total.draws ? double(total.drawTicks) * tickMs * 1000.0 / total.draws : 0.0);
    intervalSum = intervalWorst = presentSum = 0;
    intervalCount = 0;
    total = {};
    LogFlush();
}

// ---- hooks ----
using CreateDeviceFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3D9*, UINT, D3DDEVTYPE, HWND, DWORD, D3DPRESENT_PARAMETERS*, IDirect3DDevice9**);
using ResetFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, D3DPRESENT_PARAMETERS*);
using PresentFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, const RECT*, const RECT*, HWND, const RGNDATA*);
using SceneFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*);
using ClearFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, DWORD, const D3DRECT*, DWORD, D3DCOLOR, float, DWORD);
using SetTransformFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, D3DTRANSFORMSTATETYPE, const D3DMATRIX*);
using SetViewportFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, const D3DVIEWPORT9*);
using SetRenderTargetFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, DWORD, IDirect3DSurface9*);
using SetDepthFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, IDirect3DSurface9*);
using SetVSFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, IDirect3DVertexShader9*);
using SetVSConstFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, UINT, const float*, UINT);
using SetPSFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, IDirect3DPixelShader9*);
using DrawFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, D3DPRIMITIVETYPE, UINT, UINT);
using DrawIndexedFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, D3DPRIMITIVETYPE, INT, UINT, UINT, UINT, UINT);
using DrawUPFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, D3DPRIMITIVETYPE, UINT, const void*, UINT);
using DrawIndexedUPFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, D3DPRIMITIVETYPE, UINT, UINT, UINT, const void*, D3DFORMAT, const void*, UINT);
using SetClipPlaneFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, DWORD, const float*);
using SetTextureFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, DWORD, IDirect3DBaseTexture9*);
using SetSamplerStateFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*, DWORD, D3DSAMPLERSTATETYPE, DWORD);

CreateDeviceFn realCreateDevice{};
ResetFn realReset{};
PresentFn realPresent{};
SceneFn realBeginScene{}, realEndScene{};
SceneFn realBeginStateBlock{};
HRESULT (STDMETHODCALLTYPE* realEndStateBlock)(IDirect3DDevice9*, IDirect3DStateBlock9**){};
ClearFn realClear{};
using StretchFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*,IDirect3DSurface9*,const RECT*,IDirect3DSurface9*,const RECT*,D3DTEXTUREFILTERTYPE);
using ReadFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*,IDirect3DSurface9*,IDirect3DSurface9*);
StretchFn realStretch{};
ReadFn realRead{};
bool insideScene{};
using UploadFn = HRESULT(STDMETHODCALLTYPE*)(IDirect3DDevice9*,IDirect3DBaseTexture9*,IDirect3DBaseTexture9*);
UploadFn realUpload{};

HRESULT STDMETHODCALLTYPE HookUpload(IDirect3DDevice9* d, IDirect3DBaseTexture9* src, IDirect3DBaseTexture9* dst) {
    const HRESULT hr = realUpload(d,src,dst);
    if(SUCCEEDED(hr)) emissive::Uploaded(src,dst);
    return hr;
}
SetTransformFn realSetTransform{};
SetViewportFn realSetViewport{};
SetRenderTargetFn realSetRenderTarget{};
SetDepthFn realSetDepth{};
SetVSFn realSetVS{};
SetVSConstFn realSetVSConst{};
SetPSFn realSetPS{};
DrawFn realDraw{};
DrawIndexedFn realDrawIndexed{};
DrawUPFn realDrawUP{};
DrawIndexedUPFn realDrawIndexedUP{};
SetClipPlaneFn realSetClipPlane{};
SetTextureFn realSetTexture{};
SetSamplerStateFn realSetSamplerState{};
bool on12Requested = false;

#define STACK static_cast<void* const*>(_AddressOfReturnAddress())

HRESULT STDMETHODCALLTYPE HookReset(IDirect3DDevice9* device, D3DPRESENT_PARAMETERS* p) {
    ApplyWindowedVideo(p);
    LogPresentParameters("Reset request", p);
    D3DFORMAT original = D3DFMT_UNKNOWN;
    const bool alpha = RequestAlphaBackBuffer("Reset", p, original);
    if(GetConfig().videoSamples) {
        IDirect3D9* api{};
        D3DDEVICE_CREATION_PARAMETERS creation{};
        if(SUCCEEDED(device->GetCreationParameters(&creation)) && SUCCEEDED(device->GetDirect3D(&api))) {
            ApplyVideoSamples(api, creation.AdapterOrdinal, creation.DeviceType, p);
            api->Release();
        }
    }
    lighting::OnReset();
    depth_effects::OnReset();
    vr::OnReset();
    filters::OnReset();
    neural::OnReset();
    apps::OnReset();
    stereo::OnReset();
    ResetWindowPresent();
    HRESULT hr = realReset(device, p);
    if(FAILED(hr) && alpha) {
        Log("Reset with A8R8G8B8 -> %08lx; again with the game's fmt %d (the VR HUD will be opaque)", hr, original);
        p->BackBufferFormat = original;
        hr = realReset(device, p);
    }
    InterlockedIncrement(&GetCounters().resets);
    Log("Reset -> %08lx", hr);
    return hr;
}

HRESULT STDMETHODCALLTYPE HookPresent(IDirect3DDevice9* device, const RECT* a, const RECT* b, HWND w, const RGNDATA* r) {
    const Config& config = GetConfig();
    const unsigned number = frameIndex + 1;
    observedDevice = device;
    if(config.showroomPreview && ShowroomPreviewReady()) SaveBackBuffer(device, number, L"showroom-preview.bmp");
    LARGE_INTEGER now{};
    QueryPerformanceCounter(&now);
    if(!firstPresent.QuadPart) firstPresent = now;
    const double seconds = double(now.QuadPart - firstPresent.QuadPart) / double(frequency.QuadPart);
    FlushDraws();
    rumble::OnFrame();
    if(config.appsEdge) apps::BeforePresent(device);
    chase::UpdateCursor();
    vr::OnPresent(device);
    if(config.appsEdge) apps::Draw(device);
    // Capture the same back buffer the player gets, after drawing the desktop mirror.
    for(unsigned i = 0; i < config.shotCount; ++i)
        if(config.shotFrames[i] == number) SaveBackBuffer(device, number);
    for(unsigned i = 0; i < config.shotSecondCount; ++i)
        if(!(shotSecondsDone & (1u << i)) && seconds >= config.shotSeconds[i]) {
            shotSecondsDone |= 1u << i;
            Log("timed shot %us at frame %u", config.shotSeconds[i], number);
            SaveBackBuffer(device, number);
            stereo::OnTimedShot(device, number);
        }
    LARGE_INTEGER before{}, after{};
    QueryPerformanceCounter(&before);
    const bool presented = !a && !b && !w && !r && ManagedWindowedVideo() && (!config.vr || config.mirror) &&
        !config.showroomPreview && GetCounters().on12Active && PresentWindow(device);
    const HRESULT hr = presented ? D3D_OK : realPresent(device, a, b, w, r);
    QueryPerformanceCounter(&after);
    InterlockedIncrement(&GetCounters().presents);
    StallWatchPresent();
    if(lastPresent.QuadPart) {
        const double interval = 1000.0 * double(after.QuadPart - lastPresent.QuadPart) / double(frequency.QuadPart);
        intervalSum += interval;
        intervalWorst = (std::max)(intervalWorst, interval);
        static unsigned longFrames; // when the game stalled (the periodic report gives only the worst)
        if(interval > 250.0 && longFrames < 100) {
            ++longFrames;
            Log("long frame f%u: %.0f ms since the last present", number, interval);
        }
        presentSum += 1000.0 * double(after.QuadPart - before.QuadPart) / double(frequency.QuadPart);
        ++intervalCount;
    }
    lastPresent = after;
    if(tracing) Log("T f%u Present -> %08lx ==== end of traced frame", number, hr);
    total.draws += frame.draws; total.primitives += frame.primitives; total.scenes += frame.scenes;
    total.renderTargets += frame.renderTargets; total.clears += frame.clears; total.vsConstants += frame.vsConstants;
    total.clipPlanes += frame.clipPlanes; total.drawTicks += frame.drawTicks; total.sceneTicks += frame.sceneTicks;
    for(int i = 0; i < 4; ++i) total.setTransform[i] += frame.setTransform[i];
    frame = {};
    frameIndex = number;
    tracing = config.traceFrame && frameIndex + 1 >= config.traceFrame && frameIndex + 1 < config.traceFrame + config.traceFrames;
    if(config.traceSecond && !timedTraceDone && seconds >= config.traceSecond) {
        timedTraceDone = true;
        timedTraceLeft = config.traceFrames;
    }
    if(timedTraceLeft) { tracing = true; --timedTraceLeft; }
    if(tracing) Log("T ==== begin trace of frame %u ====", frameIndex + 1);
    if(config.autoDrive) AutoDriveTick(seconds);
    if(config.crashTest) CrashTestTick(seconds);
    if(config.startMode) GameStartTick();
    if(config.raceWatch) MirrorWatchTick(number);
    if(frameIndex == 600 || frameIndex == 3000 || frameIndex % 6000 == 0) {
        if(frameIndex == 600) LogSystemReport();
        ReportFrames("periodic");
        ReportD3DX("periodic");
        ReportResources("periodic");
    }
    return hr;
}

HRESULT STDMETHODCALLTYPE HookBeginScene(IDirect3DDevice9* device) {
    ++frame.scenes;
    if(tracing) TraceLine(STACK, "BeginScene");
    const HRESULT hr = realBeginScene(device);
    if(SUCCEEDED(hr)) insideScene = true;
    return hr;
}

HRESULT STDMETHODCALLTYPE HookEndScene(IDirect3DDevice9* device) {
    if(tracing) TraceLine(STACK, "EndScene");
    const HRESULT hr = realEndScene(device);
    if(SUCCEEDED(hr)) insideScene = false;
    return hr;
}

HRESULT STDMETHODCALLTYPE HookStretch(IDirect3DDevice9* device, IDirect3DSurface9* source, const RECT* from,
                                      IDirect3DSurface9* dest, const RECT* to, D3DTEXTUREFILTERTYPE filter) {
    if(device == hdr::pending) source = hdr::Read(device,source,insideScene);
    return realStretch(device,source,from,dest,to,filter);
}

HRESULT STDMETHODCALLTYPE HookRead(IDirect3DDevice9* device, IDirect3DSurface9* source, IDirect3DSurface9* dest) {
    if(device == hdr::pending) source = hdr::Read(device,source,insideScene);
    return realRead(device,source,dest);
}

HRESULT STDMETHODCALLTYPE HookClear(IDirect3DDevice9* device, DWORD count, const D3DRECT* rects, DWORD flags, D3DCOLOR color, float z, DWORD stencil) {
    ++frame.clears;
    D3DRECT scratch[8];
    rects = stereo::FilterClearRects(count, rects, scratch, flags, z);
    if(!rects) count = 0;
    if(tracing)
        TraceLine(STACK, "Clear rects %lu (%ld,%ld)-(%ld,%ld) flags %lx color %08lx z %g stencil %lu", count, count ? rects[0].x1 : 0,
                  count ? rects[0].y1 : 0, count ? rects[0].x2 : 0, count ? rects[0].y2 : 0, flags, color, z, stencil);
    if((flags & D3DCLEAR_TARGET) && color && hdr::Bound(device)) color = hdr::LinearColour(color);
    const HRESULT hr = realClear(device, count, rects, flags, color, z, stencil);
    if(SUCCEEDED(hr) && device == lighting::activeDevice) {
        lighting::Cleared(device, count, flags, color);
        if((flags & D3DCLEAR_ZBUFFER) && z == 1 && GetConfig().sceneHdr && count <= 1)
            hdr::Cleared(device,flags & D3DCLEAR_TARGET ? color : 0,count ? rects : nullptr);
    }
    return hr;
}

HRESULT STDMETHODCALLTYPE HookSetTransform(IDirect3DDevice9* device, D3DTRANSFORMSTATETYPE type, const D3DMATRIX* m) {
    if(type == D3DTS_WORLD) ++frame.setTransform[0];
    else if(type == D3DTS_VIEW) ++frame.setTransform[1];
    else if(type == D3DTS_PROJECTION) ++frame.setTransform[2];
    else ++frame.setTransform[3];
    if(tracing && m && type != D3DTS_WORLD) {
        char text[400];
        MatrixText(&m->_11, text, sizeof text);
        TraceLine(STACK, "SetTransform %s(%d) %s", TransformName(type), type, text);
    } else if(tracing && m) { // world: where the object is, and its scale
        TraceLine(STACK, "SetTransform WORLD pos (%.2f %.2f %.2f) scale %.3f %.3f %.3f", m->_41, m->_42, m->_43,
                  std::sqrt(m->_11 * m->_11 + m->_12 * m->_12 + m->_13 * m->_13), std::sqrt(m->_21 * m->_21 + m->_22 * m->_22 + m->_23 * m->_23),
                  std::sqrt(m->_31 * m->_31 + m->_32 * m->_32 + m->_33 * m->_33));
    }
    return realSetTransform(device, type, m);
}

HRESULT STDMETHODCALLTYPE HookSetViewport(IDirect3DDevice9* device, const D3DVIEWPORT9* v) {
    D3DVIEWPORT9 scratch;
    v = stereo::FilterViewport(v, scratch);
    if(tracing && v) TraceLine(STACK, "SetViewport %lu,%lu %lux%lu z %g..%g", v->X, v->Y, v->Width, v->Height, v->MinZ, v->MaxZ);
    return realSetViewport(device, v);
}

HRESULT STDMETHODCALLTYPE HookSetRenderTarget(IDirect3DDevice9* device, DWORD index, IDirect3DSurface9* surface) {
    ++frame.renderTargets;
    surface = stereo::FilterRenderTarget(index, surface);
    if(!index && device==hdr::pending) surface = hdr::Route(surface);
    if(tracing) {
        char text[160];
        SurfaceText(surface, text, sizeof text);
        TraceLine(STACK, "SetRenderTarget %lu %s", index, text);
    }
    const HRESULT hr = realSetRenderTarget(device, index, surface);
    if(!index && device == lighting::activeDevice && SUCCEEDED(hr)) lighting::Target(surface);
    return hr;
}

HRESULT STDMETHODCALLTYPE HookSetDepth(IDirect3DDevice9* device, IDirect3DSurface9* surface) {
    surface = stereo::FilterDepth(surface);
    if(tracing) {
        char text[160];
        SurfaceText(surface, text, sizeof text);
        TraceLine(STACK, "SetDepthStencilSurface %s", text);
    }
    return realSetDepth(device, surface);
}

HRESULT STDMETHODCALLTYPE HookSetVS(IDirect3DDevice9* device, IDirect3DVertexShader9* shader) {
    if(tracing) TraceLine(STACK, "SetVertexShader %p hash %08x", static_cast<void*>(shader), ShaderHash(shader, true));
    return realSetVS(device, shader);
}

HRESULT STDMETHODCALLTYPE HookSetPS(IDirect3DDevice9* device, IDirect3DPixelShader9* shader) {
    if(tracing) TraceLine(STACK, "SetPixelShader %p hash %08x", static_cast<void*>(shader), ShaderHash(shader, false));
    return realSetPS(device, shader);
}

HRESULT STDMETHODCALLTYPE HookSetVSConst(IDirect3DDevice9* device, UINT start, const float* data, UINT count) {
    ++frame.vsConstants;
    if(tracing && data) {
        char text[400] = "";
        if(count >= 4) MatrixText(data, text, sizeof text);
        else sprintf_s(text, "(%g %g %g %g)", data[0], data[1], data[2], data[3]);
        TraceLine(STACK, "SetVertexShaderConstantF c%u x%u %s", start, count, text);
    }
    return realSetVSConst(device, start, data, count);
}

HRESULT STDMETHODCALLTYPE HookSetClipPlane(IDirect3DDevice9* device, DWORD index, const float* plane) {
    ++frame.clipPlanes;
    if(tracing && plane) TraceLine(STACK, "SetClipPlane %lu (%g %g %g %g)", index, plane[0], plane[1], plane[2], plane[3]);
    return realSetClipPlane(device, index, plane);
}

// Traced frames name each texture by its size, format and level count (which texture a draw samples).
HRESULT STDMETHODCALLTYPE HookSetTexture(IDirect3DDevice9* device, DWORD stage, IDirect3DBaseTexture9* texture) {
    if(tracing) {
        char text[96] = "none";
        if(texture) {
            const D3DRESOURCETYPE type = texture->GetType();
            D3DSURFACE_DESC desc{};
            bool described = false;
            if(type == D3DRTYPE_TEXTURE) described = SUCCEEDED(static_cast<IDirect3DTexture9*>(texture)->GetLevelDesc(0, &desc));
            else if(type == D3DRTYPE_CUBETEXTURE) described = SUCCEEDED(static_cast<IDirect3DCubeTexture9*>(texture)->GetLevelDesc(0, &desc));
            if(described)
                sprintf_s(text, "%s %ux%u fmt %d levels %lu pool %d", type == D3DRTYPE_CUBETEXTURE ? "cube" : "2D", desc.Width, desc.Height,
                          desc.Format, texture->GetLevelCount(), desc.Pool);
            else
                sprintf_s(text, "type %d", type);
        }
        TraceLine(STACK, "SetTexture %lu %p %s", stage, static_cast<void*>(texture), text);
    }
    return realSetTexture(device, stage, texture);
}

// Some car materials (Clio Cup 2024) request a mip bias of 100. D3D9 accepts
// the float packed into a DWORD, but D3D9On12 forwards it to CreateSampler
// where an out-of-range value removes the entire D3D12 device.
HRESULT STDMETHODCALLTYPE HookSetSamplerState(IDirect3DDevice9* device, DWORD sampler, D3DSAMPLERSTATETYPE type, DWORD value) {
    if(type == D3DSAMP_MIPMAPLODBIAS) {
        const float bias = std::bit_cast<float>(value);
        const float safe = std::isnan(bias) ? 0.f : std::clamp(bias, D3D12_MIP_LOD_BIAS_MIN, D3D12_MIP_LOD_BIAS_MAX);
        if(safe != bias) {
            static std::once_flag once;
            std::call_once(once, [=] { Log("D3D9On12: clamped sampler %lu mip LOD bias %g to %g", sampler, bias, safe); });
            value = std::bit_cast<DWORD>(safe);
        }
    }
    return realSetSamplerState(device, sampler, type, value);
}

HRESULT STDMETHODCALLTYPE HookDraw(IDirect3DDevice9* device, D3DPRIMITIVETYPE type, UINT start, UINT count) {
    ++frame.draws; frame.primitives += count; ++pendingDraws; pendingPrimitives += count;
    const DrawTimer timer;
    return lighting::Submit(device, true, [&] { return realDraw(device, type, start, count); });
}

HRESULT STDMETHODCALLTYPE HookDrawIndexed(IDirect3DDevice9* device, D3DPRIMITIVETYPE type, INT base, UINT minIndex, UINT vertices, UINT startIndex, UINT count) {
    ++frame.draws; frame.primitives += count; ++pendingDraws; pendingPrimitives += count;
    const DrawTimer timer;
    return lighting::Submit(device, true, [&] { return realDrawIndexed(device, type, base, minIndex, vertices, startIndex, count); });
}

HRESULT STDMETHODCALLTYPE HookDrawUP(IDirect3DDevice9* device, D3DPRIMITIVETYPE type, UINT count, const void* data, UINT stride) {
    ++frame.draws; frame.primitives += count;
    if(tracing) TraceLine(STACK, "DrawPrimitiveUP type %d prims %u stride %u", type, count, stride);
    const DrawTimer timer;
    return lighting::Submit(device, false, [&] { return realDrawUP(device, type, count, data, stride); });
}

HRESULT STDMETHODCALLTYPE HookDrawIndexedUP(IDirect3DDevice9* device, D3DPRIMITIVETYPE type, UINT minIndex, UINT vertices, UINT count, const void* indices, D3DFORMAT format, const void* data, UINT stride) {
    ++frame.draws; frame.primitives += count;
    if(tracing) TraceLine(STACK, "DrawIndexedPrimitiveUP type %d prims %u stride %u", type, count, stride);
    const DrawTimer timer;
    return lighting::Submit(device, false, [&] {
        return realDrawIndexedUP(device, type, minIndex, vertices, count, indices, format, data, stride);
    });
}

HRESULT STDMETHODCALLTYPE HookBeginStateBlock(IDirect3DDevice9* device) {
    const HRESULT result = realBeginStateBlock(device);
    if(SUCCEEDED(result)) lighting::Recording(device, true);
    return result;
}

HRESULT STDMETHODCALLTYPE HookEndStateBlock(IDirect3DDevice9* device, IDirect3DStateBlock9** block) {
    const HRESULT result = realEndStateBlock(device, block);
    if(SUCCEEDED(result)) lighting::Recording(device, false);
    return result;
}

void HookDevice(IDirect3DDevice9* device) {
    static bool done = false;
    if(done) return;
    done = true;
    QueryPerformanceFrequency(&frequency);
    struct Entry { unsigned slot; void* detour; void** original; const char* name; };
    const Entry entries[] = {
        {rf1vr_slot_dev_Reset, reinterpret_cast<void*>(&HookReset), reinterpret_cast<void**>(&realReset), "Reset"},
        {rf1vr_slot_dev_Present, reinterpret_cast<void*>(&HookPresent), reinterpret_cast<void**>(&realPresent), "Present"},
        {rf1vr_slot_dev_BeginScene, reinterpret_cast<void*>(&HookBeginScene), reinterpret_cast<void**>(&realBeginScene), "BeginScene"},
        {rf1vr_slot_dev_EndScene, reinterpret_cast<void*>(&HookEndScene), reinterpret_cast<void**>(&realEndScene), "EndScene"},
        {rf1vr_slot_dev_Clear, reinterpret_cast<void*>(&HookClear), reinterpret_cast<void**>(&realClear), "Clear"},
        {rf1vr_slot_dev_SetTransform, reinterpret_cast<void*>(&HookSetTransform), reinterpret_cast<void**>(&realSetTransform), "SetTransform"},
        {rf1vr_slot_dev_SetViewport, reinterpret_cast<void*>(&HookSetViewport), reinterpret_cast<void**>(&realSetViewport), "SetViewport"},
        {rf1vr_slot_dev_SetRenderTarget, reinterpret_cast<void*>(&HookSetRenderTarget), reinterpret_cast<void**>(&realSetRenderTarget), "SetRenderTarget"},
        {rf1vr_slot_dev_SetDepthStencilSurface, reinterpret_cast<void*>(&HookSetDepth), reinterpret_cast<void**>(&realSetDepth), "SetDepthStencilSurface"},
        {rf1vr_slot_dev_SetVertexShader, reinterpret_cast<void*>(&HookSetVS), reinterpret_cast<void**>(&realSetVS), "SetVertexShader"},
        {rf1vr_slot_dev_SetVertexShaderConstantF, reinterpret_cast<void*>(&HookSetVSConst), reinterpret_cast<void**>(&realSetVSConst), "SetVertexShaderConstantF"},
        {rf1vr_slot_dev_SetPixelShader, reinterpret_cast<void*>(&HookSetPS), reinterpret_cast<void**>(&realSetPS), "SetPixelShader"},
        {rf1vr_slot_dev_SetClipPlane, reinterpret_cast<void*>(&HookSetClipPlane), reinterpret_cast<void**>(&realSetClipPlane), "SetClipPlane"},
        {rf1vr_slot_dev_SetTexture, reinterpret_cast<void*>(&HookSetTexture), reinterpret_cast<void**>(&realSetTexture), "SetTexture"},
        {rf1vr_slot_dev_DrawPrimitive, reinterpret_cast<void*>(&HookDraw), reinterpret_cast<void**>(&realDraw), "DrawPrimitive"},
        {rf1vr_slot_dev_DrawIndexedPrimitive, reinterpret_cast<void*>(&HookDrawIndexed), reinterpret_cast<void**>(&realDrawIndexed), "DrawIndexedPrimitive"},
        {rf1vr_slot_dev_DrawPrimitiveUP, reinterpret_cast<void*>(&HookDrawUP), reinterpret_cast<void**>(&realDrawUP), "DrawPrimitiveUP"},
        {rf1vr_slot_dev_DrawIndexedPrimitiveUP, reinterpret_cast<void*>(&HookDrawIndexedUP), reinterpret_cast<void**>(&realDrawIndexedUP), "DrawIndexedPrimitiveUP"},
    };
    unsigned hooked = 0;
    for(const Entry& e : entries) hooked += Hook(Slot<void*>(device, e.slot), e.detour, e.original, e.name);
    if(GetCounters().on12Active)
        Hook(Slot<void*>(device, rf1vr_slot_dev_SetSamplerState), reinterpret_cast<void*>(&HookSetSamplerState),
             reinterpret_cast<void**>(&realSetSamplerState), "SetSamplerState");
    bool lightingReady = false;
    if(lighting::Requested()) {
        const bool begin = Hook(Slot<void*>(device, rf1vr_slot_dev_BeginStateBlock), reinterpret_cast<void*>(&HookBeginStateBlock),
                                reinterpret_cast<void**>(&realBeginStateBlock), "BeginStateBlock");
        const bool end = Hook(Slot<void*>(device, rf1vr_slot_dev_EndStateBlock), reinterpret_cast<void*>(&HookEndStateBlock),
                              reinterpret_cast<void**>(&realEndStateBlock), "EndStateBlock");
        lightingReady = begin && end && hooked == std::size(entries);
        if(GetConfig().sceneHdr) {
            if((GetConfig().emissive || GetConfig().appsEdge) &&
               !Hook(Slot<void*>(device,rf1vr_slot_dev_UpdateTexture),reinterpret_cast<void*>(&HookUpload),
                     reinterpret_cast<void**>(&realUpload),"UpdateTexture"))
                Log("materials: texture uploads unavailable, emissive lighting disabled");
            const bool stretch = Hook(Slot<void*>(device,rf1vr_slot_dev_StretchRect),reinterpret_cast<void*>(&HookStretch),
                                      reinterpret_cast<void**>(&realStretch),"StretchRect");
            const bool read = Hook(Slot<void*>(device,rf1vr_slot_dev_GetRenderTargetData),reinterpret_cast<void*>(&HookRead),
                                   reinterpret_cast<void**>(&realRead),"GetRenderTargetData");
            lightingReady = lightingReady && stretch && read;
        }
    }
    const bool applied = ApplyHooks();
    if(lighting::Requested()) lighting::HooksReady(lightingReady && applied);
    Log("device hooks: %u of %zu installed (Present slot %u)", hooked, std::size(entries), rf1vr_slot_dev_Present);
}

HRESULT STDMETHODCALLTYPE HookCreateDevice(IDirect3D9* d3d, UINT adapter, D3DDEVTYPE type, HWND focus, DWORD behavior,
                                           D3DPRESENT_PARAMETERS* p, IDirect3DDevice9** out) {
    WidenAffinity();
    D3DADAPTER_IDENTIFIER9 id{};
    d3d->GetAdapterIdentifier(adapter, 0, &id);
    RECT rect{};
    if(focus) GetWindowRect(focus, &rect);
    Log("CreateDevice adapter %u '%s' driver %s %u.%u.%u.%u type %d focus %p (%ld,%ld)-(%ld,%ld) style %08lx behavior %08lx",
        adapter, id.Description, id.Driver, unsigned(HIWORD(id.DriverVersion.HighPart)), unsigned(LOWORD(id.DriverVersion.HighPart)),
        unsigned(HIWORD(id.DriverVersion.LowPart)), unsigned(LOWORD(id.DriverVersion.LowPart)), type, static_cast<void*>(focus), rect.left, rect.top, rect.right, rect.bottom,
        focus ? static_cast<unsigned long>(GetWindowLongW(focus, GWL_STYLE)) : 0ul, behavior);
    ApplyWindowedVideo(p);
    LogPresentParameters("CreateDevice request", p);
    D3DFORMAT original = D3DFMT_UNKNOWN;
    const bool alpha = RequestAlphaBackBuffer("CreateDevice", p, original);
    ApplyVideoSamples(d3d, adapter, type, p);
    HRESULT hr = realCreateDevice(d3d, adapter, type, focus, behavior, p, out);
    if(FAILED(hr) && alpha) {
        Log("CreateDevice with A8R8G8B8 -> %08lx; again with the game's fmt %d (the VR HUD will be opaque)", hr, original);
        p->BackBufferFormat = original;
        hr = realCreateDevice(d3d, adapter, type, focus, behavior, p, out);
    }
    if(FAILED(hr) && p && ManagedWindowedVideo() &&
       (p->BackBufferFormat != D3DFMT_UNKNOWN || p->MultiSampleType != D3DMULTISAMPLE_NONE)) {
        Log("video: CreateDevice %08lx; retrying with the desktop format and no anti-aliasing", hr);
        p->BackBufferFormat = D3DFMT_UNKNOWN;
        p->MultiSampleType = D3DMULTISAMPLE_NONE;
        p->MultiSampleQuality = 0;
        hr = realCreateDevice(d3d, adapter, type, focus, behavior, p, out);
    }
    InterlockedIncrement(&GetCounters().deviceCreates);
    Log("CreateDevice -> %08lx device %p", hr, out ? static_cast<void*>(*out) : nullptr);
    if(SUCCEEDED(hr)) WatchGameWindow(focus ? focus : (p ? p->hDeviceWindow : nullptr));
    if(SUCCEEDED(hr) && out && *out) {
        IUnknown* on12 = nullptr;
        if(SUCCEEDED((*out)->QueryInterface(IID_IDirect3DDevice9On12, reinterpret_cast<void**>(&on12)))) {
            InterlockedExchange(&GetCounters().on12Active, 1);
            Log("device is D3D9On12 (IDirect3DDevice9On12 available)");
            on12->Release();
        } else if(on12Requested) {
            Log("device is NOT D3D9On12 although it was requested");
        }
        if(lighting::Requested()) lighting::OnReset();
        HookDevice(*out);
        WatchDeviceResources(*out);
    }
    LogFlush();
    return hr;
}

} // namespace

bool FrameTracing() noexcept { return tracing; }
void AddSceneTicks(LONGLONG ticks) noexcept { frame.sceneTicks += ticks; }
IDirect3DDevice9* ObservedDevice() noexcept { return observedDevice; }

IDirect3D9* ObserveDirect3D(IDirect3D9* d3d, bool on12) noexcept {
    InterlockedIncrement(&GetCounters().direct3dCreates);
    if(on12) on12Requested = true;
    if(!d3d) return d3d;
    static bool hooked = false;
    if(!hooked) {
        hooked = true;
        Hook(Slot<void*>(d3d, rf1vr_slot_d3d9_CreateDevice), reinterpret_cast<void*>(&HookCreateDevice),
             reinterpret_cast<void**>(&realCreateDevice), "IDirect3D9::CreateDevice");
        ApplyHooks();
        WatchDirect3D(d3d);
    }
    return d3d;
}

} // namespace rf1vr
