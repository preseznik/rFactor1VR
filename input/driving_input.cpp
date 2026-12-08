// The launcher's controller reader (driving_input.dll, x64), ported from GRIDAUTOSPORTVR
// tools/driving-input (2026-12-05). Read-only and non-exclusive: rFactor keeps reading its own
// devices (it acquires them exclusively, which still allows non-exclusive readers). Only the
// explicit force-feedback test takes a wheel exclusively, and only while rFactor is not running.
//
// rFactor numbers its controllers JOY1..JOY6 in DirectInput's enumeration order of attached game
// controllers, Xbox pads included (it reads them through DirectInput: one Z axis for both
// triggers). So this reader lists exactly that, in that order, and keeps a device it cannot open
// in the list (unreadable) so that the numbers still match the game's.
//
// An Xbox controller (XInput's HID driver: "IG_" in its device path) has no DirectInput force
// feedback: its test is a rumble through XInputSetState. Its DirectInput device does not say which
// XInput slot it is, but XInput's own capabilities (XInputGetCapabilitiesEx, xinput1_4 ordinal 108)
// give each slot's vendor and product ids, which are the DirectInput product's (045E:028E an Xbox 360
// controller, 045E:02FF an Xbox One controller through XInput's HID driver). So the test rumbles the
// slots of the controller's model: the controller itself when no other connected one is that model,
// all of them otherwise (FeedbackShared). Without the export, or no slot of that model, every slot.
#define DIRECTINPUT_VERSION 0x0800
#include <windows.h>
#include <dinput.h>
#include <xinput.h>
#include <cwctype>
#include <algorithm>
#include <array>
#include <memory>
#include <string>
#include <vector>
#include "axes.h"

struct Sample {
    unsigned connected{}, axes{};
    float values[8]{};
    unsigned char buttons[128]{};
    unsigned pov[4]{};
};
// A launcher feedback test owns a second, exclusive handle only while it plays.
struct Feedback {
    IDirectInputDevice8W* device{};
    IDirectInputEffect* effect{};
    ~Feedback() {
        if(effect) { effect->Stop(); effect->Unload(); effect->Release(); }
        if(device) { device->SendForceFeedbackCommand(DISFFC_STOPALL); device->Unacquire(); device->Release(); }
    }
};
struct Device {
    IDirectInputDevice8W* input{};
    GUID instance{};
    std::wstring id, name, product;
    DWORD vidpid{}; // DirectInput's product: MAKELONG(vendor id, product id)
    bool xbox{};
    unsigned rumbleSlots{}; // the XInput slots the running rumble test plays on
    unsigned axes{};
    AxisLayout layout;
    std::unique_ptr<Feedback> feedback;
    ~Device() { feedback.reset(); if(input) { input->Unacquire(); input->Release(); } }
};
struct Capture {
    IDirectInput8W* input{};
    HWND window{};
    unsigned feedbackStep{};
    long feedbackResult{};
    std::array<long,3> feedbackShapes{};
    unsigned feedbackShapeCount{};
    std::vector<std::unique_ptr<Device>> devices;
    ~Capture() { devices.clear(); if(input) input->Release(); }
};

BOOL CALLBACK Enumerate(const DIDEVICEINSTANCEW* info, void* user) {
    auto& capture=*static_cast<Capture*>(user);
    auto device=std::make_unique<Device>();
    wchar_t guid[40]{};
    StringFromGUID2(info->guidInstance,guid,40);
    device->id=guid; device->name=info->tszProductName; device->instance=info->guidInstance;
    StringFromGUID2(info->guidProduct,guid,40); device->product=guid; device->vidpid=info->guidProduct.Data1;
    if(FAILED(capture.input->CreateDevice(info->guidInstance,&device->input,nullptr))) device->input=nullptr;
    else if(FAILED(device->input->SetDataFormat(&c_dfDIJoystick2)) ||
            FAILED(device->input->SetCooperativeLevel(capture.window,DISCL_NONEXCLUSIVE|DISCL_BACKGROUND))) {
        device->input->Release(); device->input=nullptr;
    }
    if(device->input) {
        DIPROPGUIDANDPATH path{};
        path.diph.dwSize=sizeof(path);path.diph.dwHeaderSize=sizeof(path.diph);path.diph.dwHow=DIPH_DEVICE;
        if(SUCCEEDED(device->input->GetProperty(DIPROP_GUIDANDPATH,&path.diph))) {
            for(auto& c:path.wszPath) c=static_cast<wchar_t>(std::towupper(c));
            device->xbox=wcsstr(path.wszPath,L"IG_")!=nullptr;
        }
        device->layout=ReadAxes(device->input); device->axes=device->layout.mask;
        device->input->Acquire();
    }
    capture.devices.push_back(std::move(device)); // listed even when unreadable: the numbers follow rFactor's
    return DIENUM_CONTINUE;
}

extern "C" __declspec(dllexport) void* __cdecl CaptureOpen(HWND window) {
    try {
        window=GetAncestor(window,GA_ROOT); // DirectInput requires a top-level window of this process
        DWORD owner{};
        if(!window || !GetWindowThreadProcessId(window,&owner) || owner!=GetCurrentProcessId()) return nullptr;
        auto capture=std::make_unique<Capture>(); capture->window=window;
        if(FAILED(DirectInput8Create(GetModuleHandleW(nullptr),DIRECTINPUT_VERSION,IID_IDirectInput8W,
                                    reinterpret_cast<void**>(&capture->input),nullptr))) return nullptr;
        capture->input->EnumDevices(DI8DEVCLASS_GAMECTRL,Enumerate,capture.get(),DIEDFL_ATTACHEDONLY);
        return capture.release();
    } catch(...) { return nullptr; }
}
extern "C" __declspec(dllexport) void __cdecl CaptureClose(void* capture) { delete static_cast<Capture*>(capture); }
extern "C" __declspec(dllexport) unsigned __cdecl CaptureCount(void* capture) {
    return capture ? static_cast<unsigned>(static_cast<Capture*>(capture)->devices.size()) : 0;
}
extern "C" __declspec(dllexport) int __cdecl CaptureName(void* capture,unsigned index,wchar_t* id,unsigned idCount,wchar_t* name,unsigned nameCount) {
    if(!capture || index>=CaptureCount(capture) || !id || !name) return 0;
    const auto& device=*static_cast<Capture*>(capture)->devices[index];
    return wcscpy_s(id,idCount,device.id.c_str())==0 && wcscpy_s(name,nameCount,device.name.c_str())==0;
}
// 1 for an Xbox controller (rumble through XInput), 0 otherwise.
extern "C" __declspec(dllexport) int __cdecl CaptureXbox(void* capture,unsigned index) {
    if(!capture || index>=CaptureCount(capture)) return 0;
    return static_cast<Capture*>(capture)->devices[index]->xbox ? 1 : 0;
}
extern "C" __declspec(dllexport) int __cdecl CaptureProduct(void* capture,unsigned index,wchar_t* product,unsigned count) {
    if(!capture || index>=CaptureCount(capture) || !product) return 0;
    return wcscpy_s(product,count,static_cast<Capture*>(capture)->devices[index]->product.c_str())==0;
}

// Plays a short test effect: a 10 Hz sine shake on a wheel's first force-feedback axis (or the
// next shape the driver accepts), or both rumble motors of an Xbox controller at half speed until
// stopped. milliseconds==0 stops it. FeedbackShared: the rumble plays on every connected controller
// of the selected one's model, as XInput does not say which of them it is.
enum FeedbackResult { FeedbackShared=2, FeedbackStarted=1, FeedbackInvalid=0, FeedbackUnsupported=-1, FeedbackBusy=-2, FeedbackFailed=-3 };
enum FeedbackStep : unsigned { StepNone, StepCapabilities, StepCreateDevice, StepDataFormat, StepCooperativeLevel,
    StepAcquire, StepCreateEffect, StepStart, StepXInput };

// The session supervisor uses a fresh handle after rFactor exits. Unlike the
// Live Input test, acquiring it in the background does not move focus or play a force.
extern "C" __declspec(dllexport) long __cdecl CaptureStopWheelFeedback(void* capture, unsigned index) {
    if(!capture || index >= CaptureCount(capture)) return E_INVALIDARG;
    auto& owner = *static_cast<Capture*>(capture);
    auto& device = *owner.devices[index];
    if(device.xbox) return DIERR_UNSUPPORTED;
    Feedback feedback;
    HRESULT hr = owner.input->CreateDevice(device.instance, &feedback.device, nullptr);
    if(SUCCEEDED(hr)) hr = feedback.device->SetDataFormat(&c_dfDIJoystick2);
    if(SUCCEEDED(hr)) hr = feedback.device->SetCooperativeLevel(owner.window, DISCL_EXCLUSIVE | DISCL_BACKGROUND);
    if(SUCCEEDED(hr)) hr = feedback.device->Acquire();
    if(FAILED(hr)) return hr;
    const HRESULT stopped = feedback.device->SendForceFeedbackCommand(DISFFC_STOPALL);
    const HRESULT reset = feedback.device->SendForceFeedbackCommand(DISFFC_RESET);
    return FAILED(reset) ? stopped : reset;
}
struct XInputCapabilitiesEx { XINPUT_CAPABILITIES capabilities; WORD vendor, product, version, reserved; DWORD reserved2; };
using CapabilitiesExFn=DWORD(WINAPI*)(DWORD,DWORD,DWORD,XInputCapabilitiesEx*);
CapabilitiesExFn CapabilitiesEx() {
    static const CapabilitiesExFn function=[]{
        HMODULE xinput=GetModuleHandleW(L"xinput1_4.dll");
        if(!xinput) xinput=LoadLibraryExW(L"xinput1_4.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
        return xinput ? reinterpret_cast<CapabilitiesExFn>(GetProcAddress(xinput,MAKEINTRESOURCEA(108))) : nullptr;
    }();
    return function;
}
// The connected XInput slots of the controller's model (see the top of the file); shared when that
// is more than one controller.
unsigned XboxSlots(const Device& device,bool& shared) {
    unsigned connected=0,model=0;
    const auto capabilities=CapabilitiesEx();
    for(DWORD user=0;user<XUSER_MAX_COUNT;++user) {
        XINPUT_STATE state{};
        if(XInputGetState(user,&state)!=ERROR_SUCCESS) continue;
        connected|=1u<<user;
        XInputCapabilitiesEx caps{};
        if(capabilities && capabilities(1,user,0,&caps)==ERROR_SUCCESS && MAKELONG(caps.vendor,caps.product)==static_cast<LONG>(device.vidpid))
            model|=1u<<user;
    }
    const unsigned slots=model?model:connected;
    shared=(slots&(slots-1))!=0;
    return slots;
}
BOOL CALLBACK FirstActuator(const DIDEVICEOBJECTINSTANCEW* object, void* user) {
    *static_cast<DWORD*>(user)=object->dwOfs; return DIENUM_STOP;
}
extern "C" __declspec(dllexport) int __cdecl CaptureFeedback(void* capture,unsigned index,unsigned milliseconds) {
    if(!capture || index>=CaptureCount(capture) || milliseconds>5000) return FeedbackInvalid;
    auto& owner=*static_cast<Capture*>(capture);
    auto& device=*owner.devices[index];
    owner.feedbackStep=StepNone;owner.feedbackResult=S_OK;owner.feedbackShapes={};owner.feedbackShapeCount=0;
    const auto fail=[&](FeedbackStep step,HRESULT result,int code){owner.feedbackStep=step;owner.feedbackResult=result;return code;};
    if(device.xbox) {
        XINPUT_VIBRATION motors{};
        bool shared=false;
        unsigned slots=device.rumbleSlots; // a stop goes where the test played
        if(milliseconds) {
            motors.wLeftMotorSpeed=motors.wRightMotorSpeed=32768;
            slots=XboxSlots(device,shared);
        } else if(!slots) {
            slots=XboxSlots(device,shared);
        }
        DWORD result=ERROR_DEVICE_NOT_CONNECTED;
        for(DWORD user=0;user<XUSER_MAX_COUNT;++user) {
            if(!(slots&(1u<<user))) continue;
            const DWORD sent=XInputSetState(user,&motors);
            if(result!=ERROR_SUCCESS) result=sent;
        }
        device.rumbleSlots=milliseconds?slots:0;
        if(result!=ERROR_SUCCESS) return fail(StepXInput,HRESULT_FROM_WIN32(result),FeedbackFailed);
        return milliseconds && shared ? FeedbackShared : FeedbackStarted;
    }
    device.feedback.reset();
    if(!milliseconds) return FeedbackStarted;
    if(!device.input) return fail(StepCreateDevice,E_FAIL,FeedbackFailed);
    DIDEVCAPS caps{sizeof(caps)};
    HRESULT result=device.input->GetCapabilities(&caps);
    if(FAILED(result)) return fail(StepCapabilities,result,FeedbackUnsupported);
    if(!(caps.dwFlags&DIDC_FORCEFEEDBACK)) return fail(StepCapabilities,S_FALSE,FeedbackUnsupported);
    auto feedback=std::make_unique<Feedback>();
    if(FAILED(result=owner.input->CreateDevice(device.instance,&feedback->device,nullptr))) return fail(StepCreateDevice,result,FeedbackFailed);
    if(FAILED(result=feedback->device->SetDataFormat(&c_dfDIJoystick2))) return fail(StepDataFormat,result,FeedbackFailed);
    if(FAILED(result=feedback->device->SetCooperativeLevel(owner.window,DISCL_EXCLUSIVE|DISCL_FOREGROUND))) return fail(StepCooperativeLevel,result,FeedbackFailed);
    if(FAILED(result=feedback->device->Acquire())) return fail(StepAcquire,result,FeedbackBusy);
    DWORD actuator=DIJOFS_X;
    feedback->device->EnumObjects(FirstActuator,&actuator,DIDFT_AXIS|DIDFT_FFACTUATOR);
    // Wheel drivers differ in which test effects they accept: a sine on the reported actuator, a
    // sine on X with a nonzero direction, a constant force.
    struct Shape { const GUID* type; bool reported; LONG direction; };
    constexpr Shape shapes[]{{&GUID_Sine,true,0},{&GUID_Sine,false,1},{&GUID_ConstantForce,false,1}};
    static_assert(std::size(shapes)==std::tuple_size_v<decltype(owner.feedbackShapes)>);
    DIPERIODIC shake{5000,0,0,100000};
    DICONSTANTFORCE push{3000};
    for(const auto& shape:shapes) {
        DWORD axis=shape.reported?actuator:DIJOFS_X;
        LONG direction=shape.direction;
        DIEFFECT effect{sizeof(effect)};
        effect.dwFlags=DIEFF_CARTESIAN|DIEFF_OBJECTOFFSETS;
        effect.dwDuration=milliseconds*1000;effect.dwGain=DI_FFNOMINALMAX;effect.dwTriggerButton=DIEB_NOTRIGGER;
        effect.cAxes=1;effect.rgdwAxes=&axis;effect.rglDirection=&direction;
        const bool constant=shape.type==&GUID_ConstantForce;
        effect.cbTypeSpecificParams=constant?sizeof(push):sizeof(shake);
        effect.lpvTypeSpecificParams=constant?static_cast<void*>(&push):static_cast<void*>(&shake);
        result=feedback->device->CreateEffect(*shape.type,&effect,&feedback->effect,nullptr);
        owner.feedbackShapes[owner.feedbackShapeCount++]=result;
        if(SUCCEEDED(result))break;
        feedback->effect=nullptr;
    }
    if(FAILED(result)) return fail(StepCreateEffect,result,FeedbackFailed);
    if(FAILED(result=feedback->effect->Start(1,0))) return fail(StepStart,result,FeedbackFailed);
    device.feedback=std::move(feedback);
    return FeedbackStarted;
}
extern "C" __declspec(dllexport) unsigned __cdecl CaptureFeedbackShapes(void* capture,long* results,unsigned capacity) {
    if(!capture) return 0;
    const auto& owner=*static_cast<Capture*>(capture);
    for(unsigned i=0;i<owner.feedbackShapeCount && i<capacity && results;++i) results[i]=owner.feedbackShapes[i];
    return owner.feedbackShapeCount;
}
extern "C" __declspec(dllexport) unsigned __cdecl CaptureFeedbackError(void* capture,long* result) {
    if(!capture) return StepNone;
    const auto& owner=*static_cast<Capture*>(capture);
    if(result) *result=owner.feedbackResult;
    return owner.feedbackStep;
}
extern "C" __declspec(dllexport) int __cdecl CaptureRead(void* capture,unsigned index,Sample* result) {
    if(!result) return 0;
    *result={}; std::fill(std::begin(result->pov),std::end(result->pov),0xffffffffu);
    if(!capture || index>=CaptureCount(capture)) return 0;
    auto& device=*static_cast<Capture*>(capture)->devices[index];
    if(!device.input) return 0;
    result->axes=device.axes;
    if(FAILED(device.input->Poll())) { device.input->Acquire(); return 0; }
    DIJOYSTATE2 state{};
    if(FAILED(device.input->GetDeviceState(sizeof(state),&state))) return 0;
    const LONG axes[]={state.lX,state.lY,state.lZ,state.lRx,state.lRy,state.lRz,state.rglSlider[0],state.rglSlider[1]};
    for(unsigned i=0;i<8;++i) if(device.axes&(1u<<i)) result->values[i]=NormalizeAxis(axes[i],device.layout.ranges[i]);
    for(unsigned i=0;i<128;++i) result->buttons[i]=(state.rgbButtons[i]&0x80)?1:0;
    std::copy(std::begin(state.rgdwPOV),std::end(state.rgdwPOV),result->pov);
    result->connected=1; return 1;
}
