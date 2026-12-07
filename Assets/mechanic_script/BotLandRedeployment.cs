using System;
using System.Collections.Generic;

// Tek çağıran mevcut Stage 3 fazı. Oyun konumu, puan bankası veya emir kuyruğu sahibi değildir.
internal sealed class BotLandRedeployment
{
    readonly TurnManager owner;
    internal BotLandRedeployment(TurnManager owner) { this.owner = owner; }

    sealed class Pass
    {
        internal BotCountryTurnContext context;
        internal IWorldReadView world;
        internal BotCountryDefenseAssessment defense;
        internal readonly Dictionary<string, BotProvinceDefenseAssessment> provinces = new Dictionary<string, BotProvinceDefenseAssessment>(StringComparer.Ordinal);
        internal readonly List<WorldUnitRead> profiles = new List<WorldUnitRead>();
        internal readonly Dictionary<string, WorldUnitRead> units = new Dictionary<string, WorldUnitRead>(StringComparer.Ordinal);
        internal readonly Dictionary<string, WorldUnitObservation> observations = new Dictionary<string, WorldUnitObservation>(StringComparer.Ordinal);
        internal readonly HashSet<string> used = new HashSet<string>(StringComparer.Ordinal);
        internal readonly HashSet<string> claimed = new HashSet<string>(StringComparer.Ordinal);
        internal readonly HashSet<string> navalFronts = new HashSet<string>(StringComparer.Ordinal);
        internal bool navalFrontsRead;
        internal bool atWar;
        internal readonly List<WorldStrategicWarRead> wars = new List<WorldStrategicWarRead>();
        internal readonly Dictionary<string, double> intended = new Dictionary<string, double>(StringComparer.Ordinal);
        internal readonly List<WorldPendingMovement> pending = new List<WorldPendingMovement>();
        internal readonly List<WorldPendingProduction> production = new List<WorldPendingProduction>();
        internal readonly Dictionary<string, List<WorldPendingMovement>> incoming = new Dictionary<string, List<WorldPendingMovement>>(StringComparer.Ordinal);
        internal IReadOnlyList<BotPlanMemory> history;
        internal int searches, accepted, destinationAssigned;
        internal string failure = "land_no_releasable_force";
        internal bool limited, operationMovement, productionProfile;
    }
    sealed class Candidate
    {
        internal string source;
        internal int quantity;
        internal WorldUnitRead unit;
        internal List<string> path;
        internal double coverage;
    }

    void Refresh(Pass pass)
    {
        pass.defense = pass.context.Defense; pass.provinces.Clear(); pass.units.Clear(); pass.profiles.Clear(); pass.observations.Clear();
        if (pass.defense != null) foreach (var province in pass.defense.Provinces) pass.provinces[province.ProvinceId] = province;
        pass.world.CopyActiveWars(pass.wars);
        pass.atWar = pass.wars.Count > 0;
        foreach (var province in pass.provinces.Values)
            if ((province.Roles & BotProvinceRole.ActiveWarContact) != 0) { pass.atWar = true; break; }
        if (!pass.operationMovement && !pass.navalFrontsRead)
        {
            pass.navalFrontsRead = true;
            foreach (var coast in pass.context.JointOperations.ReadStagingCoasts(pass.context)) pass.navalFronts.Add(coast.Key);
        }
        foreach (var unit in pass.world.OwnUnits)
            if (!unit.IsAtSea && unit.Amount > 0)
            { pass.profiles.Add(unit); if (!pass.units.ContainsKey(unit.ProvinceId)) pass.units[unit.ProvinceId] = unit; }
        pass.incoming.Clear(); pass.world.CopyPendingMovement(pass.pending);
        foreach (var order in pass.pending)
        {
            if (!pass.incoming.TryGetValue(order.NextProvinceId, out var incoming))
                pass.incoming.Add(order.NextProvinceId, incoming = new List<WorldPendingMovement>());
            incoming.Add(order);
        }
    }

    internal void Process(BotCountryTurnContext context)
        => Process(context, false);

    internal void ProcessEmergencyDefense(BotCountryTurnContext context)
        => Process(context, true);

    void Process(BotCountryTurnContext context, bool emergencyOnly)
    {
        if (owner == null || owner.armyManager == null) return;
        routeCache.Clear();
        var pass = new Pass { context = context, world = context.World };
        if (emergencyOnly)
        {
            Refresh(pass);
            bool urgent = false;
            if (pass.defense != null) foreach (var target in pass.defense.Provinces) urgent |= EmergencyHomeland(pass, target);
            if (!urgent) return;
        }
        var plans = context.Memory.ReadPlans();
        pass.history = plans;
        int allOpen = 0;
        // Bekleyen planın salt kuvvet tahsisini, güncel savunma kurulmadan önce bırak.
        // Accepted emir iç tahsis değildir; ortak busy kuralı korunur.
        foreach (var plan in plans)
        {
            if (!BotMemoryStore.Terminal(plan.status)) allOpen++;
            if (plan.landMovement == null || BotMemoryStore.Terminal(plan.status)
                || !Standalone(plan.landMovement)) continue;
            if (plan.status != BotPlanStatus.Active) continue;
            var data = plan.landMovement;
            if (data.commitmentId > 0)
            {
                var key = new BotCommitmentKey(context.Memory.SessionId, data.commitmentId);
                var held = context.Commitments.Inspect(key);
                if (held.Success && held.Entry.request.planId == plan.id && held.Entry.status == BotCommitmentStatus.Held)
                    context.Commitments.Release(key);
                data.commitmentId = 0; context.Memory.UpdateLandMovement(plan.id, data);
            }
        }
        Refresh(pass);
        if (pass.defense == null) { Record(pass, null, null, "land_inputs_unavailable"); return; }
        // Var olan hedef korunur; eşdeğer yeni hedef için yön değiştirilmez.
        var continuing = new List<BotPlanMemory>(plans);
        continuing.Sort((a, b) => {
            var aPriority = a.landMovement != null && pass.provinces.TryGetValue(a.landMovement.destinationId, out var aTarget) ? Priority(aTarget) : BotCommitmentPriority.Discretionary;
            var bPriority = b.landMovement != null && pass.provinces.TryGetValue(b.landMovement.destinationId, out var bTarget) ? Priority(bTarget) : BotCommitmentPriority.Discretionary;
            int order = bPriority.CompareTo(aPriority); return order != 0 ? order : a.id.CompareTo(b.id);
        });
        foreach (var plan in continuing)
        {
            var data = plan.landMovement;
            if (data == null || plan.status != BotPlanStatus.Active || !Standalone(data)) continue;
            if (emergencyOnly && (!pass.provinces.TryGetValue(data.destinationId, out var urgentTarget)
                || !EmergencyHomeland(pass, urgentTarget))) continue;
            if (data.purposeCode == BotLandMovementPolicy.Front && data.stepStatus != BotLandStepStatus.Pending
                && (!pass.provinces.TryGetValue(data.destinationId, out var frontTarget) || !FrontDestination(pass, frontTarget)))
            { Close(pass, plan, "land_need_closed", BotPlanStatus.Completed); allOpen--; continue; }
            pass.operationMovement = data.purposeCode == BotLandMovementPolicy.Front;
            bool active = Continue(pass, plan);
            pass.operationMovement = false;
            if (!active) { allOpen--; continue; }
            // Pending/held orders reserve their quantity in the shared ledger, not the whole province.
            if (!(data.stepStatus == BotLandStepStatus.Pending && data.nextId == data.destinationId)
                && pass.provinces.TryGetValue(data.destinationId, out var target) && TryReadProfile(pass, data.currentId, data.tier, data.experienceTier, out var unit))
            {
                pass.intended.TryGetValue(data.destinationId, out double intended);
                pass.intended[data.destinationId] = intended + data.quantity * Strength(pass, unit, target);
            }
        }
        // Closed peacetime plans must release their cached source claims in this same pass.
        context.FrontOperations.RefreshClaims(context);
        var demands = new List<BotDefenseProductionDemand>(pass.defense.Demands);
        demands.Sort((a, b) => { int order = b.Priority.CompareTo(a.Priority);
            if (order == 0) order = b.TimedReinforcementNeed.CompareTo(a.TimedReinforcementNeed);
            return order != 0 ? order : string.CompareOrdinal(a.ProvinceId, b.ProvinceId); });
        bool supportedNeed = false;
        foreach (var demand in demands)
        {
            if (demand.TimedReinforcementNeed <= 0) continue;
            if (!pass.provinces.TryGetValue(demand.ProvinceId, out var target)) continue;
            if (emergencyOnly && !EmergencyHomeland(pass, target)) continue;
            supportedNeed = true;
            if (allOpen >= BotMemoryLimits.OpenPlans) { pass.limited = true; break; }
            double need = Need(pass, target, true);
            if (need <= 0) continue;
            var chosen = Select(pass, target, need);
            if (chosen == null) continue;
            long planId = context.Memory.CreatePlan(BotLandMovementPolicy.Category, new[] { new BotPlanReference {
                kind = BotReferenceKind.Province, entityId = target.ProvinceId, intentCode = BotLandMovementPolicy.Demand } });
            var data = new BotLandMovementMemory { sourceId = chosen.source, currentId = chosen.source,
                destinationId = target.ProvinceId, quantity = chosen.quantity, tier = chosen.unit.Tier,
                experienceTier = chosen.unit.ExperienceTier, lastProgressTurn = context.Turn,
                reasonCode = "land_selected", remainingPath = chosen.path };
            context.Memory.UpdateLandMovement(planId, data); allOpen++;
            Record(pass, planId, data, "land_selected", target);
            var plan = new BotPlanMemory { id = planId, landMovement = data, status = BotPlanStatus.Active };
            if (Submit(pass, plan))
            {
                // Niyet eşleştirme kotasıdır; kabul edilmemiş katkı productionNeed'den düşülmez.
                pass.intended.TryGetValue(target.ProvinceId, out double intended);
                pass.intended[target.ProvinceId] = intended + (data.stepStatus == BotLandStepStatus.Pending
                    && data.nextId == target.ProvinceId ? 0 : chosen.coverage);
            }
        }
        if (!emergencyOnly) FeedFronts(pass);
        routeCache.Clear();
        if (pass.limited) Record(pass, null, null, "land_limit");
        else if (pass.accepted == 0 && supportedNeed) Record(pass, null, null, pass.failure);
    }

    static bool Standalone(BotLandMovementMemory data) => data.purposeCode == BotLandMovementPolicy.Demand
        || data.purposeCode == BotLandMovementPolicy.Front;

    static bool EmergencyHomeland(Pass pass, BotProvinceDefenseAssessment target)
        => target.TimedReinforcementNeed > 0 && target.Threats.Count > 0
            && Priority(target) == BotCommitmentPriority.Emergency
            && pass.world.TryGetProvince(target.ProvinceId, out var location)
            && location.OwnerTag == pass.context.CountryTag && location.ControllerTag == pass.context.CountryTag;

    static bool FrontDestination(Pass pass, BotProvinceDefenseAssessment province)
    {
        if ((province.Roles & BotProvinceRole.ActiveRebellion) != 0) return false;
        return pass.atWar ? (province.Roles & BotProvinceRole.ActiveWarContact) != 0 || pass.navalFronts.Contains(province.ProvinceId)
            : (province.Roles & BotProvinceRole.PotentialHostileBoundary) != 0;
    }

    static bool EmptyRecaptureFront(Pass pass, BotProvinceDefenseAssessment province)
    {
        foreach (var boundary in province.Boundaries)
        {
            var neighbor = boundary.Territory;
            if (neighbor.NeighborOwnerTag != pass.context.CountryTag || !boundary.ControllerRelationship.AtWar
                || !pass.world.TryGetProvince(neighbor.NeighborProvinceId, out var target) || !target.IsLand
                || !pass.world.TryGetLocalDefense(target.Id, out var local) || local.Rebellion == RebellionState.Active) continue;
            var observation = pass.world.GetUnitsAt(target.Id);
            if (!observation.IsComplete) continue;
            bool occupied = false;
            foreach (var resident in observation.KnownUnits) if (resident.Amount > 0) { occupied = true; break; }
            if (!occupied) return true;
        }
        return false;
    }

    void FeedFronts(Pass pass)
    {
        // AoH2 regroupArmy_AtWar_WithoutDanger / regroupArmy_AtPeace_WithoutDanger:
        // unused interior armies feed valued, under-covered borders even without a defense deficit.
        Refresh(pass);
        pass.operationMovement = true;
        var destinations = new List<BotProvinceDefenseAssessment>();
        foreach (var province in pass.defense.Provinces) if (FrontDestination(pass, province)) destinations.Add(province);
        if (destinations.Count == 0) return;
        var targetIds = new HashSet<string>(StringComparer.Ordinal);
        var recaptureIds = new List<string>();
        foreach (var destination in destinations)
        {
            targetIds.Add(destination.ProvinceId);
            if (pass.atWar && EmptyRecaptureFront(pass, destination)) recaptureIds.Add(destination.ProvinceId);
        }
        var units = new List<WorldUnitRead>(pass.profiles);
        var pathsBySource = new Dictionary<(string, int, int), Dictionary<string, List<string>>>();
        var distances = new Dictionary<(string, int, int), int>();
        foreach (var unit in units)
        {
            pass.units[unit.ProvinceId] = unit;
            if (pass.claimed.Contains(unit.ProvinceId) || pass.context.FrontOperations.OwnsSource(pass.context.CountryTag, unit.ProvinceId)
                || !pass.provinces.TryGetValue(unit.ProvinceId, out var source)
                || SourceAvailable(pass, unit) <= 0) continue;
            // A quiet recapture may use another front's surplus, retaining its full local protection.
            var eligibleTargets = FrontDestination(pass, source) ? recaptureIds : new List<string>(targetIds);
            if (eligibleTargets.Count == 0) continue;
            var paths = FindPaths(pass, unit.ProvinceId, eligibleTargets, null);
            int distance = int.MaxValue;
            foreach (var path in paths.Values) distance = Math.Min(distance, path.Count - 1);
            if (distance == int.MaxValue) continue;
            pathsBySource[(unit.ProvinceId, unit.Tier, unit.ExperienceTier)] = paths; distances[(unit.ProvinceId, unit.Tier, unit.ExperienceTier)] = distance;
        }
        units.RemoveAll(unit => !distances.ContainsKey((unit.ProvinceId, unit.Tier, unit.ExperienceTier)));
        units.Sort((a, b) => { int n = (distances[(a.ProvinceId, a.Tier, a.ExperienceTier)] / 4).CompareTo(distances[(b.ProvinceId, b.Tier, b.ExperienceTier)] / 4);
            if (n == 0) n = b.Amount.CompareTo(a.Amount);
            return n != 0 ? n : string.CompareOrdinal(a.ProvinceId, b.ProvinceId); });
        foreach (var unit in units)
        {
            pass.units[unit.ProvinceId] = unit;
            if (pass.context.Commitments.InspectAvailability().MovementPoints <= 0) break;
            if (pass.claimed.Contains(unit.ProvinceId) || pass.context.FrontOperations.OwnsSource(pass.context.CountryTag, unit.ProvinceId)
                || !pass.provinces.TryGetValue(unit.ProvinceId, out var source)) continue;
            int free = SourceAvailable(pass, unit);
            if (free <= 0) continue;
            var assigned = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var plan in pass.context.Memory.ReadPlans())
            {
                var moving = plan.landMovement;
                if (BotMemoryStore.Terminal(plan.status) || moving == null
                    || moving.stepStatus == BotLandStepStatus.Pending && moving.nextId == moving.destinationId) continue;
                assigned.TryGetValue(moving.destinationId, out double previous);
                assigned[moving.destinationId] = previous + moving.quantity * (double)MilitaryTierRules.Strength(moving.tier, false);
            }
            var sourcePaths = pathsBySource[(unit.ProvinceId, unit.Tier, unit.ExperienceTier)];
            destinations.Sort((a, b) => {
                int aDistance = sourcePaths.TryGetValue(a.ProvinceId, out var aPath) ? aPath.Count - 1 : int.MaxValue;
                int bDistance = sourcePaths.TryGetValue(b.ProvinceId, out var bPath) ? bPath.Count - 1 : int.MaxValue;
                int nearby = (aDistance / 4).CompareTo(bDistance / 4); if (nearby != 0) return nearby;
                assigned.TryGetValue(a.ProvinceId, out double aAssigned); assigned.TryGetValue(b.ProvinceId, out double bAssigned);
                int n = BotProvinceDefenseEvaluator.FrontPriority(pass.world, b, bAssigned)
                .CompareTo(BotProvinceDefenseEvaluator.FrontPriority(pass.world, a, aAssigned));
                return n != 0 ? n : string.CompareOrdinal(a.ProvinceId, b.ProvinceId); });
            bool submitted = false;
            foreach (var destination in destinations)
            {
                if (destination.ProvinceId == unit.ProvinceId) continue;
                if (!sourcePaths.ContainsKey(destination.ProvinceId)) continue;
                long id = ProcessOperationMovement(pass.context, 0, null, unit.ProvinceId, destination.ProvinceId, free,
                    BotLandMovementPolicy.Front, unit, sourcePaths[destination.ProvinceId]);
                if (id == 0) continue;
                Refresh(pass); submitted = true;
                break;
            }
            if (submitted)
            {
                destinations.Clear();
                foreach (var province in pass.defense.Provinces) if (FrontDestination(pass, province)) destinations.Add(province);
            }
        }
    }

    // Aşama 12 yalnız hedef/miktar niyetini verir. Rota, profil, kaynak koruması,
    // split/merge ve gerçek adım bu mevcut Aşama 10 sahibinde kalır.
    internal long ProcessOperationMovement(BotCountryTurnContext context, long parentId, BotPlanMemory existing,
        string source, string destination, int quantity, string purpose, WorldUnitRead? profile = null, List<string> plannedPath = null)
    {
        routeCache.Clear();
        var pass = new Pass { context = context, world = context.World, operationMovement = true,
            history = context.Memory.ReadPlans() };
        Refresh(pass);
        if (pass.defense == null) return 0;
        foreach (var other in pass.history) if (other.id != existing?.id && !BotMemoryStore.Terminal(other.status)
            && other.landMovement != null && !Standalone(other.landMovement)) pass.claimed.Add(other.landMovement.currentId);
        if (existing != null)
        {
            if (existing.landMovement == null || existing.parentId != parentId || existing.status != BotPlanStatus.Active) return 0;
            Continue(pass, existing); routeCache.Clear(); return existing.id;
        }
        if (profile.HasValue && profile.Value.ProvinceId == source
            && TryReadProfile(pass, source, profile.Value.Tier, profile.Value.ExperienceTier, out var selected)) pass.units[source] = selected;
        else if (profile.HasValue) return 0;
        if (quantity < 1 || !pass.units.TryGetValue(source, out var unit)
            || !pass.provinces.TryGetValue(destination, out var target) || !ValidTarget(pass, target)
            || SourceAvailable(pass, unit) < quantity || !ProfileFitsLocation(pass, unit, destination)
            || PreviouslyBlocked(pass, unit, target)) return 0;
        foreach (var other in pass.history)
            if (!BotMemoryStore.Terminal(other.status) && other.landMovement != null && !Standalone(other.landMovement))
                pass.claimed.Add(other.landMovement.currentId);
        if (pass.claimed.Contains(source)) return 0;
        var path = plannedPath;
        if (path == null || !ValidPath(pass, new BotLandMovementMemory { currentId = source, destinationId = destination,
            tier = unit.Tier, experienceTier = unit.ExperienceTier, remainingPath = path }))
        {
            var paths = FindPaths(pass, source, new[] { destination }, destination);
            if (!paths.TryGetValue(destination, out path)) return 0;
        }
        int open = 0; foreach (var plan in pass.history) if (!BotMemoryStore.Terminal(plan.status)) open++;
        if (open >= BotMemoryLimits.OpenPlans) return 0;
        long id = context.Memory.CreatePlan(BotLandMovementPolicy.Category, new[] { new BotPlanReference {
            kind = BotReferenceKind.Province, entityId = destination, intentCode = purpose } }, parentId);
        var data = new BotLandMovementMemory { purposeCode = purpose, sourceId = source, currentId = source,
            destinationId = destination, quantity = quantity, tier = unit.Tier, experienceTier = unit.ExperienceTier,
            lastProgressTurn = context.Turn, reasonCode = "land_selected", remainingPath = path };
        if (!context.Memory.UpdateLandMovement(id, data)) throw new InvalidOperationException("Cephe hareket niyeti kaydedilemedi.");
        Record(pass, id, data, "land_selected", target);
        Submit(pass, new BotPlanMemory { id = id, parentId = parentId, status = BotPlanStatus.Active, landMovement = data });
        routeCache.Clear(); return id;
    }

    internal bool ReadOperationPath(BotCountryTurnContext context, string source, string destination, int quantity, out int passes, WorldUnitRead? profile = null)
    {
        passes = 0; routeCache.Clear();
        var pass = new Pass { context = context, world = context.World, operationMovement = true, history = context.Memory.ReadPlans() };
        Refresh(pass);
        if (profile.HasValue && profile.Value.ProvinceId == source
            && TryReadProfile(pass, source, profile.Value.Tier, profile.Value.ExperienceTier, out var selected)) pass.units[source] = selected;
        else if (profile.HasValue) return false;
        if (!pass.units.TryGetValue(source, out var unit) || SourceAvailable(pass, unit) < quantity
            || !pass.provinces.TryGetValue(destination, out var target) || !ValidTarget(pass, target)
            || !ProfileFitsLocation(pass, unit, destination)) return false;
        foreach (var plan in pass.history) if (!BotMemoryStore.Terminal(plan.status) && plan.landMovement != null
            && !Standalone(plan.landMovement)) pass.claimed.Add(plan.landMovement.currentId);
        var paths = FindPaths(pass, source, new[] { destination }, destination);
        bool found = paths.TryGetValue(destination, out var path);
        if (found) passes = path.Count - 1;
        routeCache.Clear(); return found;
    }

    // Henüz fiziksel olmayan acemi kuvvet için yalnız rota niyeti; hareket/kuvvet tahsisi yapılmaz.
    internal Dictionary<string, List<string>> ReadRegionalProductionPaths(BotCountryTurnContext context,
        string source, IReadOnlyList<string> destinations, int tier)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var pass = new Pass { context = context, world = context.World, operationMovement = true,
            productionProfile = true, history = context.Memory.ReadPlans() };
        Refresh(pass);
        if (!pass.world.TryGetProvince(source, out var location) || location.OwnerTag != context.CountryTag
            || location.ControllerTag != context.CountryTag) return result;
        foreach (var plan in pass.history) if (!BotMemoryStore.Terminal(plan.status) && plan.landMovement != null)
            pass.claimed.Add(plan.landMovement.currentId);
        if (pass.claimed.Contains(source) || context.FrontOperations.OwnsSource(context.CountryTag, source)) return result;
        foreach (var order in pass.pending) if (order.FromProvinceId == source || order.NextProvinceId == source) return result;
        pass.units[source] = new WorldUnitRead(source, context.CountryTag, 1, tier, 0, false, false, ArmyManager.NewRecruitMorale);
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in destinations) if (pass.provinces.TryGetValue(id, out var target) && ValidTarget(pass, target)) targets.Add(id);
        return FindPaths(pass, source, new List<string>(targets), null);
    }

    internal List<string> ReadProductionPath(BotCountryTurnContext context, string source, string destination, int tier, long parentId = 0)
    {
        routeCache.Clear();
        var pass = new Pass { context = context, world = context.World, operationMovement = true, productionProfile = true, history = context.Memory.ReadPlans() };
        Refresh(pass);
        int open = 0;
        foreach (var plan in pass.history) if (!BotMemoryStore.Terminal(plan.status))
        {
            open++;
            if (plan.landMovement != null) pass.claimed.Add(plan.landMovement.currentId);
            if (plan.id != parentId) continue;
            long assignment = plan.frontOperation?.commitmentId ?? plan.joint?.assignmentId ?? 0;
            if (assignment <= 0) continue;
            var entry = context.Commitments.Inspect(new BotCommitmentKey(context.Memory.SessionId, assignment)).Entry;
            if (entry?.status != BotCommitmentStatus.Held || entry.request?.forces == null || entry.request.planId != parentId) continue;
            foreach (var force in entry.request.forces) if (force != null && force.provinceId == destination && force.tier == tier
                && force.experienceTier == 0 && !force.atSea)
                pass.destinationAssigned = (int)Math.Min(int.MaxValue, (long)pass.destinationAssigned + force.quantity);
        }
        if (open >= BotMemoryLimits.OpenPlans || pass.claimed.Contains(source)
            || context.FrontOperations.OwnsSource(context.CountryTag, source)
            || !pass.world.TryGetProvince(source, out var location) || location.OwnerTag != context.CountryTag
            || location.ControllerTag != context.CountryTag || !pass.provinces.TryGetValue(destination, out var target) || !ValidTarget(pass, target)) return null;
        foreach (var order in pass.pending) if (order.FromProvinceId == source || order.NextProvinceId == source) return null;
        pass.units[source] = new WorldUnitRead(source, context.CountryTag, 1, tier, 0, false, false, ArmyManager.NewRecruitMorale);
        if (!ProfileFitsLocation(pass, pass.units[source], destination)) return null;
        var paths = FindPaths(pass, source, new[] { destination }, destination);
        routeCache.Clear();
        return paths.TryGetValue(destination, out var path) ? path : null;
    }

    internal bool TrackProduction(BotCountryTurnContext context, BotLandProductionDemand demand, string source, int quantity, List<string> path)
    {
        if (quantity < 1 || path == null || path.Count < 2 || path[0] != source || path[path.Count - 1] != demand.ProvinceId) return false;
        int open = 0;
        foreach (var plan in context.Memory.ReadPlans()) if (!BotMemoryStore.Terminal(plan.status))
        {
            open++;
            if (plan.landMovement?.currentId == source) return false;
        }
        if (open >= BotMemoryLimits.OpenPlans) return false;
        long id = context.Memory.CreatePlan(BotLandMovementPolicy.Category, new[] { new BotPlanReference {
            kind = BotReferenceKind.Province, entityId = demand.ProvinceId, intentCode = demand.PurposeCode } }, demand.PlanId);
        var data = new BotLandMovementMemory { purposeCode = demand.PurposeCode, sourceId = source, currentId = source,
            destinationId = demand.ProvinceId, quantity = quantity, tier = demand.Tier, experienceTier = 0,
            lastProgressTurn = context.Turn, reasonCode = "land_wait_production", remainingPath = new List<string>(path) };
        if (context.Memory.UpdateLandMovement(id, data)) return true;
        context.Memory.SetPlanStatus(id, BotPlanStatus.Invalidated, "land_force_changed"); return false;
    }

    bool Continue(Pass pass, BotPlanMemory plan)
    {
        var data = plan.landMovement;
        if (data.stepStatus == BotLandStepStatus.Pending)
        {
            // Stage 5 yalnız gerçek sonuçla ilerler. Kabul edilen adım iptal edilmez/ezilmez.
            return true;
        }
        if (data.stepStatus == BotLandStepStatus.Cancelled || data.stepStatus == BotLandStepStatus.Unobserved)
            return Close(pass, plan, "land_unobserved", BotPlanStatus.Invalidated);
        if (data.currentId == data.destinationId) return Close(pass, plan, "land_arrived", BotPlanStatus.Completed);
        if (data.failureRetries >= BotLandMovementPolicy.FailureRetries)
            return Close(pass, plan, "land_retry_limit", BotPlanStatus.Cancelled);
        if (!pass.provinces.TryGetValue(data.destinationId, out var target) || !ValidTarget(pass, target))
            return Close(pass, plan, "land_need_closed", BotPlanStatus.Cancelled);
        if (!pass.operationMovement && Need(pass, target, false) <= 0) return Close(pass, plan, "land_need_closed", BotPlanStatus.Completed);
        if (data.reasonCode == "land_wait_production")
        {
            pass.world.CopyPendingProduction(data.currentId, pass.production);
            foreach (var item in pass.production) if (!item.IsShip && item.CurrentlyCompatible && item.Tier == data.tier && item.Amount >= data.quantity)
            { pass.context.Memory.UpdateLandMovement(plan.id, data); return true; }
            // Kuyruk gerçek kuvvete dönüşmediyse, kayıp/iptal tahminî varışa çevrilmez.
            if (!TryReadProfile(pass, data.currentId, data.tier, 0, out var produced) || produced.Tier != data.tier
                || produced.ExperienceTier != 0 || produced.Amount < data.quantity)
                return Close(pass, plan, "land_force_changed", BotPlanStatus.Invalidated);
            data.lastProgressTurn = pass.context.Turn; data.reasonCode = "land_selected";
        }
        if (!TryReadProfile(pass, data.currentId, data.tier, data.experienceTier, out var unit) || unit.Tier != data.tier
            || unit.ExperienceTier != data.experienceTier || unit.Amount < data.quantity)
            return Close(pass, plan, "land_force_changed", BotPlanStatus.Invalidated);
        int free = SourceAvailable(pass, unit);
        if (free <= 0) return Wait(pass, plan, "land_source_protected");
        // Yeni tehdit korunacak miktarı artırabilir. Aynı profilin yalnız gerçekten serbest bölümü sürer.
        data.quantity = Math.Min(data.quantity, free);
        double strength = Strength(pass, unit, target);
        if (!(strength > 0)) return Wait(pass, plan, "land_route_unsafe");
        if (!pass.operationMovement) data.quantity = Math.Min(data.quantity, QuantityFor(Need(pass, target, false), strength));
        if (!ValidPath(pass, data))
        {
            var paths = FindPaths(pass, unit.ProvinceId, new[] { target.ProvinceId }, target.ProvinceId);
            if (!paths.TryGetValue(target.ProvinceId, out var path)) return Wait(pass, plan, pass.failure);
            data.remainingPath = path;
        }
        if (Priority(target) != BotCommitmentPriority.Emergency)
            foreach (var urgent in pass.defense.Demands) if (urgent.Priority == BotCommitmentPriority.Emergency
                && urgent.TimedReinforcementNeed > 0)
                return Hold(pass, plan, "land_emergency_priority");
        return Submit(pass, plan);
    }

    Candidate Select(Pass pass, BotProvinceDefenseAssessment target, double need)
    {
        var sources = new List<WorldUnitRead>();
        var available = new Dictionary<(string, int, int), int>();
        foreach (var unit in new List<WorldUnitRead>(pass.profiles))
            if (unit.ProvinceId != target.ProvinceId && !pass.claimed.Contains(unit.ProvinceId)
                && !pass.used.Contains(unit.ProvinceId)
                && !pass.context.FrontOperations.OwnsSource(pass.context.CountryTag, unit.ProvinceId)
                && !PreviouslyBlocked(pass, unit, target))
            { int free = SourceAvailable(pass, unit); if (free > 0) { sources.Add(unit); available[(unit.ProvinceId, unit.Tier, unit.ExperienceTier)] = free; } }
        sources.Sort((a, b) => { int order = available[(b.ProvinceId, b.Tier, b.ExperienceTier)].CompareTo(available[(a.ProvinceId, a.Tier, a.ExperienceTier)]);
            return order != 0 ? order : string.CompareOrdinal(a.ProvinceId, b.ProvinceId); });
        Candidate best = null;
        var targets = new List<string>();
        foreach (var demand in pass.defense.Demands)
            if (demand.TimedReinforcementNeed > 0) targets.Add(demand.ProvinceId);
        if (!targets.Contains(target.ProvinceId)) targets.Add(target.ProvinceId);
        foreach (var unit in sources)
        {
            pass.units[unit.ProvinceId] = unit; routeCache.Clear();
            var paths = FindPaths(pass, unit.ProvinceId, targets, target.ProvinceId);
            if (!paths.TryGetValue(target.ProvinceId, out var path)) continue;
            double perUnit = Strength(pass, unit, target);
            if (!(perUnit > 0)) continue;
            int quantity = Math.Min(available[(unit.ProvinceId, unit.Tier, unit.ExperienceTier)], QuantityFor(need, perUnit));
            if (quantity <= 0) continue;
            double coverage = Math.Min(need, quantity * perUnit);
            if (best == null || path.Count < best.path.Count || (path.Count == best.path.Count
                && (coverage > best.coverage || (coverage == best.coverage && string.CompareOrdinal(unit.ProvinceId, best.source) < 0))))
                best = new Candidate { source = unit.ProvinceId, unit = unit, path = path, quantity = quantity, coverage = coverage };
        }
        if (best != null) pass.units[best.source] = best.unit;
        return best;
    }

    static bool TryReadProfile(Pass pass, string province, int tier, int rank, out WorldUnitRead unit)
    {
        foreach (var candidate in pass.world.GetUnitsAt(province).KnownUnits)
            if (!candidate.IsAtSea && candidate.OwnerTag == pass.context.CountryTag && candidate.Tier == tier && candidate.ExperienceTier == rank)
            { unit = candidate; pass.units[province] = candidate; return true; }
        unit = default; return false;
    }

    int SourceAvailable(Pass pass, WorldUnitRead unit, bool ignoreUsed = false)
    {
        if (unit.IsAtSea || unit.Amount <= 0 || (!ignoreUsed && pass.used.Contains(unit.ProvinceId))) return 0;
        int limit;
        if (pass.provinces.TryGetValue(unit.ProvinceId, out var source)) limit = source.ReleasableQuantity;
        else
        {
            // Sadece izinli üçüncü ülke transitindeki kendi miktar tahsisi. Kendi
            // kontrolündeki bir vilayette Stage 9 sonucu eksikse serbest kuvvet uydurma.
            if (!pass.world.TryGetProvince(unit.ProvinceId, out var location) || location.ControllerTag == pass.context.CountryTag
                || location.OwnerTag == pass.context.CountryTag || !SafeLocation(pass, unit.ProvinceId, unit.ProvinceId, null)) return 0;
            limit = unit.Amount;
        }
        var scope = new BotForceRequirement { provinceId = unit.ProvinceId, tier = unit.Tier, experienceTier = unit.ExperienceTier };
        return pass.context.Commitments.InspectForce(scope, out int available).Success ? Math.Min(limit, available) : 0;
    }
    static int QuantityFor(double need, double perUnit) => (int)Math.Min(int.MaxValue, Math.Ceiling(Math.Max(0, need) / perUnit));
    double Strength(Pass pass, WorldUnitRead unit, BotProvinceDefenseAssessment target)
    {
        if (!pass.world.TryGetLocalDefense(target.ProvinceId, out var local)) return 0;
        if (!ProfileFitsLocation(pass, unit, target.ProvinceId)) return 0;
        return BotProvinceDefenseEvaluator.ReinforcementStrengthPerUnit(owner.armyManager, unit, local, target.Threats, target.ProvinceId);
    }
    double Need(Pass pass, BotProvinceDefenseAssessment target, bool subtractIntent)
    {
        double intended = 0; if (subtractIntent) pass.intended.TryGetValue(target.ProvinceId, out intended);
        return Math.Max(0, target.TimedReinforcementNeed - intended);
    }
    bool ValidTarget(Pass pass, BotProvinceDefenseAssessment target)
        => pass.world.TryGetProvince(target.ProvinceId, out var location) && location.IsLand
            && location.ControllerTag == pass.context.CountryTag && (pass.operationMovement || target.TimedReinforcementNeed > 0)
            && (target.Roles & BotProvinceRole.ActiveRebellion) == 0;

    bool SafeLocation(Pass pass, string id, string source, string destination)
    {
        if (!pass.world.TryGetProvince(id, out var province) || !province.IsLand || !province.IsObserved) return false;
        string tag = pass.context.CountryTag;
        if (province.ControllerTag != tag && id != source
            && (pass.claimed.Contains(id) || id != destination && pass.context.FrontOperations.OwnsSource(tag, id))) return false;
        if (province.ControllerTag != tag && pass.world.GetRelationship(province.ControllerTag).AtWar) return false;
        if (province.OwnerTag != tag && province.ControllerTag != tag
            && !pass.world.GetRelationship(province.OwnerTag).MilitaryAccess) return false;
        if (!pass.observations.TryGetValue(id, out var observation)) pass.observations[id] = observation = pass.world.GetUnitsAt(id);
        if (!observation.IsComplete || !pass.world.TryGetLocalDefense(id, out var local) || local.Rebellion == RebellionState.Active) return false;
        foreach (var unit in observation.KnownUnits)
            if (unit.Amount > 0 && unit.OwnerTag != tag && pass.world.GetRelationship(unit.OwnerTag).AtWar) return false;
        if (id != source && pass.units.TryGetValue(source, out var moving) && !ProfileFitsLocation(pass, moving, id)) return false;
        // Own land permits independent route quantities; foreign staging retains its conservative checks.
        if (province.ControllerTag != tag && id != source && pass.units.TryGetValue(source, out var movingProfile))
        {
            foreach (var resident in observation.KnownUnits)
            {
                if (resident.OwnerTag != tag || resident.IsAtSea || resident.Tier != movingProfile.Tier
                    || resident.ExperienceTier != movingProfile.ExperienceTier) continue;
                var scope = new BotForceRequirement { provinceId = id, tier = resident.Tier, experienceTier = resident.ExperienceTier };
                if (!pass.context.Commitments.InspectProvinceForce(scope, out int free, out _).Success) return false;
                int ownAssignment = id == destination ? pass.destinationAssigned : 0;
                if (free + (long)ownAssignment < resident.Amount && !(id == destination && pass.operationMovement)) return false;
            }
        }
        if (pass.provinces.TryGetValue(id, out var assessment)
            && (assessment.Uncertainty & BotDefenseUncertainty.InputsUnavailable) != 0) return false;
        return true;
    }
    bool ProfileFitsLocation(Pass pass, WorldUnitRead moving, string location)
        => true; // Profiles coexist; arrivals do not convert the resident garrison.
    readonly Dictionary<(string source, string destination), List<string>> routeCache = new Dictionary<(string, string), List<string>>();
    Dictionary<string, List<string>> FindPaths(Pass pass, string source, IReadOnlyList<string> targets, string destination)
    {
        // Cache yalnız aynı geçişin değişmemiş olguları için; komut sonrası tamamen bırakılır.
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (destination != null && routeCache.TryGetValue((source, destination), out var cached))
        {
            if (ValidPath(pass, new BotLandMovementMemory { currentId = source, destinationId = destination,
                tier = pass.units[source].Tier, experienceTier = pass.units[source].ExperienceTier, remainingPath = cached }))
            { result[destination] = new List<string>(cached); return result; }
            routeCache.Remove((source, destination));
        }
        if (pass.searches >= BotLandMovementPolicy.RouteSearches)
        { pass.limited = true; pass.failure = "land_limit"; return result; }
        pass.searches++;
        var targetIds = new HashSet<string>(targets, StringComparer.Ordinal);
        result = owner.armyManager.BuildLandRedeploymentPaths(pass.context.CountryTag, source, targets,
            id => SafeLocation(pass, id, source, destination ?? (targetIds.Contains(id) ? id : null)), BotLandMovementPolicy.VisitedLocations,
            BotLandMovementPolicy.RouteLocations, out bool limited,
            pass.units[source].Tier, pass.productionProfile ? 0 : pass.units[source].ExperienceTier);
        pass.limited |= limited;
        // Çok hedefli ağacın diğer yolları da saklanır; farklı hedefin güvenlik
        // bağlamı cache okumasındaki ValidPath ile tekrar doğrulanır.
        foreach (var path in result) routeCache[(source, path.Key)] = new List<string>(path.Value);
        if (destination != null && !result.ContainsKey(destination))
            pass.failure = limited ? "land_limit" : RouteFailure(pass, source, destination);
        return result;
    }
    string RouteFailure(Pass pass, string source, string destination)
    {
        if (pass.searches >= BotLandMovementPolicy.RouteSearches) { pass.limited = true; return "land_limit"; }
        pass.searches++;
        bool connected = owner.armyManager.HasBoundedLandConnection(source, destination, BotLandMovementPolicy.VisitedLocations, out bool limited);
        if (!connected) { pass.limited |= limited; return limited ? "land_limit" : "land_no_route"; }
        if (pass.searches >= BotLandMovementPolicy.RouteSearches) { pass.limited = true; return "land_limit"; }
        pass.searches++;
        var legal = owner.armyManager.BuildLandRedeploymentPaths(pass.context.CountryTag, source, new[] { destination },
            id => pass.world.TryGetProvince(id, out var location) && location.IsLand,
            BotLandMovementPolicy.VisitedLocations, BotLandMovementPolicy.RouteLocations, out limited);
        pass.limited |= limited;
        return legal.ContainsKey(destination) ? "land_route_unsafe" : limited ? "land_limit" : "land_route_access";
    }
    bool ValidPath(Pass pass, BotLandMovementMemory data)
    {
        var path = data.remainingPath;
        if (path == null || path.Count < 2 || path[0] != data.currentId || path[path.Count - 1] != data.destinationId) return false;
        for (int i = 0; i < path.Count; i++) if (!SafeLocation(pass, path[i], data.currentId, data.destinationId)
            || (i > 0 && !owner.armyManager.CanRedeployLandStep(pass.context.CountryTag, data.currentId, path[i - 1], path[i],
                data.tier, data.experienceTier))) return false;
        return true;
    }

    bool Submit(Pass pass, BotPlanMemory plan)
    {
        var data = plan.landMovement;
        if (data.lastAttemptTurn == pass.context.Turn) return Hold(pass, plan, data.reasonCode);
        Refresh(pass);
        if (!pass.provinces.TryGetValue(data.destinationId, out var target) || !ValidTarget(pass, target))
            return Close(pass, plan, "land_need_closed", BotPlanStatus.Completed);
        if (!TryReadProfile(pass, data.currentId, data.tier, data.experienceTier, out var unit) || unit.Tier != data.tier || unit.ExperienceTier != data.experienceTier)
            return Close(pass, plan, "land_force_changed", BotPlanStatus.Invalidated);
        if (SourceAvailable(pass, unit) < data.quantity) return Wait(pass, plan, "land_source_protected");
        if (!ValidPath(pass, data)) return Wait(pass, plan, "land_route_unsafe");
        double perUnit = Strength(pass, unit, target);
        if (!(perUnit > 0)) return Wait(pass, plan, "land_force_changed");
        if (!pass.operationMovement) data.quantity = Math.Min(data.quantity, QuantityFor(Need(pass, target, false), perUnit));
        if (data.quantity <= 0) return Close(pass, plan, "land_need_closed", BotPlanStatus.Completed);
        string next = data.remainingPath[1];
        var routePath = new List<string>(data.remainingPath);
        bool route;
        GameplayActionRequest request;
        GameplayActionValidation quote;
        while (true)
        {
            route = routePath.Count > 2;
            request = route
                ? (GameplayActionRequest)new ArmyRouteActionRequest(pass.context.CountryTag, routePath, data.quantity, data.tier, data.experienceTier)
                : new ArmyActionRequest(pass.context.CountryTag, data.currentId, next, data.quantity, data.tier, ArmyActionKind.LandMovement, data.experienceTier);
            quote = pass.context.Evaluate(request);
            bool pointsBlocked = quote.Failure == ActionFailure.InsufficientMovementPoints || quote.Legal
                && (pass.context.Commitments.InspectAvailability().MovementPoints < quote.Cost.MovementPoints
                    || pass.context.SpendingArbitrator != null
                        && !pass.context.SpendingArbitrator.CanSpendMilitaryMovement(pass.context, quote.Cost.MovementPoints, false));
            if (!pointsBlocked || routePath.Count == 2) break;
            // Use the longest affordable native route prefix; the remaining intent stays unpaid.
            routePath.RemoveAt(routePath.Count - 1);
        }
        if (!quote.Legal)
        {
            if (quote.Failure == ActionFailure.InsufficientMovementPoints) return Wait(pass, plan, "land_wait_points");
            data.failureRetries++; return Wait(pass, plan, quote.Failure == ActionFailure.AgreementRestriction ? "land_route_access" : "land_rejected");
        }
        if (pass.context.Commitments.InspectAvailability().MovementPoints < quote.Cost.MovementPoints
            || pass.context.SpendingArbitrator != null && !pass.context.SpendingArbitrator.CanSpendMilitaryMovement(pass.context, quote.Cost.MovementPoints, false))
            return Wait(pass, plan, "land_wait_points");
        var commitment = new BotCommitmentRequest { planId = plan.id, purposeCode = BotLandMovementPolicy.Category,
            reasonCode = "land_selected", kind = BotCommitmentKind.Action, lifetime = BotCommitmentLifetime.Phase,
            priority = Priority(target), movementPoints = quote.Cost.MovementPoints,
            forces = new List<BotForceRequirement> { new BotForceRequirement { provinceId = data.currentId,
                quantity = data.quantity, tier = data.tier, experienceTier = data.experienceTier } } };
        var key = pass.context.Commitments.CreateIdentity();
        var acquired = pass.context.Commitments.Acquire(key, commitment);
        if (!acquired.Success) return Wait(pass, plan, "land_source_protected");
        data.lastAttemptTurn = pass.context.Turn;
        pass.context.Memory.UpdateLandMovement(plan.id, data);
        GameplayActionOutcome outcome;
        try { outcome = pass.context.Commitments.Execute(key, request, quote.Cost, decision: Decision(pass, plan.id, data, "land_accepted", target)); }
        finally
        {
            var held = pass.context.Commitments.Inspect(key);
            if (held.Success && held.Entry.status == BotCommitmentStatus.Held) pass.context.Commitments.Release(key);
        }
        routeCache.Clear();
        if (outcome.Kind != ActionOutcomeKind.Queued || !outcome.OrderId.HasValue)
        { data.failureRetries++; return Wait(pass, plan, "land_rejected"); }
        data.orderId = outcome.OrderId.Value; data.nextId = next; data.acceptedTurn = pass.context.Turn;
        data.orderIsRoute = route;
        data.stepStatus = BotLandStepStatus.Pending; data.reasonCode = "land_accepted"; data.blockedSinceTurn = 0;
        data.commitmentId = 0; pass.context.Memory.UpdateLandMovement(plan.id, data);
        pass.accepted++; Refresh(pass); return true;
    }
    static BotCommitmentPriority Priority(BotProvinceDefenseAssessment target)
    {
        if ((target.Roles & BotProvinceRole.Capital) != 0) return BotCommitmentPriority.Emergency;
        foreach (var threat in target.Threats) if (threat.MinimumApproachPasses <= 1) return BotCommitmentPriority.Emergency;
        return BotCommitmentPriority.Normal;
    }
    bool Hold(Pass pass, BotPlanMemory plan, string reason)
    {
        var data = plan.landMovement; data.reasonCode = reason;
        if (TryReadProfile(pass, data.currentId, data.tier, data.experienceTier, out var unit) && SourceAvailable(pass, unit) >= data.quantity)
        {
            var key = pass.context.Commitments.CreateIdentity();
            var held = pass.context.Commitments.Acquire(key, new BotCommitmentRequest { planId = plan.id,
                kind = BotCommitmentKind.Action, lifetime = BotCommitmentLifetime.Persistent,
                priority = BotCommitmentPriority.Normal, purposeCode = BotLandMovementPolicy.Category, reasonCode = reason,
                forces = new List<BotForceRequirement> { new BotForceRequirement { provinceId = data.currentId,
                    quantity = data.quantity, tier = data.tier, experienceTier = data.experienceTier } } });
            if (held.Success) data.commitmentId = key.Id;
        }
        pass.context.Memory.UpdateLandMovement(plan.id, data); return true;
    }
    bool Wait(Pass pass, BotPlanMemory plan, string reason)
    {
        var data = plan.landMovement;
        if (reason == "land_wait_points") return Hold(pass, plan, reason);
        if (data.blockedSinceTurn == 0) data.blockedSinceTurn = pass.context.Turn;
        if (pass.context.Turn - data.blockedSinceTurn >= BotLandMovementPolicy.BlockedTurns
            || data.failureRetries >= BotLandMovementPolicy.FailureRetries) return Close(pass, plan, "land_retry_limit", BotPlanStatus.Cancelled);
        if (data.reasonCode != reason || data.blockedSinceTurn == pass.context.Turn) Record(pass, plan.id, data, reason);
        return Hold(pass, plan, reason);
    }
    bool Close(Pass pass, BotPlanMemory plan, string reason, BotPlanStatus status)
    {
        plan.landMovement.reasonCode = reason;
        if (reason == "land_retry_limit" || reason == "land_unobserved" || reason == "land_force_changed")
        {
            plan.landMovement.failedEvidence = Evidence(pass, plan.landMovement);
            pass.used.Add(plan.landMovement.currentId);
        }
        pass.context.Memory.UpdateLandMovement(plan.id, plan.landMovement);
        pass.context.Memory.SetPlanStatus(plan.id, status, reason);
        Record(pass, plan.id, plan.landMovement, reason); return false;
    }
    BotDecisionInput Decision(Pass pass, long id, BotLandMovementMemory data, string reason, BotProvinceDefenseAssessment target = null)
    {
        pass.provinces.TryGetValue(data.currentId, out var source);
        bool merging = data.remainingPath.Count > 1 && pass.units.ContainsKey(data.remainingPath[1]);
        return new BotDecisionInput { CategoryCode = BotLandMovementPolicy.Category, ActionCode = "land_reinforcement",
            ReasonCode = reason, PlanId = id, SourceId = data.currentId, TargetId = data.destinationId,
            LandMovement = new BotLandMovementDecision { quantity = data.quantity, tier = data.tier, experienceTier = data.experienceTier,
                retainedProtection = source?.ProtectedQuantity ?? 0, minimumArrivalPasses = Math.Max(0, data.remainingPath.Count - 1),
                arrivalEstimateKnown = data.remainingPath.Count > 1 && (reason == "land_selected" || reason == "land_accepted" || reason == "land_wait_points"),
                requiredCapability = target?.Required ?? 0, satisfiedCapability = target?.Available ?? 0,
                acceptedIncomingCapability = target != null && pass.world.TryGetLocalDefense(target.ProvinceId, out var local)
                    ? target.AcceptedIncomingRecruitStrength * owner.armyManager.FreshRecruitDefensePerStrength * local.TerrainDefense * local.Castle : 0,
                unmetCapability = target?.Unmet ?? 0, mergesOnArrival = merging } };
    }
    bool PreviouslyBlocked(Pass pass, WorldUnitRead unit, BotProvinceDefenseAssessment target)
    {
        foreach (var plan in pass.history)
        {
            var data = plan.landMovement;
            if (data != null && BotMemoryStore.Terminal(plan.status) && data.currentId == unit.ProvinceId
                && data.destinationId == target.ProvinceId && (data.stepStatus == BotLandStepStatus.Unobserved
                    || (data.failedEvidence > 0 && data.failedEvidence == Evidence(pass, data)))) return true;
        }
        return false;
    }
    long Evidence(Pass pass, BotLandMovementMemory data)
    {
        // Gerçek kuvvet/koruma/ihtiyaç ve izlenen yolun erişim/güvenlik kanıtı.
        // Tur veya genel ekonomi sürümü değişti diye başarısız planı yeniden yaratmaz.
        uint hash = 2166136261;
        Action<string> add = value => { foreach (char ch in value ?? "") hash = unchecked((hash ^ ch) * 16777619); hash = unchecked(hash * 16777619); };
        if (TryReadProfile(pass, data.currentId, data.tier, data.experienceTier, out var unit))
        { add(unit.Amount.ToString()); add(unit.Tier.ToString()); add(unit.ExperienceTier.ToString()); add(SourceAvailable(pass, unit, true).ToString()); }
        if (pass.provinces.TryGetValue(data.destinationId, out var target))
        { add(BitConverter.DoubleToInt64Bits(target.Required).ToString()); add(BitConverter.DoubleToInt64Bits(target.TimedReinforcementNeed).ToString()); }
        foreach (string id in data.remainingPath)
        {
            if (pass.world.TryGetProvince(id, out var location))
            { add(id); add(location.OwnerTag); add(location.ControllerTag);
              add(pass.world.GetRelationship(location.OwnerTag).MilitaryAccess ? "1" : "0"); }
            add(SafeLocation(pass, id, data.currentId, data.destinationId) ? "1" : "0");
            var topology = pass.world.GetTopology(id);
            if (topology != null) foreach (string next in topology.LandNeighbors) add(next);
        }
        return hash == 0 ? 1 : hash;
    }
    void Record(Pass pass, long? id, BotLandMovementMemory data, string reason, BotProvinceDefenseAssessment target = null)
    {
        pass.failure = reason;
        pass.context.Memory.RecordWait(data == null ? new BotDecisionInput { CategoryCode = BotLandMovementPolicy.Category,
            ActionCode = "land_redeployment_pass", ReasonCode = reason } : Decision(pass, id ?? 0, data, reason, target));
    }
}
