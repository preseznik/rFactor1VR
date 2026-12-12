// Neural Rendering mode of the x64 helper: D3D11 frame -> D3D12 DLSS 5 Neural
// Rendering -> D3D11 frame, one still at a time (history reset every frame),
// optionally at reduced resolution and with a full-resolution centre (foveated).
//
// No NVIDIA SDK code is used. The driver's NGX core (_nvngx.dll) and a
// player-supplied nvngx_dlssnr.dll are loaded at run time; the minimal
// interface declarations below follow the MIT-licensed ComfyUI-DLSS5-NR bridge
// (see THIRD_PARTY_NOTICES.md). NVIDIA, DLSS and NGX are NVIDIA trademarks.
#include "neural.h"
#include <d3d11_4.h>
#include <d3d12.h>
#include <d3dcompiler.h>
#include <dxgi1_4.h>
#include <wrl/client.h>
#include <algorithm>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>

using Microsoft::WRL::ComPtr;
namespace {
namespace ngx {
using Result=int;
constexpr Result Success=1;
constexpr int NeuralRendering=18;
constexpr unsigned long long Application=0x0876232Cull;
constexpr char Project[]="c78798d5-4105-4aca-8115-c60a8145c46b";
struct Handle { unsigned int Id; };
// Same virtual order as NGX's parameter object.
struct Parameter {
    virtual void Set(const char*,unsigned long long)=0;
    virtual void Set(const char*,float)=0;
    virtual void Set(const char*,double)=0;
    virtual void Set(const char*,unsigned int)=0;
    virtual void Set(const char*,int)=0;
    virtual void Set(const char*,ID3D11Resource*)=0;
    virtual void Set(const char*,ID3D12Resource*)=0;
    virtual void Set(const char*,void*)=0;
    virtual Result Get(const char*,unsigned long long*) const=0;
    virtual Result Get(const char*,float*) const=0;
    virtual Result Get(const char*,double*) const=0;
    virtual Result Get(const char*,unsigned int*) const=0;
    virtual Result Get(const char*,int*) const=0;
    virtual Result Get(const char*,ID3D11Resource**) const=0;
    virtual Result Get(const char*,ID3D12Resource**) const=0;
    virtual Result Get(const char*,void**) const=0;
    virtual void Reset()=0;
};
struct PathList { const wchar_t* const* path; unsigned int length; };
using LogCallback=void(__cdecl*)(const char*,int,int);
struct Logging { int level; LogCallback callback; void* user; bool exclusive; };
struct CommonInfo { PathList paths; void* internal; Logging logging; };
using CoreInit=Result(__cdecl*)(unsigned long long,const wchar_t*,ID3D12Device*,int,const void*);
using CoreInitProject=Result(__cdecl*)(const char*,int,const char*,const wchar_t*,ID3D12Device*,int,const void*);
using Allocate=Result(__cdecl*)(Parameter**);
using CoreShutdown=Result(__cdecl*)();
// Caller shim exports: the runtime checks the module that calls it.
using ShimInit=Result(__cdecl*)(void*,unsigned long long,const wchar_t*,ID3D12Device*,int,const void*);
using ShimCreate=Result(__cdecl*)(void*,ID3D12GraphicsCommandList*,int,Parameter*,Handle**);
using ShimEvaluate=Result(__cdecl*)(void*,ID3D12GraphicsCommandList*,const Handle*,const Parameter*,void*);
using ShimRelease=Result(__cdecl*)(void*,Handle*);
}

struct NativeFailure : std::runtime_error {
    LONG code;
    NativeFailure(LONG result,const char* message) : std::runtime_error(message),code(result) {}
};
void Check(HRESULT hr,const char* stage) {
    if(SUCCEEDED(hr)) return;
    char line[256]{};
    std::snprintf(line,sizeof line,"%s failed (HRESULT 0x%08lX)",stage,static_cast<unsigned long>(hr));
    throw NativeFailure(hr,line);
}
void CheckNgx(ngx::Result result,const char* stage) {
    if(result==ngx::Success) return;
    char line[256]{};
    std::snprintf(line,sizeof line,"%s failed (NGX 0x%08X). Check compatibility of the GPU, NVIDIA driver and selected runtime.",
                  stage,static_cast<unsigned>(result));
    throw NativeFailure(result,line);
}
template<class T> T Export(HMODULE module,const char* name) {
    auto fn=GetProcAddress(module,name);
    if(!fn) throw std::runtime_error(std::string("missing export ")+name);
    return reinterpret_cast<T>(fn);
}
bool IsFile(const std::filesystem::path& path) {
    const auto a=GetFileAttributesW(path.c_str());
    return a!=INVALID_FILE_ATTRIBUTES && !(a&FILE_ATTRIBUTE_DIRECTORY);
}
// Use the installed driver only. Never take a core override from the game or runtime folder.
HMODULE LoadCore() {
    wchar_t folder[MAX_PATH]{};DWORD bytes=sizeof(folder);
    if(RegGetValueW(HKEY_LOCAL_MACHINE,L"SOFTWARE\\NVIDIA Corporation\\Global\\NGXCore",L"FullPath",RRF_RT_REG_SZ,nullptr,folder,&bytes)==ERROR_SUCCESS) {
        const auto core=std::filesystem::path(folder)/L"_nvngx.dll";
        if(core.is_absolute() && IsFile(core))if(auto m=LoadLibraryW(core.c_str()))return m;
    }
    if(auto m=LoadLibraryExW(L"_nvngx.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32))return m;
    wchar_t windows[MAX_PATH]{};
    const auto length=GetWindowsDirectoryW(windows,MAX_PATH);
    if(!length || length>=MAX_PATH)return nullptr;
    const auto store=std::filesystem::path(windows)/L"System32"/L"DriverStore"/L"FileRepository";
    struct Candidate { std::filesystem::path path; ULONGLONG stamp; };
    std::vector<Candidate> candidates;
    WIN32_FIND_DATAW found{};
    const auto search=FindFirstFileW((store/L"nv*.inf_*").c_str(),&found);
    if(search!=INVALID_HANDLE_VALUE) {
        do {
            if(!(found.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY))continue;
            const auto core=store/found.cFileName/L"_nvngx.dll";
            WIN32_FILE_ATTRIBUTE_DATA data{};
            if(GetFileAttributesExW(core.c_str(),GetFileExInfoStandard,&data) && !(data.dwFileAttributes&FILE_ATTRIBUTE_DIRECTORY))
                candidates.push_back({core,(ULONGLONG(data.ftLastWriteTime.dwHighDateTime)<<32)|data.ftLastWriteTime.dwLowDateTime});
        } while(FindNextFileW(search,&found));
        FindClose(search);
    }
    std::sort(candidates.begin(),candidates.end(),[](const Candidate& a,const Candidate& b){return a.stamp>b.stamp;});
    for(const auto& c:candidates)if(auto m=LoadLibraryW(c.path.c_str()))return m;
    return nullptr;
}

struct Handle { HANDLE value{}; ~Handle(){if(value)CloseHandle(value);} };

// D3D11 (shared with the game) <-> D3D12 (Neural Rendering) on one adapter.
// The frame is processed in one or two stages, each its own NGX feature: the
// whole picture (optionally at reduced resolution) and, when foveated, the
// centre at full resolution. Each stage's change (result minus its input) is
// added to the full-resolution frame, so a smaller stage softens the neural
// look rather than the picture itself.
class Neural {
public:
    Neural(const rf1vr::bridge::Shared& shared,const std::filesystem::path& runtime,const std::filesystem::path& shim,FILE* log):
        width_(shared.width),height_(shared.height),format_(DXGI_FORMAT(shared.format)),log_(log) {
        Devices(shared.adapter);
        if (GetEnvironmentVariableW(L"RF1VR_NEURAL_GPU_TIMES",nullptr,0)) InitializeTimings();
        Modules(runtime,shim);
        Resources();
        Initialize(runtime);
        Configure(rf1vr::bridge::Clamped(shared.neural)); // The settings at start, so the first frame needs no rebuild.
    }
    ~Neural() {
        ReleaseStages();
        if(coreShutdown_)coreShutdown_();
        if(event_)CloseHandle(event_);
        for(auto m:{shimModule_,runtimeModule_,coreModule_})if(m)FreeLibrary(m);
    }
    ID3D11Device* Device11() const {return device11_.Get();}
    void Process(ID3D11Texture2D* input,ID3D11Texture2D* output,rf1vr::bridge::NeuralSettings settings,bool resetHistory=false) {
        settings=rf1vr::bridge::Clamped(settings);
        Configure(settings);
        // The desktop hook sends no requests in menus. Do not carry the last race's
        // smoothing history across a pause or a trip back to the garage.
        const auto now=GetTickCount64();
        if(resetHistory || now-lastRequest_>500) historyValid_=resultValid_=false;
        lastRequest_=now;
        if(settings.passes!=lastPasses_ || settings.mix!=lastMix_) {
            char line[96]{};std::snprintf(line,sizeof(line),"neural passes=%d mix=%.2f style=%d",settings.passes,settings.mix,settings.style);Note(line);
            lastPasses_=settings.passes;lastMix_=settings.mix;
        }
        ++sequence_;
        LARGE_INTEGER start{};QueryPerformanceCounter(&start);
        // The helper owns both keyed textures until the completion fence below.
        // Bind them directly, avoiding two private BGRA buffers and two full-frame copies.
        if(input!=input8_.Get() || output!=output8_.Get()) {
            input8_=input; output8_=output;
            Check(device11_->CreateShaderResourceView(input,nullptr,&inputView_),"shared input view");
            Check(device11_->CreateRenderTargetView(output,nullptr,&output8Target_),"shared output target");
        }
        const bool timing=timingReady_ && sequence_%120==1;
        if(timing) {
            context11_->Begin(disjoint_.Get());
            context11_->End(stageTicks_[0].Get());
        }
        for(auto& stage:stages_) Crop(stage);
        if(timing) context11_->End(stageTicks_[1].Get());
        Check(context4_->Signal(inputFence11_.Get(),sequence_),"signal input");context11_->Flush();
        Check(queue_->Wait(inputFence12_.Get(),sequence_),"wait input");
        Check(allocator_->Reset(),"allocator reset");Check(list_->Reset(allocator_.Get(),nullptr),"list reset");
        if(timing) list_->EndQuery(ticks12_.Get(),D3D12_QUERY_TYPE_TIMESTAMP,0);
        for(auto& stage:stages_) {
            Barrier(stage.color12.Get(),D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
            Barrier(stage.output12.Get(),D3D12_RESOURCE_STATE_COMMON,D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            Bind(stage);
            params_->Set("DLSSNR.Reset",1); // Independent frames; temporal smoothing is done in Compose.
            for(int pass=0;pass<settings.passes;++pass) {
                if(pass) {
                    // Chain: this pass starts from the previous pass's result.
                    Barrier(stage.output12.Get(),D3D12_RESOURCE_STATE_UNORDERED_ACCESS,D3D12_RESOURCE_STATE_COPY_SOURCE);
                    Barrier(stage.color12.Get(),D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,D3D12_RESOURCE_STATE_COPY_DEST);
                    list_->CopyResource(stage.color12.Get(),stage.output12.Get());
                    Barrier(stage.color12.Get(),D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
                    Barrier(stage.output12.Get(),D3D12_RESOURCE_STATE_COPY_SOURCE,D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
                }
                // Later passes refine without applying the look twice (community multi-pass practice).
                params_->Set("DLSSNR.Intensity",pass?1.0f:settings.intensity);
                params_->Set("DLSSNR.LocalToneStrength",pass?0.0f:settings.tone);
                params_->Set("DLSSNR.LocalStructureStrength",pass?(settings.structure<1?settings.structure:1.0f):settings.structure);
                CheckNgx(shimEvaluate_(evaluate_,list_.Get(),stage.feature,params_,nullptr),"Neural Rendering EvaluateFeature");
            }
            Barrier(stage.color12.Get(),D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,D3D12_RESOURCE_STATE_COMMON);
            Barrier(stage.output12.Get(),D3D12_RESOURCE_STATE_UNORDERED_ACCESS,D3D12_RESOURCE_STATE_COMMON);
        }
        if(timing) {
            list_->EndQuery(ticks12_.Get(),D3D12_QUERY_TYPE_TIMESTAMP,1);
            list_->ResolveQueryData(ticks12_.Get(),D3D12_QUERY_TYPE_TIMESTAMP,0,2,tickReadback_.Get(),0);
        }
        Check(list_->Close(),"list close");
        ID3D12CommandList* lists[]{list_.Get()};queue_->ExecuteCommandLists(1,lists);
        Check(queue_->Signal(outputFence12_.Get(),sequence_),"signal output");
        Check(context4_->Wait(outputFence11_.Get(),sequence_),"wait output");
        if(timing) context11_->End(stageTicks_[2].Get());
        Compose(settings.mix);
        if(timing) {
            context11_->End(stageTicks_[3].Get());
            context11_->End(disjoint_.Get());
        }
        Check(context4_->Signal(completion_.Get(),sequence_),"signal completion");context11_->Flush();
        Check(completion_->SetEventOnCompletion(sequence_,event_),"completion event");
        if(WaitForSingleObject(event_,4000)!=WAIT_OBJECT_0)throw std::runtime_error("neural GPU timeout");
        if(timing) LogTimings();
        // Frame cost (CPU wait for the whole round trip): the first frames after a change, then every 600.
        LARGE_INTEGER end{},frequency{};QueryPerformanceCounter(&end);QueryPerformanceFrequency(&frequency);
        const double ms=double(end.QuadPart-start.QuadPart)*1000/double(frequency.QuadPart);
        timeSum_+=ms;++timeFrames_;
        if(timeFrames_<=3 || timeFrames_%600==0) {
            char line[96]{};std::snprintf(line,sizeof(line),"neural frame ms=%.2f average=%.2f frames=%u",ms,timeSum_/timeFrames_,timeFrames_);Note(line);
        }
    }
private:
    void InitializeTimings() {
        D3D11_QUERY_DESC query{D3D11_QUERY_TIMESTAMP_DISJOINT,0};
        if(FAILED(device11_->CreateQuery(&query,&disjoint_))) return;
        query.Query=D3D11_QUERY_TIMESTAMP;
        for(auto& tick:stageTicks_) if(FAILED(device11_->CreateQuery(&query,&tick))) return;
        D3D12_QUERY_HEAP_DESC heap{D3D12_QUERY_HEAP_TYPE_TIMESTAMP,2,0};
        if(FAILED(device12_->CreateQueryHeap(&heap,IID_PPV_ARGS(&ticks12_))) ||
           FAILED(queue_->GetTimestampFrequency(&frequency12_)) || !frequency12_) return;
        D3D12_HEAP_PROPERTIES props{}; props.Type=D3D12_HEAP_TYPE_READBACK;
        props.CreationNodeMask=props.VisibleNodeMask=1;
        D3D12_RESOURCE_DESC buffer{};
        buffer.Dimension=D3D12_RESOURCE_DIMENSION_BUFFER; buffer.Width=2*sizeof(UINT64);
        buffer.Height=1; buffer.DepthOrArraySize=1; buffer.MipLevels=1; buffer.SampleDesc.Count=1;
        buffer.Layout=D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        timingReady_=SUCCEEDED(device12_->CreateCommittedResource(&props,D3D12_HEAP_FLAG_NONE,&buffer,
            D3D12_RESOURCE_STATE_COPY_DEST,nullptr,IID_PPV_ARGS(&tickReadback_)));
    }
    void LogTimings() {
        // The normal compose fence already completed. Do not flush or wait to collect a sample.
        D3D11_QUERY_DATA_TIMESTAMP_DISJOINT disjoint{};
        if(context11_->GetData(disjoint_.Get(),&disjoint,sizeof(disjoint),D3D11_ASYNC_GETDATA_DONOTFLUSH)!=S_OK ||
           disjoint.Disjoint || !disjoint.Frequency) return;
        UINT64 times[4];
        for(unsigned i=0;i<4;i++)
            if(context11_->GetData(stageTicks_[i].Get(),&times[i],sizeof(times[i]),D3D11_ASYNC_GETDATA_DONOTFLUSH)!=S_OK) return;
        D3D12_RANGE range{0,2*sizeof(UINT64)};
        void *mapped=nullptr;
        if(FAILED(tickReadback_->Map(0,&range,&mapped))) return;
        const auto *ticks=static_cast<const UINT64*>(mapped);
        const double evaluation=(ticks[1]-ticks[0])*1000./frequency12_;
        D3D12_RANGE empty{0,0}; tickReadback_->Unmap(0,&empty);
        char line[160];
        std::snprintf(line,sizeof(line),"GPU request %llu crop_ms %.3f evaluate_ms %.3f compose_ms %.3f",
                      sequence_,(times[1]-times[0])*1000./disjoint.Frequency,evaluation,
                      (times[3]-times[2])*1000./disjoint.Frequency);
        Note(line);
    }
    bool timingReady_{};
    UINT64 frequency12_{};
    ComPtr<ID3D11Query> disjoint_,stageTicks_[4];
    ComPtr<ID3D12QueryHeap> ticks12_;
    ComPtr<ID3D12Resource> tickReadback_;
    struct Stage {
        UINT width{},height{};
        float rect[4]{0,0,1,1}; // Source area of the frame (uv).
        ComPtr<ID3D11Texture2D> source11,color11,output11;ComPtr<ID3D12Resource> color12,output12;
        ComPtr<ID3D11ShaderResourceView> sourceView,outputView;
        ComPtr<ID3D11RenderTargetView> sourceTarget,colorTarget,outputTarget;
        ngx::Handle* feature{};
    };
    void Note(const char* text) {if(log_){std::fprintf(log_,"%s\n",text);std::fflush(log_);}}
    void Devices(LUID adapterId) {
        ComPtr<IDXGIFactory4> factory;Check(CreateDXGIFactory1(IID_PPV_ARGS(&factory)),"dxgi factory");
        Check(factory->EnumAdapterByLuid(adapterId,IID_PPV_ARGS(&adapter_)),"game adapter");
        DXGI_ADAPTER_DESC1 desc{};Check(adapter_->GetDesc1(&desc),"adapter description");
        char line[128]{};
        std::snprintf(line,sizeof line,"adapter %04X:%04X, input %ux%u, format %u",
                      desc.VendorId,desc.DeviceId,width_,height_,unsigned(format_));
        Note(line);
        if(desc.VendorId!=0x10de)throw std::runtime_error("Select an NVIDIA graphics adapter in Video to use Neural Rendering.");
        Check(D3D12CreateDevice(adapter_.Get(),D3D_FEATURE_LEVEL_12_0,IID_PPV_ARGS(&device12_)),"d3d12 device");
        D3D12_COMMAND_QUEUE_DESC q{};q.Type=D3D12_COMMAND_LIST_TYPE_DIRECT;
        Check(device12_->CreateCommandQueue(&q,IID_PPV_ARGS(&queue_)),"queue");
        Check(device12_->CreateCommandAllocator(q.Type,IID_PPV_ARGS(&allocator_)),"allocator");
        Check(device12_->CreateCommandList(0,q.Type,allocator_.Get(),nullptr,IID_PPV_ARGS(&list_)),"command list");
        Check(list_->Close(),"initial close");
        const D3D_FEATURE_LEVEL levels[]{D3D_FEATURE_LEVEL_11_0};
        Check(D3D11CreateDevice(adapter_.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,0,levels,1,D3D11_SDK_VERSION,&device11_,nullptr,&context11_),"d3d11 device");
        Check(device11_.As(&device5_),"d3d11 device5");Check(context11_.As(&context4_),"d3d11 context4");
    }
    void Modules(const std::filesystem::path& runtime,const std::filesystem::path& shim) {
        Note("Loading the installed NVIDIA NGX core and the selected Neural Rendering runtime");
        coreModule_=LoadCore();
        if(!coreModule_)throw std::runtime_error("Cannot load the NVIDIA NGX core (_nvngx.dll). Check the NVIDIA driver installation.");
        const auto nr=runtime/L"nvngx_dlssnr.dll";
        if(!IsFile(nr))throw std::runtime_error("nvngx_dlssnr.dll not found in the runtime folder");
        runtimeModule_=LoadLibraryExW(nr.c_str(),nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
        if(!runtimeModule_)Check(HRESULT_FROM_WIN32(GetLastError()),"Load nvngx_dlssnr.dll");
        shimModule_=LoadLibraryExW(shim.c_str(),nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
        if(!shimModule_)Check(HRESULT_FROM_WIN32(GetLastError()),"Load nvngx.dll_rfactor1vr.dll from the launcher");
        coreInit_=Export<ngx::CoreInit>(coreModule_,"NVSDK_NGX_D3D12_Init_Ext");
        coreInitProject_=reinterpret_cast<ngx::CoreInitProject>(GetProcAddress(coreModule_,"NVSDK_NGX_D3D12_Init_ProjectID"));
        allocate_=Export<ngx::Allocate>(coreModule_,"NVSDK_NGX_D3D12_AllocateParameters");
        coreShutdown_=Export<ngx::CoreShutdown>(coreModule_,"NVSDK_NGX_D3D12_Shutdown");
        init_=Export<void*>(runtimeModule_,"NVSDK_NGX_D3D12_Init_Ext");
        create_=Export<void*>(runtimeModule_,"NVSDK_NGX_D3D12_CreateFeature");
        evaluate_=Export<void*>(runtimeModule_,"NVSDK_NGX_D3D12_EvaluateFeature");
        release_=Export<void*>(runtimeModule_,"NVSDK_NGX_D3D12_ReleaseFeature");
        shimInit_=Export<ngx::ShimInit>(shimModule_,"DLSSNR_CallInit");
        shimCreate_=Export<ngx::ShimCreate>(shimModule_,"DLSSNR_CallCreate");
        shimEvaluate_=Export<ngx::ShimEvaluate>(shimModule_,"DLSSNR_CallEvaluate");
        shimRelease_=Export<ngx::ShimRelease>(shimModule_,"DLSSNR_CallRelease");
    }
    static D3D11_TEXTURE2D_DESC Describe(UINT width,UINT height,DXGI_FORMAT format,UINT bind,UINT misc) {
        D3D11_TEXTURE2D_DESC d{};d.Width=width;d.Height=height;d.MipLevels=d.ArraySize=1;d.Format=format;
        d.SampleDesc.Count=1;d.Usage=D3D11_USAGE_DEFAULT;d.BindFlags=bind;d.MiscFlags=misc;return d;
    }
    void Resources() {
        const char* shader=R"(
            Texture2D<float4> image:register(t0);
            Texture2D<float4> fullOut:register(t1);
            Texture2D<float4> fullSource:register(t2);
            Texture2D<float4> centreOut:register(t3);
            Texture2D<float4> centreSource:register(t4);
            Texture2D<float4> extra:register(t5);
            SamplerState linearClamp:register(s0);
            cbuffer Constants:register(b0) { float4 rect; float4 options; } // options: mix, centre on, feather
            struct V { float4 position:SV_Position; float2 uv:TEXCOORD0; };
            V VS(uint id:SV_VertexID) { V v; v.uv=float2((id<<1)&2,id&2); v.position=float4(v.uv*float2(2,-2)+float2(-1,1),0,1); return v; }
            // Sample once to seed the reference, neural input and output identically.
            void CropPS(V v,out float4 original:SV_Target0,out float4 colour:SV_Target1,out float4 initial:SV_Target2) {
                original=colour=initial=float4(image.SampleLevel(linearClamp,lerp(rect.xy,rect.zw,v.uv),0).rgb,1);
            }
            float4 ComposePS(V v):SV_Target {
                float3 o=image.Load(int3(int2(v.position.xy),0)).rgb;
                float3 d=saturate(fullOut.SampleLevel(linearClamp,v.uv,0).rgb)-fullSource.SampleLevel(linearClamp,v.uv,0).rgb;
                if(options.y>0.5) {
                    float2 c=(v.uv-rect.xy)/(rect.zw-rect.xy);
                    if(all(c>0) && all(c<1)) {
                        float edge=min(min(c.x,1-c.x),min(c.y,1-c.y));
                        float3 centre=saturate(centreOut.SampleLevel(linearClamp,c,0).rgb)-centreSource.SampleLevel(linearClamp,c,0).rgb;
                        d=lerp(d,centre,smoothstep(0,options.z,edge));
                    }
                }
                return float4(d,1);
            }
            // Box average of the change over options.x full-resolution texels (bilinear taps); options.zw = texel.
            float4 DownPS(V v):SV_Target {
                float3 sum=0;
                const int k=int(options.x*0.5)-1;float n=0;
                for(int y=-k;y<=k;y+=2) for(int x=-k;x<=k;x+=2){sum+=image.SampleLevel(linearClamp,v.uv+float2(x,y)*options.zw,0).rgb;++n;}
                return float4(sum/n,1);
            }
            // History towards the current low-frequency change: image = history, fullOut = current change,
            // fullSource/centreOut = this/previous frame at the same low resolution. Blocks whose picture
            // changed take the current change (no halos behind moving edges). options: y = still weight, zw = motion range.
            float4 BlendPS(V v):SV_Target {
                int3 p=int3(int2(v.position.xy),0);
                float motion=0;
                [unroll] for(int y=-1;y<=1;++y) [unroll] for(int x=-1;x<=1;++x) {
                    int3 q=p+int3(x,y,0);float3 e=abs(fullSource.Load(q).rgb-centreOut.Load(q).rgb);
                    motion=max(motion,max(e.r,max(e.g,e.b)));
                }
                return lerp(image.Load(p),fullOut.Load(p),lerp(options.y,1,smoothstep(options.z,options.w,motion)));
            }
            // The change with its low frequencies from the smoothed history, then kept over frames
            // where the game's own picture did not move (no motion vectors, so moving areas use
            // the current frame and leave no trails). image = this frame, fullOut = change,
            // fullSource/centreOut = current/smoothed low frequencies, centreSource = previous frame,
            // extra = previous result. options: x = still weight, y = history valid, zw = motion range.
            float4 TemporalPS(V v):SV_Target {
                int3 p=int3(int2(v.position.xy),0);
                float3 d=fullOut.Load(p).rgb-fullSource.SampleLevel(linearClamp,v.uv,0).rgb+centreOut.SampleLevel(linearClamp,v.uv,0).rgb;
                if(options.y<0.5) return float4(d,1);
                float motion=0;
                [unroll] for(int y=-1;y<=1;++y) [unroll] for(int x=-1;x<=1;++x) {
                    int3 q=p+int3(x,y,0);float3 e=abs(image.Load(q).rgb-centreSource.Load(q).rgb);
                    motion=max(motion,max(e.r,max(e.g,e.b)));
                }
                return float4(lerp(extra.Load(p).rgb,d,lerp(options.x,1,smoothstep(options.z,options.w,motion))),1);
            }
            // Original + change, blended with the original by mix (options.x).
            float4 ApplyPS(V v):SV_Target {
                int3 p=int3(int2(v.position.xy),0);float3 o=image.Load(p).rgb;
                return float4(lerp(o,saturate(o+fullOut.Load(p).rgb),options.x),1);
            })";
        ComPtr<ID3DBlob> vertex,crop,compose,down,blend,temporal,apply;
        Check(D3DCompile(shader,std::strlen(shader),nullptr,nullptr,nullptr,"DownPS","ps_5_0",0,0,&down,nullptr),"compile down");
        Check(D3DCompile(shader,std::strlen(shader),nullptr,nullptr,nullptr,"BlendPS","ps_5_0",0,0,&blend,nullptr),"compile blend");
        Check(D3DCompile(shader,std::strlen(shader),nullptr,nullptr,nullptr,"TemporalPS","ps_5_0",0,0,&temporal,nullptr),"compile temporal");
        Check(D3DCompile(shader,std::strlen(shader),nullptr,nullptr,nullptr,"ApplyPS","ps_5_0",0,0,&apply,nullptr),"compile apply");
        Check(device11_->CreatePixelShader(down->GetBufferPointer(),down->GetBufferSize(),nullptr,&downPs_),"down ps");
        Check(device11_->CreatePixelShader(blend->GetBufferPointer(),blend->GetBufferSize(),nullptr,&blendPs_),"blend ps");
        Check(device11_->CreatePixelShader(temporal->GetBufferPointer(),temporal->GetBufferSize(),nullptr,&temporalPs_),"temporal ps");
        Check(device11_->CreatePixelShader(apply->GetBufferPointer(),apply->GetBufferSize(),nullptr,&applyPs_),"apply ps");
        // Previous game frame and two full-resolution results for the still-area history.
        auto previous=Describe(width_,height_,format_,D3D11_BIND_SHADER_RESOURCE,0);
        Check(device11_->CreateTexture2D(&previous,nullptr,&previous8_),"previous");
        Check(device11_->CreateShaderResourceView(previous8_.Get(),nullptr,&previousView_),"previous view");
        auto result=Describe(width_,height_,DXGI_FORMAT_R16G16B16A16_FLOAT,D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET,0);
        for(int i=0;i<2;++i) {
            Check(device11_->CreateTexture2D(&result,nullptr,&result11_[i]),"result");
            Check(device11_->CreateShaderResourceView(result11_[i].Get(),nullptr,&resultView_[i]),"result view");
            Check(device11_->CreateRenderTargetView(result11_[i].Get(),nullptr,&resultTarget_[i]),"result target");
        }
        // Change at full resolution, and its 1/4-resolution average: current and two history buffers.
        auto delta=Describe(width_,height_,DXGI_FORMAT_R16G16B16A16_FLOAT,D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET,0);
        Check(device11_->CreateTexture2D(&delta,nullptr,&delta11_),"delta");
        Check(device11_->CreateShaderResourceView(delta11_.Get(),nullptr,&deltaView_),"delta view");
        Check(device11_->CreateRenderTargetView(delta11_.Get(),nullptr,&deltaTarget_),"delta target");
        lowWidth_=std::max<UINT>(1,(width_+LowScale()-1)/LowScale());lowHeight_=std::max<UINT>(1,(height_+LowScale()-1)/LowScale());
        auto low=Describe(lowWidth_,lowHeight_,DXGI_FORMAT_R16G16B16A16_FLOAT,D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET,0);
        for(int i=0;i<2;++i) {
            Check(device11_->CreateTexture2D(&low,nullptr,&lowInput11_[i]),"low input");
            Check(device11_->CreateShaderResourceView(lowInput11_[i].Get(),nullptr,&lowInputView_[i]),"low input view");
            Check(device11_->CreateRenderTargetView(lowInput11_[i].Get(),nullptr,&lowInputTarget_[i]),"low input target");
        }
        for(int i=0;i<3;++i) {
            Check(device11_->CreateTexture2D(&low,nullptr,&low11_[i]),"low");
            Check(device11_->CreateShaderResourceView(low11_[i].Get(),nullptr,&lowView_[i]),"low view");
            Check(device11_->CreateRenderTargetView(low11_[i].Get(),nullptr,&lowTarget_[i]),"low target");
        }
        Check(D3DCompile(shader,std::strlen(shader),nullptr,nullptr,nullptr,"VS","vs_5_0",0,0,&vertex,nullptr),"compile vs");
        Check(D3DCompile(shader,std::strlen(shader),nullptr,nullptr,nullptr,"CropPS","ps_5_0",0,0,&crop,nullptr),"compile crop");
        Check(D3DCompile(shader,std::strlen(shader),nullptr,nullptr,nullptr,"ComposePS","ps_5_0",0,0,&compose,nullptr),"compile compose");
        Check(device11_->CreateVertexShader(vertex->GetBufferPointer(),vertex->GetBufferSize(),nullptr,&vs_),"vs");
        Check(device11_->CreatePixelShader(crop->GetBufferPointer(),crop->GetBufferSize(),nullptr,&cropPs_),"crop ps");
        Check(device11_->CreatePixelShader(compose->GetBufferPointer(),compose->GetBufferSize(),nullptr,&composePs_),"compose ps");
        D3D11_BUFFER_DESC constants{};constants.ByteWidth=32;constants.Usage=D3D11_USAGE_DEFAULT;constants.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
        Check(device11_->CreateBuffer(&constants,nullptr,&constants_),"constants");
        D3D11_SAMPLER_DESC sampler{};sampler.Filter=D3D11_FILTER_MIN_MAG_MIP_LINEAR;
        sampler.AddressU=sampler.AddressV=sampler.AddressW=D3D11_TEXTURE_ADDRESS_CLAMP;sampler.MaxLOD=D3D11_FLOAT32_MAX;
        Check(device11_->CreateSamplerState(&sampler,&sampler_),"sampler");
        ShareFence(inputFence12_,inputFence11_);ShareFence(outputFence12_,outputFence11_);
        Check(device5_->CreateFence(0,D3D11_FENCE_FLAG_NONE,IID_PPV_ARGS(&completion_)),"completion fence");
        event_=CreateEventW(nullptr,FALSE,FALSE,nullptr);
        if(!event_)throw std::runtime_error("completion event");
    }
    void Initialize(const std::filesystem::path& runtime) {
        const std::wstring folder=runtime.wstring();
        const wchar_t* paths[]{folder.c_str()};
        ngx::CommonInfo common{};common.paths={paths,1};
        Note("Initializing NGX core");
        ngx::Result core{};
        for(int version=0x13;version<=0x20 && core!=ngx::Success && coreInitProject_;++version)
            core=coreInitProject_(ngx::Project,0,"1.0",folder.c_str(),device12_.Get(),version,nullptr);
        for(int version=0x13;version<=0x20 && core!=ngx::Success;++version)
            core=coreInit_(ngx::Application,folder.c_str(),device12_.Get(),version,&common);
        CheckNgx(core,"NGX core initialization (versions 0x13 through 0x20)");
        Note("Initializing Neural Rendering runtime");
        CheckNgx(shimInit_(init_,ngx::Application,folder.c_str(),device12_.Get(),0x15,&common),"Neural Rendering Init_Ext");
        CheckNgx(allocate_(&params_),"NGX AllocateParameters");
        if(!params_)throw std::runtime_error("NGX AllocateParameters returned no parameters");
    }
    // Rebuilds the stages when the style, resolution or foveation changes (the GPU is idle here).
    void Configure(const rf1vr::bridge::NeuralSettings& settings) {
        // A full-resolution frame needs no separate centre.
        const int foveation=settings.resolution<100?settings.foveation:0;
        if(!stages_.empty() && settings.style==style_ && settings.resolution==resolution_ && foveation==foveation_)return;
        ReleaseStages();
        const auto scaled=[](UINT size,int percent){return std::max<UINT>(64,UINT((uint64_t(size)*unsigned(percent)+50)/100));};
        stages_.reserve(2);
        Stage full;full.width=scaled(width_,settings.resolution);full.height=scaled(height_,settings.resolution);
        stages_.push_back(std::move(full));
        if(foveation) {
            Stage centre;centre.width=scaled(width_,foveation);centre.height=scaled(height_,foveation);
            const float x=.5f*(1-float(centre.width)/float(width_)),y=.5f*(1-float(centre.height)/float(height_));
            centre.rect[0]=x;centre.rect[1]=y;centre.rect[2]=1-x;centre.rect[3]=1-y;
            stages_.push_back(std::move(centre));
        }
        for(auto& stage:stages_){StageResources(stage);Create(stage,settings.style);}
        style_=settings.style;resolution_=settings.resolution;foveation_=foveation;timeSum_=0;timeFrames_=0;historyValid_=resultValid_=false;
        char line[200]{};std::snprintf(line,sizeof(line),"neural ready %ux%u format=%u style=%d resolution=%d%% stage=%ux%u foveation=%d%%%s",
            width_,height_,unsigned(format_),style_,resolution_,stages_[0].width,stages_[0].height,foveation_,foveation_?"":" (off)");
        Note(line);
    }
    void ReleaseStages() {
        for(auto& stage:stages_)if(stage.feature && release_)shimRelease_(release_,stage.feature);
        stages_.clear();
    }
    void StageResources(Stage& stage) {
        auto d=Describe(stage.width,stage.height,DXGI_FORMAT_R16G16B16A16_FLOAT,D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET,0);
        Check(device11_->CreateTexture2D(&d,nullptr,&stage.source11),"stage source");
        d=Describe(stage.width,stage.height,DXGI_FORMAT_R16G16B16A16_FLOAT,D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET|D3D11_BIND_UNORDERED_ACCESS,
            D3D11_RESOURCE_MISC_SHARED_NTHANDLE|D3D11_RESOURCE_MISC_SHARED);
        Check(device11_->CreateTexture2D(&d,nullptr,&stage.color11),"shared colour");
        Check(device11_->CreateTexture2D(&d,nullptr,&stage.output11),"shared output");
        Share(stage.color11.Get(),stage.color12);Share(stage.output11.Get(),stage.output12);
        Check(device11_->CreateShaderResourceView(stage.source11.Get(),nullptr,&stage.sourceView),"stage source view");
        Check(device11_->CreateShaderResourceView(stage.output11.Get(),nullptr,&stage.outputView),"output view");
        Check(device11_->CreateRenderTargetView(stage.source11.Get(),nullptr,&stage.sourceTarget),"stage source target");
        Check(device11_->CreateRenderTargetView(stage.color11.Get(),nullptr,&stage.colorTarget),"colour target");
        Check(device11_->CreateRenderTargetView(stage.output11.Get(),nullptr,&stage.outputTarget),"output target");
    }
    // Points the shared NGX parameters at one stage's textures.
    void Bind(const Stage& stage) {
        const auto w=stage.width,h=stage.height;
        params_->Set("DLSSNR.Width",w);params_->Set("DLSSNR.Height",h);
        params_->Set("DLSSNR.Color",stage.color12.Get());params_->Set("DLSSNR.Output",stage.output12.Get());params_->Set("DLSSNR.Backbuffer",stage.output12.Get());
        params_->Set("DLSSNR.ColorSubrectWidth",w);params_->Set("DLSSNR.ColorSubrectHeight",h);
        params_->Set("DLSSNR.OutputSubrectWidth",w);params_->Set("DLSSNR.OutputSubrectHeight",h);
    }
    void Create(Stage& stage,int style) {
        Bind(stage);params_->Set("DLSSNR.Enabled",1);
        params_->Set("DLSSNR.Reset",1);params_->Set("DLSSNR.Style",style);params_->Set("DLSSNR.Hint.Render.Preset",3);
        params_->Set("DLSSNR.Intensity",1.0f);params_->Set("DLSSNR.LocalToneStrength",1.0f);params_->Set("DLSSNR.LocalStructureStrength",1.0f);
        params_->Set("DLSSNR.SkinStructureStrength",-1.0f);params_->Set("DLSSNR.UseAutoMask",0);params_->Set("DLSSNR.UICorrection",0);
        params_->Set("DLSSNR.ScalingRatio",1.0f);params_->Set("DLSSNR.Upscaling",0);
        params_->Set("DLSSNR.MVec",static_cast<ID3D12Resource*>(nullptr));
        Check(allocator_->Reset(),"allocator reset");Check(list_->Reset(allocator_.Get(),nullptr),"list reset");
        char line[128]{};
        std::snprintf(line,sizeof line,"Neural Rendering CreateFeature %ux%u, style %d",stage.width,stage.height,style);
        Note(line);
        CheckNgx(shimCreate_(create_,list_.Get(),ngx::NeuralRendering,params_,&stage.feature),line);
        if(!stage.feature)throw std::runtime_error("NGX CreateFeature returned no feature handle");
        Check(list_->Close(),"create close");
        ID3D12CommandList* lists[]{list_.Get()};queue_->ExecuteCommandLists(1,lists);
        ComPtr<ID3D12Fence> fence;Check(device12_->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&fence)),"create fence");
        Handle wait{CreateEventW(nullptr,FALSE,FALSE,nullptr)};
        if(!wait.value)Check(HRESULT_FROM_WIN32(GetLastError()),"feature creation event");
        Check(queue_->Signal(fence.Get(),1),"create signal");Check(fence->SetEventOnCompletion(1,wait.value),"create wait");
        if(WaitForSingleObject(wait.value,10000)!=WAIT_OBJECT_0)throw std::runtime_error("feature creation timeout");
    }
    void Share(ID3D11Texture2D* texture,ComPtr<ID3D12Resource>& shared) {
        ComPtr<IDXGIResource1> resource;Check(texture->QueryInterface(IID_PPV_ARGS(&resource)),"dxgi resource");
        HANDLE handle{};Check(resource->CreateSharedHandle(nullptr,DXGI_SHARED_RESOURCE_READ|DXGI_SHARED_RESOURCE_WRITE,nullptr,&handle),"texture handle");
        const auto hr=device12_->OpenSharedHandle(handle,IID_PPV_ARGS(&shared));CloseHandle(handle);Check(hr,"open texture");
    }
    void ShareFence(ComPtr<ID3D12Fence>& fence,ComPtr<ID3D11Fence>& opened) {
        Check(device12_->CreateFence(0,D3D12_FENCE_FLAG_SHARED,IID_PPV_ARGS(&fence)),"shared fence");
        HANDLE handle{};Check(device12_->CreateSharedHandle(fence.Get(),nullptr,GENERIC_ALL,nullptr,&handle),"fence handle");
        const auto hr=device5_->OpenSharedFence(handle,IID_PPV_ARGS(&opened));CloseHandle(handle);Check(hr,"open fence");
    }
    void Draw(ID3D11PixelShader* shader,const float (&constants)[8],ID3D11ShaderResourceView* const* views,UINT count,
              ID3D11RenderTargetView* target,UINT width,UINT height,const Stage* crop=nullptr) {
        context11_->UpdateSubresource(constants_.Get(),0,nullptr,constants,0,0);
        D3D11_VIEWPORT viewport{0,0,float(width),float(height),0,1};context11_->RSSetViewports(1,&viewport);
        context11_->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context11_->VSSetShader(vs_.Get(),nullptr,0);context11_->PSSetShader(shader,nullptr,0);
        context11_->PSSetShaderResources(0,count,views);
        auto* buffer=constants_.Get();context11_->PSSetConstantBuffers(0,1,&buffer);
        auto* sampler=sampler_.Get();context11_->PSSetSamplers(0,1,&sampler);
        if(crop) {
            ID3D11RenderTargetView* targets[]{target,crop->colorTarget.Get(),crop->outputTarget.Get()};
            context11_->OMSetRenderTargets(3,targets,nullptr);
        } else context11_->OMSetRenderTargets(1,&target,nullptr);
        context11_->Draw(3,0);context11_->ClearState();
    }
    void Crop(const Stage& stage) {
        const float constants[8]{stage.rect[0],stage.rect[1],stage.rect[2],stage.rect[3],0,0,0,0};
        ID3D11ShaderResourceView* views[]{inputView_.Get()};
        Draw(cropPs_.Get(),constants,views,1,stage.sourceTarget.Get(),stage.width,stage.height,&stage);
    }
    // Original frame plus each stage's change, then blended with the original by mix.
    // DLSS 5 decides its local tone afresh every frame and amplifies tiny input
    // differences (a few one-level pixels shifted whole patches of the picture), which
    // flickers. The change's low frequencies (1/4 resolution) are therefore averaged
    // over a few frames; fine detail stays from the current frame, so motion keeps no trails.
    void Compose(float mix) {
        const auto& full=stages_[0];
        const Stage* centre=stages_.size()>1?&stages_[1]:nullptr;
        float constants[8]{0,0,1,1,1,centre?1.f:0.f,.12f,0};
        if(centre)std::memcpy(constants,centre->rect,sizeof(centre->rect));
        ID3D11ShaderResourceView* views[]{inputView_.Get(),full.outputView.Get(),full.sourceView.Get(),
            centre?centre->outputView.Get():full.outputView.Get(),centre?centre->sourceView.Get():full.sourceView.Get()};
        Draw(composePs_.Get(),constants,views,5,deltaTarget_.Get(),width_,height_);
        const float down[8]{0,0,0,0,float(LowScale()),0,1.f/float(width_),1.f/float(height_)};
        ID3D11ShaderResourceView* deltaOnly[]{deltaView_.Get()};
        Draw(downPs_.Get(),down,deltaOnly,1,lowTarget_[0].Get(),lowWidth_,lowHeight_);
        // The game's own frame at the same low resolution, to see which blocks moved.
        const int nextInput=1-lowInput_;
        ID3D11ShaderResourceView* inputOnly[]{inputView_.Get()};
        Draw(downPs_.Get(),down,inputOnly,1,lowInputTarget_[nextInput].Get(),lowWidth_,lowHeight_);
        const int next=3-history_; // History ping-pongs between buffers 1 and 2.
        if(historyValid_) {
            const float blend[8]{0,0,0,0,0,LowWeight(),1.f/255,4.f/255};
            ID3D11ShaderResourceView* historyViews[]{lowView_[history_].Get(),lowView_[0].Get(),lowInputView_[nextInput].Get(),lowInputView_[lowInput_].Get()};
            Draw(blendPs_.Get(),blend,historyViews,4,lowTarget_[next].Get(),lowWidth_,lowHeight_);
        } else context11_->CopyResource(low11_[next].Get(),low11_[0].Get());
        lowInput_=nextInput;
        history_=next;historyValid_=true;
        const int nextResult=1-result_;
        const float temporal[8]{0,0,0,0,StillWeight(),resultValid_?1.f:0.f,1.5f/255,6.f/255};
        ID3D11ShaderResourceView* temporalViews[]{inputView_.Get(),deltaView_.Get(),lowView_[0].Get(),lowView_[history_].Get(),
            previousView_.Get(),resultView_[result_].Get()};
        Draw(temporalPs_.Get(),temporal,temporalViews,6,resultTarget_[nextResult].Get(),width_,height_);
        result_=nextResult;resultValid_=true;
        const float apply[8]{0,0,0,0,mix,0,0,0};
        ID3D11ShaderResourceView* applyViews[]{inputView_.Get(),resultView_[result_].Get()};
        Draw(applyPs_.Get(),apply,applyViews,2,output8Target_.Get(),width_,height_);
        context11_->CopyResource(previous8_.Get(),input8_.Get());
    }
    void Barrier(ID3D12Resource* resource,D3D12_RESOURCE_STATES before,D3D12_RESOURCE_STATES after) {
        D3D12_RESOURCE_BARRIER b{};b.Type=D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        b.Transition={resource,D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,before,after};list_->ResourceBarrier(1,&b);
    }
    UINT width_,height_;DXGI_FORMAT format_;FILE* log_;
    ComPtr<IDXGIAdapter1> adapter_;
    ComPtr<ID3D12Device> device12_;ComPtr<ID3D12CommandQueue> queue_;ComPtr<ID3D12CommandAllocator> allocator_;ComPtr<ID3D12GraphicsCommandList> list_;
    ComPtr<ID3D11Device> device11_;ComPtr<ID3D11DeviceContext> context11_;ComPtr<ID3D11Device5> device5_;ComPtr<ID3D11DeviceContext4> context4_;
    ComPtr<ID3D11Texture2D> input8_,output8_;
    ComPtr<ID3D11ShaderResourceView> inputView_;ComPtr<ID3D11RenderTargetView> output8Target_;
    ComPtr<ID3D11VertexShader> vs_;ComPtr<ID3D11PixelShader> cropPs_,composePs_;ComPtr<ID3D11Buffer> constants_;ComPtr<ID3D11SamplerState> sampler_;
    std::vector<Stage> stages_;
    int style_{-1},resolution_{},foveation_{},lastPasses_{};float lastMix_{-1};double timeSum_{};unsigned timeFrames_{};
    // Temporal smoothing of the change's low frequencies (see Compose).
    ComPtr<ID3D11Texture2D> delta11_,low11_[3];ComPtr<ID3D11ShaderResourceView> deltaView_,lowView_[3];
    ComPtr<ID3D11RenderTargetView> deltaTarget_,lowTarget_[3];ComPtr<ID3D11PixelShader> downPs_,blendPs_,temporalPs_,applyPs_;
    ComPtr<ID3D11Texture2D> previous8_,result11_[2];ComPtr<ID3D11ShaderResourceView> previousView_,resultView_[2];ComPtr<ID3D11RenderTargetView> resultTarget_[2];
    int result_{},lowInput_{};bool resultValid_{};
    ComPtr<ID3D11Texture2D> lowInput11_[2];ComPtr<ID3D11ShaderResourceView> lowInputView_[2];ComPtr<ID3D11RenderTargetView> lowInputTarget_[2];
    UINT lowWidth_{},lowHeight_{};int history_{1};bool historyValid_{};
    // Smoothing: texels per history texel and weight of the current frame. In a smoke test
    // with the game's kind of input noise, 4 cut visibly changed pixels about tenfold
    // (8 about fivefold); the weight mattered little.
    static constexpr UINT LowScale(){return 4;}
    static constexpr float LowWeight(){return .25f;}
    // Weight of the current frame where the picture is still (about a 5-frame average).
    static constexpr float StillWeight(){return .2f;}
    ComPtr<ID3D12Fence> inputFence12_,outputFence12_;ComPtr<ID3D11Fence> inputFence11_,outputFence11_,completion_;
    HANDLE event_{};UINT64 sequence_{},lastRequest_{};
    HMODULE coreModule_{},runtimeModule_{},shimModule_{};
    ngx::CoreInit coreInit_{};ngx::CoreInitProject coreInitProject_{};ngx::Allocate allocate_{};ngx::CoreShutdown coreShutdown_{};
    void *init_{},*create_{},*evaluate_{},*release_{};
    ngx::ShimInit shimInit_{};ngx::ShimCreate shimCreate_{};ngx::ShimEvaluate shimEvaluate_{};ngx::ShimRelease shimRelease_{};
    ngx::Parameter* params_{};
};
}

static std::filesystem::path CallerShim() {
    wchar_t self[32768]{};
    DWORD length=GetModuleFileNameW(nullptr,self,_countof(self));
    if(!length || length>=_countof(self))throw std::runtime_error("cannot locate caller shim");
    return std::filesystem::path(self).parent_path()/L"nvngx.dll_rfactor1vr.dll";
}

void ProcessStill(const wchar_t* runtime,BYTE* bgra,UINT width,UINT height,
                  const rf1vr::bridge::NeuralSettings& settings,FILE* log) {
    // No game session is required. Pick the first hardware NVIDIA adapter for a still.
    std::unique_ptr<Neural> neural;
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    if(runtime) {
        ComPtr<IDXGIFactory1> factory;
        Check(CreateDXGIFactory1(IID_PPV_ARGS(&factory)),"DXGI factory");
        rf1vr::bridge::Shared shared{};
        for(UINT i=0;;++i) {
            ComPtr<IDXGIAdapter1> adapter;
            if(factory->EnumAdapters1(i,&adapter)!=S_OK) throw std::runtime_error("No NVIDIA graphics adapter found");
            DXGI_ADAPTER_DESC1 desc{};
            if(SUCCEEDED(adapter->GetDesc1(&desc)) && desc.VendorId==0x10de && !(desc.Flags&DXGI_ADAPTER_FLAG_SOFTWARE)) {
                shared.adapter=desc.AdapterLuid;
                break;
            }
        }
        shared.width=width;shared.height=height;shared.format=DXGI_FORMAT_B8G8R8A8_UNORM;shared.neural=settings;
        neural=std::make_unique<Neural>(shared,runtime,CallerShim(),log);
        device=neural->Device11();
        device->GetImmediateContext(&context);
    } else {
        Check(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,0,nullptr,0,D3D11_SDK_VERSION,
                                &device,nullptr,&context),"D3D11 transport device");
    }
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width=width;desc.Height=height;desc.MipLevels=desc.ArraySize=desc.SampleDesc.Count=1;
    desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
    D3D11_SUBRESOURCE_DATA pixels{bgra,width*4,0};
    ComPtr<ID3D11Texture2D> input,output,staging;
    desc.BindFlags=D3D11_BIND_SHADER_RESOURCE;
    Check(device->CreateTexture2D(&desc,&pixels,&input),"screenshot upload");
    desc.BindFlags=D3D11_BIND_RENDER_TARGET;
    Check(device->CreateTexture2D(&desc,nullptr,&output),"screenshot result");
    if(neural) neural->Process(input.Get(),output.Get(),settings);
    else context->CopyResource(output.Get(),input.Get());
    desc.Usage=D3D11_USAGE_STAGING;desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;desc.BindFlags=0;
    Check(device->CreateTexture2D(&desc,nullptr,&staging),"screenshot readback");
    context->CopyResource(staging.Get(),output.Get());
    D3D11_MAPPED_SUBRESOURCE map{};
    Check(context->Map(staging.Get(),0,D3D11_MAP_READ,0,&map),"screenshot mapping");
    for(UINT y=0;y<height;++y)
        std::memcpy(bgra+size_t(y)*width*4,static_cast<BYTE*>(map.pData)+size_t(y)*map.RowPitch,width*4);
    context->Unmap(staging.Get(),0);
}

int RunNeural(rf1vr::bridge::Shared& shared,HANDLE request,HANDLE done,HANDLE stop,const std::filesystem::path& runtime,FILE* log) {
    using namespace rf1vr::bridge;
    auto fail=[&](const char* why,HRESULT hr) {
        if(log){std::fprintf(log,"neural failed: %s\n",why);std::fflush(log);}
        shared.error=hr;InterlockedExchange(&shared.status,static_cast<LONG>(Status::Failed));SetEvent(done);return 1;
    };
    if(!Valid(shared) || (shared.format!=DXGI_FORMAT_R8G8B8A8_UNORM && shared.format!=DXGI_FORMAT_B8G8R8A8_UNORM) ||
       shared.width>8192 || shared.height>8192)return fail("unsupported frame",E_INVALIDARG);
    Handle parent{OpenProcess(SYNCHRONIZE,FALSE,shared.parent)};
    if(!parent.value)return fail("parent process",HRESULT_FROM_WIN32(GetLastError()));
    try {
        Neural neural(shared,runtime,CallerShim(),log);
        ComPtr<ID3D11Texture2D> input,output;ComPtr<IDXGIKeyedMutex> inputLock,outputLock;
        Check(neural.Device11()->OpenSharedResource(reinterpret_cast<HANDLE>(static_cast<uintptr_t>(shared.inputHandle)),IID_PPV_ARGS(&input)),"open input");
        Check(neural.Device11()->OpenSharedResource(reinterpret_cast<HANDLE>(static_cast<uintptr_t>(shared.outputHandle)),IID_PPV_ARGS(&output)),"open output");
        for(auto* texture:{input.Get(),output.Get()}) {
            D3D11_TEXTURE2D_DESC d{};
            texture->GetDesc(&d);
            if(d.Width!=shared.width || d.Height!=shared.height || unsigned(d.Format)!=shared.format ||
               d.MipLevels!=1 || d.ArraySize!=1 || d.SampleDesc.Count!=1)
                return fail("Shared textures do not match the game frame. Restart the desktop session.",E_INVALIDARG);
        }
        Check(input.As(&inputLock),"input lock");Check(output.As(&outputLock),"output lock");
        InterlockedExchange(&shared.status,static_cast<LONG>(Status::Ready));
        uint64_t previous{};
        HANDLE waits[]{stop,parent.value,request};
        while(WaitForMultipleObjects(3,waits,FALSE,INFINITE)==WAIT_OBJECT_0+2) {
            const auto sequence=shared.requested;
            if(sequence<=previous)return fail("non-increasing request",E_INVALIDARG);
            if(inputLock->AcquireSync(1,100)!=S_OK)return fail("input ownership",DXGI_ERROR_WAIT_TIMEOUT);
            if(outputLock->AcquireSync(0,100)!=S_OK){inputLock->ReleaseSync(0);return fail("output ownership",DXGI_ERROR_WAIT_TIMEOUT);}
            neural.Process(input.Get(),output.Get(),shared.neural,shared.resetHistory!=0);
            if(outputLock->ReleaseSync(1)!=S_OK || inputLock->ReleaseSync(0)!=S_OK)return fail("ownership release",E_FAIL);
            previous=sequence;shared.completed=sequence;SetEvent(done);
        }
    }
    catch(const NativeFailure& error) {return fail(error.what(),error.code);}
    catch(const std::exception& error) {return fail(error.what(),E_FAIL);}
    InterlockedExchange(&shared.status,static_cast<LONG>(Status::Stopped));
    return 0;
}
