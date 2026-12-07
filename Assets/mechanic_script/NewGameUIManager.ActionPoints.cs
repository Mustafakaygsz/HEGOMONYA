using System;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.Serialization;
using Unity.VectorGraphics;
using Hegemonya.Diplomacy;

public partial class NewGameUIManager
{
    [Serializable]
    public sealed class ActionPointBankTexts
    {
        [InspectorName("Kasadaki HP (TMP)")] public TMP_Text hp;
        [InspectorName("Kasadaki DP (TMP)")] public TMP_Text dp;
        [InspectorName("HP Tur Artışı (TMP)")] public TMP_Text hpPerTurn;
        [InspectorName("DP Tur Artışı (TMP)")] public TMP_Text dpPerTurn;
    }

    [Serializable]
    public sealed class ArmyPointCostTexts
    {
        [InspectorName("Seçili Asker / Gemi Basma HP Maliyeti")] public TMP_Text recruitment;
        [FormerlySerializedAs("selectedMovement"), InspectorName("Hareket Maliyeti (TMP)")]
        [Tooltip("Hedef yokken 1,0 HP; hedef seçildiğinde dost intikali, taarruz veya gerçek rota maliyeti.")]
        public TMP_Text movement;
    }

    [Serializable]
    public sealed class BuildingPointCostText
    {
        [FormerlySerializedAs("construction"), InspectorName("Maliyet (TMP)")]
        [Tooltip("Seçili vilayette bina yoksa inşa, tamamlanmışsa yükseltme HP maliyetini gösterir.")]
        public TMP_Text cost;
    }

    [Serializable]
    public sealed class BuildingPointCostTexts
    {
        [InspectorName("Kale")] public BuildingPointCostText castle = new BuildingPointCostText();
        [InspectorName("Ordugah")] public BuildingPointCostText armyCamp = new BuildingPointCostText();
        [InspectorName("Karargah")] public BuildingPointCostText headquarters = new BuildingPointCostText();
        [InspectorName("Gözetleme Kulesi")] public BuildingPointCostText watchtower = new BuildingPointCostText();
        [InspectorName("Liman")] public BuildingPointCostText port = new BuildingPointCostText();
        [InspectorName("Deniz Feneri")] public BuildingPointCostText lighthouse = new BuildingPointCostText();
        [InspectorName("Çiftlik")] public BuildingPointCostText farm = new BuildingPointCostText();
    }

    [Serializable]
    public sealed class DiplomacyPointCostTexts
    {
        [InspectorName("Ticaret Anlaşması (1,0 DP)")] public TMP_Text trade;
        [InspectorName("İlişki Geliştirme (1,0 DP)")] public TMP_Text improveRelations;
        [InspectorName("İlişki Kötüleştirme / Hakaret (1,0 DP)")] public TMP_Text deteriorateRelations;
        [InspectorName("Beyaz Barış / Status Quo (1,0 DP)")] public TMP_Text whitePeace;
        [InspectorName("Askeri Geçiş İzni (2,0 DP)")] public TMP_Text militaryAccess;
        [InspectorName("Saldırmazlık Paktı (3,0 DP)")] public TMP_Text nonAggression;
        [InspectorName("Ültimatom (3,0 DP)")] public TMP_Text ultimatum;
        [InspectorName("Barış Masası / Şart Talebi (3,0 DP)")] public TMP_Text peaceTerms;
        [InspectorName("Savunma Paktı / İttifak (5,0 DP)")] public TMP_Text alliance;
        [InspectorName("Savaş İlanı (5,0 DP)")] public TMP_Text declareWar;
    }

    [Serializable]
    public sealed class ActionPointCostTexts
    {
        [InspectorName("Ordu")] public ArmyPointCostTexts army = new ArmyPointCostTexts();
        [InspectorName("Binalar")] public BuildingPointCostTexts buildings = new BuildingPointCostTexts();
        [InspectorName("Diplomasi")] public DiplomacyPointCostTexts diplomacy = new DiplomacyPointCostTexts();
    }

    [Header("Hareket ve Diplomasi Puanları")]
    [SerializeField, InspectorName("Puan Kasası")]
    [Tooltip("Eldeki HP ve DP ile tur artışı için ayrı TMP alanları. Maksimum ve HP/DP eki gösterilmez.")]
    private ActionPointBankTexts actionPointBank = new ActionPointBankTexts();
    [SerializeField, InspectorName("Maliyet Puanları")]
    [Tooltip("Ordu, bina ve diplomasi maliyetlerinin TMP referansları. Boş alanlar isteğe bağlıdır.")]
    private ActionPointCostTexts actionPointCosts = new ActionPointCostTexts();

    static readonly CultureInfo PointCulture = CultureInfo.GetCultureInfo("tr-TR");
    Sprite militaryAccessPointIcon, nonAggressionPointIcon, agreementHourglassIcon;
    // HareketPuanı.svg ana dolgu rengi: #6D9FB8.
    static readonly Color32 HPTextColor = new Color32(109, 159, 184, 255);
    static string PointNumber(float value) => ActionPointRules.OneDecimal(value).ToString("F1", PointCulture);
    static void SetHPText(TMP_Text text, string value)
    {
        if (text == null) return;
        SetText(text, value);
        text.color = HPTextColor;
    }

    void OnActionPointsChanged(string tag)
    {
        if (tag != PlayerTag) return;
        if (TurnManager.Instance != null && TurnManager.Instance.IsPresentationRefreshSuppressed)
        { refreshPending = true; return; }
        RefreshActionPointBankTexts();
        RefreshArmyControls();
    }

    void RefreshActionPointTexts()
    {
        RefreshActionPointBankTexts();
        RefreshArmyPointCosts();
        RefreshBuildingPointCosts();
        var diplomacy = actionPointCosts?.diplomacy;
        if (diplomacy != null)
        {
            SetDiplomacyPointCost(diplomacy.trade, DiplomacyPointAction.Trade);
            SetDiplomacyPointCost(diplomacy.improveRelations, DiplomacyPointAction.ImproveRelations);
            SetDiplomacyPointCost(diplomacy.deteriorateRelations, DiplomacyPointAction.DeteriorateRelations);
            SetDiplomacyPointCost(diplomacy.whitePeace, DiplomacyPointAction.WhitePeace);
            SetDiplomacyAgreementCost(diplomacy.militaryAccess, DiplomacyPointAction.MilitaryAccess,
                DiplomaticAgreementType.MilitaryAccess, ref militaryAccessPointIcon);
            SetDiplomacyAgreementCost(diplomacy.nonAggression, DiplomacyPointAction.NonAggression,
                DiplomaticAgreementType.NonAggression, ref nonAggressionPointIcon);
            SetDiplomacyPointCost(diplomacy.ultimatum, DiplomacyPointAction.Ultimatum);
            SetDiplomacyPointCost(diplomacy.peaceTerms, DiplomacyPointAction.PeaceTerms);
            SetDiplomacyPointCost(diplomacy.alliance, DiplomacyPointAction.Alliance);
            SetDiplomacyPointCost(diplomacy.declareWar, DiplomacyPointAction.DeclareWar);
        }
    }

    void RefreshArmyPointCosts()
    {
        SetHPText(actionPointCosts?.army?.recruitment,
            PointNumber(MilitaryTierRules.RecruitmentHP(selectedRecruitTier, selectedRecruitIsShip)));
        RefreshSelectedMovementPointCost();
    }

    void RefreshBuildingPointCosts()
    {
        var buildings = actionPointCosts?.buildings;
        if (buildings != null)
        {
            SetBuildingPointCost(buildings.castle, BuildingKind.Castle);
            SetBuildingPointCost(buildings.armyCamp, BuildingKind.ArmyCamp);
            SetBuildingPointCost(buildings.headquarters, BuildingKind.Headquarters);
            SetBuildingPointCost(buildings.watchtower, BuildingKind.Watchtower);
            SetBuildingPointCost(buildings.port, BuildingKind.Port);
            SetBuildingPointCost(buildings.lighthouse, BuildingKind.Lighthouse);
            SetBuildingPointCost(buildings.farm, BuildingKind.Farm);
        }
    }

    void RefreshActionPointBankTexts()
    {
        if (actionPointBank == null || (actionPointBank.hp == null && actionPointBank.dp == null
            && actionPointBank.hpPerTurn == null && actionPointBank.dpPerTurn == null)) return;
        var points = CountryActionPoints.Current;
        bool hasBalance = points != null && HasPlayerCountry;
        var view = hasBalance ? points.GetView(PlayerTag, true) : default;
        SetHPText(actionPointBank.hp, hasBalance ? PointNumber(view.HP) : "—");
        SetText(actionPointBank.dp, hasBalance ? PointNumber(view.DP) : "—");
        SetHPText(actionPointBank.hpPerTurn, hasBalance ? PointNumber(view.HPPerTurn) : "—");
        SetText(actionPointBank.dpPerTurn, hasBalance ? PointNumber(view.DPPerTurn) : "—");
    }

    void SetBuildingPointCost(BuildingPointCostText texts, BuildingKind kind)
    {
        if (texts?.cost == null) return;
        var source = buildingSource != null ? buildingSource : Build.Instance;
        int level = source != null && !string.IsNullOrEmpty(selectedProvinceId)
            ? source.GetLevel(selectedProvinceId, kind) : 0;
        SetHPText(texts.cost, level >= Build.GetMaxLevel(kind) ? "Maks."
            : PointNumber(ActionPointRules.BuildingHP(kind, level > 0)));
    }

    void SetDiplomacyPointCost(TMP_Text text, DiplomacyPointAction action)
    {
        float cost = action == DiplomacyPointAction.ImproveRelations && DiplomacyManager.Instance != null
            ? DiplomacyManager.Instance.RelationshipActionCost(PlayerTag, selectedCountryTag, true)
            : ActionPointRules.DiplomacyDP(action);
        SetText(text, PointNumber(cost));
    }

    void SetDiplomacyAgreementCost(TMP_Text text, DiplomacyPointAction action,
        DiplomaticAgreementType type, ref Sprite pointIcon)
    {
        if (text == null) return;
        var diplomacy = DiplomacyManager.Instance;
        int turns = HasForeignTarget && diplomacy != null
            ? diplomacy.GetAgreementTurnsRemaining(PlayerTag, selectedCountryTag, type) : 0;
        // Signed agreements use the existing cost strip without changing its layout.
        if (turns > 0) SetText(text, turns + " tur");
        else SetDiplomacyPointCost(text, action);

        var icon = text.transform.parent != null
            ? text.transform.parent.GetComponentInChildren<SVGImage>(true) : null;
        if (icon == null) return;
        if (pointIcon == null) pointIcon = icon.sprite;
        if (agreementHourglassIcon == null)
        {
            var turnIcon = FindDescendant(transform, "TurSayisi")?.GetComponentInChildren<SVGImage>(true);
            if (turnIcon != null) agreementHourglassIcon = turnIcon.sprite;
        }
        icon.sprite = turns > 0 ? agreementHourglassIcon : pointIcon;
        icon.enabled = icon.sprite != null;
    }

    void RefreshSelectedMovementPointCost()
    {
        TMP_Text text = actionPointCosts?.army?.movement;
        if (text == null) return;
        var army = ArmyManager.Instance;
        if (string.IsNullOrEmpty(moveFromId) || string.IsNullOrEmpty(moveToId))
        { SetHPText(text, PointNumber(ActionPointRules.FriendlyMovementHP)); return; }
        if (army == null)
        { SetHPText(text, "—"); return; }
        if (multiMoveSources.Count > 0)
        {
            float total = 0f;
            foreach (string source in multiMoveSources)
                if (TryGetSelectedArmyMove(source, moveToId, out _, out float armyCost)) total += armyCost;
            SetHPText(text, PointNumber(total));
            return;
        }
        float cost;
        if (!moveUsesRoute)
        {
            SetHPText(text, army.TryGetMovementHPCost(PlayerTag, moveFromId, moveToId, out cost)
                ? PointNumber(cost) : "—");
            return;
        }
        if (!army.TryBuildTransitPathForCountry(PlayerTag, moveFromId, moveToId, out var path)
            || path == null || path.Count < 2) { SetHPText(text, "—"); return; }
        cost = army.GetRouteMovementHPCost(PlayerTag, moveFromId, path);
        SetHPText(text, float.IsInfinity(cost) ? "—" : PointNumber(cost));
    }
}
