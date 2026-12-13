// Verified stock PS 2.0 interfaces. The new shaders use the game's original vertex
// shader, UVs, gloss, local lights, reflection mask and environment cube.
#if MATERIAL < 4
#include "scene_lighting.hlsl"
#else
float4 ambient : register(c0);
float4 sun : register(c1);
float3 direction : register(c2);
float4 gloss : register(c3);
float4 cubeBlend : register(c4);
sampler2D surfaceMap : register(s0);
#if MATERIAL == 7
sampler2D secondMap : register(s1);
sampler2D bumpMap : register(s2);
samplerCUBE envMap : register(s3);
#elif MATERIAL == 8
sampler2D bumpMap : register(s1);
samplerCUBE envMap : register(s2);
#elif MATERIAL == 5 || MATERIAL == 10
sampler2D secondMap : register(s1);
samplerCUBE envMap : register(s2);
#else
samplerCUBE envMap : register(s1);
#endif

struct Input {
    float4 colour : COLOR0;
    float4 extra : COLOR1;
#if MATERIAL == 7
    float4 uv : TEXCOORD0;
#else
    float2 uv : TEXCOORD0;
#endif
#if MATERIAL == 7 || MATERIAL == 8
    float2 bump : TEXCOORD1;
    float3 light : TEXCOORD2;
    float3 view : TEXCOORD3;
    float3 row0 : TEXCOORD4;
    float3 row1 : TEXCOORD5;
    float3 row2 : TEXCOORD6;
#elif MATERIAL == 5 || MATERIAL == 10
    float2 detail : TEXCOORD1;
    float3 normal : TEXCOORD2;
    float3 view : TEXCOORD3;
#else
    float3 normal : TEXCOORD1;
    float3 view : TEXCOORD2;
#endif
};
#endif

sampler2D skyMap : register(s4);
float4 finish : register(c29); // road grain, metallic paint, dynamic sky, static road candidate
float4 strength : register(c30); // road, paint, reflections, direct light
float4 sunlight : register(c31); // weather RGB multiplier

float3 Square(float3 x) { return x * x; }

#if MATERIAL == 4
// The fixed-function car shader supplies the reflection vector in TEXCOORD1.
// Only RGB uses the texture factor. Coverage comes from the base and vertex.
float4 FixedCoat(float2 uv : TEXCOORD0, float3 r : TEXCOORD1, float4 colour : COLOR0) : COLOR0 {
    float4 base = tex2D(surfaceMap,uv);
    float3 rgb = lerp(base.rgb, texCUBE(envMap,r).rgb, finish.x) * colour.rgb;
    return float4(Square(rgb),base.a * colour.a);
}
#endif

#if MATERIAL == 0
// The verified light sprites use the texture's original coverage and vertex
// fade. Only their RGB contributes extra radiance to the world and bloom.
float4 UnlitGlow(float2 uv : TEXCOORD0, float4 colour : COLOR0) : COLOR0 {
    float4 bulb = tex2D(surfaceMap,uv) * colour;
    return float4(Square(bulb.rgb)*(1+finish.x),bulb.a);
}
float4 DiffuseGlow(Input i) : COLOR0 {
    float4 base = Shade(i,false);
    float3 emission = tex2D(surfaceMap,i.uv).rgb*i.colour.rgb;
    return float4(Square(base.rgb)+Square(emission)*finish.x,base.a);
}
#endif

// The older materials are authored in display space. Approximate their transfer
// with gamma 2. Keep the light energy and the specular lobes unclamped until output.
float4 Surface(Input i, bool neutral, bool liveSky, out float4 mask) {
    mask = 0;
    float4 base = tex2D(surfaceMap, i.uv.xy);
    float3 specMask = 1;
#if MATERIAL == 2
    base = saturate(base * tex2D(secondMap, i.uv.zw) + tex2D(thirdMap, i.detail.xy));
    specMask = tex2D(fourthMap, i.detail.zw).rgb;
#elif MATERIAL == 1 || MATERIAL == 3 || MATERIAL == 7
    specMask = tex2D(secondMap, i.uv.zw).rgb;
#elif MATERIAL == 5 || MATERIAL == 10
    specMask = tex2D(secondMap, i.detail).rgb;
#endif
#if MATERIAL == 7 || MATERIAL == 8
    float3 bump = tex2D(bumpMap, i.bump).xyz * 2 - 1;
    float3 n = float3(dot(bump,i.row0),dot(bump,i.row1),dot(bump,i.row2));
    float3 l = normalize(i.light);
#elif MATERIAL == 3
    float3 n = tex2D(thirdMap, i.bump).xyz * 2 - 1;
    float3 l = i.light;
#else
    float3 n = normalize(i.normal);
    float3 l = direction;
#endif
    float3 v = float3(0,0,1);
#if MATERIAL != 0
    v = -normalize(i.view);
    // The stock eye vector carries distance, including in the road tangent basis.
    // Validate it against final depth to reject any geometry drawn over this pixel.
    mask.b = saturate((log2(max(.125,length(i.view)))+3)/12);
#endif
    // Prefer greys and tiled, static surfaces. A moving car can share the road's
    // shader and normal-map layout, so the renderer also checks the object matrix.
    float road = 0;
#if MATERIAL == 2 || MATERIAL == 3
    float chroma = max(base.r,max(base.g,base.b)) - min(base.r,min(base.g,base.b));
    float asphalt = saturate(1 - 5 * chroma) * saturate(2 - 2 * dot(base.rgb, float3(.299,.587,.114)));
    mask.a = .49*finish.w*asphalt;
    road = strength.x * asphalt;
    base.rgb *= 1 - .30 * road * (1 - base.rgb);
    // Reuse mip-filtered stone detail in the road's own UV space. Taking a
    // difference rejects the texture's average tint and fades at a distance.
    float2 grainUV = i.uv.xy*4.7;
    float3 grit = tex2D(surfaceMap,grainUV).rgb - tex2D(surfaceMap,grainUV+.031).rgb;
    float grain = finish.x * asphalt * clamp(dot(grit,float3(.30,.59,.11)),-.16,.16);
    base.rgb = saturate(base.rgb + grain*.65);
    specMask *= 1 - grain*2;
#endif
    float nl = saturate(dot(n,l));
    float4 illumination = ambient + sun * nl + i.extra;
    float alpha = saturate(illumination.a) * base.a * i.colour.a;
    float3 highlight = 0;
#if MATERIAL != 0
    float nh = dot(n,normalize(l+v));
#if MATERIAL == 3
    nh = saturate(nh);
#endif
    float lobe = pow(abs(nh), max(gloss.a,.001));
    float grazing = 1 - saturate(dot(n,v));
    float fresnel = grazing * grazing;
    fresnel *= fresnel * grazing;
#endif
#if MATERIAL >= 4
    float3 reflection = reflect(-v,n);
    float3 env = texCUBE(envMap, reflection).rgb;
    if(liveSky) {
        float3 r = normalize(reflection);
        float2 uv = .5+.5*r.xz/(1+abs(r.y));
        float3 skyRGB = tex2D(skyMap,uv).rgb;
        env = lerp(env,skyRGB,finish.z*smoothstep(.02,.32,r.y));
    }
    float reflectivity = base.a;
#if MATERIAL == 4 || MATERIAL == 5
    reflectivity = saturate(cubeBlend.a);
    alpha = lerp(base.a, 1, reflectivity) * saturate(illumination.a) * i.colour.a;
#elif MATERIAL == 9
    reflectivity = 1;
    alpha = (base.a + 1) * saturate(illumination.a);
#elif MATERIAL == 10
    // This additive cube variant takes its reflection mask from the specular
    // texture, including in the alpha output. There is no blendPct constant.
    reflectivity = dot(specMask, float3(.30,.59,.11));
    alpha = (base.a + reflectivity) * saturate(illumination.a) * i.colour.a;
#else
    alpha *= 2;
#endif
#if MATERIAL != 6 && MATERIAL != 8
    highlight = saturate(lobe + i.extra.rgb) * gloss.rgb * specMask;
#endif
    // Octahedral world-space reflection direction. Alpha separates paint and road.
    float3 oct = reflection / max(.00001,dot(abs(reflection),float3(1,1,1)));
    float2 folded = (1-abs(oct.yx)) * (step(0,oct.xy)*2-1);
    mask.rg = .5+.5*(oct.z < 0 ? folded : oct.xy);
    mask.a = .51+.49*saturate(reflectivity);
    if(neutral) {
        float3 lit = saturate(illumination.rgb);
#if MATERIAL == 4 || MATERIAL == 5
        float3 rgb = lerp(base.rgb * lit + highlight, env * lit, reflectivity) * i.colour.rgb;
#elif MATERIAL == 9
        float3 rgb = (base.rgb + env) * lit + highlight * i.colour.rgb;
#else
        float3 rgb = ((base.rgb + env * reflectivity) * lit + highlight) * i.colour.rgb;
#endif
        return float4(rgb,alpha);
    }
#endif
    float3 incident = sun.rgb * sunlight.rgb;
    float3 direct = max(0, incident) * nl;
    float3 sky = max(0, ambient.rgb + i.extra.rgb);
    float3 light = max(0, ambient.rgb + incident * nl + i.extra.rgb);
    // Hold ambient in shadow and make the warm direct component more directional.
    float3 sunTint = float3(1.13,1.065,.99) * (.86 + .29 * nl);
    float3 energy = lerp(Square(light), Square(sky * .97 + direct * sunTint), strength.w);
    float3 diffuse = Square(base.rgb) * energy;
#if MATERIAL >= 1 && MATERIAL <= 3
    highlight = (gloss.rgb * lobe + i.extra.rgb) * specMask;
    // A broad secondary lobe gives coarse surfaces a softer glancing reflection.
    float broad = pow(saturate(nh), max(2,gloss.a * .25));
    highlight = lerp(highlight, specMask * (gloss.rgb * (.35*lobe + .52*broad) + i.extra.rgb
        + .18 * fresnel * nl * incident), road);
#if MATERIAL == 3
    highlight *= saturate(1 - i.extra.a * sqrt(diffuse));
#endif
    diffuse += Square(max(0,highlight));
#elif MATERIAL >= 4
    // Retain authored masks. A clear coat reflects most strongly at grazing angles.
    float f = saturate(reflectivity * lerp(1, .62 + 1.12*fresnel, strength.z));
    float3 reflected = Square(env) * lerp(energy, .36*energy + .64, strength.z);
    float glint = pow(saturate(dot(n,normalize(l+v))), max(48, 1.75 * gloss.a));
    float3 coat = strength.y * reflectivity * glint * nl * incident * (1.4 + fresnel);
    // Give the paint under the clear coat some depth away from the sun glint.
    float luminance = dot(diffuse, float3(.299,.587,.114));
    diffuse = max(0, lerp(luminance, diffuse, 1 + .24 * strength.y));
    // Pigmented base coat under the colourless lacquer. Keep the reflected
    // horizon neutral at grazing angles and honour the original paint mask.
    float metal = finish.y * saturate(reflectivity) * (1-fresnel);
    float3 pigment = saturate(.18 + base.rgb*1.12);
    float flake = pow(saturate(nh),max(6,.38*gloss.a));
    reflected *= lerp(1,pigment,metal);
    coat += metal * pigment * specMask * incident * nl * (.44*flake+.06);
    diffuse *= 1 - .38*metal;
    diffuse *= 1 - strength.y * .18 * f;
#if MATERIAL == 4 || MATERIAL == 5
    diffuse = lerp(diffuse + Square(highlight), reflected, f);
#else
    diffuse += reflected * f + Square(highlight);
#endif
    diffuse += coat;
#endif
#if MATERIAL != 9
    diffuse *= Square(i.colour.rgb);
#endif
    return float4(diffuse, saturate(alpha));
}

float4 Surface(Input i, bool neutral, bool liveSky) {
    float4 unused;
    return Surface(i,neutral,liveSky,unused);
}
#if MATERIAL >= 4
float4 Identity(Input i) : COLOR0 { return Surface(i, true, false); }
#endif
float4 Mark(Input i) : COLOR0 {
#if MATERIAL >= 4
    return float4(0,1,1,Identity(i).a);
#else
    return float4(1,0,1,Identity(i).a);
#endif
}
float4 Display(float4 c) {
    float peak = max(c.r,max(c.g,c.b));
    float x = max(peak - .64, 0);
    c.rgb *= (min(peak,.64) + .36*x/(.36+x)) / max(peak,.00001);
    return float4(sqrt(c.rgb),c.a);
}
float4 Enhanced(Input i) : COLOR0 { return Display(Surface(i,false,false)); }
float4 Linear(Input i) : COLOR0 { return Surface(i,false,false); }
float4 ReflectSky(Input i) : COLOR0 { return Display(Surface(i,false,true)); }
float4 LinearSky(Input i) : COLOR0 { return Surface(i,false,true); }

float4 Masked(Input i, out float4 mask : COLOR1) : COLOR0 { return Display(Surface(i,false,false,mask)); }
float4 MaskedLinear(Input i, out float4 mask : COLOR1) : COLOR0 { return Surface(i,false,false,mask); }
float4 MaskedSky(Input i, out float4 mask : COLOR1) : COLOR0 { return Display(Surface(i,false,true,mask)); }
float4 MaskedLinearSky(Input i, out float4 mask : COLOR1) : COLOR0 { return Surface(i,false,true,mask); }
