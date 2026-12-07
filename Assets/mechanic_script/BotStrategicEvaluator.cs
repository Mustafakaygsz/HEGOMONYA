using System;
using System.Collections.Generic;

// Tek sahibi BotTurnLifecycle. Yalnız olgu okur, Aşama 5 sürekliliği yazar; oyun emri/tahsis üretmez.
internal sealed class BotStrategicEvaluator
{
    readonly TurnManager owner;
    readonly BotMemoryStore memory;
    readonly BotCommitmentLedger commitments;
    readonly Dictionary<string, HashSet<string>> watchers = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
    readonly Dictionary<string, HashSet<string>> watchedByCountry = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
    bool attached;
    Build observedBuildings;

    internal BotStrategicEvaluator(TurnManager owner, BotMemoryStore memory, BotCommitmentLedger commitments)
    { this.owner = owner; this.memory = memory; this.commitments = commitments; }
    void Attach()
    {
        if (attached) return;
        FinanceWorldRevision.ProvinceStateChanged += ProvinceChanged;
        FinanceWorldRevision.ProvinceTerritoryChanged += ProvinceChanged;
        EconomyManager.OnTreasuryChanged += TreasuryChanged;
        WarManager.OnWarStateChanged += WarChanged;
        observedBuildings = Build.Instance;
        if (observedBuildings != null) observedBuildings.ProvinceChanged += ProvinceChanged;
        attached = true;
    }
    internal void Detach()
    {
        if (attached)
        {
            FinanceWorldRevision.ProvinceStateChanged -= ProvinceChanged;
            FinanceWorldRevision.ProvinceTerritoryChanged -= ProvinceChanged;
            EconomyManager.OnTreasuryChanged -= TreasuryChanged;
            WarManager.OnWarStateChanged -= WarChanged;
            if (observedBuildings != null) observedBuildings.ProvinceChanged -= ProvinceChanged;
        }
        observedBuildings = null; attached = false; watchers.Clear(); watchedByCountry.Clear(); memory.ClearAssessments();
    }
    void ProvinceChanged(string id)
    {
        // Olayda değerlendirme/harita taraması yok; tekrarlar ülke başına tek dirty bayrağında birleşir.
        if (id == null) { foreach (string tag in memory.StrategicCountries()) memory.MarkStrategyDirty(tag); return; }
        if (id != null && watchers.TryGetValue(id, out var tags)) foreach (string tag in tags) memory.MarkStrategyDirty(tag);
    }
    void WarChanged(string first, string second) { memory.MarkStrategyDirty(first); memory.MarkStrategyDirty(second); }
    void TreasuryChanged(string tag, float unused) => memory.MarkStrategyDirty(tag);
    void Watch(string tag, HashSet<string> ids)
    {
        if (watchedByCountry.TryGetValue(tag, out var old)) foreach (string id in old)
        {
            var tags = watchers[id]; tags.Remove(tag); if (tags.Count == 0) watchers.Remove(id);
        }
        watchedByCountry[tag] = ids;
        foreach (string id in ids)
        {
            if (!watchers.TryGetValue(id, out var tags)) watchers.Add(id, tags = new HashSet<string>(StringComparer.Ordinal));
            tags.Add(tag);
        }
    }
    internal BotStrategicAssessment Assess(string tag, bool countryBoundary = false)
    {
        if (!owner.WorldRead.IsReady || commitments.IsExecuting) return null;
        var world = owner.WorldRead.CreateView(tag, () => owner.WorldRead.IsReady && !commitments.IsExecuting);
        if (!world.TryGetCountry(tag, out var identity) || !identity.IsActive || identity.IsHuman)
        { memory.SuspendStrategy(tag); Watch(tag, new HashSet<string>(StringComparer.Ordinal)); return null; }
        Attach();
        var state = memory.StrategicMemory(tag);
        var cached = memory.ReadAssessment(tag);
        bool invalidIntent = state.intentPlanId != 0 && !memory.PreparationValid(tag, state.intentPlanId, world);
        bool financeChanged = false;
        if (!countryBoundary && cached != null && cached.InputVersion != world.Version)
        {
            // Genel sürüm başka ülke/ufak alan yüzünden ilerleyebilir; kendi finansı değişmeden tam değerlendirme yenilenmez.
            var currentFinance = world.GetOwnFinanceProjection();
            financeChanged = currentFinance == null || cached.Evidence.NetCashFlow != currentFinance.CashAfterDebt
                || cached.Evidence.MilitaryShortfall != currentFinance.MilitaryShortfall;
        }
        if (!countryBoundary && cached != null && cached.Turn == world.Turn && cached.WorldSessionId == world.SessionId
            && !memory.StrategyDirty(tag) && !invalidIntent && !financeChanged) return cached;
        state = state.Copy();

        long version = world.Version;
        var summary = world.GetOwnSummary();
        var input = new BotStrategicInputs { Treasury = summary.Treasury, EnemyObservationComplete = true,
            LandComposition = summary.LandTroops, NavalComposition = summary.CombatShips, TransportedComposition = summary.TransportedTroops };
        var wars = new List<WorldStrategicWarRead>(); world.CopyActiveWars(wars); input.Wars = wars.Count;
        bool allWarEvidence = true;
        foreach (var war in wars)
        {
            if (!war.DurationTurns.HasValue || !war.OwnExhaustion.HasValue) allWarEvidence = false;
            if (war.DurationTurns.HasValue) input.LongestWarTurns = Math.Max(input.LongestWarTurns ?? 0, war.DurationTurns.Value);
            if (war.OwnExhaustion.HasValue) input.OwnWarExhaustion = Math.Max(input.OwnWarExhaustion ?? 0, war.OwnExhaustion.Value);
        }
        var income = world.GetOwnCurrentIncome(); input.GrossIncome = income.GrossIncome; input.BuildingUpkeep = income.BuildingUpkeep;
        input.MilitaryUpkeep = world.GetOwnCurrentMilitaryUpkeep();
        var finance = world.GetOwnFinanceProjection();
        if (finance == null || finance.Tag != tag || finance.Turn != world.Turn || !Finite(finance.CashAfterDebt)
            || !Finite(finance.MilitaryShortfall) || !Finite(summary.Treasury) || !Finite(income.GrossIncome)
            || !Finite(input.MilitaryUpkeep))
        { memory.WaitForStrategyInputs(tag); return null; }
        // Gerçek SettleTurnIncome, CashAfterDebt'yi hazineye ekler. MilitaryShortfall borçtur, ikinci nakit gideri değildir.
        input.NetCashFlow = finance.CashAfterDebt; input.MilitaryShortfall = finance.MilitaryShortfall;
        input.ProjectedGrossIncome = finance.Income.GrossIncome;
        input.KnownPayments = finance.MilitaryPaid + finance.PeacePayment + finance.PopulationInvestment
            + finance.BureaucracyExpense + finance.Income.BuildingUpkeep + finance.ResearchPaid
            + finance.EconomicInvestmentPaid + finance.DebtRepayment;
        var resources = commitments.Availability(tag);
        if (resources.Failure == BotCommitmentFailure.None) input.PlanningMoney = resources.Money;
        if (input.NetCashFlow < 0 && input.PlanningMoney.HasValue)
            input.RunwayTurns = input.PlanningMoney.Value / -input.NetCashFlow.Value;

        var ownLand = new Dictionary<string, double>(StringComparer.Ordinal);
        var ownAvailableLand = new Dictionary<string, double>(StringComparer.Ordinal);
        var ownNavy = new Dictionary<string, double>(StringComparer.Ordinal);
        var watched = new HashSet<string>(StringComparer.Ordinal);
        double availableLand = 0, availableNavy = 0, availableTransport = 0;
        bool landKnown = true, navyKnown = true, transportKnown = true;
        foreach (var unit in world.OwnUnits)
        {
            watched.Add(unit.ProvinceId); double strength = Estimate(unit);
            var scope = new BotForceRequirement { provinceId = unit.ProvinceId, tier = unit.Tier,
                experienceTier = unit.ExperienceTier, atSea = unit.IsAtSea, transport = unit.IsTransport };
            bool known = commitments.ForceAvailability(tag, scope, out int free).Success;
            double available = known ? Estimate(unit, free) : 0;
            if (unit.IsTransport) { input.TransportedLandEstimate += strength; availableTransport += available; transportKnown &= known; }
            else if (unit.IsAtSea)
            { input.NavalEstimate += strength; availableNavy += available; navyKnown &= known; ownNavy[unit.ProvinceId] = strength; }
            else
            { input.LandEstimate += strength; availableLand += available; landKnown &= known;
                ownLand[unit.ProvinceId] = strength; ownAvailableLand[unit.ProvinceId] = available; }
        }
        input.AvailableLandEstimate = landKnown ? (double?)availableLand : null;
        input.AvailableNavalEstimate = navyKnown ? (double?)availableNavy : null;
        input.AvailableTransportedEstimate = transportKnown ? (double?)availableTransport : null;

        var observed = new Dictionary<string, WorldUnitObservation>(StringComparer.Ordinal);
        var relationships = new Dictionary<string, WorldRelationshipRead>(StringComparer.Ordinal);
        var enemyLocations = new HashSet<string>(StringComparer.Ordinal);
        bool capitalLost = false;
        foreach (string id in world.OwnedProvinceIds)
        {
            watched.Add(id);
            if (world.TryGetProvince(id, out var province))
            {
                if (province.ControllerTag == tag) input.HeldOwnProvinces++;
                if (id == identity.CapitalProvinceId && province.ControllerTag != tag) capitalLost = true;
            }
        }
        // Başkent hukukî olarak kaybedilmişse OwnedProvinceIds içinde bulunmayabilir.
        if (!string.IsNullOrEmpty(identity.CapitalProvinceId))
        {
            watched.Add(identity.CapitalProvinceId);
            if (world.TryGetProvince(identity.CapitalProvinceId, out var capital) && capital.ControllerTag != tag) capitalLost = true;
        }
        var sources = new SortedSet<string>(world.OwnedProvinceIds, StringComparer.Ordinal);
        foreach (string id in world.ControlledProvinceIds) sources.Add(id);
        foreach (var unit in world.OwnUnits) sources.Add(unit.ProvinceId);
        foreach (string id in sources)
        {
            watched.Add(id); var topology = world.GetTopology(id); if (topology == null) continue;
            if (!world.TryGetProvince(id, out var source)) continue;
            double localLand = 0, localNavy = 0;
            ReadEnemies(id, world, tag, observed, relationships, enemyLocations, input, ref localLand, ref localNavy);
            foreach (string next in topology.Neighbors)
            {
                watched.Add(next); double enemyLand = 0, enemyNavy = 0;
                var observation = ReadEnemies(next, world, tag, observed, relationships, enemyLocations, input, ref enemyLand, ref enemyNavy);
                var nextTopology = world.GetTopology(next);
                if (topology.IsLand && nextTopology?.IsLand == true)
                {
                    localLand += enemyLand;
                    if (source.ControllerTag == tag && ownAvailableLand.TryGetValue(id, out double free)
                        && free > 0 && observation.IsComplete && world.TryGetProvince(next, out var target)
                        && AtWar(target.ControllerTag, world, tag, relationships)
                        && Share(free, enemyLand) >= (state.posture == BotStrategicPosture.OffensiveOperations
                            ? BotStrategicPolicy.OffensiveRetentionOwnShare : BotStrategicPolicy.OffensiveOwnShare))
                        input.OffensiveOpportunity = true;
                }
                if (nextTopology?.IsSea == true) localNavy += enemyNavy;
            }
            ownLand.TryGetValue(id, out double defenders); ownNavy.TryGetValue(id, out double ships);
            bool defendedLocation = source.OwnerTag == tag || source.ControllerTag == tag || ownNavy.ContainsKey(id);
            if (defendedLocation && localLand > 0 && topology.IsLand) input.PressureShare = Math.Max(input.PressureShare, Share(localLand, defenders));
            // Donanma kara ordusuna eklenmez. Doğrudan komşu kıyı ateşi ayrı baskı sinyalidir.
            if (defendedLocation && localNavy > 0 && (topology.IsSea || topology.IsCoastal))
                input.PressureShare = Math.Max(input.PressureShare, Share(localNavy, ships));
        }
        long intent; string preparationTarget;
        memory.TryPreparationIntent(tag, world, state.intentPlanId, out intent, out preparationTarget);

        var current = new BotStrategicObservation { turn = world.Turn, owned = summary.OwnedProvinces,
            held = input.HeldOwnProvinces, wars = input.Wars, land = input.LandEstimate, navy = input.NavalEstimate,
            transported = input.TransportedLandEstimate };
        // Yalnız normal ülke girişinde bir kez döndürülür. Load/ara değerlendirme dönemi yaşlandırmaz.
        if (countryBoundary && (state.opening == null || state.opening.turn < world.Turn))
        { state.previous = state.opening; state.opening = current.Copy(); }
        var baseline = state.opening != null && state.opening.turn < world.Turn ? state.opening : state.previous ?? state.opening;
        if (baseline != null)
        {
            input.LostProvinces = Math.Max(Math.Max(0, baseline.owned - current.owned), Math.Max(0, baseline.held - current.held));
            input.GainedProvinces = Math.Max(0, current.owned - baseline.owned);
            input.LandLossFraction = Loss(baseline.land, current.land); input.NavalLossFraction = Loss(baseline.navy, current.navy);
            input.TransportLossFraction = Loss(baseline.transported, current.transported);
        }
        double forceLoss = Math.Max(input.LandLossFraction, Math.Max(input.NavalLossFraction, input.TransportLossFraction));
        bool lostTerritory = input.LostProvinces > 0, forceLost = forceLoss >= BotStrategicPolicy.SignificantLossFraction;
        bool endedWar = baseline != null && baseline.wars > 0 && input.Wars == 0;
        bool financialStrain = input.NetCashFlow < 0 || input.Treasury < 0 || input.MilitaryShortfall > 0;
        bool severeFinance = input.Treasury < 0 || (input.RunwayTurns.HasValue && input.RunwayTurns <= BotStrategicPolicy.SevereRunwayTurns)
            || (finance != null && finance.MilitaryDue > 0
                && input.MilitaryShortfall / finance.MilitaryDue >= BotStrategicPolicy.SevereShortfallFraction);
        bool seriousPressure = input.PressureShare >= BotStrategicPolicy.SeriousPressureShare;
        bool recover = financialStrain || lostTerritory || forceLost || endedWar
            || (state.posture == BotStrategicPosture.Recovery && world.Turn - state.entryTurn < BotStrategicPolicy.MinimumDwellTurns);
        bool peace = input.Wars > 0 && (input.OwnWarExhaustion >= (state.posture == BotStrategicPosture.PeaceSeeking
                ? BotStrategicPolicy.PeaceRetentionExhaustion : BotStrategicPolicy.PeaceExhaustion)
            || (input.LongestWarTurns >= BotStrategicPolicy.SustainedWarTurns
                && (severeFinance || (forceLost && lostTerritory) || (state.posture == BotStrategicPosture.PeaceSeeking && financialStrain))));
        bool offense = input.Wars > 0 && input.OffensiveOpportunity && !capitalLost && !severeFinance;
        var constraints = BotStrategicConstraint.None;
        if (input.Wars > 0) constraints |= BotStrategicConstraint.ActiveWar;
        if (input.PressureShare > 0) constraints |= BotStrategicConstraint.DefensivePressure;
        if (capitalLost) constraints |= BotStrategicConstraint.CapitalLost;
        if (lostTerritory) constraints |= BotStrategicConstraint.TerritoryLoss;
        if (forceLost) constraints |= BotStrategicConstraint.ForceLoss;
        if (financialStrain) constraints |= BotStrategicConstraint.FinancialStrain;
        if (severeFinance) constraints |= BotStrategicConstraint.SevereFinancialStrain;
        if (!input.EnemyObservationComplete) constraints |= BotStrategicConstraint.EnemyInformationIncomplete;
        if (!input.PlanningMoney.HasValue || !landKnown || !navyKnown || !transportKnown) constraints |= BotStrategicConstraint.AvailabilityUnknown;
        if ((landKnown && availableLand < input.LandEstimate) || (navyKnown && availableNavy < input.NavalEstimate)
            || (transportKnown && availableTransport < input.TransportedLandEstimate))
            constraints |= BotStrategicConstraint.ForcesCommitted;
        if (invalidIntent) constraints |= BotStrategicConstraint.PreparationIntentInvalid;
        if (!allWarEvidence) constraints |= BotStrategicConstraint.WarEvidenceUnknown;
        var preferences = new[]
        {
            Option(BotStrategicPosture.Development, !capitalLost && !seriousPressure && !severeFinance,
                BotStrategicPolicy.DevelopmentScore, "strategic_growth", "strategic_urgent_pressure"),
            Option(BotStrategicPosture.Defense, input.Wars > 0 || input.PressureShare > 0 || capitalLost || lostTerritory,
                BotStrategicPolicy.DefenseScore + BotStrategicPolicy.EvidenceBonus * input.PressureShare, "strategic_defense", "strategic_no_pressure"),
            Option(BotStrategicPosture.WarPreparation, intent != 0 && !capitalLost && !seriousPressure && !severeFinance,
                BotStrategicPolicy.PreparationScore, "strategic_preparation", intent == 0 ? "strategic_no_intent" : "strategic_urgent_pressure"),
            Option(BotStrategicPosture.OffensiveOperations, offense,
                BotStrategicPolicy.OffenseScore + BotStrategicPolicy.EvidenceBonus, "strategic_offense",
                input.Wars == 0 ? "strategic_no_war" : "strategic_no_supported_opportunity"),
            Option(BotStrategicPosture.Recovery, recover,
                BotStrategicPolicy.RecoveryScore + BotStrategicPolicy.EvidenceBonus * Math.Max(forceLoss,
                    input.RunwayTurns.HasValue && input.RunwayTurns <= BotStrategicPolicy.StrainedRunwayTurns ? 1 : 0),
                "strategic_recovery", "strategic_no_recovery_evidence"),
            Option(BotStrategicPosture.PeaceSeeking, peace,
                BotStrategicPolicy.PeaceScore + BotStrategicPolicy.EvidenceBonus * (input.OwnWarExhaustion ?? 0) / 100,
                "strategic_peace", input.Wars == 0 ? "strategic_no_war" : "strategic_no_sustained_peace_evidence")
        };
        // Eşit puan: aşağıdaki sabit öncelik. RNG kullanılmaz.
        var selected = Best(preferences);
        bool emergency = capitalLost || seriousPressure || severeFinance || forceLost || lostTerritory
            || (cached != null && cached.Evidence.Wars != input.Wars) || (baseline != null && baseline.wars != input.Wars);
        if (capitalLost || seriousPressure || (input.Wars > 0 && (forceLost || lostTerritory))) selected = preferences[1];
        else if (severeFinance) selected = peace ? preferences[5] : preferences[4];
        string continuity = state.posture == BotStrategicPosture.Unassessed ? "strategic_initial" : "strategic_switch";
        var previousPosture = state.posture;
        BotPosturePreference old = default;
        foreach (var preference in preferences) if (preference.Posture == state.posture) old = preference;
        if (state.posture != BotStrategicPosture.Unassessed && !old.Eligible) continuity = "strategic_ineligible";
        else if (emergency) continuity = "strategic_emergency";
        else if (old.Eligible && (selected.Posture == old.Posture || world.Turn - state.entryTurn < BotStrategicPolicy.MinimumDwellTurns
            || selected.Score - old.Score < BotStrategicPolicy.SwitchImprovement))
        { selected = old; continuity = "strategic_retained"; }
        if (!selected.Eligible) throw new InvalidOperationException("Stratejik değerlendirmede uygun duruş bulunamadı.");
        string reason = capitalLost && selected.Posture == BotStrategicPosture.Defense ? "strategic_capital_lost" : selected.ReasonCode;
        var result = new BotStrategicAssessment(tag, world.Turn, world.SessionId, version, commitments.AvailabilityVersion, selected.Posture, reason,
            continuity, intent, preparationTarget, constraints, new BotStrategicEvidence(input), preferences);
        if (version != world.Version) throw new InvalidOperationException("Stratejik olgular değerlendirme sırasında değişti; sonuç yayımlanmadı.");
        bool changed = state.posture != selected.Posture;
        bool significant = changed || invalidIntent || (emergency && cached != null && cached.Constraints != constraints);
        long invalidatedIntent = invalidIntent ? state.intentPlanId : 0;
        if (changed) state.entryTurn = world.Turn;
        state.posture = selected.Posture; state.lastAssessedTurn = world.Turn; state.reasonCode = reason; state.intentPlanId = intent;
        Watch(tag, watched); memory.PublishAssessment(tag, result, state);
        if (significant && memory.ShouldRecord("strategic_state"))
        {
            var alternatives = new List<BotDecisionAlternative>();
            foreach (var alternative in preferences)
            {
                if (alternative.Posture == selected.Posture || alternatives.Count >= BotMemoryLimits.Alternatives) continue;
                if (!alternative.Eligible || alternative.Score >= selected.Score) alternatives.Add(new BotDecisionAlternative
                { candidateId = alternative.Posture.ToString(), rejectionCode = alternative.Eligible ? continuity : alternative.ReasonCode,
                    hasScore = true, score = alternative.Score });
            }
            memory.TryRecord(tag, world.Turn, new BotDecisionInput { CategoryCode = "strategic_state",
                ActionCode = selected.Posture.ToString(), ReasonCode = invalidIntent ? "strategic_intent_invalid" : reason,
                PlanId = intent, Alternatives = alternatives,
                Strategic = new BotStrategicDecisionSummary { previous = previousPosture, selected = selected.Posture,
                    invalidatedIntentPlanId = invalidatedIntent,
                    constraints = constraints, continuityCode = continuity, wars = input.Wars, lostProvinces = input.LostProvinces,
                    forceLossFraction = forceLoss, hasNet = input.NetCashFlow.HasValue, net = input.NetCashFlow ?? 0,
                    hasRunway = input.RunwayTurns.HasValue, runway = input.RunwayTurns ?? 0 } }, BotDecisionChoice.StrategicPosture, null);
        }
        return result;
    }

    static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    static double Estimate(WorldUnitRead unit, int? count = null) => (double)(count ?? unit.Amount)
        * MilitaryTierRules.Strength(unit.Tier, unit.IsAtSea && !unit.IsTransport)
        * ArmyExperienceRules.CombatMultiplier(unit.ExperienceTier);
    static double Share(double first, double second) => first + second > 0 ? first / (first + second) : 0;
    static double Loss(double previous, double current) => previous > 0 ? Math.Max(0, (previous - current) / previous) : 0;
    static bool AtWar(string other, IWorldReadView world, string tag, Dictionary<string, WorldRelationshipRead> cache)
    {
        if (string.IsNullOrEmpty(other) || other == tag) return false;
        if (!cache.TryGetValue(other, out var relation)) cache.Add(other, relation = world.GetRelationship(other));
        return relation.AtWar;
    }
    static WorldUnitObservation ReadEnemies(string id, IWorldReadView world, string tag,
        Dictionary<string, WorldUnitObservation> observations, Dictionary<string, WorldRelationshipRead> relations,
        HashSet<string> counted, BotStrategicInputs input, ref double land, ref double navy)
    {
        if (!observations.TryGetValue(id, out var observation)) observations.Add(id, observation = world.GetUnitsAt(id));
        input.EnemyObservationComplete &= observation.IsComplete;
        bool first = counted.Add(id);
        foreach (var unit in observation.KnownUnits)
        {
            if (!AtWar(unit.OwnerTag, world, tag, relations)) continue;
            double strength = Estimate(unit);
            if (unit.IsTransport) { if (first) input.VisibleLocalEnemyTransported += strength; }
            else if (unit.IsAtSea) { navy += strength; if (first) input.VisibleLocalEnemyNavy += strength; }
            else { land += strength; if (first) input.VisibleLocalEnemyLand += strength; }
        }
        return observation;
    }
    static BotPosturePreference Option(BotStrategicPosture posture, bool eligible, double score, string reason, string rejected)
        => new BotPosturePreference(posture, eligible, eligible ? score : 0, eligible ? reason : rejected);
    static BotPosturePreference Best(BotPosturePreference[] options)
    {
        // Savunma, barış, toparlanma, taarruz, hazırlık, gelişim; yalnız tam puan eşitliğinde kullanılır.
        var best = options[1];
        foreach (int index in TieOrder) if (options[index].Eligible && (!best.Eligible || options[index].Score > best.Score)) best = options[index];
        return best;
    }
    static readonly int[] TieOrder = { 1, 5, 4, 3, 2, 0 };
}
