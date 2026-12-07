using System;
using System.Collections.Generic;

public partial class EconomyManager
{
    readonly Dictionary<string, ManagementBudget> pendingPopulationBudgets = new Dictionary<string, ManagementBudget>();
    readonly Dictionary<string, double> lastPopulationInvestments = new Dictionary<string, double>();
    readonly Dictionary<string, long> lastPopulationBirths = new Dictionary<string, long>();
    int populationAppliedTurn = -1;

    readonly struct PopulationFinancePlan
    {
        public readonly double Gross, Investment, CivilExpense;
        public PopulationFinancePlan(double gross, double investment, double civilExpense)
        { Gross = gross; Investment = investment; CivilExpense = civilExpense; }
    }

    static PopulationFinancePlan CreatePopulationFinancePlan(double gross, ManagementBudget budget)
    {
        gross = EconomyRules.NonNegative(gross);
        double investment = gross * SanitizeBudgetRate(budget.populationRate);
        return new PopulationFinancePlan(gross, investment, investment + gross * SanitizeBudgetRate(budget.bureaucracyRate));
    }

    PopulationFinancePlan GetPendingPopulationFinancePlan(string tag, double gross) =>
        CreatePopulationFinancePlan(gross, pendingPopulationBudgets.TryGetValue(tag, out var budget) ? budget : GetManagementBudget(tag));

    public readonly struct CountryPopulationGrowthPreview
    {
        public readonly long Births;
        public readonly double Rate, Investment;
        public CountryPopulationGrowthPreview(long births, double rate, double investment)
        { Births = births; Rate = rate; Investment = investment; }
    }

    /// <summary>Current conditions only. Does not settle finance or advance province fractions.</summary>
    public CountryPopulationGrowthPreview GetCountryPopulationGrowthPreview(string tag)
    {
        if (string.IsNullOrEmpty(tag) || !_ownerToProvinces.TryGetValue(tag, out var ids)) return default;
        var plan = !incomeSettled && pendingGrossIncome.TryGetValue(tag, out double pending)
            ? GetPendingPopulationFinancePlan(tag, pending)
            : CreatePopulationFinancePlan(GetCurrentGrossIncomeExact(tag), GetManagementBudget(tag));
        long births = 0, population = 0;
        double theoreticalBirths = 0d;
        MapManager map = MapManager.Instance != null ? MapManager.Instance : mapManager;
        foreach (string id in ids)
        {
            if (map?.GetProvince(id)?.IsLand != true || !_provinces.TryGetValue(id, out var province)) continue;
            int farm = Build.Instance != null ? Build.Instance.GetLevel(id, BuildingKind.Farm) : 0;
            var result = PopulationRules.Calculate(province.Population, farm, plan.Gross, plan.Investment, province.PopulationGrowthRemainder);
            births += result.Births;
            population += Math.Max(0, province.Population);
            theoreticalBirths += Math.Max(0, province.Population) * result.Rate;
        }
        return new CountryPopulationGrowthPreview(births, population > 0 ? theoreticalBirths / population : 0d, plan.Investment);
    }

    void ApplyTurnPopulationGrowth()
    {
        if (populationAppliedTurn == processedFinanceTurn) return;
        populationAppliedTurn = processedFinanceTurn;
        MapManager map = MapManager.Instance != null ? MapManager.Instance : mapManager;
        foreach (var province in _provinces.Values)
        {
            ProvinceData data = map?.GetProvince(province.Id);
            if (data?.IsLand != true) continue;
            string tag = data.OwnerTag;
            // Ownership still defines growth coverage, even under foreign occupation.
            // Neutral land keeps natural growth; sea cells never produce births.
            var plan = !string.IsNullOrEmpty(tag) && pendingGrossIncome.TryGetValue(tag, out double gross)
                ? GetPendingPopulationFinancePlan(tag, gross) : default;
            int farm = Build.Instance != null ? Build.Instance.GetLevel(province.Id, BuildingKind.Farm) : 0;
            int births = province.ApplyPopulationGrowth(farm, plan.Gross, plan.Investment);
            if (!string.IsNullOrEmpty(tag))
                lastPopulationBirths[tag] = GetLastPopulationBirths(tag) + births;
        }
    }

    public double GetLastPopulationInvestment(string tag) => tag != null && lastPopulationInvestments.TryGetValue(tag, out double value) ? value : 0d;
    public long GetLastPopulationBirths(string tag) => tag != null && lastPopulationBirths.TryGetValue(tag, out long value) ? value : 0L;
    public bool HasUnfinishedEconomyTurn => !incomeSettled || processedFinanceTurn != finalizedFinanceTurn;
    public int LastProcessedEconomyTurn => processedFinanceTurn;
    public int LastFinalizedEconomyTurn => finalizedFinanceTurn;

    void ResetPopulationTurnState()
    {
        pendingPopulationBudgets.Clear(); lastPopulationInvestments.Clear(); lastPopulationBirths.Clear();
        populationAppliedTurn = -1;
    }

    public void RestoreCompletedEconomyTurn(int processed, int finalized)
    {
        ResetPopulationTurnState(); ResetFinancePlans();
        processedFinanceTurn = processed;
        finalizedFinanceTurn = finalized;
        populationAppliedTurn = processed;
        incomeSettled = true;
    }
}
