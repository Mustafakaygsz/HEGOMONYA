using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using Unity.VectorGraphics;

public partial class NewGameUIManager
{
    [Serializable]
    public class BirlikSecimReferanslari
    {
        public Button secimButonu;
        public TMP_Text birlikAdiYazisi;
        [Tooltip("Butonun arka plan SVG'si, yazısı ve ikon SVG'sini içeren kapsayıcı obje. İçindeki görseller birlikte karartılır; şart bildirim paneli hariçtir.")]
        public GameObject butonKapsayiciObjesi;
        [HideInInspector] public Graphic butonKapsayicisi; // Previous single-Graphic assignment, migrated below.
        public GameObject sartBildirimPaneli;
        public TMP_Text argePuaniYazisi;
    }

    [Serializable]
    public class AskerSeviyeReferanslari : BirlikSecimReferanslari
    {
        public Graphic ordugahDurumIkonu;
        public Graphic kuleDurumIkonu;
        public Graphic kaleDurumIkonu;
    }

    [Serializable]
    public class GemiSeviyeReferanslari : BirlikSecimReferanslari
    {
        public Graphic ordugahDurumIkonu;
        public Graphic denizFeneriDurumIkonu;
        public Graphic limanDurumIkonu;
    }

    // Old serialized paths are retained only for migration into Alt Paneller.
    [Serializable]
    public class MilitaryBuildingIndicator
    {
        public Graphic statusIcon;
    }

    [Serializable]
    public class MilitaryProductionRow
    {
        public bool isShip;
        public int tier = 1;
        public Button selectButton;
        [NonSerialized] public GameObject buttonContainer, cachedContainer;
        [NonSerialized] public Button cachedButton;
        [NonSerialized] public Graphic[] containerGraphics;
        [NonSerialized] public Color[] containerColors;
        public GameObject requirementsTooltip;
        public TMP_Text researchPointsText;
        public MilitaryBuildingIndicator headquartersRequirement = new MilitaryBuildingIndicator();
        public MilitaryBuildingIndicator towerRequirement = new MilitaryBuildingIndicator();
        public MilitaryBuildingIndicator defenseOrPortRequirement = new MilitaryBuildingIndicator();
        [NonSerialized] public UnityAction selectListener;
        [NonSerialized] public bool researchColorCached, buttonColorsCached;
        [NonSerialized] public Color researchColor;
        [NonSerialized] public ColorBlock buttonColors;
    }

    [SerializeField, HideInInspector] private List<MilitaryProductionRow> militaryProductionRows;
    readonly List<MilitaryProductionRow> militaryRows = new List<MilitaryProductionRow> {
        new MilitaryProductionRow { tier = 1 }, new MilitaryProductionRow { tier = 2 }, new MilitaryProductionRow { tier = 3 },
        new MilitaryProductionRow { isShip = true, tier = 1 }, new MilitaryProductionRow { isShip = true, tier = 2 },
        new MilitaryProductionRow { isShip = true, tier = 3 }
    };
    [SerializeField, HideInInspector] private Sprite militaryRequirementActiveSprite;
    [SerializeField, HideInInspector] private Sprite militaryRequirementInactiveSprite;
    int selectedRecruitTier = 1;
    bool selectedRecruitIsShip;
    bool militaryProductionSelectionActive;
    bool militaryProductionVisible;

    BirlikSecimReferanslari MilitaryReferences(int tier, bool ship)
    {
        if (altPaneller == null) return null;
        if (ship)
        {
            switch (tier)
            {
                case 1: return altPaneller.birinciSeviyeGemi ?? (altPaneller.birinciSeviyeGemi = new GemiSeviyeReferanslari());
                case 2: return altPaneller.ikinciSeviyeGemi ?? (altPaneller.ikinciSeviyeGemi = new GemiSeviyeReferanslari());
                case 3: return altPaneller.ucuncuSeviyeGemi ?? (altPaneller.ucuncuSeviyeGemi = new GemiSeviyeReferanslari());
            }
        }
        else
        {
            switch (tier)
            {
                case 1: return altPaneller.birinciSeviyeAsker ?? (altPaneller.birinciSeviyeAsker = new AskerSeviyeReferanslari());
                case 2: return altPaneller.ikinciSeviyeAsker ?? (altPaneller.ikinciSeviyeAsker = new AskerSeviyeReferanslari());
                case 3: return altPaneller.ucuncuSeviyeAsker ?? (altPaneller.ucuncuSeviyeAsker = new AskerSeviyeReferanslari());
            }
        }
        return null;
    }

    void MigrateMilitaryReferences()
    {
        if (altPaneller == null) altPaneller = new ArmyPanels();
        if (altPaneller.aktifDurumGorseli == null) altPaneller.aktifDurumGorseli = militaryRequirementActiveSprite;
        if (altPaneller.pasifDurumGorseli == null) altPaneller.pasifDurumGorseli = militaryRequirementInactiveSprite;
        militaryRequirementActiveSprite = militaryRequirementInactiveSprite = null;
        foreach (var row in militaryRows)
        {
            var target = MilitaryReferences(row.tier, row.isShip);
            if (target == null) continue;
            if (target.butonKapsayiciObjesi == null && target.butonKapsayicisi != null)
                target.butonKapsayiciObjesi = target.butonKapsayicisi.gameObject;
            target.butonKapsayicisi = null;
        }
        if (militaryProductionRows == null) return;
        foreach (var old in militaryProductionRows)
        {
            if (old == null) continue;
            var target = MilitaryReferences(old.tier, old.isShip);
            if (target == null) continue;
            if (target.secimButonu == null) target.secimButonu = old.selectButton;
            if (target.butonKapsayiciObjesi == null && old.selectButton != null)
                target.butonKapsayiciObjesi = old.selectButton.gameObject;
            if (target.sartBildirimPaneli == null) target.sartBildirimPaneli = old.requirementsTooltip;
            if (target.argePuaniYazisi == null) target.argePuaniYazisi = old.researchPointsText;
            if (target is AskerSeviyeReferanslari asker)
            {
                if (asker.ordugahDurumIkonu == null) asker.ordugahDurumIkonu = old.headquartersRequirement?.statusIcon;
                if (asker.kuleDurumIkonu == null) asker.kuleDurumIkonu = old.towerRequirement?.statusIcon;
                if (asker.kaleDurumIkonu == null) asker.kaleDurumIkonu = old.defenseOrPortRequirement?.statusIcon;
            }
            else if (target is GemiSeviyeReferanslari gemi)
            {
                if (gemi.ordugahDurumIkonu == null) gemi.ordugahDurumIkonu = old.headquartersRequirement?.statusIcon;
                if (gemi.denizFeneriDurumIkonu == null) gemi.denizFeneriDurumIkonu = old.towerRequirement?.statusIcon;
                if (gemi.limanDurumIkonu == null) gemi.limanDurumIkonu = old.defenseOrPortRequirement?.statusIcon;
            }
        }
        militaryProductionRows = null;
    }

    void PrepareMilitaryReferences()
    {
        MigrateMilitaryReferences();
        foreach (var row in militaryRows)
        {
            var source = MilitaryReferences(row.tier, row.isShip);
            if (source == null) continue;
            row.selectButton = source.secimButonu;
            row.buttonContainer = source.butonKapsayiciObjesi;
            row.requirementsTooltip = source.sartBildirimPaneli;
            row.researchPointsText = source.argePuaniYazisi;
            if (source is AskerSeviyeReferanslari asker)
            {
                row.headquartersRequirement.statusIcon = asker.ordugahDurumIkonu;
                row.towerRequirement.statusIcon = asker.kuleDurumIkonu;
                row.defenseOrPortRequirement.statusIcon = asker.kaleDurumIkonu;
            }
            else if (source is GemiSeviyeReferanslari gemi)
            {
                row.headquartersRequirement.statusIcon = gemi.ordugahDurumIkonu;
                row.towerRequirement.statusIcon = gemi.denizFeneriDurumIkonu;
                row.defenseOrPortRequirement.statusIcon = gemi.limanDurumIkonu;
            }
        }
    }

    void BindMilitaryProduction(bool bind)
    {
        PrepareMilitaryReferences();
        HideMilitaryRequirementTooltips();
        foreach (MilitaryProductionRow row in militaryRows)
        {
            if (row == null) continue;
            if (row.selectListener != null) Bind(row.selectButton, row.selectListener, false);
            if (bind)
            {
                row.selectListener = () => SelectMilitaryProduction(row.tier, row.isShip);
            }
            else RestoreMilitaryRequirementColors(row);
            if (row.selectListener != null) Bind(row.selectButton, row.selectListener, bind);
        }
    }

    public void SelectSoldierTier(int tier) => SelectMilitaryProduction(tier, false);
    public void SelectShipTier(int tier) => SelectMilitaryProduction(tier, true);

    void RefreshRecruitTitle()
    {
        if (altPaneller?.recruitTitleText == null) return;
        var unit = MilitaryReferences(selectedRecruitTier, selectedRecruitIsShip);
        string name = unit?.birlikAdiYazisi != null ? unit.birlikAdiYazisi.text.Trim() : "";
        if (string.IsNullOrEmpty(name)) name = selectedRecruitIsShip ? "GEMİ" : "ASKER";
        SetText(altPaneller.recruitTitleText, $"{name} (SEVİYE {selectedRecruitTier})");
    }

    void SelectMilitaryProduction(int tier, bool ship)
    {
        if (!MilitaryTierRules.ValidTier(tier) || !IsPlayerOwnedLandProvince() || !CanOpenProvincePanels()
            || TurnManager.Instance?.IsTransitioning == true || ArmyManager.Instance == null
            || !ArmyManager.Instance.CanProduceMilitaryUnit(selectedProvinceId, PlayerTag, tier, ship, out _)
            || MilitaryProductionMax(tier, ship) <= 0
            || CountryActionPoints.Current?.CanSpendHP(PlayerTag, MilitaryTierRules.RecruitmentHP(tier, ship)) != true) return;
        selectedRecruitTier = tier;
        selectedRecruitIsShip = ship;
        militaryProductionSelectionActive = true;
        CancelMove();
        SetArmySliderPanels(true, false);
        RefreshArmyControls();
    }

    int MilitaryProductionMax(int tier, bool ship)
    {
        if (!IsPlayerOwnedLandProvince() || ArmyManager.Instance == null) return 0;
        return ship ? ArmyManager.Instance.GetRecruitableShips(selectedProvinceId, PlayerTag, tier)
            : ArmyManager.Instance.GetRecruitableTroops(selectedProvinceId, PlayerTag, tier);
    }

    void RefreshMilitaryProduction()
    {
        PrepareMilitaryReferences();
        foreach (MilitaryProductionRow row in militaryRows)
        {
            if (row == null) continue;
            int max = MilitaryProductionMax(row.tier, row.isShip);
            bool canSpend = HasPlayerCountry && CountryActionPoints.Current?.CanSpendHP(PlayerTag,
                MilitaryTierRules.RecruitmentHP(row.tier, row.isShip)) == true && TurnManager.Instance?.IsTransitioning != true;
            string researchReason = "Ülkenin AR-GE kaydı hazır değil.";
            bool researched = EconomyManager.Instance != null && EconomyManager.Instance.CheckUnitResearch(PlayerTag, row.tier, row.isShip, out researchReason);
            RefreshMilitaryRequirements(row, researched);
            string reason = "Üretim sistemi hazır değil.";
            bool eligible = ArmyManager.Instance != null && ArmyManager.Instance.CanProduceMilitaryUnit(selectedProvinceId,
                PlayerTag, row.tier, row.isShip, out reason);
            SetMilitaryButtonAvailability(row, eligible && canSpend && max > 0 && CanOpenProvincePanels());
        }
    }

    void RefreshMilitaryRequirements(MilitaryProductionRow row, bool researched)
    {
        if (row.researchPointsText != null)
        {
            if (!row.researchColorCached)
            { row.researchColor = row.researchPointsText.color; row.researchColorCached = true; }
            row.researchPointsText.text = MilitaryTierRules.ValidTier(row.tier)
                ? ResearchRules.FormatScore(ResearchRules.UnitThreshold(row.tier, row.isShip)) : "—";
            row.researchPointsText.color = researched ? row.researchColor : Color.red;
        }
        RefreshMilitaryBuildingIndicator(row, row.headquartersRequirement, BuildingKind.Headquarters);
        RefreshMilitaryBuildingIndicator(row, row.towerRequirement,
            row.isShip ? BuildingKind.Lighthouse : BuildingKind.Watchtower);
        RefreshMilitaryBuildingIndicator(row, row.defenseOrPortRequirement,
            row.isShip ? BuildingKind.Port : BuildingKind.Castle);
    }

    void RefreshMilitaryBuildingIndicator(MilitaryProductionRow row, MilitaryBuildingIndicator indicator, BuildingKind kind)
    {
        if (indicator == null) return;
        int required = MilitaryTierRules.RequiredLevel(row.tier, row.isShip, kind);
        bool ready = MilitaryTierRules.ValidTier(row.tier) && (required == 0
            || (Build.Instance != null && HasSelectedLandProvince() && Build.Instance.GetLevel(selectedProvinceId, kind) >= required));
        Sprite sprite = ready ? altPaneller?.aktifDurumGorseli : altPaneller?.pasifDurumGorseli;
        // Graphic accepts both kinds of UI icon without changing the user's hierarchy.
        if (indicator.statusIcon is Image image && sprite != null) image.sprite = sprite;
        else if (indicator.statusIcon is SVGImage vectorImage && sprite != null) vectorImage.sprite = sprite;
    }

    static void SetMilitaryButtonAvailability(MilitaryProductionRow row, bool available)
    {
        Button button = row.selectButton;
        GameObject container = row.buttonContainer != null ? row.buttonContainer : button != null ? button.gameObject : null;
        if (!row.buttonColorsCached || row.cachedContainer != container || row.cachedButton != button)
        {
            RestoreMilitaryButtonColors(row);
            row.cachedContainer = container;
            row.cachedButton = button;
            row.buttonColors = button != null ? button.colors : default;
            row.containerGraphics = container != null ? container.GetComponentsInChildren<Graphic>(true) : Array.Empty<Graphic>();
            row.containerColors = new Color[row.containerGraphics.Length];
            for (int i = 0; i < row.containerGraphics.Length; i++)
            {
                Graphic graphic = row.containerGraphics[i];
                // A nested requirements bubble keeps its own readability and AR-GE warning color.
                if (graphic == row.researchPointsText || (row.requirementsTooltip != null
                    && graphic.transform.IsChildOf(row.requirementsTooltip.transform)))
                    row.containerGraphics[i] = null;
                else row.containerColors[i] = graphic.color;
            }
            row.buttonColorsCached = true;
        }
        float scale = available ? 1f : .7f;
        for (int i = 0; i < row.containerGraphics.Length; i++)
        {
            Graphic graphic = row.containerGraphics[i];
            if (graphic == null) continue;
            Color tint = row.containerColors[i];
            graphic.color = new Color(tint.r * scale, tint.g * scale, tint.b * scale, tint.a);
        }
        if (button != null)
        {
            var colors = row.buttonColors;
            // Child graphics supply the dimming; avoid applying another disabled tint.
            colors.disabledColor = colors.normalColor;
            button.colors = colors;
            button.interactable = available;
        }
    }

    static void RestoreMilitaryButtonColors(MilitaryProductionRow row)
    {
        if (!row.buttonColorsCached) return;
        if (row.cachedButton != null) row.cachedButton.colors = row.buttonColors;
        if (row.containerGraphics != null)
            for (int i = 0; i < row.containerGraphics.Length; i++)
                if (row.containerGraphics[i] != null) row.containerGraphics[i].color = row.containerColors[i];
        row.buttonColorsCached = false;
    }

    static void RestoreMilitaryRequirementColors(MilitaryProductionRow row)
    {
        if (row.researchColorCached && row.researchPointsText != null) row.researchPointsText.color = row.researchColor;
        RestoreMilitaryButtonColors(row);
        row.researchColorCached = false;
    }

    MilitaryProductionRow activeMilitaryTooltip;
    bool militaryTooltipPinned;
    Vector2 militaryLastTouchMousePosition;
    string militaryTooltipProvinceId;
    EventSystem militaryTooltipEventSystem;
    PointerEventData militaryTooltipPointer;
    readonly List<RaycastResult> militaryTooltipHits = new List<RaycastResult>();

    void HideMilitaryRequirementTooltips()
    {
        if (militaryRows != null)
            foreach (MilitaryProductionRow row in militaryRows)
                if (row != null) SetVisible(row.requirementsTooltip, false);
        activeMilitaryTooltip = null;
        militaryTooltipPinned = false;
    }

    void UpdateMilitaryRequirementTooltip()
    {
        if (activeMilitaryTooltip != null && (activeMilitaryTooltip.selectButton == null
            || !activeMilitaryTooltip.selectButton.gameObject.activeInHierarchy
            || militaryTooltipProvinceId != selectedProvinceId)) HideMilitaryRequirementTooltips();
        if (militaryRows == null || !CanOpenProvincePanels() || peaceTerms != null)
        { HideMilitaryRequirementTooltips(); return; }
        bool visibleButton = false;
        foreach (MilitaryProductionRow row in militaryRows)
            if (row != null && row.selectButton != null && row.requirementsTooltip != null
                && row.selectButton.gameObject.activeInHierarchy) { visibleButton = true; break; }
        if (!visibleButton) { HideMilitaryRequirementTooltips(); return; }
        if (Input.touchCount > 0)
        {
            militaryLastTouchMousePosition = Input.mousePosition;
            if (Input.touchCount > 1) { HideMilitaryRequirementTooltips(); return; }
            Touch touch = Input.GetTouch(0);
            if (touch.phase == TouchPhase.Began) ApplyMilitaryRequirementPointer(touch.position, true);
            // Release deliberately leaves the tapped bubble open.
            return;
        }
        if (Application.isMobilePlatform) return;
        Vector2 mouse = Input.mousePosition;
        // Ignore the synthesized mouse hover following a touchscreen tap.
        if (militaryTooltipPinned && !Input.GetMouseButtonDown(0)
            && (mouse - militaryLastTouchMousePosition).sqrMagnitude < 1f) return;
        ApplyMilitaryRequirementPointer(mouse, false);
    }

    void ApplyMilitaryRequirementPointer(Vector2 screenPoint, bool touch)
    {
        MilitaryProductionRow target = MilitaryRequirementRowAt(screenPoint, touch, out bool insideTooltip);
        if (touch && insideTooltip) return;
        if (touch && militaryTooltipPinned && target == activeMilitaryTooltip) target = null;
        if (militaryRows != null)
            foreach (MilitaryProductionRow row in militaryRows)
                if (row != null) SetVisible(row.requirementsTooltip, row == target);
        activeMilitaryTooltip = target;
        militaryTooltipPinned = touch && target != null;
        militaryTooltipProvinceId = selectedProvinceId;
    }

    MilitaryProductionRow MilitaryRequirementRowAt(Vector2 screenPoint, bool touch, out bool insideTooltip)
    {
        insideTooltip = false;
        EventSystem events = EventSystem.current;
        if (events == null || militaryRows == null) return null;
        if (militaryTooltipPointer == null || militaryTooltipEventSystem != events)
        {
            militaryTooltipEventSystem = events;
            militaryTooltipPointer = new PointerEventData(events);
        }
        militaryTooltipPointer.Reset();
        militaryTooltipPointer.position = screenPoint;
        militaryTooltipHits.Clear();
        events.RaycastAll(militaryTooltipPointer, militaryTooltipHits);
        foreach (RaycastResult hit in militaryTooltipHits)
        {
            if (hit.gameObject == null || !(hit.module is GraphicRaycaster)) continue;
            Transform hitTransform = hit.gameObject.transform;
            bool tooltipHit = false;
            foreach (MilitaryProductionRow row in militaryRows)
                if (row != null && row.requirementsTooltip != null
                    && hitTransform.IsChildOf(row.requirementsTooltip.transform))
                { tooltipHit = true; break; }
            if (tooltipHit)
            {
                if (touch) { insideTooltip = true; return null; }
                continue; // A bubble must not block hover of the button underneath it.
            }
            foreach (MilitaryProductionRow row in militaryRows)
                if (row != null && row.selectButton != null && row.requirementsTooltip != null
                    && row.selectButton.gameObject.activeInHierarchy
                    && hitTransform.IsChildOf(row.selectButton.transform)) return row;
            return null; // An unrelated UI panel in front of the buttons blocks hover.
        }
        return null;
    }

    void SetMilitaryProductionPanels(bool visible) => militaryProductionVisible = visible;
}
