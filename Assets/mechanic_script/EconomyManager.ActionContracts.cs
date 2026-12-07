using System;
using System.Collections.Generic;

public partial class EconomyManager
{
    public GameplayActionValidation EvaluateInvestment(InvestmentActionRequest request)
    {
        if (request == null || !GameplayActionCommands.CountryExists(request.Actor)) return GameplayActionCommands.Reject(ActionFailure.EntityMissing, "Ülke bulunamadı.");
        if (!EconomyRules.IsFinite(request.Rate) || request.Rate < 0
            || (request.Kind != InvestmentActionKind.Research && request.Kind != InvestmentActionKind.Population)
            || request.Rate > (request.Kind == InvestmentActionKind.Research ? ResearchRules.MaxRate : 1d))
            return GameplayActionCommands.Reject(ActionFailure.InvalidQuantity, "Yatırım oranı izin verilen aralığın dışında.");
        if (request.Kind == InvestmentActionKind.Research && GetResearchState(request.Actor)?.initialized != true)
            return GameplayActionCommands.Reject(ActionFailure.RequirementUnmet, "Ülkenin araştırma kaydı hazır değil.");
        var world = CaptureFinanceWorld();
        if (!world.Incomes.ContainsKey(request.Actor)) return GameplayActionCommands.Reject(ActionFailure.MechanicUnavailable, "Ülkenin gelir kaydı hazır değil.");
        var budget = GetManagementBudget(request.Actor);
        if (request.Kind == InvestmentActionKind.Research) budget.researchRate = request.Rate;
        else budget.populationRate = request.Rate;
        var plan = CreateCountryFinancePlan(world, request.Actor, ArmyManager.Instance?.GetEstimatedUpkeepForCountryExact(request.Actor) ?? 0d,
            TurnManager.Instance?.CurrentTurn ?? processedFinanceTurn + 1, false, budget, false);
        // Oran seçimi hemen uygulanır; para ortak tur finansında tahsil edilir.
        return GameplayActionCommands.Resources(request.Actor, new GameplayActionCost(deferredMoney:
            request.Kind == InvestmentActionKind.Research ? plan.ResearchPaid : plan.PopulationInvestment));
    }

    internal void ApplyInvestmentAction(InvestmentActionRequest request)
    {
        if (request.Kind == InvestmentActionKind.Research) SetResearchInvestmentRate(request.Actor, request.Rate);
        else
        {
            var budget = GetManagementBudget(request.Actor);
            SetManagementBudget(request.Actor, budget.taxRate, budget.bureaucracyRate, request.Rate);
        }
    }

    internal bool TryGetBuildingProductionEffect(BuildingActionRequest request, out CountryIncomeBreakdown before, out CountryIncomeBreakdown after)
    {
        before = default; after = default;
        var world = CaptureFinanceWorld();
        if (!world.Provinces.TryGetValue(request.Actor, out var provinces) || Build.Instance == null) return false;
        var proposed = new List<ProvinceFinanceSnapshot>(provinces);
        for (int i = 0; i < proposed.Count; i++)
        {
            var p = proposed[i];
            if (p.Id != request.ProvinceId) continue;
            int farm = Build.Instance.GetLevel(p.Id, BuildingKind.Farm), port = Build.Instance.GetLevel(p.Id, BuildingKind.Port);
            if (p.FarmValue <= 0) farm = 0;
            if (p.PortValue <= 0) port = 0;
            double upkeep = p.UpkeepValue + CountryFinanceRules.MaintenanceValue(request.Building, request.TargetLevel)
                - CountryFinanceRules.MaintenanceValue(request.Building, Build.Instance.GetLevel(p.Id, request.Building));
            proposed[i] = new ProvinceFinanceSnapshot(p.Id, p.Economy, p.TaxFactor, p.NaturalRate, p.Controlled,
                request.Building == BuildingKind.Farm ? request.TargetLevel : farm,
                request.Building == BuildingKind.Port ? request.TargetLevel : port, upkeep, p.TaxFactorAfterRecovery);
            double tax = GetManagementBudget(request.Actor).taxRate;
            before = CountryFinanceRules.Production(provinces, tax);
            after = CountryFinanceRules.Production(proposed, tax);
            return true;
        }
        return false;
    }
}
