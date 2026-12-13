sampler2D source : register(s0);
sampler2D visible : register(s1);
float4 stepSize : register(c0);

#define SKY_REFLECTION 1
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
    return SkyColour(s,ray,viewpoint.xyz,sunWorld,climate,false);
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
    return rgb * (min(3,max(peak-1,0)) / max(.001,peak));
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
// The world is still linear here, including transparent draws and bloom.
// Apply one hue-preserving shoulder, then encode for the existing SDR filters.
float4 WorldResolve(float2 uv : TEXCOORD0) : COLOR0 {
    float4 original = tex2D(source,uv);
    float3 c = max(0,original.rgb);
    if(stepSize.z > 0) c += tex2D(visible,uv).rgb * stepSize.z;
    float peak = max(c.r,max(c.g,c.b));
    float x = max(peak-.56,0);
    float mapped = min(peak,.56)+.44*x/(.44+x);
    return float4(sqrt(c * (mapped / max(.00001,peak))),original.a);
}

// The fixed-function particles and labels multiply texture and vertex colour.
float4 WorldModulate(float2 uv : TEXCOORD0, float4 diffuse : COLOR0) : COLOR0 {
    float4 c = tex2D(source,uv)*diffuse;
    return float4(c.rgb*c.rgb,c.a);
}
