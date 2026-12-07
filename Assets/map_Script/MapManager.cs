using System.Collections.Generic;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;

// Önemli: Bu sınıfın çalışması için sahnede bir EventSystem bulunmalıdır (UI tıklarını algılamak için).

public partial class MapManager : MonoBehaviour
{
    // Aktif dunya verisi eski map paketini bozmadan MapV2 klasorunden okunur.
    private const string ActiveMapDataFolder = "Data/MapV2";
    private const string LakeMaskResourcePath = "Data/MapV2/lake_mask";
    // ── Singleton ──
    public static MapManager Instance { get; private set; }

    [Header("Textures")]
    public Texture2D idMap;         // Kaynak ID haritası (Eyalet kodlarını içeren)
    [Header("Renderer")]
    public MeshRenderer mapQuad;    // Haritanın çizildiği Quad


    [Header("UI (opsiyonel)")]
    public UnityEngine.UI.Text provinceNameText;
    public UnityEngine.UI.Text provinceInfoText;

    [Header("Gorsel Ayarlar")]

    [Header("Kamera - Zoom")]
    public float zoomSpeed = 1.5f;
    public bool integerZoomSnap = false;
    public float zoomOutPadding = 1.05f;
    [HideInInspector] public bool playStartZoomAnimation = true;
    [HideInInspector] public float startZoomDuration = 1.6f;
    public float startZoomTargetFactor = 0.34f;

    [Header("Kartografik Harita Açılışı (Sınır Çizimi & Renk Canlanması)")]
    [UnityEngine.Serialization.FormerlySerializedAs("playStartCloudReveal")]
    public bool playCartographicIntro = false;
    [Min(1f)]
    [Tooltip("Harita açılış animasyonunun süresi. Etiket hesabını beklemez; kamera ve UI kullanılabilir.")]
    public float cartographicIntroDuration = 7f;
    [Range(0.05f, 0.5f)] public float introColorWaveSoftness = 0.34f;

    // Eski tüketiciler için ad korunur; bu kapı yalnızca etiket hazırlığını açar.
    public bool IsStartupCloudReadyForLabels { get; private set; }
    public float StartupPresentationAlpha { get; private set; } = 1f;
    public float StartupUnitPresentationAlpha { get; private set; } = 1f;
    public bool IsMapMovementEnabled => cam != null && mapQuad != null;

    [Header("Harita Sunum Oranı")]
    [Range(1f, 1.15f)]
    [Tooltip("Harita yüksekliğini genişliğe göre artırır; texture koordinatları değişmez.")]
    public float mapVerticalScale = 1.08f;

    [Header("Harita - Yatay Silindirik Döngü")]
    [Tooltip("Haritayı yatayda sonsuz döndürür; dünya sağ/sol kenarında tekrar birleşir.")]
    public bool horizontalWrapEnabled = true;

    [Header("Görünürlük Ayarlama")]
    [SerializeField, InspectorName("Zoom ve Katman Mesafeleri")]
    private MapVisibilitySettings visibilitySettings = new MapVisibilitySettings();
    public MapVisibilitySettings VisibilitySettings => visibilitySettings;

[Header("Gorsel - Sınırlar")]
    [InspectorName("İç Sınır Kalınlığı")] public float borderWidth = 0.65f;
    [Range(0.5f, 3f)] [InspectorName("Ülke Sınırı Kalınlığı")] public float countryBorderWidth = 1.35f;
    public Color borderColor = Color.black;
    public Color glowColor = Color.yellow;

    [Header("İç Sınır - Zoom")]
    [Range(0f, 1f)]
    [Tooltip("0 = tamamen yakın, 1 = tamamen uzak. İç sınırların solmaya başladığı oran.")]
    [HideInInspector, InspectorName("Sınır Solma Başlangıcı")] public float innerBorderFadeStart = 0.4f;
    [Range(0f, 1f)]
    [Tooltip("0 = tamamen yakın, 1 = tamamen uzak. İç sınırların tamamen gizlendiği oran.")]
    [HideInInspector, InspectorName("Sınırın Tamamen Gizlenme Noktası")] public float innerBorderFadeEnd = 0.8f;
    [Range(0f, 1f)]
    [Tooltip("İç sınırların zoom in durumundaki maksimum opaklığı.")]
    [InspectorName("Yakındaki Sınır Opaklığı")] public float innerBorderMaxAlpha = 0.35f;

    // Kept for serialized scene compatibility; superseded by MapManager.Atmosphere.
    [HideInInspector]
    [Range(0f, 1f)]
    [Tooltip("Zoom oranı: 0 = en yakın, 1 = en uzak. Bulutların görünmeye başladığı değer.")]
    public float cloudFadeStart = 0.55f;
    [HideInInspector]
    [Range(0f, 1f)]
    [Tooltip("Zoom oranı: 0 = en yakın, 1 = en uzak. Bulutların tam yoğunluğa ulaştığı değer.")]
    public float cloudFadeEnd = 0.95f;
    [HideInInspector]
    [Range(0f, 1f)]
    [Tooltip("En uzakta bulutların haritayı kapatma gücü.")]
    public float cloudMaxOpacity = 0.26f;
    [HideInInspector]
    [Range(0f, 1f)]
    [Tooltip("Bulut yoğunluğu ve kalite seviyesi. Düşük cihazlarda 0.25-0.4, güçlü cihazlarda 0.85-1 kullan.")]
    public float cloudDensity = 0.75f;
    [Range(0f, 1f)]
    [Tooltip("Vilayetlerin tıklanabildiği son uzaklık. 0 = yakın, 1 = en uzak; varsayılan bulut başlangıcıyla aynıdır.")]
    public float provinceSelectionMaxZoom = 0.45f;

    private Dictionary<int, ProvinceData> enc2prov = new();
    private Dictionary<string, ProvinceData> id2prov = new();
    private List<ProvinceData> all = new();
    private Texture2D paintTex;
    private Color32[] paintPixels;
    private Dictionary<int, List<int>> provincePixelIndices = new();
    private bool paintDirty = false;
    private const int PaintUploadTileSize = 256;
    private readonly HashSet<int> dirtyPaintTiles = new();
    private Texture2D paintUploadTile;
    private Color32[] paintUploadPixels;
    private Material mat;
    private ProvinceData selected, hovered;
    private float selectionTraceStartTime;
    private bool selectionTraceActive;
    private const float SelectionTraceDuration = 0.270f;
    private static readonly int SelectionTraceProgressId = Shader.PropertyToID("_SelectionTraceProgress");
    private static readonly int SelectionTraceCenterId = Shader.PropertyToID("_SelectionTraceCenter");
    private Camera cam;
    private Vector3 dragOrigin;
    private Vector3 dragStartScreenPos;
    private bool isDragging;
    private bool cameraInputBlockedByUiPress;
    private bool suppressClickThisFrame;
    private string lastOwnedProvinceClickId = "";
    private float lastOwnedProvinceClickTime = -1f;
    private MapMode lastOwnedProvinceClickMapMode = MapMode.Political;
    private Color32[] idMapPixels;
    private Texture2D lakeMask;
    private Color32[] lakeMaskPixels;
    private readonly Dictionary<int, HashSet<string>> provinceNeighborSets = new();
    private Dictionary<string, byte> _tagToAlpha = new Dictionary<string, byte>();
    private byte _nextAlpha = 1;

    private float quadWorldW, quadWorldH, zoomMin, zoomMax;
    private Vector3 baseMapLocalScale;
    private readonly List<GameObject> horizontalWrapObjects = new();
    private readonly List<MeshRenderer> horizontalWrapRenderers = new();
    private bool horizontalWrapTilesInitialized;
    private const float HorizontalWrapDepthOffset = 0.001f;
    private static readonly Color32 BackgroundColor = new Color32(8, 14, 28, 255);
    private const float DragStartThresholdPixels = 6f;
    private const float OwnedProvinceDoubleClickWindow = 0.35f;
    private int lastScreenW, lastScreenH;
    private float lastQuadScaleX, lastQuadScaleY;
    private float lastInnerBorderAlpha = -1f;
    private static readonly int InnerBorderAlphaId = Shader.PropertyToID("_InnerBorderAlpha");
    private static readonly int HorizontalWrapId = Shader.PropertyToID("_HorizontalWrap");
    private static readonly int IntroBorderRevealId = Shader.PropertyToID("_IntroBorderReveal");
    private static readonly int IntroColorProgressId = Shader.PropertyToID("_IntroColorProgress");
    private static readonly int IntroWaveRadiusId = Shader.PropertyToID("_IntroWaveRadius");
    private static readonly int IntroWaveSoftnessId = Shader.PropertyToID("_IntroWaveSoftness");
    private static readonly int IntroPlayerUvId = Shader.PropertyToID("_IntroPlayerUv");
    private static readonly int IntroMapAspectId = Shader.PropertyToID("_IntroMapAspect");
    private bool cartographicIntroActive;
    private Coroutine startupRoutine;
    private Vector2 introPlayerUv = new Vector2(0.5f, 0.5f);
    private bool provinceInteractionBlockedByClouds;
    public bool CanInteractWithProvinces => (!UsesHexWorld || IsHexFlatView) && !cartographicIntroActive && cam != null && mapQuad != null &&
        (CurrentMapMode == MapMode.Diplomatic || CanInteractWithProvinceDetails);
    public bool CanInteractWithProvinceDetails => (!UsesHexWorld || IsHexFlatView) && !cartographicIntroActive && cam != null && mapQuad != null &&
        MapZoomPresentation.ForCamera(cam, mapQuad.transform, VisibilitySettings).InnerBorders *
        Mathf.Clamp01(innerBorderMaxAlpha) * borderColor.a > .001f;

    void Awake()
    {
        ApplyLandscapeScreenOrientation();
        // ── Singleton ──
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
        IsStartupCloudReadyForLabels = !playCartographicIntro;
        StartupPresentationAlpha = playCartographicIntro ? 0f : 1f;
        StartupUnitPresentationAlpha = playCartographicIntro ? 0f : 1f;

        if (InitializeHexWorld()) return;

        if (idMap == null || mapQuad == null)
        {
            IsStartupCloudReadyForLabels = true;
            StartupPresentationAlpha = 1f;
            StartupUnitPresentationAlpha = 1f;
            Debug.LogError("❌ Eksik bileşen: idMap veya mapQuad atanmamış!");
            return;
        }

        baseMapLocalScale = mapQuad.transform.localScale;
        Vector3 presentationScale = baseMapLocalScale;
        presentationScale.y *= Mathf.Clamp(mapVerticalScale, 1f, 1.15f);
        mapQuad.transform.localScale = presentationScale;

        idMap.filterMode = FilterMode.Point;
        idMap.wrapMode = TextureWrapMode.Repeat;
        idMapPixels = idMap.GetPixels32();

        lakeMask = Resources.Load<Texture2D>(LakeMaskResourcePath);
        if (lakeMask != null && lakeMask.isReadable)
        {
            lakeMask.filterMode = FilterMode.Point;
            lakeMask.wrapMode = TextureWrapMode.Repeat;
            lakeMaskPixels = lakeMask.GetPixels32();
        }
        else if (lakeMask != null)
            Debug.LogWarning("Lake mask okunabilir değil; vilayetlerin IsLake verisi kullanılacak.", this);

        LoadProvinces();
        BuildPaintTextureAndFindNeighbors();
        ApplyMaterial();
    }

    void Start()
    {
        // Device Simulator can restore its last portrait profile after domain reload.
        ApplyLandscapeScreenOrientation();
        cam = Camera.main;
        if (UsesHexWorld) { RecalculateCameraLimits(); CompleteCartographicIntro(); UpdateHexPresentation(); return; }
        if (Application.isMobilePlatform)
        {
            QualitySettings.antiAliasing = 0;
            if (cam != null) cam.allowMSAA = false;
        }
        if (mapQuad != null)
        {
            quadWorldW = mapQuad.transform.lossyScale.x;
            quadWorldH = mapQuad.transform.lossyScale.y;
            InitializeHorizontalWrapTiles();
        }

        if (idMap != null && mapQuad != null && mat != null && cam != null)
        {
            RecalculateCameraLimits();
            cam.orthographicSize = zoomMax;
            ClampCameraToMap();

            startupRoutine = StartCoroutine(AnimateStartToPlayerCountry());
        }
        else CompleteCartographicIntro();
    }

    void Update()
    {
        // Switching to Simulator or changing its device replaces the simulated screen
        // without restarting this component. Restore the landscape policy when needed.
        if (UnityEngine.Device.Application.isMobilePlatform &&
            (Screen.orientation == ScreenOrientation.Portrait ||
             Screen.orientation == ScreenOrientation.PortraitUpsideDown ||
             Screen.autorotateToPortrait || Screen.autorotateToPortraitUpsideDown ||
             !Screen.autorotateToLandscapeLeft || !Screen.autorotateToLandscapeRight))
            ApplyLandscapeScreenOrientation();

        if (cam == null || mat == null) return;
        if (UsesHexWorld && !IsHexFlatView) { ResetCameraInputState(); return; }
        if (NewGameUIManager.Instance?.BlocksArmySelectionMapInput == true)
        {
            ResetCameraInputState();
            return;
        }
        RefreshCameraMetricsIfNeeded();
        if (TurnManager.Instance?.IsBattlePlaybackActive == true)
        {
            ResetCameraInputState();
            return;
        }
        suppressClickThisFrame = false;
        bool cameraGestureCaptured = IsMapMovementEnabled && HandleTouchCameraInput();
#if UNITY_EDITOR
        if (IsMapMovementEnabled && !cameraGestureCaptured)
            cameraGestureCaptured = HandleSimulatorCameraZoom();
#endif
        bool peaceSelecting = NewGameUIManager.Instance != null && (NewGameUIManager.Instance.IsPeaceProvinceSelectionActive || NewGameUIManager.Instance.IsDiplomaticDialogOpen);
        if (IsMapMovementEnabled && !cameraGestureCaptured && peaceSelecting)
        {
            bool peaceGestureCaptured = HandlePeaceSelectionInput();
            if (!peaceGestureCaptured)
            {
                HandleZoom();
                HandlePan();
            }
        }
        else if (IsMapMovementEnabled && !cameraGestureCaptured)
        {
            HandleZoom();
            HandlePan();
        }
        if (IsMapMovementEnabled) UpdateSmoothCameraZoom(Time.unscaledDeltaTime);
        else ResetCameraInputState();
        ClampCameraToMap();
        if (IsMapMovementEnabled && !peaceSelecting && !cameraGestureCaptured)
            HandleInput();
        if (UsesHexWorld && cam.orthographicSize >= hexWorld.FlatReturnSize)
            hexWorld.LeaveFlatMapToGlobe();
    }

    static void ApplyLandscapeScreenOrientation()
    {
        if (!UnityEngine.Device.Application.isMobilePlatform) return;

        Screen.autorotateToPortrait = false;
        Screen.autorotateToPortraitUpsideDown = false;
        Screen.autorotateToLandscapeLeft = true;
        Screen.autorotateToLandscapeRight = true;
        // Seed a landscape orientation even when the device starts upright,
        // then let Device Simulator and mobile devices follow either landscape side.
        Screen.orientation = ScreenOrientation.LandscapeRight;
        Screen.orientation = ScreenOrientation.AutoRotation;
    }

    void LateUpdate()
    {
        if (UsesHexWorld) UpdateHexPresentation();
        UpdateSelectionTrace();
        UpdateMapMode();
        UpdateArmySelection();
        if (paintDirty) UploadPaintChanges();
        UploadOccupationData();
        UpdateMapRenderingCaches();

        UpdateShaderZoomLevel();
        UpdateAtmosphere();
        UpdateDiplomaticCities();
    }

    void UpdateShaderZoomLevel()
    {
        if (mat == null || cam == null || Mathf.Approximately(zoomMin, zoomMax)) return;

        var stage=MapZoomPresentation.ForCamera(cam,mapQuad!=null ? mapQuad.transform : null,VisibilitySettings);
        // Normalize the two independent border alphas against their shared tint.
        float borderVisibility=Mathf.Max(stage.Borders,stage.InnerBorders);
        Color stagedBorder=borderColor;
        stagedBorder.a*=borderVisibility;
        mat.SetColor("_BorderColor",stagedBorder);
        mat.SetFloat("_CountryBorderAlpha",borderVisibility>.00001f ? stage.Borders/borderVisibility : 0f);
        float currentAlpha = borderVisibility>.00001f ? Mathf.Clamp01(innerBorderMaxAlpha)*stage.InnerBorders/borderVisibility : 0f;

        if (!Mathf.Approximately(currentAlpha, lastInnerBorderAlpha))
        {
            mat.SetFloat(InnerBorderAlphaId, currentAlpha);
            lastInnerBorderAlpha = currentAlpha;
        }

        bool blockProvinceInteraction = !CanInteractWithProvinces;

        if (blockProvinceInteraction != provinceInteractionBlockedByClouds)
        {
            provinceInteractionBlockedByClouds = blockProvinceInteraction;
            if (blockProvinceInteraction)
            {
                // Açılış sırasında mevcut hover/seçim durumunu da kaldır.
                SetHovered(null);
                if (selected != null) ClearSelection();
            }
        }

    }

    void ApplyCartographicIntroShaderState(float borderReveal, float colorProgress, float waveRadius, Vector2 playerUv)
    {
        if (mat == null) return;
        mat.SetFloat(IntroBorderRevealId, Mathf.Clamp01(borderReveal));
        mat.SetFloat(IntroColorProgressId, Mathf.Clamp01(colorProgress));
        mat.SetFloat(IntroWaveRadiusId, Mathf.Max(0f, waveRadius));
        mat.SetFloat(IntroWaveSoftnessId, Mathf.Clamp(introColorWaveSoftness, 0.05f, 0.5f));
        mat.SetVector(IntroPlayerUvId, new Vector4(playerUv.x, playerUv.y, 0f, 0f));
        mat.SetFloat(IntroMapAspectId, GetIntroMapAspect());
    }

    float GetIntroMapAspect()
    {
        if (mapQuad == null) return 1f;
        return mapQuad.transform.TransformVector(Vector3.right).magnitude /
            Mathf.Max(0.001f, mapQuad.transform.TransformVector(Vector3.up).magnitude);
    }

    void CompleteCartographicIntro()
    {
        cartographicIntroActive = false;
        provinceInteractionBlockedByClouds = false;
        IsStartupCloudReadyForLabels = true;
        StartupPresentationAlpha = 1f;
        StartupUnitPresentationAlpha = 1f;
        ApplyCartographicIntroShaderState(1f, 1f, 2f, introPlayerUv);
        startupRoutine = null;
    }

    void OnDestroy()
    {
        DisposeHexWorld();
        DisposeMapRenderingCaches();
        if (paintUploadTile != null) Destroy(paintUploadTile);
        DisposeAtmosphere();
        DisposeDiplomaticCities();
        DisposeMapModes();
        DisposeArmySelection();
        for (int i = 0; i < horizontalWrapObjects.Count; i++)
        {
            if (horizontalWrapObjects[i] != null)
                Destroy(horizontalWrapObjects[i]);
        }
        horizontalWrapObjects.Clear();
        horizontalWrapRenderers.Clear();
        horizontalWrapTilesInitialized = false;
    }

    void OnDisable()
    {
        renderTileCache?.Bind(mat, false);
        ResetCameraInputState();
        ClearArmyNeighborSelection();
        atmosphere?.Suspend();
        diplomaticCities?.Hide();
        if (startupRoutine != null) StopCoroutine(startupRoutine);
        CompleteCartographicIntro();
    }

    // --- TEMEL HARİTA FONKSİYONLARI ---

    void HandleZoom()
    {
        if (cam == null || Input.touchCount > 0) return;
        if (peaceBrushActive || peaceSelectionGesturePending)
            return;
        if (cameraInputBlockedByUiPress || EventSystem.current?.IsPointerOverGameObject() == true)
            return;

        float scroll = Input.mouseScrollDelta.y;
        if (Mathf.Abs(scroll) < 0.001f) return;
        float exponent = -scroll * Mathf.Log(1.12f) * Mathf.Max(0f, zoomSpeed) / 1.5f;
        QueueCameraZoom(Mathf.Exp(Mathf.Clamp(exponent, -8f, 8f)), Input.mousePosition, false);
    }

    void HandlePan()
    {
        Vector3 pointer = Input.mousePosition;
        if (!CanProjectScreenPoint(pointer))
        {
            ResetCameraInputState();
            // Leaving the simulator while dragging must not resume a stale drag on re-entry.
            cameraInputBlockedByUiPress = Input.GetMouseButton(0);
            suppressClickThisFrame = true;
            return;
        }

        bool pointerOverUi = EventSystem.current?.IsPointerOverGameObject() == true;

        if (Input.GetMouseButtonDown(0))
        {
            cameraInputBlockedByUiPress = pointerOverUi;
            if (cameraInputBlockedByUiPress)
            {
                cameraZoomInitialized = false;
                isDragging = false;
                return;
            }

            dragOrigin = cam.ScreenToWorldPoint(pointer);
            dragStartScreenPos = pointer;
            isDragging = false;
        }

        // Slider/buton üzerinde başlayan basılı tuş hareketi, imleç haritaya
        // taşınsa bile aynı mouse oturumu boyunca kameraya aktarılmamalı.
        if (cameraInputBlockedByUiPress)
        {
            isDragging = false;
            if (Input.GetMouseButtonUp(0))
                cameraInputBlockedByUiPress = false;
            return;
        }

        if (pointerOverUi) return;

        if (Input.GetMouseButton(0))
        {
            if (!isDragging)
            {
                float dragDistance = Vector3.Distance(pointer, dragStartScreenPos);
                if (dragDistance >= DragStartThresholdPixels)
                {
                    isDragging = true;
                    suppressClickThisFrame = true;
                }
            }

            if (isDragging)
                cam.transform.position += (dragOrigin - cam.ScreenToWorldPoint(pointer));
        }

        if (Input.GetMouseButtonUp(0))
        {
            isDragging = false;
            cameraInputBlockedByUiPress = false;
        }
    }

    void RefreshCameraMetricsIfNeeded()
    {
        if (cam == null || mapQuad == null || idMap == null) return;

        Vector3 scale = mapQuad.transform.lossyScale;
        bool changed = Screen.width != lastScreenW
            || Screen.height != lastScreenH
            || !Mathf.Approximately(scale.x, lastQuadScaleX)
            || !Mathf.Approximately(scale.y, lastQuadScaleY);

        if (!changed) return;

        RecalculateCameraLimits();
        cam.orthographicSize = Mathf.Clamp(cam.orthographicSize, zoomMin, zoomMax);
        ResetCameraInputState();
    }

    void RecalculateCameraLimits()
    {
        if (cam == null || mapQuad == null || idMap == null) return;

        Vector3 scale = mapQuad.transform.lossyScale;
        quadWorldW = scale.x;
        quadWorldH = scale.y;
        UpdateHorizontalWrapTilePositions();

        float sizePerN = (Screen.height * quadWorldH) / (2f * idMap.height);
        // Haritanin onceki maksimum zoom seviyesini koru.
        zoomMin = sizePerN / 8f;
        zoomMax = (quadWorldH / 2f) * zoomOutPadding;
        if (UsesHexWorld) { zoomMin = hexWorld.FlatMinSize; zoomMax = hexWorld.FlatMaxSize; }

        lastScreenW = Screen.width;
        lastScreenH = Screen.height;
        lastQuadScaleX = scale.x;
        lastQuadScaleY = scale.y;
    }

    void ClampCameraToMap()
    {
        if (cam == null || mapQuad == null) return;

        float halfHeight = cam.orthographicSize;
        float halfWidth = halfHeight * cam.aspect;
        Vector3 quadCenter = mapQuad.transform.position;

        float minY = quadCenter.y - (quadWorldH * 0.5f) + halfHeight;
        float maxY = quadCenter.y + (quadWorldH * 0.5f) - halfHeight;

        Vector3 pos = cam.transform.position;
        if (horizontalWrapEnabled && quadWorldW > 0.001f)
        {
            // Haritanın tamamı ekrana sığıyorsa tek bir merkez konumu yeterlidir.
            // Daha yakın zoom seviyelerinde kamera X'i bir dünya genişliğinde sarılır.
            if (halfWidth * 2f >= quadWorldW)
                pos.x = quadCenter.x;
            else
                pos.x = WrapWorldXNear(pos.x, quadCenter.x);
        }
        else
        {
            float minX = quadCenter.x - (quadWorldW * 0.5f) + halfWidth;
            float maxX = quadCenter.x + (quadWorldW * 0.5f) - halfWidth;
            pos.x = minX > maxX ? quadCenter.x : Mathf.Clamp(pos.x, minX, maxX);
        }
        pos.y = minY > maxY ? quadCenter.y : Mathf.Clamp(pos.y, minY, maxY);
        cam.transform.position = pos;
    }

    float WrapWorldXNear(float worldX, float referenceX)
    {
        if (!horizontalWrapEnabled || quadWorldW <= 0.001f) return worldX;

        float delta = worldX - referenceX;
        delta -= Mathf.Round(delta / quadWorldW) * quadWorldW;
        return referenceX + delta;
    }

    public Vector3 GetWorldPositionNearestToCamera(Vector3 worldPosition)
    {
        if (cam != null)
            worldPosition.x = WrapWorldXNear(worldPosition.x, cam.transform.position.x);
        return worldPosition;
    }

    void InitializeHorizontalWrapTiles()
    {
        if (horizontalWrapTilesInitialized || !horizontalWrapEnabled || mapQuad == null) return;

        horizontalWrapTilesInitialized = true;
        Transform parent = mapQuad.transform.parent;
        Vector3 right = mapQuad.transform.right;
        float width = mapQuad.transform.lossyScale.x;
        float overlap = GetHorizontalWrapOverlapWorld();

        for (int direction = -1; direction <= 1; direction += 2)
        {
            GameObject clone = Instantiate(mapQuad.gameObject, parent);
            clone.name = mapQuad.gameObject.name + (direction < 0 ? "_WrapLeft" : "_WrapRight");

            MeshCollider cloneCollider = clone.GetComponent<MeshCollider>();
            if (cloneCollider != null) cloneCollider.enabled = false;

            MeshRenderer cloneRenderer = clone.GetComponent<MeshRenderer>();
            if (cloneRenderer == null)
            {
                Destroy(clone);
                continue;
            }

            clone.transform.SetPositionAndRotation(
                mapQuad.transform.position + right * (direction * (width - overlap))
                    + mapQuad.transform.forward * HorizontalWrapDepthOffset,
                mapQuad.transform.rotation);
            clone.transform.localScale = mapQuad.transform.localScale;
            if (mat != null) cloneRenderer.sharedMaterial = mat;

            horizontalWrapObjects.Add(clone);
            horizontalWrapRenderers.Add(cloneRenderer);
        }

        UpdateHorizontalWrapTilePositions();
    }

    void UpdateHorizontalWrapTilePositions()
    {
        if (!horizontalWrapTilesInitialized || mapQuad == null) return;

        Vector3 right = mapQuad.transform.right;
        float overlap = GetHorizontalWrapOverlapWorld();
        for (int i = 0; i < horizontalWrapObjects.Count; i++)
        {
            GameObject tile = horizontalWrapObjects[i];
            if (tile == null) continue;

            int direction = i == 0 ? -1 : 1;
            tile.transform.SetPositionAndRotation(
                mapQuad.transform.position + right * (direction * (quadWorldW - overlap))
                    + mapQuad.transform.forward * HorizontalWrapDepthOffset,
                mapQuad.transform.rotation);
            tile.transform.localScale = mapQuad.transform.localScale;
        }
    }

    float GetHorizontalWrapOverlapWorld()
    {
        if (idMap == null || idMap.width <= 0) return 0.0001f;
        return Mathf.Max(quadWorldW / idMap.width * 2f, 0.0001f);
    }

    void HandleInput()
    {
        if (NewGameUIManager.Instance?.BlocksArmySelectionMapInput == true) return;
        if (NewGameUIManager.Instance != null && (NewGameUIManager.Instance.IsPeaceProvinceSelectionActive || NewGameUIManager.Instance.IsDiplomaticDialogOpen)) return;
        if (EventSystem.current?.IsPointerOverGameObject() == true) return;
        if (!CanInteractWithProvinces)
        {
            // Uzak görünümde her karede ID haritasından vilayet aramayı atla.
            return;
        }

        Vector2 pointer = Input.mousePosition;
        if (!CanProjectScreenPoint(pointer))
        {
            SetHovered(null);
            return;
        }
        ProvinceData p = GetProvinceAtScreen(pointer);

        if (Input.GetMouseButtonUp(0) && !suppressClickThisFrame)
        {
            if (TroopLabelManager.Instance?.TrySelectProvinceAtScreenPoint(pointer) == true) return;
            if (p != null)
                Debug.Log($"[MapV2 Province Click] id={p.id} type={p.type} pixels={p.pixelCount} color={p.color}", this);
            SelectProvince(p);
        }

        SetHovered(p);
    }

    public ProvinceData GetProvinceAtScreen(Vector2 screenPos)
    {
        if (!CanProjectScreenPoint(screenPos) || mapQuad == null || idMap == null || idMapPixels == null) return null;
        Ray ray = cam.ScreenPointToRay(screenPos);
        Plane plane = new Plane(-mapQuad.transform.forward, mapQuad.transform.position);

        if (!plane.Raycast(ray, out float dist)) return null;

        Vector3 hitPoint = ray.GetPoint(dist);
        Vector2 local = mapQuad.transform.InverseTransformPoint(hitPoint);
        if (local.y < -.5f || local.y > .5f ||
            (!horizontalWrapEnabled && (local.x < -.5f || local.x > .5f))) return null;

        float wrappedU = Mathf.Repeat(local.x + 0.5f, 1f);
        if (UsesHexWorld) return GetHexProvinceAtUv(wrappedU, local.y + .5f);
        int px = Mathf.Clamp((int)(wrappedU * idMap.width), 0, idMap.width - 1);
        int py = Mathf.Clamp((int)((local.y + 0.5f) * idMap.height), 0, idMap.height - 1);

        if (IsLakePixel(px, py)) return null;

        // Visual border mode must not change which province a cursor selects.
        // This small CPU-only neighborhood vote runs for picking/hover, while
        // the expensive per-pixel GPU reconstruction can stay disabled.
        int pixelIndex = ProvinceIdSampling.GetPixelIndex(idMapPixels, idMap.width, idMap.height,
            new Vector2(local.x + 0.5f, local.y + 0.5f), horizontalWrapEnabled);
        if (IsLakePixel(pixelIndex % idMap.width, pixelIndex / idMap.width)) return null;
        Color32 pixel = idMapPixels[pixelIndex];
        int enc = pixel.r + pixel.g * 256 + pixel.b * 65536;

        if (enc2prov.TryGetValue(enc, out ProvinceData p))
        {
            if (p.IsLake) return null;
            if (p.IsLand && p.pixelCount > 0 && p.pixelCount < 20)
            {
                Debug.Log($"[MapV2 Tiny Province Ignored] id={p.id} type={p.type} pixels={p.pixelCount}", this);
                return null;
            }
            return p;
        }
        return null;
    }

    bool IsLakePixel(int x, int y)
    {
        if (lakeMask == null || lakeMaskPixels == null || idMap == null) return false;
        // The mask and province ID texture can use different import resolutions.
        int maskX = Mathf.Clamp((int)((x + .5f) * lakeMask.width / idMap.width), 0, lakeMask.width - 1);
        int maskY = Mathf.Clamp((int)((y + .5f) * lakeMask.height / idMap.height), 0, lakeMask.height - 1);
        Color32 c = lakeMaskPixels[maskY * lakeMask.width + maskX];
        return c.g >= 200 && c.r <= 32 && c.b <= 32;
    }

    // --- SEÇİM VE GÖRSELLEŞTİRME ---

    void SelectProvince(ProvinceData p)
    {
        if (NewGameUIManager.Instance?.BlocksArmySelectionMapInput == true) return;
        if (p != null && p.IsLake) return;
        if (NewGameUIManager.Instance != null && (NewGameUIManager.Instance.IsPeaceProvinceSelectionActive || NewGameUIManager.Instance.IsDiplomaticDialogOpen))
        {
            if (p != null) NewGameUIManager.Instance.SelectPeaceProvince(p.id);
            return;
        }
        selected = p;
        if (UsesHexWorld) hexWorld.SelectRegion(p != null ? ColorToEnc(p.mapColor) - 1 : -1, false);
        RefreshArmySelection(p);

        bool isOwnedLand = p != null && p.IsLand && IsPlayerOwnedLand(p);
        bool isOwnedLandDoubleClick = false;
        if (isOwnedLand)
        {
            float now = Time.unscaledTime;
            isOwnedLandDoubleClick = p.id == lastOwnedProvinceClickId
                && CurrentMapMode == lastOwnedProvinceClickMapMode
                && now - lastOwnedProvinceClickTime <= OwnedProvinceDoubleClickWindow;
            lastOwnedProvinceClickId = p.id;
            lastOwnedProvinceClickTime = now;
            lastOwnedProvinceClickMapMode = CurrentMapMode;
        }
        else
        {
            lastOwnedProvinceClickId = "";
            lastOwnedProvinceClickTime = -1f;
        }

        if (p != null)
            NewGameUIManager.Instance?.CloseMapModePanel();

        if (isOwnedLandDoubleClick && CurrentMapMode != MapMode.Political && CurrentMapMode != MapMode.Diplomatic)
            ShowPoliticalMap();

        if (mat == null) return;

        if (p != null)
        {
            Color32 c = (Color32)p.mapColor;
            mat.SetFloat("_SelR", c.r);
            mat.SetFloat("_SelG", c.g);
            mat.SetFloat("_SelB", c.b);
            BeginSelectionTrace(p);

            string safeName = p.DisplayName;
            string safeId = string.IsNullOrEmpty(p.id) ? "Bilinmeyen" : p.id;
            string provinceDisplayName = safeName != "" ? safeName : safeId;

            if (provinceNameText != null)
                provinceNameText.text = provinceDisplayName;

            if (p.hasOwner)
            {
                mat.SetColor("_SelectedCountryColor", p.displayColor);
                string ownerNameDisplay = string.IsNullOrEmpty(p.ownerName) ? "Bilinmeyen Ülke" : p.ownerName;
            }
            else
            {
                mat.SetColor("_SelectedCountryColor", new Color(0, 0, 0, 0));
            }

            // Vilayet seçimini yeni HUD'a ilet (hareket modunu da destekler).
            if (NewGameUIManager.Instance != null && NewGameUIManager.Instance.HasInteractionReferences)
                NewGameUIManager.Instance.OnProvinceClicked(p.id, provinceDisplayName);
        }
        else
        {
            ClearSelection();
        }
    }

    void BeginSelectionTrace(ProvinceData province)
    {
        if (province == null || mat == null || idMap == null) return;
        float u = province.cx > 1f ? province.cx / idMap.width : province.cx;
        float v = province.cy > 1f ? province.cy / idMap.height : province.cy;
        mat.SetVector(SelectionTraceCenterId, new Vector4(Mathf.Clamp01(u), Mathf.Clamp01(v), 0f, 0f));
        mat.SetFloat(SelectionTraceProgressId, 0f);
        selectionTraceStartTime = Time.unscaledTime;
        selectionTraceActive = true;
    }

    void UpdateSelectionTrace()
    {
        if (!selectionTraceActive || mat == null) return;
        float progress = Mathf.Clamp01((Time.unscaledTime - selectionTraceStartTime) / SelectionTraceDuration);
        mat.SetFloat(SelectionTraceProgressId, progress);
        if (progress >= 1f) selectionTraceActive = false;
    }

    bool IsPlayerOwnedLand(ProvinceData province)
    {
        string playerTag = CountryManager.Instance != null ? CountryManager.Instance.PlayerTag : "";

        return province != null && province.IsLand && !string.IsNullOrWhiteSpace(playerTag)
            && string.Equals(province.OwnerTag, playerTag.Trim(), System.StringComparison.OrdinalIgnoreCase);
    }

    void ClearSelection()
    {
        if (NewGameUIManager.Instance != null && NewGameUIManager.Instance.HasInteractionReferences)
            NewGameUIManager.Instance.ClearSelection();
        else
            ClearProvinceSelection();
    }

    public void ClearProvinceSelection()
    {
        selected = null;
        if (UsesHexWorld) hexWorld.SelectRegion(-1, false);
        lastOwnedProvinceClickId = "";
        lastOwnedProvinceClickTime = -1f;
        selectionTraceActive = false;
        ClearArmyNeighborSelection();
        if (mat != null)
        {
            mat.SetFloat(SelectionTraceProgressId, 1f);
            mat.SetFloat("_SelR", -1);
            mat.SetFloat("_SelG", -1);
            mat.SetFloat("_SelB", -1);
            mat.SetColor("_SelectedCountryColor", new Color(0, 0, 0, 0));
        }

        if (provinceNameText != null)
            provinceNameText.text = "";
    }

    void SetHovered(ProvinceData p)
    {
        if (hovered == p) return;
        hovered = p;
        if (UsesHexWorld && mat != null) mat.SetFloat("_HoveredRegionId", p != null ? ColorToEnc(p.mapColor) - 1 : -1);

        if (mat == null) return;

        if (p == null)
        {
            mat.SetFloat("_HovR", -1);
            mat.SetFloat("_HovG", -1);
            mat.SetFloat("_HovB", -1);
            return;
        }

        Color32 c = (Color32)p.mapColor;
        mat.SetFloat("_HovR", c.r);
        mat.SetFloat("_HovG", c.g);
        mat.SetFloat("_HovB", c.b);
    }

    // --- VERİ YÜKLEME VE İŞLEME ---

    void LoadProvinces()
    {
        FinanceWorldRevision.MapChanged();
        enc2prov.Clear();
        id2prov.Clear();
        all.Clear();

        string json = ReadFile("provinces");
        if (string.IsNullOrEmpty(json)) return;

        if (json.TrimStart().StartsWith("[")) json = "{\"provinces\":" + json + "}";
        var list = JsonUtility.FromJson<ProvinceList>(json);
        if (list == null || list.provinces == null)
        {
            Debug.LogError("provinces.json parse edilemedi veya bos.");
            return;
        }
        int colorConflictCount = 0;
        int replacedByPriorityCount = 0;

        foreach (var p in list.provinces)
        {
            if (string.IsNullOrEmpty(p.id) || !ColorUtility.TryParseHtmlString(NormalizeHex(p.color), out Color c)) continue;

            if (string.IsNullOrEmpty(p.core_owner_tag))
                p.core_owner_tag = p.owner_tag;

            p.mapColor = c;
            int enc = ColorToEnc(c);

            if (p.neighbors == null) p.neighbors = new List<string>();

            if (p.IsWater) { p.displayColor = new Color32(21, 38, 66, 255); }
            else { p.displayColor = new Color(0.15f, 0.15f, 0.15f, 1f); }

            if (enc2prov.TryGetValue(enc, out ProvinceData existing))
            {
                colorConflictCount++;

                // Ayni renk iki ID'ye denk gelirse tek aktif kayit tut.
                // Kara vilayet, deniz vilayete karsi onceliklidir.
                bool replace = existing.IsSea && p.IsLand;
                if (replace)
                {
                    enc2prov[enc] = p;
                    id2prov.Remove(existing.id);
                    all.Remove(existing);
                    replacedByPriorityCount++;

                    id2prov[p.id] = p;
                    all.Add(p);
                }

                continue;
            }

            enc2prov[enc] = p;
            if (!id2prov.ContainsKey(p.id)) id2prov[p.id] = p;
            all.Add(p);
        }

    }

    void BuildPaintTextureAndFindNeighbors()
    {
        if (UsesHexWorld) { BuildHexPaint(); return; }
        renderTileCache?.InvalidateAll();
        countryGlowDirty = true;
        FinanceWorldRevision.MapChanged();
        provincePixelIndices.Clear();
        provinceNeighborSets.Clear();
        foreach (var p in all)
        {
            if (p == null) continue;
            p.pixelCount = 0;
            if (p.neighbors == null) p.neighbors = new List<string>();
            else p.neighbors.Clear();
        }

        paintTex = new Texture2D(idMap.width, idMap.height, TextureFormat.RGBA32, false);
        paintTex.filterMode = FilterMode.Point;
        paintTex.wrapMode = TextureWrapMode.Repeat;

        Color32[] px = new Color32[idMapPixels.Length];
        int width = idMap.width;
        int height = idMap.height;

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x;
                Color32 c1 = idMapPixels[index];

                if (c1.a < 128)
                {
                    px[index] = BackgroundColor;
                    continue;
                }

                int enc1 = ColorToEnc(c1);

                if (enc2prov.TryGetValue(enc1, out ProvinceData p1))
                {
                    Color32 col = (Color32)p1.displayColor;
                    col.a = GetAlphaForTag(p1);
                    px[index] = col;
                    p1.pixelCount++;
                    if (!provincePixelIndices.TryGetValue(enc1, out List<int> idxs))
                    {
                        idxs = new List<int>(256);
                        provincePixelIndices[enc1] = idxs;
                    }
                    idxs.Add(index);

                    if (x < width - 1)
                    {
                        Color32 c2 = idMapPixels[index + 1];
                        int enc2 = ColorToEnc(c2);
                        if (enc1 != enc2 && enc2prov.TryGetValue(enc2, out ProvinceData p2))
                            AddNeighbor(p1, p2);
                    }

                    if (y < height - 1)
                    {
                        Color32 c3 = idMapPixels[index + width];
                        int enc3 = ColorToEnc(c3);
                        if (enc1 != enc3 && enc2prov.TryGetValue(enc3, out ProvinceData p3))
                            AddNeighbor(p1, p3);
                    }
                }
                else
                {
                    px[index] = BackgroundColor;
                }
            }
        }

        // Equirectangular dünya haritasında sol ve sağ kenar aynı meridyenin
        // devamıdır; kenardaki vilayetleri de normal 4-komşuluk gibi bağla.
        if (width > 1)
        {
            for (int y = 0; y < height; y++)
            {
                int leftIndex = y * width;
                int rightIndex = leftIndex + width - 1;
                int leftEncoding = ColorToEnc(idMapPixels[leftIndex]);
                int rightEncoding = ColorToEnc(idMapPixels[rightIndex]);
                if (leftEncoding == rightEncoding) continue;

                if (enc2prov.TryGetValue(leftEncoding, out ProvinceData leftProvince) &&
                    enc2prov.TryGetValue(rightEncoding, out ProvinceData rightProvince))
                    AddNeighbor(leftProvince, rightProvince);
            }
        }

        foreach (var p in all)
        {
            if (p == null) continue;

            int enc = ColorToEnc(p.mapColor);
            if (!provinceNeighborSets.TryGetValue(enc, out HashSet<string> neighbors) || neighbors == null || neighbors.Count == 0)
                continue;

            p.neighbors.AddRange(neighbors);
        }

        paintPixels = px;
        paintTex.SetPixels32(paintPixels);
        paintTex.Apply(false);
        paintDirty = false;
        dirtyPaintTiles.Clear();
    }

    void AddNeighbor(ProvinceData p1, ProvinceData p2)
    {
        if (p1 == null || p2 == null) return;
        int enc1 = ColorToEnc(p1.mapColor);
        int enc2 = ColorToEnc(p2.mapColor);

        if (!provinceNeighborSets.TryGetValue(enc1, out HashSet<string> n1))
        {
            n1 = new HashSet<string>();
            provinceNeighborSets[enc1] = n1;
        }
        n1.Add(p2.id);

        if (!provinceNeighborSets.TryGetValue(enc2, out HashSet<string> n2))
        {
            n2 = new HashSet<string>();
            provinceNeighborSets[enc2] = n2;
        }
        n2.Add(p1.id);
    }

    void ApplyMaterial()
    {
        if (UsesHexWorld) { ApplyHexMaterial(); return; }
        mat = mapQuad.material;
        ApplyMapModeShader();
        mat.SetTexture("_IdMap", idMap);
        mat.SetTexture("_PaintTex", paintTex);
        RefreshOccupationData();
        mat.SetFloat(HorizontalWrapId, horizontalWrapEnabled ? 1f : 0f);
        SetMaterialTextureWrap("_IdMap");
        SetMaterialTextureWrap("_PaintTex");
        SetMaterialTextureWrap("_WaterTex");
        SetMaterialTextureWrap("_ReliefTex");
        SetMaterialTextureWrap("_LakeMask");
        if (lakeMask != null) mat.SetTexture("_LakeMask", lakeMask);
        mat.SetFloat("_BorderWidth", borderWidth);
        mat.SetFloat("_CountryBorderWidth", countryBorderWidth);
        mat.SetColor("_BorderColor", borderColor);
        mat.SetColor("_GlowColor", glowColor);
        float initialReveal = playCartographicIntro ? 0f : 1f;
        ApplyCartographicIntroShaderState(initialReveal, initialReveal, initialReveal * 2f, introPlayerUv);
        lastInnerBorderAlpha = -1f;

        mat.SetFloat("_SelR", -1); mat.SetFloat("_SelG", -1); mat.SetFloat("_SelB", -1);
        mat.SetFloat(SelectionTraceProgressId, 1f);
        mat.SetVector(SelectionTraceCenterId, new Vector4(.5f, .5f, 0f, 0f));
        mat.SetFloat("_HovR", -1); mat.SetFloat("_HovG", -1); mat.SetFloat("_HovB", -1);
        mat.SetColor("_SelectedCountryColor", new Color(0, 0, 0, 0));

        for (int i = 0; i < horizontalWrapRenderers.Count; i++)
            if (horizontalWrapRenderers[i] != null)
                horizontalWrapRenderers[i].sharedMaterial = mat;
    }

    void SetMaterialTextureWrap(string propertyName)
    {
        Texture texture = mat != null ? mat.GetTexture(propertyName) : null;
        if (texture != null) texture.wrapMode = TextureWrapMode.Repeat;
    }

    // --- YARDIMCI METOTLAR ---

    public byte GetAlphaForTag(ProvinceData p)
    {
        if (p == null || p.IsSea) return 0;

        string tag = CountryManager.Instance != null
            ? CountryManager.Instance.GetProvincePresentationController(p) : p.DisplayedOwnerTag;
        if (string.IsNullOrEmpty(tag)) return 0;

        if (!_tagToAlpha.TryGetValue(tag, out byte alpha))
        {
            alpha = _nextAlpha++;
            // 255 controller'dan sonra tekrar 1'e don; mevcut haritada bu sinira ulasilmaz.
            if (_nextAlpha == 0) _nextAlpha = 1;
            _tagToAlpha[tag] = alpha;
        }

        return alpha;
    }

    static int ColorToEnc(Color c) => Mathf.RoundToInt(c.r * 255f) + Mathf.RoundToInt(c.g * 255f) * 256 + Mathf.RoundToInt(c.b * 255f) * 65536;
    static int ColorToEnc(Color32 c) => c.r + c.g * 256 + c.b * 65536;

    static string NormalizeHex(string h)
    {
        if (string.IsNullOrEmpty(h)) return "#808080";
        h = h.Trim();
        if (!h.StartsWith("#")) h = "#" + h;
        if (h.Length == 4)
            return "#" + h[1] + h[1] + h[2] + h[2] + h[3] + h[3];
        return h;
    }

    string ReadFile(string f)
    {
        if (UsesHexWorld && f == "provinces") return Resources.Load<TextAsset>("Data/HexWorld/gameplay_provinces")?.text;
        var a = Resources.Load<TextAsset>($"{ActiveMapDataFolder}/{f}");
#if !UNITY_EDITOR
        // Oyuncu build'inde S ile kaydedilen düzenlemeler paketlenmiş Resources
        // dosyasının üzerine yazılamadığı için kalıcı kullanıcı kopyasından okunur.
        if (f == "provinces")
        {
            string overridePath = Path.Combine(Application.persistentDataPath, "MapV2", "provinces.json");
            if (File.Exists(overridePath) && a != null)
            {
                try
                {
                    string savedJson = File.ReadAllText(overridePath);
                    string wrapped = savedJson.TrimStart().StartsWith("[") ? "{\"provinces\":" + savedJson + "}" : savedJson;
                    var saved = JsonUtility.FromJson<ProvinceList>(wrapped);
                    var packaged = JsonUtility.FromJson<ProvinceList>(a.text);
                    var expected = new Dictionary<string, int>();
                    foreach (ProvinceData province in packaged.provinces)
                    {
                        if (!ColorUtility.TryParseHtmlString(NormalizeHex(province.color), out Color color))
                            throw new InvalidDataException("Paketlenmis vilayet rengi gecersiz.");
                        expected.Add(province.id, ColorToEnc(color));
                    }
                    bool matches = saved != null && saved.provinces != null && saved.provinces.Count == expected.Count;
                    if (matches)
                        foreach (ProvinceData province in saved.provinces)
                        {
                            if (province == null || !expected.TryGetValue(province.id, out int enc) ||
                                !ColorUtility.TryParseHtmlString(NormalizeHex(province.color), out Color color) ||
                                enc != ColorToEnc(color))
                            { matches = false; break; }
                            expected.Remove(province.id);
                        }
                    if (matches && expected.Count == 0) return savedJson;
                    Debug.LogWarning("[MapManager] Eski vilayet duzeniyle kaydedilmis harita kopyasi atlandi; guncel paket kullaniliyor.");
                }
                catch (System.Exception error)
                {
                    Debug.LogWarning("[MapManager] Harita kopyasi okunamadi; guncel paket kullaniliyor: " + error.Message);
                }
            }
        }
#endif
        return a != null ? a.text : null;
    }

    // --- PUBLIC API ---

    public List<ProvinceData> GetAllProvinces() => all;
    public ProvinceData GetProvince(string id) => id2prov.TryGetValue(id, out ProvinceData p) ? p : null;

    public string GetProvinceIdByColor(Color32 color)
    {
        int enc = ColorToEnc(color);
        return enc2prov.TryGetValue(enc, out ProvinceData p) ? p.id : null;
    }

    public ProvinceData GetProvinceAtUV(float u, float v)
    {
        if (UsesHexWorld) return GetHexProvinceAtUv(u, v);
        if (idMap == null || idMapPixels == null) return null;
        int width = idMap.width, height = idMap.height;
        float wrappedU = Mathf.Repeat(u, 1f);
        int px = Mathf.Clamp(Mathf.RoundToInt(wrappedU * (width - 1)), 0, width - 1);
        int py = Mathf.Clamp(Mathf.RoundToInt(v * (height - 1)), 0, height - 1);
        Color32 col = idMapPixels[py * width + px];
        int enc = ColorToEnc(col);
        return enc2prov.TryGetValue(enc, out ProvinceData p) ? p : null;
    }

    public ProvinceData GetProvinceAtIdMapPixel(int x, int y)
    {
        if (idMap == null || idMapPixels == null) return null;
        x = Mathf.Clamp(x, 0, idMap.width - 1);
        y = Mathf.Clamp(y, 0, idMap.height - 1);
        int enc = ColorToEnc(idMapPixels[y * idMap.width + x]);
        return enc2prov.TryGetValue(enc, out ProvinceData p) ? p : null;
    }

    public void RebuildPaintAll()
    {
        BuildPaintTextureAndFindNeighbors();
        ApplyMaterial();
    }

    public void RefreshPaintColors()
    {
        if (UsesHexWorld) { RefreshHexColors(); return; }
        renderTileCache?.InvalidateAll();
        countryGlowDirty = true;
        if (paintTex == null || paintPixels == null || provincePixelIndices.Count == 0)
        {
            RebuildPaintAll();
            return;
        }

        foreach (ProvinceData province in all)
        {
            if (province == null || !provincePixelIndices.TryGetValue(ColorToEnc(province.mapColor), out List<int> indices))
                continue;

            Color32 color = (Color32)province.displayColor;
            color.a = GetAlphaForTag(province);
            for (int i = 0; i < indices.Count; i++)
                paintPixels[indices[i]] = color;
        }

        paintTex.SetPixels32(paintPixels);
        paintTex.Apply(false);
        RefreshOccupationData();
        paintDirty = false;
        dirtyPaintTiles.Clear();
    }

    public void RepaintProvince(ProvinceData p) { RebuildPaintAll(); }

    /// <summary>
    /// Sadece tek bir vilayetin goruntu rengini gunceller.
    /// Fetih gecislerinde tum haritayi rebuild etmeden akici animasyon verir.
    /// </summary>
    public void RepaintProvinceFast(ProvinceData p, bool applyNow = false)
    {
        if (UsesHexWorld) { RefreshHexProvince(p); return; }
        if (p == null || idMapPixels == null || paintPixels == null || paintTex == null)
        {
            RebuildPaintAll();
            return;
        }

        int enc = ColorToEnc(p.mapColor);
        Color32 col = (Color32)p.displayColor;
        col.a = GetAlphaForTag(p);
        UpdateOccupationData(p);
        int width = paintTex.width;
        int tileColumns = (width + PaintUploadTileSize - 1) / PaintUploadTileSize;
        if (provincePixelIndices.TryGetValue(enc, out List<int> idxs))
        {
            for (int i = 0; i < idxs.Count; i++)
                SetPaintPixel(idxs[i], col, width, tileColumns);
        }
        else
        {
            // Guvenli fallback
            for (int i = 0; i < idMapPixels.Length; i++)
                if (ColorToEnc(idMapPixels[i]) == enc)
                    SetPaintPixel(i, col, width, tileColumns);
        }

        paintDirty = dirtyPaintTiles.Count > 0;
        if (applyNow && paintDirty) UploadPaintChanges();
        if (applyNow) UploadOccupationData();
    }

    void SetPaintPixel(int index, Color32 color, int width, int tileColumns)
    {
        Color32 previous = paintPixels[index];
        if (previous.r == color.r && previous.g == color.g && previous.b == color.b && previous.a == color.a) return;
        if (previous.a != color.a) countryGlowDirty = true;
        paintPixels[index] = color;
        int x = index % width;
        int y = index / width;
        dirtyPaintTiles.Add(y / PaintUploadTileSize * tileColumns + x / PaintUploadTileSize);
    }

    void UploadPaintChanges()
    {
        if (paintTex == null || paintPixels == null) return;
        int dirtyColumns = (paintTex.width + PaintUploadTileSize - 1) / PaintUploadTileSize;
        foreach (int tile in dirtyPaintTiles)
            InvalidateRenderTilesForPixels(tile % dirtyColumns * PaintUploadTileSize,
                tile / dirtyColumns * PaintUploadTileSize, PaintUploadTileSize, PaintUploadTileSize);
        if ((SystemInfo.copyTextureSupport & UnityEngine.Rendering.CopyTextureSupport.Basic) == 0)
        {
            // Full uploads always replace the complete CPU copy before Apply.
            paintTex.SetPixels32(paintPixels);
            paintTex.Apply(false);
        }
        else
        {
            if (paintUploadTile == null)
            {
                paintUploadTile = new Texture2D(PaintUploadTileSize, PaintUploadTileSize, TextureFormat.RGBA32, false);
                paintUploadPixels = new Color32[PaintUploadTileSize * PaintUploadTileSize];
            }
            int tileColumns = (paintTex.width + PaintUploadTileSize - 1) / PaintUploadTileSize;
            foreach (int tile in dirtyPaintTiles)
            {
                int x = tile % tileColumns * PaintUploadTileSize;
                int y = tile / tileColumns * PaintUploadTileSize;
                int width = Mathf.Min(PaintUploadTileSize, paintTex.width - x);
                int height = Mathf.Min(PaintUploadTileSize, paintTex.height - y);
                for (int row = 0; row < height; row++)
                    System.Array.Copy(paintPixels, (y + row) * paintTex.width + x,
                        paintUploadPixels, row * PaintUploadTileSize, width);
                // Only the small staging texture is uploaded, never the entire map.
                paintUploadTile.SetPixels32(paintUploadPixels);
                paintUploadTile.Apply(false);
                Graphics.CopyTexture(paintUploadTile, 0, 0, 0, 0, width, height, paintTex, 0, 0, x, y);
            }
        }
        dirtyPaintTiles.Clear();
        paintDirty = false;
    }

    /// <summary>
    /// Fetih gibi anlarda tiklama secim tintini temizlemek icin kullanilir.
    /// </summary>
    public void ClearSelectionTint()
    {
        if (UsesHexWorld) hexWorld.SelectRegion(-1, false);
        ClearArmyNeighborSelection();
        if (mat == null) return;
        mat.SetFloat("_SelR", -1);
        mat.SetFloat("_SelG", -1);
        mat.SetFloat("_SelB", -1);
        mat.SetColor("_SelectedCountryColor", new Color(0, 0, 0, 0));
    }

    /// <summary>
    /// Vilayetin JSON'daki cx/cy (UV) değerlerini dünya koordinatına çevirir.
    /// MapArrowDrawer ok çizmek için bunu kullanır.
    /// </summary>
    public Vector3? GetProvinceWorldCenter(string provinceId)
    {
        if (!id2prov.TryGetValue(provinceId, out ProvinceData pd)) return null;
        if (mapQuad == null) return null;

        // cx, cy verisi bazen 0..1 UV, bazen piksel koordinatıdır.
        float u = pd.cx;
        float v = pd.cy;
        if (idMap != null)
        {
            if (u > 1f) u /= idMap.width;
            if (v > 1f) v /= idMap.height;
        }

        Transform t = mapQuad.transform;
        // Quad local uzayi zaten -0.5..0.5 araligindadir.
        // Burada scale'i tekrar carpmiyoruz; TransformPoint bunu zaten uygular.
        Vector3 localPos = new Vector3(u - 0.5f, v - 0.5f, 0f);
        return GetWorldPositionNearestToCamera(t.TransformPoint(localPos));
    }

    IEnumerator AnimateStartToPlayerCountry()
    {
        var cm = CountryManager.Instance;
        Vector3 target = mapQuad.transform.position;
        if (cm != null && !string.IsNullOrEmpty(cm.PlayerTag))
        {
            cm.EnsureCountryDataLoaded();
            // Başkent siyasi dalganın kaynağıdır; eksik veride ülke merkezi kullanılır.
            Vector3? capital = GetProvinceWorldCenter(cm.GetCapitalProvinceId(cm.PlayerTag));
            if (capital.HasValue) target = capital.Value;
            else if (TryGetCountryWorldCenterByBounds(cm.PlayerTag, out Vector3 center)) target = center;
        }
        Vector3 local = mapQuad.transform.InverseTransformPoint(target);
        introPlayerUv = new Vector2(horizontalWrapEnabled ? Mathf.Repeat(local.x + 0.5f, 1f)
            : Mathf.Clamp01(local.x + 0.5f), Mathf.Clamp01(local.y + 0.5f));
        cam.transform.position = new Vector3(target.x, target.y, cam.transform.position.z);
        cam.orthographicSize = Mathf.Clamp(zoomMax * Mathf.Clamp01(startZoomTargetFactor), zoomMin, zoomMax);
        ClampCameraToMap();

        if (!playCartographicIntro)
        {
            CompleteCartographicIntro();
            yield break;
        }

        cartographicIntroActive = true;
        provinceInteractionBlockedByClouds = true;
        IsStartupCloudReadyForLabels = false;
        StartupPresentationAlpha = 0f;
        StartupUnitPresentationAlpha = 1f;
        ApplyCartographicIntroShaderState(0f, 0f, 0f, introPlayerUv);
        float end = Mathf.Max(0.1f, cartographicIntroDuration);
        float borderStart = Mathf.Min(0.1f, end * 0.02f);
        float borderDuration = end - borderStart;
        float waveStart = borderStart;
        float waveDuration = borderDuration;
        // Etiketler sınırlar çizilirken hazırlanır; açılışta görünmez kalır.
        // Oyuncu açılıştan sonra zoom out yaptığında normal yumuşak zoom eşiği devreye girer.
        float dx = GetIntroMapAspect() * (horizontalWrapEnabled ? 0.5f : Mathf.Max(introPlayerUv.x, 1f - introPlayerUv.x));
        float dy = Mathf.Max(introPlayerUv.y, 1f - introPlayerUv.y);
        float finalRadius = Mathf.Sqrt(dx * dx + dy * dy) + Mathf.Clamp(introColorWaveSoftness, 0.05f, 0.5f);
        float elapsed = 0f;
        // Label work continues independently; the opening never waits for it.
        while (elapsed < end && playCartographicIntro)
        {
            float timeProgress = Mathf.SmoothStep(0f, 1f,
                Mathf.Clamp01((elapsed - waveStart) / waveDuration));
            ApplyCartographicIntroShaderState(timeProgress, timeProgress,
                finalRadius * timeProgress, introPlayerUv);
            IsStartupCloudReadyForLabels = elapsed >= borderStart;
            StartupPresentationAlpha = 0f;
            yield return null;
            // Uzun shader/import veya Editor yükleme karesi tüm geçişi atlatmasın.
            elapsed += Mathf.Min(Time.unscaledDeltaTime, 0.05f);
        }

        ApplyCartographicIntroShaderState(1f, 1f, finalRadius, introPlayerUv);
        CompleteCartographicIntro();
    }

    bool TryGetCountryWorldCenterByBounds(string ownerTag, out Vector3 centerWorld)
    {
        centerWorld = Vector3.zero;
        if (mapQuad == null || string.IsNullOrEmpty(ownerTag)) return false;

        float x0 = float.MaxValue, y0 = float.MaxValue;
        float x1 = float.MinValue, y1 = float.MinValue;
        bool found = false;

        foreach (var p in all)
        {
            if (p == null || p.IsSea || p.OwnerTag != ownerTag) continue;
            if (p.min_x < x0) x0 = p.min_x;
            if (p.min_y < y0) y0 = p.min_y;
            if (p.max_x > x1) x1 = p.max_x;
            if (p.max_y > y1) y1 = p.max_y;
            found = true;
        }

        if (!found) return false;

        float cx = (x0 + x1) * 0.5f;
        float cy = (y0 + y1) * 0.5f;
        Transform t = mapQuad.transform;
        // Hafif yukarı ofset: merkez hissini artırır, UI'nin altında kalmayı azaltır.
        centerWorld = t.position + new Vector3((cx - 0.5f) * t.lossyScale.x, ((cy - 0.5f) * t.lossyScale.y) + (t.lossyScale.y * 0.03f), 0f);
        return true;
    }
}
