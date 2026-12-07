using System;
using System.Collections.Generic;

internal sealed partial class BotMemoryStore
{
    readonly Dictionary<int, BotPlanMemory> landOrders = new Dictionary<int, BotPlanMemory>();

    internal bool UpdateLandMovement(string tag, long id, int turn, BotLandMovementMemory data)
    {
        if (!countries.TryGetValue(tag, out var country) || !country.plans.TryGetValue(id, out var plan)
            || Terminal(plan.status) || plan.categoryCode != BotLandMovementPolicy.Category
            || !BotMemoryValidation.LandMovement(data, turn)) return false;
        if (data.orderId > 0 && landOrders.TryGetValue(data.orderId, out var other) && other.id != id) return false;
        if (plan.landMovement?.orderId > 0) landOrders.Remove(plan.landMovement.orderId);
        plan.landMovement = data.Copy(); plan.updatedTurn = turn; plan.reasonCode = data.reasonCode;
        if (data.orderId > 0 && data.stepStatus == BotLandStepStatus.Pending) landOrders[data.orderId] = plan;
        return true;
    }

    // Olayda dünya okunmaz; gerçek komutun her adım sonucu yalnız kendi
    // miktar tahsisinin konum niyetini ilerletir. Tanılama kapalıyken de çalışır.
    void LandMovementResolved(GameplayActionOutcome outcome)
    {
        if (!outcome.OrderId.HasValue
            || !landOrders.TryGetValue(outcome.OrderId.Value, out var plan)) return;
        var data = plan.landMovement;
        if (data == null || data.stepStatus != BotLandStepStatus.Pending) return;
        bool progressingRoute = outcome.Kind == ActionOutcomeKind.Queued && data.orderIsRoute;
        if (outcome.Kind == ActionOutcomeKind.Queued && !progressingRoute) return;
        if (!progressingRoute) landOrders.Remove(outcome.OrderId.Value);
        int turn = owner.CurrentTurn;
        if (outcome.Kind == ActionOutcomeKind.Applied || progressingRoute)
        {
            data.currentId = data.nextId;
            if (data.remainingPath.Count > 1 && data.remainingPath[1] == data.currentId) data.remainingPath.RemoveAt(0);
            else data.remainingPath.Clear();
            data.stepStatus = progressingRoute ? BotLandStepStatus.Pending : BotLandStepStatus.Arrived;
            data.lastProgressTurn = turn;
            data.blockedSinceTurn = 0; data.failureRetries = 0;
            data.reasonCode = data.currentId == data.destinationId ? "land_arrived" : "land_progress";
        }
        else
        {
            data.stepStatus = BotLandStepStatus.Failed; data.failureRetries++;
            data.reasonCode = "land_rejected"; // Eski yol niyeti erişim değişimi kanıtı için kalır; yeniden doğrulanmadan kullanılmaz.
        }
        if (progressingRoute) data.nextId = data.remainingPath[1];
        else { data.orderId = 0; data.nextId = null; data.orderIsRoute = false; }
        data.commitmentId = 0; plan.updatedTurn = turn;
        TryRecord(plan.countryTag, turn, new BotDecisionInput { CategoryCode = BotLandMovementPolicy.Category,
            ActionCode = "land_step_resolution", ReasonCode = data.reasonCode, PlanId = plan.id,
            SourceId = data.sourceId, TargetId = data.currentId, LandMovement = new BotLandMovementDecision {
                quantity = data.quantity, tier = data.tier, experienceTier = data.experienceTier,
                minimumArrivalPasses = Math.Max(0, data.remainingPath.Count - 1),
                arrivalEstimateKnown = outcome.Kind == ActionOutcomeKind.Applied || progressingRoute } }, BotDecisionChoice.NoAction, null);
        // Kapanış hiçbir accepted emri iptal etmez. Ara adım sonraki güvenli fazı bekler.
        if (!Terminal(plan.status) && data.currentId == data.destinationId && data.stepStatus == BotLandStepStatus.Arrived)
            SetStatus(plan.countryTag, plan.id, turn, BotPlanStatus.Completed, "land_arrived");
    }
    void LandMovementCancelled(int orderId)
    {
        if (!landOrders.TryGetValue(orderId, out var plan)) return;
        landOrders.Remove(orderId);
        if (plan.landMovement == null) return;
        plan.landMovement.stepStatus = BotLandStepStatus.Cancelled;
        plan.landMovement.orderId = 0; plan.landMovement.nextId = null; plan.landMovement.commitmentId = 0;
        plan.landMovement.orderIsRoute = false;
        plan.landMovement.reasonCode = "land_cancelled"; plan.updatedTurn = owner.CurrentTurn;
        if (!Terminal(plan.status)) SetStatus(plan.countryTag, plan.id, owner.CurrentTurn, BotPlanStatus.Cancelled, "land_cancelled");
    }
    void ReconcileLandMovement(Country country, ArmyManager army, string tag, int turn)
    {
        if (army == null) return;
        bool hasPending = false;
        foreach (var plan in country.plans.Values) hasPending |= plan.landMovement?.stepStatus == BotLandStepStatus.Pending;
        if (!hasPending) return;
        army.CopyPendingMovementForWorldRead(tag, pendingBuffer);
        pendingIds.Clear(); foreach (var pending in pendingBuffer) pendingIds.Add(pending.OrderId);
        foreach (var plan in new List<BotPlanMemory>(country.plans.Values))
        {
            var data = plan.landMovement;
            if (data == null || data.stepStatus != BotLandStepStatus.Pending) continue;
            if (pendingIds.Contains(data.orderId))
            {
                foreach (var pending in pendingBuffer) if (pending.OrderId == data.orderId && pending.IsRoute)
                {
                    int index = data.remainingPath.IndexOf(pending.FromProvinceId);
                    if (index < 0 || index + 1 >= data.remainingPath.Count || data.remainingPath[index + 1] != pending.NextProvinceId) break;
                    if (index > 0) data.remainingPath.RemoveRange(0, index);
                    data.currentId = pending.FromProvinceId; data.nextId = pending.NextProvinceId; data.orderIsRoute = true;
                    break;
                }
                continue;
            }
            landOrders.Remove(data.orderId); data.stepStatus = BotLandStepStatus.Unobserved;
            data.orderId = 0; data.nextId = null; data.orderIsRoute = false; data.reasonCode = "land_unobserved"; plan.updatedTurn = turn;
            if (!Terminal(plan.status)) SetStatus(tag, plan.id, turn, BotPlanStatus.Invalidated, "land_unobserved");
        }
    }
}
