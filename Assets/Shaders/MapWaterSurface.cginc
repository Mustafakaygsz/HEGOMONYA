#ifndef HEGOMONYA_MAP_WATER_SURFACE_INCLUDED
#define HEGOMONYA_MAP_WATER_SURFACE_INCLUDED
sampler2D _WaterReliefCache;
float _WaterReliefCached;

float3 mapWaterTint(float relief)
{
    // Keep the average sea hue while adding mostly neutral bathymetry contrast.
    float contrast = clamp(relief - 0.22, -0.18, 0.70);
    return float3(0.0196, 0.0435, 0.087) + contrast * float3(0.040, 0.045, 0.050);
}

float3 mapWaterColor(float2 uv, float3 seaColor, float2 uvDx, float2 uvDy)
{
    float relief = 0.22;
    [branch] if (_WaterReliefCached > 0.5)
    {
        relief = tex2Dgrad(_WaterReliefCache, uv, uvDx, uvDy).r;
    }
    else
    {
    float4 depth = tex2Dlod(_WaterTex, float4(uv, 0, 0));
    relief = dot(depth.rgb, float3(0.2126, 0.7152, 0.0722));

    // Small land-shaped gaps in the bathymetry are still sea in the province map.
    // Fill only those gaps from nearby valid ocean samples; actual land never
    // calls this function.
    if (depth.a < 0.98)
    {
        float2 delta = _WaterTex_TexelSize.xy * 96.0;
        float4 east = tex2Dlod(_WaterTex, float4(uv + float2(delta.x, 0), 0, 0));
        float4 west = tex2Dlod(_WaterTex, float4(uv - float2(delta.x, 0), 0, 0));
        float4 north = tex2Dlod(_WaterTex, float4(uv + float2(0, delta.y), 0, 0));
        float4 south = tex2Dlod(_WaterTex, float4(uv - float2(0, delta.y), 0, 0));
        float weight = east.a + west.a + north.a + south.a;
        float nearby = (east.r * east.a + west.r * west.a + north.r * north.a + south.r * south.a)
            / max(weight, 0.001);
        nearby = weight > 0.001 ? nearby : 0.22;
        relief = lerp(nearby, relief, saturate(depth.a));
    }
    }

    return saturate(seaColor + mapWaterTint(relief) * saturate(_WaterStrength));
}

#endif
