using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Unity.VectorGraphics;
using Hegemonya.Diplomacy;

/// <summary>
/// Sade HUD. Diplomatik ilişki bayraklarını mevcut şablonlardan çoğaltır.
/// Yeni HUD'nin mevcut adlandırılmış görsel köklerini yalnızca referans olarak çözebilir.
/// Oyun sistemleriyle yeni HUD arasındaki arayüzü yönetir.
/// </summary>
[DisallowMultipleComponent]
public partial class NewGameUIManager : MonoBehaviour
{
    public static NewGameUIManager Instance { get; private set; }
    private SettingsModalPresentation settingsPresentation;

    public static bool IsSpectatorTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return false;

        // Inspector entries may use Turkish dotted/dotless I, including after
        // CountryManager normalizes the tag with ToUpperInvariant().
        string normalized = tag.Trim().Replace('\u0130', 'I').Replace('\u0131', 'i');
        return string.Equals(normalized, "izleyici", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(normalized, "spectator", StringComparison.OrdinalIgnoreCase);
    }

    public bool IsSpectatorMode => IsSpectatorTag(PlayerTag);

    [Header("Sol Üst Panel")]
    [InspectorName("Oyuncu Bayrak Alanı (RectTransform)")]
    [Tooltip("Mevcut Image bileşenini taşıyan bayrak alanı. Yerleşim değiştirilmez.")]
    [SerializeField] private RectTransform playerCountryFlagRect;
    // Önceden atanmış Image referansları kaybolmadan yeni alanlara geçilebilsin.
    [SerializeField, HideInInspector] private Image playerCountryFlagImage;
    [SerializeField] private TMP_Text treasuryText;
    [Tooltip("Güncel yönetim ayarlarıyla tüm turluk giderlerden sonra beklenen net nakit akışı; hazine tavanından önce.")]
    [SerializeField] private TMP_Text turnIncomeText;

    [Serializable]
    public class ManagementPanel
    {
        [InspectorName("Oyuncu Bayrak Alanı (RectTransform)")]
        [Tooltip("Yönetim panelindeki mevcut bayrak alanı. Boş bırakılırsa ekonomi paneli altında bayrakBasilanYer aranır.")]
        public RectTransform playerCountryFlagRect;
        [NonSerialized] public Image playerCountryFlagImage;
        [InspectorName("Toplam Hazine")] public TMP_Text treasuryText;
        [InspectorName("Brüt Gelir")] public TMP_Text grossIncomeText;
        [InspectorName("Gider")] public TMP_Text expenseText;
        [InspectorName("Net Gelir")] public TMP_Text netIncomeText;
        [InspectorName("Toplam Asker Sayısı (TMP)")]
        [Tooltip("Oyuncu ülkesinin kara ve denizdeki aktif birlik toplamı. Üretim kuyruğu dahil değildir.")]
        public TMP_Text totalTroopsText;
        [InspectorName("Tur Başına Nüfus Artışı (TMP)")]
        [Tooltip("Oyuncuya ait kara vilayetlerinde gelecek tur beklenen toplam nüfus artışı; tamamlanmış çiftlik bonusları dahildir.")]
        public TMP_Text populationGrowthText;
        [Tooltip("İsteğe bağlı: ekonomik yatırım talebi %0–100. Mevcut sahnede kullanıcı bağlar.")]
        public Slider economicInvestmentSlider;
        public TMP_Text economicInvestmentGoldText;
        [HideInInspector] public TMP_Text economicGrowthPerTurnText;
        [InspectorName("Tur Başına Ekonomi Artışı (TMP)")]
        [Tooltip("Ülkenin doğal büyüme ve yatırımla gelecek tur kazanacağı toplam ekonomi. Yalnızca +100 gibi miktar gösterilir.")]
        public TMP_Text economicIncomeGainPerTurnText;
        [InspectorName("Vergi Slider")] public Slider taxSlider;
        [InspectorName("Vergi Yüzde Metni")] public TMP_Text taxPercentText;
        // Serialized names retain the user's existing bureaucracy-row assignments.
        [InspectorName("AR-GE Yatırım Sliderı")]
        [Tooltip("Eski bürokrasi sliderı artık AR-GE yatırımını kontrol eder. Gelirden ayrılan yüzde: 0–20.")]
        public Slider bureaucracySlider;
        [Tooltip("Oyuncu ülkesinin birikmiş toplam AR-GE seviyesini gösterir. Tur başına artıştan ayrıdır.")]
        public TMP_Text toplamArgeSeviyesiText;
        [InspectorName("Tur Başına AR-GE Artışı (TMP)")]
        [Tooltip("Sliderdaki yatırım oranıyla gelecek tur beklenen AR-GE artışı. Kullanılabilir geliri dikkate alır.")]
        public TMP_Text researchGainText;
        [InspectorName("AR-GE Maliyeti (TMP)")]
        [Tooltip("Eski bürokrasi texti artık gelecek tur ödenebilecek AR-GE maliyetini gösterir.")]
        public TMP_Text bureaucracyPercentText;
        [InspectorName("Nüfus Slider")] public Slider populationSlider;
        [InspectorName("Nüfus Yüzde Metni")] public TMP_Text populationPercentText;
        [Tooltip("Aktif birlik bakım giderinin brüt gelire oranı; kaydırılamaz.")]
        [InspectorName("Askeri Slider")] public Slider militarySlider;
        [InspectorName("Askeri Yüzde Metni")] public TMP_Text militaryPercentText;
    }

    [Header("Yönetim Paneli")]
    [Tooltip("Oyuncu ülkesinin ekonomi bilgileri. Eski bürokrasi satırı AR-GE'yi kontrol eder; mevcut bürokrasi hesabı arka planda korunur.")]
    [SerializeField] private ManagementPanel yonetimPaneli = new ManagementPanel();

    [Header("Diplomasi")]
    [Tooltip("Diplomasi panelinin kökü. Harita tıklaması seçilen ülke bilgilerini günceller.")]
    [SerializeField] private GameObject diplomacyPanel;
    [Header("Ana Menü Panelleri")]
    [Tooltip("YeniUiCanvas altındaki ekonomi paneli. Boş bırakılırsa doğrudan çocuklardan çözülür.")]
    [SerializeField] private GameObject economyPanel;
    [Tooltip("YeniUiCanvas altındaki üretim paneli. Boş bırakılırsa doğrudan çocuklardan çözülür.")]
    [SerializeField] private GameObject productionPanel;
    [Tooltip("YeniUiCanvas altındaki nüfus paneli. Boş bırakılırsa doğrudan çocuklardan çözülür.")]
    [SerializeField] private GameObject populationPanel;
    [Tooltip("Yönetim panelini açan menü butonu.")]
    [SerializeField] private Button openEconomyButton;
    [Tooltip("Üretim panelini açan menü butonu.")]
    [SerializeField] private Button openProductionButton;
    [Tooltip("Diplomasi panelini açan sabit HUD butonu.")]
    [SerializeField] private Button openDiplomacyButton;
    [SerializeField] private Button declareWarButton;
    [SerializeField] private Button peaceAgreementButton;
    [SerializeField] private Button allianceButton;
    [SerializeField] private Button nonAggressionButton;
    [SerializeField] private Button tradePactButton;
    [Tooltip("Seçilen ülkeye beş turluk savaş uyarısı gönderir.")]
    [SerializeField] private Button ultimatumButton;
    [SerializeField] private Button militaryAccessButton;
    [InspectorName("İlişki Geliştir Butonu")]
    [SerializeField] private Button improveRelationshipButton;
    [InspectorName("İlişki Boz Butonu")]
    [SerializeField] private Button deteriorateRelationshipButton;
    [InspectorName("Tıklanan Ülke Bayrak Alanı (RectTransform)")]
    [Tooltip("Mevcut Image bileşenini taşıyan bayrak alanı. Her vilayet tıklamasında güncellenir.")]
    [SerializeField] private RectTransform diplomacyCountryFlagRect;
    [SerializeField, HideInInspector] private Image diplomacyCountryFlagImage;
    [SerializeField] private TMP_Text diplomacyCountryNameText;
    [SerializeField] private TMP_Text diplomacyRelationText;
    [SerializeField] private TMP_Text diplomacyProvinceCountText;
    [SerializeField] private TMP_Text diplomacyEconomyText;
    [InspectorName("Diplomasi Toplam Nüfus Metni")]
    [Tooltip("Seçilen ülkenin toplam nüfusu. Boş bırakılırsa diplomasi panelindeki mevcut Nufus/Nüfus satırının metni kullanılır.")]
    [SerializeField] private TMP_Text diplomacyPopulationText;
    [SerializeField] private TMP_Text diplomacyResearchText;
    [SerializeField] private GameObject diplomacyActionHeader;
    [SerializeField] private GameObject diplomacyActionList;
    [SerializeField] private GameObject diplomacyActionHint;
    [SerializeField] private float diplomacySelfPanelHeight = 450f;
    [SerializeField] private Sprite diplomacySelfPanelBackground;
    [Header("Diplomatik İlişki Bayrak Şablonları (isteğe bağlı)")]
    [SerializeField] private RectTransform warFlagTemplate;
    [SerializeField] private RectTransform friendFlagTemplate;
    [SerializeField] private RectTransform rivalFlagTemplate;
    [SerializeField] private RectTransform allianceFlagTemplate;

    [Header("Alt Panel")]
    [SerializeField] private GridLayoutGroup armyActionGrid;
    [SerializeField] private RectTransform armyActionProductionArea;
    private float armyActionGridWidth = -1f;
    private bool armyActionProductionVisible;
    [SerializeField] private Button endTurnButton;
    [Tooltip("Tur Geç / Atla yazısı. Boşsa mevcut butonun TMP metni kullanılır.")]
    [SerializeField] private TMP_Text endTurnButtonText;
    [SerializeField] private string endTurnLabel = "Tur Geç";
    [SerializeField] private string skipBattleLabel = "Atla";
    [InspectorName("Tur Sayısı Metni")]
    [Tooltip("Mevcut tur numarasını gösteren TMP metni. Oyun başlangıcında, tur değişiminde ve kayıt yüklenince güncellenir.")]
    [SerializeField] private TMP_Text turnCountText;

    [Header("Harita Modu Butonları")]
    [Tooltip("Yalnızca butonları ata; harita geçişleri otomatik bağlanır. On Click eklemek gerekmez.")]
    [InspectorName("Siyasi Harita Modu Butonu")]
    [SerializeField] private Button politicalMapModeButton;
    [InspectorName("Nüfus Harita Modu Butonu")]
    [SerializeField] private Button populationMapModeButton;
    [InspectorName("Ekonomi Harita Modu Butonu")]
    [SerializeField] private Button economyMapModeButton;
    [InspectorName("Askeri Harita Modu Butonu")]
    [SerializeField] private Button militaryMapModeButton;
    [InspectorName("Bina Harita Modu Butonu")]
    [SerializeField] private Button buildingMapModeButton;
    [InspectorName("Diplomasi Harita Modu Butonu")]
    [SerializeField] private Button diplomaticMapModeButton;

    [Header("Harita Modu Paneli")]
    [Tooltip("Açılıp kapanacak mevcut panel objesi. Sahnede yeni obje oluşturulmaz veya obje aranmaz.")]
    [InspectorName("Harita Modu Paneli")]
    [SerializeField] private GameObject mapModePanel;
    [Tooltip("Paneli açıp kapatacak buton. Atandığında On Click bağlantısı kod tarafından yapılır.")]
    [InspectorName("Harita Modu Paneli Aç/Kapa Butonu")]
    [SerializeField] private Button mapModePanelToggleButton;

    [Serializable]
    public class ArmyPanels
    {
        [Header("Asker Basma")]
        public Button openRecruitButton;
        public TMP_Text recruitTitleText;
        public GameObject recruitPanel;
        [InspectorName("Seviyeli Asker Basma Paneli")]
        [Tooltip("Mevcut seviye seçim paneli. Yalnız asker basma sliderı açıkken gösterilir.")]
        public GameObject leveledRecruitPanel;
        public GameObject recruitRequirementsPanel;
        [InspectorName("Asker Basma Detay Paneli")]
        [Tooltip("Mevcut detay paneli. Asker basma sliderıyla birlikte açılır ve kapanır.")]
        public GameObject recruitDetailPanel;
        public Slider recruitSlider;
        [Tooltip("Seçilen asker / basılabilecek maksimum asker.")]
        public TMP_Text recruitAmountText;
        [InspectorName("Asker Basma Maliyeti Text")]
        [Tooltip("Slider değişirken seçilen askerlerin toplam altın maliyetini gösterir.")]
        public TMP_Text recruitCostText;
        public Button confirmRecruitButton;
        public Button cancelRecruitButton;

        [Header("Asker Seçim Butonları")]
        public AskerSeviyeReferanslari birinciSeviyeAsker = new AskerSeviyeReferanslari();
        public AskerSeviyeReferanslari ikinciSeviyeAsker = new AskerSeviyeReferanslari();
        public AskerSeviyeReferanslari ucuncuSeviyeAsker = new AskerSeviyeReferanslari();
        [Header("Gemi Seçim Butonları")]
        public GemiSeviyeReferanslari birinciSeviyeGemi = new GemiSeviyeReferanslari();
        public GemiSeviyeReferanslari ikinciSeviyeGemi = new GemiSeviyeReferanslari();
        public GemiSeviyeReferanslari ucuncuSeviyeGemi = new GemiSeviyeReferanslari();
        [Header("Şart İkonu Görselleri")]
        [Tooltip("Kod bu görselleri aşağıdaki ikon alanlarına şart durumuna göre uygular.")]
        public Sprite aktifDurumGorseli;
        public Sprite pasifDurumGorseli;

        [Header("Asker Hareketi")]
        public Button openMoveButton;
        public GameObject movePanel;
        public Slider moveSlider;
        [Tooltip("Seçilen asker / hareket ettirilebilecek maksimum asker.")]
        public TMP_Text moveAmountText;
        [InspectorName("Hareket Onay Butonu")]
        [Tooltip("Hedef seçildikten sonra hareket emrini gönderir. Boş bırakılırsa hedefe ikinci tıklama onay olarak kalır.")]
        public Button confirmMoveButton;
        public Button cancelMoveButton;

        [Header("Ordu Dağıtma")]
        [InspectorName("Dağıtma Panelini Açan Buton")]
        public Button openDisbandButton;
        [InspectorName("Ordu Dağıtma Paneli")]
        public GameObject disbandPanel;
        [InspectorName("Dağıtılacak Miktar Slider")]
        public Slider disbandSlider;
        [InspectorName("Slider Miktar Text")]
        [Tooltip("Seçilen asker / dağıtılabilecek maksimum asker.")]
        public TMP_Text disbandAmountText;
        [InspectorName("Dağıtma HP Maliyet Text")]
        public TMP_Text disbandHPCostText;
        [InspectorName("Dağıtmayı Onayla Butonu")]
        public Button confirmDisbandButton;
        [InspectorName("Dağıtmayı İptal Et Butonu")]
        public Button cancelDisbandButton;
    }

    [Header("Alt Paneller")]
    [Tooltip("Asker basma, taşıma ve dağıtma panellerinin ortak SliderPanel kökü.")]
    [SerializeField] private GameObject sliderPanel;
    [SerializeField] private ArmyPanels altPaneller = new ArmyPanels();
    [Header("İsteğe Bağlı Geri Bildirim")]
    [SerializeField] private TMP_Text feedbackText;

    private string selectedProvinceId = "";
    private string selectedCountryTag = "";
    private string moveFromId = "";
    private string moveToId = "";
    private string displayedPlayerTag;
    private bool moveUsesRoute;
    private bool movementOpenedByButton;
    private int editingMovementOrderId;
    private string movementClickTarget = "";
    private float movementClickTime = -1f;
    private const float MovementDoubleClickWindow = .35f;
    private bool refreshPending;
    private bool movementVisualsRefreshPending;
    private bool issuingArmyCommand;
    private bool updatingManagementSliders;
    private Color? positiveTurnIncomeColor;
    private Color? positiveManagementNetColor;
    private readonly List<string> multiMoveSources = new List<string>();
    private bool exclusivePanelStateInitialized;
    private readonly bool[] exclusivePanelStates = new bool[4];
    private readonly RelationFlagRow warFlags = new RelationFlagRow();
    private readonly RelationFlagRow friendFlags = new RelationFlagRow();
    private readonly RelationFlagRow rivalFlags = new RelationFlagRow();
    private readonly RelationFlagRow allianceFlags = new RelationFlagRow();
    private float diplomacyExpandedHeightDelta;
    private bool diplomacyHeightCaptured;
    private SVGImage diplomacyPanelBackground;
    private Sprite diplomacyExpandedBackground;

    // Şablon boyutlarını korur; yenilemelerde mevcut kopyaları tekrar kullanır.
    private sealed class RelationFlagRow
    {
        private RectTransform template;
        private readonly List<RectTransform> flags = new List<RectTransform>();
        private readonly List<string> countryTags = new List<string>();
        private NewGameUIManager owner;
        private int visibleCount;

        public void Resolve(Transform root, string templateName, RectTransform assignedTemplate, NewGameUIManager owner)
        {
            this.owner = owner;
            if (template != null)
            {
                template.gameObject.SetActive(false);
                return;
            }
            template = assignedTemplate != null ? assignedTemplate : FindTemplate(root, templateName);
            if (template == null) return;
            template.gameObject.SetActive(false);
        }

        private static RectTransform FindTemplate(Transform root, string templateName)
        {
            if (root == null) return null;
            foreach (RectTransform candidate in root.GetComponentsInChildren<RectTransform>(true))
            {
                // Unity hiyerarşisindeki Türkçe İ/ı/ş ve büyük-küçük harf farklarını kabul et.
                string name = candidate.name.Trim().Replace('İ', 'I').Replace('ı', 'i')
                    .Replace('ş', 's').Replace('Ş', 'S');
                if (string.Equals(name, templateName, StringComparison.OrdinalIgnoreCase)) return candidate;
            }
            return null;
        }

        public void Begin() => visibleCount = 0;

        public void Add(string tag)
        {
            if (template == null) return;
            Sprite sprite = CountryFlagDatabase.GetFlagSprite(tag);
            if (sprite == null) return;
            if (visibleCount == flags.Count)
            {
                int index = flags.Count;
                var copy = UnityEngine.Object.Instantiate(template, template.parent, false);
                flags.Add(copy);
                countryTags.Add(tag);
                var button = copy.GetComponent<Button>();
                if (button != null) button.onClick.AddListener(() => { if (owner != null) owner.SelectDiplomacyCountry(countryTags[index]); });
            }
            countryTags[visibleCount] = tag;
            RectTransform flag = flags[visibleCount++];
            flag.name = "Flag_" + tag;
            Image image = null;
            ApplyFlagToArea(flag, ref image, sprite);
            flag.gameObject.SetActive(true);
        }

        public void End()
        {
            for (int i = visibleCount; i < flags.Count; i++)
                flags[i].gameObject.SetActive(false);
        }
    }

    // Yalnız bayrak alanı atanmış eski component kayıtları harita etkileşimini devralmamalı.
    public bool HasInteractionReferences => diplomacyPanel != null;

    private string PlayerTag => CountryManager.Instance != null ? CountryManager.Instance.PlayerTag ?? "" : "";
    private bool HasPlayerCountry => CountryManager.Instance != null
        && !string.IsNullOrEmpty(PlayerTag) && CountryManager.Instance.countries.ContainsKey(PlayerTag);
    private bool HasForeignTarget => HasPlayerCountry && !string.IsNullOrEmpty(selectedCountryTag)
        && selectedCountryTag != PlayerTag;

    void OnEnable()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogError("[NewGameUIManager] Aynı anda yalnız bir yeni HUD etkin olabilir.", this);
            enabled = false;
            return;
        }
        Instance = this;
        ResolvePresentationRoots();
        EnsureArmySelectionUI();
        settingsPresentation = new SettingsModalPresentation(transform);
        BindControls(true);
        ConnectBuildings(Build.Instance);
        TurnManager.OnTurnStarted += OnTurnStarted;
        TurnManager.OnTurnTransitionChanged += OnTurnTransitionChanged;
        TurnManager.OnBattlePlaybackChanged += UpdateEndTurnLabel;
        EconomyManager.OnTreasuryChanged += OnTreasuryChanged;
        EconomyManager.OnEconomyInitialized += OnPopulationWorldInitialized;
        CountryActionPoints.Changed += OnActionPointsChanged;
        ArmyManager.OnTroopsQueued += OnTroopsQueued;
        ArmyManager.OnTroopsRecruited += OnTroopsRecruited;
        ArmyManager.OnTroopsDisbanded += OnTroopsRecruited;
        ArmyManager.OnTroopsMoved += OnTroopsMoved;
        ArmyManager.OnTroopsMoveQueued += OnTroopsMoved;
        ArmyManager.OnRecruitFailed += OnArmyFailed;
        ArmyManager.OnMoveFailed += OnArmyFailed;
        ArmyManager.OnCombatResolved += OnArmySelectionCombat;
        CountryManager.OnProvinceControllerChanged += OnCountryChanged;
        DiplomacyManager.OnRelationshipChanged += OnCountryChanged;
        DiplomacyManager.OnWarDeclared += OnCountryChanged;
        DiplomacyManager.OnPeaceMade += OnCountryChanged;
        refreshPending = true;
    }

    void Start()
    {
        ResolvePresentationRoots();
        CancelRecruit();
        CancelMove();
        SetVisible(economyPanel, false);
        SetVisible(productionPanel, false);
        SetVisible(diplomacyPanel, false);
        RememberExclusiveMainPanelState();
        ClosePeaceConference();
        RefreshAll();
    }

    void OnDisable()
    {
        CloseDiplomaticDialog();
        if (Instance != this) return;
        feedbackMessages.Clear();
        CloseArmySelectionList();
        if (armySelectionButton != null) armySelectionButton.gameObject.SetActive(false);
        settingsPresentation?.Dispose();
        settingsPresentation = null;
        BindControls(false);
        HidePeaceMapLabels();
        DisconnectBuildings();
        TurnManager.OnTurnStarted -= OnTurnStarted;
        TurnManager.OnTurnTransitionChanged -= OnTurnTransitionChanged;
        TurnManager.OnBattlePlaybackChanged -= UpdateEndTurnLabel;
        EconomyManager.OnTreasuryChanged -= OnTreasuryChanged;
        EconomyManager.OnEconomyInitialized -= OnPopulationWorldInitialized;
        CountryActionPoints.Changed -= OnActionPointsChanged;
        ArmyManager.OnTroopsQueued -= OnTroopsQueued;
        ArmyManager.OnTroopsRecruited -= OnTroopsRecruited;
        ArmyManager.OnTroopsDisbanded -= OnTroopsRecruited;
        ArmyManager.OnTroopsMoved -= OnTroopsMoved;
        ArmyManager.OnTroopsMoveQueued -= OnTroopsMoved;
        ArmyManager.OnRecruitFailed -= OnArmyFailed;
        ArmyManager.OnMoveFailed -= OnArmyFailed;
        ArmyManager.OnCombatResolved -= OnArmySelectionCombat;
        CountryManager.OnProvinceControllerChanged -= OnCountryChanged;
        DiplomacyManager.OnRelationshipChanged -= OnCountryChanged;
        DiplomacyManager.OnWarDeclared -= OnCountryChanged;
        DiplomacyManager.OnPeaceMade -= OnCountryChanged;
        CancelRecruit();
        CancelMove();
        Instance = null;
    }

    void LateUpdate()
    {
        if (displayedPlayerTag != PlayerTag) feedbackMessages.Clear();
        feedbackMessages.Update(Time.unscaledTime);
        UpdateArmySelectionList();
        RefreshArmyActionLayout();
        UpdateEndTurnLabel(TurnManager.Instance != null && TurnManager.Instance.IsBattlePlaybackActive);
        if (refreshPending || displayedPlayerTag != PlayerTag) RefreshAll();
        EnforceProvincePanelAvailability();
        EnforceDisbandAvailability();
        UpdatePeacePresentation();
        EnforceExclusiveMainPanels();
        RefreshDiplomacyLayout();
        UpdateMilitaryRequirementTooltip();
        settingsPresentation?.Refresh();
    }

    float armyBarSliderHeight = -1f;
    int armyBarButtonCount = -1;
    void RefreshArmyActionLayout()
    {
        if (armyActionGrid == null) return;
        var rect = armyActionGrid.transform as RectTransform;
        var parent = rect != null ? rect.parent as RectTransform : null;
        if (rect == null || parent == null) return;
        var sliderRect = sliderPanel != null ? sliderPanel.transform as RectTransform : null;
        bool sliderVisible = IsPanelOpen(sliderPanel);
        float sliderHeight = sliderVisible && sliderRect != null ? sliderRect.rect.height : 0f;
        float width = parent.rect.width;
        int count = 0;
        foreach (Transform child in rect) if (child.gameObject.activeSelf) count++;
        bool pickerVisible = armySelectionButton != null && armySelectionButton.gameObject.activeSelf;
        if (Mathf.Approximately(width, armyActionGridWidth) && Mathf.Approximately(sliderHeight, armyBarSliderHeight)
            && count == armyBarButtonCount && pickerVisible == armyActionProductionVisible) return;
        armyActionGridWidth = width;
        armyBarSliderHeight = sliderHeight;
        armyBarButtonCount = count;
        armyActionProductionVisible = pickerVisible;
        float pickerWidth = pickerVisible ? Mathf.Min(300f, width * .32f) : 0f;
        rect.offsetMin = new Vector2(pickerWidth > 0f ? pickerWidth + 8f : 0f, rect.offsetMin.y);
        rect.offsetMax = new Vector2(0f, rect.offsetMax.y);
        float available = Mathf.Max(1f, width - pickerWidth - (pickerWidth > 0f ? 8f : 0f));
        float cellWidth = Mathf.Min(180f, available / 3.25f);
        armyActionGrid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        armyActionGrid.constraintCount = 4;
        armyActionGrid.spacing = new Vector2(-cellWidth * .25f, 8f);
        armyActionGrid.cellSize = new Vector2(cellWidth, 64f);
        float bottom = sliderVisible ? sliderHeight + 8f : 0f;
        rect.anchoredPosition = new Vector2(rect.anchoredPosition.x, bottom);
        // A picker placed directly in the shared bar must not move the whole bar.
        if (armySelectionRoot != null && armySelectionRoot != parent)
            armySelectionRoot.anchoredPosition = new Vector2(armySelectionRoot.anchoredPosition.x, bottom);
        if (armySelectionButton != null)
        {
            var picker = armySelectionButton.transform as RectTransform;
            if (picker != null)
            {
                picker.anchorMin = picker.anchorMax = Vector2.zero;
                picker.pivot = Vector2.zero;
                picker.anchoredPosition = new Vector2(0f, armySelectionRoot == parent ? bottom : 0f);
                picker.sizeDelta = new Vector2(Mathf.Max(1f, pickerWidth), 64f);
            }
        }
        LayoutRebuilder.ForceRebuildLayoutImmediate(rect);
    }

    void BindControls(bool bind)
    {
        ResolveDiplomacyActionButtons();
        BindEconomicInvestmentControls(bind);
        BindResearchControls(bind);
        BindMilitaryProduction(bind);
        BindPeaceControls(bind);
        BindMapModeControls(bind);
        Bind(mapModePanelToggleButton, ToggleMapModePanel, bind);
        Bind(endTurnButton, EndTurn, bind);
        Bind(openDiplomacyButton, OpenDiplomaticMapFromMenu, bind);
        Bind(openEconomyButton, OpenEconomyPanel, bind);
        Bind(openProductionButton, OpenProductionPanel, bind);
        Bind(declareWarButton, DeclareWar, bind);
        Bind(nonAggressionButton, MakeNonAggression, bind);
        Bind(ultimatumButton, IssueUltimatum, bind);
        Bind(allianceButton, MakeAlliance, bind);
        Bind(tradePactButton, MakeTradePact, bind);
        Bind(militaryAccessButton, MakeMilitaryAccess, bind);
        Bind(improveRelationshipButton, ImproveRelationship, bind);
        Bind(deteriorateRelationshipButton, DeteriorateRelationship, bind);
        Bind(altPaneller.confirmRecruitButton, ConfirmRecruit, bind);
        Bind(altPaneller.openRecruitButton, OpenRecruitPanel, bind);
        Bind(altPaneller.openMoveButton, OpenMovePanel, bind);
        Bind(altPaneller.cancelRecruitButton, CancelRecruit, bind);
        Bind(altPaneller.confirmMoveButton, ConfirmMove, bind);
        Bind(altPaneller.cancelMoveButton, CancelMove, bind);
        Bind(altPaneller.recruitSlider, OnSliderChanged, bind);
        Bind(altPaneller.moveSlider, OnSliderChanged, bind);
        Bind(altPaneller.openDisbandButton, OpenDisbandPanel, bind);
        Bind(altPaneller.confirmDisbandButton, ConfirmDisband, bind);
        Bind(altPaneller.cancelDisbandButton, CancelDisband, bind);
        Bind(altPaneller.disbandSlider, OnDisbandSliderChanged, bind);
        Bind(yonetimPaneli.taxSlider, OnTaxChanged, bind);
        Bind(yonetimPaneli.populationSlider, OnPopulationChanged, bind);
    }

    static void Bind(Button button, UnityAction action, bool bind)
    {
        if (button == null) return;
        if (bind) { button.onClick.AddListener(action); SoundEffectManager.EnsureInstance()?.HookButton(button); }
        else button.onClick.RemoveListener(action);
    }

    void BindMapModeControls(bool bind)
    {
        BindMapModeButton(politicalMapModeButton, ShowPoliticalMap, bind);
        BindMapModeButton(populationMapModeButton, ShowPopulationMap, bind);
        BindMapModeButton(economyMapModeButton, ShowEconomyMap, bind);
        BindMapModeButton(militaryMapModeButton, ShowMilitaryMap, bind);
        BindMapModeButton(buildingMapModeButton, ShowBuildingMap, bind);
        BindMapModeButton(diplomaticMapModeButton, ShowDiplomaticMap, bind);
    }

    static void BindMapModeButton(Button button, UnityAction action, bool bind)
    {
        if (button == null) return;
        button.onClick.RemoveListener(action);
        if (bind) { button.onClick.AddListener(action); SoundEffectManager.EnsureInstance()?.HookButton(button); }
    }

    void ShowPoliticalMap() => MapManager.Instance?.ShowPoliticalMap();
    void ShowPopulationMap() => MapManager.Instance?.ShowPopulationMap();
    void ShowEconomyMap() => MapManager.Instance?.ShowEconomyMap();
    void ShowMilitaryMap() => MapManager.Instance?.ShowMilitaryMap();
    void ShowBuildingMap() => MapManager.Instance?.ShowBuildingMap();
    void ShowDiplomaticMap()
    {
        MapManager.Instance?.ShowDiplomaticMap();
        OpenDiplomacyPanel();
    }

    void OpenDiplomaticMapFromMenu()
    {
        ShowDiplomaticMap();
    }

    public bool IsMapModePanelOpen => mapModePanel != null && mapModePanel.activeSelf;

    public void ToggleMapModePanel()
    {
        if (mapModePanel == null) return;
        mapModePanel.SetActive(!mapModePanel.activeSelf);
    }

    public void OpenMapModePanel()
    {
        if (mapModePanel != null) mapModePanel.SetActive(true);
    }

    public void CloseMapModePanel()
    {
        if (mapModePanel != null) mapModePanel.SetActive(false);
    }

    static void Bind(Slider slider, UnityAction<float> action, bool bind)
    {
        if (slider == null) return;
        slider.onValueChanged.RemoveListener(action);
        if (bind) slider.onValueChanged.AddListener(action);
    }

    public void RefreshAll()
    {
        if (TurnManager.Instance != null && TurnManager.Instance.IsPresentationRefreshSuppressed) return;
        refreshPending = false;
        if (movementVisualsRefreshPending) SyncActiveMovementVisuals();
        if (displayedPlayerTag != PlayerTag)
        {
            CancelRecruit();
            CancelMove();
            selectedProvinceId = "";
            displayedPlayerTag = PlayerTag;
        }
        ProvinceData province = MapManager.Instance?.GetProvince(selectedProvinceId);
        // Vilayet bilgi/diplomasi görünümü fiili denetleyeni gösterir; asker,
        // bina ve yönetim yetkileri aşağıdaki kontrollerde yasal OwnerTag'e bağlı kalır.
        selectedCountryTag = province != null && !province.IsSea ? province.DisplayedOwnerTag : "";
        RefreshPlayerCountryFlag();
        RefreshActionPointTexts();
        EconomyManager eco = EconomyManager.Instance;
        double netIncome = eco != null ? eco.GetTurnFinancePreview(PlayerTag).cashNetAfterDebt : 0d;
        SetText(treasuryText, eco != null ? eco.GetPeaceAdjustedTreasury(PlayerTag).ToString("N0") : "—");
        SetText(turnIncomeText, eco != null
            ? netIncome.ToString("+#,0;-#,0;0")
            : "");
        SetNetIncomeColor(turnIncomeText, netIncome, ref positiveTurnIncomeColor);
        SetText(turnCountText, TurnManager.Instance != null
            ? TurnManager.Instance.CurrentTurn.ToString("N0") : "—");
        RefreshDiplomacy();
        RefreshArmySelectionList();
        RefreshArmyControls();
        RefreshManagementPanel();
        RefreshResearch();
        RefreshBuildings();
        SetInteractable(endTurnButton, TurnManager.Instance != null);
    }

    void OnTaxChanged(float value) => ChangeManagementBudget(0);
    void OnPopulationChanged(float value) => ChangeManagementBudget(2);
    void OnPopulationWorldInitialized() { feedbackMessages.Clear(); refreshPending = true; }

    void ChangeManagementBudget(int field)
    {
        if (updatingManagementSliders || yonetimPaneli == null) return;
        EconomyManager eco = EconomyManager.Instance;
        if (eco == null || !HasPlayerCountry || HasForeignTarget) return;
        var budget = eco.GetManagementBudget(PlayerTag);
        if (field == 0 && yonetimPaneli.taxSlider != null) budget.taxRate = yonetimPaneli.taxSlider.normalizedValue;
        if (field == 2 && yonetimPaneli.populationSlider != null) budget.populationRate = yonetimPaneli.populationSlider.normalizedValue;
        SoundEffectManager.Play(SoundEffectManager.Effect.GoldSlider);
        eco.SetManagementBudget(PlayerTag, budget.taxRate, budget.bureaucracyRate, budget.populationRate);
        RefreshAll();
    }

    void RefreshManagementPanel()
    {
        if (yonetimPaneli == null) return;
        RefreshEconomicInvestment();
        EconomyManager eco = EconomyManager.Instance;
        bool ready = eco != null && HasPlayerCountry;
        var budget = ready ? eco.GetManagementBudget(PlayerTag) : default;
        var finance = ready ? eco.GetTurnFinancePreview(PlayerTag) : null;
        float gross = finance != null ? (float)finance.grossIncome : 0f;
        float military = finance != null ? finance.upkeep : 0f;
        double net = finance != null ? finance.cashNetAfterDebt : 0d;
        double expense = gross - net;
        SetText(yonetimPaneli.treasuryText, ready ? eco.GetPeaceAdjustedTreasury(PlayerTag).ToString("N0") : "—");
        SetText(yonetimPaneli.grossIncomeText, ready ? gross.ToString("N0") : "—");
        SetText(yonetimPaneli.expenseText, ready ? expense.ToString("N0") : "—");
        SetText(yonetimPaneli.netIncomeText, ready ? net.ToString("N0") : "—");
        SetNetIncomeColor(yonetimPaneli.netIncomeText, net, ref positiveManagementNetColor);
        if (yonetimPaneli.totalTroopsText != null)
            SetText(yonetimPaneli.totalTroopsText, ready ? (ArmyManager.Instance != null
                ? ArmyManager.Instance.GetCountryTroopCount(PlayerTag, eco) : eco.GetTotalTroops(PlayerTag)).ToString("N0") : "—");
        if (yonetimPaneli.populationGrowthText != null)
        {
            var preview = ready ? eco.GetCountryPopulationGrowthPreview(PlayerTag) : default;
            var culture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            SetText(yonetimPaneli.populationGrowthText, ready
                ? "+" + preview.Births.ToString("N0", culture) + " / tur" : "—");
        }
        SetBudgetSlider(yonetimPaneli.taxSlider, yonetimPaneli.taxPercentText, budget.taxRate, ready && !HasForeignTarget);
        SetBudgetSlider(yonetimPaneli.populationSlider, yonetimPaneli.populationPercentText, budget.populationRate, ready && !HasForeignTarget);
        float paidMilitary = finance != null ? (float)finance.militaryPaid : 0f;
        float militaryRate = gross > 0f ? paidMilitary / gross : 0f;
        SetBudgetSlider(yonetimPaneli.militarySlider, yonetimPaneli.militaryPercentText, militaryRate, false);

        // Yönetim satırlarında yalnızca miktar gösterilir.
        SetManagementSummary(ResolveManagementSummaryText(
            yonetimPaneli.taxSlider, yonetimPaneli.taxPercentText), gross, budget.taxRate, true);
        SetManagementSummary(ResolveManagementSummaryText(
            yonetimPaneli.populationSlider, yonetimPaneli.populationPercentText),
            finance != null ? (float)finance.populationInvestment : 0f, budget.populationRate, false);
        TMP_Text militarySummary = ResolveManagementSummaryText(yonetimPaneli.militarySlider, yonetimPaneli.militaryPercentText);
        SetManagementSummary(militarySummary, paidMilitary, militaryRate, false);
        if (militarySummary != null && finance != null && finance.militaryShortfall > 0f)
            militarySummary.text += $" (bakım açığı {finance.militaryShortfall:N0})";
    }

    static long GetManagementPopulationGrowth(EconomyManager economy, string tag)
    {
        return economy != null ? economy.GetCountryPopulationGrowthPreview(tag).Births : 0L;
    }

    void SetBudgetSlider(Slider slider, TMP_Text label, double rate, bool interactable)
    {
        if (slider != null)
        {
            updatingManagementSliders = true;
            try
            {
                slider.interactable = interactable;
                slider.wholeNumbers = false;
                slider.minValue = 0f;
                slider.maxValue = 100f;
                slider.SetValueWithoutNotify((float)(CountryFinanceRules.Rate(rate) * 100d));
            }
            finally { updatingManagementSliders = false; }
        }
        // Eski referans slider'ın içindeki yüzde TMP'sine işaret ediyorsa
        // artık orada metin bırakma. Referans dışarıdaki altın metnine
        // atanmışsa SetManagementSummary onu aşağıda günceller.
        if (slider != null && label != null && IsDescendantOf(label.transform, slider.transform))
            SetText(label, "");
        ClearInlineSliderPercentTexts(slider);
    }

    static TMP_Text ResolveManagementSummaryText(Slider slider, TMP_Text assigned)
    {
        if (assigned != null && (slider == null || !IsDescendantOf(assigned.transform, slider.transform)))
            return assigned;

        if (slider == null) return assigned;
        Transform row = FindManagementRow(slider.transform);
        if (row == null) return null;

        // Kullanıcının yeni alan adı varsa doğrudan onu kullan.
        TMP_Text named = FindTextByObjectName(row,
            "HarcananAltinVeSliderYuzde", "HarcananAltınVeSliderYüzde",
            "AltinVeSliderYuzde", "AltınVeSliderYüzde");
        if (named != null && !IsDescendantOf(named.transform, slider.transform)) return named;

        // Ekrandaki altın + New Text grubu adlandırılmamış olsa bile
        // `altin` kapsayıcısındaki TMP alanını kullan.
        Transform goldRoot = FindDescendantByObjectName(row, "altin");
        TMP_Text goldText = goldRoot != null ? goldRoot.GetComponentInChildren<TMP_Text>(true) : null;
        return goldText != null && !IsDescendantOf(goldText.transform, slider.transform) ? goldText : null;
    }

    static void ClearInlineSliderPercentTexts(Slider slider)
    {
        if (slider == null) return;
        foreach (TMP_Text text in slider.GetComponentsInChildren<TMP_Text>(true))
        {
            if (text == null) continue;
            string current = text.text ?? "";
            string name = text.name ?? "";
            if (current.Contains("%") || name.IndexOf("yuzde", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("yüzde", StringComparison.OrdinalIgnoreCase) >= 0)
                text.text = "";
        }
    }

    static Transform FindManagementRow(Transform slider)
    {
        for (Transform current = slider; current != null; current = current.parent)
            if (current.name.StartsWith("AltKisim", StringComparison.OrdinalIgnoreCase)) return current;
        return null;
    }

    static TMP_Text FindTextByObjectName(Transform root, params string[] names)
    {
        if (root == null) return null;
        foreach (TMP_Text text in root.GetComponentsInChildren<TMP_Text>(true))
            foreach (string name in names)
                if (string.Equals(text.name, name, StringComparison.OrdinalIgnoreCase)) return text;
        return null;
    }

    static Transform FindDescendantByObjectName(Transform root, string objectName)
    {
        if (root == null) return null;
        if (string.Equals(root.name, objectName, StringComparison.OrdinalIgnoreCase)) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform found = FindDescendantByObjectName(root.GetChild(i), objectName);
            if (found != null) return found;
        }
        return null;
    }

    static bool IsDescendantOf(Transform child, Transform ancestor)
    {
        for (Transform current = child; current != null; current = current.parent)
            if (current == ancestor) return true;
        return false;
    }

    static void SetManagementSummary(TMP_Text text, float amount, double rate, bool income, bool unbounded = false)
    {
        if (text == null) return;
        string sign = income ? "+" : "-";
        text.text = $"{sign}{Mathf.Max(0f, amount):N0}";
    }

    public void RefreshPlayerCountryFlag()
    {
        ResolvePresentationRoots();
        Sprite flag = CountryFlagDatabase.GetFlagSprite(PlayerTag);
        ApplyFlagToArea(playerCountryFlagRect, ref playerCountryFlagImage, flag);
        ApplyFlagToArea(yonetimPaneli.playerCountryFlagRect,
            ref yonetimPaneli.playerCountryFlagImage, flag);
    }

    static void ResolveFlagImage(RectTransform area, ref Image image)
    {
        if (area != null && (image == null || image.rectTransform != area))
            image = area.GetComponent<Image>() ?? area.GetComponentInChildren<Image>(true);
    }

    void ResolvePresentationRoots()
    {
        // The HUD component is on Canvas; scene panels live directly under its
        // SafeArea child. Do not confuse them with similarly named menu buttons.
        Transform panelsRoot = FindDirectChild(transform, "SafeArea") ?? transform;
        if (sliderPanel == null) sliderPanel = FindDescendant(transform, "SliderPanel")?.gameObject;
        if (diplomacyPanel == null) diplomacyPanel = FindDirectChild(panelsRoot, "diplomasi")?.gameObject;
        if (economyPanel == null) economyPanel = FindDirectChild(panelsRoot, "ekonomi")?.gameObject;
        if (productionPanel == null) productionPanel = FindDirectChild(panelsRoot, "Uretim")?.gameObject;
        if (populationPanel == null) populationPanel = FindDirectChild(panelsRoot, "Nüfus", "Nufus")?.gameObject;
        if (yonetimPaneli.playerCountryFlagRect == null)
        {
            Transform managementRoot = FindAncestorByName(
                yonetimPaneli.taxSlider != null ? yonetimPaneli.taxSlider.transform : null,
                "ekonomi");
            if (managementRoot == null)
                managementRoot = FindDescendant(transform, "ekonomi");
            yonetimPaneli.playerCountryFlagRect = FindDescendant(managementRoot, "bayrakBasilanYer") as RectTransform;
        }
        ResolveFlagImage(yonetimPaneli.playerCountryFlagRect,
            ref yonetimPaneli.playerCountryFlagImage);
        if (openDiplomacyButton == null || openEconomyButton == null || openProductionButton == null)
        {
            Transform menusRoot = FindDescendant(transform, "Menuler");
            Transform menuContent = FindDescendant(menusRoot, "İçerik")
                ?? FindDescendant(menusRoot, "Icerik");
            if (openEconomyButton == null)
                openEconomyButton = FindDirectChild(menuContent, "Ekonomi")?.GetComponent<Button>();
            if (openProductionButton == null)
                openProductionButton = FindDirectChild(menuContent, "Uretim")?.GetComponent<Button>();
            if (openDiplomacyButton == null)
            {
                Transform menuDiplomacyButton = FindDirectChild(menuContent, "Diplomasi");
                openDiplomacyButton = menuDiplomacyButton != null
                    ? menuDiplomacyButton.GetComponent<Button>()
                    : FindDescendant(transform, "Diplomasi")?.GetComponent<Button>();
            }
        }
        if (altPaneller == null) altPaneller = new ArmyPanels();
        if (altPaneller.recruitPanel == null) altPaneller.recruitPanel = FindDescendant(transform, "OrduBasma")?.gameObject;
        if (altPaneller.movePanel == null) altPaneller.movePanel = FindDescendant(transform, "OrduTasima")?.gameObject;
        if (diplomacyCountryFlagRect == null)
            diplomacyCountryFlagRect = FindDescendant(diplomacyPanel != null ? diplomacyPanel.transform : null, "SecilenUlkeBayragi") as RectTransform;
        ResolveFlagImage(diplomacyCountryFlagRect, ref diplomacyCountryFlagImage);
        if (diplomacyPopulationText == null)
            diplomacyPopulationText = ResolveDiplomacyPopulationText();
        ResolveDiplomacyResearchText();
        // Aynı şablon adları Canvas'ta birden fazla diplomasi görünümünde var.
        // Bayrakları yalnızca aktif diplomasi panelinin satırlarında üret.
        Transform relationRoot = diplomacyPanel != null ? diplomacyPanel.transform : transform;
        warFlags.Resolve(relationRoot, "BayrakBasilanObjeSavas", warFlagTemplate, this);
        friendFlags.Resolve(relationRoot, "BayrakBasilanObjeDost", friendFlagTemplate, this);
        rivalFlags.Resolve(relationRoot, "BayrakBasilanObjeHasim", rivalFlagTemplate, this);
        allianceFlags.Resolve(relationRoot, "BayrakBasilanObjeIttifak", allianceFlagTemplate, this);
    }

    static Transform FindDescendant(Transform root, string objectName)
    {
        if (root == null) return null;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            if (child.name == objectName) return child;
            Transform found = FindDescendant(child, objectName);
            if (found != null) return found;
        }
        return null;
    }

    TMP_Text ResolveDiplomacyPopulationText()
    {
        if (diplomacyPanel == null) return null;
        Transform details = FindDescendant(diplomacyPanel.transform, "Detaylar");
        if (details == null) return null;
        Transform populationRow = FindDirectChild(details, "Nufus", "Nüfus", "ToplamNufus", "ToplamNüfus");
        // Mevcut satırdaki değer objesinin adı VilayetSayisi olabilir; satırı esas al.
        return populationRow != null ? populationRow.GetComponentInChildren<TMP_Text>(true) : null;
    }

    static Transform FindDirectChild(Transform root, params string[] objectNames)
    {
        if (root == null || objectNames == null) return null;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform child = root.GetChild(i);
            foreach (string objectName in objectNames)
                if (string.Equals(child.name, objectName, StringComparison.OrdinalIgnoreCase)) return child;
        }
        return null;
    }

    static Transform FindAncestorByName(Transform start, string objectName)
    {
        for (Transform current = start; current != null; current = current.parent)
            if (current.name == objectName) return current;
        return null;
    }

    static void ApplyFlag(Image image, Sprite flag)
    {
        if (image == null) return;
        image.sprite = flag;
        image.preserveAspect = false;
        image.type = Image.Type.Simple;
        image.useSpriteMesh = false;
        image.color = Color.white;
        image.enabled = flag != null;
    }

    static void ApplyFlagToArea(RectTransform area, ref Image imageRef, Sprite flag)
    {
        if (area != null)
        {
            ResolveFlagImage(area, ref imageRef);
            ApplyFlag(imageRef, flag);

            SVGImage svgImage = area.GetComponent<SVGImage>()
                ?? area.GetComponentInChildren<SVGImage>(true);
            if (svgImage != null)
            {
                svgImage.sprite = flag;
                svgImage.preserveAspect = false;
                svgImage.color = Color.white;
                svgImage.enabled = flag != null;
            }

            return;
        }

        // Eski sahne kayıtlarında yalnız Image referansı bulunabilir.
        ApplyFlag(imageRef, flag);
    }

    void RefreshDiplomacy()
    {
        if (diplomacyPopulationText == null)
            diplomacyPopulationText = ResolveDiplomacyPopulationText();
        EconomyManager eco = EconomyManager.Instance;
        DiplomacyManager dip = DiplomacyManager.Instance;
        string name = selectedCountryTag;
        if (CountryManager.Instance != null && CountryManager.Instance.countries.TryGetValue(selectedCountryTag, out CountryData country))
            name = country.DisplayName;
        SetText(diplomacyCountryNameText, string.IsNullOrEmpty(name) ? "" : name);
        SetText(diplomacyRelationText, dip != null && HasForeignTarget ? dip.GetRelationScore(selectedCountryTag, PlayerTag).ToString("0.##") : "—");
        MapManager map = MapManager.Instance;
        int controlledProvinceCount = 0;
        if (map != null && !string.IsNullOrEmpty(selectedCountryTag))
        {
            // İşgal edilen topraklar eklenir, işgal altındaki kendi toprakları sayılmaz.
            foreach (ProvinceData province in map.GetAllProvinces())
                if (province != null && province.IsLand && province.ControllerTag == selectedCountryTag)
                    controlledProvinceCount++;
        }
        SetText(diplomacyProvinceCountText, map != null && !string.IsNullOrEmpty(selectedCountryTag)
            ? controlledProvinceCount.ToString("N0") : "—");
        SetText(diplomacyEconomyText, eco != null && !string.IsNullOrEmpty(selectedCountryTag)
            ? eco.GetTotalEconomy(selectedCountryTag).ToString("N0") : "—");
        SetText(diplomacyPopulationText, eco != null && !string.IsNullOrEmpty(selectedCountryTag)
            ? eco.GetTotalPopulation(selectedCountryTag).ToString("N0") : "—");
        SetDiplomacyTargetFlag(selectedCountryTag);
        var research = eco != null ? eco.GetResearchState(selectedCountryTag) : null;
        SetText(diplomacyResearchText, research != null ? ResearchRules.FormatScore(research.score) : "—");
        RefreshDiplomacyLayout();
        bool ready = HasForeignTarget && dip != null;
        bool war = ready && dip.IsAtWar(PlayerTag, selectedCountryTag);
        SetInteractable(declareWarButton, ready && dip.EvaluateAction(new DiplomaticActionRequest(PlayerTag, selectedCountryTag, DiplomaticActionKind.DeclareWar)).Legal);
        SetInteractable(peaceAgreementButton, war);
        SetInteractable(allianceButton, ready && (dip.IsAllianceActive(PlayerTag, selectedCountryTag) || dip.CanSubmitAgreement(PlayerTag, selectedCountryTag, DiplomaticAgreementType.Alliance, out _)));
        SetInteractable(tradePactButton, ready && (dip.IsTradePactActive(PlayerTag, selectedCountryTag) || dip.CanSubmitAgreement(PlayerTag, selectedCountryTag, DiplomaticAgreementType.Trade, out _)));
        SetInteractable(militaryAccessButton, ready && (dip.CanCancelAgreement(PlayerTag, selectedCountryTag, DiplomaticAgreementType.MilitaryAccess) || dip.CanSubmitAgreement(PlayerTag, selectedCountryTag, DiplomaticAgreementType.MilitaryAccess, out _)));
        SetInteractable(nonAggressionButton, ready && dip.CanSubmitAgreement(PlayerTag, selectedCountryTag, DiplomaticAgreementType.NonAggression, out _));
        SetInteractable(improveRelationshipButton, ready && dip.EvaluateAction(new DiplomaticActionRequest(PlayerTag, selectedCountryTag, DiplomaticActionKind.ImproveRelations)).Legal);
        SetInteractable(deteriorateRelationshipButton, ready && dip.EvaluateAction(new DiplomaticActionRequest(PlayerTag, selectedCountryTag, DiplomaticActionKind.DeteriorateRelations)).Legal);
        SetInteractable(ultimatumButton, ready && dip.CanIssueUltimatum(PlayerTag, selectedCountryTag, out _));
        RefreshPeaceDiplomacy(ready, war);
    }

    public void OnProvinceClicked(string provinceId, string provinceName)
    {
        if (BlocksArmySelectionMapInput) return;
        ProvinceData clickedProvince = MapManager.Instance?.GetProvince(provinceId);
        if (clickedProvince == null ||
            (MapManager.Instance != null && !MapManager.Instance.CanInteractWithProvinces)) return;
        SetVisible(economyPanel, false);
        RememberExclusiveMainPanelState();
        if (clickedProvince.IsLake) { ClosePanelsForSeaProvince(); return; }
        if (peaceSelecting) { SelectPeaceProvince(provinceId); return; }

        if (MapManager.Instance != null && MapManager.Instance.CurrentMapMode == MapMode.Diplomatic && clickedProvince.IsLand)
        {
            if (displayedPlayerTag != PlayerTag) RefreshAll();
            selectedProvinceId = provinceId;
            OpenDiplomacyPanel();
            return;
        }

        HandleProvinceClicked(provinceId, provinceName);
        // A confirmed move clears selection; the confirming click must not select its destination again.
        if (peaceTerms != null || (string.IsNullOrEmpty(selectedProvinceId) && string.IsNullOrEmpty(moveFromId))) return;

        // Movement target selection can return early; panel selection still follows the click.
        if (selectedProvinceId != provinceId)
        {
            selectedProvinceId = provinceId;
            RefreshAll();
        }
        if (clickedProvince.IsSea) ClosePanelsForSeaProvince();
        else if (clickedProvince.IsLand && string.Equals(clickedProvince.OwnerTag, PlayerTag, StringComparison.OrdinalIgnoreCase)) CloseDiplomacyPanel();
        else if (!string.IsNullOrEmpty(clickedProvince.OwnerTag)) OpenExclusiveMainPanel(diplomacyPanel);
    }

    void HandleProvinceClicked(string provinceId, string provinceName)
    {
        RefreshAll(); // Oyuncu değişmişse önce bekleyen eski emri temizle.
        if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
        {
            ToggleArmyMultiSelection(provinceId);
            return;
        }
        if (multiMoveSources.Count > 0)
        {
            bool confirm = IsMovementTargetDoubleClick(provinceId) && provinceId == moveToId;
            if (confirm) ConfirmMove();
            else SelectMultipleMoveTarget(provinceId);
            return;
        }
        bool sameSeaCombat = provinceId == moveFromId && ArmyManager.Instance?.CanAttackFleetInSameProvince(PlayerTag, provinceId) == true;
        if (!militaryProductionSelectionActive && !string.IsNullOrEmpty(moveFromId) && (provinceId != moveFromId || sameSeaCombat))
        {
            var army = ArmyManager.Instance;
            bool editable = army != null && army.TryGetEditableMovement(PlayerTag, moveFromId, provinceId, out _, out _);
            if (GetMovement().CanIssueMove || editable)
            {
                bool doubleClick = IsMovementTargetDoubleClick(provinceId);
                if (doubleClick && provinceId == moveToId) ConfirmMove();
                else if (movementOpenedByButton || doubleClick) SelectMoveTarget(provinceId);
                return;
            }
        }
        if (selectedProvinceId != provinceId)
        {
            // An explicit production choice belongs to its province, including tier 1.
            // Switching provinces must not be interpreted as an old army's move target.
            if (militaryProductionSelectionActive) CancelMove();
            selectedRecruitTier = 1;
            selectedRecruitIsShip = false;
            militaryProductionSelectionActive = false;
        }
        selectedProvinceId = provinceId;
        CancelRecruit();
        RefreshAll(); // Kaynaktan farklı hedef seçerken de ülke/bayrak son tıklamayı izler.

        ProvinceData selectedProvince = MapManager.Instance?.GetProvince(provinceId);
        ArmyManager.MovementAvailability selectedMovement = GetMovementForProvince(provinceId);
        bool hasPlayerArmy = selectedMovement.CanIssueMove && selectedMovement.MovableTroops > 0
            && selectedMovement.TroopOwnerTag == PlayerTag;
        if (!hasPlayerArmy && ArmyManager.Instance != null)
            hasPlayerArmy = ArmyManager.Instance.TryGetEditableMovement(PlayerTag, provinceId, null, out _, out _);
        bool isForeignLand = selectedProvince != null && !selectedProvince.IsSea
            && !string.IsNullOrEmpty(selectedProvince.OwnerTag) && selectedProvince.OwnerTag != PlayerTag;
        if (isForeignLand)
        {
            bool atWar = DiplomacyManager.Instance != null
                && DiplomacyManager.Instance.IsAtWar(PlayerTag, selectedProvince.OwnerTag);
            bool hasAccess = DiplomacyManager.Instance != null
                && DiplomacyManager.Instance.IsMilitaryAccessActive(PlayerTag, selectedProvince.OwnerTag);
            bool selectingMoveTarget = !string.IsNullOrEmpty(moveFromId);
            if (selectingMoveTarget && !atWar && !hasAccess)
            {
                CancelMove();
                selectingMoveTarget = false;
            }

            // Oyuncunun ordusunun bulunduğu işgal vilayeti bir hareket kaynağıdır.
            // Kaynak ordu yoksa yabancı vilayet diplomasi ekranını açmaya devam eder.
            if (!selectingMoveTarget && !hasPlayerArmy)
            {
                CancelMove();
                return;
            }
        }

        if (!string.IsNullOrEmpty(moveFromId))
        {
            ArmyManager.MovementAvailability source = GetMovement();
            if (source.CanIssueMove || (ArmyManager.Instance != null
                && ArmyManager.Instance.TryGetEditableMovement(PlayerTag, moveFromId, null, out _, out _)))
            {
                if (provinceId == moveFromId)
                {
                    // Kaynağa tekrar tıklamak hedef onayını sıfırlar; üretim açık kalır.
                    moveToId = "";
                    editingMovementOrderId = 0;
                    movementClickTarget = "";
                    MapArrowDrawer.Instance?.ClearArrow();
                    SetVisible(altPaneller.movePanel, false);
                    SetArmySliderPanels(false, movementOpenedByButton);
                }
                return;
            }
            CancelMove();
        }

        ArmyManager.MovementAvailability movement = selectedMovement;
        if (IsPlayerOwnedLandProvince())
        {
            // Asker varsa sonraki vilayet tiklamasi hareket hedefi olarak kalir;
            // hareket arayuzu ise oyuncu bilerek acana kadar gizli tutulur.
            if (hasPlayerArmy)
            {
                moveFromId = provinceId;
                ConfigureSlider(altPaneller.moveSlider, movement.MovableTroops);
                altPaneller.moveSlider?.SetValueWithoutNotify(movement.MovableTroops);
            }
            RefreshArmyControls();
            SetArmySliderPanels(false, false);
            return;
        }

        // Deniz orduları ve oyuncunun işgal altında tuttuğu yabancı vilayetlerdeki
        // birlikler kaynak olarak seçilebilir; üretim paneli bu vilayetlerde açılmaz.
        if (hasPlayerArmy && selectedProvince != null && (selectedProvince.IsSea || isForeignLand))
        {
            moveFromId = provinceId;
            moveToId = "";
            moveUsesRoute = false;
            ConfigureSlider(altPaneller.moveSlider, movement.MovableTroops);
            altPaneller.moveSlider?.SetValueWithoutNotify(movement.MovableTroops);
            SetArmySliderPanels(false, movementOpenedByButton);
            ShowFeedback(selectedProvince.IsSea
                ? "Denizdeki ordunuz seçildi; hareket hedefi için haritadan bir bölge seçin."
                : "İşgal ordunuz seçildi; hareket hedefi için haritadan bir vilayet seçin.");
            RefreshArmyControls();
        }
    }

    public void BeginSelectedArmyMovement(string provinceId)
    {
        if (altPaneller == null) return;
        militaryProductionSelectionActive = false;
        CancelRecruit();
        CancelMove();
        movementOpenedByButton = true;
        selectedProvinceId = provinceId;
        moveFromId = provinceId;
        var movement = GetMovementForProvince(provinceId);
        ConfigureSlider(altPaneller.moveSlider, movement.MovableTroops);
        altPaneller.moveSlider?.SetValueWithoutNotify(movement.MovableTroops);
        SetArmySliderPanels(false, true);
        ShowFeedback("Birlik grubu seçildi; hareket hedefini seçin.");
        RefreshArmyControls();
    }

    public bool IsArmyMovementTarget(string provinceId)
        => multiMoveSources.Count > 0 || (!militaryProductionSelectionActive && !string.IsNullOrEmpty(moveFromId)
            && (provinceId != moveFromId || ArmyManager.Instance?.CanAttackFleetInSameProvince(PlayerTag, provinceId) == true));

    public void ClearSelection()
    {
        CloseArmySelectionList();
        CancelRecruit();
        CancelMove();
        CancelDisband();
        selectedProvinceId = "";
        selectedCountryTag = "";
        selectedRecruitTier = 1;
        selectedRecruitIsShip = false;
        militaryProductionSelectionActive = false;
        MapManager.Instance?.ClearProvinceSelection();
        ArmyManager.Instance?.ClearArmyProfileSelection();
        TroopLabelManager.Instance?.RefreshArmySelectionVisuals();
        HideSliderPanel();
        CloseMainPanels();
        RefreshAll();
    }

    int GetRecruitMax()
    {
        if (!IsPlayerOwnedLandProvince()) return 0;
        return MilitaryProductionMax(selectedRecruitTier, selectedRecruitIsShip);
    }

    bool IsPlayerOwnedLandProvince()
    {
        ProvinceData province = MapManager.Instance?.GetProvince(selectedProvinceId);
        return HasPlayerCountry && province != null && province.IsLand && province.OwnerTag == PlayerTag
            && EconomyManager.Instance?.GetProvince(selectedProvinceId) != null;
    }

    ArmyManager.MovementAvailability GetMovement()
    {
        string from = string.IsNullOrEmpty(moveFromId) ? selectedProvinceId : moveFromId;
        return GetMovementForProvince(from);
    }

    ArmyManager.MovementAvailability GetMovementForProvince(string provinceId)
    {
        return HasPlayerCountry && ArmyManager.Instance != null
            ? ArmyManager.Instance.GetMovementAvailability(provinceId, PlayerTag) : default;
    }

    void RefreshArmyControls()
    {
        RefreshArmyPointCosts();
        RefreshRecruitTitle();
        bool ready = CanOpenProvincePanels() && TurnManager.Instance?.IsTransitioning != true;
        SetInteractable(altPaneller.openRecruitButton, ready && IsPlayerOwnedLandProvince());
        if (altPaneller.openMoveButton != null)
            SetVisible(altPaneller.openMoveButton.gameObject, HasArmyForSelection());
        SetInteractable(altPaneller.openMoveButton, ready && CanOpenSelectedArmyMovement());
        int recruitMax = GetRecruitMax();
        ArmyManager.MovementAvailability movement = GetMovement();
        int moveMax = movement.CanIssueMove ? movement.MovableTroops : 0;
        if (editingMovementOrderId > 0 && ArmyManager.Instance != null
            && ArmyManager.Instance.TryGetEditableMovement(PlayerTag, moveFromId, moveToId, out int orderId, out int reserved)
            && orderId == editingMovementOrderId) moveMax += reserved;
        if (multiMoveSources.Count > 0) moveMax = GetMultipleMoveAmount();
        ConfigureSlider(altPaneller.recruitSlider, recruitMax);
        ConfigureSlider(altPaneller.moveSlider, moveMax);
        if (multiMoveSources.Count > 0 && altPaneller.moveSlider != null)
        {
            altPaneller.moveSlider.SetValueWithoutNotify(moveMax);
            altPaneller.moveSlider.interactable = false;
        }
        SetText(altPaneller.recruitAmountText, $"{Amount(altPaneller.recruitSlider):N0} / {recruitMax:N0}");
        RefreshRecruitCost();
        SetText(altPaneller.moveAmountText, $"{Amount(altPaneller.moveSlider):N0} / {moveMax:N0}");
        SetInteractable(altPaneller.confirmRecruitButton, Amount(altPaneller.recruitSlider) > 0
            && CountryActionPoints.Current?.CanSpendHP(PlayerTag,
                MilitaryTierRules.RecruitmentHP(selectedRecruitTier, selectedRecruitIsShip)) == true
            && TurnManager.Instance?.IsTransitioning != true);
        SetInteractable(altPaneller.confirmMoveButton, !string.IsNullOrEmpty(moveFromId)
            && !string.IsNullOrEmpty(moveToId) && Amount(altPaneller.moveSlider) > 0);
        RefreshDisbandControls();
        RefreshMilitaryProduction();
    }

    public void ConfirmRecruit()
    {
        int amount = Amount(altPaneller?.recruitSlider);
        var army = ArmyManager.Instance;
        if (army == null) { ShowFeedback("Asker üretimi şu anda hazır değil."); return; }
        if (amount <= 0) { ShowFeedback("Üretilecek birlik miktarını seçin."); return; }
        SoundEffectManager.Play(SoundEffectManager.Effect.GoldPayment);
        RecruitmentResult result;
        issuingArmyCommand = true;
        try
        {
            result = selectedRecruitIsShip ? army.TryRecruitShipsWithTier(selectedProvinceId, PlayerTag, amount, selectedRecruitTier)
                : army.TryRecruitTroopsWithTier(selectedProvinceId, PlayerTag, amount, selectedRecruitTier);
        }
        finally { issuingArmyCommand = false; }
        if (!result.Success) ShowFeedback("Üretim başlatılamadı: " + result.FailureReason);
        RefreshAll();
    }

    public void CancelRecruit()
    {
        altPaneller.recruitSlider?.SetValueWithoutNotify(0);
        RefreshRecruitCost();
        SetArmySliderPanels(false, IsPanelOpen(altPaneller.movePanel));
    }

    void OpenRecruitPanelForSelectedProvince()
    {
        if (!IsPlayerOwnedLandProvince()) return;
        SetArmySliderPanels(true, false);
    }

    public void OpenRecruitPanel()
    {
        if (altPaneller == null || !CanOpenProvincePanels() || !IsPlayerOwnedLandProvince()
            || TurnManager.Instance?.IsTransitioning == true) return;
        CancelMove();
        militaryProductionSelectionActive = true;
        SetArmySliderPanels(true, false);
        RefreshArmyControls();
    }

    bool CanOpenSelectedArmyMovement()
    {
        var army = ArmyManager.Instance;
        string province = ArmySelectionSourceProvince;
        return army != null && !string.IsNullOrEmpty(province)
            && (GetMovementForProvince(province).CanIssueMove
                || army.TryGetEditableMovement(PlayerTag, province, null, out _, out _));
    }

    public void OpenMovePanel()
    {
        if (altPaneller == null || !CanOpenProvincePanels() || !CanOpenSelectedArmyMovement()
            || TurnManager.Instance?.IsTransitioning == true) return;
        movementOpenedByButton = true;
        if (multiMoveSources.Count > 0)
        {
            militaryProductionSelectionActive = false;
            CancelRecruit();
            SetArmySliderPanels(false, true);
            RefreshArmyControls();
        }
        else if (!string.IsNullOrEmpty(moveFromId))
        {
            movementOpenedByButton = true;
            militaryProductionSelectionActive = false;
            CancelRecruit();
            SetArmySliderPanels(false, true);
            RefreshArmyControls();
        }
        else BeginSelectedArmyMovement(ArmySelectionSourceProvince);
    }

    public void OpenDiplomacyPanel()
    {
        if (!CanOpenDiplomacyPanel()) return;
        CancelRecruit();
        CancelMove();
        RefreshAll();
        OpenExclusiveMainPanel(diplomacyPanel);
    }

    public void CloseDiplomacyPanel()
    {
        SetVisible(diplomacyPanel, false);
        RememberExclusiveMainPanelState();
    }

    /// <summary>Ekonomi panelini açar ve diğer üç ana paneli kapatır.</summary>
    public void OpenEconomyPanel() => OpenExclusiveMainPanel(economyPanel);

    /// <summary>Üretim panelini açar ve diğer üç ana paneli kapatır.</summary>
    public void OpenProductionPanel()
    {
        if (!CanOpenProvincePanels() || peaceTerms != null) return;
        RefreshAll();
        if (!HasSelectedLandProvince())
        {
            string capitalId = CountryManager.Instance?.GetCapitalProvinceId(PlayerTag);
            if (string.IsNullOrEmpty(capitalId) || MapManager.Instance?.GetProvince(capitalId)?.IsLand != true) return;
            CancelRecruit();
            CancelMove();
            selectedProvinceId = capitalId;
            RefreshAll();
        }
        if (productionPanel != null && !productionPanel.activeSelf && CanOpenProvincePanels() && peaceTerms == null)
            SoundEffectManager.Play(SoundEffectManager.Effect.ProductionPanelOpen);
        OpenExclusiveMainPanel(productionPanel);
    }

    /// <summary>Nüfus panelini açar ve diğer üç ana paneli kapatır.</summary>
    public void OpenPopulationPanel() => OpenExclusiveMainPanel(populationPanel);

    /// <summary>Dört ana panelin tamamını kapatır.</summary>
    public void CloseMainPanels()
    {
        ResolvePresentationRoots();
        SetVisible(economyPanel, false);
        SetVisible(diplomacyPanel, false);
        SetVisible(productionPanel, false);
        SetVisible(populationPanel, false);
        RememberExclusiveMainPanelState();
    }

    void ClosePanelsForSeaProvince()
    {
        ResolvePresentationRoots();
        SetVisible(economyPanel, false);
        SetVisible(productionPanel, false);
        SetVisible(diplomacyPanel, false);
        RememberExclusiveMainPanelState();
    }

    bool IsMovementTargetDoubleClick(string targetId)
    {
        float now = Time.unscaledTime;
        if (movementClickTarget == targetId && now - movementClickTime <= MovementDoubleClickWindow)
        { movementClickTarget = ""; movementClickTime = -1f; return true; }
        movementClickTarget = targetId;
        movementClickTime = now;
        return false;
    }

    void SelectMoveTarget(string targetId)
    {
        // Eski yöneticideki tek adım / uzun rota ayrımı korunur.
        moveToId = "";
        editingMovementOrderId = 0;
        SetArmySliderPanels(false, false);
        MapArrowDrawer.Instance?.ClearArrow();
        RefreshArmyControls();
        if (ArmyManager.Instance == null || (targetId == moveFromId
            && !ArmyManager.Instance.CanAttackFleetInSameProvince(PlayerTag, targetId))) return;
        ProvinceData from = MapManager.Instance?.GetProvince(moveFromId);
        ProvinceData target = MapManager.Instance?.GetProvince(targetId);
        if (target == null || from == null) return;
        bool access = DiplomacyManager.Instance?.IsMilitaryAccessActive(PlayerTag, target.OwnerTag) == true;
        bool war = DiplomacyManager.Instance?.IsAtWar(PlayerTag, target.OwnerTag) == true;
        if (!target.IsSea && target.OwnerTag != PlayerTag && !war && !access)
        {
            ShowFeedback("Hedef ülkeye savaş ilanı veya askeri geçiş gerekli.");
            RefreshArmyControls();
            return;
        }
        bool neighbor = ArmyManager.Instance.TryGetMovementHPCost(PlayerTag, moveFromId, targetId, out _);
        moveUsesRoute = !neighbor;
        if (neighbor) MapArrowDrawer.Instance?.DrawArrow(moveFromId, targetId);
        else if (ArmyManager.Instance.TryBuildTransitPathForCountry(PlayerTag, moveFromId, targetId, out var path))
            MapArrowDrawer.Instance?.DrawRoutePath(path);
        else
        {
            ShowFeedback("Hedefe geçerli hareket yolu bulunamadı.");
            RefreshArmyControls();
            return;
        }
        moveToId = targetId;
        bool editing = ArmyManager.Instance.TryGetEditableMovement(PlayerTag, moveFromId, targetId,
            out editingMovementOrderId, out int reservedAmount);
        SetArmySliderPanels(false, movementOpenedByButton);
        ShowFeedback(editing ? "Emirdeki asker miktarını düzenle; hedefe çift tıkla veya onayla."
            : "Asker miktarını seç; hedefe çift tıkla veya hareket onay butonuna bas.");
        RefreshArmyControls();
        if (editing) altPaneller.moveSlider?.SetValueWithoutNotify(reservedAmount);
    }

    void ConfirmMove()
    {
        if (multiMoveSources.Count > 0) { ConfirmMultipleMove(); return; }
        if (string.IsNullOrEmpty(moveFromId) || string.IsNullOrEmpty(moveToId) || ArmyManager.Instance == null)
        { ShowFeedback("Hareket için bir ordu ve geçerli hedef seçin."); return; }
        RefreshArmyControls();
        int amount = Amount(altPaneller.moveSlider);
        if (amount <= 0) { ShowFeedback("Hareket ettirilecek asker miktarını seçin."); return; }
        bool queued;
        armyCommandFailure = null;
        issuingArmyCommand = true;
        try
        {
            queued = editingMovementOrderId > 0
                ? ArmyManager.Instance.UpdatePendingMovementAmount(PlayerTag, editingMovementOrderId, amount)
                : moveUsesRoute
                ? ArmyManager.Instance.QueueMultiMoveTroopsForCountry(PlayerTag, moveFromId, moveToId, amount)
                : ArmyManager.Instance.QueueMoveTroopsForCountry(PlayerTag, moveFromId, moveToId, amount);
        }
        finally { issuingArmyCommand = false; }
        if (queued)
        {
            ClearSelection();
            ShowFeedback("Hareket emri sıraya alındı.");
        }
        else ShowFeedback(armyCommandFailure ?? "Hareket emri verilemedi; ordu veya rota artık geçerli değil.");
        RefreshAll();
    }

    public void CancelMove()
    {
        if (!string.IsNullOrEmpty(moveFromId)) MapArrowDrawer.Instance?.ClearArrow();
        moveFromId = "";
        moveToId = "";
        moveUsesRoute = false;
        movementOpenedByButton = false;
        editingMovementOrderId = 0;
        movementClickTarget = "";
        movementClickTime = -1f;
        multiMoveSources.Clear();
        altPaneller.moveSlider?.SetValueWithoutNotify(0);
        SetArmySliderPanels(IsPanelOpen(altPaneller.recruitPanel) || militaryProductionVisible, false);
    }

    // Ctrl-click toggles armies; the existing move panel confirms one order for each eligible army.
    public void ToggleArmyMultiSelection(string provinceId)
    {
        if (!HasPlayerCountry || TurnManager.Instance?.IsTransitioning == true || ArmyManager.Instance == null) return;
        var army = ArmyManager.Instance;
        var province = MapManager.Instance?.GetProvince(provinceId);
        if (province == null || (province.IsSea ? army.GetSeaTroopCount(provinceId, PlayerTag)
            : army.GetLandTroopCount(provinceId, PlayerTag)) <= 0) return;
        if (multiMoveSources.Count == 0 && !string.IsNullOrEmpty(moveFromId) && moveFromId != provinceId)
            multiMoveSources.Add(moveFromId);
        if (!multiMoveSources.Remove(provinceId)) multiMoveSources.Add(provinceId);
        multiMoveSources.Sort(StringComparer.Ordinal);
        movementClickTarget = "";
        movementClickTime = -1f;
        moveFromId = multiMoveSources.Count > 0 ? multiMoveSources[0] : "";
        moveToId = "";
        CancelRecruit();
        militaryProductionSelectionActive = false;
        SetArmySliderPanels(false, movementOpenedByButton && multiMoveSources.Count > 0);
        ShowFeedback($"{multiMoveSources.Count} ordu seçili. Ctrl+tık ile seçimi değiştir; hedefe tıkla.");
        RefreshArmyControls();
    }

    bool TryGetSelectedArmyMove(string source, string target, out bool route, out float cost)
    {
        route = false; cost = 0f;
        var army = ArmyManager.Instance;
        if (army == null || source == target || GetMovementForProvince(source).MovableTroops <= 0) return false;
        if (army.TryGetMovementHPCost(PlayerTag, source, target, out cost)) return true;
        if (!army.TryBuildTransitPathForCountry(PlayerTag, source, target, out var path)) return false;
        cost = army.GetRouteMovementHPCost(PlayerTag, source, path);
        route = true;
        return !float.IsInfinity(cost);
    }

    int GetMultipleMoveAmount()
    {
        long total = 0;
        foreach (string source in multiMoveSources)
            if (string.IsNullOrEmpty(moveToId) || TryGetSelectedArmyMove(source, moveToId, out _, out _))
                total += GetMovementForProvince(source).MovableTroops;
        return (int)Math.Min(int.MaxValue, total);
    }

    void SelectMultipleMoveTarget(string target)
    {
        moveToId = target;
        MapArrowDrawer.Instance?.ClearArrow();
        int eligible = 0;
        foreach (string source in multiMoveSources)
        {
            if (!TryGetSelectedArmyMove(source, target, out bool route, out _)) continue;
            if (eligible++ == 0)
            {
                if (!route) MapArrowDrawer.Instance?.DrawArrow(source, target);
                else if (ArmyManager.Instance.TryBuildTransitPathForCountry(PlayerTag, source, target, out var path))
                    MapArrowDrawer.Instance?.DrawRoutePath(path);
            }
        }
        SetArmySliderPanels(false, movementOpenedByButton);
        ShowFeedback($"{eligible}/{multiMoveSources.Count} ordu hedefe ilerleyebilir. Hareketi onayla.");
        RefreshArmyControls();
    }

    void ConfirmMultipleMove()
    {
        if (string.IsNullOrEmpty(moveToId) || ArmyManager.Instance == null || TurnManager.Instance?.IsTransitioning == true) return;
        int accepted = 0, selected = multiMoveSources.Count;
        armyCommandFailure = null;
        issuingArmyCommand = true;
        try
        {
            foreach (string source in multiMoveSources)
            {
                if (!TryGetSelectedArmyMove(source, moveToId, out bool route, out _)) continue;
                int amount = GetMovementForProvince(source).MovableTroops;
                bool queued = route ? ArmyManager.Instance.QueueMultiMoveTroopsForCountry(PlayerTag, source, moveToId, amount)
                    : ArmyManager.Instance.QueueMoveTroopsForCountry(PlayerTag, source, moveToId, amount);
                if (queued) accepted++;
            }
        }
        finally { issuingArmyCommand = false; }
        if (accepted > 0) ClearSelection();
        else CancelMove();
        ShowFeedback($"{accepted}/{selected} ordu için hareket emri verildi."
            + (accepted < selected ? " " + (armyCommandFailure ?? "Diğer orduların rota veya hareket koşulları uygun değil.") : ""));
        RefreshAll();
    }

    /// <summary>Asker basma panelini açar.</summary>
    public void ShowRecruitSliderPanel() => SetArmySliderPanels(true, false);

    /// <summary>Asker hareket panelini açar.</summary>
    public void ShowMoveSliderPanel()
    {
        movementOpenedByButton = true;
        SetArmySliderPanels(false, true);
    }

    /// <summary>Asker işlemi bittiğinde ortak slider köküyle tüm alt panelleri kapatır.</summary>
    public void HideSliderPanel() => SetArmySliderPanels(false, false);

    /// <summary>Seçili ülkenin bayrağını yeni diplomasi alanına yazar.</summary>
    public void SetDiplomacyTargetFlag(string tag)
    {
        ResolvePresentationRoots();
        Sprite flag = CountryFlagDatabase.GetFlagSprite(tag);
        ApplyFlagToArea(diplomacyCountryFlagRect, ref diplomacyCountryFlagImage, flag);

        RefreshRelationFlags(tag);
    }

    void RefreshRelationFlags(string targetTag)
    {
        warFlags.Begin();
        friendFlags.Begin();
        rivalFlags.Begin();
        allianceFlags.Begin();
        CountryManager countries = CountryManager.Instance;
        DiplomacyManager diplomacy = DiplomacyManager.Instance;
        if (countries != null && diplomacy != null && !string.IsNullOrEmpty(targetTag)
            && countries.countries.ContainsKey(targetTag))
        {
            foreach (string tag in countries.countries.Keys)
            {
                if (string.IsNullOrEmpty(tag) || tag == targetTag) continue;
                if (diplomacy.IsAllianceActive(targetTag, tag)) allianceFlags.Add(tag);
                if (diplomacy.IsAtWar(targetTag, tag))
                    warFlags.Add(tag);
                else
                {
                    if (diplomacy.IsFriendlyCountry(targetTag, tag)) friendFlags.Add(tag);
                    else if (diplomacy.IsHatedCountry(targetTag, tag)) rivalFlags.Add(tag);
                }
            }
        }
        warFlags.End();
        friendFlags.End();
        rivalFlags.End();
        allianceFlags.End();
    }

    void SetArmySliderPanels(bool recruitVisible, bool moveVisible, bool disbandVisible = false)
    {
        ResolvePresentationRoots();
        recruitVisible &= CanOpenProvincePanels() && IsPlayerOwnedLandProvince();
        moveVisible &= CanOpenProvincePanels();
        disbandVisible &= CanOpenProvincePanels() && GetDisbandMax() > 0;
        if (disbandVisible) { recruitVisible = false; moveVisible = false; }

        // İki alt panel aynı SliderPanel altında kardeş köklerdir. Herhangi bir
        // çağrı iki tarafı da açmayı istese bile görünürlük tek bir moda indirgenir.
        // Hedef seçilmişse hareket paneli, aksi halde üretim paneli önceliklidir.
        if (recruitVisible && moveVisible)
        {
            bool hasMoveTarget = !string.IsNullOrEmpty(moveToId);
            recruitVisible = !hasMoveTarget;
            moveVisible = hasMoveTarget;
        }

        GameObject recruitRoot = GetArmyPanelRoot(altPaneller.recruitPanel, "OrduBasma");
        GameObject moveRoot = GetArmyPanelRoot(altPaneller.movePanel, "OrduTasima");
        SetVisible(sliderPanel, recruitVisible || moveVisible || disbandVisible);
        SetVisible(recruitRoot, recruitVisible);
        SetVisible(altPaneller.leveledRecruitPanel, recruitVisible);
        SetVisible(altPaneller.recruitRequirementsPanel, recruitVisible);
        SetVisible(altPaneller.recruitDetailPanel, recruitVisible);
        SetVisible(moveRoot, moveVisible);
        SetVisible(altPaneller.disbandPanel, disbandVisible);

        // Eski sahne kayıtlarında movePanel, OrduTasima kökü yerine SliderHareket
        // çocuğuna atanmış olabilir. Kökü ve atanmış nesneyi birlikte senkronize
        // ederek panelin bir parçasının diğer moddan sızmasını engelle.
        if (recruitRoot != altPaneller.recruitPanel)
            SetVisible(altPaneller.recruitPanel, recruitVisible);
        if (moveRoot != altPaneller.movePanel)
            SetVisible(altPaneller.movePanel, moveVisible);
        SetMilitaryProductionPanels(recruitVisible);
    }

    void OpenExclusiveMainPanel(GameObject panel)
    {
        ResolvePresentationRoots();
        if (panel == null) return;
        if (panel == diplomacyPanel ? !CanOpenDiplomacyPanel() : !CanOpenProvincePanels()) return;
        if (peaceTerms != null) { EnforcePeacePanelVisibility(); return; }
        SetVisible(economyPanel, panel == economyPanel);
        SetVisible(diplomacyPanel, panel == diplomacyPanel);
        SetVisible(productionPanel, panel == productionPanel);
        SetVisible(populationPanel, panel == populationPanel);
        RememberExclusiveMainPanelState();
    }

    void EnforceExclusiveMainPanels()
    {
        if (peaceTerms != null) { EnforcePeacePanelVisibility(); return; }
        ResolvePresentationRoots();
        GameObject[] panels = GetExclusiveMainPanels();
        int activeCount = 0;
        int firstActive = -1;
        int newlyOpened = -1;
        for (int i = 0; i < panels.Length; i++)
        {
            GameObject panel = panels[i];
            bool active = panel != null && panel.activeSelf;
            if (active)
            {
                activeCount++;
                if (firstActive < 0) firstActive = i;
                if (exclusivePanelStateInitialized && !exclusivePanelStates[i]) newlyOpened = i;
            }
        }

        if (activeCount > 1)
        {
            // UnityEvent'ler aynı karede birden fazla SetActive çağrısı yaparsa
            // ilk açılışta ekonomi, sonraki açılışlarda yeni açılan panel korunur.
            int keep = exclusivePanelStateInitialized && newlyOpened >= 0 ? newlyOpened : firstActive;
            for (int i = 0; i < panels.Length; i++)
                if (i != keep) SetVisible(panels[i], false);
        }

        RememberExclusiveMainPanelState();
    }

    bool CanOpenProvincePanels() => MapManager.Instance == null || MapManager.Instance.CanInteractWithProvinceDetails;

    bool HasSelectedLandProvince() => MapManager.Instance?.GetProvince(selectedProvinceId)?.IsLand == true;

    bool CanOpenDiplomacyPanel() => MapManager.Instance != null &&
        (MapManager.Instance.CurrentMapMode == MapMode.Diplomatic
            ? MapManager.Instance.CanInteractWithProvinces
            : CanOpenProvincePanels());

    void EnforceProvincePanelAvailability()
    {
        if (MapManager.Instance == null) return;
        if (!CanOpenProvincePanels())
        {
            if (peaceTerms != null || IsPanelOpen(peaceOfferPanel) || IsPanelOpen(peaceTablePanel)) ClosePeaceConference();
            CancelRecruit();
            CancelMove();
            SetVisible(economyPanel, false);
            SetVisible(productionPanel, false);
            SetVisible(populationPanel, false);
        }
        if (!CanOpenDiplomacyPanel()) SetVisible(diplomacyPanel, false);
    }

    void RefreshRecruitCost()
    {
        float cost = Mathf.Max(0, Amount(altPaneller.recruitSlider)) * MilitaryTierRules.UnitCost(selectedRecruitTier, selectedRecruitIsShip);
        SetText(altPaneller.recruitCostText, cost.ToString("N0"));
    }

    GameObject[] GetExclusiveMainPanels() => new[]
    {
        economyPanel,
        diplomacyPanel,
        productionPanel,
        populationPanel
    };

    void RememberExclusiveMainPanelState()
    {
        GameObject[] panels = GetExclusiveMainPanels();
        if (exclusivePanelStateInitialized && panels.Length > 2 && panels[2] != null && panels[2].activeSelf && !exclusivePanelStates[2])
            SoundEffectManager.Play(SoundEffectManager.Effect.ProductionPanelOpen);
        for (int i = 0; i < exclusivePanelStates.Length; i++)
            exclusivePanelStates[i] = panels[i] != null && panels[i].activeSelf;
        exclusivePanelStateInitialized = true;
    }

    static GameObject GetArmyPanelRoot(GameObject panel, string rootName)
    {
        if (panel == null) return null;

        Transform current = panel.transform;
        while (current != null)
        {
            if (current.name == rootName) return current.gameObject;
            current = current.parent;
        }

        return panel;
    }

    public void EndTurn()
    {
        if (IsDiplomaticDialogOpen) return;
        if (TurnManager.Instance != null && TurnManager.Instance.IsBattlePlaybackActive)
        { TurnManager.Instance.SkipBattleAnimations(); return; }
        ClearSelection();
        TurnManager turns = TurnManager.Instance;
        if (turns == null) { RefreshAll(); return; }
        turns.EndTurn();
        // The turn manager normally refreshes this HUD already. Retain the
        // fallback for scenes explicitly wired to a different HUD instance.
        if (turns.uiManager != null && turns.uiManager != this) RefreshAll();
    }

    void UpdateEndTurnLabel(bool playing)
    {
        if (endTurnButtonText == null && endTurnButton != null)
            endTurnButtonText = endTurnButton.GetComponentInChildren<TMP_Text>(true);
        if (endTurnButtonText != null)
        {
            string label = playing ? skipBattleLabel : endTurnLabel;
            if (endTurnButtonText.text != label) endTurnButtonText.text = label;
        }
        if (endTurnButton != null)
            endTurnButton.interactable = TurnManager.Instance != null &&
                (playing || !TurnManager.Instance.IsTransitioning);
    }

    public void DeclareWar() { SoundEffectManager.Play(SoundEffectManager.Effect.WarButtonFirstClick); RunDiplomaticCommand(DiplomaticActionKind.DeclareWar); }
    public void MakePeace() => OpenSelectedPeaceOffer();
    public void MakeAlliance() => RunDiplomaticCommand(DiplomaticActionKind.Alliance);
    public void MakeTradePact() => RunDiplomaticCommand(DiplomaticActionKind.Trade);
    public void MakeMilitaryAccess() => RunDiplomaticCommand(DiplomaticActionKind.MilitaryAccess);

    public void ImproveRelationship() => RunDiplomaticCommand(DiplomaticActionKind.ImproveRelations);
    public void DeteriorateRelationship() => RunDiplomaticCommand(DiplomaticActionKind.DeteriorateRelations);





    void OnTurnStarted(int turn)
    {
        CloseDiplomaticDialog();
        ClearSelection();
        SyncActiveMovementVisuals();
        refreshPending = true;
    }
    void OnTurnTransitionChanged(bool transitioning)
    {
        if (transitioning) ClearSelection();
    }
    void OnTreasuryChanged(string tag, float value) { refreshPending = true; }
    void OnCountryChanged(string a, string b) { refreshPending = true; }
    void OnTroopsRecruited(string provinceId, int amount) { refreshPending = true; }
    void OnTroopsMoved(string from, string to, int amount)
    {
        SyncActiveMovementVisuals();
        refreshPending = true;
    }

    void SyncActiveMovementVisuals()
    {
        TurnManager turns = TurnManager.Instance;
        if (turns != null && (turns.IsTransitioning || turns.IsPresentationRefreshSuppressed))
        {
            movementVisualsRefreshPending = true;
            return;
        }
        movementVisualsRefreshPending = false;
        string playerTag = PlayerTag;
        if (string.IsNullOrWhiteSpace(playerTag) || ArmyManager.Instance == null)
        {
            MapArrowDrawer.Instance?.ClearActiveRoutePaths();
            TroopLabelManager.Instance?.SetActiveMovementVisuals(null);
            return;
        }

        bool hasRoutes = ArmyManager.Instance.TryGetActiveRoutePathsForActor(playerTag.Trim(), out var routes)
            && routes != null && routes.Count > 0;
        if (hasRoutes)
            MapArrowDrawer.Instance?.SetActiveRoutePaths(routes);
        else
            MapArrowDrawer.Instance?.ClearActiveRoutePaths();
        TroopLabelManager.Instance?.SetActiveMovementVisuals(hasRoutes ? routes : null);
    }
    void OnTroopsQueued(string provinceId, int amount, int tier, int turns, int preview)
    {
        refreshPending = true;
        if (!issuingArmyCommand) return;
        CancelRecruit();
        ShowFeedback($"{amount:N0} {(selectedRecruitIsShip ? "gemi" : "asker")} üretim sırasına alındı ({turns} tur).");
    }
    string armyCommandFailure;
    void OnArmyFailed(string reason) { if (issuingArmyCommand) armyCommandFailure = reason; }
    void OnSliderChanged(float value) => RefreshArmyControls();

    int GetDisbandMax() => HasPlayerCountry && ArmyManager.Instance != null
        ? ArmyManager.Instance.GetDisbandableTroops(selectedProvinceId, PlayerTag) : 0;

    bool HasSelectedPlayerArmy()
    {
        if (!HasPlayerCountry || ArmyManager.Instance == null) return false;
        ProvinceData province = MapManager.Instance?.GetProvince(selectedProvinceId);
        if (province == null) return false;
        return province.IsSea
            ? ArmyManager.Instance.GetSeaTroopCount(selectedProvinceId, PlayerTag) > 0
            : province.IsLand && ArmyManager.Instance.GetLandTroopCount(selectedProvinceId, PlayerTag) > 0;
    }

    bool CanUseDisbandControls() => CanOpenProvincePanels() && peaceTerms == null && !peaceSelecting
        && HasSelectedPlayerArmy();

    void EnforceDisbandAvailability()
    {
        if (altPaneller == null) return;
        bool visible = CanUseDisbandControls();
        if (altPaneller.openDisbandButton != null)
            SetVisible(altPaneller.openDisbandButton.gameObject, visible);
        if (!visible && IsPanelOpen(altPaneller.disbandPanel)) CancelDisband();
    }

    void RefreshDisbandControls()
    {
        if (altPaneller == null) return;
        bool visible = CanUseDisbandControls();
        int maximum = visible ? GetDisbandMax() : 0;
        ConfigureSlider(altPaneller.disbandSlider, maximum);
        int amount = Amount(altPaneller.disbandSlider);
        SetText(altPaneller.disbandAmountText, $"{amount:N0} / {maximum:N0}");
        ArmyManager army = ArmyManager.Instance;
        float cost = army != null ? army.DisbandHPCost : 0f;
        // Kullanıcının mevcut metin rengi ve yerleşimi korunur.
        SetText(altPaneller.disbandHPCostText, army != null ? PointNumber(cost) : "—");
        bool ready = visible && (TurnManager.Instance == null || !TurnManager.Instance.IsTransitioning);
        bool hasHP = cost <= 0f || CountryActionPoints.Current?.CanSpendHP(PlayerTag, cost) == true;
        if (altPaneller.openDisbandButton != null)
            SetVisible(altPaneller.openDisbandButton.gameObject, visible);
        SetInteractable(altPaneller.openDisbandButton, ready && maximum > 0
            && altPaneller.disbandPanel != null && altPaneller.disbandSlider != null);
        SetInteractable(altPaneller.confirmDisbandButton,
            ready && IsPanelOpen(altPaneller.disbandPanel) && amount > 0 && hasHP);
        if (!visible || maximum <= 0)
        {
            if (IsPanelOpen(altPaneller.disbandPanel)) CancelDisband();
        }
    }

    public void OpenDisbandPanel()
    {
        ResolvePresentationRoots();
        if (!CanUseDisbandControls() || GetDisbandMax() <= 0
            || (TurnManager.Instance != null && TurnManager.Instance.IsTransitioning)) return;
        if (altPaneller.disbandPanel == null || altPaneller.disbandSlider == null)
        { ShowFeedback("NewGameUI Alt Paneller bölümünde dağıtma paneli ve slider referanslarını atayın."); return; }
        CancelRecruit();
        CancelMove();
        ConfigureSlider(altPaneller.disbandSlider, GetDisbandMax());
        altPaneller.disbandSlider.SetValueWithoutNotify(0);
        SetArmySliderPanels(false, false, true);
        ShowFeedback("Dağıtılacak asker miktarını seçin.");
        RefreshDisbandControls();
    }

    public void ConfirmDisband()
    {
        if (!CanUseDisbandControls() || altPaneller == null || !IsPanelOpen(altPaneller.disbandPanel)
            || ArmyManager.Instance == null) return;
        int amount = Amount(altPaneller.disbandSlider);
        if (amount <= 0) return;
        bool atSea = MapManager.Instance?.GetProvince(selectedProvinceId)?.IsSea == true;
        if (!ArmyManager.Instance.TryDisbandTroops(selectedProvinceId, PlayerTag, amount, out string reason))
        { ShowFeedback(reason); RefreshDisbandControls(); return; }
        CancelDisband();
        ShowFeedback(atSea ? $"{amount:N0} asker denizde dağıtıldı; nüfusa eklenmedi."
            : $"{amount:N0} asker dağıtıldı ve bu vilayetin nüfusuna katıldı.");
        RefreshAll();
    }

    public void CancelDisband()
    {
        if (altPaneller == null) return;
        altPaneller.disbandSlider?.SetValueWithoutNotify(0);
        SetArmySliderPanels(IsPanelOpen(altPaneller.recruitPanel), IsPanelOpen(altPaneller.movePanel));
    }

    void OnDisbandSliderChanged(float value) => RefreshDisbandControls();

    static int Amount(Slider slider) => slider != null ? Mathf.RoundToInt(slider.value) : 0;
    static void ConfigureSlider(Slider slider, int max)
    {
        if (slider == null) return;
        // Limit değişimi onValueChanged içinde tekrar yenileme başlatmasın.
        float previousValue = slider.value;
        slider.SetValueWithoutNotify(0);
        slider.wholeNumbers = true;
        slider.minValue = 0;
        slider.maxValue = Mathf.Max(0, max);
        slider.SetValueWithoutNotify(Mathf.Clamp(previousValue, 0, Mathf.Max(0, max)));
        slider.interactable = max > 0;
    }
    static void SetNetIncomeColor(TMP_Text text, double net, ref Color? positiveColor)
    {
        if (text == null) return;
        if (!positiveColor.HasValue) positiveColor = text.color;
        // Income labels display whole units; their color must use the same precision.
        net = Math.Round(net, 0, MidpointRounding.AwayFromZero);
        text.color = net < 0d ? Color.red : net == 0d ? Color.white : positiveColor.Value;
    }

    static void SetText(TMP_Text text, string value) { if (text != null) text.text = value; }
    static void SetInteractable(Button button, bool value) { if (button != null) button.interactable = value; }
    static void SetVisible(GameObject panel, bool value) { if (panel != null && panel.activeSelf != value) panel.SetActive(value); }
    static bool IsPanelOpen(GameObject panel) { return panel != null && panel.activeInHierarchy; }
}
