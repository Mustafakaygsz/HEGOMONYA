using UnityEngine;

public partial class MapManager
{
    MapCountryGlowCache countryGlowCache;
    bool countryGlowDirty = true;
    RenderTexture waterReliefCache;
    Texture waterCacheSource;
    Material waterBakeMaterial;
    MapRenderTileCache renderTileCache;
    int renderTileSettingsHash;
    static readonly int[] TileTextureProperties = { Shader.PropertyToID("_IdMap"), Shader.PropertyToID("_PaintTex"), Shader.PropertyToID("_WaterTex"),
        Shader.PropertyToID("_RiverTex"), Shader.PropertyToID("_ReliefTex"), Shader.PropertyToID("_LakeMask"), Shader.PropertyToID("_ProvinceModeIndex") };
    static readonly int[] TileFloatProperties = { Shader.PropertyToID("_WaterStrength"), Shader.PropertyToID("_RiverStrength"),
        Shader.PropertyToID("_RiverSimplify"), Shader.PropertyToID("_ReliefStrength"), Shader.PropertyToID("_PoliticalInteriorDarkening"),
        Shader.PropertyToID("_PoliticalEdgeGlow"), Shader.PropertyToID("_PoliticalGlowWidth"), Shader.PropertyToID("_OccupationStripeSpacing"),
        Shader.PropertyToID("_OccupationStripeWidth"), Shader.PropertyToID("_OccupationStripeOpacity"), Shader.PropertyToID("_HorizontalWrap") };
    static readonly int CountryGlowTexId = Shader.PropertyToID("_CountryGlowTex");
    static readonly int CountryGlowCachedId = Shader.PropertyToID("_CountryGlowCached");
    static readonly int WaterCacheTexId = Shader.PropertyToID("_WaterReliefCache");
    static readonly int WaterCacheEnabledId = Shader.PropertyToID("_WaterReliefCached");

    void UpdateMapRenderingCaches()
    {
        if (UsesHexWorld) return;
        if (mat == null || idMap == null || paintPixels == null) return;
        if (CurrentMapMode == MapMode.Political && SystemInfo.SupportsTextureFormat(TextureFormat.R8))
        {
            if (countryGlowCache == null || countryGlowCache.SourceWidth != idMap.width || countryGlowCache.SourceHeight != idMap.height)
            {
                countryGlowCache?.Dispose();
                countryGlowCache = new MapCountryGlowCache(idMap.width, idMap.height);
                countryGlowDirty = true;
            }
            if (countryGlowDirty) { countryGlowCache.Invalidate(); countryGlowDirty = false; }
            bool wasReady = countryGlowCache.IsReady;
            countryGlowCache.Tick(paintPixels, mat.GetFloat("_PoliticalGlowWidth"), horizontalWrapEnabled, wasReady ? .001 : .004);
            if (!wasReady && countryGlowCache.IsReady) renderTileCache?.InvalidateAll();
        }
        PrepareWaterReliefCache();
        BindMapRenderingCaches();
        UpdateMapRenderTiles();
    }

    void UpdateMapRenderTiles()
    {
        if (cam == null || mapQuad == null || !cam.orthographic || !mat.HasProperty("_MapTileCacheEnabled")) return;
        if (renderTileCache == null) renderTileCache = new MapRenderTileCache();
        int hash = GetRenderTileSettingsHash();
        if (hash != renderTileSettingsHash) { renderTileCache.InvalidateAll(); renderTileSettingsHash = hash; }
        Transform surface = mapQuad.transform;
        Plane plane = new Plane(surface.forward, surface.position);
        Vector2 minimum = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        Vector2 maximum = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        for (int i = 0; i < 4; i++)
        {
            Ray ray = cam.ViewportPointToRay(new Vector3(i & 1, (i >> 1) & 1, 0));
            if (!plane.Raycast(ray, out float distance)) { renderTileCache.Bind(mat, false); return; }
            Vector3 local = surface.InverseTransformPoint(ray.GetPoint(distance));
            Vector2 uv = new Vector2(local.x + .5f, local.y + .5f);
            minimum = Vector2.Min(minimum, uv); maximum = Vector2.Max(maximum, uv);
        }
        Rect view = Rect.MinMaxRect(minimum.x, minimum.y, maximum.x, maximum.y);
        if (view.width < .000001f || float.IsNaN(view.width) || float.IsInfinity(view.width))
        { renderTileCache.Bind(mat, false); return; }
        renderTileCache.Tick(mat, (int)CurrentMapMode, view, cam.pixelWidth / view.width, horizontalWrapEnabled);
    }

    int GetRenderTileSettingsHash()
    {
        unchecked
        {
            int hash = mat.shader != null ? mat.shader.GetInstanceID() : 0;
            foreach (int property in TileTextureProperties)
            {
                Texture texture = mat.HasProperty(property) ? mat.GetTexture(property) : null;
                hash = hash * 31 + (texture != null ? texture.GetInstanceID() : 0);
            }
            foreach (int property in TileFloatProperties)
                hash = hash * 31 + (mat.HasProperty(property) ? mat.GetFloat(property).GetHashCode() : 0);
            return hash;
        }
    }

    void InvalidateRenderTilesForPixels(int x, int y, int width, int height)
    {
        if (renderTileCache == null || idMap == null) return;
        float padding = (mat != null && mat.HasProperty("_PoliticalGlowWidth") ? mat.GetFloat("_PoliticalGlowWidth") : 32f) +
            Mathf.Max(8f, idMap.width * 3f / (4 * MapRenderTileLayout.Interior));
        renderTileCache.Invalidate(new Rect((x - padding) / idMap.width, (y - padding) / idMap.height,
            (width + padding * 2) / idMap.width, (height + padding * 2) / idMap.height), horizontalWrapEnabled);
    }

    void InvalidateProvinceRenderTiles(ProvinceData province)
    {
        if (renderTileCache == null || idMap == null || province == null ||
            !provincePixelIndices.TryGetValue(ColorToEnc(province.mapColor), out var pixels)) return;
        int x0 = idMap.width, y0 = idMap.height, x1 = -1, y1 = -1;
        foreach (int pixel in pixels)
        {
            int x = pixel % idMap.width, y = pixel / idMap.width;
            x0 = Mathf.Min(x0, x); y0 = Mathf.Min(y0, y); x1 = Mathf.Max(x1, x); y1 = Mathf.Max(y1, y);
        }
        if (x1 >= x0 && y1 >= y0) InvalidateRenderTilesForPixels(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    void BindMapRenderingCaches()
    {
        if (mat == null) return;
        if (mat.HasProperty(CountryGlowCachedId))
        {
            bool ready = countryGlowCache != null && countryGlowCache.IsReady && !countryGlowDirty;
            mat.SetFloat(CountryGlowCachedId, ready ? 1f : 0f);
            if (ready) mat.SetTexture(CountryGlowTexId, countryGlowCache.Texture);
        }
        if (mat.HasProperty(WaterCacheEnabledId))
        {
            mat.SetFloat(WaterCacheEnabledId, waterReliefCache != null ? 1f : 0f);
            if (waterReliefCache != null) mat.SetTexture(WaterCacheTexId, waterReliefCache);
        }
    }

    void PrepareWaterReliefCache()
    {
        Texture source = mat.HasProperty("_WaterTex") ? mat.GetTexture("_WaterTex") : null;
        if (source == null || (source == waterCacheSource && (waterReliefCache == null || waterReliefCache.IsCreated()))) return;
        waterCacheSource = source;
        if (waterReliefCache != null) { waterReliefCache.Release(); Destroy(waterReliefCache); waterReliefCache = null; }
        Shader shader = Resources.Load<Shader>("MapWaterReliefBake");
        if (shader == null || !shader.isSupported) return;
        var format = RenderTextureFormat.RHalf;
        if (!SystemInfo.SupportsRenderTextureFormat(format)) format = RenderTextureFormat.ARGBHalf;
        if (!SystemInfo.SupportsRenderTextureFormat(format)) return;
        if (waterBakeMaterial == null) waterBakeMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        waterReliefCache = new RenderTexture(source.width, source.height, 0, format, RenderTextureReadWrite.Linear)
        {
            name = "Static ocean relief cache", useMipMap = true, autoGenerateMips = false,
            filterMode = FilterMode.Trilinear, wrapMode = source.wrapMode
        };
        if (!waterReliefCache.Create()) { Destroy(waterReliefCache); waterReliefCache = null; return; }
        waterBakeMaterial.SetTexture("_WaterTex", source);
        RenderTexture previous = RenderTexture.active;
        try
        {
            Graphics.Blit(source, waterReliefCache, waterBakeMaterial);
            waterReliefCache.GenerateMips();
        }
        finally { RenderTexture.active = previous; }
    }

    void DisposeMapRenderingCaches()
    {
        renderTileCache?.Bind(mat, false);
        renderTileCache?.Dispose();
        renderTileCache = null;
        countryGlowCache?.Dispose();
        countryGlowCache = null;
        if (waterReliefCache != null) { waterReliefCache.Release(); Destroy(waterReliefCache); waterReliefCache = null; }
        if (waterBakeMaterial != null) { Destroy(waterBakeMaterial); waterBakeMaterial = null; }
        waterCacheSource = null;
    }
}
