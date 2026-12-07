#ifndef HEGOMONYA_MAP_TILE_SAMPLING
#define HEGOMONYA_MAP_TILE_SAMPLING
sampler2D _MapTileAtlas, _MapTilePages;
float4 _MapTileGrid;
float _MapTileCacheEnabled;

bool mapCachedColor(float2 uv, out float4 color)
{
    color = 0;
    bool hit = false;
    [branch] if (_MapTileCacheEnabled > 0.5)
    {
    uv.x = _HorizontalWrap > 0.5 ? frac(uv.x) : saturate(uv.x);
    uv.y = saturate(uv.y);
    float2 position = min(uv * _MapTileGrid.xy, _MapTileGrid.xy - 0.0001);
    float2 page = floor(position);
    float4 entry = tex2Dlod(_MapTilePages, float4((page + float2(0.5, _MapTileGrid.z + 0.5)) / float2(128,126),0,0));
    [branch] if (entry.b > 0.5)
    {
    float2 slot = round(entry.rg * 255.0);
    float2 atlasUv = (slot * 512.0 + 2.0 + frac(position) * 508.0) / float2(4096,2048);
    color = tex2Dlod(_MapTileAtlas, float4(atlasUv,0,0));
    hit = true;
    }
    }
    return hit;
}
#endif
