using System;
using System.Collections.Generic;
using DefenseDirty = TurnPerformanceTrace.DefenseDirty;
using DefenseMiss = TurnPerformanceTrace.DefenseMiss;

// Tek sahibi BotTurnLifecycle. Değerlendirme/koruma/talep yayımlar; oyun emri vermez.
internal sealed class BotProvinceDefenseEvaluator
{
    readonly TurnManager owner;
    readonly BotMemoryStore memory;
    readonly BotCommitmentLedger ledger;
    sealed class Node
    {
        internal BotProvinceDefenseAssessment assessment;
        internal readonly HashSet<string> dependencies = new HashSet<string>(StringComparer.Ordinal);
        internal readonly HashSet<string> relatedCountries = new HashSet<string>(StringComparer.Ordinal);
        internal bool dirty = true;
        internal DefenseDirty diagnosticDirty = DefenseDirty.NewProvince;
        internal string diagnosticDirtyPhase, diagnosticDirtyCountry;
    }
    sealed class Country
    {
        internal Guid session;
        internal string capital;
        internal BotCountryDefenseAssessment result;
        internal long ledgerVersion;
        internal BotStrategicPosture posture;
        internal readonly SortedDictionary<string, Node> nodes = new SortedDictionary<string, Node>(StringComparer.Ordinal);
    }
    sealed class Pass
    {
        internal IWorldReadView world;
        internal string tag;
        internal BotStrategicPosture posture;
        internal readonly Dictionary<string, WorldUnitObservation> observations = new Dictionary<string, WorldUnitObservation>(StringComparer.Ordinal);
        internal readonly Dictionary<string, int> outgoing = new Dictionary<string, int>(StringComparer.Ordinal);
        internal readonly Dictionary<(string province, int tier, int rank), int> outgoingProfiles = new Dictionary<(string, int, int), int>();
        internal readonly Dictionary<string, int> incoming = new Dictionary<string, int>(StringComparer.Ordinal);
        internal readonly Dictionary<string, List<WorldPendingMovement>> incomingOrders = new Dictionary<string, List<WorldPendingMovement>>(StringComparer.Ordinal);
        internal readonly List<WorldPendingProduction> production = new List<WorldPendingProduction>();
        internal readonly Dictionary<string, BotProvinceDefenseAssessment> previous = new Dictionary<string, BotProvinceDefenseAssessment>(StringComparer.Ordinal);
    }
    readonly Dictionary<string, Country> countries = new Dictionary<string, Country>(StringComparer.Ordinal);
    readonly Dictionary<string, HashSet<Node>> watchers = new Dictionary<string, HashSet<Node>>(StringComparer.Ordinal);
    readonly Dictionary<string, HashSet<Node>> relationshipWatchers = new Dictionary<string, HashSet<Node>>(StringComparer.Ordinal);
    bool attached, assessing;
    Build buildings;
    internal BotProvinceDefenseEvaluator(TurnManager owner, BotMemoryStore memory, BotCommitmentLedger ledger)
    { this.owner = owner; this.memory = memory; this.ledger = ledger; }
    void Attach()
    {
        if (attached) return;
        FinanceWorldRevision.ProvinceStateChanged += Changed;
        FinanceWorldRevision.ProvinceTerritoryChanged += TerritoryChanged;
        DiplomacyManager.OnGlobalDiplomaticEvent += DiplomaticChanged;
        WarManager.OnWarStateChanged += RelationshipChanged;
        buildings = Build.Instance;
        if (buildings != null) buildings.ProvinceChanged += BuildingChanged;
        attached = true;
    }
    internal void Detach()
    {
        if (attached)
        {
            FinanceWorldRevision.ProvinceStateChanged -= Changed;
            FinanceWorldRevision.ProvinceTerritoryChanged -= TerritoryChanged;
            DiplomacyManager.OnGlobalDiplomaticEvent -= DiplomaticChanged;
            WarManager.OnWarStateChanged -= RelationshipChanged;
            if (buildings != null) buildings.ProvinceChanged -= BuildingChanged;
        }
        foreach (string tag in countries.Keys) ledger.ReleaseProvinceProtections(tag);
        countries.Clear(); watchers.Clear(); relationshipWatchers.Clear(); attached = false; buildings = null;
    }
    void MarkDirty(Node node, DefenseDirty cause)
    {
        node.dirty = true;
        node.diagnosticDirty |= cause;
        node.diagnosticDirtyPhase = owner != null ? owner.Performance.BotPhase : null;
        node.diagnosticDirtyCountry = owner != null ? owner.Performance.BotCountry : null;
    }
    void Changed(string id) => Changed(id, id == null ? DefenseDirty.AllProvinceState : DefenseDirty.ProvinceState);
    void Changed(string id, DefenseDirty cause)
    {
        if (id == null) { foreach (var country in countries.Values) foreach (var node in country.nodes.Values) MarkDirty(node, cause); return; }
        if (watchers.TryGetValue(id, out var nodes)) foreach (var node in nodes) MarkDirty(node, cause);
    }
    void DiplomaticChanged(DiplomacyManager.DiplomaticEvent change) => RelationshipChanged(change.actorTag, change.targetTag);
    void TerritoryChanged(string id) => BuildingChanged(id, DefenseDirty.Territory);
    void BuildingChanged(string id) => BuildingChanged(id, DefenseDirty.Building);
    void BuildingChanged(string id, DefenseDirty cause)
    {
        Changed(id, cause);
        // Kule/fener görüşü yerel tehdidin dışından açılabilir. Bu seyrek olayda ilgili kontrol ülkesinin görüş bağımlılıkları yenilenir.
        foreach (var country in countries.Values) if (id == null || country.nodes.ContainsKey(id))
            foreach (var node in country.nodes.Values) MarkDirty(node, cause);
    }
    void RelationshipChanged(string first, string second)
    {
        if (first != null && relationshipWatchers.TryGetValue(first, out var firstNodes)) foreach (var node in firstNodes) MarkDirty(node, DefenseDirty.Relationship);
        if (second != null && relationshipWatchers.TryGetValue(second, out var secondNodes)) foreach (var node in secondNodes) MarkDirty(node, DefenseDirty.Relationship);
    }
    void Unwatch(Node node)
    {
        foreach (string id in node.dependencies) if (watchers.TryGetValue(id, out var nodes))
        { nodes.Remove(node); if (nodes.Count == 0) watchers.Remove(id); }
        foreach (string tag in node.relatedCountries) if (relationshipWatchers.TryGetValue(tag, out var nodes))
        { nodes.Remove(node); if (nodes.Count == 0) relationshipWatchers.Remove(tag); }
        node.dependencies.Clear(); node.relatedCountries.Clear();
    }
    void Relate(Node node, string tag)
    {
        if (string.IsNullOrEmpty(tag) || !node.relatedCountries.Add(tag)) return;
        if (!relationshipWatchers.TryGetValue(tag, out var nodes)) relationshipWatchers.Add(tag, nodes = new HashSet<Node>());
        nodes.Add(node);
    }
    void Watch(Node node, string id)
    {
        if (!node.dependencies.Add(id)) return;
        if (!watchers.TryGetValue(id, out var nodes)) watchers.Add(id, nodes = new HashSet<Node>());
        nodes.Add(node);
    }
    internal void PruneEligibility(string onlyCountry = null)
    {
        var manager = CountryManager.Instance;
        var tags = onlyCountry == null ? new List<string>(countries.Keys) : new List<string> { onlyCountry };
        foreach (string tag in tags)
            if (manager == null || manager.countries == null || manager.PlayerTag == tag || !manager.countries.TryGetValue(tag, out var data) || data == null
                || owner.economyManager == null || owner.economyManager.GetOwnedProvinceCount(tag) == 0) RemoveCountry(tag);
    }
    void RemoveCountry(string tag)
    {
        ledger.ReleaseProvinceProtections(tag);
        if (!countries.TryGetValue(tag, out var country)) return;
        foreach (var node in country.nodes.Values) Unwatch(node);
        countries.Remove(tag);
    }
    internal BotCountryDefenseAssessment Assess(string tag, BotStrategicAssessment strategy, bool recordChanges = true, string diagnosticCaller = "diğer")
    {
        var trace = owner != null ? owner.Performance : null;
        using var timing = trace?.Measure("BotProvinceDefenseEvaluator.Assess", tag);
        bool tracking = trace != null && trace.IsActive;
        var diagnostic = new TurnPerformanceTrace.DefenseSample { country = tag, caller = diagnosticCaller,
            started = tracking ? System.Diagnostics.Stopwatch.GetTimestamp() : 0 };
        if (assessing || owner == null || owner.armyManager == null || !owner.WorldRead.IsReady || ledger.IsExecuting)
        { if (tracking) trace.RecordDefense(diagnostic); return null; }
        assessing = true;
        try
        {
            Attach();
            var world = owner.WorldRead.CreateView(tag, () => owner.WorldRead.IsReady && !ledger.IsExecuting);
            if (!world.TryGetCountry(tag, out var identity) || !identity.IsActive || identity.IsHuman)
            { RemoveCountry(tag); return null; }
            bool hasCountry = countries.TryGetValue(tag, out var country);
            if (tracking)
            {
                var previous = country?.result;
                diagnostic.oldWorld = previous?.Version ?? -1; diagnostic.world = world.Version;
                diagnostic.oldTurn = previous?.Turn ?? -1; diagnostic.turn = world.Turn;
                diagnostic.oldLedger = country?.ledgerVersion ?? -1; diagnostic.ledger = ledger.AvailabilityVersion;
                diagnostic.oldPosture = country?.posture ?? BotStrategicPosture.Unassessed;
                diagnostic.posture = strategy?.Posture ?? BotStrategicPosture.Unassessed;
                if (previous == null) diagnostic.miss |= DefenseMiss.FirstResult;
                if (hasCountry && country.session != world.SessionId) diagnostic.miss |= DefenseMiss.Session;
                if (previous != null)
                {
                    if (previous.Version != diagnostic.world) diagnostic.miss |= DefenseMiss.WorldVersion;
                    if (previous.Turn != diagnostic.turn) diagnostic.miss |= DefenseMiss.Turn;
                    if (country.ledgerVersion != diagnostic.ledger) diagnostic.miss |= DefenseMiss.LedgerVersion;
                    if (country.posture != diagnostic.posture) diagnostic.miss |= DefenseMiss.Posture;
                }
            }
            if (!hasCountry || country.session != world.SessionId)
            { RemoveCountry(tag); countries[tag] = country = new Country { session = world.SessionId }; }
            if (country.capital != identity.CapitalProvinceId)
            { foreach (var node in country.nodes.Values) MarkDirty(node, DefenseDirty.Capital); country.capital = identity.CapitalProvinceId; }
            if (country.result != null && country.result.Version == world.Version && country.result.Turn == world.Turn
                && country.ledgerVersion == ledger.AvailabilityVersion && country.posture == (strategy?.Posture ?? BotStrategicPosture.Unassessed))
            {
                bool dirty = false; foreach (var node in country.nodes.Values) dirty |= node.dirty;
                if (!dirty) { diagnostic.hit = diagnostic.completed = true; return country.result; }
            }
            diagnostic.rebuild = true;
            var retained = new HashSet<string>(world.ControlledProvinceIds, StringComparer.Ordinal);
            // Yeni kontrol edilen bir görüş binası önceki watch kümesinde olmayabilir.
            bool territoryChanged = retained.Count != country.nodes.Count;
            if (!territoryChanged) foreach (string id in retained) if (!country.nodes.ContainsKey(id)) { territoryChanged = true; break; }
            if (territoryChanged) foreach (var node in country.nodes.Values) MarkDirty(node, DefenseDirty.ControlledSet);
            foreach (string id in new List<string>(country.nodes.Keys)) if (!retained.Contains(id))
            { Unwatch(country.nodes[id]); country.nodes.Remove(id); }
            ledger.ReleaseProvinceProtections(tag, retained);
            var pass = new Pass { world = world, tag = tag, posture = strategy?.Posture ?? BotStrategicPosture.Unassessed };
            long inputVersion = world.Version;
            var orders = new List<WorldPendingMovement>(); world.CopyPendingMovement(orders);
            foreach (var order in orders)
            {
                if (order.Kind == ArmyActionKind.Bombardment || order.Kind == ArmyActionKind.CoastalDefense) continue;
                AddQuantity(pass.outgoing, order.FromProvinceId, order.Amount);
                var outgoingKey = (order.FromProvinceId, order.Tier, order.ExperienceTier);
                pass.outgoingProfiles.TryGetValue(outgoingKey, out int outgoing);
                pass.outgoingProfiles[outgoingKey] = (int)Math.Min(int.MaxValue, (long)outgoing + order.Amount);
                AddQuantity(pass.incoming, order.NextProvinceId, order.Amount);
                if (!order.IsRoute && (order.Kind == ArmyActionKind.LandMovement
                    || order.Kind == ArmyActionKind.Merge || order.Kind == ArmyActionKind.SplitMovement))
                {
                    if (!pass.incomingOrders.TryGetValue(order.NextProvinceId, out var incomingOrders))
                        pass.incomingOrders.Add(order.NextProvinceId, incomingOrders = new List<WorldPendingMovement>());
                    incomingOrders.Add(order);
                }
            }
            var ids = new List<string>(retained); ids.Sort(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                if (!world.TryGetProvince(id, out var province) || !province.IsLand) continue;
                if (!country.nodes.TryGetValue(id, out var node)) country.nodes.Add(id, node = new Node());
                var previous = node.assessment;
                pass.previous[id] = previous;
                // Sadece gerçek yerel bağımlılık değiştiğinde tehdit/rol komşuluğunu yeniden gez.
                if (node.dirty || previous == null)
                {
                    if (tracking)
                    {
                        diagnostic.miss |= DefenseMiss.DirtyProvince;
                        diagnostic.dirty |= node.diagnosticDirty;
                        if (diagnostic.readProvinces == 0)
                        { diagnostic.dirtyPhase = node.diagnosticDirtyPhase; diagnostic.dirtyCountry = node.diagnosticDirtyCountry; }
                        diagnostic.readProvinces++;
                    }
                    Unwatch(node); node.assessment = ReadProvince(pass, node, province, country.capital); node.dirty = false;
                    node.diagnosticDirty = DefenseDirty.None; node.diagnosticDirtyPhase = node.diagnosticDirtyCountry = null;
                }
                node.assessment = RefreshForces(pass, node.assessment, province);
                if (tracking) diagnostic.refreshedProvinces++;
            }
            // Tek kaynak yalnız tek vilayete aday gösterilir; hiçbir ihtiyaçtan garanti takviye düşülmez.
            AssignConditionalReinforcements(pass, country);
            var provinces = new List<BotProvinceDefenseAssessment>();
            var demands = new List<BotDefenseProductionDemand>();
            var uniqueThreat = new Dictionary<(string, string, bool, bool), double>();
            double localSum = 0, independentMinimum = 0;
            foreach (var node in country.nodes.Values)
            {
                var province = node.assessment; if (province == null) continue;
                pass.previous.TryGetValue(province.ProvinceId, out var previous);
                if (recordChanges) Record(tag, previous, province);
                provinces.Add(province); localSum += province.ProductionNeed;
                if (province.ProductionNeed > 0 || province.TimedReinforcementNeed > 0) demands.Add(new BotDefenseProductionDemand(tag, province));
                if ((province.Roles & BotProvinceRole.Capital) != 0)
                    independentMinimum += Math.Min(BotProvinceDefenseTuning.CapitalMinimumRecruitStrength, province.ProductionNeed);
                foreach (var threat in province.Threats)
                {
                    var key = (threat.Unit.ProvinceId, threat.Unit.OwnerTag, threat.Unit.IsAtSea, threat.Unit.IsTransport);
                    uniqueThreat.TryGetValue(key, out double old); uniqueThreat[key] = Math.Max(old, threat.RequiredRecruitStrength);
                }
            }
            double cap = independentMinimum;
            foreach (double value in uniqueThreat.Values) cap += value;
            if (inputVersion != world.Version) throw new InvalidOperationException("Vilayet savunması değerlendirilirken yetkili dünya değişti; eski sonuç yayımlanmadı.");
            // Yerel üst sınırlar ülke toplamına aynen eklenmez. Her düşman yığını ufukta bir saldırı varsayımıyla bir kez.
            country.result = new BotCountryDefenseAssessment(tag, world.Turn, world.Version, world.SessionId, provinces, demands, Math.Min(localSum, cap));
            country.ledgerVersion = ledger.AvailabilityVersion; country.posture = pass.posture;
            diagnostic.completed = true;
            return country.result;
        }
        finally { assessing = false; if (tracking) trace.RecordDefense(diagnostic); }
    }
    static void AddQuantity(Dictionary<string, int> values, string id, int amount)
    {
        if (id == null || amount <= 0) return;
        values.TryGetValue(id, out int old); values[id] = (int)Math.Min(int.MaxValue, (long)old + amount);
    }
    WorldUnitObservation Observe(Pass pass, Node node, string id)
    {
        Watch(node, id);
        // Aşama 4 yerel görüşü komşudaki kendi birlik/toprağından da açılır.
        // Tehdit ufku büyümez; yalnız bu görüş sağlayıcılarının değişimi izlenir.
        var topology = pass.world.GetTopology(id);
        if (topology != null) foreach (string neighbor in topology.Neighbors) Watch(node, neighbor);
        if (pass.world.TryGetProvince(id, out var province))
        { Relate(node, province.OwnerTag); Relate(node, province.ControllerTag); }
        if (!pass.observations.TryGetValue(id, out var observation)) pass.observations[id] = observation = pass.world.GetUnitsAt(id);
        foreach (var unit in observation.KnownUnits) Relate(node, unit.OwnerTag);
        return observation;
    }
    BotProvinceDefenseAssessment ReadProvince(Pass pass, Node node, WorldProvinceRead province, string capital)
    {
        var world = pass.world; string id = province.Id;
        Watch(node, id); Relate(node, pass.tag); Relate(node, province.OwnerTag);
        var data = new BotDefenseDecisionSummary { legalOwner = province.OwnerTag, controller = province.ControllerTag, roles = BotProvinceRole.Land };
        var threats = new List<BotLocalThreat>();
        var boundaries = new List<BotProvinceBoundary>();
        if (province.OwnerTag != province.ControllerTag) data.roles |= BotProvinceRole.Occupied;
        if (id == capital) data.roles |= BotProvinceRole.Capital;
        else if (province.OwnerTag != pass.tag && pass.world.TryGetCountry(province.OwnerTag, out var legalCountry))
        {
            if (!string.IsNullOrEmpty(legalCountry.CapitalProvinceId)) Watch(node, legalCountry.CapitalProvinceId);
            if (legalCountry.CapitalProvinceId == id) data.roles |= BotProvinceRole.OtherCapital;
        }
        var topology = world.GetTopology(id);
        if (topology?.IsCoastal == true) data.roles |= BotProvinceRole.Coastal;
        foreach (var kind in new[] { BuildingKind.Headquarters, BuildingKind.Port })
            if (world.TryGetBuilding(id, kind, out var building) && building.CompletedLevel > 0)
                data.roles |= kind == BuildingKind.Port ? BotProvinceRole.TransportFacility : BotProvinceRole.ProductionFacility;
        foreach (var border in world.GetBoundaries(id))
        {
            // Yalnız kara sınırı. Deniz komşuluğu aktif kara cephesi değildir.
            if (world.GetTopology(border.NeighborProvinceId)?.IsLand != true) continue;
            Observe(pass, node, border.NeighborProvinceId);
            var relation = world.GetRelationship(border.NeighborControllerTag);
            boundaries.Add(new BotProvinceBoundary(border, relation));
            if (border.DifferentLegalOwner) data.roles |= BotProvinceRole.LegalBoundary;
            if (border.NeighborControllerTag == pass.tag) continue;
            data.roles |= BotProvinceRole.ForeignBoundary;
            if (relation.AtWar)
            {
                data.roles |= BotProvinceRole.ActiveWarContact;
                if (relation.Allied || relation.NonAggression) data.roles |= BotProvinceRole.AgreementWarConflict;
            }
            else
            {
                if (relation.Allied) data.roles |= BotProvinceRole.FriendlyBoundary;
                if (relation.Allied || relation.NonAggression) data.roles |= BotProvinceRole.AgreementProtectedBoundary;
                else data.roles |= BotProvinceRole.PotentialHostileBoundary;
            }
        }
        if ((data.roles & BotProvinceRole.ForeignBoundary) == 0) data.roles |= BotProvinceRole.Interior;
        if (!world.TryGetLocalDefense(id, out var local))
        { data.uncertainty |= BotDefenseUncertainty.InputsUnavailable; return Snapshot(pass, province, data, null, 0, threats, boundaries); }
        data.loyalty = local.Loyalty; data.security = local.Security; data.rebellionRisk = local.RebellionRisk;
        if (local.Rebellion == RebellionState.Unrest) data.roles |= BotProvinceRole.Unrest;
        if (local.Rebellion == RebellionState.Active) data.roles |= BotProvinceRole.ActiveRebellion;
        data.rebelTroops = local.RebelTroops; data.requiresExternalSuppression = local.Rebellion == RebellionState.Active;
        data.maySuppressByLegalOwnership = province.OwnerTag == pass.tag;
        // İsyan burada risk/durumdur: mevcut oyunda yerinde bekleyen asker riski azaltmaz veya isyanı bastırmaz.
        var visitedLand = new HashSet<(string, string, int, int)>();
        ReadLandThreat(pass, node, province, id, null, local, data, threats, visitedLand);
        if (topology != null) foreach (string neighbor in topology.LandNeighbors)
            ReadLandThreat(pass, node, province, neighbor, null, local, data, threats, visitedLand);
        if (topology?.IsCoastal == true) ReadCoastalThreat(pass, node, province, topology, local, data, threats);
        double land = 0, bombardment = 0;
        var landGroups = new Dictionary<(string, string), double>();
        foreach (var threat in threats)
        {
            if (threat.MinimumApproachPasses > 1) continue;
            if (threat.Bombardment) bombardment += threat.RequiredRecruitStrength;
            else
            {
                var key = (threat.Unit.ProvinceId, threat.Unit.OwnerTag);
                landGroups.TryGetValue(key, out double total); landGroups[key] = total + threat.RequiredRecruitStrength;
            }
        }
        foreach (double total in landGroups.Values) land = Math.Max(land, total);
        // Aynı garnizon kara/çıkarma ve bombardıman alternatiflerini karşılar; iki savunma ihtiyacı eklenmez.
        double required = Math.Max(land, bombardment);
        if ((data.roles & BotProvinceRole.Capital) != 0) required = Math.Max(required, BotProvinceDefenseTuning.CapitalMinimumRecruitStrength);
        data.required = required * FreshDefense(local); data.threatCount = threats.Count;
        if (threats.Count > 0)
        {
            var main = threats[0]; foreach (var threat in threats) if (threat.RequiredRecruitStrength > main.RequiredRecruitStrength) main = threat;
            data.mainThreatSource = main.Unit.ProvinceId; data.mainThreatOwner = main.Unit.OwnerTag;
            data.uncertainty |= BotDefenseUncertainty.EnemyAvailabilityUnknown;
        }
        return Snapshot(pass, province, data, null, 0, threats, boundaries);
    }
    void ReadLandThreat(Pass pass, Node node, WorldProvinceRead target, string source, string via,
        WorldLocalDefenseRead local, BotDefenseDecisionSummary data, List<BotLocalThreat> threats,
        HashSet<(string, string, int, int)> visited)
    {
        var observation = Observe(pass, node, source);
        if (!observation.IsComplete) data.uncertainty |= BotDefenseUncertainty.IncompleteObservation;
        foreach (var unit in observation.KnownUnits)
        {
            if (unit.IsAtSea || unit.OwnerTag == pass.tag || !pass.world.GetRelationship(unit.OwnerTag).AtWar) continue;
            var key = (unit.ProvinceId, unit.OwnerTag, unit.Tier, unit.ExperienceTier);
            if (visited.Contains(key)) continue;
            bool? approach = source == target.Id ? true : pass.world.CanApproach(unit, target.Id, viaId: via);
            if (approach == false) continue;
            if (!approach.HasValue) data.uncertainty |= BotDefenseUncertainty.ApproachUnknown;
            double power = unit.Amount * (double)owner.armyManager.GetLandAttackMultiplier(Stack(unit)) * local.TerrainAttack;
            threats.Add(new BotLocalThreat(unit, power * BotProvinceDefenseTuning.ThreatMargin / FreshDefense(local),
                false, false, source != target.Id && approach == true, source == target.Id ? 0 : via == null ? 1 : 2));
            visited.Add(key);
        }
    }
    void ReadCoastalThreat(Pass pass, Node node, WorldProvinceRead target, WorldProvinceTopology topology,
        WorldLocalDefenseRead local, BotDefenseDecisionSummary data, List<BotLocalThreat> threats)
    {
        var distance = new Dictionary<string, int>(); var queue = new Queue<string>();
        foreach (string sea in topology.SeaNeighbors) { distance[sea] = 1; queue.Enqueue(sea); }
        while (queue.Count > 0)
        {
            string sea = queue.Dequeue(); int range = distance[sea];
            var observation = Observe(pass, node, sea);
            if (!observation.IsComplete) data.uncertainty |= BotDefenseUncertainty.NavalHorizonIncomplete;
            foreach (var unit in observation.KnownUnits)
            {
                if (!unit.IsAtSea || unit.OwnerTag == pass.tag || !pass.world.GetRelationship(unit.OwnerTag).AtWar) continue;
                bool? approach;
                if (unit.IsTransport)
                {
                    if (range != 1) continue;
                    approach = pass.world.CanApproach(unit, target.Id);
                }
                else
                {
                    if (range > MilitaryTierRules.ShipRange(unit.Tier)) continue;
                    // WorldRead aynı görünür filo için ortak, gözlenen ara denizli BFS'i bir kez önbellekler.
                    approach = pass.world.CanApproach(unit, target.Id);
                }
                if (approach == false) continue;
                if (!approach.HasValue) data.uncertainty |= BotDefenseUncertainty.ApproachUnknown;
                double required;
                if (unit.IsTransport)
                    required = unit.Amount * (double)owner.armyManager.GetLandAttackMultiplier(Stack(unit))
                        * CombatRules.NavalLandingAttackModifier * local.TerrainAttack / FreshDefense(local);
                else
                    required = unit.Amount * (double)MilitaryTierRules.Strength(unit.Tier, true)
                        * ArmyExperienceRules.CombatMultiplier(unit.ExperienceTier)
                        / ArmyManager.ReadCoastalDefensePerUnit(1, 0, target.Id);
                threats.Add(new BotLocalThreat(unit, required * BotProvinceDefenseTuning.ThreatMargin, !unit.IsTransport, unit.IsTransport, approach == true));
            }
            if (range >= BotProvinceDefenseTuning.NavalObservationHorizon) continue;
            var seaTopology = pass.world.GetTopology(sea); if (seaTopology == null) continue;
            foreach (string next in seaTopology.SeaNeighbors) if (!distance.ContainsKey(next))
            { distance[next] = range + 1; queue.Enqueue(next); }
        }
    }
    static ArmyManager.LandTroopStack Stack(WorldUnitRead unit)
        => new ArmyManager.LandTroopStack(unit.OwnerTag, unit.Amount, unit.Tier, unit.ExperienceTier, unit.Morale);
    double FreshDefense(WorldLocalDefenseRead local)
        => owner.armyManager.FreshRecruitDefensePerStrength * (double)local.TerrainDefense * local.Castle;
    BotProvinceDefenseAssessment Snapshot(Pass pass, WorldProvinceRead province, BotDefenseDecisionSummary data,
        WorldUnitRead? own, double pending, List<BotLocalThreat> threats, IReadOnlyList<BotProvinceBoundary> boundaries)
        => new BotProvinceDefenseAssessment(province.Id, pass.world.Turn, pass.world.Version, pass.world.SessionId, data,
            province.OwnerTag == pass.tag && province.ControllerTag == pass.tag && (data.roles & BotProvinceRole.ActiveRebellion) == 0,
            own, pending, threats, boundaries: boundaries);
    BotProvinceDefenseAssessment RefreshForces(Pass pass, BotProvinceDefenseAssessment previous, WorldProvinceRead province)
    {
        var data = previous.Summary; data.protectedQuantity = data.releasableQuantity = data.assignedQuantity = 0;
        data.unavailableQuantity = 0; data.posture = pass.posture;
        data.reinforcementSourceId = null; data.reinforcementQuantity = data.minimumReinforcementPasses = 0;
        data.quantity = data.tier = data.experienceTier = 0; data.available = 0;
        data.pendingQuantity = data.minimumProductionPasses = 0;
        data.acceptedIncomingRecruitStrength = data.timelyPendingRecruitStrength = data.timedReinforcementNeed = 0;
        data.uncertainty &= ~(BotDefenseUncertainty.AssignmentConflict | BotDefenseUncertainty.PendingArrivalUnknown
            | BotDefenseUncertainty.ProductionCompletionConditional | BotDefenseUncertainty.ReinforcementConditional);
        pass.outgoing.TryGetValue(province.Id, out data.outgoing); pass.incoming.TryGetValue(province.Id, out data.incoming);
        if (data.outgoing > 0 || data.incoming > 0) data.uncertainty |= BotDefenseUncertainty.PendingArrivalUnknown;
        var ownUnits = new List<WorldUnitRead>();
        foreach (var resident in pass.world.GetUnitsAt(province.Id).KnownUnits)
            if (!resident.IsAtSea && resident.OwnerTag == pass.tag && resident.Amount > 0) ownUnits.Add(resident);
        WorldUnitRead unit = ownUnits.Count > 0 ? ownUnits[0] : default;
        bool hasLocal = pass.world.TryGetLocalDefense(province.Id, out var local);
        if (!hasLocal) data.uncertainty |= BotDefenseUncertainty.InputsUnavailable;
        double fresh = hasLocal ? FreshDefense(local) : 1;
        double remainingProtection = data.required;
        var protections = new List<BotForceRequirement>();
        foreach (var resident in ownUnits)
        {
            data.quantity = (int)Math.Min(int.MaxValue, (long)data.quantity + resident.Amount);
            if (resident.Tier == unit.Tier && resident.ExperienceTier == unit.ExperienceTier)
            { data.tier = resident.Tier; data.experienceTier = resident.ExperienceTier; }
            pass.outgoingProfiles.TryGetValue((province.Id, resident.Tier, resident.ExperienceTier), out int outgoing);
            // Legacy orders without a profile use the primary group.
            if (resident.Tier == unit.Tier && resident.ExperienceTier == unit.ExperienceTier)
            { pass.outgoingProfiles.TryGetValue((province.Id, 0, -1), out int legacy); outgoing += legacy; }
            int retained = Math.Max(0, resident.Amount - outgoing);
            double perUnit = hasLocal ? owner.armyManager.GetLandDefenseMultiplier(Stack(resident)) * (double)local.TerrainDefense * local.Castle : 0;
            if (hasLocal) foreach (var threat in previous.Threats) if (threat.Bombardment)
            {
                double coastal = ArmyManager.ReadCoastalDefensePerUnit(resident.Tier, resident.ExperienceTier, province.Id)
                    * fresh / ArmyManager.ReadCoastalDefensePerUnit(1, 0, province.Id);
                perUnit = Math.Min(perUnit, coastal); break;
            }
            data.available += retained * perUnit;
            var scope = new BotForceRequirement { provinceId = province.Id, tier = resident.Tier, experienceTier = resident.ExperienceTier };
            var availability = ledger.ProvinceDefenseAvailability(pass.tag, scope, out int free, out int assigned);
            data.assignedQuantity = (int)Math.Min(int.MaxValue, (long)data.assignedQuantity + assigned);
            if (!availability.Success) { data.uncertainty |= BotDefenseUncertainty.AssignmentConflict; continue; }
            int desired = perUnit > 0 && (data.uncertainty & BotDefenseUncertainty.InputsUnavailable) == 0
                ? (int)Math.Min(free, Math.Ceiling(Math.Max(0, remainingProtection) / perUnit)) : free;
            scope.quantity = desired; protections.Add(scope);
            remainingProtection = Math.Max(0, remainingProtection - desired * perUnit);
            data.protectedQuantity = (int)Math.Min(int.MaxValue, (long)data.protectedQuantity + desired);
            data.unavailableQuantity = (int)Math.Min(int.MaxValue, (long)data.unavailableQuantity + Math.Max(0, retained - free - assigned));
            int releasable = Math.Max(0, free - desired);
            if ((data.roles & BotProvinceRole.ActiveRebellion) != 0) data.unavailableQuantity = (int)Math.Min(int.MaxValue, (long)data.unavailableQuantity + releasable);
            else data.releasableQuantity = (int)Math.Min(int.MaxValue, (long)data.releasableQuantity + releasable);
        }
        var protectionResult = ledger.ReplaceProvinceProtections(pass.tag, province.Id, protections);
        if (!protectionResult.Success)
        {
            data.uncertainty |= BotDefenseUncertainty.AssignmentConflict;
            data.protectedQuantity = ledger.InspectProvinceProtection(pass.tag, province.Id);
            data.releasableQuantity = 0;
        }
        if (!hasLocal)
        {
            data.unmet = data.required; data.productionNeed = 0;
            return Snapshot(pass, province, data, unit.Amount > 0 ? (WorldUnitRead?)unit : null, 0,
                new List<BotLocalThreat>(previous.Threats), previous.Boundaries);
        }
        data.unmet = Math.Max(0, data.required - data.available);
        double pending = 0; data.pendingQuantity = data.minimumProductionPasses = 0;
        pass.world.CopyPendingProduction(province.Id, pass.production);
        long minimumPasses = 0;
        foreach (var item in pass.production)
        {
            // Tek vilayette FIFO başlığı her üretim fazında bir kez ilerler; önceki işler atlanmaz.
            minimumPasses = Math.Min(int.MaxValue, minimumPasses + Math.Max(1, item.RemainingTurns));
            if (item.IsShip || item.Amount <= 0 || province.OwnerTag != pass.tag) continue;
            if (item.CurrentlyCompatible)
            {
                double contribution = item.Amount * (double)MilitaryTierRules.Strength(item.Tier, false);
                pending += contribution;
                if (minimumPasses <= 1) data.timelyPendingRecruitStrength += contribution;
            }
            data.pendingQuantity = (int)Math.Min(int.MaxValue, (long)data.pendingQuantity + item.Amount);
            if (data.minimumProductionPasses == 0) data.minimumProductionPasses = (int)minimumPasses;
        }
        if (data.pendingQuantity > 0) data.uncertainty |= BotDefenseUncertainty.ProductionCompletionConditional;
        if (pass.incomingOrders.TryGetValue(province.Id, out var accepted)) foreach (var order in accepted)
        {
            WorldUnitRead incomingUnit = default;
            foreach (var resident in pass.world.GetUnitsAt(order.FromProvinceId).KnownUnits)
                if (!resident.IsAtSea && resident.OwnerTag == pass.tag && (order.Tier <= 0 || resident.Tier == order.Tier)
                    && (order.ExperienceTier < 0 || resident.ExperienceTier == order.ExperienceTier)) { incomingUnit = resident; break; }
            if (order.Amount > incomingUnit.Amount
                || !owner.armyManager.CanRedeployLandStep(pass.tag, order.FromProvinceId, order.FromProvinceId, province.Id,
                    incomingUnit.Tier, incomingUnit.ExperienceTier)
                || (data.roles & BotProvinceRole.ActiveRebellion) != 0) continue;
            data.acceptedIncomingRecruitStrength += order.Amount * ReinforcementStrengthPerUnit(owner.armyManager,
                incomingUnit, local, previous.Threats, province.Id);
        }
        data.productionNeed = Math.Max(0, data.unmet / fresh - pending - data.acceptedIncomingRecruitStrength);
        data.timedReinforcementNeed = Math.Max(0, data.unmet / fresh - data.timelyPendingRecruitStrength - data.acceptedIncomingRecruitStrength);
        return Snapshot(pass, province, data, unit.Amount > 0 ? (WorldUnitRead?)unit : null, pending, new List<BotLocalThreat>(previous.Threats), previous.Boundaries);
    }
    void AssignConditionalReinforcements(Pass pass, Country country)
    {
        var resources = ledger.Availability(pass.tag);
        if (resources.Failure != BotCommitmentFailure.None) return;
        var usedSources = new HashSet<string>(StringComparer.Ordinal);
        var targets = new List<Node>(country.nodes.Values);
        targets.Sort((a, b) => { int order = b.assessment.Unmet.CompareTo(a.assessment.Unmet);
            return order != 0 ? order : string.CompareOrdinal(a.assessment.ProvinceId, b.assessment.ProvinceId); });
        foreach (var target in targets)
        {
            var assessment = target.assessment; if (assessment.Unmet <= 0) continue;
            var topology = pass.world.GetTopology(assessment.ProvinceId); if (topology == null) continue;
            foreach (string source in topology.LandNeighbors)
            {
                if (usedSources.Contains(source) || !country.nodes.TryGetValue(source, out var node)
                    || node.assessment.ReleasableQuantity <= 0) continue;
                WorldUnitRead unit = default; int quantity = 0;
                foreach (var resident in pass.world.GetUnitsAt(source).KnownUnits)
                {
                    if (resident.IsAtSea || resident.OwnerTag != pass.tag) continue;
                    var scope = new BotForceRequirement { provinceId = source, tier = resident.Tier, experienceTier = resident.ExperienceTier };
                    if (ledger.ForceAvailability(pass.tag, scope, out int free).Success && free > quantity) { unit = resident; quantity = free; }
                }
                if (quantity <= 0) continue;
                // Aday yalnız mevcut serbest kuvvetten; gerçek quote HP, erişim ve profil uyumunu denetler.
                var quote = pass.world.Evaluate(new ArmyActionRequest(pass.tag, source, assessment.ProvinceId,
                    quantity, unit.Tier, ArmyActionKind.LandMovement, unit.ExperienceTier));
                if (!quote.Legal || quote.Cost.MovementPoints > resources.MovementPoints) continue;
                var summary = assessment.Summary; summary.uncertainty |= BotDefenseUncertainty.ReinforcementConditional;
                summary.reinforcementSourceId = source; summary.reinforcementQuantity = quantity;
                summary.minimumReinforcementPasses = 1;
                target.assessment = new BotProvinceDefenseAssessment(assessment.ProvinceId, assessment.Turn, assessment.Version,
                    assessment.WorldSessionId, summary, assessment.CanRecruitByTerritory, assessment.OwnStack,
                    assessment.PendingRecruitStrength, new List<BotLocalThreat>(assessment.Threats), source, quantity, assessment.Boundaries);
                usedSources.Add(source); break;
            }
        }
    }
    internal static double ReinforcementStrengthPerUnit(ArmyManager army, WorldUnitRead unit, WorldLocalDefenseRead local,
        IReadOnlyList<BotLocalThreat> threats, string targetId)
    {
        double fresh = army.FreshRecruitDefensePerStrength * (double)local.TerrainDefense * local.Castle;
        double defense = army.GetLandDefenseMultiplier(Stack(unit)) * (double)local.TerrainDefense * local.Castle;
        foreach (var threat in threats) if (threat.Bombardment)
        { defense = Math.Min(defense, ArmyManager.ReadCoastalDefensePerUnit(unit.Tier, unit.ExperienceTier, targetId)
            * fresh / ArmyManager.ReadCoastalDefensePerUnit(1, 0, targetId)); break; }
        return defense / fresh;
    }
    internal static int ProtectionExcludingTarget(TurnManager owner, IWorldReadView world, BotProvinceDefenseAssessment province,
        WorldUnitRead unit, string excludedTargetId)
    {
        if (owner?.armyManager == null || world == null || province == null || string.IsNullOrEmpty(excludedTargetId))
            return province?.ProtectedQuantity ?? 0;
        if ((province.Uncertainty & BotDefenseUncertainty.InputsUnavailable) != 0
            || !world.TryGetLocalDefense(province.ProvinceId, out var local)) return province.ProtectedQuantity;
        double fresh = owner.armyManager.FreshRecruitDefensePerStrength * (double)local.TerrainDefense * local.Castle;
        double land = 0, bombardment = 0;
        bool hasBombardment = false;
        bool recapture = world.TryGetProvince(excludedTargetId, out var target) && target.OwnerTag == world.ObserverTag;
        var landGroups = new Dictionary<(string, string), double>();
        var covered = new HashSet<string>(StringComparer.Ordinal);
        var orders = new List<WorldPendingMovement>(); world.CopyPendingMovement(orders);
        foreach (var order in orders) if (!order.IsRoute && order.Kind == ArmyActionKind.LandAttack && order.Amount > 0)
            covered.Add(order.NextProvinceId);
        foreach (var threat in province.Threats)
        {
            // Recapture retains other local threats until resolved; a queued attack is not their defeat.
            // Other offensives keep the existing immediate, capital and naval protection.
            if (threat.Unit.ProvinceId == excludedTargetId || (!recapture && covered.Contains(threat.Unit.ProvinceId))
                || threat.MinimumApproachPasses > 1) continue;
            if (threat.Bombardment) { bombardment += threat.RequiredRecruitStrength; hasBombardment = true; }
            else if (recapture || threat.Unit.ProvinceId == unit.ProvinceId || (province.Roles & BotProvinceRole.Capital) != 0)
            {
                var key = (threat.Unit.ProvinceId, threat.Unit.OwnerTag);
                landGroups.TryGetValue(key, out double total); landGroups[key] = total + threat.RequiredRecruitStrength;
            }
        }
        foreach (double total in landGroups.Values) land = Math.Max(land, total);
        double required = Math.Max(land, bombardment);
        if ((province.Roles & BotProvinceRole.Capital) != 0)
            required = Math.Max(required, BotProvinceDefenseTuning.CapitalMinimumRecruitStrength);
        required *= fresh;
        double perUnit = owner.armyManager.GetLandDefenseMultiplier(Stack(unit)) * (double)local.TerrainDefense * local.Castle;
        if (hasBombardment)
        {
            double coastal = ArmyManager.ReadCoastalDefensePerUnit(unit.Tier, unit.ExperienceTier, province.ProvinceId)
                * fresh / ArmyManager.ReadCoastalDefensePerUnit(1, 0, province.ProvinceId);
            perUnit = Math.Min(perUnit, coastal);
        }
        long outgoing = 0;
        foreach (var order in orders) if (order.FromProvinceId == unit.ProvinceId
            && (order.Tier <= 0 || order.Tier == unit.Tier) && (order.ExperienceTier < 0 || order.ExperienceTier == unit.ExperienceTier)) outgoing += order.Amount;
        int retained = (int)Math.Max(0, unit.Amount - outgoing);
        return perUnit > 0 ? (int)Math.Min(retained, Math.Ceiling(required / perUnit)) : retained;
    }

    internal static double FrontPriority(IWorldReadView world, BotProvinceDefenseAssessment province, double assignedRecruitStrength = 0)
    {
        // AoH2 AI.buildProvinceData / AI_Style.moveAtWar: danger + value, discounted
        // by the army already present, incoming and recruiting at this exact destination.
        double danger = (province.Roles & BotProvinceRole.ActiveWarContact) != 0 ? 450 : 0;
        if ((province.Roles & BotProvinceRole.Capital) != 0) danger += 64;
        if ((province.Roles & BotProvinceRole.Occupied) != 0) danger += 125;
        foreach (var boundary in province.Boundaries)
            if (boundary.ControllerRelationship.AtWar && boundary.Territory.NeighborOwnerTag == world.ObserverTag) danger += 75;
        danger += province.Required;
        double value = 1;
        if (world.TryGetProvince(province.ProvinceId, out var location)) value += Math.Max(0, location.Population ?? 0) / 100000d;
        double covered = province.Available + province.AcceptedIncomingRecruitStrength + province.PendingRecruitStrength + assignedRecruitStrength;
        return (danger + value) / (1 + Math.Max(0, covered));
    }
    void Record(string tag, BotProvinceDefenseAssessment previous, BotProvinceDefenseAssessment current)
    {
        if (current == null) return;
        var data = current.Summary;
        bool material = previous == null ? data.unmet > 0 || data.protectedQuantity > 0
                || (data.roles & (BotProvinceRole.ActiveRebellion | BotProvinceRole.Capital | BotProvinceRole.OtherCapital
                    | BotProvinceRole.Occupied | BotProvinceRole.ActiveWarContact)) != 0
            : previous.Roles != current.Roles || previous.Uncertainty != current.Uncertainty
                || Material(previous.Unmet, current.Unmet) || Material(previous.ProtectedQuantity, current.ProtectedQuantity)
                || Material(previous.ProductionNeed, current.ProductionNeed);
        if (!material) return;
        memory.TryRecord(tag, owner.CurrentTurn, new BotDecisionInput { CategoryCode = "province_defense",
            ActionCode = "assess_province_defense", SourceId = current.ProvinceId,
            ReasonCode = (data.uncertainty & BotDefenseUncertainty.AssignmentConflict) != 0 ? "defense_assignment_conflict"
                : data.productionNeed > 0 ? "defense_local_deficit" : "defense_roles_or_protection_changed", Defense = data },
            BotDecisionChoice.NoAction, null);
    }
    static bool Material(double before, double after) => (before == 0) != (after == 0)
        || Math.Abs(after - before) >= Math.Max(BotProvinceDefenseTuning.MaterialChangeMinimum, Math.Abs(before) * BotProvinceDefenseTuning.MaterialChangeFraction);
}
