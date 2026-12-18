#include "vr_screen.h"
#include "depth_probe.h"
#include "depth_effects.h"
#include "scene_hdr.h"
#include "stereo.h"
#include "desktop_mirror.h"
#include "filters.h"
#include "seat_panel.h"
#include "apps.h"
#include "live_bindings.h"
#include <d3d12.h>
#include <d3d12sdklayers.h>
#include <d3d11_4.h>
#include <d3d11sdklayers.h>
#include <dxgi1_6.h>
#include <d3d9on12.h>
#include <d3dcompiler.h>
#include <wrl/client.h>
#define XR_USE_PLATFORM_WIN32
#define XR_USE_GRAPHICS_API_D3D11
#include <openxr/openxr.h>
#include <openxr/openxr_platform.h>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <iterator>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace rf1vr::vr {
namespace {

constexpr float kScreenDistance = 2.2f;   // metres in front of the LOCAL origin
constexpr float kScreenWidth = 2.8f;      // metres
// Cockpit HUD quad: GetConfig().hudDistance ahead of the recentred eyepoint, hudDrop below it,
// hudWidth wide (metres; RF1VR_HUD_CM, default 120, 5, 120).
constexpr UINT kMaxDimension = 4096;
// The in-game seat panel (seat_panel.cpp): a quad 1 m ahead of where you look when it opens, level.
constexpr UINT kPanelWidth = 768, kPanelHeight = 1024;
constexpr float kPanelDistance = 1.0f;

// One image the headset shows. The D3D9 texture lives on the game device (a stage the back
// buffer is stretched into, or an eye target the game draws into); its D3D12 resource is copied
// into shared12, which the D3D11 device sees as shared11 and blits into the OpenXR swapchain.
struct Plane {
    const char* name{};
    UINT width{}, height{};
    ComPtr<IDirect3DTexture9> texture;
    ComPtr<IDirect3DSurface9> surface;
    ComPtr<IDirect3DSurface9> depth;   // eyes only
    ComPtr<ID3D12Resource> shared12;
    ComPtr<ID3D11Texture2D> shared11;
    ComPtr<ID3D11ShaderResourceView> view;
    XrSwapchain swapchain{XR_NULL_HANDLE};
    std::vector<XrSwapchainImageD3D11KHR> images;
    std::vector<ComPtr<ID3D11RenderTargetView>> targets; // one per swapchain image
    bool decodeSrgb{};                 // swapchain textures are fixed sRGB: the shader decodes, the view re-encodes
    bool hud{};                        // keep (recovered) alpha, premultiplied, instead of forcing it to 1
};

struct State {
    bool prepared{}, failed{}, running{}, exiting{};
    XrInstance instance{XR_NULL_HANDLE};
    XrSystemId system{XR_NULL_SYSTEM_ID};
    XrSession session{XR_NULL_HANDLE};
    XrSpace space{XR_NULL_HANDLE};
    XrSpace view{XR_NULL_HANDLE};
    XrPosef screenPose{{0, 0, 0, 1}, {0, 0, -kScreenDistance}};
    bool screenPlaced{};
    UINT eyeWidth{}, eyeHeight{};      // recommended per-eye image size
    ComPtr<ID3D11VertexShader> blitVs;
    ComPtr<ID3D11PixelShader> blitPs, blitPsSrgb, hudPs, hudPsSrgb;
    DXGI_FORMAT format{DXGI_FORMAT_UNKNOWN};
    ComPtr<IDXGIAdapter1> adapter;
    ComPtr<ID3D12Device> d3d12;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> list;
    ComPtr<ID3D12Fence> fence12;
    UINT64 fenceValue{};
    HANDLE fenceEvent{};
    ComPtr<ID3D11Device5> d3d11;
    ComPtr<ID3D11DeviceContext4> context;
    ComPtr<ID3D11Fence> fence11;
    ComPtr<IDirect3DDevice9On12> on12;
    Plane screen{"screen"};
    Plane eyes[2]{{"left eye"}, {"right eye"}};
    Plane hud{"hud"};
    ComPtr<IDirect3DStateBlock9> mirrorState;
    bool mirrorDrawn{}, mirrorFailure{};
    // The frame begun at the last Present, which the game is rendering now.
    bool frameBegun{}, shouldRender{}, viewsValid{}, headValid{}, stereoFrame{};
    XrTime displayTime{};
    XrView views[2]{{XR_TYPE_VIEW}, {XR_TYPE_VIEW}};
    XrPosef head{{0, 0, 0, 1}, {0, 0, 0}};
    XrPosef reference{{0, 0, 0, 1}, {0, 0, 0}}; // recentred head pose (yaw only) in LOCAL
    unsigned frames{}, lastStereo{}, copied{}, stereoFrames{}, hudFrames{};
    bool recenterHeld{}, recenterRequested{};
    // The mouse pointer on the screen plane: the game draws its menus' pointer as the Windows
    // cursor, which is never in the back buffer, so its image is drawn over the copied screen.
    ComPtr<ID3D11VertexShader> cursorVs;
    ComPtr<ID3D11PixelShader> cursorPs, cursorPsSrgb;
    ComPtr<ID3D11SamplerState> cursorSampler;
    ComPtr<ID3D11BlendState> cursorBlend;
    ComPtr<ID3D11ShaderResourceView> cursorView; // premultiplied BGRA
    HCURSOR cursorHandle{};
    bool cursorFailed{};                         // this handle could not be converted
    int cursorWidth{}, cursorHeight{}, cursorHotX{}, cursorHotY{};
    bool cursorShown{};                          // this frame, on the screen plane
    float cursorX{}, cursorY{}, cursorScale{1};  // top left and scale, in screen-plane pixels
    unsigned cursorFrames{};
    // The seat panel's swapchain (its picture is painted on the CPU and uploaded when it changes).
    XrSwapchain panelChain{XR_NULL_HANDLE};
    std::vector<XrSwapchainImageD3D11KHR> panelImages;
    unsigned panelVersion{}, panelFrames{};
    bool panelReady{}, panelFailed{}, panelAnchored{};
    XrPosef panelAnchor{{0, 0, 0, 1}, {0, 0, 0}};
    // Per-stage time over the current 600-frame window (QPC ticks): outside our hook (the game),
    // copy + xrEndFrame, xrWaitFrame + xrBeginFrame + locate; and the parts of the last two (Stage).
    LONGLONG lastExit{}, outside{}, ending{}, waiting{};
    LONGLONG stage[10]{};
};
// Never destroyed: at process exit d3d12/d3d11 and the runtime may already be gone, so releasing
// these objects from a static destructor would crash. The OS reclaims everything.
State& s = *new State;

// The parts of a VR frame that the periodic report splits out (where the game thread waits, and for what).
enum Stage { HudStage, GpuWait, Unwrap, Submit, ImageWait, Blits, Mirror, EndFrameCall, WaitFrameCall, StageCount };
static_assert(StageCount <= sizeof(State::stage) / sizeof(LONGLONG));
LONGLONG Ticks() {
    LARGE_INTEGER now{};
    QueryPerformanceCounter(&now);
    return now.QuadPart;
}
// Adds the time since `since` to the stage; returns now, the next stage's start.
LONGLONG Lap(Stage stage, LONGLONG since) {
    const LONGLONG now = Ticks();
    s.stage[stage] += now - since;
    return now;
}
struct StageTimer {
    Stage stage;
    LONGLONG start = Ticks();
    explicit StageTimer(Stage which) : stage(which) {}
    ~StageTimer() { Lap(stage, start); }
};

bool Check(XrResult result, const char* what) {
    if(XR_SUCCEEDED(result)) return true;
    char name[XR_MAX_RESULT_STRING_SIZE]{};
    if(s.instance) xrResultToString(s.instance, result, name);
    Log("XR %s failed: %d %s", what, result, name);
    return false;
}

bool CheckHr(HRESULT hr, const char* what) {
    if(SUCCEEDED(hr)) return true;
    Log("VR: %s failed: %08lx", what, hr);
    return false;
}

void Fail(const char* why) {
    if(!s.failed) Log("VR disabled: %s", why);
    s.failed = true;
}

// ---- pose math (OpenXR: right-handed, -Z forward; game camera: left-handed, +Z forward) ----
XrQuaternionf Conjugate(XrQuaternionf q) { return {-q.x, -q.y, -q.z, q.w}; }
XrQuaternionf Multiply(XrQuaternionf a, XrQuaternionf b) {
    return {a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y, a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
            a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w, a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z};
}
XrVector3f Rotate(XrQuaternionf q, XrVector3f v) {
    const XrVector3f t{2 * (q.y * v.z - q.z * v.y), 2 * (q.z * v.x - q.x * v.z), 2 * (q.x * v.y - q.y * v.x)};
    return {v.x + q.w * t.x + (q.y * t.z - q.z * t.y), v.y + q.w * t.y + (q.z * t.x - q.x * t.z),
            v.z + q.w * t.z + (q.x * t.y - q.y * t.x)};
}
float Yaw(XrQuaternionf q) {
    // Head forward is -Z rotated by q; its heading around +Y.
    const float fx = -(2 * (q.x * q.z + q.w * q.y)), fz = -(1 - 2 * (q.x * q.x + q.y * q.y));
    return std::atan2(-fx, -fz);
}

// viewAdjust for an eye pose given relative to the reference (OpenXR axes). Mirroring Z maps a
// pose to the game's axes: p -> (x, y, -z), q -> (-x, -y, z, w). With the eye's rotation R
// (column vectors) and position p in camera space, the eye's world matrix is L * W_camera with
// L = [R^T 0; p 1] (row vectors), so V_eye = V * L^-1 and L^-1 = [R 0; -p R 1].
void ViewAdjust(const XrPosef& relative, float (&m)[16]) {
    const float x = -relative.orientation.x, y = -relative.orientation.y, z = relative.orientation.z,
                w = relative.orientation.w;
    const float p[3] = {relative.position.x, relative.position.y, -relative.position.z};
    const float r[3][3] = {{1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)},
                           {2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)},
                           {2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)}};
    for(int row = 0; row < 3; ++row) {
        for(int col = 0; col < 3; ++col) m[row * 4 + col] = r[row][col];
        m[row * 4 + 3] = 0;
    }
    for(int col = 0; col < 3; ++col) m[12 + col] = -(p[0] * r[0][col] + p[1] * r[1][col] + p[2] * r[2][col]);
    m[15] = 1;
}

// ---- setup ----
bool PrepareXr() {
    const char* extensions[] = {XR_KHR_D3D11_ENABLE_EXTENSION_NAME};
    XrInstanceCreateInfo create{XR_TYPE_INSTANCE_CREATE_INFO};
    strcpy_s(create.applicationInfo.applicationName, "rFactor1VR");
    strcpy_s(create.applicationInfo.engineName, "gMotor2");
    create.applicationInfo.apiVersion = XR_MAKE_VERSION(1, 0, 0);
    create.enabledExtensionCount = 1;
    create.enabledExtensionNames = extensions;
    if(!Check(xrCreateInstance(&create, &s.instance), "create instance")) return false;
    XrInstanceProperties properties{XR_TYPE_INSTANCE_PROPERTIES};
    if(XR_SUCCEEDED(xrGetInstanceProperties(s.instance, &properties)))
        Log("XR runtime %s %u.%u.%u", properties.runtimeName, unsigned(XR_VERSION_MAJOR(properties.runtimeVersion)),
            unsigned(XR_VERSION_MINOR(properties.runtimeVersion)), unsigned(XR_VERSION_PATCH(properties.runtimeVersion)));
    XrSystemGetInfo get{XR_TYPE_SYSTEM_GET_INFO};
    get.formFactor = XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY;
    const XrResult system = xrGetSystem(s.instance, &get, &s.system);
    if(system == XR_ERROR_FORM_FACTOR_UNAVAILABLE) { Log("XR: no headset connected to the runtime"); return false; }
    if(!Check(system, "get system")) return false;
    XrViewConfigurationView configs[2]{{XR_TYPE_VIEW_CONFIGURATION_VIEW}, {XR_TYPE_VIEW_CONFIGURATION_VIEW}};
    uint32_t count = 0;
    if(!Check(xrEnumerateViewConfigurationViews(s.instance, s.system, XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO, 2, &count, configs),
              "stereo view configuration") || count != 2)
        return false;
    // RF1VR_EYE_PERCENT (the launcher's VR resolution): a share of the runtime's size, per side.
    const unsigned percent = GetConfig().eyePercent;
    const auto scaled = [percent](uint32_t recommended, uint32_t maximum) {
        const uint32_t cap = (std::min)(maximum ? maximum : kMaxDimension, kMaxDimension);
        if(percent == 100) return (std::min)(recommended, cap);
        const uint32_t size = uint32_t(std::lround(double(recommended) * percent / 100.0)) & ~1u;
        return (std::clamp)(size, (std::min)(256u, recommended), (std::max)(cap, (std::min)(256u, recommended)));
    };
    s.eyeWidth = scaled(configs[0].recommendedImageRectWidth, configs[0].maxImageRectWidth);
    s.eyeHeight = scaled(configs[0].recommendedImageRectHeight, configs[0].maxImageRectHeight);
    Log("XR recommended eye size %ux%u (max %ux%u)", configs[0].recommendedImageRectWidth, configs[0].recommendedImageRectHeight,
        configs[0].maxImageRectWidth, configs[0].maxImageRectHeight);
    if(s.eyeWidth != configs[0].recommendedImageRectWidth || s.eyeHeight != configs[0].recommendedImageRectHeight)
        Log("XR eye size %ux%u (VR resolution %u%%)", s.eyeWidth, s.eyeHeight, percent);
    return s.eyeWidth && s.eyeHeight;
}

bool PrepareDevices() {
    PFN_xrGetD3D11GraphicsRequirementsKHR requirementsFn{};
    if(!Check(xrGetInstanceProcAddr(s.instance, "xrGetD3D11GraphicsRequirementsKHR",
                                    reinterpret_cast<PFN_xrVoidFunction*>(&requirementsFn)), "requirements function"))
        return false;
    XrGraphicsRequirementsD3D11KHR requirements{XR_TYPE_GRAPHICS_REQUIREMENTS_D3D11_KHR};
    if(!Check(requirementsFn(s.instance, s.system, &requirements), "graphics requirements")) return false;
    ComPtr<IDXGIFactory4> factory;
    if(!CheckHr(CreateDXGIFactory2(0, IID_PPV_ARGS(&factory)), "CreateDXGIFactory2")) return false;
    const LUID luid = requirements.adapterLuid;
    if(luid.LowPart || luid.HighPart) {
        if(!CheckHr(factory->EnumAdapterByLuid(luid, IID_PPV_ARGS(&s.adapter)), "adapter by LUID")) return false;
    } else if(!CheckHr(factory->EnumAdapters1(0, &s.adapter), "default adapter")) {
        return false;
    }
    DXGI_ADAPTER_DESC1 desc{};
    s.adapter->GetDesc1(&desc);
    Log("VR adapter: %ls (LUID %08lx:%08lx), runtime minimum feature level %x", desc.Description,
        desc.AdapterLuid.HighPart, desc.AdapterLuid.LowPart, requirements.minFeatureLevel);
    if(!CheckHr(D3D12CreateDevice(s.adapter.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&s.d3d12)), "D3D12CreateDevice"))
        return false;
    D3D12_COMMAND_QUEUE_DESC queueDesc{};
    queueDesc.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
    if(!CheckHr(s.d3d12->CreateCommandQueue(&queueDesc, IID_PPV_ARGS(&s.queue)), "CreateCommandQueue") ||
       !CheckHr(s.d3d12->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&s.allocator)), "CreateCommandAllocator") ||
       !CheckHr(s.d3d12->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, s.allocator.Get(), nullptr, IID_PPV_ARGS(&s.list)), "CreateCommandList") ||
       !CheckHr(s.list->Close(), "close command list") ||
       !CheckHr(s.d3d12->CreateFence(0, D3D12_FENCE_FLAG_SHARED, IID_PPV_ARGS(&s.fence12)), "CreateFence"))
        return false;
    s.fenceEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    const D3D_FEATURE_LEVEL levels[] = {D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0};
    ComPtr<ID3D11Device> device11;
    ComPtr<ID3D11DeviceContext> context11;
    if(!CheckHr(D3D11CreateDevice(s.adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                                  levels, 2, D3D11_SDK_VERSION, &device11, nullptr, &context11), "D3D11CreateDevice") ||
       !CheckHr(device11.As(&s.d3d11), "ID3D11Device5") || !CheckHr(context11.As(&s.context), "ID3D11DeviceContext4"))
        return false;
    // A debug layer forced on (DirectX Control Panel, "Graphics Tools") slows every call on the game thread.
    ComPtr<ID3D12InfoQueue> info12;
    ComPtr<ID3D11Debug> debug11;
    const bool debug12On = SUCCEEDED(s.d3d12.As(&info12)), debug11On = SUCCEEDED(device11.As(&debug11));
    Log("VR devices: D3D12 debug layer %s, D3D11 debug layer %s%s", debug12On ? "ON" : "off", debug11On ? "ON" : "off",
        debug12On || debug11On ? " (forced on outside rFactor 1 VR: every graphics call is slower)" : "");
    HANDLE fenceHandle{};
    if(!CheckHr(s.d3d12->CreateSharedHandle(s.fence12.Get(), nullptr, GENERIC_ALL, nullptr, &fenceHandle), "share fence"))
        return false;
    const HRESULT opened = s.d3d11->OpenSharedFence(fenceHandle, IID_PPV_ARGS(&s.fence11));
    CloseHandle(fenceHandle);
    return CheckHr(opened, "open shared fence");
}

// Full-screen triangle that copies the game's pixels and forces alpha to 1: the game leaves
// arbitrary alpha in its render targets, and a runtime may honour it.
// The HUD variant: the game draws the HUD with SRCALPHA/INVSRCALPHA blending over a target cleared
// to transparent black, which leaves colour premultiplied (c * a) and alpha squared (a * a, also
// for D3DRS_SEPARATEALPHABLENDENABLE off). Alpha is recovered as sqrt, raised to the brightest
// channel for pixels drawn without blending, and the layer is submitted premultiplied.
constexpr char kBlitHlsl[] = R"(
Texture2D<float4> source : register(t0);
float4 vs(uint id : SV_VertexID) : SV_Position {
    float2 p = float2((id << 1) & 2, id & 2);
    return float4(p * float2(2, -2) + float2(-1, 1), 0, 1);
}
float4 ps(float4 position : SV_Position) : SV_Target {
    return float4(source.Load(int3(position.xy, 0)).rgb, 1);
}
float3 decode(float3 c) { return c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4); }
float4 psSrgb(float4 position : SV_Position) : SV_Target {
    return float4(decode(source.Load(int3(position.xy, 0)).rgb), 1);
}
float4 hud(float4 position) {
    float4 c = source.Load(int3(position.xy, 0));
    return float4(c.rgb, max(sqrt(saturate(c.a)), max(c.r, max(c.g, c.b))));
}
float4 psHud(float4 position : SV_Position) : SV_Target { return hud(position); }
float4 psHudSrgb(float4 position : SV_Position) : SV_Target {
    float4 h = hud(position);
    return float4(h.a > 0 ? decode(h.rgb / h.a) * h.a : 0, h.a);
}
// The mouse pointer: the same triangle over a viewport the size of the pointer, sampling its
// premultiplied image (blended ONE, INV_SRC_ALPHA).
SamplerState pointer : register(s0);
struct Uv { float4 position : SV_Position; float2 uv : TEXCOORD0; };
Uv vsCursor(uint id : SV_VertexID) {
    Uv o;
    o.uv = float2((id << 1) & 2, id & 2);
    o.position = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}
float4 psCursor(Uv i) : SV_Target { return source.Sample(pointer, i.uv); }
float4 psCursorSrgb(Uv i) : SV_Target {
    float4 c = source.Sample(pointer, i.uv);
    return float4(c.a > 0 ? decode(c.rgb / c.a) * c.a : 0, c.a);
}
)";

bool CompileBlit() {
    auto compile = [](const char* entry, const char* target, ComPtr<ID3DBlob>& code) {
        ComPtr<ID3DBlob> errors;
        const HRESULT hr = D3DCompile(kBlitHlsl, sizeof kBlitHlsl - 1, "rf1vr_blit", nullptr, nullptr, entry, target,
                                      D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &errors);
        if(FAILED(hr)) Log("VR: shader %s failed: %s", entry, errors ? static_cast<const char*>(errors->GetBufferPointer()) : "?");
        return SUCCEEDED(hr);
    };
    ComPtr<ID3DBlob> vs, ps, psSrgb, hud, hudSrgb, cursorVs, cursorPs, cursorPsSrgb;
    if(!compile("vs", "vs_5_0", vs) || !compile("ps", "ps_5_0", ps) || !compile("psSrgb", "ps_5_0", psSrgb) ||
       !compile("psHud", "ps_5_0", hud) || !compile("psHudSrgb", "ps_5_0", hudSrgb) ||
       !compile("vsCursor", "vs_5_0", cursorVs) || !compile("psCursor", "ps_5_0", cursorPs) ||
       !compile("psCursorSrgb", "ps_5_0", cursorPsSrgb))
        return false;
    auto pixel = [](ComPtr<ID3DBlob>& code, ComPtr<ID3D11PixelShader>& shader, const char* what) {
        return CheckHr(s.d3d11->CreatePixelShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &shader), what);
    };
    if(!CheckHr(s.d3d11->CreateVertexShader(vs->GetBufferPointer(), vs->GetBufferSize(), nullptr, &s.blitVs), "blit VS") ||
       !pixel(ps, s.blitPs, "blit PS") || !pixel(psSrgb, s.blitPsSrgb, "blit PS sRGB") || !pixel(hud, s.hudPs, "HUD PS") ||
       !pixel(hudSrgb, s.hudPsSrgb, "HUD PS sRGB"))
        return false;
    // The pointer is optional: without it the screen still works.
    D3D11_SAMPLER_DESC sampler{};
    sampler.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
    sampler.AddressU = sampler.AddressV = sampler.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampler.MaxLOD = D3D11_FLOAT32_MAX;
    D3D11_BLEND_DESC blend{};
    blend.RenderTarget[0].BlendEnable = TRUE;
    blend.RenderTarget[0].SrcBlend = blend.RenderTarget[0].SrcBlendAlpha = D3D11_BLEND_ONE;
    blend.RenderTarget[0].DestBlend = blend.RenderTarget[0].DestBlendAlpha = D3D11_BLEND_INV_SRC_ALPHA;
    blend.RenderTarget[0].BlendOp = blend.RenderTarget[0].BlendOpAlpha = D3D11_BLEND_OP_ADD;
    blend.RenderTarget[0].RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_RED | D3D11_COLOR_WRITE_ENABLE_GREEN |
                                                  D3D11_COLOR_WRITE_ENABLE_BLUE; // the screen stays opaque
    if(!CheckHr(s.d3d11->CreateVertexShader(cursorVs->GetBufferPointer(), cursorVs->GetBufferSize(), nullptr, &s.cursorVs), "pointer VS") ||
       !pixel(cursorPs, s.cursorPs, "pointer PS") || !pixel(cursorPsSrgb, s.cursorPsSrgb, "pointer PS sRGB") ||
       !CheckHr(s.d3d11->CreateSamplerState(&sampler, &s.cursorSampler), "pointer sampler") ||
       !CheckHr(s.d3d11->CreateBlendState(&blend, &s.cursorBlend), "pointer blend state")) {
        s.cursorVs.Reset();
        Log("VR: no mouse pointer on the screen");
    }
    return true;
}

bool PrepareSession() {
    XrGraphicsBindingD3D11KHR binding{XR_TYPE_GRAPHICS_BINDING_D3D11_KHR};
    binding.device = s.d3d11.Get();
    XrSessionCreateInfo create{XR_TYPE_SESSION_CREATE_INFO};
    create.next = &binding;
    create.systemId = s.system;
    if(!Check(xrCreateSession(s.instance, &create, &s.session), "create session")) return false;
    XrReferenceSpaceCreateInfo reference{XR_TYPE_REFERENCE_SPACE_CREATE_INFO};
    reference.referenceSpaceType = XR_REFERENCE_SPACE_TYPE_LOCAL;
    reference.poseInReferenceSpace.orientation.w = 1;
    if(!Check(xrCreateReferenceSpace(s.session, &reference, &s.space), "create LOCAL space")) return false;
    reference.referenceSpaceType = XR_REFERENCE_SPACE_TYPE_VIEW;
    if(!Check(xrCreateReferenceSpace(s.session, &reference, &s.view), "create VIEW space")) return false;
    uint32_t count = 0;
    if(!Check(xrEnumerateSwapchainFormats(s.session, 0, &count, nullptr), "format count") || !count || count > 256) return false;
    std::vector<int64_t> formats(count);
    if(!Check(xrEnumerateSwapchainFormats(s.session, count, &count, formats.data()), "formats")) return false;
    // The game's pixels are already gamma encoded, so they are copied as-is into an sRGB swapchain.
    for(const DXGI_FORMAT candidate : {DXGI_FORMAT_B8G8R8A8_UNORM_SRGB, DXGI_FORMAT_B8G8R8A8_UNORM})
        if(std::find(formats.begin(), formats.end(), candidate) != formats.end()) { s.format = candidate; break; }
    if(s.format == DXGI_FORMAT_UNKNOWN) { Log("XR runtime offers no BGRA swapchain format"); return false; }
    Log("XR session created; swapchain format %d", s.format);
    return true;
}

// ---- planes ----
void ReleasePlane(Plane& plane) {
    plane.depth.Reset();
    plane.surface.Reset();
    plane.texture.Reset();
    plane.view.Reset();
    plane.targets.clear();
    plane.shared11.Reset();
    plane.shared12.Reset();
    if(plane.swapchain) xrDestroySwapchain(plane.swapchain);
    plane.swapchain = XR_NULL_HANDLE;
    plane.images.clear();
    plane.width = plane.height = 0;
}

// depthFormat != D3DFMT_UNKNOWN also creates a depth buffer of that format (eye targets).
bool CreatePlane(IDirect3DDevice9* device, Plane& plane, UINT width, UINT height, D3DFORMAT depthFormat) {
    ReleasePlane(plane);
    if(!CheckHr(device->CreateTexture(width, height, 1, D3DUSAGE_RENDERTARGET, D3DFMT_A8R8G8B8, D3DPOOL_DEFAULT,
                                      &plane.texture, nullptr), "plane texture") ||
       !CheckHr(plane.texture->GetSurfaceLevel(0, &plane.surface), "plane surface"))
        return false;
    if(depthFormat != D3DFMT_UNKNOWN &&
       !CheckHr(device->CreateDepthStencilSurface(width, height, depthFormat, D3DMULTISAMPLE_NONE, 0, FALSE, &plane.depth, nullptr),
                "eye depth buffer"))
        return false;
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = width;
    desc.Height = height;
    desc.DepthOrArraySize = 1;
    desc.MipLevels = 1;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.SampleDesc.Count = 1;
    desc.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
    if(!CheckHr(s.d3d12->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_SHARED, &desc, D3D12_RESOURCE_STATE_COMMON, nullptr,
                                                 IID_PPV_ARGS(&plane.shared12)), "shared texture"))
        return false;
    HANDLE handle{};
    if(!CheckHr(s.d3d12->CreateSharedHandle(plane.shared12.Get(), nullptr, GENERIC_ALL, nullptr, &handle), "share texture"))
        return false;
    const HRESULT opened = s.d3d11->OpenSharedResource1(handle, IID_PPV_ARGS(&plane.shared11));
    CloseHandle(handle);
    if(!CheckHr(opened, "open shared texture")) return false;
    XrSwapchainCreateInfo info{XR_TYPE_SWAPCHAIN_CREATE_INFO};
    info.usageFlags = XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT;
    info.format = s.format;
    info.sampleCount = 1;
    info.width = width;
    info.height = height;
    info.faceCount = info.arraySize = info.mipCount = 1;
    if(!Check(xrCreateSwapchain(s.session, &info, &plane.swapchain), "create swapchain")) return false;
    uint32_t count = 0;
    if(!Check(xrEnumerateSwapchainImages(plane.swapchain, 0, &count, nullptr), "image count") || !count || count > 8) return false;
    plane.images.assign(count, {XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR});
    if(!Check(xrEnumerateSwapchainImages(plane.swapchain, count, &count,
                                         reinterpret_cast<XrSwapchainImageBaseHeader*>(plane.images.data())), "images"))
        return false;
    D3D11_SHADER_RESOURCE_VIEW_DESC view{};
    view.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    view.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
    view.Texture2D.MipLevels = 1;
    if(!CheckHr(s.d3d11->CreateShaderResourceView(plane.shared11.Get(), &view, &plane.view), "shared texture view")) return false;
    // A typeless swapchain texture gets a UNORM view, so the gamma-encoded game pixels pass through
    // unchanged; a texture fixed to sRGB gets an sRGB view and the shader decodes first.
    D3D11_TEXTURE2D_DESC imageDesc{};
    plane.images[0].texture->GetDesc(&imageDesc);
    const bool typeless = imageDesc.Format == DXGI_FORMAT_B8G8R8A8_TYPELESS;
    plane.decodeSrgb = !typeless && imageDesc.Format == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
    for(const auto& image : plane.images) {
        D3D11_RENDER_TARGET_VIEW_DESC target{};
        target.Format = typeless ? DXGI_FORMAT_B8G8R8A8_UNORM : imageDesc.Format;
        target.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2D;
        ComPtr<ID3D11RenderTargetView> rtv;
        if(!CheckHr(s.d3d11->CreateRenderTargetView(image.texture, &target, &rtv), "swapchain target view")) return false;
        plane.targets.push_back(rtv);
    }
    plane.width = width;
    plane.height = height;
    Log("VR %s plane %ux%u%s, %u swapchain images (texture format %d, %s)", plane.name, width, height,
        plane.depth ? " with depth" : "", count, imageDesc.Format,
        typeless ? "UNORM view" : plane.decodeSrgb ? "sRGB view, decoded in shader" : "direct view");
    return true;
}

void WaitForGpu() {
    if(s.fence12->GetCompletedValue() < s.fenceValue) {
        s.fence12->SetEventOnCompletion(s.fenceValue, s.fenceEvent);
        WaitForSingleObject(s.fenceEvent, 2000);
    }
}

void Blit(Plane& plane, uint32_t index) {
    ID3D11RenderTargetView* target = plane.targets[index].Get();
    const D3D11_VIEWPORT viewport{0, 0, float(plane.width), float(plane.height), 0, 1};
    s.context->OMSetRenderTargets(1, &target, nullptr);
    s.context->OMSetBlendState(nullptr, nullptr, 0xffffffff);
    s.context->RSSetViewports(1, &viewport);
    s.context->RSSetState(nullptr);
    s.context->IASetInputLayout(nullptr);
    s.context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    s.context->VSSetShader(s.blitVs.Get(), nullptr, 0);
    ID3D11PixelShader* shader = plane.hud ? (plane.decodeSrgb ? s.hudPsSrgb : s.hudPs).Get()
                                          : (plane.decodeSrgb ? s.blitPsSrgb : s.blitPs).Get();
    s.context->PSSetShader(shader, nullptr, 0);
    ID3D11ShaderResourceView* view = plane.view.Get();
    s.context->PSSetShaderResources(0, 1, &view);
    s.context->Draw(3, 0);
    if(&plane == &s.screen && s.cursorShown && s.cursorView && s.cursorVs) {
        const D3D11_VIEWPORT pointer{s.cursorX, s.cursorY, float(s.cursorWidth) * s.cursorScale,
                                     float(s.cursorHeight) * s.cursorScale, 0, 1};
        s.context->RSSetViewports(1, &pointer);
        s.context->OMSetBlendState(s.cursorBlend.Get(), nullptr, 0xffffffff);
        s.context->VSSetShader(s.cursorVs.Get(), nullptr, 0);
        s.context->PSSetShader((plane.decodeSrgb ? s.cursorPsSrgb : s.cursorPs).Get(), nullptr, 0);
        ID3D11ShaderResourceView* image = s.cursorView.Get();
        ID3D11SamplerState* sampler = s.cursorSampler.Get();
        s.context->PSSetShaderResources(0, 1, &image);
        s.context->PSSetSamplers(0, 1, &sampler);
        s.context->Draw(3, 0);
        s.context->OMSetBlendState(nullptr, nullptr, 0xffffffff);
        if(!s.cursorFrames++) Log("VR: first mouse pointer drawn (%dx%d at %.0f,%.0f, scale %.2f)", s.cursorWidth,
                                  s.cursorHeight, s.cursorX, s.cursorY, s.cursorScale);
    }
    ID3D11ShaderResourceView* none = nullptr;
    s.context->PSSetShaderResources(0, 1, &none); // the shared texture is written again next frame
    s.context->OMSetRenderTargets(0, nullptr, nullptr);
}

// Copies the planes' D3D9 textures (already drawn) into their swapchains: one D3D12 command list
// for all copies, one fence, then one D3D11 blit per plane. True if every plane got an image.
bool CopyPlanes(Plane* const* planes, unsigned count) {
    {
        const StageTimer timer(GpuWait);
        WaitForGpu(); // the allocator and the shared textures are reused every frame
    }
    ComPtr<ID3D12Resource> sources[3];
    if(count > std::size(sources)) return false;
    LONGLONG stamp = Ticks();
    for(unsigned i = 0; i < count; ++i) {
        if(!CheckHr(s.on12->UnwrapUnderlyingResource(planes[i]->texture.Get(), s.queue.Get(), IID_PPV_ARGS(&sources[i])),
                    "unwrap plane texture")) {
            for(unsigned j = 0; j < i; ++j) s.on12->ReturnUnderlyingResource(planes[j]->texture.Get(), 0, nullptr, nullptr);
            Fail("D3D9On12 refused to unwrap a plane texture");
            return false;
        }
    }
    stamp = Lap(Unwrap, stamp); // D3D9On12 submits the frame's work so far
    s.allocator->Reset();
    s.list->Reset(s.allocator.Get(), nullptr);
    for(unsigned i = 0; i < count; ++i) {
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        barrier.Transition.pResource = planes[i]->shared12.Get();
        barrier.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
        barrier.Transition.StateBefore = D3D12_RESOURCE_STATE_COMMON;
        barrier.Transition.StateAfter = D3D12_RESOURCE_STATE_COPY_DEST;
        s.list->ResourceBarrier(1, &barrier);
        // The unwrapped resource is in COMMON; COMMON -> COPY_SOURCE is an implicit promotion that
        // decays back to COMMON when the list completes, which is what ReturnUnderlyingResource expects.
        D3D12_TEXTURE_COPY_LOCATION destination{planes[i]->shared12.Get(), D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX, {}};
        D3D12_TEXTURE_COPY_LOCATION from{sources[i].Get(), D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX, {}};
        D3D12_BOX box{0, 0, 0, planes[i]->width, planes[i]->height, 1};
        s.list->CopyTextureRegion(&destination, 0, 0, 0, &from, &box);
        std::swap(barrier.Transition.StateBefore, barrier.Transition.StateAfter);
        s.list->ResourceBarrier(1, &barrier);
    }
    s.list->Close();
    ID3D12CommandList* lists[] = {s.list.Get()};
    s.queue->ExecuteCommandLists(1, lists);
    ++s.fenceValue;
    s.queue->Signal(s.fence12.Get(), s.fenceValue);
    UINT64 value = s.fenceValue;
    ID3D12Fence* fences[] = {s.fence12.Get()};
    for(unsigned i = 0; i < count; ++i) s.on12->ReturnUnderlyingResource(planes[i]->texture.Get(), 1, &value, fences);
    stamp = Lap(Submit, stamp);

    bool all = true, waited = false;
    for(unsigned i = 0; i < count; ++i) {
        uint32_t index = 0;
        XrSwapchainImageAcquireInfo acquire{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
        if(!Check(xrAcquireSwapchainImage(planes[i]->swapchain, &acquire, &index), "acquire image")) { all = false; continue; }
        XrSwapchainImageWaitInfo wait{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO};
        wait.timeout = 100'000'000;
        const bool ready = Check(xrWaitSwapchainImage(planes[i]->swapchain, &wait), "wait image");
        stamp = Lap(ImageWait, stamp);
        if(ready) {
            if(!waited) s.context->Wait(s.fence11.Get(), value);
            waited = true;
            Blit(*planes[i], index);
        }
        XrSwapchainImageReleaseInfo release{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};
        Check(xrReleaseSwapchainImage(planes[i]->swapchain, &release), "release image");
        stamp = Lap(Blits, stamp);
        all = all && ready;
    }
    return all;
}

bool EnsureOn12(IDirect3DDevice9* device) {
    if(s.on12) return true;
    if(SUCCEEDED(device->QueryInterface(IID_PPV_ARGS(&s.on12)))) return true;
    Fail("game device is not D3D9On12");
    return false;
}

// The finished back buffer into a plane of its size (the flat screen, or the HUD of a stereo frame).
bool StageBackBuffer(IDirect3DDevice9* device, Plane& plane) {
    ComPtr<IDirect3DSurface9> back;
    if(FAILED(device->GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO, &back))) return false;
    D3DSURFACE_DESC desc{};
    back->GetDesc(&desc);
    const UINT width = (std::min)(desc.Width, kMaxDimension), height = (std::min)(desc.Height, kMaxDimension);
    if((width != plane.width || height != plane.height) && !CreatePlane(device, plane, width, height, D3DFMT_UNKNOWN)) {
        Fail("could not create a back buffer plane");
        return false;
    }
    return EnsureOn12(device) &&
           SUCCEEDED(device->StretchRect(back.Get(), nullptr, plane.surface.Get(), nullptr, D3DTEXF_LINEAR));
}

// Desktop mirror for a stereo frame: the left eye, cropped to the back buffer's aspect around
// the point straight ahead. Draw opaque pixels after the eye textures have been
// returned by D3D9On12. A surface copy can fail for a multisampled back buffer
// and it also copies the eye's undefined alpha into the desktop swap chain.
void MirrorLeftEye(IDirect3DDevice9* device) {
    const Plane& eye = s.eyes[0];
    ComPtr<IDirect3DSurface9> back;
    if(!eye.texture || FAILED(device->GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO, &back))) return;
    D3DSURFACE_DESC desc{};
    if(FAILED(back->GetDesc(&desc)) || !desc.Width || !desc.Height) return;
    const XrFovf& fov = s.views[0].fov;
    const float tl = std::tan(fov.angleLeft), tr = std::tan(fov.angleRight), tu = std::tan(fov.angleUp),
                td = std::tan(fov.angleDown);
    if(!(tl < tr && td < tu)) return;
    const float cx = -tl / (tr - tl) * float(eye.width), cy = tu / (tu - td) * float(eye.height);
    const float aspect = float(desc.Width) / float(desc.Height);
    LONG w = LONG(eye.width), h = LONG(float(eye.width) / aspect);
    if(h > LONG(eye.height)) { h = LONG(eye.height); w = LONG(float(eye.height) * aspect); }
    RECT source{};
    source.left = std::clamp(LONG(cx) - w / 2, 0L, LONG(eye.width) - w);
    source.top = std::clamp(LONG(cy) - h / 2, 0L, LONG(eye.height) - h);
    source.right = source.left + w;
    source.bottom = source.top + h;
    const HRESULT result = DrawDesktopMirror(device, back.Get(), desc, eye.texture.Get(),
        eye.width, eye.height, source, s.mirrorState);
    if(SUCCEEDED(result) && !s.mirrorDrawn) {
        s.mirrorDrawn = true;
        Log("VR desktop mirror: drew the opaque left eye at %ux%u (format %d, MSAA %u)", desc.Width, desc.Height, desc.Format, desc.MultiSampleType);
    } else if(FAILED(result) && !s.mirrorFailure) {
        s.mirrorFailure = true;
        Log("VR desktop mirror: left-eye draw failed: %08lx", result);
    }
}

// The cursor's image as premultiplied BGRA: drawn by Windows over black (colour * alpha) and over
// white (colour * alpha + 1 - alpha), so alpha = 1 - (white - black) and the colour is the black
// result. Inverting pixels (white on black, black on white) come out opaque white.
bool UpdateCursorImage(HCURSOR handle) {
    if(handle == s.cursorHandle) return s.cursorView && !s.cursorFailed;
    s.cursorHandle = handle;
    s.cursorView.Reset();
    s.cursorFailed = true;
    ICONINFO info{};
    if(!GetIconInfo(handle, &info)) return false;
    BITMAP bitmap{};
    int width = 0, height = 0;
    if(info.hbmColor && GetObjectW(info.hbmColor, sizeof bitmap, &bitmap)) { width = bitmap.bmWidth; height = bitmap.bmHeight; }
    else if(info.hbmMask && GetObjectW(info.hbmMask, sizeof bitmap, &bitmap)) { width = bitmap.bmWidth; height = bitmap.bmHeight / 2; }
    if(info.hbmColor) DeleteObject(info.hbmColor);
    if(info.hbmMask) DeleteObject(info.hbmMask);
    if(width <= 0 || height <= 0 || width > 256 || height > 256) return false;
    BITMAPINFO header{};
    header.bmiHeader = {sizeof(BITMAPINFOHEADER), width, -height, 1, 32, BI_RGB};
    const HDC screen = GetDC(nullptr);
    const HDC dc = CreateCompatibleDC(screen);
    ReleaseDC(nullptr, screen);
    void* bits[2]{};
    HBITMAP targets[2]{};
    const size_t count = size_t(width) * size_t(height);
    std::vector<uint32_t> pixels;
    for(int i = 0; i < 2; ++i) targets[i] = CreateDIBSection(dc, &header, DIB_RGB_COLORS, &bits[i], nullptr, 0);
    if(dc && targets[0] && targets[1]) {
        for(int i = 0; i < 2; ++i) {
            const HGDIOBJ old = SelectObject(dc, targets[i]);
            memset(bits[i], i ? 0xFF : 0x00, count * 4);
            DrawIconEx(dc, 0, 0, handle, width, height, 0, nullptr, DI_NORMAL);
            GdiFlush();
            SelectObject(dc, old);
        }
        const auto* black = static_cast<const uint8_t*>(bits[0]);
        const auto* white = static_cast<const uint8_t*>(bits[1]);
        pixels.resize(count);
        for(size_t p = 0; p < count; ++p) {
            const int alpha = std::clamp(255 - (int(white[p * 4 + 1]) - int(black[p * 4 + 1])), 0, 255);
            uint32_t value = uint32_t(alpha) << 24;
            for(int c = 0; c < 3; ++c) value |= uint32_t((std::min)(int(black[p * 4 + c]), alpha)) << (8 * c);
            pixels[p] = value;
        }
    }
    for(HBITMAP target : targets)
        if(target) DeleteObject(target);
    if(dc) DeleteDC(dc);
    if(pixels.empty()) return false;
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = UINT(width);
    desc.Height = UINT(height);
    desc.MipLevels = desc.ArraySize = 1;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.SampleDesc.Count = 1;
    desc.Usage = D3D11_USAGE_IMMUTABLE;
    desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    const D3D11_SUBRESOURCE_DATA data{pixels.data(), UINT(width) * 4, 0};
    ComPtr<ID3D11Texture2D> texture;
    if(!CheckHr(s.d3d11->CreateTexture2D(&desc, &data, &texture), "pointer texture") ||
       !CheckHr(s.d3d11->CreateShaderResourceView(texture.Get(), nullptr, &s.cursorView), "pointer view"))
        return false;
    s.cursorWidth = width;
    s.cursorHeight = height;
    s.cursorHotX = int(info.xHotspot);
    s.cursorHotY = int(info.yHotspot);
    s.cursorFailed = false;
    return true;
}

// Where the mouse pointer goes on the screen plane this frame: shown only while Windows shows the
// cursor over the game window's client area (the game hides it while driving), scaled from the
// window's client area to the back buffer the plane holds.
// Returns why it is not shown (nullptr: shown); each change is logged, to see the pointer come and go.
const char* PlaceCursor() {
    const HWND window = GameWindow();
    if(!window || !s.cursorVs || !s.screen.width || !s.screen.height) return "no window or pointer shader";
    CURSORINFO info{sizeof info};
    if(!GetCursorInfo(&info)) return "no cursor information";
    if(!(info.flags & CURSOR_SHOWING) || !info.hCursor) return "Windows hides the pointer";
    // Over another program's window it is not the game's pointer (the game's own child windows,
    // such as CUBERealtime, count as the game's).
    const HWND over = WindowFromPoint(info.ptScreenPos);
    if((!over || GetAncestor(over, GA_ROOT) != GetAncestor(window, GA_ROOT)) && !GetConfig().pointerCovered) return "over another window";
    POINT point = info.ptScreenPos;
    RECT client{};
    if(!ScreenToClient(window, &point) || !GetClientRect(window, &client) || client.right <= 0 || client.bottom <= 0) return "no client area";
    if(point.x < 0 || point.y < 0 || point.x >= client.right || point.y >= client.bottom) return "outside the game window";
    if(!UpdateCursorImage(info.hCursor)) return "pointer image not converted";
    const float scaleX = float(s.screen.width) / float(client.right), scaleY = float(s.screen.height) / float(client.bottom);
    s.cursorScale = (scaleX + scaleY) / 2;
    s.cursorX = float(point.x) * scaleX - float(s.cursorHotX) * s.cursorScale;
    s.cursorY = float(point.y) * scaleY - float(s.cursorHotY) * s.cursorScale;
    return nullptr;
}

void UpdateCursor() {
    static const char* last = "";
    static unsigned changes{};
    const char* why = PlaceCursor();
    s.cursorShown = why == nullptr;
    const char* now = why ? why : "shown";
    if(now != last && ++changes <= 40) {
        if(why) Log("VR: mouse pointer %s", now);
        else Log("VR: mouse pointer shown at %.0f,%.0f of %ux%u", s.cursorX, s.cursorY, s.screen.width, s.screen.height);
    }
    last = now;
}

bool CopyScreen(IDirect3DDevice9* device) {
    if(!StageBackBuffer(device, s.screen)) return false;
    UpdateCursor();
    Plane* planes[] = {&s.screen};
    return CopyPlanes(planes, 1);
}

bool EnsureEyes(IDirect3DDevice9* device) {
    if(s.eyes[0].width == s.eyeWidth && s.eyes[1].width == s.eyeWidth && s.eyes[0].depth) return true;
    D3DFORMAT depthFormat = D3DFMT_D24S8;
    ComPtr<IDirect3DSurface9> gameDepth;
    if(SUCCEEDED(device->GetDepthStencilSurface(&gameDepth)) && gameDepth) {
        D3DSURFACE_DESC desc{};
        gameDepth->GetDesc(&desc);
        depthFormat = desc.Format;
    }
    for(Plane& eye : s.eyes)
        if(!CreatePlane(device, eye, s.eyeWidth, s.eyeHeight, depthFormat)) {
            Fail("could not create the eye planes");
            return false;
        }
    return EnsureOn12(device);
}

void PollEvents() {
    XrEventDataBuffer event{XR_TYPE_EVENT_DATA_BUFFER};
    for(unsigned i = 0; i < 64 && xrPollEvent(s.instance, &event) == XR_SUCCESS; ++i) {
        if(event.type == XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED) {
            const auto& changed = *reinterpret_cast<const XrEventDataSessionStateChanged*>(&event);
            Log("XR session state %d", changed.state);
            if(changed.state == XR_SESSION_STATE_READY && !s.running) {
                XrSessionBeginInfo begin{XR_TYPE_SESSION_BEGIN_INFO};
                begin.primaryViewConfigurationType = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
                s.running = Check(xrBeginSession(s.session, &begin), "begin session");
            } else if(changed.state == XR_SESSION_STATE_STOPPING) {
                if(s.running) Check(xrEndSession(s.session), "end session");
                s.running = false;
                s.frameBegun = false;
            } else if(changed.state == XR_SESSION_STATE_EXITING || changed.state == XR_SESSION_STATE_LOSS_PENDING) {
                s.exiting = true;
            }
        } else if(event.type == XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING) {
            s.exiting = true;
        }
        event = {XR_TYPE_EVENT_DATA_BUFFER};
    }
}

// Puts the screen kScreenDistance ahead of the head's first tracked pose, level and facing it.
void PlaceScreen() {
    if(!s.headValid) return;
    const float yaw = Yaw(s.head.orientation);
    s.screenPose.orientation = {0, std::sin(yaw / 2), 0, std::cos(yaw / 2)};
    s.screenPose.position = {s.head.position.x - std::sin(yaw) * kScreenDistance, s.head.position.y,
                             s.head.position.z - std::cos(yaw) * kScreenDistance};
    s.screenPlaced = true;
    Log("VR screen placed at (%.2f, %.2f, %.2f), heading %.1f deg", s.screenPose.position.x, s.screenPose.position.y,
        s.screenPose.position.z, yaw * 57.2958f);
}

// The head pose (yaw only, full position) becomes the cockpit eyepoint.
void Recenter() {
    if(!s.headValid) return;
    const float yaw = Yaw(s.head.orientation);
    s.reference.orientation = {0, std::sin(yaw / 2), 0, std::cos(yaw / 2)};
    s.reference.position = s.head.position;
    Log("VR recentred at (%.3f, %.3f, %.3f), heading %.1f deg (frame %u)", s.head.position.x, s.head.position.y,
        s.head.position.z, yaw * 57.2958f, s.frames);
}

// The recentre shortcut (RF1VR_RECENTER_KEY with exactly the RF1VR_RECENTER_MODS modifiers) while
// the game window has focus, or the launcher's controller button (RF1VR_RECENTER_EVENT, any time):
// recentre the cockpit (next stereo frame) or the flat screen (now).
bool RecenterButtonPressed() {
    const wchar_t* name = GetConfig().recenterEvent;
    if(!name[0]) return false;
    static HANDLE event{};
    static unsigned retry{};
    if(!event) {
        if(retry && --retry) return false;
        event = OpenEventW(SYNCHRONIZE | EVENT_MODIFY_STATE, FALSE, name);
        if(!event) { retry = 90; return false; } // the launcher creates it before rFactor starts; look again in a while
        Log("VR: controller recentre button watched by the launcher");
    }
    return WaitForSingleObject(event, 0) == WAIT_OBJECT_0; // auto-reset: one press, one recentre
}

void PollRecenterKey() {
    const Config& config = GetConfig();
    bool held = false;
    if(config.recenterKey) {
        DWORD process = 0;
        const HWND foreground = GetForegroundWindow();
        if(foreground) GetWindowThreadProcessId(foreground, &process);
        const auto down = [](int key) { return (GetAsyncKeyState(key) & 0x8000) != 0; };
        const unsigned mods = (down(VK_CONTROL) ? 1u : 0u) | (down(VK_MENU) ? 2u : 0u) | (down(VK_SHIFT) ? 4u : 0u);
        held = process == GetCurrentProcessId() && !bindings::BlocksKey(config.recenterKey) &&
            down(int(config.recenterKey)) && mods == config.recenterMods;
    }
    const bool button = RecenterButtonPressed();
    if((held && !s.recenterHeld) || button) {
        Log("VR: recentre %s", button ? "button" : "key");
        s.recenterRequested = true;
        if(s.lastStereo + 1 != s.frames) PlaceScreen(); // not in the cockpit
    }
    s.recenterHeld = held;
}

// The seat panel's picture into its swapchain, when it changed. False until it has one.
bool UpdatePanel(const panel::View& view) {
    if(s.panelFailed) return false;
    if(!s.panelChain) {
        XrSwapchainCreateInfo info{XR_TYPE_SWAPCHAIN_CREATE_INFO};
        info.usageFlags = XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT | XR_SWAPCHAIN_USAGE_SAMPLED_BIT | XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT;
        info.format = s.format;
        info.sampleCount = info.faceCount = info.arraySize = info.mipCount = 1;
        info.width = GetConfig().floatingApps && GetConfig().appsEdge ? apps::AtlasWidth : kPanelWidth;
        static_assert(apps::AtlasHeight <= kPanelHeight);
        info.height = kPanelHeight;
        uint32_t count = 0;
        if(!Check(xrCreateSwapchain(s.session, &info, &s.panelChain), "create seat panel swapchain") ||
           !Check(xrEnumerateSwapchainImages(s.panelChain, 0, &count, nullptr), "seat panel image count") || !count || count > 8) {
            s.panelFailed = true;
            return false;
        }
        s.panelImages.assign(count, {XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR});
        if(!Check(xrEnumerateSwapchainImages(s.panelChain, count, &count, reinterpret_cast<XrSwapchainImageBaseHeader*>(s.panelImages.data())),
                  "seat panel images")) {
            s.panelFailed = true;
            return false;
        }
        Log("seat panel: swapchain %ux%u, %u images", info.width, info.height, count);
    }
    const auto* app = apps::Current();
    const unsigned version = app ? app->version | 0x80000000u : view.version;
    if(s.panelReady && version == s.panelVersion) return true;
    std::vector<BYTE> pixels;
    if(!app) {
        pixels.resize(size_t(kPanelWidth) * kPanelHeight * 4);
        if(!panel::Paint(view, pixels.data(), kPanelWidth, kPanelHeight)) return false;
    }
    uint32_t index = 0;
    XrSwapchainImageAcquireInfo acquire{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
    if(!Check(xrAcquireSwapchainImage(s.panelChain, &acquire, &index), "acquire seat panel image")) return false;
    XrSwapchainImageWaitInfo wait{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO};
    wait.timeout = 100'000'000;
    bool written = false;
    if(Check(xrWaitSwapchainImage(s.panelChain, &wait), "wait seat panel image") && index < s.panelImages.size()) {
        const D3D11_BOX box{0,0,0,app ? UINT(app->width) : kPanelWidth,app ? UINT(app->height) : kPanelHeight,1};
        s.context->UpdateSubresource(s.panelImages[index].texture, 0, &box,
                                    app ? app->pixels.data() : pixels.data(), (app ? apps::AtlasWidth : kPanelWidth) * 4, 0);
        written = true;
    }
    XrSwapchainImageReleaseInfo release{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};
    Check(xrReleaseSwapchainImage(s.panelChain, &release), "release seat panel image");
    if(written) {
        s.panelReady = true;
        s.panelVersion = version;
    }
    return written;
}

// The seat panel's quad while it is open: placed when it opens, 1 m ahead along your heading at eye
// level; its HUD page smaller and to the left, so the HUD it places stays in view (as GRIDAUTOSPORTVR).
bool PanelLayer(XrCompositionLayerQuad& quad) {
    panel::View view{};
    const auto* app = apps::Current();
    if((!app && !panel::Shown(view)) || !UpdatePanel(view)) {
        s.panelAnchored = false;
        return false;
    }
    if(!s.panelAnchored) {
        if(!s.headValid) return false;
        const float yaw = Yaw(s.head.orientation);
        s.panelAnchor.orientation = {0, std::sin(yaw / 2), 0, std::cos(yaw / 2)};
        s.panelAnchor.position = {s.head.position.x - std::sin(yaw) * kPanelDistance, s.head.position.y,
                                  s.head.position.z - std::cos(yaw) * kPanelDistance};
        s.panelAnchored = true;
    }
    quad.layerFlags = XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT; // premultiplied
    quad.space = s.space;
    quad.eyeVisibility = XR_EYE_VISIBILITY_BOTH;
    quad.subImage.swapchain = s.panelChain;
    quad.subImage.imageRect = {{0, 0}, {int32_t(kPanelWidth), int32_t(kPanelHeight)}};
    quad.pose = s.panelAnchor;
    quad.size = {0.6f, 0.8f};
    if(app) {
        quad.subImage.imageRect.extent = {app->width, app->height};
        const float unit = .64f * app->scale / (apps::Width * (GetConfig().floatingApps ? 2 : 1));
        quad.size = {unit * app->width, unit * app->height};
        const float yaw = 2 * std::atan2(s.panelAnchor.orientation.y, s.panelAnchor.orientation.w);
        quad.pose.position.x += 1.5f * app->right * std::cos(yaw);
        quad.pose.position.z -= 1.5f * app->right * std::sin(yaw);
        quad.pose.position.y += .9f * app->up;
    }
    if(view.hudPage) {
        const float yaw = 2 * std::atan2(s.panelAnchor.orientation.y, s.panelAnchor.orientation.w);
        quad.pose.position.x -= 0.45f * std::cos(yaw);
        quad.pose.position.z += 0.45f * std::sin(yaw);
        quad.pose.position.y -= 0.1f;
        quad.size = {0.36f, 0.48f};
    }
    if(!s.panelFrames++) Log("seat panel: first frame shown");
    return true;
}

void EndFrame(IDirect3DDevice9* device) {
    const bool stereo = s.stereoFrame && s.viewsValid && s.eyes[0].texture;
    s.stereoFrame = false;
    XrCompositionLayerQuad quad{XR_TYPE_COMPOSITION_LAYER_QUAD};
    XrCompositionLayerProjectionView projected[2]{{XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW},
                                                  {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW}};
    XrCompositionLayerProjection projection{XR_TYPE_COMPOSITION_LAYER_PROJECTION};
    XrCompositionLayerQuad panelQuad{XR_TYPE_COMPOSITION_LAYER_QUAD};
    const XrCompositionLayerBaseHeader* layers[3]{};
    uint32_t layerCount = 0;
    if(s.shouldRender && stereo) {
        // The back buffer holds only the HUD, drawn over transparent black after the eye pass.
        s.hud.hud = true;
        const LONGLONG start = Ticks();
        const bool hud = StageBackBuffer(device, s.hud);
        Lap(HudStage, start);
        depth_probe::Capture(s.on12.Get(), s.d3d12.Get(), s.queue.Get(), s.eyes[0].depth.Get(), s.eyes[1].depth.Get());
        if(depth_effects::Enabled())
            depth_effects::Stereo(device, hdr::EyeInput(0,s.eyes[0].texture.Get()), s.eyes[0].depth.Get(), stereo::EyeProjection(0),
                                  hdr::EyeInput(1,s.eyes[1].texture.Get()), s.eyes[1].depth.Get(), stereo::EyeProjection(1));
        hdr::Resolve(device,0);
        hdr::Resolve(device,1);
        // Both eyes are complete. Filter before unwrapping so the mirror samples the same result.
        if(filters::Enabled())
            filters::Stereo(device, s.eyes[0].texture, s.eyes[0].surface, s.eyes[1].texture, s.eyes[1].surface);
        Plane* planes[] = {&s.eyes[0], &s.eyes[1], &s.hud};
        const bool copied = CopyPlanes(planes, hud ? 3 : 2);
        if(GetConfig().mirror && !s.failed) {
            const StageTimer timer(Mirror);
            MirrorLeftEye(device);
        }
        if(copied) {
            for(int i = 0; i < 2; ++i) {
                projected[i].pose = s.views[i].pose;
                projected[i].fov = s.views[i].fov;
                projected[i].subImage.swapchain = s.eyes[i].swapchain;
                projected[i].subImage.imageRect = {{0, 0}, {int32_t(s.eyes[i].width), int32_t(s.eyes[i].height)}};
            }
            projection.space = s.space;
            projection.viewCount = 2;
            projection.views = projected;
            layers[layerCount++] = reinterpret_cast<const XrCompositionLayerBaseHeader*>(&projection);
            if(hud) { // level with the recentred eyepoint, facing it
                quad.layerFlags = XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT; // premultiplied
                quad.space = s.space;
                quad.eyeVisibility = XR_EYE_VISIBILITY_BOTH;
                quad.subImage.swapchain = s.hud.swapchain;
                quad.subImage.imageRect = {{0, 0}, {int32_t(s.hud.width), int32_t(s.hud.height)}};
                float distance{}, drop{}, width{}, right{};
                panel::HudMetres(distance, drop, width, right); // the launcher's, or the seat panel's
                const XrVector3f ahead = Rotate(s.reference.orientation, {right, -drop, -distance});
                quad.pose.orientation = s.reference.orientation;
                quad.pose.position = {s.reference.position.x + ahead.x, s.reference.position.y + ahead.y,
                                      s.reference.position.z + ahead.z};
                quad.size = {width, width * float(s.hud.height) / float(s.hud.width)};
                layers[layerCount++] = reinterpret_cast<const XrCompositionLayerBaseHeader*>(&quad);
                if(!s.hudFrames++) Log("VR: first HUD layer submitted (%ux%u)", s.hud.width, s.hud.height);
            }
            if(PanelLayer(panelQuad)) layers[layerCount++] = reinterpret_cast<const XrCompositionLayerBaseHeader*>(&panelQuad);
            if(!s.stereoFrames++) Log("VR: first stereo frame submitted");
            ++s.copied;
        }
    } else if(s.shouldRender && CopyScreen(device)) {
        quad.space = s.space;
        quad.eyeVisibility = XR_EYE_VISIBILITY_BOTH;
        quad.subImage.swapchain = s.screen.swapchain;
        quad.subImage.imageRect = {{0, 0}, {int32_t(s.screen.width), int32_t(s.screen.height)}};
        quad.pose = s.screenPose;
        quad.size = {kScreenWidth, kScreenWidth * float(s.screen.height) / float(s.screen.width)};
        layers[layerCount++] = reinterpret_cast<const XrCompositionLayerBaseHeader*>(&quad);
        if(!s.copied++) Log("VR: first screen frame submitted");
    }
    XrFrameEndInfo end{XR_TYPE_FRAME_END_INFO};
    end.displayTime = s.displayTime;
    end.environmentBlendMode = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
    end.layerCount = layerCount;
    end.layers = layers;
    const StageTimer timer(EndFrameCall);
    if(!Check(xrEndFrame(s.session, &end), "end frame")) Fail("xrEndFrame failed");
    s.frameBegun = false;
}

void BeginFrame() {
    XrFrameWaitInfo waitInfo{XR_TYPE_FRAME_WAIT_INFO};
    XrFrameState state{XR_TYPE_FRAME_STATE};
    {
        const StageTimer timer(WaitFrameCall);
        if(!Check(xrWaitFrame(s.session, &waitInfo, &state), "wait frame")) { Fail("xrWaitFrame failed"); return; }
    }
    XrFrameBeginInfo beginInfo{XR_TYPE_FRAME_BEGIN_INFO};
    if(!Check(xrBeginFrame(s.session, &beginInfo), "begin frame")) { Fail("xrBeginFrame failed"); return; }
    s.frameBegun = true;
    ++s.frames;
    s.displayTime = state.predictedDisplayTime;
    s.shouldRender = state.shouldRender != XR_FALSE;
    XrSpaceLocation head{XR_TYPE_SPACE_LOCATION};
    const XrSpaceLocationFlags valid = XR_SPACE_LOCATION_POSITION_VALID_BIT | XR_SPACE_LOCATION_ORIENTATION_VALID_BIT;
    s.headValid = XR_SUCCEEDED(xrLocateSpace(s.view, s.space, s.displayTime, &head)) && (head.locationFlags & valid) == valid;
    if(s.headValid) s.head = head.pose;
    XrViewLocateInfo locate{XR_TYPE_VIEW_LOCATE_INFO};
    locate.viewConfigurationType = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
    locate.displayTime = s.displayTime;
    locate.space = s.space;
    XrViewState viewState{XR_TYPE_VIEW_STATE};
    uint32_t count = 0;
    s.views[0] = s.views[1] = {XR_TYPE_VIEW};
    const XrViewStateFlags viewValid = XR_VIEW_STATE_POSITION_VALID_BIT | XR_VIEW_STATE_ORIENTATION_VALID_BIT;
    s.viewsValid = XR_SUCCEEDED(xrLocateViews(s.session, &locate, &viewState, 2, &count, s.views)) && count == 2 &&
                   (viewState.viewStateFlags & viewValid) == viewValid;
    if(!s.screenPlaced) PlaceScreen();
    PollRecenterKey();
    panel::Poll(s.lastStereo && s.lastStereo + 1 == s.frames); // in the car in stereo up to the last frame
}

} // namespace

bool Prepare(IUnknown** d3d12Device, IUnknown** d3d12Queue) noexcept {
    if(s.prepared || s.failed) return false;
    if(!PrepareXr() || !PrepareDevices() || !CompileBlit() || !PrepareSession()) {
        Fail("OpenXR or device setup failed");
        return false;
    }
    s.prepared = true;
    s.d3d12.CopyTo(reinterpret_cast<ID3D12Device**>(d3d12Device));
    s.queue.CopyTo(reinterpret_cast<ID3D12CommandQueue**>(d3d12Queue));
    LogFlush();
    return true;
}

ID3D12CommandQueue* MirrorQueue(ID3D12Device* device) noexcept {
    return s.prepared && s.d3d12.Get() == device ? s.queue.Get() : nullptr;
}

void OnPresent(IDirect3DDevice9* device) noexcept {
    if(!s.prepared || s.failed || s.exiting) return;
    PollEvents();
    if(!s.running) return;
    LARGE_INTEGER t0{}, t1{}, t2{};
    QueryPerformanceCounter(&t0);
    if(s.lastExit) s.outside += t0.QuadPart - s.lastExit;
    if(s.frameBegun) EndFrame(device);
    QueryPerformanceCounter(&t1);
    if(!s.failed) BeginFrame();
    QueryPerformanceCounter(&t2);
    s.ending += t1.QuadPart - t0.QuadPart;
    s.waiting += t2.QuadPart - t1.QuadPart;
    s.lastExit = t2.QuadPart;
    if(s.frames && s.frames % 600 == 0) {
        LARGE_INTEGER frequency{};
        QueryPerformanceFrequency(&frequency);
        const double ms = 1000.0 / double(frequency.QuadPart) / 600.0;
        Log("VR: %u XR frames, %u submitted (%u stereo); per frame ms: game %.2f, copy+xrEndFrame %.2f, xrWaitFrame+begin %.2f",
            s.frames, s.copied, s.stereoFrames, s.outside * ms, s.ending * ms, s.waiting * ms);
        const LONGLONG* t = s.stage;
        Log("VR: per frame ms: HUD %.2f, GPU wait %.2f, unwrap %.2f, copy %.2f, swapchain waits %.2f, blits %.2f, desktop mirror %.2f, "
            "xrEndFrame %.2f, xrWaitFrame %.2f", t[HudStage] * ms, t[GpuWait] * ms, t[Unwrap] * ms, t[Submit] * ms, t[ImageWait] * ms,
            t[Blits] * ms, t[Mirror] * ms, t[EndFrameCall] * ms, t[WaitFrameCall] * ms);
        s.outside = s.ending = s.waiting = 0;
        std::fill(std::begin(s.stage), std::end(s.stage), 0);
    }
}

bool GetStereoEyes(IDirect3DDevice9* device, Eye (&eyes)[2]) noexcept {
    if(!s.prepared || s.failed || s.exiting || !s.running || !s.frameBegun || !s.shouldRender || !s.viewsValid) return false;
    if(!EnsureEyes(device)) return false;
    depth_probe::BeginFrame(s.frames, s.stereoFrames);
    if(!s.lastStereo || s.lastStereo + 1 != s.frames || s.recenterRequested) Recenter();
    s.recenterRequested = false;
    s.lastStereo = s.frames;
    const XrQuaternionf inverse = Conjugate(s.reference.orientation);
    float seat[3]; // right, up, forward (metres) in the recentred frame: the launcher's, or the seat panel's
    panel::SeatMetres(seat);
    for(int i = 0; i < 2; ++i) {
        const XrView& view = s.views[i];
        const XrVector3f offset{view.pose.position.x - s.reference.position.x, view.pose.position.y - s.reference.position.y,
                                view.pose.position.z - s.reference.position.z};
        XrPosef relative{Multiply(inverse, view.pose.orientation), Rotate(inverse, offset)};
        relative.position = {relative.position.x + seat[0], relative.position.y + seat[1], relative.position.z - seat[2]};
        Eye& eye = eyes[i];
        eye.target = s.eyes[i].surface.Get();
        eye.depth = s.eyes[i].depth.Get();
        eye.width = s.eyes[i].width;
        eye.height = s.eyes[i].height;
        eye.tanLeft = std::tan(view.fov.angleLeft);
        eye.tanRight = std::tan(view.fov.angleRight);
        eye.tanUp = std::tan(view.fov.angleUp);
        eye.tanDown = std::tan(view.fov.angleDown);
        ViewAdjust(relative, eye.viewAdjust);
    }
    return true;
}

void MarkStereoFrame() noexcept { s.stereoFrame = true; }

void Shutdown() noexcept {
    if(!s.prepared || !s.instance) return;
    s.failed = true; // no further frames
    if(s.fence12) WaitForGpu();
    for(Plane* plane : {&s.screen, &s.eyes[0], &s.eyes[1], &s.hud}) {
        if(plane->swapchain) xrDestroySwapchain(plane->swapchain);
        plane->swapchain = XR_NULL_HANDLE;
    }
    if(s.panelChain) xrDestroySwapchain(s.panelChain);
    s.panelChain = XR_NULL_HANDLE;
    if(s.view) xrDestroySpace(s.view);
    if(s.space) xrDestroySpace(s.space);
    if(s.session) xrDestroySession(s.session);
    xrDestroyInstance(s.instance);
    s.view = s.space = XR_NULL_HANDLE;
    s.session = XR_NULL_HANDLE;
    s.instance = XR_NULL_HANDLE;
    Log("VR: OpenXR shut down after %u frames (%u stereo)", s.frames, s.stereoFrames);
    LogFlush();
}

void OnReset() noexcept {
    if(!s.prepared) return;
    if(s.fence12) WaitForGpu();
    s.mirrorState.Reset();
    for(Plane* plane : {&s.screen, &s.eyes[0], &s.eyes[1], &s.hud}) ReleasePlane(*plane);
    Log("VR: released device resources before Reset");
}

} // namespace rf1vr::vr
