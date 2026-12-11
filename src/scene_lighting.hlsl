// Light the supported opaque materials with the game's interpolators, constants,
// texture coordinates and alpha. The only artistic change is the RGB shoulder.
float4 ambient : register(c0);
float4 sun : register(c1);
float3 direction : register(c2);
float4 gloss : register(c3);
sampler2D surfaceMap : register(s0);
sampler2D secondMap : register(s1);
sampler2D thirdMap : register(s2);
sampler2D fourthMap : register(s3);

struct Input {
    float4 colour : COLOR0;
    float4 extra : COLOR1;
#if MATERIAL == 0
    float2 uv : TEXCOORD0;
    float3 normal : TEXCOORD2;
#else
    float4 uv : TEXCOORD0;
#if MATERIAL == 1
    float3 normal : TEXCOORD1;
    float3 view : TEXCOORD2;
#elif MATERIAL == 2
    float4 detail : TEXCOORD1;
    float3 normal : TEXCOORD2;
    float3 view : TEXCOORD3;
#else
    float2 bump : TEXCOORD1;
    float3 light : TEXCOORD2;
    float3 view : TEXCOORD3;
#endif
#endif
};

float3 Shoulder(float3 light) {
    // Unit slope at 0.8, with room for detail above 1.0 before surface tint.
    float3 excess = max(light - 0.8, 0.0);
    return min(saturate(light), 0.8) + 0.2 * excess / (0.2 + excess);
}

float4 Shade(Input i, bool soft) {
    float4 base = tex2D(surfaceMap, i.uv.xy);
#if MATERIAL == 3
    float3 normal = tex2D(thirdMap, i.bump).rgb * 2 - 1;
    float3 light = i.light;
#else
    float3 normal = normalize(i.normal);
    float3 light = direction;
#endif
#if MATERIAL == 2
    base = saturate(base * tex2D(secondMap, i.uv.zw) + tex2D(thirdMap, i.detail.xy));
#elif MATERIAL == 0
    base = saturate(base);
#endif
    float4 irradiance = ambient + sun * saturate(dot(normal, light)) + i.extra;
    float4 result = saturate(irradiance);
    if(soft) result.rgb = Shoulder(irradiance.rgb);
    result *= base;
#if MATERIAL != 0
    float3 halfVector = normalize(light - normalize(i.view));
    float cosine = dot(normal, halfVector);
#if MATERIAL == 3
    cosine = saturate(cosine);
#endif
    float3 spec = saturate(gloss.rgb * pow(abs(cosine), gloss.w) + i.extra.rgb);
#if MATERIAL == 2
    spec *= tex2D(fourthMap, i.detail.zw).rgb;
#else
    spec *= tex2D(secondMap, i.uv.zw).rgb;
#endif
#if MATERIAL == 3
    spec *= 1 - i.extra.a * result.rgb;
#endif
    result.rgb += spec;
#endif
    return result * i.colour;
}

float4 SoftLight(Input i) : COLOR0 { return Shade(i, true); }
float4 Identity(Input i) : COLOR0 { return Shade(i, false); }
