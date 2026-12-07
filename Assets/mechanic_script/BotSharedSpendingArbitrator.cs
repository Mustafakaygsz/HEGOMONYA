using System;
using System.Collections.Generic;

/// <summary>
/// Aşama 8 askerî üretimi ile Aşama 16 gelişim harcamaları arasında
/// ortak bütçe tahkimatını, harcama zarflarını ve kriz (distress) yönetimini sağlar.
/// Tek sahibi BotTurnLifecycle'dır.
/// </summary>
internal sealed class BotSharedSpendingArbitrator
{
    readonly TurnManager owner;
    readonly Dictionary<string, BotSpendingEnvelope> envelopes = new Dictionary<string, BotSpendingEnvelope>(StringComparer.Ordinal);
    readonly Dictionary<string, (int turn, double production, double support, double sea)> movementReserves
        = new Dictionary<string, (int, double, double, double)>(StringComparer.Ordinal);

    internal BotSharedSpendingArbitrator(TurnManager owner)
    {
        this.owner = owner;
    }

    internal void Clear()
    {
        envelopes.Clear();
        movementReserves.Clear();
    }

    internal void InvalidateForWar(string country)
    {
        // Rebuild allowances from remaining real resources; accepted spending stays paid.
        envelopes.Remove(country);
        movementReserves.Remove(country);
    }

    internal void Detach()
    {
        envelopes.Clear();
        movementReserves.Clear();
    }

    internal BotSpendingEnvelope GetEnvelope(BotCountryTurnContext context)
    {
        if (context == null || string.IsNullOrEmpty(context.CountryTag)) return null;
        if (envelopes.TryGetValue(context.CountryTag, out var existing) && existing.turn == context.Turn)
            return existing;

        var envelope = CreateEnvelope(context);
        envelopes[context.CountryTag] = envelope;
        return envelope;
    }

    internal void PrepareMilitaryBudget(BotCountryTurnContext context, BotDevelopmentEconomyContext economy)
    {
        var envelope = GetEnvelope(context);
        if (envelope == null || envelope.militaryBudgetPrepared) return;
        if (envelope.distressActive && economy != null) TryMitigateDistress(context, economy, out _);
        // Mevcut kriz kararını askerî fazlardan önce uygula; daha sonra aynı tur ikinci kez kısma.
        envelope = CreateEnvelope(context);
        envelope.militaryBudgetPrepared = true;
        envelopes[context.CountryTag] = envelope;
    }

    BotSpendingEnvelope CreateEnvelope(BotCountryTurnContext context)
    {
        var availability = context.Commitments.InspectAvailability();
        double planningMoney = availability.Money;
        var strategy = context.Strategy;
        var defense = context.Defense;
        var posture = strategy?.Posture ?? BotStrategicPosture.Development;
        int warCount = (strategy?.Evidence?.Wars ?? 0) + (context.IsPreparingForWar ? 1 : 0);

        // Finansal durum ve kriz (distress) tespiti
        bool distress = false;
        var finance = owner?.economyManager?.GetCountryFinancePlan(context.CountryTag);
        if (finance != null)
        {
            double net = finance.CashAfterDebt - Math.Max(0, context.World.GetOwnProductionEconomy().CompletedQueueUpkeep - finance.MilitaryDue);
            double treasury = owner.economyManager.GetTreasury(context.CountryTag);
            double burn = -net;
            double runway = burn > 1e-6 ? treasury / burn : 1e9;
            if (finance.MilitaryShortfall > 1e-6 || treasury < 0
                || (net < 0 && (runway < BotProductionTuning.EmergencyRunwayTurns || treasury < 5.0)))
            {
                distress = true;
            }
        }

        // Acil savunma payı hesabı (C++ siegeEarmark benzeri: aktif savaş tehdidi veya savunma baskısı altında)
        double emergencyEarmark = 0;
        bool hasWarDefensivePressure = (warCount > 0 && ((defense != null && defense.ProductionNeed > 0)
            || strategy?.Evidence?.VisibleLocalEnemyLand > 0
            || strategy?.Evidence?.VisibleLocalEnemyNavy > 0))
            || (strategy != null && (strategy.Constraints & BotStrategicConstraint.DefensivePressure) != 0);

        if (hasWarDefensivePressure)
        {
            float unitCost = MilitaryTierRules.UnitCost(1, false);
            double minEmergency = BotProductionTuning.EmergencyPurchaseEquivalentTroops * unitCost;
            double defenseTarget = defense != null ? defense.ProductionNeed * unitCost : minEmergency;
            emergencyEarmark = Math.Min(planningMoney, Math.Max(minEmergency, defenseTarget));
        }

        bool hasActiveChain = false;
        var plans = context.Memory?.ReadPlans();
        if (plans != null)
        {
            foreach (var p in plans)
            {
                if (p.status == BotPlanStatus.Active && p.development != null && p.development.isUnitUnlockChain)
                {
                    hasActiveChain = true;
                    break;
                }
            }
        }

        // Gelişim payı koruması (Barış, Gelişim, Toparlanma ve Hazırlık durumlarında rutin asker alımının gelişimi tıkamasını önler)
        double developmentEarmark = 0;
        if (warCount == 0 && !hasWarDefensivePressure && !distress && planningMoney > 0)
        {
            bool hasPeacetimeGarrisonNeed = defense != null && defense.ProductionNeed > 0;
            double share;
            switch (posture)
            {
                case BotStrategicPosture.Development:
                    share = hasPeacetimeGarrisonNeed ? 0.40 : BotDevelopmentTuning.MaxPeacetimeDevelopmentShare;
                    break;
                case BotStrategicPosture.Recovery:
                    share = 0.45;
                    break;
                case BotStrategicPosture.WarPreparation:
                    share = hasActiveChain ? 0.45 : 0.35;
                    break;
                case BotStrategicPosture.OffensiveOperations:
                    share = warCount > 0 ? (hasActiveChain ? 0.20 : 0.10) : 0.25;
                    break;
                case BotStrategicPosture.PeaceSeeking:
                    share = warCount > 0 ? 0.05 : 0.25;
                    break;
                case BotStrategicPosture.Defense:
                    share = warCount > 0 ? 0.0 : 0.15;
                    break;
                default:
                    share = 0.35;
                    break;
            }

            developmentEarmark = planningMoney * share;
        }

        return new BotSpendingEnvelope
        {
            countryTag = context.CountryTag,
            turn = context.Turn,
            planningMoney = planningMoney,
            emergencyDefenseEarmark = emergencyEarmark,
            developmentEarmark = developmentEarmark,
            militarySpent = 0,
            developmentSpent = 0,
            distressActive = distress,
            posture = posture
        };
    }

    internal bool CanProduceMilitary(BotCountryTurnContext context, double cost, bool emergency, float movementPoints = 0)
    {
        var env = GetEnvelope(context);
        if (env == null) return false;
        double envAvailable = env.AvailableForMilitary(emergency);
        double unspentDevReserve = emergency ? 0.0 : Math.Max(0.0, env.developmentEarmark - env.developmentSpent);
        double liveAvailable = Math.Max(0.0, context.Commitments.InspectAvailability().Money - unspentDevReserve);
        double available = Math.Min(envAvailable, liveAvailable);
        return cost <= available + 1e-6 && (emergency || context.Strategy?.Evidence.Wars > 0 || context.IsPreparingForWar
            || context.Commitments.InspectAvailability().MovementPoints + 1e-6 >= movementPoints + env.developmentMovementReserve);
    }

    internal bool CanSpendMilitaryMovement(BotCountryTurnContext context, double cost, bool alreadyReserved)
    {
        if (cost <= 0 || context.Strategy == null) return true;
        double available = context.Commitments.InspectAvailability().MovementPoints + (alreadyReserved ? cost : 0);
        // Hazır taşıma/filo hareketi, henüz üretilmemiş birliklerin puan payını beklemez.
        if (context.PhaseId == "joint_execution" || context.PhaseId == "basic_naval") return available + 1e-6 >= cost;
        if (context.Strategy.Evidence.Wars <= 0 && !context.IsPreparingForWar)
            return available + 1e-6 >= cost + GetEnvelope(context).developmentMovementReserve;
        if (!movementReserves.TryGetValue(context.CountryTag, out var reserve) || reserve.turn != context.Turn)
        {
            double productionWork = RecruitmentPointDemand(context, out double minimumProduction);
            MovementPointDemand(context, out double attackWork, out double supportWork, out double minimumSupport);
            double sea = MinimumTransportStep(context);
            minimumSupport = Math.Max(minimumSupport, sea); supportWork = Math.Max(supportWork, sea);
            // AoH2 budgets movement against ready fronts before recruitment. Allocate by
            // actual ready work here, so one basic recruit/one move does not starve a large country.
            double production = minimumProduction, support = minimumSupport;
            if (available < cost + production + support) support = 0;
            if (available < cost + production) production = 0;
            double extra = Math.Max(0, available - cost - production - support);
            double productionExtra = production > 0 ? Math.Max(0, productionWork - production) : 0;
            double supportExtra = support > 0 ? Math.Max(0, supportWork - support) : 0;
            double remainingWork = Math.Max(0, attackWork - cost) + productionExtra + supportExtra;
            if (remainingWork > 0)
            {
                double fraction = Math.Min(1, extra / remainingWork);
                production += productionExtra * fraction; support += supportExtra * fraction;
            }
            reserve = (context.Turn, production, support, Math.Min(sea, support)); movementReserves[context.CountryTag] = reserve;
        }
        double held = reserve.production + (context.PhaseId == "legal_land_attack" ? reserve.support : reserve.sea);
        return available + 1e-6 >= cost + held;
    }

    double MinimumTransportStep(BotCountryTurnContext context)
    {
        double minimum = 0;
        foreach (var unit in context.World.OwnUnits)
        {
            if (!unit.IsAtSea || !unit.IsTransport || unit.Amount <= 0) continue;
            var topology = context.World.GetTopology(unit.ProvinceId); if (topology == null) continue;
            foreach (string next in topology.Neighbors)
            {
                var destination = context.World.GetTopology(next); if (destination == null) continue;
                var kind = destination.IsSea ? ArmyActionKind.SeaMovement : ArmyActionKind.Disembark;
                if (destination.IsLand && context.World.TryGetProvince(next, out var province)
                    && province.ControllerTag != context.CountryTag && context.World.GetRelationship(province.ControllerTag).AtWar)
                    kind = ArmyActionKind.LandingAttack;
                var quote = context.Evaluate(new ArmyActionRequest(context.CountryTag, unit.ProvinceId, next, 1,
                    unit.Tier, kind, unit.ExperienceTier, true));
                if (quote.Legal && quote.Cost.MovementPoints > 0)
                    minimum = minimum == 0 ? quote.Cost.MovementPoints : Math.Min(minimum, quote.Cost.MovementPoints);
            }
        }
        return minimum;
    }

    double RecruitmentPointDemand(BotCountryTurnContext context, out double minimum)
    {
        minimum = 0;
        var finance = context.World.GetOwnFinanceProjection(); var economy = context.World.GetOwnProductionEconomy();
        if (finance == null || finance.MilitaryShortfall > 0) return 0;
        double net = finance.CashAfterDebt - Math.Max(0, economy.CompletedQueueUpkeep - finance.MilitaryDue);
        if (net <= 0) return 0;
        double money = Math.Min(context.Commitments.InspectAvailability().Money, GetEnvelope(context).AvailableForMilitary(false));
        var jobs = new List<(int quantity, int tier, double price, float points)>();
        foreach (string id in context.World.OwnedProvinceIds)
        {
            var pending = new List<WorldPendingProduction>(); context.World.CopyPendingProduction(id, pending);
            if (pending.Count > 0) continue;
            GameplayActionValidation best = null; int selectedTier = 0; double output = 0;
            for (int tier = 1; tier <= 3; tier++)
            {
                var quote = context.Evaluate(new RecruitmentActionRequest(context.CountryTag, id, 1, tier, false));
                if (!quote.Legal || quote.MaximumQuantity <= 0 || quote.Cost.Money <= 0) continue;
                double strength = quote.MaximumQuantity * (double)MilitaryTierRules.Strength(tier, false);
                if (best == null || strength > output) { best = quote; selectedTier = tier; output = strength; }
            }
            if (best != null) jobs.Add((best.MaximumQuantity, selectedTier, best.Cost.Money, best.Cost.MovementPoints));
        }
        jobs.Sort((a, b) => { int n = (b.quantity * (double)MilitaryTierRules.Strength(b.tier, false))
                .CompareTo(a.quantity * (double)MilitaryTierRules.Strength(a.tier, false));
            return n != 0 ? n : a.points.CompareTo(b.points); });
        double points = 0, addedBase = 0; long added = 0;
        foreach (var job in jobs)
        {
            int low = 1, high = (int)Math.Min(job.quantity, Math.Floor(Math.Max(0, money) / job.price)), quantity = 0;
            while (low <= high)
            {
                int mid = low + (high - low) / 2;
                double totalUpkeep = (economy.BaseCostWithPending + addedBase + mid * CountryFinanceRules.UnitUpkeep(job.tier, false))
                    * CountryFinanceRules.Logistics(Math.Max(0, economy.PopulationAfterPending - added - mid), economy.ForceWithPending + added + mid);
                if (totalUpkeep - economy.CompletedQueueUpkeep <= net) { quantity = mid; low = mid + 1; }
                else high = mid - 1;
            }
            if (quantity < 1) continue;
            if (minimum == 0) minimum = job.points;
            else minimum = Math.Max(minimum, job.points);
            points += job.points; money -= quantity * job.price;
            added += quantity; addedBase += quantity * CountryFinanceRules.UnitUpkeep(job.tier, false);
        }
        return points;
    }

    void MovementPointDemand(BotCountryTurnContext context, out double attacks, out double support, out double minimumSupport)
    {
        attacks = support = minimumSupport = 0;
        if (owner?.armyManager == null || context.Defense == null) return;
        var defenseByProvince = new Dictionary<string, BotProvinceDefenseAssessment>(StringComparer.Ordinal);
        foreach (var province in context.Defense.Provinces) defenseByProvince[province.ProvinceId] = province;
        foreach (var unit in context.World.OwnUnits)
        {
            if (unit.IsAtSea || unit.Amount <= 0 || !defenseByProvince.TryGetValue(unit.ProvinceId, out var province)) continue;
            var topology = context.World.GetTopology(unit.ProvinceId);
            if (topology == null) continue;
            if ((province.Roles & BotProvinceRole.ActiveWarContact) != 0)
            {
                if (context.FrontOperations.OwnsSource(context.CountryTag, unit.ProvinceId)) continue;
                foreach (string next in topology.LandNeighbors)
                {
                    if (!context.World.GetUnitsAt(next).IsComplete) continue;
                    int free = owner.armyManager.GetAvailableTroopsForProfile(unit.ProvinceId, context.CountryTag, unit.Tier, unit.ExperienceTier)
                        - BotProvinceDefenseEvaluator.ProtectionExcludingTarget(owner, context.World, province, unit, next);
                    if (free < 1) continue;
                    var quote = owner.armyManager.GetLandAttackPreview(new ArmyActionRequest(context.CountryTag, unit.ProvinceId, next,
                        free, unit.Tier, ArmyActionKind.LandAttack, unit.ExperienceTier, unit.IsTransport), out var preview);
                    if (quote.Legal && preview != null && preview.Estimate.attackerWon
                        && preview.Estimate.attackerSurvivors > 0) attacks += quote.Cost.MovementPoints;
                }
                continue;
            }
            if (province.ReleasableQuantity <= 0) continue;
            GameplayActionValidation move = null;
            foreach (string next in topology.LandNeighbors)
            {
                var quote = context.Evaluate(new ArmyActionRequest(context.CountryTag, unit.ProvinceId, next, 1, unit.Tier, ArmyActionKind.LandMovement, unit.ExperienceTier, unit.IsTransport));
                if (quote.Legal) { move = quote; break; }
            }
            if (move == null) foreach (string next in topology.SeaNeighbors)
            {
                var quote = context.Evaluate(new ArmyActionRequest(context.CountryTag, unit.ProvinceId, next, 1, unit.Tier, ArmyActionKind.Embark, unit.ExperienceTier, unit.IsTransport));
                if (quote.Legal) { move = quote; break; }
            }
            if (move == null) continue;
            support += move.Cost.MovementPoints;
            minimumSupport = minimumSupport == 0 ? move.Cost.MovementPoints : Math.Min(minimumSupport, move.Cost.MovementPoints);
        }
    }

    internal void RecordMilitarySpent(string countryTag, double cost)
    {
        if (string.IsNullOrEmpty(countryTag) || cost <= 0) return;
        if (envelopes.TryGetValue(countryTag, out var env))
        {
            env.militarySpent += cost;
        }
    }

    internal bool CanSpendOnDevelopment(BotCountryTurnContext context, double cost, bool emergencyCastle)
    {
        var env = GetEnvelope(context);
        if (env == null) return false;
        double envAvailable = env.AvailableForDevelopment(emergencyCastle);
        double unspentDefReserve = emergencyCastle ? 0.0 : Math.Max(0.0, env.emergencyDefenseEarmark - env.militarySpent);
        double liveAvailable = Math.Max(0.0, context.Commitments.InspectAvailability().Money - unspentDefReserve);
        double available = Math.Min(envAvailable, liveAvailable);
        return cost <= available + 1e-6;
    }

    internal void RecordDevelopmentSpent(string countryTag, double cost)
    {
        if (string.IsNullOrEmpty(countryTag) || cost <= 0) return;
        if (envelopes.TryGetValue(countryTag, out var env))
        {
            env.developmentSpent += cost;
        }
    }

    /// <summary>
    /// Kriz (distress) durumunda ihtiyari bütçe sürgülerini (önce nüfus, ardından AR-GE; C++ austerityResearchLast uyumlu)
    /// yetkili komut ve Stage 5/6 karar kaydı aracılığıyla kısarak bütçe dengesini sağlar. Asker veya gemi dağıtmaz.
    /// </summary>
    internal bool TryMitigateDistress(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx, out string mitigationCode)
    {
        mitigationCode = null;
        if (context == null || owner?.economyManager == null || econCtx == null) return false;
        var env = GetEnvelope(context);
        if (env == null || !env.distressActive) return false;

        var budget = owner.economyManager.GetManagementBudget(context.CountryTag);
        var finance = owner.economyManager.GetCountryFinancePlan(context.CountryTag);
        bool severeCrash = econCtx.treasury < 0 || (finance != null && finance.MilitaryShortfall > 1e-6)
            || (econCtx.netIncome < 0 && econCtx.treasury + econCtx.netIncome < 0);

        // 1. Önce nüfus yatırım oranını kıs (CountryFinanceRules'ta nüfus ödemesi bürokrasi/bina/AR-GE'den önce çekilir)
        double currentPopRate = budget.populationRate;
        if (currentPopRate > 0.01)
        {
            double cut = severeCrash ? currentPopRate : BotDevelopmentTuning.DistressPopulationCut;
            double newRate = Math.Max(0.0, currentPopRate - cut);
            if (ExecuteDistressSliderCut(context, econCtx, InvestmentActionKind.Population,
                BotDevelopmentActionKind.ChangePopulationInvestment, currentPopRate, newRate, "dev_population_trimmed"))
            {
                econCtx.currentPopulationRate = newRate;
                mitigationCode = "dev_population_trimmed";
                return true;
            }
        }

        // 2. Nüfus sürgüsü sıfırsa veya yeterli değilse AR-GE oranını kıs (C++ austerityResearchLast mantığı)
        double currentResearchRate = budget.researchRate;
        if (currentResearchRate > 0.01)
        {
            double cut = severeCrash ? currentResearchRate : BotDevelopmentTuning.DistressResearchCut;
            double newRate = Math.Max(0.0, currentResearchRate - cut);
            if (ExecuteDistressSliderCut(context, econCtx, InvestmentActionKind.Research,
                BotDevelopmentActionKind.ChangeResearchFunding, currentResearchRate, newRate, "dev_research_trimmed"))
            {
                econCtx.currentResearchRate = newRate;
                mitigationCode = "dev_research_trimmed";
                return true;
            }
        }

        mitigationCode = "dev_distress_active";
        return false;
    }

    bool ExecuteDistressSliderCut(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx,
        InvestmentActionKind investmentKind, BotDevelopmentActionKind devKind, double currentRate, double targetRate, string reasonCode)
    {
        var req = new InvestmentActionRequest(context.CountryTag, investmentKind, targetRate);
        var quote = context.Evaluate(req);
        if (!quote.Legal) return false;

        var commitments = context.Commitments;
        var key = commitments.CreateIdentity();
        var held = commitments.Acquire(key, new BotCommitmentRequest
        {
            kind = BotCommitmentKind.Action,
            lifetime = BotCommitmentLifetime.Phase,
            planId = 0,
            priority = BotCommitmentPriority.Emergency,
            purposeCode = "development",
            reasonCode = reasonCode,
            money = quote.Cost.Money,
            movementPoints = quote.Cost.MovementPoints,
            diplomacyPoints = quote.Cost.DiplomacyPoints
        });
        if (!held.Success) return false;

        var summary = new BotDevelopmentDecisionSummary
        {
            posture = econCtx.posture,
            actionKind = devKind,
            currentRate = currentRate,
            targetRate = targetRate,
            immediateCost = quote.Cost.Money,
            maintenanceDelta = quote.Cost.MaintenanceDelta,
            deferredCost = quote.Cost.DeferredMoney,
            gross = econCtx.grossIncome,
            net = econCtx.netIncome,
            treasury = econCtx.treasury,
            planningMoney = econCtx.planningMoney,
            protectedMoney = econCtx.protectedMoney,
            score = 95.0,
            paybackTurns = 0,
            financialDistressActive = true,
            emergencyDefenseFundProtected = context.SpendingArbitrator?.GetEnvelope(context)?.emergencyDefenseEarmark > 0,
            unlockChainPurpose = "distress_austerity"
        };

        var decisionInput = new BotDecisionInput
        {
            CategoryCode = "development",
            ActionCode = devKind.ToString(),
            ReasonCode = reasonCode,
            Development = summary
        };

        GameplayActionOutcome outcome;
        try
        {
            outcome = commitments.Execute(key, req, quote.Cost, decision: decisionInput);
        }
        finally
        {
            var state = commitments.Inspect(key);
            if (state.Success && state.Entry != null && state.Entry.status == BotCommitmentStatus.Held)
                commitments.Release(key);
        }

        return outcome.Kind == ActionOutcomeKind.Applied || outcome.Kind == ActionOutcomeKind.Queued;
    }
}
