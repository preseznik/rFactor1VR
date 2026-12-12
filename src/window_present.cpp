#include "video_mode.h"
#include <d3d9on12.h>
#include <dxgi1_4.h>
#include <wrl/client.h>

namespace rf1vr {
namespace {
using Microsoft::WRL::ComPtr;

// On some desktop drivers windowed D3D9On12 Present succeeds but the window
// stays white. Send the completed frame to a flip-model swap chain on the
// very same GPU. Keep the legacy Present path for all other modes.
struct WindowPresent {
    ComPtr<IDirect3DDevice9On12> interop;
    ComPtr<IDirect3DTexture9> image;
    ComPtr<IDirect3DSurface9> surface;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12GraphicsCommandList> list;
    ComPtr<ID3D12Fence> fence;
    ComPtr<IDXGISwapChain3> swap;
    struct Buffer {
        ComPtr<ID3D12Resource> target;
        ComPtr<ID3D12CommandAllocator> commands;
        UINT64 done{};
    } buffers[2];
    UINT64 serial{};
    bool failed{};

    struct Error { HRESULT hr; const char* step; };
    static void Check(HRESULT hr,const char* step) {
        if(FAILED(hr)) throw Error{hr,step};
    }

    void Start(IDirect3DDevice9* device, IDirect3DSurface9* back) {
        D3DSURFACE_DESC d{};
        Check(back->GetDesc(&d),"back buffer");
        Check(device->QueryInterface(IID_PPV_ARGS(&interop)),"D3D9On12");
        ComPtr<ID3D12Device> gpu;
        Check(interop->GetD3D12Device(IID_PPV_ARGS(&gpu)),"D3D12");
        Check(device->CreateTexture(d.Width,d.Height,1,D3DUSAGE_RENDERTARGET,D3DFMT_A8R8G8B8,
                                    D3DPOOL_DEFAULT,&image,nullptr),"resolve texture");
        Check(image->GetSurfaceLevel(0,&surface),"resolve surface");
        D3D12_COMMAND_QUEUE_DESC q{};
        Check(gpu->CreateCommandQueue(&q,IID_PPV_ARGS(&queue)),"queue");
        Check(gpu->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&fence)),"fence");

        ComPtr<IDXGIFactory2> factory;
        Check(CreateDXGIFactory1(IID_PPV_ARGS(&factory)),"factory");
        DXGI_SWAP_CHAIN_DESC1 desc{};
        desc.Width=d.Width;
        desc.Height=d.Height;
        desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.SampleDesc.Count=1;
        desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.BufferCount=2;
        desc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;
        ComPtr<IDXGISwapChain1> chain;
        Check(factory->CreateSwapChainForHwnd(queue.Get(),GameWindow(),&desc,nullptr,nullptr,&chain),"window swap chain");
        factory->MakeWindowAssociation(GameWindow(),DXGI_MWA_NO_ALT_ENTER);
        Check(chain.As(&swap),"swap chain");
        for(UINT i=0;i<2;++i) {
            Check(swap->GetBuffer(i,IID_PPV_ARGS(&buffers[i].target)),"target");
            Check(gpu->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT,IID_PPV_ARGS(&buffers[i].commands)),"allocator");
        }
        Check(gpu->CreateCommandList(0,D3D12_COMMAND_LIST_TYPE_DIRECT,buffers[0].commands.Get(),nullptr,
                                     IID_PPV_ARGS(&list)),"commands");
        Check(list->Close(),"initial close");
        Log("video: desktop D3D9On12 window via DXGI %ux%u",d.Width,d.Height);
    }

    void Draw(IDirect3DDevice9* device) {
        ComPtr<IDirect3DSurface9> back;
        Check(device->GetBackBuffer(0,0,D3DBACKBUFFER_TYPE_MONO,&back),"get frame");
        if(!swap) Start(device,back.Get());
        Check(device->StretchRect(back.Get(),nullptr,surface.Get(),nullptr,D3DTEXF_NONE),"resolve");
        auto& next=buffers[swap->GetCurrentBackBufferIndex()];
        if(fence->GetCompletedValue()<next.done)
            Check(fence->SetEventOnCompletion(next.done,nullptr),"reuse buffer");
        Check(next.commands->Reset(),"reset allocator");
        Check(list->Reset(next.commands.Get(),nullptr),"reset commands");
        ComPtr<ID3D12Resource> src;
        Check(interop->UnwrapUnderlyingResource(image.Get(),queue.Get(),IID_PPV_ARGS(&src)),"acquire frame");
        // D3D9On12 hands us the texture in COMMON. Both copy states promote
        // implicitly. Return the destination to PRESENT before handing it to DXGI.
        list->CopyResource(next.target.Get(),src.Get());
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Transition={next.target.Get(),0,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_PRESENT};
        list->ResourceBarrier(1,&barrier);
        HRESULT hr=list->Close();
        if(SUCCEEDED(hr)) {
            ID3D12CommandList* batch[]{list.Get()};
            queue->ExecuteCommandLists(1,batch);
            hr=queue->Signal(fence.Get(),serial+1);
            if(SUCCEEDED(hr)) next.done=++serial;
        }
        ID3D12Fence* signals[]{fence.Get()};
        const HRESULT release=interop->ReturnUnderlyingResource(image.Get(),SUCCEEDED(hr)?1:0,&serial,signals);
        Check(hr,"copy");
        Check(release,"return frame");
        Check(swap->Present(GetConfig().windowVsync ? 1 : 0,0),"present");
    }
};
WindowPresent output;
} // namespace

void ResetWindowPresent() noexcept {
    if(output.fence && output.serial && output.fence->GetCompletedValue()<output.serial)
        output.fence->SetEventOnCompletion(output.serial,nullptr);
    output={};
}

bool PresentWindow(IDirect3DDevice9* device) noexcept {
    if(output.failed) return false;
    try {
        output.Draw(device);
        return true;
    } catch(const WindowPresent::Error& e) {
        Log("video: DXGI window %s failed (%08lx), reverting to Direct3D 9",e.step,e.hr);
        ResetWindowPresent();
        output.failed=true;
        return false;
    }
}
} // namespace rf1vr
