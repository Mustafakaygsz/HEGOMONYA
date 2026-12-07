using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Unity.VectorGraphics;

public partial class MapManager
{
    DiplomaticCityPresentation diplomaticCities;

    public void InvalidateCityLabels() => diplomaticCities?.InvalidateCache();

    void UpdateDiplomaticCities()
    {
        if (UsesHexWorld || cam == null || mapQuad == null)
        { diplomaticCities?.Hide(); return; }
        if (diplomaticCities == null) diplomaticCities = new DiplomaticCityPresentation(this);
        diplomaticCities.Tick(cam);
    }

    void DisposeDiplomaticCities() { diplomaticCities?.Dispose(); diplomaticCities = null; }
}

/// <summary>Capital is included in the quota; remaining cities are the most populous provinces.</summary>
public static class DiplomaticCitySelection
{
    public static int CountForCountry(int provinceCount)
    {
        int count = provinceCount <= 5 ? 2 : provinceCount < 10 ? 3 :
            provinceCount < 20 ? 4 : provinceCount < 40 ? 6 : 7;
        return Mathf.Min(Mathf.Max(0, provinceCount), count);
    }

    public static void Select(List<ProvinceData> ranked, string capitalId, List<ProvinceData> result)
    {
        result.Clear();
        int count = CountForCountry(ranked.Count);
        ProvinceData capital = ranked.Find(province => province != null && province.id == capitalId);
        if (capital != null && count > 0) result.Add(capital);
        foreach (ProvinceData province in ranked)
        {
            if (result.Count >= count) break;
            if (province != null && province != capital) result.Add(province);
        }
    }
}

/// <summary>
/// Creates only session-owned pooled labels for cities inside visible viewport chunks.
/// City names/positions are cached across frames; capital icons stay live for dynamic capital changes or scenarios.
/// </summary>
public sealed class DiplomaticCityPresentation : IDisposable
{
    sealed class CityRecord
    {
        public ProvinceData Province;
        public string ProvinceId;
        public string DisplayName;
        public string OwnerTag;
        public int ChunkIndex;
    }

    sealed class Label
    {
        public string BoundProvinceId;
        public string BoundName;
        public bool BoundCapital;
        public RectTransform Rect;
        public TextMeshProUGUI Text;
        public SVGImage Capital;
    }

    readonly MapManager map;
    readonly Dictionary<string, List<ProvinceData>> countries = new Dictionary<string, List<ProvinceData>>(StringComparer.Ordinal);
    readonly Dictionary<string, string> cachedCapitals = new Dictionary<string, string>(StringComparer.Ordinal);
    readonly List<CityRecord>[] chunkCities = new List<CityRecord>[MapViewportChunks.TotalChunks];
    readonly Dictionary<string, Label> activeLabels = new Dictionary<string, Label>(StringComparer.Ordinal);
    readonly Stack<Label> labelPool = new Stack<Label>();
    readonly List<int> visibleChunks = new List<int>(MapViewportChunks.TotalChunks);
    readonly HashSet<string> visibleCityIds = new HashSet<string>(StringComparer.Ordinal);
    readonly List<string> releaseScratch = new List<string>();
    readonly List<ProvinceData> selected = new List<ProvinceData>();
    readonly Comparison<ProvinceData> comparePopulation;
    readonly Canvas canvas;
    readonly CanvasGroup group;
    readonly TMP_FontAsset font;
    readonly Sprite capitalSprite;

    bool cacheBuilt;
    bool cacheInvalidated = true;
    long cachedMapRevision = -1;
    int cachedTurn = -1;
    float nextCapitalCheck;
    float nextPanUpdate;
    Vector3 lastCamPos;
    float lastCamZoom = -1f;
    int lastScreenW, lastScreenH;

    public DiplomaticCityPresentation(MapManager map)
    {
        this.map = map;
        comparePopulation = ComparePopulation;
        capitalSprite = Resources.Load<Sprite>("Icons/Capital");
        for (int i = 0; i < chunkCities.Length; i++)
            chunkCities[i] = new List<CityRecord>(8);

        var countryLabels = UnityEngine.Object.FindObjectOfType<CountryLabelManager>();
        font = countryLabels != null && countryLabels.labelFont != null ? countryLabels.labelFont : TMP_Settings.defaultFontAsset;
        var root = new GameObject("DiplomaticCityLabels", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup));
        root.transform.SetParent(map.transform, false);
        Vector3 ownerScale = map.transform.lossyScale;
        root.transform.localScale = new Vector3(1f / Mathf.Max(.0001f, Mathf.Abs(ownerScale.x)),
            1f / Mathf.Max(.0001f, Mathf.Abs(ownerScale.y)), 1f / Mathf.Max(.0001f, Mathf.Abs(ownerScale.z)));
        root.layer = map.gameObject.layer;
        canvas = root.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = 45;
        canvas.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord2;
        group = root.GetComponent<CanvasGroup>();
        group.interactable = false;
        group.blocksRaycasts = false;
    }

    public void InvalidateCache() => cacheInvalidated = true;

    public void Hide()
    {
        ReleaseAllActiveLabels();
        if (canvas != null && canvas.gameObject.activeSelf) canvas.gameObject.SetActive(false);
    }

    public void Tick(Camera camera)
    {
        if (canvas == null || map == null || map.mapQuad == null || camera == null) return;
        float distance = MapZoomPresentation.Distance(camera, map.mapQuad.transform);
        float alpha = MapZoomPresentation.Evaluate(distance * 2f, map.VisibilitySettings).Details * map.StartupUnitPresentationAlpha;
        bool visible = alpha > .001f;
        if (!visible)
        {
            Hide();
            return;
        }

        if (!canvas.gameObject.activeSelf) canvas.gameObject.SetActive(true);
        if (canvas.worldCamera != camera) canvas.worldCamera = camera;
        if (group != null && !Mathf.Approximately(group.alpha, alpha)) group.alpha = alpha;

        int currentTurn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 0;
        long mapRev = FinanceWorldRevision.MapValue;
        bool capitalChanged = false;
        if (cacheBuilt && Time.unscaledTime >= nextCapitalCheck)
        {
            nextCapitalCheck = Time.unscaledTime + 0.4f;
            capitalChanged = DetectCapitalChange();
        }

        bool rebuilt = false;
        if (!cacheBuilt || cacheInvalidated || mapRev != cachedMapRevision || currentTurn != cachedTurn || capitalChanged)
        {
            RebuildCityCache(mapRev, currentTurn);
            rebuilt = true;
        }

        float zoom = camera.orthographic ? camera.orthographicSize : camera.fieldOfView;
        bool zoomOrScreenChanged = !Mathf.Approximately(zoom, lastCamZoom) || Screen.width != lastScreenW || Screen.height != lastScreenH;
        bool posChanged = (camera.transform.position - lastCamPos).sqrMagnitude > 1e-6f;
        if (!rebuilt && activeLabels.Count > 0 && !zoomOrScreenChanged &&
            (!posChanged || (Application.isMobilePlatform && Time.unscaledTime < nextPanUpdate)))
            return;

        lastCamPos = camera.transform.position;
        lastCamZoom = zoom;
        lastScreenW = Screen.width;
        lastScreenH = Screen.height;
        if (Application.isMobilePlatform) nextPanUpdate = Time.unscaledTime + 0.06f;

        if (!MapViewportChunks.TryComputeVisibleChunks(camera, map, 0.03f, 0.05f, visibleChunks))
        {
            ReleaseAllActiveLabels();
            return;
        }

        Rect viewport = camera.pixelRect;
        float padX = Application.isMobilePlatform ? 180f : 90f;
        float padY = Application.isMobilePlatform ? 90f : 40f;
        float orthoWorldPerPixel = camera.orthographic ? camera.orthographicSize * 2f / Mathf.Max(1, camera.pixelHeight) : 0f;
        Vector3 planeForward = map.mapQuad.transform.forward;
        Quaternion camRot = camera.transform.rotation;
        CountryManager cm = CountryManager.Instance;

        visibleCityIds.Clear();
        for (int c = 0; c < visibleChunks.Count; c++)
        {
            List<CityRecord> bucket = chunkCities[visibleChunks[c]];
            for (int i = 0; i < bucket.Count; i++)
            {
                CityRecord record = bucket[i];
                if (record == null || record.Province == null) continue;
                Vector3? position = map.GetProvinceInteriorLabelPosition(record.ProvinceId);
                if (!position.HasValue) continue;

                Vector3 anchor = position.Value;
                // Labels sit toward the camera on either side of the map plane.
                float side = Mathf.Sign(Vector3.Dot(camera.transform.position - anchor, planeForward));
                anchor += planeForward * (side * .045f);
                Vector3 screen = camera.WorldToScreenPoint(anchor);
                bool onScreen = screen.z > 0f && screen.x >= viewport.xMin - padX && screen.x <= viewport.xMax + padX &&
                    screen.y >= viewport.yMin - padY && screen.y <= viewport.yMax + padY;
                if (!onScreen) continue;

                visibleCityIds.Add(record.ProvinceId);
                if (!activeLabels.TryGetValue(record.ProvinceId, out Label label))
                {
                    label = AcquireLabel();
                    activeLabels.Add(record.ProvinceId, label);
                }

                // Always resolve capital status live so dynamic capital changes or scenarios stay accurate.
                string capitalId = cm != null ? cm.GetCapitalProvinceId(record.OwnerTag) : "";
                bool isCapital = !string.IsNullOrEmpty(capitalId) && string.Equals(record.ProvinceId, capitalId, StringComparison.Ordinal);
                BindLabelContent(label, record, isCapital);

                float worldPerPixel = camera.orthographic ? orthoWorldPerPixel :
                    2f * screen.z * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad) / Mathf.Max(1, camera.pixelHeight);
                if ((label.Rect.position - anchor).sqrMagnitude > 1e-6f) label.Rect.position = anchor;
                if (Quaternion.Angle(label.Rect.rotation, camRot) > 0.01f) label.Rect.rotation = camRot;
                if (Mathf.Abs(label.Rect.localScale.x - worldPerPixel) > 1e-5f) label.Rect.localScale = Vector3.one * worldPerPixel;
            }
        }

        releaseScratch.Clear();
        foreach (var pair in activeLabels)
            if (!visibleCityIds.Contains(pair.Key)) releaseScratch.Add(pair.Key);
        for (int i = 0; i < releaseScratch.Count; i++)
        {
            string id = releaseScratch[i];
            if (activeLabels.TryGetValue(id, out Label label))
            {
                activeLabels.Remove(id);
                ReleaseLabel(label);
            }
        }
    }

    bool DetectCapitalChange()
    {
        CountryManager cm = CountryManager.Instance;
        if (cm == null) return false;
        foreach (var pair in cachedCapitals)
        {
            string current = cm.GetCapitalProvinceId(pair.Key) ?? "";
            if (!string.Equals(current, pair.Value, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    int ComparePopulation(ProvinceData first, ProvinceData second)
    {
        var economy = EconomyManager.Instance;
        int a = economy != null ? economy.GetProvince(first.id)?.Population ?? first.nufus : first.nufus;
        int b = economy != null ? economy.GetProvince(second.id)?.Population ?? second.nufus : second.nufus;
        int order = b.CompareTo(a);
        return order != 0 ? order : string.CompareOrdinal(first.id, second.id);
    }

    void RebuildCityCache(long mapRevision, int turn)
    {
        for (int i = 0; i < chunkCities.Length; i++)
            chunkCities[i].Clear();
        foreach (var list in countries.Values) list.Clear();
        cachedCapitals.Clear();

        foreach (ProvinceData province in map.GetAllProvinces())
        {
            if (province == null || !province.IsLand || !province.HasOwner) continue;
            if (!countries.TryGetValue(province.OwnerTag, out var list))
                countries.Add(province.OwnerTag, list = new List<ProvinceData>());
            list.Add(province);
        }

        CountryManager cm = CountryManager.Instance;
        foreach (var country in countries)
        {
            if (country.Value.Count == 0) continue;
            country.Value.Sort(comparePopulation);
            string capital = cm != null ? (cm.GetCapitalProvinceId(country.Key) ?? "") : "";
            cachedCapitals[country.Key] = capital;

            DiplomaticCitySelection.Select(country.Value, capital, selected);
            for (int i = 0; i < selected.Count; i++)
            {
                ProvinceData province = selected[i];
                if (province == null || string.IsNullOrEmpty(province.id)) continue;
                int chunk = MapViewportChunks.ChunkIndexFromProvince(province, map.idMap);
                chunkCities[chunk].Add(new CityRecord
                {
                    Province = province,
                    ProvinceId = province.id,
                    DisplayName = province.DisplayName,
                    OwnerTag = province.OwnerTag,
                    ChunkIndex = chunk
                });
            }
        }

        cachedMapRevision = mapRevision;
        cachedTurn = turn;
        cacheBuilt = true;
        cacheInvalidated = false;
        nextCapitalCheck = Time.unscaledTime + 0.4f;
    }

    void BindLabelContent(Label label, CityRecord record, bool isCapital)
    {
        if (label == null || record == null) return;
        if (label.Rect != null && !label.Rect.gameObject.activeSelf)
            label.Rect.gameObject.SetActive(true);
        if (!string.Equals(label.BoundName, record.DisplayName, StringComparison.Ordinal))
        {
            label.BoundName = record.DisplayName;
            if (label.Text != null) label.Text.text = record.DisplayName;
        }
        if (label.BoundProvinceId != record.ProvinceId || label.BoundCapital != isCapital)
        {
            label.BoundProvinceId = record.ProvinceId;
            label.BoundCapital = isCapital;
            if (label.Text != null) label.Text.fontStyle = isCapital ? FontStyles.Bold : FontStyles.Normal;
            if (label.Capital != null) label.Capital.enabled = isCapital && capitalSprite != null;
        }
    }

    Label AcquireLabel()
    {
        while (labelPool.Count > 0)
        {
            Label pooled = labelPool.Pop();
            if (pooled != null && pooled.Rect != null)
            {
                pooled.Rect.gameObject.SetActive(true);
                return pooled;
            }
        }
        return CreateLabel();
    }

    void ReleaseLabel(Label label)
    {
        if (label == null || label.Rect == null) return;
        if (label.Rect.gameObject.activeSelf) label.Rect.gameObject.SetActive(false);
        label.BoundProvinceId = null;
        labelPool.Push(label);
    }

    void ReleaseAllActiveLabels()
    {
        if (activeLabels.Count == 0) return;
        foreach (Label label in activeLabels.Values)
            ReleaseLabel(label);
        activeLabels.Clear();
    }

    Label CreateLabel()
    {
        var root = new GameObject("CityLabel", typeof(RectTransform));
        root.layer = map.gameObject.layer;
        var rect = (RectTransform)root.transform;
        rect.SetParent(canvas.transform, false);
        rect.sizeDelta = new Vector2(180f, 22f);
        var nameObject = new GameObject("Name", typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
        nameObject.layer = root.layer;
        var textRect = (RectTransform)nameObject.transform;
        textRect.SetParent(rect, false);
        textRect.anchorMin = Vector2.zero; textRect.anchorMax = Vector2.one;
        textRect.offsetMin = textRect.offsetMax = Vector2.zero;
        var text = nameObject.GetComponent<TextMeshProUGUI>();
        if (text != null)
        {
            if (font != null) text.font = font;
            text.fontSize = 13f;
            text.alignment = TextAlignmentOptions.Center;
            text.enableWordWrapping = false;
            text.richText = false;
            text.color = Color.white;
            if (text.fontSharedMaterial != null)
            {
                text.faceColor = Color.white;
                text.outlineColor = Color.black;
                text.outlineWidth = .18f;
                text.fontSharedMaterial.EnableKeyword(ShaderUtilities.Keyword_Outline);
            }
            text.raycastTarget = false;
        }
        var iconObject = new GameObject("Capital", typeof(RectTransform), typeof(CanvasRenderer), typeof(SVGImage));
        iconObject.layer = root.layer;
        var iconRect = (RectTransform)iconObject.transform;
        iconRect.SetParent(rect, false);
        iconRect.sizeDelta = new Vector2(20f, 20f);
        iconRect.anchoredPosition = new Vector2(0f, 22f);
        var icon = iconObject.GetComponent<SVGImage>();
        icon.sprite = capitalSprite;
        icon.preserveAspect = true;
        icon.raycastTarget = false;
        return new Label { Rect = rect, Text = text, Capital = icon };
    }

    public void Dispose()
    {
        activeLabels.Clear();
        labelPool.Clear();
        DestroyOwned(canvas != null ? canvas.gameObject : null);
    }

    static void DestroyOwned(GameObject target)
    {
        if (target == null) return;
        target.SetActive(false);
        if (Application.isPlaying) UnityEngine.Object.Destroy(target);
        else UnityEngine.Object.DestroyImmediate(target);
    }
}
