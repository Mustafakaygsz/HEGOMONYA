using System;
using System.Collections.Generic;

// Tek Stage 11 karar sahibi; mevcut lifecycle çağırır. Kalıcı aday/rota veya ikinci emir deposu yoktur.
internal sealed class BotLandAttackPlanner
{
    readonly TurnManager owner;
    internal BotLandAttackPlanner(TurnManager owner) { this.owner = owner; }
    internal sealed class Candidate
    {
        internal ArmyActionRequest request;
        internal GameplayActionCost cost;
        internal BotLandAttackDecision evidence;
    }
    sealed class Pass
    {
        internal BotCountryTurnContext context;
        internal IWorldReadView world;
        internal BotCountryDefenseAssessment defense;
        internal int accepted;
        internal string failure = "attack_no_target";
        internal readonly HashSet<string> used = new HashSet<string>(StringComparer.Ordinal);
        internal readonly HashSet<string> targets = new HashSet<string>(StringComparer.Ordinal);
        internal readonly List<BotDecisionAlternative> alternatives = new List<BotDecisionAlternative>();
    }

    internal void Process(BotCountryTurnContext context)
    {
        var pass = new Pass { context = context, world = context.World, defense = context.Defense };
        if (owner == null || owner.armyManager == null || !pass.world.IsReady || pass.defense == null)
        { Wait(pass, "attack_inputs"); return; }
        ReadPending(pass);
        var units = new List<WorldUnitRead>();
        foreach (var unit in pass.world.OwnUnits) if (!unit.IsAtSea && unit.Amount > 0) units.Add(unit);
        // AoH2 AI_Style.moveAtWar (2143-2357): strongest sources, weighted branches,
        // then neighboring support. Native quotes and the ledger remain authoritative.
        units.Sort((a, b) => { int n = (b.Amount * (double)MilitaryTierRules.Strength(b.Tier, false))
            .CompareTo(a.Amount * (double)MilitaryTierRules.Strength(a.Tier, false));
            return n != 0 ? n : string.CompareOrdinal(a.ProvinceId, b.ProvinceId); });
        for (int unitIndex = 0; unitIndex < units.Count; unitIndex++)
        {
            var unit = units[unitIndex];
            if (context.FrontOperations.OwnsSource(context.CountryTag, unit.ProvinceId)) { pass.failure = "attack_front_owned"; continue; }
            if (pass.used.Contains(unit.ProvinceId)) { pass.failure = "attack_pending"; continue; }
            var topology = pass.world.GetTopology(unit.ProvinceId);
            if (topology == null || topology.LandNeighbors.Count == 0) continue;
            var neighbors = new List<string>();
            foreach (string id in topology.LandNeighbors)
                if (Relevant(pass, id)) neighbors.Add(id);
            if (neighbors.Count == 0) continue;
            neighbors.Sort(StringComparer.Ordinal);
            var candidates = new List<Candidate>();
            foreach (string target in neighbors)
            {
                int free = Free(pass, unit, out int protectedQuantity, target);
                if (free <= 0) continue;
                var candidate = Evaluate(pass, unit, target, free, protectedQuantity);
                if (candidate != null) candidates.Add(candidate);
            }
            candidates.Sort(Compare);
            double remainingScore = 0;
            foreach (var candidate in candidates) remainingScore += candidate.evidence.targetValue;
            foreach (var original in candidates)
            {
                // Accepted kuyruk kontrol/kuvvet değildir. Yalnız kaynak/hedef/HP tekrar okunur;
                // gerçek savaş bu fazda çözülmediği için diğer adayları zafer varsayımıyla değiştirme.
                pass.defense = context.Defense;
                WorldUnitRead? current = null;
                foreach (var resident in pass.world.GetUnitsAt(original.request.SourceId).KnownUnits)
                    if (resident.OwnerTag == context.CountryTag && !resident.IsAtSea
                        && resident.Tier == original.evidence.tier && resident.ExperienceTier == original.evidence.experienceTier) { current = resident; break; }
                if (!current.HasValue || current.Value.Tier != original.evidence.tier
                    || current.Value.ExperienceTier != original.evidence.experienceTier || current.Value.Morale != original.evidence.morale)
                { Reject(pass, original.request.TargetId, "attack_changed"); continue; }
                int free = Free(pass, current.Value, out int protectedQuantity, original.request.TargetId);
                if (free <= 0) break;
                int quantity = (int)Math.Min(free, Math.Ceiling(free * original.evidence.targetValue / Math.Max(double.Epsilon, remainingScore)));
                remainingScore = Math.Max(0, remainingScore - original.evidence.targetValue);
                // A branch must win on its own in HEGOMONYA's sequential battle resolver.
                // If splitting weakens it too far, concentrate the available source instead.
                var fresh = Evaluate(pass, current.Value, original.request.TargetId, quantity, protectedQuantity, true)
                    ?? (quantity < free ? Evaluate(pass, current.Value, original.request.TargetId, free, protectedQuantity, true) : null);
                if (fresh == null) continue;
                if (context.SpendingArbitrator != null && !context.SpendingArbitrator.CanSpendMilitaryMovement(context, fresh.cost.MovementPoints, false))
                { Reject(pass, fresh.request.TargetId, "attack_wait_points"); continue; }
                UpdateProtectionForAttack(context, current.Value, protectedQuantity);
                var commitment = new BotCommitmentRequest { purposeCode = BotLandAttackPolicy.Category,
                    reasonCode = "attack_selected", kind = BotCommitmentKind.Action, lifetime = BotCommitmentLifetime.Phase,
                    priority = BotCommitmentPriority.Normal, money = fresh.cost.Money,
                    movementPoints = fresh.cost.MovementPoints, diplomacyPoints = fresh.cost.DiplomacyPoints,
                    forces = new List<BotForceRequirement> { new BotForceRequirement { provinceId = fresh.request.SourceId,
                        quantity = fresh.request.Quantity, tier = current.Value.Tier, experienceTier = current.Value.ExperienceTier } } };
                var key = context.Commitments.CreateIdentity();
                var acquired = context.Commitments.Acquire(key, commitment);
                if (!acquired.Success)
                {
                    Reject(pass, fresh.request.TargetId, acquired.Failure == BotCommitmentFailure.InsufficientResources ? "attack_wait_points"
                        : acquired.Failure == BotCommitmentFailure.Stale ? "attack_changed"
                        : acquired.Failure == BotCommitmentFailure.Capacity ? "attack_limit" : "attack_source_protected");
                    continue;
                }
                GameplayActionOutcome outcome;
                try { outcome = context.Commitments.Execute(key, fresh.request, fresh.cost, decision: Decision(pass, fresh)); }
                finally
                {
                    if (context.Commitments.Inspect(key).Entry?.status == BotCommitmentStatus.Held) context.Commitments.Release(key);
                }
                if (outcome.Kind == ActionOutcomeKind.Queued || outcome.Kind == ActionOutcomeKind.Applied)
                {
                    pass.accepted++; pass.targets.Add(fresh.request.TargetId);
                    if (outcome.Kind == ActionOutcomeKind.Applied) break; // Gelecekte anlık model gelirse eski adaylarla devam etme.
                }
                else Reject(pass, fresh.request.TargetId, "attack_rejected");
            }
        }
        if (pass.accepted == 0) Wait(pass, pass.failure);
    }


    // Aynı Stage 11 değerlendiricisi: varsayımsal toplanma profili yalnız projeksiyondur.
    // Mevcut fiziksel kuvvet, quote ve komut ayrı yeniden doğrulanır.
    internal Candidate ProjectOperation(BotCountryTurnContext context, WorldUnitRead profile, string target, int maximum, Func<Candidate, bool> accepts = null,
        bool minimumRequired = false)
    {
        if (owner == null || owner.armyManager == null || owner.economyManager == null || maximum < 1) return null;
        var pass = new Pass { context = context, world = context.World, defense = context.Defense };
        ReadPending(pass);
        Free(pass, profile, out int protection, target);
        maximum = Math.Min(Math.Min(maximum, BotFrontPolicy.MaximumQuantity), int.MaxValue - protection);
        if (maximum < 1) return null;
        var future = new WorldUnitRead(profile.ProvinceId, profile.OwnerTag,
            (int)Math.Min(int.MaxValue, (long)maximum + protection), profile.Tier, profile.ExperienceTier,
            false, false, profile.Morale);
        var strongest = Evaluate(pass, future, target, maximum, protection, projecting: true);
        if (strongest == null || (accepts != null && !accepts(strongest))) return null;
        if (!minimumRequired) return strongest;
        // Minimum is used only for a future reinforcement deficit, never the physical attack order.
        Candidate best = strongest;
        int low = BotLandAttackPolicy.MinimumSurvivors, high = maximum;
        while (low <= high)
        {
            int amount = low + (high - low) / 2;
            var candidate = Evaluate(pass, future, target, amount, protection, projecting: true);
            if (candidate != null && (accepts == null || accepts(candidate)))
            { best = candidate; high = amount - 1; }
            else low = amount == int.MaxValue ? int.MaxValue : amount + 1;
            if (amount == int.MaxValue) break;
        }
        return best;
    }

    internal bool SubmitOperation(BotCountryTurnContext context, long planId, string source, string target,
        int quantity, out GameplayActionOutcome outcome, WorldUnitRead? profile = null)
    {
        outcome = default;
        var pass = new Pass { context = context, world = context.World, defense = context.Defense };
        ReadPending(pass);
        if (pass.used.Contains(source)) return false;
        WorldUnitRead? unit = null;
        foreach (var item in pass.world.GetUnitsAt(source).KnownUnits)
            if (item.OwnerTag == context.CountryTag && !item.IsAtSea && (!profile.HasValue
                || item.Tier == profile.Value.Tier && item.ExperienceTier == profile.Value.ExperienceTier)) { unit = item; break; }
        if (!unit.HasValue || Free(pass, unit.Value, out int protection, target) < quantity) return false;
        var selected = Evaluate(pass, unit.Value, target, quantity, protection, submitting: true);
        if (selected == null) return false;
        if (context.SpendingArbitrator != null && !context.SpendingArbitrator.CanSpendMilitaryMovement(context, selected.cost.MovementPoints, false)) return false;
        UpdateProtectionForAttack(context, unit.Value, protection);
        var key = context.Commitments.CreateIdentity();
        var acquired = context.Commitments.Acquire(key, new BotCommitmentRequest {
            planId = planId, purposeCode = BotFrontPolicy.Category, reasonCode = "attack_selected",
            kind = BotCommitmentKind.Action, lifetime = BotCommitmentLifetime.Phase, priority = BotCommitmentPriority.Normal,
            money = selected.cost.Money, movementPoints = selected.cost.MovementPoints, diplomacyPoints = selected.cost.DiplomacyPoints,
            forces = new List<BotForceRequirement> { new BotForceRequirement { provinceId = source,
                quantity = quantity, tier = unit.Value.Tier, experienceTier = unit.Value.ExperienceTier } } });
        if (!acquired.Success) return false;
        var decision = Decision(pass, selected); decision.PlanId = planId;
        try { outcome = context.Commitments.Execute(key, selected.request, selected.cost, decision: decision); }
        finally { if (context.Commitments.Inspect(key).Entry?.status == BotCommitmentStatus.Held) context.Commitments.Release(key); }
        return outcome.Kind == ActionOutcomeKind.Queued || outcome.Kind == ActionOutcomeKind.Applied;
    }

    static bool Relevant(Pass pass, string id)
    {
        if (!pass.world.TryGetProvince(id, out var target) || !target.IsLand || target.ControllerTag == pass.context.CountryTag) return false;
        if (pass.world.GetRelationship(target.ControllerTag).AtWar || pass.world.GetRelationship(target.OwnerTag).AtWar) return true;
        foreach (var unit in pass.world.GetUnitsAt(id).KnownUnits)
            if (unit.OwnerTag != pass.context.CountryTag && pass.world.GetRelationship(unit.OwnerTag).AtWar) return true;
        return false;
    }
    static void UpdateProtectionForAttack(BotCountryTurnContext context, WorldUnitRead unit, int protectedQuantity)
    {
        var scope = new BotForceRequirement { provinceId = unit.ProvinceId, tier = unit.Tier, experienceTier = unit.ExperienceTier };
        if (!context.Commitments.InspectProvinceForce(scope, out int unassigned, out _).Success) return;
        scope.quantity = Math.Min(unassigned, Math.Max(0, protectedQuantity));
        context.Commitments.UpdateProvinceProtection(unit.ProvinceId, scope);
    }
    int Free(Pass pass, WorldUnitRead unit, out int protectedQuantity, string targetId = null)
    {
        protectedQuantity = 0;
        if (pass.defense == null || !pass.world.TryGetProvince(unit.ProvinceId, out var location)) return 0;
        var scope = new BotForceRequirement { provinceId = unit.ProvinceId, tier = unit.Tier, experienceTier = unit.ExperienceTier };
        int limit = 0;
        foreach (var source in pass.defense.Provinces) if (source.ProvinceId == unit.ProvinceId)
        {
            if (source.WorldSessionId != pass.world.SessionId || source.Turn != pass.context.Turn
                || (source.Roles & BotProvinceRole.ActiveRebellion) != 0) return 0;
            if (!string.IsNullOrEmpty(targetId))
            {
                protectedQuantity = BotProvinceDefenseEvaluator.ProtectionExcludingTarget(owner, pass.world, source, unit, targetId);
                return pass.context.Commitments.InspectProvinceForce(scope, out int unassigned, out _).Success
                    ? Math.Max(0, unassigned - protectedQuantity) : 0;
            }
            limit = source.ReleasableQuantity; protectedQuantity = source.ProtectedQuantity; break;
        }
        if (location.ControllerTag != pass.context.CountryTag && location.OwnerTag != pass.context.CountryTag)
        {
            var observation = pass.world.GetUnitsAt(unit.ProvinceId);
            if (!observation.IsComplete || !pass.world.GetRelationship(location.OwnerTag).MilitaryAccess
                || pass.world.GetRelationship(location.ControllerTag).AtWar
                || !pass.world.TryGetLocalDefense(unit.ProvinceId, out var local) || local.Rebellion == RebellionState.Active) return 0;
            foreach (var resident in observation.KnownUnits)
                if (resident.OwnerTag != pass.context.CountryTag && pass.world.GetRelationship(resident.OwnerTag).AtWar) return 0;
            limit = unit.Amount;
        }
        return pass.context.Commitments.InspectForce(scope, out int available).Success ? Math.Min(limit, available) : 0;
    }
    Candidate Evaluate(Pass pass, WorldUnitRead unit, string targetId, int amount, int protectedQuantity, bool submitting = false, bool projecting = false)
    {
        if (!pass.world.TryGetProvince(targetId, out var target) || !target.IsLand || target.ControllerTag == pass.context.CountryTag)
            return null;
        var observation = pass.world.GetUnitsAt(targetId);
        if (!observation.IsComplete || !target.IsObserved || !pass.world.TryGetLocalDefense(targetId, out var local))
        { Reject(pass, targetId, "attack_unknown_defense"); return null; }
        bool atWar = pass.world.GetRelationship(target.ControllerTag).AtWar;
        foreach (var defender in observation.KnownUnits) atWar |= pass.world.GetRelationship(defender.OwnerTag).AtWar;
        if (!atWar || local.Rebellion == RebellionState.Active) return null;
        var request = new ArmyActionRequest(pass.context.CountryTag, unit.ProvinceId, targetId, amount, unit.Tier, ArmyActionKind.LandAttack, unit.ExperienceTier, unit.IsTransport);
        var previewRequest = projecting ? new ArmyActionRequest(pass.context.CountryTag, unit.ProvinceId, targetId,
            1, unit.Tier, ArmyActionKind.LandAttack, unit.ExperienceTier, unit.IsTransport) : request;
        var quote = owner.armyManager.GetLandAttackPreview(previewRequest, out var preview);
        if (!quote.Legal || preview == null)
        { Reject(pass, targetId, quote.Failure == ActionFailure.InsufficientMovementPoints ? "attack_wait_points" : "attack_illegal"); return null; }
        var targetRuntime = projecting ? owner.economyManager?.GetProvince(targetId) : null;
        if (projecting && targetRuntime == null) return null;
        var estimate = projecting ? owner.armyManager.EstimateLandBattle(
            new ArmyManager.LandTroopStack(unit.OwnerTag, amount, unit.Tier, unit.ExperienceTier, unit.Morale),
            amount, targetId) : preview.Estimate;
        if (!estimate.attackerWon || estimate.attackerSurvivors < 1)
        { Reject(pass, targetId, "attack_insufficient_force"); return null; }
        var availability = pass.context.Commitments.InspectAvailability();
        if (availability.Failure != BotCommitmentFailure.None) { Reject(pass, targetId, "attack_inputs"); return null; }
        if (availability.MovementPoints < quote.Cost.MovementPoints)
        { Reject(pass, targetId, "attack_wait_points"); return null; }
        bool recapture = preview.OccupiesOnVictory && target.OwnerTag == pass.context.CountryTag;
        bool capital = preview.OccupiesOnVictory && pass.world.TryGetCountry(target.OwnerTag, out var identity) && identity.CapitalProvinceId == targetId;
        // Geçiş hakkı olan yabancı arazide düşmanı yenmek, yetkili çözümde işgal olmayabilir.
        double value = (preview.OccupiesOnVictory ? BotLandAttackPolicy.BaseTargetValue : 0)
            + (preview.Defender.Amount > 0 ? BotLandAttackPolicy.ThreatRemovalValue : 0)
            + (recapture ? BotLandAttackPolicy.RecaptureValue : 0)
            + (capital ? BotLandAttackPolicy.CapitalValue : 0)
            + (preview.OccupiesOnVictory ? Math.Min(BotLandAttackPolicy.MaximumPopulationValue,
                (target.Population ?? 0) / BotLandAttackPolicy.PopulationScale) : 0);
        double lossValue = estimate.attackerLosses * (double)MilitaryTierRules.UnitCost(unit.Tier, false);
        double lossScale = MilitaryTierRules.UnitCost(1, false) * BotLandAttackPolicy.LossBudgetInBasicUnits;
        // AoH2 discounts already targeted provinces rather than forbidding reinforcement.
        if (pass.targets.Contains(targetId)) value *= .625;
        double score = value * (1 - estimate.attackerLosses / (double)amount) - quote.Cost.Money / lossScale
            - quote.Cost.MovementPoints * BotLandAttackPolicy.PointWeight;
        if (!(score > BotLandAttackPolicy.MinimumScore) || double.IsInfinity(score)) { Reject(pass, targetId, "attack_value_cost"); return null; }
        return new Candidate { request = request, cost = quote.Cost, evidence = new BotLandAttackDecision {
            quantity = amount, tier = unit.Tier, experienceTier = unit.ExperienceTier, morale = unit.Morale,
            sourceRetained = unit.Amount - amount, sourceProtected = protectedQuantity,
            defenderTag = preview.Defender.OwnerTag, defenderQuantity = preview.Defender.Amount,
            defenderTier = preview.Defender.Tier, defenderExperience = preview.Defender.ExperienceTier, defenderMorale = preview.Defender.Morale,
            attackerPower = estimate.attackerPower, defenderPower = estimate.defenderPower,
            expectedLosses = estimate.attackerLosses, expectedSurvivors = estimate.attackerSurvivors,
            observedPopulation = target.Population ?? 0, populationKnown = target.Population.HasValue,
            expectsOccupation = preview.OccupiesOnVictory,
            expectedLossValue = lossValue, targetValue = value, score = score, recapture = recapture, capital = capital } };
    }
    static int Compare(Candidate a, Candidate b)
    {
        int result = b.evidence.score.CompareTo(a.evidence.score);
        if (result == 0) result = string.CompareOrdinal(a.request.SourceId, b.request.SourceId);
        if (result == 0) result = string.CompareOrdinal(a.request.TargetId, b.request.TargetId);
        if (result == 0) result = b.request.Quantity.CompareTo(a.request.Quantity);
        return result;
    }
    static void ReadPending(Pass pass)
    {
        var orders = new List<WorldPendingMovement>(); pass.world.CopyPendingMovement(orders);
        foreach (var order in orders)
        {
            if (order.IsRoute || (order.Kind != ArmyActionKind.LandAttack && order.Kind != ArmyActionKind.LandMovement
                && order.Kind != ArmyActionKind.SplitMovement && order.Kind != ArmyActionKind.Merge)) pass.used.Add(order.FromProvinceId);
            pass.targets.Add(order.NextProvinceId);
        }
    }
    static void Reject(Pass pass, string target, string reason)
    {
        pass.failure = reason;
        if (pass.alternatives.Count >= BotMemoryLimits.Alternatives) return;
        foreach (var alternative in pass.alternatives) if (alternative.candidateId == target && alternative.rejectionCode == reason) return;
        pass.alternatives.Add(new BotDecisionAlternative { candidateId = target, rejectionCode = reason });
    }
    static BotDecisionInput Decision(Pass pass, Candidate selected) => new BotDecisionInput {
        CategoryCode = BotLandAttackPolicy.Category, ActionCode = "land_attack", ReasonCode = "attack_selected",
        SourceId = selected.request.SourceId, TargetId = selected.request.TargetId,
        ExpectedOutcomeCode = "current_deterministic_encounter", ExpectedValue = selected.evidence.score,
        LandAttack = selected.evidence, Alternatives = pass.alternatives };
    static void Wait(Pass pass, string reason) => pass.context.Memory.RecordWait(new BotDecisionInput {
        CategoryCode = BotLandAttackPolicy.Category, ActionCode = "land_attack_wait", ReasonCode = reason,
        Alternatives = pass.alternatives }, noAction: true);
}
