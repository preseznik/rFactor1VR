/* SPDX-License-Identifier: GPL-3.0-or-later
   Classic filter atmosphere. The caller provides one viewport and its own projection/depth. */
#define RF_AIR_GLSL \
    "vec2 rf_shafts(PostP P, int k, vec2 c, vec2 sun, float reach, float falloff) {\n" \
    " vec4 r=P.vr[k]; vec2 uv=(c-r.xy)/r.zw, delta=sun-uv;\n" \
    " float dist=length(delta*vec2(r.z/r.w,1));\n" \
    " if(dist>=reach || any(lessThan(sun,vec2(0))) || any(greaterThanEqual(sun,vec2(1)))) return vec2(0);\n" \
    " ivec2 lo=ivec2(r.xy), hi=lo+ivec2(r.zw)-1, centre=ivec2(r.xy+sun*r.zw);\n" \
    " float visible=0.;\n" \
    " for(int y=-1;y<=1;y++) for(int x=-1;x<=1;x++)\n" \
    "  visible+=step(1.,texelFetch(PP_TEX(P.w.x),clamp(centre+ivec2(x,y)*3,lo,hi),0).r)/9.;\n" \
    " if(visible<=0.) return vec2(0);\n" \
    " float openness=0.;\n" \
    " if(P.rfrays.x>0.) for(int i=0;i<20;i++){float t=(float(i)+.5)/20.;\n" \
    "  ivec2 q=clamp(ivec2(r.xy+(uv+t*delta)*r.zw),lo,hi);\n" \
    "  openness+=step(1.,texelFetch(PP_TEX(P.w.x),q,0).r)*(1.5-t); }\n" \
    " return visible*pow(1.-dist/reach,1.+4.*falloff)*vec2(.05*openness,exp2(-18.*dist));\n" \
    "}\n" \
    "vec4 rf_air(PostP P,int k,vec2 c,float d,vec3 world,float distance) {\n" \
    " bool sky=d>=1.; float farWeight=sky?0.:1.-exp2(-max(0.,distance-12.)*.004);\n" \
    " float horizon=exp2(-abs(world.y)*13.), ground=exp2(-max(0.,world.y*distance+1.)*.09);\n" \
    " float opacity=1.-exp2(-farWeight*dot(P.rfair.xyw,vec3(1.,horizon,ground)));\n" \
    " float facing=clamp(dot(world,P.sun.xyz),0.,1.);\n" \
    " float sunset=1.-smoothstep(.02,.45,abs(P.sun.y));\n" \
    " vec3 tint=mix(vec3(.64,.76,.88),vec3(1.,.64,.37),sunset*(.4+.6*facing));\n" \
    " tint=mix(vec3(.09,.13,.21),tint,smoothstep(-.15,.14,P.sun.y));\n" \
    " vec4 scatter=vec4(pp_lin(tint)*opacity,1.-opacity);\n" \
    " if(P.sun.y>0. && (sky || distance>2.) && (P.rfrays.x+P.rfrays.y)>0.) {\n" \
    "  vec3 e=P.ew[3*k].xyz*P.sun.x+P.ew[3*k+1].xyz*P.sun.y+P.ew[3*k+2].xyz*P.sun.z;\n" \
    "  if(e.z<-.001) { vec4 proj=P.vp[k]; vec2 ndc=proj.xy*e.xy/(-e.z)-proj.zw;\n" \
    "   vec2 light=rf_shafts(P,k,c,.5+ndc*vec2(.5,-.5),.06+.95*P.rfrays.z,P.rfrays.w);\n" \
    "   float strength=dot(light,P.rfrays.xy*vec2(.38,.68))*P.sunc.w*(sky?1.:smoothstep(2.,28.,distance));\n" \
    "   vec3 warm=pp_lin(clamp(vec3(1)+vec3(.23,-.19,-.5)*P.rfmisc.x,0.,1.));\n" \
    "   scatter=mix(scatter,vec4(warm,0),clamp(strength,0.,1.)); } }\n" \
    " return scatter;\n" \
    "}\n"
