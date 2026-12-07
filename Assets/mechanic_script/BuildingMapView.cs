using System.Collections.Generic;
using UnityEngine;

/// <summary>Completed building icons with constant screen size and shared troop visibility.</summary>
public partial class BuildingMapView : MonoBehaviour
{
    [Header("Bina ikon boyutu")]
    [Min(0.5f)] [InspectorName("Bina Boyut Çarpanı")] public float buildingScaleMultiplier = 1.5f;
    [Min(1f)] [InspectorName("İkon Boyut Çarpanı")] public float iconScaleMultiplier = 2.25f;
    [Min(1f)] [InspectorName("En Küçük İkon Pikseli")] public float minIconPixels = 12f;
    [Min(1f)] [InspectorName("En Büyük İkon Pikseli")] public float maxIconPixels = 40f;
    [Min(1f)] [InspectorName("İkonlar Arası Boşluk")] public float iconGapPixels = 4f;
    [Min(0.1f)] [InspectorName("Bina İkonu Ekran Boyutu Çarpanı")] public float buildingIconSizeMultiplier = 2f;
    sealed class Marker
    {
        public string key, provinceId;
        public BuildingKind kind;
        public Transform transform;
        public SpriteRenderer renderer;
        public Vector3 position, baseScale;
        public float pixels, safePixels, neighbourDistance, appliedZoom = -1f;
        public int chunkIndex;
    }
    readonly List<Marker> layoutMarkers = new List<Marker>();
    List<Marker>[] chunkMarkers;
    readonly List<int> visibleChunks = new List<int>(MapViewportChunks.TotalChunks);
    readonly HashSet<int> activeChunks = new HashSet<int>();
    readonly HashSet<int> currentChunkSet = new HashSet<int>();
    readonly List<int> leftChunks = new List<int>();
    bool anyMarkerEnabled = true;
    Camera viewCamera;
    Matrix4x4 lastProjection;
    Vector4 lastSizing;
    Rect lastPixelRect;
    float lastIconSizeMultiplier;
    bool layoutDirty = true;
    bool refreshPending;
    MapMode lastMarkerMapMode;
    readonly Dictionary<string, Marker> markers = new Dictionary<string, Marker>();
    readonly HashSet<string> activeKeys = new HashSet<string>();
    readonly List<string> removedKeys = new List<string>();
    readonly Sprite[] sprites = new Sprite[5];
    readonly Sprite[] harborSprites = new Sprite[8];
    Build build;
    MapManager map;
    Material material;

    public void Initialize(Build source, MapManager mapManager)
    {
        if (build != null) build.Changed -= Refresh;
        build = source;
        map = mapManager;
        Texture2D atlas = Resources.Load<Texture2D>("Icons/Buildings/BuildingIcons");
        if (atlas == null || atlas.width != 640 || atlas.height != 128)
        {
            Debug.LogError("[Build] Resources/Icons/Buildings/BuildingIcons (640x128) eksik.", this);
            return;
        }
        material = new Material(Shader.Find("Sprites/Default"));
        for (int i = 0; i < sprites.Length; i++)
            sprites[i] = Sprite.Create(atlas, new Rect(i * 128, 0, 128, 128), new Vector2(.5f, .5f), 128);
        // One shared texture; pre-rendered SVG artwork avoids runtime SVG work.
        // Order: N, NE, E, SE, S, SW, W, NW. Atlas rows run top to bottom.
        Texture2D harborAtlas = Resources.Load<Texture2D>("Icons/Buildings/HarborDirections");
        for (int i = 0; i < harborSprites.Length; i++)
        {
            if (harborSprites[i] != null) Destroy(harborSprites[i]);
            harborSprites[i] = null;
        }
        if (harborAtlas != null && harborAtlas.width == 1024 && harborAtlas.height == 512)
            for (int i = 0; i < harborSprites.Length; i++)
            {
                harborSprites[i] = Sprite.Create(harborAtlas,
                    new Rect((i % 4) * 256, (1 - i / 4) * 256, 256, 256),
                    new Vector2(.5f, 210f / 512f), 256);
                harborSprites[i].name = "Harbor_" + i;
            }
        else Debug.LogWarning("[Build] HarborDirections atlas eksik veya uyumsuz; mevcut liman ikonu kullanılacak.", this);
        build.Changed += Refresh;
        Refresh();
    }

    void Refresh()
    {
        if (TurnManager.Instance != null && TurnManager.Instance.IsPresentationRefreshSuppressed)
        {
            refreshPending = true;
            return;
        }
        refreshPending = false;
        buildingLabelsDirty = true;
        if (build == null || map == null || map.mapQuad == null || material == null) return;
        activeKeys.Clear();
        Transform plane = map.mapQuad.transform;
        foreach (var s in build.ExportState())
        {
            if (s.level <= 0 || !Build.VisibleOnMap(s.kind) || !build.TryGetPosition(s.provinceId, s.kind, out var slot, out float pixels)) continue;
            string key = s.provinceId + "/" + s.kind;
            activeKeys.Add(key);
            if (markers.TryGetValue(key, out var existingMarker))
            {
                if (s.kind == BuildingKind.Port && existingMarker.renderer != null)
                    existingMarker.renderer.sprite = ResolveHarborSprite(slot);
                continue;
            }
            var go = new GameObject(key);
            go.transform.SetParent(transform, false);
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = s.kind == BuildingKind.Port ? ResolveHarborSprite(slot) : sprites[(int)s.kind];
            sr.sharedMaterial = material;
            sr.sortingOrder = 20; // above map/commerce, below troop numbers
            float shoreX = s.kind == BuildingKind.Port ? slot.shoreOffsetX : 0f;
            float shoreY = s.kind == BuildingKind.Port ? slot.shoreOffsetY : 0f;
            float markerU = (slot.x + shoreX + .5f) / build.MapWidth;
            float markerV = (slot.y + shoreY + .5f) / build.MapHeight;
            Vector3 center = plane.TransformPoint(new Vector3(markerU - .5f, markerV - .5f, 0)) - plane.forward * .035f;
            go.transform.position = center;
            go.transform.rotation = plane.rotation;
            float safePixels = GetSafeDiameter(s.provinceId, slot, out float neighbourDistance);
            markers.Add(key, new Marker { key = key, provinceId = s.provinceId, kind = s.kind, transform = go.transform, renderer = sr, position = center,
                pixels = pixels, safePixels = safePixels, neighbourDistance = neighbourDistance,
                chunkIndex = MapViewportChunks.ChunkIndexFromUv(markerU, markerV),
                baseScale = new Vector3(plane.lossyScale.x * pixels / build.MapWidth,
                    plane.lossyScale.y * pixels / build.MapHeight, 1) });
        }
        removedKeys.Clear();
        foreach (var pair in markers)
            if (!activeKeys.Contains(pair.Key)) removedKeys.Add(pair.Key);
        foreach (string key in removedKeys)
        {
            markers[key].transform.gameObject.SetActive(false);
            Destroy(markers[key].transform.gameObject);
            markers.Remove(key);
        }
        layoutMarkers.Clear();
        layoutMarkers.AddRange(markers.Values);
        layoutMarkers.Sort((a, b) => string.CompareOrdinal(a.key, b.key));
        if (chunkMarkers == null)
        {
            chunkMarkers = new List<Marker>[MapViewportChunks.TotalChunks];
            for (int c = 0; c < chunkMarkers.Length; c++) chunkMarkers[c] = new List<Marker>(4);
        }
        else
        {
            for (int c = 0; c < chunkMarkers.Length; c++) chunkMarkers[c].Clear();
        }
        for (int i = 0; i < layoutMarkers.Count; i++)
            chunkMarkers[layoutMarkers[i].chunkIndex].Add(layoutMarkers[i]);
        activeChunks.Clear();
        anyMarkerEnabled = true;
        layoutDirty = true;
        LateUpdate();
    }

    Sprite ResolveHarborSprite(BuildingSlot slot)
    {
        int direction;
        switch (slot != null ? slot.seaFacing : null)
        {
            case "N": direction = 0; break;
            case "NE": direction = 1; break;
            case "E": direction = 2; break;
            case "SE": direction = 3; break;
            case "S": direction = 4; break;
            case "SW": direction = 5; break;
            case "W": direction = 6; break;
            case "NW": direction = 7; break;
            default: direction = 3; break; // Old JSON: fixed harbor view, no runtime pixel scan.
        }
        return harborSprites[direction] != null ? harborSprites[direction] : sprites[(int)BuildingKind.Port];
    }

    void LateUpdate()
    {
        // Keep existing markers following the camera during battle replay; defer only rebuilding them.
        if (refreshPending && (TurnManager.Instance == null || !TurnManager.Instance.IsPresentationRefreshSuppressed)) Refresh();
        if (map == null || map.mapQuad == null) return;
        UpdateBuildingLabels();
        if (map.CurrentMapMode != MapMode.Diplomatic && map.CurrentMapMode != MapMode.Political)
        {
            foreach (var marker in layoutMarkers) marker.renderer.enabled = false;
            layoutDirty = true;
            return;
        }
        if (viewCamera == null) viewCamera = Camera.main;
        if (viewCamera == null)
        {
            foreach (var m in layoutMarkers)
            {
                m.transform.position = map.GetWorldPositionNearestToCamera(m.position);
                m.renderer.enabled = false;
            }
            return;
        }
        Matrix4x4 projection = viewCamera.projectionMatrix;
        Vector4 sizing = new Vector4(buildingScaleMultiplier, iconScaleMultiplier, minIconPixels, maxIconPixels);
        // Scale depends only on zoom/projection/settings, not on pure camera panning.
        bool resize = layoutDirty || projection != lastProjection || viewCamera.pixelRect != lastPixelRect
            || sizing != lastSizing || buildingIconSizeMultiplier != lastIconSizeMultiplier || lastMarkerMapMode != map.CurrentMapMode;
        layoutDirty = false;
        lastProjection = projection;
        lastPixelRect = viewCamera.pixelRect;
        lastSizing = sizing;
        lastIconSizeMultiplier = buildingIconSizeMultiplier;
        lastMarkerMapMode = map.CurrentMapMode;
        float maxPixels = Mathf.Max(1f, Mathf.Max(minIconPixels, maxIconPixels))
            * Mathf.Max(.1f, buildingIconSizeMultiplier);
        TroopLabelManager troopLabels = TroopLabelManager.Instance;
        var presentation = MapZoomPresentation.ForCamera(viewCamera, map.mapQuad.transform, map.VisibilitySettings);
        float detailAlpha = Mathf.Min(presentation.Buildings, presentation.Details) * map.StartupUnitPresentationAlpha;
        bool labelsVisible = detailAlpha>.001f && (map.VisibilitySettings!=null
            ? troopLabels==null || troopLabels.isActiveAndEnabled
            : troopLabels == null
            ? viewCamera.orthographicSize <= buildingLabelHideAboveZoom
            : troopLabels.IsWithinLabelZoomRange(viewCamera));
        if (!labelsVisible)
        {
            if (anyMarkerEnabled)
            {
                for (int i = 0; i < layoutMarkers.Count; i++)
                    if (layoutMarkers[i].renderer != null && layoutMarkers[i].renderer.enabled)
                        layoutMarkers[i].renderer.enabled = false;
                activeChunks.Clear();
                anyMarkerEnabled = false;
            }
            return;
        }
        if (chunkMarkers == null || !MapViewportChunks.TryComputeVisibleChunks(viewCamera, map, 0.03f, 0.05f, visibleChunks))
            return;
        currentChunkSet.Clear();
        for (int c = 0; c < visibleChunks.Count; c++) currentChunkSet.Add(visibleChunks[c]);
        leftChunks.Clear();
        foreach (int prev in activeChunks)
            if (!currentChunkSet.Contains(prev)) leftChunks.Add(prev);
        for (int i = 0; i < leftChunks.Count; i++)
        {
            int chunk = leftChunks[i];
            activeChunks.Remove(chunk);
            List<Marker> bucket = chunkMarkers[chunk];
            for (int j = 0; j < bucket.Count; j++)
                if (bucket[j].renderer != null && bucket[j].renderer.enabled) bucket[j].renderer.enabled = false;
        }
        Transform plane = map.mapQuad.transform;
        Rect viewport = viewCamera.pixelRect;
        float currentZoom = viewCamera.orthographic ? viewCamera.orthographicSize : viewCamera.fieldOfView;
        anyMarkerEnabled = false;
        for (int c = 0; c < visibleChunks.Count; c++)
        {
            int chunk = visibleChunks[c];
            activeChunks.Add(chunk);
            List<Marker> bucket = chunkMarkers[chunk];
            for (int i = 0; i < bucket.Count; i++)
            {
                Marker m = bucket[i];
                if (m.renderer == null || m.transform == null) continue;
                Vector3 anchor = map.GetWorldPositionNearestToCamera(m.position);
                Vector3 screen = viewCamera.WorldToScreenPoint(anchor);
                bool visible = screen.z > 0 &&
                    screen.x >= viewport.xMin - maxPixels && screen.x <= viewport.xMax + maxPixels &&
                    screen.y >= viewport.yMin - maxPixels && screen.y <= viewport.yMax + maxPixels &&
                    (troopLabels == null || troopLabels.IsProvinceVisibleForPlayer(map.GetProvince(m.provinceId)));
                if (m.renderer.enabled != visible) m.renderer.enabled = visible;
                if (!visible) continue;
                anyMarkerEnabled = true;
                Color tint = m.renderer.color;
                if (!Mathf.Approximately(tint.a, detailAlpha)) { tint.a = detailAlpha; m.renderer.color = tint; }
                if ((m.transform.position - anchor).sqrMagnitude > 1e-6f) m.transform.position = anchor;
                if (!resize && Mathf.Approximately(m.appliedZoom, currentZoom)) continue;
                float multiplier = Mathf.Max(.5f, buildingScaleMultiplier) * Mathf.Max(1f, iconScaleMultiplier);
                Vector3 scale = m.baseScale * multiplier;
                Vector3 dx = viewCamera.WorldToScreenPoint(anchor + plane.right * scale.x) - screen;
                Vector3 dy = viewCamera.WorldToScreenPoint(anchor + plane.up * scale.y) - screen;
                Vector2 size = new Vector2(Mathf.Abs(dx.x) + Mathf.Abs(dy.x), Mathf.Abs(dx.y) + Mathf.Abs(dy.y));
                float projectedSize = Mathf.Max(.001f, Mathf.Max(size.x, size.y));
                float modeScale = map.CurrentMapMode == MapMode.Political && m.kind != BuildingKind.Port ? .5f : 1f;
                float zoomScale = maxPixels * modeScale / projectedSize;
                scale *= zoomScale;
                scale.z = 1;
                m.transform.localScale = scale;
                m.appliedZoom = currentZoom;
            }
        }
    }

    float GetSafeDiameter(string province, BuildingSlot slot, out float neighbourDistance)
    {
        bool allowSea = slot.kind == BuildingKind.Port || slot.kind == BuildingKind.Lighthouse;
        neighbourDistance = float.PositiveInfinity;
        // Include unbuilt slots too: completing another building must not move existing icons.
        for (int kind = 0; kind < sprites.Length; kind++)
            if ((BuildingKind)kind != slot.kind && build.TryGetPosition(province, (BuildingKind)kind, out var other, out _))
                neighbourDistance = Mathf.Min(neighbourDistance,
                    Mathf.Max(Mathf.Abs(other.x - slot.x), Mathf.Abs(other.y - slot.y)));

        // Inspect the entire square, not just corners: coastlines and enclaves can be concave.
        // This bounded scan runs only when creating a marker, never on camera/zoom updates.
        int maxRadius = float.IsPositiveInfinity(neighbourDistance) ? 64 : Mathf.Min(64, Mathf.CeilToInt(neighbourDistance * .5f));
        int radius = 0;
        for (int ring = 1; ring <= maxRadius; ring++)
        {
            for (int offset = -ring; offset <= ring; offset++)
                if (!IsAllowedPixel(province, slot.x + offset, slot.y - ring, allowSea) ||
                    !IsAllowedPixel(province, slot.x + offset, slot.y + ring, allowSea) ||
                    !IsAllowedPixel(province, slot.x - ring, slot.y + offset, allowSea) ||
                    !IsAllowedPixel(province, slot.x + ring, slot.y + offset, allowSea))
                    return 2f * (radius + .25f);
            radius = ring;
        }
        return 2f * (radius + .25f);
    }

    bool IsAllowedPixel(string province, int x, int y, bool allowSea)
    {
        if (x < 0 || y < 0 || x >= build.MapWidth || y >= build.MapHeight) return false;
        ProvinceData pixelProvince = map.GetProvinceAtIdMapPixel(x, y);
        // Only ports/lighthouses can cross the shoreline; foreign land, lakes and unknown pixels remain blocked.
        return pixelProvince != null && (pixelProvince.id == province || (allowSea && pixelProvince.IsSea));
    }

    void OnDestroy()
    {
        DisposeBuildingLabels();
        if (build != null) build.Changed -= Refresh;
        foreach (var sprite in sprites) if (sprite != null) Destroy(sprite);
        foreach (var sprite in harborSprites) if (sprite != null) Destroy(sprite);
        if (material != null) Destroy(material);
    }
}
