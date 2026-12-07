using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.U2D;
using UnityEngine.Serialization;
using Unity.VectorGraphics;

[AttributeUsage(AttributeTargets.Field)]
public sealed class PeaceInspectorLabelAttribute : PropertyAttribute
{
    public readonly string displayName;

    public PeaceInspectorLabelAttribute(string displayName) => this.displayName = displayName;
}

public partial class NewGameUIManager
{
    [Serializable]
    public sealed class PeaceSummaryReferences
    {
        [PeaceInspectorLabel("Ülke Adı")] public TMP_Text countryName;
        [PeaceInspectorLabel("Asker Kayıpları")] public TMP_Text soldierLosses;
        [PeaceInspectorLabel("Vilayet Farkı")] public TMP_Text provinceDelta;
        [PeaceInspectorLabel("Nüfus Kayıpları")] public TMP_Text populationLosses;
        [PeaceInspectorLabel("Ekonomi Kayıpları")] public TMP_Text economyLosses;
        [PeaceInspectorLabel("Ülke Bayrağı (SVG)")] public SVGImage countryFlag;
        [PeaceInspectorLabel("Savaş Dengesi")] public Slider warBalance;
        [Tooltip("Muttefik0 şablonu. Sadece oyun sırasında kopyalanır; sahne kaydı değiştirilmez.")]
        [PeaceInspectorLabel("Müttefik Şablonu")]
        public GameObject allyTemplate;
        [PeaceInspectorLabel("Müttefik Adı")] public TMP_Text allyName;
        [PeaceInspectorLabel("Müttefik Bayrağı (SVG)")] public SVGImage allyFlag;
        [NonSerialized] public readonly List<GameObject> copies = new List<GameObject>();
        [NonSerialized] public string alliesKey;
    }

    [Serializable]
    public sealed class PeaceTableReferences
    {
        [PeaceInspectorLabel("Ülke Adı")] public TMP_Text countryName;
        [PeaceInspectorLabel("Ülke Bayrağı (SVG)")] public SVGImage countryFlag;
        [PeaceInspectorLabel("Savaş Dengesi")] public Slider warBalance;
        [PeaceInspectorLabel("Vilayet Seç")] public Button selectProvinces;
        [PeaceInspectorLabel("Otomatik Seç")] public Button autoSelect;
        [PeaceInspectorLabel("Tüm Vilayetleri Al")] public Button takeAll;
        [Tooltip("Seçilen bütün vilayetlerin sadece adları, yan yana tek metinde gösterilir.")]
        [PeaceInspectorLabel("Seçilen Vilayet Adları")] public TMP_Text requestedProvinces;
        [FormerlySerializedAs("earnedPoints")]
        [Tooltip("Tek TMP referansı: 25 / 65 Müzakere Puanı  (Harcanan: 40). Sayılar dinamiktir, açıklamalar sabittir.")]
        [PeaceInspectorLabel("Müzakere Puanı (Kalan / Toplam ve Harcanan)")] public TMP_Text negotiationPoints;
        [PeaceInspectorLabel("Tazminat Al Butonu")] public Button reparations;
        [PeaceInspectorLabel("Askeri Geçiş İzni Butonu")] public Button militaryAccess;
        [PeaceInspectorLabel("Saldırmazlık Paktı Butonu")] public Button nonAggression;
        [PeaceInspectorLabel("Tazminat Altını")] public TMP_Text reparationsAmount;
        [PeaceInspectorLabel("Tazminat Müzakere Maliyeti")] public TMP_Text reparationsCost;
        [PeaceInspectorLabel("Askeri Geçiş Süresi (Tur)")] public TMP_Text accessDuration;
        [PeaceInspectorLabel("Askeri Geçiş Müzakere Maliyeti")] public TMP_Text accessCost;
        [PeaceInspectorLabel("Saldırmazlık Süresi (Tur)")] public TMP_Text pactDuration;
        [PeaceInspectorLabel("Saldırmazlık Müzakere Maliyeti")] public TMP_Text pactCost;
        [Tooltip("Seçili şart göstergeleri; yalnızca açılıp kapatılır.")]
        [PeaceInspectorLabel("Tazminat Seçili")]
        public GameObject reparationsSelected;
        [PeaceInspectorLabel("Erişim Seçili")]
        public GameObject accessSelected;
        [PeaceInspectorLabel("Pakt Seçili")]
        public GameObject pactSelected;
    }

    [Header("Barış Teklifi - Panel ve Geçişler")]
    [PeaceInspectorLabel("Barış Teklifini Açma Butonu")]
    [SerializeField] Button openPeaceOfferButton;
    [PeaceInspectorLabel("Barış Teklif Paneli")]
    [SerializeField] GameObject peaceOfferPanel;
    [PeaceInspectorLabel("Barış Masası Paneli")]
    [SerializeField] GameObject peaceTablePanel;
    [PeaceInspectorLabel("Barış Masasını Açma Butonu")]
    [SerializeField] Button openPeaceTableButton;
    [Header("Barış Teklifi - Saldıran")]
    [PeaceInspectorLabel("Saldıran Barış Özeti")]
    [SerializeField] PeaceSummaryReferences attackerPeaceSummary = new PeaceSummaryReferences();
    [Header("Barış Teklifi - Savunan")]
    [PeaceInspectorLabel("Savunan Barış Özeti")]
    [SerializeField] PeaceSummaryReferences defenderPeaceSummary = new PeaceSummaryReferences();
    [Header("Barış Masası - Saldıran")]
    [PeaceInspectorLabel("Saldıran Barış Masası")]
    [SerializeField] PeaceTableReferences attackerPeaceTable = new PeaceTableReferences();
    [Header("Barış Masası - Savunan")]
    [PeaceInspectorLabel("Savunan Barış Masası")]
    [SerializeField] PeaceTableReferences defenderPeaceTable = new PeaceTableReferences();
    // Keep legacy shared assignments serializable; the Inspector exposes the two equal side groups.
    [SerializeField, HideInInspector] PeaceTableReferences sharedPeaceTable = new PeaceTableReferences();
    [Header("Barış Masası - Onay / İptal")]
    [PeaceInspectorLabel("Barış Anlaşmasını Onaylama Butonu")]
    [SerializeField] Button confirmPeaceButton;
    [PeaceInspectorLabel("Barış Anlaşmasını İptal Etme Butonu")]
    [SerializeField] Button cancelPeaceButton;
    [PeaceInspectorLabel("Barış Geri Bildirim Metni")]
    [SerializeField] TMP_Text peaceFeedbackText;
    [Header("Vilayet Seçimi - Tasarım Hazır Olduğunda Bağlanabilir")]
    [PeaceInspectorLabel("Vilayet Seçim Paneli")]
    [SerializeField] GameObject peaceSelectionPanel;
    [PeaceInspectorLabel("Vilayet Seçimini Onaylama Butonu")]
    [SerializeField] Button confirmPeaceSelectionButton;
    [PeaceInspectorLabel("Vilayet Seçimini İptal Etme Butonu")]
    [SerializeField] Button cancelPeaceSelectionButton;
    [FormerlySerializedAs("selectionEarnedPoints")]
    [PeaceInspectorLabel("Müzakere Puanı (Kalan / Toplam)")]
    [SerializeField] TMP_Text selectionNegotiationPoints;
    [PeaceInspectorLabel("Seçilen Vilayet Satır Şablonu")]
    [SerializeField] GameObject selectedProvinceRowTemplate;
    [PeaceInspectorLabel("Şablondaki Vilayet Adı")]
    [SerializeField] TMP_Text selectedProvinceName;
    [PeaceInspectorLabel("Şablondaki Müzakere Puanı")]
    [SerializeField] TMP_Text selectedProvincePoints;
    [PeaceInspectorLabel("Şablondaki Seçimi Kaldır Butonu")]
    [SerializeField] Button removeSelectedProvinceButton;
    [Tooltip("Layout Group yoksa şablon yüksekliğine eklenecek satır aralığı.")]
    [SerializeField, Min(0)] float selectedProvinceRowSpacing;
    [PeaceInspectorLabel("Seçilen Vilayetler Kaydırma Alanı")]
    [SerializeField] ScrollRect selectedProvinceScroll;
    [PeaceInspectorLabel("Büyüyen Vilayet Liste Paneli")]
    [SerializeField] RectTransform selectedProvinceListPanel;
    [PeaceInspectorLabel("Kaydırmadan Görünen Vilayet Sayısı")]
    [SerializeField, Min(1)] int selectedProvinceVisibleRows = 5;
    [PeaceInspectorLabel("Vilayet Seçiminde Gizlenecek Paneller")]
    [SerializeField] GameObject[] panelsToHideForPeaceSelection = Array.Empty<GameObject>();
    [Tooltip("Harita üzerinde çoğaltılacak mevcut TMP şablonu. Altındaki Image, puanın solundaki ikondur.")]
    [PeaceInspectorLabel("Müzakere Harita Etiketi Şablonu")]
    [SerializeField] TMP_Text negotiationMapLabelTemplate;
    [PeaceInspectorLabel("Müzakere Puanı İkonu")]
    [SerializeField] Sprite negotiationPointIcon;
    [Header("Diplomasi - Savaş Yazı Rengi")]
    [PeaceInspectorLabel("Savaş Açma Metni")]
    [SerializeField] TMP_Text declareWarLabel;
    [PeaceInspectorLabel("Savaş Açma Metin Rengi")]
    [SerializeField] Color declareWarTextColor = new Color(.78f, .24f, .20f, 1f);

    PeaceTreatyTerms peaceTerms;
    PeaceConferenceView peaceView;
    List<string> peaceSelectionBefore;
    readonly Dictionary<GameObject, bool> hiddenPeacePanels = new Dictionary<GameObject, bool>();
    readonly Dictionary<GameObject, bool> hiddenConferencePanels = new Dictionary<GameObject, bool>();
    GameObject peaceBottomControls;
    readonly Dictionary<string, TMP_Text> peaceMapLabels = new Dictionary<string, TMP_Text>();
    readonly List<UnityEngine.EventSystems.RaycastResult> peaceUiRaycastHits = new List<UnityEngine.EventSystems.RaycastResult>();
    // A missing scene template must not silently disable province prices.
    // IMGUI draws the fallback without adding or rearranging hierarchy objects.
    readonly Dictionary<string, string> peaceMapOverlayPoints = new Dictionary<string, string>();
    GUIStyle peaceMapOverlayStyle;
    Texture2D peaceMapOverlayIcon;
    MapMode peacePreviousMapMode;
    bool peaceSelecting, warLabelColorSaved;
    bool peaceBrushScrollLockActive, peaceBrushScrollWasEnabled;
    Color originalWarLabelColor;
    float nextPeaceRefresh;
    int peaceOfferOpenedFrame = -1;
    Button boundPeaceOfferButton;
    Button EffectivePeaceOfferButton => openPeaceOfferButton != null ? openPeaceOfferButton : peaceAgreementButton;
    public bool IsPeaceProvinceSelectionActive => peaceSelecting;

    sealed class SelectedProvinceRow
    {
        public GameObject root;
        public TMP_Text name, points;
        public Button remove;
        public string provinceId;
    }
    readonly List<SelectedProvinceRow> selectedProvinceRows = new List<SelectedProvinceRow>();

    // Resolve by sibling indices: repeated child names in authored UI are valid.
    static Transform FindPeaceRowChild(Transform original, Transform copy, Transform child)
    {
        if (original == null || copy == null || child == null) return null;
        if (child == original) return copy;
        var indices = new List<int>();
        while (child != original)
        {
            if (child == null) return null;
            indices.Add(child.GetSiblingIndex());
            child = child.parent;
        }
        for (int i = indices.Count - 1; i >= 0; i--)
        {
            if (indices[i] >= copy.childCount) return null;
            copy = copy.GetChild(indices[i]);
        }
        return copy;
    }

    T FindPeaceRowComponent<T>(GameObject copy, Component original) where T : Component
    {
        var child = FindPeaceRowChild(selectedProvinceRowTemplate.transform, copy.transform,
            original != null ? original.transform : null);
        return child != null ? child.GetComponent<T>() : null;
    }

    void RefreshSelectedProvinceRows()
    {
        if (selectedProvinceRowTemplate == null || peaceTerms == null) return;
        SetVisible(selectedProvinceRowTemplate, false);
        Transform parent = selectedProvinceRowTemplate.transform.parent;
        var layout = parent != null ? parent.GetComponent<LayoutGroup>() : null;
        for (int i = 0; i < peaceTerms.provinceIds.Count; i++)
        {
            if (selectedProvinceRows.Count <= i)
            {
                var copy = Instantiate(selectedProvinceRowTemplate, parent, false);
                var row = new SelectedProvinceRow {
                    root = copy,
                    name = FindPeaceRowComponent<TMP_Text>(copy, selectedProvinceName),
                    points = FindPeaceRowComponent<TMP_Text>(copy, selectedProvincePoints),
                    remove = FindPeaceRowComponent<Button>(copy, removeSelectedProvinceButton)
                };
                if (row.remove != null) row.remove.onClick.AddListener(() => RemovePeaceProvince(row.provinceId));
                selectedProvinceRows.Add(row);
            }
            var entry = selectedProvinceRows[i];
            if (entry.root == null) continue;
            entry.provinceId = peaceTerms.provinceIds[i];
            SetText(entry.name, MapManager.Instance?.GetProvince(entry.provinceId)?.DisplayName ?? entry.provinceId);
            SetText(entry.points, WarManager.Instance != null ? WarManager.Instance.GetNegotiationPoints(entry.provinceId).ToString() : "");
            // Only runtime copies are positioned. Authored transforms remain untouched.
            if ((layout == null || !layout.enabled) && entry.root.transform is RectTransform rect &&
                selectedProvinceRowTemplate.transform is RectTransform template)
                rect.anchoredPosition = template.anchoredPosition + Vector2.down * i *
                    (template.rect.height * Mathf.Abs(template.localScale.y) + selectedProvinceRowSpacing);
            SetVisible(entry.root, true);
        }
        for (int i = peaceTerms.provinceIds.Count; i < selectedProvinceRows.Count; i++)
            SetVisible(selectedProvinceRows[i].root, false);
        RefreshSelectedProvinceListSize(peaceTerms.provinceIds.Count);
    }

    void RefreshSelectedProvinceListSize(int count)
    {
        if (selectedProvinceScroll == null || selectedProvinceListPanel == null) return;
        RectTransform content = selectedProvinceScroll.content;
        RectTransform viewport = selectedProvinceScroll.viewport;
        if (content == null || viewport == null) return;
        var grid = content.GetComponent<GridLayoutGroup>();
        var viewportSize = viewport.GetComponent<LayoutElement>();
        var panelLayout = selectedProvinceListPanel.GetComponent<VerticalLayoutGroup>();
        if (grid == null || viewportSize == null || panelLayout == null) return;

        int visible = Mathf.Min(Mathf.Max(0, count), Mathf.Max(1, selectedProvinceVisibleRows));
        float rowHeight = grid.cellSize.y;
        float gap = grid.spacing.y;
        float visibleHeight = grid.padding.vertical + visible * rowHeight + Mathf.Max(0, visible - 1) * gap;
        float contentHeight = grid.padding.vertical + Mathf.Max(0, count) * rowHeight + Mathf.Max(0, count - 1) * gap;
        float panelHeight = panelLayout.padding.vertical + visibleHeight;
        // Header and any other authored fixed siblings keep their preferred heights.
        foreach (Transform child in selectedProvinceListPanel)
        {
            if (child == viewport || !child.gameObject.activeSelf || !(child is RectTransform rect)) continue;
            var element = child.GetComponent<LayoutElement>();
            if (element != null && element.ignoreLayout) continue;
            panelHeight += LayoutUtility.GetPreferredHeight(rect) + panelLayout.spacing;
        }
        bool changed = !Mathf.Approximately(selectedProvinceListPanel.rect.height, panelHeight) ||
            !Mathf.Approximately(content.rect.height, contentHeight) ||
            !Mathf.Approximately(viewportSize.preferredHeight, visibleHeight);
        if (!changed) return; // Periodic price refresh must not interrupt scrolling/inertia.

        float oldHeight = selectedProvinceListPanel.rect.height;
        viewportSize.minHeight = viewportSize.preferredHeight = visibleHeight;
        selectedProvinceListPanel.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, panelHeight);
        // Preserve the top edge regardless of the authored pivot.
        selectedProvinceListPanel.anchoredPosition += Vector2.up *
            (oldHeight - panelHeight) * (1f - selectedProvinceListPanel.pivot.y);
        content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, contentHeight);
        LayoutRebuilder.ForceRebuildLayoutImmediate(selectedProvinceListPanel);
        LayoutRebuilder.ForceRebuildLayoutImmediate(content);
        selectedProvinceScroll.StopMovement();
        selectedProvinceScroll.vertical = count > Mathf.Max(1, selectedProvinceVisibleRows);
        Vector2 offset = content.anchoredPosition;
        offset.y = Mathf.Clamp(offset.y, 0, Mathf.Max(0, contentHeight - visibleHeight));
        content.anchoredPosition = offset;
    }

    public bool IsPeaceProvinceSelected(string id) => peaceTerms != null && peaceTerms.provinceIds.Contains(id);

    public void StopPeaceProvinceListScroll()
    {
        if (selectedProvinceScroll == null) return;
        selectedProvinceScroll.StopMovement();
        selectedProvinceScroll.velocity = Vector2.zero;
    }

    public void SetPeaceProvinceBrushActive(bool active)
    {
        if (selectedProvinceScroll == null) return;
        if (active && !peaceBrushScrollLockActive)
        {
            peaceBrushScrollWasEnabled = selectedProvinceScroll.enabled;
            peaceBrushScrollLockActive = true;
            selectedProvinceScroll.enabled = false;
        }
        else if (!active && peaceBrushScrollLockActive)
        {
            selectedProvinceScroll.enabled = peaceBrushScrollWasEnabled;
            peaceBrushScrollLockActive = false;
        }
        StopPeaceProvinceListScroll();
    }

    public void RemovePeaceProvince(string id)
    {
        if (!peaceSelecting || peaceTerms == null || string.IsNullOrEmpty(id)) return;
        if (peaceTerms.provinceIds.Remove(id)) RefreshPeaceConference();
    }

    void BindPeaceControls(bool bind)
    {
        BindPeaceOfferEntry(bind);
        Bind(openPeaceTableButton, OpenPeaceTable, bind);
        Bind(confirmPeaceButton, ConfirmPeaceConference, bind);
        Bind(cancelPeaceButton, ClosePeaceConference, bind);
        Bind(confirmPeaceSelectionButton, ConfirmPeaceProvinceSelection, bind);
        Bind(cancelPeaceSelectionButton, CancelPeaceProvinceSelection, bind);
        BindPeaceSide(attackerPeaceTable, bind);
        BindPeaceSide(defenderPeaceTable, bind);
        BindPeaceSide(sharedPeaceTable, bind);
        if (!bind) ClosePeaceConference();
    }

    void BindPeaceOfferEntry(bool bind)
    {
        // Remove only our temporary callbacks, including the legacy route.
        // Remember the old target so rebinding changed references cannot leak listeners.
        RemovePeaceOfferListeners(boundPeaceOfferButton);
        RemovePeaceOfferListeners(peaceAgreementButton);
        RemovePeaceOfferListeners(openPeaceOfferButton);
        boundPeaceOfferButton = bind ? EffectivePeaceOfferButton : null;
        if (boundPeaceOfferButton != null) boundPeaceOfferButton.onClick.AddListener(MakePeace);
    }

    void RemovePeaceOfferListeners(Button button)
    {
        if (button == null) return;
        button.onClick.RemoveListener(MakePeace);
        button.onClick.RemoveListener(OpenSelectedPeaceOffer);
    }

    void BindPeaceSide(PeaceTableReferences side, bool bind)
    {
        if (side == null) return;
        Bind(side.selectProvinces, BeginPeaceProvinceSelection, bind);
        Bind(side.autoSelect, AutoSelectPeaceProvinces, bind);
        Bind(side.takeAll, TakeAllPeaceProvinces, bind);
        Bind(side.reparations, TogglePeaceReparations, bind);
        Bind(side.militaryAccess, TogglePeaceAccess, bind);
        Bind(side.nonAggression, TogglePeacePact, bind);
    }

    void RefreshPeaceDiplomacy(bool ready, bool war)
    {
        Button entry = EffectivePeaceOfferButton;
        SetVisible(openPeaceOfferButton != null ? openPeaceOfferButton.gameObject : null, war && openPeaceOfferButton == entry);
        SetInteractable(openPeaceOfferButton, war && openPeaceOfferButton == entry);
        if (peaceAgreementButton != openPeaceOfferButton)
        {
            SetVisible(peaceAgreementButton != null ? peaceAgreementButton.gameObject : null, war && peaceAgreementButton == entry);
            SetInteractable(peaceAgreementButton, war && peaceAgreementButton == entry);
        }
        foreach (Button button in new[] { allianceButton, tradePactButton, militaryAccessButton,
            improveRelationshipButton, deteriorateRelationshipButton, ultimatumButton, nonAggressionButton })
            SetVisible(button != null ? button.gameObject : null, ready && !war);
        SetVisible(declareWarButton != null ? declareWarButton.gameObject : null, ready);
        if (declareWarLabel == null && declareWarButton != null)
            declareWarLabel = declareWarButton.GetComponentInChildren<TMP_Text>(true);
        if (declareWarLabel != null)
        {
            if (!warLabelColorSaved) { originalWarLabelColor = declareWarLabel.color; warLabelColorSaved = true; }
            declareWarLabel.color = war ? declareWarTextColor : originalWarLabelColor;
        }
        // Keep the war label readable/active; DeclareWar rejects duplicate declarations.
        SetInteractable(declareWarButton, ready);
        SetInteractable(tradePactButton, ready && !war && DiplomacyManager.Instance != null &&
            DiplomacyManager.Instance.GetRelation(PlayerTag, selectedCountryTag) >= 10);
    }

    void OpenSelectedPeaceOffer() { if (HasForeignTarget) OpenPeaceConference(selectedCountryTag); }

    public bool OpenPeaceConference(string opponentTag)
    {
        if (!CanOpenProvincePanels()) return false;
        var war = WarManager.Instance;
        if (war == null || string.IsNullOrEmpty(opponentTag) || peaceOfferPanel == null ||
            !war.TryGetPeaceConference(PlayerTag, opponentTag, out var view)) return false;
        ClosePeaceConference();
        war.RefreshNegotiationPoints();
        peaceView = view;
        peaceTerms = war.CreatePeaceTerms(view);
        EnforcePeacePanelVisibility();
        SetVisible(peaceOfferPanel, true);
        peaceOfferOpenedFrame = Time.frameCount;
        RefreshPeaceConference();
        return true;
    }

    public void OpenPeaceTable()
    {
        if (!CanOpenProvincePanels()) return;
        if (peaceTerms == null || peaceTablePanel == null) return;
        SetVisible(peaceOfferPanel, false);
        SetVisible(peaceTablePanel, true);
        EnforcePeacePanelVisibility();
        RefreshPeaceConference();
    }

    public void ClosePeaceConference()
    {
        FinishPeaceSelection(false);
        peaceTerms = null; peaceView = null;
        SetVisible(peaceOfferPanel, false);
        SetVisible(peaceTablePanel, false);
        SetVisible(peaceSelectionPanel, false);
        HidePeaceMapLabels();
        foreach (var entry in hiddenConferencePanels) SetVisible(entry.Key, entry.Value);
        hiddenConferencePanels.Clear();
    }

    void EnforcePeacePanelVisibility()
    {
        if (peaceTerms == null) return;
        if (peaceBottomControls == null)
            peaceBottomControls = FindDescendant(transform, "AltPanelveButon")?.gameObject;
        foreach (var panel in new[] { diplomacyPanel, economyPanel, productionPanel,
            populationPanel, mapModePanel, peaceBottomControls })
        {
            if (panel == null) continue;
            if (!hiddenConferencePanels.ContainsKey(panel)) hiddenConferencePanels[panel] = panel.activeSelf;
            SetVisible(panel, false);
        }
        if (peaceSelecting)
        {
            foreach (var panel in hiddenPeacePanels.Keys) SetVisible(panel, false);
        }
    }

    void UpdatePeacePresentation()
    {
        if (peaceTerms == null) return;
        bool pointerReleased = Input.GetMouseButtonUp(0);
        for (int i = 0; !pointerReleased && i < Input.touchCount; i++)
            pointerReleased = Input.GetTouch(i).phase == TouchPhase.Ended;
        DismissPeaceOfferOnPointerRelease(pointerReleased);
        if (peaceTerms == null) return;
        if (Time.unscaledTime >= nextPeaceRefresh)
        { nextPeaceRefresh = Time.unscaledTime + .5f; RefreshPeaceConference(); }
        if (peaceSelecting) PositionPeaceMapLabels();
    }

    void DismissPeaceOfferOnPointerRelease(bool pointerReleased)
    {
        // Runs in LateUpdate, after Button.onClick: opening the table takes priority.
        // Ignore the release that opened the offer itself.
        if (!pointerReleased || Time.frameCount == peaceOfferOpenedFrame || peaceSelecting ||
            peaceOfferPanel == null || !peaceOfferPanel.activeInHierarchy ||
            (peaceTablePanel != null && peaceTablePanel.activeInHierarchy)) return;
        ClosePeaceConference();
    }

    static void ApplyPeaceFlag(SVGImage image, Sprite flag)
    {
        if (image == null) return;
        image.sprite = flag;
        image.color = Color.white;
        image.enabled = flag != null;
    }

    void RefreshPeaceConference()
    {
        var war = WarManager.Instance;
        if (peaceTerms == null || war == null) return;
        if (!war.TryGetPeaceConference(peaceTerms.firstTag, peaceTerms.secondTag, out var view) ||
            view.startedTurn != peaceTerms.startedTurn)
        { ClosePeaceConference(); return; }
        if (peaceTerms.beneficiaryTag != view.beneficiaryTag)
        { peaceTerms = war.CreatePeaceTerms(view); peaceSelectionBefore = new List<string>(); }
        peaceView = view;
        peaceTerms.provinceIds.RemoveAll(id => !war.IsPeaceProvinceEligible(id, view));
        int remaining = view.budget - war.GetPeaceTermsCost(peaceTerms, view);
        RefreshPeaceSummary(attackerPeaceSummary, view.firstTag, true);
        RefreshPeaceSummary(defenderPeaceSummary, view.secondTag, false);
        RefreshPeaceTableSide(attackerPeaceTable, view.firstTag, remaining);
        RefreshPeaceTableSide(defenderPeaceTable, view.secondTag, remaining);
        RefreshPeaceTableSide(sharedPeaceTable, view.beneficiaryTag, remaining);
        SetText(selectionNegotiationPoints, $"{remaining} / {view.budget}");
        SetInteractable(confirmPeaceSelectionButton, remaining >= 0);
        bool pending = war.HasPendingPeaceOffer(view.firstTag, view.secondTag);
        SetInteractable(confirmPeaceButton, remaining >= 0 && !pending);
        SetText(peaceFeedbackText, pending ? "Barış teklifi gönderildi. Yanıt gelecek tur gelecek."
            : view.ready ? "Barış masası hazır. Şartları belirle."
            : "Karşı ülke henüz barışa hazır değil; gönderilen teklif reddedilir.");
        if (peaceSelecting)
        {
            RefreshSelectedProvinceRows();
            MapManager.Instance?.SetPeaceSelection(view, peaceTerms.provinceIds, Mathf.Max(0, remaining));
            RefreshPeaceMapLabels();
        }
    }

    static string PeaceCountryName(string tag)
        => CountryManager.Instance != null && tag != null && CountryManager.Instance.countries.TryGetValue(tag, out var c)
            ? c.DisplayName : tag ?? "";

    void RefreshPeaceSummary(PeaceSummaryReferences refs, string tag, bool first)
    {
        if (refs == null || peaceView == null) return;
        SetText(refs.countryName, PeaceCountryName(tag));
        ApplyPeaceFlag(refs.countryFlag, CountryFlagDatabase.GetFlagSprite(tag));
        SetText(refs.soldierLosses, (first ? peaceView.firstCasualties : peaceView.secondCasualties).ToString("N0"));
        SetText(refs.provinceDelta, (first ? peaceView.firstTerritoryDelta : peaceView.secondTerritoryDelta).ToString("+0;-0;0"));
        SetText(refs.populationLosses, (first ? peaceView.firstPopulationLoss : peaceView.secondPopulationLoss).ToString("N0"));
        SetText(refs.economyLosses, (first ? peaceView.firstEconomyLoss : peaceView.secondEconomyLoss).ToString("N0"));
        SetPeaceBalance(refs.warBalance, tag, false);
        RefreshPeaceAllies(refs, tag);
    }

    void SetPeaceBalance(Slider slider, string tag, bool deductDraft)
    {
        if (slider == null || peaceView == null) return;
        bool first = tag == peaceView.firstTag;
        int earned = first ? peaceView.firstNegotiationPoints : peaceView.secondNegotiationPoints;
        int maximum = first ? peaceView.firstMaxNegotiationPoints : peaceView.secondMaxNegotiationPoints;
        if (deductDraft && tag == peaceView.beneficiaryTag && peaceTerms != null && WarManager.Instance != null)
            earned -= WarManager.Instance.GetPeaceTermsCost(peaceTerms, peaceView);
        slider.SetValueWithoutNotify(Mathf.Lerp(slider.minValue, slider.maxValue,
            (float)PeaceNegotiationRules.PointRatio(earned, maximum)));
    }

    void RefreshPeaceAllies(PeaceSummaryReferences refs, string tag)
    {
        if (refs.allyTemplate == null || CountryManager.Instance == null || DiplomacyManager.Instance == null) return;
        var allies = new List<string>();
        foreach (string other in CountryManager.Instance.countries.Keys)
            if (other != tag && DiplomacyManager.Instance.IsAllianceActive(tag, other)) allies.Add(other);
        allies.Sort(StringComparer.Ordinal);
        string key = tag + ":" + string.Join(",", allies);
        if (refs.alliesKey == key) return;
        refs.alliesKey = key;
        SetVisible(refs.allyTemplate, false);
        for (int i = 0; i < allies.Count; i++)
        {
            if (refs.copies.Count <= i)
            {
                GameObject copy = Instantiate(refs.allyTemplate, refs.allyTemplate.transform.parent, false);
                copy.name = "Muttefik" + (i + 1);
                refs.copies.Add(copy);
            }
            var row = refs.copies[i];
            if (row == null) continue;
            // The original template's explicit references identify the matching clone children.
            string namePath = RelativePeacePath(refs.allyTemplate.transform, refs.allyName != null ? refs.allyName.transform : null);
            string flagPath = RelativePeacePath(refs.allyTemplate.transform, refs.allyFlag != null ? refs.allyFlag.transform : null);
            Transform nameNode = namePath == null ? null : namePath.Length == 0 ? row.transform : row.transform.Find(namePath);
            Transform flagNode = flagPath == null ? null : flagPath.Length == 0 ? row.transform : row.transform.Find(flagPath);
            SetText(nameNode != null ? nameNode.GetComponent<TMP_Text>() : null, PeaceCountryName(allies[i]));
            ApplyPeaceFlag(flagNode != null ? flagNode.GetComponent<SVGImage>() : null, CountryFlagDatabase.GetFlagSprite(allies[i]));
            SetVisible(row, true);
        }
        for (int i = allies.Count; i < refs.copies.Count; i++) SetVisible(refs.copies[i], false);
    }

    static string RelativePeacePath(Transform root, Transform child)
    {
        if (root == null || child == null) return null;
        var parts = new List<string>();
        while (child != root)
        { if (child == null) return null; parts.Insert(0, child.name); child = child.parent; }
        return string.Join("/", parts);
    }

    void RefreshPeaceTableSide(PeaceTableReferences refs, string tag, int remaining)
    {
        if (refs == null || peaceView == null) return;
        bool winner = tag == peaceView.beneficiaryTag;
        SetText(refs.countryName, PeaceCountryName(tag));
        ApplyPeaceFlag(refs.countryFlag, CountryFlagDatabase.GetFlagSprite(tag));
        SetPeaceBalance(refs.warBalance, tag, true);
        int total = winner ? peaceView.budget : 0;
        int left = winner ? remaining : 0;
        SetText(refs.negotiationPoints, $"{left} / {total} Müzakere Puanı  (Harcanan: {total - left})");
        SetText(refs.reparationsAmount, peaceView.reparationsAmount.ToString("N0"));
        SetText(refs.reparationsCost, peaceView.reparationsCost.ToString());
        SetText(refs.accessDuration, peaceView.accessTurns + " tur");
        SetText(refs.accessCost, peaceView.accessCost.ToString());
        SetText(refs.pactDuration, peaceView.pactTurns + " tur");
        SetText(refs.pactCost, peaceView.pactCost.ToString());
        SetInteractable(refs.selectProvinces, winner);
        SetInteractable(refs.autoSelect, winner);
        int nonTerritory = (peaceTerms.reparations ? peaceView.reparationsCost : 0) +
            (peaceTerms.militaryAccess ? peaceView.accessCost : 0) + (peaceTerms.nonAggression ? peaceView.pactCost : 0);
        SetInteractable(refs.takeAll, winner && peaceView.occupiedPoints == peaceView.countryPoints &&
            peaceView.countryPoints > 0 && peaceView.budget - nonTerritory >= peaceView.countryPoints);
        SetInteractable(refs.reparations, winner && (peaceTerms.reparations || remaining >= peaceView.reparationsCost));
        SetInteractable(refs.militaryAccess, winner && (peaceTerms.militaryAccess || remaining >= peaceView.accessCost));
        SetInteractable(refs.nonAggression, winner && (peaceTerms.nonAggression || remaining >= peaceView.pactCost));
        SetVisible(refs.reparationsSelected, winner && peaceTerms.reparations);
        SetVisible(refs.accessSelected, winner && peaceTerms.militaryAccess);
        SetVisible(refs.pactSelected, winner && peaceTerms.nonAggression);
        if (refs.requestedProvinces != null)
        {
            var names = new List<string>();
            if (winner) foreach (string id in peaceTerms.provinceIds)
                names.Add(MapManager.Instance?.GetProvince(id)?.DisplayName ?? id);
            refs.requestedProvinces.text = string.Join(", ", names);
        }
    }

    public void BeginPeaceProvinceSelection()
    {
        if (!CanOpenProvincePanels()) return;
        if (peaceTerms == null || peaceView == null || MapManager.Instance == null || peaceSelecting) return;
        CancelRecruit(); CancelMove();
        peaceSelectionBefore = new List<string>(peaceTerms.provinceIds);
        peacePreviousMapMode = MapManager.Instance.CurrentMapMode;
        hiddenPeacePanels.Clear();
        foreach (GameObject panel in new[] { peaceOfferPanel, peaceTablePanel, diplomacyPanel, economyPanel,
            productionPanel, populationPanel, mapModePanel }) HideForPeaceSelection(panel);
        if (panelsToHideForPeaceSelection != null)
            foreach (var panel in panelsToHideForPeaceSelection) HideForPeaceSelection(panel);
        peaceSelecting = true;
        SetVisible(peaceSelectionPanel, true);
        RefreshPeaceConference();
        if (peaceSelecting)
        {
            MapManager.Instance.ClearSelectionTint();
            MapManager.Instance.SetMapMode(MapMode.PeaceNegotiation);
        }
    }

    void HideForPeaceSelection(GameObject panel)
    {
        if (panel == null || panel == peaceSelectionPanel || hiddenPeacePanels.ContainsKey(panel)) return;
        hiddenPeacePanels[panel] = panel.activeSelf;
        SetVisible(panel, false);
    }

    public void SelectPeaceProvince(string id)
    {
        if (!peaceSelecting || peaceTerms == null || peaceView == null || WarManager.Instance == null) return;
        RefreshPeaceConference();
        if (peaceTerms == null) return;
        if (!peaceTerms.provinceIds.Remove(id))
        {
            int remaining = peaceView.budget - WarManager.Instance.GetPeaceTermsCost(peaceTerms, peaceView);
            if (!WarManager.Instance.IsPeaceProvinceEligible(id, peaceView) || WarManager.Instance.GetNegotiationPoints(id) > remaining) return;
            peaceTerms.provinceIds.Add(id);
        }
        RefreshPeaceConference();
    }

    public void AutoSelectPeaceProvinces()
    {
        if (peaceTerms == null || peaceView == null || WarManager.Instance == null) return;
        BeginPeaceProvinceSelection();
        peaceTerms.provinceIds.Clear();
        int remaining = peaceView.budget - WarManager.Instance.GetPeaceTermsCost(peaceTerms, peaceView);
        peaceTerms.provinceIds = WarManager.Instance.AutoSelectPeaceProvinces(peaceView, remaining);
        RefreshPeaceConference();
    }

    public void TakeAllPeaceProvinces()
    {
        if (peaceTerms == null || peaceView == null || WarManager.Instance == null || EconomyManager.Instance == null) return;
        var saved = new List<string>(peaceTerms.provinceIds);
        peaceTerms.provinceIds.Clear();
        int remaining = peaceView.budget - WarManager.Instance.GetPeaceTermsCost(peaceTerms, peaceView);
        if (peaceView.countryPoints > remaining || peaceView.countryPoints != peaceView.occupiedPoints)
        { peaceTerms.provinceIds = saved; return; }
        peaceTerms.provinceIds.AddRange(EconomyManager.Instance.GetOwnedProvinces(peaceView.payerTag));
        RefreshPeaceConference();
    }

    public void ConfirmPeaceProvinceSelection()
    {
        if (!peaceSelecting) return;
        RefreshPeaceConference();
        if (!peaceSelecting || peaceTerms == null || peaceView == null || WarManager.Instance == null ||
            WarManager.Instance.GetPeaceTermsCost(peaceTerms, peaceView) > peaceView.budget) return;
        FinishPeaceSelection(false);
        OpenPeaceTable();
    }
    public void CancelPeaceProvinceSelection() => FinishPeaceSelection(true);
    void FinishPeaceSelection(bool cancel)
    {
        if (!peaceSelecting) return;
        peaceSelecting = false;
        if (cancel && peaceTerms != null && peaceSelectionBefore != null) peaceTerms.provinceIds = peaceSelectionBefore;
        peaceSelectionBefore = null;
        foreach (var entry in hiddenPeacePanels) SetVisible(entry.Key, entry.Value);
        hiddenPeacePanels.Clear();
        SetVisible(peaceSelectionPanel, false);
        foreach (var row in selectedProvinceRows) SetVisible(row.root, false);
        MapManager.Instance?.ClearPeaceSelection();
        MapManager.Instance?.SetMapMode(peacePreviousMapMode);
        HidePeaceMapLabels();
        RefreshPeaceConference();
    }

    void TogglePeaceReparations() { TogglePeaceTerm(0); }
    void TogglePeaceAccess() { TogglePeaceTerm(1); }
    void TogglePeacePact() { TogglePeaceTerm(2); }
    void TogglePeaceTerm(int kind)
    {
        if (peaceTerms == null || peaceView == null || WarManager.Instance == null) return;
        bool old = kind == 0 ? peaceTerms.reparations : kind == 1 ? peaceTerms.militaryAccess : peaceTerms.nonAggression;
        int cost = kind == 0 ? peaceView.reparationsCost : kind == 1 ? peaceView.accessCost : peaceView.pactCost;
        if (!old && peaceView.budget - WarManager.Instance.GetPeaceTermsCost(peaceTerms, peaceView) < cost) return;
        if (kind == 0) peaceTerms.reparations = !old;
        else if (kind == 1) peaceTerms.militaryAccess = !old;
        else peaceTerms.nonAggression = !old;
        RefreshPeaceConference();
    }

    public void ConfirmPeaceConference()
    {
        if (peaceTerms == null || WarManager.Instance == null) return;
        bool accepted = WarManager.Instance.TrySubmitPeaceTerms(peaceTerms, out string reason);
        SetText(peaceFeedbackText, reason); ShowFeedback(reason);
        if (accepted) { ClosePeaceConference(); RefreshAll(); }
    }

    void RefreshPeaceMapLabels()
    {
        if (WarManager.Instance == null || MapManager.Instance == null) return;
        if (negotiationMapLabelTemplate == null)
        {
            PreparePeaceMapOverlayIcon();
            peaceMapOverlayPoints.Clear();
            foreach (var province in MapManager.Instance.GetAllProvinces())
                if (province != null && WarManager.Instance.IsPeaceProvinceEligible(province.id, peaceView))
                    peaceMapOverlayPoints[province.id] = WarManager.Instance.GetNegotiationPoints(province.id).ToString();
            return;
        }
        SetVisible(negotiationMapLabelTemplate.gameObject, false);
        foreach (var p in MapManager.Instance.GetAllProvinces())
        {
            if (p == null || !p.IsLand) continue;
            bool eligible = WarManager.Instance.IsPeaceProvinceEligible(p.id, peaceView);
            if (!peaceMapLabels.TryGetValue(p.id, out var label) || label == null)
            {
                label = Instantiate(negotiationMapLabelTemplate, negotiationMapLabelTemplate.transform.parent, false);
                label.name = "MuzakerePuani_" + p.id;
                label.raycastTarget = false;
                Image icon = label.GetComponentInChildren<Image>(true);
                if (icon != null)
                { icon.sprite = negotiationPointIcon; icon.raycastTarget = false; icon.enabled = negotiationPointIcon != null; }
                peaceMapLabels[p.id] = label;
            }
            label.text = WarManager.Instance.GetNegotiationPoints(p.id).ToString();
            SetVisible(label.gameObject, eligible);
        }
    }

    bool IsPeaceMapPointCoveredByUi(Vector2 screenPoint, Camera uiCamera)
    {
        if (selectedProvinceListPanel != null && selectedProvinceListPanel.gameObject.activeInHierarchy &&
            RectTransformUtility.RectangleContainsScreenPoint(selectedProvinceListPanel, screenPoint, uiCamera)) return true;
        var eventSystem = UnityEngine.EventSystems.EventSystem.current;
        if (eventSystem == null) return false;
        var pointer = new UnityEngine.EventSystems.PointerEventData(eventSystem) { position = screenPoint };
        peaceUiRaycastHits.Clear();
        eventSystem.RaycastAll(pointer, peaceUiRaycastHits);
        foreach (var hit in peaceUiRaycastHits)
        {
            if (hit.gameObject == null) continue;
            var graphic = hit.gameObject.GetComponent<UnityEngine.UI.Graphic>();
            if (graphic != null && graphic.raycastTarget) return true;
        }
        return false;
    }

    void PositionPeaceMapLabels()
    {
        Camera camera = Camera.main;
        var map = MapManager.Instance;
        if (camera == null || map == null || negotiationMapLabelTemplate == null) return;
        Canvas canvas = negotiationMapLabelTemplate.GetComponentInParent<Canvas>();
        foreach (var pair in peaceMapLabels)
        {
            TMP_Text label = pair.Value;
            if (label == null) continue;
            Vector3? position = map.GetProvinceInteriorLabelPosition(pair.Key);
            if (!position.HasValue) { SetVisible(label.gameObject, false); continue; }
            Vector3 screen = camera.WorldToScreenPoint(position.Value);
            Vector2 screenPoint = new Vector2(screen.x, screen.y);
            bool visible = screen.z > 0 && camera.pixelRect.Contains(screenPoint) &&
                WarManager.Instance != null && peaceView != null &&
                WarManager.Instance.IsPeaceProvinceEligible(pair.Key, peaceView) &&
                !IsPeaceMapPointCoveredByUi(screenPoint,
                    canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null);
            SetVisible(label.gameObject, visible);
            if (!visible) continue;
            if (canvas != null && canvas.renderMode == RenderMode.WorldSpace) label.transform.position = position.Value;
            else if (label.transform.parent is RectTransform parent && RectTransformUtility.ScreenPointToLocalPointInRectangle(
                parent, screen, canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null, out Vector2 local))
                label.rectTransform.anchoredPosition = local;
        }
    }

    void OnGUI()
    {
        DrawFeedback();
        DrawDiplomaticOfferDialog();
        if (!peaceSelecting || negotiationMapLabelTemplate != null || Event.current.type != EventType.Repaint) return;
        var camera = Camera.main;
        var map = MapManager.Instance;
        if (camera == null || map == null) return;
        float scale = Mathf.Clamp(Screen.height / 1080f, .8f, 1.6f);
        if (peaceMapOverlayStyle == null)
            peaceMapOverlayStyle = new GUIStyle(GUI.skin.label) {
                alignment = TextAnchor.MiddleLeft, fontStyle = FontStyle.Bold
            };
        peaceMapOverlayStyle.fontSize = Mathf.RoundToInt(18f * scale);
        Color previousColor = GUI.color;
        GUI.color = Color.white;
        try
        {
            foreach (var pair in peaceMapOverlayPoints)
            {
                Vector3? world = map.GetProvinceInteriorLabelPosition(pair.Key);
                if (!world.HasValue) continue;
                Vector3 screen = camera.WorldToScreenPoint(world.Value);
                if (screen.z <= 0 || !camera.pixelRect.Contains(new Vector2(screen.x, screen.y))) continue;
                Canvas canvas = peaceSelectionPanel != null ? peaceSelectionPanel.GetComponentInParent<Canvas>() : null;
                Camera uiCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                if (IsPeaceMapPointCoveredByUi(screen, uiCamera)) continue;
                float iconSize = 24f * scale;
                float width = iconSize + 4f * scale + peaceMapOverlayStyle.CalcSize(new GUIContent(pair.Value)).x;
                float x = screen.x - width * .5f, y = Screen.height - screen.y - iconSize * .5f;
                if (peaceMapOverlayIcon != null)
                    GUI.DrawTexture(new Rect(x, y, iconSize, iconSize), peaceMapOverlayIcon, ScaleMode.ScaleToFit, true);
                else if (negotiationPointIcon != null && negotiationPointIcon.texture != null &&
                    !negotiationPointIcon.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color))
                {
                    Rect uv = negotiationPointIcon.textureRect;
                    Texture texture = negotiationPointIcon.texture;
                    GUI.DrawTextureWithTexCoords(new Rect(x, y, iconSize, iconSize), texture,
                        new Rect(uv.x / texture.width, uv.y / texture.height, uv.width / texture.width, uv.height / texture.height));
                }
                Rect textRect = new Rect(x + iconSize + 4f * scale, y, width - iconSize, iconSize);
                peaceMapOverlayStyle.normal.textColor = Color.black;
                GUI.Label(new Rect(textRect.x + scale, textRect.y + scale, textRect.width, textRect.height), pair.Value, peaceMapOverlayStyle);
                peaceMapOverlayStyle.normal.textColor = Color.white;
                GUI.Label(textRect, pair.Value, peaceMapOverlayStyle);
            }
        }
        finally { GUI.color = previousColor; }
    }

    void HidePeaceMapLabels()
    {
        peaceMapOverlayPoints.Clear();
        if (peaceMapOverlayIcon != null) Destroy(peaceMapOverlayIcon);
        peaceMapOverlayIcon = null;
        foreach (var label in peaceMapLabels.Values) if (label != null) SetVisible(label.gameObject, false);
    }

    void PreparePeaceMapOverlayIcon()
    {
        if (peaceMapOverlayIcon != null || negotiationPointIcon == null ||
            !negotiationPointIcon.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color)) return;
        // Vector sprites store a gradient atlas in sprite.texture, not the icon image.
        Shader shader = Shader.Find(negotiationPointIcon.texture != null ? "Unlit/VectorGradient" : "Unlit/Vector");
        if (shader == null) return;
        var material = new Material(shader);
        try { peaceMapOverlayIcon = VectorUtils.RenderSpriteToTexture2D(negotiationPointIcon, 64, 64, material, 4); }
        finally { Destroy(material); }
    }
}
