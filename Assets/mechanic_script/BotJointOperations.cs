using System;
using System.Collections.Generic;

// Tek sahibi BotTurnLifecycle. Amaç/faz koordinasyonu; mevcut hareket ve savaş motorlarını kullanır.
internal sealed class BotJointOperations
{
    readonly TurnManager owner;
    readonly BotLandRedeployment movements;
    internal BotJointOperations(TurnManager owner, BotLandRedeployment movements) { this.owner = owner; this.movements = movements; }
    sealed class Pass
    {
        internal BotCountryTurnContext context;
        internal readonly Dictionary<string, BotProvinceDefenseAssessment> defense = new Dictionary<string, BotProvinceDefenseAssessment>(StringComparer.Ordinal);
        internal readonly HashSet<string> busy = new HashSet<string>(StringComparer.Ordinal), destinations = new HashSet<string>(StringComparer.Ordinal);
        internal IReadOnlyList<BotPlanMemory> plans;
        internal int previews, targets, gatherAttempts, searches;
        internal double landMoney, shipMoney, landUpkeep, shipUpkeep;
        internal readonly Dictionary<(string port, string launch, int tier), GameplayActionCost> shipCosts
            = new Dictionary<(string, string, int), GameplayActionCost>();
        internal readonly List<BotDecisionAlternative> alternatives = new List<BotDecisionAlternative>();
        internal bool limited;
    }
    Pass Read(BotCountryTurnContext context, bool selecting = false)
    {
        var pass = new Pass { context = context, plans = context.Memory.ReadPlans() };
        if (context.Defense != null) foreach (var province in context.Defense.Provinces) pass.defense[province.ProvinceId] = province;
        var pending = new List<WorldPendingMovement>(); context.World.CopyPendingMovement(pending);
        foreach (var order in pending) { pass.busy.Add(order.FromProvinceId); pass.destinations.Add(order.NextProvinceId); }
        foreach (var plan in pass.plans) if (selecting && Open(plan) && plan.joint != null)
        {
            var data = plan.joint;
            pass.destinations.Add(data.targetId);
            // Do not stage independent cargo groups onto the same next sea stack.
            // Gathering missions do not reserve an empty sea for their entire lifetime.
            if (!data.atSea && data.phase == BotJointPhase.AwaitingProtection
                && data.quantity >= data.requiredQuantity && data.requiredQuantity > 0)
            { string next = NextSea(data); if (next != null) pass.busy.Add(next); }
        }
        return pass;
    }
    static bool Open(BotPlanMemory plan) => !BotMemoryStore.Terminal(plan.status);
    static BotPlanMemory Find(BotCountryTurnContext context, long id)
    { foreach (var plan in context.Memory.ReadPlans()) if (plan.id == id) return plan; return null; }
    static WorldUnitRead? Own(BotCountryTurnContext context, string id, bool sea, int tier = 0, int rank = -1)
    {
        foreach (var unit in context.World.GetUnitsAt(id).KnownUnits)
            if (unit.OwnerTag == context.CountryTag && unit.IsAtSea == sea && (!sea || unit.IsTransport)
                && (tier <= 0 || unit.Tier == tier) && (rank < 0 || unit.ExperienceTier == rank)) return unit;
        return null;
    }
    static BotForceRequirement Scope(WorldUnitRead unit, int quantity) => new BotForceRequirement {
        provinceId = unit.ProvinceId, quantity = quantity, tier = unit.Tier, experienceTier = unit.ExperienceTier,
        atSea = unit.IsAtSea, transport = unit.IsTransport };
    static void Release(BotCountryTurnContext context, long plan, BotJointOperation data)
    {
        if (data.assignmentId > 0)
        {
            var key = new BotCommitmentKey(context.Memory.SessionId, data.assignmentId);
            var entry = context.Commitments.Inspect(key).Entry;
            if (entry?.status == BotCommitmentStatus.Held && entry.request.planId == plan
                && entry.request.purposeCode == BotJointPolicy.Category) context.Commitments.Release(key);
        }
        data.assignmentId = 0;
    }
    // Savunma değerlendirmesinden önce kendi eski tahsislerini bırakır. Accepted emir korunur.
    internal void Prepare(BotCountryTurnContext context)
    {
        foreach (var plan in context.Memory.ReadPlans())
        {
            if (!Open(plan) || plan.joint == null) continue;
            var data = plan.joint; Release(context, plan.id, data); context.Memory.UpdateJoint(plan.id, data);
            foreach (var child in context.Memory.ReadPlans()) if (Open(child) && child.parentId == plan.id && child.landMovement?.commitmentId > 0)
            {
                var key = new BotCommitmentKey(context.Memory.SessionId, child.landMovement.commitmentId);
                var entry = context.Commitments.Inspect(key).Entry;
                if (entry?.status == BotCommitmentStatus.Held && entry.request.planId == child.id) context.Commitments.Release(key);
                child.landMovement.commitmentId = 0; context.Memory.UpdateLandMovement(child.id, child.landMovement);
            }
        }
    }
    int Free(Pass pass, WorldUnitRead unit)
    {
        if (!pass.context.Commitments.InspectForce(Scope(unit, 1), out int available).Success) return 0;
        if (unit.IsAtSea) return Math.Min(available, unit.Amount);
        if (!pass.defense.TryGetValue(unit.ProvinceId, out var assessment) || assessment.Turn != pass.context.Turn
            || assessment.WorldSessionId != pass.context.World.SessionId || (assessment.Roles & BotProvinceRole.ActiveRebellion) != 0) return 0;
        return Math.Min(available, assessment.ReleasableQuantity);
    }
    static bool Claimed(Pass pass, string id)
    {
        foreach (var plan in pass.plans) if (Open(plan) && ((plan.frontOperation?.stagingId == id
            && plan.frontOperation.quantity > 0 && plan.frontOperation.phase != BotFrontPhase.Outcome
            && pass.defense.TryGetValue(id, out var front) && (front.Roles & BotProvinceRole.ActiveWarContact) != 0)
            || plan.landMovement?.currentId == id || plan.joint?.currentId == id || plan.joint?.stagingId == id)) return true;
        return false;
    }
    static bool SeaObserved(BotCountryTurnContext context, string id)
    {
        var observation = context.World.GetUnitsAt(id); if (!observation.IsComplete) return false;
        foreach (var unit in observation.KnownUnits) if (unit.Amount > 0) return false;
        return true;
    }
    static bool SeaPossible(BotCountryTurnContext context, string id)
    {
        if (context.World.GetTopology(id)?.IsSea != true) return false;
        foreach (var unit in context.World.GetUnitsAt(id).KnownUnits) if (unit.Amount > 0) return false;
        return true; // Unknown water is an uncertain route, not an observed empty sea.
    }
    static bool SupportedTarget(BotCountryTurnContext context, string id, bool reinforcement, bool requireObserved = true)
    {
        if (!context.World.TryGetProvince(id, out var target) || !target.IsLand) return false;
        if (requireObserved && (!target.IsObserved || !context.World.GetUnitsAt(id).IsComplete
            || !context.World.TryGetLocalDefense(id, out _))) return false;
        if (target.IsObserved && context.World.TryGetLocalDefense(id, out var local) && local.Rebellion == RebellionState.Active) return false;
        if (reinforcement) return target.ControllerTag == context.CountryTag;
        return target.ControllerTag != context.CountryTag && context.World.GetRelationship(target.ControllerTag).AtWar
            && (target.OwnerTag == context.CountryTag || context.World.GetRelationship(target.OwnerTag).AtWar);
    }

    internal Dictionary<string, int> ReadStagingCoasts(BotCountryTurnContext context)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (owner?.armyManager == null || !context.World.IsReady) return result;
        var wars = new List<WorldStrategicWarRead>(); context.World.CopyActiveWars(wars);
        if (wars.Count == 0) return result;
        var enemies = new HashSet<string>(StringComparer.Ordinal);
        foreach (var war in wars) enemies.Add(war.OpponentTag);
        foreach (string id in context.World.ControlledProvinceIds)
        {
            // An occupied overseas beachhead must not disable its home-coast supply route.
            if (!context.World.TryGetProvince(id, out var own) || own.OwnerTag != context.CountryTag) continue;
            var topology = context.World.GetTopology(id); if (topology?.IsLand != true) continue;
            foreach (string next in topology.LandNeighbors)
                if (context.World.TryGetProvince(next, out var neighbor)) enemies.Remove(neighbor.ControllerTag);
        }
        if (enemies.Count == 0) return result;
        var candidates = new List<(string coast, string enemy, int steps)>();
        var nearest = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string coast in context.World.ControlledProvinceIds)
        {
            if (context.World.GetTopology(coast)?.IsCoastal != true || !context.World.TryGetProvince(coast, out var own)
                || own.OwnerTag != context.CountryTag) continue;
            var paths = owner.armyManager.ReadJointSeaPaths(context.CountryTag, coast, id => SeaPossible(context, id), out _, geographyOnly: true);
            var distances = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var path in paths)
            {
                var topology = context.World.GetTopology(path[path.Count - 1]); if (topology?.IsSea != true) continue;
                foreach (string target in topology.LandNeighbors)
                {
                    if (!SupportedTarget(context, target, false, requireObserved: false)
                        || !context.World.TryGetProvince(target, out var province) || !enemies.Contains(province.ControllerTag)) continue;
                    int steps = path.Count - 1;
                    if (!distances.TryGetValue(province.ControllerTag, out int previous) || steps < previous) distances[province.ControllerTag] = steps;
                }
            }
            foreach (var distance in distances)
            {
                candidates.Add((coast, distance.Key, distance.Value));
                if (!nearest.TryGetValue(distance.Key, out int previous) || distance.Value < previous) nearest[distance.Key] = distance.Value;
            }
        }
        // AoH2's no-land-border branch selects coasts in the enemy's reachable sea basin.
        foreach (var candidate in candidates) if (candidate.steps <= nearest[candidate.enemy] + 1
            && (!result.TryGetValue(candidate.coast, out int previous) || candidate.steps < previous)) result[candidate.coast] = candidate.steps;
        return result;
    }

    internal void Plan(BotCountryTurnContext context)
    {
        if (owner?.armyManager == null || !context.World.IsReady || context.Defense == null) return;
        AdoptTransports(context);
        var pass = Read(context); int active = 0;
        foreach (var plan in pass.plans) if (Open(plan) && plan.joint != null)
        {
            active++;
            if (plan.status == BotPlanStatus.Active) ContinuePlanning(pass, plan);
        }
        float departureBudget = context.Commitments.InspectAvailability().MovementPoints;
        foreach (var plan in context.Memory.ReadPlans()) if (Open(plan) && plan.joint != null)
        {
            var data = plan.joint;
            if (data.atSea || data.orderId > 0 || data.phase != BotJointPhase.AwaitingProtection) continue;
            string sea = NextSea(data); if (sea == null) continue;
            var quote = context.Evaluate(new ArmyActionRequest(context.CountryTag, data.currentId, sea,
                data.quantity, data.tier, ArmyActionKind.Embark, data.experienceTier, false));
            if (quote.Legal) departureBudget = Math.Max(0, departureBudget - quote.Cost.MovementPoints);
        }
        // AoH2 creates missions per usable coast. An unrelated ongoing mission must
        // not strand another army; each new mission budgets its real first sea step.
        while (active < BotJointPolicy.Operations && departureBudget > 0)
        {
            var selection = Read(context, true);
            bool selected = Select(selection, departureBudget, out float departureCost);
            pass.limited |= selection.limited;
            if (!selected) break;
            active++; departureBudget -= departureCost;
        }
        if (pass.limited) context.Memory.RecordWait(new BotDecisionInput { CategoryCode = BotJointPolicy.Category,
            ActionCode = "joint_assess", ReasonCode = "joint_limit" }, true);
    }

    bool Select(Pass pass, float departureBudget, out float departureCost)
    {
        departureCost = 0;
        var context = pass.context;
        if (context.Strategy == null) return false;
        var wars = new List<WorldStrategicWarRead>(); context.World.CopyActiveWars(wars); if (wars.Count == 0) return false;
        int open = 0; foreach (var plan in pass.plans) if (Open(plan)) open++;
        if (open >= BotMemoryLimits.OpenPlans - 8) return false;
        var finance = context.World.GetOwnFinanceProjection();
        if (finance == null) return false;
        int cap = LandingCapacity(context);
        if (cap < BotLandAttackPolicy.MinimumSurvivors) return false;
        var sources = new List<WorldUnitRead>();
        foreach (var unit in context.World.OwnUnits)
            if (!unit.IsAtSea && unit.Amount > 0 && context.World.GetTopology(unit.ProvinceId)?.IsCoastal == true
                && context.World.TryGetProvince(unit.ProvinceId, out var sourceProvince)
                && sourceProvince.ControllerTag == context.CountryTag && !Claimed(pass, unit.ProvinceId) && !pass.busy.Contains(unit.ProvinceId)
                && Free(pass, unit) > 0) sources.Add(unit);
        sources.Sort((a, b) => { bool aContact = pass.defense.TryGetValue(a.ProvinceId, out var aDefense)
                && (aDefense.Roles & BotProvinceRole.ActiveWarContact) != 0;
            bool bContact = pass.defense.TryGetValue(b.ProvinceId, out var bDefense)
                && (bDefense.Roles & BotProvinceRole.ActiveWarContact) != 0;
            int n = aContact.CompareTo(bContact); if (n == 0) n = b.Amount.CompareTo(a.Amount);
            return n != 0 ? n : string.CompareOrdinal(a.ProvinceId, b.ProvinceId); });
        BotJointOperation chosen = null; double best = double.MinValue; int visitedSources = 0;
        var assessed = new HashSet<(string source, string target)>();
        foreach (var source in sources)
        {
            if (visitedSources++ >= BotJointPolicy.Sources) { pass.limited = true; break; }
            if (pass.searches++ >= BotJointPolicy.RouteSearches) { pass.limited = true; break; }
            var paths = owner.armyManager.ReadJointSeaPaths(context.CountryTag, source.ProvinceId,
                id => SeaPossible(context, id) && !pass.busy.Contains(id) && !pass.destinations.Contains(id), out bool limited,
                geographyOnly: true);
            pass.limited |= limited;
            foreach (var path in paths)
            {
                string approach = path[path.Count - 1]; var topology = context.World.GetTopology(approach);
                if (topology?.IsSea != true) continue;
                foreach (string target in topology.LandNeighbors)
                {
                    if (!SupportedTarget(context, target, false, requireObserved: false) || !assessed.Add((source.ProvinceId, target))
                        || pass.destinations.Contains(target) || context.FrontOperations.OwnsTarget(context.CountryTag, target)) continue;
                    bool cooldown = false;
                    foreach (var old in pass.plans) if (old.joint?.targetId == target && !Open(old)
                        && context.Turn - old.updatedTurn < BotJointPolicy.Cooldown) cooldown = true;
                    long evidence = Evidence(pass, source, target, path);
                    int attempts = 0;
                    foreach (var old in pass.plans) if (!Open(old) && old.joint?.targetId == target && old.joint.assessmentEvidence == evidence
                        && old.status != BotPlanStatus.Completed) attempts++;
                    if (cooldown || attempts >= BotJointPolicy.AttemptsPerEvidence) continue;
                    if (pass.targets++ >= BotJointPolicy.Targets) { pass.limited = true; break; }
                    bool observedTarget = SupportedTarget(context, target, false);
                    ArmyManager.CombatEstimate selected = default;
                    int required = observedTarget ? ProjectLanding(pass, source, approach, target, cap, out selected) : Math.Min(cap, Free(pass, source));
                    pass.landMoney = pass.shipMoney = pass.landUpkeep = pass.shipUpkeep = 0;
                    pass.shipCosts.Clear();
                    if (required == 0 || !ForceFeasible(pass, source, required, path.Count))
                    { Reject(pass, target, required == 0 ? "joint_landing_blocked" : "joint_prerequisite"); continue; }
                    var funds = context.Commitments.InspectAvailability();
                    double pendingExtra = Math.Max(0, context.World.GetOwnProductionEconomy().CompletedQueueUpkeep - finance.MilitaryDue);
                    if (pass.landMoney + pass.shipMoney > funds.Money
                        || context.SpendingArbitrator != null && !context.SpendingArbitrator.CanProduceMilitary(context, pass.landMoney + pass.shipMoney, false)
                        || (pass.landUpkeep + pass.shipUpkeep > 0 && finance.CashAfterDebt - pendingExtra - pass.landUpkeep - pass.shipUpkeep
                            < context.World.GetOwnCurrentIncome().GrossIncome * BotProductionTuning.IncomeMargin(true)))
                    { Reject(pass, target, "joint_prerequisite"); continue; }
                    context.World.TryGetProvince(target, out var province);
                    double value = 1 + Math.Min(4, (province.Population ?? 0) / 1000d);
                    if (province.OwnerTag == context.CountryTag) value += 3;
                    if (context.World.TryGetCountry(province.OwnerTag, out var identity) && identity.CapitalProvinceId == target) value += 4;
                    foreach (string neighbor in context.World.GetTopology(target).LandNeighbors)
                        if (context.World.TryGetProvince(neighbor, out var contact) && contact.ControllerTag == context.CountryTag) { value += 2; break; }
                    double score = value - (observedTarget ? selected.attackerLosses / (double)required : 1) - .15 * path.Count;
                    if (score <= best) continue;
                    best = score;
                    chosen = new BotJointOperation { enemyTag = province.ControllerTag, stagingId = source.ProvinceId,
                        targetId = target, currentId = source.ProvinceId, tier = source.Tier, experienceTier = source.ExperienceTier,
                        quantity = Math.Min(required, Free(pass, source)), requiredQuantity = required,
                        targetUncertain = !observedTarget,
                        expectedLosses = selected.attackerLosses, expectedSurvivors = selected.attackerSurvivors,
                        createdTurn = context.Turn, lastProgressTurn = context.Turn, earliestArrivalPasses = path.Count,
                        assessmentEvidence = evidence,
                        phase = BotJointPhase.Gathering, reasonCode = "joint_selected", seaPath = path.GetRange(1, path.Count - 1) };
                }
                if (pass.targets >= BotJointPolicy.Targets || pass.previews >= BotJointPolicy.Previews) break;
            }
            if (pass.targets >= BotJointPolicy.Targets || pass.previews >= BotJointPolicy.Previews) break;
        }
        if (chosen == null)
        {
            if (pass.alternatives.Count > 0) context.Memory.RecordWait(new BotDecisionInput { CategoryCode = BotJointPolicy.Category,
                ActionCode = "joint_assess", ReasonCode = pass.alternatives[0].rejectionCode, Alternatives = pass.alternatives }, true);
            return false;
        }
        var departure = context.Evaluate(new ArmyActionRequest(context.CountryTag, chosen.stagingId,
            chosen.seaPath[0], chosen.quantity, chosen.tier, ArmyActionKind.Embark, chosen.experienceTier));
        if (!departure.Legal || departure.Cost.MovementPoints > departureBudget) return false;
        departureCost = departure.Cost.MovementPoints;
        long id = context.Memory.CreatePlan(BotJointPolicy.Category, new[] {
            new BotPlanReference { kind = BotReferenceKind.Province, entityId = chosen.stagingId, intentCode = "joint_staging" },
            new BotPlanReference { kind = BotReferenceKind.Province, entityId = chosen.targetId, intentCode = "joint_target" } });
        var operation = new BotPlanMemory { id = id, status = BotPlanStatus.Active, joint = chosen };
        Save(context, operation, true); ContinuePlanning(pass, operation); return true;
    }

    int ProjectLanding(Pass pass, WorldUnitRead source, string approach, string target, int maximum, out ArmyManager.CombatEstimate estimate)
    {
        estimate = default; int required = 0, low = BotLandAttackPolicy.MinimumSurvivors, high = Math.Min(BotJointPolicy.MaximumTroops, maximum);
        var profile = new WorldUnitRead(source.ProvinceId, source.OwnerTag, source.Amount, source.Tier, source.ExperienceTier,
            false, false, Math.Min(source.Morale, ArmyManager.NewRecruitMorale));
        // AoH2 naval invasion gathers missing force, but uses the available staging army
        // once it can win. Binary search below is only for the future reinforcement deficit.
        int ready = Math.Min(maximum, Free(pass, source));
        if (ready > 0 && owner.armyManager.ReadJointLandingProjection(pass.context.CountryTag, source.ProvinceId, approach, target, ready,
            out var readyEstimate, profile.Morale, source.Tier, source.ExperienceTier) && Favorable(readyEstimate, ready))
        { estimate = readyEstimate; return ready; }
        while (low <= high)
        {
            int quantity = low + (high - low) / 2;
            if (pass.previews++ >= BotJointPolicy.Previews) { pass.limited = true; break; }
            if (owner.armyManager.ReadJointLandingProjection(pass.context.CountryTag, source.ProvinceId, approach, target, quantity,
                    out var preview, profile.Morale, source.Tier, source.ExperienceTier) && Favorable(preview, quantity))
            { required = quantity; estimate = preview; high = quantity - 1; }
            else low = quantity + 1;
        }
        return required;
    }

    static int LandingCapacity(BotCountryTurnContext context)
    {
        var summary = context.World.GetOwnSummary();
        long land = summary.LandTroops.Level1 + summary.LandTroops.Level2 + summary.LandTroops.Level3;
        var economy = context.World.GetOwnProductionEconomy();
        double recruits = Math.Min(economy.PopulationAfterPending * BotProductionTuning.LocalPopulationFraction,
            context.Commitments.InspectAvailability().Money / MilitaryTierRules.UnitCost(1, false));
        return (int)Math.Min(BotJointPolicy.MaximumTroops, Math.Max(0, land + recruits));
    }

    bool ForceFeasible(Pass pass, WorldUnitRead source, int required, int travel)
    {
        int available = Free(pass, source); if (available >= required) return true;
        int donors = 0;
        foreach (var unit in pass.context.World.OwnUnits)
        {
            if (!unit.IsAtSea && unit.ProvinceId != source.ProvinceId && unit.Tier == source.Tier
                && unit.ExperienceTier == source.ExperienceTier && !Claimed(pass, unit.ProvinceId)
                && Free(pass, unit) > 0)
            {
                if (donors++ >= BotJointPolicy.Donors || pass.searches >= BotJointPolicy.RouteSearches) { pass.limited = true; break; }
                pass.searches++;
                int contribution = Math.Min(required - available, Free(pass, unit));
                if (movements.ReadOperationPath(pass.context, unit.ProvinceId, source.ProvinceId, contribution, out int arrival, unit)
                    && arrival <= BotJointPolicy.WaitingTurns && arrival + travel <= BotJointPolicy.MaximumTurns) available += contribution;
            }
            if (available >= required) return true;
        }
        if (source.ExperienceTier != 0) return false;
        var locations = new List<string>(pass.context.World.OwnedProvinceIds);
        locations.Sort((a, b) => a == b ? 0 : a == source.ProvinceId ? -1 : b == source.ProvinceId ? 1 : string.CompareOrdinal(a, b));
        foreach (string id in locations)
        {
            if (pass.busy.Contains(id) || id != source.ProvinceId && Claimed(pass, id)) continue;
            var one = pass.context.Evaluate(new RecruitmentActionRequest(pass.context.CountryTag, id, 1, source.Tier, false));
            if (!one.Legal) continue;
            int amount = Math.Min(required - available, one.MaximumQuantity);
            if (pass.context.World.TryGetProvince(id, out var province))
                amount = Math.Min(amount, (int)Math.Floor(Math.Max(0, province.Population ?? 0) * BotProductionTuning.LocalPopulationFraction));
            if (amount <= 0) continue;
            int arrival = 0;
            if (id != source.ProvinceId)
            {
                if (pass.searches++ >= BotJointPolicy.RouteSearches) { pass.limited = true; break; }
                var path = movements.ReadProductionPath(pass.context, id, source.ProvinceId, source.Tier);
                if (path == null) continue;
                arrival = path.Count - 1;
            }
            var request = new RecruitmentActionRequest(pass.context.CountryTag, id, amount, source.Tier, false);
            var quote = pass.context.Evaluate(request);
            if (!quote.Legal || quote.Cost.Turns > BotJointPolicy.WaitingTurns
                || quote.Cost.Turns + arrival + travel > BotJointPolicy.MaximumTurns || !Sustainable(pass.context, request, quote.Cost)) continue;
            available += amount; pass.landMoney += quote.Cost.Money;
            var economy = pass.context.World.GetOwnProductionEconomy();
            pass.landUpkeep += Math.Max(quote.Cost.MaintenanceDelta,
                economy.WithAdditional(amount, source.Tier, false) - economy.CompletedQueueUpkeep);
            if (available >= required) return true;
        }
        Prerequisites(pass, source.ProvinceId, source.Tier, false); return false;
    }
    static bool Sustainable(BotCountryTurnContext context, RecruitmentActionRequest request, GameplayActionCost cost)
    {
        var finance = context.World.GetOwnFinanceProjection(); var economy = context.World.GetOwnProductionEconomy();
        var funds = context.Commitments.InspectAvailability();
        return finance != null && finance.MilitaryShortfall <= 0 && cost.Money <= funds.Money
            && finance.CashAfterDebt - Math.Max(0, economy.WithAdditional(request.Quantity, request.Tier, request.Ship) - finance.MilitaryDue)
                >= context.World.GetOwnCurrentIncome().GrossIncome * BotProductionTuning.IncomeMargin(true);
    }
    bool ProtectionFeasible(Pass pass, BotEscortMission exposure, string sea)
    {
        if (exposure.required <= 0) return true;
        foreach (var fleet in pass.context.World.OwnUnits)
            if (fleet.IsAtSea && !fleet.IsTransport && Free(pass, fleet) * (double)MilitaryTierRules.Strength(fleet.Tier, true)
                * ArmyExperienceRules.CombatMultiplier(fleet.ExperienceTier) >= exposure.required
                && pass.context.TransportProtection.CanContribute(pass.context, fleet, sea)) return true;
        int ports = 0;
        foreach (string port in pass.context.World.GetFacilityProvinceIds(BuildingKind.Port))
        {
            if (ports++ >= BotJointPolicy.Sources) break;
            var topology = pass.context.World.GetTopology(port); if (topology == null) continue;
            foreach (string launch in topology.SeaNeighbors) if (BotNavalOperations.CompatibleArea(pass.context.World, launch, sea))
                for (int tier = 1; tier <= 3; tier++)
                {
                    int amount = (int)Math.Ceiling(exposure.required / MilitaryTierRules.Strength(tier, true));
                    var request = new RecruitmentActionRequest(pass.context.CountryTag, port, amount, tier, true, launch);
                    var quote = pass.context.Evaluate(request);
                    if (quote.Legal && quote.Cost.Turns <= BotJointPolicy.WaitingTurns && Sustainable(pass.context, request, quote.Cost))
                    {
                        var key = (port, launch, tier);
                        if (!pass.shipCosts.TryGetValue(key, out var existing) || quote.Cost.Money > existing.Money) pass.shipCosts[key] = quote.Cost;
                        pass.shipMoney = pass.shipUpkeep = 0;
                        foreach (var cost in pass.shipCosts.Values) { pass.shipMoney += cost.Money; pass.shipUpkeep += cost.MaintenanceDelta; }
                        return true;
                    }
                    if (!quote.Legal) Prerequisites(pass, port, tier, true);
                }
        }
        Reject(pass, sea, "joint_requires_naval_facility"); return false;
    }
    static bool Favorable(ArmyManager.CombatEstimate estimate, int quantity) => quantity > 0 && estimate.attackerWon
        && estimate.attackerSurvivors > 0;

    void ContinuePlanning(Pass pass, BotPlanMemory plan)
    {
        var context = pass.context; var data = plan.joint;
        if (data.orderId > 0) return;
        if (data.phase == BotJointPhase.Completed) { Close(context, plan, data.recoveryTurn > 0 ? "joint_returned" : "joint_closed", true); return; }
        if (data.phase == BotJointPhase.Securing)
        {
            if (context.Turn - data.createdTurn >= BotJointPolicy.MaximumTurns
                || data.waitingSinceTurn > 0 && context.Turn - data.waitingSinceTurn >= BotJointPolicy.WaitingTurns)
                Close(context, plan, "joint_prerequisite");
            else Beachhead(pass, plan);
            return;
        }
        var unit = Own(context, data.currentId, data.atSea, data.tier, data.experienceTier);
        if (!unit.HasValue || unit.Value.Tier != data.tier || unit.Value.ExperienceTier != data.experienceTier || unit.Value.Amount <= 0)
        { Close(context, plan, "joint_identity"); return; }
        data.quantity = Math.Min(data.quantity, unit.Value.Amount);
        if (data.phase != BotJointPhase.Returning && (!context.World.GetRelationship(data.enemyTag).AtWar
            || !SupportedTarget(context, data.targetId, data.reinforcement, requireObserved: false)
            || context.Turn - data.createdTurn >= BotJointPolicy.MaximumTurns
            || data.waitingSinceTurn > 0 && context.Turn - data.waitingSinceTurn >= BotJointPolicy.WaitingTurns
                && !context.TransportProtection.HasFleetReinforcement(context, data.escortPlanId)))
        { Recover(pass, plan); return; }
        if (data.phase == BotJointPhase.Returning)
        {
            if (data.recoveryUnavailable)
            {
                if (context.Turn - data.waitingSinceTurn >= BotJointPolicy.WaitingTurns) Recover(pass, plan);
                return;
            }
            if (!context.World.TryGetProvince(data.stagingId, out var home) || home.ControllerTag != context.CountryTag
                || context.Turn - Math.Max(data.recoveryTurn, data.lastProgressTurn) >= BotJointPolicy.RecoveryTurns)
            { Recover(pass, plan); return; }
            RequestEscort(context, plan, unit.Value); Hold(pass, plan, unit.Value); return;
        }
        if (!data.atSea)
        {
            int previous = data.quantity;
            data.targetUncertain = !SupportedTarget(context, data.targetId, data.reinforcement);
            if (!data.reinforcement && data.createdTurn != context.Turn && !data.targetUncertain)
            {
                int required = ProjectLanding(pass, unit.Value, data.seaPath[data.seaPath.Count - 1], data.targetId,
                    Math.Max(data.requiredQuantity, LandingCapacity(context)), out var preview);
                if (required == 0)
                {
                    if (pass.limited) { Wait(context, plan, "joint_limit"); Hold(pass, plan, unit.Value); }
                    else Recover(pass, plan);
                    return;
                }
                data.requiredQuantity = required; data.expectedLosses = preview.attackerLosses; data.expectedSurvivors = preview.attackerSurvivors;
            }
            if (data.targetUncertain) data.requiredQuantity = Math.Min(BotJointPolicy.MaximumTroops, Math.Max(1, Free(pass, unit.Value)));
            data.quantity = Math.Min(data.requiredQuantity, Free(pass, unit.Value));
            if (data.quantity > previous) { data.lastProgressTurn = context.Turn; data.waitingSinceTurn = 0; }
            Gather(pass, plan, unit.Value);
            data.phase = data.quantity >= data.requiredQuantity ? BotJointPhase.AwaitingProtection
                : data.reinforcement ? BotJointPhase.Reinforcing : BotJointPhase.Gathering;
        }
        RequestEscort(context, plan, unit.Value); Hold(pass, plan, unit.Value); Save(context, plan, false);
    }
    void Gather(Pass pass, BotPlanMemory plan, WorldUnitRead staging)
    {
        var context = pass.context; var data = plan.joint; int incoming = 0, gathering = 0;
        foreach (var child in context.Memory.ReadPlans()) if (child.parentId == plan.id && child.landMovement != null)
        {
            var movement = child.landMovement;
            if (movement.lastProgressTurn > data.lastProgressTurn)
            { data.lastProgressTurn = movement.lastProgressTurn; data.waitingSinceTurn = 0; }
            if (!Open(child)) continue;
            if (movement.stepStatus != BotLandStepStatus.Pending && pass.gatherAttempts < BotJointPolicy.GatherAttempts)
            { pass.gatherAttempts++; movements.ProcessOperationMovement(context, plan.id, child, null, null, 0, BotJointPolicy.Gather); }
            var refreshed = Find(context, child.id);
            if (refreshed != null && Open(refreshed) && refreshed.landMovement != null)
            {
                if (refreshed.landMovement.stepStatus == BotLandStepStatus.Pending && refreshed.landMovement.nextId == data.stagingId)
                    incoming = (int)Math.Min(int.MaxValue, (long)incoming + refreshed.landMovement.quantity);
                else gathering = (int)Math.Min(int.MaxValue, (long)gathering + refreshed.landMovement.quantity);
            }
            if (movement.lastProgressTurn > data.lastProgressTurn) { data.lastProgressTurn = movement.lastProgressTurn; data.waitingSinceTurn = 0; }
        }
        var pending = new List<WorldPendingProduction>(); context.World.CopyPendingProduction(data.stagingId, pending);
        int production = 0; long turns = 0;
        foreach (var item in pending)
        {
            turns = Math.Min(int.MaxValue, turns + Math.Max(1, item.RemainingTurns));
            if (!item.IsShip && item.CurrentlyCompatible && item.Tier == data.tier && data.experienceTier == 0
                && context.Turn + turns + data.seaPath.Count + 1 <= data.createdTurn + BotJointPolicy.MaximumTurns)
                production = (int)Math.Min(int.MaxValue, (long)production + item.Amount);
        }
        // Yerel savunmanın kendi açığı ve accepted katkısı aynı askerle iki kez karşılanmaz.
        if (pass.defense.TryGetValue(data.stagingId, out var guard))
        {
            double fresh = context.World.TryGetLocalDefense(data.stagingId, out var local)
                ? owner.armyManager.FreshRecruitDefensePerStrength * (double)local.TerrainDefense * local.Castle : 0;
            int defenseGap = fresh > 0 ? (int)Math.Min(int.MaxValue, Math.Ceiling(guard.Unmet / fresh / MilitaryTierRules.Strength(data.tier, false))) : int.MaxValue;
            int absorbed = Math.Min(production, defenseGap); production -= absorbed; defenseGap -= absorbed;
            incoming = Math.Max(0, incoming - defenseGap);
        }
        data.productionPending = production; data.incomingQuantity = incoming; data.gatheringQuantity = gathering;
        int deficit = (int)Math.Max(0L, (long)data.requiredQuantity - data.quantity - production - incoming - gathering);
        if (deficit > 0)
        {
            int visited = 0;
            foreach (var donor in context.World.OwnUnits)
            {
                if (donor.IsAtSea || donor.ProvinceId == data.stagingId || donor.Tier != data.tier
                    || donor.ExperienceTier != data.experienceTier || Claimed(Read(context), donor.ProvinceId)) continue;
                if (visited++ >= BotJointPolicy.Donors || pass.gatherAttempts >= BotJointPolicy.GatherAttempts) break;
                int quantity = Math.Min(deficit, Free(pass, donor)); if (quantity <= 0) continue;
                pass.gatherAttempts++;
                long child = movements.ProcessOperationMovement(context, plan.id, null, donor.ProvinceId, data.stagingId, quantity, BotJointPolicy.Gather, donor);
                if (child <= 0) continue;
                var accepted = Find(context, child);
                if (accepted != null && Open(accepted))
                {
                    if (accepted.landMovement.stepStatus == BotLandStepStatus.Pending && accepted.landMovement.nextId == data.stagingId) data.incomingQuantity += quantity;
                    else data.gatheringQuantity += quantity;
                    deficit -= quantity;
                }
                if (deficit == 0) break;
            }
        }
        data.productionDeficit = deficit;
        if (data.quantity < data.requiredQuantity) Wait(context, plan, "joint_gather");
    }
    static string NextSea(BotJointOperation data)
    {
        if (data.seaPath.Count == 0) return null;
        if (!data.atSea) return data.seaPath[0];
        int index = data.seaPath.IndexOf(data.currentId);
        return index >= 0 && index + 1 < data.seaPath.Count ? data.seaPath[index + 1] : data.currentId;
    }
    static void RequestEscort(BotCountryTurnContext context, BotPlanMemory plan, WorldUnitRead unit)
    {
        if (plan.joint.quantity <= 0) return;
        var old = Find(context, plan.joint.escortPlanId);
        if (old?.escort != null && old.escort.forceId != unit.ProvinceId) CloseEscort(context, plan.joint);
        string sea = NextSea(plan.joint); if (sea == null) return;
        long id = context.TransportProtection.RequestProtection(context, new BotEscortRequest { CountryTag = context.CountryTag,
            OriginPlanId = plan.id, ForceLocationId = unit.ProvinceId, SupportedSeaId = sea, ForceQuantity = plan.joint.quantity });
        plan.joint.escortPlanId = id; Save(context, plan, false);
    }
    void Hold(Pass pass, BotPlanMemory plan, WorldUnitRead unit)
    {
        Release(pass.context, plan.id, plan.joint);
        int quantity = Math.Min(plan.joint.quantity, Free(pass, unit)); if (quantity <= 0) return;
        var key = pass.context.Commitments.CreateIdentity();
        var held = pass.context.Commitments.Acquire(key, new BotCommitmentRequest { planId = plan.id,
            kind = BotCommitmentKind.Action, lifetime = BotCommitmentLifetime.Persistent, priority = BotCommitmentPriority.Normal,
            purposeCode = BotJointPolicy.Category, reasonCode = "joint_gather", forces = new List<BotForceRequirement> { Scope(unit, quantity) } });
        if (held.Success) plan.joint.assignmentId = key.Id;
        Save(pass.context, plan, false);
    }

    // Stage 14 sonrasında her bağımsız görev için sıradaki gerçek transport/çıkarma adımı.
    internal void Execute(BotCountryTurnContext context)
    {
        if (owner?.armyManager == null || context.Defense == null) return;
        var pass = Read(context);
        foreach (var plan in pass.plans)
        {
            if (plan.status != BotPlanStatus.Active || plan.joint == null) continue;
            var data = plan.joint;
            if (data.orderId > 0 || data.lastAttemptTurn == context.Turn || data.phase == BotJointPhase.Securing
                || data.phase == BotJointPhase.Gathering || data.phase == BotJointPhase.Reinforcing) continue;
            Release(context, plan.id, data);
            // Kendi hold'u bırakılınca Stage 9 ledger sürümünden güncel korumayı yeniden kurar.
            // Eski sıfır serbestlik veya atama yüzünden eksik kalmış koruma kullanılamaz.
            pass.defense.Clear();
            foreach (var province in context.Defense.Provinces) pass.defense[province.ProvinceId] = province;
            var unit = Own(context, data.currentId, data.atSea, data.tier, data.experienceTier);
            if (!unit.HasValue || unit.Value.Tier != data.tier || unit.Value.ExperienceTier != data.experienceTier || Free(pass, unit.Value) < data.quantity)
            { Wait(context, plan, "joint_prerequisite"); continue; }
            if (data.phase == BotJointPhase.Returning && data.recoveryUnavailable) continue;
            var escort = context.TransportProtection.ReadReadiness(context, data.escortPlanId);
            data.protectionRequired = escort?.required ?? 0; data.protectionAssigned = escort?.assigned ?? 0; data.protectionEffective = escort?.effective ?? 0;
            string next = NextSea(data);
            bool landing = data.atSea && next == data.currentId;
            string destination = landing ? data.phase == BotJointPhase.Returning ? data.stagingId : data.targetId : next;
            if (pass.destinations.Contains(destination) || pass.busy.Contains(data.currentId))
            { Wait(context, plan, "joint_pending"); Hold(pass, plan, unit.Value); continue; }
            if (destination == null || !owner.armyManager.CanJointTransportStep(context.CountryTag, data.currentId, data.currentId, destination, data.tier, data.experienceTier))
            { Wait(context, plan, "joint_landing_blocked"); Hold(pass, plan, unit.Value); continue; }
            if (data.phase != BotJointPhase.Returning && (!SupportedTarget(context, data.targetId, data.reinforcement, requireObserved: landing)
                || !RemainingRouteValid(context, data)))
            { Recover(pass, plan); continue; }
            if (!landing)
            {
                var quote = context.Evaluate(new ArmyActionRequest(context.CountryTag, data.currentId, destination, data.quantity, data.tier,
                    data.atSea ? ArmyActionKind.SeaMovement : ArmyActionKind.Embark, data.experienceTier, data.atSea));
                if (!quote.Legal || !SeaObserved(context, destination)) { Wait(context, plan, "joint_prerequisite"); Hold(pass, plan, unit.Value); continue; }
                if (!data.atSea && !DepartureForceReady(pass, plan, unit.Value)) { Hold(pass, plan, unit.Value); continue; }
            }
            else if (data.phase != BotJointPhase.Returning)
            {
                if (Find(context, data.firePlanId)?.naval?.orderId > 0)
                { Wait(context, plan, "joint_fire"); Hold(pass, plan, unit.Value); continue; }
                var request = new ArmyActionRequest(context.CountryTag, data.currentId, data.targetId, data.quantity, data.tier,
                    data.reinforcement ? ArmyActionKind.Disembark : ArmyActionKind.LandingAttack, data.experienceTier, true);
                var legality = context.Evaluate(request);
                if (!legality.Legal || !owner.armyManager.ReadJointLandingProjection(context.CountryTag, data.currentId,
                    data.currentId, data.targetId, data.quantity, out var landingEstimate, 100f, data.tier, data.experienceTier)
                    || !Favorable(landingEstimate, data.quantity))
                {
                    if (data.firePlanId > 0)
                    {
                        var fire = Find(context, data.firePlanId);
                        if (fire?.naval?.orderId > 0) { Wait(context, plan, "joint_fire"); Hold(pass, plan, unit.Value); continue; }
                        // Başarısız veya sonuçlanmış aynı ateş tekrar verilmez; sonraki geçişte mevcut savunma değerlendirilir.
                        data.firePlanId = 0;
                    }
                    else if (data.fireAttempts < 1)
                    {
                        data.firePlanId = context.NavalOperations.RequestJointFire(context, plan.id, data.targetId, data.currentId);
                        if (data.firePlanId > 0) data.fireAttempts++;
                    }
                    data.phase = data.firePlanId > 0 ? BotJointPhase.FireSupport : BotJointPhase.Transit;
                    Wait(context, plan, data.firePlanId > 0 ? "joint_fire" : "joint_landing_blocked"); Hold(pass, plan, unit.Value); continue;
                }
                data.expectedLosses = landingEstimate.attackerLosses;
                data.expectedSurvivors = data.quantity - data.expectedLosses;
            }
            var kind = landing ? data.phase == BotJointPhase.Returning || data.reinforcement ? ArmyActionKind.Disembark : ArmyActionKind.LandingAttack
                : data.atSea ? ArmyActionKind.SeaMovement : ArmyActionKind.Embark;
            Submit(context, plan, unit.Value, destination, kind);
            pass = Read(context);
        }
    }

    bool DepartureForceReady(Pass pass, BotPlanMemory plan, WorldUnitRead unit)
    {
        var data = plan.joint;
        if (data.quantity < data.requiredQuantity || Free(pass, unit) < data.requiredQuantity)
        { Wait(pass.context, plan, "joint_prerequisite"); return false; }
        // The force and protection already exist; cashflow constrains new purchases,
        // not departure of a physically ready army. The command still pays real HP.
        data.targetUncertain = !SupportedTarget(pass.context, data.targetId, data.reinforcement);
        if (!data.targetUncertain && (!owner.armyManager.ReadJointLandingProjection(pass.context.CountryTag, data.currentId, data.seaPath[data.seaPath.Count - 1],
            data.targetId, data.quantity, out var preview, 100f, data.tier, data.experienceTier) || !Favorable(preview, data.quantity))) { Wait(pass.context, plan, "joint_landing_blocked"); return false; }
        // Kalkışta desteklenen dönüş ana hatları da gerçek erişim/profille doğrulanır.
        for (int i = data.seaPath.Count - 1; i > 0; i--)
            if (pass.context.World.GetUnitsAt(data.seaPath[i - 1]).IsComplete
                && !owner.armyManager.CanJointTransportStep(pass.context.CountryTag, data.currentId, data.seaPath[i], data.seaPath[i - 1], data.tier, data.experienceTier))
            { Wait(pass.context, plan, "joint_prerequisite"); return false; }
        if (!owner.armyManager.CanJointTransportStep(pass.context.CountryTag, data.currentId, data.seaPath[0], data.stagingId, data.tier, data.experienceTier))
        { Wait(pass.context, plan, "joint_prerequisite"); return false; }
        // Accepted gelen toplama emirleri tamamlanmadan kaynak boşaltılmaz.
        foreach (var child in pass.context.Memory.ReadPlans()) if (Open(child) && child.parentId == plan.id && child.landMovement != null)
        { Wait(pass.context, plan, "joint_gather"); return false; }
        return true;
    }
    bool RemainingRouteValid(BotCountryTurnContext context, BotJointOperation data)
    {
        int start = data.atSea ? data.seaPath.IndexOf(data.currentId) + 1 : 0;
        if (data.atSea && start == 0) return false;
        string from = data.currentId;
        for (int i = start; i < data.seaPath.Count; i++)
        {
            if (!SeaPossible(context, data.seaPath[i]) || i == start
                && !owner.armyManager.CanJointTransportStep(context.CountryTag, data.currentId, from, data.seaPath[i], data.tier, data.experienceTier)) return false;
            from = data.seaPath[i];
        }
        data.targetUncertain = !SupportedTarget(context, data.targetId, data.reinforcement);
        return data.targetUncertain || owner.armyManager.CanJointTransportStep(context.CountryTag, data.currentId, from, data.targetId, data.tier, data.experienceTier);
    }
    void Submit(BotCountryTurnContext context, BotPlanMemory plan, WorldUnitRead unit, string destination, ArmyActionKind kind)
    {
        var data = plan.joint; data.lastAttemptTurn = context.Turn; data.hasCombat = data.actualVictory = false;
        data.actualLosses = data.actualSurvivors = 0; Save(context, plan, false);
        var request = new ArmyActionRequest(context.CountryTag, data.currentId, destination, data.quantity, data.tier, kind, data.experienceTier, data.atSea);
        var outcome = kind == ArmyActionKind.SeaMovement
            ? context.NavalOperations.SubmitJointTransport(context, plan.id, unit, request, Decision(plan, "joint_accepted"))
            : SubmitTransition(context, plan.id, unit, request, Decision(plan, "joint_accepted"));
        if (outcome.Kind != ActionOutcomeKind.Queued || !outcome.OrderId.HasValue)
        { Wait(context, plan, "joint_prerequisite"); return; }
        data.orderId = outcome.OrderId.Value; data.nextId = destination; data.command = kind;
        data.result = BotResolutionState.Pending; data.acceptedTurn = context.Turn;
        data.phase = kind == ArmyActionKind.Embark ? BotJointPhase.Embarking
            : kind == ArmyActionKind.LandingAttack || kind == ArmyActionKind.Disembark ? BotJointPhase.Landing
            : data.recoveryTurn > 0 ? BotJointPhase.Returning : BotJointPhase.Transit;
        data.reasonCode = "joint_accepted"; Save(context, plan, true);
        context.TransportProtection.TrackJointOrder(context, data.escortPlanId, plan.id, data.orderId, destination, data.quantity);
    }
    internal static GameplayActionOutcome SubmitTransition(BotCountryTurnContext context, long plan, WorldUnitRead unit,
        ArmyActionRequest request, BotDecisionInput decision)
    {
        var quote = context.Evaluate(request); if (!quote.Legal) return new GameplayActionOutcome(ActionOutcomeKind.Rejected, quote);
        var key = context.Commitments.CreateIdentity();
        var held = context.Commitments.Acquire(key, new BotCommitmentRequest { planId = plan,
            kind = BotCommitmentKind.Action, lifetime = BotCommitmentLifetime.Phase, priority = BotCommitmentPriority.Normal,
            purposeCode = BotJointPolicy.Category, reasonCode = "joint_accepted", money = quote.Cost.Money,
            movementPoints = quote.Cost.MovementPoints, diplomacyPoints = quote.Cost.DiplomacyPoints,
            forces = new List<BotForceRequirement> { Scope(unit, request.Quantity) } });
        if (!held.Success) return new GameplayActionOutcome(ActionOutcomeKind.Rejected,
            new GameplayActionValidation(ActionFailure.RequirementUnmet, "Ortak kuvvet veya kaynak tahsisi alınamadı."));
        try { return context.Commitments.Execute(key, request, quote.Cost, decision: decision); }
        finally { if (context.Commitments.Inspect(key).Entry?.status == BotCommitmentStatus.Held) context.Commitments.Release(key); }
    }

    void Beachhead(Pass pass, BotPlanMemory plan)
    {
        var context = pass.context; var data = plan.joint;
        var unit = Own(context, data.targetId, false);
        if (!unit.HasValue || !context.World.TryGetProvince(data.targetId, out var province) || province.ControllerTag != context.CountryTag)
        { Close(context, plan, "joint_landing_failed"); return; }
        data.landedQuantity = unit.Value.Amount; data.occupationObserved = true;
        data.tier = unit.Value.Tier; data.experienceTier = unit.Value.ExperienceTier;
        data.quantity = Math.Min(data.quantity, unit.Value.Amount);
        if (!pass.defense.TryGetValue(data.targetId, out var defense) || !context.World.TryGetLocalDefense(data.targetId, out var local))
        { data.securityUncertain = true; Wait(context, plan, "joint_beachhead"); return; }
        data.loyalty = local.Loyalty; data.security = local.Security; data.rebellionRisk = local.RebellionRisk;
        var observation = context.World.GetUnitsAt(data.targetId); bool hostilePresent = false;
        foreach (var resident in observation.KnownUnits) hostilePresent |= context.World.GetRelationship(resident.OwnerTag).AtWar;
        data.securityUncertain = local.Rebellion == RebellionState.Active || local.RebellionRisk > BotJointPolicy.MaximumOccupationRisk
            || !observation.IsComplete || hostilePresent
            || (defense.Uncertainty & BotDefenseUncertainty.InputsUnavailable) != 0;
        if (defense.Unmet <= 0 && !data.securityUncertain)
        {
            Release(context, plan.id, data);
            if (context.FrontOperations.AcceptBeachhead(context, plan.id, data.targetId))
            { data.handoffTurn = context.Turn; Close(context, plan, "joint_handoff", true); }
            else Wait(context, plan, "joint_beachhead");
            return;
        }
        if (data.wave < BotJointPolicy.Reinforcements && defense.Unmet > 0 && defense.Available > 0)
        {
            var source = Own(context, data.stagingId, false);
            if (source.HasValue && source.Value.Tier == unit.Value.Tier && source.Value.ExperienceTier == unit.Value.ExperienceTier)
            {
                int need = (int)Math.Min(BotJointPolicy.MaximumTroops, Math.Max(BotLandAttackPolicy.MinimumSurvivors,
                    Math.Ceiling(defense.Unmet / defense.Available * unit.Value.Amount)));
                if (need > 0 && ForceFeasible(pass, source.Value, need, data.seaPath.Count + 1))
                {
                    data.wave++; data.reinforcement = true; data.currentId = data.stagingId; data.atSea = false;
                    data.quantity = Math.Min(need, Free(pass, source.Value)); data.requiredQuantity = need;
                    data.tier = source.Value.Tier; data.experienceTier = source.Value.ExperienceTier;
                    data.phase = BotJointPhase.Reinforcing; data.lastProgressTurn = context.Turn; data.waitingSinceTurn = 0;
                    CloseEscort(context, data); Save(context, plan, true, "joint_reinforce"); return;
                }
            }
        }
        // Stage 9 gerçek güvenlik ihtiyacını tutar; garnizonun sadakati artırdığı varsayılmaz.
        Wait(context, plan, "joint_beachhead");
        if (context.Turn - data.lastProgressTurn >= BotJointPolicy.WaitingTurns || context.Turn - data.createdTurn >= BotJointPolicy.MaximumTurns)
            Close(context, plan, "joint_prerequisite");
    }
    void Recover(Pass pass, BotPlanMemory plan)
    {
        var context = pass.context; var data = plan.joint; Release(context, plan.id, data); CancelGathering(context, plan.id);
        data.productionDeficit = 0; CloseEscort(context, data);
        if (!data.atSea) { Close(context, plan, "joint_closed"); return; }
        var unit = Own(context, data.currentId, true, data.tier, data.experienceTier);
        if (!unit.HasValue) { Close(context, plan, "joint_identity"); return; }
        data.quantity = Math.Min(data.quantity, unit.Value.Amount);
        var paths = owner.armyManager.ReadJointSeaPaths(context.CountryTag, data.currentId,
            id => SeaPossible(context, id), out _, plannedTier: data.tier, plannedRank: data.experienceTier);
        List<string> returnPath = null, attackPath = null; string homeId = null, targetId = null;
        ArmyManager.CombatEstimate attack = default; int previews = 0;
        foreach (var path in paths)
        {
            string sea = path[path.Count - 1];
            var topology = context.World.GetTopology(sea); if (topology?.IsSea != true) continue;
            foreach (string coast in topology.LandNeighbors)
            {
                if (!context.World.TryGetProvince(coast, out var province) || !province.IsObserved
                    || !context.World.GetUnitsAt(coast).IsComplete || !context.World.TryGetLocalDefense(coast, out var local)
                    || local.Rebellion == RebellionState.Active
                    || !owner.armyManager.CanJointTransportStep(context.CountryTag, data.currentId, sea, coast, data.tier, data.experienceTier)) continue;
                if (province.ControllerTag == context.CountryTag)
                {
                    if (returnPath == null || path.Count < returnPath.Count)
                    { returnPath = path; homeId = coast; }
                }
                else if (previews++ < BotJointPolicy.Previews && SupportedTarget(context, coast, false)
                    && !context.FrontOperations.OwnsTarget(context.CountryTag, coast)
                    && owner.armyManager.ReadJointLandingProjection(context.CountryTag, data.currentId, sea, coast,
                        data.quantity, out var estimate, 100f, data.tier, data.experienceTier) && Favorable(estimate, data.quantity)
                    && (attackPath == null || path.Count < attackPath.Count
                        || path.Count == attackPath.Count && estimate.attackerSurvivors > attack.attackerSurvivors))
                { attackPath = path; targetId = coast; attack = estimate; }
            }
        }
        data.waitingSinceTurn = 0; data.recoveryUnavailable = false;
        if (attackPath != null)
        {
            data.seaPath = attackPath; data.targetId = targetId;
            context.World.TryGetProvince(targetId, out var target); data.enemyTag = target.ControllerTag;
            data.recoveryTurn = 0; data.reinforcement = false; data.phase = BotJointPhase.Transit;
            data.createdTurn = data.lastProgressTurn = context.Turn; data.fireAttempts = 0; data.firePlanId = 0;
            data.requiredQuantity = data.quantity; data.expectedLosses = attack.attackerLosses; data.expectedSurvivors = attack.attackerSurvivors;
            Save(context, plan, true, "joint_retarget"); RequestEscort(context, plan, unit.Value); return;
        }
        data.phase = BotJointPhase.Returning; data.recoveryTurn = context.Turn;
        if (returnPath != null)
        {
            data.seaPath = returnPath; data.stagingId = homeId;
            Save(context, plan, true, "joint_return"); RequestEscort(context, plan, unit.Value); return;
        }
        // Birlik var oldukça görev korunur; görüş veya erişim değişince tekrar aranır.
        data.recoveryUnavailable = true; data.waitingSinceTurn = context.Turn;
        data.seaPath = new List<string> { data.currentId }; Save(context, plan, true, "joint_stranded");
    }

    void AdoptTransports(BotCountryTurnContext context)
    {
        var plans = context.Memory.ReadPlans(); int active = 0;
        foreach (var plan in plans) if (Open(plan)) active++;
        var pending = new List<WorldPendingMovement>(); context.World.CopyPendingMovement(pending);
        foreach (var unit in context.World.OwnUnits)
        {
            if (active >= BotMemoryLimits.OpenPlans - 8) break;
            if (!unit.IsAtSea || !unit.IsTransport || unit.Amount <= 0) continue;
            bool claimed = false;
            foreach (var order in pending) if (order.FromProvinceId == unit.ProvinceId) claimed = true;
            foreach (var plan in plans) if (Open(plan) && plan.joint?.currentId == unit.ProvinceId
                && plan.joint.tier == unit.Tier && plan.joint.experienceTier == unit.ExperienceTier) claimed = true;
            if (claimed) continue;
            string home = null;
            foreach (string id in context.World.ControlledProvinceIds)
                if (context.World.GetTopology(id)?.IsLand == true && (home == null || string.CompareOrdinal(id, home) < 0)) home = id;
            if (home == null) continue;
            long planId = context.Memory.CreatePlan(BotJointPolicy.Category, new[] { new BotPlanReference {
                kind = BotReferenceKind.Province, entityId = unit.ProvinceId, intentCode = BotJointPolicy.Category } });
            var data = new BotJointOperation { enemyTag = context.CountryTag, stagingId = home, targetId = home,
                currentId = unit.ProvinceId, quantity = unit.Amount, requiredQuantity = unit.Amount, tier = unit.Tier,
                experienceTier = unit.ExperienceTier, atSea = true, phase = BotJointPhase.Returning,
                createdTurn = context.Turn, lastProgressTurn = context.Turn, recoveryTurn = context.Turn,
                seaPath = new List<string> { unit.ProvinceId }, reasonCode = "joint_recovered" };
            var adopted = new BotPlanMemory { id = planId, status = BotPlanStatus.Active, joint = data };
            Save(context, adopted, true); Recover(Read(context), adopted); active++;
        }
    }
    static void CloseEscort(BotCountryTurnContext context, BotJointOperation data)
    {
        var escort = Find(context, data.escortPlanId);
        if (escort != null && Open(escort)) context.Memory.SetPlanStatus(escort.id, BotPlanStatus.Cancelled, "escort_closed");
        data.escortPlanId = 0;
    }
    static void CancelGathering(BotCountryTurnContext context, long plan)
    {
        foreach (var child in context.Memory.ReadPlans()) if (Open(child) && child.parentId == plan && child.landMovement != null)
            context.Memory.SetPlanStatus(child.id, BotPlanStatus.Cancelled, "joint_closed");
    }
    static void Close(BotCountryTurnContext context, BotPlanMemory plan, string reason, bool success = false)
    {
        Release(context, plan.id, plan.joint); CancelGathering(context, plan.id); CloseEscort(context, plan.joint);
        plan.joint.productionDeficit = 0; plan.joint.phase = success ? BotJointPhase.Completed : BotJointPhase.Invalidated;
        Save(context, plan, true, reason); context.Memory.SetPlanStatus(plan.id, success ? BotPlanStatus.Completed : BotPlanStatus.Cancelled, reason);
    }
    static BotDecisionInput Decision(BotPlanMemory plan, string reason) => new BotDecisionInput {
        CategoryCode = BotJointPolicy.Category, ActionCode = "joint_operation", ReasonCode = reason, PlanId = plan.id,
        SourceId = plan.joint.currentId, TargetId = plan.joint.targetId, Joint = plan.joint };
    static void Reject(Pass pass, string target, string reason)
    {
        if (pass.alternatives.Count < BotMemoryLimits.Alternatives)
            pass.alternatives.Add(new BotDecisionAlternative { candidateId = target, rejectionCode = reason });
    }
    void Prerequisites(Pass pass, string location, int tier, bool ship)
    {
        foreach (var kind in new[] { BuildingKind.Headquarters, BuildingKind.Castle, BuildingKind.Watchtower, BuildingKind.Port, BuildingKind.Lighthouse })
        {
            int required = MilitaryTierRules.RequiredLevel(tier, ship, kind);
            if (required > 0 && (!pass.context.World.TryGetBuilding(location, kind, out var building) || building.CompletedLevel < required))
                Reject(pass, location, "joint_requires_" + kind + "_" + required);
        }
        if (owner.economyManager != null && !owner.economyManager.CheckUnitResearch(pass.context.CountryTag, tier, ship, out _))
            Reject(pass, location, ship ? "joint_requires_ship_research" : "joint_requires_land_research");
    }
    static long Evidence(Pass pass, WorldUnitRead source, string target, IReadOnlyList<string> path)
    {
        ulong hash = 1469598103934665603UL;
        void Add(string value) { unchecked { foreach (char ch in value ?? "") { hash ^= ch; hash *= 1099511628211UL; } hash ^= 255; hash *= 1099511628211UL; } }
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        Add(source.ProvinceId); Add(source.Amount.ToString(invariant)); Add(source.Tier.ToString(invariant));
        Add(source.ExperienceTier.ToString(invariant)); Add(source.Morale.ToString("R", invariant));
        if (pass.defense.TryGetValue(source.ProvinceId, out var guard)) Add(guard.Required.ToString("R", invariant));
        pass.context.World.TryGetProvince(target, out var province); Add(province.OwnerTag); Add(province.ControllerTag);
        foreach (var unit in pass.context.World.GetUnitsAt(target).KnownUnits)
        { Add(unit.OwnerTag); Add(unit.Amount.ToString(invariant)); Add(unit.Tier.ToString(invariant)); Add(unit.ExperienceTier.ToString(invariant)); }
        if (pass.context.World.TryGetLocalDefense(target, out var local))
        { Add(local.Castle.ToString("R", invariant)); Add(local.Rebellion.ToString()); }
        foreach (string sea in path) Add(sea);
        var summary = pass.context.World.GetOwnSummary();
        Add(summary.CombatShips.Level1.ToString(invariant)); Add(summary.CombatShips.Level2.ToString(invariant)); Add(summary.CombatShips.Level3.ToString(invariant));
        return (long)(hash & long.MaxValue);
    }
    static void Save(BotCountryTurnContext context, BotPlanMemory plan, bool record, string reason = null)
    {
        if (reason != null) plan.joint.reasonCode = reason;
        if (!context.Memory.UpdateJoint(plan.id, plan.joint))
        { context.Memory.SetPlanStatus(plan.id, BotPlanStatus.Invalidated, "joint_identity"); return; }
        if (record) context.Memory.RecordWait(Decision(plan, plan.joint.reasonCode), true);
    }
    static void Wait(BotCountryTurnContext context, BotPlanMemory plan, string reason)
    {
        bool changed = plan.joint.reasonCode != reason;
        if (plan.joint.waitingSinceTurn == 0) plan.joint.waitingSinceTurn = context.Turn;
        Save(context, plan, changed, reason);
    }
    internal List<BotLandProductionDemand> ProductionDemands(BotCountryTurnContext context)
    {
        var result = new List<BotLandProductionDemand>();
        foreach (var plan in context.Memory.ReadPlans())
        {
            var data = plan.joint;
            if (plan.status != BotPlanStatus.Active || data == null || data.atSea || data.orderId > 0
                || data.experienceTier != 0 || data.productionDeficit <= 0 || plan.updatedTurn != context.Turn
                || data.phase != BotJointPhase.Gathering && data.phase != BotJointPhase.Reinforcing
                || !context.World.GetRelationship(data.enemyTag).AtWar) continue;
            result.Add(new BotLandProductionDemand { PlanId = plan.id, ProvinceId = data.stagingId, Tier = data.tier, PurposeCode = BotJointPolicy.Gather,
                Quantity = data.productionDeficit, NeededByTurn = data.createdTurn + BotJointPolicy.MaximumTurns - data.seaPath.Count - 1 });
        }
        return result;
    }
    internal void ProductionAccepted(BotCountryTurnContext context, BotLandProductionDemand demand, int quantity)
    {
        var plan = Find(context, demand.PlanId); if (plan?.status != BotPlanStatus.Active || plan.joint == null || quantity <= 0) return;
        int contribution = Math.Min(quantity, plan.joint.productionDeficit);
        plan.joint.productionDeficit -= contribution;
        plan.joint.productionPending = (int)Math.Min(int.MaxValue, (long)plan.joint.productionPending + contribution);
        plan.joint.lastProgressTurn = context.Turn; plan.joint.waitingSinceTurn = 0;
        Save(context, plan, true, "joint_gather");
    }
}
