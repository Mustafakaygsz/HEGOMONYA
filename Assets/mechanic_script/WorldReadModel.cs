using System;
using System.Collections.Generic;

// Tek sahibi TurnManager. Yetkili nesne/kolleksiyon döndürmez, oyuna komut uygulamaz.
internal sealed class WorldReadModel : IDisposable
{
    sealed class CountryIndex
    {
        internal readonly SortedSet<string> controlled = new SortedSet<string>(StringComparer.Ordinal);
        internal readonly SortedSet<string> coastal = new SortedSet<string>(StringComparer.Ordinal);
        internal readonly SortedSet<string> unitLocations = new SortedSet<string>(StringComparer.Ordinal);
        internal readonly SortedSet<string>[] facilities = CreateFacilities();
        internal IReadOnlyList<string> controlledRead, coastalRead;
        internal IReadOnlyList<WorldUnitRead> unitsRead;
        internal bool quantitiesReady;
        internal bool active;
        internal WorldLevelQuantities land, ships, transported;
        internal readonly IReadOnlyList<string>[] facilityReads = new IReadOnlyList<string>[7];
        static SortedSet<string>[] CreateFacilities()
        {
            var result = new SortedSet<string>[7];
            for (int i = 0; i < result.Length; i++) result[i] = new SortedSet<string>(StringComparer.Ordinal);
            return result;
        }
    }
    TurnManager owner;
    MapManager map;
    EconomyManager economy;
    ArmyManager army;
    CountryManager countries;
    Build buildings;
    readonly List<string> countryTags = new List<string>();
    readonly Dictionary<string, WorldProvinceTopology> topology = new Dictionary<string, WorldProvinceTopology>(StringComparer.Ordinal);
    readonly Dictionary<string, List<string>> inbound = new Dictionary<string, List<string>>(StringComparer.Ordinal);
    readonly Dictionary<string, CountryIndex> indices = new Dictionary<string, CountryIndex>(StringComparer.Ordinal);
    readonly Dictionary<string, (string owner, string controller, int facilities)> territory = new Dictionary<string, (string, string, int)>(StringComparer.Ordinal);
    readonly Dictionary<string, IReadOnlyList<WorldUnitRead>> units = new Dictionary<string, IReadOnlyList<WorldUnitRead>>(StringComparer.Ordinal);
    readonly Dictionary<string, IReadOnlyList<WorldBoundaryRead>> boundaries = new Dictionary<string, IReadOnlyList<WorldBoundaryRead>>(StringComparer.Ordinal);
    readonly HashSet<string> dirtyUnits = new HashSet<string>(StringComparer.Ordinal);
    readonly HashSet<string> dirtyTerritory = new HashSet<string>(StringComparer.Ordinal);
    readonly HashSet<string> dirtyBoundaries = new HashSet<string>(StringComparer.Ordinal);
    readonly List<ArmyManager.LandTroopStack> landBuffer = new List<ArmyManager.LandTroopStack>();
    bool disposed, synchronizing;
    int landProvinceCount, seaProvinceCount, lakeProvinceCount, activeCountryCount;
    internal Guid SessionId { get; } = Guid.NewGuid();
    internal bool IsReady => !disposed && owner != null && owner.isActiveAndEnabled && !owner.IsLoadingGame
        && !owner.IsTransitioning && !owner.HasTurnFailure && !GameplayActionCommands.IsExecuting
        && economy != null && economy.IsWorldInitialized && economy == EconomyManager.Instance
        && army != null && army == ArmyManager.Instance && map != null && map == MapManager.Instance
        && buildings != null && buildings.IsInitialized && buildings == Build.Instance;

    internal static string OwnerReadinessError(TurnManager owner)
    {
        if (owner == null) return "Tur yöneticisi yok.";
        var economy = owner.economyManager;
        var army = owner.armyManager;
        var map = economy != null ? economy.mapManager : null;
        var buildings = Build.Instance;
        if (economy == null || economy != EconomyManager.Instance) return "Yetkili ekonomi yöneticisi hazır değil.";
        if (army == null || army != ArmyManager.Instance) return "Yetkili ordu yöneticisi hazır değil.";
        if (map == null || map != MapManager.Instance) return "Yetkili harita yöneticisi hazır değil.";
        if (CountryManager.Instance == null) return "Ülke yöneticisi hazır değil.";
        if (!economy.IsWorldInitialized) return "Ekonomi dünyası henüz kurulmadı. Play sırasında script derlendiyse Play modunu yeniden başlatın.";
        if (buildings == null || !buildings.IsInitialized) return "Bina sistemi henüz kurulmadı. GameBootstrap ve önceki Build hatalarını kontrol edin.";
        return null;
    }

    internal WorldReadModel(TurnManager owner)
    {
        string readinessError = OwnerReadinessError(owner);
        if (readinessError != null)
            throw new InvalidOperationException("Ortak dünya okumasının yetkili sahipleri henüz hazır değil. " + readinessError);
        this.owner = owner; economy = owner.economyManager; army = owner.armyManager;
        map = economy != null ? economy.mapManager : null;
        countries = CountryManager.Instance; buildings = Build.Instance;
        AdjacencyManager.Instance?.EnsureInitialized();
        // Unity ana iş parçacığı: kurulum sırasında yield/callback yok. Önce abonelik,
        // sonra tek ilk geçiş; başlangıçta oluşabilecek değişiklikler dirty kümelerine alınır.
        FinanceWorldRevision.ProvinceStateChanged += OnProvinceChanged;
        FinanceWorldRevision.ProvinceTerritoryChanged += OnTerritoryChanged;
        EconomyManager.OnTreasuryChanged += OnTreasuryChanged;
        buildings.ProvinceChanged += OnBuildingChanged;
        try
        {
            foreach (var item in countries.GetAllCountries()) if (item.Value != null) countryTags.Add(item.Key);
            countryTags.Sort(StringComparer.Ordinal);
            foreach (string tag in countryTags) RefreshActiveCountry(tag);
            foreach (var province in map.GetAllProvinces())
            {
                if (province == null || string.IsNullOrEmpty(province.id)) continue;
                if (province.IsLand) landProvinceCount++; else if (province.IsSea) seaProvinceCount++; else if (province.IsLake) lakeProvinceCount++;
                IReadOnlyList<string> neighbors;
                if (AdjacencyManager.Instance != null) neighbors = AdjacencyManager.Instance.GetAllNeighborsDeterministicReadOnly(province.id);
                else
                {
                    var ordered = province.neighbors == null ? new List<string>() : new List<string>(province.neighbors);
                    ordered.Sort(StringComparer.Ordinal); neighbors = ordered.AsReadOnly();
                }
                topology.Add(province.id, new WorldProvinceTopology(province, neighbors, map));
            }
            foreach (var item in topology)
            {
                foreach (string next in item.Value.Neighbors)
                {
                    if (!inbound.TryGetValue(next, out var sources)) inbound[next] = sources = new List<string>();
                    sources.Add(item.Key);
                }
                RefreshTerritory(item.Key); RefreshUnits(item.Key); dirtyBoundaries.Add(item.Key);
            }
            Synchronize();
        }
        catch { Dispose(); throw; }
    }

    CountryIndex Index(string tag)
    {
        tag = tag ?? "";
        if (!indices.TryGetValue(tag, out var index)) indices[tag] = index = new CountryIndex();
        return index;
    }
    void RefreshActiveCountry(string tag)
    {
        var index = Index(tag);
        bool active = !string.IsNullOrEmpty(tag) && countries.countries.TryGetValue(tag, out var country)
            && country != null && economy.GetOwnedProvinceCount(tag) > 0;
        if (index.active == active) return;
        index.active = active; activeCountryCount += active ? 1 : -1;
    }
    void OnProvinceChanged(string id) { if (!disposed && topology.ContainsKey(id)) dirtyUnits.Add(id); }
    void OnTreasuryChanged(string tag, float value) { if (!disposed) FinanceWorldRevision.ReadChanged(); }
    void OnBuildingChanged(string id)
    {
        if (disposed) return;
        if (id == null) { foreach (string key in topology.Keys) dirtyTerritory.Add(key); }
        else if (topology.ContainsKey(id)) dirtyTerritory.Add(id);
    }
    void OnTerritoryChanged(string id)
    {
        if (disposed || !topology.ContainsKey(id)) return;
        dirtyTerritory.Add(id); dirtyUnits.Add(id); dirtyBoundaries.Add(id);
        // Ters komşuluk, yönlü bir özel bağlantıda dahi yalnız etkilenen sınırı yeniler.
        if (inbound.TryGetValue(id, out var sources)) foreach (string source in sources) dirtyBoundaries.Add(source);
    }
    // İç yükleme/kapanış sınırı: observer görünümü açılmaz, dünya değiştirilmez.
    internal void GetMemoryCountry(string tag, out bool exists, out bool active, out bool human)
    {
        if (disposed || synchronizing || countries == null || economy == null)
            throw new InvalidOperationException("Plan uzlaştırması için dünya okuması hazır değil.");
        exists = !string.IsNullOrEmpty(tag) && countries.countries.TryGetValue(tag, out var country) && country != null;
        active = exists && economy.GetOwnedProvinceCount(tag) > 0;
        human = exists && tag == countries.PlayerTag;
    }

    internal BotReferenceState ResolveMemoryReference(BotPlanReference reference, string observer)
    {
        if (disposed || synchronizing) throw new InvalidOperationException("Plan referansı yarım dünyada çözülemez.");
        if (reference.kind == BotReferenceKind.Country || reference.kind == BotReferenceKind.Relationship)
        {
            GetMemoryCountry(reference.countryTag, out bool exists, out bool active, out _);
            if (!exists || !active) return BotReferenceState.Missing;
            if (reference.kind == BotReferenceKind.Country) return BotReferenceState.Resolved;
            var relationship = new WorldRelationshipRead(observer, reference.countryTag, DiplomacyManager.Instance);
            bool legal = reference.relationship == BotRelationshipRequirement.War ? relationship.AtWar
                : reference.relationship == BotRelationshipRequirement.Alliance ? relationship.Allied
                : reference.relationship == BotRelationshipRequirement.MilitaryAccess ? relationship.MilitaryAccess
                : reference.relationship == BotRelationshipRequirement.NonAggression ? relationship.NonAggression
                : reference.relationship == BotRelationshipRequirement.Trade && relationship.Trade;
            return legal ? BotReferenceState.Resolved : BotReferenceState.LegallyBlocked;
        }
        if (reference.entityId == null || !topology.ContainsKey(reference.entityId)) return BotReferenceState.Missing;
        if (reference.kind == BotReferenceKind.Province)
        {
            // İsteğe bağlı sahip koşulu: var olan yer değişmez, hukukî bağlam engellenebilir.
            var province = map.GetProvince(reference.entityId);
            return string.IsNullOrEmpty(reference.countryTag) || province?.OwnerTag == reference.countryTag
                ? BotReferenceState.Resolved : BotReferenceState.LegallyBlocked;
        }
        if (reference.state == BotReferenceState.Unresolved) return BotReferenceState.Unresolved;
        if (units.TryGetValue(reference.entityId, out var stacks)) foreach (var stack in stacks)
            if (stack.OwnerTag == observer && stack.Amount > 0 && stack.IsAtSea == reference.atSea) return BotReferenceState.Resolved;
        return BotReferenceState.Unresolved;
    }

    internal void Synchronize()
    {
        if (disposed) throw new ObjectDisposedException(nameof(WorldReadModel));
        if (synchronizing) throw new InvalidOperationException("Dünya okuması yenilenirken tekrar sorgulanamaz.");
        synchronizing = true;
        try
        {
            foreach (string id in dirtyTerritory) RefreshTerritory(id);
            foreach (string id in dirtyUnits) RefreshUnits(id);
            foreach (string id in dirtyBoundaries) RefreshBoundary(id);
            dirtyTerritory.Clear(); dirtyUnits.Clear(); dirtyBoundaries.Clear();
        }
        finally { synchronizing = false; }
    }

    void RefreshTerritory(string id)
    {
        var province = map.GetProvince(id);
        territory.TryGetValue(id, out var old);
        if (old.owner != null) RefreshActiveCountry(old.owner);
        if (province != null) RefreshActiveCountry(province.OwnerTag);
        if (old.owner != null)
        {
            var previous = Index(old.owner); previous.coastal.Remove(id); previous.coastalRead = null;
            for (int kind = 0; kind < 7; kind++)
                if ((old.facilities & (1 << kind)) != 0) { previous.facilities[kind].Remove(id); previous.facilityReads[kind] = null; }
            var controlled = Index(old.controller); controlled.controlled.Remove(id); controlled.controlledRead = null;
        }
        if (province == null || !province.IsLand) { territory.Remove(id); return; }
        var current = Index(province.OwnerTag); var control = Index(province.ControllerTag);
        control.controlled.Add(id); control.controlledRead = null;
        if (topology[id].IsCoastal) { current.coastal.Add(id); current.coastalRead = null; }
        int mask = 0;
        for (int kind = 0; kind < 7; kind++)
            if (buildings.GetLevel(id, (BuildingKind)kind) > 0)
            { mask |= 1 << kind; current.facilities[kind].Add(id); current.facilityReads[kind] = null; }
        territory[id] = (province.OwnerTag ?? "", province.ControllerTag ?? "", mask);
    }

    void RefreshUnits(string id)
    {
        if (units.TryGetValue(id, out var old))
            foreach (var unit in old)
            { var previous = Index(unit.OwnerTag); previous.unitLocations.Remove(id); previous.unitsRead = null; previous.quantitiesReady = false; }
        var province = map.GetProvince(id);
        var result = new List<WorldUnitRead>();
        if (province?.IsLand == true)
        {
            army.GetLandTroopStacks(id, landBuffer);
            foreach (var unit in landBuffer)
                result.Add(new WorldUnitRead(id, unit.OwnerTag, unit.Amount, unit.Tier, unit.ExperienceTier, false, false, unit.Morale));
        }
        else if (province?.IsSea == true)
            foreach (var unit in army.GetSeaTroopStacks(id))
                result.Add(new WorldUnitRead(id, unit.OwnerTag, unit.Amount, unit.Tier, unit.ExperienceTier, true, unit.IsTransport, unit.Morale));
        foreach (var unit in result)
        { var current = Index(unit.OwnerTag); current.unitLocations.Add(id); current.unitsRead = null; current.quantitiesReady = false; }
        if (result.Count == 0) units.Remove(id); else units[id] = result.AsReadOnly();
    }
    void RefreshBoundary(string id)
    {
        var source = map.GetProvince(id); var result = new List<WorldBoundaryRead>();
        if (source != null)
            foreach (string next in topology[id].Neighbors)
            {
                var neighbor = map.GetProvince(next);
                if (neighbor != null && neighbor.IsLand && source.IsLand
                    && (source.OwnerTag != neighbor.OwnerTag || source.ControllerTag != neighbor.ControllerTag))
                    result.Add(new WorldBoundaryRead(source, neighbor));
            }
        boundaries[id] = result.AsReadOnly();
    }

    internal IWorldReadView CreateView(string observer, Func<bool> contextActive) => new ObserverView(this, observer, contextActive);
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        FinanceWorldRevision.ProvinceStateChanged -= OnProvinceChanged;
        FinanceWorldRevision.ProvinceTerritoryChanged -= OnTerritoryChanged;
        EconomyManager.OnTreasuryChanged -= OnTreasuryChanged;
        if (!ReferenceEquals(buildings, null)) buildings.ProvinceChanged -= OnBuildingChanged;
        topology.Clear(); inbound.Clear(); indices.Clear(); territory.Clear(); units.Clear(); boundaries.Clear();
        dirtyUnits.Clear(); dirtyTerritory.Clear(); dirtyBoundaries.Clear(); landBuffer.Clear();
        countryTags.Clear(); owner = null; map = null; economy = null; army = null; countries = null; buildings = null;
    }

    sealed class ObserverView : IWorldReadView
    {
        readonly Dictionary<(string, string, int, int, bool), (long version, Dictionary<string, int> reach, bool complete)> observedMilitaryReach
            = new Dictionary<(string, string, int, int, bool), (long, Dictionary<string, int>, bool)>();
        readonly WorldReadModel world;
        readonly Func<bool> contextActive;
        public string ObserverTag { get; }
        public Guid SessionId => world.SessionId;
        public bool IsReady => world.IsReady && contextActive();
        void RequireReady()
        {
            if (!IsReady) throw new InvalidOperationException("Dünya okuması yalnız hazır oturumun etkin bot fazında kullanılabilir.");
            world.Synchronize();
        }
        internal ObserverView(WorldReadModel world, string observer, Func<bool> active)
        { this.world = world; ObserverTag = observer; contextActive = active; }
        public int Turn { get { RequireReady(); return world.owner.CurrentTurn; } }
        public long Version { get { RequireReady(); return FinanceWorldRevision.ReadValue; } }
        public int ProvinceCount { get { RequireReady(); return world.topology.Count; } }
        public WorldMapSummary GetWorldSummary()
        { RequireReady(); return new WorldMapSummary(world.landProvinceCount, world.seaProvinceCount, world.lakeProvinceCount, world.activeCountryCount); }
        public bool TryGetCountry(string tag, out WorldCountryIdentity country)
        {
            RequireReady(); country = default;
            if (string.IsNullOrEmpty(tag) || !world.countries.GetAllCountries().TryGetValue(tag, out var data) || data == null) return false;
            country = new WorldCountryIdentity(tag, world.countries.GetCapitalProvinceId(tag), tag == world.countries.PlayerTag,
                world.economy.GetOwnedProvinceCount(tag) > 0); return true;
        }
        public bool TryGetProvince(string id, out WorldProvinceRead province)
        {
            RequireReady(); province = default;
            var data = string.IsNullOrEmpty(id) ? null : world.map.GetProvince(id);
            if (data == null) return false;
            bool observed = Observed(data);
            province = new WorldProvinceRead(data, observed, observed ? world.economy.GetProvince(id)?.Population : null); return true;
        }
        bool Observed(ProvinceData data) => WorldVisibility.CanObserveProvince(ObserverTag, data, world.map, world.army, world.buildings);
        public WorldProvinceTopology GetTopology(string id)
        { RequireReady(); return id != null && world.topology.TryGetValue(id, out var result) ? result : null; }
        public IReadOnlyList<string> OwnedProvinceIds { get { RequireReady(); return world.economy.GetOwnedProvinceIdsReadOnly(ObserverTag); } }
        CountryIndex OwnIndex => world.Index(ObserverTag);
        public IReadOnlyList<string> ControlledProvinceIds
        { get { RequireReady(); var own = OwnIndex; return own.controlledRead ?? (own.controlledRead = new List<string>(own.controlled).AsReadOnly()); } }
        public IReadOnlyList<string> CoastalProvinceIds
        { get { RequireReady(); var own = OwnIndex; return own.coastalRead ?? (own.coastalRead = new List<string>(own.coastal).AsReadOnly()); } }
        public IReadOnlyList<string> GetFacilityProvinceIds(BuildingKind kind)
        {
            RequireReady(); int key = (int)kind; if (key < 0 || key >= 7) return Array.Empty<string>();
            var own = OwnIndex; return own.facilityReads[key] ?? (own.facilityReads[key] = new List<string>(own.facilities[key]).AsReadOnly());
        }
        public IReadOnlyList<WorldBoundaryRead> GetBoundaries(string provinceId)
        { RequireReady(); return provinceId != null && world.boundaries.TryGetValue(provinceId, out var result) ? result : Array.Empty<WorldBoundaryRead>(); }
        public WorldUnitObservation GetUnitsAt(string provinceId)
        {
            RequireReady(); var data = provinceId == null ? null : world.map.GetProvince(provinceId);
            if (data == null) return new WorldUnitObservation(false, Array.Empty<WorldUnitRead>());
            bool complete = WorldVisibility.CanObserveAllUnits(ObserverTag, data, world.map, world.army, world.buildings);
            if (!world.units.TryGetValue(provinceId, out var all)) return new WorldUnitObservation(complete, Array.Empty<WorldUnitRead>());
            // Hiç gizli yığın yoksa mevcut korumalı koleksiyon doğrudan yeniden kullanılır.
            List<WorldUnitRead> visible = null;
            for (int i = 0; i < all.Count; i++)
            {
                bool known = WorldVisibility.CanObserveUnit(ObserverTag, data, all[i].OwnerTag, world.map, world.army, world.buildings);
                if (!known && visible == null) { visible = new List<WorldUnitRead>(); for (int j = 0; j < i; j++) visible.Add(all[j]); }
                else if (known && visible != null) visible.Add(all[i]);
            }
            return new WorldUnitObservation(complete, visible == null ? all : visible.AsReadOnly());
        }
        public IReadOnlyList<WorldUnitRead> OwnUnits
        {
            get
            {
                RequireReady(); var own = OwnIndex;
                if (own.unitsRead != null) return own.unitsRead;
                var result = new List<WorldUnitRead>();
                foreach (string id in own.unitLocations)
                    if (world.units.TryGetValue(id, out var stacks)) foreach (var unit in stacks) if (unit.OwnerTag == ObserverTag) result.Add(unit);
                return own.unitsRead = result.AsReadOnly();
            }
        }
        public bool TryGetLocalDefense(string provinceId, out WorldLocalDefenseRead defense)
        {
            RequireReady(); defense = default;
            var data = provinceId == null ? null : world.map.GetProvince(provinceId);
            var runtime = data == null || !data.IsLand || !Observed(data) ? null : world.economy.GetProvince(provinceId);
            if (runtime == null) return false;
            defense = new WorldLocalDefenseRead(runtime); return true;
        }
        public bool? CanApproach(WorldUnitRead unit, string targetId, int distance = 1, string viaId = null)
        {
            RequireReady();
            // Getter gizli yığınlarla erişim/uyum kararı vermesin. Eksik gözlem bilinmeyendir.
            var source = GetUnitsAt(unit.ProvinceId); var target = GetUnitsAt(targetId);
            bool known = false;
            foreach (var current in source.KnownUnits)
                if (current.OwnerTag == unit.OwnerTag && current.IsAtSea == unit.IsAtSea && current.Tier == unit.Tier
                    && current.ExperienceTier == unit.ExperienceTier && current.IsTransport == unit.IsTransport) known = true;
            if (!known || !source.IsComplete || !target.IsComplete) return null;
            if (viaId != null)
            {
                if (unit.IsAtSea || !GetUnitsAt(viaId).IsComplete || !TryGetProvince(viaId, out var via)) return null;
                if (DiplomacyManager.Instance?.IsAtWar(unit.OwnerTag, via.ControllerTag) == true) return false;
                foreach (var resident in GetUnitsAt(viaId).KnownUnits)
                    if (resident.OwnerTag != unit.OwnerTag && DiplomacyManager.Instance?.IsAtWar(unit.OwnerTag, resident.OwnerTag) == true) return false;
                return world.army.TryReadLandApproachVia(unit.OwnerTag, unit.ProvinceId, viaId, targetId, unit.ExperienceTier);
            }
            if (unit.IsAtSea && !unit.IsTransport)
            {
                var reachable = MilitaryReach(unit);
                if (!reachable.reach.TryGetValue(targetId, out distance)) return reachable.complete ? (bool?)false : null;
            }
            return world.army.TryGetMilitaryPreviewHPCost(unit, targetId, distance, out _);
        }
        (long version, Dictionary<string, int> reach, bool complete) MilitaryReach(WorldUnitRead unit)
        {
            var key = (unit.ProvinceId, unit.OwnerTag, unit.Tier, unit.ExperienceTier, unit.IsTransport);
            long version = FinanceWorldRevision.ReadValue;
            if (observedMilitaryReach.TryGetValue(key, out var cached) && cached.version == version) return cached;
            var result = new Dictionary<string, int>();
            bool complete = world.army.GetObservedMilitaryReachableDistances(unit, result, id => GetUnitsAt(id).IsComplete);
            var value = (version, result, complete); observedMilitaryReach[key] = value; return value;
        }
        public WorldCountrySummary GetOwnSummary()
        {
            RequireReady(); var own = OwnIndex;
            if (!own.quantitiesReady)
            {
                long a1 = 0, a2 = 0, a3 = 0, s1 = 0, s2 = 0, s3 = 0, t1 = 0, t2 = 0, t3 = 0;
                foreach (var unit in OwnUnits)
                {
                    if (unit.IsTransport) Add(unit, ref t1, ref t2, ref t3);
                    else if (unit.IsAtSea) Add(unit, ref s1, ref s2, ref s3);
                    else Add(unit, ref a1, ref a2, ref a3);
                }
                own.land = new WorldLevelQuantities(a1, a2, a3); own.ships = new WorldLevelQuantities(s1, s2, s3);
                own.transported = new WorldLevelQuantities(t1, t2, t3); own.quantitiesReady = true;
            }
            return new WorldCountrySummary(OwnedProvinceIds.Count, OwnIndex.controlled.Count, OwnIndex.coastal.Count,
                own.land, own.ships, own.transported, world.economy, ObserverTag);
        }
        static void Add(WorldUnitRead unit, ref long one, ref long two, ref long three)
        { if (unit.Tier == 1) one += unit.Amount; else if (unit.Tier == 2) two += unit.Amount; else if (unit.Tier == 3) three += unit.Amount; }
        public CountryFinancePlan GetOwnFinanceProjection() { RequireReady(); return world.economy.GetCountryFinancePlan(ObserverTag); }
        public CountryIncomeBreakdown GetOwnCurrentIncome() { RequireReady(); return world.economy.GetIncomeBreakdown(ObserverTag); }
        public double GetOwnCurrentMilitaryUpkeep() { RequireReady(); return world.army.GetEstimatedUpkeepForCountryExact(ObserverTag); }
        public WorldProductionEconomyRead GetOwnProductionEconomy() { RequireReady(); return world.army.ReadProductionEconomy(ObserverTag); }
        public WorldRelationshipRead GetRelationship(string otherTag)
        { RequireReady(); return new WorldRelationshipRead(ObserverTag, otherTag, DiplomacyManager.Instance); }
        public void CopyRelationships(List<WorldRelationshipRead> destination)
        {
            RequireReady(); if (destination == null) throw new ArgumentNullException(nameof(destination)); destination.Clear();
            foreach (string tag in world.countryTags)
                if (tag != ObserverTag) destination.Add(new WorldRelationshipRead(ObserverTag, tag, DiplomacyManager.Instance));
        }
        readonly List<string> warOpponents = new List<string>();
        public void CopyActiveWars(List<WorldStrategicWarRead> destination)
        {
            RequireReady();
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            var diplomacy = DiplomacyManager.Instance;
            if (diplomacy == null) throw new InvalidOperationException("Stratejik savaş verisinin yetkili diplomasi sahibi hazır değil.");
            destination.Clear(); diplomacy.CopyActiveWarOpponents(ObserverTag, warOpponents);
            foreach (string opponent in warOpponents)
            {
                if (!TryGetCountry(opponent, out var identity) || !identity.IsActive) continue;
                var wars = WarManager.Instance;
                if (wars != null && wars.TryGetStrategicWarRead(ObserverTag, opponent, out var evidence)) destination.Add(evidence);
                else destination.Add(new WorldStrategicWarRead(opponent, null, null));
            }
            warOpponents.Clear();
        }
        public void CopyPendingMovement(List<WorldPendingMovement> destination)
        { RequireReady(); world.army.CopyPendingMovementForWorldRead(ObserverTag, destination); }
        public void CopyPendingProduction(string provinceId, List<WorldPendingProduction> destination)
        { RequireReady(); world.army.CopyPendingProductionForWorldRead(ObserverTag, provinceId, destination); }
        public bool TryGetBuilding(string provinceId, BuildingKind kind, out WorldBuildingRead building)
        {
            RequireReady(); building = default;
            var province = provinceId == null ? null : world.map.GetProvince(provinceId);
            if (province == null || !Observed(province) || (int)kind < 0 || (int)kind >= 7) return false;
            building = new WorldBuildingRead(world.buildings, provinceId, kind, province.OwnerTag == ObserverTag); return true;
        }
        public GameplayActionValidation Evaluate(GameplayActionRequest request)
        {
            RequireReady();
            if (request == null || request.Actor != ObserverTag) return GameplayActionCommands.Reject(ActionFailure.InvalidAuthority, "Gözlemci yalnız kendi eylemini değerlendirebilir.");
            return GameplayActionCommands.Evaluate(request);
        }
    }
}
