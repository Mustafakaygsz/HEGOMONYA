#ifndef HEX_WORLD_COMMON_INCLUDED
#define HEX_WORLD_COMMON_INCLUDED

sampler2D _OwnerTex;
sampler2D _RegionTex;
sampler2D _PaletteTex;
sampler2D _TurkeyOwnerTex, _TurkeyRegionTex;
float4 _TurkeyGrid, _TurkeyRect;
sampler2D _WaterTex, _ReliefTex;
float4 _WaterTex_TexelSize, _MapLayerUv;
float _WaterStrength, _ReliefStrength;
float _PoliticalInteriorDarkening, _PoliticalEdgeGlow, _PoliticalGlowWidth;
#include "../../Shaders/MapWaterSurface.cginc"
#include "../../Shaders/MapSurfaceLayers.cginc"
#if defined(HEX_POPULATION)
#define MAP_VIEW_MODE 1
#elif defined(HEX_ECONOMY)
#define MAP_VIEW_MODE 2
#elif defined(HEX_MILITARY)
#define MAP_VIEW_MODE 3
#elif defined(HEX_BUILDINGS)
#define MAP_VIEW_MODE 4
#elif defined(HEX_DIPLOMATIC)
#define MAP_VIEW_MODE 5
#elif defined(HEX_PEACE)
#define MAP_VIEW_MODE 6
#else
#define MAP_VIEW_MODE 0
#endif
#include "../../Shaders/MapModePalette.cginc"
sampler2D _GameRegionColors, _OccupationData, _ArmyNeighborData;
float _GameplayActive, _GameplayMapMode, _ArmyNeighborEnabled, _ArmyNeighborGlowRatio;

float4 _GridParams; // x=cols, y=rows, z=latBottom, w=latTop

struct HexEvalResult
{
    float ownerIdx;
    float nOwnerIdx;
    float terrain;
    float isLand;
    float nIsLand;
    float regId;
    float nRegId;
    float tierByte;
    float minEdgeDist;
    float2 localPos;
    float detailActive;
};

float DecodeRegionId(float2 rg)
{
    return floor(rg.x * 255.0 + 0.5) + floor(rg.y * 255.0 + 0.5) * 256.0;
}

float HexHash21(float2 p)
{
    p = frac(p * float2(0.1031, 0.1030));
    p += dot(p, p.yx + 33.33);
    return frac((p.x + p.y) * p.x);
}

float HexNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = HexHash21(i);
    float b = HexHash21(i + float2(1.0, 0.0));
    float c = HexHash21(i + float2(0.0, 1.0));
    float d = HexHash21(i + float2(1.0, 1.0));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

HexEvalResult EvaluateHexGrid(float u, float v, float2 grid, bool detail)
{
    float cols = grid.x;
    float rows = grid.y;
    const float sqrt3 = 1.7320508;
    float worldW = cols * sqrt3;
    float wx = frac(u) * worldW;
    float wy = clamp(v, 0.0, 0.9999) * (rows * 1.5);

    // Pointy-top axial cube rounding
    float qf = (sqrt3 / 3.0) * wx - (1.0 / 3.0) * wy;
    float rf = (2.0 / 3.0) * wy;
    float sf = -qf - rf;
    float rq = round(qf), rr = round(rf), rs = round(sf);
    float dq = abs(rq - qf), dr = abs(rr - rf), ds = abs(rs - sf);
    if (dq > dr && dq > ds) rq = -rr - rs;
    else if (dr > ds) rr = -rq - rs;

    float rowI = clamp(rr, 0.0, rows - 1.0);
    float colI = fmod(fmod(rq + floor(rowI * 0.5), cols) + cols, cols);
    float isOdd = fmod(rowI, 2.0);

    float lx = wx - (colI + 0.5 * isOdd) * sqrt3;
    if (lx > worldW * 0.5) lx -= worldW;
    if (lx < -worldW * 0.5) lx += worldW;
    float ly = wy - rowI * 1.5;

    // Nearest of 6 pointy-top edges [E, NE, NW, W, SW, SE]
    float halfW = sqrt3 * 0.5;
    float d0 = halfW - lx;
    float d1 = halfW - (lx * 0.5 + ly * 0.866025);
    float d2 = halfW - (-lx * 0.5 + ly * 0.866025);
    float d3 = halfW + lx;
    float d4 = halfW - (-lx * 0.5 - ly * 0.866025);
    float d5 = halfW - (lx * 0.5 - ly * 0.866025);

    float minD = d0; int e = 0;
    if (d1 < minD) { minD = d1; e = 1; }
    if (d2 < minD) { minD = d2; e = 2; }
    if (d3 < minD) { minD = d3; e = 3; }
    if (d4 < minD) { minD = d4; e = 4; }
    if (d5 < minD) { minD = d5; e = 5; }

    float ndc = (e == 0) ? 1.0 : (e == 3) ? -1.0 : (e == 1 || e == 5) ? isOdd : (isOdd - 1.0);
    float ndr = (e == 1 || e == 2) ? 1.0 : (e == 4 || e == 5) ? -1.0 : 0.0;
    float nRow = clamp(rowI + ndr, 0.0, rows - 1.0);
    float nCol = fmod(colI + ndc + cols, cols);

    float2 uv0 = float2((colI + 0.5) / cols, (rowI + 0.5) / rows);
    float2 uv1 = float2((nCol + 0.5) / cols, (nRow + 0.5) / rows);
    fixed4 o0, o1, r0, r1;
    if (detail)
    {
        uv0 = (float2(colI, rowI) + 0.5 - _TurkeyRect.xy) / _TurkeyRect.zw;
        uv1 = (float2(nCol, nRow) + 0.5 - _TurkeyRect.xy) / _TurkeyRect.zw;
        o0 = tex2Dlod(_TurkeyOwnerTex, float4(uv0, 0, 0));
        o1 = tex2Dlod(_TurkeyOwnerTex, float4(uv1, 0, 0));
        r0 = tex2Dlod(_TurkeyRegionTex, float4(uv0, 0, 0));
        r1 = tex2Dlod(_TurkeyRegionTex, float4(uv1, 0, 0));
    }
    else
    {
        o0 = tex2Dlod(_OwnerTex, float4(uv0, 0, 0));
        o1 = tex2Dlod(_OwnerTex, float4(uv1, 0, 0));
        r0 = tex2Dlod(_RegionTex, float4(uv0, 0, 0));
        r1 = tex2Dlod(_RegionTex, float4(uv1, 0, 0));
    }

    HexEvalResult res;
    res.ownerIdx = floor(o0.r * 255.0 + 0.5);
    res.nOwnerIdx = floor(o1.r * 255.0 + 0.5);
    res.terrain = floor(o0.g * 255.0 + 0.5);
    res.isLand = step(0.5, o0.b);
    res.nIsLand = step(0.5, o1.b);
    res.regId = DecodeRegionId(r0.rg);
    res.nRegId = DecodeRegionId(r1.rg);
    res.tierByte = floor(r0.b * 255.0 + 0.5);
    res.minEdgeDist = minD;
    res.localPos = float2(lx, ly);
    res.detailActive = detail ? o0.a : 0.0;
    return res;
}

HexEvalResult EvaluatePointyHex(float u, float v)
{
    // Only Turkey and cells affected by its corrected coast use the finer grid.
    float2 cell = float2(frac(u), v) * _TurkeyGrid.xy;
    if (_TurkeyGrid.x > 0.0 && all(cell > _TurkeyRect.xy + 2.0) && all(cell < _TurkeyRect.xy + _TurkeyRect.zw - 2.0))
    {
        HexEvalResult fine = EvaluateHexGrid(u, v, _TurkeyGrid.xy, true);
        if (fine.detailActive > 0.5) return fine;
    }
    return EvaluateHexGrid(u, v, _GridParams.xy, false);
}

float2 HexGameplaySlot(float region)
{
    float slot = region + 1.0;
    return (float2(fmod(slot, 256.0), floor(slot / 256.0)) + 0.5) / 256.0;
}

float3 HexProvinceColor(HexEvalResult hex)
{
    if (_GameplayActive > 0.5)
        return tex2Dlod(_GameRegionColors, float4(HexGameplaySlot(hex.regId), 0, 0)).rgb;
    return tex2Dlod(_PaletteTex, float4((hex.ownerIdx + 0.5) / 256.0, 0.5, 0, 0)).rgb;
}

float3 HexGameplayHighlight(HexEvalResult hex, float3 color)
{
    if (_GameplayActive < 0.5) return color;
    if (_ArmyNeighborEnabled > 0.5)
    {
        float strength = tex2Dlod(_ArmyNeighborData, float4(HexGameplaySlot(hex.regId), 0, 0)).r;
        color = lerp(color, 1.0, strength * 0.25 * _ArmyNeighborGlowRatio);
    }
    return color;
}

// Project the original game's registered atlas into the common globe/flat coordinates.
float2 HexAtlasUv(float2 worldUv)
{
    return worldUv * _MapLayerUv.xy + _MapLayerUv.zw;
}

fixed3 SampleLandBaseColor(HexEvalResult hex, float2 worldUv, float2 uvDx, float2 uvDy)
{
    float3 color = HexProvinceColor(hex);
    float foreign = (hex.nIsLand < 0.5 || abs(hex.ownerIdx - hex.nOwnerIdx) > 0.5) ? 1.0 : 0.0;
    // Keep the inherited halo inside the edge strip; a full-hex halo creates triangular wedges.
    float glowWidth = clamp(_PoliticalGlowWidth / 6510.0 * _GridParams.x * 1.7320508, 0.001, 0.20);
    float edge = foreign * (1.0 - smoothstep(0.0, glowWidth, hex.minEdgeDist));
    color = mapPoliticalInteriorColor(color, edge, _PoliticalInteriorDarkening, _PoliticalEdgeGlow);
    #if MAP_VIEW_MODE != 0
    if (_GameplayActive > 0.5)
    {
        float4 mode = tex2Dlod(_MapModeData, float4(HexGameplaySlot(hex.regId), 0, 0));
        if (mode.a > 0.5) color = mapModeColor(mode);
    }
    #endif
    float2 atlasUv = HexAtlasUv(worldUv);
    if (atlasUv.y >= 0.0 && atlasUv.y <= 1.0 && _ReliefStrength > 0.001)
    {
        float4 relief = tex2Dgrad(_ReliefTex, atlasUv, uvDx * _MapLayerUv.xy, uvDy * _MapLayerUv.xy);
        color = mapMountainReliefColor(color, relief, _ReliefStrength);
    }
    return color;
}

fixed3 SampleOceanBaseColor(float2 worldUv, float2 uvDx, float2 uvDy)
{
    float2 atlasUv = HexAtlasUv(worldUv);
    // Ocean2 retains the full 6528 width, unlike the cropped 6510-wide mountain layer.
    atlasUv.x = atlasUv.x * (6510.0 / 6528.0) + 9.0 / 6528.0;
    float2 scale = float2(1.0, _MapLayerUv.y);
    float3 seaColor = float3(21.0 / 255.0, 38.0 / 255.0, 66.0 / 255.0);
    #if !defined(UNITY_COLORSPACE_GAMMA)
        seaColor = GammaToLinearSpace(seaColor);
    #endif
    return mapWaterColor(float2(frac(atlasUv.x), saturate(atlasUv.y)), seaColor, uvDx * scale, uvDy * scale);
}

#endif
