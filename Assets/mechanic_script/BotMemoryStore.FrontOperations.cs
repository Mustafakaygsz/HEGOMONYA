using System.Collections.Generic;

internal sealed partial class BotMemoryStore
{
    readonly Dictionary<int, BotPlanMemory> frontOrders = new Dictionary<int, BotPlanMemory>();

    internal bool UpdateFrontOperation(string tag, long id, int turn, BotFrontOperationMemory data)
    {
        if (!countries.TryGetValue(tag, out var country) || !country.plans.TryGetValue(id, out var plan)
            || Terminal(plan.status) || plan.categoryCode != BotFrontPolicy.Category
            || !BotMemoryValidation.FrontOperation(data, turn)) return false;
        if (data.orderId > 0 && frontOrders.TryGetValue(data.orderId, out var other) && other.id != id) return false;
        if (plan.frontOperation?.orderId > 0) frontOrders.Remove(plan.frontOperation.orderId);
        plan.frontOperation = data.Copy(); plan.updatedTurn = turn; plan.reasonCode = data.reasonCode;
        if (data.orderId > 0) frontOrders[data.orderId] = plan;
        return true;
    }

    // Operasyon ilerlemesi tanılama retention'ına/ayarına bağlı değildir.
    void FrontCombatResolved(int orderId, ArmyManager.CombatReport report)
    {
        if (report == null || !frontOrders.TryGetValue(orderId, out var plan)) return;
        var data = plan.frontOperation;
        if (data == null || plan.countryTag != report.attackerTag
            || data.stagingId != report.fromId || data.targetId != report.toId) return;
        data.hasActualCombat = true; data.actualVictory = report.attackerWon;
        data.actualLosses += report.attackerLosses; data.actualSurvivors = report.attackerSurvivors;
    }
    void FrontAttackResolved(GameplayActionOutcome outcome)
    {
        if (!outcome.OrderId.HasValue || outcome.Kind == ActionOutcomeKind.Queued) return;
        CompleteFrontOrder(outcome.OrderId.Value, outcome.Kind == ActionOutcomeKind.Applied
            ? BotResolutionState.Applied : BotResolutionState.Failed);
    }
    void CompleteFrontOrder(int id, BotResolutionState result)
    {
        if (!frontOrders.TryGetValue(id, out var plan)) return;
        frontOrders.Remove(id);
        var data = plan.frontOperation;
        data.orderId = 0; data.phase = BotFrontPhase.Outcome; data.result = result;
        data.lastProgressTurn = owner.CurrentTurn; plan.updatedTurn = owner.CurrentTurn;
    }
    void ReconcileFrontOrders(Country country, ArmyManager army, string tag)
    {
        if (army == null) return;
        bool pending = false;
        foreach (var plan in country.plans.Values) pending |= plan.frontOperation?.orderId > 0;
        if (!pending) return;
        army.CopyPendingMovementForWorldRead(tag, pendingBuffer);
        pendingIds.Clear(); foreach (var order in pendingBuffer) pendingIds.Add(order.OrderId);
        foreach (var plan in country.plans.Values)
            if (plan.frontOperation?.orderId > 0 && !pendingIds.Contains(plan.frontOperation.orderId))
                CompleteFrontOrder(plan.frontOperation.orderId, BotResolutionState.Unobserved);
    }
}
