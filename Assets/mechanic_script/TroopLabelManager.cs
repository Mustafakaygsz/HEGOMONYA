using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Unity.Profiling;

/// <summary>
/// Her vilayetin üstünde asker sayısı etiketi gösterir.
///
/// KURULUM:
/// 1. Sahnede boş GameObject oluştur → "TroopLabel" adını ver
/// 2. Bu script'i ekle
/// 3. Inspector'dan Map Quad ve Cam ata
///
/// ZOOM DAVRANIŞI:
/// - Label ekranda HER ZAMAN aynı piksel boyutunda görünür
///   (orthographicSize ile scale çarpılır → zoom out'ta world'de büyür)
/// - hideAboveZoom üstünde (çok uzak) → kaybolur
/// - hideBelowZoom altında (çok yakın) → kaybolur
/// </summary>
public partial class TroopLabelManager : MonoBehaviour
{
    static readonly ProfilerMarker VisibilityRefreshMarker = new ProfilerMarker("Hegomonya.TroopVisibility");
    const int MaxInactiveLabelPoolSize = 256;
    public static TroopLabelManager Instance { get; private set; }

    [Header("Referanslar")]
    public MeshRenderer mapQuad;
    public Camera cam;

    [Header("Etiket Görünüm")]
    [Tooltip("Ekranda hedef piksel yüksekliği (örn: 24 piksel)")]
    [InspectorName("Etiket Piksel Yüksekliği")] public float targetPixelHeight = 24f;

    [Tooltip("Bu zoom üstünde (çok uzakta) etiket kaybolur")]
    [InspectorName("Uzaklaşınca Gizleme Sınırı")] public float hideAboveZoom = 999f;

    [Tooltip("Bu zoom altında (çok yakında) etiket kaybolur")]
    [InspectorName("Yakınlaşınca Gizleme Sınırı")] public float hideBelowZoom = 0f;

    [Tooltip("Arka plan rengi")]
    public Color bgColor = new Color(0.05f, 0.05f, 0.05f, 0.72f);

    [Tooltip("Yazı rengi")]
    public Color textColor = Color.white;

    [Tooltip("Prefix ikonu — boş bırakılabilir")]
    public string prefix = "?";

    [Header("Label Boyutu")]
    [Tooltip("Yazı ile label kenarları arasındaki yatay boşluk")]
    public float labelPaddingX = 16f;

    [Tooltip("Yazı ile label kenarları arasındaki dikey boşluk")]
    public float labelPaddingY = 10f;

    [Tooltip("Bayrak ile yazı arasındaki boşluk")]
    public float labelGap = 8f;

    [Tooltip("Bayrak boyutu")]
    public Vector2 flagSize = new Vector2(112f, 72f);

    [Tooltip("Bayrağın gerçek çizim boyutunu çarpan ile büyütür")]
    public float flagScaleMultiplier = 1.8f;

    [Tooltip("Label için minimum genişlik/yükseklik")]
    public Vector2 minLabelSize = new Vector2(120f, 48f);


    // ── İç yapı ──
    private Canvas _worldCanvas;
    private CanvasGroup _startupCanvasGroup;
    private struct LabelRefs
    {
        public GameObject root;
        public RectTransform bgRect;
        public GameObject flagRoot;
        public RectTransform flagRect;
        public Image flagImage;
        public Image unitTypeImage;
        public Image experienceImage;
        public Text text;
        public RectTransform textRect;
        public UnitIconView unit;
    }

    private struct SeaLabelLayout
    {
        public string provinceId;
        public int row;
        public int rowCount;
    }

    private readonly Dictionary<string, LabelRefs> _labels = new();
    private readonly Dictionary<string, LabelRefs> _inactiveLabelPool = new();
    private readonly Dictionary<string, HashSet<string>> _labelsByProvince = new();
    private readonly List<LabelRefs> _visibleUnitLabels = new();
    private readonly List<string> _visibleDirtyScratch = new();
    private readonly List<ArmyManager.LandTroopStack> _landStackScratch = new();
    private readonly HashSet<string> _landLabelKeepScratch = new();
    private readonly List<string> _landLabelRemovalScratch = new();
    private readonly HashSet<string> _validProvinceIdsScratch = new();
    private readonly List<string> _staleLabelKeysScratch = new();
    [Header("Toplu etiket yenileme bütçesi")]
    [Min(1)] public int maxNewLabelsPerFrame = 24;
    [Min(1)] public int maxLabelRefreshesPerFrame = 96;
    private int _creationFrame = -1, _createdThisFrame;
    private int _refreshFrame = -1, _refreshedThisFrame;
    private readonly Dictionary<string, string> _labelOwnerTags = new();
    private readonly Dictionary<string, string> _labelProvinceIds = new();
    private readonly Dictionary<string, SeaLabelLayout> _seaLabelLayouts = new();
    private readonly Dictionary<string, (int amount, int tier)> _recruitPreviewAmounts = new();
    private bool refreshingProductionLabels;
    private Font _labelFont;
    private float _quadW, _quadH;
    private bool _initialized = false;
    private float _lastZoom = -1f;
    private Vector3 _lastCameraPosition;
    private bool _lastVisible = true;
    private float _nextVisibilityRefreshTime;
    private bool _fullRefreshPending;
    private readonly HashSet<string> _dirtyProvinceIds = new();
    private readonly HashSet<string> _deferredProvinceIds = new();
    private HashSet<string>[] _deferredByChunk;
    private readonly Dictionary<string, int> _deferredChunkMap = new();
    private readonly List<int> _visibleDeferredChunks = new(MapViewportChunks.TotalChunks);
    private readonly List<string> _labelRemovalScratch = new();
    private Quaternion _lastCameraRotation;
    private int _lastScreenHeight;
    private int _lastViewportHeight;
    private string _lastPlayerTag;
    private bool _lastSpectatorMode;
    private float _lastStartupAlpha = -1f;
    private static readonly List<string> EmptyProvinceNeighbors = new List<string>();
    private bool _troopLabelsMapModeVisible = true;

    private const float SCREEN_CULL_PADDING = 0.06f;
    private const float VISIBILITY_REFRESH_INTERVAL = 0.10f;

    // Canvas içindeki Text fontSize (büyük tut, scale ile küçülteceğiz)
    private const int CANVAS_FONT_SIZE = 80;
    // Canvas RectTransform birim boyutu (Text ve BG bu kadar units)
    private const float CANVAS_UNIT_W = 400f;
    private const float CANVAS_UNIT_H = 120f;
    static readonly Sprite[] LabelUnitTypeSprites = new Sprite[2];

    public static Sprite LabelUnitTypeSprite(bool ship, bool transport)
    {
        if (!ship) return null;
        int index = ship && !transport ? 1 : 0;
        if (LabelUnitTypeSprites[index] == null)
            LabelUnitTypeSprites[index] = Resources.Load<Sprite>("Icons/UnitTypes/" + (index == 1 ? "Navy" : "Army"));
        return LabelUnitTypeSprites[index];
    }

    // ── Unity ──
    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    void Start()
    {
        MapManager map = MapManager.Instance;
        if (map != null && (map.UsesHexWorld || mapQuad == null))
            mapQuad = map.mapQuad;
        if (cam == null) cam = Camera.main;

        if (mapQuad == null || cam == null)
        {
            Debug.LogError("[TroopLabelManager] mapQuad veya cam atanamadı!");
            return;
        }

        _quadW = mapQuad.transform.lossyScale.x;
        _quadH = mapQuad.transform.lossyScale.y;
        _labelFont = ResolveLabelFont();

        CreateWorldCanvas();
        InitializeUnitVisuals();
        _initialized = true;

        StartCoroutine(ForceRefreshLabelsRoutine());
    }

    void OnEnable()
    {
        ArmyManager.OnTroopsRecruited += OnTroopsChanged;
        ArmyManager.OnTroopsDisbanded += OnTroopsChanged;
        ArmyManager.OnTroopsQueued += OnTroopsQueued;
        ArmyManager.OnTroopsMoved += OnTroopsMoved;
        ArmyManager.OnProvinceConquered += OnProvinceConquered;
        DiplomacyManager.OnWarDeclared += OnWarStateChanged;
        DiplomacyManager.OnPeaceMade += OnWarStateChanged;
        ArmyManager.OnArmyMovementResolved += OnArmyVisualMovement;
        ArmyManager.OnCombatResolved += OnUnitCombat;
        ArmyManager.OnUndefendedAttackResolved += OnUnitCombat;
        if (_initialized)
        {
            _worldCanvas.gameObject.SetActive(ShouldShowTroopLabels());
            RefreshAllLabels();
        }
    }

    void OnDisable()
    {
        ArmyManager.OnTroopsRecruited -= OnTroopsChanged;
        ArmyManager.OnTroopsDisbanded -= OnTroopsChanged;
        ArmyManager.OnTroopsQueued -= OnTroopsQueued;
        ArmyManager.OnTroopsMoved -= OnTroopsMoved;
        ArmyManager.OnProvinceConquered -= OnProvinceConquered;
        DiplomacyManager.OnWarDeclared -= OnWarStateChanged;
        DiplomacyManager.OnPeaceMade -= OnWarStateChanged;
        ArmyManager.OnArmyMovementResolved -= OnArmyVisualMovement;
        ArmyManager.OnCombatResolved -= OnUnitCombat;
        ArmyManager.OnUndefendedAttackResolved -= OnUnitCombat;
        EndBattleReplay();
        ClearArmyTransitVisuals(refreshSources: false);
        _unitPulses.Clear();
        foreach (var entry in _labels)
            if (entry.Value.unit != null) ResetUnitPose(entry.Value.unit);
        if (_worldCanvas != null) _worldCanvas.gameObject.SetActive(false);
    }

    void OnDestroy()
    {
        EndBattleReplay();
        if (battleMaterial != null) Destroy(battleMaterial);
        DisposeUnitVisuals();
        if (Instance == this) Instance = null;
    }

    void Update()
    {
        if (!_initialized || cam == null) return;
        if (battleReplayActive) { UpdateBattleBackgroundLabels(); return; }
        if (!UpdateMapModeVisibility()) return;
        UpdateStartupPresentation();
        string playerTag = ResolvePlayerTag();
        bool spectator = IsSpectatorMode();
        if (playerTag != _lastPlayerTag || spectator != _lastSpectatorMode)
        {
            _lastPlayerTag = playerTag;
            _lastSpectatorMode = spectator;
            RefreshAllLabels();
        }

        float zoom = cam.orthographicSize;
        bool visible = IsWithinLabelZoomRange(cam);
        bool zoomOrViewportChanged = Mathf.Abs(zoom - _lastZoom) >= 0.0001f ||
                                     cam.transform.rotation != _lastCameraRotation || Screen.height != _lastScreenHeight || cam.pixelHeight != _lastViewportHeight;
        bool panChanged = (cam.transform.position - _lastCameraPosition).sqrMagnitude >= 0.000001f;
        bool panDue = panChanged && (!Application.isMobilePlatform || Time.unscaledTime >= _nextVisibilityRefreshTime);
        bool cameraChanged = zoomOrViewportChanged || panDue;
        if (!cameraChanged && visible == _lastVisible && Time.unscaledTime < _nextVisibilityRefreshTime)
        {
            RefreshVisibleDirtyLabels();
            return;
        }

        _lastZoom = zoom;
        _lastCameraPosition = cam.transform.position;
        _lastCameraRotation = cam.transform.rotation;
        _lastScreenHeight = Screen.height;
        _lastViewportHeight = cam.pixelHeight;
        _lastVisible = visible;
        _nextVisibilityRefreshTime = Time.unscaledTime + (Application.isMobilePlatform && panChanged && !zoomOrViewportChanged ? 0.08f : VISIBILITY_REFRESH_INTERVAL);
        UpdateAllLabelScales();
        if (cameraChanged)
        {
            _movementVisualsDirty = true;
            QueueVisibleDeferredLabels();
        }
        if (_fullRefreshPending && !ShouldDeferVisualRefresh()) RefreshAllLabels();
        RefreshVisibleDirtyLabels();
    }

    bool ShouldShowTroopLabels()
    {
        MapManager map = MapManager.Instance;
        // MapManager is not ready only during teardown/bootstrap; keep the
        // existing default visible state until it becomes available.
        return (map == null || map.CurrentMapMode == MapMode.Political) && IsWithinLabelZoomRange(cam);
    }

    bool UpdateMapModeVisibility()
    {
        bool visible = ShouldShowTroopLabels();
        if (_troopLabelsMapModeVisible == visible && (_worldCanvas == null || _worldCanvas.gameObject.activeSelf == visible))
            return visible;

        _troopLabelsMapModeVisible = visible;
        if (_worldCanvas != null) _worldCanvas.gameObject.SetActive(visible);
        if (visible)
            RefreshAllLabels();
        else
        {
            _visibleUnitLabels.Clear();
            foreach (var entry in _labels)
                if (entry.Value.unit != null && entry.Value.unit.animated)
                    ResetUnitPose(entry.Value.unit);
        }
        return visible;
    }

    void UpdateStartupPresentation()
    {
        MapManager map = MapManager.Instance;
        float startupAlpha = map != null ? map.StartupUnitPresentationAlpha : 1f;
        MapVisibilitySettings settings = map != null ? map.VisibilitySettings : null;
        float distance = MapZoomPresentation.Distance(cam, mapQuad != null ? mapQuad.transform : null);
        float alpha = startupAlpha * MapZoomPresentation.Evaluate(distance, settings).Details;
        if (!Mathf.Approximately(alpha, _lastStartupAlpha))
        {
            _lastStartupAlpha = alpha;
            if (_startupCanvasGroup != null) _startupCanvasGroup.alpha = alpha;
        }
        float iconAlpha = map != null && map.UsesHexWorld ? alpha
            : startupAlpha * MapZoomPresentation.Evaluate(distance * 2f, settings).Details;
        if (_unitMaterial != null && !Mathf.Approximately(_unitMaterial.color.a, iconAlpha))
            _unitMaterial.color = new Color(1f, 1f, 1f, iconAlpha);
    }

    // ── Canvas kurulumu ──

    void CreateWorldCanvas()
    {
        GameObject go = new GameObject("TroopLabelCanvas");
        go.transform.SetParent(transform, false);

        _worldCanvas = go.AddComponent<Canvas>();
        _startupCanvasGroup = go.AddComponent<CanvasGroup>();
        _startupCanvasGroup.alpha = (MapManager.Instance != null ? MapManager.Instance.StartupUnitPresentationAlpha : 1f)
            *MapZoomPresentation.ForCamera(cam,mapQuad!=null ? mapQuad.transform : null,MapManager.Instance!=null ? MapManager.Instance.VisibilitySettings : null).Details;
        _startupCanvasGroup.interactable = false;
        _startupCanvasGroup.blocksRaycasts = false;
        _worldCanvas.renderMode = RenderMode.WorldSpace;
        _worldCanvas.worldCamera = cam;
        _worldCanvas.sortingOrder = 50;

        CanvasScaler cs = go.AddComponent<CanvasScaler>();
        cs.dynamicPixelsPerUnit = 1f;

        go.transform.position = mapQuad.transform.position + Vector3.back * 0.05f;
        go.transform.rotation = mapQuad.transform.rotation;

        RectTransform rt = go.GetComponent<RectTransform>();
        rt.sizeDelta = new Vector2(_quadW * 100f, _quadH * 100f);
    }

    // ── PUBLIC API ──

    public void RefreshLabel(string provinceId)
    {
        if (!_initialized || mapQuad == null || cam == null) return;
        if (ShouldDeferVisualRefresh())
        {
            _dirtyProvinceIds.Add(provinceId);
            return;
        }

        ProvinceRuntimeData r = EconomyManager.Instance?.GetProvince(provinceId);
        ProvinceData pd = MapManager.Instance?.GetProvince(provinceId);
        if (r == null || pd == null) return;

        // Visibility authorizes allocation, not just drawing. Hidden forces stay in data only.
        if (!pd.IsSea && !IsLandTroopLabelVisible(pd, r))
        {
            RemoveStackedLandLabels(provinceId);
            _dirtyProvinceIds.Remove(provinceId);
            RemoveDeferredProvince(provinceId);
            return;
        }

        if (!IsProvinceOnScreen(pd) || !IsWithinLabelZoomRange(cam))
        {
            RemoveStackedLandLabels(provinceId);
            _dirtyProvinceIds.Remove(provinceId);
            AddDeferredProvince(provinceId, pd);
            return;
        }

        _dirtyProvinceIds.Remove(provinceId);
        RemoveDeferredProvince(provinceId);
        _movementProjectionDirty = true;

        if (pd.IsSea)
        {
            RefreshSeaLabels(provinceId, pd);
            return;
        }

        RefreshLandLabels(provinceId, pd, r);
    }

    void RefreshLandLabels(string provinceId, ProvinceData pd, ProvinceRuntimeData runtime)
    {
        // Önceki sürümden kalmış tek kutulu label varsa yeni iki kutulu düzene
        // geçerken onu mutlaka kaldır.
        RemoveLabel(provinceId);
        int queuedAmount = 0;
        int remainingTurns = 0, plannedTier = 1;
        bool hasQueue = ArmyManager.Instance != null && ArmyManager.Instance.TryGetQueuePreview(provinceId, out queuedAmount, out remainingTurns, out plannedTier);
        bool hasRecruitPreview = _recruitPreviewAmounts.TryGetValue(provinceId, out var preview) && preview.amount > 0;
        int plannedAmount = hasQueue ? queuedAmount : (hasRecruitPreview ? preview.amount : 0);
        if (!hasQueue && hasRecruitPreview)
        {
            plannedTier = preview.tier;
            remainingTurns = ArmyManager.Instance?.GetProductionTurnsForTier(plannedTier) ?? 1;
        }
        ArmyManager army = ArmyManager.Instance;
        List<ArmyManager.LandTroopStack> stacks = _landStackScratch;
        if (army != null) army.GetLandTroopStacks(provinceId, stacks);
        else stacks.Clear();
        bool hasPlayerArmy = HasPlayerArmyInProvince(pd);
        for (int index = stacks.Count - 1; index >= 0; index--)
            if (!IsForeignTroopLabelVisible(pd, stacks[index].OwnerTag, hasPlayerArmy)) stacks.RemoveAt(index);
        if (!IsPlayerTroopOwner(ResolveLabelOwnerTag(provinceId, pd, runtime))) plannedAmount = 0;
        bool hasActive = stacks.Count > 0;
        if (!hasActive && plannedAmount <= 0)
        {
            RemoveStackedLandLabels(provinceId);
            return;
        }

        string plannedKey = MakeLandLabelKey(provinceId, "planned");
        int rowCount = stacks.Count + (plannedAmount > 0 ? 1 : 0);

        if (plannedAmount > 0)
        {
            string ownerTag = ResolveLabelOwnerTag(provinceId, pd, runtime);
            LabelRefs planned = GetOrCreateStackedLabel(plannedKey, pd, ownerTag, false);
            if (planned.root == null) return;
            SetUnitIcon(planned, ownerTag, plannedTier, false, false);
            SetLandLabelText(ref planned, $"+{plannedAmount:N0} ({remainingTurns}T)", new Color(0.47f, 0.96f, 0.60f, 1f));
            _seaLabelLayouts[plannedKey] = new SeaLabelLayout { provinceId = provinceId, row = stacks.Count, rowCount = rowCount };
            PositionSeaLabel(plannedKey, planned.root);
        }

        HashSet<string> keep = _landLabelKeepScratch;
        keep.Clear();
        if (plannedAmount > 0) keep.Add(plannedKey);
        for (int index = 0; index < stacks.Count; index++)
        {
            ArmyManager.LandTroopStack stack = stacks[index];
            string kind = "active_" + stack.OwnerTag;
            kind += "_" + stack.Tier + "_" + stack.ExperienceTier;
            string activeKey = MakeLandLabelKey(provinceId, kind);
            keep.Add(activeKey);
            LabelRefs active = GetOrCreateStackedLabel(activeKey, pd, stack.OwnerTag, true);
            if (active.root == null) return;
            bool showModel = true;
            for (int previous = 0; previous < index; previous++)
                if (stacks[previous].OwnerTag == stack.OwnerTag && stacks[previous].Tier == stack.Tier) { showModel = false; break; }
            SetUnitIcon(active, stack.OwnerTag, stack.Tier, false, showModel);
            SetLabelExperience(active, stack.ExperienceTier);
            SetLandLabelText(ref active, FormatUnitCount(stack.Amount, stack.Tier, false), ProfileLabelColor(provinceId, stack.OwnerTag, stack.Tier, stack.ExperienceTier));
            _seaLabelLayouts[activeKey] = new SeaLabelLayout { provinceId = provinceId, row = index, rowCount = rowCount };
            PositionSeaLabel(activeKey, active.root);
        }

        List<string> removals = _landLabelRemovalScratch;
        removals.Clear();
        if (_labelsByProvince.TryGetValue(provinceId, out var provinceKeys))
            foreach (string key in provinceKeys)
                if (!keep.Contains(key)) removals.Add(key);
        foreach (string key in removals) RemoveLabel(key);
        foreach (string key in keep)
            if (_labels.TryGetValue(key, out var row)) PositionSeaLabel(key, row.root);
    }

    LabelRefs GetOrCreateStackedLabel(string labelKey, ProvinceData pd, string ownerTag, bool showFlag)
    {
        if (!_labels.TryGetValue(labelKey, out LabelRefs label) || label.root == null)
            label = CreateLabel(labelKey, pd);
        if (label.root == null) return label;
        label.root.SetActive(true);
        if (!string.IsNullOrEmpty(ownerTag)) _labelOwnerTags[labelKey] = ownerTag;
        else _labelOwnerTags.Remove(labelKey);
        UpdateLabelFlag(ref label, ownerTag, showFlag);
        return label;
    }

    void SetLandLabelText(ref LabelRefs label, string value, Color color)
    {
        if (label.text == null) return;
        label.text.supportRichText = false;
        label.text.text = value;
        label.text.color = color;
        ApplyLabelLayout(label, value, label.flagRoot != null && label.flagRoot.activeSelf);
        ApplyScale(label);
    }

    static string MakeLandLabelKey(string provinceId, string kind)
    {
        return provinceId + "|land_" + kind;
    }

    void RemoveStackedLandLabels(string provinceId)
    {
        List<string> removals = _landLabelRemovalScratch;
        removals.Clear();
        if (_labelsByProvince.TryGetValue(provinceId, out var provinceKeys))
            foreach (string key in provinceKeys) removals.Add(key);
        foreach (string key in removals) RemoveLabel(key);
        RemoveLabel(provinceId);
    }

    public void SetRecruitPreview(string provinceId, int amount, int tier = 1)
    {
        if (string.IsNullOrEmpty(provinceId)) return;

        if (amount > 0)
            _recruitPreviewAmounts[provinceId] = (amount, Mathf.Clamp(tier, 1, 3));
        else
            _recruitPreviewAmounts.Remove(provinceId);

        if (!TryUpdateExistingLandLabelContent(provinceId))
            RefreshLabel(provinceId);
    }

    public void ClearRecruitPreview(string provinceId)
    {
        if (string.IsNullOrEmpty(provinceId)) return;
        if (_recruitPreviewAmounts.Remove(provinceId))
        {
            if (!TryUpdateExistingLandLabelContent(provinceId))
                RefreshLabel(provinceId);
        }
    }

    public void RefreshAllLabels()
    {
        if (!_initialized) return;
        _movementVisualsDirty = true;
        _nextVisibilityRefreshTime = 0f;
        if (ShouldDeferVisualRefresh())
        {
            _fullRefreshPending = true;
            return;
        }

        var provinces = MapManager.Instance?.GetAllProvinces();
        if (provinces == null) return;

        HashSet<string> validIds = _validProvinceIdsScratch;
        validIds.Clear();
        foreach (var pd in provinces)
            if (pd != null && !string.IsNullOrEmpty(pd.id))
                validIds.Add(pd.id);
        PruneDeferredProvinces(validIds);
        _dirtyProvinceIds.RemoveWhere(id => !validIds.Contains(id));

        List<string> stale = _staleLabelKeysScratch;
        stale.Clear();
        foreach (var kv in _labels)
            if (!_labelProvinceIds.TryGetValue(kv.Key, out string provinceId) || !validIds.Contains(provinceId))
                stale.Add(kv.Key);
        foreach (var id in stale)
            RemoveLabel(id);

        foreach (var pd in provinces)
        {
            if (pd == null || string.IsNullOrEmpty(pd.id)) continue;

            if (!pd.IsSea && !IsLandTroopLabelVisible(pd, EconomyManager.Instance?.GetProvince(pd.id)))
            {
                RemoveStackedLandLabels(pd.id);
                RemoveDeferredProvince(pd.id);
                continue;
            }

            if (IsProvinceOnScreen(pd))
                _dirtyProvinceIds.Add(pd.id);
            else
            {
                _dirtyProvinceIds.Add(pd.id);
                RemoveStackedLandLabels(pd.id);
                _dirtyProvinceIds.Remove(pd.id);
                AddDeferredProvince(pd.id, pd);
            }
        }

        _fullRefreshPending = false;
        RefreshVisibleDirtyLabels();
    }

    public void RefreshProductionLabelsForTurn()
    {
        if (!_initialized || battleReplayActive) return;
        refreshingProductionLabels = true;
        try
        {
            RefreshAllLabels();
            // Flush the production state before movement can change it and replay freezes labels.
            var pending = new List<string>(_dirtyProvinceIds);
            foreach (string provinceId in pending) RefreshLabel(provinceId);
        }
        finally { refreshingProductionLabels = false; }
    }

    // ── İç yardımcılar ──

    void RefreshSeaLabels(string provinceId, ProvinceData pd)
    {
        // Eski tek-deniz-label kaydi varsa, yeni satir etiketleriyle cakismasin.
        if (_labels.ContainsKey(provinceId))
            RemoveLabel(provinceId);

        ArmyManager army = ArmyManager.Instance;
        List<ArmyManager.SeaTroopStack> stacks = army != null
            ? army.GetSeaTroopStacks(provinceId)
            : new List<ArmyManager.SeaTroopStack>();

        bool hasPlayerArmyInSeaProvince = false;
        for (int index = 0; index < stacks.Count; index++)
        {
            if (IsPlayerTroopOwner(stacks[index].OwnerTag))
            {
                hasPlayerArmyInSeaProvince = true;
                break;
            }
        }

        List<ArmyManager.SeaTroopStack> visibleStacks = new List<ArmyManager.SeaTroopStack>();
        for (int index = 0; index < stacks.Count; index++)
        {
            ArmyManager.SeaTroopStack stack = stacks[index];
            if (IsForeignTroopLabelVisible(pd, stack.OwnerTag, hasPlayerArmyInSeaProvince))
                visibleStacks.Add(stack);
        }

        HashSet<string> activeKeys = new HashSet<string>();
        for (int index = 0; index < visibleStacks.Count; index++)
        {
            ArmyManager.SeaTroopStack stack = visibleStacks[index];
            string labelKey = MakeSeaLabelKey(provinceId, stack.OwnerTag, stack.Tier, stack.ExperienceTier, stack.IsTransport);
            activeKeys.Add(labelKey);

            if (!_labels.TryGetValue(labelKey, out LabelRefs label) || label.root == null)
                label = CreateLabel(labelKey, pd);
            if (label.root == null) continue;
            label.root.SetActive(true);

            _labelOwnerTags[labelKey] = stack.OwnerTag;
            UpdateLabelFlag(ref label, stack.OwnerTag, true);
            bool showModel = true;
            for (int previous = 0; previous < index; previous++)
                if (visibleStacks[previous].OwnerTag == stack.OwnerTag && visibleStacks[previous].Tier == stack.Tier
                    && visibleStacks[previous].IsTransport == stack.IsTransport) { showModel = false; break; }
            SetUnitIcon(label, stack.OwnerTag, stack.Tier, true, showModel, stack.IsTransport);
            SetLabelExperience(label, stack.ExperienceTier);
            if (label.text != null)
            {
                label.text.text = FormatUnitCount(stack.Amount, stack.Tier, true);
                label.text.color = ProfileLabelColor(provinceId, stack.OwnerTag, stack.Tier, stack.ExperienceTier, stack.IsTransport);
            }

            ApplyLabelLayout(label, label.text != null ? label.text.text : "", label.flagRoot != null && label.flagRoot.activeSelf);
            _seaLabelLayouts[labelKey] = new SeaLabelLayout { provinceId = provinceId, row = index, rowCount = visibleStacks.Count };
            PositionSeaLabel(labelKey, label.root);
            ApplyScale(label);
        }

        List<string> removals = new List<string>();
        if (_labelsByProvince.TryGetValue(provinceId, out var provinceKeys))
            foreach (string key in provinceKeys)
                if (!activeKeys.Contains(key)) removals.Add(key);
        foreach (string labelKey in removals)
            RemoveLabel(labelKey);
        foreach (string key in activeKeys)
            if (_labels.TryGetValue(key, out var row)) PositionSeaLabel(key, row.root);
    }

    LabelRefs CreateLabel(string provinceId, ProvinceData pd)
    {
        Vector3 worldPos = UVToWorldPos(pd.cx, pd.cy);
        if (_inactiveLabelPool.TryGetValue(provinceId, out LabelRefs pooled))
        {
            _inactiveLabelPool.Remove(provinceId);
            if (pooled.root != null)
            {
                pooled.root.transform.position = worldPos;
                pooled.root.SetActive(true);
                _labels[provinceId] = pooled;
                _labelProvinceIds[provinceId] = pd.id;
                if (!_labelsByProvince.TryGetValue(pd.id, out var pooledProvinceKeys))
                    _labelsByProvince[pd.id] = pooledProvinceKeys = new HashSet<string>();
                pooledProvinceKeys.Add(provinceId);
                ApplyLabelLayout(pooled, pooled.text != null ? pooled.text.text : string.Empty, false);
                ApplyScale(pooled);
                return pooled;
            }
        }

        if (_creationFrame != Time.frameCount) { _creationFrame = Time.frameCount; _createdThisFrame = 0; }
        if (!refreshingProductionLabels && _createdThisFrame >= Mathf.Max(1, maxNewLabelsPerFrame))
        {
            _dirtyProvinceIds.Add(pd.id);
            return default;
        }
        _createdThisFrame++;

        LabelRefs refs = CreateLabelVisual(_worldCanvas.transform, $"TL_{provinceId}", pd.id);
        GameObject root = refs.root;
        root.transform.position = worldPos;
        _labels[provinceId] = refs;
        _labelProvinceIds[provinceId] = pd.id;
        if (!_labelsByProvince.TryGetValue(pd.id, out var provinceKeys))
            _labelsByProvince[pd.id] = provinceKeys = new HashSet<string>();
        provinceKeys.Add(provinceId);
        ApplyLabelLayout(refs, refs.text != null ? refs.text.text : string.Empty, false);
        ApplyScale(refs);
        return refs;
    }

    // Shared runtime construction keeps battle labels identical to map labels.
    LabelRefs CreateLabelVisual(Transform parent, string name, string provinceId)
    {
        GameObject root = new GameObject(name);
        root.transform.SetParent(parent, false);

        // Arka plan
        GameObject bgGO = new GameObject("BG");
        bgGO.transform.SetParent(root.transform, false);
        Image bg = bgGO.AddComponent<Image>();
        bg.color = bgColor;
        bg.raycastTarget = false;
        RectTransform bgRT = bg.rectTransform;
        bgRT.anchoredPosition = Vector2.zero;
        bgRT.sizeDelta = new Vector2(CANVAS_UNIT_W, CANVAS_UNIT_H);
        bgRT.pivot = new Vector2(0.5f, 0.5f);
        bgRT.anchorMin = new Vector2(0.5f, 0.5f);
        bgRT.anchorMax = new Vector2(0.5f, 0.5f);

        // Bayrak
        GameObject flagGO = new GameObject("Flag");
        flagGO.transform.SetParent(root.transform, false);
        Image flag = flagGO.AddComponent<Image>();
        flag.raycastTarget = false;
        RectTransform flagRT = flag.rectTransform;
        flagRT.anchorMin = new Vector2(0.5f, 0.5f);
        flagRT.anchorMax = new Vector2(0.5f, 0.5f);
        flagRT.pivot = new Vector2(0.5f, 0.5f);
        flagRT.anchoredPosition = Vector2.zero;
        Vector2 scaledFlagSize = flagSize * Mathf.Max(1f, flagScaleMultiplier);
        flagRT.sizeDelta = scaledFlagSize;
        flag.preserveAspect = true;

        // The compact type badge stays with the label when the large map art is hidden.
        GameObject unitTypeGO = new GameObject("UnitType");
        unitTypeGO.transform.SetParent(root.transform, false);
        Image unitType = unitTypeGO.AddComponent<Image>();
        unitType.raycastTarget = false;
        unitType.preserveAspect = true;
        unitType.sprite = LabelUnitTypeSprite(false, false);
        unitType.rectTransform.anchorMin = unitType.rectTransform.anchorMax = new Vector2(.5f, .5f);
        unitType.rectTransform.pivot = new Vector2(.5f, .5f);
        unitTypeGO.SetActive(unitType.sprite != null);

        // Runtime experience badge: flag, type, star, troop count.
        GameObject experienceGO = new GameObject("Experience");
        experienceGO.transform.SetParent(root.transform, false);
        Image experience = experienceGO.AddComponent<Image>();
        experience.raycastTarget = false;
        experience.preserveAspect = true;
        experience.rectTransform.anchorMin = experience.rectTransform.anchorMax = new Vector2(.5f, .5f);
        experience.rectTransform.pivot = new Vector2(.5f, .5f);
        experienceGO.SetActive(false);

        // Yazı
        GameObject textGO = new GameObject("Txt");
        textGO.transform.SetParent(root.transform, false);
        Text txt = textGO.AddComponent<Text>();
        textGO.AddComponent<MilitaryTierSerifs>();

        // Font yükleme — Unity versiyonuna göre isim değişir, fallback zinciri
        txt.font = _labelFont;

        txt.fontSize = CANVAS_FONT_SIZE;
        txt.fontStyle = FontStyle.Bold;
        txt.color = textColor;
        txt.raycastTarget = false;
        txt.alignment = TextAnchor.MiddleLeft;
        txt.horizontalOverflow = HorizontalWrapMode.Overflow;
        txt.verticalOverflow = VerticalWrapMode.Overflow;
        txt.resizeTextForBestFit = false;
        txt.text = "...";
        RectTransform txtRT = txt.rectTransform;
        txtRT.anchorMin = new Vector2(0.5f, 0.5f);
        txtRT.anchorMax = new Vector2(0.5f, 0.5f);
        txtRT.pivot = new Vector2(0f, 0.5f);
        txtRT.anchoredPosition = Vector2.zero;
        txtRT.sizeDelta = new Vector2(170f, CANVAS_UNIT_H);
        // Yazıyı arka planın önüne al (Z ekseni)
        textGO.transform.localPosition = new Vector3(0f, 0f, -0.1f);
        bgGO.transform.SetSiblingIndex(0);
        flagGO.transform.SetSiblingIndex(1);
        unitTypeGO.transform.SetSiblingIndex(2);
        experienceGO.transform.SetSiblingIndex(3);
        textGO.transform.SetSiblingIndex(4);

        LabelRefs refs = new LabelRefs
        {
            root = root,
            bgRect = bgRT,
            flagRoot = flagGO,
            flagRect = flagRT,
            flagImage = flag,
            unitTypeImage = unitType,
            experienceImage = experience,
            text = txt,
            textRect = txtRT,
            unit = CreateUnitIcon(root.transform, provinceId)
        };
        return refs;
    }

    void UpdateLabelFlag(ref LabelRefs label, string ownerTag, bool showFlag)
    {
        if (label.flagRoot == null || label.flagImage == null) return;

        Sprite sprite = CountryFlagDatabase.GetFlagSprite(ownerTag);
        bool show = showFlag && sprite != null;
        label.flagRoot.SetActive(show);
        label.flagImage.sprite = sprite;
    }

    void ApplyLabelLayout(LabelRefs label, string displayText, bool hasFlag)
    {
        if (label.root == null || label.bgRect == null || label.text == null || label.textRect == null || label.flagRect == null)
            return;

        Text txt = label.text;
        txt.text = displayText ?? string.Empty;
        txt.horizontalOverflow = HorizontalWrapMode.Overflow;
        txt.verticalOverflow = VerticalWrapMode.Overflow;

        TextGenerationSettings settings = txt.GetGenerationSettings(new Vector2(CANVAS_UNIT_W, CANVAS_UNIT_H));
        float preferredWidth = txt.cachedTextGeneratorForLayout.GetPreferredWidth(txt.text, settings) / txt.pixelsPerUnit;
        float preferredHeight = txt.cachedTextGeneratorForLayout.GetPreferredHeight(txt.text, settings) / txt.pixelsPerUnit;

        float safeTextWidth = Mathf.Ceil(preferredWidth);
        float safeTextHeight = Mathf.Ceil(preferredHeight);
        Vector2 scaledFlagSize = flagSize * Mathf.Max(1f, flagScaleMultiplier);
        float safeFlagWidth = hasFlag ? Mathf.Ceil(scaledFlagSize.x) : 0f;
        float safeFlagHeight = hasFlag ? Mathf.Ceil(scaledFlagSize.y) : 0f;
        bool hasType = label.unitTypeImage != null && label.unitTypeImage.gameObject.activeSelf;
        float typeSize = hasType ? Mathf.Ceil(Mathf.Max(CANVAS_FONT_SIZE, scaledFlagSize.y)) : 0f;
        bool hasStar = label.experienceImage != null && label.experienceImage.gameObject.activeSelf;
        float starSize = hasStar ? Mathf.Ceil(Mathf.Max(18f, scaledFlagSize.y) * 1.3f) : 0f;

        float contentWidth = Mathf.Max(
            minLabelSize.x,
            labelPaddingX * 2f + safeTextWidth + (hasFlag ? safeFlagWidth + labelGap : 0f)
                + (hasType ? typeSize + labelGap : 0f)
                + (hasStar ? starSize + labelGap : 0f)
        );
        float contentHeight = Mathf.Max(
            minLabelSize.y,
            Mathf.Max(safeTextHeight, Mathf.Max(typeSize, Mathf.Max(safeFlagHeight, starSize))) + labelPaddingY * 2f
        );

        label.bgRect.sizeDelta = new Vector2(contentWidth, contentHeight);
        label.flagRect.sizeDelta = scaledFlagSize;
        label.textRect.sizeDelta = new Vector2(safeTextWidth + 12f, contentHeight);

        float leftEdge = -contentWidth * 0.5f;
        float contentLeft = leftEdge + labelPaddingX;
        if (hasFlag)
        {
            label.flagRect.anchoredPosition = new Vector2(
                contentLeft + safeFlagWidth * 0.5f,
                0f
            );
            contentLeft += safeFlagWidth + labelGap;
        }
        else
        {
            label.flagRect.anchoredPosition = new Vector2(-10000f, -10000f);
        }
        if (hasType)
        {
            RectTransform type = label.unitTypeImage.rectTransform;
            type.sizeDelta = new Vector2(typeSize, typeSize);
            type.anchoredPosition = new Vector2(contentLeft + typeSize * .5f, 0f);
            contentLeft += typeSize + labelGap;
        }
        if (hasStar)
        {
            RectTransform star = label.experienceImage.rectTransform;
            star.sizeDelta = new Vector2(starSize, starSize);
            star.anchoredPosition = new Vector2(contentLeft + starSize * .5f, 0f);
            contentLeft += starSize + labelGap;
        }
        label.textRect.anchoredPosition = new Vector2(contentLeft, 0f);
        LayoutUnitIcon(label);
    }

    string ResolveLabelOwnerTag(string provinceId, ProvinceData pd, ProvinceRuntimeData r)
    {
        if (pd == null) return "";

        if (r != null && !string.IsNullOrEmpty(r.TroopOwnerTag) && r.TroopOwnerTag != "SEA" && r.TroopOwnerTag != "OCEAN")
            return r.TroopOwnerTag;

        string ownerTag = pd.OwnerTag;
        if (!string.IsNullOrEmpty(ownerTag) && ownerTag != "SEA" && ownerTag != "OCEAN")
            return ownerTag;

        if (!pd.IsSea) return ownerTag;

        MapManager mm = MapManager.Instance;
        if (mm == null) return ownerTag;

        HashSet<string> coastalOwners = new HashSet<string>();
        AdjacencyManager adj = AdjacencyManager.Instance;
        IReadOnlyList<string> neighbors = adj != null
            ? adj.GetAllNeighborsReadOnly(pd.id)
            : (pd.neighbors ?? EmptyProvinceNeighbors);

        for (int index = 0; index < neighbors.Count; index++)
        {
            string nid = neighbors[index];
            ProvinceData n = mm.GetProvince(nid);
            if (n == null || !n.IsLand) continue;
            if (string.IsNullOrEmpty(n.OwnerTag) || n.OwnerTag == "SEA" || n.OwnerTag == "OCEAN") continue;
            coastalOwners.Add(n.OwnerTag);
        }
        if (coastalOwners.Count == 1)
        {
            foreach (string tag in coastalOwners)
                return tag;
        }

        return ownerTag;
    }

    /// <summary>
    /// Her frame: label world scale = orthographicSize ile orantılı.
    ///
    /// Formül:
    ///   worldUnitsPerPixel = (orthographicSize * 2) / camera.pixelHeight
    ///   targetWorldH       = targetPixelHeight * worldUnitsPerPixel
    ///   scale              = targetWorldH / CANVAS_UNIT_H
    ///
    /// Sonuç: zoom out → scale artar → ekranda aynı piksel boyutunda görünür.
    /// </summary>
    void ApplyScale(LabelRefs label)
    {
        GameObject labelGO = label.root;
        if (labelGO == null || cam == null) return;

        bool visible = IsWithinLabelZoomRange(cam) && IsUnitLabelOnScreen(label);
        if (labelGO.activeSelf != visible) labelGO.SetActive(visible);
        if (!visible) return;

        Vector3 scale = Vector3.one * GetLabelWorldScale(label);
        if (labelGO.transform.localScale != scale) labelGO.transform.localScale = scale;
    }

    void UpdateAllLabelScales()
    {
        using var profile = VisibilityRefreshMarker.Auto();
        _visibleUnitLabels.Clear();
        _labelRemovalScratch.Clear();
        bool visible = IsWithinLabelZoomRange(cam);

        foreach (var kv in _labels)
        {
            GameObject go = kv.Value.root;
            if (go == null) continue;
            if (!_labelProvinceIds.TryGetValue(kv.Key, out string provinceId)) continue;
            ProvinceData province = MapManager.Instance?.GetProvince(provinceId);
            bool allowed = province != null && _labelOwnerTags.TryGetValue(kv.Key, out string owner) &&
                IsForeignTroopLabelVisible(province, owner, HasPlayerArmyInProvince(province));
            if (!allowed || !visible || !IsProvinceOnScreen(province))
            {
                go.SetActive(false);
                _labelRemovalScratch.Add(kv.Key);
                if (allowed) AddDeferredProvince(provinceId, province);
                continue;
            }
            Vector3 scale = Vector3.one * GetLabelWorldScale(kv.Value);
            if (go.transform.localScale != scale) go.transform.localScale = scale;
            bool isShip = kv.Value.unit != null && kv.Value.unit.ship;
            bool isTransport = kv.Value.unit != null && kv.Value.unit.transport;
            LayoutUnitIcon(kv.Value, GetUnitIconPixelSize(isShip, isTransport, provinceId));
            PositionSeaLabel(kv.Key, go);
            bool labelVisible = visible && IsUnitLabelOnScreen(kv.Value);
            if (go.activeSelf != labelVisible)
            {
                go.SetActive(labelVisible);
                _movementProjectionDirty = true;
            }
            if (labelVisible)
            {
                _visibleUnitLabels.Add(kv.Value);
            }
            else if (kv.Value.unit != null && kv.Value.unit.animated) ResetUnitPose(kv.Value.unit);
        }
        foreach (string key in _labelRemovalScratch) RemoveLabel(key);
    }

    void RemoveLabel(string provinceId)
    {
        if (_labels.TryGetValue(provinceId, out LabelRefs label) && label.root != null)
        {
            label.root.SetActive(false);
            if (label.unit != null && !string.IsNullOrEmpty(label.unit.pulseKey)) _unitPulses.Remove(label.unit.pulseKey);
            ResetUnitPose(label.unit);
            if (_inactiveLabelPool.Count < MaxInactiveLabelPoolSize || _inactiveLabelPool.ContainsKey(provinceId))
                _inactiveLabelPool[provinceId] = label;
            else
                Destroy(label.root);
        }
        if (_labelProvinceIds.TryGetValue(provinceId, out string actualProvince) &&
            _labelsByProvince.TryGetValue(actualProvince, out var provinceKeys))
        {
            provinceKeys.Remove(provinceId);
            if (provinceKeys.Count == 0) _labelsByProvince.Remove(actualProvince);
        }
        _labels.Remove(provinceId);
        _labelOwnerTags.Remove(provinceId);
        _labelProvinceIds.Remove(provinceId);
        _seaLabelLayouts.Remove(provinceId);
        _dirtyProvinceIds.Remove(provinceId);
    }

    bool ShouldDeferVisualRefresh()
    {
        return battleReplayActive || (!refreshingProductionLabels && TurnManager.Instance != null && TurnManager.Instance.IsPresentationRefreshSuppressed);
    }

    bool IsUnitLabelOnScreen(LabelRefs label)
    {
        if (label.root == null) return false;
        Vector3 position = label.root.transform.position;
        return IsWorldPositionOnScreen(position) ||
            (label.unit != null && label.unit.enabled && IsWorldPositionOnScreen(position + UnitLabelWorldOffset(label)));
    }

    bool IsProvinceOnScreen(ProvinceData province)
    {
        return province != null && IsWorldPositionOnScreen(UVToWorldPos(province.cx, province.cy));
    }

    bool IsWorldPositionOnScreen(Vector3 worldPosition)
    {
        if (cam == null) return false;

        Vector3 viewport = cam.WorldToViewportPoint(worldPosition);
        return viewport.z > 0f &&
               viewport.x >= -SCREEN_CULL_PADDING && viewport.x <= 1f + SCREEN_CULL_PADDING &&
               viewport.y >= -SCREEN_CULL_PADDING && viewport.y <= 1f + SCREEN_CULL_PADDING;
    }

    void SetLabelVisible(string provinceId, bool visible)
    {
        if (_labels.TryGetValue(provinceId, out LabelRefs label) && label.root != null)
            label.root.SetActive(visible);

        if (_labelsByProvince.TryGetValue(provinceId, out var provinceKeys))
            foreach (string key in provinceKeys)
                if (_labels.TryGetValue(key, out LabelRefs stacked) && stacked.root != null)
                    stacked.root.SetActive(visible);
    }

    void RefreshVisibleDirtyLabels()
    {
        if (ShouldDeferVisualRefresh() || _dirtyProvinceIds.Count == 0) return;

        if (_refreshFrame != Time.frameCount) { _refreshFrame = Time.frameCount; _refreshedThisFrame = 0; }
        int budget = Mathf.Max(1, maxLabelRefreshesPerFrame) - _refreshedThisFrame;
        if (budget <= 0) return;
        _visibleDirtyScratch.Clear();
        foreach (string provinceId in _dirtyProvinceIds)
        {
            _visibleDirtyScratch.Add(provinceId);
            if (_visibleDirtyScratch.Count >= budget) break;
        }

        foreach (string provinceId in _visibleDirtyScratch)
        {
            _refreshedThisFrame++;
            _dirtyProvinceIds.Remove(provinceId);
            RefreshLabel(provinceId);
        }
    }

    void EnsureDeferredChunks()
    {
        if (_deferredByChunk != null) return;
        _deferredByChunk = new HashSet<string>[MapViewportChunks.TotalChunks];
        for (int i = 0; i < _deferredByChunk.Length; i++) _deferredByChunk[i] = new HashSet<string>();
    }

    void AddDeferredProvince(string provinceId, ProvinceData province)
    {
        if (string.IsNullOrEmpty(provinceId)) return;
        if (!_deferredProvinceIds.Add(provinceId)) return;
        EnsureDeferredChunks();
        MapManager map = MapManager.Instance;
        ProvinceData pd = province ?? map?.GetProvince(provinceId);
        int chunk = MapViewportChunks.ChunkIndexFromProvince(pd, map != null ? map.idMap : null);
        _deferredChunkMap[provinceId] = chunk;
        _deferredByChunk[chunk].Add(provinceId);
    }

    void RemoveDeferredProvince(string provinceId)
    {
        if (string.IsNullOrEmpty(provinceId) || !_deferredProvinceIds.Remove(provinceId)) return;
        if (_deferredChunkMap.TryGetValue(provinceId, out int chunk))
        {
            _deferredChunkMap.Remove(provinceId);
            if (_deferredByChunk != null && chunk >= 0 && chunk < _deferredByChunk.Length)
                _deferredByChunk[chunk].Remove(provinceId);
        }
    }

    void PruneDeferredProvinces(HashSet<string> validIds)
    {
        if (_deferredProvinceIds.Count == 0) return;
        _staleLabelKeysScratch.Clear();
        foreach (string id in _deferredProvinceIds)
            if (!validIds.Contains(id)) _staleLabelKeysScratch.Add(id);
        for (int i = 0; i < _staleLabelKeysScratch.Count; i++)
            RemoveDeferredProvince(_staleLabelKeysScratch[i]);
    }

    void QueueVisibleDeferredLabels()
    {
        if (!IsWithinLabelZoomRange(cam) || _deferredProvinceIds.Count == 0) return;
        MapManager map = MapManager.Instance;
        if (_deferredByChunk != null && MapViewportChunks.TryComputeVisibleChunks(cam, map, 0.04f, 0.06f, _visibleDeferredChunks))
        {
            for (int c = 0; c < _visibleDeferredChunks.Count; c++)
            {
                HashSet<string> bucket = _deferredByChunk[_visibleDeferredChunks[c]];
                if (bucket == null || bucket.Count == 0) continue;
                foreach (string provinceId in bucket)
                {
                    ProvinceData province = map?.GetProvince(provinceId);
                    if (province != null && IsProvinceOnScreen(province)) _dirtyProvinceIds.Add(provinceId);
                }
            }
            return;
        }
        // Fallback when viewport projection is unavailable.
        foreach (string provinceId in _deferredProvinceIds)
        {
            ProvinceData province = map?.GetProvince(provinceId);
            if (province != null && IsProvinceOnScreen(province)) _dirtyProvinceIds.Add(provinceId);
        }
    }

    static string MakeSeaLabelKey(string provinceId, string ownerTag, int tier = 0, int rank = -1, bool transport = false)
    {
        return provinceId + "|" + ownerTag + (tier > 0 ? "_" + tier + "_" + rank + (transport ? "_transport" : "_fleet") : "");
    }

    void PositionSeaLabel(string labelKey, GameObject labelRoot)
    {
        if (labelRoot == null || !_seaLabelLayouts.TryGetValue(labelKey, out SeaLabelLayout layout)) return;

        ProvinceData province = MapManager.Instance?.GetProvince(layout.provinceId);
        if (province == null || cam == null) return;

        if (_labels.TryGetValue(labelKey, out LabelRefs currentLabel))
        {
            Vector3 scale = Vector3.one * GetLabelWorldScale(currentLabel);
            if (labelRoot.transform.localScale != scale) labelRoot.transform.localScale = scale;
        }

        float worldUnitsPerPixel = LabelWorldUnitsPerPixel;
        float labelPixels = targetPixelHeight * Mathf.Max(CANVAS_UNIT_H,
            Mathf.Max(minLabelSize.y, flagSize.y * Mathf.Max(1f, flagScaleMultiplier) + labelPaddingY * 2f)) / CANVAS_UNIT_H;
        float spacing = (labelPixels + GetUnitIconPixelSize(province.IsSea) + unitIconGapPixels + 4f) * worldUnitsPerPixel;
        float rowOffset = (((layout.rowCount - 1) * 0.5f) - layout.row) * spacing;
        {
            // Stack rows and recruitment use their actual box heights with a 4px gap.
            rowOffset = 0f;
            float previousHeight = LandRowHeight(province.id, 0);
            for (int row = 1; row <= layout.row; row++)
            {
                float height = LandRowHeight(province.id, row);
                rowOffset -= ((previousHeight + height) * .5f * targetPixelHeight / CANVAS_UNIT_H + 4f) * worldUnitsPerPixel;
                previousHeight = height;
            }
        }
        Vector3 position = UVToWorldPos(province.cx, province.cy) + (Vector3.up * rowOffset);
        // Anchor the model at the province center, keeping its label below it.
        // Recruitment rows share the first army row's offset so their spacing stays intact.
        if (province.IsSea)
        {
            if (_labels.TryGetValue(labelKey, out LabelRefs label)) position -= UnitLabelWorldOffset(label);
        }
        else if (_labelsByProvince.TryGetValue(province.id, out var keys))
        {
            foreach (string key in keys)
                if (_seaLabelLayouts.TryGetValue(key, out SeaLabelLayout first) && first.row == 0 &&
                    _labels.TryGetValue(key, out LabelRefs label))
                {
                    position -= UnitLabelWorldOffset(label);
                    break;
                }
        }
        if (labelRoot.transform.position != position) labelRoot.transform.position = position;
        if (_labels.TryGetValue(labelKey, out var rowLabel) && rowLabel.unit != null)
        {
            int iconCount = 0, iconIndex = 0;
            if (_labelsByProvince.TryGetValue(province.id, out var siblings))
            {
                int modelRow = layout.row;
                foreach (string sibling in siblings)
                    if (_labels.TryGetValue(sibling, out var model) && model.unit != null && model.unit.enabled
                        && model.unit.owner == rowLabel.unit.owner && model.unit.tier == rowLabel.unit.tier
                        && model.unit.transport == rowLabel.unit.transport
                        && _seaLabelLayouts.TryGetValue(sibling, out var modelLayout))
                    { modelRow = modelLayout.row; break; }
                foreach (string sibling in siblings)
                    if (_labels.TryGetValue(sibling, out var other) && other.unit != null && other.unit.enabled
                        && _seaLabelLayouts.TryGetValue(sibling, out var otherLayout))
                    {
                        iconCount++;
                        if (otherLayout.row < modelRow) iconIndex++;
                    }
            }
            float scale = Mathf.Max(.000001f, labelRoot.transform.localScale.x);
            rowLabel.unit.groupOffset = new Vector3((iconIndex - (iconCount - 1) * .5f) * rowLabel.unit.size * .425f,
                -rowOffset / scale, 0);
            LayoutUnitIcon(rowLabel);
        }
    }

    float LandRowHeight(string provinceId, int row)
    {
        if (_labelsByProvince.TryGetValue(provinceId, out var keys))
            foreach (string key in keys)
                if (_seaLabelLayouts.TryGetValue(key, out SeaLabelLayout layout) && layout.row == row &&
                    _labels.TryGetValue(key, out LabelRefs label) && label.bgRect != null)
                    return label.bgRect.rect.height;
        return CANVAS_UNIT_H;
    }

    Font ResolveLabelFont()
    {
        Font f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (f == null) f = Resources.GetBuiltinResource<Font>("Arial.ttf");
        if (f == null) f = Font.CreateDynamicFontFromOSFont("Arial", CANVAS_FONT_SIZE);
        return f;
    }

    Vector3 UVToWorldPos(float cx, float cy)
    {
        if (mapQuad == null) return Vector3.zero;
        float u = cx, v = cy;
        MapManager mm = MapManager.Instance;
        if (mm != null && mm.idMap != null)
        {
            if (cx > 1f) u = cx / mm.idMap.width;
            if (cy > 1f) v = cy / mm.idMap.height;
        }

        Transform surface = mapQuad.transform;
        Vector3 worldPos = surface.TransformPoint(new Vector3(u - .5f, v - .5f, 0f))
            - surface.forward * .05f;
        return mm != null ? mm.GetWorldPositionNearestToCamera(worldPos) : worldPos;
    }

    void OnTroopsChanged(string provinceId, int amount)
    {
        _movementVisualsDirty = true;
        if (!TryUpdateExistingLandLabelContent(provinceId))
            RefreshProvinceAndNeighbors(provinceId);
    }

    void OnTroopsQueued(string provinceId, int amount, int tier, int turns, int previewAmount)
    {
        if (!TryUpdateExistingLandLabelContent(provinceId))
            RefreshProvinceAndNeighbors(provinceId);
    }

    string FormatTroopCount(int amount)
    {
        return string.IsNullOrEmpty(prefix) ? $"{amount:N0}" : $"{prefix} {amount:N0}";
    }

    string FormatUnitCount(int amount, int tier, bool ship)
        => FormatTroopCount(amount) + " " + (tier >= 3 ? "III" : tier == 2 ? "II" : "I");

    void OnTroopsMoved(string fromId, string toId, int amount)
    {
        _movementVisualsDirty = true;
        RefreshProvinceAndNeighbors(fromId);
        RefreshProvinceAndNeighbors(toId);
    }

    void OnProvinceConquered(string fromId, string toId, string newOwnerTag, int survivors)
    {
        _movementVisualsDirty = true;
        RefreshProvinceAndNeighbors(fromId);
        RefreshProvinceAndNeighbors(toId);
    }

    void OnWarStateChanged(string firstTag, string secondTag)
    {
        RefreshAllLabels();
    }

    void RefreshProvinceAndNeighbors(string provinceId)
    {
        if (string.IsNullOrEmpty(provinceId)) return;

        HashSet<string> provinceIds = new HashSet<string> { provinceId };
        ProvinceData province = MapManager.Instance?.GetProvince(provinceId);
        if (province != null)
        {
            IReadOnlyList<string> neighbors = GetProvinceNeighbors(province);
            for (int index = 0; index < neighbors.Count; index++)
                if (!string.IsNullOrEmpty(neighbors[index]))
                    provinceIds.Add(neighbors[index]);
        }

        foreach (string id in provinceIds)
            RefreshLabel(id);
    }

    bool IsLandTroopLabelVisible(ProvinceData province, ProvinceRuntimeData runtime)
    {
        List<ArmyManager.LandTroopStack> stacks = ArmyManager.Instance?.GetLandTroopStacks(province != null ? province.id : null);
        if (stacks != null && stacks.Count > 0)
        {
            bool playerArmy = HasPlayerArmyInProvince(province);
            foreach (ArmyManager.LandTroopStack stack in stacks)
                if (IsForeignTroopLabelVisible(province, stack.OwnerTag, playerArmy)) return true;
            return false;
        }
        string troopOwnerTag = runtime != null ? runtime.TroopOwnerTag : "";
        if (string.IsNullOrEmpty(troopOwnerTag))
            troopOwnerTag = province != null ? province.OwnerTag : "";

        return IsForeignTroopLabelVisible(province, troopOwnerTag, HasPlayerArmyInProvince(province));
    }

    bool IsForeignTroopLabelVisible(ProvinceData province, string troopOwnerTag, bool hasPlayerArmyInProvince)
    {
        if (province == null || string.IsNullOrEmpty(troopOwnerTag)) return false;
        if (IsSpectatorMode()) return true;
        return WorldVisibility.CanObserveUnit(ResolvePlayerTag(), province, troopOwnerTag,
            MapManager.Instance, ArmyManager.Instance, Build.Instance, hasPlayerArmyInProvince);
    }

    public bool IsWithinLabelZoomRange(Camera camera)
    {
        if(!isActiveAndEnabled || camera==null) return false;
        MapManager map = MapManager.Instance;
        if (map != null && map.UsesHexWorld && !map.IsHexFlatView) return false;
        var settings=map != null ? map.VisibilitySettings : null;
        if(settings==null && (camera.orthographicSize>hideAboveZoom || camera.orthographicSize<hideBelowZoom)) return false;
        return MapZoomPresentation.ForCamera(camera,mapQuad!=null ? mapQuad.transform : null,settings).Details>.001f;
    }

    public bool IsProvinceVisibleForPlayer(ProvinceData province)
    {
        if (province == null) return false;
        return IsSpectatorMode() || WorldVisibility.CanObserveProvince(ResolvePlayerTag(), province,
            MapManager.Instance, ArmyManager.Instance, Build.Instance);
    }

    bool IsSpectatorMode()
    {
        NewGameUIManager ui = NewGameUIManager.Instance;
        if (ui != null && ui.IsSpectatorMode) return true;
        return NewGameUIManager.IsSpectatorTag(ResolvePlayerTag());
    }

    string ResolvePlayerTag()
    {
        return CountryManager.Instance != null ? CountryManager.Instance.PlayerTag?.Trim() ?? "" : "";
    }

    bool IsPlayerTroopOwner(string troopOwnerTag)
    {
        string playerTag = ResolvePlayerTag();
        return !string.IsNullOrEmpty(playerTag) && troopOwnerTag == playerTag;
    }

    bool HasPlayerArmyInProvince(ProvinceData province)
    {
        if (province == null) return false;

        string playerTag = ResolvePlayerTag();
        if (string.IsNullOrEmpty(playerTag)) return false;

        if (province.IsSea)
        {
            ArmyManager army = ArmyManager.Instance;
            return army != null && army.GetSeaTroopCount(province.id, playerTag) > 0;
        }

        return ArmyManager.Instance?.GetLandTroopCount(province.id, playerTag) > 0;
    }

    IReadOnlyList<string> GetProvinceNeighbors(ProvinceData province)
    {
        if (province == null) return EmptyProvinceNeighbors;

        AdjacencyManager adjacency = AdjacencyManager.Instance;
        return adjacency != null
            ? adjacency.GetAllNeighborsReadOnly(province.id)
            : (province.neighbors ?? EmptyProvinceNeighbors);
    }

    bool TryUpdateExistingLandLabelContent(string provinceId)
    {
        if (!_initialized || string.IsNullOrEmpty(provinceId)) return false;
        if (ShouldDeferVisualRefresh()) return false;
        _movementProjectionDirty = true;

        ProvinceData province = MapManager.Instance?.GetProvince(provinceId);
        ProvinceRuntimeData runtime = EconomyManager.Instance?.GetProvince(provinceId);
        if (province == null || runtime == null || province.IsSea || !IsLandTroopLabelVisible(province, runtime))
            return false;

        List<ArmyManager.LandTroopStack> stacks = ArmyManager.Instance?.GetLandTroopStacks(provinceId);
        if (stacks != null && stacks.Count > 1) return false;

        int queuedAmount = 0;
        int remainingTurns = 0, plannedTier = 1;
        bool hasQueue = ArmyManager.Instance != null &&
                        ArmyManager.Instance.TryGetQueuePreview(provinceId, out queuedAmount, out remainingTurns, out plannedTier);
        bool hasRecruitPreview = _recruitPreviewAmounts.TryGetValue(provinceId, out var preview) && preview.amount > 0;
        int plannedAmount = hasQueue ? queuedAmount : (hasRecruitPreview ? preview.amount : 0);
        if (!hasQueue && hasRecruitPreview)
        {
            plannedTier = preview.tier;
            remainingTurns = ArmyManager.Instance?.GetProductionTurnsForTier(plannedTier) ?? 1;
        }
        if (!IsPlayerTroopOwner(ResolveLabelOwnerTag(provinceId, province, runtime))) plannedAmount = 0;
        bool hasActive = stacks != null && stacks.Count == 1;

        string activeKey = hasActive ? MakeLandLabelKey(provinceId, "active_" + stacks[0].OwnerTag + "_" + stacks[0].Tier + "_" + stacks[0].ExperienceTier) : MakeLandLabelKey(provinceId, "active");
        string plannedKey = MakeLandLabelKey(provinceId, "planned");
        bool hasActiveLabel = _labels.TryGetValue(activeKey, out LabelRefs activeLabel) && activeLabel.root != null;
        bool hasPlannedLabel = _labels.TryGetValue(plannedKey, out LabelRefs plannedLabel) && plannedLabel.root != null;

        // Satir sayisi degisiyorsa veya label henuz yoksa tam yenileme gerekir.
        // Ayni yapida ise sadece mevcut Text bilesenlerinin icerigi guncellenir.
        if (hasActive != hasActiveLabel || (plannedAmount > 0) != hasPlannedLabel)
            return false;
        if (!hasActive && plannedAmount <= 0) return false;

        string ownerTag = hasActive ? stacks[0].OwnerTag : ResolveLabelOwnerTag(provinceId, province, runtime);
        if (hasPlannedLabel)
        {
            UpdateLabelFlag(ref plannedLabel, ownerTag, false);
            SetLandLabelText(ref plannedLabel, $"+{plannedAmount:N0} ({remainingTurns}T)",
                new Color(0.47f, 0.96f, 0.60f, 1f));
        }

        if (hasActiveLabel)
        {
            UpdateLabelFlag(ref activeLabel, ownerTag, true);
            SetUnitIcon(activeLabel, ownerTag, stacks[0].Tier, false, true);
            SetLabelExperience(activeLabel, stacks[0].ExperienceTier);
            SetLandLabelText(ref activeLabel, FormatUnitCount(stacks[0].Amount, stacks[0].Tier, false), ProfileLabelColor(provinceId, ownerTag, stacks[0].Tier, stacks[0].ExperienceTier));
        }

        return true;
    }

    System.Collections.IEnumerator ForceRefreshLabelsRoutine()
    {
        yield return null;
        RefreshAllLabels();
        yield return null;
        RefreshAllLabels();
    }
}
