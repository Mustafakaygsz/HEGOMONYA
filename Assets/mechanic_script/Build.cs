using System;
using System.Collections.Generic;
using UnityEngine;

// Numeric IDs are persisted and also used by building_positions.json. Do not reorder.
public enum BuildingKind { Port = 0, Lighthouse = 1, Castle = 2, Headquarters = 3, Watchtower = 4, ArmyCamp = 5, Farm = 6 }

[Serializable]
public class BuildingDefinition
{
    public BuildingKind kind;
    public string displayName;
    public int goldCost;
    public int buildTurns;
}

[Serializable]
public class ProvinceBuildingState
{
    public string provinceId;
    public BuildingKind kind;
    public int level;
    public int remainingTurns;
    public bool isUpgrading;
    public string builderTag;
    public string ordinalOwnerTag;
    public int ordinal;
    public double paidCost;
    public int lastAdvancedTurn = -1;
}

[Serializable] public class BuildingSlot
{
    public BuildingKind kind;
    public int x, y;
    // Optional baked land-to-sea direction for this port, not the sea province.
    // N, NE, E, SE, S, SW, W, NW; old position files leave it null.
    public string seaFacing;
    // Visual shoreline pivot only; construction slot x/y stays on valid land.
    public float shoreOffsetX, shoreOffsetY;
}
[Serializable] public class ProvinceBuildingPositions
{
    public string provinceId;
    public float iconPixels;
    public List<BuildingSlot> slots;
}
[Serializable] public class BuildingPositionFile
{
    public int version, width, height;
    public string sourceHash;
    public List<ProvinceBuildingPositions> provinces;
}
[Serializable] public class BuildingCatalog { public List<BuildingDefinition> buildings; }

/// <summary>Province-owned buildings. Construction is paid once and advances at turn end.</summary>
public partial class Build : MonoBehaviour
{
    public static Build Instance { get; private set; }
    public event Action Changed;
    public event Action<string> ProvinceChanged;
    public bool IsInitialized { get; private set; }
    public static event Action<string> OnConstructionCompleted;
    readonly Dictionary<BuildingKind, BuildingDefinition> definitions = new Dictionary<BuildingKind, BuildingDefinition>();
    readonly Dictionary<string, ProvinceBuildingPositions> positions = new Dictionary<string, ProvinceBuildingPositions>();
    readonly Dictionary<string, ProvinceBuildingState> states = new Dictionary<string, ProvinceBuildingState>();
    MapManager map;
    EconomyManager economy;
    readonly Dictionary<string, int> ordinalCounters = new Dictionary<string, int>();
    bool placingOrder;
    readonly Dictionary<string, (Dictionary<string, int> receipts, int last)> ordinalQuoteCache = new Dictionary<string, (Dictionary<string, int>, int)>();
    long ordinalQuoteMapRevision = -1;
    public int MapWidth { get; private set; }
    public int MapHeight { get; private set; }

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(this); return; }
        Instance = this;
    }
    void OnEnable()
    {
        TurnManager.OnTurnEnded += ProcessTurn;
        CountryManager.OnProvinceControllerChanged += OnControllerChanged;
        buildingVision.Clear();
    }
    void OnDisable()
    {
        TurnManager.OnTurnEnded -= ProcessTurn;
        CountryManager.OnProvinceControllerChanged -= OnControllerChanged;
        buildingVision.Clear();
    }
    void OnDestroy() { if (Instance == this) Instance = null; }

    public void Initialize(MapManager mapManager, EconomyManager economyManager)
    {
        IsInitialized = false;
        map = mapManager;
        economy = economyManager;
        buildingVision.Clear();
        definitions.Clear();
        positions.Clear();
        TextAsset catalogAsset = Resources.Load<TextAsset>("Data/buildings");
        TextAsset positionAsset = Resources.Load<TextAsset>(map != null && map.UsesHexWorld
            ? "Data/HexWorld/gameplay_building_positions" : "Data/MapV2/building_positions");
        BuildingCatalog catalog = catalogAsset != null ? JsonUtility.FromJson<BuildingCatalog>(catalogAsset.text) : null;
        if (catalog?.buildings != null)
            foreach (var d in catalog.buildings)
                if (d != null && Enum.IsDefined(typeof(BuildingKind), d.kind) && d.goldCost >= 0 && d.buildTurns > 0)
                    definitions[d.kind] = d;
        BuildingPositionFile file = positionAsset != null ? JsonUtility.FromJson<BuildingPositionFile>(positionAsset.text) : null;
        if (file == null || file.version != 1 || map == null || map.idMap == null || file.width <= 0 || file.height <= 0 ||
            Mathf.Abs((float)map.idMap.width / file.width - (float)map.idMap.height / file.height) > 0.02f)
        {
            Debug.LogError("[Build] Bina konumları eksik veya ID haritasıyla uyumsuz. tools/BakeBuildingPositions.py çalıştırılmalı.", this);
            return;
        }
        bool exactMatch = file.width == map.idMap.width && file.height == map.idMap.height;
        float scaleX = (float)map.idMap.width / file.width;
        float scaleY = (float)map.idMap.height / file.height;
        MapWidth = map.idMap.width;
        MapHeight = map.idMap.height;
        if (file.provinces != null)
            foreach (var p in file.provinces)
            {
                if (p == null || string.IsNullOrEmpty(p.provinceId)) continue;
                if (!exactMatch)
                {
                    p.iconPixels *= Mathf.Min(scaleX, scaleY);
                    if (p.slots != null)
                        foreach (var slot in p.slots)
                        {
                            if (slot == null) continue;
                            slot.x = Mathf.Clamp(Mathf.FloorToInt(slot.x * scaleX), 0, MapWidth - 1);
                            slot.y = Mathf.Clamp(Mathf.FloorToInt(slot.y * scaleY), 0, MapHeight - 1);
                            slot.shoreOffsetX *= scaleX;
                            slot.shoreOffsetY *= scaleY;
                        }
                }
                positions[p.provinceId] = p;
            }
        IsInitialized = true;
        NotifyChanged();
    }

    static string Key(string province, BuildingKind kind) => province + ":" + (int)kind;
    public static bool VisibleOnMap(BuildingKind kind) => kind >= BuildingKind.Port && kind <= BuildingKind.Watchtower;
    public BuildingDefinition GetDefinition(BuildingKind kind) => definitions.TryGetValue(kind, out var d) ? d : null;
    public int GetLevel(string province, BuildingKind kind) => states.TryGetValue(Key(province, kind), out var s) ? s.level : 0;
    public int GetRemainingTurns(string province, BuildingKind kind) => states.TryGetValue(Key(province, kind), out var s) ? s.remainingTurns : 0;
    public bool IsUpgrading(string province, BuildingKind kind) => states.TryGetValue(Key(province, kind), out var s) && s.isUpgrading;

    readonly Dictionary<string, HashSet<string>> buildingVision = new Dictionary<string, HashSet<string>>();

    public IEnumerable<string> GetCompletedBuildingProvinces(BuildingKind kind)
    {
        foreach (var state in states.Values)
            if (state.kind == kind && state.level > 0) yield return state.provinceId;
    }

    public bool RevealsProvince(string provinceId, string countryTag)
    {
        if (map == null || string.IsNullOrEmpty(provinceId) || string.IsNullOrEmpty(countryTag)) return false;
        if (!buildingVision.TryGetValue(countryTag, out var revealed))
        {
            revealed = new HashSet<string>();
            foreach (var state in states.Values)
            {
                if (state.level <= 0 || (state.kind != BuildingKind.Watchtower && state.kind != BuildingKind.Lighthouse)) continue;
                ProvinceData source = map.GetProvince(state.provinceId);
                if (source == null || !source.IsLand || source.ControllerTag != countryTag) continue;
                AddBuildingVision(source, state.kind == BuildingKind.Lighthouse,
                    GetVisionRange(state.kind, state.level), revealed);
            }
            buildingVision[countryTag] = revealed;
        }
        return revealed.Contains(provinceId);
    }

    void AddBuildingVision(ProvinceData source, bool seaOnly, int range, HashSet<string> revealed)
    {
        var distances = new Dictionary<string, int> { [source.id] = 0 };
        var pending = new Queue<ProvinceData>();
        pending.Enqueue(source);
        while (pending.Count > 0)
        {
            ProvinceData current = pending.Dequeue();
            int distance = distances[current.id];
            if (distance >= range) continue;
            IReadOnlyList<string> neighbors = AdjacencyManager.Instance != null
                ? AdjacencyManager.Instance.GetAllNeighborsReadOnly(current.id) : current.neighbors;
            if (neighbors == null) continue;
            for (int index = 0; index < neighbors.Count; index++)
            {
                string id = neighbors[index];
                if (string.IsNullOrEmpty(id) || distances.ContainsKey(id)) continue;
                ProvinceData next = map.GetProvince(id);
                if (next == null || (seaOnly ? !next.IsSea : !next.IsLand)) continue;
                distances[id] = distance + 1;
                revealed.Add(id);
                pending.Enqueue(next);
            }
        }
    }

    void OnControllerChanged(string previousTag, string currentTag)
    {
        buildingVision.Clear();
        TroopLabelManager.Instance?.RefreshAllLabels();
    }

    void NotifyChanged(bool completedLevelsChanged = true, string provinceId = null)
    {
        ordinalQuoteCache.Clear();
        // A paid order changes pending work, not the completed buildings used by income/vision.
        if (completedLevelsChanged)
        {
            FinanceWorldRevision.Changed();
            buildingVision.Clear();
        }
        FinanceWorldRevision.ReadChanged();
        ProvinceChanged?.Invoke(provinceId);
        Changed?.Invoke();
        TroopLabelManager.Instance?.RefreshAllLabels();
    }

    public static int GetMaxLevel(BuildingKind kind) => EconomyRules.MaxLevel(kind);

    public bool TryGetPosition(string province, BuildingKind kind, out BuildingSlot slot, out float iconPixels)
    {
        slot = null;
        iconPixels = 0;
        if (!positions.TryGetValue(province ?? "", out var p) || p.slots == null) return false;
        foreach (var candidate in p.slots)
        {
            if (candidate.kind != kind) continue;
            // Catch stale points cheaply at load/build time; never search the texture at runtime.
            if (candidate.x < 0 || candidate.y < 0 || candidate.x >= MapWidth || candidate.y >= MapHeight ||
                map.GetProvinceAtIdMapPixel(candidate.x, candidate.y)?.id != province) return false;
            slot = candidate;
            iconPixels = p.iconPixels;
            return iconPixels > 0;
        }
        return false;
    }

    public bool CanBuild(string provinceId, BuildingKind kind, string countryTag, out string reason)
        => CanBuildCore(provinceId, kind, countryTag, out reason);

    bool CanBuildCore(string provinceId, BuildingKind kind, string countryTag, out string reason)
    {
        reason = "";
        if (placingOrder) { reason = "Bina siparişi işleniyor."; return false; }
        ProvinceData p = map != null ? map.GetProvince(provinceId ?? "") : null;
        BuildingDefinition d = GetDefinition(kind);
        if (d == null || economy == null || p == null || !p.IsLand || economy.GetProvince(p.id) == null)
            reason = "İnşa için bir kara vilayeti seç.";
        else if (string.IsNullOrEmpty(countryTag) || p.OwnerTag != countryTag || p.ControllerTag != countryTag)
            reason = "Yalnızca sahibi olduğun ve kontrol ettiğin vilayette inşa edebilirsin.";
        else if (TurnManager.Instance != null && TurnManager.Instance.IsTransitioning)
            reason = "Turun tamamlanmasını bekle.";
        else if (GetLevel(p.id, kind) > 0) reason = "Bu bina zaten inşa edildi.";
        else if (GetRemainingTurns(p.id, kind) > 0) reason = "Bu binanın inşası sürüyor.";
        else if (!economy.CheckBuildingResearch(countryTag, kind, 1, out string researchReason)) reason = researchReason;
        else if ((kind == BuildingKind.Port || kind == BuildingKind.Lighthouse) && !HasSeaNeighbor(p))
            reason = "Liman ve deniz feneri için komşu deniz vilayeti gerekli.";
        else if (VisibleOnMap(kind) && !TryGetPosition(p.id, kind, out _, out _))
            reason = "Vilayette bu bina için çakışmayan uygun yer bulunmuyor.";
        else if (economy.GetTreasuryExact(countryTag) < GetQuote(provinceId, kind, countryTag, false).amount) reason = "Yeterli altın yok.";
        if (reason.Length == 0 && CountryActionPoints.Current?.CanSpendHP(countryTag, ActionPointRules.BuildingHP(kind, false)) != true)
            reason = "Yeterli hareket puani (HP) yok.";
        return reason.Length == 0;
    }

    bool HasSeaNeighbor(ProvinceData province)
    {
        if (province.neighbors == null) return false;
        foreach (string id in province.neighbors)
            if (map.GetProvince(id)?.IsSea == true) return true;
        return false;
    }

    public bool TryBuild(string provinceId, BuildingKind kind, string countryTag, out string reason)
        => TryBuildCore(provinceId, kind, countryTag, out reason);

    bool TryBuildCore(string provinceId, BuildingKind kind, string countryTag, out string reason)
    {
        if (!CanBuildCore(provinceId, kind, countryTag, out reason)) return false;
        BuildingQuote quote = GetQuote(provinceId, kind, countryTag, false);
        var receipts = ReadOrdinalReceipts(countryTag, kind, out _);
        if (!EconomyRules.IsFinite(quote.amount)) { reason = "Geçersiz bina teklifi."; return false; }
        placingOrder = true;
        try
        {
            var points = CountryActionPoints.Current;
            float pointCost = ActionPointRules.BuildingHP(kind, false);
            if (points == null || !points.TrySpendHP(countryTag, pointCost))
            { reason = "Yeterli hareket puani (HP) yok."; return false; }
            int paidTurn = points.RenewedTurn;
            string key = Key(provinceId, kind);
            int previousOrdinal = Counter(countryTag, kind);
            ordinalCounters[CounterKey(countryTag, kind)] = quote.ordinal;
            states[key] = new ProvinceBuildingState { provinceId = provinceId, kind = kind,
                remainingTurns = GetDefinition(kind).buildTurns, builderTag = countryTag,
                ordinalOwnerTag = countryTag, ordinal = quote.ordinal, paidCost = quote.amount };
            if (!economy.SpendTreasury(countryTag, quote.amount))
            {
                states.Remove(key);
                ordinalCounters[CounterKey(countryTag, kind)] = previousOrdinal;
                points.RefundHP(countryTag, pointCost, paidTurn);
                reason = "Yeterli altın yok."; return false;
            }
            if (SoundEffectManager.IsLocalPlayer(countryTag))
                SoundEffectManager.Play(SoundEffectManager.Effect.BuildingConstructUpgradeClick);
            CommitOrdinalReceipts(receipts, countryTag, kind);
            NotifyChanged(false, provinceId); return true;
        }
        finally { placingOrder = false; }
    }

    public bool CanUpgrade(string provinceId, BuildingKind kind, string countryTag, out string reason)
        => CanUpgradeCore(provinceId, kind, countryTag, out reason);

    bool CanUpgradeCore(string provinceId, BuildingKind kind, string countryTag, out string reason)
    {
        reason = "";
        if (placingOrder) { reason = "Bina siparişi işleniyor."; return false; }
        ProvinceData p = map != null ? map.GetProvince(provinceId ?? "") : null;
        BuildingDefinition d = GetDefinition(kind);
        if (d == null || economy == null || p == null || !p.IsLand || economy.GetProvince(p.id) == null)
            reason = "Yükseltmek için bir kara vilayeti seç.";
        else if (string.IsNullOrEmpty(countryTag) || p.OwnerTag != countryTag || p.ControllerTag != countryTag)
            reason = "Yalnızca sahibi olduğun ve kontrol ettiğin vilayeti yükseltebilirsin.";
        else if (TurnManager.Instance != null && TurnManager.Instance.IsTransitioning)
            reason = "Turun tamamlanmasını bekle.";
        else if (GetLevel(p.id, kind) <= 0)
            reason = "Önce bu binayı inşa et.";
        else if (GetLevel(p.id, kind) >= GetMaxLevel(kind))
            reason = "Bu bina en yüksek seviyede.";
        else if (GetRemainingTurns(p.id, kind) > 0)
            reason = "Bu bina için bir işlem zaten sürüyor.";
        else if (!economy.CheckBuildingResearch(countryTag, kind, GetLevel(p.id, kind) + 1, out string researchReason))
            reason = researchReason;
        else if (economy.GetTreasuryExact(countryTag) < GetQuote(provinceId, kind, countryTag, true).amount)
            reason = "Yeterli altın yok.";
        if (reason.Length == 0 && CountryActionPoints.Current?.CanSpendHP(countryTag, ActionPointRules.BuildingHP(kind, true)) != true)
            reason = "Yeterli hareket puani (HP) yok.";
        return reason.Length == 0;
    }

    public bool TryUpgrade(string provinceId, BuildingKind kind, string countryTag, out string reason)
        => TryUpgradeCore(provinceId, kind, countryTag, out reason);

    bool TryUpgradeCore(string provinceId, BuildingKind kind, string countryTag, out string reason)
    {
        if (!CanUpgradeCore(provinceId, kind, countryTag, out reason)) return false;
        BuildingQuote quote = GetQuote(provinceId, kind, countryTag, true);
        var receipts = ReadOrdinalReceipts(countryTag, kind, out _);
        if (!EconomyRules.IsFinite(quote.amount)) { reason = "Geçersiz bina teklifi."; return false; }
        placingOrder = true;
        try
        {
            var points = CountryActionPoints.Current;
            float pointCost = ActionPointRules.BuildingHP(kind, true);
            if (points == null || !points.TrySpendHP(countryTag, pointCost))
            { reason = "Yeterli hareket puani (HP) yok."; return false; }
            int paidTurn = points.RenewedTurn;
            var state = states[Key(provinceId, kind)];
            double previousPaid = state.paidCost;
            state.remainingTurns = GetDefinition(kind).buildTurns;
            state.isUpgrading = true;
            state.paidCost = quote.amount;
            if (!economy.SpendTreasury(countryTag, quote.amount))
            {
                state.remainingTurns = 0; state.isUpgrading = false; state.paidCost = previousPaid;
                points.RefundHP(countryTag, pointCost, paidTurn);
                reason = "Yeterli altın yok."; return false;
            }
            state.ordinal = quote.ordinal; state.ordinalOwnerTag = countryTag;
            ordinalCounters[CounterKey(countryTag, kind)] = Math.Max(Counter(countryTag, kind), quote.ordinal);
            if (SoundEffectManager.IsLocalPlayer(countryTag))
                SoundEffectManager.Play(SoundEffectManager.Effect.BuildingConstructUpgradeClick);
            CommitOrdinalReceipts(receipts, countryTag, kind);
            NotifyChanged(false, provinceId); return true;
        }
        finally { placingOrder = false; }
    }


    public bool CanDemolish(string provinceId, BuildingKind kind, string countryTag, out string reason)
    {
        var province = map != null ? map.GetProvince(provinceId ?? "") : null;
        reason = "";
        var turn = TurnManager.Instance;
        if (placingOrder) reason = "Bina işlemi zaten sürüyor.";
        else if (province == null || !province.IsLand || GetDefinition(kind) == null)
            reason = "Yıkmak için bir kara vilayeti ve bina seç.";
        else if (string.IsNullOrEmpty(countryTag) || province.OwnerTag != countryTag || province.ControllerTag != countryTag)
            reason = "Yalnızca sahibi olduğun ve kontrol ettiğin vilayette bina yıkabilirsin.";
        else if (turn != null && (turn.IsTransitioning || turn.IsLoadingGame || turn.HasTurnFailure))
            reason = "Tur işlemi tamamlanmadan bina yıkılamaz.";
        else if (countryTag == CountryManager.Instance?.PlayerTag && NewGameUIManager.Instance?.IsDiplomaticDialogOpen == true)
            reason = "Önce açık diplomatik teklifi yanıtla.";
        else if (GetRemainingTurns(provinceId, kind) > 0) reason = "Bu bina için bir işlem sürüyor.";
        else if (GetLevel(provinceId, kind) <= 0) reason = "Yıkılacak tamamlanmış bina yok.";
        return reason.Length == 0;
    }

    public bool TryDemolish(string provinceId, BuildingKind kind, string countryTag, out string reason)
    {
        if (!CanDemolish(provinceId, kind, countryTag, out reason)) return false;
        placingOrder = true;
        try
        {
            // Demolition refunds nothing; historical construction ordinals remain spent.
            states.Remove(Key(provinceId, kind));
            NotifyChanged(true, provinceId);
            return true;
        }
        finally { placingOrder = false; }
    }

    void ProcessTurn(int turn)
    {
        bool changed = false;
        foreach (var state in states.Values)
        {
            if (state.remainingTurns <= 0 || state.lastAdvancedTurn == turn) continue;
            state.lastAdvancedTurn = turn;
            ProvinceData p = map != null ? map.GetProvince(state.provinceId) : null;
            // Occupation pauses construction. Legal conquest transfers the building/project.
            if (p == null || !p.HasOwner || p.ControllerTag != p.OwnerTag) continue;
            state.remainingTurns--;
            if (state.remainingTurns == 0)
            {
                if (state.isUpgrading) state.level++;
                else state.level = 1;
                state.isUpgrading = false;
                ProvinceChanged?.Invoke(state.provinceId);
                OnConstructionCompleted?.Invoke(state.provinceId);
                OnConstructionActionResolved?.Invoke(state.provinceId, state.kind,
                    new GameplayActionOutcome(ActionOutcomeKind.Applied, new GameplayActionValidation(ActionFailure.None, "Bina işlemi tamamlandı.")));
            }
            changed = true;
        }
        // Yerel işler ayrı bildirilir; genel Changed yalnız mevcut sunum/finans içindir.
        if (changed) NotifyChangedForTurn();
    }

    void NotifyChangedForTurn()
    {
        ordinalQuoteCache.Clear(); buildingVision.Clear(); FinanceWorldRevision.Changed();
        Changed?.Invoke(); TroopLabelManager.Instance?.RefreshAllLabels();
    }

    public List<ProvinceBuildingState> ExportState()
    {
        SynchronizeOrdinals();
        var result = new List<ProvinceBuildingState>();
        foreach (var s in states.Values)
            result.Add(new ProvinceBuildingState { provinceId = s.provinceId, kind = s.kind, level = s.level, remainingTurns = s.remainingTurns, isUpgrading = s.isUpgrading, builderTag = s.builderTag, ordinalOwnerTag = s.ordinalOwnerTag, ordinal = s.ordinal, paidCost = s.paidCost, lastAdvancedTurn = s.lastAdvancedTurn });
        result.Sort((a, b) => string.CompareOrdinal(Key(a.provinceId, a.kind), Key(b.provinceId, b.kind)));
        return result;
    }

    public void ImportState(List<ProvinceBuildingState> saved) => ImportState(saved, null);

    public void ImportState(List<ProvinceBuildingState> saved, List<BuildingOrdinalCounter> counters)
    {
        ordinalCounters.Clear();
        if (counters != null)
            foreach (var counter in counters)
                if (counter != null && !string.IsNullOrEmpty(counter.countryTag))
                    ordinalCounters[CounterKey(counter.countryTag, counter.kind)] = Math.Max(Counter(counter.countryTag, counter.kind), counter.lastOrdinal);
        states.Clear(); // Missing field in old saves means no buildings, even after another save was loaded.
        if (saved != null)
            foreach (var s in saved)
            {
                if (s == null || string.IsNullOrEmpty(s.provinceId) || map?.GetProvince(s.provinceId)?.IsLand != true || GetDefinition(s.kind) == null) continue;
                if (s.level <= 0 && s.remainingTurns <= 0) continue;
                states[Key(s.provinceId, s.kind)] = new ProvinceBuildingState {
                    provinceId = s.provinceId, kind = s.kind, level = Mathf.Max(0, s.level),
                    remainingTurns = Mathf.Max(0, s.remainingTurns),
                    isUpgrading = s.isUpgrading && s.level > 0 && s.remainingTurns > 0,
                    builderTag = s.builderTag, ordinalOwnerTag = s.ordinalOwnerTag,
                    ordinal = Math.Max(0, s.ordinal), paidCost = EconomyRules.NonNegative(s.paidCost), lastAdvancedTurn = s.lastAdvancedTurn };
            }
        SynchronizeOrdinals();
        NotifyChanged();
    }

    [Serializable]
    public sealed class BuildingOrdinalCounter
    {
        public string countryTag;
        public BuildingKind kind;
        public int lastOrdinal;
    }
    public readonly struct BuildingQuote
    {
        public readonly double amount;
        public readonly int ordinal, upgradeStep;
        public BuildingQuote(double amount, int ordinal, int upgradeStep)
        { this.amount = amount; this.ordinal = ordinal; this.upgradeStep = upgradeStep; }
    }
    static string CounterKey(string tag, BuildingKind kind) => tag + ":" + (int)kind;
    int Counter(string tag, BuildingKind kind) => ordinalCounters.TryGetValue(CounterKey(tag, kind), out int count) ? count : 0;

    // High-water counters survive demolition, cancellation and conquest. Acquisitions
    // take a fresh receiving-country ordinal, never lower than the building's old one.
    void SynchronizeOrdinals()
    {
        ordinalQuoteCache.Clear();
        var ordered = new List<ProvinceBuildingState>(states.Values);
        ordered.Sort((a, b) => string.CompareOrdinal(Key(a.provinceId, a.kind), Key(b.provinceId, b.kind)));
        // Seed counters from all valid receipts before assigning missing legacy receipts.
        foreach (var state in ordered)
            if (state.ordinal > 0 && !string.IsNullOrEmpty(state.ordinalOwnerTag))
                ordinalCounters[CounterKey(state.ordinalOwnerTag, state.kind)] = Math.Max(Counter(state.ordinalOwnerTag, state.kind), state.ordinal);
        foreach (var state in ordered)
        {
            string owner = map?.GetProvince(state.provinceId)?.OwnerTag;
            if (string.IsNullOrEmpty(owner)) continue;
            if (state.ordinal > 0 && state.ordinalOwnerTag == owner) continue;
            state.ordinal = Math.Max(state.ordinal, checked(Counter(owner, state.kind) + 1));
            state.ordinalOwnerTag = owner;
            ordinalCounters[CounterKey(owner, state.kind)] = state.ordinal;
        }
    }
    public BuildingQuote GetQuote(string provinceId, BuildingKind kind, string countryTag, bool upgrade)
    {
        if (economy == null || string.IsNullOrEmpty(countryTag)) return new BuildingQuote(double.NaN, 0, 0);
        var effective = ReadOrdinalReceipts(countryTag, kind, out int last);
        int ordinal = checked(last + 1);
        int step = 0;
        if (upgrade)
        {
            if (!states.TryGetValue(Key(provinceId, kind), out var state) || state.level <= 0)
                return new BuildingQuote(double.NaN, 0, 0);
            ordinal = effective.TryGetValue(provinceId, out int receipt) ? receipt : state.ordinal; step = state.level;
        }
        double price = EconomyRules.BuildingPrice(economy.GetTotalEconomyExact(countryTag), kind, ordinal, step);
        if (countryTag != CountryManager.Instance?.PlayerTag) price *= .5d;
        return new BuildingQuote(price, ordinal, step);
    }
    Dictionary<string, int> ReadOrdinalReceipts(string countryTag, BuildingKind kind, out int last)
    {
        if (ordinalQuoteMapRevision != FinanceWorldRevision.MapValue)
        { ordinalQuoteCache.Clear(); ordinalQuoteMapRevision = FinanceWorldRevision.MapValue; }
        string cacheKey = CounterKey(countryTag, kind);
        if (ordinalQuoteCache.TryGetValue(cacheKey, out var cached)) { last = cached.last; return cached.receipts; }
        last = Counter(countryTag, kind);
        var effective = new Dictionary<string, int>();
        var ordered = new List<KeyValuePair<string, ProvinceBuildingState>>();
        foreach (var state in states.Values) if (state.kind == kind) ordered.Add(new KeyValuePair<string, ProvinceBuildingState>(Key(state.provinceId, kind), state));
        ordered.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        foreach (var entry in ordered)
            if (entry.Value.ordinalOwnerTag == countryTag) last = Math.Max(last, entry.Value.ordinal);
        foreach (var entry in ordered)
        {
            var state = entry.Value;
            if (state.kind != kind || map?.GetProvince(state.provinceId)?.OwnerTag != countryTag) continue;
            int value = state.ordinal;
            if (value <= 0 || state.ordinalOwnerTag != countryTag) { value = Math.Max(value, checked(last + 1)); last = value; }
            effective[state.provinceId] = value;
        }
        ordinalQuoteCache[cacheKey] = (effective, last); return effective;
    }
    void CommitOrdinalReceipts(Dictionary<string, int> receipts, string countryTag, BuildingKind kind)
    {
        foreach (var receipt in receipts)
            if (states.TryGetValue(Key(receipt.Key, kind), out var state))
            { state.ordinal = receipt.Value; state.ordinalOwnerTag = countryTag; }
    }
    public List<BuildingOrdinalCounter> ExportOrdinalCounters()
    {
        SynchronizeOrdinals();
        var result = new List<BuildingOrdinalCounter>();
        foreach (var pair in ordinalCounters)
        {
            int split = pair.Key.LastIndexOf(':');
            result.Add(new BuildingOrdinalCounter { countryTag = pair.Key.Substring(0, split),
                kind = (BuildingKind)int.Parse(pair.Key.Substring(split + 1)), lastOrdinal = pair.Value });
        }
        result.Sort((a, b) => string.CompareOrdinal(CounterKey(a.countryTag, a.kind), CounterKey(b.countryTag, b.kind)));
        return result;
    }
}

/// <summary>Completed building bonuses; construction in progress never adds a level.</summary>
public static class BuildingEffectRules
{
    public static double PopulationGrowthRate => EconomyRules.Settings.PopulationGrowth;

    public static int GetPopulationGrowth(int population, int farmLevel)
    {
        return PopulationRules.Calculate(population, farmLevel, 0d, 0d, 0d).Births;
    }

    public static float GetArmyCampUpkeepMultiplier(int level) => 1f - 0.25f * Math.Max(0, Math.Min(2, level));
    public static float GetCastleDefenseMultiplier(int level) => 1f + 0.05f * Math.Max(0, Math.Min(4, level));
}
