// Shared by the per-eye depth composite and the cached reflection hemisphere.
// deckShape = altitude, optical density, middle and high cover.
// cloudDetail = quality, atlas resident, cloud shape, moonlit preset.
#ifdef SKY_REFLECTION
float4 deckShape : register(c4);
float4 cloudDetail : register(c5);
sampler2D cloudAtlas : register(s2);
float4 CloudTile(float2 p, float mip) { return tex2Dlod(cloudAtlas,float4(p,0,mip+1.5)); }
#else
Texture2D<float4> cloudAtlas : register(t7);
SamplerState cloudWrap : register(s1);
float4 CloudTile(float2 p, float mip) { return cloudAtlas.SampleLevel(cloudWrap,p,mip); }
#endif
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
    // Ray to a shallow dome, radius 21 deck heights, centre 20 below us.
    // Unlike a clipped plane, the footprint keeps changing down to the horizon.
    float y = max(0,direction.y);
    float travel = 41 / (sqrt(400*y*y+41) + 20*y);
    return wind + position.xz/640 + direction.xz*travel*max(.16,deckShape.x-position.y/1200);
}

float CloudMass(float2 p, float cover) {
    float field = .18*sin(2.7*p.x+1.6*p.y)+.13*cos(4.1*p.y-1.2*p.x);
    float detail;
    if(cloudDetail.y) {
        float4 shape = CloudTile(p*.14,0);
        detail = shape.r;
        if(cloudDetail.x >= 1) detail += .35*(CloudTile(p.yx*.37,1).g-.56);
        if(cloudDetail.x >= 2) detail += .17*(CloudTile(p*.68,1.5).g-.56);
        detail = lerp(detail,shape.b,.48*cloudDetail.z);
    } else detail = .52*Noise(5*p)+.28*Noise(12*p)+.14*Noise(27*p)+.06*Noise(57*p);
    return cover+field+(detail-.5)*.98;
}
float CloudCover(float mass,float cover) {
    float depth = smoothstep(.22,.74,mass)*smoothstep(0,.24,cover);
    return saturate(depth*deckShape.y);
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
    float visibility = smoothstep(0,.10,ray.y);
    float cloud = CloudCover(mass,climate.z)*visibility;
    float3 deck = lerp(float3(.97,.97,.96),float3(.40,.46,.55),saturate(mass-.28));
    deck *= 1-.34*saturate(deckShape.y-1);
    deck *= lerp(float3(.07,.1,.16),lerp(1,s.light,s.dusk*.78),s.day);
    float3 tint = lerp(s.zenith,s.rim,s.horizon);
    float opacity = .54+.37*cloud;
    float3 glow = s.glow*(1-.6*cloud)*climate.w;
    if(sunDir.w) {
        // High streaks drift more slowly than the low deck. Estimate how much
        // of the latter is lit by looking a short distance towards the sun.
        float2 q = CloudUV(origin*.32,ray,climate.xy*.43);
        // The cirrus mask already contains long filaments. Stretching them
        // a second time produces parallel bands converging at the horizon.
        float2 streak = float2(q.x+.34*q.y,q.y-.34*q.x);
        float mip = 2.5*(1-smoothstep(.03,.34,ray.y));
        float4 veil = CloudTile(streak*float2(.165,.068),mip);
        float wisps = cloudDetail.y ? lerp(veil.a,veil.r,.32) : .7*Noise(streak*3)+.3*Noise(streak*9);
        float high = smoothstep(.27,.75,wisps+.32*(deckShape.w-.5));
        float mu = saturate(dot(ray,sunDir.xyz));
        float3 white = lerp(float3(.08,.11,.17),s.light,s.day);
        tint = lerp(tint,white,high*saturate(deckShape.w*deckShape.y)*visibility);
        float2 mid = CloudUV(origin*.55,ray,climate.xy*.68);
        float midNoise = cloudDetail.y ? CloudTile(mid*.20,mip).b : Noise(mid*3);
        float sheet = smoothstep(.18,.70,midNoise + deckShape.z*.50-.26);
        float midAlpha = sheet*saturate(deckShape.z*deckShape.y)*visibility;
        tint = lerp(tint,white*.78,midAlpha);
        glow *= 1-.72*midAlpha;
        // A short optical path towards the sun gives thin rims a warmer backlight.
        float rim = saturate((mass-CloudMass(p+.10*sunDir.xz,climate.z))*3);
        float backlight = pow(mu,6)*s.dusk*rim;
        deck += float3(1,.38,.085)*backlight*1.65;
        tint += float3(.46,.13,.025)*s.dusk*pow(mu,4)*midAlpha;
        float edge = saturate(.45 + 3*(mass-CloudMass(p+.042*sunDir.xz,climate.z)));
        deck *= .70+.36*edge;
        deck += white*(.17+.38*mu*mu)*edge*(1-cloud);
        float disc = smoothstep(.99994,.99999,mu);
        glow += white*s.day*(1-cloud)*((hdr ? 2.4 : 1)*disc+.32*exp2(-150*(1-mu)));
        opacity = .86+.12*cloud;
    }
    if(cloudDetail.w && s.day < 1) {
        float moon = saturate(-dot(ray,sunDir.xyz));
        float3 silver = float3(.55,.72,1)*(1-s.day);
        glow += silver*(1-.89*cloud)*(.75*smoothstep(.99993,.99998,moon)+.26*exp2(-65*(1-moon)));
        deck += silver*(.056+.16*pow(moon,8));
    }
    float3 rgb = lerp(tint,deck,cloud)+glow;
    return float4(hdr ? rgb*rgb : saturate(rgb),opacity*smoothstep(-.06,.09,ray.y));
}
