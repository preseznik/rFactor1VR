// Shared by the per-eye depth composite and the cached reflection hemisphere.
// The cloud plane is fixed in track coordinates. Clamp the horizon projection
// to keep the same finite footprint as the original weather layer.
float Hash(float2 p) {
    float3 q = frac(p.xyx * float3(.1031,.1030,.0973));
    q += dot(q,q.yzx+33.33);
    return frac((q.x+q.y)*q.z);
}
float Noise(float2 p) {
    float2 i = floor(p), f = frac(p);
    f = f*f*(3-2*f);
    return lerp(lerp(Hash(i),Hash(i+float2(1,0)),f.x),
                lerp(Hash(i+float2(0,1)),Hash(i+1),f.x),f.y);
}

float2 CloudUV(float3 position, float3 direction, float2 wind) {
    float2 slope = direction.xz / max(.16,direction.y+.12);
    return wind + position.xz/640 + slope*max(.2,1-position.y/640);
}

float CloudMass(float2 p, float cover) {
    float field = .18*sin(2.7*p.x+1.6*p.y)+.13*cos(4.1*p.y-1.2*p.x);
    float detail = .52*Noise(5*p)+.28*Noise(12*p)+.14*Noise(27*p)+.06*Noise(57*p);
    return cover+field+(detail-.5)*.88;
}

struct SkyLight {
    float3 zenith, rim, light, glow;
    float day, dusk, horizon;
};
SkyLight SkyLighting(float elevation, float mu, float sunHeight, float veil) {
    SkyLight s;
    s.day = smoothstep(-.17,.12,sunHeight);
    s.dusk = (1-smoothstep(.01,.4,abs(sunHeight))) * s.day;
    s.horizon = exp2(-max(elevation,0)*6);
    float3 night = float3(.038,.063,.13);
    s.zenith = lerp(night,float3(.15,.4,.72),s.day);
    s.rim = lerp(night*1.6,float3(.84,.9,.94),s.day);
    s.rim = lerp(s.rim,float3(1,.49,.2),s.dusk*(.5+.5*mu));
    s.light = lerp(float3(1,.96,.85),float3(1,.42,.14),s.dusk);
    float mie = .4224 * pow(max(.0576,1.5776-1.52*mu),-1.5);
    s.glow = s.light*s.day*(1-veil)*min(.8,.033*mie);
    return s;
}

float4 SkyColour(SkyLight s, float3 ray, float3 origin, float4 sunDir, float4 climate, bool hdr) {
    float2 p = CloudUV(origin,ray,climate.xy);
    float mass = CloudMass(p,climate.z);
    float cloud = smoothstep(.32,.63,mass)*smoothstep(0,.24,climate.z);
    float3 deck = lerp(float3(.97,.97,.96),float3(.40,.46,.55),saturate(mass-.28));
    deck *= lerp(float3(.07,.1,.16),lerp(1,s.light,s.dusk*.78),s.day);
    float3 tint = lerp(s.zenith,s.rim,s.horizon);
    float opacity = .54+.37*cloud;
    float3 glow = s.glow*(1-.6*cloud)*climate.w;
    if(sunDir.w) {
        // High streaks drift more slowly than the low deck. Estimate how much
        // of the latter is lit by looking a short distance towards the sun.
        float2 q = CloudUV(origin*.32,ray,climate.xy*.43);
        float2 streak = float2(q.x*2+q.y,q.y*9-q.x*3);
        float high = smoothstep(.47,.81,.7*Noise(streak)+.3*Noise(streak*3.2));
        float mu = saturate(dot(ray,sunDir.xyz));
        float3 white = lerp(float3(.08,.11,.17),s.light,s.day);
        tint = lerp(tint,white,high*.46*smoothstep(0,.35,climate.z));
        float edge = saturate(.45 + 3*(mass-CloudMass(p+.042*sunDir.xz,climate.z)));
        deck *= .70+.36*edge;
        deck += white*(.17+.38*mu*mu)*edge*(1-cloud);
        float disc = smoothstep(.99994,.99999,mu);
        glow += white*s.day*(1-cloud)*((hdr ? 2.4 : 1)*disc+.32*exp2(-150*(1-mu)));
        opacity = .86+.12*cloud;
    }
    float3 rgb = lerp(tint,deck,cloud)+glow;
    return float4(hdr ? rgb*rgb : saturate(rgb),opacity*smoothstep(-.06,.09,ray.y));
}
