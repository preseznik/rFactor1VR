#include "neural.h"
#include "desktop_bridge.h"
#include <d3d9on12.h>
#include <d3d11_4.h>
#include <dxgi1_4.h>
#include <filesystem>
#include <string>

namespace rf1vr::neural {
namespace {
using Microsoft::WRL::ComPtr;

struct Settings {
    std::wstring helper, arguments;
    bridge::NeuralSettings look;
    bool transport{},pipelined{};
};

std::wstring Environment(const wchar_t* key) {
    wchar_t value[1024]{};
    DWORD length=GetEnvironmentVariableW(key,value,_countof(value));
    return length && length<_countof(value) && !wcschr(value,L'"') ? value : L"";
}

Settings ReadSettings() {
    const auto& c=GetConfig();
    if(!c.active || !c.on12 || c.vr || c.stereoTest || c.showroomPreview || !GetHost().supported) return {};
    Settings s;
    const auto diagnostic=Environment(L"RF1VR_NEURAL_TRANSPORT");
    s.transport=diagnostic==L"1" || diagnostic==L"2";
    s.pipelined=s.transport ? diagnostic==L"2" : Environment(L"RF1VR_NEURAL_PIPELINED")==L"1";
    if(!s.transport) {
        const auto look=Environment(L"RF1VR_NEURAL");
        const auto runtime=std::filesystem::path(Environment(L"RF1VR_NEURAL_RUNTIME"));
        const auto hash=Environment(L"RF1VR_NEURAL_SHA256");
        if(!bridge::ParseLook(look.c_str(),s.look) || !runtime.is_absolute() || hash.size()!=64 ||
           hash.find_first_not_of(L"0123456789abcdefABCDEF")!=std::wstring::npos) return {};
        // Appending "." also handles a drive root or a player path ending in a backslash.
        auto log=std::filesystem::path(c.logDir)/L"neural-helper.log";
        s.arguments=L"\""+(runtime/L".").wstring()+L"\" \""+log.wstring()+L"\" "+hash;
    }
    s.helper=Environment(L"RF1VR_NEURAL_HELPER");
    if(!std::filesystem::path(s.helper).is_absolute() ||
       _wcsicmp(std::filesystem::path(s.helper).filename().c_str(),L"rFactor1VR-neural.exe")) return {};
    return s;
}

const Settings& Configured() {
    static const Settings s=[] {
        try { return ReadSettings(); } catch(...) { return Settings{}; }
    }();
    return s;
}

struct Failure { HRESULT hr; const char* stage; };
void Check(HRESULT hr,const char* stage) {
    if(FAILED(hr)) throw Failure{hr,stage};
}

struct Texture {
    ComPtr<IDirect3DTexture9> image;
    ComPtr<IDirect3DSurface9> surface;
    void Create(IDirect3DDevice9* device,const D3DSURFACE_DESC& d,D3DFORMAT format) {
        Check(device->CreateTexture(d.Width,d.Height,1,D3DUSAGE_RENDERTARGET,format,D3DPOOL_DEFAULT,&image,nullptr),"scene texture");
        Check(image->GetSurfaceLevel(0,&surface),"scene surface");
    }
};

struct Pipeline {
    DesktopBridge helper;
    ComPtr<IDirect3DDevice9On12> interop;
    ComPtr<IDirect3DStateBlock9> state;
    Texture scene,resolved;
    D3DSURFACE_DESC desc{};
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> list;
    ComPtr<ID3D12Resource> shared;
    ComPtr<ID3D12Fence> fence;
    ComPtr<ID3D11DeviceContext4> context;
    ComPtr<ID3D11Texture2D> frame;
    ComPtr<ID3D11Fence> fence11;
    HANDLE event{};
    UINT64 submitted{};
    unsigned shown{};
    bool drawOutput{};

    explicit Pipeline(const Settings& s):
        helper(s.helper,[](const char* line){Log("neural: %s",line);},100,
               s.transport?L"--transport":L"--neural",s.arguments) {
        helper.Neural(s.look);
        helper.Pipeline(s.pipelined);
    }

    bool Idle() {
        if(!submitted) return true;
        const auto value=fence->GetCompletedValue();
        if(value==UINT64_MAX) return false;
        return value>=submitted || (SUCCEEDED(fence->SetEventOnCompletion(submitted,event)) &&
                                    WaitForSingleObject(event,250)==WAIT_OBJECT_0);
    }

    ~Pipeline() {
        Idle();
        if(event) CloseHandle(event);
        Log("neural: %u frames displayed, %llu requests, %llu late",shown,helper.Requested(),helper.Dropped());
    }

    void Init(IDirect3DDevice9* device,const D3DSURFACE_DESC& d) {
        desc=d;
        drawOutput=d.MultiSampleType!=D3DMULTISAMPLE_NONE;
        Check(device->QueryInterface(IID_PPV_ARGS(&interop)),"D3D9On12 required");
        // Use the adapter rFactor actually selected, including on hybrid systems. D3D9On12
        // synchronizes with this private queue on each Unwrap/Return pair.
        ComPtr<ID3D12Device> dev;
        Check(interop->GetD3D12Device(IID_PPV_ARGS(&dev)),"D3D12 device");
        ComPtr<IDXGIFactory4> factory;
        ComPtr<IDXGIAdapter1> adapter;
        Check(CreateDXGIFactory1(IID_PPV_ARGS(&factory)),"DXGI factory");
        Check(factory->EnumAdapterByLuid(dev->GetAdapterLuid(),IID_PPV_ARGS(&adapter)),"game adapter");
        D3D12_COMMAND_QUEUE_DESC q{};
        Check(dev->CreateCommandQueue(&q,IID_PPV_ARGS(&queue)),"copy queue");
        Check(dev->CreateCommandAllocator(q.Type,IID_PPV_ARGS(&allocator)),"copy allocator");
        Check(dev->CreateCommandList(0,q.Type,allocator.Get(),nullptr,IID_PPV_ARGS(&list)),"copy commands");
        Check(list->Close(),"initial close");
        ComPtr<ID3D11Device> base;
        ComPtr<ID3D11Device5> d11;
        ComPtr<ID3D11DeviceContext> ctx;
        Check(D3D11CreateDevice(adapter.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,0,nullptr,0,D3D11_SDK_VERSION,
                                &base,nullptr,&ctx),"D3D11 device");
        Check(base.As(&d11),"D3D11 shared fence support");
        Check(ctx.As(&context),"D3D11 fence context");

        D3D12_RESOURCE_DESC texture{};
        texture.Dimension=D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        texture.Width=d.Width; texture.Height=d.Height;
        texture.DepthOrArraySize=texture.MipLevels=1;
        texture.SampleDesc.Count=1;
        texture.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
        texture.Flags=D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        D3D12_HEAP_PROPERTIES heap{};
        heap.Type=D3D12_HEAP_TYPE_DEFAULT;
        Check(dev->CreateCommittedResource(&heap,D3D12_HEAP_FLAG_SHARED,&texture,D3D12_RESOURCE_STATE_COMMON,
                                            nullptr,IID_PPV_ARGS(&shared)),"shared BGRA8 texture");
        HANDLE handle{};
        Check(dev->CreateSharedHandle(shared.Get(),nullptr,GENERIC_ALL,nullptr,&handle),"export frame");
        HRESULT hr=d11->OpenSharedResource1(handle,IID_PPV_ARGS(&frame));
        CloseHandle(handle);
        Check(hr,"import frame");
        Check(dev->CreateFence(0,D3D12_FENCE_FLAG_SHARED,IID_PPV_ARGS(&fence)),"shared fence");
        Check(dev->CreateSharedHandle(fence.Get(),nullptr,GENERIC_ALL,nullptr,&handle),"export fence");
        hr=d11->OpenSharedFence(handle,IID_PPV_ARGS(&fence11));
        CloseHandle(handle);
        Check(hr,"import fence");
        event=CreateEventW(nullptr,FALSE,FALSE,nullptr);
        if(!event) throw Failure{E_FAIL,"fence event"};
        scene.Create(device,d,D3DFMT_A8R8G8B8);
        Check(device->CreateStateBlock(D3DSBT_ALL,&state),"state block");
        Log("neural: desktop %ux%u fmt %u MSAA %u, %s, %s",d.Width,d.Height,d.Format,
            d.MultiSampleType,Configured().transport?"transport test":"DLSS 5",
            helper.Pipelined()?"pipelined correction":"matching frames");
    }

    // StretchRect cannot write to MSAA surfaces and some drivers reject format conversion.
    // A fixed-function, pixel-aligned textured quad handles both without changing game state.
    void Blit(IDirect3DDevice9* device,IDirect3DTexture9* source,IDirect3DSurface9* destination) {
        ComPtr<IDirect3DSurface9> target,depth;
        D3DVIEWPORT9 viewport{};
        Check(device->GetRenderTarget(0,&target),"save target");
        Check(device->GetViewport(&viewport),"save viewport");
        Check(state->Capture(),"capture state");
        device->GetDepthStencilSurface(&depth);
        Check(device->BeginScene(),"begin blit");
        device->SetDepthStencilSurface(nullptr);
        HRESULT hr=device->SetRenderTarget(0,destination);
        if(SUCCEEDED(hr)) {
            device->SetVertexShader(nullptr);
            device->SetPixelShader(nullptr);
            device->SetFVF(D3DFVF_XYZRHW|D3DFVF_TEX1);
            for(auto flag:{D3DRS_ZENABLE,D3DRS_STENCILENABLE,D3DRS_ALPHABLENDENABLE,D3DRS_ALPHATESTENABLE,
                           D3DRS_FOGENABLE,D3DRS_SCISSORTESTENABLE,D3DRS_CLIPPLANEENABLE,D3DRS_SRGBWRITEENABLE})
                device->SetRenderState(flag,FALSE);
            device->SetRenderState(D3DRS_CULLMODE,D3DCULL_NONE);
            device->SetRenderState(D3DRS_FILLMODE,D3DFILL_SOLID);
            device->SetRenderState(D3DRS_MULTISAMPLEMASK,0xffffffff);
            device->SetRenderState(D3DRS_COLORWRITEENABLE,0xf);
            device->SetTextureStageState(0,D3DTSS_TEXCOORDINDEX,0);
            device->SetTextureStageState(0,D3DTSS_TEXTURETRANSFORMFLAGS,D3DTTFF_DISABLE);
            device->SetTextureStageState(0,D3DTSS_COLOROP,D3DTOP_SELECTARG1);
            device->SetTextureStageState(0,D3DTSS_COLORARG1,D3DTA_TEXTURE);
            device->SetTextureStageState(0,D3DTSS_ALPHAOP,D3DTOP_SELECTARG1);
            device->SetTextureStageState(0,D3DTSS_ALPHAARG1,D3DTA_TEXTURE);
            device->SetTextureStageState(0,D3DTSS_RESULTARG,D3DTA_CURRENT);
            device->SetTextureStageState(1,D3DTSS_COLOROP,D3DTOP_DISABLE);
            device->SetSamplerState(0,D3DSAMP_SRGBTEXTURE,FALSE);
            device->SetSamplerState(0,D3DSAMP_MINFILTER,D3DTEXF_POINT);
            device->SetSamplerState(0,D3DSAMP_MAGFILTER,D3DTEXF_POINT);
            device->SetSamplerState(0,D3DSAMP_MIPFILTER,D3DTEXF_NONE);
            const float x=desc.Width-.5f,y=desc.Height-.5f;
            struct Vertex { float x,y,z,rhw,u,v; };
            const Vertex quad[]={{-.5f,-.5f,0,1,0,0},{x,-.5f,0,1,1,0},{-.5f,y,0,1,0,1},{x,y,0,1,1,1}};
            hr=device->SetTexture(0,source);
            if(SUCCEEDED(hr)) hr=device->DrawPrimitiveUP(D3DPT_TRIANGLESTRIP,2,quad,sizeof(Vertex));
        }
        const HRESULT end=device->EndScene();
        device->SetRenderTarget(0,target.Get());
        device->SetDepthStencilSurface(depth.Get());
        state->Apply();
        device->SetViewport(&viewport);
        Check(hr,"blit");
        Check(end,"end blit");
    }

    void Copy(ID3D12Resource* dest,ID3D12Resource* source) {
        Check(list->Reset(allocator.Get(),nullptr),"reset copy commands");
        auto transition=[&](ID3D12Resource* resource,D3D12_RESOURCE_STATES from,D3D12_RESOURCE_STATES to) {
            D3D12_RESOURCE_BARRIER b{};
            b.Transition={resource,D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,from,to};
            list->ResourceBarrier(1,&b);
        };
        transition(source,D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_COPY_SOURCE);
        transition(dest,D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_COPY_DEST);
        list->CopyResource(dest,source);
        transition(source,D3D12_RESOURCE_STATE_COPY_SOURCE,D3D12_RESOURCE_STATE_COMMON);
        transition(dest,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_COMMON);
        Check(list->Close(),"close copy commands");
        ID3D12CommandList* lists[]{list.Get()};
        queue->ExecuteCommandLists(1,lists);
    }

    void Signal() {
        Check(queue->Signal(fence.Get(),submitted+1),"signal copy");
        ++submitted;
    }

    bool Transfer() {
        if(!Idle()) throw Failure{E_FAIL,"previous copy timeout"};
        Check(allocator->Reset(),"reset copy allocator");
        ComPtr<ID3D12Resource> resource;
        Check(interop->UnwrapUnderlyingResource(scene.image.Get(),queue.Get(),IID_PPV_ARGS(&resource)),"unwrap scene");
        ID3D12Fence* fences[]{fence.Get()};
        bool ready=false;
        try {
            const auto actual=resource->GetDesc();
            if(actual.Width!=desc.Width || actual.Height!=desc.Height || actual.SampleDesc.Count!=1 ||
               (actual.Format!=DXGI_FORMAT_B8G8R8A8_TYPELESS && actual.Format!=DXGI_FORMAT_B8G8R8A8_UNORM))
                throw Failure{E_INVALIDARG,"incompatible D3D9On12 scene format"};
            Copy(shared.Get(),resource.Get());
            Signal();
            Check(context->Wait(fence11.Get(),submitted),"wait for scene");
            ready=helper.Transfer(frame.Get(),static_cast<uint32_t>(GetCounters().presents));
            // Even a timed-out request may have queued a D3D11 input copy. Always wait for
            // our own context before reusing the shared texture. Never GPU-wait on the helper.
            Check(context->Signal(fence11.Get(),submitted+1),"signal D3D11");
            context->Flush();
            Check(queue->Wait(fence.Get(),submitted+1),"wait for D3D11");
            ++submitted;
            if(ready) {
                Copy(resource.Get(),shared.Get());
                Signal();
            }
        } catch(...) {
            interop->ReturnUnderlyingResource(scene.image.Get(),submitted?1:0,&submitted,fences);
            throw;
        }
        Check(interop->ReturnUnderlyingResource(scene.image.Get(),1,&submitted,fences),"return scene");
        return ready;
    }

    void Run(IDirect3DDevice9* device,IDirect3DSurface9* back) {
        if(!helper.Prepare(frame.Get())) return;
        if(resolved.image || FAILED(device->StretchRect(back,nullptr,scene.surface.Get(),nullptr,D3DTEXF_NONE))) {
            if(!resolved.image) resolved.Create(device,desc,desc.Format);
            Check(device->StretchRect(back,nullptr,resolved.surface.Get(),nullptr,D3DTEXF_NONE),"resolve scene");
            Blit(device,resolved.image.Get(),scene.surface.Get());
        }
        if(!Transfer()) return;
        if(drawOutput || FAILED(device->StretchRect(scene.surface.Get(),nullptr,back,nullptr,D3DTEXF_NONE))) {
            drawOutput=true;
            Blit(device,scene.image.Get(),back);
        }
        if(++shown==1 || shown%600==0) Log("neural: displayed %u %s desktop frames",shown,
            helper.Pipelined()?"pipelined":"matching");
    }
};

// No COM release during DLL detach. The renderer releases the helper and its private job
// explicitly on device reset or game exit.
Pipeline* pipeline{};
bool disabled{};
} // namespace

bool Enabled() noexcept { return !disabled && !Configured().helper.empty(); }
bool Transport() noexcept { return Configured().transport; }
bridge::NeuralSettings& Look() noexcept {
    static auto look = Configured().look;
    return look;
}
bool& Bypass() noexcept {
    static bool bypass{};
    return bypass;
}

void OnReset() noexcept {
    delete pipeline;
    pipeline=nullptr;
    disabled=false;
}

void Desktop(IDirect3DDevice9* device) noexcept {
    if(!Enabled() || Bypass()) return;
    try {
        ComPtr<IDirect3DSurface9> back;
        D3DSURFACE_DESC desc{};
        Check(device->GetBackBuffer(0,0,D3DBACKBUFFER_TYPE_MONO,&back),"back buffer");
        Check(back->GetDesc(&desc),"frame format");
        if(pipeline && (desc.Width!=pipeline->desc.Width || desc.Height!=pipeline->desc.Height ||
                        desc.Format!=pipeline->desc.Format || desc.MultiSampleType!=pipeline->desc.MultiSampleType))
            OnReset();
        if(!pipeline) {
            pipeline=new Pipeline(Configured());
            pipeline->Init(device,desc);
        }
        pipeline->helper.Neural(Look());
        pipeline->Run(device,back.Get());
        if(!pipeline->helper.Disabled()) return;
    } catch(const Failure& failure) {
        Log("neural: %s failed (0x%08lx)",failure.stage,failure.hr);
    } catch(...) {
        Log("neural: desktop processing unavailable");
    }
    OnReset();
    disabled=true;
    Log("neural: disabled until device reset, retaining original desktop scene");
}
} // namespace rf1vr::neural
