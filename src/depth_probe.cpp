#include "depth_probe.h"
#include <d3d9on12.h>
#include <wrl/client.h>
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>

using Microsoft::WRL::ComPtr;

namespace rf1vr::depth_probe {
namespace {

struct Eye {
    float world[16]{};
    unsigned projections{}, clears{};
    bool differentRanges{};
};
Eye eyes[2];
unsigned recording{}, lastCaptured{};

// Read only plane zero (depth, not stencil). A CPU copy needs no shader view on the
// game's DENY_SHADER_RESOURCE surface. VR creates single-sample, single-mip eyes.
struct Readback {
    ComPtr<ID3D12Resource> buffer;
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT layout{};
    bool d16{};
};

HRESULT CopyDepth(ID3D12Device* device, ID3D12CommandQueue* queue, ID3D12Resource* depth, Readback& out) {
    const auto desc = depth->GetDesc();
    out.d16 = desc.Format == DXGI_FORMAT_D16_UNORM || desc.Format == DXGI_FORMAT_R16_TYPELESS;
    Log("depth probe: %ux%u DXGI %u flags %x samples %u", unsigned(desc.Width), desc.Height, desc.Format, desc.Flags,
        desc.SampleDesc.Count);
    if(desc.SampleDesc.Count != 1 || (!out.d16 && desc.Format != DXGI_FORMAT_D24_UNORM_S8_UINT &&
                                     desc.Format != DXGI_FORMAT_R24G8_TYPELESS)) return E_NOTIMPL;
    UINT64 size{};
    device->GetCopyableFootprints(&desc, 0, 1, 0, &out.layout, nullptr, nullptr, &size);
    const D3D12_HEAP_PROPERTIES heap{D3D12_HEAP_TYPE_READBACK};
    const D3D12_RESOURCE_DESC buffer{D3D12_RESOURCE_DIMENSION_BUFFER, 0, size, 1, 1, 1, DXGI_FORMAT_UNKNOWN,
                                     {1, 0}, D3D12_TEXTURE_LAYOUT_ROW_MAJOR, D3D12_RESOURCE_FLAG_NONE};
    HRESULT hr = device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &buffer, D3D12_RESOURCE_STATE_COPY_DEST,
                                                 nullptr, IID_PPV_ARGS(&out.buffer));
    if(FAILED(hr)) return hr;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> list;
    ComPtr<ID3D12Fence> fence;
    if(FAILED(hr = device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocator))) ||
       FAILED(hr = device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocator.Get(), nullptr, IID_PPV_ARGS(&list))) ||
       FAILED(hr = device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)))) return hr;
    D3D12_RESOURCE_BARRIER barrier{};
    barrier.Transition = {depth, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,
                          D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_SOURCE};
    list->ResourceBarrier(1, &barrier);
    D3D12_TEXTURE_COPY_LOCATION src{depth, D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX, {}};
    D3D12_TEXTURE_COPY_LOCATION dst{out.buffer.Get(), D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT, {}};
    dst.PlacedFootprint = out.layout;
    list->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
    std::swap(barrier.Transition.StateBefore, barrier.Transition.StateAfter);
    list->ResourceBarrier(1, &barrier);
    if(FAILED(hr = list->Close())) return hr;
    ID3D12CommandList* lists[]{list.Get()};
    queue->ExecuteCommandLists(1, lists);
    // A null event blocks until completion. Nothing is outstanding when the surface
    // goes back to D3D9On12 or when the local command allocator is released.
    if(FAILED(hr = queue->Signal(fence.Get(), 1)) || FAILED(hr = fence->SetEventOnCompletion(1, nullptr))) return hr;
    return device->GetDeviceRemovedReason();
}

bool Save(int eye, const Readback& read, const BYTE* pixels) {
    const auto& fp = read.layout.Footprint;
    const DWORD stride = (fp.Width + 3u) & ~3u;
    BYTE row[D3D12_REQ_TEXTURE2D_U_OR_V_DIMENSION]{};
    if(stride > sizeof row) return false;
    wchar_t path[MAX_PATH + 32]{};
    const wchar_t* side = eye ? L"right" : L"left";
    if(GetConfig().depthFrameCount > 1)
        swprintf_s(path, L"%s\\depth-%04u-%s.bmp", GetConfig().logDir, recording, side);
    else
        swprintf_s(path, L"%s\\depth-%s.bmp", GetConfig().logDir, side);
    FILE* file{};
    if(_wfopen_s(&file, path, L"wb")) return false;
    DWORD palette[256];
    for(unsigned i = 0; i < 256; ++i) palette[i] = i * 0x010101;
    constexpr DWORD offset = sizeof(BITMAPFILEHEADER) + sizeof(BITMAPINFOHEADER) + sizeof palette;
    const BITMAPFILEHEADER header{0x4D42, offset + stride * fp.Height, 0, 0, offset};
    const BITMAPINFOHEADER info{sizeof info, LONG(fp.Width), -LONG(fp.Height), 1, 8, BI_RGB};
    bool ok = fwrite(&header, sizeof header, 1, file) && fwrite(&info, sizeof info, 1, file) &&
              fwrite(palette, sizeof palette, 1, file);
    const Eye& e = eyes[eye];
    const float* m = e.world;
    const bool linear = e.projections && !e.differentRanges && m[11] == 1 && m[15] == 0 && m[14] < 0 && m[10] >= 1;
    double low = 1, high = 0;
    unsigned farPixels = 0;
    for(UINT y = 0; ok && y < fp.Height; ++y) {
        const BYTE* src = pixels + y * fp.RowPitch;
        for(UINT x = 0; x < fp.Width; ++x) {
            const double z = read.d16 ? reinterpret_cast<const UINT16*>(src)[x] / 65535.0
                                      : (reinterpret_cast<const UINT32*>(src)[x] & 0xffffff) / 16777215.0;
            low = std::min(low, z);
            high = std::max(high, z);
            farPixels += z == 1;
            // Invert the actual world projection, then compress metres for display.
            // If no unambiguous projection exists, show the raw depth difference instead.
            const double brightness = z == 1 ? 0 : linear ? 1 - std::log1p(m[14] / (z - m[10])) / std::log(501.0)
                                                           : std::sqrt(1 - z);
            row[x] = BYTE(std::clamp(brightness * 255 + 0.5, 0.0, 255.0));
        }
        ok = fwrite(row, stride, 1, file) == 1;
    }
    ok = fclose(file) == 0 && ok;
    Log("depth probe: eye %d raw %.9f..%.9f at 1.0 %u/%u, %u clears, %u world projections, %s, %s %ls", eye, low,
        high, farPixels, fp.Width * fp.Height, e.clears, e.projections, linear ? "log metres (black at 500 m)" : "sqrt(1-z)",
        ok ? "saved" : "write failed", path);
    return ok;
}

HRESULT CaptureEye(int eye, IDirect3DDevice9On12* interop, ID3D12Device* device, ID3D12CommandQueue* queue,
                   IDirect3DSurface9* surface) {
    ComPtr<ID3D12Resource> depth;
    HRESULT hr = interop->UnwrapUnderlyingResource(surface, queue, IID_PPV_ARGS(&depth));
    if(FAILED(hr)) return hr;
    Readback read;
    hr = CopyDepth(device, queue, depth.Get(), read);
    const HRESULT returned = interop->ReturnUnderlyingResource(surface, 0, nullptr, nullptr);
    if(FAILED(returned)) return returned;
    if(FAILED(hr)) return hr;
    void* pixels{};
    if(FAILED(hr = read.buffer->Map(0, nullptr, &pixels))) return hr;
    const bool saved = Save(eye, read, static_cast<const BYTE*>(pixels) + read.layout.Offset);
    const D3D12_RANGE noWrites{};
    read.buffer->Unmap(0, &noWrites);
    return saved ? S_OK : E_FAIL;
}

} // namespace

void BeginFrame(unsigned frame, unsigned submitted) noexcept {
    const Config& c = GetConfig();
    recording = 0;
    if(!c.depthFrameCount || submitted + 1 == lastCaptured) return;
    const auto end = c.depthFrames + c.depthFrameCount;
    if(std::find(c.depthFrames, end, submitted + 1) == end) return;
    recording = submitted + 1;
    eyes[0] = eyes[1] = {};
    Log("depth probe: XR frame %u, stereo frame %u", frame, recording);
}

void Projection(int eye, const float* m, bool sky, float nearZ, float farZ) noexcept {
    if(!recording) return;
    Log("depth probe: eye %d %s game near/far %g/%g, m00 %.9g m11 %.9g m20 %.9g m21 %.9g m22 %.9g m23 %.9g m32 %.9g m33 %.9g",
        eye, sky ? "sky" : "scene", nearZ, farZ, m[0], m[5], m[8], m[9], m[10], m[11], m[14], m[15]);
    if(sky || nearZ <= 0 || nearZ >= 0.5f || farZ <= nearZ) return;
    Eye& e = eyes[eye];
    if(e.projections++ && (e.world[10] != m[10] || e.world[14] != m[14])) e.differentRanges = true;
    std::memcpy(e.world, m, sizeof e.world);
}

void Clear(int eye, DWORD rects, float z) noexcept {
    if(recording) Log("depth probe: eye %d clear #%u rects %lu z %g", eye, ++eyes[eye].clears, rects, z);
}

void Viewport(int eye, const D3DVIEWPORT9& v) noexcept {
    if(!recording) return;
    Log("depth probe: eye %d viewport %lu,%lu %lux%lu z %g..%g", eye, v.X, v.Y, v.Width, v.Height, v.MinZ, v.MaxZ);
    if(v.MinZ != 0 || v.MaxZ != 1) eyes[eye].differentRanges = true;
}

void Capture(IDirect3DDevice9On12* interop, ID3D12Device* device, ID3D12CommandQueue* queue,
             IDirect3DSurface9* left, IDirect3DSurface9* right) noexcept {
    if(!recording) return;
    for(int i = 0; i < 2; ++i) {
        const HRESULT hr = CaptureEye(i, interop, device, queue, i ? right : left);
        if(FAILED(hr)) Log("depth probe: eye %d failed %08lx", i, hr);
    }
    lastCaptured = recording;
    recording = 0;
    LogFlush();
}

} // namespace rf1vr::depth_probe
