using System;
using System.Collections.Generic;

// Sahibi BotTurnLifecycle. Karar/niyet politikası; gameplay konumunu, kaybı ve kuyruğu düzenlemez.
internal sealed class BotNavalOperations
{
    readonly TurnManager owner;
    internal BotNavalOperations(TurnManager owner) { this.owner = owner; }
    sealed class Candidate
    {
        internal WorldUnitRead unit, enemy;
        internal ArmyActionRequest request;
        internal GameplayActionCost cost;
        internal BotNavalDecision evidence;
        internal string station, supportArea;
        internal List<string> path;
        internal long planId;
        internal long escortParent, submittedPlan;
        internal long jointParent;
        internal double score;
        internal bool landOpportunity;
    }
    sealed class Pass
    {
        internal BotCountryTurnContext context;
        internal IWorldReadView world;
        internal IReadOnlyList<BotPlanMemory> plans;
        internal readonly Dictionary<string, WorldUnitObservation> observations = new Dictionary<string, WorldUnitObservation>(StringComparer.Ordinal);
        internal readonly Dictionary<string, bool> enemies = new Dictionary<string, bool>(StringComparer.Ordinal);
        internal readonly HashSet<string> busy = new HashSet<string>(StringComparer.Ordinal), targets = new HashSet<string>(StringComparer.Ordinal);
        internal readonly HashSet<string> ownedIntents = new HashSet<string>(StringComparer.Ordinal), landTargets = new HashSet<string>(StringComparer.Ordinal);
        internal readonly Dictionary<string, double> threatSeas = new Dictionary<string, double>(StringComparer.Ordinal);
        internal readonly Dictionary<string, HashSet<string>> guards = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        internal readonly HashSet<string> exposureLimited = new HashSet<string>(StringComparer.Ordinal);
        internal readonly Dictionary<string, List<WorldUnitRead>> exposures = new Dictionary<string, List<WorldUnitRead>>(StringComparer.Ordinal);
        internal int reachQueries, previews, approaches, attempts, accepted;
        internal bool limited;
        internal string failure = "naval_no_target";
        internal readonly List<BotDecisionAlternative> alternatives = new List<BotDecisionAlternative>();
    }
    Pass Build(BotCountryTurnContext context)
    {
        var pass = new Pass { context = context, world = context.World, plans = context.Memory.ReadPlans() };
        var pending = new List<WorldPendingMovement>(); pass.world.CopyPendingMovement(pending);
        foreach (var order in pending) { pass.busy.Add(order.FromProvinceId); pass.targets.Add(order.NextProvinceId); }
        foreach (var plan in pass.plans)
            if ((int)plan.status < (int)BotPlanStatus.Completed && plan.joint != null)
                pass.landTargets.Add(plan.joint.targetId);
        foreach (var plan in pass.plans)
            if ((int)plan.status < (int)BotPlanStatus.Completed && plan.frontOperation != null && plan.frontOperation.targetId != null)
                pass.landTargets.Add(plan.frontOperation.targetId);
        // Stage 9 kanıtı: görülen ve gerçekten yaklaşabilen savaş gemisi; transport gücü eklenmez.
        foreach (var province in context.Defense.Provinces)
        {
            var local = new HashSet<string>(StringComparer.Ordinal);
            foreach (var threat in province.Threats)
                if (threat.Bombardment && threat.ApproachVerified && threat.MinimumApproachPasses <= 1
                    && threat.Unit.IsAtSea && !threat.Unit.IsTransport && Enemy(pass, threat.Unit.OwnerTag))
                {
                    pass.threatSeas[threat.Unit.ProvinceId] = Strength(threat.Unit);
                    local.Add(threat.Unit.ProvinceId);
                }
            if (local.Count == 0) continue;
            var topology = pass.world.GetTopology(province.ProvinceId); if (topology == null) continue;
            foreach (string sea in topology.SeaNeighbors)
            {
                if (!pass.guards.TryGetValue(sea, out var threats)) pass.guards[sea] = threats = new HashSet<string>(StringComparer.Ordinal);
                threats.UnionWith(local);
            }
        }
        foreach (string sea in new List<string>(pass.threatSeas.Keys))
        {
            double total = 0;
            foreach (var unit in Observe(pass, sea).KnownUnits)
                if (unit.IsAtSea && !unit.IsTransport && Enemy(pass, unit.OwnerTag)) total += Strength(unit);
            if (total > 0) pass.threatSeas[sea] = total; else pass.threatSeas.Remove(sea);
        }
        var retained = new HashSet<string>(StringComparer.Ordinal);
        foreach (var unit in pass.world.OwnUnits) if (unit.IsAtSea && !unit.IsTransport && unit.Amount > 0)
        {
            retained.Add(unit.ProvinceId);
            if (context.Commitments.InspectNavalForce(Scope(unit), out int available).Success)
                context.Commitments.UpdateNavalProtection(Scope(unit, Math.Min(available, Protection(pass, unit))));
        }
        context.Commitments.ReleaseNavalProtections(retained);
        return pass;
    }
    static double Strength(WorldUnitRead unit) => unit.Amount * (double)MilitaryTierRules.Strength(unit.Tier, !unit.IsTransport)
        * ArmyExperienceRules.CombatMultiplier(unit.ExperienceTier);
    static bool Enemy(Pass pass, string tag)
    {
        if (string.IsNullOrEmpty(tag) || tag == pass.context.CountryTag) return false;
        if (!pass.enemies.TryGetValue(tag, out bool result)) pass.enemies[tag] = result = pass.world.GetRelationship(tag).AtWar;
        return result;
    }
    static WorldUnitObservation Observe(Pass pass, string id)
    {
        if (!pass.observations.TryGetValue(id, out var result)) pass.observations[id] = result = pass.world.GetUnitsAt(id);
        return result;
    }
    static bool Known(Pass pass, string id) => Observe(pass, id).IsComplete;
    static bool Safe(Pass pass, string id)
    {
        var observation = Observe(pass, id); if (!observation.IsComplete || pass.targets.Contains(id) || pass.busy.Contains(id)) return false;
        foreach (var unit in observation.KnownUnits) if (Enemy(pass, unit.OwnerTag)) return false;
        return true;
    }
    static int Protection(Pass pass, WorldUnitRead unit, string response = null)
    {
        double threat = 0;
        if (pass.guards.TryGetValue(unit.ProvinceId, out var sources))
        {
            var ordered = new List<string>(sources); ordered.Sort(StringComparer.Ordinal);
            foreach (string source in ordered) if (source != response && pass.threatSeas.TryGetValue(source, out double power)) threat += power;
        }
        double one = MilitaryTierRules.Strength(unit.Tier, true) * ArmyExperienceRules.CombatMultiplier(unit.ExperienceTier);
        return (int)Math.Min(unit.Amount, Math.Ceiling(threat * BotNavalPolicy.ThreatMargin / Math.Max(.001, one)));
    }
    static BotForceRequirement Scope(WorldUnitRead unit, int quantity = 1) => new BotForceRequirement {
        provinceId = unit.ProvinceId, quantity = quantity, tier = unit.Tier, experienceTier = unit.ExperienceTier, atSea = true };
    static int Available(Pass pass, WorldUnitRead unit)
        => pass.context.Commitments.InspectNavalForce(Scope(unit), out int available).Success ? Math.Min(unit.Amount, available) : 0;

    internal void Process(BotCountryTurnContext context)
    {
        if (owner == null || owner.armyManager == null || !context.World.IsReady || context.Defense == null || context.Strategy == null) return;
        var pass = Build(context);
        var fleets = new List<WorldUnitRead>();
        foreach (var unit in pass.world.OwnUnits) if (unit.IsAtSea && !unit.IsTransport && unit.Amount > 0) fleets.Add(unit);
        fleets.Sort((a, b) => { int source = string.CompareOrdinal(a.ProvinceId, b.ProvinceId);
            return source != 0 ? source : a.Tier != b.Tier ? a.Tier.CompareTo(b.Tier) : a.ExperienceTier.CompareTo(b.ExperienceTier); });
        AttackLandOpportunities(pass, fleets);
        foreach (var plan in pass.plans) if (plan.naval != null && (plan.naval.escortMissionId > 0 || plan.naval.jointOperationId > 0)
            && plan.naval.orderId > 0 && plan.naval.createdTurn == context.Turn)
            pass.attempts++;
        int sources = 0;
        // Geçerli eski niyetler yeni hedeflerden önce gelir; emir kabulü varış sayılmaz.
        foreach (var plan in pass.plans)
        {
            if (plan.naval == null || (int)plan.status >= (int)BotPlanStatus.Completed || plan.naval.escortMissionId > 0 || plan.naval.jointOperationId > 0) continue;
            var data = plan.naval; pass.ownedIntents.Add(data.currentId);
            if (pass.busy.Contains(data.currentId)) continue;
            if (EscortOwnsSource(pass.plans, data.currentId)) { Wait(pass, "escort_diversion_rejected", plan.id); continue; }
            if (data.orderId > 0) { pass.targets.Add(data.targetId); Wait(pass, "naval_pending", plan.id); continue; }
            if (data.result == BotResolutionState.Failed || data.result == BotResolutionState.Cancelled || data.result == BotResolutionState.Unobserved
                || context.Turn - data.createdTurn >= BotNavalPolicy.IntentTurns || context.Turn - data.lastProgressTurn >= BotNavalPolicy.StalledTurns
                || !Enemy(pass, data.enemyTag)) { Close(pass, plan); continue; }
            WorldUnitRead? found = OwnFleet(pass, data.currentId, data.tier, data.experienceTier);
            if (!found.HasValue || found.Value.Tier != data.tier || found.Value.ExperienceTier != data.experienceTier
                || found.Value.Amount < data.quantity || !Known(pass, data.targetId)) { Close(pass, plan); continue; }
            if (sources++ >= BotNavalPolicy.Sources) { pass.limited = true; break; }
            var selected = Choose(pass, found.Value, data.targetId, data.stationId, plan.id, data.quantity, data.remainingPath, data.enemyTag);
            if (selected == null) { Close(pass, plan); continue; }
            pass.attempts++; Submit(pass, selected);
        }
        int start = fleets.Count == 0 ? 0 : (context.Turn - 1) % fleets.Count;
        for (int i = 0; i < fleets.Count && sources < BotNavalPolicy.Sources; i++)
        {
            var unit = fleets[(start + i) % fleets.Count];
            if (pass.busy.Contains(unit.ProvinceId) || pass.ownedIntents.Contains(unit.ProvinceId) || EscortOwnsSource(pass.plans, unit.ProvinceId)) continue;
            if (pass.attempts >= BotNavalPolicy.Actions) { pass.limited = true; break; }
            pass.observations.Clear();
            sources++; var selected = Choose(pass, unit);
            if (selected != null) { pass.attempts++; Submit(pass, selected); }
        }
        if (pass.accepted == 0 || pass.limited) Wait(pass, pass.limited ? "naval_limit" : pass.failure);
    }
    internal void ProcessLandOpportunities(BotCountryTurnContext context)
    {
        if (owner?.armyManager == null || !context.World.IsReady || context.Defense == null || context.Strategy == null) return;
        AttackLandOpportunities(Build(context), context.World.OwnUnits);
    }
    void AttackLandOpportunities(Pass pass, IReadOnlyList<WorldUnitRead> fleets)
    {
        // Eski intikal niyeti ve stratejik kotalar bugünkü kara hedefinin ateşini engellemez.
        foreach (var fleet in fleets)
        {
            if (!fleet.IsAtSea || fleet.IsTransport || fleet.Amount <= 0) continue;
            pass.observations.Clear();
            var selected = LandOpportunity(pass, fleet);
            if (selected != null) Submit(pass, selected);
        }
    }
    Candidate LandOpportunity(Pass pass, WorldUnitRead unit)
    {
        int quantity = Available(pass, unit);
        if (!owner.armyManager.ReadNavalAttack(unit, quantity, id => Known(pass, id), false, true,
            out var request, out var preview, out int distance)) return null;
        WorldUnitRead? enemy = null;
        foreach (var resident in Observe(pass, request.TargetId).KnownUnits)
            if (Enemy(pass, resident.OwnerTag) && (!resident.IsAtSea || resident.IsTransport)) { enemy = resident; break; }
        if (!enemy.HasValue) return null;
        var estimate = preview.Encounters[0];
        var candidate = new Candidate { unit = unit, enemy = enemy.Value, request = request,
            cost = pass.context.Evaluate(request).Cost, landOpportunity = true, station = unit.ProvinceId,
            path = new List<string> { unit.ProvinceId }, score = estimate.defenderLosses,
            evidence = new BotNavalDecision { quantity = quantity, tier = unit.Tier, experienceTier = unit.ExperienceTier,
                movementRange = MilitaryTierRules.ShipRange(unit.Tier), attackRange = MilitaryTierRules.ShipRange(unit.Tier), targetDistance = distance,
                coastal = !enemy.Value.IsAtSea, transportTarget = enemy.Value.IsTransport, enemyTag = enemy.Value.OwnerTag,
                beforeEnemyDirectOrders = owner.armyManager.ReadNavalOrderPrecedes(unit.OwnerTag, enemy.Value.OwnerTag, pass.context.Turn),
                objectiveId = request.TargetId, stationId = unit.ProvinceId, expectedLosses = estimate.attackerLosses,
                expectedEnemyLosses = estimate.defenderLosses, expectedSurvivors = estimate.attackerSurvivors,
                purposeCode = enemy.Value.IsTransport ? "naval_transport_interception" : "naval_coastal_fire" } };
        foreach (var plan in pass.plans)
            if (OpenNaval(plan) && plan.naval.orderId == 0 && plan.naval.escortMissionId == 0 && plan.naval.jointOperationId == 0
                && plan.naval.currentId == unit.ProvinceId && plan.naval.tier == unit.Tier && plan.naval.experienceTier == unit.ExperienceTier)
            { candidate.planId = plan.id; break; }
        return candidate;
    }
    static WorldUnitRead? OwnFleet(Pass pass, string id, int tier = 0, int rank = -1)
    {
        foreach (var unit in pass.world.GetUnitsAt(id).KnownUnits)
            if (unit.OwnerTag == pass.context.CountryTag && unit.IsAtSea && !unit.IsTransport && (tier <= 0 || unit.Tier == tier) && (rank < 0 || unit.ExperienceTier == rank)) return unit;
        return null;
    }
    static bool EscortOwnsSource(IReadOnlyList<BotPlanMemory> plans, string id)
    {
        foreach (var plan in plans) if ((int)plan.status < (int)BotPlanStatus.Completed && plan.escort?.escortId == id) return true;
        return false;
    }
    internal void RefreshProtection(BotCountryTurnContext context)
    { if (context.Defense != null && context.Strategy != null && owner?.armyManager != null) Build(context); }

    internal GameplayActionOutcome SubmitJointTransport(BotCountryTurnContext context, long plan, WorldUnitRead unit,
        ArmyActionRequest request, BotDecisionInput decision)
    {
        if (request?.Kind != ArmyActionKind.SeaMovement || !unit.IsAtSea || !unit.IsTransport)
            return new GameplayActionOutcome(ActionOutcomeKind.Rejected, new GameplayActionValidation(ActionFailure.InvalidUnit, "Geçerli transport deniz adımı gerekli."));
        return BotJointOperations.SubmitTransition(context, plan, unit, request, decision);
    }

    // Aynı shared preview/koruma/Submit hattı; joint owner hasarı yalnız sonraki gerçek durumda kullanır.
    internal long RequestJointFire(BotCountryTurnContext context, long parent, string target, string transportSea)
    {
        var pass = Build(context); WorldUnitRead? enemy = null;
        int accepted = 0;
        foreach (var plan in pass.plans) if (plan.naval?.orderId > 0 && plan.naval.createdTurn == context.Turn) accepted++;
        if (accepted >= BotNavalPolicy.Actions || pass.targets.Contains(target)) return 0;
        var observation = context.World.GetUnitsAt(target); if (!observation.IsComplete) return 0;
        foreach (var unit in observation.KnownUnits) if (!unit.IsAtSea && Enemy(pass, unit.OwnerTag))
        { if (enemy.HasValue) return 0; enemy = unit; }
        if (!enemy.HasValue) return 0;
        int count = 0;
        foreach (var fleet in context.World.OwnUnits)
        {
            if (!fleet.IsAtSea || fleet.IsTransport || fleet.ProvinceId == transportSea || pass.busy.Contains(fleet.ProvinceId)
                || EscortOwnsSource(pass.plans, fleet.ProvinceId)) continue;
            bool assigned = false;
            foreach (var plan in pass.plans) if (OpenNaval(plan) && plan.naval.currentId == fleet.ProvinceId) { assigned = true; break; }
            if (assigned) continue;
            if (count++ >= BotNavalPolicy.Sources) break;
            int quantity = Available(pass, fleet) - Protection(pass, fleet); if (quantity <= 0) continue;
            var request = new ArmyActionRequest(context.CountryTag, fleet.ProvinceId, target, quantity, fleet.Tier, ArmyActionKind.Bombardment, fleet.ExperienceTier, fleet.IsTransport);
            var quote = owner.armyManager.GetCombatPreview(request, out var preview);
            if (!quote.Legal || preview.Encounters.Count != 1) continue;
            var estimate = preview.Encounters[0];
            if (estimate.defenderLosses <= 0 || estimate.attackerSurvivors < 1
                || estimate.attackerLosses / (double)quantity > BotNavalPolicy.MaximumLossFraction
                || estimate.defenderLosses * (double)MilitaryTierRules.UnitCost(enemy.Value.Tier, false)
                    < estimate.attackerLosses * (double)MilitaryTierRules.UnitCost(fleet.Tier, true) * BotNavalPolicy.MinimumExchange
                || Exposed(pass, fleet, fleet.ProvinceId, estimate.attackerSurvivors, null, false)) continue;
            var candidate = new Candidate { unit = fleet, enemy = enemy.Value, request = request, cost = quote.Cost,
                station = fleet.ProvinceId, path = new List<string> { fleet.ProvinceId }, jointParent = parent, score = 1,
                evidence = new BotNavalDecision { quantity = quantity, tier = fleet.Tier, experienceTier = fleet.ExperienceTier,
                    movementRange = MilitaryTierRules.ShipRange(fleet.Tier), attackRange = MilitaryTierRules.ShipRange(fleet.Tier),
                    enemyTag = enemy.Value.OwnerTag, objectiveId = target, stationId = fleet.ProvinceId, purposeCode = "joint_coastal_fire",
                    expectedLosses = estimate.attackerLosses, expectedEnemyLosses = estimate.defenderLosses, expectedSurvivors = estimate.attackerSurvivors } };
            Submit(pass, candidate); return candidate.submittedPlan;
        }
        return 0;
    }
    static bool OpenNaval(BotPlanMemory plan) => plan.naval != null && !BotMemoryStore.Terminal(plan.status);

    // Stage 14 yalnız amaç/atama sahibidir. Ortak preview, quote, Acquire/Execute ve naval order belleği burada kalır.
    internal long SubmitProtection(BotCountryTurnContext context, long mission, WorldUnitRead fleet,
        ArmyActionRequest request, List<string> path, string station, string sea, WorldUnitRead? threat)
    {
        if (owner?.armyManager == null || request == null || (request.Kind != ArmyActionKind.SeaMovement && request.Kind != ArmyActionKind.NavalAttack)) return 0;
        bool validOwner = false;
        foreach (var plan in context.Memory.ReadPlans()) if (plan.id == mission && plan.status == BotPlanStatus.Active && plan.escort != null
            && plan.escort.escortId == fleet.ProvinceId && plan.escort.forceAmount > 0) validOwner = true;
        if (!validOwner) return 0;
        var pass = Build(context);
        var quote = context.Evaluate(request); if (!quote.Legal || pass.busy.Contains(fleet.ProvinceId) || pass.targets.Contains(request.TargetId)) return 0;
        var evidence = new BotNavalDecision { quantity = request.Quantity, tier = fleet.Tier, experienceTier = fleet.ExperienceTier,
            movementRange = MilitaryTierRules.ShipRange(fleet.Tier), attackRange = MilitaryTierRules.ShipRange(fleet.Tier),
            objectiveId = threat?.ProvinceId ?? sea, stationId = station, escortMissionId = mission,
            purposeCode = threat.HasValue ? "escort_threat_removal" : "escort_rendezvous" };
        if (threat.HasValue)
        {
            var legality = owner.armyManager.GetCombatPreview(request, out var preview);
            if (!legality.Legal || preview.Encounters.Count != 1) return 0;
            var estimate = preview.Encounters[0];
            if (!estimate.attackerWon || estimate.defenderSurvivors != 0 || estimate.attackerSurvivors < 1
                || estimate.attackerLosses / (double)request.Quantity > BotNavalPolicy.MaximumLossFraction
                || Exposed(pass, fleet, request.TargetId, estimate.attackerSurvivors, request.TargetId, true)) return 0;
            evidence.expectedLosses = estimate.attackerLosses; evidence.expectedEnemyLosses = estimate.defenderLosses;
            evidence.expectedSurvivors = estimate.attackerSurvivors; evidence.enemyTag = threat.Value.OwnerTag;
            var reach = new Dictionary<string, int>();
            if (!owner.armyManager.ReadObservedNavalReach(context.CountryTag, fleet.ProvinceId, fleet.Tier, reach,
                id => pass.world.GetUnitsAt(id).IsComplete) || !reach.TryGetValue(request.TargetId, out evidence.targetDistance)) return 0;
        }
        else if (Exposed(pass, fleet, request.TargetId, request.Quantity, null, false)) return 0;
        var candidate = new Candidate { unit = fleet, enemy = threat.GetValueOrDefault(), supportArea = sea,
            request = request, cost = quote.Cost, evidence = evidence, path = path, station = station, escortParent = mission, score = 1 };
        try { Submit(pass, candidate); return candidate.submittedPlan; }
        catch { context.Memory.SetPlanStatus(mission, BotPlanStatus.Invalidated, "escort_closed"); throw; }
    }
    Candidate Choose(Pass pass, WorldUnitRead unit, string retainedTarget = null, string retainedStation = null, long plan = 0, int intended = int.MaxValue, IReadOnlyList<string> retainedPath = null, string retainedEnemy = null)
    {
        if (pass.busy.Contains(unit.ProvinceId) || !Known(pass, unit.ProvinceId)) return null;
        int free = Math.Min(Available(pass, unit), intended); if (free <= 0) { pass.failure = "naval_protection"; return null; }
        List<List<string>> positions;
        if (retainedPath != null)
        {
            if (!owner.armyManager.ReadNavalPathValid(pass.context.CountryTag, unit.ProvinceId, retainedPath, id => Safe(pass, id), unit))
            { pass.failure = "naval_blocked"; return null; }
            positions = new List<List<string>> { new List<string> { unit.ProvinceId } };
            if (retainedPath.Count > 1) positions.Add(new List<string>(retainedPath));
        }
        else
        {
            positions = owner.armyManager.ReadNavalPositions(pass.context.CountryTag, unit.ProvinceId, id => Safe(pass, id), out bool limited, unit);
            pass.limited |= limited;
        }
        var currentReach = new Dictionary<string, int>();
        Candidate best = null;
        foreach (var path in positions)
        {
            string position = path[path.Count - 1];
            // Mevcut niyetin hedefi korunur; küçük skor farklarıyla başka kıyıya sapılmaz.
            if (retainedStation != null && position != unit.ProvinceId && position != retainedStation) continue;
            if (pass.reachQueries++ >= BotNavalPolicy.ReachQueries) { pass.limited = true; break; }
            var reach = new Dictionary<string, int>();
            if (!owner.armyManager.ReadObservedNavalReach(pass.context.CountryTag, position, unit.Tier, reach, id => Known(pass, id)))
            { pass.limited = true; continue; }
            if (position == unit.ProvinceId) currentReach = reach;
            var ids = new List<string>(reach.Keys); ids.Sort(StringComparer.Ordinal); int targets = 0;
            foreach (string target in ids)
            {
                if (retainedTarget != null && target != retainedTarget) continue;
                if (pass.targets.Contains(target) || !pass.world.TryGetProvince(target, out var province) || !province.IsObserved) continue;
                var observation = Observe(pass, target); if (!observation.IsComplete) { pass.failure = "naval_unknown"; continue; }
                WorldUnitRead? enemy = null; int count = 0;
                foreach (var resident in observation.KnownUnits) if (resident.Amount > 0 && Enemy(pass, resident.OwnerTag)) { enemy = resident; count++; }
                if (count == 0 || (retainedEnemy != null && enemy.Value.OwnerTag != retainedEnemy)) continue;
                if (count != 1) { pass.failure = "naval_unknown"; continue; }
                bool transport = enemy.Value.IsAtSea && enemy.Value.IsTransport;
                bool beforeLanding = transport && owner.armyManager.ReadNavalOrderPrecedes(pass.context.CountryTag, enemy.Value.OwnerTag, pass.context.Turn);
                // Bir düşman doğrudan çıkarması önce çözülebiliyorsa pre-landing fırsatı sayılmaz.
                if (transport && position == unit.ProvinceId && !beforeLanding)
                { Reject(pass, target, "naval_transport_timing"); continue; }
                if (targets++ >= BotNavalPolicy.TargetsPerReach) { pass.limited = true; break; }
                if (plan == 0 && Cooling(pass, unit.ProvinceId, target)) continue;
                // Kıyı: gerçek düşman garnizonu + aktif kara hedefi/teması veya kendi kıyısına ateş eden kaynak.
                bool localThreat = pass.threatSeas.ContainsKey(target);
                if (province.IsLand && !UsefulCoast(pass, target)) continue;
                if (position != unit.ProvinceId && (pass.context.Strategy.Posture == BotStrategicPosture.Recovery
                    || pass.context.Strategy.Posture == BotStrategicPosture.PeaceSeeking) && !localThreat) continue;
                int protectedQuantity = Protection(pass, unit, position == unit.ProvinceId && localThreat ? target : null);
                int amount = Math.Min(free, Math.Max(0, unit.Amount - protectedQuantity));
                if (amount < 1) { pass.failure = "naval_protection"; continue; }
                // Küçük miktar ızgarası; zayıf gemiyi feda etme veya daima tüm yığını gönderme yoktur.
                foreach (int quantity in Quantities(amount))
                {
                    if (pass.previews++ >= BotNavalPolicy.Previews) { pass.limited = true; break; }
                    if (!owner.armyManager.ReadNavalProjection(pass.context.CountryTag, unit.ProvinceId, position, target, quantity,
                        reach[target], enemy.Value, out var estimate, unit)) { pass.failure = "naval_range"; continue; }
                    double ownCost = estimate.attackerLosses * (double)MilitaryTierRules.UnitCost(unit.Tier, true);
                    double enemyCost = estimate.defenderLosses * (double)MilitaryTierRules.UnitCost(enemy.Value.Tier, province.IsSea && !enemy.Value.IsTransport);
                    if (estimate.attackerSurvivors < 1 || estimate.defenderLosses < 1
                        || (!province.IsLand && !enemy.Value.IsTransport && !estimate.attackerWon)
                        || estimate.attackerLosses / (double)quantity > BotNavalPolicy.MaximumLossFraction
                        || enemyCost <= ownCost * BotNavalPolicy.MinimumExchange) { Reject(pass, target, "naval_risk", enemyCost, ownCost); continue; }
                    string next = target; ArmyActionKind action = province.IsLand ? ArmyActionKind.Bombardment : ArmyActionKind.NavalAttack;
                    if (position != unit.ProvinceId)
                    {
                        next = null;
                        // Farthest still-authoritative prefix; fleet level 2/3 can use its actual full reach.
                        for (int i = 1; i < path.Count; i++) if (currentReach.ContainsKey(path[i])) next = path[i]; else break;
                        if (next == null) { pass.failure = "naval_blocked"; continue; }
                        action = ArmyActionKind.SeaMovement;
                    }
                    // Görülen yakın karşı kuvvet; bilinmeyen filolar sıfır kabul edilmez ve güvenlik garantisi verilmez.
                    string arrival = action == ArmyActionKind.SeaMovement ? next : province.IsSea && estimate.attackerWon ? target : unit.ProvinceId;
                    int remaining = action == ArmyActionKind.SeaMovement ? quantity : estimate.attackerSurvivors;
                    if (Exposed(pass, unit, arrival, remaining, target, action != ArmyActionKind.SeaMovement))
                    { Reject(pass, target, "naval_risk", enemyCost, ownCost); continue; }
                    var request = new ArmyActionRequest(pass.context.CountryTag, unit.ProvinceId, next, quantity, unit.Tier, action, unit.ExperienceTier, unit.IsTransport);
                    var quote = pass.context.Evaluate(request);
                    if (!quote.Legal) { pass.failure = quote.Failure == ActionFailure.InsufficientMovementPoints ? "naval_wait_points" : "naval_range"; continue; }
                    // Kaynakta gerçek saldırı için Stage 2'nin aynı canlı ortak tahmini tekrar kullanılır.
                    if (action != ArmyActionKind.SeaMovement)
                    {
                        var legal = owner.armyManager.GetCombatPreview(request, out var preview);
                        if (!legal.Legal || preview.Encounters.Count != 1) continue;
                        estimate = preview.Encounters[0];
                    }
                    double normalizedGain = enemyCost / Math.Max(.001, MilitaryTierRules.UnitCost(1, true));
                    if (transport) normalizedGain = Math.Min(BotTransportPolicy.CargoValueLimit, normalizedGain);
                    double score = normalizedGain - ownCost * BotNavalPolicy.MinimumExchange / Math.Max(.001, MilitaryTierRules.UnitCost(1, true))
                        + (transport ? BotTransportPolicy.CargoBonus * Math.Min(1, estimate.defenderLosses / (double)Math.Max(1, enemy.Value.Amount)) : 0)
                        + (transport && UsefulCoast(pass, target) ? BotNavalPolicy.LandObjectiveValue : 0)
                        + (localThreat ? BotNavalPolicy.LocalThreatValue : pass.landTargets.Contains(target) ? BotNavalPolicy.LandObjectiveValue : BotNavalPolicy.OpportunityValue)
                        - BotNavalPolicy.PointWeight * quote.Cost.MovementPoints - BotNavalPolicy.StepWeight * (path.Count - 1);
                    if (score <= 0) continue;
                    var candidate = new Candidate { unit = unit, enemy = enemy.Value, request = request, cost = quote.Cost, station = position,
                        planId = plan, path = new List<string>(path), score = score, evidence = new BotNavalDecision { quantity = quantity, tier = unit.Tier,
                            experienceTier = unit.ExperienceTier, movementRange = MilitaryTierRules.ShipRange(unit.Tier),
                            attackRange = MilitaryTierRules.ShipRange(unit.Tier), targetDistance = reach[target], protectedQuantity = protectedQuantity,
                            coastal = province.IsLand, transportTarget = transport, beforeEnemyDirectOrders = position == unit.ProvinceId && beforeLanding,
                            enemyTag = enemy.Value.OwnerTag, objectiveId = target, stationId = position, expectedLosses = estimate.attackerLosses,
                            expectedEnemyLosses = estimate.defenderLosses, expectedSurvivors = estimate.attackerSurvivors,
                            purposeCode = transport ? "naval_transport_interception" : localThreat ? "naval_local_response" : province.IsLand ? "naval_coastal_fire" : "naval_combat" } };
                    if (best == null || candidate.score > best.score || (candidate.score == best.score && candidate.request.Quantity < best.request.Quantity)) best = candidate;
                }
                if (pass.previews >= BotNavalPolicy.Previews) break;
            }
            if (best != null && best.request.Kind != ArmyActionKind.SeaMovement) break;
            if (pass.previews >= BotNavalPolicy.Previews) break;
        }
        return best;
    }
    static IEnumerable<int> Quantities(int amount)
    {
        var quantities = new SortedSet<int> { 1, Math.Max(1, amount / 2 + amount % 2), amount };
        foreach (int quantity in quantities) yield return quantity;
    }
    static bool UsefulCoast(Pass pass, string target)
    {
        if (pass.landTargets.Contains(target)) return true;
        var topology = pass.world.GetTopology(target); if (topology == null) return false;
        foreach (string neighbor in topology.LandNeighbors)
            if (pass.world.TryGetProvince(neighbor, out var province) && province.ControllerTag == pass.context.CountryTag) return true;
        return false;
    }
    static bool Cooling(Pass pass, string source, string target)
    {
        foreach (var plan in pass.plans) if (plan.naval != null && (int)plan.status >= (int)BotPlanStatus.Completed
            && plan.naval.currentId == source && plan.naval.targetId == target && plan.naval.result != BotResolutionState.Applied
            && pass.context.Turn - plan.updatedTurn < BotNavalPolicy.Cooldown) return true;
        return false;
    }
    bool Exposed(Pass pass, WorldUnitRead unit, string position, int quantity, string attackedTarget, bool attacking)
    {
        if (pass.exposureLimited.Contains(position)) return true;
        if (!pass.exposures.TryGetValue(position, out var threats))
        {
            threats = new List<WorldUnitRead>(); pass.exposures[position] = threats;
            var pending = new Queue<(string id, int distance)>(); var seen = new HashSet<string>(StringComparer.Ordinal) { position };
            pending.Enqueue((position, 0));
            while (pending.Count > 0)
            {
                var item = pending.Dequeue(); var observation = Observe(pass, item.id);
                foreach (var enemy in observation.KnownUnits)
                    if (enemy.IsAtSea && !enemy.IsTransport && Enemy(pass, enemy.OwnerTag))
                    { if (threats.Count >= BotNavalPolicy.ExposureThreats) { pass.exposureLimited.Add(position); pass.limited = true; return true; } threats.Add(enemy); }
                if (item.distance >= MilitaryTierRules.ShipRange(3)) continue;
                var topology = pass.world.GetTopology(item.id); if (topology == null) continue;
                foreach (string neighbor in topology.SeaNeighbors) if (!seen.Contains(neighbor))
                {
                    if (seen.Count >= BotNavalPolicy.ExposureLocations) { pass.exposureLimited.Add(position); pass.limited = true; return true; }
                    seen.Add(neighbor); pending.Enqueue((neighbor, item.distance + 1));
                }
            }
        }
        double power = quantity * (double)MilitaryTierRules.Strength(unit.Tier, true) * ArmyExperienceRules.CombatMultiplier(unit.ExperienceTier);
        double exposure = 0;
        foreach (var enemy in threats)
        {
            // Yalnız tamamen yok olması beklenen seçili hedef çıkarılır; ulaşma veya gelecekteki zafer koruma sayılmaz.
            if (attacking && enemy.ProvinceId == attackedTarget) continue;
            if (pass.approaches++ >= BotNavalPolicy.ThreatApproaches) { pass.limited = true; return true; }
            if (pass.world.CanApproach(enemy, position) == true) exposure += Strength(enemy);
        }
        return exposure > power * BotNavalPolicy.ExposureRatio; // Ortak profil göstergesi, ayrı savaş/zayiat formülü değildir.
    }
    static void Reject(Pass pass, string target, string reason, double gain = 0, double loss = 0)
    {
        pass.failure = reason;
        if (pass.alternatives.Count < BotMemoryLimits.Alternatives)
            pass.alternatives.Add(new BotDecisionAlternative { candidateId = target, rejectionCode = reason,
                hasScore = true, score = gain, hasRisk = true, risk = loss });
    }
    void Submit(Pass pass, Candidate candidate)
    {
        bool escort = candidate.escortParent > 0;
        string objective = escort && candidate.request.Kind == ArmyActionKind.SeaMovement ? candidate.supportArea : candidate.enemy.ProvinceId;
        // Yeniden giriş/ilk kabulden sonraki gerçek durum: eski gözlem önbelleği kullanılmaz.
        pass.observations.Clear();
        var unit = OwnFleet(pass, candidate.unit.ProvinceId, candidate.unit.Tier, candidate.unit.ExperienceTier);
        if (!unit.HasValue || unit.Value.Tier != candidate.unit.Tier || unit.Value.ExperienceTier != candidate.unit.ExperienceTier
            || Available(pass, unit.Value) < candidate.request.Quantity || !Known(pass, objective)) return;
        if (!candidate.landOpportunity && !escort && EscortOwnsSource(pass.context.Memory.ReadPlans(), candidate.unit.ProvinceId)) return;
        if (!candidate.landOpportunity && (candidate.request.Kind != ArmyActionKind.SeaMovement || !escort))
        {
            if (!pass.world.GetRelationship(candidate.enemy.OwnerTag).AtWar) return;
            var targetObservation = pass.world.GetUnitsAt(objective); int hostile = 0; bool sameEnemy = false;
            foreach (var resident in targetObservation.KnownUnits)
                if (pass.world.GetRelationship(resident.OwnerTag).AtWar)
                {
                    hostile++;
                    sameEnemy |= resident.OwnerTag == candidate.enemy.OwnerTag && resident.Amount == candidate.enemy.Amount
                        && resident.Tier == candidate.enemy.Tier && resident.ExperienceTier == candidate.enemy.ExperienceTier
                        && resident.IsAtSea == candidate.enemy.IsAtSea && resident.IsTransport == candidate.enemy.IsTransport;
                }
            if (!targetObservation.IsComplete || hostile != 1 || !sameEnemy) return;
            if (candidate.enemy.IsTransport && !owner.armyManager.ReadNavalOrderPrecedes(pass.context.CountryTag, candidate.enemy.OwnerTag, pass.context.Turn)
                && candidate.request.Kind == ArmyActionKind.NavalAttack) return;
        }
        int protection = candidate.landOpportunity ? 0 : Protection(pass, unit.Value, candidate.request.Kind != ArmyActionKind.SeaMovement
            && pass.threatSeas.ContainsKey(candidate.enemy.ProvinceId) ? candidate.enemy.ProvinceId : null);
        if (unit.Value.Amount - protection < candidate.request.Quantity) return;
        var quote = pass.context.Evaluate(candidate.request); if (!quote.Legal || !quote.Cost.Equals(candidate.cost)) return;
        if (candidate.request.Kind != ArmyActionKind.SeaMovement)
        {
            var legality = owner.armyManager.GetCombatPreview(candidate.request, out var preview);
            if (!legality.Legal || preview.Encounters.Count == 0 || (!candidate.landOpportunity && preview.Encounters.Count != 1)) return;
            var estimate = preview.Encounters[0];
            if (!candidate.landOpportunity && (estimate.attackerSurvivors <= 0 || estimate.defenderLosses < candidate.evidence.expectedEnemyLosses
                || estimate.attackerLosses > candidate.evidence.expectedLosses)) return;
        }
        long planId = candidate.planId;
        if (planId == 0)
        {
            int open = 0; foreach (var plan in pass.context.Memory.ReadPlans()) if ((int)plan.status < (int)BotPlanStatus.Completed) open++;
            if (open >= BotMemoryLimits.OpenPlans - 4) { pass.limited = true; return; }
            var references = new List<BotPlanReference> {
                new BotPlanReference { kind = BotReferenceKind.Province, entityId = candidate.station, intentCode = "naval_station" },
                new BotPlanReference { kind = BotReferenceKind.Province, entityId = objective, intentCode = "naval_target" } };
            if (!escort || candidate.request.Kind == ArmyActionKind.NavalAttack)
                references.Add(new BotPlanReference { kind = BotReferenceKind.Relationship, countryTag = candidate.enemy.OwnerTag,
                    relationship = BotRelationshipRequirement.War, intentCode = "naval_war" });
            planId = pass.context.Memory.CreatePlan(BotNavalPolicy.Category, references, candidate.escortParent > 0 ? candidate.escortParent : candidate.jointParent);
        }
        if (!pass.context.Memory.SetPlanStatus(planId, BotPlanStatus.Active, "naval_move"))
        { pass.context.Memory.SetPlanStatus(planId, BotPlanStatus.Invalidated, "naval_failed"); return; }
        var updatedReferences = new List<BotPlanReference> {
            new BotPlanReference { kind = BotReferenceKind.Province, entityId = candidate.station, intentCode = "naval_station" },
            new BotPlanReference { kind = BotReferenceKind.Province, entityId = objective, intentCode = "naval_target" } };
        if (!escort || candidate.request.Kind == ArmyActionKind.NavalAttack)
            updatedReferences.Add(new BotPlanReference { kind = BotReferenceKind.Relationship, countryTag = candidate.enemy.OwnerTag,
                relationship = BotRelationshipRequirement.War, intentCode = "naval_war" });
        if (!pass.context.Memory.ReplaceReferences(planId, updatedReferences))
        { pass.context.Memory.SetPlanStatus(planId, BotPlanStatus.Invalidated, "naval_failed"); return; }
        var data = new BotNavalIntent { currentId = unit.Value.ProvinceId, stationId = candidate.station, targetId = objective,
            enemyTag = escort && candidate.request.Kind == ArmyActionKind.SeaMovement ? null : candidate.enemy.OwnerTag,
            escortMissionId = candidate.escortParent, jointOperationId = candidate.jointParent, quantity = candidate.request.Quantity, tier = unit.Value.Tier, experienceTier = unit.Value.ExperienceTier,
            createdTurn = pass.context.Turn, lastProgressTurn = pass.context.Turn, action = candidate.request.Kind, reasonCode = "naval_move",
            remainingPath = new List<string>(candidate.path) };
        if (candidate.planId > 0) foreach (var plan in pass.plans) if (plan.id == candidate.planId)
        { data.createdTurn = plan.naval.createdTurn; data.lastProgressTurn = plan.naval.lastProgressTurn; }
        if (!pass.context.Memory.UpdateNaval(planId, data))
        { pass.context.Memory.SetPlanStatus(planId, BotPlanStatus.Invalidated, "naval_failed"); return; }
        if (!pass.context.Commitments.UpdateNavalProtection(Scope(unit.Value, protection)).Success)
        { pass.context.Memory.SetPlanStatus(planId, BotPlanStatus.Cancelled, "naval_failed"); return; }
        var key = pass.context.Commitments.CreateIdentity();
        var held = pass.context.Commitments.Acquire(key, new BotCommitmentRequest { planId = planId, purposeCode = BotNavalPolicy.Category,
            reasonCode = "naval_move", kind = BotCommitmentKind.Action, lifetime = BotCommitmentLifetime.Phase,
            priority = escort || pass.threatSeas.ContainsKey(objective) ? BotCommitmentPriority.Emergency : BotCommitmentPriority.Normal,
            money = quote.Cost.Money, movementPoints = quote.Cost.MovementPoints, diplomacyPoints = quote.Cost.DiplomacyPoints,
            forces = new List<BotForceRequirement> { Scope(unit.Value, candidate.request.Quantity) } });
        if (!held.Success) { pass.context.Memory.SetPlanStatus(planId, BotPlanStatus.Cancelled, "naval_failed");
            RestoreProtection(pass, unit.Value); return; }
        string reason = candidate.request.Kind == ArmyActionKind.SeaMovement ? "naval_move"
            : candidate.request.Kind == ArmyActionKind.Bombardment ? "naval_fire" : "naval_attack";
        if (escort) reason = candidate.request.Kind == ArmyActionKind.SeaMovement ? "escort_rendezvous" : "escort_threat_removal";
        else if (candidate.enemy.IsTransport) reason = candidate.request.Kind == ArmyActionKind.SeaMovement ? "naval_transport_position" : "naval_transport_intercept";
        GameplayActionOutcome outcome;
        try { outcome = pass.context.Commitments.Execute(key, candidate.request, quote.Cost, decision: new BotDecisionInput {
            CategoryCode = BotNavalPolicy.Category, ActionCode = reason, ReasonCode = reason, PlanId = planId,
            SourceId = candidate.request.SourceId, TargetId = candidate.request.TargetId, Naval = candidate.evidence,
            ExpectedOutcomeCode = candidate.request.Kind == ArmyActionKind.SeaMovement ? "naval_future_action_projection" : "naval_conditional_encounter",
            ExpectedValue = candidate.score, Alternatives = pass.alternatives }); }
        finally
        {
            if (pass.context.Commitments.Inspect(key).Entry?.status == BotCommitmentStatus.Held) pass.context.Commitments.Release(key);
            RestoreProtection(pass, unit.Value);
        }
        if (outcome.Kind != ActionOutcomeKind.Queued || !outcome.OrderId.HasValue)
        { pass.context.Memory.SetPlanStatus(planId, BotPlanStatus.Invalidated, "naval_failed"); return; }
        data.orderId = outcome.OrderId.Value; data.nextId = candidate.request.TargetId; data.result = BotResolutionState.Pending; data.reasonCode = reason;
        if (!pass.context.Memory.UpdateNaval(planId, data))
        {
            pass.context.Memory.SetPlanStatus(planId, BotPlanStatus.Invalidated, "naval_failed");
            if (escort) pass.context.Memory.SetPlanStatus(candidate.escortParent, BotPlanStatus.Invalidated, "escort_closed");
            return; // Accepted native emir iptal veya replay edilmez.
        }
        candidate.submittedPlan = planId;
        pass.accepted++; pass.busy.Add(candidate.request.SourceId); pass.targets.Add(candidate.request.TargetId); pass.targets.Add(objective);
    }
    static void RestoreProtection(Pass pass, WorldUnitRead unit)
    {
        if (pass.context.Commitments.InspectNavalForce(Scope(unit), out int free).Success)
            pass.context.Commitments.UpdateNavalProtection(Scope(unit, Math.Min(free, Protection(pass, unit))));
    }
    static void Close(Pass pass, BotPlanMemory plan)
    {
        pass.context.Memory.SetPlanStatus(plan.id, BotPlanStatus.Invalidated, "naval_closed");
        var data = plan.naval;
        pass.ownedIntents.Remove(data.currentId);
        pass.context.Memory.RecordWait(new BotDecisionInput { CategoryCode = BotNavalPolicy.Category, ActionCode = "naval_closed",
            ReasonCode = "naval_closed", PlanId = plan.id, SourceId = data.currentId, TargetId = data.targetId,
            Naval = new BotNavalDecision { quantity = data.quantity, tier = data.tier, experienceTier = data.experienceTier,
                movementRange = MilitaryTierRules.ShipRange(data.tier), attackRange = MilitaryTierRules.ShipRange(data.tier),
                enemyTag = data.enemyTag, objectiveId = data.targetId, stationId = data.stationId, purposeCode = "naval_closure" },
            Alternatives = pass.alternatives }, true);
    }
    static void Wait(Pass pass, string reason, long plan = 0)
        => pass.context.Memory.RecordWait(new BotDecisionInput { CategoryCode = BotNavalPolicy.Category, ActionCode = "naval_pass", ReasonCode = reason, PlanId = plan, Alternatives = pass.alternatives }, true);

    internal List<BotNavalDemand> ProductionDemands(BotCountryTurnContext context)
    {
        var result = new List<BotNavalDemand>(); if (context.Defense == null || owner?.armyManager == null) return result;
        var pass = Build(context); var seas = new List<string>(pass.threatSeas.Keys); seas.Sort(StringComparer.Ordinal);
        double demandBudget = BotNavalPolicy.DemandLimit;
        // Gerçek transport görevleri önce gelir; kalan kota kıyı görevlerine açıktır.
        foreach (var support in context.TransportProtection.ProductionDemands(context))
            if (result.Count < BotNavalPolicy.Demands && demandBudget > 0)
            { support.Required = Math.Min(demandBudget, support.Required); demandBudget -= support.Required; result.Add(support); }
        int areaStart = seas.Count == 0 ? 0 : (context.Turn - 1) % seas.Count;
        for (int area = 0; area < seas.Count; area++)
        {
            string sea = seas[(areaStart + area) % seas.Count];
            var same = result.Find(item => item.SeaId == sea);
            if (same != null)
            { double extra = Math.Min(demandBudget, Math.Max(0, pass.threatSeas[sea] * BotNavalPolicy.ThreatMargin - same.Required));
                same.Required += extra; demandBudget -= extra; continue; }
            if (result.Count >= BotNavalPolicy.Demands || demandBudget <= 0) break;
            double required = Math.Min(demandBudget, pass.threatSeas[sea] * BotNavalPolicy.ThreatMargin);
            demandBudget -= required;
            result.Add(new BotNavalDemand { CountryTag = context.CountryTag, SeaId = sea, Turn = context.Turn, ExpiresAfterTurn = context.Turn,
                Required = required,
                Priority = BotCommitmentPriority.Emergency, EvidenceCode = "naval_visible_coastal_threat" });
        }
        // Göreve ayrılmış kuvvet pending üretim dağıtımından önce bir kez düşülür; fiziksel koruma değildir.
        foreach (var demand in result) if (demand.MissionId > 0)
            foreach (var plan in pass.plans) if (plan.id == demand.MissionId && plan.escort != null)
                demand.AcceptedAssigned = plan.escort.assigned;
        // Her gerçek filo ve accepted üretim yalnız bir alana sayılır; ülke toplamı uzak açıklara dağıtılmaz.
        foreach (var unit in pass.world.OwnUnits) if (unit.IsAtSea && !unit.IsTransport && unit.Amount > 0 && !pass.busy.Contains(unit.ProvinceId))
            foreach (var demand in result) if (CompatibleArea(pass.world, unit.ProvinceId, demand.SeaId)
                && demand.Existing + demand.AcceptedAssigned < demand.Required && Available(pass, unit) > 0
                && (unit.ProvinceId == demand.SeaId || pass.world.CanApproach(unit, demand.SeaId) == true
                    || demand.MissionId > 0 && context.TransportProtection.CanContribute(context, unit, demand.SeaId)))
            { demand.Existing += Strength(unit) * Math.Min(unit.Amount, Available(pass, unit)) / unit.Amount; break; }
        foreach (var plan in pass.plans)
        {
            var intent = plan.naval;
            if (plan.status != BotPlanStatus.Active || intent == null || intent.escortMissionId > 0 || intent.orderId <= 0 || intent.result != BotResolutionState.Pending
                || (intent.action != ArmyActionKind.SeaMovement && intent.action != ArmyActionKind.NavalAttack)) continue;
            var fleet = OwnFleet(pass, intent.currentId, intent.tier, intent.experienceTier);
            if (!fleet.HasValue || fleet.Value.Tier != intent.tier || fleet.Value.ExperienceTier != intent.experienceTier
                || fleet.Value.Amount < intent.quantity) continue;
            foreach (var demand in result) if (intent.targetId == demand.SeaId)
            {
                demand.AcceptedAssigned += intent.quantity * (double)MilitaryTierRules.Strength(intent.tier, true)
                    * ArmyExperienceRules.CombatMultiplier(intent.experienceTier); break;
            }
        }
        var pending = new List<WorldPendingProduction>();
        foreach (string port in pass.world.GetFacilityProvinceIds(BuildingKind.Port))
        {
            if (!pass.world.TryGetProvince(port, out var province) || province.ControllerTag != context.CountryTag || province.OwnerTag != context.CountryTag) continue;
            pass.world.CopyPendingProduction(port, pending);
            foreach (var item in pending) if (item.IsShip && item.CurrentlyCompatible && item.Amount > 0 && item.LaunchSeaId != null)
                foreach (var demand in result) if (CompatibleArea(pass.world, item.LaunchSeaId, demand.SeaId)
                    && demand.Existing + demand.AcceptedAssigned + demand.AcceptedPending < demand.Required)
                { demand.AcceptedPending += item.Amount * (double)MilitaryTierRules.Strength(item.Tier, true); break; }
        }
        foreach (var demand in result)
        {
            demand.Unmet = Math.Max(0, demand.Required - demand.Existing - demand.AcceptedAssigned - demand.AcceptedPending);
            if (demand.Unmet > 0) context.Memory.RecordWait(new BotDecisionInput { CategoryCode = BotNavalPolicy.Category,
                ActionCode = "naval_production_need", ReasonCode = "naval_demand", SourceId = demand.SeaId, TargetId = demand.SeaId,
                Naval = new BotNavalDecision { tier = demand.MinimumTier, purposeCode = "naval_production_need", escortMissionId = demand.MissionId,
                    demandRequired = demand.Required, demandExisting = demand.Existing, demandAssigned = demand.AcceptedAssigned, demandPending = demand.AcceptedPending,
                    demandUnmet = demand.Unmet, demandExpiresAfterTurn = demand.ExpiresAfterTurn, demandNeededByTurn = demand.NeededByTurn } }, true);
        }
        return result;
    }
    internal static bool CompatibleArea(IWorldReadView world, string location, string area)
    {
        if (location == area) return true; var topology = world.GetTopology(location); if (topology == null || !topology.IsSea) return false;
        foreach (string neighbor in topology.SeaNeighbors) if (neighbor == area) return true; return false;
    }
}
