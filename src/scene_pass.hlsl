sampler2D source : register(s0);
sampler2D visible : register(s1);
float4 stepSize : register(c0);

#include "sky.hlsli"
float4 sunWorld : register(c1);
float4 climate : register(c2);
float4 viewpoint : register(c3);

// Recover the stock HUD's premultiplied coverage just as the OpenXR HUD does.
float4 DesktopHud(float2 uv : TEXCOORD0) : COLOR0 {
    float4 c = tex2D(source,uv);
    return float4(c.rgb, max(sqrt(saturate(c.a)), max(c.r, max(c.g, c.b))));
}

// Stereographic projection of the entire upper hemisphere in one draw.
float4 Hemisphere(float2 uv : TEXCOORD0) : COLOR0 {
    float2 p = uv*2-1;
    float r2 = dot(p,p);
    float3 ray = float3(2*p.x,1-r2,2*p.y)/(1+r2);
    SkyLight s = SkyLighting(ray.y,clamp(dot(ray,sunWorld.xyz),-1,1),sunWorld.y,viewpoint.w);
    return SkyColour(s,ray,viewpoint.xyz,sunWorld,climate);
}

// Filter the projected alpha silhouette once, before either eye samples it.
// A normalised, symmetric tent keeps the shadow centred and preserves coverage.
float4 Shadow(float2 uv : TEXCOORD0) : COLOR0 {
    float a = 0;
    [unroll] for(int y=-1; y<=1; ++y)
        [unroll] for(int x=-1; x<=1; ++x)
            a += tex2D(source,uv+float2(x,y)*stepSize.xy).a * (x ? 1:2) * (y ? 1:2);
    return float4(0,0,0,a/16);
}

float3 Bright(float2 uv) {
    float3 rgb = tex2D(source,uv).rgb;
    float peak = max(rgb.r,max(rgb.g,rgb.b));
    // Suppress highlights covered by subsequent legacy geometry or transparency.
    float3 sdr = tex2D(visible,uv).rgb;
    float seen = smoothstep(.58,.84,max(sdr.r,max(sdr.g,sdr.b)));
    return rgb * (seen * min(2,max(peak-1,0)) / max(.001,peak));
}
float4 BloomExtract(float2 uv : TEXCOORD0) : COLOR0 {
    float3 glow = 0;
    [unroll] for(int y=0; y<4; ++y)
        [unroll] for(int x=0; x<4; ++x)
            glow += Bright(uv+(float2(x,y)-1.5)*stepSize.xy);
    return float4(glow/16,1);
}
float4 BloomBlur(float2 uv : TEXCOORD0) : COLOR0 {
    float2 d = stepSize.xy;
    float3 rgb = tex2D(source,uv).rgb * .227028;
    rgb += (tex2D(source,uv+d*1.384615).rgb+tex2D(source,uv-d*1.384615).rgb)*.316216;
    rgb += (tex2D(source,uv+d*3.230769).rgb+tex2D(source,uv-d*3.230769).rgb)*.070270;
    return float4(rgb,1);
}
float4 BloomCombine(float2 uv : TEXCOORD0) : COLOR0 {
    float3 glow = tex2D(source,uv).rgb * stepSize.z;
    clip(max(glow.r,max(glow.g,glow.b))-.00005);
    float4 scene = tex2D(visible,uv);
    float3 energy = scene.rgb * scene.rgb;
    return float4(sqrt(energy+(1-energy)*(1-exp2(-2.2*glow))),scene.a);
}
