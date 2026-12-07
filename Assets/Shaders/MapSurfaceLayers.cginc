#ifndef HEGOMONYA_MAP_SURFACE_LAYERS_INCLUDED
#define HEGOMONYA_MAP_SURFACE_LAYERS_INCLUDED

// The original map and both hex views share the same layer compositing.
float3 mapPoliticalInteriorColor(float3 color, float edge, float darkening, float glow)
{
    return saturate(color * (1.0 - saturate(darkening) + edge * (saturate(darkening) + glow)));
}

float3 mapMountainReliefColor(float3 color, float4 relief, float strength)
{
    float luma = dot(relief.rgb, float3(0.2126, 0.7152, 0.0722));
    float weight = saturate(relief.a * sqrt(saturate(strength)) * 2.0);
    return saturate(color * (1.0 + (luma - 0.5) * weight));
}
#endif
