using System;
using System.Collections.Generic;

/// <summary>A copied province, never a reference to mutable Unity world state.</summary>
public readonly struct ProvinceFinanceSnapshot
{
    public readonly string Id;
    public readonly double Economy, TaxFactor, TaxFactorAfterRecovery, NaturalRate, FarmValue, PortValue, UpkeepValue;
    public readonly bool Controlled;
    public ProvinceFinanceSnapshot(string id, double economy, double taxFactor, double naturalRate,
        bool controlled, int farm, int port, double upkeepValue, double? taxFactorAfterRecovery = null)
    {
        Id = id; Economy = EconomyRules.NonNegative(economy);
        TaxFactor = EconomyRules.NonNegative(taxFactor); NaturalRate = EconomyRules.NonNegative(naturalRate);
        TaxFactorAfterRecovery = EconomyRules.NonNegative(taxFactorAfterRecovery ?? taxFactor);
        Controlled = controlled;
        FarmValue = farm <= EconomyRules.MaxLevel(BuildingKind.Farm) ? CountryFinanceRules.LevelValue(farm) : 0d;
        PortValue = port <= EconomyRules.MaxLevel(BuildingKind.Port) ? CountryFinanceRules.LevelValue(port) : 0d;
        UpkeepValue = EconomyRules.NonNegative(upkeepValue);
    }
    private ProvinceFinanceSnapshot(ProvinceFinanceSnapshot p, double economy, bool recoverTurnState)
    {
        Id = p.Id; Economy = EconomyRules.NonNegative(economy);
        TaxFactor = recoverTurnState ? p.TaxFactorAfterRecovery : p.TaxFactor;
        TaxFactorAfterRecovery = p.TaxFactorAfterRecovery;
        NaturalRate = p.NaturalRate; Controlled = p.Controlled; FarmValue = p.FarmValue;
        PortValue = p.PortValue; UpkeepValue = p.UpkeepValue;
    }
    public ProvinceFinanceSnapshot Project(bool naturalGrowth, double investmentBonus) =>
        new ProvinceFinanceSnapshot(this, Economy * (naturalGrowth ? 1d + NaturalRate : 1d)
            * (Controlled ? 1d + EconomyRules.NonNegative(investmentBonus) : 1d), naturalGrowth);
}

public readonly struct CountryIncomeBreakdown
{
    public readonly double StandardIncome, UntaxedIncome, TaxIncome, FarmIncome, PortIncome, BuildingUpkeep;
    public readonly double DomesticIncome, TradeIncome, GrossIncome;
    public CountryIncomeBreakdown(double standard, double untaxed, double tax, double farm, double port,
        double upkeep, double trade = 0d)
    {
        StandardIncome = EconomyRules.NonNegative(standard); UntaxedIncome = EconomyRules.NonNegative(untaxed);
        TaxIncome = EconomyRules.NonNegative(tax); FarmIncome = EconomyRules.NonNegative(farm);
        PortIncome = EconomyRules.NonNegative(port); BuildingUpkeep = EconomyRules.NonNegative(upkeep);
        DomesticIncome = EconomyRules.NonNegative(TaxIncome + FarmIncome + PortIncome);
        TradeIncome = EconomyRules.NonNegative(trade); GrossIncome = EconomyRules.NonNegative(DomesticIncome + TradeIncome);
    }
    public CountryIncomeBreakdown WithTrade(double trade) => new CountryIncomeBreakdown(StandardIncome,
        UntaxedIncome, TaxIncome, FarmIncome, PortIncome, BuildingUpkeep, trade);
}

public readonly struct TradeFinancePair
{
    public readonly string A, B;
    public TradeFinancePair(string a, string b) { A = a; B = b; }
}

public readonly struct EconomicInvestmentPreview
{
    public readonly double desiredGold, paidGold, productiveInvestmentShare, extraGrowthRate;
    public readonly double naturalEconomyDelta, investmentEconomyDelta, totalEconomyDelta;
    public readonly double incomeBefore, projectedIncomeWithoutInvestment, projectedIncomeWithInvestment;
    public readonly double investmentIncomeDelta, cashAfterAllExpenses;
    public EconomicInvestmentPreview(double desired, double paid, double standard, double naturalDelta,
        double investmentDelta, double income, double without, double with, double cash)
    {
        desiredGold = desired; paidGold = paid;
        productiveInvestmentShare = standard > 0d ? paid / standard : 0d;
        extraGrowthRate = CountryFinanceRules.InvestmentBonus(standard, paid);
        naturalEconomyDelta = naturalDelta; investmentEconomyDelta = investmentDelta;
        totalEconomyDelta = naturalDelta + investmentDelta; incomeBefore = income;
        projectedIncomeWithoutInvestment = without; projectedIncomeWithInvestment = with;
        investmentIncomeDelta = Math.Max(0d, with - without); cashAfterAllExpenses = cash;
    }
}

/// <summary>Single immutable payment decision, shared by preview and settlement.</summary>
public sealed class CountryFinancePlan
{
    public readonly string Tag;
    public readonly int Turn;
    public readonly CountryIncomeBreakdown Income;
    public readonly double MilitaryDue, MilitaryPaid, MilitaryShortfall, PeacePayment;
    public readonly double PopulationInvestment, BureaucracyExpense, ResearchDesired, ResearchPaid;
    public readonly double EconomicInvestmentDesired, EconomicInvestmentPaid, CashBeforeDebt;
    public readonly double DebtRepayment, CashAfterDebt, DebtAfter;
    public readonly EconomicInvestmentPreview Growth;
    readonly ResearchTurnReport research;
    public ResearchTurnReport Research => research?.Copy();
    public CountryFinancePlan(string tag, int turn, CountryIncomeBreakdown income, double military,
        double peaceDebt, double populationRate, double bureaucracyRate, ResearchTurnReport researchReport,
        double investmentRate, double treasury, double debt, EconomicInvestmentPreview growth = default,
        bool fundInvestmentsAsCivilExpense = false)
    {
        Tag = tag; Turn = turn; Income = income; MilitaryDue = EconomyRules.NonNegative(military);
        MilitaryPaid = Math.Min(income.GrossIncome, MilitaryDue); MilitaryShortfall = MilitaryDue - MilitaryPaid;
        double remaining = income.GrossIncome - MilitaryPaid;
        PeacePayment = Math.Min(remaining, EconomyRules.NonNegative(peaceDebt));
        PopulationInvestment = income.GrossIncome * CountryFinanceRules.Rate(populationRate);
        BureaucracyExpense = income.GrossIncome * CountryFinanceRules.Rate(bureaucracyRate);
        remaining -= PeacePayment + PopulationInvestment + BureaucracyExpense + income.BuildingUpkeep;
        research = researchReport?.Copy(); ResearchDesired = research?.requestedPayment ?? 0d;
        // Selected player investments are independent civil expenses. A deficit is
        // retained in the signed treasury, never by silently lowering another slider.
        double researchPayment = EconomyRules.NonNegative(research?.payment ?? 0d);
        ResearchPaid = fundInvestmentsAsCivilExpense ? researchPayment : Math.Min(Math.Max(0d, remaining), researchPayment);
        EconomicInvestmentDesired = income.GrossIncome * CountryFinanceRules.Rate(investmentRate);
        EconomicInvestmentPaid = fundInvestmentsAsCivilExpense ? EconomicInvestmentDesired
            : Math.Min(EconomicInvestmentDesired, Math.Max(0d, remaining - ResearchPaid));
        CashBeforeDebt = remaining - ResearchPaid - EconomicInvestmentPaid;
        DebtRepayment = CountryFinanceRules.DebtRepayment(treasury, debt, income.GrossIncome, CashBeforeDebt, out double after);
        DebtAfter = after; CashAfterDebt = CashBeforeDebt - DebtRepayment; Growth = growth;
    }
}

public static class CountryFinanceRules
{
    public static double Rate(double rate) => EconomyRules.IsFinite(rate) ? Math.Max(0d, Math.Min(1d, rate)) : 0d;
    public static double LevelValue(int level)
    {
        if (level < 0 || level > 5) return 0d;
        double value = 0d;
        for (int s = 0; s < level; s++) value += 1d + .15d * s + .05d * s * s;
        return value;
    }
    public static double MaintenanceValue(BuildingKind kind, int level)
    {
        if (kind != BuildingKind.Lighthouse && kind != BuildingKind.Castle &&
            kind != BuildingKind.Headquarters && kind != BuildingKind.Watchtower) return 0d;
        if (level > EconomyRules.MaxLevel(kind)) return 0d;
        return EconomyRules.Settings.BuildingIncomeMultipliers[(int)kind] * LevelValue(level);
    }
    public static double Location(double economy, double average) => economy > 0d && average > 0d
        && EconomyRules.IsFinite(economy) && EconomyRules.IsFinite(average)
        ? Math.Max(.5d, Math.Min(1.5d, .5d + .5d * economy / average)) : 0d;
    public static CountryIncomeBreakdown Production(IReadOnlyList<ProvinceFinanceSnapshot> provinces, double taxRate)
    {
        if (provinces == null || provinces.Count == 0) return default;
        double economy = 0d, y = 0d, farms = 0d, ports = 0d, upkeep = 0d;
        foreach (var p in provinces) economy += p.Economy;
        double average = economy / provinces.Count;
        foreach (var p in provinces)
        {
            if (!p.Controlled) continue;
            y += EconomyRules.StandardIncome(p.Economy) * p.TaxFactor;
            double location = Location(p.Economy, average);
            farms += p.FarmValue * location; ports += p.PortValue * location; upkeep += p.UpkeepValue;
        }
        double standard = EconomyRules.StandardIncome(economy);
        return new CountryIncomeBreakdown(standard, y, y * Rate(taxRate),
            y * EconomyRules.Settings.FarmIncomePerValue * farms, y * EconomyRules.Settings.PortIncomePerValue * ports,
            standard * upkeep * EconomyRules.Settings.BuildingUpkeepValueRate);
    }
    public static double TradeIncome(double domestic, double raw)
    {
        domestic = EconomyRules.NonNegative(domestic); raw = EconomyRules.NonNegative(raw);
        if (domestic <= 0d || raw <= 0d) return 0d;
        var s = EconomyRules.Settings;
        double x = raw / domestic, tail = s.TradeMaximumShare - s.TradeLinearShare;
        double share = x <= s.TradeLinearShare ? x : s.TradeLinearShare + tail * (1d - Math.Exp(-(x - s.TradeLinearShare) / tail));
        return domestic * Math.Min(s.TradeMaximumShare, share);
    }
    public static double RawTradeContribution(double domestic, double partner) =>
        EconomyRules.Settings.TradeRate * Math.Min(EconomyRules.NonNegative(partner),
            EconomyRules.Settings.PartnerIncomeMultipleLimit * EconomyRules.NonNegative(domestic));
    public static Dictionary<string, double> Trade(IReadOnlyDictionary<string, CountryIncomeBreakdown> incomes,
        IEnumerable<TradeFinancePair> pairs)
    {
        var raw = new Dictionary<string, double>();
        foreach (var item in incomes) raw[item.Key] = 0d;
        var unique = new HashSet<string>(StringComparer.Ordinal);
        if (pairs != null) foreach (var pair in pairs)
        {
            if (string.IsNullOrEmpty(pair.A) || string.IsNullOrEmpty(pair.B) || pair.A == pair.B ||
                !incomes.TryGetValue(pair.A, out var a) || !incomes.TryGetValue(pair.B, out var b)) continue;
            string key = string.CompareOrdinal(pair.A, pair.B) < 0 ? pair.A + "|" + pair.B : pair.B + "|" + pair.A;
            if (!unique.Add(key)) continue;
            raw[pair.A] += RawTradeContribution(a.DomesticIncome, b.DomesticIncome);
            raw[pair.B] += RawTradeContribution(b.DomesticIncome, a.DomesticIncome);
        }
        var result = new Dictionary<string, double>();
        foreach (var item in incomes) result[item.Key] = TradeIncome(item.Value.DomesticIncome, raw[item.Key]);
        return result;
    }
    public static double InvestmentBonus(double standard, double paid)
    {
        standard = EconomyRules.NonNegative(standard); paid = EconomyRules.NonNegative(paid);
        if (standard <= 0d || paid <= 0d) return 0d;
        double b = paid / standard;
        return EconomyRules.Settings.EconomicInvestmentMaximumBonus / (1d + EconomyRules.Settings.EconomicInvestmentHalfEffect / b);
    }
    public static double UnitUpkeep(int tier, bool ship) => MilitaryTierRules.ValidTier(tier)
        ? (double)MilitaryTierRules.UnitCost(tier, ship) * EconomyRules.Settings.MilitaryReplacementUpkeepRate : 0d;
    // UnitUpkeep already charges the tier/type replacement cost at 2%; population adds no surcharge.
    public static double Logistics(double population, double force) => 1d;
    public static double DebtRepayment(double treasury, double debt, double gross, double cash, out double debtAfter)
    {
        // Ordinary deficits remain in treasury. Only pre-existing explicit loans
        // accrue interest, and repayment may use only cash above the overdraft.
        double balance = (EconomyRules.IsFinite(treasury) ? treasury : 0d) + cash;
        debt = EconomyRules.NonNegative(debt);
        debt = Math.Min(debt * (1d + .0025d), Math.Max(EconomyRules.FromLegacy(2000d), gross * 100d));
        double repayment = Math.Min(debt, Math.Min(Math.Max(0d, balance), Math.Max(0d, cash) * .60d));
        debtAfter = Math.Max(0d, debt - repayment); return repayment;
    }
}
