/* SPDX-License-Identifier: GPL-3.0-or-later */
#define RF_FILTER_GLSL \
    "layout(buffer_reference,std430,buffer_reference_align=16) readonly buffer RfGrade { float v[110]; float curves[10]; };\n" \
    "#define RF_SAMPLER(t) sampler2D(T2D[TIX(t)],SMP[SIX(t)])\n" \
    "#define RF_BLOCK RfGrade(uvec2(pc.tex[6],pc.tex[7]))\n" \
    "vec3 rf_table(vec3 c, float period) {\n" \
    "    float n=pc.mv[3].x;\n" \
    "    vec3 u=clamp(c,0.,1.)*(n-1.);\n" \
    "    float z=min(floor(u.b),n-2.);\n" \
    "    vec2 uv=(vec2(z*n+u.r,u.g+period*n)+.5)/vec2(n*n,n*2.);\n" \
    "    return mix(textureLod(RF_SAMPLER(pc.tex[3]),uv,0.).rgb,\n" \
    "        textureLod(RF_SAMPLER(pc.tex[3]),uv+vec2(1./n,0.),0.).rgb,u.b-z);\n" \
    "}\n" \
    "vec3 rf_hable(vec3 x) { return ((x*(.15*x+.05)+.004)/(x*(.15*x+.5)+.06))-.06666667; }\n" \
    "vec3 rf_tone(vec3 c,RfGrade g,int period) {\n" \
    "    int k=period*5; float op=g.curves[k]; c=max(c,0.);\n" \
    "    if (op<.5) { vec3 h=max(c-.65,0.); return mix(c,min(c,.65)+h/(1.+h/.35),g.curves[k+4]*.01); }\n" \
    "    if (op>4.5) {\n" \
    "        c*=exp2((g.curves[k+3]*.01-.5)*1.5);\n" \
    "        c*=1.-g.curves[k+1]*.007*(1.-smoothstep(vec3(0),vec3(.45),c));\n" \
    "        float a=.95-.0055*g.curves[k+2]; vec3 h=max(c-a,0.); return min(c,a)+h/(1.+h/(1.-a));\n" \
    "    }\n" \
    "    vec3 x=c*c;\n" \
    "    if(op<1.5) { x*=2.; x=x*(1.+.25*x)/(1.+x); }\n" \
    "    else if(op<2.5) { x*=.82; x=x*(2.51*x+.03)/(x*(2.43*x+.59)+.14); }\n" \
    "    else if(op<3.5) { vec3 t=clamp(log2(1.+5.*x)/2.807355,0.,1.); x=mix(t*.75,t*t*(3.-2.*t),.52); float l=dot(x,vec3(.2126,.7152,.0722)); x=mix(x,vec3(l),.22*smoothstep(.48,1.,l)); }\n" \
    "    else x=rf_hable(3.*x)/rf_hable(vec3(4.5));\n" \
    "    return sqrt(max(x,0.));\n" \
    "}\n" \
    "vec3 rf_spatial(vec3 c,ivec2 p,uint tex) {\n" \
    "    if(pc.mv[3].w<.5) return c;\n" \
    "    RfGrade g=RF_BLOCK;\n" \
    "    ivec2 size=textureSize(RF_SAMPLER(tex),0), lo=ivec2(0), hi=size-1;\n" \
    "    bool stereo=pc.mv[3].z>.5;\n" \
    "    if(stereo) { int seam=size.x/2; if(p.x<seam) hi.x=seam-1; else lo.x=seam; }\n" \
    "    if (!stereo && (g.v[108]!=0. || g.v[107]>0.)) {\n" \
    "        vec2 ts=1./vec2(size), uv=(vec2(p)+.5)*ts, radial=uv-.5;\n" \
    "        radial*=dot(radial,radial); uv+=radial*g.v[108]*.0014;\n" \
    "        c=textureLod(RF_SAMPLER(tex),clamp(uv,.5*ts,1.-.5*ts),0.).rgb;\n" \
    "        if(g.v[107]>0.) { vec2 shift=radial*g.v[107]*.00015;\n" \
    "            c.r=textureLod(RF_SAMPLER(tex),clamp(uv+shift,.5*ts,1.-.5*ts),0.).r;\n" \
    "            c.b=textureLod(RF_SAMPLER(tex),clamp(uv-shift,.5*ts,1.-.5*ts),0.).b; }\n" \
    "        p=clamp(ivec2(uv*vec2(size)),lo,hi);\n" \
    "    }\n" \
    "    float sharp=g.v[9]*.01;\n" \
    "    if(sharp<=0.) return c; vec3 nearSum=vec3(0.);\n" \
    "    const ivec2 dirs[4]=ivec2[4](ivec2(-1,0),ivec2(1,0),ivec2(0,-1),ivec2(0,1));\n" \
    "    for(int i=0;i<4;i++) {\n" \
    "        nearSum+=texelFetch(RF_SAMPLER(tex),clamp(p+dirs[i],lo,hi),0).rgb;\n" \
    "    }\n" \
    "    return max(vec3(0.),c+(c-nearSum*.25)*sharp);\n" \
    "}\n" \
    "vec3 rf_display(vec3 c,float ev) {\n" \
    "    RfGrade g=RF_BLOCK;\n" \
    "    vec3 adapt=clamp(1.+ev*.01*vec3(g.v[40],g.v[41],g.v[42]),.5,1.5);\n" \
    "    float l=clamp(dot(c,vec3(.2126,.7152,.0722)),0.,1.);\n" \
    "    float warmth=g.v[4]*.0025*(2.*l-.7);\n" \
    "    vec3 gain=mix(vec3(1.),vec3(g.v[5],g.v[6],g.v[7])/255.,g.v[8]*.01);\n" \
    "    c*=exp2(g.v[13]/220.)*vec3(1.+warmth,1.,1.-warmth)*gain;\n" \
    "    c=mix(vec3(dot(c,vec3(.2126,.7152,.0722))),c,g.v[2]*adapt.z*.01);\n" \
    "    c=(c-.5)*g.v[1]*adapt.y*.01+.5+g.v[0]*.002;\n" \
    "    c=(c-g.v[27]*.01)*100./max(1.,g.v[28]-g.v[27]);\n" \
    "    c=mix(rf_tone(c,g,1),rf_tone(c,g,0),pc.mv[3].y);\n" \
    "    vec3 t=clamp(c,0.,1.); c=mix(c,t*t*(3.-2.*t),g.v[109]*.0045);\n" \
    "    l=dot(c,vec3(.2126,.7152,.0722)); c=mix(c,vec3(l),g.v[34]*.01*smoothstep(.62,1.,l));\n" \
    "    c=pow(clamp(c,0.,1.),vec3(100./max(1.,g.v[3]*adapt.x)));\n" \
    "    if(pc.mv[3].x>0.) c=mix(rf_table(c,1.),rf_table(c,0.),pc.mv[3].y);\n" \
    "    if(pc.mv[3].z<.5) {\n" \
    "        vec2 uv=gl_FragCoord.xy/vec2(textureSize(RF_SAMPLER(pc.tex[0]),0)); vec2 pos=uv*2.-1.;\n" \
    "        c*=1.-g.v[29]*.01*smoothstep(.18,1.8,dot(pos,pos));\n" \
    "        float noise=fract(52.9829189*fract(dot(floor(gl_FragCoord.xy)+float(pc.tex[5]),vec2(.06711056,.00583715)))); c+=(noise-.5)*g.v[106]*.0009;\n" \
    "    }\n" \
    "    return c;\n" \
    "}\n"
