#pragma once
#include <algorithm>
#include <cmath>

namespace rf1vr::filters {
// Display luminance, with weights applied before trimming. A partially retained
// bin contributes only its surviving weight, including on uniform frames.
struct ExposureMeter {
    float bins[256]{}, total{}, ev{}, target{}, skyFraction{}, shade{}, visible{};
    bool valid{};
    unsigned frames{};
    void Sample(const unsigned char* data, unsigned eyes, float w, float h, float x, float y,
                float centre, float cockpit, float sky) {
        std::fill_n(bins,256,0.f);
        total = 0;
        const float cx = .5f+std::clamp(x,(w-1)*.5f,(1-w)*.5f);
        const float cy = .5f+std::clamp(y,(h-1)*.5f,(1-h)*.5f);
        float open = 0, light = 0;
        for(unsigned eye=0; eye<eyes; ++eye) {
            const auto* p = data + eye*8192;
            for(int j=0; j<32; ++j) for(int i=0; i<64; ++i,p+=4) {
                if(i<4 && j<4) light += p[3]/255.f;
                if(p[1]>192) ++open;
                const float u = std::abs(((i+.5f)/64-cx)/w);
                const float v = std::abs(((j+.5f)/32-cy)/h);
                if(u>.5f || v>.5f) continue;
                float weight = 1+centre*((u<.25f && v<.25f) ? 2.4f : -.8f);
                weight *= p[1]>192 ? 1-sky : p[1]>64 ? 1-cockpit : 1.f;
                bins[*p] += weight;
                total += weight;
            }
        }
        skyFraction = open/(eyes*2048);
        visible = light/(eyes*16);
        shade = data[2]/255.f;
    }

    bool Measure(float low, float high, float key, float protect, float minimum, float maximum) {
        if(total < 1) return false;
        const float first = low*total, last = (1-high)*total;
        float sum = 0, bright = 0, n = 0;
        for(int i=0; i<256; ++i) {
            float end = n+bins[i];
            float weight = std::min(last,end)-std::max(first,n);
            n = end;
            if(weight<=0) continue;
            const float y = i/255.f;
            sum += std::log2(std::max(.0625f,y))*weight;
            bright += std::clamp((y-.72f)*4,0.f,1.f)*weight;
        }
        const float range = last-first;
        float desired = 2.2f*(std::log2(key)-sum/range);
        desired -= protect*std::min(1.f,4*bright/range)*std::max(0.f,desired+.35f);
        target = std::clamp(desired,minimum,maximum);
        return true;
    }

    void Adapt(float dt, float brighten, float darken, float entry, float exitSpeed, float stability) {
        if(!valid || dt>.5f) ev = target;
        const float delta = target-ev;
        const bool tunnel = skyFraction < .045f;
        float speed = delta>0 ? brighten : darken;
        if(delta>.35f && tunnel && entry>0) speed = entry;
        if(delta<-.35f && exitSpeed>0) speed = exitSpeed;
        const float hold = stability*.09f;
        if(std::abs(delta)>hold)
            ev += (delta-std::copysign(hold,delta))*(1-std::exp(-dt*speed/(1+stability*.65f)));
        valid = true;
    }
};
}
