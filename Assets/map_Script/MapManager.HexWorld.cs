using Hegomonya.HexWorld;
using UnityEngine;

public partial class MapManager
{
    [Header("Yeni 3D / 2D Hex Harita")]
    [SerializeField] private HexWorldViewController hexWorld;
    public bool UsesHexWorld => hexWorld != null;
    public bool IsHexFlatView => UsesHexWorld && hexWorld.State == HexWorldViewState.FlatMap;
    public float HexCellWidth => hexWorld != null && hexWorld.WorldData != null && mapQuad != null
        ? mapQuad.transform.TransformVector(Vector3.right).magnitude / hexWorld.WorldData.Cols : 0f;

    public float GetProvinceHexSpan(string provinceId)
    {
        if (string.IsNullOrEmpty(provinceId) || hexWorld == null || hexWorld.WorldData == null) return 1f;
        ProvinceData province = GetProvince(provinceId);
        if (province == null) return 1f;
        int regionId = ColorToEnc(province.mapColor) - 1;
        var regions = hexWorld.WorldData.Regions;
        if (regions == null || regionId < 0 || regionId >= regions.Length || regions[regionId] == null) return 1f;
        int cells = regions[regionId].cellIds.Count;
        return cells >= 20 ? 4.0f : (cells >= 3 ? 2.2f : 1.0f);
    }
    Texture2D hexRegionColors;
    Color32[] hexColorPixels;
    RenderTexture hexMinimap;
    Material hexMinimapMaterial;
    bool hexColorsDirty;

    bool InitializeHexWorld()
    {
        if (!UsesHexWorld) return false;
        if (!hexWorld.Initialize()) { Debug.LogError("[HexWorld] Ana sahne haritası başlatılamadı.", this); return true; }
        if (mapQuad != null) mapQuad.enabled = false;
        mapQuad = hexWorld.FlatRenderer;
        cam = Camera.main;
        var raster = Resources.Load<TextAsset>("Data/HexWorld/gameplay_id_map");
        if (raster == null) { Debug.LogError("[HexWorld] Gameplay ID raster is missing.", this); return true; }
        byte[] bytes = raster.bytes;
        if (bytes.Length < 4) { Debug.LogError("[HexWorld] Gameplay ID raster is invalid.", this); return true; }
        int width = System.BitConverter.ToUInt16(bytes, 0), height = System.BitConverter.ToUInt16(bytes, 2);
        if (width <= 0 || height <= 0 || bytes.Length != 4 + width * height * 4)
        { Debug.LogError("[HexWorld] Gameplay ID raster dimensions are invalid.", this); return true; }
        idMap = new Texture2D(width, height, TextureFormat.RGBA32, false, true)
            { name = "Hex gameplay IDs", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat };
        var pixels = new byte[bytes.Length - 4];
        System.Buffer.BlockCopy(bytes, 4, pixels, 0, pixels.Length);
        idMap.LoadRawTextureData(pixels); idMap.Apply(false);
        idMapPixels = idMap.GetPixels32();
        LoadProvinces();
        BuildHexPaint();
        ApplyHexMaterial();
        hexWorld.OnRegionSelected += HandleHexSelection;
        hexWorld.OnViewStateChanged += HandleHexViewChanged;
        return true;
    }

    void BuildHexPaint()
    {
        provincePixelIndices.Clear();
        provinceNeighborSets.Clear();
        foreach (ProvinceData province in all) province.pixelCount = 0;
        for (int i = 0; i < idMapPixels.Length; i++)
        {
            int enc = ColorToEnc(idMapPixels[i]);
            if (!enc2prov.TryGetValue(enc, out ProvinceData province)) continue;
            if (!provincePixelIndices.TryGetValue(enc, out var indices))
            { indices = new System.Collections.Generic.List<int>(); provincePixelIndices[enc] = indices; }
            indices.Add(i); province.pixelCount++;
        }
        foreach (ProvinceData province in all)
            provinceNeighborSets[ColorToEnc(province.mapColor)] = new System.Collections.Generic.HashSet<string>(province.neighbors);
        if (paintTex == null)
            paintTex = new Texture2D(idMap.width, idMap.height, TextureFormat.RGBA32, false)
                { name = "Hex gameplay paint", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat };
        paintPixels = new Color32[idMapPixels.Length];
        if (hexRegionColors == null)
        {
            hexColorPixels = new Color32[256 * 256];
            hexRegionColors = new Texture2D(256, 256, TextureFormat.RGBA32, false)
                { name = "Live hex province colors", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        }
        RefreshHexColors();
    }

    void ApplyHexMaterial()
    {
        mat = hexWorld.FlatMaterial;
        if (mat == null) return;
        mat.SetFloat("_GameplayActive", 1);
        mat.SetTexture("_GameRegionColors", hexRegionColors);
        mat.SetTexture("_PaintTex", paintTex);
        ApplyMapModeShader();
        if (modeDataTexture != null) mat.SetTexture(ModeDataId, modeDataTexture);
        RefreshOccupationData();
        hexColorsDirty = true;
    }

    void RefreshHexColors()
    {
        foreach (ProvinceData province in all) RefreshHexProvince(province);
        if (paintTex != null && paintPixels != null)
        { paintTex.SetPixels32(paintPixels); paintTex.Apply(false); }
        RefreshOccupationData();
    }

    void RefreshHexProvince(ProvinceData province)
    {
        if (province == null || hexColorPixels == null) return;
        int encoding = ColorToEnc(province.mapColor);
        if (encoding <= 0 || encoding >= hexColorPixels.Length) return;
        Color32 color = province.displayColor;
        hexColorPixels[encoding] = new Color32(color.r, color.g, color.b, 255);
        if (provincePixelIndices.TryGetValue(encoding, out var indices))
        {
            color.a = GetAlphaForTag(province);
            foreach (int index in indices) paintPixels[index] = color;
        }
        if (province.IsLand)
        {
            byte owner = 0;
            foreach (var country in hexWorld.WorldData.CountryByOwnerIdx.Values)
                if (country.tag == province.DisplayedOwnerTag) { owner = (byte)country.owner_idx; break; }
            int region = encoding - 1;
            if (hexWorld.WorldData.Regions[region].ownerIdx != owner)
                hexWorld.ConquerRegion(region, owner);
        }
        UpdateOccupationData(province);
        hexColorsDirty = true;
    }

    ProvinceData GetHexProvinceAtUv(float u, float v)
    {
        if (v < 0 || v > 1 || hexWorld.WorldData == null) return null;
        int region = hexWorld.WorldData.UvToRegionId(u, v);
        return enc2prov.TryGetValue(region + 1, out ProvinceData province) ? province : null;
    }

    void HandleHexSelection(int region, HexRegionRuntime data)
    {
        if (IsHexFlatView && enc2prov.TryGetValue(region + 1, out ProvinceData province)) SelectProvince(province);
    }

    void HandleHexViewChanged(HexWorldViewState state)
    {
        ResetCameraInputState();
        if (state == HexWorldViewState.FlatMap)
            HandleHexSelection(hexWorld.SelectedRegionId, null);
        UpdateHexPresentation();
    }

    void UpdateHexPresentation()
    {
        StartupPresentationAlpha = StartupUnitPresentationAlpha = IsHexFlatView ? 1f : 0f;
        if (mat == null || hexRegionColors == null) return;
        if (hexColorsDirty)
        {
            hexRegionColors.SetPixels32(hexColorPixels); hexRegionColors.Apply(false);
            if (hexMinimapMaterial == null)
            {
                Shader shader = Shader.Find("Hidden/Hegomonya/HexMinimap");
                if (shader != null) hexMinimapMaterial = new Material(shader);
            }
            if (hexMinimapMaterial != null)
            {
                if (hexMinimap == null)
                {
                    hexMinimap = new RenderTexture(784, 336, 0, RenderTextureFormat.ARGB32)
                        { name = "Hex minimap", filterMode = FilterMode.Bilinear };
                    hexMinimap.Create();
                }
                hexMinimapMaterial.CopyPropertiesFromMaterial(mat);
                RenderTexture previous = RenderTexture.active;
                try { Graphics.Blit(null, hexMinimap, hexMinimapMaterial); }
                finally { RenderTexture.active = previous; }
                mat.SetTexture("_PaintTex", hexMinimap);
            }
            hexColorsDirty = false;
        }
        hexWorld.SyncGameplayPresentation();
    }

    void DisposeHexWorld()
    {
        if (!UsesHexWorld) return;
        hexWorld.OnRegionSelected -= HandleHexSelection;
        hexWorld.OnViewStateChanged -= HandleHexViewChanged;
        if (idMap != null) Destroy(idMap);
        if (paintTex != null) Destroy(paintTex);
        if (hexRegionColors != null) Destroy(hexRegionColors);
        if (hexMinimapMaterial != null) Destroy(hexMinimapMaterial);
        if (hexMinimap != null) { hexMinimap.Release(); Destroy(hexMinimap); }
    }
}
