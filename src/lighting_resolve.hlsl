sampler2D linearLayer : register(s0);
float4 batch : register(c0);

float4 Resolve(float2 uv : TEXCOORD0) : COLOR0 {
    float4 scene = tex2D(linearLayer, uv);
    clip(scene.a - batch.x + .5);
    // Compress bright pixels together to retain their chromaticity. Preserve midtones.
    float peak = max(scene.r,max(scene.g,scene.b));
    float x = max(peak - .52,0);
    float mapped = min(peak,.52) + .48 * x / (.48 + x);
    return float4(sqrt(max(0,scene.rgb * (mapped / max(.00001,peak)))), scene.a - batch.x);
}
