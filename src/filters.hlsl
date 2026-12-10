// The D3D9 images are already display-encoded. Exposure is in stops, with a
// 2.2 display gamma. The existing OpenXR blit handles the swapchain's sRGB view.
sampler2D scene : register(s0);
sampler2D second : register(s1); // other eye when metering, glow when grading
sampler2D history : register(s2);
sampler2D atlas : register(s3);
sampler2D wide : register(s4);
float4 colour : register(c0); // brightness, contrast, saturation, inverse gamma
float4 detail : register(c1); // pixel size, sharpness, temperature
float4 tint : register(c2);   // RGB gains and strength
float4 glow : register(c3);   // intensity, threshold, blur step
float4 exposure : register(c4); // bias, automatic mix, target, smoothing
float4 limits : register(c5); // min EV, max EV, history valid, stereo
float4 meterParams : register(c6); // centre, highlight protection, darken speed, knee
float4 optics : register(c7); // halo, glare, warmth, vignette
float4 curve : register(c8); // black point, inverse range, filmic, daylight
float4 lookup : register(c9); // atlas present
static const float3 weights = float3(0.2126, 0.7152, 0.0722);

// 16x16 stratified samples from both eyes reduced to 4x4 then 1x1.
// Store log luminance in [0,1]. Dark interiors cannot drive the meter to infinity.
float4 Meter(float2 uv : TEXCOORD0) : COLOR0 {
    float2 sum = 0;
    [unroll] for (int y=0; y<4; ++y)
        [unroll] for (int x=0; x<4; ++x) {
            float2 p = uv + (float2(x,y) - 1.5) / 16;
            float3 c = lerp(tex2D(scene,p).rgb, tex2D(second,p).rgb, limits.w * 0.5);
            float yLum = dot(weights,c);
            sum += float2(log2(max(0.0625,yLum)),saturate((yLum-.72)*4));
        }
    return float4(1 + sum.x / 64, sum.y / 16, 0, 1);
}

// Two channels keep small changes in EV across frames on ordinary 8-bit targets.
float previousEV() {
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
    return float4(c * smoothstep(glow.y-meterParams.w,glow.y+meterParams.w,dot(c,weights)),1);
}
float4 Blur(float2 uv : TEXCOORD0) : COLOR0 {
    float2 d = glow.zw;
    return tex2D(scene,uv)*0.227027 +
           (tex2D(scene,uv+1.384615*d)+tex2D(scene,uv-1.384615*d))*0.316216 +
           (tex2D(scene,uv+3.230769*d)+tex2D(scene,uv-3.230769*d))*0.070270;
}
float3 Table(float3 c) {
    float z = c.b*31;
    float slice = min(30,floor(z));
    float2 p = (c.rg*31 + .5 + float2(slice*32,0)) / float2(1024,64);
    float2 dz = float2(1.0/32,0), night = float2(0,.5);
    float3 dayColour = lerp(tex2D(atlas,p).rgb,tex2D(atlas,p+dz).rgb,z-slice);
    float3 nightColour = lerp(tex2D(atlas,p+night).rgb,tex2D(atlas,p+night+dz).rgb,z-slice);
    return lerp(nightColour,dayColour,curve.w);
}
float4 Grade(float2 uv : TEXCOORD0) : COLOR0 {
    float3 c = tex2D(scene,uv).rgb;
    if (detail.z > 0) {
        float2 x = float2(detail.x,0), y = float2(0,detail.y);
        float3 neighbours = (tex2D(scene,uv+x).rgb+tex2D(scene,uv-x).rgb+
                             tex2D(scene,uv+y).rgb+tex2D(scene,uv-y).rgb)*0.25;
        c += clamp((c-neighbours)*detail.z, -0.12, 0.12);
    }
    float3 light = 0;
    if (glow.x > 0) light += glow.x * tex2D(second,uv).rgb;
    if (optics.x > 0) light += optics.x * tex2D(wide,uv).rgb;
    if (optics.y > 0) {
        float2 d = float2(detail.x*12,0);
        light += optics.y * ((tex2D(second,uv+d)+tex2D(second,uv-d))*.32 +
                (tex2D(second,uv+2*d)+tex2D(second,uv-2*d))*.13 +
                (tex2D(second,uv+4*d)+tex2D(second,uv-4*d))*.05).rgb;
    }
    c += light * float3(1+optics.z,1,1-optics.z) * (1-saturate(c));
    float ev = exposure.x;
    if (exposure.y > 0) ev += previousEV() * exposure.y;
    float warmth = detail.w * (2 * saturate(dot(c,weights)) - 0.7);
    c *= exp2(ev/2.2) * float3(1+warmth,1,1-warmth) * lerp(1,tint.rgb,tint.w);
    c = lerp(dot(c,weights),c,colour.z);
    c = (c - 0.5) * colour.y + 0.5 + colour.x;
    c = (c-curve.x)*curve.y;
    // Soft shoulder before clipping. Preserve headroom generated by positive EV.
    float3 high = max(0,c-.65);
    c = lerp(c,min(c,.65) + high/(1+high/.35),curve.z);
    c = pow(saturate(c),colour.w);
    if (lookup.x > 0) c = Table(c);
    float2 pos = uv*2-1;
    c *= 1 - optics.w * smoothstep(.18,1.8,dot(pos,pos));
    return float4(c,1);
}
