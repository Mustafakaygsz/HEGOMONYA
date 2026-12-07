using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

/// <summary>
/// Ülkenin dolgun iç bölgelerinde en büyük okunabilir metin zarfını arar.
/// Ada ve ince kıyılarda sınırlı deniz payı kullanır; yabancı karaya geçmez.
/// </summary>
public partial class CountryLabelManager : MonoBehaviour
{
    public bool IsInitialBuildComplete { get; private set; }
    public float InitialBuildProgress { get; private set; }

    [Header("Kaynaklar")]
    [InspectorName("Harita Yöneticisi")] public MapManager mapManager;
    [InspectorName("Ülke Yöneticisi")] public CountryManager countryManager;
    [InspectorName("Harita Quad Dönüşümü")] public Transform mapQuadTransform;
    [InspectorName("Etiket Fontu")] public TMP_FontAsset labelFont;

    [Header("Yerleşim Kalitesi")]
    [InspectorName("Kaplama Izgara Genişliği")]
    [Range(384, 1536)] public int coverageGridWidth = 768;
    [InspectorName("Sınır Güvenlik Payı (Hücre)")]
    [Range(0, 8)] public int maskPaddingCells = 2;
    [InspectorName("Dikdörtgen İç Pay Oranı")]
    [Range(.5f, .98f)] public float rectanglePaddingRatio = .88f;
    [InspectorName("Minimum Bileşen Alan Oranı")]
    [Range(.01f, .5f)] public float minimumComponentAreaShare = .04f;
    [InspectorName("İncelenecek En Fazla Kara Parçası")]
    [Range(1, 8)] public int maximumComponentsToEvaluate = 4;
    [InspectorName("Maksimum Eğim")]
    [Range(0f, 80f)] public float maximumTiltDegrees = 68f;
    [InspectorName("Açı Tarama Adımı")]
    [Range(4f, 20f)] public float angleStepDegrees = 10f;
    [InspectorName("Yatay Okuma Tercihi")]
    [Range(0f, .2f)] public float horizontalPreference = .04f;

    [Header("Uzun ve İnce Ülkeler")]
    [InspectorName("Minimum PCA Eksen Oranı")]
    [Range(1.5f, 8f)] public float elongatedAxisRatioThreshold = 2.75f;
    [InspectorName("Minimum İzdüşüm L² / Alan Oranı")]
    [Range(2f, 30f)] public float elongatedBackboneRatioThreshold = 5.5f;
    [InspectorName("Maksimum Sınır Kutusu Doluluk Oranı")]
    [Range(.1f, .8f)] public float elongatedMaximumFillRatio = .42f;
    [InspectorName("Koridor Boyu Kullanım Oranı")]
    [Range(.5f, .98f)] public float elongatedLengthPaddingRatio = .86f;
    [InspectorName("Normale Göre Minimum Font Oranı")]
    // Eski sahnelerin serileştirilmiş değeri korunur; küçük koridor yazısını zorlayan tercih kaldırıldı.
    [Range(.2f, 1f)] public float elongatedMinimumFontRatio = .45f;
    [InspectorName("Maksimum Harf Aralığı")]
    [Range(0f, 100f)] public float elongatedMaximumCharacterSpacing = 75f;
    [InspectorName("Uzun Ülkelerde Maksimum Eğim")]
    [Range(60f, 89f)] public float elongatedMaximumTiltDegrees = 80f;

    [Header("Dengeli Yerleşim")]
    [Range(0f, 20f)] public float balancedCharacterSpacing = 12f;
    public bool allowBalancedLines = true;
    public bool allowCoastalOverflow = true;
    [Range(1, 12)] public int coastalOverflowCells = 6;
    [Range(.1f, .8f)] public float minimumLandCoverage = .4f;

    [Header("Kamera ve Geçişler")]
    [InspectorName("Ülke Etiketi Kamerası")] public Camera labelCamera;
    [Tooltip("Kameranın gördüğü yüksekliğin harita yüksekliğine oranı.")]
    // MapManager zoomMin'de gorus/harita orani ekran ve ID haritasi yuksekligine
    // bagli olarak yaklasik .055-.10 araligindadir. .025 esigi bu nedenle hic
    // ulasilamiyor ve label alfa degeri tam sifira inemiyordu.
    [Range(0f, 1f)] [InspectorName("Yakında Gizleme Oranı")] public float nearHiddenRatio = .11f;
    [Range(0f, 1f)] [InspectorName("Yakında Görünür Olma Oranı")] public float nearVisibleRatio = .22f;
    // Önceki sahne verileri korunur; uzaklaşırken gizleme artık kullanılmaz.
    [HideInInspector] public float farVisibleRatio = .8f;
    [HideInInspector] public float farHiddenRatio = 1.08f;
    [HideInInspector] public float minimumScreenHeight = 5f;
    // Eski sahne verileri korunur; açılışın 0.4 saniyelik fade'i bu eski ayardan bağımsızdır.
    [HideInInspector] public float fadeDuration = .06f;

    [Header("Yazı")]
    [InspectorName("Minimum Font Boyutu")]
    [Range(.1f, 24f)] public float minimumFontSize = .25f;
    [InspectorName("Maksimum Font Boyutu")]
    [Range(24f, 500f)] public float maximumFontSize = 300f;
    [InspectorName("Yazı Rengi")] public Color textColor = new Color(1f, 1f, 1f, .92f);
    [InspectorName("Kontur Rengi")] public Color outlineColor = Color.black;
    [InspectorName("Kontur Kalınlığı")]
    [Range(0f, 1f)] public float outlineWidth = .18f;
    [InspectorName("Etiket Derinliği")] public float labelDepth = -.05f;

    const float ProbeFontSize = 100f;
    const float GlyphWorldScale = .05f;
    const float EnvelopeEpsilon = .001f;
    const int CoverageRowsPerFrame = 24;
    const int ElongatedSeedCount = 7;
    const int ElongatedFinalistBudget = 6;
    const float ProjectedSpanRasterTolerance = 1.05f;
    float TrackingLimit => Mathf.Min(elongatedMaximumCharacterSpacing, balancedCharacterSpacing);
    static readonly float[] ElongatedAngleOffsets = { 0f, -8f, 8f, -16f, 16f };

    sealed class BinaryMask
    {
        public readonly int Width;
        public readonly int Height;
        readonly bool[] cells;

        public int FilledCount { get; private set; }

        public BinaryMask(int width, int height)
        {
            Width = Mathf.Max(1, width);
            Height = Mathf.Max(1, height);
            cells = new bool[Width * Height];
        }

        public bool Get(int x, int y)
        {
            return x >= 0 && y >= 0 && x < Width && y < Height && cells[x + y * Width];
        }

        public void Set(int x, int y)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height) return;
            int index = x + y * Width;
            if (cells[index]) return;
            cells[index] = true;
            FilledCount++;
        }
    }

    sealed class MaskContext
    {
        public BinaryMask mask;
        public BinaryMask landMask;
        public string tag;
        public int offsetX;
        public int offsetY;
        public int sourceWidth;
        public int sourceHeight;
    }

    sealed class MaskComponent
    {
        public readonly List<Vector2Int> cells = new List<Vector2Int>();
        public int minX = int.MaxValue;
        public int minY = int.MaxValue;
        public int maxX = int.MinValue;
        public int maxY = int.MinValue;
        public int Area => cells.Count;

        public void Add(int x, int y)
        {
            cells.Add(new Vector2Int(x, y));
            minX = Mathf.Min(minX, x);
            minY = Mathf.Min(minY, y);
            maxX = Mathf.Max(maxX, x);
            maxY = Mathf.Max(maxY, y);
        }
    }

    struct IntRect
    {
        public int x;
        public int y;
        public int width;
        public int height;
        public int Area => width * height;
    }

    struct RectangleFit
    {
        public bool valid;
        public IntRect rectangle;
        public float fontSize;
        public float score;
    }

    sealed class LabelLayout
    {
        public string text;
        public MaskContext context;
        public Vector2 center;
        public float angle;
        public float fontSize;
        public float characterSpacing;
        public float score;
        public float elongatedScore;
        public float clearanceSquared;
        public int rectangleArea;
        public float widthWorld;
        public float heightWorld;
        public float backboneWorldLength;
        public float readability;
    }

    sealed class PlacedLabel
    {
        public string tag;
        public string name;
        public List<Vector2Int> cells;
        public TextMeshPro text;
        public Renderer renderer;
        public LabelLayout pending;
        public bool retiring;
        public bool stale;
        public bool coastal;
        public float alpha;
        public bool startupFade;
        public float startupFadeProgress;
        public float heightWorld;
        public Transform transform;
        public Vector3 baseWorldPosition;
    }

    Coroutine rebuildRoutine;
    Transform generatedRoot;
    TextMeshPro measureText;
    readonly List<PlacedLabel> placedLabels = new List<PlacedLabel>();
    readonly Dictionary<string, Vector2> textMeasureCache = new Dictionary<string, Vector2>();
    readonly Dictionary<string, float> trackingResponseCache = new Dictionary<string, float>();

    ProvinceData[] coverageProvinceCache;
    int cachedCoverageWidth;
    int cachedCoverageHeight;
    int cachedIdMapInstanceId;
    bool coverageCacheReady;
    bool rebuildRequested;
    bool forceRebuild;
    bool initialBuildGateOpen;
    Coroutine startupGateRoutine;
    int ownershipRevision;
    readonly HashSet<string> dirtyCountryTags = new HashSet<string>();
    bool[] componentVisitedBuffer;
    int[] componentStackBuffer;
    static readonly int[] ComponentDx = { 1, -1, 0, 0, 1, 1, -1, -1 };
    static readonly int[] ComponentDy = { 0, 0, 1, -1, 1, -1, 1, -1 };

    void OnEnable()
    {
        IsInitialBuildComplete = false;
        InitialBuildProgress = 0f;
        initialBuildGateOpen = false;
        CountryManager.OnProvinceControllerChanged += HandleControllerChanged;
        forceRebuild = true;
        rebuildRequested = true;
        startupGateRoutine = StartCoroutine(OpenInitialBuildGateWhenIntroIsReady());
    }

    void OnDisable()
    {
        CountryManager.OnProvinceControllerChanged -= HandleControllerChanged;
        IsInitialBuildComplete = false;
        initialBuildGateOpen = false;
        if (startupGateRoutine != null) StopCoroutine(startupGateRoutine);
        startupGateRoutine = null;
        if (rebuildRoutine != null) StopCoroutine(rebuildRoutine);
        rebuildRoutine = null;
        if (generatedRoot != null) generatedRoot.gameObject.SetActive(false);
    }

    void LateUpdate()
    {
        if (labelCamera == null) labelCamera = Camera.main;
        float visibility = 0f;
        if (labelCamera != null && labelCamera.orthographic && mapQuadTransform != null)
        {
            visibility = MapZoomPresentation.ForCamera(labelCamera,mapQuadTransform,mapManager!=null ? mapManager.VisibilitySettings : null).Country;
        }

        for (int i = placedLabels.Count - 1; i >= 0; i--)
        {
            PlacedLabel label = placedLabels[i];
            if (label == null || label.transform == null || label.text==null || label.renderer==null) continue;
            if (mapManager != null && mapManager.horizontalWrapEnabled)
            {
                Vector3 nearest = mapManager.GetWorldPositionNearestToCamera(label.baseWorldPosition);
                if ((label.transform.position - nearest).sqrMagnitude > 1e-6f)
                    label.transform.position = nearest;
            }
            if (label.retiring)
            {
                Destroy(label.transform.gameObject);
                placedLabels.RemoveAt(i);
                continue;
            }

            // Layout değişiklikleri BuildRoutine içinde doğrudan uygulanır. Eski
            // pending verisi yalnızca sahne/domain reload gibi sıra dışı durumda
            // kalırsa burada da efektsiz şekilde tüketilir.
            if (label.pending != null)
            {
                ApplyLayout(label, label.pending);
                label.pending = null;
            }

            float introAlpha = mapManager != null ? mapManager.StartupPresentationAlpha : 1f;
            if (label.startupFade)
            {
                if (introAlpha > 0f) label.startupFadeProgress = Mathf.MoveTowards(
                    label.startupFadeProgress, 1f, Time.unscaledDeltaTime / 0.4f);
                introAlpha *= Mathf.SmoothStep(0f, 1f, label.startupFadeProgress);
                if (label.startupFadeProgress >= 1f && introAlpha >= 1f) label.startupFade = false;
            }
            float nextAlpha = visibility * introAlpha;
            bool nextEnabled = nextAlpha > .001f;
            if (!Mathf.Approximately(label.alpha, nextAlpha))
            {
                label.alpha = nextAlpha;
                label.text.alpha = textColor.a * nextAlpha;
            }
            if (label.renderer.enabled != nextEnabled)
                label.renderer.enabled = nextEnabled;
        }
    }

    internal static float EvaluateZoomVisibility(float ratio, float nearHidden, float nearVisible)
    {
        return Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(nearHidden, nearVisible, ratio));
    }

    void OnValidate()
    {
        coverageGridWidth = Mathf.Clamp(coverageGridWidth, 384, 1536);
        maskPaddingCells = Mathf.Clamp(maskPaddingCells, 0, 8);
        rectanglePaddingRatio = Mathf.Clamp(rectanglePaddingRatio, .5f, .98f);
        minimumComponentAreaShare = Mathf.Clamp(minimumComponentAreaShare, .01f, .5f);
        maximumComponentsToEvaluate = Mathf.Clamp(maximumComponentsToEvaluate, 1, 8);
        maximumTiltDegrees = Mathf.Clamp(maximumTiltDegrees, 0f, 80f);
        angleStepDegrees = Mathf.Clamp(angleStepDegrees, 4f, 20f);
        horizontalPreference = Mathf.Clamp(horizontalPreference, 0f, .2f);
        elongatedAxisRatioThreshold = Mathf.Clamp(elongatedAxisRatioThreshold, 1.5f, 8f);
        elongatedBackboneRatioThreshold = Mathf.Clamp(elongatedBackboneRatioThreshold, 2f, 30f);
        elongatedMaximumFillRatio = Mathf.Clamp(elongatedMaximumFillRatio, .1f, .8f);
        elongatedLengthPaddingRatio = Mathf.Clamp(elongatedLengthPaddingRatio, .5f, .98f);
        elongatedMinimumFontRatio = Mathf.Clamp(elongatedMinimumFontRatio, .2f, 1f);
        elongatedMaximumCharacterSpacing = Mathf.Clamp(elongatedMaximumCharacterSpacing, 0f, 100f);
        elongatedMaximumTiltDegrees = Mathf.Clamp(elongatedMaximumTiltDegrees, 60f, 89f);
        minimumFontSize = Mathf.Max(.1f, minimumFontSize);
        maximumFontSize = Mathf.Max(minimumFontSize, maximumFontSize);
        coastalOverflowCells = Mathf.Clamp(coastalOverflowCells, 1, 12);
        balancedCharacterSpacing = Mathf.Clamp(balancedCharacterSpacing, 0f, 20f);
        nearVisibleRatio = Mathf.Max(nearHiddenRatio + .001f, nearVisibleRatio);

        if (cachedCoverageWidth != coverageGridWidth)
            coverageCacheReady = false;
    }

    public void Rebuild()
    {
        forceRebuild = true;
        RequestRebuild();
    }

    void RequestRebuild()
    {
        rebuildRequested = true;
        if (!initialBuildGateOpen) return;
        if (!isActiveAndEnabled) return;
        if (rebuildRoutine == null) rebuildRoutine = StartCoroutine(BuildRoutine());
    }

    void GetEffectiveVisibilityThresholds(out float hiddenRatio, out float visibleRatio)
    {
        hiddenRatio = nearHiddenRatio;
        visibleRatio = nearVisibleRatio;

        // Eski sahnelerdeki varsayılan çift için uyumluluk: serialized Inspector
        // alanlarını değiştirmeden eski değerlerin açılışta label'ları kapatmasını
        // önle. Kullanıcının seçtiği başka bir çift olduğu gibi korunur.
        if (Mathf.Approximately(hiddenRatio, .245f) && Mathf.Approximately(visibleRatio, .452f))
        {
            hiddenRatio = .11f;
            visibleRatio = .22f;
        }
    }

    IEnumerator OpenInitialBuildGateWhenIntroIsReady()
    {
        // MapManager.Awake açılış durumunu kurana kadar bir frame bekle.
        yield return null;
        MapManager startupMap = MapManager.Instance;
        while (startupMap != null && !startupMap.IsStartupCloudReadyForLabels)
            yield return null;

        initialBuildGateOpen = true;
        RequestRebuild();
        startupGateRoutine = null;
    }

    void HandleControllerChanged(string oldTag, string newTag)
    {
        ownershipRevision++;
        if (!string.IsNullOrEmpty(oldTag)) dirtyCountryTags.Add(oldTag);
        if (!string.IsNullOrEmpty(newTag)) dirtyCountryTags.Add(newTag);
        foreach (PlacedLabel label in placedLabels)
            if (label.tag == oldTag || label.tag == newTag)
            { label.stale = true; label.pending = null; }
        RequestRebuild();
    }

    IEnumerator BuildRoutine()
    {
        // İstekleri birleştir; süren işi her fetihte iptal ederek açılışı kilitleme.
        while (rebuildRequested)
        {
            yield return null;
            while (TurnManager.Instance != null && TurnManager.Instance.IsPresentationRefreshSuppressed)
                yield return null;
            if (!ResolveDependencies())
            {
                yield return null;
                continue;
            }
            rebuildRequested = false;
            // Başlangıç turu revision değişikliği yüzünden yeniden başlarsa,
            // ilk tam kurulum bitene kadar tüm etiketleri yeniden grupla.
            bool force = forceRebuild || !IsInitialBuildComplete;
            forceRebuild = false;
            bool suppressInitialPresentation = force && !IsInitialBuildComplete;
            HashSet<string> tagsToRebuild = force ? null : new HashSet<string>(dirtyCountryTags);
            int revision = ownershipRevision;
            countryManager.EnsureCountryDataLoaded();
            PrepareGeneratedRoot();
            ReportInitialBuildProgress(.01f);
            // Hesaplar frame'lere yayılır; hazır etiketler kendi fade'i ile görünür.
            generatedRoot.gameObject.SetActive(true);
            if (force) { textMeasureCache.Clear(); trackingResponseCache.Clear(); }
            if (!IsInitialBuildComplete && TryLoadInitialLabelPositions())
            {
                dirtyCountryTags.Clear();
                ReportInitialBuildProgress(1f);
                IsInitialBuildComplete = true;
                continue;
            }
            yield return EnsureCoverageCache();

            var cellsByTag = new Dictionary<string, List<Vector2Int>>();
            yield return GroupCoverageCells(cellsByTag);
            if (revision != ownershipRevision) { rebuildRequested = true; continue; }

            int processedCountries = 0;
            int countryCount = cellsByTag.Count;
            var layoutWork = new LayoutWork(this);
            foreach (KeyValuePair<string, List<Vector2Int>> entry in cellsByTag)
            {
                if (!force && !tagsToRebuild.Contains(entry.Key)) continue;
                if (layoutWork.ShouldYield())
                {
                    yield return null;
                    layoutWork.RestartSlice();
                }
                if (layoutWork.Cancelled) { rebuildRequested = true; break; }
                string name = entry.Key;
                if (countryManager.countries.TryGetValue(entry.Key, out CountryData country) && country != null)
                    name = country.DisplayName;
                name = NormalizeLabelText(name);
                PlacedLabel existing = placedLabels.Find(label => label.tag == entry.Key);
                if (!force && existing != null && !existing.stale && !existing.retiring && existing.name == name &&
                    SameCells(existing.cells, entry.Value)) continue;
                var layoutResult = new LayoutResult<LabelLayout>();
                // Yalnız çözücünün gerçek bütçe beklemelerini Unity'ye ilet.
                IEnumerator countryWork = RunLayoutWork(BuildBestLayoutWork(entry.Value, name, entry.Key, layoutWork, layoutResult));
                try
                {
                    while (countryWork.MoveNext()) yield return countryWork.Current;
                }
                finally { (countryWork as IDisposable)?.Dispose(); }
                // A conquest during a yield invalidates this calculation. Keep the
                // previous presentation until the coalesced current rebuild is ready.
                if (layoutWork.Cancelled) { rebuildRequested = true; break; }
                LabelLayout layout = layoutResult.Value;
                if (layout != null)
                {
                    if (existing == null) existing = CreateLabel(entry.Key, name, layout);
                    else
                    {
                        ApplyLayout(existing, layout);
                        existing.pending = null;
                        existing.retiring = false;
                        existing.stale = false;
                    }
                    if (existing != null)
                    {
                        existing.name = name;
                        existing.cells = entry.Value;
                    }
                }
                else if (existing != null) existing.retiring = true;

                processedCountries++;
                ReportInitialBuildProgress(.8f + .19f * processedCountries / Mathf.Max(1, countryCount));
                if (revision != ownershipRevision) { rebuildRequested = true; break; }
            }
            if (revision == ownershipRevision)
            {
                foreach (PlacedLabel label in placedLabels)
                    if ((force || tagsToRebuild.Contains(label.tag)) && !cellsByTag.ContainsKey(label.tag))
                        label.retiring = true;
                if (force) dirtyCountryTags.Clear();
                else dirtyCountryTags.ExceptWith(tagsToRebuild);
                if (force)
                {
                    ReportInitialBuildProgress(1f);
                    IsInitialBuildComplete = true;
                    if (suppressInitialPresentation)
                        generatedRoot.gameObject.SetActive(true);
                }
            }
        }
        rebuildRoutine = null;
    }

    bool TryLoadInitialLabelPositions()
    {
        if (ResolveLabelFont() == null) return false;
        var tags = new HashSet<string>();
        foreach (ProvinceData province in mapManager.GetAllProvinces())
            if (province != null && province.IsLand && !string.IsNullOrEmpty(province.DisplayedOwnerTag))
            {
                // Sınırları değişmiş bir kayıtta başlangıç koordinatlarını kullanma.
                if (province.DisplayedOwnerTag != province.CoreOwnerTag) return false;
                tags.Add(province.DisplayedOwnerTag);
            }

        foreach (string tag in tags)
        {
            if (dirtyCountryTags.Contains(tag) || !countryManager.countries.TryGetValue(tag, out CountryData country) ||
                country == null || country.initial_label == null) return false;
            CountryLabelPositionData position = country.initial_label;
            if (position.fontSize <= 0f || position.heightWorld <= 0f ||
                NormalizeLabelText(position.text) != NormalizeLabelText(country.DisplayName)) return false;
        }
        foreach (string tag in tags)
        {
            CountryData country = countryManager.countries[tag];
            CountryLabelPositionData position = country.initial_label;
            var layout = new LabelLayout {
                text = position.text, center = new Vector2(position.u - .5f, position.v - .5f),
                context = new MaskContext { sourceWidth = 1, sourceHeight = 1,
                    landMask = position.coastal ? new BinaryMask(1, 1) : null },
                angle = position.angle, fontSize = position.fontSize,
                characterSpacing = position.characterSpacing, heightWorld = position.heightWorld
            };
            PlacedLabel existing = placedLabels.Find(label => label.tag == tag);
            if (existing == null) existing = CreateLabel(tag, NormalizeLabelText(country.DisplayName), layout);
            else ApplyLayout(existing, layout);
            if (existing == null) return false;
            existing.name = NormalizeLabelText(country.DisplayName);
            existing.cells = null;
            existing.pending = null;
            existing.retiring = false;
        }
        foreach (PlacedLabel label in placedLabels)
            if (!tags.Contains(label.tag)) label.retiring = true;
        return true;
    }

    void ReportInitialBuildProgress(float progress)
    {
        if (IsInitialBuildComplete) return;
        InitialBuildProgress = Mathf.Max(InitialBuildProgress, Mathf.Clamp01(progress));
    }

    static bool SameCells(List<Vector2Int> a, List<Vector2Int> b)
    {
        if (a == null || a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
        return true;
    }

    internal static string NormalizeLabelText(string text) =>
        string.Join(" ", (text ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));

    bool ResolveDependencies()
    {
        if (mapManager == null) mapManager = MapManager.Instance;
        if (countryManager == null) countryManager = CountryManager.Instance;
        if (mapQuadTransform == null && mapManager != null && mapManager.mapQuad != null)
            mapQuadTransform = mapManager.mapQuad.transform;

        return mapManager != null && countryManager != null && mapQuadTransform != null &&
               mapManager.idMap != null && mapManager.GetAllProvinces().Count > 0;
    }

    void PrepareGeneratedRoot()
    {
        if (generatedRoot != null) return;
        GameObject root = new GameObject("GeneratedCountryLabels");
        root.transform.SetParent(transform, false);
        generatedRoot = root.transform;
    }

    IEnumerator EnsureCoverageCache()
    {
        int width = Mathf.Max(64, coverageGridWidth);
        int height = Mathf.Max(32,
            Mathf.RoundToInt(width * mapManager.idMap.height / (float)mapManager.idMap.width));
        int idMapInstanceId = mapManager.idMap.GetInstanceID();

        if (coverageCacheReady && coverageProvinceCache != null &&
            cachedCoverageWidth == width && cachedCoverageHeight == height &&
            cachedIdMapInstanceId == idMapInstanceId)
        {
            ReportInitialBuildProgress(.55f);
            yield break;
        }

        coverageCacheReady = false;
        cachedCoverageWidth = width;
        cachedCoverageHeight = height;
        cachedIdMapInstanceId = idMapInstanceId;
        coverageProvinceCache = new ProvinceData[width * height];

        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int sourceX = Mathf.Clamp(Mathf.FloorToInt((x + .5f) * mapManager.idMap.width / width), 0, mapManager.idMap.width - 1);
                int sourceY = Mathf.Clamp(Mathf.FloorToInt((y + .5f) * mapManager.idMap.height / height), 0, mapManager.idMap.height - 1);
                coverageProvinceCache[row + x] = mapManager.GetProvinceAtIdMapPixel(sourceX, sourceY);
            }

            ReportInitialBuildProgress(.55f * (y + 1f) / height);

            if ((y + 1) % CoverageRowsPerFrame == 0)
                yield return null;
        }

        coverageCacheReady = true;
        ReportInitialBuildProgress(.55f);
    }

    IEnumerator GroupCoverageCells(Dictionary<string, List<Vector2Int>> result)
    {
        int width = cachedCoverageWidth;
        int height = cachedCoverageHeight;
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                ProvinceData province = coverageProvinceCache[row + x];
                if (province == null || !province.IsLand || string.IsNullOrEmpty(province.DisplayedOwnerTag))
                    continue;

                if (!result.TryGetValue(province.DisplayedOwnerTag, out List<Vector2Int> cells))
                {
                    cells = new List<Vector2Int>();
                    result.Add(province.DisplayedOwnerTag, cells);
                }
                cells.Add(new Vector2Int(x, y));
            }

            ReportInitialBuildProgress(.55f + .25f * (y + 1f) / height);

            if ((y + 1) % (CoverageRowsPerFrame * 2) == 0)
                yield return null;
        }
    }

    LabelLayout BuildBestLayout(List<Vector2Int> sourceCells, string text, string tag)
    {
        var result = new LayoutResult<LabelLayout>();
        DrainLayoutWork(BuildBestLayoutWork(sourceCells, text, tag, null, result));
        return result.Value;
    }

    LabelLayout FindBestTextLayout(MaskContext context, string text)
    {
        var result = new LayoutResult<LabelLayout>();
        DrainLayoutWork(FindBestTextLayoutWork(context, text, null, result));
        return result.Value;
    }

    internal static List<string> BuildTextVariants(string text, bool allowLines)
    {
        text = NormalizeLabelText(text);
        var variants = new List<string> { text };
        string[] words = text.Split(' ');
        if (!allowLines || words.Length < 2 || words.Length > 3) return variants;
        for (int split = 1; split < words.Length; split++)
            variants.Add(string.Join(" ", words, 0, split) + "\n" +
                         string.Join(" ", words, split, words.Length - split));
        if (words.Length == 3) variants.Add(string.Join("\n", words));
        return variants;
    }

    bool CanUseCoastalOverflow(MaskContext context)
    {
        var result = new LayoutResult<bool>();
        DrainLayoutWork(CanUseCoastalOverflowWork(context, null, result));
        return result.Value;
    }

    ProvinceData CoverageProvince(MaskContext context, int x, int y)
    {
        int sourceY = y + context.offsetY;
        if (sourceY < 0 || sourceY >= cachedCoverageHeight) return null;
        int sourceX = ((x + context.offsetX) % cachedCoverageWidth + cachedCoverageWidth) % cachedCoverageWidth;
        return coverageProvinceCache[sourceX + sourceY * cachedCoverageWidth];
    }

    MaskContext BuildCoastalMask(MaskContext source)
    {
        var result = new LayoutResult<MaskContext>();
        DrainLayoutWork(BuildCoastalMaskWork(source, null, result));
        return result.Value;
    }

    MaskContext BuildCountryMask(List<Vector2Int> sourceCells)
    {
        var result = new LayoutResult<MaskContext>();
        DrainLayoutWork(BuildCountryMaskWork(sourceCells, null, result));
        return result.Value;
    }

    static int FindCircularUnwrapStart(List<Vector2Int> cells, int width)
    {
        if (cells == null || cells.Count == 0 || width <= 1) return 0;

        var occupied = new bool[width];
        int occupiedCount = 0;
        for (int i = 0; i < cells.Count; i++)
        {
            int x = Mathf.Clamp(cells[i].x, 0, width - 1);
            if (occupied[x]) continue;
            occupied[x] = true;
            occupiedCount++;
        }
        if (occupiedCount == width) return 0;

        int first = -1;
        int previous = -1;
        int largestGap = -1;
        int startAfterGap = 0;
        for (int x = 0; x < width; x++)
        {
            if (!occupied[x]) continue;
            if (first < 0) first = x;
            if (previous >= 0)
            {
                int gap = x - previous - 1;
                if (gap > largestGap)
                {
                    largestGap = gap;
                    startAfterGap = x;
                }
            }
            previous = x;
        }

        int wrapGap = first + width - previous - 1;
        if (wrapGap > largestGap) startAfterGap = first;
        return startAfterGap;
    }

    void EnsureComponentBuffers(int requiredLength)
    {
        if (componentVisitedBuffer == null || componentVisitedBuffer.Length < requiredLength)
            componentVisitedBuffer = new bool[requiredLength];
        if (componentStackBuffer == null || componentStackBuffer.Length < requiredLength)
            componentStackBuffer = new int[requiredLength];
    }

    List<MaskComponent> ExtractComponents(BinaryMask source)
    {
        var result = new LayoutResult<List<MaskComponent>>();
        DrainLayoutWork(ExtractComponentsWork(source, null, result));
        return result.Value;
    }

    MaskContext CropComponent(MaskComponent component, MaskContext source)
    {
        var result = new LayoutResult<MaskContext>();
        DrainLayoutWork(CropComponentWork(component, source, null, result));
        return result.Value;
    }

    LabelLayout FindBestComponentLayout(MaskContext context, string text, Vector2 probe)
    {
        var result = new LayoutResult<LabelLayout>();
        DrainLayoutWork(FindBestComponentLayoutWork(context, text, probe, null, result));
        return result.Value;
    }

    LabelLayout FindBestRectangularLayout(MaskContext context, BinaryMask insetMask, Vector2 probe,
        float[] distanceSquared, string text)
    {
        var result = new LayoutResult<LabelLayout>();
        DrainLayoutWork(FindBestRectangularLayoutWork(context, insetMask, probe, distanceSquared, text, null, result));
        return result.Value;
    }

    LabelLayout FindBestElongatedLayout(MaskContext context, string text, Vector2 probe,
        float[] distanceSquared)
    {
        var result = new LayoutResult<LabelLayout>();
        DrainLayoutWork(FindBestElongatedLayoutWork(context, text, probe, distanceSquared, null, result));
        return result.Value;
    }

    LabelLayout BuildElongatedCandidate(MaskContext context, Vector2 seed, float angle,
        Vector2 probe, float trackingResponse, float[] distanceSquared,
        float backboneWorldLength)
    {
        Vector2 direction = DirectionFromAngle(angle);
        if (!context.mask.Get(Mathf.RoundToInt(seed.x), Mathf.RoundToInt(seed.y))) return null;

        float traceLimit = Mathf.Sqrt(context.mask.Width * context.mask.Width +
                                      context.mask.Height * context.mask.Height);
        float negativeExtent = TraceMaskExtent(context.mask, seed, -direction, traceLimit);
        float positiveExtent = TraceMaskExtent(context.mask, seed, direction, traceLimit);
        float raySpan = negativeExtent + positiveExtent;
        if (raySpan < 2f) return null;

        // Baseline'i gördüğü kesitin ortasına taşı. Işın ilk boş hücrede kesildiği
        // için ada, körfez veya komşu kara parçasına sıçrayamaz.
        Vector2 center = seed + direction * ((positiveExtent - negativeExtent) * .5f);
        float usableSpan = raySpan * elongatedLengthPaddingRatio;
        float halfAlongCells = usableSpan * .5f;
        if (halfAlongCells < 1f) return null;

        GetWorldCellSize(context, angle, out float alongWorld, out float acrossWorld);
        if (alongWorld <= EnvelopeEpsilon || acrossWorld <= EnvelopeEpsilon) return null;

        float minimumClearance = SampleMinimumClearance(distanceSquared, context.mask,
            center, direction, halfAlongCells);
        minimumClearance = Mathf.Max(0f, minimumClearance - .35f);
        if (minimumClearance <= EnvelopeEpsilon) return null;

        float targetWidthWorld = usableSpan * alongWorld;
        float availableHeightWorld = 2f * minimumClearance * acrossWorld * rectanglePaddingRatio;
        float fontByHeight = ProbeFontSize * availableHeightWorld / probe.y;
        float fontByNaturalWidth = ProbeFontSize * targetWidthWorld / probe.x;
        float fontSize = Mathf.Min(maximumFontSize, Mathf.Min(fontByHeight, fontByNaturalWidth));
        if (fontSize < minimumFontSize) return null;

        float maximumTrackedProbeWidth = probe.x +
                                         trackingResponse * TrackingLimit;
        float actualWidthWorld = Mathf.Min(targetWidthWorld,
            maximumTrackedProbeWidth * fontSize / ProbeFontSize);
        float actualHeightWorld = probe.y * fontSize / ProbeFontSize;
        float characterSpacing = Mathf.Min(TrackingLimit,
            CalculateCharacterSpacing(actualWidthWorld, fontSize, probe.x, trackingResponse));
        float angleRatio = Mathf.Abs(GetReadableWorldAngle(angle)) /
                           Mathf.Max(1f, elongatedMaximumTiltDegrees);
        float readability = 1f - horizontalPreference * .35f * angleRatio * angleRatio;
        float coverage = Mathf.Clamp01(actualWidthWorld / backboneWorldLength);

        // Uzunlamasına kaplamayı font yüksekliğinden daha güçlü tart: şerit
        // ülkelerde kalın ama kısa ceplerin kazanmasını engelleyen temel fark bu.
        float elongatedScore = actualWidthWorld * actualWidthWorld * actualHeightWorld *
                               Mathf.Lerp(.7f, 1f, coverage) * readability;
        return new LabelLayout
        {
            context = context,
            center = center,
            angle = angle,
            fontSize = fontSize,
            characterSpacing = characterSpacing,
            // Bileşenler arası karşılaştırmada normal çözücüyle aynı font ölçeğini
            // koru; uzun koridor tercihi elongatedScore ile kendi içinde yapılır.
            score = fontSize * readability,
            elongatedScore = elongatedScore,
            clearanceSquared = SampleDistance(distanceSquared, context.mask, center),
            rectangleArea = Mathf.Max(1,
                Mathf.RoundToInt(actualWidthWorld / alongWorld * actualHeightWorld / acrossWorld)),
            widthWorld = actualWidthWorld,
            heightWorld = actualHeightWorld,
            backboneWorldLength = backboneWorldLength,
            readability = readability
        };
    }

    void InsertElongatedFinalist(List<LabelLayout> finalists, LabelLayout candidate)
    {
        if (candidate == null) return;
        int insertIndex = 0;
        while (insertIndex < finalists.Count &&
               !IsBetterElongatedLayout(candidate, finalists[insertIndex]))
            insertIndex++;
        if (insertIndex >= ElongatedFinalistBudget) return;

        finalists.Insert(insertIndex, candidate);
        if (finalists.Count > ElongatedFinalistBudget)
            finalists.RemoveAt(finalists.Count - 1);
    }

    bool TryFinalizeElongatedCandidate(LabelLayout candidate, Vector2 probe,
        float trackingResponse)
    {
        var result = new LayoutResult<bool>();
        DrainLayoutWork(TryFinalizeElongatedCandidateWork(candidate, probe, trackingResponse, null, result));
        return result.Value;
    }

    void UpdateElongatedScore(LabelLayout candidate)
    {
        float coverage = Mathf.Clamp01(candidate.widthWorld /
                                       Mathf.Max(EnvelopeEpsilon, candidate.backboneWorldLength));
        candidate.score = candidate.fontSize * candidate.readability;
        candidate.elongatedScore = candidate.widthWorld * candidate.widthWorld *
                                   candidate.heightWorld * Mathf.Lerp(.7f, 1f, coverage) *
                                   candidate.readability;
        GetWorldCellSize(candidate.context, candidate.angle,
            out float alongWorld, out float acrossWorld);
        candidate.rectangleArea = Mathf.Max(1, Mathf.RoundToInt(
            candidate.widthWorld / alongWorld * candidate.heightWorld / acrossWorld));
    }

    static List<Vector2> FindElongatedSeeds(BinaryMask mask, float[] distanceSquared,
        Vector2 center, Vector2 direction, float minimumProjection, float maximumProjection)
    {
        var result = new LayoutResult<List<Vector2>>();
        DrainLayoutWork(FindElongatedSeedsWork(mask, distanceSquared, center, direction, minimumProjection, maximumProjection, null, result));
        return result.Value;
    }

    static bool FindProjectionRange(BinaryMask mask, Vector2 center, Vector2 direction,
        out float minimum, out float maximum)
    {
        var result = new LayoutResult<ProjectionResult>();
        DrainLayoutWork(FindProjectionRangeWork(mask, center, direction, null, result));
        minimum = result.Value.minimum; maximum = result.Value.maximum;
        return result.Value.valid;
    }

    static bool IsBetterElongatedLayout(LabelLayout candidate, LabelLayout current)
    {
        if (candidate == null) return false;
        if (current == null) return true;
        float tolerance = Mathf.Max(EnvelopeEpsilon,
            Mathf.Max(candidate.elongatedScore, current.elongatedScore) * .01f);
        if (candidate.elongatedScore > current.elongatedScore + tolerance) return true;
        if (current.elongatedScore > candidate.elongatedScore + tolerance) return false;
        return IsBetterLayout(candidate, current);
    }

    static float CalculateCharacterSpacing(float desiredWidthWorld, float fontSize,
        float baseProbeWidth, float trackingResponse)
    {
        if (fontSize <= EnvelopeEpsilon || trackingResponse <= EnvelopeEpsilon) return 0f;
        float desiredProbeWidth = desiredWidthWorld * ProbeFontSize / fontSize;
        return Mathf.Max(0f, (desiredProbeWidth - baseProbeWidth) / trackingResponse);
    }

    static Vector2 DirectionFromAngle(float angle)
    {
        float radians = angle * Mathf.Deg2Rad;
        return new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
    }

    static float TraceMaskExtent(BinaryMask mask, Vector2 origin, Vector2 direction, float limit)
    {
        float lastInside = 0f;
        for (float distance = .5f; distance <= limit; distance += .5f)
        {
            Vector2 point = origin + direction * distance;
            if (!mask.Get(Mathf.RoundToInt(point.x), Mathf.RoundToInt(point.y))) break;
            lastInside = distance;
        }
        return lastInside;
    }

    static float SampleMinimumClearance(float[] distanceSquared, BinaryMask mask,
        Vector2 center, Vector2 direction, float halfLength)
    {
        if (distanceSquared == null || mask == null) return 0f;
        int samples = Mathf.Clamp(Mathf.CeilToInt(halfLength * 2f), 8, 256);
        float minimum = float.PositiveInfinity;
        for (int i = 0; i <= samples; i++)
        {
            float offset = Mathf.Lerp(-halfLength, halfLength, i / (float)samples);
            Vector2 point = center + direction * offset;
            int x = Mathf.RoundToInt(point.x);
            int y = Mathf.RoundToInt(point.y);
            if (!mask.Get(x, y)) return 0f;
            minimum = Mathf.Min(minimum,
                Mathf.Sqrt(Mathf.Max(0f, distanceSquared[x + y * mask.Width])));
        }
        return float.IsPositiveInfinity(minimum) ? 0f : minimum;
    }

    static bool FindPrincipalAxis(BinaryMask mask, out Vector2 center, out float angle,
        out float axisRatio, out float fillRatio)
    {
        var result = new LayoutResult<AxisResult>();
        DrainLayoutWork(FindPrincipalAxisWork(mask, null, result));
        center = result.Value.center; angle = result.Value.angle;
        axisRatio = result.Value.axisRatio; fillRatio = result.Value.fillRatio;
        return result.Value.valid;
    }

    static bool IsBetterLayout(LabelLayout candidate, LabelLayout current)
    {
        if (candidate == null) return false;
        if (current == null) return true;
        float scoreTolerance = Mathf.Max(.001f, Mathf.Max(candidate.score, current.score) * .01f);
        if (candidate.score > current.score + scoreTolerance) return true;
        if (current.score > candidate.score + scoreTolerance) return false;
        if (candidate.clearanceSquared > current.clearanceSquared + .01f) return true;
        if (current.clearanceSquared > candidate.clearanceSquared + .01f) return false;
        if (candidate.fontSize > current.fontSize + .001f) return true;
        if (current.fontSize > candidate.fontSize + .001f) return false;
        return candidate.rectangleArea > current.rectangleArea;
    }

    List<float> BuildCandidateAngles(BinaryMask mask)
    {
        var result = new LayoutResult<List<float>>();
        DrainLayoutWork(BuildCandidateAnglesWork(mask, null, result));
        return result.Value;
    }

    void AddCandidateAngle(List<float> angles, float angle)
    {
        angle = NormalizeReadableAngle(angle);
        angle = Mathf.Clamp(angle, -maximumTiltDegrees, maximumTiltDegrees);
        for (int i = 0; i < angles.Count; i++)
            if (Mathf.Abs(angles[i] - angle) < .75f) return;
        angles.Add(angle);
    }

    static float FindPrincipalAngle(BinaryMask mask)
    {
        var result = new LayoutResult<float>();
        DrainLayoutWork(FindPrincipalAngleWork(mask, null, result));
        return result.Value;
    }

    RectangleFit FindBestTextRectangle(BinaryMask mask, MaskContext context, float angle, Vector2 probe,
        Vector2 massCenter)
    {
        var result = new LayoutResult<RectangleFit>();
        DrainLayoutWork(FindBestTextRectangleWork(mask, context, angle, probe, massCenter, null, result));
        return result.Value;
    }

    BinaryMask BuildEuclideanInsetMask(BinaryMask source, int clearance, out float[] distanceSquared)
    {
        var result = new LayoutResult<InsetResult>();
        DrainLayoutWork(BuildEuclideanInsetMaskWork(source, clearance, null, result));
        distanceSquared = result.Value.distances;
        return result.Value.mask;
    }

    static float SampleDistance(float[] distanceSquared, BinaryMask mask, Vector2 point)
    {
        if (distanceSquared == null || mask == null) return 0f;
        int x = Mathf.Clamp(Mathf.RoundToInt(point.x), 0, mask.Width - 1);
        int y = Mathf.Clamp(Mathf.RoundToInt(point.y), 0, mask.Height - 1);
        return distanceSquared[x + y * mask.Width];
    }

    static void DistanceTransform1D(float[] input, float[] output, int length,
        int[] envelopeIndices, float[] envelopeBreaks)
    {
        if (length <= 0) return;

        int envelopeCount = 0;
        envelopeIndices[0] = 0;
        envelopeBreaks[0] = float.NegativeInfinity;
        envelopeBreaks[1] = float.PositiveInfinity;

        for (int q = 1; q < length; q++)
        {
            float separation;
            do
            {
                int previous = envelopeIndices[envelopeCount];
                separation = ((input[q] + q * q) - (input[previous] + previous * previous)) /
                             (2f * (q - previous));
                if (separation > envelopeBreaks[envelopeCount]) break;
                envelopeCount--;
            } while (envelopeCount >= 0);

            if (envelopeCount < 0)
            {
                envelopeCount = 0;
                envelopeIndices[0] = q;
                envelopeBreaks[0] = float.NegativeInfinity;
                envelopeBreaks[1] = float.PositiveInfinity;
            }
            else
            {
                envelopeCount++;
                envelopeIndices[envelopeCount] = q;
                envelopeBreaks[envelopeCount] = separation;
                envelopeBreaks[envelopeCount + 1] = float.PositiveInfinity;
            }
        }

        int active = 0;
        for (int q = 0; q < length; q++)
        {
            while (envelopeBreaks[active + 1] < q) active++;
            int index = envelopeIndices[active];
            float delta = q - index;
            output[q] = delta * delta + input[index];
        }
    }

    static BinaryMask RotateMask(BinaryMask source, float rotationDegrees)
    {
        var result = new LayoutResult<BinaryMask>();
        DrainLayoutWork(RotateMaskWork(source, rotationDegrees, null, result));
        return result.Value;
    }

    static Vector2 RotatedPointToSource(Vector2 point, BinaryMask source, BinaryMask rotated,
        float rotationDegrees)
    {
        float radians = rotationDegrees * Mathf.Deg2Rad;
        float cosine = Mathf.Cos(radians);
        float sine = Mathf.Sin(radians);
        Vector2 sourceCenter = new Vector2((source.Width - 1) * .5f, (source.Height - 1) * .5f);
        Vector2 targetCenter = new Vector2((rotated.Width - 1) * .5f, (rotated.Height - 1) * .5f);
        Vector2 delta = point - targetCenter;
        return new Vector2(
            delta.x * cosine + delta.y * sine,
            -delta.x * sine + delta.y * cosine) + sourceCenter;
    }

    bool FitsTextEnvelope(MaskContext context, Vector2 center, float angle, Vector2 probe, float fontSize)
    {
        float widthWorld = probe.x * fontSize / ProbeFontSize;
        float heightWorld = probe.y * fontSize / ProbeFontSize;
        return FitsTextEnvelope(context, center, angle, widthWorld, heightWorld);
    }

    bool FitsTextEnvelope(MaskContext context, Vector2 center, float angle,
        float widthWorld, float heightWorld)
    {
        var result = new LayoutResult<bool>();
        DrainLayoutWork(FitsTextEnvelopeWork(context, center, angle, widthWorld, heightWorld, null, result));
        return result.Value;
    }

    bool FitsSourceEnvelope(LabelLayout layout)
    {
        var result = new LayoutResult<bool>();
        DrainLayoutWork(FitsSourceEnvelopeWork(layout, null, result));
        return result.Value;
    }

    void GetWorldCellSize(MaskContext context, float angle, out float alongWorld, out float acrossWorld)
    {
        float radians = angle * Mathf.Deg2Rad;
        Vector2 along = new Vector2(
            Mathf.Cos(radians) / Mathf.Max(1, context.sourceWidth),
            Mathf.Sin(radians) / Mathf.Max(1, context.sourceHeight));
        Vector2 across = new Vector2(
            -Mathf.Sin(radians) / Mathf.Max(1, context.sourceWidth),
            Mathf.Cos(radians) / Mathf.Max(1, context.sourceHeight));
        alongWorld = LocalToWorldDirection(along).magnitude;
        acrossWorld = LocalToWorldDirection(across).magnitude;
    }

    PlacedLabel CreateLabel(string tag, string text, LabelLayout layout)
    {
        TMP_FontAsset font = ResolveLabelFont();
        if (font == null || layout == null) return null;

        Vector3 worldPosition = LocalMaskToWorld(layout.context, layout.center);
        float worldAngle = GetReadableWorldAngle(layout.angle);
        GameObject labelObject = new GameObject($"CountryLabel_{tag}", typeof(TextMeshPro));
        // Non-interactive world text: visible to the main camera, excluded by the minimap's Default-only mask.
        labelObject.layer = LayerMask.NameToLayer("Ignore Raycast");
        labelObject.transform.SetParent(generatedRoot, false);
        labelObject.transform.localScale = Vector3.one * GlyphWorldScale;
        labelObject.transform.SetPositionAndRotation(
            mapManager.GetWorldPositionNearestToCamera(worldPosition),
            Quaternion.Euler(0f, 0f, worldAngle));

        TextMeshPro label = labelObject.GetComponent<TextMeshPro>();
        label.font = font;
        label.text = layout.text;
        label.fontSize = layout.fontSize;
        label.alignment = TextAlignmentOptions.Center;
        label.enableWordWrapping = false;
        label.richText = false;
        label.overflowMode = TextOverflowModes.Overflow;
        label.isRightToLeftText = false;
        label.characterSpacing = layout.characterSpacing;
        label.wordSpacing = 0f;
        label.color = textColor;
        label.outlineColor = outlineColor;
        label.outlineWidth = outlineWidth;
        label.ForceMeshUpdate();

        var placed = new PlacedLabel
        {
            tag = tag,
            name = text,
            text = label,
            renderer = label.GetComponent<Renderer>(),
            transform = labelObject.transform,
            baseWorldPosition = worldPosition
        };
        ApplyLayout(placed, layout);
        placed.startupFade = !IsInitialBuildComplete;
        // İlk render öncesinde de alpha sıfırdır; hazır oluşta tek frame parlama olmaz.
        label.alpha = placed.startupFade ? 0f : textColor.a;
        placed.renderer.enabled = !placed.startupFade;
        placedLabels.Add(placed);
        return placed;
    }

    void ApplyLayout(PlacedLabel placed, LabelLayout layout)
    {
        TextMeshPro label = placed.text;
        label.font = ResolveLabelFont();
        label.color = textColor;
        label.outlineColor = outlineColor;
        label.outlineWidth = outlineWidth;
        label.text = layout.text;
        label.fontSize = layout.fontSize;
        label.characterSpacing = layout.characterSpacing;
        label.ForceMeshUpdate();
        Quaternion rotation = Quaternion.Euler(0f, 0f, GetReadableWorldAngle(layout.angle));
        // TMP satır/ascender merkezini değil, gerçek çizilen zarfı geometri merkezine oturt.
        Vector3 world = LocalMaskToWorld(layout.context, layout.center) -
            rotation * (label.textBounds.center * GlyphWorldScale);
        placed.baseWorldPosition = world;
        placed.heightWorld = layout.heightWorld;
        placed.coastal = layout.context.landMask != null;
        placed.stale = false;
        placed.transform.SetPositionAndRotation(mapManager.GetWorldPositionNearestToCamera(world), rotation);
    }

    Vector2 MeasureText(string text, float fontSize)
    {
        if (textMeasureCache.TryGetValue(text, out Vector2 cached)) return cached;

        Vector2 size = MeasureTextUncached(text, fontSize, 0f);
        textMeasureCache[text] = size;
        return size;
    }

    float MeasureTrackingWidthResponse(string text, Vector2 baseProbe)
    {
        if (trackingResponseCache.TryGetValue(text, out float cached)) return cached;
        if (text.Length < 2)
        {
            trackingResponseCache[text] = 0f;
            return 0f;
        }

        const float sampleSpacing = 100f;
        Vector2 spaced = MeasureTextUncached(text, ProbeFontSize, sampleSpacing);
        float response = Mathf.Max(0f, (spaced.x - baseProbe.x) / sampleSpacing);
        trackingResponseCache[text] = response;
        return response;
    }

    Vector2 MeasureTextUncached(string text, float fontSize, float characterSpacing)
    {

        if (measureText == null)
        {
            GameObject measureObject = new GameObject("CountryLabelMeasure", typeof(TextMeshPro));
            measureObject.transform.SetParent(generatedRoot, false);
            measureText = measureObject.GetComponent<TextMeshPro>();
            measureText.GetComponent<Renderer>().enabled = false;
        }

        TMP_FontAsset font = ResolveLabelFont();
        if (font == null) return Vector2.zero;
        measureText.font = font;
        measureText.text = text;
        measureText.fontSize = fontSize;
        measureText.characterSpacing = characterSpacing;
        measureText.wordSpacing = 0f;
        measureText.enableWordWrapping = false;
        measureText.richText = false;
        measureText.overflowMode = TextOverflowModes.Overflow;
        measureText.isRightToLeftText = false;
        measureText.transform.localScale = Vector3.one * GlyphWorldScale;
        // İlk build sırasında generatedRoot bulut perdesinin arkasında kapalıdır.
        // Ölçüm yine yapılmalı; aksi halde sıfır zarf tüm yerleşimleri eler.
        measureText.ForceMeshUpdate(ignoreActiveState: true);

        return measureText.GetRenderedValues(true) * GlyphWorldScale;
    }

    TMP_FontAsset ResolveLabelFont()
    {
        if (labelFont != null) return labelFont;

        if (TMP_Settings.defaultFontAsset != null)
        {
            labelFont = TMP_Settings.defaultFontAsset;
            return labelFont;
        }

        labelFont = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
        return labelFont;
    }

    Vector3 LocalMaskToWorld(MaskContext context, Vector2 local)
    {
        float u = (context.offsetX + local.x + .5f) / Mathf.Max(1f, context.sourceWidth);
        float v = (context.offsetY + local.y + .5f) / Mathf.Max(1f, context.sourceHeight);
        return mapQuadTransform.TransformPoint(new Vector3(u - .5f, v - .5f, labelDepth));
    }

    float GetReadableWorldAngle(float localAngle)
    {
        float radians = localAngle * Mathf.Deg2Rad;
        Vector2 worldDirection = LocalToWorldDirection(new Vector2(Mathf.Cos(radians), Mathf.Sin(radians)));
        float angle = Mathf.Atan2(worldDirection.y, worldDirection.x) * Mathf.Rad2Deg;
        return NormalizeReadableAngle(angle);
    }

    static float NormalizeReadableAngle(float angle)
    {
        angle = Mathf.Repeat(angle + 180f, 360f) - 180f;
        if (angle > 90f) angle -= 180f;
        if (angle < -90f) angle += 180f;
        return angle;
    }

    Vector2 LocalToWorldDirection(Vector2 local)
    {
        Vector3 world = mapQuadTransform.TransformVector(new Vector3(local.x, local.y, 0f));
        return new Vector2(world.x, world.y);
    }
}
