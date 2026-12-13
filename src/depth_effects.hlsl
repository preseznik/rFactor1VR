// All passes share the current eye's asymmetric projection. Scene colour, when
// needed, is captured before compositing, filters and the HUD.
cbuffer Params : register(b0) {
    float2 size, invSize;
    float2 inverseScale, centre;
    float2 clipZW;
    float strength, radius;
    float distanceLimit, taps, hazeStart, hazeScale;
    float3 hazeColour;
    float density;
    float4 sun;       // UV, ray strength, glow strength
    float4 shaft;     // length, falloff, colour temperature, sun elevation
    float4 up;        // view-space world up and camera validity
    float4 air;       // distance haze, horizon, desaturation, low fog
    float4 directionToSun;
    float4 weather;   // wind x/z, cloud cover, scattering strength
    float4 worldX;    // view-space world axis and sun obstruction
    float4 worldZ;    // view-space world axis and sky enabled
    float4 camera;    // world origin and moving cloud shadow strength
    float4 sunWorld;  // world-space sun and layered sky flag
    float4 driving;   // scene reflections, wetness, driving lights and night glow
    float4 driver;    // xyz base camera, w scene-linear FP16 target
    float4 forward;  // xyz car heading, w change in daylight from visual time
    float4 rearX, rearY, rearZ; // world direction to mirror clip space, rearZ.w is capture validity
    float4 deckShape, cloudDetail;
};
#if MSAA
Texture2DMS<float> depth : register(t0);
#else
Texture2D<float> depth : register(t0);
#endif
Texture2D<float2> ambient : register(t1);
Texture2D<float2> scattering : register(t2);
#if MSAA
Texture2DMS<float4> scene : register(t3);
Texture2DMS<float4> surfaces : register(t4);
#else
Texture2D<float4> scene : register(t3);
Texture2D<float4> surfaces : register(t4);
#endif
Texture2D<float4> lamps : register(t5);
Texture2D<float4> rearScene : register(t6);
SamplerState rearLinear : register(s0);

float4 Fullscreen(uint id : SV_VertexID) : SV_Position {
    return float4(id == 2 ? 3 : -1, id == 1 ? 3 : -1, 0, 1);
}

float Raw(int2 p) {
    p = clamp(p,0,int2(size)-1);
#if MSAA
    return depth.Load(p,0);
#else
    return depth.Load(int3(p,0));
#endif
}
float3 View(int2 p, float raw) {
    float z = clipZW.y / min(raw - clipZW.x,-1.e-7);
    float2 ndc = (p + .5) * invSize * float2(2,-2) + float2(-1,1);
    return float3((ndc-centre)*inverseScale,1) * z;
}
float3 Delta(int2 p, float3 origin) {
    return View(p,Raw(p)) - origin;
}
float3 Slope(int2 p, int2 axis, float3 origin) {
    float3 a = Delta(p+axis,origin), b = -Delta(p-axis,origin);
    return abs(a.z) < abs(b.z) ? a : b;
}

float2 Occlusion(float4 pos : SV_Position) : SV_Target {
    int2 p = int2(pos.xy)*2;
    float z = Raw(p);
    float3 origin = View(p,z);
    if (z >= 1 || origin.z >= distanceLimit) return 0;
    float3 n = cross(Slope(p,int2(1,0),origin),Slope(p,int2(0,1),origin));
    n *= rsqrt(max(dot(n,n),1.e-20));
    // Cap the radius close to the driver. Avoid long streaks across the steering
    // wheel and keep the same physical scale when changing eye resolution.
    float r = min(radius,origin.z*.4);
    float2 pixels = .5 * size * r / (origin.z * abs(inverseScale));
    float sum = 0;
    float2 direction = float2(.92388,.38268);
    // Fixed golden-angle disk. No per-frame or per-eye noise.
    [loop] for(int i=0; i<int(taps); ++i) {
        float step = (i+.5)/taps;
        int2 offset = int2(round(direction * pixels * (.06+.94*step*step)));
        float3 d = Delta(p+offset,origin);
        float d2 = max(dot(d,d),1.e-10);
        float facing = saturate(dot(n,d)*rsqrt(d2) - .08);
        sum += facing * saturate(1-d2/(r*r));
        direction = float2(-.737369*direction.x-.675490*direction.y,
                            .675490*direction.x-.737369*direction.y);
    }
    float fade = 1-smoothstep(.65*distanceLimit,distanceLimit,origin.z);
    return float2(saturate(sum * (3.5/taps)) * fade,origin.z);
}

float Upsample(int2 p, float z) {
    // Relative depth separates near cockpit edges from distant track pixels.
    // Blend four neighbours with a tent filter even on even pixels to suppress aliasing.
    int2 base = int2(floor((float2(p)-.5)*.5));
    float2 f = (float2(p)-.5)*.5 - base;
    float weighted = 0, total = 0;
    [unroll] for(int y=0;y<2;++y)
        [unroll] for(int x=0;x<2;++x) {
            float2 sampleAO = ambient.Load(int3(base+int2(x,y),0));
            float w = (x ? f.x : 1-f.x)*(y ? f.y : 1-f.y);
            float dz = (sampleAO.y-z)/max(.015,z*.025);
            w *= rcp(1+dz*dz);
            weighted += w*sampleAO.x;
            total += w;
        }
    return weighted/max(total,.08);
}

float2 Shafts(float4 pos : SV_Position) : SV_Target {
    float2 uv = (4*pos.xy)*invSize;
    float2 toSun = sun.xy-uv;
    float dist = length(toSun*float2(size.x/size.y,1));
    float reach = .06+.95*shaft.x;
    if(dist > reach) return 0;
    // A narrow sample cone prevents a single leaf or fence wire flashing the whole image.
    float visible = 0;
    [unroll] for(int y=-1;y<=1;++y)
        [unroll] for(int x=-1;x<=1;++x)
            visible += step(1,Raw(int2(sun.xy*size)+int2(x,y)*3))/9;
    if(visible <= 0) return 0;
    float sum = 0;
    [unroll] for(int i=0;i<20;++i) {
        float t = (i+.5)/20;
        sum += step(1,Raw(int2((uv+toSun*t)*size))) * (1.5-t);
    }
    float attenuation = pow(saturate(1-dist/reach),1+4*shaft.y);
    return visible * float2(sum*.05*attenuation,exp2(-dist*18)*attenuation);
}
float2 ReadShafts(int2 p) {
    float2 uv = (p+.5)*.25-.5;
    int2 base = int2(floor(uv));
    float2 f = frac(uv);
    return lerp(lerp(scattering.Load(int3(base,0)),scattering.Load(int3(base+int2(1,0),0)),f.x),
                lerp(scattering.Load(int3(base+int2(0,1),0)),scattering.Load(int3(base+1,0)),f.x),f.y);
}

// Colours authored for the SDR renderer use the same gamma-2 convention
// as the material shaders. Screen-space samples already match the target.
float3 SceneColour(float3 c) { return driver.w ? c*c : c; }
float3 MeterColour(float3 c) { return driver.w ? sqrt(max(0,c)) : c; }

#include "sky.hlsli"
#include "driving_light.hlsli"

float4 Weather(float3 ray, bool sky, float distance, float4 layer) {
    float3 worldRay = float3(dot(ray,worldX.xyz),dot(ray,up.xyz),dot(ray,worldZ.xyz));
    float mu = clamp(dot(ray,directionToSun.xyz), -1, 1);
    SkyLight s = SkyLighting(worldRay.y,mu,shaft.w,worldX.w);
    if(sky) {
        float3 origin = (sunWorld.w || camera.w) ? camera.xyz : 0;
        float4 colour = SkyColour(s,worldRay,origin,sunWorld,weather,driver.w != 0);
        layer = lerp(layer,float4(colour.rgb,1),lerp(colour.a,1,abs(forward.w)));
    } else {
        // Project each visible point up to the moving deck along the sunlight.
        // Dim only the underlying scene contribution, leaving fog and haze intact.
        if(camera.w > 0 && distance > 4 && shaft.w > 0 && weather.z > 0) {
            float3 position = camera.xyz + worldRay*distance;
            float mass = CloudMass(CloudUV(position,sunWorld.xyz,weather.xy),weather.z);
            float cover = CloudCover(mass,weather.z);
            float shadow = camera.w*cover*smoothstep(4,15,distance)*smoothstep(0,.16,shaft.w);
            layer.a += (1-layer.a)*shadow*(.36-.23*worldX.w);
        }
        float path = max(0,distance-9)*(.00065+.0017*weather.z);
        float optical = weather.w*path*(.65+.65*s.horizon);
        float rayleigh = .75*(1+mu*mu);
        float3 airColour = lerp(lerp(s.zenith,s.rim,.7)*(.7+.3*rayleigh),s.rim*.85,weather.z)+s.glow;
        layer = lerp(layer,float4(SceneColour(saturate(airColour)),1),1-exp2(-optical));
    }
    return layer;
}

// A compact, fixed-pitch scene sample. No colour or depth surface leaves the GPU.
// Alpha samples light visibility around the solar disc for desktop lens ghosts.
float4 MeterGrid(float4 pos : SV_Position) : SV_Target {
    int2 p = int2(pos.xy * size / float2(64,32));
    float z = Raw(p);
    float distance = View(p,z).z;
    float light = 0;
    if (pos.x < 4 && pos.y < 4)
        light = step(1,Raw(int2(sun.xy*size + (pos.xy-2)*3)));
    float shade = 0;
    if (worldZ.w && shaft.w > 0 && weather.z > 0) {
        float2 uv = CloudUV(camera.xyz,sunWorld.xyz,weather.xy);
        shade = CloudCover(CloudMass(uv,weather.z),weather.z)*smoothstep(0,.10,shaft.w);
    }
    return float4(dot(MeterColour(SceneRGB(p)),float3(.2126,.7152,.0722)),
                  z >= 1 ? 1 : distance < 2.4 ? .5 : 0, shade, light);
}

float4 Composite(float4 pos : SV_Position) : SV_Target {
    int2 p = int2(pos.xy);
    float raw = Raw(p);
    bool sky = raw >= 1;
    if (sky && !directionToSun.w && !worldZ.w && !forward.w) return 0;
    float3 pointInView = View(p,raw);
    float ao = 0;
    if (strength > 0 && pointInView.z < distanceLimit)
        ao = strength * Upsample(p,pointInView.z);
    float distance = length(pointInView);
    float3 ray = pointInView/max(.001,distance);
    float fog = sky ? 0 : density * (1-exp2(-max(0,distance-hazeStart)*hazeScale));
    // Accumulate premultiplied layers. The fixed-function blend retains the scene and its alpha.
    float4 result = float4(SceneColour(hazeColour)*fog,ao + fog*(1-ao));
    if(!sky && any(driving > 0)) {
        float4 surface = DrivingLight(p,pointInView,ray,distance);
        result += surface*(1-result.a);
    }
    // Compensate for the game's baked-in daylight without changing the race
    // clock. Leave highlights and the separate headlight layer intact.
    // Original retains the track's own sky textures. Relight them along with
    // the world when the visual clock moves away from race time.
    if((!sky || !worldZ.w) && forward.w != 0) {
        float3 rgb = SceneRGB(p);
        float peak = max(rgb.r,max(rgb.g,rgb.b));
        // A saturated paint channel is common in daylight. Only protect peaks
        // above display white on a linear target when simulating darkness.
        if(forward.w < 0) {
            float emitter = driver.w ? smoothstep(1.25,3,peak) : 0;
            result.a += (1-result.a)*(1-emitter)*(-forward.w)*(driver.w ? .94 : .76);
        } else {
            float weight = (1-result.a)*(1-smoothstep(.78,1.15,peak));
            result.rgb += weight*forward.w*min(rgb*(driver.w ? 3 : 1.1),.42);
        }
    }
    float farWeight = sky ? 0 : 1-exp2(-max(0,distance-12)*.004);
    if (air.z > 0 && farWeight > 0) {
#if MSAA
        float3 rgb = scene.Load(p,0).rgb;
#else
        float3 rgb = scene.Load(int3(p,0)).rgb;
#endif
        float grey = dot(rgb,float3(.2126,.7152,.0722));
        result += float4(grey,grey,grey,1)*(1-result.a)*farWeight*air.z;
    }
    if (up.w > 0 && any(air.xyw > 0) && farWeight > 0) {
        float elevation = dot(ray,up.xyz);
        float horizon = exp2(-abs(elevation)*13);
        float ground = exp2(-max(0,dot(pointInView,up.xyz)+1)*.09);
        float optical = farWeight*(air.x + air.y*horizon + air.w*ground);
        float daylight = smoothstep(-.15,.14,shaft.w);
        float sunset = 1-smoothstep(.02,.45,abs(shaft.w));
        float facing = saturate(dot(ray,directionToSun.xyz));
        float3 tint = lerp(float3(.64,.76,.88),float3(1,.64,.37),sunset*(.4+.6*facing));
        tint = lerp(float3(.09,.13,.21),tint,daylight);
        result = lerp(result,float4(SceneColour(tint),1),1-exp2(-optical));
    }
    if (worldZ.w) result = Weather(ray,sky,distance,result);
    if (directionToSun.w && (sky || distance > 2)) {
        float2 rays = ReadShafts(p);
        float strength = dot(rays,sun.zw*float2(.38,.68)) * (sky ? 1 : smoothstep(2,28,distance));
        float3 tint = saturate(1+float3(.23,-.19,-.5)*shaft.z);
        result = lerp(result,float4(SceneColour(tint),1),saturate(strength));
    }
    return result;
}
