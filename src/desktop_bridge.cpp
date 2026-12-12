#include "desktop_bridge.h"
#include "desktop_bridge_correction.h"
#include <bcrypt.h>
#include <filesystem>
#include <new>
#include <cstdio>
#include <chrono>
#include <algorithm>

namespace rf1vr::neural {
using Microsoft::WRL::ComPtr;
DesktopBridge::DesktopBridge(std::wstring helper,Report report,DWORD waitMilliseconds,std::wstring mode,std::wstring arguments):
    helper_(std::move(helper)),mode_(std::move(mode)),arguments_(std::move(arguments)),report_(report),
    waitMilliseconds_(std::clamp<DWORD>(waitMilliseconds,1,2000)) {}
DesktopBridge::~DesktopBridge() { Stop(); }
void DesktopBridge::Note(const char* message) const { if(report_) report_(message); }
void DesktopBridge::Stop() {
    pending_=pendingReady_=inFlight_=false;
    correction_.reset();
    if(stop_) SetEvent(stop_);
    // The job owns only the helper we created; closing it never touches the game.
    if(job_) CloseHandle(job_);
    job_=nullptr;
    if(shared_) UnmapViewOfFile(shared_);
    shared_=nullptr;
    for(auto handle:{mapping_,request_,done_,stop_,process_}) if(handle) CloseHandle(handle);
    mapping_=request_=done_=stop_=process_=nullptr; processId_=0;
    inputLock_.Reset(); outputLock_.Reset(); input_.Reset(); output_.Reset();
    context_.Reset(); device_.Reset();
}
bool DesktopBridge::Fail(const char* message) {
    Note(message);
    if(process_ && mode_==L"--neural") {
        char detail[200]{};
        DWORD exitCode{};
        if(shared_ && InterlockedCompareExchange(&shared_->status,0,0)==static_cast<LONG>(bridge::Status::Failed))
            sprintf_s(detail,"helper error 0x%08lX. See neural-helper.log in the session folder.",static_cast<unsigned long>(shared_->error));
        else if(GetExitCodeProcess(process_,&exitCode) && exitCode!=STILL_ACTIVE)
            sprintf_s(detail,"helper exit 0x%08lX. See neural-helper.log in the session folder.",exitCode);
        else
            sprintf_s(detail,"See neural-helper.log. If processing is too slow, reduce resolution or pass count in Video.");
        Note(detail);
    }
    disabled_=true; Stop(); return false;
}
bool DesktopBridge::Start(ID3D11Texture2D* frame,const D3D11_TEXTURE2D_DESC& desc) {
    if(!std::filesystem::path(helper_).is_absolute() ||
       GetFileAttributesW(helper_.c_str())==INVALID_FILE_ATTRIBUTES)
        return Fail("unavailable: helper path must name an existing absolute executable");
    if(desc.SampleDesc.Count!=1) return Fail("unavailable: transport requires a single-sample backbuffer");
    if(!desc.Width || !desc.Height || desc.Width>8192 || desc.Height>8192 ||
       desc.MipLevels!=1 || desc.ArraySize!=1 ||
       (desc.Format!=DXGI_FORMAT_R8G8B8A8_UNORM && desc.Format!=DXGI_FORMAT_B8G8R8A8_UNORM))
        return Fail("unavailable: transport supports single RGBA8/BGRA8 surfaces only");
    frame->GetDevice(&device_); device_->GetImmediateContext(&context_);
    ComPtr<IDXGIDevice> dxgi; ComPtr<IDXGIAdapter> adapter; DXGI_ADAPTER_DESC adapterDesc{};
    if(FAILED(device_.As(&dxgi)) || FAILED(dxgi->GetAdapter(&adapter)) || FAILED(adapter->GetDesc(&adapterDesc)))
        return Fail("unavailable: could not identify game adapter");
    auto sharedDesc=desc; sharedDesc.SampleDesc={1,0};
    sharedDesc.Usage=D3D11_USAGE_DEFAULT; sharedDesc.CPUAccessFlags=0;
    sharedDesc.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET;
    sharedDesc.MiscFlags=D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX;
    if(FAILED(device_->CreateTexture2D(&sharedDesc,nullptr,&input_)) ||
       FAILED(device_->CreateTexture2D(&sharedDesc,nullptr,&output_)) ||
       FAILED(input_.As(&inputLock_)) || FAILED(output_.As(&outputLock_)))
        return Fail("unavailable: shared GPU texture allocation failed");
    ComPtr<IDXGIResource> inResource,outResource; HANDLE inHandle{},outHandle{};
    if(FAILED(input_.As(&inResource)) || FAILED(output_.As(&outResource)) ||
       FAILED(inResource->GetSharedHandle(&inHandle)) || FAILED(outResource->GetSharedHandle(&outHandle)))
        return Fail("unavailable: GPU texture handles could not be exported");
    ULONG random[4]{};
    if(BCryptGenRandom(nullptr,reinterpret_cast<PUCHAR>(random),sizeof(random),BCRYPT_USE_SYSTEM_PREFERRED_RNG)<0)
        return Fail("unavailable: session identifier allocation failed");
    wchar_t name[128]{};
    swprintf_s(name,L"Local\\rFactor1VR-bridge-%lu-%08lx%08lx%08lx%08lx",GetCurrentProcessId(),random[0],random[1],random[2],random[3]);
    const std::wstring base=name;
    mapping_=CreateFileMappingW(INVALID_HANDLE_VALUE,nullptr,PAGE_READWRITE,0,sizeof(bridge::Shared),base.c_str());
    if(!mapping_ || GetLastError()==ERROR_ALREADY_EXISTS) return Fail("unavailable: session mapping creation failed");
    shared_=static_cast<bridge::Shared*>(MapViewOfFile(mapping_,FILE_MAP_ALL_ACCESS,0,0,sizeof(bridge::Shared)));
    if(!shared_) return Fail("unavailable: session mapping could not be opened");
    new(shared_) bridge::Shared{};
    shared_->parent=GetCurrentProcessId(); shared_->adapter=adapterDesc.AdapterLuid;
    shared_->width=desc.Width; shared_->height=desc.Height; shared_->format=desc.Format; shared_->neural=neural_;
    shared_->inputHandle=reinterpret_cast<uintptr_t>(inHandle); shared_->outputHandle=reinterpret_cast<uintptr_t>(outHandle);
    request_=CreateEventW(nullptr,FALSE,FALSE,(base+L"-request").c_str());
    done_=CreateEventW(nullptr,FALSE,FALSE,(base+L"-done").c_str());
    stop_=CreateEventW(nullptr,TRUE,FALSE,(base+L"-stop").c_str());
    job_=CreateJobObjectW(nullptr,nullptr);
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
    limits.BasicLimitInformation.LimitFlags=JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
    if(!request_ || !done_ || !stop_ || !job_ ||
       !SetInformationJobObject(job_,JobObjectExtendedLimitInformation,&limits,sizeof(limits)))
        return Fail("unavailable: helper lifecycle setup failed");
    std::wstring command=L"\""+helper_+L"\" "+mode_+L" \""+base+L"\""+(arguments_.empty()?L"":L" "+arguments_);
    const auto directory=std::filesystem::path(helper_).parent_path();
    STARTUPINFOW startup{}; startup.cb=sizeof(startup); PROCESS_INFORMATION pi{};
    if(!CreateProcessW(helper_.c_str(),command.data(),nullptr,nullptr,FALSE,CREATE_NO_WINDOW|CREATE_SUSPENDED,
                       nullptr,directory.c_str(),&startup,&pi)) return Fail("unavailable: helper launch failed");
    process_=pi.hProcess; processId_=pi.dwProcessId;
    if(!AssignProcessToJobObject(job_,process_)) {
        TerminateProcess(process_,1); CloseHandle(pi.hThread);
        return Fail("unavailable: helper could not be assigned to its private job");
    }
    const bool resumed=ResumeThread(pi.hThread)!=static_cast<DWORD>(-1); CloseHandle(pi.hThread);
    if(!resumed) return Fail("unavailable: helper could not start");
    desc_=desc; started_=GetTickCount64();
    char started[96]{};sprintf_s(started,"starting x64 helper (%ls) with %lu ms wait budget",mode_.c_str(),waitMilliseconds_);
    Note(started); return true;
}
// Shared checks: (re)start the helper for this frame shape; true once it is ready.
bool DesktopBridge::Ready(ID3D11Texture2D* frame,const D3D11_TEXTURE2D_DESC& desc) {
    ComPtr<ID3D11Device> device; frame->GetDevice(&device);
    if(shared_ && (device.Get()!=device_.Get() || desc.Width!=desc_.Width || desc.Height!=desc_.Height ||
                   desc.Format!=desc_.Format || desc.SampleDesc.Count!=desc_.SampleDesc.Count)) Stop();
    if(!shared_) { Start(frame,desc); return false; } // Startup never waits on Present.
    if(WaitForSingleObject(process_,0)!=WAIT_TIMEOUT) return Fail("disabled: helper exited; original frame retained");
    const auto status=static_cast<bridge::Status>(InterlockedCompareExchange(&shared_->status,0,0));
    if(status==bridge::Status::Starting) {
        if(GetTickCount64()-started_>StartupLimit()) return Fail("disabled: helper startup timed out; original frame retained");
        return false;
    }
    if(status!=bridge::Status::Ready) return Fail("disabled: helper reported failure; original frame retained");
    return true;
}
bool DesktopBridge::Prepare(ID3D11Texture2D* frame) {
    if(disabled_ || !frame) return false;
    D3D11_TEXTURE2D_DESC desc{}; frame->GetDesc(&desc);
    if(!Ready(frame,desc)) return false;
    if(pending_) {
        if(GetTickCount64()-pendingSince_>StallLimit()) return Fail("disabled: helper stalled; original frame retained");
        pendingReady_=pendingReady_ || WaitForSingleObject(done_,0)==WAIT_OBJECT_0;
        if(!pendingReady_) return false;
        if(shared_->completed!=sequence_) return Fail("disabled: mismatched late frame; original frame retained");
        const auto acquired=outputLock_->AcquireSync(1,0);
        if(acquired==WAIT_TIMEOUT) return false;
        if(acquired!=S_OK) return Fail("disabled: late output ownership failed");
        if(outputLock_->ReleaseSync(0)!=S_OK) return Fail("disabled: late output release failed");
        // Never present a previous frame: release its resources and try a fresh
        // capture on the next Present. A scheduling hitch need not end a session.
        pending_=pendingReady_=false;
        return false;
    }
    if(pipelined_ && !correction_) {
        correction_=std::make_unique<Correction>();
        if(!correction_->Init(device_.Get(),frame,input_.Get(),output_.Get(),recoverLate_)) {
            Note("pipeline shaders or textures unavailable, falling back to matching frames");
            correction_.reset();
            pipelined_=false;
        }
    }
    return true;
}

void DesktopBridge::Retune(int strength,int tone,int detail,int blend,bool pipeline) {
    // Drain any previous-look request through Prepare before changing transport.
    // Its output still owns key 1, even when the new mode is synchronous.
    if(inFlight_) {
        pending_=true;
        inFlight_=false;
    }
    resetHistory_=true;
    if(correction_) correction_->historyTime=0;
    neural_.intensity=strength*.01f;
    neural_.tone=tone*.01f;
    neural_.structure=detail*.01f;
    neural_.mix=blend*.01f;
    pipelined_=pipeline;
}

bool DesktopBridge::Submit(bool resetHistory) {
    shared_->requested=++sequence_;
    pendingSince_=GetTickCount64();
    shared_->neural=neural_;
    shared_->resetHistory=resetHistory;
    if(!ResetEvent(done_) || !SetEvent(request_)) return Fail("disabled: helper notification failed");
    return true;
}

bool DesktopBridge::SharedSurfaces(HANDLE& input,HANDLE& output) const {
    if (!shared_ || disabled_ || pipelined_) return false;
    input=reinterpret_cast<HANDLE>(static_cast<uintptr_t>(shared_->inputHandle));
    output=reinterpret_cast<HANDLE>(static_cast<uintptr_t>(shared_->outputHandle));
    return input && output;
}

bool DesktopBridge::ProcessShared(bool reset) {
    if (!shared_ || pending_ || disabled_ || !Submit(reset || resetHistory_)) return false;
    resetHistory_=false;
    HANDLE waits[]{stop_,process_,done_};
    DWORD waited=WaitForMultipleObjects(3,waits,FALSE,waitMilliseconds_);
    if (waited==WAIT_TIMEOUT) {
        pending_=resetHistory_=true;
        if (++dropped_==1) Note("matching frame missed its deadline; drawing the current original scene");
        return false;
    }
    if (waited!=WAIT_OBJECT_0+2 || shared_->completed!=sequence_ ||
        InterlockedCompareExchange(&shared_->status,0,0)!=static_cast<LONG>(bridge::Status::Ready))
        return Fail("disabled: direct helper failed or returned an unexpected frame");
    if (++completed_==1) Note("direct matching-frame Vulkan/x64 GPU transport active");
    return true;
}

bool DesktopBridge::Overlap(ID3D11Texture2D* frame,uint32_t present) {
    // One outstanding request. The game can draw while it runs, with a bounded wait
    // for the remainder. A late result is drained by Prepare and can never resurface.
    using Clock=std::chrono::steady_clock;
    constexpr DWORD budget=24;
    const auto start=Clock::now();
    auto remaining=[&]() {
        const auto elapsed=std::chrono::duration_cast<std::chrono::milliseconds>(Clock::now()-start).count();
        return elapsed<budget ? budget-DWORD(elapsed) : 0u;
    };
    auto late=[&](bool signalled) {
        pending_=resetHistory_=true;
        pendingReady_=signalled;
        inFlight_=false;
        ++dropped_;
        if(!recoverLate_ && (completed_ || dropped_>=3)) {
            pipelined_=false;
            correction_.reset();
            Note("pipeline deadline missed, discarding late output and switching to matching frames");
        } else if (dropped_==1) Note("discarding late pipeline result");
        return false;
    };
    bool apply=false;
    if(inFlight_) {
        HANDLE waits[]{stop_,process_,done_};
        // Open-rFactor can present its current world while the helper owns the previous pair.
        const auto waited=WaitForMultipleObjects(3,waits,FALSE,recoverLate_ ? 0 : remaining());
        if(waited==WAIT_TIMEOUT && recoverLate_ && GetTickCount64()-pendingSince_<=StallLimit()) {
            if (resetHistory_ || !correction_->historyTime || present-correction_->historyFrame>6 ||
                GetTickCount64()-correction_->historyTime>64) return false;
            correction_->Draw(context_.Get(),true);
            context_->CopyResource(frame,correction_->scratch.Get());
            context_->Flush();
            reused_=true;
            return true;
        }
        if(waited==WAIT_TIMEOUT) return late(false);
        if(waited!=WAIT_OBJECT_0+2 || InterlockedCompareExchange(&shared_->status,0,0)!=static_cast<LONG>(bridge::Status::Ready))
            return Fail("disabled: pipelined helper stopped, original frame retained");
        if(shared_->completed!=sequence_) return Fail("disabled: mismatched pipeline result");
        const auto output=outputLock_->AcquireSync(1,remaining());
        if(output==WAIT_TIMEOUT) return late(true);
        if(output!=S_OK) return Fail("disabled: pipelined output ownership unavailable");
        // A menu transition, missed Present or long hitch breaks continuity. Camera cuts
        // within adjacent frames are rejected on the GPU alongside local motion.
        const uint32_t age=present-lastPresent_;
        apply=!resetHistory_ && age>=1 && age<=(recoverLate_ ? 6u : 1u) && GetTickCount64()-pendingSince_<=64;
        if(!apply) {
            resetHistory_=true;
            correction_->historyTime=0;
            if(++stale_==1) Note("discarding discontinuous pipeline result, resetting history");
        }
    }
    if(inputLock_->AcquireSync(0,remaining())!=S_OK) {
        if(inFlight_) outputLock_->ReleaseSync(0);
        return Fail("disabled: pipelined input ownership unavailable");
    }
    waitMs_+=std::chrono::duration<double,std::milli>(Clock::now()-start).count();
    if(apply) {
        if(recoverLate_) correction_->Remember(context_.Get(),input_.Get(),output_.Get(),lastPresent_,pendingSince_);
        correction_->Draw(context_.Get());
    }
    // Read the old pair first, then submit the original current scene. Never feed the
    // corrected scene back to the model, and never present an old back buffer.
    context_->CopyResource(input_.Get(),frame);
    if(apply) context_->CopyResource(frame,correction_->scratch.Get());
    context_->Flush();
    const auto releasedOut=inFlight_?outputLock_->ReleaseSync(0):S_OK;
    if(inputLock_->ReleaseSync(1)!=S_OK || releasedOut!=S_OK) return Fail("disabled: pipelined ownership release failed");
    if(!Submit(resetHistory_)) return false;
    resetHistory_=false;
    lastPresent_=present;
    inFlight_=true;
    if(apply && (++completed_==1 || completed_%600==0)) {
        char line[180]{};
        sprintf_s(line,"pipelined correction active, %llu displayed, %.2f ms average CPU wait, %llu stale, %llu late",
                  completed_,waitMs_/sequence_,stale_,dropped_);
        Note(line);
    }
    return apply;
}

bool DesktopBridge::Transfer(ID3D11Texture2D* frame,uint32_t present) {
    reused_=false;
    if(!Prepare(frame)) return false;
    if(pipelined_) return Overlap(frame,present);
    // Timeout is a positive HRESULT, so SUCCEEDED is deliberately not used.
    const auto deadline=std::chrono::steady_clock::now()+std::chrono::milliseconds(waitMilliseconds_);
    const auto acquired=inputLock_->AcquireSync(0,waitMilliseconds_);
    if(acquired!=S_OK) return Fail("disabled: input ownership unavailable; original frame retained");
    context_->CopyResource(input_.Get(),frame); context_->Flush();
    if(inputLock_->ReleaseSync(1)!=S_OK) return Fail("disabled: input ownership release failed");
    if(!Submit(resetHistory_)) return false;
    resetHistory_=false;
    HANDLE waits[]{stop_,process_,done_};
    const auto remaining=[&]() {
        const auto left=deadline-std::chrono::steady_clock::now();
        return left>decltype(left)::zero() ? static_cast<DWORD>(std::chrono::ceil<std::chrono::milliseconds>(left).count()) : 0u;
    };
    const auto waited=WaitForMultipleObjects(3,waits,FALSE,remaining());
    if(waited==WAIT_TIMEOUT) {
        pending_=true; ++dropped_;
        resetHistory_=true;
        if(!recoverLate_ && (completed_ || dropped_>=3)) return Fail("disabled: processing deadline missed; original frame retained");
        if(dropped_==1) Note("frame deadline missed; original retained, late output will be discarded");
        return false;
    }
    if(waited!=WAIT_OBJECT_0+2) return Fail("disabled: helper exited; original frame retained");
    if(InterlockedCompareExchange(&shared_->status,0,0)!=static_cast<LONG>(bridge::Status::Ready))
        return Fail("disabled: helper reported failure; original frame retained");
    if(shared_->completed!=sequence_) return Fail("disabled: mismatched frame; original frame retained");
    const auto acquiredOutput=outputLock_->AcquireSync(1,remaining());
    if(acquiredOutput==WAIT_TIMEOUT) {
        pending_=pendingReady_=true; ++dropped_;
        resetHistory_=true;
        if(!recoverLate_ && (completed_ || dropped_>=3)) return Fail("disabled: output deadline missed; original frame retained");
        return false;
    }
    if(acquiredOutput!=S_OK) return Fail("disabled: output ownership unavailable; original frame retained");
    context_->CopyResource(frame,output_.Get()); context_->Flush();
    if(outputLock_->ReleaseSync(0)!=S_OK) return Fail("disabled: output ownership release failed");
    ++completed_;
    if(completed_==1) Note(sizeof(void*)==8 ? "matching-frame Vulkan/x64 GPU transport active" : "matching-frame x86/x64 GPU transport active");
    return true;
}
}
