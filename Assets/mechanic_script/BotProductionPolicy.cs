using System;
using System.Collections.Generic;

// Tek ülke/faz için geçici politika. Sahibi BotTurnLifecycle; ikinci scheduler/üretim kuyruğu yoktur.
internal sealed class BotProductionPolicy
{
    readonly TurnManager owner;
    static readonly BuildingKind[] Requirements = { BuildingKind.Headquarters, BuildingKind.Castle,
        BuildingKind.Watchtower, BuildingKind.Port, BuildingKind.Lighthouse };
    internal BotProductionPolicy(TurnManager owner) { this.owner = owner; }

    sealed class Candidate
    {
        internal RecruitmentActionRequest request;
        internal GameplayActionCost cost;
        internal double upkeep, net, coverage, costPerStrength, populationShare;
        internal bool emergency;
        internal BotNavalDemand navalDemand;
        internal double localCoverage, localContribution;
        internal BotCommitmentPriority localPriority;
        internal BotLandProductionDemand operationDemand;
        internal List<string> productionPath;
        internal BotPreparationProductionDemand preparationDemand;
        internal int supplyDistance;
        internal double supplyPriority;
    }
    sealed class Pass
    {
        internal BotCountryTurnContext context;
        internal IWorldReadView world;
        internal BotStrategicAssessment strategy;
        internal BotCountryDefenseAssessment defense;
        internal WorldCountrySummary summary;
        internal CountryFinancePlan finance;
        internal WorldProductionEconomyRead economy;
        internal BotPlanningAvailability funds;
        internal double gross, maintenanceBudget, landPending, landTarget, shipTarget, emergencySpent, localBudget;
        internal int emergencyActions;
        internal readonly List<BotNavalDemand> navalDemands = new List<BotNavalDemand>();
        internal readonly List<BotLandProductionDemand> operationDemands = new List<BotLandProductionDemand>();
        internal readonly Dictionary<(string source, string target, int tier, long plan), List<string>> productionPaths
            = new Dictionary<(string, string, int, long), List<string>>();
        internal int productionSearches;
        internal readonly List<string> supplyTargets = new List<string>();
        internal readonly Dictionary<(string source, int tier), (int distance, double priority)> supplyLocations
            = new Dictionary<(string, int), (int, double)>();
        internal BotPreparationProductionDemand preparationDemand;
        internal long version;
        internal readonly HashSet<string> busy = new HashSet<string>(StringComparer.Ordinal);
        internal readonly HashSet<string> navalThreatSeas = new HashSet<string>(StringComparer.Ordinal);
        internal readonly Dictionary<string, BotProvinceDefenseAssessment> provinces = new Dictionary<string, BotProvinceDefenseAssessment>(StringComparer.Ordinal);
        internal readonly Dictionary<string, double> localNeeds = new Dictionary<string, double>(StringComparer.Ordinal);
        internal readonly Dictionary<string, BotCommitmentPriority> localPriorities = new Dictionary<string, BotCommitmentPriority>(StringComparer.Ordinal);
        internal readonly Dictionary<string, long> seaAmounts = new Dictionary<string, long>(StringComparer.Ordinal);
        internal readonly Dictionary<string, long> launchPending = new Dictionary<string, long>(StringComparer.Ordinal);
        internal readonly Dictionary<string, int> launchTiers = new Dictionary<string, int>(StringComparer.Ordinal);
        internal readonly List<BotDecisionAlternative> alternatives = new List<BotDecisionAlternative>();
        internal string landFailure = "production_no_legal_location", shipFailure = "production_no_legal_location";
        internal bool localPressure;
        internal bool LandPressure => localPressure || (strategy.Evidence.Wars > 0 && strategy.Evidence.VisibleLocalEnemyLand > 0
            && (strategy.Constraints & BotStrategicConstraint.DefensivePressure) != 0);
        internal double NetAfterPending => finance.CashAfterDebt - Math.Max(0, economy.CompletedQueueUpkeep - finance.MilitaryDue);
        internal double NavalNeed { get { double need = 0; foreach (var demand in navalDemands) need += demand.Unmet; return need; } }
        internal double CountryLandNeed => Math.Max(0, landTarget - strategy.Evidence.LandEstimate
            - (LandPressure ? 0 : strategy.Evidence.TransportedLandEstimate) - landPending);
        internal double BudgetLandNeed => Math.Max(0, maintenanceBudget - economy.CompletedQueueUpkeep)
            / Math.Max(double.Epsilon, CountryFinanceRules.UnitUpkeep(1, false));
        internal double OperationalNeed { get { double need = 0; foreach (var demand in operationDemands) need += demand.Strength; return need; } }
        internal double Need(bool ship) => ship ? NavalNeed
            : Math.Max(Math.Max(CountryLandNeed, BudgetLandNeed), localBudget + OperationalNeed);
    }

    internal void Process(BotCountryTurnContext context)
    {
        var pass = new Pass { context = context, world = context.World, strategy = context.Strategy, defense = context.Defense };
        if (owner == null || owner.armyManager == null || owner.economyManager == null || pass.strategy == null || pass.defense == null
            || pass.defense.Turn != context.Turn || pass.defense.WorldSessionId != pass.world.SessionId)
        { context.Memory.RecordWait(new BotDecisionInput { CategoryCode = "production", ActionCode = "production_pass",
            ReasonCode = "production_inputs_unavailable" }, true); return; }
        if (!ReadFinance(pass)) { Record(pass, false, "production_inputs_unavailable"); return; }
        pass.localBudget = pass.defense.ProductionNeed;
        foreach (var province in pass.defense.Provinces)
        {
            pass.provinces[province.ProvinceId] = province;
            if (province.Threats.Count > 0 && province.Unmet > 0) pass.localPressure = true;
            var boundary = pass.strategy.Evidence.Wars > 0 ? BotProvinceRole.ActiveWarContact : BotProvinceRole.PotentialHostileBoundary;
            if ((province.Roles & boundary) != 0 && (province.Roles & BotProvinceRole.ActiveRebellion) == 0)
                pass.supplyTargets.Add(province.ProvinceId);
        }
        if (pass.strategy.Evidence.Wars > 0)
            foreach (var coast in context.JointOperations.ReadStagingCoasts(context))
                if (!pass.supplyTargets.Contains(coast.Key)) pass.supplyTargets.Add(coast.Key);
        if (pass.supplyTargets.Count == 0) foreach (var province in pass.defense.Provinces)
            if ((province.Roles & BotProvinceRole.Capital) != 0
                && pass.world.TryGetProvince(province.ProvinceId, out var capital) && capital.ControllerTag == context.CountryTag)
                pass.supplyTargets.Add(province.ProvinceId);
        if (pass.supplyTargets.Count == 0) foreach (string id in pass.world.OwnedProvinceIds)
            if (pass.world.GetTopology(id)?.IsCoastal == true
                && pass.world.TryGetProvince(id, out var coast) && coast.ControllerTag == context.CountryTag) pass.supplyTargets.Add(id);
        if (pass.supplyTargets.Count == 0) foreach (string id in pass.world.OwnedProvinceIds)
            if (pass.world.TryGetProvince(id, out var fallback) && fallback.ControllerTag == context.CountryTag)
            { pass.supplyTargets.Add(id); break; }
        // Include rear staging for fallback capitals/coasts too; recruits cannot merge incompatible profiles.
        foreach (string front in new List<string>(pass.supplyTargets))
        {
            var topology = pass.world.GetTopology(front); if (topology == null) continue;
            foreach (string id in topology.LandNeighbors)
                if (!pass.supplyTargets.Contains(id) && pass.provinces.TryGetValue(id, out var rear)
                    && (rear.Roles & BotProvinceRole.ActiveRebellion) == 0
                    && pass.world.TryGetProvince(id, out var region) && region.ControllerTag == context.CountryTag)
                    pass.supplyTargets.Add(id);
        }
        foreach (var demand in pass.defense.Demands)
        { pass.localNeeds[demand.ProvinceId] = demand.RequiredRecruitStrength; pass.localPriorities[demand.ProvinceId] = demand.Priority; }

        // Görev açıkları savunma DIŞINDAKİ kuvvettir; her kabul yalnız bir göreve bağlanır.
        pass.operationDemands.AddRange(context.FrontOperations.ProductionDemands(context));
        pass.operationDemands.AddRange(context.JointOperations.ProductionDemands(context));
        pass.preparationDemand = context.WarPreparation.ProductionDemand(context);
        if (pass.preparationDemand != null)
        {
            var demand = pass.preparationDemand;
            pass.localNeeds.TryGetValue(demand.ProvinceId, out double existing);
            // Aynı asker savunma ve hazırlığa iki kez atanmaz: üretim talebi korunmuş kuvvet DIŞINDAKİ açıktır.
            pass.localNeeds[demand.ProvinceId] = existing + demand.Strength;
            pass.localBudget += demand.Strength;
            if (!pass.localPriorities.ContainsKey(demand.ProvinceId)) pass.localPriorities[demand.ProvinceId] = BotCommitmentPriority.Normal;
        }

        // Mevcut sahiplik indeksi bir kez: tier 1'in bina şartı yoktur; pending tamamlanmış kuvvet değildir.
        var pending = new List<WorldPendingProduction>();
        foreach (string id in pass.world.OwnedProvinceIds)
        {
            if (!pass.world.TryGetProvince(id, out var location)) continue;
            if (location.ControllerTag != context.CountryTag) continue;
            pass.world.CopyPendingProduction(id, pending);
            foreach (var item in pending)
            {
                if (item.Amount <= 0) continue;
                pass.busy.Add(id);
                double strength = item.Amount * (double)MilitaryTierRules.Strength(item.Tier, item.IsShip);
                if (item.IsShip)
                {
                    AddLaunchIntent(pass, item.LaunchSeaId, item.Tier, item.Amount);
                }
                else if (item.CurrentlyCompatible) pass.landPending += strength;
            }
        }
        foreach (var unit in pass.world.OwnUnits)
            if (unit.IsAtSea) pass.seaAmounts[unit.ProvinceId] = unit.Amount;
        DetermineNeed(pass);
        pass.navalDemands.AddRange(context.NavalOperations.ProductionDemands(context));
        foreach (var demand in pass.navalDemands) { pass.shipTarget += demand.Required; pass.navalThreatSeas.Add(demand.SeaId); }
        pass.version = pass.world.Version;
        if (pass.shipTarget == 0) Record(pass, true, "production_no_supported_naval_demand");
        if (pass.Need(false) <= 0) Record(pass, false, "production_no_need");
        if (pass.shipTarget > 0 && pass.Need(true) <= 0) Record(pass, true, "production_no_need");

        // Her kabul busy'ye yeni bir vilayet ekler; döngü yer, HP, para veya gerçek ihtiyaçla sonlanır.
        while (pass.busy.Count < pass.world.OwnedProvinceIds.Count)
        {
            pass.alternatives.Clear();
            Candidate land = pass.Need(false) > 0 ? Select(pass, false) : null;
            Candidate ship = pass.Need(true) > 0 ? Select(pass, true) : null;
            Candidate chosen = ship != null && (land == null || (int)ship.localPriority > (int)land.localPriority) ? ship : land ?? ship;
            if (chosen == null) break;
            // Eşzamanlı callback/dış değişim olursa eski ihtiyaçla komut sunma; bu aşamada retry sıfırdır.
            if (pass.world.Version != pass.version)
            { Record(pass, chosen.request.Ship, "production_inputs_unavailable"); return; }
            if (context.SpendingArbitrator != null && !context.SpendingArbitrator.CanProduceMilitary(context, chosen.cost.Money, chosen.emergency, chosen.cost.MovementPoints))
            {
                pass.alternatives.Clear();
                pass.alternatives.Add(new BotDecisionAlternative { candidateId = "production_arbitration", rejectionCode = "dev_emergency_defense_priority",
                    hasCost = true, cost = chosen.cost.Money });
                Record(pass, chosen.request.Ship, "production_protected_resources");
                return;
            }
            var commitments = context.Commitments;
            var key = commitments.CreateIdentity();
            var held = commitments.Acquire(key, new BotCommitmentRequest {
                kind = BotCommitmentKind.Action, lifetime = BotCommitmentLifetime.Phase,
                planId = chosen.preparationDemand?.PlanId ?? chosen.operationDemand?.PlanId ?? chosen.navalDemand?.MissionId ?? 0,
                priority = chosen.emergency ? BotCommitmentPriority.Emergency : BotCommitmentPriority.Discretionary,
                purposeCode = "basic_production", reasonCode = chosen.request.Ship ? "production_ship_selected" : "production_land_selected",
                money = chosen.cost.Money, movementPoints = chosen.cost.MovementPoints, diplomacyPoints = chosen.cost.DiplomacyPoints });
            if (!held.Success)
            {
                pass.alternatives.Clear();
                pass.alternatives.Add(new BotDecisionAlternative { candidateId = "production_commitment", rejectionCode = held.ReasonCode,
                    hasCost = true, cost = chosen.cost.Money });
                Record(pass, chosen.request.Ship, held.Failure == BotCommitmentFailure.InsufficientResources ? "production_protected_resources"
                    : held.Failure == BotCommitmentFailure.Capacity ? "production_capacity" : "production_command_rejected");
                return;
            }
            GameplayActionOutcome outcome;
            try
            {
                outcome = commitments.Execute(key, chosen.request, chosen.cost, decision: Decision(pass, chosen.request.Ship,
                    chosen.request.Ship ? "production_ship_selected" : "production_land_selected", chosen));
            }
            finally
            {
                // Execute reddinde zaten bırakılır; yalnız hâlâ Held ise bırak. Kabul kuyruğuna dokunulmaz.
                var state = commitments.Inspect(key);
                if (state.Success && state.Entry != null && state.Entry.status == BotCommitmentStatus.Held) commitments.Release(key);
            }
            if (outcome.Kind != ActionOutcomeKind.Queued && outcome.Kind != ActionOutcomeKind.Applied)
            { Record(pass, chosen.request.Ship, "production_command_rejected"); return; }
            if (context.SpendingArbitrator != null)
                context.SpendingArbitrator.RecordMilitarySpent(context.CountryTag, chosen.cost.Money);
            if (chosen.emergency) { pass.emergencyActions++; pass.emergencySpent += chosen.cost.Money; }
            pass.busy.Add(chosen.request.ProvinceId);
            double added = chosen.request.Quantity * (double)MilitaryTierRules.Strength(chosen.request.Tier, chosen.request.Ship);
            if (outcome.Kind == ActionOutcomeKind.Queued)
            {
                if (chosen.request.Ship)
                { AddLaunchIntent(pass, chosen.request.LaunchSeaId, chosen.request.Tier, chosen.request.Quantity);
                  if (chosen.navalDemand != null) { chosen.navalDemand.AcceptedPending += added;
                      chosen.navalDemand.Unmet = Math.Max(0, chosen.navalDemand.Required - chosen.navalDemand.Existing - chosen.navalDemand.AcceptedAssigned - chosen.navalDemand.AcceptedPending); } }
                else
                {
                    pass.landPending += added;
                    // Yeni kabul yalnız üretildiği yerin savunmasına katkı verir; başka yere anlık varış varsayılmaz.
                    pass.localNeeds.TryGetValue(chosen.request.ProvinceId, out double localNeed);
                    double contribution = chosen.localContribution;
                    pass.localNeeds[chosen.request.ProvinceId] = Math.Max(0, localNeed - contribution);
                    pass.localBudget = Math.Max(0, pass.localBudget - contribution);
                    if (chosen.operationDemand != null)
                    {
                        var demand = chosen.operationDemand;
                        int assigned = (int)Math.Min(demand.Quantity,
                            Math.Floor(Math.Max(0, added - contribution) / MilitaryTierRules.Strength(chosen.request.Tier, false)));
                        if (assigned > 0 && (chosen.productionPath == null || context.FrontOperations.TrackProduction(context,
                            demand, chosen.request.ProvinceId, assigned, chosen.productionPath)))
                        {
                            if (demand.PurposeCode == BotJointPolicy.Gather) context.JointOperations.ProductionAccepted(context, demand, assigned);
                            else context.FrontOperations.ProductionAccepted(context, demand, assigned);
                            demand.Quantity -= assigned;
                        }
                    }
                }
            }
            else return; // Mevcut üretim Queued'dur; gelecekte anlık model eklenirse eski kuvvet özetiyle devam etme.
            // Yalnız etkilenen ortak finans/bakım/kullanılabilirlik tekrar okunur; bütün birlik/topoloji yeniden kurulmaz.
            if (!ReadFinance(pass)) { Record(pass, chosen.request.Ship, "production_inputs_unavailable"); return; }
            pass.version = pass.world.Version;
            if (pass.Need(false) <= 0 && pass.Need(true) <= 0) return;
        }
        if (pass.Need(false) > 0) Record(pass, false, pass.landFailure);
        if (pass.Need(true) > 0) Record(pass, true, pass.shipFailure);
    }

    bool ReadFinance(Pass pass)
    {
        using var timing = owner.Performance.Measure("BotProductionPolicy.ReadFinance", pass.context.CountryTag);
        long version = pass.world.Version;
        pass.summary = pass.world.GetOwnSummary();
        pass.finance = pass.world.GetOwnFinanceProjection();
        pass.gross = pass.world.GetOwnCurrentIncome().GrossIncome;
        pass.economy = pass.world.GetOwnProductionEconomy();
        pass.funds = pass.context.Commitments.InspectAvailability();
        bool atWar = pass.strategy.Evidence.Wars > 0 || pass.context.IsPreparingForWar;
        // AoH2 recruitArmy: remaining upkeep budget / actual upkeep per recruit.
        // CashAfterDebt already includes civilian investments, debt and current maintenance.
        double sustainable = pass.finance == null ? 0 : Math.Max(0, pass.finance.MilitaryDue
            + pass.finance.CashAfterDebt - pass.gross * BotProductionTuning.IncomeMargin(atWar));
        pass.maintenanceBudget = Math.Min(sustainable, pass.gross * BotProductionTuning.MaintenanceShare(pass.context.CountryTag, atWar));
        return pass.finance != null && pass.finance.Tag == pass.context.CountryTag && pass.finance.Turn == pass.context.Turn
            && pass.funds.Failure == BotCommitmentFailure.None && Finite(pass.funds.Money) && pass.funds.Money >= 0
            && Finite(pass.finance.CashAfterDebt) && Finite(pass.economy.CompletedQueueUpkeep)
            && Finite(pass.gross) && version == pass.world.Version;
    }

    void DetermineNeed(Pass pass)
    {
        var evidence = pass.strategy.Evidence;
        // Hazırlık duruşu bir kuvvet miktarı talebi değildir. Gerçek komşu savaş kanıtı olmadan ek hedef üretmez.
        bool supportedConflict = evidence.Wars > 0 && evidence.VisibleLocalEnemyLand > 0;
        pass.landTarget = supportedConflict ? evidence.VisibleLocalEnemyLand * BotProductionTuning.ThreatCoverage : 0;

        // Deniz ihtiyacının tek üreticisi Stage 13'tür. Aynı kıyı tehdidi tekrar ulusal hedef olarak eklenmez.

    }

    Candidate Select(Pass pass, bool ship)
    {
        using var timing = owner.Performance.Measure("BotProductionPolicy.Select", pass.context.CountryTag);
        Candidate best = null;
        double need = pass.Need(ship);
        bool emergency = ship ? pass.navalThreatSeas.Count > 0 : pass.LandPressure;
        // Mali rahatlıkta acil öncelik gerekmez; dar acil istisna yalnız olağan marj karşılanamıyorsa açılır.
        emergency &= pass.NetAfterPending < pass.gross * BotProductionTuning.IncomeMargin(pass.strategy.Evidence.Wars > 0 || pass.context.IsPreparingForWar);
        if (emergency && pass.emergencyActions >= BotProductionTuning.EmergencyActionsPerPass)
        { Failure(pass, ship, "production_processing_cap", 0); return null; }
        if (pass.finance.MilitaryShortfall > 0)
        { Failure(pass, ship, "production_maintenance_pressure", 0); return null; }
        int highestTier = owner.armyManager.GetHighestProductionTier(pass.context.CountryTag, ship);
        for (int tier = 1; tier <= 3; tier++)
        {
            if (tier != highestTier) continue;
            if (!owner.economyManager.CheckUnitResearch(pass.context.CountryTag, tier, ship, out _))
            { Failure(pass, ship, "production_level_locked", tier); continue; }
            // Bina şartı olmayan kara tier 1 mevcut sahiplik indeksini; diğerleri tesis indeksini kullanır.
            var locations = pass.world.GetFacilityProvinceIds(ship ? BuildingKind.Port : BuildingKind.Headquarters);
            if (!ship && tier == 1) locations = pass.world.OwnedProvinceIds;
            if (locations.Count == 0) Failure(pass, ship, "production_level_locked", tier);
            int start = locations.Count == 0 ? 0 : (pass.context.Turn - 1) % locations.Count;
            for (int locationIndex = 0; locationIndex < locations.Count; locationIndex++)
            {
                string id = locations[(start + locationIndex) % locations.Count];
                if (pass.busy.Contains(id)) { Failure(pass, ship, "production_capacity", tier); continue; }
                if (!pass.world.TryGetProvince(id, out var province) || !province.IsLand
                    || province.OwnerTag != pass.context.CountryTag || province.ControllerTag != pass.context.CountryTag)
                { Failure(pass, ship, "production_no_legal_location", tier); continue; }
                if (!Facilities(pass.world, id, tier, ship)) { Failure(pass, ship, "production_level_locked", tier); continue; }
                if (!province.Population.HasValue) { Failure(pass, ship, "production_inputs_unavailable", tier); continue; }
                int population = province.Population.Value;
                int localBound = (int)Math.Floor(Math.Max(0, population) * BotProductionTuning.LocalPopulationFraction);
                if (localBound == 0) { Failure(pass, ship, "production_population", tier); continue; }
                if (UnsafeLandLocation(pass, id)) { Failure(pass, ship, "production_location_danger", tier); continue; }
                if (!ship)
                {
                    double localNeed = LocalNeed(pass, id, tier);
                    var preparation = pass.preparationDemand?.ProvinceId == id ? pass.preparationDemand : null;
                    double supportedNeed = Math.Max(Math.Max(pass.CountryLandNeed, pass.BudgetLandNeed), Math.Min(pass.localBudget, localNeed));
                    if (supportedNeed > 0 && (localNeed > 0 || ReadSupplyLocation(pass, id, tier).distance != int.MaxValue))
                        Consider(pass, id, null, tier, false, supportedNeed, localBound, population, emergency, ref best,
                        preparationDemand: preparation != null && preparation.Tier == tier ? preparation : null);
                    foreach (var demand in pass.operationDemands)
                    {
                        if (demand.Quantity <= 0 || demand.Tier != tier) continue;
                        List<string> path = null;
                        if (id != demand.ProvinceId)
                        {
                            var routeKey = (id, demand.ProvinceId, tier, demand.PlanId);
                            if (!pass.productionPaths.TryGetValue(routeKey, out path))
                            {
                                if (pass.productionSearches >= BotLandMovementPolicy.RouteSearches) continue;
                                pass.productionSearches++;
                                path = pass.context.FrontOperations.ReadProductionPath(pass.context, id, demand.ProvinceId, tier, demand.PlanId);
                                pass.productionPaths[routeKey] = path;
                            }
                            if (path == null) continue;
                        }
                        // Yerel koruma ve görev kuvveti ayrı miktarlardır. Ulusal hedef aynı üretimin toplam katkısıdır.
                        Consider(pass, id, null, tier, false, Math.Max(supportedNeed, localNeed + demand.Strength),
                            localBound, population, emergency, ref best, operationDemand: demand, productionPath: path);
                    }
                    continue;
                }
                var topology = pass.world.GetTopology(id); if (topology == null) continue;
                foreach (string sea in topology.SeaNeighbors)
                {
                    // Uzak limanın aynı deniz alanına eriştiği varsayılmaz; yalnız aynı/doğrudan komşu deniz.
                    var demand = RelevantDemand(pass, sea, tier); if (demand == null) continue;
                    Consider(pass, id, sea, tier, true, demand.Unmet, localBound, population, emergency, ref best, demand);
                }
            }
        }
        return best;
    }

    void Consider(Pass pass, string id, string sea, int tier, bool ship, double need, int localBound,
        int population, bool emergency, ref Candidate best, BotNavalDemand navalDemand = null, BotLandProductionDemand operationDemand = null,
        BotPreparationProductionDemand preparationDemand = null, List<string> productionPath = null)
    {
        using var timing = owner.Performance.Measure("BotProductionPolicy.Consider", pass.context.CountryTag);
        if (ship)
        {
            pass.launchPending.TryGetValue(sea, out long queued);
            pass.seaAmounts.TryGetValue(sea, out long current);
            localBound = (int)Math.Min(localBound, Math.Max(0L, int.MaxValue - current - queued));
            if (localBound == 0) { Failure(pass, true, "production_capacity", tier); return; }
        }
        var one = new RecruitmentActionRequest(pass.context.CountryTag, id, 1, tier, ship, sea);
        var first = pass.context.Evaluate(one);
        if (!first.Legal) { Failure(pass, ship, LegalReason(first.Failure), tier, first.Cost); return; }
        double strength = MilitaryTierRules.Strength(tier, ship);
        int upper = Math.Min(localBound, Math.Min(first.MaximumQuantity,
            (int)Math.Min(int.MaxValue, Math.Ceiling(need / strength))));
        if (upper < 1) { Failure(pass, ship, "production_population", tier); return; }
        // Güncel kurallarda miktarla artan fiyat/lojistik/nüfus sınırı: her adım yetkili tekliften okunur.
        // Miktar temsil sınırında bile en fazla 31 bölme adımı.
        int low = 1, high = upper;
        Candidate legal = null;
        string rejection = "production_unsustainable";
        while (low <= high)
        {
            int quantity = low + (high - low) / 2;
            var request = quantity == 1 ? one : new RecruitmentActionRequest(pass.context.CountryTag, id, quantity, tier, ship, sea);
            var quote = quantity == 1 ? first : pass.context.Evaluate(request);
            bool timely = operationDemand == null || (long)pass.context.Turn + quote.Cost.Turns
                + (productionPath == null ? 0 : productionPath.Count - 1) <= operationDemand.NeededByTurn;
            double localNeed = LocalNeed(pass, id, tier);
            bool mission = navalDemand != null || operationDemand != null || localNeed > 0;
            if (quote.Legal && timely
                && Sustainable(pass, request, quote.Cost, emergency, mission, out double upkeep, out double net, out rejection))
            {
                double coverage = Math.Min(need, quantity * strength);
                legal = new Candidate { request = request, cost = quote.Cost, upkeep = upkeep, net = net, emergency = emergency,
                    navalDemand = navalDemand, operationDemand = operationDemand, productionPath = productionPath,
                    preparationDemand = preparationDemand, coverage = coverage, costPerStrength = (quote.Cost.Money + BotProductionTuning.CostHorizonTurns * upkeep) / coverage,
                    populationShare = quantity / (double)population };
                if (!ship)
                {
                    var supply = operationDemand != null
                        ? (distance: productionPath == null ? 0 : productionPath.Count - 1,
                            priority: pass.provinces.TryGetValue(operationDemand.ProvinceId, out var destination)
                                ? BotProvinceDefenseEvaluator.FrontPriority(pass.world, destination, 0) : 0)
                        : ReadSupplyLocation(pass, id, tier);
                    legal.supplyDistance = supply.distance; legal.supplyPriority = supply.priority;
                    legal.localContribution = legal.localCoverage = Math.Min(quantity * strength, localNeed);
                    pass.localPriorities.TryGetValue(id, out legal.localPriority);
                    if (legal.localPriority == BotCommitmentPriority.Emergency
                        && pass.provinces.TryGetValue(id, out var guarded) && guarded.Threats.Count == 0)
                        legal.localPriority = BotCommitmentPriority.Normal;
                    if (operationDemand != null && quantity * strength > localNeed)
                    {
                        legal.localCoverage += Math.Min(operationDemand.Strength, quantity * strength - localNeed);
                        if ((int)legal.localPriority < (int)BotCommitmentPriority.Normal) legal.localPriority = BotCommitmentPriority.Normal;
                    }
                }
                else { legal.localCoverage = coverage; legal.localPriority = navalDemand?.Priority ?? BotCommitmentPriority.Normal; }
                low = quantity + 1;
            }
            else
            {
                if (!quote.Legal) rejection = LegalReason(quote.Failure);
                high = quantity - 1;
            }
        }
        if (legal == null) { Failure(pass, ship, rejection, tier, first.Cost); return; }
        if (best == null || Better(legal, best)) best = legal;
    }

    static bool Sustainable(Pass pass, RecruitmentActionRequest request, GameplayActionCost cost, bool emergency, bool mission,
        out double upkeep, out double net, out string reason)
    {
        // Teklifin marjinal bakımı ile nüfus tüketimli ortak lojistik senaryosunun daha tutucu olanı.
        upkeep = Math.Max(cost.MaintenanceDelta,
            pass.economy.WithAdditional(request.Quantity, request.Tier, request.Ship) - pass.economy.CompletedQueueUpkeep);
        net = pass.NetAfterPending - upkeep;
        reason = "production_unsustainable";
        if (!Finite(upkeep) || upkeep < 0 || !Finite(net) || !Finite(cost.Money)) return false;
        if (cost.Money > pass.funds.Money || cost.MovementPoints > pass.funds.MovementPoints || cost.DiplomacyPoints > pass.funds.DiplomacyPoints
            || (pass.context.SpendingArbitrator != null && !pass.context.SpendingArbitrator.CanProduceMilitary(pass.context, cost.Money, emergency, cost.MovementPoints)))
        { reason = "production_protected_resources"; return false; }
        if (!emergency) return (mission || pass.economy.CompletedQueueUpkeep + upkeep <= pass.maintenanceBudget)
            && pass.finance.CashAfterDebt >= 0 && net >= pass.gross * BotProductionTuning.IncomeMargin(pass.strategy.Evidence.Wars > 0 || pass.context.IsPreparingForWar);
        double ceiling = (request.Ship ? BotProductionTuning.EmergencyPurchaseEquivalentShips : BotProductionTuning.EmergencyPurchaseEquivalentTroops)
            * (double)MilitaryTierRules.UnitCost(1, request.Ship);
        return pass.emergencySpent + cost.Money <= ceiling
            && pass.funds.Money - cost.Money >= BotProductionTuning.EmergencyRunwayTurns * Math.Max(0, -net);
    }

    static bool Better(Candidate candidate, Candidate current)
    {
        // Açık sözlüksel sıra; gizli ağırlıklı toplam yok. Acilde önce erken tamamlanma.
        if (candidate.emergency && candidate.cost.Turns != current.cost.Turns) return candidate.cost.Turns < current.cost.Turns;
        if (candidate.request.Ship && candidate.localPriority != current.localPriority)
            return (int)candidate.localPriority > (int)current.localPriority;
        bool urgent = candidate.localCoverage > 0 && candidate.localPriority == BotCommitmentPriority.Emergency;
        bool currentUrgent = current.localCoverage > 0 && current.localPriority == BotCommitmentPriority.Emergency;
        if (urgent != currentUrgent) return urgent;
        if (candidate.supplyDistance / 4 != current.supplyDistance / 4)
            return candidate.supplyDistance / 4 < current.supplyDistance / 4;
        if (candidate.coverage != current.coverage) return candidate.coverage > current.coverage;
        if (candidate.supplyDistance != current.supplyDistance) return candidate.supplyDistance < current.supplyDistance;
        if (candidate.supplyPriority != current.supplyPriority) return candidate.supplyPriority > current.supplyPriority;
        if (candidate.localCoverage != current.localCoverage) return candidate.localCoverage > current.localCoverage;
        if (candidate.costPerStrength != current.costPerStrength) return candidate.costPerStrength < current.costPerStrength;
        if (candidate.cost.Turns != current.cost.Turns) return candidate.cost.Turns < current.cost.Turns;
        if (candidate.populationShare != current.populationShare) return candidate.populationShare < current.populationShare;
        int order = string.CompareOrdinal(candidate.request.ProvinceId, current.request.ProvinceId);
        if (order != 0) return order < 0;
        if (candidate.request.Tier != current.request.Tier) return candidate.request.Tier < current.request.Tier;
        return string.CompareOrdinal(candidate.request.LaunchSeaId, current.request.LaunchSeaId) < 0;
    }

    (int distance, double priority) ReadSupplyLocation(Pass pass, string source, int tier)
    {
        if (pass.supplyLocations.TryGetValue((source, tier), out var cached)) return cached;
        var result = (distance: int.MaxValue, priority: double.MinValue);
        foreach (string target in pass.supplyTargets) if (target == source)
        { result = (0, BotProvinceDefenseEvaluator.FrontPriority(pass.world, pass.provinces[target], 0)); break; }
        if (result.distance != 0)
        {
            var paths = pass.context.FrontOperations.ReadRegionalProductionPaths(pass.context, source, pass.supplyTargets, tier);
            foreach (var path in paths)
            {
                int distance = path.Value.Count - 1;
                double priority = BotProvinceDefenseEvaluator.FrontPriority(pass.world, pass.provinces[path.Key], 0);
                if (distance < result.distance || distance == result.distance && priority > result.priority) result = (distance, priority);
            }
        }
        pass.supplyLocations[(source, tier)] = result; return result;
    }

    static bool Facilities(IWorldReadView world, string id, int tier, bool ship)
    {
        foreach (var kind in Requirements)
        {
            int required = MilitaryTierRules.RequiredLevel(tier, ship, kind);
            if (required > 0 && (!world.TryGetBuilding(id, kind, out var building) || building.CompletedLevel < required)) return false;
        }
        return true;
    }
    static double LocalNeed(Pass pass, string id, int tier)
    {
        pass.localNeeds.TryGetValue(id, out double need);
        if (pass.preparationDemand?.ProvinceId == id && pass.preparationDemand.Tier != tier)
            need = Math.Max(0, need - pass.preparationDemand.Strength);
        return Math.Min(pass.localBudget, need);
    }
    static BotNavalDemand RelevantDemand(Pass pass, string sea, int tier)
    {
        foreach (var demand in pass.navalDemands)
            if (demand.Turn == pass.context.Turn && demand.ExpiresAfterTurn >= pass.context.Turn && demand.Unmet > 0
                && tier >= demand.MinimumTier && BotNavalOperations.CompatibleArea(pass.world, sea, demand.SeaId)) return demand;
        return null;
    }
    static void AddLaunchIntent(Pass pass, string sea, int tier, int quantity)
    {
        if (string.IsNullOrEmpty(sea)) return;
        pass.launchPending.TryGetValue(sea, out long pending);
        pass.launchPending[sea] = pending + quantity;
        if (pass.launchTiers.TryGetValue(sea, out int previous) && previous != tier) pass.launchTiers[sea] = 0;
        else pass.launchTiers[sea] = tier;
    }
    static bool UnsafeLandLocation(Pass pass, string id)
    {
        if (!pass.provinces.TryGetValue(id, out var province)) return true;
        if ((province.Uncertainty & BotDefenseUncertainty.InputsUnavailable) != 0) return true;
        foreach (var threat in province.Threats) if (threat.Unit.ProvinceId == id) return true;
        return false;
    }
    static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    static string LegalReason(ActionFailure failure)
    {
        switch (failure)
        {
            case ActionFailure.InvalidQuantity: return "production_population";
            case ActionFailure.InsufficientTreasury:
            case ActionFailure.InsufficientMovementPoints:
            case ActionFailure.InsufficientDiplomacyPoints: return "production_protected_resources";
            case ActionFailure.PendingOrderConflict: return "production_capacity";
            default: return "production_no_legal_location";
        }
    }
    static void Failure(Pass pass, bool ship, string reason, int tier, GameplayActionCost? cost = null)
    {
        // Daha sonra kilitli üst seviye görmek, uygun alt seviyenin gerçek mali ret nedenini örtmez.
        if (ship) { if (FailurePriority(reason) > FailurePriority(pass.shipFailure)) pass.shipFailure = reason; }
        else if (FailurePriority(reason) > FailurePriority(pass.landFailure)) pass.landFailure = reason;
        foreach (var previous in pass.alternatives) if (previous.rejectionCode == reason) return;
        if (pass.alternatives.Count >= BotMemoryLimits.Alternatives) return;
        pass.alternatives.Add(new BotDecisionAlternative { candidateId = (ship ? "ship_tier_" : "land_tier_") + tier,
            rejectionCode = reason, hasCost = cost.HasValue, cost = cost?.Money ?? 0 });
    }
    static int FailurePriority(string reason)
    {
        switch (reason)
        {
            case "production_inputs_unavailable": return 9;
            case "production_maintenance_pressure": return 8;
            case "production_processing_cap": return 7;
            case "production_protected_resources": return 6;
            case "production_unsustainable": return 5;
            case "production_population": return 4;
            case "production_capacity": return 3;
            case "production_location_danger": return 2;
            case "production_level_locked": return 1;
            default: return 0;
        }
    }
    static BotDecisionInput Decision(Pass pass, bool ship, string reason, Candidate chosen = null)
    {
        return new BotDecisionInput { CategoryCode = "production", ActionCode = ship ? "basic_ship_production" : "basic_land_production",
            ReasonCode = reason, PlanId = chosen?.preparationDemand?.PlanId ?? chosen?.operationDemand?.PlanId ?? chosen?.navalDemand?.MissionId ?? 0,
            SourceId = chosen?.request.ProvinceId, TargetId = chosen?.request.LaunchSeaId ?? chosen?.operationDemand?.ProvinceId,
            Alternatives = pass.alternatives,
            Production = new BotProductionDecisionSummary { posture = pass.strategy.Posture, ship = ship, emergency = chosen?.emergency ?? false,
                tier = chosen?.request.Tier ?? 0, quantity = chosen?.request.Quantity ?? 0, minimumTurns = chosen?.cost.Turns ?? 0,
                need = pass.Need(ship), incrementalUpkeep = chosen?.upkeep ?? 0, quotedUpkeep = chosen?.cost.MaintenanceDelta ?? 0,
                projectedNet = chosen?.net ?? (pass.finance == null ? 0 : pass.NetAfterPending),
                gross = pass.gross, net = pass.finance?.CashAfterDebt ?? 0, actualUpkeep = pass.economy.ActualUpkeep,
                pendingUpkeep = Math.Max(0, pass.economy.CompletedQueueUpkeep - pass.economy.ActualUpkeep),
                planningMoney = pass.funds.Money, unavailableMoney = Math.Max(0, pass.summary.Treasury - pass.funds.Money),
                protectedMoney = pass.funds.ProtectedMoney, outstandingMoney = pass.funds.ActionMoney,
                knownPayments = pass.finance.MilitaryPaid + pass.finance.PeacePayment + pass.finance.PopulationInvestment
                    + pass.finance.BureaucracyExpense + pass.finance.Income.BuildingUpkeep + pass.finance.ResearchPaid
                    + pass.finance.EconomicInvestmentPaid + pass.finance.DebtRepayment,
                immediateCashDeficit = Math.Max(0, -pass.finance.CashAfterDebt) } };
    }
    static void Record(Pass pass, bool ship, string reason)
    {
        // Hazır olmayan/sonlu olmayan girdiyi sayısal tanılamaya kopyalama; gerekçe yine kaydedilebilir.
        var input = reason == "production_inputs_unavailable"
            ? new BotDecisionInput { CategoryCode = "production", ActionCode = ship ? "basic_ship_production" : "basic_land_production", ReasonCode = reason }
            : Decision(pass, ship, reason);
        pass.context.Memory.RecordWait(input, true);
    }
}
