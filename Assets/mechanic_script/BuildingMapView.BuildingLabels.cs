using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public partial class BuildingMapView
{
    [Header("Bina Modu - Etiket Referansları (isteğe bağlı)")]
    [Tooltip("Bina modunda yalnızca bina ikonları gösterilir. Mevcut bina ikon atlası otomatik kullanılır.")]
    public Sprite armyCampIcon;
    public Sprite farmIcon;
    [InspectorName("Bina Etiketi Kamerası")] public Camera buildingLabelCamera;
    [Min(10f)] [InspectorName("Bina Etiketi İkon Pikseli")] public float buildingLabelIconPixels = 26f;
    [Tooltip("İkonun arkasında hafif bir zemin istersen opaklık ver; 0 tamamen şeffaftır.")]
    public Color buildingLabelBackground = new Color(0f, 0f, 0f, 0f);
    public Color buildingLabelIconTint = Color.white;
    [InspectorName("Uzaklaşınca Bina Etiketini Gizle")] public float buildingLabelHideAboveZoom = 999f;

    sealed class BuildingLabel
    {
        public string provinceId;
        public BuildingKind kind;
        public GameObject root;
        public Image icon;
        public RectTransform rect;
        public int row, rows;
    }
    readonly Dictionary<string, BuildingLabel> buildingLabels = new Dictionary<string, BuildingLabel>();
    readonly HashSet<string> activeBuildingLabels = new HashSet<string>();
    readonly List<string> removedBuildingLabels = new List<string>();
    readonly Dictionary<string, int> provinceBuildingRows = new Dictionary<string, int>();
    Canvas buildingLabelCanvas;
    CanvasGroup buildingLabelGroup;
    bool buildingLabelsDirty = true;
    bool buildingLabelsWereVisible;
    readonly List<Sprite> generatedLabelSprites = new List<Sprite>();
    readonly List<Texture2D> generatedLabelTextures = new List<Texture2D>();

    void UpdateBuildingLabels()
    {
        bool visible = map.CurrentMapMode == MapMode.Buildings && isActiveAndEnabled;
        if (buildingLabelCanvas != null) buildingLabelCanvas.gameObject.SetActive(visible);
        if (!visible) { buildingLabelsWereVisible = false; return; }
        if (buildingLabelCamera == null) buildingLabelCamera = Camera.main;
        if (buildingLabelCamera == null || build == null) return;
        if (buildingLabelCanvas == null) CreateBuildingLabelCanvas();
        if (buildingLabelsDirty || !buildingLabelsWereVisible) RefreshBuildingLabels();
        buildingLabelsWereVisible = true;
        // This thematic mode shows buildings across the entire map, independently
        // of troop vision and detail zoom. Keep the opening presentation fade.
        if(buildingLabelGroup!=null) buildingLabelGroup.alpha = map.StartupUnitPresentationAlpha;
        Camera camera = buildingLabelCamera;
        float iconPixels = Mathf.Max(10f, buildingLabelIconPixels) * Mathf.Max(.1f, buildingIconSizeMultiplier);
        foreach (var label in buildingLabels.Values)
        {
            bool hasSlot = build.TryGetPosition(label.provinceId, label.kind, out var slot, out _);
            Vector3? position = hasSlot
                ? map.GetWorldPositionNearestToCamera(map.mapQuad.transform.TransformPoint(new Vector3(
                    (slot.x + (label.kind == BuildingKind.Port ? slot.shoreOffsetX : 0f) + .5f) / build.MapWidth - .5f,
                    (slot.y + (label.kind == BuildingKind.Port ? slot.shoreOffsetY : 0f) + .5f) / build.MapHeight - .5f, 0f)))
                : map.GetProvinceInteriorLabelPosition(label.provinceId);
            if (!position.HasValue) { label.root.SetActive(false); continue; }
            Vector3 anchor = position.Value - map.mapQuad.transform.forward * .055f;
            Vector3 screen = camera.WorldToScreenPoint(anchor);
            // Only buildings without a baked position retain the province label layout.
            if (!hasSlot) screen.y += ((label.rows - 1) * .5f - label.row) * (iconPixels + 2f);
            Rect viewport = camera.pixelRect;
            bool onScreen = screen.z > 0 &&
                screen.x + iconPixels * .5f >= viewport.xMin && screen.x - iconPixels * .5f <= viewport.xMax &&
                screen.y + iconPixels >= viewport.yMin && screen.y - iconPixels <= viewport.yMax;
            bool labelVisible = onScreen;
            label.root.SetActive(labelVisible);
            if (!labelVisible) continue;
            float worldPerPixel = camera.orthographic
                ? camera.orthographicSize * 2f / Mathf.Max(1, camera.pixelHeight)
                : 2f * screen.z * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad) / Mathf.Max(1, camera.pixelHeight);
            label.rect.position = camera.ScreenToWorldPoint(screen);
            label.rect.rotation = camera.transform.rotation;
            label.rect.sizeDelta = new Vector2(40f, 40f);
            label.rect.localScale = Vector3.one * (worldPerPixel * iconPixels / 40f);
        }
    }

    void CreateBuildingLabelCanvas()
    {
        var go = new GameObject("BuildingModeLabels", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup));
        go.transform.SetParent(transform, false);
        // Use an identity world scale even when the owning bootstrap object is scaled.
        go.transform.localScale = new Vector3(1f / Mathf.Max(.0001f, Mathf.Abs(transform.lossyScale.x)),
            1f / Mathf.Max(.0001f, Mathf.Abs(transform.lossyScale.y)), 1f / Mathf.Max(.0001f, Mathf.Abs(transform.lossyScale.z)));
        buildingLabelCanvas = go.GetComponent<Canvas>();
        buildingLabelCanvas.renderMode = RenderMode.WorldSpace;
        buildingLabelCanvas.worldCamera = buildingLabelCamera;
        buildingLabelCanvas.sortingOrder = 55;
        buildingLabelGroup = go.GetComponent<CanvasGroup>();
        buildingLabelGroup.interactable = false;
        buildingLabelGroup.blocksRaycasts = false;
    }

    void RefreshBuildingLabels()
    {
        buildingLabelsDirty = false;
        activeBuildingLabels.Clear();
        provinceBuildingRows.Clear();
        List<ProvinceBuildingState> states = build.ExportState();
        states.Sort((a, b) => { int province = string.CompareOrdinal(a.provinceId, b.provinceId); return province != 0 ? province : a.kind.CompareTo(b.kind); });
        foreach (var state in states)
        {
            if ((state.level <= 0 && state.remainingTurns <= 0) || map.GetProvince(state.provinceId)?.IsLand != true) continue;
            Sprite icon = ResolveBuildingIcon(state.kind);
            if (icon == null) continue;
            string key = state.provinceId + "/" + state.kind;
            activeBuildingLabels.Add(key);
            if (!buildingLabels.TryGetValue(key, out var label))
            {
                var root = new GameObject(key, typeof(RectTransform), typeof(Image));
                root.transform.SetParent(buildingLabelCanvas.transform, false);
                var background = root.GetComponent<Image>();
                background.color = buildingLabelBackground;
                background.raycastTarget = false;
                var iconObject = new GameObject("BuildingIcon", typeof(RectTransform), typeof(Image));
                iconObject.transform.SetParent(root.transform, false);
                var iconImage = iconObject.GetComponent<Image>();
                iconImage.preserveAspect = true;
                iconImage.raycastTarget = false;
                var iconRect = iconImage.rectTransform;
                iconRect.anchorMin = Vector2.zero;
                iconRect.anchorMax = Vector2.one;
                iconRect.offsetMin = new Vector2(3f, 3f);
                iconRect.offsetMax = new Vector2(-3f, -3f);
                label = new BuildingLabel { provinceId = state.provinceId, kind = state.kind, root = root,
                    rect = root.GetComponent<RectTransform>(), icon = iconImage };
                buildingLabels.Add(key, label);
            }
            provinceBuildingRows.TryGetValue(state.provinceId, out int row);
            label.row = row;
            provinceBuildingRows[state.provinceId] = row + 1;
            label.icon.sprite = icon;
            label.icon.color = buildingLabelIconTint;
        }
        removedBuildingLabels.Clear();
        foreach (var pair in buildingLabels)
        {
            if (!activeBuildingLabels.Contains(pair.Key)) removedBuildingLabels.Add(pair.Key);
            else pair.Value.rows = provinceBuildingRows[pair.Value.provinceId];
        }
        foreach (string key in removedBuildingLabels)
        {
            buildingLabels[key].root.SetActive(false);
            Destroy(buildingLabels[key].root);
            buildingLabels.Remove(key);
        }
    }

    void OnDisable()
    {
        if (buildingLabelCanvas != null) buildingLabelCanvas.gameObject.SetActive(false);
        buildingLabelsWereVisible = false;
    }

    void DisposeBuildingLabels()
    {
        if (buildingLabelCanvas != null) Destroy(buildingLabelCanvas.gameObject);
        buildingLabels.Clear();
        foreach (var sprite in generatedLabelSprites) if (sprite != null) Destroy(sprite);
        foreach (var texture in generatedLabelTextures) if (texture != null) Destroy(texture);
        generatedLabelSprites.Clear();
        generatedLabelTextures.Clear();
    }

    Sprite ResolveBuildingIcon(BuildingKind kind)
    {
        Sprite projectIcon = Resources.Load<Sprite>("Icons/Buildings/" + kind);
        if (projectIcon != null) return projectIcon;
        int atlasIndex = (int)kind;
        if (atlasIndex >= 0 && atlasIndex < sprites.Length && sprites[atlasIndex] != null) return sprites[atlasIndex];
        if (kind == BuildingKind.ArmyCamp && armyCampIcon != null) return armyCampIcon;
        if (kind == BuildingKind.Farm && farmIcon != null) return farmIcon;
        if (kind == BuildingKind.ArmyCamp) return GetGeneratedLabelIcon(kind, new Color32(208, 166, 76, 255));
        if (kind == BuildingKind.Farm) return GetGeneratedLabelIcon(kind, new Color32(91, 166, 83, 255));
        return null;
    }

    Sprite GetGeneratedLabelIcon(BuildingKind kind, Color32 color)
    {
        string name = "GeneratedBuildingIcon_" + kind;
        foreach (var existingSprite in generatedLabelSprites)
            if (existingSprite != null && existingSprite.name == name) return existingSprite;
        const int size = 64;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { name = name, filterMode = FilterMode.Bilinear };
        var pixels = new Color32[size * size];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(0, 0, 0, 0);
        for (int y = 8; y < 56; y++)
            for (int x = 8; x < 56; x++)
            {
                bool draw = kind == BuildingKind.ArmyCamp
                    ? y >= 50 - Mathf.Abs(x - 32) && y <= 54 && x >= 12 && x <= 52
                    : ((x >= 20 && x <= 24) || (x >= 31 && x <= 35) || (x >= 42 && x <= 46)) && y >= 13 && y <= 54;
                if (draw) pixels[y * size + x] = color;
            }
        texture.SetPixels32(pixels); texture.Apply(false, true);
        var generatedSprite = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(.5f, .5f), size);
        generatedSprite.name = name;
        generatedLabelTextures.Add(texture);
        generatedLabelSprites.Add(generatedSprite);
        return generatedSprite;
    }
}
