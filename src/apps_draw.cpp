#include "apps.h"
#include "desktop_mirror.h"
#include "seat_panel.h"
#include "scene_DesktopHud.h"
#include <algorithm>
#include <objidl.h>
namespace Gdiplus { using std::min; using std::max; }
#include <gdiplus.h>

namespace rf1vr::apps {
namespace {
using Microsoft::WRL::ComPtr;
Card previous;
Picture picture;
RECT position;
ComPtr<IDirect3DStateBlock9> state;
ComPtr<IDirect3DTexture9> texture, scene, hud;
ComPtr<IDirect3DPixelShader9> recoverAlpha;
unsigned uploaded{};
bool separated{}, failed{};
RECT bounds{};

bool Paint(const Card& card) {
    using namespace Gdiplus;
    static ULONG_PTR token;
    if(!token) {
        GdiplusStartupInput input;
        if(GdiplusStartup(&token, &input, nullptr) != Ok) return false;
    }
    const bool modern = GetConfig().floatingApps;
    const int density = modern ? 2 : 1;
    picture.pixels.resize(AtlasWidth * card.height * density * 4);
    Bitmap bitmap(card.width*density, card.height*density, AtlasWidth*4, PixelFormat32bppPARGB, picture.pixels.data());
    Graphics g(&bitmap);
    if(g.GetLastStatus() != Ok) return false;
    g.Clear(modern ? Color(246,19,20,23) : Color(245, 15, 23, 35));
    if(modern) {
        g.ScaleTransform(2,2);
        g.SetSmoothingMode(SmoothingModeAntiAlias);
    }
    g.SetTextRenderingHint(TextRenderingHintAntiAliasGridFit);
    SolidBrush accent(Color(55, 180, 255)), text(Color(247, 251, 255)), muted(Color(164, 199, 222));
    SolidBrush normal(Color(36, 51, 70)), active(Color(12, 107, 179)), hover(Color(41, 131, 197));
    if(modern) {
        accent.SetColor(Color(255,132,58)); muted.SetColor(Color(195,199,208));
        normal.SetColor(Color(44,46,53)); active.SetColor(Color(143,61,23)); hover.SetColor(Color(75,78,87));
    }
    g.FillRectangle(&accent, 0, 0, card.width, 3);
    Font regular(L"Segoe UI", modern ? 17.f : 16.f, FontStyleRegular, UnitPixel);
    Font title(L"Segoe UI", 19.f, FontStyleBold, UnitPixel);
    Font bold(L"Segoe UI", 16.f, FontStyleBold, UnitPixel);
    Font hintFont(L"Segoe UI", 14.f, FontStyleRegular, UnitPixel);
    StringFormat format;
    format.SetFormatFlags(StringFormatFlagsNoWrap);
    format.SetLineAlignment(StringAlignmentCenter);
    format.SetTrimming(StringTrimmingEllipsisCharacter);
    for(const auto& item : card.items) {
        const bool button = item.style >= Style::Button;
        if(item.style == Style::Grip) {
            Pen stroke(Color(255,132,58), 2.f);
            for(int i=4; i<=16; i+=6) g.DrawLine(&stroke,card.width-6-i,card.height-6,card.width-6,card.height-6-i);
            continue;
        }
        if(item.style == Style::BarGraph || item.style == Style::Rail) {
            g.FillRectangle(item.style == Style::Rail ? &hover : &accent,item.x,item.y,item.width,item.height);
            continue;
        }
        if(item.style == Style::Thumb) {
            g.FillEllipse(&text,item.x,item.y,item.width,item.height);
            continue;
        }
        const bool hint = item.style == Style::Caption;
        if(button) {
            g.FillRectangle(item.style == Style::Hover ? &hover : item.style == Style::Active ? &active : &normal,
                            item.x, item.y, item.width, item.height);
            if(modern && item.style == Style::Active) g.FillRectangle(&accent,item.x,item.y,3,item.height);
        }
        const bool heading = item.style == Style::Title;
        format.SetAlignment(heading || (button && (!modern || item.width < 400)) ? StringAlignmentCenter : StringAlignmentNear);
        const RectF r(float(item.x+4), float(item.y), float(item.width-8), float(item.height));
        RectF inset = r;
        if(modern && button && item.width >= 400) { inset.X += 10; inset.Width -= 12; }
        g.DrawString(item.label.c_str(), -1, heading ? &title : hint ? &hintFont : button ? &bold : &regular,
                     inset, &format, hint ? &muted : &text);
    }
    // Windows supplies the desktop pointer. The OpenXR panel needs its own.
    if(!GetConfig().vr) return true;
    if(card.mouseX == 0 || card.mouseX == card.width-5 || card.mouseY == 0 || card.mouseY == card.height-5) {
        g.FillEllipse(&accent,card.mouseX-3,card.mouseY-3,11,11);
    } else {
        const int x = card.mouseX, y = card.mouseY;
        const Point arrow[] = {{x,y},{x+13,y+12},{x+7,y+13},{x+3,y+18}};
        Pen outline(Color(9,17,24), 2);
        g.DrawPolygon(&outline, arrow, 4);
        g.FillPolygon(&text, arrow, 4);
    }
    return true;
}

bool Target(IDirect3DDevice9* device, ComPtr<IDirect3DSurface9>& back, D3DSURFACE_DESC& desc) {
    return SUCCEEDED(device->GetBackBuffer(0,0,D3DBACKBUFFER_TYPE_MONO,&back)) && SUCCEEDED(back->GetDesc(&desc));
}

bool Snapshot(IDirect3DDevice9* device, IDirect3DSurface9* back, IDirect3DTexture9* to) {
    ComPtr<IDirect3DSurface9> surface;
    return SUCCEEDED(to->GetSurfaceLevel(0,&surface)) &&
           SUCCEEDED(device->StretchRect(back,nullptr,surface.Get(),nullptr,D3DTEXF_NONE));
}
} // namespace

const Picture* Current() noexcept { return picture.height ? &picture : nullptr; }
void Hide() noexcept { picture.height = 0; }

void Update(Card&& card, RECT destination, float scale, float right, float up) {
    position = destination;
    picture.scale = scale;
    picture.right = right;
    picture.up = up;
    // Hover state is already reflected in the items. Only VR paints a pointer.
    if(!GetConfig().vr) card.mouseX = card.mouseY = 0;
    if(picture.height && previous == card) return;
    if(!Paint(card)) { Hide(); return; }
    const int density = GetConfig().floatingApps ? 2 : 1;
    picture.width = card.width*density;
    picture.height = card.height*density;
    ++picture.version;
    previous = std::move(card);
}

// The desktop stays on the normal path unless the user has repositioned the HUD.
// Resolve the scene once and let the game draw just the HUD over transparent black.
void BeginHud(IDirect3DDevice9* device) noexcept {
    if(failed || separated) return;
    const auto place = panel::Current();
    if(place.hudRight == 0 && place.hudDrop == 5 && place.hudWidth == place.hudDistance) return;
    ComPtr<IDirect3DSurface9> back, target;
    D3DSURFACE_DESC d{};
    if(!Target(device,back,d) || FAILED(device->GetRenderTarget(0,&target)) || target.Get() != back.Get()) return;
    auto prepare = [&](ComPtr<IDirect3DTexture9>& out) {
        return out || SUCCEEDED(device->CreateTexture(d.Width,d.Height,1,D3DUSAGE_RENDERTARGET,
                                                       d.Format,D3DPOOL_DEFAULT,&out,nullptr));
    };
    if(d.Format != D3DFMT_A8R8G8B8 || !prepare(scene) || !prepare(hud) ||
       (!recoverAlpha && FAILED(device->CreatePixelShader(reinterpret_cast<const DWORD*>(sceneDesktopHud),&recoverAlpha))) ||
       (!state && FAILED(device->CreateStateBlock(D3DSBT_ALL,&state))) ||
       !Snapshot(device,back.Get(),scene.Get()) || FAILED(device->ColorFill(back.Get(),nullptr,0))) {
        failed = true;
        Log("apps: desktop HUD separation unavailable, preserving stock placement");
        return;
    }
    const float scale = float(place.hudWidth)/place.hudDistance;
    const LONG w = LONG(d.Width*scale), h = LONG(d.Height*scale);
    const LONG x = (LONG(d.Width)-w)/2 + LONG(d.Width)*place.hudRight/place.hudDistance;
    const LONG y = (LONG(d.Height)-h)/2 + LONG(d.Height)*(place.hudDrop-5)/place.hudDistance;
    bounds = {x,y,x+w,y+h};
    separated = true;
}

void Draw(IDirect3DDevice9* device) noexcept {
    if(!separated && !Current()) return;
    ComPtr<IDirect3DSurface9> back;
    D3DSURFACE_DESC d{};
    if(!Target(device,back,d)) { separated = false; return; }
    if(separated) {
        separated = false;
        const RECT full{0,0,LONG(d.Width),LONG(d.Height)};
        const bool copied = Snapshot(device,back.Get(),hud.Get());
        const HRESULT restored = vr::DrawDesktopMirror(device,back.Get(),d,scene.Get(),d.Width,d.Height,full,state);
        if(!copied || FAILED(restored) ||
           FAILED(vr::DrawDesktopMirror(device,back.Get(),d,hud.Get(),d.Width,d.Height,full,state,&bounds,recoverAlpha.Get()))) {
            failed = true;
            Log("apps: disabling desktop HUD separation after composite failure");
        }
    }
    if(!Current()) return;
    if(!texture && FAILED(device->CreateTexture(AtlasWidth,AtlasHeight,1,D3DUSAGE_DYNAMIC,D3DFMT_A8R8G8B8,
                                                 D3DPOOL_DEFAULT,&texture,nullptr))) return;
    if(uploaded != picture.version) {
        D3DLOCKED_RECT lock{};
        if(FAILED(texture->LockRect(0,&lock,nullptr,D3DLOCK_DISCARD))) return;
        for(int y = 0; y < picture.height; ++y)
            memcpy(static_cast<BYTE*>(lock.pBits)+y*lock.Pitch,picture.pixels.data()+y*AtlasWidth*4,picture.width*4);
        texture->UnlockRect(0);
        uploaded = picture.version;
    }
    const RECT source{0,0,picture.width,picture.height};
    vr::DrawDesktopMirror(device,back.Get(),d,texture.Get(),AtlasWidth,AtlasHeight,source,state,&position);
}

void OnReset() noexcept {
    state.Reset();
    texture.Reset();
    scene.Reset();
    hud.Reset();
    recoverAlpha.Reset();
    uploaded = 0;
    failed = separated = false;
    Hide();
}
} // namespace rf1vr::apps
