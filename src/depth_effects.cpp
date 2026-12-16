#include "depth_effects.h"
#include "video_mode.h"
#include "cloud_atlas.h"
#include "scene_hdr.h"
#include "depth_scene.h"
#include "filters.h"
#include "scene_lighting.h"
#include "player_lights.h"
#include <d3d9on12.h>
#include <wrl/client.h>
#include <array>
#include <algorithm>
#include <cmath>
#include <cwchar>
#include "depth_Fullscreen.h"
#include "depth_Occlusion.h"
#include "depth_OcclusionMS.h"
#include "depth_Composite.h"
#include "depth_CompositeMS.h"
#include "depth_Shafts.h"
#include "depth_ShaftsMS.h"
#include "depth_Lamps.h"
#include "depth_LampsMS.h"
#include "depth_MeterGrid.h"
#include "depth_MeterGridMS.h"

using Microsoft::WRL::ComPtr;

namespace rf1vr::depth_effects {
namespace {

struct Settings {
    int strength{}, radius{}, range{}, quality{}, density{}, start{}, halfDistance{}, colour{};
};
Settings Read() {
    const auto& cfg = GetConfig();
    if(!cfg.active || !cfg.on12 || cfg.showroomPreview || cfg.stereoTest || !GetHost().supported) return {};
    wchar_t text[128]{};
    const auto n = GetEnvironmentVariableW(L"RF1VR_DEPTH_EFFECTS",text,_countof(text));
    if(!n || n >= _countof(text)) return {};
    // Keep in sync with DepthSettings.Apply. Distances are in metres except the AO radius (cm).
    int v[9]{};
    constexpr int low[]  = {1,0,5,2,0,0,0,10,0};
    constexpr int high[] = {1,100,200,150,2,100,2000,3000,0xffffff};
    wchar_t* p = text;
    for(unsigned i=0; i<std::size(v); ++i) {
        wchar_t* end{};
        const long value = wcstol(p,&end,10);
        if(end == p || *end != (i+1 == std::size(v) ? 0 : L',') || value < low[i] || value > high[i]) return {};
        v[i] = value;
        p = end+1;
    }
    return {v[1],v[2],v[3],v[4],v[5],v[6],v[7],v[8]};
}
const Settings& Options() {
    static const auto s = Read();
    return s;
}

struct Failure { HRESULT hr; const char* stage; };
void Check(HRESULT hr, const char* stage) {
    if(FAILED(hr)) throw Failure{hr,stage};
}

struct Eye {
    IDirect3DResource9* colour;
    IDirect3DSurface9* depth;
    const float* projection;
};

struct CameraBasis {
    float view[12]{};
    float origin[3]{};
    float driver[3]{}, forward[3]{};
    bool valid{};
};
CameraBasis cameras[2];

// Hold the game's actual REARVIEW target only until the scene has finished.
// The game may still sample it. Only our private copies cross into D3D12.
struct RearPass {
    ComPtr<IDirect3DSurface9> target;
    D3DMATRIX view{}, projection{};
    bool seen{};
} rearPass;
struct RearImage {
    ComPtr<IDirect3DTexture9> texture;
    float axes[3][4]{};
    bool ready{}, shared{};
} rear[2];

struct SunProjection {
    float x{}, y{}, z{}, u{}, v{}, visibility{};
};
SunProjection ProjectSun(const filters::Atmospherics& a, const CameraBasis& camera, const float* m) {
    if(!camera.valid) return {};
    const float* v = camera.view;
    auto axis = [&](unsigned i) { return a.x*v[i] + a.y*v[i+4] + a.z*v[i+8]; };
    SunProjection sun{axis(0),axis(1),axis(2)};
    if(sun.z <= .01f) return sun;
    sun.u = .5f+.5f*(m[0]*sun.x/sun.z+m[8]);
    sun.v = .5f-.5f*(m[5]*sun.y/sun.z+m[9]);
    const float edge = std::min({sun.u,sun.v,1-sun.u,1-sun.v});
    sun.visibility = std::clamp(edge*12.f,0.f,1.f)*std::clamp((a.y+.04f)*10.f,0.f,1.f);
    return sun;
}

// One small allocator ring. All eyes use the same scratch pair in queue order.
// Both eyes are acquired and recorded before any part of a stereo frame is submitted.
struct Pipeline {
    ComPtr<IDirect3DDevice9On12> interop;
    ComPtr<ID3D12Device> dev;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12Fence> fence;
    static constexpr unsigned Slots = 4;
    static constexpr unsigned TimingFrames = 2400;
    ComPtr<ID3D12CommandAllocator> allocators[Slots];
    ComPtr<ID3D12GraphicsCommandList> cmd;
    ComPtr<ID3D12RootSignature> root;
    ComPtr<ID3D12PipelineState> aoPass, blendPass, shaftPass, lampPass, meterPass;
    ComPtr<ID3D12Resource> grid, samplesReadback;
    D3D12_CPU_DESCRIPTOR_HANDLE gridRT{};
    static constexpr UINT EyeBytes = 64*32*4;
    unsigned meterEyes[Slots]{}, generation[Slots]{};
    ComPtr<ID3D12DescriptorHeap> views, targets;
    ComPtr<ID3D12Resource> depthCopy, ambient, shafts, sceneCopy, maskCopy, lamps, constants;
    ComPtr<ID3D12Resource> atlas, atlasUpload;
    D3D12_CPU_DESCRIPTOR_HANDLE halfRT{}, sceneRT{}, shaftRT{}, lampRT{};
    static constexpr UINT ConstantStride = 512;
    BYTE* mapped{};
    UINT width{}, height{};
    DXGI_FORMAT colourFormat{}, depthFormat{};
    bool Linear() const {
        return colourFormat == DXGI_FORMAT_R16G16B16A16_FLOAT || colourFormat == DXGI_FORMAT_R16G16B16A16_TYPELESS;
    }
    DXGI_SAMPLE_DESC samples{};
    UINT64 submitted{};
    ComPtr<ID3D12QueryHeap> timer;
    ComPtr<ID3D12Resource> timestamps;
    UINT64 frequency{};
    unsigned measured{};
    double totalMs{}, worstMs{};

    ~Pipeline() {
        if(submitted && fence->GetCompletedValue() < submitted)
            fence->SetEventOnCompletion(submitted,nullptr); // only on reset, never during a frame
    }

    void Open(IDirect3DDevice9* device) {
        Check(device->QueryInterface(IID_PPV_ARGS(&interop)),"D3D9On12 interop");
        Check(interop->GetD3D12Device(IID_PPV_ARGS(&dev)),"D3D12 device");
        Check(RenderQueue(dev.Get(), &queue),"queue");
        Check(dev->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&fence)),"fence");
        for(auto& allocator : allocators)
            Check(dev->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT,IID_PPV_ARGS(&allocator)),"allocator");
        Check(dev->CreateCommandList(0,D3D12_COMMAND_LIST_TYPE_DIRECT,allocators[0].Get(),nullptr,IID_PPV_ARGS(&cmd)),"command list");
        Check(cmd->Close(),"initial close");

        D3D12_DESCRIPTOR_RANGE range[] = {{D3D12_DESCRIPTOR_RANGE_TYPE_SRV,6,0,0,0},
                                          {D3D12_DESCRIPTOR_RANGE_TYPE_SRV,1,7,0,6}};
        D3D12_DESCRIPTOR_RANGE mirror{D3D12_DESCRIPTOR_RANGE_TYPE_SRV,1,6,0,0};
        D3D12_ROOT_PARAMETER args[3]{};
        args[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        args[0].DescriptorTable = {2,range};
        args[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_CBV;
        args[1].Descriptor = {0,0};
        args[2].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        args[2].DescriptorTable = {1,&mirror};
        D3D12_STATIC_SAMPLER_DESC sampler{};
        sampler.Filter = D3D12_FILTER_MIN_MAG_LINEAR_MIP_POINT;
        sampler.AddressU = sampler.AddressV = sampler.AddressW = D3D12_TEXTURE_ADDRESS_MODE_CLAMP;
        sampler.MaxAnisotropy = 1;
        sampler.ComparisonFunc = D3D12_COMPARISON_FUNC_ALWAYS;
        sampler.ShaderVisibility = D3D12_SHADER_VISIBILITY_PIXEL;
        D3D12_STATIC_SAMPLER_DESC samplers[] = {sampler,sampler};
        auto& clouds = samplers[1];
        clouds.ShaderRegister = 1;
        clouds.AddressU = clouds.AddressV = D3D12_TEXTURE_ADDRESS_MODE_WRAP;
        clouds.Filter = D3D12_FILTER_MIN_MAG_MIP_LINEAR;
        clouds.MaxLOD = cloud::Levels-1;
        D3D12_ROOT_SIGNATURE_DESC layout{3,args,2,samplers};
        ComPtr<ID3DBlob> blob;
        Check(D3D12SerializeRootSignature(&layout,D3D_ROOT_SIGNATURE_VERSION_1,&blob,nullptr),"signature");
        Check(dev->CreateRootSignature(0,blob->GetBufferPointer(),blob->GetBufferSize(),IID_PPV_ARGS(&root)),"root");
        // The seven shared views are immutable. t6 changes per eye in the allocator's fence-protected slot.
        D3D12_DESCRIPTOR_HEAP_DESC heap{D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,7+2*Slots,D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE};
        Check(dev->CreateDescriptorHeap(&heap,IID_PPV_ARGS(&views)),"shader views");
        heap = {D3D12_DESCRIPTOR_HEAP_TYPE_RTV,5};
        Check(dev->CreateDescriptorHeap(&heap,IID_PPV_ARGS(&targets)),"render targets");
        halfRT = sceneRT = targets->GetCPUDescriptorHandleForHeapStart();
        sceneRT.ptr += dev->GetDescriptorHandleIncrementSize(heap.Type);
        shaftRT.ptr = sceneRT.ptr + dev->GetDescriptorHandleIncrementSize(heap.Type);
        lampRT.ptr = shaftRT.ptr + dev->GetDescriptorHandleIncrementSize(heap.Type);

        gridRT.ptr = lampRT.ptr + dev->GetDescriptorHandleIncrementSize(heap.Type);

        // Constants no longer fit in the 64-DWORD root signature. Give each
        // eye its own aligned slice of the existing fence-protected frame ring.
        D3D12_HEAP_PROPERTIES upload{D3D12_HEAP_TYPE_UPLOAD};
        D3D12_RESOURCE_DESC cb{D3D12_RESOURCE_DIMENSION_BUFFER,0,ConstantStride*2*Slots,1,1,1,DXGI_FORMAT_UNKNOWN,
            {1,0},D3D12_TEXTURE_LAYOUT_ROW_MAJOR,D3D12_RESOURCE_FLAG_NONE};
        Check(dev->CreateCommittedResource(&upload,D3D12_HEAP_FLAG_NONE,&cb,D3D12_RESOURCE_STATE_GENERIC_READ,
            nullptr,IID_PPV_ARGS(&constants)),"scene constants");
        const D3D12_RANGE noRead{};
        Check(constants->Map(0,&noRead,reinterpret_cast<void**>(&mapped)),"map scene constants");

        // Only two 64-bit timestamps per completed frame are read by the CPU.
        D3D12_QUERY_HEAP_DESC q{D3D12_QUERY_HEAP_TYPE_TIMESTAMP,Slots*2};
        D3D12_HEAP_PROPERTIES readback{D3D12_HEAP_TYPE_READBACK};
        D3D12_RESOURCE_DESC buffer{D3D12_RESOURCE_DIMENSION_BUFFER,0,Slots*16,1,1,1,DXGI_FORMAT_UNKNOWN,
                                   {1,0},D3D12_TEXTURE_LAYOUT_ROW_MAJOR};
        if(SUCCEEDED(queue->GetTimestampFrequency(&frequency)) && frequency &&
           SUCCEEDED(dev->CreateQueryHeap(&q,IID_PPV_ARGS(&timer))))
            dev->CreateCommittedResource(&readback,D3D12_HEAP_FLAG_NONE,&buffer,D3D12_RESOURCE_STATE_COPY_DEST,
                                         nullptr,IID_PPV_ARGS(&timestamps));
    }

    // A single immutable atlas for both eyes. Record its upload on the first
    // command list and free staging only when that submission has retired.
    bool UploadClouds() {
        const BYTE* src = cloud::Pixels();
        if(!src) return false;
        D3D12_RESOURCE_DESC tex{D3D12_RESOURCE_DIMENSION_TEXTURE2D,0,cloud::Size,cloud::Size,1,cloud::Levels,
            DXGI_FORMAT_B8G8R8A8_UNORM,{1,0}};
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT levels[cloud::Levels];
        UINT64 bytes{};
        dev->GetCopyableFootprints(&tex,0,cloud::Levels,0,levels,nullptr,nullptr,&bytes);
        D3D12_RESOURCE_DESC buffer{D3D12_RESOURCE_DIMENSION_BUFFER,0,bytes,1,1,1,DXGI_FORMAT_UNKNOWN,
                                   {1,0},D3D12_TEXTURE_LAYOUT_ROW_MAJOR};
        D3D12_HEAP_PROPERTIES upload{D3D12_HEAP_TYPE_UPLOAD}, gpu{D3D12_HEAP_TYPE_DEFAULT};
        BYTE* dst{};
        D3D12_RANGE none{};
        if(FAILED(dev->CreateCommittedResource(&gpu,D3D12_HEAP_FLAG_NONE,&tex,D3D12_RESOURCE_STATE_COPY_DEST,
                                              nullptr,IID_PPV_ARGS(&atlas))) ||
           FAILED(dev->CreateCommittedResource(&upload,D3D12_HEAP_FLAG_NONE,&buffer,D3D12_RESOURCE_STATE_GENERIC_READ,
                                              nullptr,IID_PPV_ARGS(&atlasUpload))) ||
           FAILED(atlasUpload->Map(0,&none,reinterpret_cast<void**>(&dst)))) return false;
        for(auto& level : levels) {
            const auto& d = level.Footprint;
            for(unsigned y=0;y<d.Height;++y,src+=d.Width*4)
                memcpy(dst+level.Offset+y*d.RowPitch,src,d.Width*4);
        }
        atlasUpload->Unmap(0,nullptr);
        for(unsigned i=0;i<cloud::Levels;++i) {
            D3D12_TEXTURE_COPY_LOCATION to{atlas.Get(),D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX};
            D3D12_TEXTURE_COPY_LOCATION from{atlasUpload.Get(),D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT};
            to.SubresourceIndex = i;
            from.PlacedFootprint = levels[i];
            cmd->CopyTextureRegion(&to,0,0,0,&from,nullptr);
        }
        Barrier(atlas.Get(),D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        return true;
    }

    void Timings(unsigned slot) {
        if(!timestamps || submitted < Slots || submitted >= TimingFrames + Slots) return;
        const D3D12_RANGE range{slot*16,slot*16+16}, none{};
        void* ptr{};
        if(FAILED(timestamps->Map(0,&range,&ptr))) return;
        const auto pair = static_cast<UINT64*>(ptr)+slot*2;
        const double ms = (pair[1]-pair[0])*1000.0/frequency;
        timestamps->Unmap(0,&none);
        totalMs += ms;
        worstMs = std::max(worstMs,ms);
        if(++measured == 120) {
            Log("depth effects: GPU mean %.3f ms, worst %.3f ms over 120 frames",totalMs/measured,worstMs);
            measured = 0;
            totalMs = worstMs = 0;
        }
    }

    void Configure(const D3D12_RESOURCE_DESC& z, const D3D12_RESOURCE_DESC& scene) {
        if(!(scene.Flags & D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET) || z.Width != scene.Width || z.Height != scene.Height ||
           z.SampleDesc.Count != scene.SampleDesc.Count || z.MipLevels != 1 || z.DepthOrArraySize != 1)
            throw Failure{E_INVALIDARG,"incompatible surfaces"};
        width = UINT(z.Width);
        height = z.Height;
        samples = z.SampleDesc;
        depthFormat = z.Format;
        colourFormat = scene.Format;
        const bool multi = samples.Count > 1;
        const bool d16 = z.Format == DXGI_FORMAT_D16_UNORM || z.Format == DXGI_FORMAT_R16_TYPELESS;
        if(!d16 && z.Format != DXGI_FORMAT_D24_UNORM_S8_UINT && z.Format != DXGI_FORMAT_R24G8_TYPELESS)
            throw Failure{E_NOTIMPL,"unsupported depth format"};
        Log("depth effects: %ux%u depth=%d colour=%d samples=%u, AO %d radius %d cm range %d m quality %d haze %d",
            width,height,z.Format,scene.Format,samples.Count,Options().strength,Options().radius,Options().range,
            Options().quality,Options().density);
        auto copy = z;
        copy.Alignment = 0;
        copy.Flags = multi ? D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL : D3D12_RESOURCE_FLAG_NONE;
        copy.Format = d16 ? DXGI_FORMAT_R16_TYPELESS : DXGI_FORMAT_R24G8_TYPELESS;
        D3D12_HEAP_PROPERTIES gpu{D3D12_HEAP_TYPE_DEFAULT};
        Check(dev->CreateCommittedResource(&gpu,D3D12_HEAP_FLAG_NONE,&copy,D3D12_RESOURCE_STATE_COPY_DEST,nullptr,
                                            IID_PPV_ARGS(&depthCopy)),"depth copy");
        auto handle = views->GetCPUDescriptorHandleForHeapStart();
        D3D12_SHADER_RESOURCE_VIEW_DESC srv{};
        srv.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
        srv.Format = d16 ? DXGI_FORMAT_R16_UNORM : DXGI_FORMAT_R24_UNORM_X8_TYPELESS;
        srv.ViewDimension = multi ? D3D12_SRV_DIMENSION_TEXTURE2DMS : D3D12_SRV_DIMENSION_TEXTURE2D;
        if(!multi) srv.Texture2D.MipLevels = 1;
        dev->CreateShaderResourceView(depthCopy.Get(),&srv,handle);
        handle.ptr += dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        srv.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
        srv.Texture2D.MipLevels = 1;
        srv.Format = DXGI_FORMAT_R16G16_FLOAT;
        if(Options().strength) {
            D3D12_RESOURCE_DESC ao{D3D12_RESOURCE_DIMENSION_TEXTURE2D,0,(width+1)/2,(height+1)/2,1,1,srv.Format,
                                   {1,0},D3D12_TEXTURE_LAYOUT_UNKNOWN,D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET};
            Check(dev->CreateCommittedResource(&gpu,D3D12_HEAP_FLAG_NONE,&ao,D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
                                                nullptr,IID_PPV_ARGS(&ambient)),"half-resolution AO");
            dev->CreateRenderTargetView(ambient.Get(),nullptr,halfRT);
        }
        dev->CreateShaderResourceView(ambient.Get(),&srv,handle); // null SRV in haze-only mode
        handle.ptr += dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        // Keep descriptors immutable across live changes. Only active effects issue draws or copies.
        if(filters::MayUseShafts()) {
            D3D12_RESOURCE_DESC rays{D3D12_RESOURCE_DIMENSION_TEXTURE2D,0,(width+3)/4,(height+3)/4,1,1,srv.Format,
                                     {1,0},D3D12_TEXTURE_LAYOUT_UNKNOWN,D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET};
            Check(dev->CreateCommittedResource(&gpu,D3D12_HEAP_FLAG_NONE,&rays,D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
                                               nullptr,IID_PPV_ARGS(&shafts)),"quarter-resolution shafts");
            dev->CreateRenderTargetView(shafts.Get(),nullptr,shaftRT);
        }
        dev->CreateShaderResourceView(shafts.Get(),&srv,handle);

        D3D12_GRAPHICS_PIPELINE_STATE_DESC ps{};
        ps.pRootSignature = root.Get();
        ps.VS = {depthFullscreen,sizeof depthFullscreen};
        ps.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
        ps.RasterizerState.FillMode = D3D12_FILL_MODE_SOLID;
        ps.RasterizerState.CullMode = D3D12_CULL_MODE_NONE;
        ps.RasterizerState.DepthClipEnable = TRUE;
        ps.SampleMask = UINT_MAX;
        ps.SampleDesc.Count = 1;
        ps.NumRenderTargets = 1;
        ps.RTVFormats[0] = srv.Format;
        auto& blend = ps.BlendState.RenderTarget[0];
        blend.RenderTargetWriteMask = D3D12_COLOR_WRITE_ENABLE_ALL;
        if(ambient) {
            ps.PS = multi ? D3D12_SHADER_BYTECODE{depthOcclusionMS,sizeof depthOcclusionMS}
                          : D3D12_SHADER_BYTECODE{depthOcclusion,sizeof depthOcclusion};
            Check(dev->CreateGraphicsPipelineState(&ps,IID_PPV_ARGS(&aoPass)),"AO shader");
        }
        if(shafts) {
            ps.PS = multi ? D3D12_SHADER_BYTECODE{depthShaftsMS,sizeof depthShaftsMS}
                          : D3D12_SHADER_BYTECODE{depthShafts,sizeof depthShafts};
            Check(dev->CreateGraphicsPipelineState(&ps,IID_PPV_ARGS(&shaftPass)),"sun shaft shader");
        }
        ps.PS = multi ? D3D12_SHADER_BYTECODE{depthCompositeMS,sizeof depthCompositeMS}
                      : D3D12_SHADER_BYTECODE{depthComposite,sizeof depthComposite};
        ps.SampleDesc = scene.SampleDesc;
        ps.RasterizerState.MultisampleEnable = multi;
        ps.RTVFormats[0] = scene.Format;
        if(scene.Format == DXGI_FORMAT_R16G16B16A16_TYPELESS) ps.RTVFormats[0] = DXGI_FORMAT_R16G16B16A16_FLOAT;
        if(scene.Format == DXGI_FORMAT_B8G8R8A8_TYPELESS) ps.RTVFormats[0] = DXGI_FORMAT_B8G8R8A8_UNORM;
        if(scene.Format == DXGI_FORMAT_B8G8R8X8_TYPELESS) ps.RTVFormats[0] = DXGI_FORMAT_B8G8R8X8_UNORM;
        if(scene.Format == DXGI_FORMAT_R8G8B8A8_TYPELESS) ps.RTVFormats[0] = DXGI_FORMAT_R8G8B8A8_UNORM;
        handle.ptr += dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        srv.Format = ps.RTVFormats[0];
        srv.ViewDimension = multi ? D3D12_SRV_DIMENSION_TEXTURE2DMS : D3D12_SRV_DIMENSION_TEXTURE2D;
        const auto& cfg = GetConfig();
        if(filters::MayMeter() || cfg.appsEdge || cfg.visualTime >= 0 || filters::MayDesaturate() || cfg.sceneReflections || cfg.wetRoad || cfg.nightLighting || cfg.headlights) {
            auto colour = scene;
            colour.Alignment = 0;
            colour.Flags = multi ? D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET : D3D12_RESOURCE_FLAG_NONE;
            Check(dev->CreateCommittedResource(&gpu,D3D12_HEAP_FLAG_NONE,&colour,D3D12_RESOURCE_STATE_COPY_DEST,
                                               nullptr,IID_PPV_ARGS(&sceneCopy)),"aerial perspective colour");
        }
        dev->CreateShaderResourceView(sceneCopy.Get(),&srv,handle);
        handle.ptr += dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        srv.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        if(cfg.appsEdge || cfg.sceneReflections || cfg.wetRoad) {
            auto mask = scene;
            mask.Alignment = 0;
            mask.Format = srv.Format;
            mask.Flags = multi ? D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET : D3D12_RESOURCE_FLAG_NONE;
            Check(dev->CreateCommittedResource(&gpu,D3D12_HEAP_FLAG_NONE,&mask,D3D12_RESOURCE_STATE_COPY_DEST,
                                               nullptr,IID_PPV_ARGS(&maskCopy)),"surface mask");
        }
        dev->CreateShaderResourceView(maskCopy.Get(),&srv,handle);
        handle.ptr += dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        srv.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        srv.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
        srv.Texture2D.MipLevels = 1;
        if(cfg.appsEdge || cfg.nightLighting) {
            D3D12_RESOURCE_DESC glow{D3D12_RESOURCE_DIMENSION_TEXTURE2D,0,(width+3)/4,(height+3)/4,1,1,srv.Format,
                {1,0},D3D12_TEXTURE_LAYOUT_UNKNOWN,D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET};
            Check(dev->CreateCommittedResource(&gpu,D3D12_HEAP_FLAG_NONE,&glow,D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
                                               nullptr,IID_PPV_ARGS(&lamps)),"night lights");
            dev->CreateRenderTargetView(lamps.Get(),nullptr,lampRT);
            auto extract = ps;
            extract.PS = multi ? D3D12_SHADER_BYTECODE{depthLampsMS,sizeof depthLampsMS}
                               : D3D12_SHADER_BYTECODE{depthLamps,sizeof depthLamps};
            extract.SampleDesc = {1,0};
            extract.RasterizerState.MultisampleEnable = FALSE;
            extract.RTVFormats[0] = srv.Format;
            Check(dev->CreateGraphicsPipelineState(&extract,IID_PPV_ARGS(&lampPass)),"lamp extraction");
        }
        dev->CreateShaderResourceView(lamps.Get(),&srv,handle);
        if(filters::MayMeter()) {
            D3D12_RESOURCE_DESC desc{D3D12_RESOURCE_DIMENSION_TEXTURE2D,0,64,32,1,1,DXGI_FORMAT_R8G8B8A8_UNORM,
                {1,0},D3D12_TEXTURE_LAYOUT_UNKNOWN,D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET};
            D3D12_HEAP_PROPERTIES read{D3D12_HEAP_TYPE_READBACK};
            D3D12_RESOURCE_DESC buf{D3D12_RESOURCE_DIMENSION_BUFFER,0,EyeBytes*2*Slots,1,1,1,DXGI_FORMAT_UNKNOWN,
                {1,0},D3D12_TEXTURE_LAYOUT_ROW_MAJOR};
            auto meter = ps;
            meter.SampleDesc = {1,0};
            meter.RasterizerState.MultisampleEnable = FALSE;
            meter.RTVFormats[0] = desc.Format;
            meter.PS = multi ? D3D12_SHADER_BYTECODE{depthMeterGridMS,sizeof depthMeterGridMS}
                             : D3D12_SHADER_BYTECODE{depthMeterGrid,sizeof depthMeterGrid};
            if(SUCCEEDED(dev->CreateCommittedResource(&gpu,D3D12_HEAP_FLAG_NONE,&desc,D3D12_RESOURCE_STATE_RENDER_TARGET,
                          nullptr,IID_PPV_ARGS(&grid))) &&
               SUCCEEDED(dev->CreateCommittedResource(&read,D3D12_HEAP_FLAG_NONE,&buf,D3D12_RESOURCE_STATE_COPY_DEST,
                          nullptr,IID_PPV_ARGS(&samplesReadback))) &&
               SUCCEEDED(dev->CreateGraphicsPipelineState(&meter,IID_PPV_ARGS(&meterPass))))
                dev->CreateRenderTargetView(grid.Get(),nullptr,gridRT);
            else Log("filters: histogram unavailable, keeping the standard meter");
        }
        blend.BlendEnable = TRUE;
        blend.SrcBlend = blend.SrcBlendAlpha = D3D12_BLEND_ONE;
        blend.DestBlend = blend.DestBlendAlpha = D3D12_BLEND_INV_SRC_ALPHA;
        blend.BlendOp = blend.BlendOpAlpha = D3D12_BLEND_OP_ADD;
        blend.LogicOp = D3D12_LOGIC_OP_NOOP;
        blend.RenderTargetWriteMask = D3D12_COLOR_WRITE_ENABLE_RED | D3D12_COLOR_WRITE_ENABLE_GREEN | D3D12_COLOR_WRITE_ENABLE_BLUE;
        Check(dev->CreateGraphicsPipelineState(&ps,IID_PPV_ARGS(&blendPass)),"blend shader");
        rtv.Format = ps.RTVFormats[0];
        rtv.ViewDimension = multi ? D3D12_RTV_DIMENSION_TEXTURE2DMS : D3D12_RTV_DIMENSION_TEXTURE2D;
    }
    D3D12_RENDER_TARGET_VIEW_DESC rtv{};

    void Barrier(ID3D12Resource* r,D3D12_RESOURCE_STATES before,D3D12_RESOURCE_STATES after) {
        D3D12_RESOURCE_BARRIER b{};
        b.Transition = {r,D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,before,after};
        cmd->ResourceBarrier(1,&b);
    }

    void Draw(ID3D12PipelineState* pass,D3D12_CPU_DESCRIPTOR_HANDLE rt,UINT w,UINT h) {
        const D3D12_VIEWPORT viewport{0,0,float(w),float(h),0,1};
        const D3D12_RECT rect{0,0,LONG(w),LONG(h)};
        cmd->RSSetViewports(1,&viewport);
        cmd->RSSetScissorRects(1,&rect);
        cmd->OMSetRenderTargets(1,&rt,FALSE,nullptr);
        cmd->SetPipelineState(pass);
        cmd->DrawInstanced(3,1,0,0);
    }

    void Record(unsigned index, const float* m, ID3D12Resource* colour, ID3D12Resource* depth, ID3D12Resource* mask,
                ID3D12Resource* mirror, const filters::Atmospherics& a, const SunProjection& sun) {
        const auto& s = Options();
        const auto& camera = cameras[index];
        const float* v = camera.view;
        const bool light = shafts && sun.visibility > 0 && (a.rays || a.glow);
        const bool grey = sceneCopy && a.desaturate;
        if(filters::UsesDepth() && (!submitted || submitted % 600 == 0))
            Log("atmosphere: eye %u camera %d sun %.4f %.4f %.4f uv %.4f %.4f forward %.3f visibility %.3f rays %.2f fog %.2f",
                index,camera.valid,a.x,a.y,a.z,sun.u,sun.v,sun.z,sun.visibility,a.rays,a.amount);
        const auto& cfg = Effects();
        const float dark = camera.valid && (a.x || a.y || a.z) ? std::clamp((.10f-a.y)/.20f,0.f,1.f) : 0.f;
        const float night = dark*dark*(3-2*dark);
        const float beams = camera.valid ? cfg.headlights * (headlightState < 0 ? night : float(headlightState)) : 0;
        const bool sample = meterPass && filters::Metering();
        const float shift = camera.valid && sceneCopy ? filters::DayShift() : 0.f;
        const bool copyScene = shift || sample || grey || mask || beams || (night && cfg.nightLighting);
        if((cfg.wetRoad || cfg.sceneReflections || cfg.nightLighting || cfg.headlights) &&
           (!submitted || submitted % 600 == 0 || FrameTracing()))
            Log("driving light: eye %u mask %d reflection %.2f wet %.2f beams %.2f night %.2f copy %d forward %.3f %.3f %.3f",
                index,mask != nullptr,cfg.sceneReflections,cfg.wetRoad,beams,cfg.nightLighting*night,copyScene,
                camera.forward[0],camera.forward[1],camera.forward[2]);
        if((cfg.layeredSky || cfg.cloudShadows) && camera.valid && (!submitted || submitted % 600 == 0))
            Log("clouds: eye %u origin %.3f %.3f %.3f layered %d shadows %.2f",
                index,camera.origin[0],camera.origin[1],camera.origin[2],cfg.layeredSky,cfg.cloudShadows);
        if(!copyScene && !ambient && !light && !cfg.weather && !s.density && !a.amount && !a.horizon && !a.height) return;
        const float values[] = {
            float(width),float(height),1.f/width,1.f/height,
            1/m[0],1/m[5],m[8],m[9],m[10],m[14],s.strength*.01f,s.radius*.01f,
            float(s.range),float(8+4*s.quality),float(s.start),1.f/std::max(s.halfDistance,1),
            (s.colour >> 16)/255.f,((s.colour >> 8)&255)/255.f,(s.colour&255)/255.f,s.density*.01f,
            sun.u,sun.v,a.rays*sun.visibility,a.glow*sun.visibility,
            a.length,a.falloff,a.warmth,a.y,
            v[4],v[5],v[6],camera.valid ? 1.f : 0.f,
            a.amount,a.horizon,grey ? a.desaturate : 0.f,a.height,
            sun.x,sun.y,sun.z,light ? 1.f : 0.f,
            a.windX,a.windZ,a.clouds,cfg.scattering,
            v[0],v[1],v[2],a.obscured,
            v[8],v[9],v[10],cfg.weather && camera.valid && (a.x || a.y || a.z) ? 1.f : 0.f,
            camera.origin[0],camera.origin[1],camera.origin[2],cfg.cloudShadows,
            a.x,a.y,a.z,cfg.layeredSky ? 1.f : 0.f,
            mask ? cfg.sceneReflections : 0.f,mask ? cfg.wetRoad : 0.f,beams,cfg.nightLighting*night,
            camera.driver[0],camera.driver[1],camera.driver[2],Linear() ? 1.f : 0.f,
            camera.forward[0],camera.forward[1],camera.forward[2],shift
        };
        const auto slice = submitted % Slots * 2 + index;
        const auto offset = slice * ConstantStride;
        const auto& image = rear[rear[index].shared ? 0 : index];
        const auto clouds = cloud::Settings(atlas != nullptr);
        static_assert(std::size(values) == 72 && sizeof values + sizeof image.axes + sizeof clouds <= ConstantStride);
        memcpy(mapped+offset+sizeof values+sizeof image.axes,&clouds,sizeof clouds);
        std::memcpy(mapped+offset,values,sizeof values);
        if(mirror) std::memcpy(mapped+offset+sizeof values,image.axes,sizeof image.axes);
        else std::memset(mapped+offset+sizeof values,0,sizeof image.axes);
        cmd->SetGraphicsRootConstantBufferView(1,constants->GetGPUVirtualAddress()+offset);
        const auto step = dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        D3D12_SHADER_RESOURCE_VIEW_DESC srv{};
        srv.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        srv.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
        srv.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
        srv.Texture2D.MipLevels = 1;
        auto cpu = views->GetCPUDescriptorHandleForHeapStart();
        auto gpu = views->GetGPUDescriptorHandleForHeapStart();
        cpu.ptr += SIZE_T(7+slice)*step;
        gpu.ptr += (7+slice)*step;
        dev->CreateShaderResourceView(mirror,&srv,cpu);
        cmd->SetGraphicsRootDescriptorTable(2,gpu);
        Barrier(depth,D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_COPY_SOURCE);
        cmd->CopyResource(depthCopy.Get(),depth);
        Barrier(depth,D3D12_RESOURCE_STATE_COPY_SOURCE,D3D12_RESOURCE_STATE_COMMON);
        Barrier(depthCopy.Get(),D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        if(ambient) {
            Barrier(ambient.Get(),D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,D3D12_RESOURCE_STATE_RENDER_TARGET);
            Draw(aoPass.Get(),halfRT,(width+1)/2,(height+1)/2);
            Barrier(ambient.Get(),D3D12_RESOURCE_STATE_RENDER_TARGET,D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        }
        if(light) {
            Barrier(shafts.Get(),D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,D3D12_RESOURCE_STATE_RENDER_TARGET);
            Draw(shaftPass.Get(),shaftRT,(width+3)/4,(height+3)/4);
            Barrier(shafts.Get(),D3D12_RESOURCE_STATE_RENDER_TARGET,D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        }
        if(mask) {
            Barrier(mask,D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_COPY_SOURCE);
            cmd->CopyResource(maskCopy.Get(),mask);
            Barrier(mask,D3D12_RESOURCE_STATE_COPY_SOURCE,D3D12_RESOURCE_STATE_COMMON);
            Barrier(maskCopy.Get(),D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        }
        if(copyScene) {
            Barrier(colour,D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_COPY_SOURCE);
            cmd->CopyResource(sceneCopy.Get(),colour);
            Barrier(sceneCopy.Get(),D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
            Barrier(colour,D3D12_RESOURCE_STATE_COPY_SOURCE,D3D12_RESOURCE_STATE_RENDER_TARGET);
        } else Barrier(colour,D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_RENDER_TARGET);
        if(sample) {
            Draw(meterPass.Get(),gridRT,64,32);
            Barrier(grid.Get(),D3D12_RESOURCE_STATE_RENDER_TARGET,D3D12_RESOURCE_STATE_COPY_SOURCE);
            D3D12_TEXTURE_COPY_LOCATION dst{}, src{};
            dst.pResource = samplesReadback.Get();
            dst.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
            dst.PlacedFootprint = {slice*EyeBytes,{DXGI_FORMAT_R8G8B8A8_UNORM,64,32,1,256}};
            src.pResource = grid.Get();
            src.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
            cmd->CopyTextureRegion(&dst,0,0,0,&src,nullptr);
            Barrier(grid.Get(),D3D12_RESOURCE_STATE_COPY_SOURCE,D3D12_RESOURCE_STATE_RENDER_TARGET);
        }
        if(lamps && night) {
            Barrier(lamps.Get(),D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,D3D12_RESOURCE_STATE_RENDER_TARGET);
            Draw(lampPass.Get(),lampRT,(width+3)/4,(height+3)/4);
            Barrier(lamps.Get(),D3D12_RESOURCE_STATE_RENDER_TARGET,D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        }
        dev->CreateRenderTargetView(colour,&rtv,sceneRT);
        if(mirror) Barrier(mirror,D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        Draw(blendPass.Get(),sceneRT,width,height);
        if(mirror) Barrier(mirror,D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,D3D12_RESOURCE_STATE_COMMON);
        if(mask) Barrier(maskCopy.Get(),D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,D3D12_RESOURCE_STATE_COPY_DEST);
        if(copyScene) Barrier(sceneCopy.Get(),D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,D3D12_RESOURCE_STATE_COPY_DEST);
        Barrier(colour,D3D12_RESOURCE_STATE_RENDER_TARGET,D3D12_RESOURCE_STATE_COMMON);
        Barrier(depthCopy.Get(),D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,D3D12_RESOURCE_STATE_COPY_DEST);
    }

    int headlightState{-1};
    void Run(const Eye* eyes,unsigned count) {
        const unsigned slot = unsigned(submitted % Slots);
        const auto completed = fence->GetCompletedValue();
        if(completed == UINT64_MAX) throw Failure{DXGI_ERROR_DEVICE_REMOVED,"device lost"};
        if(submitted-completed >= Slots) return; // skip a pair rather than stall the renderer
        Timings(slot);
        // The allocator check above guarantees that this whole pair has completed.
        if(meterEyes[slot] && generation[slot] == filters::MeterGeneration() && filters::Metering()) {
            const D3D12_RANGE range{slot*2*EyeBytes,(slot*2+meterEyes[slot])*EyeBytes}, none{};
            void* data{};
            if(SUCCEEDED(samplesReadback->Map(0,&range,&data))) {
                filters::MeterFrame(static_cast<const BYTE*>(data)+range.Begin,meterEyes[slot]);
                samplesReadback->Unmap(0,&none);
            }
        }
        meterEyes[slot] = 0;
        IDirect3DResource9* originals[8]{};
        ComPtr<ID3D12Resource> acquired[8];
        ID3D12Resource* masks[2]{};
        ID3D12Resource* mirrors[2]{};
        unsigned held = 0;
        UINT64 signal = 0;
        auto release = [&] {
            HRESULT result = S_OK;
            ID3D12Fence* fences[] = {fence.Get()};
            while(held) {
                HRESULT hr = interop->ReturnUnderlyingResource(originals[--held],signal ? 1 : 0,&signal,fences);
                if(FAILED(hr)) result = hr;
            }
            return result;
        };
        try {
            for(unsigned i=0; i<count; ++i) {
                auto acquire = [&](IDirect3DResource9* surface,const char* name) {
                    originals[held] = surface;
                    Check(interop->UnwrapUnderlyingResource(surface,queue.Get(),IID_PPV_ARGS(&acquired[held])),name);
                    return acquired[held++]->GetDesc();
                };
                const auto z = acquire(eyes[i].depth,"unwrap depth");
                const auto scene = acquire(eyes[i].colour,"unwrap scene");
                if(!width) Configure(z,scene);
                if(width != z.Width || height != z.Height || width != scene.Width || height != scene.Height ||
                   depthFormat != z.Format || colourFormat != scene.Format || samples.Count != z.SampleDesc.Count ||
                   samples.Count != scene.SampleDesc.Count || samples.Quality != z.SampleDesc.Quality)
                    throw Failure{E_INVALIDARG,"surface changed without reset"};
            }
            if(maskCopy) for(unsigned i=0; i<count; ++i) {
                auto* surface = lighting::SurfaceMask(i);
                if(!surface || !cameras[i].valid) continue;
                originals[held] = surface;
                if(FAILED(interop->UnwrapUnderlyingResource(surface,queue.Get(),IID_PPV_ARGS(&acquired[held])))) continue;
                auto* mask = acquired[held++].Get();
                const auto desc = mask->GetDesc();
                if(desc.Width == width && desc.Height == height && desc.SampleDesc.Count == samples.Count &&
                   desc.SampleDesc.Quality == samples.Quality && (desc.Format == DXGI_FORMAT_B8G8R8A8_UNORM ||
                   desc.Format == DXGI_FORMAT_B8G8R8A8_TYPELESS)) masks[i] = mask;
            }
            if(count == 2 && (!masks[0] || !masks[1])) masks[0] = masks[1] = nullptr;
            if(masks[0] && Effects().sceneReflections) {
                for(unsigned i=0; i<count; ++i) {
                    if(i && rear[i].shared) { mirrors[i] = mirrors[0]; continue; }
                    if(!rear[i].ready) continue;
                    auto* texture = rear[i].texture.Get();
                    originals[held] = texture;
                    if(FAILED(interop->UnwrapUnderlyingResource(texture,queue.Get(),IID_PPV_ARGS(&acquired[held])))) continue;
                    auto* source = acquired[held++].Get();
                    const auto desc = source->GetDesc();
                    if(desc.SampleDesc.Count == 1 && desc.DepthOrArraySize == 1 && desc.MipLevels == 1 &&
                       !(desc.Flags & D3D12_RESOURCE_FLAG_DENY_SHADER_RESOURCE) &&
                       (desc.Format == DXGI_FORMAT_B8G8R8A8_UNORM || desc.Format == DXGI_FORMAT_B8G8R8A8_TYPELESS))
                        mirrors[i] = source;
                }
                if(count == 2 && (!mirrors[0] || !mirrors[1])) mirrors[0] = mirrors[1] = nullptr;
                if(!submitted || submitted % 600 == 0 || FrameTracing())
                    Log("rear reflection: eyes %u captured %d/%d bound %d/%d shared %d",count,rear[0].ready,
                        count == 2 && rear[1].ready,mirrors[0] != nullptr,mirrors[1] != nullptr,count == 2 && rear[1].shared);
            }
            Check(allocators[slot]->Reset(),"allocator reset");
            Check(cmd->Reset(allocators[slot].Get(),nullptr),"command reset");
            if(!submitted) {
                if(Effects().weather || Effects().appsEdge) {
                    if(!UploadClouds()) { atlas.Reset(); atlasUpload.Reset(); }
                    Log("clouds: %s",atlas ? "1024 RGBA atlas, 11 levels" : "procedural fallback");
                }
                auto handle = views->GetCPUDescriptorHandleForHeapStart();
                handle.ptr += 6*dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
                D3D12_SHADER_RESOURCE_VIEW_DESC view{};
                view.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
                view.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
                view.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
                view.Texture2D.MipLevels = cloud::Levels;
                dev->CreateShaderResourceView(atlas.Get(),&view,handle);
            } else if(atlasUpload && fence->GetCompletedValue() >= 1) atlasUpload.Reset();
            const bool timeFrame = timestamps && submitted < TimingFrames;
            if(timeFrame) cmd->EndQuery(timer.Get(),D3D12_QUERY_TYPE_TIMESTAMP,slot*2);
            ID3D12DescriptorHeap* heaps[] = {views.Get()};
            cmd->SetDescriptorHeaps(1,heaps);
            cmd->SetGraphicsRootSignature(root.Get());
            cmd->SetGraphicsRootDescriptorTable(0,views->GetGPUDescriptorHandleForHeapStart());
            cmd->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            const auto atmosphere = filters::Sky();
            const auto& settings = Effects();
            const int lamp = (settings.followHeadlights && settings.headlights) || filters::Metering() ? lights::State() : -1;
            const int state = settings.followHeadlights && settings.headlights ? lamp : -1;
            if(settings.followHeadlights && (!submitted || state != headlightState))
                Log("driving light: player headlights %d (-1 automatic)",state);
            headlightState = state; // Both eyes use one game sample.
            SunProjection sun[2]{};
            for(unsigned i=0; i<count; ++i) sun[i] = ProjectSun(atmosphere,cameras[i],eyes[i].projection);
            // Asymmetric frusta can put the sun at one eye's edge. Share the fade,
            // retaining separate sun centres and depth occlusion for the two views.
            if(count == 2) sun[0].visibility = sun[1].visibility = std::min(sun[0].visibility,sun[1].visibility);
            filters::View(sun[0].u,sun[0].v,sun[0].visibility*std::clamp(sun[0].z,0.f,1.f),lamp);
            meterEyes[slot] = meterPass && filters::Metering() ? count : 0;
            generation[slot] = filters::MeterGeneration();
            for(unsigned i=0; i<count; ++i)
                Record(i,eyes[i].projection,acquired[i*2+1].Get(),acquired[i*2].Get(),masks[i],mirrors[i],atmosphere,sun[i]);
            if(timeFrame) {
                cmd->EndQuery(timer.Get(),D3D12_QUERY_TYPE_TIMESTAMP,slot*2+1);
                cmd->ResolveQueryData(timer.Get(),D3D12_QUERY_TYPE_TIMESTAMP,slot*2,2,timestamps.Get(),slot*16);
            }
            Check(cmd->Close(),"command close");
            ID3D12CommandList* lists[] = {cmd.Get()};
            queue->ExecuteCommandLists(1,lists);
            Check(queue->Signal(fence.Get(),submitted+1),"signal completion");
            signal = ++submitted;
        } catch(...) { release(); throw; }
        Check(release(),"return surfaces");
        if(submitted == 1) Log("depth effects: first %s frame, projection %.5f %.5f, effective near %.4f m",
            count == 2 ? "stereo" : "desktop",eyes[0].projection[0],eyes[0].projection[5],
            -eyes[0].projection[14]/eyes[0].projection[10]);
    }
};

Pipeline* pipeline{};
bool failed{};
void Process(IDirect3DDevice9* device,const Eye* eyes,unsigned count) noexcept {
    if(!Enabled()) return;
    for(unsigned i=0; i<count; ++i) {
        const float* m = eyes[i].projection;
        if(!m || !eyes[i].colour || !eyes[i].depth || !(m[0] > 0 && m[5] > 0 && m[10] >= 1 && m[14] < 0)) return;
    }
    // The Materials app can switch between SDR and FP16 without a device reset.
    if(count == 2 && hdr::Ready(0) != hdr::Ready(1)) return;
    if(pipeline && pipeline->width && pipeline->Linear() != hdr::Ready(0)) OnReset();
    try {
        if(!pipeline) {
            pipeline = new Pipeline;
            pipeline->Open(device);
        }
        pipeline->Run(eyes,count);
        return;
    } catch(const Failure& f) {
        Log("depth effects: disabled until reset at %s, error %08lx",f.stage,f.hr);
    } catch(...) {
        Log("depth effects: unavailable until reset");
    }
    OnReset();
    failed = true;
}
} // namespace

bool Enabled() noexcept {
    if(failed) return false;
    if(Options().strength || Options().density) return true;
    const auto& cfg = GetConfig();
    return cfg.active && cfg.on12 && !cfg.showroomPreview && !cfg.stereoTest && GetHost().supported && filters::UsesDepth();
}
void ObserveRear(IDirect3DDevice9* device, UINT width, UINT height, const float* view, const float* projection) noexcept {
    auto& pass = rearPass;
    if(pass.seen) { pass.target.Reset(); return; } // ambiguous rear camera
    pass.seen = true;
    const auto& cfg = GetConfig();
    if(!device || !(cfg.sceneReflections || cfg.wetRoad || cfg.appsEdge) ||
       width < 64 || width > 4096 || height < 16 || height > 1024 || width <= height) return;
    D3DVIEWPORT9 vp{};
    D3DSURFACE_DESC d{};
    ComPtr<IDirect3DSurface9> target;
    auto& p = pass.projection;
    std::memcpy(&p,projection,sizeof p);
    std::memcpy(&pass.view,view,sizeof pass.view);
    float origin[3]{};
    if(FAILED(device->GetRenderTarget(0,&target)) || !target || FAILED(target->GetDesc(&d)) ||
       d.Width != width || d.Height != height || d.Format != D3DFMT_A8R8G8B8 || d.MultiSampleType != D3DMULTISAMPLE_NONE ||
       !(d.Usage & D3DUSAGE_RENDERTARGET) || FAILED(device->GetViewport(&vp)) ||
       vp.X || vp.Y || vp.Width != width || vp.Height != height || vp.MinZ != 0 || vp.MaxZ != 1 ||
       !stereo::CameraOrigin(view,origin) ||
       !(p._11 < 0 && p._11 > -16 && p._22 > 0 && p._22 < 64 && p._34 == 1 && p._44 == 0 &&
         p._33 >= 1 && p._43 < 0 && std::abs(p._31) < 1 && std::abs(p._32) < 1)) return;
    pass.target.Swap(target);
}

void FinishRear(IDirect3DDevice9* device, unsigned eye, bool reuse) noexcept {
    ComPtr<IDirect3DSurface9> source;
    source.Swap(rearPass.target);
    rearPass.seen = false;
    auto& image = rear[eye];
    image.ready = false;
    image.shared = eye == 1 && reuse && rear[0].ready;
    if(image.shared) { image.ready = true; return; }
    if(!source || !lighting::SurfaceMask(eye)) return;
    D3DSURFACE_DESC d{}, dest{};
    ComPtr<IDirect3DSurface9> bound, copy;
    if(FAILED(source->GetDesc(&d)) || FAILED(device->GetRenderTarget(0,&bound)) || bound.Get() == source.Get()) return;
    if(!image.texture && FAILED(device->CreateTexture(d.Width,d.Height,1,D3DUSAGE_RENDERTARGET,d.Format,
                                                      D3DPOOL_DEFAULT,&image.texture,nullptr))) return;
    if(FAILED(image.texture->GetSurfaceLevel(0,&copy)) || FAILED(copy->GetDesc(&dest)) ||
       dest.Width != d.Width || dest.Height != d.Height) return;
    const auto hr = device->StretchRect(source.Get(),nullptr,copy.Get(),nullptr,D3DTEXF_NONE);
    const auto& p = rearPass.projection;
    if(FrameTracing())
        Log("rear reflection: eye %u RTT %p %ux%u scale %.4f %.4f snapshot %08lx",
            eye,source.Get(),d.Width,d.Height,p._11,p._22,hr);
    if(FAILED(hr)) return;
    // Transform directions, not positions. The native mirror projection already flips X.
    for(int i=0; i<3; ++i) {
        const auto* row = rearPass.view.m[i];
        image.axes[0][i] = row[0]*p._11 + row[2]*p._31;
        image.axes[1][i] = row[1]*p._22 + row[2]*p._32;
        image.axes[2][i] = row[2];
    }
    image.axes[2][3] = 1;
    image.ready = true;
}

void Camera(unsigned eye, const float* view, const float* drivingView) noexcept {
    auto& c = cameras[eye];
    c = {};
    if(!stereo::CameraOrigin(view,c.origin)) return;
    if(!drivingView) drivingView = view;
    if(!stereo::CameraOrigin(drivingView,c.driver)) return;
    for(int i=0; i<3; ++i) c.forward[i] = drivingView[4*i+2];
    std::copy_n(view,12,c.view);
    c.valid = true;
}
void OnReset() noexcept {
    delete pipeline;
    pipeline = nullptr;
    rearPass = {};
    rear[0] = rear[1] = {};
    failed = false;
}
void Desktop(IDirect3DDevice9* device,IDirect3DSurface9* back,IDirect3DSurface9* depth,const float* projection) noexcept {
    const Eye view{back,depth,projection};
    Process(device,&view,1);
}
void Stereo(IDirect3DDevice9* device,IDirect3DTexture9* left,IDirect3DSurface9* leftDepth,const float* leftProjection,
            IDirect3DTexture9* right,IDirect3DSurface9* rightDepth,const float* rightProjection) noexcept {
    const Eye pair[] = {{left,leftDepth,leftProjection},{right,rightDepth,rightProjection}};
    Process(device,pair,2);
}
} // namespace rf1vr::depth_effects
