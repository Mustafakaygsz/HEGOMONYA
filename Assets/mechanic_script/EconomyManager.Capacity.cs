using System;
using System.Collections.Generic;

public partial class EconomyManager
{
    readonly Dictionary<string, TreasuryCapacityState> treasuryCapacities = new Dictionary<string, TreasuryCapacityState>();
    readonly Dictionary<string, double> discardedTreasury = new Dictionary<string, double>();
    readonly Dictionary<string, double> pendingGrossIncome = new Dictionary<string, double>();
    readonly Dictionary<string, float> militaryShortfalls = new Dictionary<string, float>();
    readonly Dictionary<string, float> lastCivilExpenses = new Dictionary<string, float>();
    readonly Dictionary<string, float> lastDebtRepayments = new Dictionary<string, float>();
    public float GetLastCivilExpenses(string tag) => tag != null && lastCivilExpenses.TryGetValue(tag, out float value) ? value : 0f;
    int processedFinanceTurn = -1, finalizedFinanceTurn = -1;
    bool incomeSettled;
    public static event Action<string, double> OnTreasuryOverflow;

    public double GetTreasuryExact(string tag) => tag != null && _treasury.TryGetValue(tag, out double value) ? value : 0d;
    public double GetTotalEconomyExact(string tag)
    {
        double total = 0d;
        if (tag != null && _ownerToProvinces.TryGetValue(tag, out var ids))
            foreach (string id in ids)
                if (_provinces.TryGetValue(id, out var province)) total += EconomyRules.NonNegative(province.EconomyExact);
        return total;
    }
    public double GetStandardIncome(string tag) => EconomyRules.StandardIncome(GetTotalEconomyExact(tag));
    public double GetTreasuryCapacity(string tag) => EvaluateTreasuryCapacity(tag, true);
    double EvaluateTreasuryCapacity(string tag, bool clampExistingBalance)
    {
        if (string.IsNullOrEmpty(tag)) return 0d;
        if (!treasuryCapacities.TryGetValue(tag, out var state))
            treasuryCapacities[tag] = state = new TreasuryCapacityState { countryTag = tag };
        int count = _ownerToProvinces.TryGetValue(tag, out var ids) ? ids.Count : 0;
        if (state.Evaluate(count, GetTotalEconomyExact(tag), GetTotalPopulation(tag)) && clampExistingBalance && _treasury.ContainsKey(tag))
            StoreClampedTreasury(tag, GetTreasuryExact(tag), state.capacity);
        return state.capacity;
    }
    void StoreClampedTreasury(string tag, double calculated, double capacity)
    {
        _treasury[tag] = EconomyRules.ClampTreasury(calculated, capacity, out double discarded);
        if (discarded > 0d)
        {
            discardedTreasury[tag] = GetDiscardedTreasury(tag) + discarded;
            OnTreasuryOverflow?.Invoke(tag, discarded);
        }
    }
    void CreditTreasury(string tag, double amount)
    {
        if (string.IsNullOrEmpty(tag) || !EconomyRules.IsFinite(amount)) return;
        double capacity = EvaluateTreasuryCapacity(tag, false);
        StoreClampedTreasury(tag, GetTreasuryExact(tag) + amount, capacity);
        OnTreasuryChanged?.Invoke(tag, GetTreasury(tag));
    }
    public double GetDiscardedTreasury(string tag) => tag != null && discardedTreasury.TryGetValue(tag, out double value) ? value : 0d;
    public float GetLastMilitaryShortfall(string tag) => tag != null && militaryShortfalls.TryGetValue(tag, out float value) ? value : 0f;

    // The HUD reads current policies and active troops, never the previous turn's snapshot.
    // Military shortfalls retain the existing income-only rule; civilian deficits remain in signed treasury.
    public TurnFinanceReport GetTurnFinancePreview(string tag)
    {
        var report = FinanceReport(GetCountryFinancePlan(tag)); report.tag = tag;
        report.populationBirths = GetCountryPopulationGrowthPreview(tag).Births;
        return report;
    }
    TurnFinanceReport FinanceReport(CountryFinancePlan plan)
    {
        if (plan == null) return new TurnFinanceReport();
        var i = plan.Income; var g = plan.Growth;
        return new TurnFinanceReport
        {
            tag = plan.Tag, income = (float)i.GrossIncome, upkeep = (float)plan.MilitaryDue,
            net = (float)(plan.CashBeforeDebt - plan.MilitaryShortfall),
            militaryShortfall = plan.MilitaryShortfall,
            civilExpenses = (float)(plan.PopulationInvestment + plan.BureaucracyExpense + i.BuildingUpkeep),
            populationInvestment = plan.PopulationInvestment, populationBirths = GetLastPopulationBirths(plan.Tag),
            researchPayment = plan.ResearchPaid, peaceIncomePayment = plan.PeacePayment,
            cashNetBeforeDebt = plan.CashBeforeDebt, cashNetAfterDebt = plan.CashAfterDebt, debtRepayment = plan.DebtRepayment,
            taxIncome = i.TaxIncome, farmIncome = i.FarmIncome, portIncome = i.PortIncome, domesticIncome = i.DomesticIncome,
            tradeIncome = i.TradeIncome, grossIncome = i.GrossIncome,
            militaryDue = plan.MilitaryDue, militaryPaid = plan.MilitaryPaid, buildingUpkeep = i.BuildingUpkeep, peacePayment = plan.PeacePayment,
            bureaucracyExpense = plan.BureaucracyExpense, researchDesired = plan.ResearchDesired, researchPaid = plan.ResearchPaid,
            economicInvestmentDesired = plan.EconomicInvestmentDesired, economicInvestmentPaid = plan.EconomicInvestmentPaid,
            productiveInvestmentShare = g.productiveInvestmentShare, extraGrowth = g.extraGrowthRate,
            investmentEconomyDelta = g.investmentEconomyDelta, totalEconomyDelta = g.totalEconomyDelta,
            investmentIncomeDelta = g.investmentIncomeDelta, projectedIncomeWithoutInvestment = g.projectedIncomeWithoutInvestment,
            projectedIncomeWithInvestment = g.projectedIncomeWithInvestment, cashBeforeDebt = plan.CashBeforeDebt, cashAfterDebt = plan.CashAfterDebt
        };
    }

    // All decisions were frozen before any settlement, population growth or investment.
    public void SettleTurnIncome()
    {
        if (incomeSettled) return;
        incomeSettled = true;
        ApplyTurnPopulationGrowth();
        foreach (var entry in pendingFinancePlans)
        {
            var plan = entry.Value; string tag = entry.Key;
            militaryShortfalls[tag] = (float)plan.MilitaryShortfall;
            peaceReparationsDebt[tag] = Math.Max(0d, GetPeaceReparationsDebtExact(tag) - plan.PeacePayment);
            lastPeaceIncomePayments[tag] = plan.PeacePayment;
            lastPopulationInvestments[tag] = plan.PopulationInvestment;
            lastCivilExpenses[tag] = (float)(plan.PopulationInvestment + plan.BureaucracyExpense + plan.Income.BuildingUpkeep);
            ApplyPlannedResearch(plan);
            ApplyEconomicInvestment(plan);
            _debt[tag] = plan.DebtAfter; lastDebtRepayments[tag] = (float)plan.DebtRepayment;
            completedFinancePlans[tag] = plan;
            CreditTreasury(tag, plan.CashAfterDebt);
        }
        InvalidateFinanceSnapshot();
    }
    public List<TreasuryCapacityState> ExportTreasuryCapacities()
    {
        foreach (string tag in new List<string>(_ownerToProvinces.Keys)) GetTreasuryCapacity(tag);
        var result = new List<TreasuryCapacityState>();
        foreach (var state in treasuryCapacities.Values) result.Add(state.Copy());
        result.Sort((a, b) => string.CompareOrdinal(a.countryTag, b.countryTag));
        return result;
    }
    public void ImportTreasuryCapacities(List<TreasuryCapacityState> saved)
    {
        treasuryCapacities.Clear(); discardedTreasury.Clear();
        // References must be restored before balances. Do not clamp a previous world's balance here.
        _treasury.Clear(); _debt.Clear();
        if (saved != null)
            foreach (var state in saved)
                if (state != null && !string.IsNullOrEmpty(state.countryTag) &&
                    EconomyRules.IsFinite(state.economyReference) && EconomyRules.IsFinite(state.populationReference))
                {
                    var copy = state.Copy();
                    copy.capacity = EconomyRules.Capacity(copy.provinceCount, copy.economyReference, copy.populationReference);
                    treasuryCapacities[copy.countryTag] = copy;
                }
        foreach (string tag in _ownerToProvinces.Keys)
        {
            GetTreasuryCapacity(tag);
            EnsureTreasuryInitialized(tag);
        }
        pendingGrossIncome.Clear(); militaryShortfalls.Clear(); lastCivilExpenses.Clear();
        lastDebtRepayments.Clear();
        _lastIncome.Clear(); _lastUpkeep.Clear(); _lastCompletedNet.Clear(); _hasCompletedFinance.Clear();
        _lastTurnReports.Clear();
        processedFinanceTurn = finalizedFinanceTurn = -1; incomeSettled = true;
        ResetPopulationTurnState(); ResetFinancePlans();
    }
}
