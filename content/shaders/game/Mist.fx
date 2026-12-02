// Mist: moving smoke inside a precomputed shape. Drawn with the shape texture (white, its alpha
// the mist's still thickness: reach, trail, edge only, density) as the sprite; two layers of the
// cloud texture (NoiseTexture, wrapping) drift through it. Thick in the middle, wisps at the edge.
//
// Mirrors MistMotion.cs (NoiseAt + Combine) exactly: change both together.

#if OPENGL
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

sampler2D ShapeSampler : register(s0);

texture NoiseTexture;
sampler2D NoiseSampler = sampler_state
{
    Texture = <NoiseTexture>;
    AddressU = Wrap;
    AddressV = Wrap;
    MinFilter = Linear;
    MagFilter = Linear;
    MipFilter = Point;
};

float2 ShapeSize;   // the shape texture's size in pixels
float2 Offset1;     // where each cloud layer has drifted to (texture units)
float2 Offset2;
float Scale1;       // texture units per shape pixel
float Scale2;
float2 Dir;         // trail direction (cos, sin)
float Stretch;      // trail: squash along the direction (wisps)
float Trail;        // 1 = trail, 0 = billow
float NoiseLow;     // the cloud texture's own brightness range, stretched to 0..1
float NoiseInvRange;

float Brightness(float2 q)
{
    float4 c = tex2D(NoiseSampler, q);
    return saturate((dot(c.rgb, float3(0.299, 0.587, 0.114)) - NoiseLow) * NoiseInvRange);
}

float4 MainPS(float4 position : SV_POSITION, float4 color : COLOR0, float2 uv : TEXCOORD0) : COLOR0
{
    float shape = tex2D(ShapeSampler, uv).a;
    float2 p = uv * ShapeSize;
    float2 along = float2(dot(p, Dir) * Stretch, -p.x * Dir.y + p.y * Dir.x);
    float2 r = lerp(p, along, Trail);
    float n1 = Brightness(r * Scale1 + Offset1);
    float n2 = Brightness(r * Scale2 + Offset2);
    float n = saturate((n1 + n2 - 1.0) * 1.2 + 0.5);
    float m = saturate(shape * 1.3 - 0.3 + (n - 0.5) * 1.1);
    m = m * m * (3.0 - 2.0 * m);   // soft edges to the puffs
    m *= step(0.001, shape);
    return color * m;
}

technique Mist
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
}
