#ifndef HEGOMONYA_POLITICAL_MAP_THEME
#define HEGOMONYA_POLITICAL_MAP_THEME
#include "MapSurfaceLayers.cginc"

float _PoliticalInteriorDarkening, _PoliticalEdgeGlow, _PoliticalGlowWidth;
sampler2D _CountryGlowTex;
float _CountryGlowCached;

// Filter controller equality, never the controller ID itself: interpolating IDs
// would create false countries. PaintTex remains point filtered for gameplay.
float politicalForeignCoverage(float2 uv, float controller)
{
    #if defined(SHADER_API_MOBILE)
    uv.x = _HorizontalWrap > 0.5 ? frac(uv.x) : saturate(uv.x);
    uv.y = saturate(uv.y);
    float owner = tex2Dlod(_PaintTex, float4(uv, 0, 0)).a;
    return step(0.003, abs(owner - controller));
    #else
    float2 p = uv * _IdMap_TexelSize.zw - 0.5;
    // A radius-scaled reconstruction footprint softens individual disk taps
    // without blurring the ID map, relief textures or actual border strokes.
    float footprint = max(1.0, _PoliticalGlowWidth * 0.25);
    float2 origin = floor(p / footprint) * footprint, t = (p - origin) / footprint;
    float coverage = 0;
    [unroll] for (int y = 0; y < 2; y++)
    [unroll] for (int x = 0; x < 2; x++)
    {
        float2 tap = (origin + float2(x, y) * footprint + 0.5) * _IdMap_TexelSize.xy;
        tap.x = _HorizontalWrap > 0.5 ? frac(tap.x) : saturate(tap.x);
        tap.y = saturate(tap.y);
        float owner = tex2Dlod(_PaintTex, float4(tap, 0, 0)).a;
        float2 weight = lerp(1.0 - t, t, float2(x, y));
        coverage += step(0.003, abs(owner - controller)) * weight.x * weight.y;
    }
    return coverage;
    #endif
}

float3 politicalMapTheme(float3 color, float2 uv, float controller)
{
    float edge = 0;
    [branch] if (_PoliticalEdgeGlow > 0.0 && _PoliticalGlowWidth > 0.0)
    {
        [branch] if (_CountryGlowCached > 0.5)
            edge = tex2Dlod(_CountryGlowTex, float4(uv, 0, 0)).r;
        else
        {
        // A weighted disk in source-map texels keeps the halo attached to the
        // geography while zooming. Opposite pairs avoid directional lighting;
        // staggered radii avoid visible concentric bands.
        float2 radius = _IdMap_TexelSize.xy * _PoliticalGlowWidth;
        #if defined(SHADER_API_MOBILE)
        [unroll] for (int pair = 0; pair < 4; pair++)
        {
            float radiusSquared = (pair + 0.5) / 4.0;
            float angle = pair * 2.39996323;
            float2 offset = float2(cos(angle), sin(angle)) * radius * sqrt(radiusSquared);
            float weight = (1.0 - radiusSquared) * 0.25;
            edge += (politicalForeignCoverage(uv + offset, controller) +
                politicalForeignCoverage(uv - offset, controller)) * weight;
        }
        #else
        [unroll] for (int pair = 0; pair < 8; pair++)
        {
            float radiusSquared = (pair + 0.5) / 8.0;
            float angle = pair * 2.39996323;
            float2 offset = float2(cos(angle), sin(angle)) * radius * sqrt(radiusSquared);
            float weight = (1.0 - radiusSquared) * 0.125;
            edge += (politicalForeignCoverage(uv + offset, controller) +
                politicalForeignCoverage(uv - offset, controller)) * weight;
        }
        #endif
        // Ease gently into the dark interior instead of compressing the
        // transition into the middle of the halo with an S-shaped threshold.
        edge = saturate(edge * 2.0);
        edge = edge * (2.0 - edge);
        }
    }
    // A country-colored rim, rather than a white outline; black strokes and
    // selection highlights are applied afterwards by the existing map pass.
    return mapPoliticalInteriorColor(color, edge, _PoliticalInteriorDarkening, _PoliticalEdgeGlow);
}
#endif
