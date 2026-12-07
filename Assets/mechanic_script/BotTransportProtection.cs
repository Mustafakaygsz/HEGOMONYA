using System;
using System.Collections.Generic;

// Tek sahibi BotTurnLifecycle. Korunan kuvveti sevk etmez; Stage 13'e sınırlı amaç verir.
internal sealed class BotTransportProtection
{
    readonly TurnManager owner;
    internal BotTransportProtection(TurnManager owner) { this.owner = owner; }
    sealed class Pass
    {
        internal BotCountryTurnContext context;
        internal readonly Dictionary<string, WorldPendingMovement> pending = new Dictionary<string, WorldPendingMovement>(StringComparer.Ordinal);
        internal readonly HashSet<string> busy = new HashSet<string>(StringComparer.Ordinal), destinations = new HashSet<string>(StringComparer.Ordinal);
        internal readonly HashSet<string> used = new HashSet<string>(StringComparer.Ordinal);
        internal int previews, actions;
    }
    static bool Open(BotPlanMemory plan) => (int)plan.status < (int)BotPlanStatus.Completed;
    static BotForceRequirement Scope(WorldUnitRead unit, int quantity) => new BotForceRequirement {
        provinceId = unit.ProvinceId, quantity = quantity, tier = unit.Tier, experienceTier = unit.ExperienceTier, atSea = true };
    static double Power(WorldUnitRead unit, int amount) => amount * (double)MilitaryTierRules.Strength(unit.Tier, true)
        * ArmyExperienceRules.CombatMultiplier(unit.ExperienceTier);
    static WorldUnitRead? Own(BotCountryTurnContext context, string id, bool sea, bool transport, int tier = 0, int rank = -1)
    {
        foreach (var unit in context.World.GetUnitsAt(id).KnownUnits)
            if (unit.OwnerTag == context.CountryTag && unit.IsAtSea == sea && (!sea || unit.IsTransport == transport)
                && (tier <= 0 || unit.Tier == tier) && (rank < 0 || unit.ExperienceTier == rank)) return unit;
        return null;
    }
    static BotPlanMemory Find(IReadOnlyList<BotPlanMemory> plans, long id)
    { foreach (var plan in plans) if (plan.id == id) return plan; return null; }

    // Etkin bağlam + gerçek kendi kuvveti gerekir. Gelecek sahibi bu sonuçtan hold önerisini okuyabilir.
    internal long RequestProtection(BotCountryTurnContext context, BotEscortRequest request)
    {
        if (request == null || request.OriginPlanId < 0 || request.CountryTag != context.CountryTag || !context.World.IsReady
            || !BotMemoryValidation.Identity(request.ForceLocationId) || !BotMemoryValidation.Identity(request.SupportedSeaId)
            || !context.World.TryGetProvince(request.SupportedSeaId, out var sea) || !sea.IsSea) return 0;
        var plans = context.Memory.ReadPlans(); int open = 0, missions = 0;
        WorldUnitRead? cargo = Own(context, request.ForceLocationId, true, true);
        if (!cargo.HasValue && request.OriginPlanId > 0) cargo = Own(context, request.ForceLocationId, false, false);
        if (!cargo.HasValue || cargo.Value.Amount < 1 || request.ForceQuantity < 0 || request.ForceQuantity > cargo.Value.Amount) return 0;
        int quantity = request.ForceQuantity > 0 ? request.ForceQuantity : cargo.Value.Amount;
        bool supported = cargo.Value.IsAtSea && request.SupportedSeaId == request.ForceLocationId;
        var topology = context.World.GetTopology(request.ForceLocationId);
        if (topology != null) foreach (string neighbor in topology.SeaNeighbors) supported |= neighbor == request.SupportedSeaId;
        if (!supported) return 0;
        if (request.OriginPlanId > 0 && Find(plans, request.OriginPlanId)?.status != BotPlanStatus.Active) return 0;
        foreach (var plan in plans)
        {
            if (Open(plan)) { open++; if (plan.escort != null) { missions++; if (plan.escort.forceId == request.ForceLocationId)
            {
                var existing = plan.escort.Copy();
                if (request.OriginPlanId == 0) return plan.id; // Normal keşif mevcut joint kesimini değiştirmez.
                if (existing.originPlanId != 0 && existing.originPlanId != request.OriginPlanId) return 0;
                if (existing.forceOrderId > 0) return plan.id;
                existing.originPlanId = request.OriginPlanId; existing.seaId = request.SupportedSeaId;
                existing.forceAmount = quantity; existing.routeUnknown = false; existing.holdRecommended = true;
                context.Memory.UpdateEscort(plan.id, existing); return plan.id;
            } } }
            else if (plan.escort?.forceId == request.ForceLocationId && context.Turn - plan.updatedTurn < BotNavalPolicy.Cooldown) return 0;
        }
        if (missions >= BotTransportPolicy.Missions || open >= BotMemoryLimits.OpenPlans - 4) return 0;
        if (request.OriginPlanId > 0 && Find(plans, request.OriginPlanId)?.status != BotPlanStatus.Active) return 0;
        // Hazırlık kesimi yalnız mevcut konum veya gerçek doğrudan deniz komşuluğudur; sefer rotası uydurulmaz.
        long id = context.Memory.CreatePlan(BotTransportPolicy.Category, new[] {
            new BotPlanReference { kind = BotReferenceKind.Province, entityId = request.ForceLocationId, intentCode = "escort_force_location" },
            new BotPlanReference { kind = BotReferenceKind.Province, entityId = request.SupportedSeaId, intentCode = "escort_supported_sea" } });
        var data = new BotEscortMission { forceId = cargo.Value.ProvinceId, seaId = request.SupportedSeaId,
            forceAmount = quantity, forceTier = cargo.Value.Tier, forceExperience = cargo.Value.ExperienceTier,
            forceAtSea = cargo.Value.IsAtSea, originPlanId = request.OriginPlanId, phase = BotEscortPhase.Requested,
            routeUnknown = request.OriginPlanId == 0 && cargo.Value.IsAtSea, createdTurn = context.Turn, lastProgressTurn = context.Turn, reasonCode = "escort_requested", holdRecommended = true };
        if (!context.Memory.UpdateEscort(id, data)) { context.Memory.SetPlanStatus(id, BotPlanStatus.Invalidated, "escort_closed"); return 0; }
        Record(context, id, data); return id;
    }
    internal BotEscortMission ReadReadiness(BotCountryTurnContext context, long mission)
    {
        var plan = Find(context.Memory.ReadPlans(), mission); var data = plan?.escort?.Copy();
        if (data != null && (plan.updatedTurn != context.Turn || plan.status != BotPlanStatus.Active))
        { data.assigned = data.effective = 0; data.deficit = data.required; data.holdRecommended = true; }
        return data;
    }
    // Aynı Stage 14 tehdit hesabının salt okunur kesim projeksiyonu. Hazır koruma iddiası değildir.
    internal BotEscortMission ReadExposure(BotCountryTurnContext context, WorldUnitRead cargo, string sea)
    {
        var data = new BotEscortMission { forceId = cargo.ProvinceId, seaId = sea, forceAmount = cargo.Amount,
            forceTier = cargo.Tier, forceExperience = cargo.ExperienceTier, forceAtSea = cargo.IsAtSea };
        Assess(new Pass { context = context }, cargo, data); return data;
    }
    internal void TrackJointOrder(BotCountryTurnContext context, long mission, long origin, int order, string next, int amount)
    {
        var plan = Find(context.Memory.ReadPlans(), mission); var data = plan?.escort;
        if (plan?.status != BotPlanStatus.Active || data == null || data.originPlanId != origin || order <= 0 || amount != data.forceAmount) return;
        data.forceOrderId = order; data.nextForceId = next; data.forceOrderIsRoute = false;
        data.phase = BotEscortPhase.Following; data.reasonCode = "escort_pending"; data.routeUnknown = false;
        context.Memory.UpdateEscort(plan.id, data);
    }

    internal void Process(BotCountryTurnContext context)
    {
        if (owner?.armyManager == null || !context.World.IsReady) return;
        // Geçen turdaki eskort holds yeni kıyı şartlarını gizlemez. Aynı fazda yeniden bağlanırlar.
        foreach (var plan in context.Memory.ReadPlans()) if (Open(plan) && plan.escort != null)
        {
            var data = plan.escort.Copy(); Release(context, plan.id, data); context.Memory.UpdateEscort(plan.id, data);
        }
        context.NavalOperations.RefreshProtection(context);
        var pass = new Pass { context = context };
        var orders = new List<WorldPendingMovement>(); context.World.CopyPendingMovement(orders);
        foreach (var order in orders) { pass.pending[order.FromProvinceId] = order; pass.busy.Add(order.FromProvinceId); pass.destinations.Add(order.NextProvinceId); }
        // Gerçek deniz kuvveti veya kabul edilmiş Embark. Yeni bir bindirme emri verilmez.
        var cargo = new List<WorldUnitRead>();
        foreach (var unit in context.World.OwnUnits) if (unit.IsAtSea && unit.IsTransport && unit.Amount > 0) cargo.Add(unit);
        cargo.Sort((a, b) => string.CompareOrdinal(a.ProvinceId, b.ProvinceId));
        int start = cargo.Count == 0 ? 0 : (context.Turn - 1) % cargo.Count;
        for (int i = 0; i < cargo.Count && i < BotTransportPolicy.Missions; i++)
        {
            var unit = cargo[(start + i) % cargo.Count];
            RequestProtection(context, new BotEscortRequest { CountryTag = context.CountryTag, ForceLocationId = unit.ProvinceId, SupportedSeaId = unit.ProvinceId });
        }
        foreach (var order in orders) if (!order.IsRoute && order.Kind == ArmyActionKind.Embark)
        {
            // Kabul edilmiş kaynak, gelecekteki plan sahibi olmadan da somut bir hazırlık isteğidir.
            CreateAcceptedEmbark(context, order);
        }
        foreach (var plan in context.Memory.ReadPlans()) if (Open(plan) && plan.escort != null)
        {
            if (plan.escort.escortId != null) pass.used.Add(plan.escort.escortId);
            Continue(pass, plan);
        }
    }
    void CreateAcceptedEmbark(BotCountryTurnContext context, WorldPendingMovement order)
    {
        var cargo = Own(context, order.FromProvinceId, false, false);
        if (!cargo.HasValue || cargo.Value.Amount != order.Amount) return; // Bölünmenin soy kimliği belirsizdir.
        foreach (var plan in context.Memory.ReadPlans()) if (plan.escort?.forceId == order.FromProvinceId
            && (Open(plan) || context.Turn - plan.updatedTurn < BotNavalPolicy.Cooldown)) return;
        int open = 0, missions = 0; foreach (var plan in context.Memory.ReadPlans()) if (Open(plan)) { open++; if (plan.escort != null) missions++; }
        if (missions >= BotTransportPolicy.Missions || open >= BotMemoryLimits.OpenPlans - 4) return;
        long id = context.Memory.CreatePlan(BotTransportPolicy.Category, new[] {
            new BotPlanReference { kind = BotReferenceKind.Province, entityId = order.FromProvinceId, intentCode = "escort_force_location" },
            new BotPlanReference { kind = BotReferenceKind.Province, entityId = order.NextProvinceId, intentCode = "escort_supported_sea" } });
        var data = new BotEscortMission { forceId = order.FromProvinceId, seaId = order.NextProvinceId, nextForceId = order.NextProvinceId,
            forceOrderId = order.OrderId, forceAmount = order.Amount, forceTier = cargo.Value.Tier, forceExperience = cargo.Value.ExperienceTier,
            createdTurn = context.Turn, lastProgressTurn = context.Turn, phase = BotEscortPhase.Requested, reasonCode = "escort_requested", routeUnknown = false };
        if (context.Memory.UpdateEscort(id, data)) Record(context, id, data);
        else context.Memory.SetPlanStatus(id, BotPlanStatus.Invalidated, "escort_closed");
    }

    void Continue(Pass pass, BotPlanMemory plan)
    {
        var context = pass.context; var data = plan.escort.Copy(); string oldReason = data.reasonCode;
        double oldRequired = data.required; int oldCargo = data.forceAmount;
        Release(context, plan.id, data);
        if (data.originPlanId > 0 && Find(context.Memory.ReadPlans(), data.originPlanId)?.status != BotPlanStatus.Active)
        { Close(context, plan.id, data, "escort_closed"); return; }
        var cargo = Own(context, data.forceId, data.forceAtSea, true, data.forceTier, data.forceExperience);
        if (!cargo.HasValue || cargo.Value.Tier != data.forceTier || cargo.Value.ExperienceTier != data.forceExperience
            || data.forceAtSea && cargo.Value.Amount > data.forceAmount)
        { Close(context, plan.id, data, "escort_identity_changed"); return; }
        if (cargo.Value.Amount < data.forceAmount)
        {
            data.observedCargoReduction = (int)Math.Min(int.MaxValue, (long)data.observedCargoReduction + data.forceAmount - cargo.Value.Amount);
            data.forceAmount = cargo.Value.Amount; data.lastProgressTurn = context.Turn;
        }
        if (pass.pending.TryGetValue(data.forceId, out var order))
        {
            if ((!order.IsRoute && !order.Kind.HasValue) || order.Amount != data.forceAmount)
            { Close(context, plan.id, data, "escort_identity_changed"); return; }
            data.forceOrderId = order.OrderId; data.nextForceId = order.NextProvinceId; data.routeUnknown = false;
            data.forceOrderIsRoute = order.IsRoute;
            if (context.World.TryGetProvince(order.NextProvinceId, out var next) && next.IsSea) data.seaId = order.NextProvinceId;
        }
        else { data.forceOrderId = 0; data.nextForceId = null; data.forceOrderIsRoute = false; data.routeUnknown = data.originPlanId == 0; }
        // Yalnız gerçek Stage 13 order sonucu ile eskort konumu ilerler.
        if (data.navalPlanId > 0)
        {
            var child = Find(context.Memory.ReadPlans(), data.navalPlanId);
            if (child?.naval?.orderId > 0)
            {
                data.phase = BotEscortPhase.Following; data.reasonCode = "escort_pending";
                Assess(pass, cargo.Value, data); data.assigned = child.naval.quantity * (double)MilitaryTierRules.Strength(child.naval.tier, true)
                    * ArmyExperienceRules.CombatMultiplier(child.naval.experienceTier);
                data.effective = 0; data.deficit = data.required;
                Save(context, plan.id, data, oldReason != data.reasonCode || oldRequired != data.required); return;
            }
            if (child?.naval != null && child.naval.result == BotResolutionState.Applied)
            { data.escortId = child.naval.currentId; data.escortAmount = child.naval.quantity;
                data.escortTier = child.naval.tier; data.escortExperience = child.naval.experienceTier; data.lastProgressTurn = context.Turn; }
            else { Close(context, plan.id, data, "escort_closed"); return; }
            if (child != null && Open(child)) context.Memory.SetPlanStatus(child.id, BotPlanStatus.Completed, "naval_resolved");
            data.navalPlanId = 0;
        }
        var threats = Assess(pass, cargo.Value, data);
        var fleet = data.required > 0 ? SelectFleet(pass, plan.id, data, threats) : null;
        if (context.Turn - data.createdTurn >= BotTransportPolicy.MaximumTurns
            || (data.required > 0 && !fleet.HasValue && context.Turn - data.lastProgressTurn >= BotTransportPolicy.StalledTurns
                && !HasFleetReinforcement(context, plan.id)))
        { Close(context, plan.id, data, "escort_closed"); return; }
        if (data.required == 0)
        {
            ClearEscort(data); data.phase = data.routeUnknown ? BotEscortPhase.Waiting : BotEscortPhase.Ready;
            data.reasonCode = data.threatUnknown ? "escort_unknown" : "escort_released";
            data.holdRecommended = data.routeUnknown;
            Save(context, plan.id, data, oldReason != data.reasonCode || oldCargo != data.forceAmount); return;
        }
        data.phase = BotEscortPhase.Waiting; data.reasonCode = data.threatUnknown ? "escort_unknown" : "escort_insufficient";
        if (fleet.HasValue)
        {
            var unit = fleet.Value; data.escortId = unit.ProvinceId; data.escortAmount = unit.Amount;
            data.escortTier = unit.Tier; data.escortExperience = unit.ExperienceTier;
            data.assigned = Power(unit, unit.Amount); pass.used.Add(unit.ProvinceId);
            // Etkili koruma yalnız çözülmüş tehdit giderme olabilir; pending saldırı veya varış sayılmaz.
            data.effective = 0; data.deficit = data.required; data.holdRecommended = true;
            Save(context, plan.id, data, false);
            if (pass.actions < BotTransportPolicy.Actions && data.lastAttemptTurn != context.Turn)
            {
                // Tek gözlenen hedefe saldırı; kalan/eksik görülen tehditlerin yok olduğu varsayılmaz.
                WorldUnitRead? attack = threats.Count > 0 ? threats[0] : (WorldUnitRead?)null;
                if (attack.HasValue && owner.armyManager.ReadNavalOrderPrecedes(context.CountryTag, attack.Value.OwnerTag, context.Turn))
                {
                    var request = new ArmyActionRequest(context.CountryTag, unit.ProvinceId, attack.Value.ProvinceId, unit.Amount, unit.Tier, ArmyActionKind.NavalAttack, unit.ExperienceTier, unit.IsTransport);
                    if (context.Evaluate(request).Legal)
                        Submit(pass, plan.id, data, unit, request, new List<string> { unit.ProvinceId }, unit.ProvinceId, attack);
                }
                if (data.navalPlanId == 0 && data.lastAttemptTurn != context.Turn) Rendezvous(pass, plan.id, data, unit, threats);
            }
            if (data.navalPlanId == 0) Hold(context, plan.id, data, unit);
        }
        else ClearEscort(data);
        Save(context, plan.id, data, oldReason != data.reasonCode || oldRequired != data.required || oldCargo != data.forceAmount);
    }

    List<WorldUnitRead> Assess(Pass pass, WorldUnitRead cargo, BotEscortMission data)
    {
        var context = pass.context; var world = context.World;
        var result = new List<WorldUnitRead>(); var seenThreats = new HashSet<(string, string)>();
        data.required = data.assigned = data.effective = data.deficit = 0; data.threatUnknown = false;
        data.immediateThreats = data.nextThreats = data.expectedCargoLoss = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal); var queue = new Queue<(string id, int depth)>();
        if (cargo.IsAtSea) { seen.Add(cargo.ProvinceId); queue.Enqueue((cargo.ProvinceId, 0)); }
        if (seen.Add(data.seaId)) queue.Enqueue((data.seaId, 0));
        while (queue.Count > 0)
        {
            var location = queue.Dequeue(); var observation = world.GetUnitsAt(location.id); data.threatUnknown |= !observation.IsComplete;
            foreach (var threat in observation.KnownUnits)
            {
                if (!threat.IsAtSea || threat.IsTransport || !world.GetRelationship(threat.OwnerTag).AtWar
                    || !seenThreats.Add((threat.ProvinceId, threat.OwnerTag))) continue;
                bool? current = cargo.IsAtSea ? world.CanApproach(threat, cargo.ProvinceId) : false;
                bool? next = world.CanApproach(threat, data.seaId);
                data.threatUnknown |= !current.HasValue || !next.HasValue;
                if (current != true && next != true) continue;
                if (result.Count >= BotTransportPolicy.Threats) { data.threatUnknown = true; continue; }
                var strike = owner.armyManager.ReadTransportVulnerability(threat, cargo);
                if (strike.defenderLosses <= 0) continue;
                result.Add(threat); if (current == true) data.immediateThreats++; if (next == true) data.nextThreats++;
                data.expectedCargoLoss = (int)Math.Min(data.forceAmount, (long)data.expectedCargoLoss + strike.defenderLosses);
                data.required += Power(threat, threat.Amount) * BotNavalPolicy.ThreatMargin;
            }
            if (location.depth >= MilitaryTierRules.ShipRange(3)) continue;
            var topology = world.GetTopology(location.id); if (topology == null) { data.threatUnknown = true; continue; }
            foreach (string id in topology.SeaNeighbors) if (!seen.Contains(id))
            {
                if (seen.Count >= BotTransportPolicy.Locations) { data.threatUnknown = true; break; }
                seen.Add(id); queue.Enqueue((id, location.depth + 1));
            }
        }
        result.Sort((a, b) => { int power = Power(b, b.Amount).CompareTo(Power(a, a.Amount));
            int location = string.CompareOrdinal(a.ProvinceId, b.ProvinceId); return power != 0 ? power : location != 0 ? location : string.CompareOrdinal(a.OwnerTag, b.OwnerTag); });
        data.deficit = data.required; data.exposed = result.Count > 0 || data.threatUnknown;
        data.holdRecommended = result.Count > 0 || data.routeUnknown; return result;
    }

    WorldUnitRead? SelectFleet(Pass pass, long mission, BotEscortMission data, List<WorldUnitRead> threats)
    {
        var context = pass.context; var choices = new List<WorldUnitRead>();
        // Konum indeksi: yalnız ilgili tehdit/korunan kesimin üç deniz halkası. Dünya filosu taranmaz.
        var seen = new HashSet<string>(StringComparer.Ordinal) { data.seaId }; var queue = new Queue<(string id, int depth)>(); queue.Enqueue((data.seaId, 0));
        while (queue.Count > 0 && seen.Count <= BotTransportPolicy.Locations && choices.Count < BotTransportPolicy.FleetCandidates)
        {
            var position = queue.Dequeue();
            foreach (var unit in context.World.GetUnitsAt(position.id).KnownUnits)
                if (unit.OwnerTag == context.CountryTag && unit.IsAtSea && !unit.IsTransport && !pass.busy.Contains(unit.ProvinceId)
                    && (!pass.used.Contains(unit.ProvinceId) || unit.ProvinceId == data.escortId)) choices.Add(unit);
            if (position.depth >= MilitaryTierRules.ShipRange(3)) continue;
            var topology = context.World.GetTopology(position.id); if (topology == null) continue;
            foreach (string id in topology.SeaNeighbors) if (seen.Count < BotTransportPolicy.Locations && seen.Add(id)) queue.Enqueue((id, position.depth + 1));
        }
        choices.Sort((a, b) => { int retained = (b.ProvinceId == data.escortId).CompareTo(a.ProvinceId == data.escortId);
            return retained != 0 ? retained : string.CompareOrdinal(a.ProvinceId, b.ProvinceId); });
        foreach (var unit in choices)
        {
            bool claimed = false;
            foreach (var plan in context.Memory.ReadPlans()) if (Open(plan) && (plan.escort != null && plan.id != mission && plan.escort.escortId == unit.ProvinceId
                || plan.naval != null && plan.naval.escortMissionId != mission && plan.naval.currentId == unit.ProvinceId)) { claimed = true; break; }
            if (claimed || !context.Commitments.InspectForce(Scope(unit, 1), out int free).Success || free < unit.Amount) continue;
            // Gerçek profil korunur; kaynak kıyı görevinden alınmaz, başka niyet preempt edilmez.
            if (Power(unit, unit.Amount) < data.required) continue;
            if (threats.Count == 1 && pass.previews < BotTransportPolicy.Previews)
            {
                var reach = new Dictionary<string, int>();
                if (owner.armyManager.ReadObservedNavalReach(context.CountryTag, unit.ProvinceId, unit.Tier, reach,
                    id => context.World.GetUnitsAt(id).IsComplete) && reach.TryGetValue(threats[0].ProvinceId, out int distance))
                {
                    pass.previews++;
                    if (!owner.armyManager.ReadNavalProjection(context.CountryTag, unit.ProvinceId, unit.ProvinceId, threats[0].ProvinceId,
                        unit.Amount, distance, threats[0], out var preview, unit) || !preview.attackerWon || preview.attackerSurvivors < 1
                        || preview.attackerLosses / (double)unit.Amount > BotNavalPolicy.MaximumLossFraction) continue;
                }
            }
            return unit;
        }
        return null;
    }

    void Rendezvous(Pass pass, long mission, BotEscortMission data, WorldUnitRead fleet, List<WorldUnitRead> threats)
    {
        var context = pass.context;
        bool Safe(string id)
        {
            if (pass.busy.Contains(id) || pass.destinations.Contains(id) || id == data.forceId || id == data.seaId) return false;
            var observation = context.World.GetUnitsAt(id); if (!observation.IsComplete) return false;
            foreach (var unit in observation.KnownUnits) if (unit.IsTransport || context.World.GetRelationship(unit.OwnerTag).AtWar) return false;
            return true;
        }
        var current = new Dictionary<string, int>();
        if (!owner.armyManager.ReadObservedNavalReach(context.CountryTag, fleet.ProvinceId, fleet.Tier, current, id => context.World.GetUnitsAt(id).IsComplete)) return;
        bool alreadyNear = false; var currentTopology = context.World.GetTopology(fleet.ProvinceId);
        if (currentTopology != null) foreach (string id in currentTopology.SeaNeighbors) alreadyNear |= id == data.seaId;
        if (alreadyNear) foreach (var threat in threats) if (current.ContainsKey(threat.ProvinceId)) return;
        var paths = owner.armyManager.ReadNavalPositions(context.CountryTag, fleet.ProvinceId, Safe, out bool limited, fleet);
        if (limited) data.threatUnknown = true;
        foreach (var path in paths)
        {
            string station = path[path.Count - 1]; if (station == fleet.ProvinceId) continue;
            var topology = context.World.GetTopology(station); bool near = false;
            if (topology != null) foreach (string id in topology.SeaNeighbors) near |= id == data.seaId;
            if (!near) continue;
            var reach = new Dictionary<string, int>();
            if (!owner.armyManager.ReadObservedNavalReach(context.CountryTag, station, fleet.Tier, reach, id => context.World.GetUnitsAt(id).IsComplete)) continue;
            bool useful = false; foreach (var threat in threats) useful |= reach.ContainsKey(threat.ProvinceId);
            if (!useful) continue;
            string next = null; for (int i = 1; i < path.Count; i++) { if (!current.ContainsKey(path[i])) break; next = path[i]; }
            if (next == null) continue;
            var request = new ArmyActionRequest(context.CountryTag, fleet.ProvinceId, next, fleet.Amount, fleet.Tier, ArmyActionKind.SeaMovement, fleet.ExperienceTier, fleet.IsTransport);
            if (!context.Evaluate(request).Legal) continue;
            Submit(pass, mission, data, fleet, request, path, station, null); return;
        }
    }
    void Submit(Pass pass, long mission, BotEscortMission data, WorldUnitRead unit, ArmyActionRequest request,
        List<string> path, string station, WorldUnitRead? threat)
    {
        pass.actions++; data.lastAttemptTurn = pass.context.Turn; Save(pass.context, mission, data, false);
        long child = pass.context.NavalOperations.SubmitProtection(pass.context, mission, unit, request, path, station, data.seaId, threat);
        if (child <= 0) return;
        data.navalPlanId = child; data.phase = request.Kind == ArmyActionKind.SeaMovement ? BotEscortPhase.Rendezvous : BotEscortPhase.Following;
        data.reasonCode = request.Kind == ArmyActionKind.SeaMovement ? "escort_rendezvous" : "escort_threat_removal";
        pass.busy.Add(unit.ProvinceId); pass.destinations.Add(request.TargetId);
    }
    static void Release(BotCountryTurnContext context, long mission, BotEscortMission data)
    {
        if (data.assignmentId > 0)
        {
            var key = new BotCommitmentKey(context.Memory.SessionId, data.assignmentId);
            var found = context.Commitments.Inspect(key).Entry;
            if (found?.request != null && found.request.planId == mission && found.request.kind == BotCommitmentKind.Protection
                && found.request.purposeCode == BotTransportPolicy.Category) context.Commitments.Release(key);
        }
        data.assignmentId = 0;
    }
    static void Hold(BotCountryTurnContext context, long mission, BotEscortMission data, WorldUnitRead unit)
    {
        var key = context.Commitments.CreateIdentity();
        var held = context.Commitments.Acquire(key, new BotCommitmentRequest { planId = mission,
            kind = BotCommitmentKind.Protection, lifetime = BotCommitmentLifetime.Persistent, priority = BotCommitmentPriority.Emergency,
            purposeCode = BotTransportPolicy.Category, reasonCode = "escort_assigned", forces = new List<BotForceRequirement> { Scope(unit, unit.Amount) } });
        if (held.Success) { data.assignmentId = key.Id; if (data.reasonCode == "escort_insufficient") data.reasonCode = "escort_assigned"; }
        else { ClearEscort(data); data.reasonCode = "escort_insufficient"; }
    }
    static void ClearEscort(BotEscortMission data)
    { data.escortId = null; data.escortAmount = data.escortTier = data.escortExperience = 0; data.assigned = data.effective = 0; data.deficit = data.required; }
    static void Save(BotCountryTurnContext context, long id, BotEscortMission data, bool record)
    {
        if (!context.Memory.UpdateEscort(id, data)) { context.Memory.SetPlanStatus(id, BotPlanStatus.Invalidated, "escort_closed"); return; }
        if (record) Record(context, id, data);
    }
    static void Record(BotCountryTurnContext context, long id, BotEscortMission data)
        => context.Memory.RecordWait(new BotDecisionInput { CategoryCode = BotTransportPolicy.Category, ActionCode = "escort_mission",
            ReasonCode = data.reasonCode, PlanId = id, SourceId = data.forceId, TargetId = data.seaId, Escort = data }, true);
    static void Close(BotCountryTurnContext context, long id, BotEscortMission data, string reason)
    {
        Release(context, id, data); ClearEscort(data); data.phase = BotEscortPhase.Invalidated; data.reasonCode = reason;
        Save(context, id, data, true); context.Memory.SetPlanStatus(id, BotPlanStatus.Invalidated, reason);
    }
    internal bool HasFleetReinforcement(BotCountryTurnContext context, long mission)
    {
        var plan = Find(context.Memory.ReadPlans(), mission);
        if (plan?.escort == null || !Open(plan) || plan.escort.required <= 0) return false;
        var movement = Find(context.Memory.ReadPlans(), plan.escort.navalPlanId);
        if (movement?.naval != null && Open(movement)
            && (movement.naval.orderId > 0 || movement.naval.result == BotResolutionState.Applied)) return true;
        foreach (var unit in context.World.OwnUnits)
            if (unit.IsAtSea && !unit.IsTransport && BotNavalOperations.CompatibleArea(context.World, unit.ProvinceId, plan.escort.seaId)
                && context.Commitments.InspectNavalForce(Scope(unit, 1), out int free).Success
                && Power(unit, free) >= plan.escort.required) return true;
        var pending = new List<WorldPendingProduction>();
        foreach (string port in context.World.GetFacilityProvinceIds(BuildingKind.Port))
        {
            context.World.CopyPendingProduction(port, pending);
            foreach (var item in pending) if (item.IsShip && item.CurrentlyCompatible && item.Amount > 0
                && !string.IsNullOrEmpty(item.LaunchSeaId)
                && BotNavalOperations.CompatibleArea(context.World, item.LaunchSeaId, plan.escort.seaId)) return true;
        }
        return false; // Bekleme kanıtıdır; koruma/varış veya göreve atanmış hazır filo değildir.
    }

    internal List<BotNavalDemand> ProductionDemands(BotCountryTurnContext context)
    {
        var result = new List<BotNavalDemand>(); double budget = BotTransportPolicy.MaximumDemand;
        foreach (var plan in context.Memory.ReadPlans()) if (Open(plan) && plan.escort != null && plan.updatedTurn == context.Turn)
        {
            var data = plan.escort; if (data.required <= 0 || budget <= 0) continue;
            var same = result.Find(item => item.SeaId == data.seaId);
            if (same != null)
            {
                double extra = Math.Min(budget, Math.Max(0, data.required - same.Required)); same.Required += extra; budget -= extra;
                if (data.assigned > (Find(context.Memory.ReadPlans(), same.MissionId)?.escort?.assigned ?? 0)) same.MissionId = plan.id;
                continue;
            }
            double required = Math.Min(budget, data.required); budget -= required;
            result.Add(new BotNavalDemand { CountryTag = context.CountryTag, SeaId = data.seaId, MissionId = plan.id,
                Turn = context.Turn, ExpiresAfterTurn = context.Turn, NeededByTurn = context.Turn,
                Required = required, Priority = BotCommitmentPriority.Emergency, EvidenceCode = "escort_threat_removal_deficit" });
        }
        // Stage 9'un gerçekten yaklaşabilen görünen çıkarma tehdidi; uzak limandan sefer türetilmez.
        var transports = new HashSet<(string, string)>();
        if (context.Defense != null) foreach (var province in context.Defense.Provinces)
        {
            if (result.Count >= BotNavalPolicy.Demands || budget <= 0) break;
            foreach (var threat in province.Threats)
            {
                var unit = threat.Unit;
                if (!unit.IsAtSea || !unit.IsTransport || !threat.ApproachVerified || threat.MinimumApproachPasses > 1
                    || !context.World.GetRelationship(unit.OwnerTag).AtWar || !context.World.GetUnitsAt(unit.ProvinceId).IsComplete
                    || !transports.Add((unit.ProvinceId, unit.OwnerTag)) || result.Exists(item => item.SeaId == unit.ProvinceId)) continue;
                double required = Math.Min(budget, owner.armyManager.ReadTransportInterceptionRequirement(unit, (int)BotTransportPolicy.MaximumDemand)
                    * (double)MilitaryTierRules.Strength(1, true));
                result.Add(new BotNavalDemand { CountryTag = context.CountryTag, SeaId = unit.ProvinceId,
                    Turn = context.Turn, ExpiresAfterTurn = context.Turn, NeededByTurn = context.Turn,
                    Required = required, Priority = BotCommitmentPriority.Emergency, EvidenceCode = "naval_visible_transport_landing_threat" });
                budget -= required; if (result.Count >= BotNavalPolicy.Demands || budget <= 0) break;
            }
        }
        return result;
    }
    internal bool CanContribute(BotCountryTurnContext context, WorldUnitRead fleet, string sea)
    {
        var reach = new Dictionary<string, int>();
        if (!owner.armyManager.ReadObservedNavalReach(context.CountryTag, fleet.ProvinceId, fleet.Tier, reach,
            id => context.World.GetUnitsAt(id).IsComplete)) return false;
        int count = 0;
        var ids = new List<string>(reach.Keys); ids.Sort(StringComparer.Ordinal);
        foreach (string id in ids)
        {
            if (count++ >= BotNavalPolicy.TargetsPerReach) break;
            foreach (var threat in context.World.GetUnitsAt(id).KnownUnits)
                if (threat.IsAtSea && !threat.IsTransport && context.World.GetRelationship(threat.OwnerTag).AtWar
                    && context.World.CanApproach(threat, sea) == true) return true;
        }
        return false;
    }
}
