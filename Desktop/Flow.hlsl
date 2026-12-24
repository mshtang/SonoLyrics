cbuffer Frame : register(b0)
{
    float3 lightColor;
    float phaseA;
    float3 darkColor;
    float phaseB;
    float3 accentColor;
    float phaseC;
};

struct Vertex
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
};

Vertex VS(uint id : SV_VertexID)
{
    // One full-screen triangle, no vertex buffer or diagonal seam.
    Vertex output;
    output.uv = float2((id << 1) & 2, id & 2);
    output.position = float4(output.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return output;
}

float4 PS(Vertex input) : SV_Target
{
    float u = input.uv.x, v = input.uv.y;
    float x = u + .19 * sin(4.5 * v + phaseB) + .09 * cos(5 * u - phaseC);
    float y = v + .17 * cos(4 * u - phaseA) + .08 * sin(5 * v + phaseC);
    float light = .5 + .5 * cos(4.2 * x + 2.3 * y - phaseA);
    float accent = .35 + .35 * sin(4.7 * y - 2.1 * x + phaseB);
    float3 color = lerp(lerp(darkColor, lightColor, light), accentColor, accent);
    color *= .83 + .12 * cos(3 * x - 4 * y + phaseC);

    // Share one stationary threshold across channels, just before UNORM rounding.
    float noise = frac(52.9829189 * frac(dot(floor(input.position.xy), float2(.06711056, .00583715))));
    return float4((color + noise - .5) / 255, 1);
}
