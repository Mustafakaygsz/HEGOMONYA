using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Unity.VectorGraphics;

public partial class NewGameUIManager
{
    [Header("Vilayetteki Birlik Seçimi")]
    [SerializeField] private RectTransform armySelectionRoot;
    [SerializeField] private Sprite[] armySelectionUnitSprites = new Sprite[6];

    struct ArmyChoice
    {
        public string province, owner;
        public int tier, rank, amount;
        public bool ship, transport;
        public bool SameProfile(ArmyChoice other) => province == other.province && owner == other.owner
            && tier == other.tier && rank == other.rank && ship == other.ship && transport == other.transport;
    }

    sealed class ArmyChoiceRow
    {
        public ArmyChoice choice;
        public Button button;
        public TMP_Text name, amount;
        public SVGImage type;
        public Image star;
    }

    readonly List<ArmyChoice> armyChoices = new List<ArmyChoice>();
    readonly List<ArmyChoice> armyChoiceScratch = new List<ArmyChoice>();
    readonly List<ArmyManager.LandTroopStack> armyChoiceLand = new List<ArmyManager.LandTroopStack>();
    readonly List<ArmyChoiceRow> armyChoiceRows = new List<ArmyChoiceRow>();
    Button armySelectionButton;
    TMP_Text armySelectionCaption;
    SVGImage armySelectionType;
    Image armySelectionStar;
    RectTransform armySelectionPopup, armySelectionContent;
    GameObject armySelectionBlocker;
    RectTransform armyChoiceRowTemplate;
    bool ownsArmySelectionUI;
    string armyChoiceProvince = "";
    float nextArmyChoiceRefresh;
    int armyChoiceClosedFrame = -1;
    bool refreshingArmyChoices;

    public bool IsArmySelectionListOpen => armySelectionPopup != null && armySelectionPopup.gameObject.activeInHierarchy;
    public bool BlocksArmySelectionMapInput => IsArmySelectionListOpen || armyChoiceClosedFrame == Time.frameCount;
    string ArmySelectionSourceProvince => !string.IsNullOrEmpty(moveFromId) ? moveFromId : selectedProvinceId;
    bool HasArmyForSelection() => armyChoices.Count > 0;

    void OnDestroy()
    {
        if (!ownsArmySelectionUI) return;
        if (armySelectionButton != null)
        {
            if (Application.isPlaying) Destroy(armySelectionButton.gameObject);
            else DestroyImmediate(armySelectionButton.gameObject);
        }
        if (armySelectionBlocker != null)
        {
            if (Application.isPlaying) Destroy(armySelectionBlocker);
            else DestroyImmediate(armySelectionBlocker);
        }
    }

    void OnArmySelectionCombat(ArmyManager.CombatReport report) => refreshPending = true;

    void UpdateArmySelectionList()
    {
        if (armySelectionButton != null && !armySelectionButton.gameObject.activeInHierarchy)
            CloseArmySelectionList();
        if (IsArmySelectionListOpen && Input.GetKeyDown(KeyCode.Escape)) CloseArmySelectionList();
        if (Time.unscaledTime < nextArmyChoiceRefresh) return;
        nextArmyChoiceRefresh = Time.unscaledTime + .25f;
        if (RefreshArmySelectionList()) RefreshArmyControls();
    }

    void AddArmyChoice(ArmyChoice choice)
    {
        if (choice.amount <= 0 || choice.owner != PlayerTag) return;
        for (int i = 0; i < armyChoiceScratch.Count; i++)
            if (armyChoiceScratch[i].SameProfile(choice))
            {
                var merged = armyChoiceScratch[i];
                merged.amount = (int)System.Math.Min(int.MaxValue, (long)merged.amount + choice.amount);
                armyChoiceScratch[i] = merged;
                return;
            }
        armyChoiceScratch.Add(choice);
    }

    bool RefreshArmySelectionList()
    {
        if (refreshingArmyChoices) return false;
        refreshingArmyChoices = true;
        try
        {
            EnsureArmySelectionUI();
            string province = ArmySelectionSourceProvince;
            var army = ArmyManager.Instance;
            var data = MapManager.Instance?.GetProvince(province);
            armyChoiceScratch.Clear();
            if (army != null && HasPlayerCountry && data != null && !data.IsLake)
            {
                if (data.IsSea)
                {
                    foreach (var stack in army.GetSeaTroopStacks(province))
                        AddArmyChoice(new ArmyChoice { province = province, owner = stack.OwnerTag, tier = stack.Tier,
                            rank = stack.ExperienceTier, amount = stack.Amount, ship = true, transport = stack.IsTransport });
                }
                else
                {
                    army.GetLandTroopStacks(province, armyChoiceLand);
                    foreach (var stack in armyChoiceLand)
                        AddArmyChoice(new ArmyChoice { province = province, owner = stack.OwnerTag, tier = stack.Tier,
                            rank = stack.ExperienceTier, amount = stack.Amount });
                }
            }
            armyChoiceScratch.Sort((a, b) => {
                int order = a.tier.CompareTo(b.tier);
                if (order == 0) order = a.rank.CompareTo(b.rank);
                return order != 0 ? order : a.transport.CompareTo(b.transport);
            });
            bool changed = armyChoiceProvince != province || armyChoices.Count != armyChoiceScratch.Count;
            for (int i = 0; !changed && i < armyChoices.Count; i++)
                changed = !armyChoices[i].SameProfile(armyChoiceScratch[i]) || armyChoices[i].amount != armyChoiceScratch[i].amount;
            if (armyChoiceProvince != province) CloseArmySelectionList();
            armyChoiceProvince = province;
            armyChoices.Clear();
            armyChoices.AddRange(armyChoiceScratch);

            int selected = -1;
            if (army != null)
                for (int i = 0; i < armyChoices.Count; i++)
                {
                    var choice = armyChoices[i];
                    if (army.IsArmyProfileSelected(choice.province, choice.owner, choice.tier, choice.rank, choice.transport))
                    { selected = i; break; }
                }
            if (selected < 0 && army != null)
            {
                // A vanished profile must never transfer its pending target to another group.
                if (!string.IsNullOrEmpty(moveFromId)) CancelMove();
                army.ClearArmyProfileSelection();
                if (armyChoices.Count > 0)
                {
                    var first = armyChoices[0];
                    if (army.SelectArmyProfile(first.province, first.owner, first.tier, first.rank, first.transport)) selected = 0;
                }
                changed = true;
                TroopLabelManager.Instance?.RefreshArmySelectionVisuals();
            }
            if (armySelectionButton == null) return changed;
            bool available = armyChoices.Count > 0 && CanOpenProvincePanels() && peaceTerms == null
                && TurnManager.Instance?.IsTransitioning != true;
            if (!available) CloseArmySelectionList();
            armySelectionButton.gameObject.SetActive(available);
            SetText(armySelectionCaption, selected >= 0
                ? UnitChoiceName(armyChoices[selected]) + " · S" + armyChoices[selected].tier + " · "
                    + armyChoices[selected].amount.ToString("N0") + " ▲"
                : "BİRLİK SEÇ  ▲");
            if (selected >= 0)
            {
                if (armySelectionType != null) armySelectionType.sprite = ArmyChoiceSprite(armyChoices[selected]);
                if (armySelectionStar != null)
                {
                    armySelectionStar.sprite = TroopLabelManager.ExperienceSprite(armyChoices[selected].rank);
                    armySelectionStar.gameObject.SetActive(armySelectionStar.sprite != null);
                }
            }
            LayoutArmyChoiceCaption(armySelectionCaption, armySelectionType, armySelectionStar);
            for (int i = 0; i < armyChoices.Count; i++)
            {
                if (i >= armyChoiceRows.Count) armyChoiceRows.Add(CreateArmyChoiceRow());
                var row = armyChoiceRows[i];
                row.choice = armyChoices[i];
                if (row.button == null) continue;
                row.button.gameObject.SetActive(true);
                row.button.GetComponent<RectTransform>().anchoredPosition = new Vector2(0f, -4f - i * 58f);
                SetText(row.name, UnitChoiceName(row.choice) + "\nSEVİYE " + row.choice.tier);
                SetText(row.amount, row.choice.amount.ToString("N0") + (row.choice.ship && !row.choice.transport ? " gemi" : " asker"));
                if (row.type != null) row.type.sprite = ArmyChoiceSprite(row.choice);
                if (row.star != null)
                {
                    row.star.sprite = TroopLabelManager.ExperienceSprite(row.choice.rank);
                    row.star.gameObject.SetActive(row.star.sprite != null);
                }
                LayoutArmyChoiceCaption(row.name, row.type, row.star, row.amount);
            }
            for (int i = armyChoices.Count; i < armyChoiceRows.Count; i++)
                if (armyChoiceRows[i].button != null) armyChoiceRows[i].button.gameObject.SetActive(false);
            if (armySelectionContent != null) armySelectionContent.sizeDelta = new Vector2(0f, armyChoices.Count * 58f + 8f);
            if (IsArmySelectionListOpen) LayoutArmySelectionPopup();
            return changed;
        }
        finally { refreshingArmyChoices = false; }
    }

    string UnitChoiceName(ArmyChoice choice)
    {
        var source = MilitaryReferences(choice.tier, choice.ship && !choice.transport);
        string name = source?.birlikAdiYazisi != null ? source.birlikAdiYazisi.text : "";
        if (string.IsNullOrWhiteSpace(name))
            name = choice.ship && !choice.transport ? (choice.tier == 3 ? "KALYON" : choice.tier == 2 ? "KADIRGA" : "FİLİKA")
                : choice.tier == 3 ? "ŞÖVALYE" : choice.tier == 2 ? "PİYADE" : "ACEMİ";
        return name;
    }

    Sprite ArmyChoiceSprite(ArmyChoice choice)
    {
        int index = (choice.ship && !choice.transport ? 3 : 0) + Mathf.Clamp(choice.tier, 1, 3) - 1;
        return armySelectionUnitSprites != null && index < armySelectionUnitSprites.Length ? armySelectionUnitSprites[index] : null;
    }

    void SelectArmyChoice(ArmyChoice choice)
    {
        var army = ArmyManager.Instance;
        if (army == null || choice.province != ArmySelectionSourceProvince
            || TurnManager.Instance?.IsTransitioning == true || !CanOpenProvincePanels()
            || !army.SelectArmyProfile(choice.province, choice.owner, choice.tier, choice.rank, choice.transport))
        { RefreshArmySelectionList(); return; }
        CloseArmySelectionList();
        CancelRecruit();
        CancelMove();
        CancelDisband();
        selectedProvinceId = choice.province;
        militaryProductionSelectionActive = false;
        moveFromId = choice.province;
        var movement = GetMovementForProvince(choice.province);
        ConfigureSlider(altPaneller.moveSlider, movement.MovableTroops);
        altPaneller.moveSlider?.SetValueWithoutNotify(movement.MovableTroops);
        TroopLabelManager.Instance?.RefreshArmySelectionVisuals();
        RefreshAll();
    }

    public void ToggleArmySelectionList()
    {
        if (IsArmySelectionListOpen) { CloseArmySelectionList(); return; }
        RefreshArmySelectionList();
        if (armySelectionPopup == null || armySelectionButton == null || !armySelectionButton.gameObject.activeInHierarchy
            || armyChoices.Count == 0 || !CanOpenProvincePanels()
            || TurnManager.Instance?.IsTransitioning == true) return;
        LayoutArmySelectionPopup();
        armySelectionPopup.gameObject.SetActive(true);
        if (armySelectionBlocker != null) armySelectionBlocker.SetActive(true);
        if (armySelectionContent != null) armySelectionContent.anchoredPosition = Vector2.zero;
        MapManager.Instance?.ResetCameraInputForArmySelection();
    }

    public void CloseArmySelectionList()
    {
        if (armySelectionPopup != null && armySelectionPopup.gameObject.activeSelf) armyChoiceClosedFrame = Time.frameCount;
        if (armySelectionPopup != null) armySelectionPopup.gameObject.SetActive(false);
        if (armySelectionBlocker != null) armySelectionBlocker.SetActive(false);
    }

    void LayoutArmySelectionPopup()
    {
        if (armySelectionPopup == null || armySelectionButton == null) return;
        Canvas canvas = armySelectionRoot != null ? armySelectionRoot.GetComponentInParent<Canvas>() : null;
        var canvasRect = canvas != null ? canvas.rootCanvas.transform as RectTransform : null;
        var trigger = armySelectionButton.transform as RectTransform;
        if (canvasRect == null || trigger == null) return;
        var corners = new Vector3[4];
        canvasRect.GetWorldCorners(corners);
        Vector3 topRight = trigger.InverseTransformPoint(corners[2]);
        float width = Mathf.Max(1f, Mathf.Min(480f, topRight.x - trigger.rect.xMin - 8f));
        float height = Mathf.Max(1f, Mathf.Min(360f, topRight.y - trigger.rect.yMax - 12f));
        height = Mathf.Min(height, armyChoices.Count * 58f + 8f);
        armySelectionPopup.sizeDelta = new Vector2(width, height);
    }

    void EnsureArmySelectionUI()
    {
        if (armySelectionButton != null) return;
        // The authored picker may have been moved out of its original container.
        var existing = FindDescendant(transform, "BirlikSecimi");
        if (existing != null) armySelectionRoot = existing.parent as RectTransform;
        if (armySelectionRoot == null) armySelectionRoot = FindDescendant(transform, "SeviyeKapsayici") as RectTransform;
        var parentCanvas = armySelectionRoot != null ? armySelectionRoot.GetComponentInParent<Canvas>() : null;
        if (armySelectionRoot == null || parentCanvas == null) return;
        if (existing == null) existing = FindDirectChild(armySelectionRoot, "BirlikSecimi");
        if (existing != null)
        {
            armySelectionButton = existing.GetComponent<Button>();
            armySelectionCaption = FindDescendant(existing, "SecilenBirlik")?.GetComponent<TMP_Text>();
            armySelectionType = FindDescendant(existing, "SecilenBirlikIkonu")?.GetComponent<SVGImage>();
            armySelectionStar = FindDescendant(existing, "SecilenBirlikYildizi")?.GetComponent<Image>();
            armySelectionPopup = FindDescendant(existing, "YukariAcilanBirlikListesi") as RectTransform;
            armySelectionContent = FindDescendant(existing, "BirlikSatirlari") as RectTransform;
            armyChoiceRowTemplate = FindDescendant(existing, "SatirSablonu") as RectTransform;
            armySelectionBlocker = FindDirectChild(parentCanvas.rootCanvas.transform, "BirlikSecimiHaritaEngeli")?.gameObject;
            if (armySelectionButton != null) Bind(armySelectionButton, ToggleArmySelectionList, true);
            if (armySelectionBlocker != null) Bind(armySelectionBlocker.GetComponent<Button>(), CloseArmySelectionList, true);
            CloseArmySelectionList();
            return;
        }
        ownsArmySelectionUI = true;
        var root = ArmyChoiceRect("BirlikSecimi", armySelectionRoot);
        root.anchorMin = root.anchorMax = new Vector2(0f, 1f);
        root.pivot = Vector2.zero;
        root.anchoredPosition = new Vector2(0f, 8f);
        root.sizeDelta = new Vector2(300f, 48f);
        var canvas = root.gameObject.AddComponent<Canvas>();
        canvas.overrideSorting = true;
        canvas.sortingOrder = parentCanvas.rootCanvas.sortingOrder + 20;
        canvas.worldCamera = parentCanvas.rootCanvas.worldCamera;
        root.gameObject.AddComponent<GraphicRaycaster>();
        root.anchorMin = root.anchorMax = Vector2.zero;
        root.pivot = Vector2.zero;
        root.anchoredPosition = Vector2.zero;
        root.sizeDelta = new Vector2(300f, 64f);
        armySelectionButton = ArmyChoiceButton(root, new Color32(22, 34, 53, 255));
        armySelectionButton.onClick.AddListener(ToggleArmySelectionList);
        armySelectionType = ArmyChoiceIcon<SVGImage>("SecilenBirlikIkonu", root, 24f, 36f);
        armySelectionStar = ArmyChoiceIcon<Image>("SecilenBirlikYildizi", root, 62f, 26f);
        armySelectionCaption = ArmyChoiceText("SecilenBirlik", root, 18f);
        StretchArmyChoice(armySelectionCaption.rectTransform, new Vector2(82f, 4f), new Vector2(-10f, -4f));

        var blocker = ArmyChoiceRect("BirlikSecimiHaritaEngeli", parentCanvas.rootCanvas.transform);
        StretchArmyChoice(blocker, Vector2.zero, Vector2.zero);
        var blockerCanvas = blocker.gameObject.AddComponent<Canvas>();
        blockerCanvas.overrideSorting = true;
        blockerCanvas.sortingOrder = canvas.sortingOrder - 1;
        blockerCanvas.worldCamera = parentCanvas.rootCanvas.worldCamera;
        blocker.gameObject.AddComponent<GraphicRaycaster>();
        var blockerImage = blocker.gameObject.AddComponent<Image>();
        blockerImage.color = Color.clear;
        var blockerButton = blocker.gameObject.AddComponent<Button>();
        blockerButton.targetGraphic = blockerImage;
        blockerButton.onClick.AddListener(CloseArmySelectionList);
        armySelectionBlocker = blocker.gameObject;
        armySelectionBlocker.SetActive(false);

        armySelectionPopup = ArmyChoiceRect("YukariAcilanBirlikListesi", root);
        armySelectionPopup.anchorMin = armySelectionPopup.anchorMax = new Vector2(0f, 1f);
        armySelectionPopup.pivot = Vector2.zero;
        armySelectionPopup.anchoredPosition = new Vector2(0f, 6f);
        armySelectionPopup.gameObject.AddComponent<Image>().color = new Color32(16, 27, 42, 255);
        var popupOutline = armySelectionPopup.gameObject.AddComponent<Outline>();
        popupOutline.effectColor = new Color32(173, 141, 81, 255);
        popupOutline.effectDistance = new Vector2(1f, -1f);
        var scroll = armySelectionPopup.gameObject.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        var viewport = ArmyChoiceRect("GorunenAlan", armySelectionPopup);
        StretchArmyChoice(viewport, new Vector2(3f, 3f), new Vector2(-3f, -3f));
        viewport.gameObject.AddComponent<RectMask2D>();
        armySelectionContent = ArmyChoiceRect("BirlikSatirlari", viewport);
        armySelectionContent.anchorMin = new Vector2(0f, 1f);
        armySelectionContent.anchorMax = Vector2.one;
        armySelectionContent.pivot = new Vector2(.5f, 1f);
        scroll.viewport = viewport;
        scroll.content = armySelectionContent;
        armySelectionPopup.gameObject.SetActive(false);
    }

    ArmyChoiceRow CreateArmyChoiceRow()
    {
        if (armyChoiceRowTemplate != null && armySelectionContent != null)
        {
            var copy = Instantiate(armyChoiceRowTemplate, armySelectionContent, false);
            copy.name = "Birlik";
            var view = new ArmyChoiceRow {
                button = copy.GetComponent<Button>(),
                type = FindDescendant(copy, "AskerGemiIkonu")?.GetComponent<SVGImage>(),
                star = FindDescendant(copy, "TecrubeYildizi")?.GetComponent<Image>(),
                name = FindDescendant(copy, "AdSeviyeRutbe")?.GetComponent<TMP_Text>(),
                amount = FindDescendant(copy, "AskerGemiSayisi")?.GetComponent<TMP_Text>()
            };
            if (view.button != null) view.button.onClick.AddListener(() => SelectArmyChoice(view.choice));
            return view;
        }
        var rect = ArmyChoiceRect("Birlik", armySelectionContent);
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(.5f, 1f);
        rect.sizeDelta = new Vector2(-8f, 54f);
        var row = new ArmyChoiceRow { button = ArmyChoiceButton(rect, new Color32(22, 34, 53, 255)) };
        row.type = ArmyChoiceIcon<SVGImage>("AskerGemiIkonu", rect, 22f, 32f);
        row.star = ArmyChoiceIcon<Image>("TecrubeYildizi", rect, 58f, 26f);
        row.name = ArmyChoiceText("AdSeviyeRutbe", rect, 18f);
        StretchArmyChoice(row.name.rectTransform, new Vector2(82f, 3f), new Vector2(-94f, -3f));
        row.amount = ArmyChoiceText("AskerGemiSayisi", rect, 17f);
        var amountRect = row.amount.rectTransform;
        amountRect.anchorMin = new Vector2(1f, 0f);
        amountRect.anchorMax = Vector2.one;
        amountRect.offsetMin = new Vector2(-90f, 3f);
        amountRect.offsetMax = new Vector2(-8f, -3f);
        row.amount.alignment = TextAlignmentOptions.MidlineRight;
        row.button.onClick.AddListener(() => SelectArmyChoice(row.choice));
        return row;
    }

    static RectTransform ArmyChoiceRect(string name, Transform parent)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        if (parent != null) rect.gameObject.layer = parent.gameObject.layer;
        return rect;
    }

    static void StretchArmyChoice(RectTransform rect, Vector2 min, Vector2 max)
    {
        if (rect == null) return;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = min;
        rect.offsetMax = max;
    }

    static void LayoutArmyChoiceCaption(TMP_Text caption, Graphic type, Image star, TMP_Text amount = null)
    {
        if (caption == null || type == null) return;
        // Collapse the unused experience slot, keeping a six-pixel icon/text gap.
        RectTransform lastIcon = star != null && star.gameObject.activeSelf ? star.rectTransform : type.rectTransform;
        float right = lastIcon.anchoredPosition.x + lastIcon.rect.xMax;
        var rect = caption.rectTransform;
        rect.offsetMin = new Vector2(right + 6f, rect.offsetMin.y);
        var parent = rect.parent as RectTransform;
        if (amount == null || parent == null || caption.font == null || amount.font == null
            || caption.fontSharedMaterial == null || amount.fontSharedMaterial == null) return;
        float width = Mathf.Min(caption.GetPreferredValues().x,
            Mathf.Max(1f, parent.rect.width - rect.offsetMin.x - amount.GetPreferredValues().x - 20f));
        rect.offsetMax = new Vector2(rect.offsetMin.x + width - parent.rect.width, rect.offsetMax.y);
        var amountRect = amount.rectTransform;
        amountRect.anchorMin = new Vector2(0f, amountRect.anchorMin.y);
        amountRect.offsetMin = new Vector2(rect.offsetMin.x + width + 12f, amountRect.offsetMin.y);
        amountRect.offsetMax = new Vector2(-8f, amountRect.offsetMax.y);
        amount.alignment = TextAlignmentOptions.MidlineLeft;
    }

    static Button ArmyChoiceButton(RectTransform rect, Color color)
    {
        var image = rect.gameObject.AddComponent<Image>();
        image.color = color;
        var outline = rect.gameObject.AddComponent<Outline>();
        outline.effectColor = new Color32(173, 141, 81, 255);
        outline.effectDistance = new Vector2(1f, -1f);
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        return button;
    }

    TMP_Text ArmyChoiceText(string name, Transform parent, float size)
    {
        var text = ArmyChoiceRect(name, parent).gameObject.AddComponent<TextMeshProUGUI>();
        var source = altPaneller?.birinciSeviyeAsker?.birlikAdiYazisi;
        if (source != null && source.font != null) text.font = source.font;
        text.fontSize = size;
        text.enableAutoSizing = true;
        text.fontSizeMin = 12f;
        text.fontSizeMax = size;
        text.color = new Color32(232, 224, 196, 255);
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.raycastTarget = false;
        return text;
    }

    static T ArmyChoiceIcon<T>(string name, Transform parent, float x, float size) where T : Graphic
    {
        var rect = ArmyChoiceRect(name, parent);
        rect.anchorMin = rect.anchorMax = new Vector2(0f, .5f);
        rect.anchoredPosition = new Vector2(x, 0f);
        rect.sizeDelta = Vector2.one * size;
        var icon = rect.gameObject.AddComponent<T>();
        icon.raycastTarget = false;
        if (icon is Image image) image.preserveAspect = true;
        if (icon is SVGImage vector) vector.preserveAspect = true;
        return icon;
    }
}
