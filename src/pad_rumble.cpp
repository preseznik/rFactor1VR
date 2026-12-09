#include "common.h"
#include "pad_rumble.h"
#define DIRECTINPUT_VERSION 0x0800
#include <dinput.h>
#include <MinHook.h>
#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstring>
#include <cwchar>
#include <memory>
#include <string>
#include <vector>

// Xbox controller rumble in rFactor (RF1VR_PAD_RUMBLE=PERCENT, 100-400; unset or 0: off).
//
// rFactor's force feedback is DirectInput only: with FFB Device Type 3 ("rumble pad", or a wheel or
// stick) it plays effects on a controller that reports DIDC_FORCEFEEDBACK. An Xbox controller's
// DirectInput side (XInput's HID driver, "IG_" in the device path) reports none, so rFactor plays
// nothing on it, and its rumble motors are reachable only through XInputSetState.
//
// Here such a controller reports force feedback to rFactor, and its effects are played as rumble:
//   - DirectInput (dinput8's shared device code, hooked where it lives, ANSI and Unicode): the
//     controller's capabilities gain DIDC_FORCEFEEDBACK, its axes are actuators, enumerations with
//     DIEDFL_FORCEFEEDBACK list it, and its effects are objects of this file (CreateEffect, the
//     commands, the gain). Nothing reaches its driver.
//   - A mixer thread (10 ms) turns the playing effects into the two motors: a vibration (periodic
//     effect) at up to 12 Hz pulses the heavy (left) motor with its wave, up to 40 Hz it holds the
//     heavy motor, faster the light (right) one; a short push (a constant force or ramp lasting up to
//     0.5 s) and a jump of a lasting one (a jolt) kick the heavy motor. A lasting push (the steering
//     force) and the conditions (spring, damper, friction) are not rumble. The device gain applies,
//     then the strength: each motor x becomes 1 - (1 - x)^(PERCENT / 100), as in the other mods.
//   - Engine and braking rumble, which rFactor's force feedback has none of for a pad (its engine
//     vibration stays at magnitude 0), come from its telemetry (RF1VR_PAD_ENGINE and
//     RF1VR_PAD_BRAKING, 0-100 %; see "Engine and braking" below). They are not strengthened.
//   - Rumble only on the track ([0x779A0C] 5) and not paused ([0x779A1C]), and only on a controller
//     in use: one whose buttons, triggers or sticks were off rest in the last 20 s.
// Not with a real force-feedback device attached (a wheel keeps rFactor's force feedback): then
// nothing is hooked.
namespace rf1vr::rumble {
namespace {

const build::Globals* globals{}; // the game state and pause flag; null on an unsupported build

// ---- Effects ----
enum class Shape : BYTE { Constant, Ramp, Sine, Square, Triangle, SawUp, SawDown, Condition, Custom };
struct EffectType { const GUID* guid; Shape shape; DWORD type; const char* name; };
const EffectType effectTypes[] = {
    {&GUID_ConstantForce, Shape::Constant, DIEFT_CONSTANTFORCE, "ConstantForce"},
    {&GUID_RampForce, Shape::Ramp, DIEFT_RAMPFORCE, "RampForce"},
    {&GUID_Sine, Shape::Sine, DIEFT_PERIODIC, "Sine"},
    {&GUID_Square, Shape::Square, DIEFT_PERIODIC, "Square"},
    {&GUID_Triangle, Shape::Triangle, DIEFT_PERIODIC, "Triangle"},
    {&GUID_SawtoothUp, Shape::SawUp, DIEFT_PERIODIC, "SawtoothUp"},
    {&GUID_SawtoothDown, Shape::SawDown, DIEFT_PERIODIC, "SawtoothDown"},
    {&GUID_Spring, Shape::Condition, DIEFT_CONDITION, "Spring"},
    {&GUID_Damper, Shape::Condition, DIEFT_CONDITION, "Damper"},
    {&GUID_Inertia, Shape::Condition, DIEFT_CONDITION, "Inertia"},
    {&GUID_Friction, Shape::Condition, DIEFT_CONDITION, "Friction"},
};
const EffectType* FindType(REFGUID guid) {
    for(const EffectType& t : effectTypes)
        if(IsEqualGUID(*t.guid, guid)) return &t;
    return nullptr;
}

ULONGLONG NowUs() {
    static LARGE_INTEGER frequency = [] { LARGE_INTEGER f{}; QueryPerformanceFrequency(&f); return f; }();
    LARGE_INTEGER now{};
    QueryPerformanceCounter(&now);
    return ULONGLONG(now.QuadPart / frequency.QuadPart * 1000000 + now.QuadPart % frequency.QuadPart * 1000000 / frequency.QuadPart);
}

struct Pad;
SRWLOCK lock = SRWLOCK_INIT; // pads, their effects and every effect's parameters
struct Guard { Guard() { AcquireSRWLockExclusive(&lock); } ~Guard() { ReleaseSRWLockExclusive(&lock); } };

unsigned loggedCalls = 0;    // a budget for the call log (the effects rFactor makes and changes)
// The strongest level rFactor gave each kind of effect since the last 10 s report, and how often it set one.
struct Received { long peak; unsigned sets; } received[std::size(effectTypes)]{};
bool LogCall() { return ++loggedCalls <= 160; }

struct Effect final : IDirectInputEffect {
    std::atomic<LONG> refs{1};
    Pad* pad;                 // null once its device is gone
    const EffectType* type;
    DWORD duration = INFINITE, gain = DI_FFNOMINALMAX, startDelay = 0, axisCount = 0, axes[4]{};
    bool envelope = false;
    DIENVELOPE shape{};
    LONG constant = 0;
    DIRAMPFORCE ramp{};
    DIPERIODIC periodic{};
    bool playing = false;
    DWORD iterations = 1;
    ULONGLONG started = 0;    // NowUs at Start
    float kick = 0;           // a jolt: a lasting push that jumped, felt for 120 ms
    ULONGLONG kickAt = 0;
    unsigned changes = 0;

    Effect(Pad* p, const EffectType* t) : pad(p), type(t) {}
    void Detach();

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override {
        if(!out) return E_POINTER;
        if(IsEqualIID(iid, IID_IUnknown) || IsEqualIID(iid, IID_IDirectInputEffect)) { *out = this; AddRef(); return S_OK; }
        *out = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ULONG(++refs); }
    ULONG STDMETHODCALLTYPE Release() override {
        const LONG left = --refs;
        if(left == 0) { Detach(); delete this; }
        return ULONG(left);
    }
    HRESULT STDMETHODCALLTYPE Initialize(HINSTANCE, DWORD, REFGUID) override { return DI_OK; }
    HRESULT STDMETHODCALLTYPE GetEffectGuid(LPGUID guid) override {
        if(!guid) return E_POINTER;
        *guid = *type->guid;
        return DI_OK;
    }
    HRESULT STDMETHODCALLTYPE GetParameters(LPDIEFFECT e, DWORD flags) override;
    HRESULT STDMETHODCALLTYPE SetParameters(LPCDIEFFECT e, DWORD flags) override;
    HRESULT STDMETHODCALLTYPE Start(DWORD count, DWORD flags) override;
    HRESULT STDMETHODCALLTYPE Stop() override {
        Guard guard;
        playing = false;
        return DI_OK;
    }
    HRESULT STDMETHODCALLTYPE GetEffectStatus(LPDWORD status) override {
        if(!status) return E_POINTER;
        Guard guard;
        *status = playing ? DIEGES_PLAYING : 0;
        return DI_OK;
    }
    HRESULT STDMETHODCALLTYPE Download() override { return DI_OK; }
    HRESULT STDMETHODCALLTYPE Unload() override { return Stop(); }
    HRESULT STDMETHODCALLTYPE Escape(LPDIEFFESCAPE) override { return DIERR_UNSUPPORTED; }
};

// A controller whose force feedback is played here (one per DirectInput device object).
struct Pad {
    void* device;
    bool acquired = false, actuators = true, paused = false;
    DWORD gain = DI_FFNOMINALMAX;
    std::vector<Effect*> effects; // not referenced: an effect removes itself when released
};
std::vector<std::unique_ptr<Pad>> pads;
struct Known { void* device; bool pad; };
std::vector<Known> known;         // devices already classified (forgotten at their last Release)

void Effect::Detach() {
    Guard guard;
    if(!pad) return;
    auto& list = pad->effects;
    list.erase(std::remove(list.begin(), list.end(), this), list.end());
    pad = nullptr;
}

const char* Describe(const Effect& e, char* text, size_t size) {
    if(e.type->shape == Shape::Constant) snprintf(text, size, "magnitude %ld", e.constant);
    else if(e.type->shape == Shape::Ramp) snprintf(text, size, "ramp %ld..%ld", e.ramp.lStart, e.ramp.lEnd);
    else if(e.type->type == DIEFT_PERIODIC)
        snprintf(text, size, "magnitude %lu offset %ld period %lu us (%.1f Hz)", e.periodic.dwMagnitude, e.periodic.lOffset,
                 e.periodic.dwPeriod, e.periodic.dwPeriod ? 1e6 / e.periodic.dwPeriod : 0.0);
    else snprintf(text, size, "condition");
    return text;
}

HRESULT Effect::SetParameters(LPCDIEFFECT e, DWORD flags) {
    if(!e || e->dwSize < sizeof(DIEFFECT_DX5)) return DIERR_INVALIDPARAM;
    bool start = false, log = false;
    {
        Guard guard;
        const LONG before = constant;
        if(flags & DIEP_DURATION) duration = e->dwDuration;
        if(flags & DIEP_GAIN) gain = (std::min)(e->dwGain, DWORD(DI_FFNOMINALMAX));
        if((flags & DIEP_STARTDELAY) && e->dwSize >= sizeof(DIEFFECT)) startDelay = e->dwStartDelay;
        if((flags & DIEP_AXES) && e->rgdwAxes) {
            axisCount = (std::min)(e->cAxes, DWORD(std::size(axes)));
            memcpy(axes, e->rgdwAxes, axisCount * sizeof(DWORD));
        }
        if(flags & DIEP_ENVELOPE) {
            envelope = e->lpEnvelope != nullptr;
            if(envelope) shape = *e->lpEnvelope;
        }
        if((flags & DIEP_TYPESPECIFICPARAMS) && e->lpvTypeSpecificParams) {
            const DWORD bytes = e->cbTypeSpecificParams;
            if(type->shape == Shape::Constant && bytes >= sizeof(DICONSTANTFORCE))
                constant = static_cast<const DICONSTANTFORCE*>(e->lpvTypeSpecificParams)->lMagnitude;
            else if(type->shape == Shape::Ramp && bytes >= sizeof(DIRAMPFORCE))
                ramp = *static_cast<const DIRAMPFORCE*>(e->lpvTypeSpecificParams);
            else if(type->type == DIEFT_PERIODIC && bytes >= sizeof(DIPERIODIC))
                periodic = *static_cast<const DIPERIODIC*>(e->lpvTypeSpecificParams);
        }
        // A jolt: a lasting push that jumps by more than a quarter of full force in one change.
        if(type->shape == Shape::Constant && duration == INFINITE && playing) {
            const float jump = std::fabs(float(constant - before)) / DI_FFNOMINALMAX;
            if(jump > 0.25f) { kick = (std::min)(1.0f, jump * 1.5f); kickAt = NowUs(); }
        }
        if((flags & DIEP_START) && !(playing && (flags & DIEP_NORESTART))) start = true;
        Received& r = received[type - effectTypes];
        ++r.sets;
        r.peak = (std::max)(r.peak, type->shape == Shape::Constant ? std::labs(constant)
                                    : type->shape == Shape::Ramp ? (std::max)(std::labs(ramp.lStart), std::labs(ramp.lEnd))
                                    : type->type == DIEFT_PERIODIC ? long(periodic.dwMagnitude) : 0L);
        log = ++changes <= 3 && LogCall();
    }
    if(log) {
        char text[96];
        Log("rumble: effect %p %s set (flags %lx): %s, duration %ld us, gain %lu, axes %lu (%lx), envelope %d%s", static_cast<void*>(this),
            type->name, flags, Describe(*this, text, sizeof text), duration == INFINITE ? -1L : long(duration), gain, axisCount,
            axisCount ? axes[0] : 0ul, int(envelope), start ? ", start" : "");
    }
    return start ? Start(1, 0) : DI_OK;
}

HRESULT Effect::GetParameters(LPDIEFFECT e, DWORD flags) {
    if(!e || e->dwSize < sizeof(DIEFFECT_DX5)) return DIERR_INVALIDPARAM;
    Guard guard;
    if(flags & DIEP_DURATION) e->dwDuration = duration;
    if(flags & DIEP_SAMPLEPERIOD) e->dwSamplePeriod = 0;
    if(flags & DIEP_GAIN) e->dwGain = gain;
    if(flags & DIEP_TRIGGERBUTTON) e->dwTriggerButton = DIEB_NOTRIGGER;
    if(flags & DIEP_TRIGGERREPEATINTERVAL) e->dwTriggerRepeatInterval = 0;
    if((flags & DIEP_STARTDELAY) && e->dwSize >= sizeof(DIEFFECT)) e->dwStartDelay = startDelay;
    if(flags & DIEP_AXES) {
        if(e->cAxes < axisCount) { e->cAxes = axisCount; return DIERR_MOREDATA; }
        e->cAxes = axisCount;
        if(e->rgdwAxes) memcpy(e->rgdwAxes, axes, axisCount * sizeof(DWORD));
    }
    if((flags & DIEP_DIRECTION) && e->rglDirection)
        for(DWORD i = 0; i < e->cAxes; ++i) e->rglDirection[i] = 0;
    if((flags & DIEP_ENVELOPE) && e->lpEnvelope) {
        if(envelope) *e->lpEnvelope = shape;
        else e->lpEnvelope = nullptr;
    }
    if(flags & DIEP_TYPESPECIFICPARAMS) {
        const void* data = nullptr;
        DWORD bytes = 0;
        if(type->shape == Shape::Constant) { data = &constant; bytes = sizeof(DICONSTANTFORCE); }
        else if(type->shape == Shape::Ramp) { data = &ramp; bytes = sizeof ramp; }
        else if(type->type == DIEFT_PERIODIC) { data = &periodic; bytes = sizeof periodic; }
        if(e->cbTypeSpecificParams < bytes) { e->cbTypeSpecificParams = bytes; return DIERR_MOREDATA; }
        e->cbTypeSpecificParams = bytes;
        if(bytes && e->lpvTypeSpecificParams) memcpy(e->lpvTypeSpecificParams, data, bytes);
    }
    return DI_OK;
}

HRESULT Effect::Start(DWORD count, DWORD flags) {
    Guard guard;
    if(pad && (flags & DIES_SOLO))
        for(Effect* other : pad->effects) other->playing = false;
    iterations = count ? count : 1;
    started = NowUs();
    playing = true;
    return DI_OK;
}

// ---- Mixing ----
float Wave(Shape shape, double cycles) {
    const double f = cycles - std::floor(cycles);
    switch(shape) {
    case Shape::Square: return f < 0.5 ? 1.0f : -1.0f;
    case Shape::Triangle: return float(f < 0.25 ? 4 * f : f < 0.75 ? 2 - 4 * f : 4 * f - 4);
    case Shape::SawUp: return float(2 * f - 1);
    case Shape::SawDown: return float(1 - 2 * f);
    default: return float(std::sin(cycles * 6.283185307179586));
    }
}

struct Motors { float heavy = 0, light = 0; };

// One effect's share at `now`; false once it has finished.
bool Mix(Effect& e, ULONGLONG now, Motors& m) {
    if(e.kick > 0) {
        const float left = 1 - float(now - e.kickAt) / 120000.0f;
        if(left > 0) m.heavy = (std::max)(m.heavy, e.kick * left);
        else e.kick = 0;
    }
    if(!e.playing) return true;
    const double t = double(now - e.started) - e.startDelay; // microseconds into the effect
    if(t < 0) return true;
    if(e.duration != INFINITE && e.iterations != INFINITE && t > double(e.duration) * e.iterations) return false;
    const double inPass = e.duration != INFINITE && e.duration ? std::fmod(t, double(e.duration)) : t;
    float level = 0;
    if(e.type->shape == Shape::Constant) level = std::fabs(float(e.constant));
    else if(e.type->shape == Shape::Ramp) level = float((std::max)(std::labs(e.ramp.lStart), std::labs(e.ramp.lEnd)));
    else if(e.type->type == DIEFT_PERIODIC) level = float(e.periodic.dwMagnitude);
    else return true;
    if(e.envelope && level > 0) { // attack and fade, in DirectInput's units
        float shaped = level;
        if(e.shape.dwAttackTime && inPass < e.shape.dwAttackTime)
            shaped = e.shape.dwAttackLevel + (level - e.shape.dwAttackLevel) * float(inPass / e.shape.dwAttackTime);
        if(e.duration != INFINITE && e.shape.dwFadeTime && inPass > double(e.duration) - e.shape.dwFadeTime)
            shaped = e.shape.dwFadeLevel + (level - e.shape.dwFadeLevel) * float((e.duration - inPass) / e.shape.dwFadeTime);
        level = (std::max)(0.0f, shaped);
    }
    const float amplitude = (std::min)(1.0f, level / DI_FFNOMINALMAX * e.gain / DI_FFNOMINALMAX);
    if(e.type->type != DIEFT_PERIODIC) { // a push: rumble only when short
        if(e.duration != INFINITE && e.duration <= 500000) m.heavy = (std::max)(m.heavy, amplitude);
        return true;
    }
    const double period = e.periodic.dwPeriod; // microseconds
    const double hz = period > 0 ? 1e6 / period : 1000;
    if(hz <= 12) {
        const double cycles = inPass / period + e.periodic.dwPhase / 36000.0;
        m.heavy = (std::max)(m.heavy, amplitude * (Wave(e.type->shape, cycles) + 1) / 2);
    } else if(hz <= 40) {
        m.heavy = (std::max)(m.heavy, amplitude);
    } else {
        m.light = (std::max)(m.light, amplitude);
    }
    return true;
}

float Boost(float x, float power) {
    x = std::clamp(x, 0.0f, 1.0f);
    return x <= 0 ? 0 : 1 - std::pow(1 - x, power);
}

// ---- Engine and braking ----
// From the TelemInfoV2 of rFactor's plugin interface, which the game fills for its internals plugins
// with 0x5C0230 (Steam 1.255; __thiscall on the player's vehicle [0x877764] + 4, (float dt,
// TelemInfoV2*), ret 8; called by 0x45E320 every few physics steps, only while a plugin asks for
// telemetry). It reads the car and writes only the struct, so it is called here once a frame on the
// game thread (Present) while the player's car exists (0x401220, the game's own check before its
// telemetry) and the game is on the track and not paused. The model is DiRT2VR's:
//   - engine, light motor: ENGINE x (0.15 + 0.85 r^2), r the revs between idle and the rev limit; at
//     the limiter (r > 0.97 with throttle over 0.8) an 8 Hz pulse on the heavy motor.
//   - braking, heavy motor: BRAKING x 0.6 x brake x min(1, speed / 20 m/s); while braking, a wheel
//     turning at under 60% of the car's speed (a lock, or ABS working) pulses both motors at 12 Hz.
//     rFactor gives a wheel's rotation, not its speed: each wheel's rolling radius is learned while it
//     rolls freely (no brake, at speed).
// TelemInfoV2 fields used (the SDK's layout, and what 0x5BFD60 and 0x5C0230 write).
struct Game {
    uintptr_t playerVehicle;
    build::Site telemetryFill, hasPlayerVehicle;
};
constexpr Game kGame[build::Count] = {
    { // Steam 1.255
        .playerVehicle = 0x877764,
        // sub esp,14h; fld [esp+18h]; push ebx; push ebp; push esi; push edi; mov edi,[esp+2Ch]; push edi
        .telemetryFill = {0x5C0230, "83 EC 14 D9 44 24 18 53 55 56 57 8B 7C 24 2C 57"},
        // cmp byte [7783DDh],0; je; mov eax,[877764h]; test eax,eax; je; mov eax,[eax+1FB4h]
        .hasPlayerVehicle = {0x401220, "80 3D DD 83 77 00 00 74 1F A1 64 77 87 00 85 C0 74 16 8B 80 B4 1F 00 00"},
    },
    { // 1.255 (2007): the same code
        .playerVehicle = 0x71528C,
        .telemetryFill = {0x575630, "83 EC 14 D9 44 24 18 53 55 56 57 8B 7C 24 2C 57"},
        .hasPlayerVehicle = {0x4011F0, "80 3D 05 38 6F 00 00 74 1F A1 8C 52 71 00 85 C0 74 16 8B 80 B4 1F 00 00"},
    },
};
const Game* game{};
constexpr size_t telVehicleName = 0x0C, telLocalVel = 0x98, telRpm = 0xF0, telThrottle = 0x100, telBrake = 0x104,
                 telMaxRpm = 0x118, telWheels = 0x17C, telWheelSize = 0x64, telWheelDetached = 0x42, telSize = 0x2EC;
using FillFn = void(__thiscall*)(void*, float, void*);
using HasVehicleFn = bool(__cdecl*)();

struct Telemetry {
    ULONGLONG at = 0;          // NowUs when read; 0 never
    unsigned car = 0;          // the vehicle name's hash: a new car forgets what was learned
    float rpm = 0, maxRpm = 0, throttle = 0, brake = 0, speed = 0; // speed m/s
    float rotation[4]{};       // rad/s, 0 for a wheel that came off
};
SRWLOCK telemetryLock = SRWLOCK_INIT;
Telemetry telemetry;
bool telemetryOn = false;      // engine or braking rumble asked for and the game's code is as expected
float engineShare = 0, brakeShare = 0; // 0-1

// SEH apart from anything with a destructor. False if the game's code faulted.
bool FillTelemetry(uintptr_t vehicle, BYTE* info) {
    __try {
        reinterpret_cast<FillFn>(game->telemetryFill.at)(reinterpret_cast<void*>(vehicle), 0.0f, info);
        return true;
    } __except(EXCEPTION_EXECUTE_HANDLER) {
        return false;
    }
}

// What the mixer learns about the car, and the rumble it adds.
struct Learned {
    unsigned car = 0;
    float idle = 0, highest = 0; // engine rpm: lowest standing, highest seen
    float radius[4]{};           // metres
};
struct Extra { float heavy = 0, light = 0; bool locked = false; };

Extra Compute(const Telemetry& t, Learned& l, ULONGLONG nowMs) {
    if(t.car != l.car) l = {t.car};
    const float speed = t.speed, throttle = std::clamp(t.throttle, 0.0f, 1.0f), brake = std::clamp(t.brake, 0.0f, 1.0f);
    if(t.rpm > 100 && speed < 0.5f && (!l.idle || t.rpm < l.idle)) l.idle = t.rpm;
    l.highest = (std::max)(l.highest, t.rpm);
    for(int i = 0; i < 4; ++i) {
        const float turn = std::fabs(t.rotation[i]);
        if(brake < 0.02f && speed > 8 && turn > 2) {
            const float r = speed / turn;
            l.radius[i] = l.radius[i] ? l.radius[i] + (r - l.radius[i]) * 0.05f : r;
        }
    }
    Extra extra;
    // The rev limit from the game; without one the highest revs seen, and at least 4x idle.
    const float idle = l.idle, max = t.maxRpm > idle + 1 ? t.maxRpm : (std::max)(l.highest, idle * 4);
    if(engineShare > 0 && max > idle + 1 && t.rpm > 0) {
        const float r = std::clamp((t.rpm - idle) / (max - idle), 0.0f, 1.0f);
        extra.light = engineShare * (0.15f + 0.85f * r * r);
        if(r > 0.97f && throttle > 0.8f && (nowMs / 62) % 2) extra.heavy = engineShare * 0.35f;
    }
    if(brakeShare > 0 && brake > 0.05f && speed > 1) {
        float braking = brakeShare * 0.6f * brake * (std::min)(1.0f, speed / 20);
        if(brake > 0.2f && speed > 3)
            for(int i = 0; i < 4; ++i)
                if(l.radius[i] > 0 && std::fabs(t.rotation[i]) * l.radius[i] < 0.6f * speed) extra.locked = true;
        if(extra.locked) {
            const float pulse = brakeShare * ((nowMs / 40) % 2 ? 1.0f : 0.35f);
            braking = (std::max)(braking, pulse);
            extra.light = (std::max)(extra.light, pulse * 0.8f);
        }
        extra.heavy = (std::max)(extra.heavy, braking);
    }
    return extra;
}

// ---- XInput ----
struct PadInput { DWORD packet; WORD buttons; BYTE leftTrigger, rightTrigger; SHORT lx, ly, rx, ry; };
struct Vibration { WORD left, right; };
using GetStateFn = DWORD(WINAPI*)(DWORD, PadInput*);
using SetStateFn = DWORD(WINAPI*)(DWORD, Vibration*);
GetStateFn xinputGetState{};
SetStateFn xinputSetState{};

bool OffRest(const PadInput& s) {
    constexpr int stick = 8000;
    return s.buttons || s.leftTrigger > 30 || s.rightTrigger > 30 || std::abs(s.lx) > stick || std::abs(s.ly) > stick ||
           std::abs(s.rx) > stick || std::abs(s.ry) > stick;
}

std::atomic<bool> stopping{false};
WORD sent[4][2]{};

void Send(DWORD user, WORD left, WORD right) {
    Vibration v{left, right};
    if(xinputSetState && xinputSetState(user, &v) == ERROR_SUCCESS) { sent[user][0] = left; sent[user][1] = right; }
}

DWORD WINAPI MixerThread(void*) {
    const float power = (std::max)(1u, GetConfig().padRumble) / 100.0f;
    bool connected[4]{};
    ULONGLONG lastInput[4]{}, nextScan = 0, lastSend[4]{}, windowStart = NowUs();
    bool inUse[4]{}, quietLogged[4]{};
    PadInput lastState[4]{};
    struct Window {
        unsigned sends = 0; float heavy = 0, light = 0; unsigned playing = 0;
        unsigned mixes = 0, live = 0, locked = 0; float rpm = 0, maxRpm = 0, brake = 0, extraHeavy = 0, extraLight = 0; // telemetry
    } window;
    unsigned windows = 0;
    Learned learned;
    while(!stopping.load()) {
        Sleep(10);
        const ULONGLONG now = NowUs();
        if(now >= nextScan) { // asking an empty slot is slow: the others every 2 s
            for(DWORD user = 0; user < 4; ++user)
                if(!connected[user]) { PadInput s{}; connected[user] = xinputGetState(user, &s) == ERROR_SUCCESS; }
            nextScan = now + 2000000;
        }
        for(DWORD user = 0; user < 4; ++user) {
            if(!connected[user]) continue;
            PadInput s{};
            if(xinputGetState(user, &s) != ERROR_SUCCESS) { connected[user] = false; inUse[user] = false; continue; }
            if(OffRest(s)) { lastInput[user] = now; lastState[user] = s; }
            const bool use = lastInput[user] && now - lastInput[user] < 20000000;
            if(use != inUse[user] || !quietLogged[user]) {
                const PadInput& t = lastState[user];
                Log("rumble: controller %lu %s (buttons %04x, triggers %u %u, sticks %d %d %d %d)", user + 1,
                    use ? "in use (input), rumbling" : lastInput[user] ? "no input for 20 s, quiet" : "quiet until it is used", t.buttons,
                    t.leftTrigger, t.rightTrigger, t.lx, t.ly, t.rx, t.ry);
                inUse[user] = use;
                quietLogged[user] = true;
            }
        }
        Motors m;
        unsigned playing = 0;
        const bool onTrack = *reinterpret_cast<const int*>(globals->gameState) == 5 && !*reinterpret_cast<const BYTE*>(globals->paused);
        {
            Guard guard;
            for(auto& pad : pads) {
                Motors own;
                for(Effect* e : pad->effects) {
                    if(!Mix(*e, now, own)) e->playing = false;
                    playing += e->playing;
                }
                if(!pad->acquired || !pad->actuators || pad->paused) continue;
                const float gain = float(pad->gain) / DI_FFNOMINALMAX;
                m.heavy = (std::max)(m.heavy, own.heavy * gain);
                m.light = (std::max)(m.light, own.light * gain);
            }
        }
        if(!onTrack) m = {};
        Telemetry t;
        if(telemetryOn) {
            AcquireSRWLockShared(&telemetryLock);
            t = telemetry;
            ReleaseSRWLockShared(&telemetryLock);
        }
        Extra extra;
        ++window.mixes;
        if(onTrack && t.at && now - t.at < 200000) { // read in the last 0.2 s
            extra = Compute(t, learned, now / 1000);
            ++window.live;
            window.locked += extra.locked;
            window.rpm = (std::max)(window.rpm, t.rpm);
            window.maxRpm = t.maxRpm;
            window.brake = (std::max)(window.brake, t.brake);
            window.extraHeavy = (std::max)(window.extraHeavy, extra.heavy);
            window.extraLight = (std::max)(window.extraLight, extra.light);
        }
        const float heavy = (std::max)(Boost(m.heavy, power), std::clamp(extra.heavy, 0.0f, 1.0f));
        const float light = (std::max)(Boost(m.light, power), std::clamp(extra.light, 0.0f, 1.0f));
        const WORD left = WORD(std::lround(heavy * 65535)), right = WORD(std::lround(light * 65535));
        for(DWORD user = 0; user < 4; ++user) {
            if(!connected[user]) continue;
            const WORD l = inUse[user] ? left : 0, r = inUse[user] ? right : 0;
            // On a change, and every 0.5 s while it rumbles.
            if(l != sent[user][0] || r != sent[user][1] || ((l || r) && now - lastSend[user] > 500000)) {
                Send(user, l, r);
                lastSend[user] = now;
                ++window.sends;
            }
        }
        window.heavy = (std::max)(window.heavy, m.heavy);
        window.light = (std::max)(window.light, m.light);
        window.playing = (std::max)(window.playing, playing);
        if(now - windowStart >= 10000000) {
            char got[256] = "";
            {
                Guard guard;
                size_t at = 0;
                for(size_t i = 0; i < std::size(received) && at < sizeof got - 48; ++i)
                    if(received[i].sets)
                        at += snprintf(got + at, sizeof got - at, "%s %s %ld x%u", at ? "," : "", effectTypes[i].name, received[i].peak, received[i].sets);
                memset(received, 0, sizeof received);
            }
            char tel[200] = "";
            if(window.live)
                snprintf(tel, sizeof tel, "; telemetry %u of %u mixes: rpm up to %.0f of %.0f (idle %.0f), brake up to %.2f, %u mixes locked, adding heavy %.2f light %.2f",
                         window.live, window.mixes, window.rpm, window.maxRpm, learned.idle, window.brake, window.locked,
                         window.extraHeavy, window.extraLight);
            if((window.sends || window.playing || got[0] || window.live) && ++windows <= 60)
                Log("rumble: last 10 s: %u effects playing at most, motors at most heavy %.2f light %.2f (before strength), %u sends; rFactor set%s%s",
                    window.playing, window.heavy, window.light, window.sends, got[0] ? got : " nothing", tel);
            window = {};
            windowStart = now;
        }
    }
    return 0;
}

// ---- DirectInput hooks ----
template<int W> struct Api;
template<> struct Api<0> {
    using Input = IDirectInput8A; using Device = IDirectInputDevice8A; using Instance = DIDEVICEINSTANCEA;
    using Object = DIDEVICEOBJECTINSTANCEA; using EffectInfo = DIEFFECTINFOA;
    using EnumDevicesCb = LPDIENUMDEVICESCALLBACKA; using EnumObjectsCb = LPDIENUMDEVICEOBJECTSCALLBACKA;
    using EnumEffectsCb = LPDIENUMEFFECTSCALLBACKA;
    static void Name(EffectInfo& info, const char* name) { strncpy_s(info.tszName, name, _TRUNCATE); }
};
template<> struct Api<1> {
    using Input = IDirectInput8W; using Device = IDirectInputDevice8W; using Instance = DIDEVICEINSTANCEW;
    using Object = DIDEVICEOBJECTINSTANCEW; using EffectInfo = DIEFFECTINFOW;
    using EnumDevicesCb = LPDIENUMDEVICESCALLBACKW; using EnumObjectsCb = LPDIENUMDEVICEOBJECTSCALLBACKW;
    using EnumEffectsCb = LPDIENUMEFFECTSCALLBACKW;
    static void Name(EffectInfo& info, const char* name) { for(size_t i = 0; i < std::size(info.tszName); ++i) if(!(info.tszName[i] = name[i])) break; }
};

template<int W> struct Real {
    static inline HRESULT(STDMETHODCALLTYPE* createDevice)(typename Api<W>::Input*, REFGUID, typename Api<W>::Device**, LPUNKNOWN){};
    static inline HRESULT(STDMETHODCALLTYPE* enumDevices)(typename Api<W>::Input*, DWORD, typename Api<W>::EnumDevicesCb, LPVOID, DWORD){};
    static inline ULONG(STDMETHODCALLTYPE* release)(typename Api<W>::Device*){};
    static inline HRESULT(STDMETHODCALLTYPE* getCapabilities)(typename Api<W>::Device*, LPDIDEVCAPS){};
    static inline HRESULT(STDMETHODCALLTYPE* enumObjects)(typename Api<W>::Device*, typename Api<W>::EnumObjectsCb, LPVOID, DWORD){};
    static inline HRESULT(STDMETHODCALLTYPE* getProperty)(typename Api<W>::Device*, REFGUID, LPDIPROPHEADER){};
    static inline HRESULT(STDMETHODCALLTYPE* setProperty)(typename Api<W>::Device*, REFGUID, LPCDIPROPHEADER){};
    static inline HRESULT(STDMETHODCALLTYPE* acquire)(typename Api<W>::Device*){};
    static inline HRESULT(STDMETHODCALLTYPE* unacquire)(typename Api<W>::Device*){};
    static inline HRESULT(STDMETHODCALLTYPE* setCooperativeLevel)(typename Api<W>::Device*, HWND, DWORD){};
    static inline HRESULT(STDMETHODCALLTYPE* getObjectInfo)(typename Api<W>::Device*, typename Api<W>::Object*, DWORD, DWORD){};
    static inline HRESULT(STDMETHODCALLTYPE* createEffect)(typename Api<W>::Device*, REFGUID, LPCDIEFFECT, LPDIRECTINPUTEFFECT*, LPUNKNOWN){};
    static inline HRESULT(STDMETHODCALLTYPE* enumEffects)(typename Api<W>::Device*, typename Api<W>::EnumEffectsCb, LPVOID, DWORD){};
    static inline HRESULT(STDMETHODCALLTYPE* getEffectInfo)(typename Api<W>::Device*, typename Api<W>::EffectInfo*, REFGUID){};
    static inline HRESULT(STDMETHODCALLTYPE* getForceFeedbackState)(typename Api<W>::Device*, LPDWORD){};
    static inline HRESULT(STDMETHODCALLTYPE* sendForceFeedbackCommand)(typename Api<W>::Device*, DWORD){};
    static inline HRESULT(STDMETHODCALLTYPE* enumCreatedEffectObjects)(typename Api<W>::Device*, LPDIENUMCREATEDEFFECTOBJECTSCALLBACK, LPVOID, DWORD){};
};

// Is it an Xbox controller (XInput's HID driver: "IG_" in its device path)? Asked once per device object.
template<int W> bool IsPad(typename Api<W>::Device* device, Pad** out = nullptr) {
    {
        Guard guard;
        for(const Known& k : known)
            if(k.device == device) {
                if(out && k.pad)
                    for(auto& p : pads)
                        if(p->device == device) *out = p.get();
                return k.pad;
            }
    }
    DIPROPGUIDANDPATH path{};
    path.diph.dwSize = sizeof path;
    path.diph.dwHeaderSize = sizeof path.diph;
    path.diph.dwHow = DIPH_DEVICE;
    bool pad = false;
    if(SUCCEEDED(Real<W>::getProperty(device, DIPROP_GUIDANDPATH, &path.diph))) {
        _wcsupr_s(path.wszPath);
        pad = wcsstr(path.wszPath, L"IG_") != nullptr;
    }
    Guard guard;
    for(const Known& k : known)
        if(k.device == device) pad = k.pad; // classified meanwhile
    if(std::none_of(known.begin(), known.end(), [&](const Known& k) { return k.device == device; })) {
        known.push_back({device, pad});
        if(pad) {
            pads.push_back(std::make_unique<Pad>());
            pads.back()->device = device;
            static unsigned logged = 0;
            if(++logged <= 3) Log("rumble: device %p is an Xbox controller: it reports force feedback to rFactor, played as rumble", static_cast<void*>(device));
        }
    }
    if(out && pad)
        for(auto& p : pads)
            if(p->device == device) *out = p.get();
    return pad;
}

template<int W> HRESULT STDMETHODCALLTYPE HookCreateDevice(typename Api<W>::Input* self, REFGUID guid, typename Api<W>::Device** out, LPUNKNOWN outer) {
    const HRESULT result = Real<W>::createDevice(self, guid, out, outer);
    if(SUCCEEDED(result) && out && *out) IsPad<W>(*out);
    return result;
}

template<int W> struct EnumDevicesContext {
    typename Api<W>::Input* input;
    typename Api<W>::EnumDevicesCb callback;
    void* user;
    std::vector<GUID> feedback; // real force-feedback devices
    unsigned listed = 0, pads = 0;
};
template<int W> BOOL CALLBACK CollectInstance(const typename Api<W>::Instance* instance, void* user) {
    static_cast<EnumDevicesContext<W>*>(user)->feedback.push_back(instance->guidInstance);
    return DIENUM_CONTINUE;
}
template<int W> BOOL CALLBACK FilterInstance(const typename Api<W>::Instance* instance, void* user) {
    auto& c = *static_cast<EnumDevicesContext<W>*>(user);
    bool pass = std::any_of(c.feedback.begin(), c.feedback.end(), [&](const GUID& g) { return IsEqualGUID(g, instance->guidInstance); });
    if(!pass) {
        typename Api<W>::Device* device = nullptr;
        if(SUCCEEDED(Real<W>::createDevice(c.input, instance->guidInstance, &device, nullptr)) && device) {
            DIPROPGUIDANDPATH path{};
            path.diph.dwSize = sizeof path;
            path.diph.dwHeaderSize = sizeof path.diph;
            path.diph.dwHow = DIPH_DEVICE;
            if(SUCCEEDED(Real<W>::getProperty(device, DIPROP_GUIDANDPATH, &path.diph))) {
                _wcsupr_s(path.wszPath);
                pass = wcsstr(path.wszPath, L"IG_") != nullptr;
                c.pads += pass;
            }
            Real<W>::release(device);
        }
    }
    if(!pass) return DIENUM_CONTINUE;
    ++c.listed;
    return c.callback(instance, c.user);
}
template<int W> HRESULT STDMETHODCALLTYPE HookEnumDevices(typename Api<W>::Input* self, DWORD type, typename Api<W>::EnumDevicesCb callback, LPVOID user, DWORD flags) {
    if(!(flags & DIEDFL_FORCEFEEDBACK) || !callback) return Real<W>::enumDevices(self, type, callback, user, flags);
    EnumDevicesContext<W> c{self, callback, user};
    Real<W>::enumDevices(self, type, &CollectInstance<W>, &c, flags);
    const HRESULT result = Real<W>::enumDevices(self, type, &FilterInstance<W>, &c, flags & ~DIEDFL_FORCEFEEDBACK);
    static unsigned logged = 0;
    if(++logged <= 4)
        Log("rumble: force-feedback device list (type %lx, flags %lx): %u listed, %u of them Xbox controllers", type, flags, c.listed, c.pads);
    return result;
}

void Forget(void* device) {
    std::vector<Effect*> orphans;
    Guard guard;
    known.erase(std::remove_if(known.begin(), known.end(), [&](const Known& k) { return k.device == device; }), known.end());
    for(auto it = pads.begin(); it != pads.end(); ++it)
        if((*it)->device == device) {
            for(Effect* e : (*it)->effects) { e->pad = nullptr; e->playing = false; }
            pads.erase(it);
            break;
        }
}

template<int W> ULONG STDMETHODCALLTYPE HookRelease(typename Api<W>::Device* self) {
    const ULONG left = Real<W>::release(self);
    if(left == 0) Forget(self);
    return left;
}

template<int W> HRESULT STDMETHODCALLTYPE HookGetCapabilities(typename Api<W>::Device* self, LPDIDEVCAPS caps) {
    const HRESULT result = Real<W>::getCapabilities(self, caps);
    if(SUCCEEDED(result) && caps && IsPad<W>(self)) {
        caps->dwFlags |= DIDC_FORCEFEEDBACK | DIDC_FFATTACK | DIDC_FFFADE | DIDC_SATURATION | DIDC_POSNEGCOEFFICIENTS |
                         DIDC_POSNEGSATURATION | DIDC_DEADBAND | DIDC_STARTDELAY;
        if(caps->dwSize >= sizeof(DIDEVCAPS)) {
            caps->dwFFSamplePeriod = 10000;
            caps->dwFFMinTimeResolution = 1000;
            caps->dwFFDriverVersion = 1;
        }
    }
    return result;
}

template<int W> void Actuator(typename Api<W>::Object& object) {
    if(!(DIDFT_GETTYPE(object.dwType) & DIDFT_ABSAXIS)) return;
    object.dwType |= DIDFT_FFACTUATOR;
    object.dwFlags |= DIDOI_FFACTUATOR;
    if(object.dwSize >= sizeof(object)) { object.dwFFMaxForce = DI_FFNOMINALMAX; object.dwFFForceResolution = 1; }
}
template<int W> struct EnumObjectsContext { typename Api<W>::EnumObjectsCb callback; void* user; bool actuatorsOnly; };
template<int W> BOOL CALLBACK FilterObject(const typename Api<W>::Object* object, void* user) {
    auto& c = *static_cast<EnumObjectsContext<W>*>(user);
    typename Api<W>::Object copy{};
    memcpy(&copy, object, (std::min)(size_t(object->dwSize), sizeof copy));
    Actuator<W>(copy);
    if(c.actuatorsOnly && !(copy.dwType & DIDFT_FFACTUATOR)) return DIENUM_CONTINUE;
    return c.callback(&copy, c.user);
}
template<int W> HRESULT STDMETHODCALLTYPE HookEnumObjects(typename Api<W>::Device* self, typename Api<W>::EnumObjectsCb callback, LPVOID user, DWORD flags) {
    if(!callback || !IsPad<W>(self)) return Real<W>::enumObjects(self, callback, user, flags);
    EnumObjectsContext<W> c{callback, user, (flags & DIDFT_FFACTUATOR) != 0};
    return Real<W>::enumObjects(self, &FilterObject<W>, &c, flags & ~DWORD(DIDFT_FFACTUATOR));
}
template<int W> HRESULT STDMETHODCALLTYPE HookGetObjectInfo(typename Api<W>::Device* self, typename Api<W>::Object* object, DWORD id, DWORD how) {
    const HRESULT result = Real<W>::getObjectInfo(self, object, id, how);
    if(SUCCEEDED(result) && object && IsPad<W>(self)) Actuator<W>(*object);
    return result;
}

template<int W> HRESULT STDMETHODCALLTYPE HookGetProperty(typename Api<W>::Device* self, REFGUID property, LPDIPROPHEADER header) {
    Pad* pad = nullptr;
    if(header && (&property == &DIPROP_FFGAIN || &property == &DIPROP_FFLOAD || &property == &DIPROP_AUTOCENTER) && IsPad<W>(self, &pad) && pad &&
       header->dwSize >= sizeof(DIPROPDWORD)) {
        Guard guard;
        reinterpret_cast<DIPROPDWORD*>(header)->dwData = &property == &DIPROP_FFGAIN ? pad->gain : &property == &DIPROP_AUTOCENTER ? DIPROPAUTOCENTER_OFF : 0;
        return DI_OK;
    }
    return Real<W>::getProperty(self, property, header);
}
template<int W> HRESULT STDMETHODCALLTYPE HookSetProperty(typename Api<W>::Device* self, REFGUID property, LPCDIPROPHEADER header) {
    Pad* pad = nullptr;
    if(header && (&property == &DIPROP_FFGAIN || &property == &DIPROP_AUTOCENTER) && IsPad<W>(self, &pad) && pad) {
        if(&property == &DIPROP_FFGAIN && header->dwSize >= sizeof(DIPROPDWORD)) {
            const DWORD gain = (std::min)(reinterpret_cast<const DIPROPDWORD*>(header)->dwData, DWORD(DI_FFNOMINALMAX));
            bool log;
            { Guard guard; log = pad->gain != gain; pad->gain = gain; }
            if(log && LogCall()) Log("rumble: device %p gain %lu", static_cast<void*>(self), gain);
        }
        return DI_OK;
    }
    return Real<W>::setProperty(self, property, header);
}

template<int W> HRESULT STDMETHODCALLTYPE HookAcquire(typename Api<W>::Device* self) {
    const HRESULT result = Real<W>::acquire(self);
    Pad* pad = nullptr;
    if(SUCCEEDED(result) && IsPad<W>(self, &pad) && pad) { Guard guard; pad->acquired = true; }
    return result;
}
template<int W> HRESULT STDMETHODCALLTYPE HookUnacquire(typename Api<W>::Device* self) {
    const HRESULT result = Real<W>::unacquire(self);
    Pad* pad = nullptr;
    if(IsPad<W>(self, &pad) && pad) {
        Guard guard;
        pad->acquired = false;
        for(Effect* e : pad->effects) e->playing = false; // unacquiring stops a device's effects
    }
    return result;
}
template<int W> HRESULT STDMETHODCALLTYPE HookSetCooperativeLevel(typename Api<W>::Device* self, HWND window, DWORD flags) {
    const HRESULT result = Real<W>::setCooperativeLevel(self, window, flags);
    if(IsPad<W>(self) && LogCall()) Log("rumble: device %p cooperative level %lx -> %08lx", static_cast<void*>(self), flags, result);
    return result;
}

template<class Device> void RecordWheel(Device* device) {
    DIDEVCAPS caps{sizeof caps};
    if(FAILED(device->GetCapabilities(&caps)) || !(caps.dwFlags & DIDC_FORCEFEEDBACK)) return;
    IDirectInputDevice8W* wide = nullptr;
    if(FAILED(device->QueryInterface(IID_IDirectInputDevice8W, reinterpret_cast<void**>(&wide)))) return;
    DIDEVICEINSTANCEW instance{sizeof instance};
    const HRESULT info = wide->GetDeviceInfo(&instance);
    wide->Release();
    if(FAILED(info)) return;
    Guard guard;
    static GUID recorded[16]{};
    static unsigned recordedCount{};
    for(unsigned i = 0; i < recordedCount; ++i)
        if(IsEqualGUID(recorded[i], instance.guidInstance)) return;
    if(recordedCount == std::size(recorded)) return;
    wchar_t id[40]{}, path[MAX_PATH]{};
    if(!StringFromGUID2(instance.guidInstance, id, int(std::size(id))) ||
       swprintf_s(path, L"%ls\\force-feedback-devices.txt", GetConfig().logDir) < 0) return;
    char line[42]{};
    const int size = sprintf_s(line, "%ls\r\n", id);
    if(size <= 0) return;
    HANDLE file = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if(file == INVALID_HANDLE_VALUE) return;
    DWORD written = 0;
    if(WriteFile(file, line, DWORD(size), &written, nullptr) && written == DWORD(size))
        recorded[recordedCount++] = instance.guidInstance;
    CloseHandle(file);
}

template<int W> HRESULT STDMETHODCALLTYPE HookWheelEffect(typename Api<W>::Device* self, REFGUID guid, LPCDIEFFECT params, LPDIRECTINPUTEFFECT* out, LPUNKNOWN outer) {
    const HRESULT result = Real<W>::createEffect(self, guid, params, out, outer);
    if(SUCCEEDED(result) && out && *out) RecordWheel(self);
    return result;
}

template<int W> HRESULT STDMETHODCALLTYPE HookCreateEffect(typename Api<W>::Device* self, REFGUID guid, LPCDIEFFECT params, LPDIRECTINPUTEFFECT* out, LPUNKNOWN outer) {
    Pad* pad = nullptr;
    if(!IsPad<W>(self, &pad) || !pad) return HookWheelEffect<W>(self, guid, params, out, outer);
    if(!out) return E_POINTER;
    *out = nullptr;
    const EffectType* type = FindType(guid);
    if(!type) {
        if(LogCall()) Log("rumble: device %p CreateEffect of an unknown type refused", static_cast<void*>(self));
        return DIERR_DEVICENOTREG;
    }
    auto* effect = new Effect(pad, type);
    { Guard guard; pad->effects.push_back(effect); }
    if(LogCall()) Log("rumble: device %p CreateEffect %s -> %p", static_cast<void*>(self), type->name, static_cast<void*>(effect));
    if(params) {
        const DWORD all = params->dwSize >= sizeof(DIEFFECT) ? DIEP_ALLPARAMS : DIEP_ALLPARAMS_DX5;
        const HRESULT set = effect->SetParameters(params, all);
        if(FAILED(set)) { effect->Release(); return set; }
    }
    *out = effect;
    return DI_OK;
}

template<int W> void Fill(typename Api<W>::EffectInfo& info, const EffectType& type) {
    info = {};
    info.dwSize = sizeof info;
    info.guid = *type.guid;
    info.dwEffType = type.type | DIEFT_FFATTACK | DIEFT_FFFADE | DIEFT_STARTDELAY |
                     (type.type == DIEFT_CONDITION ? DIEFT_SATURATION | DIEFT_POSNEGCOEFFICIENTS | DIEFT_POSNEGSATURATION | DIEFT_DEADBAND : 0);
    info.dwStaticParams = info.dwDynamicParams = DIEP_ALLPARAMS;
    Api<W>::Name(info, type.name);
}
template<int W> HRESULT STDMETHODCALLTYPE HookEnumEffects(typename Api<W>::Device* self, typename Api<W>::EnumEffectsCb callback, LPVOID user, DWORD kind) {
    if(!IsPad<W>(self)) return Real<W>::enumEffects(self, callback, user, kind);
    if(!callback) return DIERR_INVALIDPARAM;
    for(const EffectType& type : effectTypes) {
        if(DIEFT_GETTYPE(kind) != DIEFT_ALL && DIEFT_GETTYPE(kind) != type.type) continue;
        typename Api<W>::EffectInfo info;
        Fill<W>(info, type);
        if(callback(&info, user) == DIENUM_STOP) break;
    }
    return DI_OK;
}
template<int W> HRESULT STDMETHODCALLTYPE HookGetEffectInfo(typename Api<W>::Device* self, typename Api<W>::EffectInfo* info, REFGUID guid) {
    if(!IsPad<W>(self)) return Real<W>::getEffectInfo(self, info, guid);
    const EffectType* type = FindType(guid);
    if(!info) return E_POINTER;
    if(!type) return DIERR_DEVICENOTREG;
    Fill<W>(*info, *type);
    return DI_OK;
}
template<int W> HRESULT STDMETHODCALLTYPE HookGetForceFeedbackState(typename Api<W>::Device* self, LPDWORD state) {
    Pad* pad = nullptr;
    if(!IsPad<W>(self, &pad) || !pad) return Real<W>::getForceFeedbackState(self, state);
    if(!state) return E_POINTER;
    Guard guard;
    const bool anyPlaying = std::any_of(pad->effects.begin(), pad->effects.end(), [](const Effect* e) { return e->playing; });
    *state = DIGFFS_POWERON | (pad->actuators ? DIGFFS_ACTUATORSON : DIGFFS_ACTUATORSOFF) | (pad->paused ? DIGFFS_PAUSED : 0) |
             (anyPlaying ? 0 : DIGFFS_STOPPED) | (pad->effects.empty() ? DIGFFS_EMPTY : 0);
    return DI_OK;
}
template<int W> HRESULT STDMETHODCALLTYPE HookSendForceFeedbackCommand(typename Api<W>::Device* self, DWORD command) {
    Pad* pad = nullptr;
    if(!IsPad<W>(self, &pad) || !pad) return Real<W>::sendForceFeedbackCommand(self, command);
    {
        Guard guard;
        if(command & (DISFFC_RESET | DISFFC_STOPALL)) for(Effect* e : pad->effects) e->playing = false;
        if(command & DISFFC_RESET) pad->paused = false;
        if(command & DISFFC_PAUSE) pad->paused = true;
        if(command & DISFFC_CONTINUE) pad->paused = false;
        if(command & DISFFC_SETACTUATORSON) pad->actuators = true;
        if(command & DISFFC_SETACTUATORSOFF) pad->actuators = false;
    }
    static unsigned logged = 0;
    if(++logged <= 20) Log("rumble: device %p command %lx", static_cast<void*>(self), command);
    return DI_OK;
}
template<int W> HRESULT STDMETHODCALLTYPE HookEnumCreatedEffectObjects(typename Api<W>::Device* self, LPDIENUMCREATEDEFFECTOBJECTSCALLBACK callback, LPVOID user, DWORD flags) {
    Pad* pad = nullptr;
    if(!IsPad<W>(self, &pad) || !pad) return Real<W>::enumCreatedEffectObjects(self, callback, user, flags);
    if(!callback) return DIERR_INVALIDPARAM;
    std::vector<Effect*> list;
    {
        Guard guard;
        for(Effect* e : pad->effects) { e->AddRef(); list.push_back(e); }
    }
    bool stop = false;
    for(Effect* e : list) {
        if(!stop) stop = callback(e, user) == DIENUM_STOP;
        e->Release();
    }
    return DI_OK;
}

bool Hook(void** table, int slot, void* detour, void** original) {
    MH_STATUS status = MH_CreateHook(table[slot], detour, original);
    if(status == MH_OK) status = MH_EnableHook(table[slot]);
    if(status != MH_OK) Log("rumble: hook of slot %d failed: %s", slot, MH_StatusToString(status));
    return status == MH_OK;
}

template<int W> unsigned HookAll(void** input, void** device, void** otherInput, void** otherDevice) {
    // A function the other character set already hooked gets the same original: its detour serves both,
    // which is right for the functions without strings (the ones with strings are separate, logged).
    unsigned hooked = 0;
    auto one = [&](void** table, void** other, int index, void* detour, void** original, void** otherOriginal) {
        if(other && other[index] == table[index]) {
            *original = *otherOriginal;
            if(table == input ? index == 4 : (index == 4 || index == 14 || index == 19 || index == 20))
                Log("rumble: ANSI and Unicode share %s slot %d, which takes strings", table == input ? "DirectInput" : "device", index);
            return;
        }
        hooked += Hook(table, index, detour, original);
    };
    using R = Real<W>;
    using O = Real<1 - W>;
#define RF1VR_HOOK(table, other, index, name, Detour) \
    one(table, other, index, reinterpret_cast<void*>(&Detour<W>), reinterpret_cast<void**>(&R::name), reinterpret_cast<void**>(&O::name))
    RF1VR_HOOK(input, otherInput, 3, createDevice, HookCreateDevice);
    RF1VR_HOOK(input, otherInput, 4, enumDevices, HookEnumDevices);
    RF1VR_HOOK(device, otherDevice, 2, release, HookRelease);
    RF1VR_HOOK(device, otherDevice, 3, getCapabilities, HookGetCapabilities);
    RF1VR_HOOK(device, otherDevice, 4, enumObjects, HookEnumObjects);
    RF1VR_HOOK(device, otherDevice, 5, getProperty, HookGetProperty);
    RF1VR_HOOK(device, otherDevice, 6, setProperty, HookSetProperty);
    RF1VR_HOOK(device, otherDevice, 7, acquire, HookAcquire);
    RF1VR_HOOK(device, otherDevice, 8, unacquire, HookUnacquire);
    RF1VR_HOOK(device, otherDevice, 13, setCooperativeLevel, HookSetCooperativeLevel);
    RF1VR_HOOK(device, otherDevice, 14, getObjectInfo, HookGetObjectInfo);
    RF1VR_HOOK(device, otherDevice, 18, createEffect, HookCreateEffect);
    RF1VR_HOOK(device, otherDevice, 19, enumEffects, HookEnumEffects);
    RF1VR_HOOK(device, otherDevice, 20, getEffectInfo, HookGetEffectInfo);
    RF1VR_HOOK(device, otherDevice, 21, getForceFeedbackState, HookGetForceFeedbackState);
    RF1VR_HOOK(device, otherDevice, 22, sendForceFeedbackCommand, HookSendForceFeedbackCommand);
    RF1VR_HOOK(device, otherDevice, 23, enumCreatedEffectObjects, HookEnumCreatedEffectObjects);
#undef RF1VR_HOOK
    return hooked;
}

BOOL CALLBACK CountInstance(LPCDIDEVICEINSTANCEW instance, LPVOID user) {
    auto& names = *static_cast<std::vector<std::wstring>*>(user);
    names.emplace_back(instance->tszProductName);
    return DIENUM_CONTINUE;
}

} // namespace

void Install() noexcept {
    game = ForBuild(kGame);
    globals = ForBuild(build::kGlobals);
    if(!game || !globals->gameState || GetConfig().showroomPreview) return;
    const unsigned percent = GetConfig().padRumble;
    HMODULE xinput = percent ? LoadLibraryExW(L"xinput1_4.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32) : nullptr;
    if(percent && !xinput) xinput = LoadLibraryExW(L"xinput9_1_0.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if(xinput) {
        xinputGetState = reinterpret_cast<GetStateFn>(GetProcAddress(xinput, "XInputGetState"));
        xinputSetState = reinterpret_cast<SetStateFn>(GetProcAddress(xinput, "XInputSetState"));
    }
    HMODULE dinput = LoadLibraryExW(L"dinput8.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    using CreateFn = HRESULT(WINAPI*)(HINSTANCE, DWORD, REFIID, LPVOID*, LPUNKNOWN);
    const auto create = dinput ? reinterpret_cast<CreateFn>(GetProcAddress(dinput, "DirectInput8Create")) : nullptr;
    if(!create) return;
    IDirectInput8A* inputA = nullptr;
    IDirectInput8W* inputW = nullptr;
    create(GetModuleHandleW(nullptr), DIRECTINPUT_VERSION, IID_IDirectInput8A, reinterpret_cast<void**>(&inputA), nullptr);
    create(GetModuleHandleW(nullptr), DIRECTINPUT_VERSION, IID_IDirectInput8W, reinterpret_cast<void**>(&inputW), nullptr);
    if(!inputA || !inputW) {
        Log("rumble: off (DirectInput8Create failed)");
        if(inputA) inputA->Release();
        if(inputW) inputW->Release();
        return;
    }
    // A real force-feedback device (a wheel) keeps rFactor's force feedback to itself.
    std::vector<std::wstring> wheels;
    inputW->EnumDevices(DI8DEVCLASS_GAMECTRL, &CountInstance, &wheels, DIEDFL_ATTACHEDONLY | DIEDFL_FORCEFEEDBACK);
    const bool emulatePad = percent && xinputGetState && xinputSetState && wheels.empty();
    if(!wheels.empty()) Log("force feedback: observing devices used by rFactor for exit cleanup");
    IDirectInputDevice8A* keyboardA = nullptr;
    IDirectInputDevice8W* keyboardW = nullptr;
    inputA->CreateDevice(GUID_SysKeyboard, &keyboardA, nullptr);
    inputW->CreateDevice(GUID_SysKeyboard, &keyboardW, nullptr);
    unsigned hooked = 0;
    if(keyboardA && keyboardW) {
        void** inputTableA = *reinterpret_cast<void***>(inputA);
        void** inputTableW = *reinterpret_cast<void***>(inputW);
        void** deviceTableA = *reinterpret_cast<void***>(keyboardA);
        void** deviceTableW = *reinterpret_cast<void***>(keyboardW);
        if(emulatePad) {
            hooked = HookAll<0>(inputTableA, deviceTableA, nullptr, nullptr);
            hooked += HookAll<1>(inputTableW, deviceTableW, inputTableA, deviceTableA);
        } else {
            Hook(deviceTableA, 18, reinterpret_cast<void*>(&HookWheelEffect<0>), reinterpret_cast<void**>(&Real<0>::createEffect));
            if(deviceTableA[18] != deviceTableW[18])
                Hook(deviceTableW, 18, reinterpret_cast<void*>(&HookWheelEffect<1>), reinterpret_cast<void**>(&Real<1>::createEffect));
        }
    }
    if(keyboardA) keyboardA->Release();
    if(keyboardW) keyboardW->Release();
    inputA->Release();
    inputW->Release();
    if(!emulatePad) return;
    engineShare = float((std::min)(GetConfig().padEngine, 100u)) / 100;
    brakeShare = float((std::min)(GetConfig().padBraking, 100u)) / 100;
    if(engineShare > 0 || brakeShare > 0) {
        const build::Site telemetrySites[] = {game->telemetryFill, game->hasPlayerVehicle};
        telemetryOn = build::MatchesAll("rumble telemetry", telemetrySites);
        Log("rumble: engine %.0f%%, braking %.0f%% from rFactor's telemetry%s", engineShare * 100, brakeShare * 100,
            telemetryOn ? "" : ": off, the game's telemetry code is not as expected");
    }
    HANDLE thread = CreateThread(nullptr, 0, &MixerThread, nullptr, 0, nullptr);
    if(thread) CloseHandle(thread);
    Log("rumble: Xbox controller rumble from rFactor's force feedback, strength %u%% (%u DirectInput hooks)", percent, hooked);
}

void OnFrame() noexcept {
    if(!telemetryOn || stopping.load()) return;
    if(*reinterpret_cast<const int*>(globals->gameState) != 5 || *reinterpret_cast<const BYTE*>(globals->paused)) return;
    if(!reinterpret_cast<HasVehicleFn>(game->hasPlayerVehicle.at)()) return;
    const uintptr_t vehicle = *reinterpret_cast<const uintptr_t*>(game->playerVehicle);
    if(!vehicle || !*reinterpret_cast<const uintptr_t*>(vehicle + 4)) return;
    alignas(8) static BYTE info[0x400]; // TelemInfoV2 is telSize; room to spare
    std::memset(info, 0, sizeof info);
    if(!FillTelemetry(vehicle + 4, info)) {
        telemetryOn = false;
        Log("rumble: reading rFactor's telemetry faulted; engine and braking rumble off");
        return;
    }
    const auto at = [&](size_t offset) { float v; std::memcpy(&v, info + offset, sizeof v); return std::isfinite(v) ? v : 0.0f; };
    Telemetry t;
    t.at = NowUs();
    unsigned hash = 2166136261u; // FNV-1a of the vehicle name
    for(size_t i = 0; i < 64 && info[telVehicleName + i]; ++i) hash = (hash ^ info[telVehicleName + i]) * 16777619u;
    t.car = hash;
    t.rpm = at(telRpm);
    t.maxRpm = at(telMaxRpm);
    t.throttle = at(telThrottle);
    t.brake = at(telBrake);
    const float vx = at(telLocalVel), vy = at(telLocalVel + 4), vz = at(telLocalVel + 8);
    t.speed = std::sqrt(vx * vx + vy * vy + vz * vz);
    for(int i = 0; i < 4; ++i) {
        const size_t wheel = telWheels + i * telWheelSize;
        t.rotation[i] = info[wheel + telWheelDetached] ? 0.0f : at(wheel);
    }
    static bool logged = false;
    if(!logged) {
        logged = true;
        char name[65]{};
        std::memcpy(name, info + telVehicleName, 64);
        Log("rumble: telemetry for '%s': rpm %.0f of %.0f, speed %.1f m/s, wheels %.1f %.1f %.1f %.1f rad/s", name, t.rpm, t.maxRpm,
            t.speed, t.rotation[0], t.rotation[1], t.rotation[2], t.rotation[3]);
    }
    AcquireSRWLockExclusive(&telemetryLock);
    telemetry = t;
    ReleaseSRWLockExclusive(&telemetryLock);
}

void Stop() noexcept {
    if(stopping.exchange(true)) return;
    for(DWORD user = 0; user < 4; ++user)
        if(sent[user][0] || sent[user][1]) Send(user, 0, 0);
}

} // namespace rf1vr::rumble
