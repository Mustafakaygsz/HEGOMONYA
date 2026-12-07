using System;
using System.Collections.Generic;

public partial class EconomyManager
{
    sealed class FinanceWorldSnapshot
    {
        public long Revision;
        public MapManager Map;
        public Build Buildings;
        public DiplomacyManager Diplomacy;
        public readonly Dictionary<string, List<ProvinceFinanceSnapshot>> Provinces = new Dictionary<string, List<ProvinceFinanceSnapshot>>();
        public readonly Dictionary<string, ProvinceFinanceSnapshot> ProvinceIndex = new Dictionary<string, ProvinceFinanceSnapshot>();
        public readonly Dictionary<string, double> AverageEconomy = new Dictionary<string, double>();
        public readonly Dictionary<string, ManagementBudget> Budgets = new Dictionary<string, ManagementBudget>();
        public readonly Dictionary<string, CountryIncomeBreakdown> Incomes = new Dictionary<string, CountryIncomeBreakdown>();
        public readonly List<TradeFinancePair> Pairs = new List<TradeFinancePair>();
        public readonly Dictionary<string, List<string>> Partners = new Dictionary<string, List<string>>();
        public readonly Dictionary<string, Dictionary<string, double>> Contributions = new Dictionary<string, Dictionary<string, double>>();
        public Dictionary<string, CountryIncomeBreakdown> NaturalIncomes;
        public Dictionary<string, CountryIncomeBreakdown> NaturalTurnIncomes;
    }
    FinanceWorldSnapshot financeWorld;
    readonly Dictionary<string, bool> financeRouteCache = new Dictionary<string, bool>();
    long financeRouteSignature = long.MinValue;
    long financeSignatureMapRevision = -1, financeCachedMapSignature;
    MapManager financeSignatureMap;
    CountryManager financeSignatureCountries;
    readonly Dictionary<string, CountryFinancePlan> pendingFinancePlans = new Dictionary<string, CountryFinancePlan>();
    readonly Dictionary<string, CountryFinancePlan> completedFinancePlans = new Dictionary<string, CountryFinancePlan>();
    readonly Dictionary<string, (double upkeep, double treasury, double debt, double peace, double score, int turn, bool civilFunding, CountryFinancePlan plan)> financePlanCache =
        new Dictionary<string, (double, double, double, double, double, int, bool, CountryFinancePlan)>();
    readonly Dictionary<string, double> turnNaturalDeltas = new Dictionary<string, double>();
    readonly Dictionary<string, double> turnDiscardedBefore = new Dictionary<string, double>();

    /// <summary>Call after direct map topology/capital edits; ordinary economy/build/pact/ownership writes invalidate automatically.</summary>
    public void InvalidateFinanceSnapshot(bool mapChanged = false)
    {
        financeWorld = null; financePlanCache.Clear();
        if (mapChanged) { financeRouteSignature = long.MinValue; financeSignatureMapRevision = -1; FinanceWorldRevision.MapChanged(); }
        else FinanceWorldRevision.Changed();
    }
    internal void InvalidateProductionFinancePlans()
    {
        // Gelir tablosu korunur; güncel kuyruk bakımı ve hazineyle ödeme planı yeniden kurulur.
        financePlanCache.Clear();
        FinanceWorldRevision.ProductionQueueChanged();
    }
    void ResetFinancePlans()
    {
        financeTurnWorld = null;
        pendingFinancePlans.Clear(); completedFinancePlans.Clear(); turnNaturalDeltas.Clear(); turnDiscardedBefore.Clear();
        InvalidateFinanceSnapshot(true);
    }
    public void SetEconomicInvestmentRate(string tag, double rate)
    {
        if (string.IsNullOrEmpty(tag)) return;
        var budget = GetManagementBudget(tag); budget.economicInvestmentRate = CountryFinanceRules.Rate(rate);
        _managementBudgets[tag] = budget; InvalidateFinanceSnapshot();
        OnTreasuryChanged?.Invoke(tag, GetTreasury(tag));
    }
    public CountryIncomeBreakdown GetIncomeBreakdown(string tag) => !string.IsNullOrEmpty(tag)
        && CaptureFinanceWorld().Incomes.TryGetValue(tag, out var income) ? income : default;

    // No BFS in repeated UI reads: route results survive economy and policy revisions.
    static long FinanceMapSignature(MapManager map)
    {
        unchecked
        {
            long hash = 1469598103934665603L;
            void Add(string value) { if (value != null) foreach (char c in value) hash = (hash ^ c) * 1099511628211L; hash = (hash ^ 255) * 1099511628211L; }
            if (map != null) foreach (var p in map.GetAllProvinces())
            {
                if (p == null) continue;
                Add(p.id); Add(p.type); Add(p.OwnerTag); Add(p.ControllerTag);
                if (p.neighbors != null) foreach (var id in p.neighbors) Add(id);
            }
            if (CountryManager.Instance != null) foreach (var entry in CountryManager.Instance.GetAllCountries())
            { Add(entry.Key); Add(CountryManager.Instance.GetCapitalProvinceId(entry.Key)); }
            return hash;
        }
    }
    FinanceWorldSnapshot CaptureFinanceWorld()
    {
        MapManager map = mapManager != null ? mapManager : MapManager.Instance;
        Build buildings = Build.Instance; DiplomacyManager diplomacy = DiplomacyManager.Instance;
        if (financeWorld != null && financeWorld.Revision == FinanceWorldRevision.IncomeValue && financeWorld.Map == map
            && financeWorld.Buildings == buildings && financeWorld.Diplomacy == diplomacy) return financeWorld;
        var world = new FinanceWorldSnapshot { Map = map, Buildings = buildings, Diplomacy = diplomacy };
        if (map != null) foreach (var p in map.GetAllProvinces())
        {
            if (p?.IsLand != true || !p.HasOwner || !_provinces.TryGetValue(p.id, out var runtime)) continue;
            string tag = p.OwnerTag;
            if (!world.Provinces.TryGetValue(tag, out var provinces)) world.Provinces[tag] = provinces = new List<ProvinceFinanceSnapshot>();
            bool controlled = p.ControllerTag == tag;
            double taxFactor = runtime.EconomyExact > 0d ? runtime.GetTaxIncomeExact() / EconomyRules.StandardIncome(runtime.EconomyExact) : 0d;
            double recoveredTaxFactor = runtime.EconomyExact > 0d ? runtime.GetTaxIncomeAfterRecoveryExact() / EconomyRules.StandardIncome(runtime.EconomyExact) : 0d;
            int farm = buildings != null ? buildings.GetLevel(p.id, BuildingKind.Farm) : 0;
            int port = buildings != null ? buildings.GetLevel(p.id, BuildingKind.Port) : 0;
            if (farm < 0 || farm > EconomyRules.MaxLevel(BuildingKind.Farm)) farm = 0;
            if (port < 0 || port > EconomyRules.MaxLevel(BuildingKind.Port)) port = 0;
            bool coast = false;
            if (p.neighbors != null) foreach (string id in p.neighbors) if (map.GetProvince(id)?.IsSea == true) { coast = true; break; }
            if (!coast) port = 0;
            double upkeep = 0d;
            if (buildings != null) for (int kind = 1; kind <= 4; kind++)
                upkeep += CountryFinanceRules.MaintenanceValue((BuildingKind)kind, buildings.GetLevel(p.id, (BuildingKind)kind));
            double natural = EconomyRules.Settings.EconomyGrowth * (1d + (runtime.CoastalRegionType == CoastalType.CoastalOpenIsland
                ? EconomyRules.Settings.OpenSeaBonus : runtime.CoastalRegionType == CoastalType.CoastalInner ? EconomyRules.Settings.CoastalBonus : 0d));
            var snapshot = new ProvinceFinanceSnapshot(p.id, runtime.EconomyExact, taxFactor, natural, controlled, farm, port, upkeep, recoveredTaxFactor);
            provinces.Add(snapshot); world.ProvinceIndex[p.id] = snapshot;
        }
        foreach (var entry in world.Provinces)
        {
            var budget = GetManagementBudget(entry.Key); world.Budgets[entry.Key] = budget;
            world.Incomes[entry.Key] = CountryFinanceRules.Production(entry.Value, budget.taxRate);
            double sum = 0d; foreach (var province in entry.Value) sum += province.Economy;
            world.AverageEconomy[entry.Key] = sum / Math.Max(1, entry.Value.Count);
        }
        if (financeSignatureMapRevision != FinanceWorldRevision.MapValue || financeSignatureMap != map || financeSignatureCountries != CountryManager.Instance)
        {
            financeCachedMapSignature = FinanceMapSignature(map); financeSignatureMapRevision = FinanceWorldRevision.MapValue;
            financeSignatureMap = map; financeSignatureCountries = CountryManager.Instance;
        }
        long signature = financeCachedMapSignature;
        if (signature != financeRouteSignature) { financeRouteCache.Clear(); financeRouteSignature = signature; }
        if (diplomacy != null)
        {
            var keys = new List<string>(); diplomacy.CopyTradePactKeys(keys);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string key in keys)
            {
                string[] tags = key.Split('|');
                if (tags.Length != 2 || tags[0] == tags[1] || !world.Incomes.ContainsKey(tags[0]) || !world.Incomes.ContainsKey(tags[1])
                    || diplomacy.IsAtWar(tags[0], tags[1])) continue;
                string canonical = string.CompareOrdinal(tags[0], tags[1]) < 0 ? tags[0] + "|" + tags[1] : tags[1] + "|" + tags[0];
                if (!seen.Add(canonical)) continue;
                if (!financeRouteCache.TryGetValue(canonical, out bool reachable))
                    financeRouteCache[canonical] = reachable = diplomacy.CanTradeBetween(tags[0], tags[1], out _);
                if (reachable) world.Pairs.Add(new TradeFinancePair(tags[0], tags[1]));
            }
        }
        var trades = CountryFinanceRules.Trade(world.Incomes, world.Pairs);
        foreach (string tag in new List<string>(world.Incomes.Keys)) world.Incomes[tag] = world.Incomes[tag].WithTrade(trades[tag]);
        foreach (var pair in world.Pairs)
        {
            void AddPartner(string tag, string partner)
            {
                if (!world.Partners.TryGetValue(tag, out var list)) world.Partners[tag] = list = new List<string>();
                list.Add(partner);
            }
            AddPartner(pair.A, pair.B); AddPartner(pair.B, pair.A);
        }
        foreach (var entry in world.Partners)
        {
            var values = new Dictionary<string, double>(); double raw = 0d;
            foreach (string partner in entry.Value)
            {
                double value = CountryFinanceRules.RawTradeContribution(world.Incomes[entry.Key].DomesticIncome, world.Incomes[partner].DomesticIncome);
                values[partner] = value; raw += value;
            }
            foreach (string partner in entry.Value) values[partner] = raw > 0d ? values[partner] * world.Incomes[entry.Key].TradeIncome / raw : 0d;
            world.Contributions[entry.Key] = values;
        }
        world.Revision = FinanceWorldRevision.IncomeValue; financeWorld = world; financePlanCache.Clear();
        return world;
    }

    public double GetTradeAgreementIncome(string tag, string partner)
    {
        if (string.IsNullOrEmpty(tag) || string.IsNullOrEmpty(partner) || tag == partner) return 0d;
        var world = CaptureFinanceWorld();
        return world.Contributions.TryGetValue(tag, out var contributions) && contributions.TryGetValue(partner, out double value) ? value : 0d;
    }

    public CountryFinancePlan GetCountryFinancePlan(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return null;
        if (!incomeSettled && pendingFinancePlans.TryGetValue(tag, out var pending)) return pending;
        var world = CaptureFinanceWorld(); if (!world.Incomes.ContainsKey(tag)) return null;
        double upkeep = ArmyManager.Instance?.GetEstimatedUpkeepForCountryExact(tag) ?? 0d;
        double treasury = GetTreasuryExact(tag), debt = GetDebtExact(tag), peace = GetPeaceReparationsDebtExact(tag), score = GetResearchScore(tag);
        int turn = TurnManager.Instance?.CurrentTurn ?? processedFinanceTurn + 1;
        bool civilFunding = CountryManager.Instance != null && tag == CountryManager.Instance.PlayerTag;
        if (financePlanCache.TryGetValue(tag, out var cached) && cached.upkeep == upkeep && cached.treasury == treasury
            && cached.debt == debt && cached.peace == peace && cached.score == score && cached.turn == turn
            && cached.civilFunding == civilFunding) return cached.plan;
        var plan = CreateCountryFinancePlan(world, tag, upkeep, turn, false);
        financePlanCache[tag] = (upkeep, treasury, debt, peace, score, turn, civilFunding, plan); return plan;
    }
    public EconomicInvestmentPreview GetEconomicGrowthPreview(string tag) => GetCountryFinancePlan(tag)?.Growth ?? default;
    public CountryFinancePlan GetLastCountryFinancePlan(string tag) => tag != null && completedFinancePlans.TryGetValue(tag, out var plan) ? plan : null;

    CountryFinancePlan CreateCountryFinancePlan(FinanceWorldSnapshot world, string tag, double upkeep, int turn, bool afterNaturalGrowth,
        ManagementBudget? proposedBudget = null, bool includeGrowth = true)
    {
        // ProcessTurn freezes payments after natural growth. Preview that same income
        // (including national building weights and partners), without touching runtimes.
        var income = afterNaturalGrowth ? world.Incomes[tag] : GetNaturalTurnIncomes(world)[tag];
        var budget = proposedBudget ?? world.Budgets[tag];
        bool fundInvestmentsAsCivilExpense = CountryManager.Instance != null && tag == CountryManager.Instance.PlayerTag;
        double available = Math.Max(0d, income.GrossIncome - upkeep);
        available -= Math.Min(available, GetPeaceReparationsDebtExact(tag)) + income.BuildingUpkeep
            + CreatePopulationFinancePlan(income.GrossIncome, budget).CivilExpense;
        var research = PlanResearch(tag, income.GrossIncome, Math.Max(0d, available), budget.researchRate, turn, fundInvestmentsAsCivilExpense);
        var payments = new CountryFinancePlan(tag, turn, income, upkeep, GetPeaceReparationsDebtExact(tag),
            budget.populationRate, budget.bureaucracyRate, research, budget.economicInvestmentRate, GetTreasuryExact(tag), GetDebtExact(tag),
            fundInvestmentsAsCivilExpense: fundInvestmentsAsCivilExpense);
        // Affordability checks need the exact payments, but no investment-income projection.
        if (!includeGrowth) return payments;
        double bonus = CountryFinanceRules.InvestmentBonus(income.StandardIncome, payments.EconomicInvestmentPaid);
        double naturalDelta = afterNaturalGrowth && turnNaturalDeltas.TryGetValue(tag, out double actualNatural) ? actualNatural : 0d;
        double investmentDelta = 0d;
        foreach (var p in world.Provinces[tag])
        {
            double naturalEconomy = p.Economy * (afterNaturalGrowth ? 1d : 1d + p.NaturalRate);
            if (!afterNaturalGrowth) naturalDelta += naturalEconomy - p.Economy;
            if (p.Controlled) investmentDelta += naturalEconomy * bonus;
        }
        double without = ProjectFinanceIncome(world, tag, !afterNaturalGrowth, 0d);
        double withInvestment = ProjectFinanceIncome(world, tag, !afterNaturalGrowth, bonus);
        var growth = new EconomicInvestmentPreview(payments.EconomicInvestmentDesired, payments.EconomicInvestmentPaid,
            income.StandardIncome, naturalDelta, investmentDelta, income.GrossIncome, without, withInvestment, payments.CashAfterDebt);
        return new CountryFinancePlan(tag, turn, income, upkeep, GetPeaceReparationsDebtExact(tag), budget.populationRate,
            budget.bureaucracyRate, research, budget.economicInvestmentRate, GetTreasuryExact(tag), GetDebtExact(tag), growth,
            fundInvestmentsAsCivilExpense);
    }
    static Dictionary<string, CountryIncomeBreakdown> GetNaturalProductionIncomes(FinanceWorldSnapshot world)
    {
        if (world.NaturalIncomes == null)
        {
            world.NaturalIncomes = new Dictionary<string, CountryIncomeBreakdown>();
            foreach (var entry in world.Provinces)
            {
                var projected = new List<ProvinceFinanceSnapshot>(entry.Value.Count);
                foreach (var p in entry.Value) projected.Add(p.Project(true, 0d));
                world.NaturalIncomes[entry.Key] = CountryFinanceRules.Production(projected, world.Budgets[entry.Key].taxRate);
            }
        }
        return world.NaturalIncomes;
    }
    static Dictionary<string, CountryIncomeBreakdown> GetNaturalTurnIncomes(FinanceWorldSnapshot world)
    {
        if (world.NaturalTurnIncomes == null)
        {
            var production = GetNaturalProductionIncomes(world);
            var trade = CountryFinanceRules.Trade(production, world.Pairs);
            world.NaturalTurnIncomes = new Dictionary<string, CountryIncomeBreakdown>();
            foreach (var entry in production)
                world.NaturalTurnIncomes[entry.Key] = entry.Value.WithTrade(trade[entry.Key]);
        }
        return world.NaturalTurnIncomes;
    }
    static double ProjectFinanceIncome(FinanceWorldSnapshot world, string tag, bool naturalGrowth, double bonus)
    {
        // Partners keep identical conditions in both arms. Rebuild only this country's production.
        var incomes = naturalGrowth ? GetNaturalProductionIncomes(world) : world.Incomes;
        var own = incomes[tag];
        if (bonus > 0d)
        {
            var projected = new List<ProvinceFinanceSnapshot>(world.Provinces[tag].Count);
            foreach (var p in world.Provinces[tag]) projected.Add(p.Project(naturalGrowth, bonus));
            own = CountryFinanceRules.Production(projected, world.Budgets[tag].taxRate);
        }
        double raw = 0d;
        if (world.Partners.TryGetValue(tag, out var partners)) foreach (string partner in partners)
            raw += CountryFinanceRules.RawTradeContribution(own.DomesticIncome, incomes[partner].DomesticIncome);
        return own.DomesticIncome + CountryFinanceRules.TradeIncome(own.DomesticIncome, raw);
    }
    void CaptureTurnFinancePlans()
    {
        pendingFinancePlans.Clear(); completedFinancePlans.Clear();
        var world = CaptureFinanceWorld(); financeTurnWorld = world;
        var armies = ArmyManager.Instance?.CaptureArmyUpkeep();
        foreach (var entry in world.Incomes)
        {
            string tag = entry.Key;
            double upkeep = armies != null && armies.TryGetValue(tag, out var army) ? army.Cost : 0d;
            var plan = CreateCountryFinancePlan(world, tag, upkeep, processedFinanceTurn, true);
            pendingFinancePlans[tag] = plan;
            pendingGrossIncome[tag] = plan.Income.GrossIncome; pendingPopulationBudgets[tag] = world.Budgets[tag];
            _lastIncome[tag] = (float)plan.Income.GrossIncome; _lastUpkeep[tag] = (float)plan.MilitaryDue;
        }
    }
    void ApplyEconomicInvestment(CountryFinancePlan plan)
    {
        if (plan.Growth.extraGrowthRate <= 0d) return;
        // Only the frozen eligible province IDs receive this decision, once during settlement.
        if (financeTurnWorld == null || !financeTurnWorld.Provinces.TryGetValue(plan.Tag, out var provinces)) return;
        foreach (var p in provinces)
            if (p.Controlled && _provinces.TryGetValue(p.Id, out var runtime))
                runtime.EconomyExact = EconomyRules.NonNegative(runtime.EconomyExact) + p.Economy * plan.Growth.extraGrowthRate;
    }
    FinanceWorldSnapshot financeTurnWorld;
}
