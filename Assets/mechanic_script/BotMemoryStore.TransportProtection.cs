using System;
using System.Collections.Generic;

internal sealed partial class BotMemoryStore
{
    // Gözlenen kendi transport emrinin tekil aboneliği; ikinci emir kuyruğu değildir.
    readonly Dictionary<int, BotPlanMemory> escortOrders = new Dictionary<int, BotPlanMemory>();
    void EscortCombatObserved(ArmyManager.CombatReport report)
    {
        if (report == null || !report.defenderIsTransport || report.defenderLosses <= 0
            || string.IsNullOrEmpty(report.defenderTag) || !countries.TryGetValue(report.defenderTag, out var country)) return;
        try
        {
            foreach (var plan in new List<BotPlanMemory>(country.plans.Values))
            {
                var data = plan.escort;
                if (Terminal(plan.status) || data == null || !data.forceAtSea || data.forceId != report.toId
                    || data.forceAmount != report.defenderInitial || data.forceTier != report.defenderTier
                    || data.forceExperience != report.defenderExperience) continue;
                data.observedCargoReduction = (int)Math.Min(int.MaxValue, (long)data.observedCargoReduction + report.defenderLosses);
                data.assigned = data.effective = 0; data.deficit = data.required;
                data.holdRecommended = data.exposed = true; data.phase = BotEscortPhase.Waiting; data.reasonCode = "escort_insufficient";
                if (report.defenderSurvivors > 0)
                {
                    data.forceAmount = report.defenderSurvivors; data.forceExperience = report.defenderExperienceAfter;
                    data.expectedCargoLoss = Math.Min(data.expectedCargoLoss, data.forceAmount);
                }
                else { data.phase = BotEscortPhase.Invalidated; data.reasonCode = "escort_identity_changed";
                    SetStatus(plan.countryTag, plan.id, owner.CurrentTurn, BotPlanStatus.Invalidated, data.reasonCode); }
                plan.updatedTurn = owner.CurrentTurn;
                TryRecord(plan.countryTag, owner.CurrentTurn, new BotDecisionInput { CategoryCode = BotTransportPolicy.Category,
                    ActionCode = "escort_cargo_outcome", ReasonCode = data.reasonCode, PlanId = plan.id,
                    SourceId = data.forceId, TargetId = data.seaId, Escort = data }, BotDecisionChoice.NoAction, null);
            }
        }
        catch (Exception exception) { ReportDiagnosticFailure(exception); }
    }
    internal bool UpdateEscort(string tag, long id, int turn, BotEscortMission data)
    {
        if (!countries.TryGetValue(tag, out var country) || !country.plans.TryGetValue(id, out var plan)
            || Terminal(plan.status) || plan.categoryCode != BotTransportPolicy.Category || !BotMemoryValidation.Escort(data, turn)) return false;
        if (data.forceOrderId > 0 && escortOrders.TryGetValue(data.forceOrderId, out var other) && other.id != id) return false;
        if (plan.escort?.forceOrderId > 0) escortOrders.Remove(plan.escort.forceOrderId);
        plan.escort = data.Copy(); plan.updatedTurn = turn; plan.reasonCode = data.reasonCode;
        if (data.forceOrderId > 0) escortOrders[data.forceOrderId] = plan;
        return true;
    }
    void AdvanceEscortRoute(int orderId)
    {
        if (!escortOrders.TryGetValue(orderId, out var plan) || Terminal(plan.status) || plan.escort?.forceOrderIsRoute != true) return;
        var data = plan.escort; string next = data.nextForceId;
        var province = MapManager.Instance?.GetProvince(next);
        if (province?.IsLand == true) { CompleteEscortOrder(orderId, BotResolutionState.Applied); return; }
        var stack = owner.armyManager?.GetSeaTroopStacks(next).Find(s => s.OwnerTag == plan.countryTag && s.Tier == data.forceTier && s.ExperienceTier == data.forceExperience && s.IsTransport);
        if (province?.IsSea != true || !stack.HasValue || !stack.Value.IsTransport || stack.Value.Amount != data.forceAmount
            || stack.Value.Tier != data.forceTier || stack.Value.ExperienceTier != data.forceExperience)
        { CompleteEscortOrder(orderId, BotResolutionState.Unobserved); return; }
        data.forceId = next; data.seaId = next; data.forceAtSea = true; data.routeUnknown = true;
        data.assigned = data.effective = 0; data.deficit = data.required; data.holdRecommended = true;
        data.lastProgressTurn = owner.CurrentTurn; data.phase = BotEscortPhase.Following; data.reasonCode = "escort_following";
        plan.updatedTurn = owner.CurrentTurn;
        // Emir ID'si sürer. Bir sonraki hazır geçiş gerçek yeni hop'u kendi pending indeksinden okur.
        TryRecord(plan.countryTag, owner.CurrentTurn, new BotDecisionInput { CategoryCode = BotTransportPolicy.Category,
            ActionCode = "escort_route_progress", ReasonCode = data.reasonCode, PlanId = plan.id,
            SourceId = data.forceId, TargetId = data.seaId, Escort = data }, BotDecisionChoice.NoAction, null);
    }
    void CompleteEscortOrder(int orderId, BotResolutionState result)
    {
        if (!escortOrders.TryGetValue(orderId, out var plan)) return;
        escortOrders.Remove(orderId); var data = plan.escort; if (data == null) return;
        string destination = data.nextForceId; data.forceOrderId = 0; data.nextForceId = null; data.forceOrderIsRoute = false;
        if (Terminal(plan.status)) return;
        data.assigned = data.effective = 0; data.deficit = data.required; data.holdRecommended = true;
        if (result == BotResolutionState.Applied)
        {
            var province = MapManager.Instance?.GetProvince(destination);
            if (province?.IsLand == true)
            {
                data.phase = BotEscortPhase.Completed; data.reasonCode = "escort_landed";
                SetStatus(plan.countryTag, plan.id, owner.CurrentTurn, BotPlanStatus.Completed, data.reasonCode);
            }
            else if (province?.IsSea == true)
            {
                data.forceId = destination; data.seaId = destination; data.forceAtSea = true;
                data.lastProgressTurn = owner.CurrentTurn; data.phase = BotEscortPhase.Waiting;
                data.routeUnknown = true; data.reasonCode = "escort_following";
                // Sonraki politika geçişinde canlı miktar/profil/merge tekrar denetlenir.
            }
        }
        else
        {
            data.phase = BotEscortPhase.Invalidated; data.reasonCode = "escort_identity_changed";
            SetStatus(plan.countryTag, plan.id, owner.CurrentTurn, BotPlanStatus.Invalidated, data.reasonCode);
        }
        plan.updatedTurn = owner.CurrentTurn;
        TryRecord(plan.countryTag, owner.CurrentTurn, new BotDecisionInput { CategoryCode = BotTransportPolicy.Category,
            ActionCode = "escort_resolution", ReasonCode = data.reasonCode, PlanId = plan.id,
            SourceId = data.forceId, TargetId = destination, Escort = data }, BotDecisionChoice.NoAction, null);
    }
    void ReconcileEscortOrders(Country country, ArmyManager army, string tag, bool afterLoad)
    {
        if (army == null) return;
        army.CopyPendingMovementForWorldRead(tag, pendingBuffer); pendingIds.Clear();
        foreach (var order in pendingBuffer) pendingIds.Add(order.OrderId);
        foreach (var plan in new List<BotPlanMemory>(country.plans.Values)) if (plan.escort != null)
        {
            var data = plan.escort;
            if (afterLoad) { data.assignmentId = 0; data.assigned = data.effective = 0; data.deficit = data.required; data.holdRecommended = true; }
            if (data.forceOrderId > 0 && !pendingIds.Contains(data.forceOrderId)) CompleteEscortOrder(data.forceOrderId, BotResolutionState.Unobserved);
        }
    }
}
