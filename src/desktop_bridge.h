#pragma once
#include "desktop_bridge_protocol.h"
#include <d3d11.h>
#include <wrl/client.h>
#include <string>
#include <memory>

namespace rf1vr::neural {
// Hands frames to an x64 helper (transport test or DLSS 5 Neural Rendering) and back.
class DesktopBridge {
public:
    using Report=void(*)(const char*);
    // mode: "--transport" or "--neural"; arguments follow the session name on the helper's command line.
    explicit DesktopBridge(std::wstring helper,Report report=nullptr,DWORD waitMilliseconds=8,
                           std::wstring mode=L"--transport",std::wstring arguments={});
    ~DesktopBridge();
    DesktopBridge(const DesktopBridge&)=delete;
    DesktopBridge& operator=(const DesktopBridge&)=delete;
    // Start the helper without unwrapping or copying the game frame during model loading.
    bool Prepare(ID3D11Texture2D* frame);
    // Matching by default. Overlap carries only the previous colour correction, never its scene.
    void Pipeline(bool enabled) { pipelined_=enabled; }
    void Retune(int strength,int tone,int detail,int blend,bool pipeline);
    bool Pipelined() const { return pipelined_; }
    bool Transfer(ID3D11Texture2D* frame,uint32_t present=0);
    // Vulkan can produce the helper's input (release key 1) and consume its
    // output directly (acquire key 1, release key 0). Both handles are borrowed.
    bool SharedSurfaces(HANDLE& input, HANDLE& output) const;
    bool ProcessShared(bool reset);
    // Neural Rendering look for the following frames (written before each request).
    void Neural(const bridge::NeuralSettings& settings) { neural_=settings; }
    void ResetHistory() { resetHistory_=true; }
    void RecoverLateFrames() { recoverLate_=true; }
    bool Disabled() const { return disabled_; }
    uint64_t Completed() const { return completed_; }
    uint64_t Dropped() const { return dropped_; }
    uint64_t Requested() const { return sequence_; }
    bool UsedPriorCorrection() const { return reused_; }
    DWORD HelperPid() const { return processId_; }
private:
    bool Start(ID3D11Texture2D*,const D3D11_TEXTURE2D_DESC&);
    bool Fail(const char* message);
    void Stop();
    void Note(const char* message) const;
    bool Submit(bool resetHistory);
    bool Overlap(ID3D11Texture2D* frame,uint32_t present);
    struct Correction;
    std::unique_ptr<Correction> correction_;
    bool pipelined_{},inFlight_{},resetHistory_{},recoverLate_{},reused_{};
    uint32_t lastPresent_{};
    uint64_t stale_{};
    double waitMs_{};
    bool Ready(ID3D11Texture2D* frame,const D3D11_TEXTURE2D_DESC& desc);
    // Neural Rendering loads a model at startup and can be slow on its first frame.
    ULONGLONG StartupLimit() const { return mode_==L"--neural" ? 30000 : 5000; }
    ULONGLONG StallLimit() const { return mode_==L"--neural" ? 10000 : 1000; }
    std::wstring helper_,mode_,arguments_;
    Report report_{};
    DWORD waitMilliseconds_{8};
    bool disabled_{};
    bool pending_{},pendingReady_{};
    HANDLE mapping_{},request_{},done_{},stop_{},process_{},job_{};
    DWORD processId_{};
    bridge::Shared* shared_{};
    ULONGLONG started_{},pendingSince_{};
    uint64_t sequence_{},completed_{},dropped_{};
    D3D11_TEXTURE2D_DESC desc_{};
    bridge::NeuralSettings neural_{};
    Microsoft::WRL::ComPtr<ID3D11Device> device_;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> context_;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> input_,output_;
    Microsoft::WRL::ComPtr<IDXGIKeyedMutex> inputLock_,outputLock_;
};
}
