using System;
using System.Collections.Generic;

// Tek Aşama 12 niyet sahibi. Dünya/kuvvet/üretim/hareket/savaş yürütücüsü değildir.
internal sealed class BotFrontCoordinator
{
    readonly TurnManager owner;
    readonly BotLandRedeployment movements;
    readonly BotLandAttackPlanner attacks;
    readonly Dictionary<string, Snapshot> snapshots = new Dictionary<string, Snapshot>(StringComparer.Ordinal);
    readonly HashSet<(string country, string source)> sources = new HashSet<(string, string)>();
    readonly HashSet<(string country, string target)> targets = new HashSet<(string, string)>();
    sealed class Front
    {
        internal string enemy, ownAnchor, enemyAnchor;
        internal long id;
        internal readonly HashSet<string> own = new HashSet<string>(StringComparer.Ordinal);
        internal readonly HashSet<string> hostile = new HashSet<string>(StringComparer.Ordinal);
    }
    sealed class Snapshot
    {
        internal Guid session;
        internal string signature;
        internal List<Front> fronts;
        internal Dictionary<(string enemy, string province), string> nodes;
    }
    sealed class Pass
    {
        internal BotCountryTurnContext context;
        internal IWorldReadView world;
        internal BotCountryDefenseAssessment defense;
        internal readonly Dictionary<string, BotProvinceDefenseAssessment> provinces = new Dictionary<string, BotProvinceDefenseAssessment>(StringComparer.Ordinal);
        internal readonly List<WorldUnitRead> profiles = new List<WorldUnitRead>();
        internal readonly List<WorldPendingMovement> pending = new List<WorldPendingMovement>();
        internal readonly HashSet<string> enemies = new HashSet<string>(StringComparer.Ordinal);
        internal readonly Dictionary<(string, int, int), int> free = new Dictionary<(string, int, int), int>();
        internal readonly Dictionary<(int tier, int experience, float morale), List<WorldUnitRead>> donors = new Dictionary<(int, int, float), List<WorldUnitRead>>();
        internal bool limited;
    }
    internal BotFrontCoordinator(TurnManager owner, BotLandRedeployment movements, BotLandAttackPlanner attacks)
    { this.owner = owner; this.movements = movements; this.attacks = attacks; }
    internal void Clear() { snapshots.Clear(); sources.Clear(); targets.Clear(); }
    internal bool OwnsSource(string country, string source) => sources.Contains((country, source));
    internal void RefreshClaims(BotCountryTurnContext context) { if (context != null) Claims(context); }
    internal bool OwnsTarget(string country, string target) => targets.Contains((country, target));
    static bool Operating(BotFrontOperationMemory data) => data != null && data.quantity > 0
        && data.purpose != BotFrontPurpose.Hold && data.purpose != BotFrontPurpose.Reinforce;

    void Read(Pass pass)
    {
        pass.defense = pass.context.Defense; pass.provinces.Clear(); pass.profiles.Clear(); pass.free.Clear(); pass.donors.Clear();
        if (pass.defense != null) foreach (var province in pass.defense.Provinces) pass.provinces[province.ProvinceId] = province;
        foreach (var unit in pass.world.OwnUnits)
            if (!unit.IsAtSea && unit.Amount > 0)
            pass.profiles.Add(unit);
        pass.world.CopyPendingMovement(pass.pending);
        pass.enemies.Clear(); var wars = new List<WorldStrategicWarRead>(); pass.world.CopyActiveWars(wars);
        foreach (var war in wars) pass.enemies.Add(war.OpponentTag);
    }
    void Claims(BotCountryTurnContext context)
    {
        sources.RemoveWhere(key => key.country == context.CountryTag);
        targets.RemoveWhere(key => key.country == context.CountryTag);
        foreach (var plan in context.Memory.ReadPlans())
        {
            if (BotMemoryStore.Terminal(plan.status)) continue;
            if (plan.preparation != null) sources.Add((context.CountryTag, plan.preparation.stagingId));
            if (Operating(plan.frontOperation) && plan.frontOperation.phase == BotFrontPhase.Pending)
            { sources.Add((context.CountryTag, plan.frontOperation.stagingId)); targets.Add((context.CountryTag, plan.frontOperation.targetId)); }
            if (plan.landMovement != null && plan.landMovement.purposeCode != BotLandMovementPolicy.Demand
                && plan.landMovement.purposeCode != BotLandMovementPolicy.Front
                && plan.landMovement.currentId != plan.landMovement.destinationId)
                sources.Add((context.CountryTag, plan.landMovement.currentId));
            if (plan.joint != null)
            {
                sources.Add((context.CountryTag, plan.joint.currentId));
                sources.Add((context.CountryTag, plan.joint.stagingId));
                targets.Add((context.CountryTag, plan.joint.targetId));
            }
        }
    }
    void Release(BotCountryTurnContext context, long id, long planId)
    {
        if (id <= 0) return;
        var key = new BotCommitmentKey(context.Memory.SessionId, id);
        var entry = context.Commitments.Inspect(key).Entry;
        if (entry?.status == BotCommitmentStatus.Held && entry.request.planId == planId
            && (entry.request.purposeCode == BotFrontPolicy.Category || entry.request.purposeCode == BotLandMovementPolicy.Category))
            context.Commitments.Release(key);
    }
    // Savunma/normal sevk öncesi yalnız kendi bekleyen iç tahsislerini bırakır.
    // Accepted emirler yetkili kuyrukta kalır. Gizli Stage 6 preemption yoktur.
    internal void Prepare(BotCountryTurnContext context)
    {
        foreach (var plan in context.Memory.ReadPlans())
        {
            if (BotMemoryStore.Terminal(plan.status)) continue;
            if (plan.frontOperation != null)
            { Release(context, plan.frontOperation.commitmentId, plan.id); plan.frontOperation.commitmentId = 0; Save(context, plan); }
            if (plan.landMovement != null && plan.landMovement.purposeCode != BotLandMovementPolicy.Demand)
            {
                Release(context, plan.landMovement.commitmentId, plan.id); plan.landMovement.commitmentId = 0;
                context.Memory.UpdateLandMovement(plan.id, plan.landMovement);
            }
        }
        Claims(context);
    }

    List<Front> Build(Pass pass)
    {
        var graph = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var contacts = new List<(string enemy, string own, string hostile)>();
        foreach (string own in pass.world.ControlledProvinceIds)
        {
            if (!pass.world.TryGetProvince(own, out var province) || !province.IsLand || province.ControllerTag != pass.context.CountryTag) continue;
            foreach (var boundary in pass.world.GetBoundaries(own))
            {
                string enemy = boundary.NeighborControllerTag;
                if (string.IsNullOrEmpty(enemy) || !pass.enemies.Contains(enemy) || !pass.world.GetRelationship(enemy).AtWar
                    || !pass.world.TryGetProvince(boundary.NeighborProvinceId, out var neighbor) || !neighbor.IsLand) continue;
                contacts.Add((enemy, own, neighbor.Id));
            }
        }
        contacts.Sort((a, b) => { int n = string.CompareOrdinal(a.enemy, b.enemy);
            if (n == 0) n = string.CompareOrdinal(a.own, b.own); return n != 0 ? n : string.CompareOrdinal(a.hostile, b.hostile); });
        foreach (var contact in contacts)
        {
            if (!graph.TryGetValue(contact.enemy, out var members)) graph.Add(contact.enemy, members = new SortedSet<string>(StringComparer.Ordinal));
            members.Add(contact.own); members.Add(contact.hostile);
        }
        var signature = new System.Text.StringBuilder();
        Action<string> sign = value => signature.Append(value.Length).Append(':').Append(value);
        foreach (var contact in contacts) { sign(contact.enemy); sign(contact.own); sign(contact.hostile); }
        var nodes = new Dictionary<(string, string), string>();
        foreach (var group in graph) foreach (string id in group.Value)
        {
            var node = new System.Text.StringBuilder();
            pass.world.TryGetProvince(id, out var location); node.Append(location.ControllerTag).Append(':');
            var topology = pass.world.GetTopology(id);
            if (topology != null) foreach (string next in topology.LandNeighbors) if (group.Value.Contains(next))
            {
                sign(group.Key); sign(id); sign(next); node.Append(next.Length).Append(':').Append(next);
            }
            nodes[(group.Key, id)] = node.ToString();
        }
        string key = signature.ToString();
        snapshots.TryGetValue(pass.context.CountryTag, out var previous);
        if (previous != null && previous.session == pass.world.SessionId && previous.signature == key) return previous.fronts;
        var result = new List<Front>();
        var reused = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        // Yerel değişim yalnız dokunduğu eski bileşeni yeniden kurar. Yeni bir bağ
        // eski ucun komşuluk imzasını da değiştirdiği için birleşme kaybolmaz.
        if (previous != null && previous.session == pass.world.SessionId && previous.nodes != null)
            foreach (var old in previous.fronts)
            {
                bool unchanged = true;
                foreach (string id in old.own) if (!SameNode(previous, nodes, old.enemy, id)) { unchanged = false; break; }
                if (unchanged) foreach (string id in old.hostile) if (!SameNode(previous, nodes, old.enemy, id)) { unchanged = false; break; }
                if (!unchanged) continue;
                result.Add(old);
                if (!reused.TryGetValue(old.enemy, out var members)) reused[old.enemy] = members = new HashSet<string>(StringComparer.Ordinal);
                members.UnionWith(old.own); members.UnionWith(old.hostile);
            }
        foreach (var group in graph)
        {
            var seen = reused.TryGetValue(group.Key, out var preserved) ? new HashSet<string>(preserved, StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            foreach (string first in group.Value)
            {
                if (!seen.Add(first)) continue;
                var front = new Front { enemy = group.Key };
                var queue = new Queue<string>(); queue.Enqueue(first);
                while (queue.Count > 0)
                {
                    string id = queue.Dequeue();
                    if (!pass.world.TryGetProvince(id, out var location)) continue;
                    if (location.ControllerTag == pass.context.CountryTag) front.own.Add(id); else front.hostile.Add(id);
                    var topology = pass.world.GetTopology(id);
                    if (topology != null) foreach (string next in topology.LandNeighbors)
                        if (group.Value.Contains(next) && seen.Add(next)) queue.Enqueue(next);
                }
                if (front.own.Count == 0 || front.hostile.Count == 0) continue;
                front.ownAnchor = Minimum(front.own); front.enemyAnchor = Minimum(front.hostile); result.Add(front);
            }
        }
        // En büyük üyelik kesişimi; eşitlikte eski plan ID'si ve yeni ilk üye.
        // Bölünmede tek dal devralır, birleşmede tek eski sahip yaşar.
        result.Sort(StableCompare);
        var matches = new List<(int overlap, long oldId, int index)>();
        if (previous != null && previous.session == pass.world.SessionId)
            for (int i = 0; i < result.Count; i++) foreach (var old in previous.fronts)
            {
                if (old.enemy != result[i].enemy || old.id == 0) continue;
                int overlap = 0;
                foreach (string id in old.own) if (result[i].own.Contains(id) || result[i].hostile.Contains(id)) overlap++;
                foreach (string id in old.hostile) if (result[i].own.Contains(id) || result[i].hostile.Contains(id)) overlap++;
                if (overlap > 0) matches.Add((overlap, old.id, i));
            }
        matches.Sort((a, b) => { int n = b.overlap.CompareTo(a.overlap); if (n == 0) n = a.oldId.CompareTo(b.oldId); return n != 0 ? n : a.index.CompareTo(b.index); });
        var used = new HashSet<long>();
        foreach (var front in result) if (front.id > 0) used.Add(front.id);
        foreach (var match in matches) if (result[match.index].id == 0 && used.Add(match.oldId)) result[match.index].id = match.oldId;
        var plans = pass.context.Memory.ReadPlans();
        matches.Clear();
        for (int i = 0; i < result.Count; i++) if (result[i].id == 0) foreach (var plan in plans)
        {
            var data = plan.frontOperation; var front = result[i];
            if (data == null || BotMemoryStore.Terminal(plan.status) || used.Contains(plan.id) || data.enemyTag != front.enemy) continue;
            int score = 0;
            foreach (string anchor in new[] { data.anchorOwnId, data.anchorEnemyId, data.stagingId, data.targetId })
            {
                if (anchor == null) continue;
                if (front.own.Contains(anchor) || front.hostile.Contains(anchor)) score += 4;
                var topology = pass.world.GetTopology(anchor);
                if (topology != null) foreach (string next in topology.LandNeighbors)
                    if (front.own.Contains(next) || front.hostile.Contains(next)) { score++; break; }
            }
            if (score > 0) matches.Add((score, plan.id, i));
        }
        matches.Sort((a, b) => { int n = b.overlap.CompareTo(a.overlap); if (n == 0) n = a.oldId.CompareTo(b.oldId); return n != 0 ? n : a.index.CompareTo(b.index); });
        foreach (var match in matches) if (result[match.index].id == 0 && used.Add(match.oldId)) result[match.index].id = match.oldId;
        snapshots[pass.context.CountryTag] = new Snapshot { session = pass.world.SessionId, signature = key, fronts = result, nodes = nodes };
        return result;
    }
    static bool SameNode(Snapshot previous, Dictionary<(string, string), string> nodes, string enemy, string id)
        => nodes.TryGetValue((enemy, id), out var current) && previous.nodes.TryGetValue((enemy, id), out var old) && current == old;
    static int StableCompare(Front a, Front b)
    { int n = string.CompareOrdinal(a.enemy, b.enemy); return n != 0 ? n : string.CompareOrdinal(a.ownAnchor, b.ownAnchor); }
    static string Minimum(HashSet<string> values)
    { string minimum = null; foreach (string value in values) if (minimum == null || string.CompareOrdinal(value, minimum) < 0) minimum = value; return minimum; }

    internal void Process(BotCountryTurnContext context)
    {
        if (owner == null || owner.armyManager == null || !context.World.IsReady) return;
        var pass = new Pass { context = context, world = context.World }; Read(pass);
        if (pass.defense == null) return;
        var fronts = Build(pass);
        if (fronts == null)
        {
            foreach (var plan in context.Memory.ReadPlans()) if (!BotMemoryStore.Terminal(plan.status) && Operating(plan.frontOperation)
                && plan.frontOperation.phase != BotFrontPhase.Pending
                && context.Turn - plan.frontOperation.lastProgressTurn >= BotFrontPolicy.WaitingTurns) Reset(pass, plan, "front_abandoned");
            Claims(context); Record(context, null, "front_limit"); return;
        }
        var live = new HashSet<long>(); foreach (var front in fronts) if (front.id > 0) live.Add(front.id);
        foreach (var plan in context.Memory.ReadPlans()) if (plan.frontOperation != null && !BotMemoryStore.Terminal(plan.status) && !live.Contains(plan.id))
            Retire(pass, plan);
        var activeOperations = new HashSet<long>();
        foreach (var plan in context.Memory.ReadPlans()) if (!BotMemoryStore.Terminal(plan.status) && Operating(plan.frontOperation)) activeOperations.Add(plan.id);
        fronts.Sort(StableCompare);
        var rotation = new Dictionary<Front, int>();
        int offset = fronts.Count == 0 ? 0 : (context.Turn - 1) % fronts.Count;
        for (int i = 0; i < fronts.Count; i++) rotation[fronts[(offset + i) % fronts.Count]] = i;
        fronts.Sort((a, b) => { int n = activeOperations.Contains(b.id).CompareTo(activeOperations.Contains(a.id));
            if (n == 0) n = Urgency(pass, b).CompareTo(Urgency(pass, a));
            return n != 0 ? n : rotation[a].CompareTo(rotation[b]); });
        foreach (var front in fronts)
        {
            BotPlanMemory plan = null;
            foreach (var item in context.Memory.ReadPlans()) if (item.id == front.id && !BotMemoryStore.Terminal(item.status)) { plan = item; break; }
            if (plan == null)
            {
                int open = 0; foreach (var item in context.Memory.ReadPlans()) if (!BotMemoryStore.Terminal(item.status)) open++;
                if (open >= BotMemoryLimits.OpenPlans)
                { pass.limited = true; continue; }
                long id = context.Memory.CreatePlan(BotFrontPolicy.Category, References(front));
                front.id = id; plan = new BotPlanMemory { id = id, status = BotPlanStatus.Active,
                    frontOperation = new BotFrontOperationMemory { enemyTag = front.enemy, anchorOwnId = front.ownAnchor,
                        anchorEnemyId = front.enemyAnchor, lastProgressTurn = context.Turn } };
                Save(context, plan); Record(context, plan, "front_reconciled");
            }
            if (plan.status != BotPlanStatus.Active) { Retire(pass, plan); front.id = 0; continue; }
            foreach (var preparation in context.Memory.ReadPlans())
                if (preparation.status == BotPlanStatus.Completed && preparation.preparation?.declaredTurn > 0
                    && preparation.preparation.targetTag == front.enemy && front.hostile.Contains(preparation.preparation.objectiveId)
                    && preparation.preparation.operationPlanId == 0)
                    context.Memory.LinkPreparationOperation(preparation.id, plan.id);
            var data = plan.frontOperation;
            if (data.anchorOwnId != front.ownAnchor || data.anchorEnemyId != front.enemyAnchor)
            { data.anchorOwnId = front.ownAnchor; data.anchorEnemyId = front.enemyAnchor;
                if (!context.Memory.ReplaceReferences(plan.id, References(front))) { Retire(pass, plan); continue; }
                Save(context, plan); Record(context, plan, "front_reconciled"); }
            long version = pass.world.Version; bool wasOperating = Operating(data);
            Run(pass, front, plan); Claims(context);
            if (wasOperating || Operating(data) || version != pass.world.Version) Read(pass);
        }
        Claims(context);
        if (pass.limited) Record(context, null, "front_limit");
    }
    static BotPlanReference[] References(Front front) => new[] {
        new BotPlanReference { kind = BotReferenceKind.Relationship, countryTag = front.enemy, relationship = BotRelationshipRequirement.War, intentCode = "existing_war" },
        new BotPlanReference { kind = BotReferenceKind.Province, entityId = front.ownAnchor, intentCode = "front_anchor" },
        new BotPlanReference { kind = BotReferenceKind.Province, entityId = front.enemyAnchor, intentCode = "front_contact" } };
    static double Urgency(Pass pass, Front front)
    {
        double need = 0;
        foreach (string id in front.own) if (pass.provinces.TryGetValue(id, out var province))
            need += BotProvinceDefenseEvaluator.FrontPriority(pass.world, province);
        foreach (string id in front.hostile) if (pass.world.TryGetProvince(id, out var hostile) && hostile.OwnerTag == pass.context.CountryTag)
            need += BotLandAttackPolicy.RecaptureValue * 10;
        return need;
    }

    void Run(Pass pass, Front front, BotPlanMemory plan)
    {
        var data = plan.frontOperation; var context = pass.context;
        if (data.phase == BotFrontPhase.Pending) { RecordChanged(context, plan, "front_wait_arrival"); return; }
        if (data.phase == BotFrontPhase.Outcome)
        {
            bool success = data.result == BotResolutionState.Applied && (!data.hasActualCombat || data.actualVictory)
                && pass.world.TryGetProvince(data.targetId, out var captured) && captured.ControllerTag == context.CountryTag;
            if (!success) { Record(context, plan, "front_failed"); Recover(pass, plan); return; }
            Record(context, plan, "front_success"); CancelChildren(context, plan.id);
            if (data.followUps < BotFrontPolicy.FollowUps) data.followUps++;
            data.stagingId = data.targetId; data.targetId = null; data.quantity = 0;
            data.hasActualCombat = data.actualVictory = false; data.actualLosses = data.actualSurvivors = 0;
            data.expectedLosses = data.expectedSurvivors = 0; data.opportunityScore = 0;
            data.phase = BotFrontPhase.Assess; data.purpose = BotFrontPurpose.Exploit; data.result = BotResolutionState.None;
            Save(context, plan);
        }
        if (data.phase == BotFrontPhase.Recovering)
        {
            if (context.Turn - data.lastProgressTurn >= BotFrontPolicy.WaitingTurns)
            { Reset(pass, plan, "front_abandoned"); return; }
            bool active = ContinueChildren(pass, plan);
            if (!active) Reset(pass, plan, "front_recovery");
            return;
        }
        // Existing troops keep fighting/regrouping during financial strain; only new
        // recruitment must pass the real maintenance and treasury gates.
        if (Operating(data))
        {
            if (!front.own.Contains(data.stagingId) || !front.hostile.Contains(data.targetId)
                || context.Turn - data.lastProgressTurn >= BotFrontPolicy.WaitingTurns)
            { Recover(pass, plan); return; }
        }
        else if (context.Turn < data.cooldownUntil)
        { RecordChanged(context, plan, Urgency(pass, front) > 0 ? "front_reinforce" : "front_hold"); return; }
        BotLandAttackPlanner.Candidate assessment = null;
        if (!Operating(data))
        {
            var selected = Choose(pass, front, data, data.purpose == BotFrontPurpose.Exploit ? data.stagingId : null);
            if (selected == null)
            { data.purpose = Urgency(pass, front) > 0 ? BotFrontPurpose.Reinforce : BotFrontPurpose.Hold;
                Save(context, plan); RecordChanged(context, plan, data.purpose == BotFrontPurpose.Reinforce ? "front_reinforce" : "front_hold"); return; }
            assessment = selected;
            data.generation++; data.objectiveTurn = context.Turn; data.lastProgressTurn = context.Turn;
            data.stagingId = selected.request.SourceId; data.targetId = selected.request.TargetId; data.quantity = selected.request.Quantity;
            data.tier = selected.evidence.tier; data.experienceTier = selected.evidence.experienceTier;
            data.purpose = data.followUps > 0 ? BotFrontPurpose.Exploit : BotFrontPurpose.Concentrate;
            data.phase = BotFrontPhase.Gathering; data.result = BotResolutionState.None; data.productionDeficit = 0;
            data.objectiveEvidence = Evidence(pass, selected);
            data.expectedLosses = selected.evidence.expectedLosses; data.expectedSurvivors = selected.evidence.expectedSurvivors;
            data.opportunityScore = selected.evidence.score;
            data.retainedProtection = selected.evidence.sourceProtected; data.holdUncertain = HoldUncertain(pass, data.targetId);
            Save(context, plan); Claims(context); Record(context, plan, "front_selected");
        }
        WorldUnitRead staging = default;
        foreach (var resident in pass.profiles) if (resident.ProvinceId == data.stagingId && resident.Tier == data.tier
            && resident.ExperienceTier == data.experienceTier) { staging = resident; break; }
        if (staging.Amount <= 0)
        { Recover(pass, plan); return; }
        int free = Free(pass, staging, data.targetId);
        if (assessment == null)
        {
            long maximum = free + (long)Incoming(pass, staging);
            foreach (var donor in Donors(pass, staging)) maximum += Free(pass, donor);
            if (staging.ExperienceTier == 0) maximum += RecruitCapacity(pass, staging.Tier);
            maximum = Math.Min(BotFrontPolicy.MaximumQuantity, Math.Max(data.quantity, maximum));
            assessment = attacks.ProjectOperation(context, staging, data.targetId, free)
                ?? attacks.ProjectOperation(context, RecruitmentProfile(staging), data.targetId, (int)maximum, minimumRequired: true);
            if (assessment != null) { data.quantity = assessment.request.Quantity; data.objectiveEvidence = Evidence(pass, assessment);
                data.expectedLosses = assessment.evidence.expectedLosses; data.expectedSurvivors = assessment.evidence.expectedSurvivors;
                data.opportunityScore = assessment.evidence.score; }
        }
        data.retainedProtection = pass.provinces.TryGetValue(data.stagingId, out var guarded)
            ? BotProvinceDefenseEvaluator.ProtectionExcludingTarget(owner, pass.world, guarded, staging, data.targetId) : 0;
        data.holdUncertain = HoldUncertain(pass, data.targetId);
        data.defenseGapQuantity = DefenseGap(pass, staging);
        data.presentQuantity = free; data.incomingQuantity = Incoming(pass, staging); data.earliestArrivalPasses = data.incomingQuantity > 0 ? 1 : 0;
        if (free >= data.quantity)
        {
            CancelChildren(context, plan.id); data.productionDeficit = 0;
            // Yaşayan güncel hedef, kaynak koruması ve hat açıklığı tekrar kontrol edilir.
            if (assessment == null) { Hold(pass, plan, staging); RecordChanged(context, plan, "front_wait_reassessment"); return; }
            if (data.lastAttemptTurn == context.Turn) { Hold(pass, plan, staging); return; }
            data.lastAttemptTurn = context.Turn; data.purpose = data.followUps > 0 ? BotFrontPurpose.Exploit
                : HasFollowUp(pass, front, data.targetId) ? BotFrontPurpose.Breakthrough : BotFrontPurpose.Concentrate;
            data.phase = BotFrontPhase.Ready; Save(context, plan);
            if (!attacks.SubmitOperation(context, plan.id, data.stagingId, data.targetId, data.quantity, out var outcome, staging))
            { data.phase = BotFrontPhase.Gathering; Save(context, plan); Hold(pass, plan, staging); return; }
            if (outcome.Kind == ActionOutcomeKind.Queued && outcome.OrderId.HasValue)
            { data.orderId = outcome.OrderId.Value; data.acceptedTurn = context.Turn; data.result = BotResolutionState.Pending;
                data.phase = BotFrontPhase.Pending; Save(context, plan); Record(context, plan, "front_attack_accepted"); }
            else { data.phase = BotFrontPhase.Outcome; data.result = BotResolutionState.Unobserved; Save(context, plan); }
            return;
        }
        ContinueChildren(pass, plan); Read(pass);
        free = Free(pass, staging, data.targetId);
        var donors = Donors(pass, staging); int mobile = 0;
        foreach (var donor in donors) mobile = (int)Math.Min(int.MaxValue, (long)mobile + Free(pass, donor));
        int assigned = 0;
        foreach (var child in context.Memory.ReadPlans()) if (child.parentId == plan.id && child.landMovement != null && !BotMemoryStore.Terminal(child.status))
        { if (!(child.landMovement.stepStatus == BotLandStepStatus.Pending && child.landMovement.nextId == data.stagingId))
                assigned = (int)Math.Min(int.MaxValue, (long)assigned + child.landMovement.quantity);
            int eta = Math.Max(0, child.landMovement.remainingPath.Count - 1);
            if (eta > 0) data.earliestArrivalPasses = data.earliestArrivalPasses == 0 ? eta : Math.Max(data.earliestArrivalPasses, eta); }
        int deficit = (int)Math.Min(int.MaxValue, Math.Max(0L, (long)data.quantity - free - data.incomingQuantity - assigned));
        var donorDistances = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var donor in donors)
        {
            int amount = Math.Min(deficit, Free(pass, donor));
            if (amount > 0 && movements.ReadOperationPath(context, donor.ProvinceId, data.stagingId, amount, out int passes, donor))
                donorDistances[donor.ProvinceId] = passes;
        }
        donors.RemoveAll(donor => !donorDistances.ContainsKey(donor.ProvinceId));
        donors.Sort((a, b) => { int n = donorDistances[a.ProvinceId].CompareTo(donorDistances[b.ProvinceId]);
            if (n == 0) n = b.Amount.CompareTo(a.Amount);
            return n != 0 ? n : string.CompareOrdinal(a.ProvinceId, b.ProvinceId); });
        for (int donorIndex = 0; donorIndex < donors.Count; donorIndex++)
        {
            var donor = donors[donorIndex];
            if (deficit <= 0) break;
            int amount = Math.Min(BotFrontPolicy.MaximumQuantity, Math.Min(deficit, Free(pass, donor)));
            if (amount < BotLandAttackPolicy.MinimumSurvivors) continue;
            long child = movements.ProcessOperationMovement(context, plan.id, null, donor.ProvinceId, data.stagingId, amount, BotFrontPolicy.Gather, donor);
            if (child == 0) continue;
            assigned = (int)Math.Min(int.MaxValue, (long)assigned + amount); deficit -= amount; data.lastProgressTurn = context.Turn;
            Claims(context); Read(pass);
        }
        // Son adıma kabul edilmiş alt plan Incoming içinde yalnız bir kez sayılır.
        free = Free(pass, staging, data.targetId);
        data.presentQuantity = free;
        data.incomingQuantity = Incoming(pass, staging); assigned = 0;
        foreach (var child in context.Memory.ReadPlans()) if (child.parentId == plan.id && child.landMovement != null && !BotMemoryStore.Terminal(child.status)
            && !(child.landMovement.stepStatus == BotLandStepStatus.Pending && child.landMovement.nextId == data.stagingId))
            assigned = (int)Math.Min(int.MaxValue, (long)assigned + child.landMovement.quantity);
        mobile = 0; foreach (var donor in Donors(pass, staging)) mobile = (int)Math.Min(int.MaxValue, (long)mobile + Free(pass, donor));
        data.assignedQuantity = assigned; data.unverifiedMobileQuantity = mobile;
        // Yolu henüz doğrulanmamış mobil havuz varış garantisi değildir. Yalnız
        // Aşama 10'un doğruladığı alt niyetler/gelen emirler aynı açıkta sayılır.
        // Stage 8 ülke tabanıyla maksimum alır; kuyruk bugün fiziksel kuvvet değildir.
        double queued = 0; var production = new List<WorldPendingProduction>(); pass.world.CopyPendingProduction(data.stagingId, production);
        foreach (var item in production) if (!item.IsShip && item.CurrentlyCompatible && item.Tier == data.tier && data.experienceTier == 0) queued += item.Amount;
        data.defenseGapQuantity = DefenseGap(pass, staging);
        double combinedDeficit = Math.Max(0, (double)data.quantity - free
            - data.incomingQuantity - assigned - queued) * MilitaryTierRules.Strength(data.tier, false);
        double defenseDemand = pass.provinces.TryGetValue(data.stagingId, out var localDefense) ? localDefense.ProductionNeed : 0;
        data.productionDeficit = Math.Min(BotFrontPolicy.MaximumDemand, Math.Max(0, combinedDeficit - defenseDemand));
        Hold(pass, plan, staging); RecordChanged(context, plan, "front_wait_arrival");
    }

    BotLandAttackPlanner.Candidate Choose(Pass pass, Front front, BotFrontOperationMemory memory, string preferred)
    {
        BotLandAttackPlanner.Candidate best = null;
        double bestRank = double.NegativeInfinity;
        string declaredObjective = null;
        foreach (var plan in pass.context.Memory.ReadPlans())
            if (plan.status == BotPlanStatus.Completed && plan.preparation?.declaredTurn > 0
                && plan.preparation.targetTag == front.enemy && pass.context.Turn - plan.preparation.declaredTurn <= 3)
                declaredObjective = plan.preparation.objectiveId;
        var own = new List<string>(front.own); own.Sort(StringComparer.Ordinal);
        int start = own.Count == 0 ? 0 : (pass.context.Turn - 1) % own.Count;
        for (int sourceIndex = 0; sourceIndex < own.Count; sourceIndex++)
        {
            string id = own[(start + sourceIndex) % own.Count];
            if (preferred != null && id != preferred) continue;
            if (OwnsSource(pass.context.CountryTag, id)) continue;
            foreach (var unit in pass.profiles)
            {
                if (unit.ProvinceId != id || !MilitaryTierRules.ValidTier(unit.Tier)) continue;
                long extraMaximum = 0;
                foreach (var donor in Donors(pass, unit)) extraMaximum = Math.Min(BotFrontPolicy.MaximumQuantity, extraMaximum + Free(pass, donor));
                // Deneyim-0 aynı profilde üretilebilir ek gereksinim yalnız varsayımsal üst sınırdır.
                // Ekonomi/kapasite yetkisi Stage 8'de; kuyruk bu günkü kuvvete eklenmez.
                if (unit.ExperienceTier == 0) extraMaximum = Math.Min(BotFrontPolicy.MaximumQuantity,
                    extraMaximum + RecruitCapacity(pass, unit.Tier));
                var topology = pass.world.GetTopology(id); if (topology == null) continue;
                foreach (string target in topology.LandNeighbors)
                {
                    if (!front.hostile.Contains(target) || OwnsTarget(pass.context.CountryTag, target)) continue;
                    int free = Free(pass, unit, target);
                    int maximum = (int)Math.Min(BotFrontPolicy.MaximumQuantity, (long)free + extraMaximum);
                    if (maximum < BotLandAttackPolicy.MinimumSurvivors) continue;
                    var candidate = attacks.ProjectOperation(pass.context, unit, target, free)
                        ?? attacks.ProjectOperation(pass.context, RecruitmentProfile(unit), target, maximum, minimumRequired: true);
                    if (candidate == null || !candidate.evidence.expectsOccupation
                        || (memory.failedTargetId == target && memory.failedEvidence == Evidence(pass, candidate))) continue;
                    // Eski hazırlık yalnız tercih girdisidir; mevcut Stage 11/12 yasallık ve savunma kapıları üsttedir.
                    double rank = candidate.evidence.score + (target == declaredObjective ? 10 : 0) + (candidate.evidence.recapture ? 15 : 0)
                        - (candidate.request.Quantity > free ? 5 : 0) - (CanHold(pass, candidate) ? 0 : 1);
                    if (best == null || rank > bestRank) { best = candidate; bestRank = rank; }
                }
        }
        }
        return best;
    }
    static WorldUnitRead RecruitmentProfile(WorldUnitRead unit) => new WorldUnitRead(unit.ProvinceId, unit.OwnerTag,
        unit.Amount, unit.Tier, unit.ExperienceTier, false, false, Math.Min(unit.Morale, ArmyManager.NewRecruitMorale));
    static int RecruitCapacity(Pass pass, int tier)
    {
        var economy = pass.world.GetOwnProductionEconomy();
        double upkeep = CountryFinanceRules.UnitUpkeep(tier, false);
        double gross = pass.world.GetOwnCurrentIncome().GrossIncome;
        double money = pass.context.Commitments.InspectAvailability().Money;
        return (int)Math.Min(int.MaxValue, Math.Max(0, Math.Min(economy.PopulationAfterPending * BotProductionTuning.LocalPopulationFraction,
            Math.Min(money / MilitaryTierRules.UnitCost(tier, false), upkeep > 0 ? gross / upkeep : 0))));
    }
    static long Evidence(Pass pass, BotLandAttackPlanner.Candidate candidate)
    {
        uint hash = 2166136261;
        Action<string> add = value => { foreach (char ch in value ?? "") hash = unchecked((hash ^ ch) * 16777619); hash = unchecked(hash * 16777619); };
        var data = candidate.evidence;
        add(candidate.request.TargetId); add(candidate.request.Quantity.ToString()); add(data.tier.ToString());
        add(data.experienceTier.ToString()); add(data.morale.ToString(System.Globalization.CultureInfo.InvariantCulture));
        add(data.defenderTag); add(data.defenderQuantity.ToString()); add(data.defenderTier.ToString());
        add(data.defenderExperience.ToString()); add(data.defenderMorale.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var topology = pass.world.GetTopology(candidate.request.TargetId);
        if (topology != null) foreach (string id in topology.LandNeighbors)
        {
            var observed = pass.world.GetUnitsAt(id); add(observed.IsComplete ? "known" : "unknown");
            foreach (var unit in observed.KnownUnits) if (unit.OwnerTag != pass.context.CountryTag)
            { add(id); add(unit.OwnerTag); add(unit.Amount.ToString()); add(unit.Tier.ToString()); add(unit.ExperienceTier.ToString()); }
        }
        return hash == 0 ? 1 : hash;
    }
    static bool HoldUncertain(Pass pass, string target)
    {
        var topology = pass.world.GetTopology(target); if (topology == null) return true;
        if (topology.IsCoastal) return true; // Bu aşama gelecekteki deniz ateşini/çıkarmayı projekte etmez.
        foreach (string id in topology.LandNeighbors) if (!pass.world.GetUnitsAt(id).IsComplete) return true;
        return false;
    }
    bool CanHold(Pass pass, BotLandAttackPlanner.Candidate candidate)
    {
        if (pass.world.TryGetProvince(candidate.request.TargetId, out var targetProvince)
            && targetProvince.OwnerTag == pass.context.CountryTag) return true;
        if (!pass.world.TryGetLocalDefense(candidate.request.TargetId, out var local)) return false;
        var topology = pass.world.GetTopology(candidate.request.TargetId); if (topology == null) return false;
        double pressure = 0;
        foreach (string id in topology.LandNeighbors)
            foreach (var unit in pass.world.GetUnitsAt(id).KnownUnits)
                if (!unit.IsAtSea && pass.world.GetRelationship(unit.OwnerTag).AtWar)
                    pressure = Math.Max(pressure, unit.Amount * (double)owner.armyManager.GetLandAttackMultiplier(
                        new ArmyManager.LandTroopStack(unit.OwnerTag, unit.Amount, unit.Tier, unit.ExperienceTier, unit.Morale, 0)) * local.TerrainAttack);
        var evidence = candidate.evidence;
        var survivors = new WorldUnitRead(candidate.request.TargetId, pass.context.CountryTag, evidence.expectedSurvivors,
            evidence.tier, evidence.experienceTier, false, false, evidence.morale);
        // Yalnız gözlenen yakın karşı baskı; bilinmeyenler sıfır kuvvet iddiası değildir.
        return CanHoldObserved(owner.armyManager, survivors, local, pressure);
    }
    // Stage 17 de aynı kara tutunma hesabını kullanır; erişim, görüş ve savaş uygunluğu çağıranın sorumluluğudur.
    internal static bool CanHoldObserved(ArmyManager army, WorldUnitRead survivors, WorldLocalDefenseRead local, double pressure)
    {
        if (army == null || !EconomyRules.IsFinite(pressure)) return false;
        double defense = survivors.Amount * (double)army.GetLandDefenseMultiplier(
            new ArmyManager.LandTroopStack(survivors.OwnerTag, survivors.Amount, survivors.Tier,
                survivors.ExperienceTier, survivors.Morale, 0)) * local.TerrainDefense * local.Castle;
        return EconomyRules.IsFinite(defense) && defense >= pressure;
    }
    static bool HasFollowUp(Pass pass, Front front, string target)
    {
        var topology = pass.world.GetTopology(target); if (topology == null) return false;
        foreach (string id in topology.LandNeighbors) if (id != target && pass.world.TryGetProvince(id, out var province)
            && province.ControllerTag == front.enemy && !front.hostile.Contains(id)) return true;
        return false;
    }
    int DefenseGap(Pass pass, WorldUnitRead unit)
    {
        if (!pass.provinces.TryGetValue(unit.ProvinceId, out var province) || province.Unmet <= 0
            || !pass.world.TryGetLocalDefense(unit.ProvinceId, out var local)) return 0;
        // Gelen kuvvet önce mevcut fiziksel savunma açığını kapatır. Yeni asker
        // morali mevcut WorldUnitRead varsayılanı ile aynı 75'tir; daha iyisi varsayılmaz.
        var conservative = new WorldUnitRead(unit.ProvinceId, unit.OwnerTag, unit.Amount, unit.Tier,
            unit.ExperienceTier, false, false, Math.Min(unit.Morale, 75f));
        double perUnit = BotProvinceDefenseEvaluator.ReinforcementStrengthPerUnit(owner.armyManager, conservative,
            local, province.Threats, province.ProvinceId) * owner.armyManager.FreshRecruitDefensePerStrength * local.TerrainDefense * local.Castle;
        return perUnit > 0 ? (int)Math.Min(int.MaxValue, Math.Ceiling(province.Unmet / perUnit)) : int.MaxValue;
    }
    int Free(Pass pass, WorldUnitRead unit, string targetId = null)
    {
        if (string.IsNullOrEmpty(targetId) && pass.free.TryGetValue((unit.ProvinceId, unit.Tier, unit.ExperienceTier), out int cached)) return cached;
        if (!pass.provinces.TryGetValue(unit.ProvinceId, out var province) || province.Turn != pass.context.Turn
            || province.WorldSessionId != pass.world.SessionId || (province.Roles & BotProvinceRole.ActiveRebellion) != 0) return 0;
        var force = new BotForceRequirement { provinceId = unit.ProvinceId, tier = unit.Tier, experienceTier = unit.ExperienceTier };
        if (!string.IsNullOrEmpty(targetId))
        {
            int protectedQuantity = BotProvinceDefenseEvaluator.ProtectionExcludingTarget(owner, pass.world, province, unit, targetId);
            return pass.context.Commitments.InspectProvinceForce(force, out int unassigned, out _).Success
                ? Math.Max(0, unassigned - protectedQuantity) : 0;
        }
        int free = pass.context.Commitments.InspectForce(force, out int available).Success ? Math.Min(available, province.ReleasableQuantity) : 0;
        pass.free[(unit.ProvinceId, unit.Tier, unit.ExperienceTier)] = free; return free;
    }
    List<WorldUnitRead> Donors(Pass pass, WorldUnitRead staging)
    {
        var key = (staging.Tier, staging.ExperienceTier, staging.Morale);
        if (!pass.donors.TryGetValue(key, out var eligible))
        {
            eligible = new List<WorldUnitRead>();
            foreach (var unit in pass.profiles)
                if (unit.Tier == staging.Tier && unit.ExperienceTier == staging.ExperienceTier
                    && !OwnsSource(pass.context.CountryTag, unit.ProvinceId) && Free(pass, unit) > 0) eligible.Add(unit);
            eligible.Sort((a, b) => { int n = b.Amount.CompareTo(a.Amount); return n != 0 ? n : string.CompareOrdinal(a.ProvinceId, b.ProvinceId); });
            pass.donors[key] = eligible;
        }
        var donors = new List<WorldUnitRead>();
        foreach (var unit in eligible) if (unit.ProvinceId != staging.ProvinceId && !OwnsSource(pass.context.CountryTag, unit.ProvinceId))
            donors.Add(unit);
        return donors;
    }
    int Incoming(Pass pass, WorldUnitRead staging)
    {
        long incoming = 0;
        foreach (var order in pass.pending) if (!order.IsRoute && order.NextProvinceId == staging.ProvinceId
            && (order.Kind == ArmyActionKind.LandMovement || order.Kind == ArmyActionKind.Merge || order.Kind == ArmyActionKind.SplitMovement)
            && order.Tier == staging.Tier && order.ExperienceTier == staging.ExperienceTier)
            incoming += order.Amount;
        return (int)Math.Min(int.MaxValue, incoming);
    }
    bool ContinueChildren(Pass pass, BotPlanMemory parent)
    {
        bool active = false;
        foreach (var child in pass.context.Memory.ReadPlans())
        {
            if (child.parentId != parent.id || child.landMovement == null || BotMemoryStore.Terminal(child.status)) continue;
            active = true;
            if (child.landMovement.stepStatus == BotLandStepStatus.Pending) continue;
            movements.ProcessOperationMovement(pass.context, parent.id, child, null, null, 0, child.landMovement.purposeCode);
            if (child.landMovement.lastProgressTurn > parent.frontOperation.lastProgressTurn)
                parent.frontOperation.lastProgressTurn = child.landMovement.lastProgressTurn;
        }
        return active;
    }
    void Hold(Pass pass, BotPlanMemory plan, WorldUnitRead unit)
    {
        var data = plan.frontOperation; int amount = Math.Min(data.quantity, Free(pass, unit, data.targetId));
        if (amount > 0)
        {
            if (pass.provinces.TryGetValue(unit.ProvinceId, out var province))
            {
                int protectedQuantity = BotProvinceDefenseEvaluator.ProtectionExcludingTarget(owner, pass.world, province, unit, data.targetId);
                var protectionScope = new BotForceRequirement { provinceId = unit.ProvinceId, tier = unit.Tier, experienceTier = unit.ExperienceTier };
                if (pass.context.Commitments.InspectProvinceForce(protectionScope, out int unassigned, out _).Success)
                {
                    protectionScope.quantity = Math.Min(unassigned, Math.Max(0, protectedQuantity));
                    pass.context.Commitments.UpdateProvinceProtection(unit.ProvinceId, protectionScope);
                }
            }
            var key = pass.context.Commitments.CreateIdentity();
            var held = pass.context.Commitments.Acquire(key, new BotCommitmentRequest { planId = plan.id,
                kind = BotCommitmentKind.Action, lifetime = BotCommitmentLifetime.Persistent, priority = BotCommitmentPriority.Normal,
                purposeCode = BotFrontPolicy.Category, reasonCode = "front_wait_arrival",
                forces = new List<BotForceRequirement> { new BotForceRequirement { provinceId = unit.ProvinceId,
                    quantity = amount, tier = unit.Tier, experienceTier = unit.ExperienceTier } } });
            if (held.Success) data.commitmentId = key.Id;
        }
        Save(pass.context, plan);
    }
    void Recover(Pass pass, BotPlanMemory plan, bool blockTarget = true)
    {
        var data = plan.frontOperation;
        if (blockTarget) { data.failedTargetId = data.targetId; data.failedEvidence = data.objectiveEvidence; } CancelChildren(pass.context, plan.id);
        Release(pass.context, data.commitmentId, plan.id); data.commitmentId = 0; data.productionDeficit = 0;
        Record(pass.context, plan, "front_abandoned");
        // An expired gathering intention is not evidence that a frontline army must retreat.
        if (!data.hasActualCombat || data.actualVictory) { Reset(pass, plan, "front_abandoned"); return; }
        var unit = pass.profiles.Find(candidate => candidate.ProvinceId == data.stagingId
            && candidate.Tier == data.tier && candidate.ExperienceTier == data.experienceTier);
        if (unit.Amount > 0 && Free(pass, unit) >= BotLandAttackPolicy.MinimumSurvivors)
        {
            var topology = pass.world.GetTopology(unit.ProvinceId);
            if (topology != null) foreach (string destination in topology.LandNeighbors)
            {
                if (!pass.provinces.TryGetValue(destination, out var target) || target.Threats.Count > 0
                    || OwnsSource(pass.context.CountryTag, destination)) continue;
                long child = movements.ProcessOperationMovement(pass.context, plan.id, null, unit.ProvinceId, destination,
                    Math.Min(data.quantity, Free(pass, unit)), BotFrontPolicy.Recover, unit);
                if (child == 0) continue;
                data.purpose = BotFrontPurpose.Withdraw; data.phase = BotFrontPhase.Recovering;
                data.lastProgressTurn = pass.context.Turn; Save(pass.context, plan); Record(pass.context, plan, "front_recovery"); return;
            }
        }
        Reset(pass, plan, "front_abandoned");
    }
    void Reset(Pass pass, BotPlanMemory plan, string reason)
    {
        var data = plan.frontOperation; CancelChildren(pass.context, plan.id); Release(pass.context, data.commitmentId, plan.id);
        data.commitmentId = 0; data.productionDeficit = 0; data.quantity = 0; data.targetId = null; data.stagingId = null;
        data.assignedQuantity = data.presentQuantity = data.incomingQuantity = data.earliestArrivalPasses = data.unverifiedMobileQuantity = data.defenseGapQuantity = 0;
        data.actualLosses = data.actualSurvivors = data.expectedLosses = data.expectedSurvivors = 0;
        data.opportunityScore = 0; data.hasActualCombat = data.actualVictory = false;
        data.orderId = 0; data.result = BotResolutionState.None; data.phase = BotFrontPhase.Assess;
        data.purpose = BotFrontPurpose.Hold; data.followUps = 0; data.cooldownUntil = pass.context.Turn + BotFrontPolicy.CooldownTurns;
        Save(pass.context, plan); RecordChanged(pass.context, plan, reason);
    }
    void Retire(Pass pass, BotPlanMemory plan)
    {
        CancelChildren(pass.context, plan.id); Release(pass.context, plan.frontOperation.commitmentId, plan.id);
        var data = plan.frontOperation;
        bool complete = data.phase == BotFrontPhase.Outcome && data.result == BotResolutionState.Applied
            && (!data.hasActualCombat || data.actualVictory) && pass.world.TryGetProvince(data.targetId, out var target)
            && target.ControllerTag == pass.context.CountryTag;
        if (complete) Record(pass.context, plan, "front_success");
        Record(pass.context, plan, "front_closed"); pass.context.Memory.SetPlanStatus(plan.id,
            complete ? BotPlanStatus.Completed : BotPlanStatus.Cancelled, "front_closed");
    }
    void CancelChildren(BotCountryTurnContext context, long parentId)
    {
        foreach (var child in context.Memory.ReadPlans()) if (child.parentId == parentId && child.landMovement != null && !BotMemoryStore.Terminal(child.status))
        { Release(context, child.landMovement.commitmentId, child.id); context.Memory.SetPlanStatus(child.id, BotPlanStatus.Cancelled, "front_abandoned"); }
    }
    static void Save(BotCountryTurnContext context, BotPlanMemory plan)
    { if (!context.Memory.UpdateFrontOperation(plan.id, plan.frontOperation)) throw new InvalidOperationException("Cephe operasyon niyeti kaydedilemedi."); }
    static void RecordChanged(BotCountryTurnContext context, BotPlanMemory plan, string reason)
    { if (plan.frontOperation.reasonCode != reason) Record(context, plan, reason); }
    static void Record(BotCountryTurnContext context, BotPlanMemory plan, string reason)
    {
        if (plan != null) { plan.frontOperation.reasonCode = reason; Save(context, plan); }
        context.Memory.RecordWait(new BotDecisionInput { CategoryCode = BotFrontPolicy.Category, ActionCode = "front_operation",
            PlanId = plan?.id ?? 0, ReasonCode = reason, SourceId = plan?.frontOperation.stagingId,
            TargetId = plan?.frontOperation.targetId, FrontOperation = plan?.frontOperation,
            ExpectedOutcomeCode = plan?.frontOperation.quantity > 0 ? "bounded_local_projection" : null,
            ExpectedValue = plan?.frontOperation.quantity > 0 ? (double?)plan.frontOperation.opportunityScore : null }, true);
    }
    // Stage 8 yalnız güncel tipli plan açığını tüketir; burada recruiter yoktur.
    internal bool AcceptBeachhead(BotCountryTurnContext context, long jointPlan, string provinceId)
    {
        if (!context.World.TryGetProvince(provinceId, out var province) || province.ControllerTag != context.CountryTag) return false;
        foreach (var plan in context.Memory.ReadPlans()) if (plan.id != jointPlan && !BotMemoryStore.Terminal(plan.status)
            && (plan.joint?.targetId == provinceId || plan.frontOperation?.stagingId == provinceId && plan.frontOperation.orderId > 0)) return false;
        // Joint kapanışı tahsisleri bırakır. Sonraki normal Prepare/Process yeni kara temasını kurar;
        // bu çağrı ikinci saldırı veya aynı tur dairesel planlama başlatmaz.
        return true;
    }

    internal List<BotLandProductionDemand> ProductionDemands(BotCountryTurnContext context)
    {
        var result = new List<BotLandProductionDemand>();
        foreach (var plan in context.Memory.ReadPlans())
        {
            var data = plan.frontOperation;
            if (plan.status != BotPlanStatus.Active || data == null || !Operating(data) || data.productionDeficit <= 0
                || data.experienceTier != 0 || plan.updatedTurn != context.Turn || data.phase != BotFrontPhase.Gathering
                || string.IsNullOrEmpty(data.stagingId) || !context.World.GetRelationship(data.enemyTag).AtWar) continue;
            result.Add(new BotLandProductionDemand { PlanId = plan.id, ProvinceId = data.stagingId, Tier = data.tier,
                Quantity = (int)Math.Min(int.MaxValue, Math.Ceiling(data.productionDeficit / MilitaryTierRules.Strength(data.tier, false))),
                PurposeCode = BotFrontPolicy.Gather, NeededByTurn = (int)Math.Min(int.MaxValue,
                    (long)context.Turn + BotFrontPolicy.WaitingTurns + BotLandMovementPolicy.RouteLocations) });
        }
        return result;
    }
    internal void ProductionAccepted(BotCountryTurnContext context, BotLandProductionDemand demand, int quantity)
    {
        foreach (var plan in context.Memory.ReadPlans()) if (plan.id == demand.PlanId && plan.status == BotPlanStatus.Active && plan.frontOperation != null)
        {
            plan.frontOperation.productionDeficit = Math.Max(0, plan.frontOperation.productionDeficit
                - quantity * (double)MilitaryTierRules.Strength(demand.Tier, false));
            plan.frontOperation.lastProgressTurn = context.Turn; Save(context, plan); return;
        }
    }
    internal List<string> ReadProductionPath(BotCountryTurnContext context, string source, string destination, int tier, long parentId)
        => movements.ReadProductionPath(context, source, destination, tier, parentId);
    internal Dictionary<string, List<string>> ReadRegionalProductionPaths(BotCountryTurnContext context,
        string source, IReadOnlyList<string> destinations, int tier)
        => movements.ReadRegionalProductionPaths(context, source, destinations, tier);
    internal bool TrackProduction(BotCountryTurnContext context, BotLandProductionDemand demand, string source, int quantity, List<string> path)
        => movements.TrackProduction(context, demand, source, quantity, path);
}
