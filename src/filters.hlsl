// The D3D9 images are already display-encoded. Exposure is in stops, with a
// 2.2 display gamma. The existing OpenXR blit handles the swapchain's sRGB view.
sampler2D scene : register(s0);
sampler2D second : register(s1); // other eye when metering, glow when grading
sampler2D history : register(s2);
sampler2D atlas : register(s3);
sampler2D wide : register(s4);
sampler2D flare : register(s5);
float4 colour : register(c0); // brightness, contrast, saturation, inverse gamma
float4 detail : register(c1); // pixel size, sharpness, temperature
float4 tint : register(c2);   // RGB gains and strength
float4 glow : register(c3);   // intensity, threshold, blur step
float4 exposure : register(c4); // bias, automatic mix, target, smoothing
float4 limits : register(c5); // min EV, max EV, history valid, stereo
float4 meterParams : register(c6); // centre, highlight protection, darken speed, knee
float4 optics : register(c7); // halo, glare, warmth, vignette
float4 curve : register(c8); // black point, inverse range, filmic, daylight
float4 lookup : register(c9); // atlas present, highlight desaturation, lens pass, exposure response
float4 zone : register(c10); // metering size and offset
float4 response : register(c11); // gamma/contrast/saturation change per EV, day operator
float4 tone : register(c12); // day toe/shoulder/midpoint, night operator
float4 stars : register(c13); // amount, length, spokes, aspect
float4 lens : register(c14); // ghost, ring, dirt
float4 nightTone : register(c15);
float4 shape : register(c16); // angle, softness, dispersion, streak tint
float4 film : register(c17); // grain, aberration, barrel distortion, frame
float4 diffusion : register(c18); // scatter, halation, filmic contrast, LUT edge
float4 solar : register(c19);
float4 measured : register(c20); // depth-weighted meter active, EV
static const float3 weights = float3(0.2126, 0.7152, 0.0722);

// 16x16 stratified samples from both eyes reduced to 4x4 then 1x1.
// Store log luminance in [0,1]. Dark interiors cannot drive the meter to infinity.
float4 Meter(float2 uv : TEXCOORD0) : COLOR0 {
    float2 sum = 0;
    [unroll] for (int y=0; y<4; ++y)
        [unroll] for (int x=0; x<4; ++x) {
            float2 p = uv + (float2(x,y) - 1.5) / 16;
            p = (p-.5)*zone.xy + .5 + clamp(zone.zw,(zone.xy-1)*.5,(1-zone.xy)*.5);
            float3 c = lerp(tex2D(scene,p).rgb, tex2D(second,p).rgb, limits.w * 0.5);
            float yLum = dot(weights,c);
            sum += float2(log2(max(0.0625,yLum)),saturate((yLum-.72)*4));
        }
    return float4(1 + sum.x / 64, sum.y / 16, 0, 1);
}

// Two channels keep small changes in EV across frames on ordinary 8-bit targets.
float previousEV() {
    if(measured.x > 0) return measured.y;
    return dot(tex2D(history,0.5).rg, float2(1,1.0/255)) * 8 - 4;
}
float4 Adapt(float2 uv : TEXCOORD0) : COLOR0 {
    float2 sum = 0;
    [unroll] for (int y=0; y<4; ++y)
        [unroll] for (int x=0; x<4; ++x) {
            // At maximum centre weight the middle four tiles get 85% of the vote.
            float w = (x==1 || x==2) && (y==1 || y==2) ? 2.4 : -.8;
            float2 tile = tex2D(scene,(float2(x,y)+0.5)/4).rg;
            sum += float2(tile.r * (1 + w*meterParams.x),tile.g);
        }
    float ev = 2.2 * (log2(exposure.z) - (sum.x/4 - 4));
    ev -= meterParams.y * saturate(sum.y/4) * max(0,ev+.35);
    ev = clamp(ev,limits.x,limits.y);
    if (limits.z > 0) {
        float last = previousEV();
        ev = lerp(last,ev,ev < last ? meterParams.z : exposure.w);
    }
    float packed = (ev + 4) / 8;
    return float4(floor(packed*255)/255, frac(packed*255), 0, 1);
}
float4 Highlights(float2 uv : TEXCOORD0) : COLOR0 {
    float2 d = detail.xy;
    float3 c = (tex2D(scene,uv+d).rgb + tex2D(scene,uv-d).rgb +
                tex2D(scene,uv+float2(d.x,-d.y)).rgb + tex2D(scene,uv+float2(-d.x,d.y)).rgb) * 0.25;
    float ev = exposure.x;
    if (lookup.w > 0 && exposure.y > 0) ev += previousEV()*exposure.y;
    float intensity = dot(c,weights) * exp2(clamp(ev,-2,2)*lookup.w/2.2);
    return float4(c * smoothstep(glow.y-meterParams.w,glow.y+meterParams.w,intensity),1);
}
float4 Blur(float2 uv : TEXCOORD0) : COLOR0 {
    float2 d = glow.zw;
    return tex2D(scene,uv)*0.227027 +
           (tex2D(scene,uv+1.384615*d)+tex2D(scene,uv-1.384615*d))*0.316216 +
           (tex2D(scene,uv+3.230769*d)+tex2D(scene,uv-3.230769*d))*0.070270;
}
// A quarter-resolution pass with equally spaced rays in physical pixel space.
float4 Lens(float2 uv : TEXCOORD0) : COLOR0 {
    float3 colourSum = 0;
    if (stars.x > 0) {
        [loop] for (int i=0; i<int(stars.z); ++i) {
            float angle = shape.x+6.2831853*i/stars.z;
            float2 step = float2(cos(angle)/stars.w,sin(angle))*(.005+.047*stars.y);
            float3 streak = 0;
            [unroll] for(int k=1; k<=5; ++k)
            {
                float2 offset = step*k*.2;
                float2 q = uv+offset;
                float3 tap = tex2Dlod(scene,float4(q,0,0)).rgb;
                if(shape.y>0) {
                    float2 side = float2(-offset.y,offset.x)*.09*shape.y;
                    tap = .5*tap+.25*(tex2Dlod(scene,float4(q+side,0,0)).rgb+tex2Dlod(scene,float4(q-side,0,0)).rgb);
                }
                if(shape.z>0) {
                    float2 s = offset*.1*shape.z;
                    tap.rb = float2(tex2Dlod(scene,float4(q+s,0,0)).r,tex2Dlod(scene,float4(q-s,0,0)).b);
                }
                streak += tap*(6-k)/15;
            }
            colourSum += streak * (stars.x*1.8/stars.z);
        }
    }
    float2 d = uv-.5;
    if(solar.z > 0) {
        float2 axis = solar.xy-.5;
        float2 a = (d+.7*axis)*float2(stars.w,1);
        float2 b = (d-.35*axis)*float2(stars.w,1);
        colourSum += solar.z*(float3(.18,.26,.35)*exp2(-650*dot(a,a))+
                              float3(.4,.25,.1)*exp2(-1300*dot(b,b)));
    }
    if(lens.x > 0)
        colourSum += lens.x*(tex2D(scene,.5-d*.68).rgb * float3(.5,.36,.28) +
                              tex2D(scene,.5-d*1.3).rgb * float3(.22,.33,.45) * (1-smoothstep(.32,.39,max(abs(d.x),abs(d.y)))));
    if(lens.y > 0) {
        float2 radius = d*float2(stars.w,1);
        float2 step = d*.18/max(.001,length(radius));
        colourSum += lens.y*float3(tex2D(scene,uv-step*.96).r,tex2D(scene,uv-step).g,
                                  tex2D(scene,uv-step*1.04).b)*smoothstep(0,.16,length(radius));
    }
    if(lens.z > 0) {
        float2 pixel = floor(uv*128);
        float w = diffusion.w*diffusion.w;
        float index = pixel.y*128+pixel.x;
        float2 coord = float2(fmod(index,w),floor(index/w));
        float speck = tex2D(atlas,(coord+.5)/float2(w,2*diffusion.w)).a;
        colourSum += lens.z * speck * tex2D(scene,uv).rgb;
    }
    return float4(colourSum,1);
}

float3 Hable(float3 x) {
    return ((x*(.15*x+.05)+.004)/(x*(.15*x+.5)+.06)) - .06666667;
}
// These curves fit an already display-encoded scene. Preserve headroom from positive EV.
float3 MapTone(float3 c, float op, float3 knobs) {
    if(op < .5) {
        float3 high = max(0,c-.65);
        return lerp(c,min(c,.65)+high/(1+high/.35),curve.z);
    }
    c = max(0,c);
    if(op > 4.5) {
        c *= exp2((knobs.z-.5)*1.5);
        c *= 1-knobs.x*.7*(1-smoothstep(0,.45,c));
        float start = .95-.55*knobs.y;
        float3 h = max(0,c-start);
        return min(c,start)+h/(1+h/(1-start));
    }
    float3 x = c*c;
    if(op < 1.5) {
        x *= 2;
        x = x*(1+.25*x)/(1+x);
    } else if(op < 2.5) {
        x *= .82;
        x = x*(2.51*x+.03)/(x*(2.43*x+.59)+.14);
    } else if(op < 3.5) {
        // AgX-inspired log contrast with a gentle reduction in saturation near white.
        float3 t = saturate(log2(1+5*x)/2.807355);
        x = lerp(t*.75,t*t*(3-2*t),.52);
        x = lerp(x,dot(x,weights),.22*smoothstep(.48,1,dot(x,weights)));
    } else x = Hable(3*x)/Hable(4.5);
    return sqrt(max(0,x));
}
float3 Table(float3 c) {
    float n = diffusion.w;
    float z = c.b*(n-1);
    float slice = min(n-2,floor(z));
    float2 p = (c.rg*(n-1) + .5 + float2(slice*n,0)) / float2(n*n,2*n);
    float2 dz = float2(1.0/n,0), night = float2(0,.5);
    float3 dayColour = lerp(tex2D(atlas,p).rgb,tex2D(atlas,p+dz).rgb,z-slice);
    float3 nightColour = lerp(tex2D(atlas,p+night).rgb,tex2D(atlas,p+night+dz).rgb,z-slice);
    return lerp(nightColour,dayColour,curve.w);
}
float4 Grade(float2 uv : TEXCOORD0) : COLOR0 {
    float2 radial = uv-.5;
    float radius = dot(radial,radial);
    uv += radial*radius*film.z*.14;
    float3 c = tex2D(scene,uv).rgb;
    if(film.y>0) {
        float2 shift = radial*radius*film.y*.015;
        c.rb = float2(tex2D(scene,uv+shift).r,tex2D(scene,uv-shift).b);
    }
    if (detail.z > 0) {
        float2 x = float2(detail.x,0), y = float2(0,detail.y);
        float3 neighbours = (tex2D(scene,uv+x).rgb+tex2D(scene,uv-x).rgb+
                             tex2D(scene,uv+y).rgb+tex2D(scene,uv-y).rgb)*0.25;
        c += clamp((c-neighbours)*detail.z, -0.12, 0.12);
    }
    float3 light = 0;
    if (lookup.z > 0) light += tex2D(flare,uv).rgb;
    if (glow.x > 0) light += glow.x * tex2D(second,uv).rgb;
    if (optics.x > 0) light += optics.x * tex2D(wide,uv).rgb;
    if(diffusion.x+diffusion.y > 0) {
        float3 scattered = tex2D(wide,uv).rgb;
        light += scattered*diffusion.x*.55 + max(0,scattered-c)*float3(1,.21,.045)*diffusion.y;
    }
    if (optics.y > 0) {
        float2 d = float2(detail.x*12,0);
        light += optics.y * lerp(1,float3(.45,.76,1.55),shape.w) * ((tex2D(second,uv+d)+tex2D(second,uv-d))*.32 +
                (tex2D(second,uv+2*d)+tex2D(second,uv-2*d))*.13 +
                (tex2D(second,uv+4*d)+tex2D(second,uv-4*d))*.05).rgb;
    }
    c += light * float3(1+optics.z,1,1-optics.z) * (1-saturate(c));
    float adjustment = 0;
    if (exposure.y > 0) adjustment = previousEV() * exposure.y;
    float ev = exposure.x + adjustment;
    float3 adapt = clamp(1+response.xyz*adjustment,.5,1.5);
    float warmth = detail.w * (2 * saturate(dot(c,weights)) - 0.7);
    c *= exp2(ev/2.2) * float3(1+warmth,1,1-warmth) * lerp(1,tint.rgb,tint.w);
    c = lerp(dot(c,weights),c,colour.z*adapt.z);
    c = (c - 0.5) * colour.y*adapt.y + 0.5 + colour.x;
    c = (c-curve.x)*curve.y;
    float3 mapped = MapTone(c,response.w,tone.xyz);
    if(curve.w < 1 && (response.w != tone.w || response.w == 5))
        mapped = lerp(MapTone(c,tone.w,nightTone.xyz),mapped,curve.w);
    if(diffusion.z>0) {
        float3 t = saturate(mapped);
        mapped = lerp(mapped,t*t*(3-2*t),diffusion.z*.45);
    }
    float l = dot(mapped,weights);
    c = lerp(mapped,l,lookup.y*smoothstep(.62,1,l));
    c = pow(saturate(c),colour.w/adapt.x);
    if (lookup.x > 0) c = Table(c);
    float2 pos = uv*2-1;
    c *= 1 - optics.w * smoothstep(.18,1.8,dot(pos,pos));
    if(film.x>0) {
        float noise = frac(52.9829189*frac(dot(floor(uv/detail.xy)+film.w,float2(.06711056,.00583715))));
        c += (noise-.5)*film.x*.09;
    }
    return float4(c,1);
}
