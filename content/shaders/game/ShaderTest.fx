// Shader test: proves the shader pipeline works (compiled by the build on Windows, loaded by the
// game). Makes the picture ripple sideways and glow a soft cyan, pulsing with time.
// Used by the Animation Lab's "Shader test" switch. Safe to delete once real effects exist.

#if OPENGL
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

sampler2D TextureSampler : register(s0);
float Time;

float4 MainPS(float4 position : SV_POSITION, float4 color : COLOR0, float2 uv : TEXCOORD0) : COLOR0
{
    float2 p = uv;
    p.x += sin(uv.y * 40.0 + Time * 4.0) * 0.006;
    float4 c = tex2D(TextureSampler, p) * color;
    float pulse = 0.5 + 0.5 * sin(Time * 3.0);
    c.rgb = lerp(c.rgb, float3(0.55, 0.95, 1.0) * c.a, 0.35 * pulse);   // premultiplied: tint scaled by alpha
    return c;
}

technique ShaderTest
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
}
