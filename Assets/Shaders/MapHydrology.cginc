#ifndef HEGOMONYA_MAP_HYDROLOGY_INCLUDED
#define HEGOMONYA_MAP_HYDROLOGY_INCLUDED
#include "MapWaterSurface.cginc"

// The source lake mask is point filtered because it also drives province picking.
// Extra samples are restricted to lake fragments, keeping the shoreline treatment
// independent from the province and map-mode colour data.
float mapLakeAt(float2 uv)
{
    float3 mask = tex2Dlod(_LakeMask, float4(uv, 0, 0)).rgb;
    return step(0.5, mask.g) * step(mask.r, 0.1) * step(mask.b, 0.1);
}

float mapLakeNoise(float2 position)
{
    float2 cell = floor(position);
    float2 blend = frac(position);
    blend = blend * blend * (3.0 - 2.0 * blend);
    float a = frac(sin(dot(cell, float2(127.1, 311.7))) * 43758.5453);
    float b = frac(sin(dot(cell + float2(1, 0), float2(127.1, 311.7))) * 43758.5453);
    float c = frac(sin(dot(cell + float2(0, 1), float2(127.1, 311.7))) * 43758.5453);
    float d = frac(sin(dot(cell + float2(1, 1), float2(127.1, 311.7))) * 43758.5453);
    return lerp(lerp(a, b, blend.x), lerp(c, d, blend.x), blend.y);
}

float3 mapLakeColor(float2 uv)
{
    float2 texel = _LakeMask_TexelSize.xy;
    float nearShore = 1.0 - 0.25 * (
        mapLakeAt(uv + float2(texel.x, 0)) +
        mapLakeAt(uv - float2(texel.x, 0)) +
        mapLakeAt(uv + float2(0, texel.y)) +
        mapLakeAt(uv - float2(0, texel.y)));
    #if defined(SHADER_API_MOBILE)
    float shore = saturate(nearShore);
    #else
    float wideShore = 1.0 - 0.25 * (
        mapLakeAt(uv + float2(texel.x * 3.0, 0)) +
        mapLakeAt(uv - float2(texel.x * 3.0, 0)) +
        mapLakeAt(uv + float2(0, texel.y * 3.0)) +
        mapLakeAt(uv - float2(0, texel.y * 3.0)));
    float shore = saturate(nearShore * 0.72 + wideShore * 0.28);
    #endif
    float detail = mapLakeNoise(uv * _LakeMask_TexelSize.zw / 12.0) - 0.5;
    float3 deep = float3(0.085, 0.200, 0.340);
    float3 shallow = float3(0.165, 0.290, 0.420);
    return saturate(lerp(deep, shallow, shore) + detail * float3(0.014, 0.018, 0.022));
}

// The river texture is a painted grayscale mask, not an ocean surface.
// Remove faint tributaries before shading the remaining channels as water.
float3 mapRiverColor(float2 uv, float3 landColor)
{
    float river = tex2Dlod(_RiverTex, float4(uv, 0, 0)).r;
    float cutoff = lerp(0.02, 0.38, saturate(_RiverSimplify));
    float channel = smoothstep(cutoff, cutoff + 0.30, river);
    float3 openSea = float3(22.0 / 255.0, 50.0 / 255.0, 95.0 / 255.0);
    #if !defined(UNITY_COLORSPACE_GAMMA)
    openSea = (openSea * (openSea * (openSea * 0.305306011 + 0.682171111) + 0.012522878));
    #endif
    float3 water = saturate(openSea + mapWaterTint(0.22) * saturate(_WaterStrength));
    return lerp(landColor, water, saturate(channel * _RiverStrength * 1.2));
}

#endif
