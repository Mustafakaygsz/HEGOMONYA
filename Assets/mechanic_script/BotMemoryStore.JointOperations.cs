using System;
using System.Collections.Generic;

internal sealed partial class BotMemoryStore
{
    readonly Dictionary<int, BotPlanMemory> jointOrders = new Dictionary<int, BotPlanMemory>();

    internal bool UpdateJoint(string tag, long id, int turn, BotJointOperation data)
    {
        if (!countries.TryGetValue(tag, out var country) || !country.plans.TryGetValue(id, out var plan)
            || Terminal(plan.status) || plan.categoryCode != BotJointPolicy.Category || !BotMemoryValidation.Joint(data, turn)) return false;
        if (data.orderId > 0 && jointOrders.TryGetValue(data.orderId, out var other) && other.id != id) return false;
        if (plan.joint?.orderId > 0) jointOrders.Remove(plan.joint.orderId);
        if (plan.joint == null || plan.joint.stagingId != data.stagingId || plan.joint.targetId != data.targetId)
        {
            var references = PrepareReferences(tag, new[] {
                new BotPlanReference { kind = BotReferenceKind.Province, entityId = data.stagingId, intentCode = "joint_staging" },
                new BotPlanReference { kind = BotReferenceKind.Province, entityId = data.targetId, intentCode = "joint_target" } });
            Index(plan, false); plan.references = references; Index(plan, true);
        }
        plan.joint = data.Copy(); plan.updatedTurn = turn; plan.reasonCode = data.reasonCode;
        if (data.orderId > 0) jointOrders[data.orderId] = plan;
        return true;
    }

    // Native kaynak başına tek emir vardır. Rapor, accepted kaynak/hedef/profil ile bağlanır.
    void JointCombatObserved(ArmyManager.CombatReport report)
    {
        if (report == null) return;
        if (countries.TryGetValue(report.attackerTag ?? "", out var attacker))
            foreach (var plan in attacker.plans.Values)
            {
                var data = plan.joint;
                if (Terminal(plan.status) || data == null || data.orderId <= 0 || !data.atSea
                    || data.currentId != report.fromId || data.nextId != report.toId
                    || (data.hasCombat ? data.actualSurvivors : data.quantity) != report.attackerSent || data.tier != report.attackerTier
                    || (data.command != ArmyActionKind.LandingAttack && data.command != ArmyActionKind.Disembark)) continue;
                data.hasCombat = true; data.actualVictory = report.attackerWon;
                data.actualLosses += report.attackerLosses; data.actualSurvivors = report.attackerSurvivors;
                data.experienceTier = report.attackerExperienceAfter;
            }
        if (!report.defenderIsTransport || !countries.TryGetValue(report.defenderTag ?? "", out var defender)) return;
        foreach (var plan in new List<BotPlanMemory>(defender.plans.Values))
        {
            var data = plan.joint;
            if (Terminal(plan.status) || data == null || !data.atSea || data.currentId != report.toId
                || data.quantity != report.defenderInitial || data.tier != report.defenderTier
                || data.experienceTier != report.defenderExperience) continue;
            data.quantity = report.defenderSurvivors; data.experienceTier = report.defenderExperienceAfter;
            data.reasonCode = "joint_protection"; plan.updatedTurn = owner.CurrentTurn;
            if (data.quantity <= 0)
            {
                data.phase = BotJointPhase.Invalidated; data.reasonCode = "joint_identity";
                SetStatus(plan.countryTag, plan.id, owner.CurrentTurn, BotPlanStatus.Invalidated, data.reasonCode);
            }
            JointRecord(plan, "joint_cargo_outcome");
        }
    }

    void CompleteJointOrder(int order, BotResolutionState result)
    {
        if (!jointOrders.TryGetValue(order, out var plan)) return;
        jointOrders.Remove(order); var data = plan.joint;
        if (data == null || Terminal(plan.status)) return;
        string destination = data.nextId; data.orderId = 0; data.nextId = null; data.result = result;
        if (result == BotResolutionState.Applied)
        {
            var province = MapManager.Instance?.GetProvince(destination);
            if (province?.IsSea == true)
            {
                var stack = owner.armyManager?.GetSeaTroopStacks(destination).Find(s => s.OwnerTag == plan.countryTag && s.Tier == data.tier && s.ExperienceTier == data.experienceTier && s.IsTransport);
                if (!stack.HasValue || !stack.Value.IsTransport || stack.Value.Amount < data.quantity
                    || stack.Value.Tier != data.tier || stack.Value.ExperienceTier != data.experienceTier) result = BotResolutionState.Unobserved;
                else { data.currentId = destination; data.atSea = true;
                    data.phase = data.recoveryTurn > 0 ? BotJointPhase.Returning : BotJointPhase.Transit; }
            }
            else if (province?.IsLand == true)
            {
                var stack = owner.armyManager != null ? owner.armyManager.GetLandTroopStacks(destination).Find(s => s.OwnerTag == plan.countryTag && s.Tier == data.tier && s.ExperienceTier == data.experienceTier) : default;
                int survivors = data.hasCombat ? data.actualSurvivors : data.quantity;
                if ((data.hasCombat && !data.actualVictory) || stack.Amount < survivors || survivors <= 0
                    || stack.Tier != data.tier || stack.ExperienceTier != data.experienceTier)
                {
                    data.phase = BotJointPhase.Invalidated; data.reasonCode = "joint_landing_failed";
                    SetStatus(plan.countryTag, plan.id, owner.CurrentTurn, BotPlanStatus.Invalidated, data.reasonCode);
                    JointRecord(plan, "joint_landing_outcome"); return;
                }
                data.currentId = destination; data.atSea = false; data.quantity = survivors;
                data.landedQuantity = survivors; data.occupationObserved = destination == data.targetId && province.ControllerTag == plan.countryTag;
                data.phase = data.recoveryTurn > 0 ? BotJointPhase.Completed : BotJointPhase.Securing;
            }
            else result = BotResolutionState.Unobserved;
        }
        data.result = result; plan.updatedTurn = owner.CurrentTurn;
        if (result == BotResolutionState.Applied)
        { data.lastProgressTurn = owner.CurrentTurn; data.waitingSinceTurn = 0; data.reasonCode = "joint_progress"; }
        else
        {
            // Özellikle load'da kayıp ID gerçek varış gibi yorumlanmaz. Replay yoktur.
            data.phase = BotJointPhase.Invalidated; data.reasonCode = "joint_identity";
            SetStatus(plan.countryTag, plan.id, owner.CurrentTurn, BotPlanStatus.Invalidated, data.reasonCode);
        }
        JointRecord(plan, "joint_resolution");
    }

    void JointRecord(BotPlanMemory plan, string action)
        => TryRecord(plan.countryTag, owner.CurrentTurn, new BotDecisionInput { CategoryCode = BotJointPolicy.Category,
            ActionCode = action, ReasonCode = plan.joint.reasonCode, PlanId = plan.id,
            SourceId = plan.joint.currentId, TargetId = plan.joint.targetId, Joint = plan.joint }, BotDecisionChoice.NoAction, null);

    void ReconcileJointOrders(Country country, ArmyManager army, string tag, bool afterLoad)
    {
        if (army == null) return;
        army.CopyPendingMovementForWorldRead(tag, pendingBuffer); pendingIds.Clear();
        foreach (var order in pendingBuffer) pendingIds.Add(order.OrderId);
        foreach (var plan in new List<BotPlanMemory>(country.plans.Values)) if (plan.joint != null && !Terminal(plan.status))
        {
            var data = plan.joint;
            if (afterLoad) { data.assignmentId = 0; data.protectionAssigned = data.protectionEffective = 0; }
            if (data.orderId > 0 && !pendingIds.Contains(data.orderId)) CompleteJointOrder(data.orderId, BotResolutionState.Unobserved);
        }
    }
}
