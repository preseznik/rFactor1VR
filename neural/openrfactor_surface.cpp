// Win32 GPU surface for the optional 64-bit Vulkan desktop renderer. The DLL never loads NGX.
#include "../src/desktop_bridge.h"
#include <dxgi1_2.h>
#include <filesystem>

namespace {
using Microsoft::WRL::ComPtr;
using rf1vr::neural::DesktopBridge;
std::unique_ptr<DesktopBridge> bridge;
ComPtr<ID3D11Texture2D> texture;
ComPtr<IDXGIKeyedMutex> mutex;
HANDLE sharedHandle{};
bool failed{};
using Report=void(*)(const char*);
std::wstring environment(const wchar_t* name) {
    DWORD size=GetEnvironmentVariableW(name,nullptr,0);
    if (!size) return {};
    std::wstring value(size,L'\0');
    auto written=GetEnvironmentVariableW(name,value.data(),size);
    if (!written || written>=size) return {};
    value.resize(written); return value;
}
bool start(LUID luid, unsigned w, unsigned h, Report log) {
    const std::filesystem::path helper=environment(L"RF1VR_NEURAL_HELPER"), runtime=environment(L"RF1VR_NEURAL_RUNTIME");
    const auto sha=environment(L"RF1VR_NEURAL_SHA256");
    const auto transport=environment(L"RF1VR_NEURAL_TRANSPORT");
    const bool diagnostic=transport==L"1" || transport==L"2";
    if (!helper.is_absolute() || (!diagnostic && (!runtime.is_absolute() || sha.size()!=64 ||
            sha.find_first_not_of(L"0123456789abcdefABCDEF")!=std::wstring::npos))) return false;
    ComPtr<IDXGIFactory1> factory; ComPtr<IDXGIAdapter1> adapter; ComPtr<ID3D11Device> device;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) return false;
    for (unsigned i=0;;++i) {
        DXGI_ADAPTER_DESC1 desc{};
        if (factory->EnumAdapters1(i,adapter.ReleaseAndGetAddressOf())!=S_OK) return false;
        if (SUCCEEDED(adapter->GetDesc1(&desc)) && desc.AdapterLuid.HighPart==luid.HighPart && desc.AdapterLuid.LowPart==luid.LowPart) break;
    }
    if (FAILED(D3D11CreateDevice(adapter.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&device,nullptr,nullptr))) return false;
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width=w; desc.Height=h; desc.MipLevels=desc.ArraySize=desc.SampleDesc.Count=1;
    desc.Format=DXGI_FORMAT_R8G8B8A8_UNORM; desc.BindFlags=D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE;
    desc.MiscFlags=D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX;
    ComPtr<IDXGIResource> dxgi;
    if (FAILED(device->CreateTexture2D(&desc,nullptr,&texture)) || FAILED(texture.As(&mutex)) ||
        FAILED(texture.As(&dxgi)) || FAILED(dxgi->GetSharedHandle(&sharedHandle))) return false;
    std::wstring args;
    rf1vr::bridge::NeuralSettings look{};
    if (!diagnostic) {
        const auto output=environment(L"RF1VR_NEURAL_LOG");
        if (!std::filesystem::path(output).is_absolute() || !rf1vr::bridge::ParseLook(environment(L"RF1VR_NEURAL").c_str(),look)) return false;
        args=L"\""+runtime.wstring()+L"\" \""+output+L"\" "+sha;
    }
    bridge=std::make_unique<DesktopBridge>(helper.wstring(),log,80,diagnostic?L"--transport":L"--neural",args);
    bridge->RecoverLateFrames();
    bridge->Neural(look);
    bridge->Pipeline(transport==L"2" || environment(L"RF1VR_NEURAL_PIPELINED")==L"1");
    return true;
}
}
// Tune the already approved helper only. Runtime, hash, resolution and style
// remain the launcher's choices for the entire session.
extern "C" __declspec(dllexport) int rfn_tune(int strength,int tone,int detail,int blend,int pipeline) {
    if (!bridge || strength<0 || strength>200 || tone<0 || tone>200 ||
        detail<0 || detail>200 || blend<0 || blend>100) return 0;
    bridge->Retune(strength,tone,detail,blend,pipeline!=0);
    return 1;
}
extern "C" __declspec(dllexport) void rfn_close() {
    bridge.reset(); mutex.Reset(); texture.Reset(); sharedHandle=nullptr; failed=false;
}
// -1 permanently unavailable for this size, 0 starting, 1 ready.
extern "C" __declspec(dllexport) int rfn_prepare(LUID luid,unsigned w,unsigned h,Report log,HANDLE* handle) {
    try {
        if (!failed && !bridge) failed=!start(luid,w,h,log);
        if (failed || bridge->Disabled()) return -1;
        if (!bridge->Prepare(texture.Get())) return bridge->Disabled()?-1:0;
        *handle=sharedHandle; return 1;
    } catch (...) { failed=true; return -1; }
}
extern "C" __declspec(dllexport) int rfn_process(unsigned frame,int reset) {
    if (!bridge || mutex->AcquireSync(1,150)!=S_OK) return -1;
    bool ok=false;
    try {
        if (reset) bridge->ResetHistory();
        ok=bridge->Transfer(texture.Get(),frame);
    } catch (...) { failed=true; }
    if (mutex->ReleaseSync(0)!=S_OK) return -1;
    return ok?(bridge->UsedPriorCorrection()?2:1):0;
}

extern "C" __declspec(dllexport) int rfn_prepare_direct(LUID luid,unsigned w,unsigned h,Report log,HANDLE* in,HANDLE* out) {
    HANDLE scratch{};
    const int ready=rfn_prepare(luid,w,h,log,&scratch);
    if (ready!=1) return ready;
    return bridge->SharedSurfaces(*in,*out)?1:-1;
}

extern "C" __declspec(dllexport) int rfn_process_direct(unsigned frame,int reset) {
    (void)frame;
    try { return bridge && bridge->ProcessShared(reset!=0)?1:0; }
    catch (...) { failed=true; return -1; }
}
