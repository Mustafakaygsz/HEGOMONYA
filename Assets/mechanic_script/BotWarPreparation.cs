using System;
using System.Collections.Generic;

internal sealed class BotPreparationProductionDemand
{
    internal long PlanId;
    internal string ProvinceId;
    internal int Tier;
    internal double Strength;
}

// Hazırlık koordinatörü. Üretim, rota, savaş çözümü ve tur sayacı sahibi değildir.
internal sealed class BotWarPreparation
{
    readonly TurnManager owner;
    readonly BotMemoryStore memory;
    readonly BotLandRedeployment movements;
    BotCountryTurnContext declaring;
    string declaringTarget;
    internal BotWarPreparation(TurnManager owner, BotMemoryStore memory, BotLandRedeployment movements)
    { this.owner = owner; this.memory = memory; this.movements = movements; }
    internal bool IsDeclarationAuthorized(string actor, string target)
        => declaring != null && declaring.CountryTag == actor && declaringTarget == target;

    internal static BotPlanMemory Active(IReadOnlyList<BotPlanMemory> plans)
    {
        foreach (var plan in plans) if (plan.preparation != null && !BotMemoryStore.Terminal(plan.status)) return plan;
        return null;
    }
    static WorldUnitRead? Unit(IWorldReadView world, string id, int tier, int rank)
    { foreach (var unit in world.GetUnitsAt(id).KnownUnits) if (!unit.IsAtSea && unit.OwnerTag == world.ObserverTag
        && unit.Tier == tier && unit.ExperienceTier == rank) return unit; return null; }
    internal static ArmyManager.LandTroopStack Stack(WorldUnitRead unit)
        => new ArmyManager.LandTroopStack(unit.OwnerTag, unit.Amount, unit.Tier, unit.ExperienceTier, unit.Morale, 0);

    bool FocusActiveWars(BotCountryTurnContext context)
    {
        var wars = new List<WorldStrategicWarRead>(); context.World.CopyActiveWars(wars);
        if (wars.Count == 0) return false;
        foreach (var plan in context.Memory.ReadPlans())
            if (plan.preparation != null && !BotMemoryStore.Terminal(plan.status))
            {
                bool targetAtWar = context.World.GetRelationship(plan.preparation.targetTag).AtWar;
                Close(context, plan, targetAtWar ? "prep_existing_war" : "prep_active_war",
                    targetAtWar ? BotPlanStatus.Completed : BotPlanStatus.Cancelled);
            }
        RecordNoWar(context, "prep_active_war");
        return true;
    }

    internal void Plan(BotCountryTurnContext context)
    {
        if (FocusActiveWars(context)) return;
        var plans = context.Memory.ReadPlans();
        foreach (var legacy in plans) if (legacy.preparation == null && legacy.status == BotPlanStatus.Active
            && legacy.preparationTargetCountryTag != null && context.Memory.SetPreparationIntent(legacy.id, null))
            context.Memory.RecordWait(new BotDecisionInput { CategoryCode = BotDiplomaticTuning.Preparation, ActionCode = "legacy_preparation_intent",
                ReasonCode = "prep_legacy_intent_retired", PlanId = legacy.id, TargetId = legacy.preparationTargetCountryTag }, true);
        plans = context.Memory.ReadPlans();
        var existing = Active(plans);
        if (existing != null)
        {
            var data = existing.preparation;
            var relation = context.World.GetRelationship(data.targetTag);
            if (relation.AtWar) { Close(context, existing, "prep_existing_war", BotPlanStatus.Completed); return; }
            if (relation.Allied || relation.NonAggression || relation.Trade || relation.MilitaryAccess)
            { Close(context, existing, "prep_treaty_closed", BotPlanStatus.Cancelled); return; }
            if (DiplomacyManager.Instance?.HasWarReconsiderationCooldown(context.CountryTag, data.targetTag, context.Turn) == true)
            { Close(context, existing, "prep_peace_cooldown", BotPlanStatus.Cancelled); return; }
            if (DiplomacyManager.Instance == null || DiplomacyManager.Instance.GetRelationScore(context.CountryTag, data.targetTag) > BotDiplomaticTuning.WarRelationThreshold(context.CountryTag))
            { Close(context, existing, "prep_purpose_closed", BotPlanStatus.Cancelled); return; }
            if (existing.status != BotPlanStatus.Active || !context.World.TryGetCountry(data.targetTag, out var target) || !target.IsActive)
            { Close(context, existing, "prep_invalid", BotPlanStatus.Invalidated); return; }
            if ((long)context.Turn - existing.createdTurn >= BotDiplomaticTuning.MaximumPlanAge)
            { Close(context, existing, "prep_timeout", BotPlanStatus.Cancelled); return; }
            return;
        }
        var state = memory.ReadDiplomacy(context.CountryTag);
        if (context.Turn < state.nextWarSelectionTurn || context.Turn > int.MaxValue - BotDiplomaticTuning.MinimumPreparationTurns) return;
        state.nextWarSelectionTurn = (int)Math.Min(int.MaxValue, (long)context.Turn + 3);
        memory.WriteDiplomacy(context.CountryTag, state);
        int open = 0; foreach (var plan in plans) if (!BotMemoryStore.Terminal(plan.status)) open++;
        if (open > BotMemoryLimits.OpenPlans - 2) { RecordNoWar(context, "prep_processing_limit"); return; }
        var adjacent = BotDiplomaticPolicy.Neighbors(context.World);
        BotWarPreparationMemory selected = null; double best = double.NegativeInfinity; int pairs = 0;
        var alternatives = new List<BotDecisionAlternative>();
        var profiles = new List<WorldUnitRead>(context.World.OwnUnits);
        profiles.Sort((a, b) => string.CompareOrdinal(a.ProvinceId, b.ProvinceId));
        var borders = new List<string>(context.World.OwnedProvinceIds);
        borders.Sort(StringComparer.Ordinal);
        foreach (string border in borders)
        {
            if (!context.World.TryGetProvince(border, out var here)
                || here.OwnerTag != context.CountryTag || here.ControllerTag != context.CountryTag || Claimed(plans, border)) continue;
            var topology = context.World.GetTopology(border); if (topology == null) continue;
            foreach (string objective in topology.LandNeighbors)
            {
                if (!context.World.TryGetProvince(objective, out var target) || !adjacent.Contains(target.ControllerTag)
                    || target.ControllerTag != target.OwnerTag || !context.World.TryGetCountry(target.OwnerTag, out var country) || !country.IsActive) continue;
                var relation = context.World.GetRelationship(target.OwnerTag);
                float relationScore = DiplomacyManager.Instance != null ? DiplomacyManager.Instance.GetRelationScore(context.CountryTag, target.OwnerTag) : float.NaN;
                if (relation.AtWar || relation.Allied || relation.NonAggression || relation.Trade || relation.MilitaryAccess
                    || DiplomacyManager.Instance == null || !EconomyRules.IsFinite(relationScore) || relationScore > BotDiplomaticTuning.WarRelationThreshold(context.CountryTag)
                    || DiplomacyManager.Instance.HasWarReconsiderationCooldown(context.CountryTag, target.OwnerTag, context.Turn)) continue;
                if (++pairs > BotDiplomaticTuning.WarPairs) break;
                var checkedProfiles = new HashSet<(int tier, int experience)>();
                foreach (var source in profiles)
                {
                    if (source.IsAtSea || source.Amount <= 0 || Claimed(plans, source.ProvinceId)
                        || !checkedProfiles.Add((source.Tier, source.ExperienceTier))) continue;
                    var stationed = context.World.GetUnitsAt(border).KnownUnits;
                    bool compatible = true;
                    foreach (var unit in stationed)
                        if (!unit.IsAtSea && (unit.OwnerTag != context.CountryTag || unit.Tier != source.Tier || unit.ExperienceTier != source.ExperienceTier))
                        { compatible = false; break; }
                    if (!compatible) continue;
                    var data = new BotWarPreparationMemory { targetTag = target.OwnerTag, stagingId = border, objectiveId = objective,
                        tier = source.Tier, experienceTier = source.ExperienceTier, earliestDeclarationTurn = context.Turn + BotDiplomaticTuning.MinimumPreparationTurns,
                        lastAssessedTurn = context.Turn, lastProgressTurn = context.Turn, reasonCode = "prep_selected", opponentStrengthIncomplete = true };
                    bool feasible = Assess(context, data, out string reason, selecting: true);
                    if (!feasible)
                    { if (alternatives.Count < BotMemoryLimits.Alternatives) alternatives.Add(new BotDecisionAlternative { candidateId = objective, rejectionCode = reason }); continue; }
                    // Somut kara/toprak amacı; uzaktaki toplam düşman ordusu veya gizli hazine okunmaz.
                    double score = Math.Log(1 + Math.Max(0, target.Population ?? 0)) * 4;
                    if (country.CapitalProvinceId == objective) score += 8;
                    if (selected == null || score > best) { best = score; selected = data; }
                }
            }
            if (pairs >= BotDiplomaticTuning.WarPairs) break;
        }
        if (selected == null) { RecordNoWar(context, "prep_no_target", alternatives); return; }
        // Yalnız plan yaratılırken bir RNG çekimi. Yükleme ve tekrar değerlendirmede seçim değişmez.
        selected.warningChoice = context.NextUnit() < BotDiplomaticTuning.SurpriseShare
            || DiplomacyManager.Instance.GetRelationScore(context.CountryTag, selected.targetTag) > -10
            || DiplomacyManager.Instance.GetRelationScore(selected.targetTag, context.CountryTag) > -10
            ? BotWarWarningChoice.Unannounced : BotWarWarningChoice.AwaitingUltimatum;
        long id = context.Memory.CreatePlan(BotDiplomaticTuning.Preparation, new[] {
            new BotPlanReference { kind = BotReferenceKind.Country, countryTag = selected.targetTag, intentCode = "preparation_target" },
            new BotPlanReference { kind = BotReferenceKind.Province, entityId = selected.stagingId, intentCode = "preparation_staging" },
            new BotPlanReference { kind = BotReferenceKind.Province, entityId = selected.objectiveId, intentCode = "preparation_objective" } });
        if (!context.Memory.SetPreparationIntent(id, selected.targetTag)) throw new InvalidOperationException("Hazırlık hedefi bağlanamadı.");
        selected.reasonCode = "prep_selected";
        context.Memory.UpdatePreparation(id, selected);
        var createdPlan = new BotPlanMemory { id = id, createdTurn = context.Turn, preparation = selected };
        Record(context, createdPlan, selected.warningChoice == BotWarWarningChoice.Unannounced ? "prep_surprise_selected" : "prep_selected");
    }
    static bool Claimed(IReadOnlyList<BotPlanMemory> plans, string source)
    {
        foreach (var plan in plans) if (!BotMemoryStore.Terminal(plan.status)
            && (plan.landMovement?.currentId == source || plan.frontOperation?.stagingId == source
                || plan.joint?.currentId == source || plan.joint?.stagingId == source)) return true;
        return false;
    }
    bool Assess(BotCountryTurnContext context, BotWarPreparationMemory data, out string reason, bool selecting = false)
    {
        reason = "prep_invalid";
        var world = context.World;
        if (!world.TryGetProvince(data.stagingId, out var staging) || staging.OwnerTag != context.CountryTag
            || staging.ControllerTag != context.CountryTag || !world.TryGetProvince(data.objectiveId, out var target)
            || target.OwnerTag != data.targetTag || target.ControllerTag != data.targetTag
            || world.GetTopology(data.stagingId) == null
            || !BotDiplomaticPolicy.Contains(world.GetTopology(data.stagingId).LandNeighbors, data.objectiveId)) return false;

        var source = Unit(world, data.stagingId, data.tier, data.experienceTier);
        if (!source.HasValue)
            foreach (var unit in world.GetUnitsAt(data.stagingId).KnownUnits)
                if (!unit.IsAtSea && unit.Amount > 0) return false;
        int present = source.HasValue ? source.Value.Amount : 0;
        int available = source.HasValue ? Free(context, source.Value) : 0;
        if (selecting)
        {
            long total = available;
            foreach (var unit in world.OwnUnits)
                if (!unit.IsAtSea && unit.ProvinceId != data.stagingId && unit.Tier == data.tier
                    && unit.ExperienceTier == data.experienceTier)
                    total = Math.Min(int.MaxValue, total + Free(context, unit));
            if (total <= 0) { reason = "prep_force_wait"; return false; }
            data.requiredQuantity = (int)total;
            data.retainedQuantity = 0;
        }
        int previous = data.presentQuantity, pending = data.pendingQuantity;
        data.presentQuantity = available;
        data.pendingQuantity = PendingContribution(context, data, present);
        if (!selecting && (previous != data.presentQuantity || pending != data.pendingQuantity)) data.lastProgressTurn = context.Turn;
        data.lastAssessedTurn = context.Turn;
        data.opponentStrengthIncomplete = true;
        data.ready = data.presentQuantity >= data.requiredQuantity;
        reason = data.ready ? "prep_ready" : "prep_force_wait";
        return true;
    }

    int Free(BotCountryTurnContext context, WorldUnitRead unit, int retained = 0)
    {
        int defended = 0;
        foreach (var province in context.Defense.Provinces) if (province.ProvinceId == unit.ProvinceId) defended = province.ReleasableQuantity;
        var scope = new BotForceRequirement { provinceId = unit.ProvinceId, tier = unit.Tier, experienceTier = unit.ExperienceTier };
        return context.Commitments.InspectForce(scope, out int free).Success
            ? Math.Max(0, Math.Min(Math.Min(defended, free), unit.Amount - retained)) : 0;
    }
    int PendingContribution(BotCountryTurnContext context, BotWarPreparationMemory data, int present)
    {
        long pending = 0; var items = new List<WorldPendingProduction>(); context.World.CopyPendingProduction(data.stagingId, items);
        if (data.experienceTier == 0) foreach (var item in items)
            if (!item.IsShip && item.CurrentlyCompatible && item.Tier == data.tier) pending += item.Amount;
        var moves = new List<WorldPendingMovement>(); context.World.CopyPendingMovement(moves);
        foreach (var move in moves) if (!move.IsRoute && move.Kind == ArmyActionKind.LandMovement && move.NextProvinceId == data.stagingId)
        {
            var source = Unit(context.World, move.FromProvinceId, data.tier, data.experienceTier);
            if (source.HasValue && source.Value.Tier == data.tier && source.Value.ExperienceTier == data.experienceTier) pending += move.Amount;
        }
        data.retainedDeficit = (int)Math.Min(int.MaxValue, Math.Max(0, (long)data.retainedQuantity - present - pending));
        return (int)Math.Min(int.MaxValue, Math.Max(0, pending - Math.Max(0, (long)data.retainedQuantity - present)));
    }
    internal void Gather(BotCountryTurnContext context)
    {
        if (FocusActiveWars(context)) return;
        var plans = context.Memory.ReadPlans(); var plan = Active(plans); if (plan?.status != BotPlanStatus.Active) return;
        var data = plan.preparation;
        if (!Assess(context, data, out string reason)) { if (reason == "prep_invalid") Close(context, plan, reason, BotPlanStatus.Invalidated); else Wait(context, plan, reason); return; }
        BotPlanMemory child = null;
        foreach (var candidate in plans) if (candidate.id == data.gatheringPlanId && !BotMemoryStore.Terminal(candidate.status)) child = candidate;
        if (child != null)
            movements.ProcessOperationMovement(context, plan.id, child, child.landMovement.currentId, data.stagingId, child.landMovement.quantity, BotDiplomaticTuning.Gather);
        else if (!data.ready)
        {
            var donors = new List<WorldUnitRead>();
            foreach (var unit in context.World.OwnUnits)
                if (!unit.IsAtSea && unit.ProvinceId != data.stagingId && unit.Tier == data.tier && unit.ExperienceTier == data.experienceTier
                    && !Claimed(plans, unit.ProvinceId) && !context.FrontOperations.OwnsSource(context.CountryTag, unit.ProvinceId)) donors.Add(unit);
            donors.Sort((a, b) => { int n = b.Amount.CompareTo(a.Amount); return n != 0 ? n : string.CompareOrdinal(a.ProvinceId, b.ProvinceId); });
            int checkedDonors = 0;
            foreach (var donor in donors)
            {
                if (++checkedDonors > BotDiplomaticTuning.Donors) break;
                int quantity = (int)Math.Min(Free(context, donor), Math.Max(0, (long)data.requiredQuantity
                    - data.presentQuantity - data.pendingQuantity + data.retainedDeficit));
                if (quantity <= 0) continue;
                long id = movements.ProcessOperationMovement(context, plan.id, null, donor.ProvinceId, data.stagingId, quantity, BotDiplomaticTuning.Gather, donor);
                if (id != 0) { data.gatheringPlanId = id; break; }
            }
        }
        // Accepted toplama fiziksel hazır kuvvet değildir; üretim talebi aynı final gelişini bir kez sayar.
        var current = Unit(context.World, data.stagingId, data.tier, data.experienceTier);
        if (current.HasValue) data.pendingQuantity = PendingContribution(context, data, current.Value.Amount);
        if (data.ready) reason = context.Turn < data.earliestDeclarationTurn ? "prep_minimum_turns"
            : data.warningChoice == BotWarWarningChoice.AwaitingUltimatum ? "prep_ultimatum_pending" : "prep_ready";
        Wait(context, plan, reason);
    }

    internal BotPreparationProductionDemand ProductionDemand(BotCountryTurnContext context)
    {
        if (FocusActiveWars(context)) return null;
        var plan = Active(context.Memory.ReadPlans());
        if (plan?.status != BotPlanStatus.Active || plan.preparation.experienceTier != 0) return null;
        var data = plan.preparation; var current = Unit(context.World, data.stagingId, data.tier, data.experienceTier);
        if (!current.HasValue || current.Value.Tier != data.tier || current.Value.ExperienceTier != data.experienceTier) return null;
        int pending = PendingContribution(context, data, current.Value.Amount);
        int missing = (int)Math.Min(BotDiplomaticTuning.MaximumQuantity, Math.Max(0, (long)data.requiredQuantity
            - Free(context, current.Value, data.retainedQuantity) - pending + data.retainedDeficit));
        double strength = missing * (double)MilitaryTierRules.Strength(data.tier, false);
        // Stage 8 bu taban savunma açığını zaten ekler; aynı yeni asker iki kez istenmez.
        foreach (var local in context.Defense.Provinces) if (local.ProvinceId == data.stagingId) strength = Math.Max(0, strength - local.ProductionNeed);
        return strength <= 0 ? null : new BotPreparationProductionDemand { PlanId = plan.id, ProvinceId = data.stagingId,
            Tier = data.tier, Strength = strength };
    }

    internal bool FinalDeclaration(BotCountryTurnContext context)
    {
        if (FocusActiveWars(context)) return false;
        var plan = Active(context.Memory.ReadPlans()); if (plan?.status != BotPlanStatus.Active) return false;
        var data = plan.preparation; var world = context.World; var relation = world.GetRelationship(data.targetTag);
        if (relation.AtWar) { Close(context, plan, "prep_existing_war", BotPlanStatus.Completed); return false; }
        if (relation.Allied || relation.NonAggression || relation.MilitaryAccess || relation.Trade)
        { Close(context, plan, "prep_treaty_closed", BotPlanStatus.Cancelled); return false; }
        if (DiplomacyManager.Instance?.HasWarReconsiderationCooldown(context.CountryTag, data.targetTag, context.Turn) == true)
        { Close(context, plan, "prep_peace_cooldown", BotPlanStatus.Cancelled); return false; }
        if (DiplomacyManager.Instance == null || DiplomacyManager.Instance.GetRelationScore(context.CountryTag, data.targetTag) > BotDiplomaticTuning.WarRelationThreshold(context.CountryTag))
        { Close(context, plan, "prep_purpose_closed", BotPlanStatus.Cancelled); return false; }
        if (!world.TryGetCountry(data.targetTag, out var target) || !target.IsActive)
        { Close(context, plan, "prep_invalid", BotPlanStatus.Invalidated); return false; }
        if (context.Turn < data.earliestDeclarationTurn || (long)context.Turn - plan.createdTurn < BotDiplomaticTuning.MinimumPreparationTurns)
        { Wait(context, plan, "prep_minimum_turns"); return false; }
        if (data.warningChoice == BotWarWarningChoice.AwaitingUltimatum
            && DiplomacyManager.Instance != null && !DiplomacyManager.Instance.HasBotUltimatum(context.CountryTag, data.targetTag))
            DiplomacyManager.Instance.TryIssueUltimatum(context.CountryTag, data.targetTag, out _);
        if (data.warningChoice == BotWarWarningChoice.AwaitingUltimatum
            && DiplomacyManager.Instance?.HasResolvedPreparationWarning(context.CountryTag, data.targetTag, plan.createdTurn, context.Turn) != true)
        { Wait(context, plan, "prep_ultimatum_pending"); return false; }
        var request = new DiplomaticActionRequest(context.CountryTag, data.targetTag, DiplomaticActionKind.DeclareWar);
        var quote = context.Evaluate(request);
        if (!quote.Legal) { Wait(context, plan, "prep_declaration_rejected"); return false; }
        if (data.declarationAttempts >= BotDiplomaticTuning.Attempts) { Close(context, plan, "prep_declaration_rejected", BotPlanStatus.Cancelled); return false; }
        var key = context.Commitments.CreateIdentity();
        var held = context.Commitments.Acquire(key, new BotCommitmentRequest { planId = plan.id, kind = BotCommitmentKind.Action,
            lifetime = BotCommitmentLifetime.Phase, priority = BotCommitmentPriority.Normal, purposeCode = BotDiplomaticTuning.Preparation,
            reasonCode = "prep_ready", money = quote.Cost.Money, diplomacyPoints = quote.Cost.DiplomacyPoints });
        if (!held.Success) { Wait(context, plan, "prep_declaration_rejected"); return false; }
        data.declarationAttempts++; context.Memory.UpdatePreparation(plan.id, data);
        GameplayActionOutcome outcome;
        declaring = context; declaringTarget = data.targetTag;
        try { outcome = context.Commitments.Execute(key, request, quote.Cost, decision: Decision(plan, "prep_ready")); }
        finally
        {
            declaring = null; declaringTarget = null;
            if (context.Commitments.Inspect(key).Entry?.status == BotCommitmentStatus.Held) context.Commitments.Release(key);
        }
        if (outcome.Kind != ActionOutcomeKind.Applied || DiplomacyManager.Instance?.IsAtWar(context.CountryTag, data.targetTag) != true)
        { Wait(context, plan, "prep_declaration_rejected"); return false; }
        data.declaredTurn = context.Turn; data.reasonCode = "prep_war_applied";
        context.Memory.UpdatePreparation(plan.id, data);
        context.Memory.SetPlanStatus(plan.id, BotPlanStatus.Completed, "prep_war_applied");
        // Sonraki normal Stage 12 geçişi bu kalıcı hedefi öncelik girdisi olarak devralır.
        return true;
    }
    void RecordNoWar(BotCountryTurnContext context, string reason, List<BotDecisionAlternative> alternatives = null)
    {
        var state = memory.ReadDiplomacy(context.CountryTag);
        if (state.lastWarReason == reason) return;
        context.Memory.RecordWait(new BotDecisionInput { CategoryCode = BotDiplomaticTuning.Preparation,
            ActionCode = "preparation_assessment", ReasonCode = reason, Alternatives = alternatives }, true);
        state.lastWarReason = reason; memory.WriteDiplomacy(context.CountryTag, state);
    }
    static BotDecisionInput Decision(BotPlanMemory plan, string reason)
    {
        var data = plan.preparation;
        return new BotDecisionInput { CategoryCode = BotDiplomaticTuning.Preparation, ActionCode = "war_preparation",
            ReasonCode = reason, PlanId = plan.id, SourceId = data.stagingId, TargetId = data.objectiveId,
            Diplomatic = new BotDiplomaticDecisionSummary { benefitCode = reason, creationTurn = plan.createdTurn,
                earliestDeclarationTurn = data.earliestDeclarationTurn, requiredQuantity = data.requiredQuantity,
                presentQuantity = data.presentQuantity, pendingQuantity = data.pendingQuantity, ready = data.ready,
                warningChoice = data.warningChoice, opponentStrengthIncomplete = data.opponentStrengthIncomplete } };
    }
    static void Record(BotCountryTurnContext context, BotPlanMemory plan, string reason) => context.Memory.RecordWait(Decision(plan, reason), true);
    static void Wait(BotCountryTurnContext context, BotPlanMemory plan, string reason)
    {
        bool changed = plan.preparation.reasonCode != reason;
        plan.preparation.reasonCode = reason;
        context.Memory.UpdatePreparation(plan.id, plan.preparation);
        if (changed) Record(context, plan, reason);
    }
    static void Close(BotCountryTurnContext context, BotPlanMemory plan, string reason, BotPlanStatus status)
    { plan.preparation.reasonCode = reason; plan.preparation.ready = false;
      DiplomacyManager.Instance?.CancelPreparationWarning(context.CountryTag, plan.preparation.targetTag, plan.createdTurn);
      context.Memory.UpdatePreparation(plan.id, plan.preparation);
      context.Memory.SetPlanStatus(plan.id, status, reason); }
}
