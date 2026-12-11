// Current eye only. Never feed reflections, the HUD or the preceding frame
// back into the colour capture.
float3 SceneRGB(int2 p) {
    p = clamp(p,0,int2(size)-1);
#if MSAA
    return scene.Load(p,0).rgb;
#else
    return scene.Load(int3(p,0)).rgb;
#endif
}

float3 WorldToView(float3 v) {
    return v.x*worldX.xyz + v.y*up.xyz + v.z*worldZ.xyz;
}
float3 ReflectionDirection(float2 packed) {
    float2 xy = packed*2-1;
    float3 d = float3(xy,1-abs(xy.x)-abs(xy.y));
    d.xy -= (step(0,d.xy)*2-1)*saturate(-d.z);
    return normalize(WorldToView(d));
}

float2 Project(float3 p) {
    return .5+float2(.5,-.5)*(centre+p.xy/(p.z*inverseScale));
}

// Subpixel hit filtering. Exclude neighbours on a different surface instead
// of carrying a bright foreground colour across a moving silhouette.
float4 ReflectedColour(float2 uv, float z, float thickness, bool road) {
    float2 f = uv*size-.5;
    int2 base = int2(floor(f));
    f -= base;
    float4 sampleSum = 0;
    [unroll] for(int y=0;y<2;++y) [unroll] for(int x=0;x<2;++x) {
        int2 pixel = base+int2(x,y);
        float raw = Raw(pixel);
        float distance = clipZW.y/min(raw-clipZW.x,-1.e-7);
        float weight = (x ? f.x : 1-f.x)*(y ? f.y : 1-f.y);
        weight *= (raw<1)*(1-smoothstep(.3,1,abs(distance-z)/thickness));
        sampleSum += float4(SceneRGB(pixel),1)*weight;
    }
    return float4(sampleSum.rgb / max(.001,sampleSum.a),smoothstep(.06,road ? .8 : .6,sampleSum.a));
}

// Advance exponentially along the reflected ray. Refine the first depth
// crossing and reject a large discontinuity rather than smearing foreground
// colours along the silhouette. Unseen geometry retains its original shading.
float4 TraceScene(float3 start, float3 direction, bool road) {
    if(direction.z <= .025) return 0;
    float bias = max(.055,start.z*.018);
    float prev = bias;
    float t = bias*2;
    float2 uv = 0;
    [loop] for(int k=0; k<20; ++k) {
        float3 q = start+direction*t;
        uv = Project(q);
        if(any(uv<=0) || any(uv>=1)) return 0;
        int2 pixel = int2(uv*size);
        float raw = Raw(pixel);
        float z = clipZW.y / min(raw-clipZW.x,-1.e-7);
        if(raw < 1 && z < q.z && z > start.z+bias) {
            [unroll] for(int j=0; j<4; ++j) {
                float mid = (prev+t)*.5;
                float3 probe = start+direction*mid;
                int2 test = int2(Project(probe)*size);
                float testZ = clipZW.y / min(Raw(test)-clipZW.x,-1.e-7);
                if(testZ < probe.z && testZ > start.z+bias) t = mid;
                else prev = mid;
            }
            q = start+direction*t;
            uv = Project(q);
            pixel = int2(uv*size);
            z = clipZW.y / min(Raw(pixel)-clipZW.x,-1.e-7);
            float mismatch = abs(q.z-z);
            float thickness = max(.18,z*.065);
            float fade = 1-smoothstep(thickness*.4,thickness,mismatch);
            fade *= smoothstep(bias*1.5,bias*5,t);
            float2 margin = min(uv,1-uv);
            fade *= smoothstep(0,.045,min(margin.x,margin.y));
            float4 colour = ReflectedColour(uv,z,thickness,road);
            colour.a *= fade;
            return colour;
        }
        if(t > 125) break;
        prev = t;
        t = t*1.39+.06;
    }
    return 0;
}

// The game's rear camera supplies only a narrow strip of the environment.
// It has no parallax correction, so fade it out on more distant bodywork.
float4 SceneRear(float3 direction, float distance) {
    float3 world = float3(dot(direction,worldX.xyz),dot(direction,up.xyz),dot(direction,worldZ.xyz));
    float z = dot(world,rearZ.xyz);
    if(z <= .025 || distance >= 22) return 0;
    float2 uv = .5+float2(.5,-.5)*float2(dot(world,rearX.xyz),dot(world,rearY.xyz))/z;
    float2 edge = min(uv,1-uv);
    if(any(edge <= 0)) return 0;
    float fade = smoothstep(0,.045,edge.x)*smoothstep(0,.12,edge.y)*(1-smoothstep(5,22,distance));
    return float4(SceneColour(rearScene.SampleLevel(rearLinear,uv,0).rgb),.4*fade);
}

float4 SurfaceLight(int2 p, float3 position, float3 ray, float distance) {
#if MSAA
    float4 m = surfaces.Load(p,0);
#else
    float4 m = surfaces.Load(int3(p,0));
#endif
    if(m.a <= .003 || distance > 160) return 0;
    float stored = exp2(m.b*12-3);
    // A later cockpit, car, mirror or instrument can occlude the marked surface.
    if(abs(stored-distance) > max(.025,distance*.045)) return 0;
    if(m.a > .5) {
        float weight = saturate((m.a-.51)/.49)*driving.x;
        if(weight < .005) return 0;
        float3 direction = ReflectionDirection(m.rg);
        float4 hit = TraceScene(position,direction,false);
        if(hit.a <= 0 && rearZ.w > 0) hit = SceneRear(direction,distance);
        float grazing = saturate(.5+.5*dot(ray,direction));
        float amount = weight*hit.a*(.28+.48*grazing);
        return float4(hit.rgb*amount,amount);
    }
    if(driving.y <= 0 || distance < 1.4 || dot(position,up.xyz) > .5) return 0;
    // Restrict the road heuristic to upward-facing surfaces. Derive the bank
    // from final depth, including for materials whose normals use tangent space.
    // A wider derivative reduces depth quantisation shimmer on the distant
    // track. Keep the nearer side of an edge, as in the contact shadow pass.
    int stride = distance > 12 ? 3 : 1;
    float3 n = cross(Slope(p,int2(stride,0),position),Slope(p,int2(0,stride),position));
    n *= rsqrt(max(dot(n,n),1.e-18));
    if(dot(n,ray)>0) n = -n;
    float flat = smoothstep(.72,.94,dot(n,up.xyz));
    float wet = driving.y*saturate(m.a/.49)*flat*smoothstep(1.4,3.7,distance)*(1-smoothstep(80,160,distance));
    if(wet < .005) return 0;
    float2 xz = camera.xz+float2(dot(position,worldX.xyz),dot(position,worldZ.xyz));
    float film = smoothstep(.25,.77,.68*Noise(xz*.29)+.32*Noise(xz*1.45));
    float3 normal = normalize(lerp(up.xyz,n,.78));
    float3 direction = reflect(ray,normal);
    float4 hit = TraceScene(position,direction,true);
    float grazing = pow(1-saturate(-dot(normal,ray)),4);
    float fresnel = (.09+.65*grazing)*(.38+.62*film);
    float day = smoothstep(-.15,.14,shaft.w);
    float3 skyTint = lerp(float3(.024,.04,.08),float3(.56,.66,.75),day);
    skyTint = lerp(skyTint,float3(.50,.53,.56),weather.z*day);
    float3 reflection = lerp(SceneColour(skyTint*.6),hit.rgb,hit.a);
    float glint = pow(saturate(dot(direction,directionToSun.xyz)),96)*day*(1-worldX.w);
    float amount = wet*fresnel;
    float attenuation = wet*(.18+.14*film);
    return float4(amount*(reflection+SceneColour(float3(.86,.72,.48))*glint*(driver.w ? 3 : 1)),attenuation+amount*(1-attenuation));
}

// Quarter-resolution extraction from the ungraded world, with cockpit and
// far-depth sky rejected before the blur. Retain brake light and lamp colours.
float4 Lamps(float4 pos : SV_Position) : SV_Target {
    int2 base = 4*int2(pos.xy);
    float3 sum = 0;
    [unroll] for(int y=0; y<4; ++y)
        [unroll] for(int x=0; x<4; ++x) {
            int2 p = base+int2(x,y);
            float raw = Raw(p);
            float3 c = SceneRGB(p);
            float peak = max(c.r,max(c.g,c.b));
            if(driver.w) peak = sqrt(max(0,peak));
            float z = clipZW.y/min(raw-clipZW.x,-1.e-7);
            sum += c*smoothstep(.62,.98,peak)*smoothstep(2,5,z)*(raw<1);
        }
    return float4(sum/16,1);
}
float3 LampGlow(int2 p) {
    float2 centrePixel = (p+.5)*.25-.5;
    int2 base = int2(floor(centrePixel));
    float3 glow = 0;
    [unroll] for(int y=-1; y<=2; ++y)
        [unroll] for(int x=-1; x<=2; ++x) {
            int2 q = base+int2(x,y);
            float2 d = q-centrePixel;
            float2 w = max(0,2-abs(d));
            glow += lamps.Load(int3(q,0)).rgb*(w.x*w.y);
        }
    return glow/16;
}

// Two overlapping low beams with a soft upper cut-off. The base view stays
// fixed to the driving camera as the headset rotates or translates.
float Beams(float3 offset) {
    float3 right = cross(float3(0,1,0),forward.xyz);
    right *= rsqrt(max(1.e-6,dot(right,right)));
    float3 vertical = cross(forward.xyz,right);
    float z = dot(offset,forward.xyz)-1.6;
    float x = dot(offset,right);
    float h = dot(offset,vertical)+.24;
    float reach = smoothstep(1,5,z)*(1-smoothstep(55,115,z));
    float2 axis = (float2(x-.72,x+.72)/max(2,z)+float2(.036,-.036));
    float2 lobes = exp2(-axis*axis*25);
    float slope = h/max(2,z);
    float cutoff = 1-smoothstep(.015,.085,slope);
    return reach*cutoff*(lobes.x+lobes.y)*.5*exp2(-32*(slope+.055)*(slope+.055))/(1+.00065*z*z);
}
float4 DrivingLight(int2 p, float3 position, float3 ray, float distance) {
    float4 layer = 0;
    if(any(driving.xy>0)) layer = SurfaceLight(p,position,ray,distance);
    if(distance > 2 && any(driving.zw>0)) {
        float3 base = SceneRGB(p);
        float3 gain = 0;
        if(driving.z>0) {
            float3 offset = camera.xyz-driver.xyz+float3(dot(position,worldX.xyz),dot(position,up.xyz),dot(position,worldZ.xyz));
            gain += driving.z*Beams(offset)*float3(1,.95,.81)*(.14+1.1*base);
        }
        if(driving.w>0)
            gain += driving.w*smoothstep(2,5,distance)*(.66*LampGlow(p)+.19*base*float3(.74,.86,1));
        layer.rgb += driver.w ? gain : (1-saturate(base*(1-layer.a)+layer.rgb))*(1-exp2(-1.75*gain));
    }
    return layer;
}
