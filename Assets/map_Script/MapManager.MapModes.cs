using System;
using System.Collections.Generic;
using UnityEngine;

public enum MapMode { Political = 0, Population = 1, Economy = 2, Military = 3, Buildings = 4, Diplomatic = 5, PeaceNegotiation = 6 }

public partial class MapManager
{
    [Header("Harita Modları - Shader Referansları (boşsa Resources kullanılır)")]
    public Shader politicalMapShader;
    public Shader populationMapShader;
    public Shader economyMapShader;
    public Shader militaryMapShader;
    public Shader buildingMapShader;
    public Shader diplomaticMapShader;

    [Header("Harita Modları - Veri")]
    [Tooltip("Boşsa seçili kara vilayetinin ülkesi, seçim yoksa oyuncu ülkesi kullanılır. SetDiplomaticCountry ile sabitlenebilir.")]
    public string diplomaticCountryTag = "";
    [Min(0.1f)] public float mapModeRefreshInterval = 0.25f;
    public MapMode CurrentMapMode { get; private set; } = MapMode.Political;
    public float MapModeMinimum { get; private set; }
    public float MapModeMaximum { get; private set; }
    public event Action<MapMode> MapModeChanged;

    Texture2D modeIndexTexture, modeDataTexture;
    Texture2D occupationDataTexture;
    Color32[] occupationData;
    bool occupationDataDirty;
    int occupiedProvinceCount;
    readonly Dictionary<string, int> occupationProvinceSlots = new Dictionary<string, int>();
    static readonly int OccupationDataId = Shader.PropertyToID("_OccupationData");
    Color32[] modeData;
    float nextModeRefresh;
    readonly Dictionary<string, Vector2> interiorLabelCenters = new Dictionary<string, Vector2>();
    static readonly int ModeIndexId = Shader.PropertyToID("_ProvinceModeIndex");
    static readonly int ModeDataId = Shader.PropertyToID("_MapModeData");
    const int ModeTableSize = 256;

    // Inspector Button.onClick için parametresiz giriş noktaları. Kod hiçbir buton bağlamaz.
    public void ShowPoliticalMap() { SoundEffectManager.Play(SoundEffectManager.Effect.MapModeChange); SetMapMode(MapMode.Political); }
    public void ShowPopulationMap() { SoundEffectManager.Play(SoundEffectManager.Effect.MapModeChange); SetMapMode(MapMode.Population); }
    public void ShowEconomyMap() { SoundEffectManager.Play(SoundEffectManager.Effect.MapModeChange); SetMapMode(MapMode.Economy); }
    public void ShowMilitaryMap() { SoundEffectManager.Play(SoundEffectManager.Effect.MapModeChange); SetMapMode(MapMode.Military); }
    public void ShowBuildingMap() { SoundEffectManager.Play(SoundEffectManager.Effect.MapModeChange); SetMapMode(MapMode.Buildings); }
    public void ShowDiplomaticMap() { SoundEffectManager.Play(SoundEffectManager.Effect.MapModeChange); SetMapMode(MapMode.Diplomatic); }
    public void SetMapMode(int mode)
    {
        if (mode >= 0 && mode <= (int)MapMode.PeaceNegotiation) SetMapMode((MapMode)mode);
    }

    public void SetMapMode(MapMode mode)
    {
        if (!Enum.IsDefined(typeof(MapMode), mode) || mat == null) return;
        MapMode previous = CurrentMapMode;
        CurrentMapMode = mode;
        if (!ApplyMapModeShader()) { CurrentMapMode = previous; return; }
        RefreshMapMode();
        if (previous != mode) { if (mode != MapMode.PeaceNegotiation) SoundEffectManager.Play(SoundEffectManager.Effect.MapModeChange); MapModeChanged?.Invoke(mode); }
        if (mode == MapMode.Diplomatic) NewGameUIManager.Instance?.OpenDiplomacyPanel();
    }

    public void SetDiplomaticCountry(string countryTag)
    {
        diplomaticCountryTag = string.IsNullOrWhiteSpace(countryTag) ? "" : countryTag.Trim().ToUpperInvariant();
        if (CurrentMapMode == MapMode.Diplomatic) RefreshMapMode();
    }

    public void UseSelectedCountryForDiplomacy()
    {
        SetDiplomaticCountry(selected != null && selected.IsLand ? selected.DisplayedOwnerTag : "");
    }

    bool ApplyMapModeShader()
    {
        if (mat == null) return false;
        if (UsesHexWorld)
        {
            string[] keywords = { "HEX_POPULATION", "HEX_ECONOMY", "HEX_MILITARY", "HEX_BUILDINGS", "HEX_DIPLOMATIC", "HEX_PEACE" };
            for (int i = 0; i < keywords.Length; i++)
            {
                if ((int)CurrentMapMode == i + 1) mat.EnableKeyword(keywords[i]);
                else mat.DisableKeyword(keywords[i]);
            }
            mat.SetFloat("_GameplayMapMode", (int)CurrentMapMode);
            if (modeDataTexture != null) mat.SetTexture(ModeDataId, modeDataTexture);
            if (occupationDataTexture != null) mat.SetTexture(OccupationDataId, occupationDataTexture);
            return true;
        }
        Shader shader;
        switch (CurrentMapMode)
        {
            case MapMode.Population: shader = populationMapShader; break;
            case MapMode.Economy: shader = economyMapShader; break;
            case MapMode.Military: shader = militaryMapShader; break;
            case MapMode.Buildings: shader = buildingMapShader; break;
            case MapMode.Diplomatic: shader = diplomaticMapShader; break;
            case MapMode.PeaceNegotiation: shader = null; break;
            default: shader = politicalMapShader; break;
        }
        if (shader == null) shader = Resources.Load<Shader>("MapModes/" + CurrentMapMode);
        if (shader == null || !shader.isSupported)
        {
            Debug.LogError("[MapModes] Shader bulunamadı veya desteklenmiyor: " + CurrentMapMode, this);
            return false;
        }
        // Aynı materyal: wrap kopyaları, seçili vilayet, su/rölyef ve açılış ayarları korunur.
        if (mat.shader != shader)
        {
            mat.shader = shader;
            renderTileCache?.InvalidateAll();
            renderTileCache?.Bind(mat, false);
        }
        if (modeIndexTexture != null) mat.SetTexture(ModeIndexId, modeIndexTexture);
        if (modeDataTexture != null) mat.SetTexture(ModeDataId, modeDataTexture);
        if (occupationDataTexture != null && mat.HasProperty(OccupationDataId))
            mat.SetTexture(OccupationDataId, occupationDataTexture);
        if (mat.HasProperty("_HasOccupation")) mat.SetFloat("_HasOccupation", occupiedProvinceCount > 0 ? 1f : 0f);
        BindMapRenderingCaches();
        ApplyArmyNeighborShaderState();
        return true;
    }

    void UpdateMapMode()
    {
        if (CurrentMapMode == MapMode.Political || mat == null || Time.unscaledTime < nextModeRefresh) return;
        RefreshMapMode();
    }

    public void RefreshMapMode()
    {
        nextModeRefresh = Time.unscaledTime + Mathf.Max(0.1f, mapModeRefreshInterval);
        if (CurrentMapMode == MapMode.Political || mat == null || !EnsureMapModeTextures()) return;
        var economy = EconomyManager.Instance;
        bool heatmap = CurrentMapMode == MapMode.Population || CurrentMapMode == MapMode.Economy || CurrentMapMode == MapMode.Military;
        float minimum = float.PositiveInfinity, maximum = float.NegativeInfinity;
        if (heatmap)
            foreach (var province in all)
            {
                if (province == null || !province.IsLand) continue;
                float value = GetMapModeValue(province, economy);
                minimum = Mathf.Min(minimum, value);
                maximum = Mathf.Max(maximum, value);
            }
        MapModeMinimum = float.IsPositiveInfinity(minimum) ? 0f : minimum;
        MapModeMaximum = float.IsNegativeInfinity(maximum) ? 0f : maximum;
        string reference = string.IsNullOrWhiteSpace(diplomaticCountryTag)
            ? (selected != null && selected.IsLand ? selected.DisplayedOwnerTag : CountryManager.Instance?.PlayerTag)
            : diplomaticCountryTag.Trim().ToUpperInvariant();
        bool changed = false;
        for (int i = 0; i < all.Count; i++)
        {
            var province = all[i];
            Color32 data = new Color32(0, 0, 0, 0);
            if (province != null && province.IsLand)
            {
                float value = heatmap ? GetMapModeValue(province, economy) : 0f;
                float normalizedValue = NormalizeMapValue(value, MapModeMinimum, MapModeMaximum);
                if (CurrentMapMode == MapMode.Population || CurrentMapMode == MapMode.Economy)
                    normalizedValue = Mathf.Pow(normalizedValue, 0.72f);

                byte category = CurrentMapMode == MapMode.Diplomatic
                    ? GetDiplomaticCategory(reference, province.DisplayedOwnerTag)
                    : (byte)0;
                byte encodedValue = CurrentMapMode == MapMode.Diplomatic
                    ? EncodeDiplomaticRelation(reference, province.DisplayedOwnerTag)
                    : (byte)Mathf.RoundToInt(normalizedValue * 255f);

                data = new Color32(encodedValue, category,
                    value > 0f ? (byte)255 : (byte)0, 255);
            }
            if (CurrentMapMode == MapMode.PeaceNegotiation && province != null && province.IsLand)
                data = GetPeaceMapData(province);
            Color32 old = modeData[i + 1];
            if (old.r != data.r || old.g != data.g || old.b != data.b || old.a != data.a)
            { modeData[i + 1] = data; changed = true; }
        }
        if (changed)
        {
            renderTileCache?.InvalidateAll();
            modeDataTexture.SetPixels32(modeData);
            modeDataTexture.Apply(false);
        }
    }

    float GetMapModeValue(ProvinceData province, EconomyManager economy)
    {
        ProvinceRuntimeData runtime = economy != null ? economy.GetProvince(province.id) : null;
        switch (CurrentMapMode)
        {
            case MapMode.Population: return Mathf.Max(0, runtime != null ? runtime.Population : province.nufus);
            // Economy is the province's productive capacity; tax income also depends on loyalty/budget.
            case MapMode.Economy: return Mathf.Max(0f, runtime != null ? runtime.Economy : province.ekonomi);
            case MapMode.Military: return Mathf.Max(0, runtime != null ? runtime.Troops : province.troops);
            default: return 0f;
        }
    }

    public static float NormalizeMapValue(float value, float minimum, float maximum)
    {
        // Eşit değerler aynı minimum tonu alır; sıfıra bölme ve NaN oluşmaz.
        if (float.IsNaN(value) || float.IsInfinity(value) || maximum <= minimum) return 0f;
        return Mathf.Clamp01((value - minimum) / (maximum - minimum));
    }

    static byte GetDiplomaticCategory(string reference, string country)
    {
        if (string.IsNullOrEmpty(reference) || string.IsNullOrEmpty(country)) return 0;
        if (string.Equals(reference, country, StringComparison.OrdinalIgnoreCase)) return 1;
        var diplomacy = DiplomacyManager.Instance;
        if (diplomacy == null) return 0;
        if (diplomacy.IsAtWar(reference, country)) return 2;
        if (diplomacy.IsAllianceActive(reference, country)) return 3;
        if (diplomacy.IsMilitaryAccessActive(reference, country) || diplomacy.IsTradePactActive(reference, country)) return 4;
        return 0;
    }

    static byte EncodeDiplomaticRelation(string reference, string country)
    {
        int relation = DiplomacyManager.Instance != null
            ? DiplomacyManager.Instance.GetRelation(reference, country)
            : 0;
        relation = Mathf.Clamp(relation, -100, 100);

        // R kanalında 128 tam olarak 0 ilişkiyi temsil eder; 1..255 aralığı
        // -100..+100 değerlerini shader'a işaretli değer olarak taşır.
        return (byte)Mathf.Clamp(Mathf.RoundToInt(128f + relation * (127f / 100f)), 1, 255);
    }

    bool EnsureMapModeTextures()
    {
        if (modeIndexTexture != null) return true;
        if (idMap == null || provincePixelIndices.Count == 0 || all.Count == 0) return false;
        if (all.Count >= ModeTableSize * ModeTableSize)
        {
            Debug.LogError("[MapModes] Vilayet sayısı 65535 sınırını aştı.", this);
            return false;
        }
        // Büyük texture yalnızca bir kez yüklenir. Tur/mod değişimleri 256x256 veri tablosunu günceller.
        var indices = new byte[idMap.width * idMap.height * 2];
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i] == null || !provincePixelIndices.TryGetValue(ColorToEnc(all[i].mapColor), out var pixels)) continue;
            int slot = i + 1;
            occupationProvinceSlots[all[i].id] = slot;
            foreach (int pixel in pixels) { indices[pixel * 2] = (byte)(slot & 255); indices[pixel * 2 + 1] = (byte)(slot >> 8); }
        }
        modeIndexTexture = new Texture2D(idMap.width, idMap.height, TextureFormat.RG16, false, true)
            { name = "Province mode indices", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat };
        modeIndexTexture.LoadRawTextureData(indices);
        modeIndexTexture.Apply(false, true);
        modeDataTexture = new Texture2D(ModeTableSize, ModeTableSize, TextureFormat.RGBA32, false, true)
            { name = "Province mode values", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        modeData = new Color32[ModeTableSize * ModeTableSize];
        modeDataTexture.SetPixels32(modeData);
        modeDataTexture.Apply(false);
        // RGB is the occupier's primary color; alpha marks occupation. Reuse the province index map.
        occupationDataTexture = new Texture2D(ModeTableSize, ModeTableSize, TextureFormat.RGBA32, false)
            { name = "Province occupation colors", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        occupationData = new Color32[ModeTableSize * ModeTableSize];
        occupiedProvinceCount = 0;
        occupationDataTexture.SetPixels32(occupationData);
        occupationDataTexture.Apply(false);
        mat.SetTexture(ModeIndexId, modeIndexTexture);
        mat.SetTexture(ModeDataId, modeDataTexture);
        return true;
    }

    void RefreshOccupationData()
    {
        if (mat == null || !EnsureMapModeTextures()) return;
        foreach (var province in all) UpdateOccupationData(province);
        if (mat.HasProperty(OccupationDataId)) mat.SetTexture(OccupationDataId, occupationDataTexture);
        UploadOccupationData();
    }

    void UpdateOccupationData(ProvinceData province)
    {
        if (province == null || occupationData == null || string.IsNullOrEmpty(province.id) ||
            !occupationProvinceSlots.TryGetValue(province.id, out int slot)) return;
        Color32 data = default;
        var countries = CountryManager.Instance;
        string controllerTag = countries != null ? countries.GetProvincePresentationController(province) : null;
        // Follow delayed battle presentation, just like the paint/controller border data.
        if (province.IsLand && !string.IsNullOrEmpty(province.OwnerTag) && countries != null &&
            !string.IsNullOrEmpty(controllerTag) && controllerTag != province.OwnerTag &&
            countries.countries.TryGetValue(controllerTag, out var occupier) && occupier != null)
        {
            data = occupier.primaryColor;
            data.a = 255;
        }
        Color32 previous = occupationData[slot];
        if (previous.r == data.r && previous.g == data.g && previous.b == data.b && previous.a == data.a) return;
        if (previous.a == 0 && data.a != 0) occupiedProvinceCount++;
        else if (previous.a != 0 && data.a == 0) occupiedProvinceCount--;
        occupationData[slot] = data;
        occupationDataDirty = true;
        if (CurrentMapMode == MapMode.Political) InvalidateProvinceRenderTiles(province);
    }

    void UploadOccupationData()
    {
        if (mat != null && mat.HasProperty("_HasOccupation"))
            mat.SetFloat("_HasOccupation", occupiedProvinceCount > 0 ? 1f : 0f);
        if (!occupationDataDirty || occupationDataTexture == null) return;
        occupationDataTexture.SetPixels32(occupationData);
        occupationDataTexture.Apply(false);
        occupationDataDirty = false;
    }

    public Vector3? GetProvinceInteriorLabelPosition(string provinceId)
    {
        ProvinceData province = GetProvince(provinceId);
        if (province == null || mapQuad == null || idMap == null) return null;
        if (!interiorLabelCenters.TryGetValue(provinceId, out Vector2 uv))
        {
            if (!provincePixelIndices.TryGetValue(ColorToEnc(province.mapColor), out var pixels) || pixels.Count == 0) return null;
            float x = province.cx > 1f ? province.cx : province.cx * idMap.width;
            float y = province.cy > 1f ? province.cy : province.cy * idMap.height;
            float best = float.PositiveInfinity;
            int nearest = pixels[0];
            int step = pixels.Count > 2048 ? pixels.Count / 1024 : 1;
            for (int i = 0; i < pixels.Count; i += step)
            {
                int pixel = pixels[i];
                if (IsLakePixel(pixel % idMap.width, pixel / idMap.width)) continue;
                float dx = pixel % idMap.width + .5f - x;
                float dy = pixel / idMap.width + .5f - y;
                float distance = dx * dx + dy * dy;
                if (distance < best) { best = distance; nearest = pixel; }
            }
            uv = new Vector2((nearest % idMap.width + .5f) / idMap.width, (nearest / idMap.width + .5f) / idMap.height);
            interiorLabelCenters[provinceId] = uv;
        }
        return GetWorldPositionNearestToCamera(mapQuad.transform.TransformPoint(new Vector3(uv.x - .5f, uv.y - .5f, 0f)));
    }

    void DisposeMapModes()
    {
        if (modeIndexTexture != null) Destroy(modeIndexTexture);
        if (modeDataTexture != null) Destroy(modeDataTexture);
        if (occupationDataTexture != null) Destroy(occupationDataTexture);
    }
}
