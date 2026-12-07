using System.Collections.Generic;

internal sealed partial class BotMemoryStore
{
    readonly Dictionary<int, BotPlanMemory> navalOrders = new Dictionary<int, BotPlanMemory>();

    void NavalRetargeted(int order, ArmyActionRequest request)
    {
        string enemy = null;
        var army = owner.armyManager;
        bool coastal = request.Kind == ArmyActionKind.Bombardment;
        bool transport = false;
        if (army == null) return;
        if (coastal)
        {
            foreach (var resident in army.GetLandTroopStacks(request.TargetId))
                if (resident.Amount > 0 && DiplomacyManager.Instance?.IsAtWar(request.Actor, resident.OwnerTag) == true) { enemy = resident.OwnerTag; break; }
        }
        else
            foreach (var resident in army.GetSeaTroopStacks(request.TargetId))
                if (resident.Amount > 0 && DiplomacyManager.Instance?.IsAtWar(request.Actor, resident.OwnerTag) == true)
                { if (enemy == null) enemy = resident.OwnerTag; transport |= resident.IsTransport; }
        if (navalOrders.TryGetValue(order, out var plan) && plan.naval != null && plan.countryTag == request.Actor)
        {
            var data = plan.naval; data.targetId = data.nextId = request.TargetId; data.action = request.Kind;
            data.enemyTag = enemy;
            foreach (var reference in plan.references)
            {
                if (reference.intentCode == "naval_target") reference.entityId = request.TargetId;
                if (reference.intentCode == "naval_war") reference.countryTag = enemy;
            }
        }
        if (movement.TryGetValue(order, out var record) && record.naval != null && record.countryTag == request.Actor)
        {
            record.targetId = request.TargetId; record.naval.objectiveId = request.TargetId;
            record.naval.coastal = coastal; record.naval.transportTarget = transport; record.naval.enemyTag = enemy;
            record.naval.targetDistance = army.GetMilitaryTargetDistance(request.Actor, request.SourceId, request.TargetId);
            record.naval.purposeCode = coastal ? "naval_coastal_fire" : transport ? "naval_transport_interception" : "naval_combat";
            if (army.GetCombatPreview(request, out var preview, true).Legal && preview.Encounters.Count > 0)
            {
                var estimate = preview.Encounters[0];
                record.naval.expectedLosses = estimate.attackerLosses; record.naval.expectedEnemyLosses = estimate.defenderLosses;
                record.naval.expectedSurvivors = estimate.attackerSurvivors;
            }
        }
    }

    internal bool UpdateNaval(string tag, long id, int turn, BotNavalIntent data)
    {
        if (!countries.TryGetValue(tag, out var country) || !country.plans.TryGetValue(id, out var plan)
            || Terminal(plan.status) || plan.categoryCode != BotNavalPolicy.Category || !BotMemoryValidation.NavalIntent(data, turn)) return false;
        if (data.orderId > 0 && navalOrders.TryGetValue(data.orderId, out var other) && other.id != id) return false;
        if (plan.naval?.orderId > 0) navalOrders.Remove(plan.naval.orderId);
        plan.naval = data.Copy(); plan.updatedTurn = turn; plan.reasonCode = data.reasonCode;
        if (data.orderId > 0) navalOrders[data.orderId] = plan;
        return true;
    }
    void NavalCombatResolved(int order, ArmyManager.CombatReport report)
    {
        if (report == null) return;
        if (navalOrders.TryGetValue(order, out var plan) && plan.naval != null
            && plan.countryTag == report.attackerTag && plan.naval.currentId == report.fromId
            && plan.naval.nextId == report.toId)
        {
            var data = plan.naval; data.hasCombat = true; data.actualVictory = report.attackerWon;
            data.actualLosses += report.attackerLosses; data.actualEnemyLosses += report.defenderLosses;
            data.actualSurvivors = report.attackerSurvivors; data.actualExperience = report.attackerExperienceAfter;
        }
        if (!movement.TryGetValue(order, out var record) || record.naval == null
            || record.countryTag != report.attackerTag || record.sourceId != report.fromId || record.targetId != report.toId) return;
        var evidence = record.naval; evidence.hasActualOutcome = true; evidence.actualVictory = report.attackerWon;
        evidence.actualLosses += report.attackerLosses; evidence.actualEnemyLosses += report.defenderLosses;
        evidence.actualSurvivors = report.attackerSurvivors;
    }
    void CompleteNavalOrder(int order, BotResolutionState result)
    {
        if (!navalOrders.TryGetValue(order, out var plan)) return;
        navalOrders.Remove(order); var data = plan.naval; if (data == null) return;
        string source = data.currentId;
        data.result = result; data.orderId = 0;
        if (result == BotResolutionState.Applied)
        {
            if (data.action == ArmyActionKind.SeaMovement || (data.action == ArmyActionKind.NavalAttack && data.hasCombat && data.actualVictory))
                data.currentId = data.nextId;
            if (data.hasCombat)
            {
                data.quantity = data.actualSurvivors; data.experienceTier = data.actualExperience;
                data.stationId = data.currentId; data.remainingPath = new List<string> { data.currentId };
            }
            if (data.action == ArmyActionKind.SeaMovement)
            {
                int index = data.remainingPath.IndexOf(data.currentId);
                if (index >= 0) data.remainingPath.RemoveRange(0, index); else data.remainingPath.Clear();
            }
            data.lastProgressTurn = owner.CurrentTurn; data.reasonCode = "naval_resolved";
        }
        else data.reasonCode = "naval_failed";
        data.nextId = null; plan.updatedTurn = owner.CurrentTurn;
        TryRecord(plan.countryTag, owner.CurrentTurn, new BotDecisionInput { CategoryCode = BotNavalPolicy.Category,
            ActionCode = "naval_resolution", ReasonCode = data.reasonCode, PlanId = plan.id, SourceId = source,
            TargetId = data.currentId, Naval = new BotNavalDecision { quantity = data.quantity, tier = data.tier,
                experienceTier = data.experienceTier, movementRange = MilitaryTierRules.ShipRange(data.tier),
                attackRange = MilitaryTierRules.ShipRange(data.tier), hasActualOutcome = data.hasCombat,
                actualVictory = data.actualVictory, actualLosses = data.actualLosses, actualEnemyLosses = data.actualEnemyLosses,
                actualSurvivors = data.actualSurvivors, purposeCode = "naval_outcome", enemyTag = data.enemyTag, objectiveId = data.targetId, stationId = data.stationId } }, BotDecisionChoice.NoAction, null);
        if (!Terminal(plan.status) && (result != BotResolutionState.Applied || data.action != ArmyActionKind.SeaMovement))
            SetStatus(plan.countryTag, plan.id, owner.CurrentTurn,
                result == BotResolutionState.Applied ? BotPlanStatus.Completed : BotPlanStatus.Invalidated, data.reasonCode);
    }
    void NavalMovementResolved(GameplayActionOutcome outcome)
    {
        if (outcome.OrderId.HasValue && outcome.Kind != ActionOutcomeKind.Queued)
            CompleteNavalOrder(outcome.OrderId.Value, outcome.Kind == ActionOutcomeKind.Applied ? BotResolutionState.Applied : BotResolutionState.Failed);
    }
    void ReconcileNavalOrders(Country country, ArmyManager army, string tag)
    {
        if (army == null) return;
        bool pending = false; foreach (var plan in country.plans.Values) pending |= plan.naval?.orderId > 0;
        if (!pending) return;
        army.CopyPendingMovementForWorldRead(tag, pendingBuffer); pendingIds.Clear();
        foreach (var order in pendingBuffer) pendingIds.Add(order.OrderId);
        foreach (var plan in new List<BotPlanMemory>(country.plans.Values))
            if (plan.naval?.orderId > 0 && !pendingIds.Contains(plan.naval.orderId)) CompleteNavalOrder(plan.naval.orderId, BotResolutionState.Unobserved);
    }
}
