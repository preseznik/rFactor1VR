#include "neural.h"
#include <d3d11.h>
#include <wrl/client.h>
#include <string>
#include <cstdio>
#include <bcrypt.h>

using Microsoft::WRL::ComPtr;
using namespace rf1vr::bridge;
struct Handle {
    HANDLE value{};
    ~Handle() { if(value && value!=INVALID_HANDLE_VALUE) CloseHandle(value); }
};

// Hold a read-only, non-delete-shared handle from verification through the entire processing
// session. The launcher pins the player's chosen file, including after a Steam relaunch.
bool Verified(const std::filesystem::path& runtime,const wchar_t* expected,Handle& file,FILE* log) {
    if(!runtime.is_absolute() || wcslen(expected)!=64) {
        if(log) std::fputs("Invalid runtime folder or SHA-256. Select nvngx_dlssnr.dll again.\n",log);
        return false;
    }
    file.value=CreateFileW((runtime/L"nvngx_dlssnr.dll").c_str(),GENERIC_READ,FILE_SHARE_READ,nullptr,
                           OPEN_EXISTING,FILE_FLAG_SEQUENTIAL_SCAN,nullptr);
    if(file.value==INVALID_HANDLE_VALUE) {
        if(log) std::fputs("Cannot open nvngx_dlssnr.dll for verification.\n",log);
        return false;
    }
    BCRYPT_HASH_HANDLE hash{};
    bool ok=BCryptCreateHash(BCRYPT_SHA256_ALG_HANDLE,&hash,nullptr,0,nullptr,0,0)>=0;
    BYTE buffer[65536],digest[32]{};
    DWORD bytes{};
    while(ok) {
        ok=ReadFile(file.value,buffer,sizeof buffer,&bytes,nullptr)!=FALSE;
        if(!ok || !bytes) break;
        ok=BCryptHashData(hash,buffer,bytes,0)>=0;
    }
    ok=ok && BCryptFinishHash(hash,digest,sizeof digest,0)>=0;
    if(hash) BCryptDestroyHash(hash);
    wchar_t hex[65]{};
    for(int i=0;i<32;++i) swprintf_s(hex+2*i,3,L"%02x",unsigned(digest[i]));
    if(ok && !_wcsicmp(hex,expected)) {
        if(log) {
            std::fprintf(log,"Runtime matches approved SHA-256 %ls\n",hex);
            std::fflush(log);
        }
        return true;
    }
    if(log) std::fputs("Runtime SHA-256 mismatch or read error. Select the runtime again.\n",log);
    return false;
}
int Run(Shared& shared,HANDLE request,HANDLE done,HANDLE stop) {
    auto fail=[&](HRESULT hr) {
        shared.error=hr; InterlockedExchange(&shared.status,static_cast<LONG>(Status::Failed)); SetEvent(done); return 1;
    };
    if(!Valid(shared) || (shared.format!=DXGI_FORMAT_R8G8B8A8_UNORM && shared.format!=DXGI_FORMAT_B8G8R8A8_UNORM))
        return fail(E_INVALIDARG);
    Handle parent{OpenProcess(SYNCHRONIZE,FALSE,shared.parent)};
    if(!parent.value) return fail(HRESULT_FROM_WIN32(GetLastError()));
    ComPtr<IDXGIFactory1> factory; ComPtr<IDXGIAdapter1> adapter;
    HRESULT hr=CreateDXGIFactory1(IID_PPV_ARGS(&factory));
    if(FAILED(hr)) return fail(hr);
    for(UINT i=0;;++i) {
        adapter.Reset();
        if(factory->EnumAdapters1(i,&adapter)!=S_OK) return fail(DXGI_ERROR_NOT_FOUND);
        DXGI_ADAPTER_DESC1 desc{};
        if(SUCCEEDED(adapter->GetDesc1(&desc)) && desc.AdapterLuid.HighPart==shared.adapter.HighPart &&
           desc.AdapterLuid.LowPart==shared.adapter.LowPart) break;
    }
    ComPtr<ID3D11Device> device; ComPtr<ID3D11DeviceContext> context;
    const D3D_FEATURE_LEVEL levels[]{D3D_FEATURE_LEVEL_11_0};
    hr=D3D11CreateDevice(adapter.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,0,levels,1,D3D11_SDK_VERSION,&device,nullptr,&context);
    if(FAILED(hr)) return fail(hr);
    ComPtr<ID3D11Texture2D> input,output; ComPtr<IDXGIKeyedMutex> inputLock,outputLock;
    hr=device->OpenSharedResource(reinterpret_cast<HANDLE>(static_cast<uintptr_t>(shared.inputHandle)),IID_PPV_ARGS(&input));
    if(FAILED(hr)) return fail(hr);
    hr=device->OpenSharedResource(reinterpret_cast<HANDLE>(static_cast<uintptr_t>(shared.outputHandle)),IID_PPV_ARGS(&output));
    if(FAILED(hr)) return fail(hr);
    for(auto texture:{input.Get(),output.Get()}) {
        D3D11_TEXTURE2D_DESC desc{}; texture->GetDesc(&desc);
        if(desc.Width!=shared.width || desc.Height!=shared.height || static_cast<uint32_t>(desc.Format)!=shared.format ||
           desc.SampleDesc.Count!=1 || desc.ArraySize!=1 || desc.MipLevels!=1) return fail(E_INVALIDARG);
    }
    if(FAILED(input.As(&inputLock)) || FAILED(output.As(&outputLock))) return fail(E_NOINTERFACE);
    InterlockedExchange(&shared.status,static_cast<LONG>(Status::Ready));
    uint64_t previous{};
    HANDLE waits[]{stop,parent.value,request};
    while(WaitForMultipleObjects(3,waits,FALSE,INFINITE)==WAIT_OBJECT_0+2) {
        const auto sequence=shared.requested;
        if(sequence<=previous) return fail(E_INVALIDARG);
#ifdef RF1VR_BRIDGE_TEST
        wchar_t fault[32]{}; GetEnvironmentVariableW(L"RF1VR_BRIDGE_TEST_FAULT",fault,32);
        if(wcscmp(fault,L"exit")==0) return 3;
        if(wcscmp(fault,L"stall")==0) { WaitForSingleObject(stop,10000); return 4; }
        if(wcscmp(fault,L"late")==0 && previous==0) Sleep(40);
        if(wcscmp(fault,L"miss-deadline")==0 && previous==0) Sleep(140);
#endif
        if(inputLock->AcquireSync(1,100)!=S_OK) return fail(DXGI_ERROR_WAIT_TIMEOUT);
        if(outputLock->AcquireSync(0,100)!=S_OK) { inputLock->ReleaseSync(0); return fail(DXGI_ERROR_WAIT_TIMEOUT); }
        context->CopyResource(output.Get(),input.Get()); context->Flush();
#ifdef RF1VR_BRIDGE_TEST
        if(wcscmp(fault,L"marker")==0) {
            ComPtr<ID3D11RenderTargetView> view;
            if(SUCCEEDED(device->CreateRenderTargetView(output.Get(),nullptr,&view))) {
                const float color[]{1,0,1,1}; context->ClearRenderTargetView(view.Get(),color); context->Flush();
            }
        }
#endif
        const auto releasedOut=outputLock->ReleaseSync(1), releasedIn=inputLock->ReleaseSync(0);
        if(releasedOut!=S_OK || releasedIn!=S_OK) return fail(E_FAIL);
        previous=sequence; shared.completed=sequence;
#ifdef RF1VR_BRIDGE_TEST
        if(wcscmp(fault,L"mismatch")==0) shared.completed=sequence+1;
#endif
        SetEvent(done);
    }
    InterlockedExchange(&shared.status,static_cast<LONG>(Status::Stopped)); return 0;
}
// --transport <session> and --still-transport <input> <output.png> <log> never load NGX.
// --neural <session> <runtime folder> <log> <sha256>
// --still <runtime folder> <input> <output.png> <settings> <log> <sha256>
int wmain(int argc,wchar_t** argv) {
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32 | LOAD_LIBRARY_SEARCH_APPLICATION_DIR);
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
    const bool still=argc==8 && wcscmp(argv[1],L"--still")==0;
    const bool echo=argc==5 && wcscmp(argv[1],L"--still-transport")==0;
    Handle file;
    if(still || echo) {
        FILE* log{};
        if(_wfopen_s(&log,argv[still?6:4],L"wx")) return 2;
        NeuralSettings settings{};
        int result=1;
        if(still && !ParseLook(argv[5],settings)) std::fputs("Invalid neural settings.\n",log);
        else if(echo || Verified(argv[2],argv[7],file,log))
            result=RunStill(still?argv[2]:nullptr,argv[still?3:2],argv[still?4:3],settings,log);
        std::fclose(log);
        return result;
    }
    const bool neural=argc==6 && wcscmp(argv[1],L"--neural")==0;
    const bool transport=argc==3 && wcscmp(argv[1],L"--transport")==0;
    if((!neural && !transport) || !std::wstring_view(argv[2]).starts_with(L"Local\\rFactor1VR-bridge-")) return 2;
    const std::wstring name=argv[2];
    Handle mapping{OpenFileMappingW(FILE_MAP_ALL_ACCESS,FALSE,name.c_str())};
    Handle request{OpenEventW(SYNCHRONIZE,FALSE,(name+L"-request").c_str())};
    Handle done{OpenEventW(EVENT_MODIFY_STATE,FALSE,(name+L"-done").c_str())};
    Handle stop{OpenEventW(SYNCHRONIZE,FALSE,(name+L"-stop").c_str())};
    if(!mapping.value || !request.value || !done.value || !stop.value) return 2;
    auto shared=static_cast<Shared*>(MapViewOfFile(mapping.value,FILE_MAP_ALL_ACCESS,0,0,sizeof(Shared)));
    if(!shared) return 2;
    FILE* log{};
    int result=1;
    if(transport) result=Run(*shared,request.value,done.value,stop.value);
    else {
        _wfopen_s(&log,argv[4],L"a");
        if(Verified(argv[3],argv[5],file,log))
            result=RunNeural(*shared,request.value,done.value,stop.value,argv[3],log);
        else {
            if(log) std::fflush(log);
            shared->error=HRESULT_FROM_WIN32(ERROR_INVALID_DATA);
            InterlockedExchange(&shared->status,static_cast<LONG>(Status::Failed));
            SetEvent(done.value);
        }
    }
    if(log)std::fclose(log);
    UnmapViewOfFile(shared); return result;
}
