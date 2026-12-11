#include "stereo.h"
#include "apps.h"
#include "seat_panel.h"
#include "scene_lighting.h"
#include "depth_effects.h"
#include "depth_probe.h"
#include "depth_scene.h"
#include "filters.h"
#include "neural.h"
#include "vr_screen.h"
#include <MinHook.h>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <algorithm>
#include <iterator>
#include <vector>
#include <wrl/client.h>

using Microsoft::WRL::ComPtr;

// Addresses are Steam 1.255's; the 2007 build's engine is the same code at other addresses (kSceneRender,
// build::kGlobals), so the view offsets below hold for both.
//
// rFactor draws the 3D world once per frame through Scene::Render (0x61C850, __thiscall on the
// main scene [0x77A990], one int argument, ret 4), called from Render::Frame (0x49AAD0). Inside,
// each camera of the scene goes through 0x61C430: view update (0x5FCB40), shadow-caster views,
// then the main pass (sky 1..10000, world 0.075..1500 in the cockpit). The HUD follows in its own
// BeginScene/EndScene after Scene::Render returns. Calling Scene::Render twice per frame gives
// identical images (Gate 4).
//
// Per eye, this module changes three things, only for the main camera (the non-shadow view,
// flag 0x8000 clear, whose viewport is the back buffer) and only inside the eye pass:
//   - View matrix (view +0x170, floats from +0x174, row vectors): at each 0x5FCB40 update that
//     rebuilds the camera (bit 2), V becomes V * eye.viewAdjust, so the derived camera matrix
//     (+0x248), frustum planes and view-projection carry the eye. V keeps the eye until that eye's
//     Scene::Render returns: draws read it as it is, the fixed-function VIEW transform (the race
//     groove, RACEGROOVE.TGA, 0x62A9F3), the shaders' view (c16) and camera position (c8). Restored
//     after each update instead, they followed the game's camera, not the head: the groove floated
//     in the view as a grey ringed "road" once the head turned or tilted.
//   - Culling: the FOV setter 0x5FCE20 keeps six camera-space frustum planes at view +0xB0 (left,
//     right, top, bottom, near, far; 16 bytes each, outward normals, d = 0 for the sides), which
//     bit 2 transforms into world planes (+0x110, via D3DXPlaneTransform at 0x5F96D0). Around the
//     same updates the four side planes become the eye's own asymmetric ones. Before the planes,
//     culls (0x604A60, 0x60C750) test a bounding sphere of the frustum: centre +0x4C (camera space,
//     placed in the world at +0x58 by bit 2), radius +0xA0, read at cull time. The radius is raised
//     to cover the eye's frustum for the whole eye pass and restored after it.
//   - Projection (0x5FA0A0 output): the x/y terms (_11, _22, _31, _32) come from the eye's field
//     of view, the depth terms stay the game's (far, and the sky's flag 0x800 rewrite) except the
//     near clip of the world pass (near/far at view +0x24/+0x28: 0.175..1500 in the cockpit), which
//     comes nearer (RF1VR_NEAR_CM, default 5 cm): a head leaning towards the door or a pillar saw
//     through the car. The near culling plane (the fifth at +0xB0: 0, 0, -1, near) comes with it.
//   - Shadows (RF1VR_SHADOWS_ONCE, default on): 0x61C430 draws the shadow maps (0x606760 per caster)
//     between the camera's 0x5FCB40 updates with bits 6 and 0x118, when view flag 0x40 is set. In
//     the second eye that flag is cleared over that span, so the first eye's shadow maps are reused.
//   - Rear-view mirror (RF1VR_REARVIEW_ONCE, default on): the cockpit mirrors sample one texture,
//     MIRROR.BMP, drawn by the scene view "REARVIEW" from the game's own head position. 0x61C430
//     skips a view (its callback and passes, not its children) while flag 0x8 is clear, so that
//     flag is cleared for the second eye's Scene::Render and the second eye reuses the texture.
//   - Render target, depth buffer and viewport: when the game sets its back buffer or main depth
//     buffer, the eye's target and depth go in instead, and viewports are scaled to the eye size.
// VR runs only in the cockpit: state 5 ([0x779A0C]) with the monitor page closed ([0x855E40]).
// The back buffer then receives only the HUD; it is cleared to transparent first.
namespace rf1vr::stereo {
namespace {

using SceneRenderFn = void(__fastcall*)(void*, void*, int);
SceneRenderFn realSceneRender{};
// push ebx; push ebp; push esi; mov esi,ecx; mov ecx,[video object]
constexpr build::Site kSceneRender[build::Count] = {
    {0x61C850, "53 55 56 8B F1 8B 0D 78 1C B7 00"},
    {0x5C8D10, "53 55 56 8B F1 8B 0D E0 34 AE 00"},
};
const build::Globals* globals{};

constexpr float kIpd = 0.064f;   // harness mode 2

int eye = -1;                    // eye being drawn, -1 outside the eye pass
bool vrPass = false;             // eyes from OpenXR (otherwise the harness)
vr::Eye vrEyes[2];
IDirect3DSurface9* passBack{};   // the game's back buffer during the pass, and the depth bound when it began (not referenced)
IDirect3DSurface9* passDepth{};
IDirect3DSurface9* mainDepth{};  // the game's back-buffer-sized depth buffer, once seen in this pass (not referenced)
bool mainDepthLogged = false;
bool targetIsEye = false;
UINT backWidth = 0, backHeight = 0;
BYTE* savedView{};               // view whose matrix and side planes are adjusted, and their originals
float savedMatrix[16]{};
BYTE* keptView{};                // VR: the main camera whose V holds the eye until the eye's Scene::Render returns,
float baseMatrix[16]{};          // the game's own V and the eye's V written in its place
float keptMatrix[16]{};
unsigned keptPasses = 0;
float savedPlanes[20]{};          // left, right, top, bottom and near
unsigned nearProjections = 0;
struct SavedRadius { BYTE* view; float radius; };
SavedRadius savedRadii[4]{};     // frustum sphere radii raised for the eye pass
int savedRadiusCount = 0;
BYTE* shadowView{};              // main camera whose shadow pass is skipped in the second eye
unsigned skippedShadowPasses = 0;
BYTE* rearView{};                // the game's REARVIEW view during the eye pass, if enabled
float rearProjection[16]{};      // current rear update only, cleared by AfterViewUpdate
unsigned rearUpdates[2]{}, rearFrames = 0, skippedRearPasses = 0;
unsigned stereoFrames = 0, adjustedUpdates = 0, adjustedProjections = 0;

DepthScene eyeScenes[2];
struct DesktopScene {
    IDirect3DDevice9* device{};
    ComPtr<IDirect3DSurface9> back, depth;
    D3DSURFACE_DESC desc{};
    DepthScene world;
};
DesktopScene* desktop{}; // only during the main desktop Scene::Render
bool skyPass{};

// Harness.
IDirect3DSurface9* testEyes[2]{};
unsigned doubledFrames = 0;

bool IsMainCamera(const BYTE* view) {
    const unsigned flags = *reinterpret_cast<const unsigned*>(view);
    const int width = *reinterpret_cast<const int*>(view + 0x7C);
    const int height = *reinterpret_cast<const int*>(view + 0x80);
    return !(flags & 0x8000) && unsigned(width) == backWidth && unsigned(height) == backHeight;
}

bool InCockpit() {
    return *reinterpret_cast<const int*>(globals->gameState) == 5 && *reinterpret_cast<const BYTE*>(globals->monitorUp) == 0;
}

void MultiplyRows(const float* a, const float* b, float* out) {
    for(int r = 0; r < 4; ++r)
        for(int c = 0; c < 4; ++c)
            out[r * 4 + c] = a[r * 4] * b[c] + a[r * 4 + 1] * b[4 + c] + a[r * 4 + 2] * b[8 + c] + a[r * 4 + 3] * b[12 + c];
}

// Gives the main camera its own V back after an eye (unless the game wrote another one meanwhile).
void RestoreKeptView() {
    if(!keptView) return;
    auto matrix = reinterpret_cast<float*>(keptView + 0x174);
    if(memcmp(matrix, keptMatrix, sizeof keptMatrix) == 0) memcpy(matrix, baseMatrix, sizeof baseMatrix);
    keptView = nullptr;
}

// Scene views live in the scene's list at +0x1AC; each view has a name at +4 and child views in
// the list at +0x338. A list starts with its first node, a node is {view, next}. The game's own
// FindView (0x5FD730) moves the lists' iteration cursors (+8), so they are walked read-only here.
BYTE* FindView(const BYTE* list, const char* name, int depth = 0) {
    struct Node { BYTE* view; const Node* next; };
    unsigned count = 0;
    for(auto node = *reinterpret_cast<const Node* const*>(list); node && count < 256; node = node->next, ++count) {
        BYTE* view = node->view;
        if(!view) continue;
        if(_strnicmp(reinterpret_cast<const char*>(view + 4), name, 32) == 0) return view;
        if(depth < 4)
            if(BYTE* child = FindView(view + 0x338, name, depth + 1)) return child;
    }
    return nullptr;
}

// ---- VR eye pass ----
void RenderVrEyes(IDirect3DDevice9* device, void* scene, void* edx, int arg) {
    IDirect3DSurface9 *back{}, *target{}, *depth{};
    device->GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO, &back);
    device->GetRenderTarget(0, &target);
    device->GetDepthStencilSurface(&depth);
    D3DVIEWPORT9 viewport{};
    device->GetViewport(&viewport);
    D3DSURFACE_DESC desc{};
    if(back) back->GetDesc(&desc);
    backWidth = desc.Width;
    backHeight = desc.Height;
    passBack = back;
    passDepth = depth;
    vrPass = true;
    rearView = FindView(static_cast<const BYTE*>(scene) + 0x1AC, "REARVIEW");
    auto rearFlags = rearView ? reinterpret_cast<unsigned*>(rearView) : nullptr;
    if(rearFlags && !(*rearFlags & 8)) { // mirrors off
        rearView = nullptr;
        rearFlags = nullptr;
    }
    for(int index = 0; index < 2; ++index) {
        eye = index;
        rearProjection[0] = 0;
        eyeScenes[index] = {};
        device->SetRenderTarget(0, vrEyes[index].target);
        device->SetDepthStencilSurface(vrEyes[index].depth);
        const bool skipRear = index == 1 && rearFlags && GetConfig().rearviewOnce;
        if(skipRear) {
            *rearFlags &= ~8u;
            if(++skippedRearPasses == 1)
                Log("stereo: second eye reuses the first eye's rear-view mirror (view %p, target %08x)", rearView,
                    *reinterpret_cast<const unsigned*>(rearView + 0x318));
        }
        lighting::Begin(device,index,vrEyes[index].target);
        realSceneRender(scene, edx, arg);
        lighting::End();
        depth_effects::FinishRear(device, index, skipRear);
        if(depth_effects::Enabled() && eyeScenes[index].Projection())
            depth_effects::Camera(index,keptView == eyeScenes[index].camera ? keptMatrix : nullptr,baseMatrix);
        RestoreKeptView();
        if(skipRear) *rearFlags |= 8;
    }
    if(rearView && ++rearFrames == 300)
        Log("stereo: rear-view camera updates over 300 VR frames: left eye %u, right eye %u", rearUpdates[0], rearUpdates[1]);
    rearView = nullptr;
    eye = -1;
    vrPass = false;
    targetIsEye = false;
    passBack = passDepth = mainDepth = nullptr;
    for(int i = 0; i < savedRadiusCount; ++i)
        *reinterpret_cast<float*>(savedRadii[i].view + 0xA0) = savedRadii[i].radius;
    savedRadiusCount = 0;
    if(shadowView) { // the game skipped its bits-0x118 update (should not happen)
        *reinterpret_cast<unsigned*>(shadowView) |= 0x40;
        shadowView = nullptr;
    }
    // The HUD is drawn into the back buffer next; the skipped mono pass would have cleared it.
    device->SetRenderTarget(0, back);
    device->SetDepthStencilSurface(depth);
    device->Clear(0, nullptr, D3DCLEAR_TARGET | (depth ? D3DCLEAR_ZBUFFER : 0), 0, 1.0f, 0);
    device->SetRenderTarget(0, target);
    device->SetViewport(&viewport);
    for(IDirect3DSurface9* surface : {back, target, depth})
        if(surface) surface->Release();
    vr::MarkStereoFrame();
    if(++stereoFrames == 1)
        Log("stereo: first VR eye pass (%ux%u eyes, fov tan L %.3f R %.3f U %.3f D %.3f; back buffer %ux%u)", vrEyes[0].width,
            vrEyes[0].height, vrEyes[0].tanLeft, vrEyes[0].tanRight, vrEyes[0].tanUp, vrEyes[0].tanDown, backWidth, backHeight);
}

// ---- Gates 4-5 harness ----
bool EnsureTestEyes(IDirect3DDevice9* device, IDirect3DSurface9* back) {
    D3DSURFACE_DESC desc{};
    back->GetDesc(&desc);
    if(testEyes[0] && desc.Width == backWidth && desc.Height == backHeight) return true;
    for(auto*& surface : testEyes)
        if(surface) { surface->Release(); surface = nullptr; }
    backWidth = desc.Width;
    backHeight = desc.Height;
    for(auto*& surface : testEyes)
        if(FAILED(device->CreateRenderTarget(desc.Width, desc.Height, desc.Format, D3DMULTISAMPLE_NONE, 0, FALSE, &surface,
                                             nullptr))) {
            Log("stereo test: could not create %ux%u eye targets", desc.Width, desc.Height);
            return false;
        }
    Log("stereo test: mode %u, eye targets %ux%u fmt %d", GetConfig().stereoTest, desc.Width, desc.Height, desc.Format);
    return true;
}

void CopyBack(IDirect3DDevice9* device, int index) {
    IDirect3DSurface9* back = nullptr;
    if(FAILED(device->GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO, &back))) return;
    if(EnsureTestEyes(device, back)) device->StretchRect(back, nullptr, testEyes[index], nullptr, D3DTEXF_NONE);
    back->Release();
}

void RenderTestEyes(IDirect3DDevice9* device, void* scene, void* edx, int arg) {
    IDirect3DSurface9* back = nullptr;
    if(SUCCEEDED(device->GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO, &back))) {
        EnsureTestEyes(device, back);
        back->Release();
    }
    for(int index = 0; index < 2; ++index) {
        eye = index;
        realSceneRender(scene, edx, arg);
        eye = -1;
        CopyBack(device, index);
    }
    if(++doubledFrames == 1) Log("stereo test: first doubled scene render");
}

// The depth bound on entry may belong to a gauge or mirror texture. Keep the one
// paired with the back buffer at the world clear, even if the game later unbinds it.
bool DesktopClear() {
    DesktopScene& d = *desktop;
    ComPtr<IDirect3DSurface9> target;
    if(FAILED(d.device->GetRenderTarget(0, &target)) || target.Get() != d.back.Get()) return false;
    D3DSURFACE_DESC desc{};
    D3DVIEWPORT9 viewport{};
    if(d.depth || FAILED(d.device->GetDepthStencilSurface(&d.depth)) || !d.depth ||
       FAILED(d.depth->GetDesc(&desc)) || desc.Width != d.desc.Width || desc.Height != d.desc.Height ||
       desc.MultiSampleType != d.desc.MultiSampleType || desc.MultiSampleQuality != d.desc.MultiSampleQuality ||
       FAILED(d.device->GetViewport(&viewport)) || viewport.X || viewport.Y || viewport.Width != desc.Width ||
       viewport.Height != desc.Height || viewport.MinZ != 0 || viewport.MaxZ != 1)
        d.world.invalid = true;
    return true;
}

void RenderDesktopWorld(IDirect3DDevice9* device, void* scene, void* edx, int arg) {
    DesktopScene d{device};
    if(SUCCEEDED(device->GetBackBuffer(0, 0, D3DBACKBUFFER_TYPE_MONO, &d.back)) && SUCCEEDED(d.back->GetDesc(&d.desc))) {
        backWidth = d.desc.Width;
        backHeight = d.desc.Height;
        desktop = &d;
        rearProjection[0] = 0;
        if(Effects().materials && Effects().sceneReflections && depth_effects::Enabled())
            rearView = FindView(static_cast<const BYTE*>(scene) + 0x1AC, "REARVIEW");
        lighting::Begin(device,-1,d.back.Get());
    }
    realSceneRender(scene, edx, arg);
    lighting::End();
    depth_effects::FinishRear(device, 0, false);
    rearView = nullptr;
    desktop = nullptr;
    const bool depth = depth_effects::Enabled() && d.depth && d.world.Projection();
    if(depth) depth_effects::Camera(0,reinterpret_cast<const float*>(static_cast<const BYTE*>(d.world.camera)+0x174),
                                    keptView && keptView == d.world.camera ? baseMatrix : nullptr);
    RestoreKeptView();
    if(!depth) return;
    ComPtr<IDirect3DSurface9> saved;
    const HRESULT hr = device->GetDepthStencilSurface(&saved);
    if(FAILED(hr) && hr != D3DERR_NOTFOUND) return;
    const bool bound = saved.Get() == d.depth.Get();
    if(bound && FAILED(device->SetDepthStencilSurface(nullptr))) return;
    depth_effects::Desktop(device, hdr::DesktopInput(d.back.Get()), d.depth.Get(), d.world.Projection());
    if(bound && FAILED(device->SetDepthStencilSurface(saved.Get()))) Log("depth: failed to restore desktop depth surface");
}

void __fastcall HookSceneRender(void* scene, void* edx, int arg) {
    IDirect3DDevice9* device = ObservedDevice();
    if(eye >= 0 || desktop || !device || scene != *reinterpret_cast<void* const*>(globals->scene)) {
        realSceneRender(scene, edx, arg);
        return;
    }
    const bool cockpit = InCockpit();
    if(cockpit && !GetConfig().stereoTest) filters::Update();
    LARGE_INTEGER start{}, end{};
    QueryPerformanceCounter(&start);
    if(GetConfig().vr && cockpit && vr::GetStereoEyes(device, vrEyes)) {
        RenderVrEyes(device, scene, edx, arg);
    } else if(GetConfig().stereoTest) {
        RenderTestEyes(device, scene, edx, arg);
    } else {
        if(cockpit && !GetConfig().vr && (depth_effects::Enabled() || lighting::Requested()))
            RenderDesktopWorld(device, scene, edx, arg);
        else realSceneRender(scene, edx, arg);
        // The game's next scene draws the HUD. Leave it and the monitor/menu untouched.
        if(!GetConfig().vr && cockpit) {
            hdr::Resolve(device,0);
            if(neural::Enabled()) neural::Desktop(device);
            if(filters::Enabled()) filters::Desktop(device);
            if(GetConfig().appsEdge) apps::BeginHud(device);
        }
    }
    QueryPerformanceCounter(&end);
    AddSceneTicks(end.QuadPart - start.QuadPart);
}

bool ReadSurface(IDirect3DDevice9* device, IDirect3DSurface9* surface, std::vector<uint32_t>& pixels) {
    IDirect3DSurface9* copy = nullptr;
    bool ok = SUCCEEDED(device->CreateOffscreenPlainSurface(backWidth, backHeight, D3DFMT_A8R8G8B8, D3DPOOL_SYSTEMMEM, &copy,
                                                            nullptr)) &&
              SUCCEEDED(device->GetRenderTargetData(surface, copy));
    D3DLOCKED_RECT locked{};
    if(ok && SUCCEEDED(copy->LockRect(&locked, nullptr, D3DLOCK_READONLY))) {
        pixels.resize(size_t(backWidth) * backHeight);
        for(UINT y = 0; y < backHeight; ++y)
            memcpy(&pixels[size_t(y) * backWidth], static_cast<const BYTE*>(locked.pBits) + size_t(y) * locked.Pitch,
                   backWidth * 4);
        copy->UnlockRect();
    } else {
        ok = false;
    }
    if(copy) copy->Release();
    return ok;
}

bool WriteBmp(const wchar_t* path, const std::vector<uint32_t>& pixels) {
    BITMAPFILEHEADER file{};
    BITMAPINFOHEADER info{};
    info.biSize = sizeof info;
    info.biWidth = LONG(backWidth);
    info.biHeight = -LONG(backHeight);
    info.biPlanes = 1;
    info.biBitCount = 32;
    info.biCompression = BI_RGB;
    file.bfType = 0x4D42;
    file.bfOffBits = sizeof file + sizeof info;
    file.bfSize = file.bfOffBits + DWORD(pixels.size() * 4);
    HANDLE handle = CreateFileW(path, GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if(handle == INVALID_HANDLE_VALUE) return false;
    DWORD written = 0;
    const bool ok = WriteFile(handle, &file, sizeof file, &written, nullptr) &&
                    WriteFile(handle, &info, sizeof info, &written, nullptr) &&
                    WriteFile(handle, pixels.data(), DWORD(pixels.size() * 4), &written, nullptr);
    CloseHandle(handle);
    return ok;
}

// Frustum sphere radius (view +0xA0) large enough for the eye: the farthest frustum corner from
// the sphere's centre, never below the game's own radius.
void RaiseRadius(BYTE* view, const vr::Eye& e) {
    auto radius = reinterpret_cast<float*>(view + 0xA0);
    int slot = 0;
    while(slot < savedRadiusCount && savedRadii[slot].view != view) ++slot;
    if(slot == savedRadiusCount) {
        if(slot == int(std::size(savedRadii))) return;
        savedRadii[slot] = {view, *radius};
        ++savedRadiusCount;
    }
    const auto centre = reinterpret_cast<const float*>(view + 0x4C);
    float depths[2] = {*reinterpret_cast<const float*>(view + 0x24), *reinterpret_cast<const float*>(view + 0x28)};
    if(depths[0] < 0.5f) depths[0] = (std::min)(depths[0], GetConfig().nearClip); // the world pass's nearer clip
    float farthest = 0;
    for(float d : depths)
        for(float x : {e.tanLeft * d, e.tanRight * d})
            for(float y : {e.tanDown * d, e.tanUp * d}) {
                const float dx = x - centre[0], dy = y - centre[1], dz = d - centre[2];
                farthest = (std::max)(farthest, dx * dx + dy * dy + dz * dz);
            }
    *radius = (std::max)(savedRadii[slot].radius, std::sqrt(farthest));
}

bool AdjustsView(const BYTE* view, unsigned bits) {
    return eye >= 0 && (bits & 2) && (vrPass || GetConfig().stereoTest == 2) && IsMainCamera(view);
}

} // namespace

bool Cockpit() noexcept { return globals && InCockpit(); }

void Install() noexcept {
    const build::Site* site = ForBuild(kSceneRender);
    globals = ForBuild(build::kGlobals);
    if(!site || (!GetConfig().stereoTest && !GetConfig().vr && !filters::Required() && !neural::Enabled() &&
                 !depth_effects::Enabled() && !lighting::Requested())) return;
    if(!GetConfig().vr && (lighting::Requested() || depth_effects::Enabled() ||
                           (GetConfig().on12 && filters::CanSwitch()))) InstallViewWatch();
    const auto target = reinterpret_cast<void*>(site->at);
    MH_STATUS status = globals->scene && build::Matches(*site)
                           ? MH_CreateHook(target, reinterpret_cast<void*>(&HookSceneRender),
                                           reinterpret_cast<void**>(&realSceneRender))
                           : MH_ERROR_UNSUPPORTED_FUNCTION;
    if(status == MH_OK) status = MH_EnableHook(target);
    Log("stereo: Scene::Render hook at %08x: %s", unsigned(site->at), status == MH_OK ? "ok" : MH_StatusToString(status));
}

void BeforeViewUpdate(BYTE* view, unsigned bits) noexcept {
    if(vrPass && view == rearView && (bits & 2) && eye >= 0) ++rearUpdates[eye];
    if(vrPass && eye == 1 && GetConfig().shadowsOnce) {
        auto flags = reinterpret_cast<unsigned*>(view);
        if(bits == 6 && !shadowView && (*flags & 0x40) && IsMainCamera(view)) {
            *flags &= ~0x40u;
            shadowView = view;
            if(++skippedShadowPasses == 1) Log("stereo: second eye reuses the first eye's shadow maps (view %p)", view);
        } else if(bits == 0x118 && view == shadowView) {
            *flags |= 0x40;
            shadowView = nullptr;
        }
    }
    if(desktop && GetConfig().appsEdge && (bits & 2) && IsMainCamera(view) && view != rearView) {
        float seat[3];
        panel::SeatMetres(seat);
        if(!seat[0] && !seat[1] && !seat[2]) return;
        auto matrix = reinterpret_cast<float*>(view + 0x174);
        if(keptView == view && !memcmp(matrix, keptMatrix, sizeof keptMatrix)) return;
        RestoreKeptView();
        keptView = view;
        memcpy(baseMatrix, matrix, sizeof baseMatrix);
        for(int i = 0; i < 3; ++i) matrix[12+i] -= seat[i];
        memcpy(keptMatrix, matrix, sizeof keptMatrix);
        return;
    }
    if(!AdjustsView(view, bits)) return;
    auto matrix = reinterpret_cast<float*>(view + 0x174);
    memcpy(savedMatrix, matrix, sizeof savedMatrix);
    savedView = view;
    if(vrPass) {
        const vr::Eye& e = vrEyes[eye];
        // V may still hold this eye from an earlier update of the pass: adjust the game's own V again,
        // not the eye's. A V the game wrote since then is its new own one.
        if(view != keptView || memcmp(matrix, keptMatrix, sizeof keptMatrix) != 0) {
            if(keptView && keptView != view) RestoreKeptView();
            memcpy(baseMatrix, matrix, sizeof baseMatrix);
            keptView = view;
        }
        MultiplyRows(baseMatrix, e.viewAdjust, keptMatrix);
        memcpy(matrix, keptMatrix, sizeof keptMatrix);
        if(++keptPasses == 1) Log("stereo: the main camera's view matrix keeps the eye for the whole eye pass (view %p)", view);
        auto planes = reinterpret_cast<float*>(view + 0xB0);
        memcpy(savedPlanes, planes, sizeof savedPlanes);
        auto plane = [&](int index, float a, float b, float c) {
            const float length = std::sqrt(a * a + b * b + c * c);
            planes[index * 4] = a / length;
            planes[index * 4 + 1] = b / length;
            planes[index * 4 + 2] = c / length;
            planes[index * 4 + 3] = 0;
        };
        plane(0, -1, 0, e.tanLeft);   // left: contains (tanLeft, 0, 1), inside where a*x + c*z <= 0
        plane(1, 1, 0, -e.tanRight);  // right
        plane(2, 0, 1, -e.tanUp);     // top
        plane(3, 0, -1, e.tanDown);   // bottom
        if(float& nearD = planes[19]; nearD > GetConfig().nearClip && nearD < 0.5f) nearD = GetConfig().nearClip; // world pass
        RaiseRadius(view, e);
    } else {
        matrix[12] -= (eye == 0 ? -0.5f : 0.5f) * kIpd; // camera moves +/- IPD/2 along its right vector
    }
}

void AfterViewUpdate(BYTE* view, unsigned bits) noexcept {
    // REARVIEW's 0x118 binds the target. The non-sky 0x106 restores the
    // mirrored world projection before the track and cars are drawn.
    if(rearView && view == rearView) {
        if(bits == 0x106 && rearProjection[0] < 0 && (*reinterpret_cast<const unsigned*>(view) & 0x8808) == 8) {
            const auto* extent = reinterpret_cast<const UINT*>(view + 0x7C);
            depth_effects::ObserveRear(ObservedDevice(), extent[0], extent[1],
                                       reinterpret_cast<const float*>(view + 0x174), rearProjection);
        }
        rearProjection[0] = 0;
    }
    if(!savedView || savedView != view) return;
    if(++adjustedUpdates <= 2) { // camera position of each eye, from the rebuilt camera matrix
        const auto w = reinterpret_cast<const float*>(view + 0x24C);
        Log("stereo: eye %d camera, view %p bits %x right (%.3f %.3f %.3f) pos (%.4f %.4f %.4f), cull radius %.1f", eye, view,
            bits, w[0], w[1], w[2], w[12], w[13], w[14], *reinterpret_cast<const float*>(view + 0xA0));
    }
    if(vrPass) memcpy(view + 0xB0, savedPlanes, sizeof savedPlanes); // V keeps the eye (RestoreKeptView)
    else memcpy(view + 0x174, savedMatrix, sizeof savedMatrix);
    savedView = nullptr;
}

void AfterBuildProjection(BYTE* view, float* m) noexcept {
    if(rearView && view == rearView && m && Effects().materials && Effects().sceneReflections && depth_effects::Enabled()) {
        // The game requests D3DCREATE_PUREDEVICE. Read the matrices already
        // available in the camera hooks instead of querying GetTransform.
        if(*reinterpret_cast<const unsigned*>(view) & 0x800) rearProjection[0] = 0;
        else std::memcpy(rearProjection, m, sizeof rearProjection);
        return;
    }
    if((!desktop && (eye < 0 || !vrPass)) || !m || !IsMainCamera(view)) return;
    const bool sky = (*reinterpret_cast<const unsigned*>(view) & 0x800) != 0;
    skyPass = sky;
    const float zn = *reinterpret_cast<const float*>(view + 0x24), zf = *reinterpret_cast<const float*>(view + 0x28);
    if(desktop) {
        if(!sky) desktop->world.World(view, m, zn, zf, zn);
        return;
    }
    const vr::Eye& e = vrEyes[eye];
    if(++adjustedProjections <= 2)
        Log("stereo: eye %d projection, view %p flags %08x game m00 %.4f m11 %.4f m20 %.4f m21 %.4f m22 %.4f m32 %.4f", eye, view,
            *reinterpret_cast<const unsigned*>(view), m[0], m[5], m[8], m[9], m[10], m[14]);
    m[0] = 2 / (e.tanRight - e.tanLeft);
    m[5] = 2 / (e.tanUp - e.tanDown);
    m[8] = (e.tanLeft + e.tanRight) / (e.tanLeft - e.tanRight);
    m[9] = (e.tanUp + e.tanDown) / (e.tanDown - e.tanUp);
    // World pass (not the sky's 1..10000 with its flag 0x800 rewrite): nearer clip, same far.
    const float n = GetConfig().nearClip;
    if(!sky && zn > n && zn < 0.5f && zf > zn) {
        m[10] = zf / (zf - n);
        m[14] = -n * zf / (zf - n);
        if(++nearProjections == 1) Log("stereo: near clip of the cockpit view %.3f -> %.3f m (far %.0f m)", zn, n, zf);
    }
    if(!sky && (depth_effects::Enabled() || lighting::activeDevice))
        eyeScenes[eye].World(view, m, zn, zf, std::min(zn, n));
    depth_probe::Projection(eye, m, sky, zn, zf);
}

const float* EyeProjection(int index) noexcept {
    return index >= 0 && index < 2 ? eyeScenes[index].Projection() : nullptr;
}

bool WorldOrigin(float* origin) noexcept {
    if(!desktop && (!vrPass || eye < 0)) return false;
    const auto& world = desktop ? desktop->world : eyeScenes[eye];
    return world.Projection() && CameraOrigin(reinterpret_cast<const float*>(
        static_cast<const BYTE*>(world.camera) + 0x174),origin);
}

bool WorldTarget(IDirect3DDevice9* device) noexcept {
    if(skyPass || (!desktop && (!vrPass || eye < 0))) return false;
    const auto& world = desktop ? desktop->world : eyeScenes[eye];
    if(!world.Projection()) return false;
    const auto* target = desktop ? desktop->back.Get() : vrEyes[eye].target;
    const auto* depth = desktop ? desktop->depth.Get() : vrEyes[eye].depth;
    ComPtr<IDirect3DSurface9> rt, ds;
    D3DVIEWPORT9 vp{};
    return depth && SUCCEEDED(device->GetRenderTarget(0, &rt)) && (rt.Get() == target || hdr::IsLayer(rt.Get())) &&
        SUCCEEDED(device->GetDepthStencilSurface(&ds)) && ds.Get() == depth &&
        SUCCEEDED(device->GetViewport(&vp)) && !vp.X && !vp.Y && vp.MinZ == 0 && vp.MaxZ == 1 &&
        vp.Width == (desktop ? backWidth : vrEyes[eye].width) &&
        vp.Height == (desktop ? backHeight : vrEyes[eye].height);
}

IDirect3DSurface9* FilterRenderTarget(DWORD index, IDirect3DSurface9* surface) noexcept {
    if(index != 0 || eye < 0 || !vrPass) return surface;
    if(surface && surface == passBack) surface = vrEyes[eye].target;
    targetIsEye = surface && (surface == vrEyes[eye].target || hdr::IsLayer(surface));
    return surface;
}

// The game's main depth buffer is the one it pairs with its back buffer: back-buffer sized, set while the
// eye's target stands in for the back buffer. (The depth bound when Scene::Render begins can be another:
// cars with display gauges, RF302 for one, draw them into small textures without depth just before.)
IDirect3DSurface9* FilterDepth(IDirect3DSurface9* surface) noexcept {
    if(eye < 0 || !vrPass || !surface) return surface;
    if(surface != mainDepth) {
        D3DSURFACE_DESC desc{};
        if(!targetIsEye || FAILED(surface->GetDesc(&desc)) || desc.Width != backWidth || desc.Height != backHeight) return surface;
        mainDepth = surface;
        if(!mainDepthLogged) {
            mainDepthLogged = true;
            Log("stereo: main depth buffer %p (%ux%u fmt %d) -> eye depth; depth bound at the pass start %p", surface, desc.Width,
                desc.Height, desc.Format, passDepth);
        }
    }
    return vrEyes[eye].depth;
}

const D3DVIEWPORT9* FilterViewport(const D3DVIEWPORT9* viewport, D3DVIEWPORT9& scratch) noexcept {
    if(eye < 0 || !vrPass || !targetIsEye || !viewport || !backWidth || !backHeight) return viewport;
    const vr::Eye& e = vrEyes[eye];
    scratch = *viewport;
    scratch.X = DWORD(std::lround(double(viewport->X) * e.width / backWidth));
    scratch.Y = DWORD(std::lround(double(viewport->Y) * e.height / backHeight));
    scratch.Width = (std::min)(DWORD(std::lround(double(viewport->Width) * e.width / backWidth)), e.width - scratch.X);
    scratch.Height = (std::min)(DWORD(std::lround(double(viewport->Height) * e.height / backHeight)), e.height - scratch.Y);
    if(scratch.Width == e.width && scratch.Height == e.height && (scratch.MinZ != 0 || scratch.MaxZ != 1))
        eyeScenes[eye].invalid = true;
    depth_probe::Viewport(eye, scratch);
    return &scratch;
}

// The world pass clears its viewport rectangle (back buffer coordinates); scaled like viewports.
const D3DRECT* FilterClearRects(DWORD count, const D3DRECT* rects, D3DRECT (&scratch)[8], DWORD flags, float z) noexcept {
    const bool eyeClear = eye >= 0 && vrPass && targetIsEye && (flags & D3DCLEAR_ZBUFFER);
    if(eyeClear) depth_probe::Clear(eye, count, z);
    if((eyeClear && (depth_effects::Enabled() || lighting::activeDevice)) ||
       (desktop && (flags & D3DCLEAR_ZBUFFER) && DesktopClear())) {
        DepthScene& scene = desktop ? desktop->world : eyeScenes[eye];
        const bool full = !count || (count == 1 && rects && !rects[0].x1 && !rects[0].y1 &&
                                     rects[0].x2 == LONG(backWidth) && rects[0].y2 == LONG(backHeight));
        if(scene.cleared || z != 1 || !full) scene.invalid = true;
        scene.cleared = true;
    }
    if(eye < 0 || !vrPass || !targetIsEye || !rects || !count || !backWidth || !backHeight) return rects;
    if(count > std::size(scratch)) return nullptr; // clear the whole eye rather than a corner
    const vr::Eye& e = vrEyes[eye];
    auto scale = [](LONG value, UINT to, UINT from) { return LONG(std::lround(double(value) * to / from)); };
    for(DWORD i = 0; i < count; ++i)
        scratch[i] = {scale(rects[i].x1, e.width, backWidth), scale(rects[i].y1, e.height, backHeight),
                      scale(rects[i].x2, e.width, backWidth), scale(rects[i].y2, e.height, backHeight)};
    return scratch;
}

void OnReset() noexcept {
    eyeScenes[0] = eyeScenes[1] = {};
    for(auto*& surface : testEyes)
        if(surface) { surface->Release(); surface = nullptr; }
    backWidth = backHeight = 0;
}

void OnTimedShot(IDirect3DDevice9* device, unsigned frameNumber) noexcept {
    if(!GetConfig().stereoTest || !testEyes[0] || !testEyes[1]) return;
    std::vector<uint32_t> left, right;
    if(!ReadSurface(device, testEyes[0], left) || !ReadSurface(device, testEyes[1], right)) {
        Log("stereo test: could not read the eye targets");
        return;
    }
    size_t differing = 0;
    int worst = 0;
    double sum = 0;
    for(size_t i = 0; i < left.size(); ++i) {
        if((left[i] & 0xFFFFFF) == (right[i] & 0xFFFFFF)) continue;
        ++differing;
        for(int shift = 0; shift < 24; shift += 8) {
            const int d = std::abs(int((left[i] >> shift) & 0xFF) - int((right[i] >> shift) & 0xFF));
            worst = (std::max)(worst, d);
            sum += d;
        }
    }
    wchar_t path[2][MAX_PATH]{};
    swprintf_s(path[0], L"%s\\eye-f%05u-left.bmp", GetConfig().logDir, frameNumber);
    swprintf_s(path[1], L"%s\\eye-f%05u-right.bmp", GetConfig().logDir, frameNumber);
    const bool saved = WriteBmp(path[0], left) && WriteBmp(path[1], right);
    Log("stereo test f%u (mode %u, %u doubled frames): eyes differ in %zu of %zu pixels (%.3f%%), worst channel %d, "
        "mean |d| %.2f; images %s",
        frameNumber, GetConfig().stereoTest, doubledFrames, differing, left.size(), 100.0 * differing / left.size(), worst,
        differing ? sum / (3.0 * differing) : 0.0, saved ? "saved" : "NOT saved");
}

} // namespace rf1vr::stereo
