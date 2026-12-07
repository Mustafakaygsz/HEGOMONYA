using System;
using System.Collections.Generic;

public partial class ArmyManager
{
    internal const float NewRecruitMorale = 75f;
    internal float FreshRecruitDefensePerStrength
        => GetLandDefenseMultiplier(new LandTroopStack("", 1, 1, 0, NewRecruitMorale));
    internal bool TryReadLandApproachVia(string actor, string source, string via, string target, int rank)
        => TryGetMovementHPCost(actor, source, via, out _, rank, -1, source)
            && TryGetMovementHPCost(actor, via, target, out _, rank, -1, source);

    internal WorldProductionEconomyRead ReadProductionEconomy(string country)
    {
        var active = ReadArmyUpkeep(country, false);
        var pending = ReadArmyUpkeep(country, true);
        // Kara ve gemi üretimi aynı RecruitTroops nüfus/kota sahibini kullanır.
        double manpower = Math.Max(0, pending.Force - active.Force);
        return new WorldProductionEconomyRead(active.Cost, pending.Cost,
            Math.Max(0, pending.Population - manpower), pending.Force, pending.BaseCost);
    }

    long movementReadRevision, cachedMovementReadRevision = -1;
    readonly Dictionary<string, List<WorldPendingMovement>> pendingMovementReads = new Dictionary<string, List<WorldPendingMovement>>(StringComparer.Ordinal);
    void MarkMovementOrdersChanged()
    {
        unchecked { movementReadRevision++; }
        pendingMovementReads.Clear(); cachedMovementReadRevision = -1;
        FinanceWorldRevision.ReadChanged();
    }

    // İkinci kuyruk yok. Çağıranın tekrar kullanabildiği tamponlara mevcut niyetler kopyalanır.
    internal void CopyPendingMovementForWorldRead(string actor, List<WorldPendingMovement> destination)
    {
        if (destination == null) throw new ArgumentNullException(nameof(destination));
        destination.Clear();
        if (cachedMovementReadRevision != movementReadRevision)
        {
            pendingMovementReads.Clear();
            foreach (var order in _pendingMoveOrders)
                if (order != null) AddPendingMovementRead(order.actorTag,
                    new WorldPendingMovement(order.routeId, order.amount, order.fromId, order.toId, false,
                        order.sharedCommand ? (ArmyActionKind?)order.commandKind : null,
                        order.hasLandProfile ? order.commandTier : 0, order.hasLandProfile ? order.landExperienceRank : -1));
            foreach (var order in _pendingRouteMoveOrders)
                if (order != null && order.nextHopIndex >= 0 && order.nextHopIndex + 1 < order.path.Count)
                    AddPendingMovementRead(order.actorTag, new WorldPendingMovement(order.routeId, order.amount,
                        order.path[order.nextHopIndex], order.path[order.nextHopIndex + 1], true, null,
                        order.hasLandProfile ? order.commandTier : 0, order.hasLandProfile ? order.landExperienceRank : -1));
            foreach (var orders in pendingMovementReads.Values) orders.Sort((a, b) => a.OrderId.CompareTo(b.OrderId));
            cachedMovementReadRevision = movementReadRevision;
        }
        if (actor != null && pendingMovementReads.TryGetValue(actor, out var current)) destination.AddRange(current);
    }

    void AddPendingMovementRead(string actor, WorldPendingMovement value)
    {
        if (string.IsNullOrEmpty(actor)) return;
        if (!pendingMovementReads.TryGetValue(actor, out var list)) pendingMovementReads[actor] = list = new List<WorldPendingMovement>();
        list.Add(value);
    }

    internal void CopyPendingProductionForWorldRead(string actor, string provinceId, List<WorldPendingProduction> destination)
    {
        if (destination == null) throw new ArgumentNullException(nameof(destination));
        destination.Clear();
        if (string.IsNullOrEmpty(provinceId) || !_recruitQueues.TryGetValue(provinceId, out var queue) || queue == null) return;
        foreach (var item in queue)
            if (item != null && item.ownerTag == actor)
                destination.Add(new WorldPendingProduction(item.amount, item.tier, item.remainingTurns, item.isShip, item.launchSeaId,
                    CanProduceMilitaryUnitConditions(provinceId, actor, item.tier, item.isShip, false, out _)
                        && (item.isShip ? CanLaunchShips(provinceId, item.launchSeaId, actor, item.tier)
                                && GetShipLaunchCapacity(item.launchSeaId, actor) >= item.amount
                            : CanShareExperience(provinceId, 0) && CanShareUnitTier(provinceId, actor, item.tier))));
    }
}
