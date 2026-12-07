using System;
using UnityEngine;

public readonly struct BuildingActionEffects
{
    public readonly double FarmIncomeDelta, PortIncomeDelta, MaintenanceDelta, RequiredResearch;
    public readonly float DefenseBefore, DefenseAfter, ArmyUpkeepBefore, ArmyUpkeepAfter;
    public readonly int BaselineBirthsBefore, BaselineBirthsAfter, VisionBefore, VisionAfter;
    public BuildingActionEffects(double farm, double port, double maintenance, double research,
        float defenseBefore, float defenseAfter, float upkeepBefore, float upkeepAfter,
        int birthsBefore, int birthsAfter, int visionBefore, int visionAfter)
    {
        FarmIncomeDelta = farm; PortIncomeDelta = port; MaintenanceDelta = maintenance; RequiredResearch = research;
        DefenseBefore = defenseBefore; DefenseAfter = defenseAfter; ArmyUpkeepBefore = upkeepBefore; ArmyUpkeepAfter = upkeepAfter;
        BaselineBirthsBefore = birthsBefore; BaselineBirthsAfter = birthsAfter; VisionBefore = visionBefore; VisionAfter = visionAfter;
    }
}

public partial class Build
{
    public static event Action<string, BuildingKind, GameplayActionOutcome> OnConstructionActionResolved;
    public GameplayActionValidation EvaluateAction(BuildingActionRequest request)
    {
        using var timing = TurnManager.Instance?.Performance.Measure("Build.EvaluateAction", request?.Actor);
        if (request == null || string.IsNullOrEmpty(request.ProvinceId) || !GameplayActionCommands.CountryExists(request.Actor))
            return GameplayActionCommands.Reject(ActionFailure.EntityMissing, "Ülke veya inşa vilayeti belirtilmedi.");
        var province = map?.GetProvince(request.ProvinceId);
        var definition = GetDefinition(request.Building);
        if (province == null || economy == null || definition == null)
            return GameplayActionCommands.Reject(ActionFailure.EntityMissing, "Vilayet veya bina tanımı bulunamadı.");
        if (!province.IsLand || province.OwnerTag != request.Actor || province.ControllerTag != request.Actor)
            return GameplayActionCommands.Reject(ActionFailure.InvalidAuthority, "İnşa için vilayetin sahibi ve denetleyicisi olmalısınız.");
        int level = GetLevel(province.id, request.Building);
        if (request.TargetLevel != level + 1 || request.TargetLevel > GetMaxLevel(request.Building))
            return GameplayActionCommands.Reject(ActionFailure.InvalidQuantity, "Yalnız bir sonraki geçerli bina seviyesi istenebilir.");
        if (GetRemainingTurns(province.id, request.Building) > 0 || placingOrder)
            return GameplayActionCommands.Reject(ActionFailure.PendingOrderConflict, "Bu bina için bir işlem sürüyor.");
        bool upgrade = level > 0;
        var quote = GetQuote(province.id, request.Building, request.Actor, upgrade);
        double maintenance = economy.GetIncomeBreakdown(request.Actor).StandardIncome
            * (CountryFinanceRules.MaintenanceValue(request.Building, request.TargetLevel)
                - CountryFinanceRules.MaintenanceValue(request.Building, level)) * EconomyRules.Settings.BuildingUpkeepValueRate;
        var cost = new GameplayActionCost(quote.amount, ActionPointRules.BuildingHP(request.Building, upgrade),
            maintenanceDelta: maintenance, turns: definition.buildTurns, maintenanceIsProjection: true);
        var resources = GameplayActionCommands.Resources(request.Actor, cost);
        if (!resources.Legal) return resources;
        string reason;
        bool legal = upgrade ? CanUpgrade(province.id, request.Building, request.Actor, out reason)
            : CanBuild(province.id, request.Building, request.Actor, out reason);
        return legal ? resources : GameplayActionCommands.Reject(ActionFailure.RequirementUnmet, reason, cost);
    }

    // Etki sahipleri doğrudan erişilebilir: gelir/bakım CountryFinanceRules,
    // nüfus BuildingEffectRules/PopulationRules, görüş RevealsProvince,
    // üretim MilitaryTierRules.RequiredLevel; ayrı bot formülü bulunmaz.
    public float GetDefenseEffect(string provinceId) => BuildingEffectRules.GetCastleDefenseMultiplier(GetLevel(provinceId, BuildingKind.Castle));
    public float GetArmyUpkeepEffect(string provinceId) => BuildingEffectRules.GetArmyCampUpkeepMultiplier(GetLevel(provinceId, BuildingKind.ArmyCamp));

    public int GetVisionRange(BuildingKind kind, int level) => level <= 0
        || (kind != BuildingKind.Watchtower && kind != BuildingKind.Lighthouse) ? 0 : 1 + Mathf.Clamp(level, 0, GetMaxLevel(kind));

    public bool TryGetActionEffects(BuildingActionRequest request, out BuildingActionEffects effects)
    {
        effects = default;
        if (request == null || string.IsNullOrEmpty(request.ProvinceId) || economy == null || !GameplayActionCommands.CountryExists(request.Actor)
            || map?.GetProvince(request.ProvinceId)?.OwnerTag != request.Actor || GetDefinition(request.Building) == null) return false;
        var province = map.GetProvince(request.ProvinceId);
        if (province == null || !province.IsLand || province.ControllerTag != request.Actor
            || ((request.Building == BuildingKind.Port || request.Building == BuildingKind.Lighthouse) && !HasSeaNeighbor(province))) return false;
        int before = GetLevel(request.ProvinceId, request.Building);
        if (request.TargetLevel != before + 1 || request.TargetLevel > GetMaxLevel(request.Building)) return false;
        if (!economy.TryGetBuildingProductionEffect(request, out var oldIncome, out var newIncome)) return false;
        int oldFarm = GetLevel(request.ProvinceId, BuildingKind.Farm);
        int oldCastle = GetLevel(request.ProvinceId, BuildingKind.Castle);
        int oldCamp = GetLevel(request.ProvinceId, BuildingKind.ArmyCamp);
        int population = economy.GetProvince(request.ProvinceId)?.Population ?? 0;
        effects = new BuildingActionEffects(newIncome.FarmIncome - oldIncome.FarmIncome,
            newIncome.PortIncome - oldIncome.PortIncome, newIncome.BuildingUpkeep - oldIncome.BuildingUpkeep,
            ResearchRules.BuildingThreshold(request.Building, request.TargetLevel),
            BuildingEffectRules.GetCastleDefenseMultiplier(oldCastle), BuildingEffectRules.GetCastleDefenseMultiplier(request.Building == BuildingKind.Castle ? request.TargetLevel : oldCastle),
            BuildingEffectRules.GetArmyCampUpkeepMultiplier(oldCamp), BuildingEffectRules.GetArmyCampUpkeepMultiplier(request.Building == BuildingKind.ArmyCamp ? request.TargetLevel : oldCamp),
            BuildingEffectRules.GetPopulationGrowth(population, oldFarm), BuildingEffectRules.GetPopulationGrowth(population, request.Building == BuildingKind.Farm ? request.TargetLevel : oldFarm),
            GetVisionRange(request.Building, before), GetVisionRange(request.Building, request.TargetLevel));
        return true;
    }
}
