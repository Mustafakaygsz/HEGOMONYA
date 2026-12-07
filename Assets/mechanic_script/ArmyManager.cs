using System;
using System.Collections.Generic;
using UnityEngine;

public partial class ArmyManager : MonoBehaviour
{
    public static ArmyManager Instance { get; private set; }

    public static event Action<string, int> OnTroopsRecruited;
    public static event Action<string, int, int, int, int> OnTroopsQueued;
    public static event Action<string> OnRecruitFailed;
    public static event Action<string, string, int> OnTroopsMoved;
    // Presentation needs the actor when multiple fleets share a sea province.
    public static event Action<string, string, string> OnArmyMovementResolved;
    public static event Action<string, string, int> OnTroopsMoveQueued;
    public static event Action<string> OnMoveFailed;
    public static event Action<string, string, string, int> OnProvinceConquered;
    public static event Action<string, string, string, string, int> OnProvinceCaptured;
    public static event Action<CombatReport> OnCombatResolved;
    public static event Action<CombatReport> OnUndefendedAttackResolved;

    public enum CombatReportType
    {
        Land = 0,
        Naval = 1,
        NavalLanding = 2,
        Rebellion = 3
    }

    private readonly HashSet<string> _capturedProvinceIdsThisTurn = new HashSet<string>();
    private class PendingMoveOrder
    {
        public bool hasLandProfile;
        public bool profileTransport;
        public int landExperienceRank;
        public bool sharedCommand;
        public ArmyActionKind commandKind;
        public int commandTier;
        public float paidHP;
        public int hpPaidTurn;
        public int routeId;
        public string fromId;
        public string toId;
        public string actorTag;
        public int amount;
    }
    private readonly List<PendingMoveOrder> _pendingMoveOrders = new List<PendingMoveOrder>();
    private readonly List<PendingMoveOrder> _pendingMoveProcessingBuffer = new List<PendingMoveOrder>();
    private readonly Dictionary<string, List<PendingMoveOrder>> _pendingMoveOrdersByActor = new Dictionary<string, List<PendingMoveOrder>>();
    private readonly List<string> _pendingMoveActors = new List<string>();

    private class PendingRouteMoveOrder
    {
        public bool hasLandProfile;
        public bool profileTransport;
        public int landExperienceRank;
        public bool sharedCommand;
        public int commandTier;
        public float paidHP;
        public int hpPaidTurn;
        public int routeId;
        public List<string> path = new List<string>();
        public string actorTag;
        public int amount;
        public int nextHopIndex;
    }
    private readonly List<PendingRouteMoveOrder> _pendingRouteMoveOrders = new List<PendingRouteMoveOrder>();
    private readonly List<PendingRouteMoveOrder> _pendingRouteMoveProcessingBuffer = new List<PendingRouteMoveOrder>();
    private int _nextRouteOrderId = 1;
    bool placingMovementOrder;

    [Serializable]
    public class DirectMoveSaveItem
    {
        public bool hasLandProfile;
        public bool profileTransport;
        public int landExperienceRank;
        public bool sharedCommand;
        public ArmyActionKind commandKind;
        public int commandTier;
        public float paidHP;
        public int hpPaidTurn;
        public int routeId, amount;
        public string fromId, toId, actorTag;
    }

    [Serializable]
    public class RouteMoveSaveItem
    {
        public bool hasLandProfile;
        public bool profileTransport;
        public int landExperienceRank;
        public bool sharedCommand;
        public int commandTier;
        public float paidHP;
        public int hpPaidTurn;
        public int routeId, amount, nextHopIndex;
        public List<string> path = new List<string>();
        public string actorTag;
    }

    [Serializable]
    public class MovementOrderState
    {
        public int nextRouteOrderId = 1;
        public List<DirectMoveSaveItem> direct = new List<DirectMoveSaveItem>();
        public List<RouteMoveSaveItem> routes = new List<RouteMoveSaveItem>();
        public int stationaryActionTurn = -1;
        public List<StationaryActionSaveItem> stationaryActions = new List<StationaryActionSaveItem>();
    }

    public MovementOrderState ExportMovementOrderState()
    {
        var state = new MovementOrderState { nextRouteOrderId = _nextRouteOrderId };
        foreach (PendingMoveOrder order in _pendingMoveOrders)
            if (order != null) state.direct.Add(new DirectMoveSaveItem { routeId = order.routeId,
                hasLandProfile = order.hasLandProfile, profileTransport = order.profileTransport, landExperienceRank = order.landExperienceRank,
                sharedCommand = order.sharedCommand, commandKind = order.commandKind, commandTier = order.commandTier,
                fromId = order.fromId, toId = order.toId, actorTag = order.actorTag, amount = order.amount,
                paidHP = order.paidHP, hpPaidTurn = order.hpPaidTurn });
        foreach (PendingRouteMoveOrder order in _pendingRouteMoveOrders)
            if (order != null) state.routes.Add(new RouteMoveSaveItem { routeId = order.routeId,
                hasLandProfile = order.hasLandProfile, profileTransport = order.profileTransport, landExperienceRank = order.landExperienceRank,
                sharedCommand = order.sharedCommand, commandTier = order.commandTier,
                path = new List<string>(order.path), actorTag = order.actorTag, amount = order.amount,
                nextHopIndex = order.nextHopIndex, paidHP = order.paidHP, hpPaidTurn = order.hpPaidTurn });
        RefreshStationaryCommitments();
        state.stationaryActionTurn = stationaryCommitmentTurn;
        foreach (var province in stationaryCommitments)
            foreach (var owner in province.Value)
                state.stationaryActions.Add(new StationaryActionSaveItem { provinceId = province.Key, ownerTag = owner.Key, amount = owner.Value });
        return state;
    }

    // Validate before LoadGame mutates any world state. Old saves have no movement state.
    public static bool IsValidMovementOrderState(MovementOrderState state, MapManager map)
    {
        if (state == null) return true;
        if (map == null || state.nextRouteOrderId < 1 || state.nextRouteOrderId == int.MaxValue) return false;
        var ids = new HashSet<int>();
        if (state.direct != null)
            foreach (DirectMoveSaveItem order in state.direct)
                if (order == null || !ValidSavedOrder(order.routeId, order.actorTag, order.amount, ids) || !ValidHPReceipt(order.paidHP, order.hpPaidTurn) ||
                    (order.hasLandProfile && (order.landExperienceRank < 0 || order.landExperienceRank > 3)) ||
                    (order.sharedCommand && (!MilitaryTierRules.ValidTier(order.commandTier) || (int)order.commandKind < 0 || (int)order.commandKind > (int)ArmyActionKind.SplitMovement)) ||
                    string.IsNullOrEmpty(order.fromId) || string.IsNullOrEmpty(order.toId) ||
                    (order.fromId == order.toId && map.GetProvince(order.fromId)?.IsSea != true) ||
                    map.GetProvince(order.fromId) == null || map.GetProvince(order.toId) == null) return false;
        if (state.routes != null)
            foreach (RouteMoveSaveItem order in state.routes)
            {
                if (order == null || !ValidSavedOrder(order.routeId, order.actorTag, order.amount, ids) || !ValidHPReceipt(order.paidHP, order.hpPaidTurn) ||
                    (order.hasLandProfile && (order.landExperienceRank < 0 || order.landExperienceRank > 3)) ||
                    (order.sharedCommand && !MilitaryTierRules.ValidTier(order.commandTier)) ||
                    order.path == null || order.path.Count < 2 || order.nextHopIndex < 0 ||
                    order.nextHopIndex >= order.path.Count - 1) return false;
                for (int i = 0; i < order.path.Count; i++)
                    if (string.IsNullOrEmpty(order.path[i]) || map.GetProvince(order.path[i]) == null ||
                        (i > 0 && order.path[i] == order.path[i - 1])) return false;
            }
        if (state.stationaryActions != null)
            foreach (StationaryActionSaveItem action in state.stationaryActions)
                if (action == null || action.amount < 0 || string.IsNullOrEmpty(action.provinceId)
                    || string.IsNullOrEmpty(action.ownerTag) || map.GetProvince(action.provinceId) == null) return false;
        return true;
    }

    static bool ValidHPReceipt(float hp, int turn) => !float.IsNaN(hp) && !float.IsInfinity(hp)
        && hp >= 0f && turn >= 0 && (hp == 0f || turn > 0);

    static bool ValidSavedOrder(int id, string actor, int amount, HashSet<int> ids)
    {
        return id > 0 && id < int.MaxValue - 1 && !string.IsNullOrEmpty(actor) && amount > 0 && ids.Add(id);
    }

    public void ImportMovementOrderState(MovementOrderState state)
    {
        try
        {
            if (!IsValidMovementOrderState(state, MapManager.Instance))
                throw new ArgumentException("Invalid saved movement orders.", nameof(state));
            movementPhaseTurn = -1;
            _pendingMoveOrders.Clear();
            _pendingRouteMoveOrders.Clear();
            _pendingMoveProcessingBuffer.Clear();
            _pendingRouteMoveProcessingBuffer.Clear();
            _pendingMoveOrdersByActor.Clear();
            _pendingMoveActors.Clear();
            _capturedProvinceIdsThisTurn.Clear();
            stationaryCommitments.Clear();
            stationaryCommitmentTurn = state != null ? state.stationaryActionTurn : -1;
            if (state?.stationaryActions != null)
                foreach (StationaryActionSaveItem action in state.stationaryActions)
                {
                    if (!stationaryCommitments.TryGetValue(action.provinceId, out var owners))
                        stationaryCommitments[action.provinceId] = owners = new Dictionary<string, int>();
                    owners[action.ownerTag] = action.amount;
                }
            _nextRouteOrderId = state != null ? state.nextRouteOrderId : 1;
            if (state == null) return;
            if (state.direct != null)
                foreach (DirectMoveSaveItem order in state.direct)
                {
                    using var profile = new ProfileScope(this, order.fromId, order.actorTag, order.commandTier,
                        order.hasLandProfile ? order.landExperienceRank : -1, order.hasLandProfile ? (bool?)order.profileTransport : null);
                    _pendingMoveOrders.Add(new PendingMoveOrder { routeId = order.routeId,
                        hasLandProfile = true, profileTransport = order.hasLandProfile ? order.profileTransport : CommandTransport(order.fromId, order.actorTag),
                        landExperienceRank = order.hasLandProfile ? order.landExperienceRank : GetArmyExperienceRank(order.fromId, order.actorTag),
                        sharedCommand = order.sharedCommand, commandKind = order.commandKind,
                        commandTier = order.commandTier > 0 ? order.commandTier : CommandTier(order.fromId, order.actorTag),
                        fromId = order.fromId, toId = order.toId, actorTag = order.actorTag, amount = order.amount,
                        paidHP = order.paidHP, hpPaidTurn = order.hpPaidTurn });
                    _nextRouteOrderId = Mathf.Max(_nextRouteOrderId, order.routeId + 1);
                }
            if (state.routes != null)
                foreach (RouteMoveSaveItem order in state.routes)
                {
                    string source = order.path[order.nextHopIndex];
                    using var profile = new ProfileScope(this, source, order.actorTag, order.commandTier,
                        order.hasLandProfile ? order.landExperienceRank : -1, order.hasLandProfile ? (bool?)order.profileTransport : null);
                    _pendingRouteMoveOrders.Add(new PendingRouteMoveOrder { routeId = order.routeId,
                        hasLandProfile = true, profileTransport = order.hasLandProfile ? order.profileTransport : CommandTransport(source, order.actorTag),
                        landExperienceRank = order.hasLandProfile ? order.landExperienceRank : GetArmyExperienceRank(source, order.actorTag),
                        sharedCommand = order.sharedCommand, commandTier = order.commandTier > 0 ? order.commandTier : CommandTier(source, order.actorTag),
                        path = new List<string>(order.path), actorTag = order.actorTag, amount = order.amount,
                        nextHopIndex = order.nextHopIndex, paidHP = order.paidHP, hpPaidTurn = order.hpPaidTurn });
                    _nextRouteOrderId = Mathf.Max(_nextRouteOrderId, order.routeId + 1);
                }
        }
        finally { MarkMovementOrdersChanged(); }
    }

    // Asama 2: Vilayet bazli asker basim kuyrugu
    private class RecruitQueueItem
    {
        public int amount;
        public int tier;
        public int remainingTurns;
        // Emrin eklendigi tur. ArmyManager, ayni tur eklenen emri ilerletmez;
        // boylece tier-1 (1 tur) emirleri War -> Army akisinda aninda bitmez.
        public int queuedAtTurn;
        public int lastAdvancedTurn = -1;
        public string ownerTag;
        public float paidCost;
        public bool isShip;
        public string launchSeaId;
    }
    [Serializable]
    public class RecruitQueueSaveItem
    {
        public string provinceId;
        public int amount;
        public int tier;
        public int remainingTurns;
        public int queuedAtTurn;
        public int lastAdvancedTurn = -1;
        public string ownerTag;
        public float paidCost;
        public bool isShip;
        public string launchSeaId;
    }
    public class RecruitQueueSnapshot
    {
        public string ProvinceId;
        public int Amount;
        public int Tier;
        public int RemainingTurns;
        public string OwnerTag;
        public bool IsShip;
        public string LaunchSeaId;
    }
    [System.Serializable]
    public class SeaTroopStackSaveItem
    {
        public string seaProvinceId;
        public string ownerTag;
        public int amount;
        public int tier;
        public int experienceTier;
        public int battleWins = -1;
        public float morale = 75f;
        public bool isTransport;
    }
    [System.Serializable]
    public class LandTroopStackSaveItem
    {
        public string provinceId;
        public string ownerTag;
        public int amount;
        public int tier;
        public int experienceTier;
        public int battleWins = -1;
        public float morale = 75f;
    }
    public readonly struct SeaTroopStack
    {
        public readonly string OwnerTag;
        public readonly int Amount;
        public readonly int Tier;
        public readonly int ExperienceTier;
        public readonly float Morale;
        public readonly int BattleWins;
        public readonly bool IsTransport;

        public SeaTroopStack(string ownerTag, int amount, int tier, int experienceTier, float morale, int battleWins = -1, bool isTransport = false)
        {
            OwnerTag = ownerTag;
            Amount = amount;
            Tier = tier;
            BattleWins = ArmyExperienceRules.NormalizeWins(experienceTier, battleWins);
            ExperienceTier = ArmyExperienceRules.RankForWins(BattleWins);
            Morale = morale;
            IsTransport = isTransport;
        }
    }
    public readonly struct LandTroopStack
    {
        public readonly string OwnerTag;
        public readonly int Amount;
        public readonly int Tier;
        public readonly int ExperienceTier;
        public readonly float Morale;
        public readonly int BattleWins;

        public LandTroopStack(string ownerTag, int amount, int tier, int experienceTier, float morale, int battleWins = -1)
        {
            OwnerTag = ownerTag;
            Amount = amount;
            Tier = tier;
            BattleWins = ArmyExperienceRules.NormalizeWins(experienceTier, battleWins);
            ExperienceTier = ArmyExperienceRules.RankForWins(BattleWins);
            Morale = morale;
        }
    }
    public readonly struct MovementAvailability
    {
        public readonly int MovableTroops;
        public readonly bool CanIssueMove;
        public readonly string TroopOwnerTag;

        public MovementAvailability(int movableTroops, bool canIssueMove, string troopOwnerTag)
        {
            MovableTroops = movableTroops;
            CanIssueMove = canIssueMove;
            TroopOwnerTag = troopOwnerTag ?? string.Empty;
        }
    }
    public class CombatReport
    {
        public CombatReportType combatType;
        public string fromId;
        public string toId;
        public string attackerTag;
        public string defenderTag;
        public float attackerPower;
        public float defenderPower;
        public int attackerSent;
        public int defenderInitial;
        public int attackerLosses;
        public int defenderLosses;
        public int attackerSurvivors;
        public int defenderSurvivors;
        public bool attackerWon;
        public int attackerTier = 1, defenderTier = 1;
        public bool attackerIsTransport, defenderIsTransport;
        public bool attackerStayedAtSource;
        public int attackerExperience, defenderExperience;
        public int attackerExperienceAfter, defenderExperienceAfter;
        // Immutable presentation snapshots; simulation may resolve later attacks before replay.
        public bool hasPresentationState;
        public string controllerBefore, controllerAfter;
        public int attackerSourceAfter, attackerTargetAfter, defenderTargetAfter;
    }
    public class RoutePathSnapshot
    {
        public int RouteId;
        public int ExperienceRank = -1;
        public int Tier;
        public bool Transport;
        public string ActorTag;
        public int Amount;
        public List<string> Path;
    }
    private readonly Dictionary<string, Queue<RecruitQueueItem>> _recruitQueues = new();
    // Deniz bolgeleri birden fazla ulkenin ordusunu ayni anda tutabilir.
    // Kara vilayetleri mevcut ProvinceRuntimeData kaydini kullanmaya devam eder.
    private sealed class SeaTroopStackData
    {
        public int amount;
        public int tier = 1;
        public int experienceTier;
        public int battleWins = -1;
        public float morale = 75f;
        public bool isTransport;
    }
    private readonly Dictionary<string, Dictionary<string, SeaTroopStackData>> _seaTroopsByProvince = new Dictionary<string, Dictionary<string, SeaTroopStackData>>();
    // The legacy ProvinceRuntimeData army remains the primary stack; this stores
    // additional countries sharing a land province under military access.
    private readonly Dictionary<string, Dictionary<string, SeaTroopStackData>> _additionalLandTroopsByProvince = new Dictionary<string, Dictionary<string, SeaTroopStackData>>();

    // Technology and army experience are independent combat multipliers.
    // Experience: 3 / 5 / 7 destroyed enemy armies grant +5% / +10% / +15% attack and defense.
    // Tur sonu asker bakim maliyeti (asker basi)

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    public void ProcessUpkeepPhase()
    {
        ApplyArmyUpkeepCosts();
    }

    int recruitPhaseTurn = -1;
    public void ProcessProductionPhase()
    {
        int turn = TurnManager.Instance?.CurrentTurn ?? 1;
        if (recruitPhaseTurn == turn) return;
        recruitPhaseTurn = turn;
        ProcessRecruitQueues();
    }

    int movementPhaseTurn = -1;
    public void ProcessMovementPhase()
    {
        int turn = TurnManager.Instance?.CurrentTurn ?? 1;
        if (movementPhaseTurn == turn) return;
        movementPhaseTurn = turn;
        ProcessPendingMoveOrders();
        ResolveCoLocatedNavalBattles();
    }

    public bool QueueMoveTroops(string fromId, string toId, int amount)
    {
        return QueueMoveTroopsForCountry(GetDefaultMovementActor(fromId), fromId, toId, amount);
    }

    public bool QueueMoveTroopsForCountry(string actorTag, string fromId, string toId, int amount)
    {
        return QueueDirectMoveTroops(actorTag, fromId, toId, amount);
    }

    public bool QueueMultiMoveTroops(string fromId, string toId, int amount)
    {
        return QueueMultiMoveTroopsForCountry(GetDefaultMovementActor(fromId), fromId, toId, amount);
    }

    public bool QueueMultiMoveTroopsForCountry(string actorTag, string fromId, string toId, int amount)
    {
        if (IsCoastalFireOrder(actorTag, fromId, toId))
            return QueueDirectMoveTroops(actorTag, fromId, toId, amount);
        return QueueRouteMoveTroopsForCountry(actorTag, fromId, toId, amount);
    }

    bool QueueRouteMoveTroopsForCountry(string actorTag, string fromId, string toId, int amount,
        List<string> suppliedPath = null, bool sharedCommand = false, int commandTier = 0)
    {
        if (placingMovementOrder) return false;
        placingMovementOrder = true;
        try { return QueueRouteMoveTroopsCore(actorTag, fromId, toId, amount, suppliedPath, sharedCommand, commandTier); }
        finally { placingMovementOrder = false; }
    }

    bool QueueRouteMoveTroopsCore(string actorTag, string fromId, string toId, int amount,
        List<string> suppliedPath = null, bool sharedCommand = false, int commandTier = 0)
    {
        EconomyManager eco = EconomyManager.Instance;
        if (eco == null) return false;

        ProvinceRuntimeData fromR = eco.GetProvince(fromId);
        ProvinceRuntimeData toR = eco.GetProvince(toId);
        if (fromR == null || toR == null)
        {
            OnMoveFailed?.Invoke("Gecersiz vilayet veya deniz bolgesi!");
            return false;
        }

        if (!CanActorMoveFrom(actorTag, fromId, fromR))
        {
            OnMoveFailed?.Invoke("Bu ordunun sahibi hareket emrini veremez!");
            return false;
        }

        if (amount <= 0 || GetAvailableTroops(fromId, actorTag, fromR) < amount)
        {
            OnMoveFailed?.Invoke("Yetersiz asker!");
            return false;
        }

        List<string> path = suppliedPath;
        bool foundPath = path != null || TryBuildTransitPathForCountry(actorTag, fromId, toId, out path);
        if (!foundPath || path == null || path.Count < 2)
        {
            OnMoveFailed?.Invoke("Uzun hareket yolu bulunamadi!");
            return false;
        }

        int routeRank = GetArmyExperienceRank(fromId, actorTag);
        foreach (string step in path)
            if (step != fromId && !CanEnterWithExperience(actorTag, step, routeRank))
            { OnMoveFailed?.Invoke(ExperienceConflictMessage); return false; }
        if (!TryValidateTroopMovement(actorTag, path[0], path[1], amount, out _, out string firstStepReason))
        { if (!string.IsNullOrEmpty(firstStepReason)) OnMoveFailed?.Invoke(firstStepReason); return false; }
        float hpCost = GetRouteMovementHPCost(actorTag, fromId, path);
        if (float.IsInfinity(hpCost)) return false;
        var points = CountryActionPoints.Current;
        if (points == null || !points.TrySpendHP(actorTag, hpCost))
        { OnMoveFailed?.Invoke("Rota icin yeterli hareket puani (HP) yok."); return false; }
        _pendingRouteMoveOrders.Add(new PendingRouteMoveOrder
        {
            hasLandProfile = true, profileTransport = CommandTransport(fromId, actorTag), landExperienceRank = GetArmyExperienceRank(fromId, actorTag),
            sharedCommand = sharedCommand, commandTier = CommandTier(fromId, actorTag),
            paidHP = hpCost, hpPaidTurn = points.RenewedTurn,
            routeId = _nextRouteOrderId++,
            path = path,
            actorTag = actorTag,
            amount = amount,
            nextHopIndex = 0
        });

        MarkMovementOrdersChanged();
        PlayMovementOrderSound(actorTag, path[0], path[1]);
        OnTroopsMoveQueued?.Invoke(fromId, toId, amount);
        return true;
    }

    internal float GetRouteMovementHPCost(string actor, string sourceId, List<string> path)
    {
        if (path == null || path.Count < 2) return float.PositiveInfinity;
        int friendly = 0, hostile = 0;
        for (int i = 1; i < path.Count; i++)
        {
            if (!TryGetMovementHPCost(actor, path[i - 1], path[i], out float cost, -1, -1, sourceId))
                return float.PositiveInfinity;
            if (cost >= ActionPointRules.AssaultHP) hostile++; else friendly++;
        }
        return ActionPointRules.RouteHP(friendly, hostile);
    }

    public void CancelPendingMoveOrdersForCountry(string countryTag)
    {
        try
        {
            if (string.IsNullOrEmpty(countryTag)) return;

            var cancelledIds = CaptureCancelledMovementIds(countryTag, false);

            foreach (var order in _pendingMoveOrders)
                if (order != null && order.actorTag == countryTag)
                    CountryActionPoints.Current?.RefundHP(order.actorTag, order.paidHP, order.hpPaidTurn);
            foreach (var order in _pendingRouteMoveOrders)
                if (order != null && order.actorTag == countryTag && !RouteUsesSea(order) && order.nextHopIndex == 0)
                    CountryActionPoints.Current?.RefundHP(order.actorTag, order.paidHP, order.hpPaidTurn);
            _pendingMoveOrders.RemoveAll(order => order != null && order.actorTag == countryTag);
            // Existing country cancellation affects land orders; multi-turn sea routes retain their own cancellation rules.
            _pendingRouteMoveOrders.RemoveAll(order => order != null && order.actorTag == countryTag && !RouteUsesSea(order));
            _pendingMoveProcessingBuffer.RemoveAll(order => order != null && order.actorTag == countryTag);
            _pendingRouteMoveProcessingBuffer.RemoveAll(order => order != null && order.actorTag == countryTag && !RouteUsesSea(order));
            NotifyMovementCancelled(cancelledIds);
        }
        finally { MarkMovementOrdersChanged(); }
    }

    bool RouteUsesSea(PendingRouteMoveOrder order)
    {
        if (order == null || order.path == null) return false;

        MapManager map = MapManager.Instance;
        if (map == null) return false;
        for (int index = 0; index < order.path.Count; index++)
        {
            ProvinceData province = map.GetProvince(order.path[index]);
            if (province != null && province.IsSea) return true;
        }
        return false;
    }

    public bool TryGetMovementHPCost(string actor, string fromId, string toId, out float cost)
    {
        return TryGetMovementHPCost(actor, fromId, toId, out cost, -1);
    }

    // The map already computed the bounded BFS once for all highlighted targets.
    internal bool TryGetMilitaryPreviewHPCost(string actor, string fromId, string toId, int distance, out float cost)
        => TryGetMovementHPCost(actor, fromId, toId, out cost, -1, distance);

    internal bool TryGetMilitaryPreviewHPCost(WorldUnitRead unit, string targetId, int distance, out float cost)
    {
        using var profile = new ProfileScope(this, unit.ProvinceId, unit.OwnerTag, unit.Tier, unit.ExperienceTier, unit.IsTransport);
        return TryGetMilitaryPreviewHPCost(unit.OwnerTag, unit.ProvinceId, targetId, distance, out cost);
    }

    // Read-only route preview for a future army, including recruits not yet present.
    public bool TryGetPlannedLandMovementHPCost(string actor, string fromId, string toId,
        int experienceRank, out float cost)
    {
        cost = 0f;
        if (MapManager.Instance?.GetProvince(fromId)?.IsLand != true
            || MapManager.Instance?.GetProvince(toId)?.IsLand != true
            || EconomyManager.Instance?.GetProvince(fromId)?.RebellionState == RebellionState.Active) return false;
        return TryGetMovementHPCost(actor, fromId, toId, out cost, experienceRank);
    }

    bool TryGetMovementHPCost(string actor, string fromId, string toId, out float cost, int plannedRank,
        int previewDistance = -1, string routeSourceId = null)
    {
        cost = 0f;
        var map = MapManager.Instance; var economy = EconomyManager.Instance;
        var from = map?.GetProvince(fromId); var to = map?.GetProvince(toId);
        if (string.IsNullOrEmpty(actor) || from == null || to == null || economy == null) return false;
        if (fromId == toId)
        {
            if (!CanAttackFleetInSameProvince(actor, fromId)) return false;
            cost = ActionPointRules.AssaultHP;
            return true;
        }
        if (from.IsLand && economy.GetProvince(fromId)?.RebellionState == RebellionState.Active) return false;
        string profileId = routeSourceId ?? fromId;
        bool profileAtSea = map.GetProvince(profileId)?.IsSea == true;
        LandTroopStack landSource = GetCommandLandStack(profileId, actor);
        SeaTroopStack seaSource = from.IsSea ? (profileAtSea ? GetSeaTroopStack(profileId, actor)
            : new SeaTroopStack(actor, landSource.Amount, landSource.Tier, landSource.ExperienceTier,
                landSource.Morale, landSource.BattleWins, true)) : default;
        bool handled = false;
        bool special = routeSourceId == null && TryGetSpecialMilitaryOrderCost(actor, from, to, out handled, out cost, previewDistance);
        if (handled) return special;
        if (from.IsSea && to.IsLand && !NavalRules.CanDisembark(seaSource.Tier, seaSource.IsTransport)) return false;
        bool adjacent = false;
        foreach (string id in GetTransitNeighbors(fromId)) if (id == toId) { adjacent = true; break; }
        if (!adjacent) return false;
        var diplomacy = DiplomacyManager.Instance;
        if (to.IsSea)
        {
            if (!CanEnterSeaProvince(actor, fromId, toId)) return false;
            if (!CanEnterSeaWithTransport(actor, toId, !from.IsSea || seaSource.IsTransport)) return false;
        }
        else if (to.OwnerTag != actor && diplomacy?.IsAtWar(actor, to.OwnerTag) != true
            && diplomacy?.IsMilitaryAccessActive(actor, to.OwnerTag) != true) return false;
        bool hostile = to.IsLand && to.ControllerTag != actor
            && diplomacy?.IsAtWar(actor, to.ControllerTag) == true;
        if (!hostile && to.IsLand)
            foreach (var stack in GetLandTroopStacks(toId))
                if (stack.OwnerTag != actor && diplomacy?.IsAtWar(actor, stack.OwnerTag) == true) { hostile = true; break; }
        if (!hostile && to.IsSea)
            foreach (var stack in GetSeaTroopStacks(toId))
                if (stack.OwnerTag != actor && diplomacy?.IsAtWar(actor, stack.OwnerTag) == true) { hostile = true; break; }
        if ((plannedRank >= 0 || (profileAtSea ? GetSeaTroopCount(profileId, actor) : landSource.Amount) > 0) &&
            !CanEnterWithExperience(actor, toId, plannedRank >= 0 ? plannedRank : GetArmyExperienceRank(profileId, actor)))
            return false;
        int sourceTier = profileAtSea ? GetSeaTroopStack(profileId, actor).Tier : landSource.Tier;
        if (sourceTier > 0 && !CanShareUnitTier(toId, actor, sourceTier)) return false;
        cost = hostile ? ActionPointRules.AssaultHP : ActionPointRules.FriendlyMovementHP;
        return true;
    }

    bool QueueDirectMoveTroops(string actorTag, string fromId, string toId, int amount, ArmyActionRequest command = null)
    {
        if (placingMovementOrder) return false;
        placingMovementOrder = true;
        try { return QueueDirectMoveTroopsCore(actorTag, fromId, toId, amount, command); }
        finally { placingMovementOrder = false; }
    }

    bool QueueDirectMoveTroopsCore(string actorTag, string fromId, string toId, int amount, ArmyActionRequest command = null)
    {
        EconomyManager eco = EconomyManager.Instance;
        if (eco == null) return false;

        ProvinceRuntimeData fromR = eco.GetProvince(fromId);
        ProvinceRuntimeData toR = eco.GetProvince(toId);
        if (fromR == null || toR == null)
        {
            OnMoveFailed?.Invoke("Gecersiz vilayet veya deniz bolgesi!");
            return false;
        }
        if (!CanActorMoveFrom(actorTag, fromId, fromR))
        {
            OnMoveFailed?.Invoke("Bu ordunun sahibi hareket emrini veremez!");
            return false;
        }
        if (amount <= 0 || GetAvailableTroops(fromId, actorTag, fromR) < amount)
        {
            OnMoveFailed?.Invoke("Yetersiz asker!");
            return false;
        }
        if (!IsCoastalFireOrder(actorTag, fromId, toId) && !CanEnterWithExperience(actorTag, toId, GetArmyExperienceRank(fromId, actorTag)))
        { OnMoveFailed?.Invoke(ExperienceConflictMessage); return false; }
        if (!TryValidateTroopMovement(actorTag, fromId, toId, amount, out _, out string validationReason))
        { if (!string.IsNullOrEmpty(validationReason)) OnMoveFailed?.Invoke(validationReason); return false; }
        var points = CountryActionPoints.Current;
        if (!TryGetMovementHPCost(actorTag, fromId, toId, out float hpCost)
            || points == null || !points.TrySpendHP(actorTag, hpCost))
        { OnMoveFailed?.Invoke("Gecersiz hareket veya yetersiz hareket puani (HP)."); return false; }
        // UI tarafinda ok ve emir mesaji kalabilsin diye sadece emir kaydi atiyoruz.
        _pendingMoveOrders.Add(new PendingMoveOrder
        {
            hasLandProfile = true, profileTransport = CommandTransport(fromId, actorTag), landExperienceRank = GetArmyExperienceRank(fromId, actorTag),
            sharedCommand = command != null, commandKind = command?.Kind ?? default, commandTier = CommandTier(fromId, actorTag),
            paidHP = hpCost, hpPaidTurn = points.RenewedTurn,
            routeId = _nextRouteOrderId++,
            actorTag = actorTag,
            fromId = fromId,
            toId = toId,
            amount = amount
        });
        MarkMovementOrdersChanged();
        PlayMovementOrderSound(actorTag, fromId, toId);
        OnTroopsMoveQueued?.Invoke(fromId, toId, amount);
        return true;
    }

    void PlayMovementOrderSound(string actorTag, string fromId, string toId)
    {
        if (!SoundEffectManager.IsLocalPlayer(actorTag) || (TurnManager.Instance != null && TurnManager.Instance.IsTransitioning)) return;
        ProvinceData from = MapManager.Instance?.GetProvince(fromId);
        if (from != null && from.IsSea) SoundEffectManager.Play(SoundEffectManager.Effect.ShipMove);
        else SoundEffectManager.Play(SoundEffectManager.Effect.LandArmyMove);
    }

    void ProcessPendingMoveOrders()
    {
        EconomyManager eco = EconomyManager.Instance;
        string playerTag = CountryManager.Instance?.PlayerTag;
        if (eco == null || CountryManager.Instance == null) return;

        _capturedProvinceIdsThisTurn.Clear();

        if (_pendingMoveOrders.Count > 0)
        {
            _pendingMoveProcessingBuffer.Clear();
            _pendingMoveProcessingBuffer.AddRange(_pendingMoveOrders);
            _pendingMoveOrders.Clear();

            for (int i = 0; i < _pendingMoveProcessingBuffer.Count; i++)
            {
                PendingMoveOrder o = _pendingMoveProcessingBuffer[i];
                if (o == null) continue;
                // Discard pre-removal bot commands, including commands restored from saves.
                if (o.actorTag != playerTag && !o.sharedCommand)
                {
                    CountryActionPoints.Current?.RefundHP(o.actorTag, o.paidHP, o.hpPaidTurn);
                    continue;
                }

                string actorTag = o.actorTag ?? string.Empty;
                if (!_pendingMoveOrdersByActor.TryGetValue(actorTag, out List<PendingMoveOrder> orders))
                {
                    orders = new List<PendingMoveOrder>();
                    _pendingMoveOrdersByActor[actorTag] = orders;
                    _pendingMoveActors.Add(actorTag);
                }
                orders.Add(o);
            }

            // Her turda ulkeler deterministik olarak farkli bir inisiyatif sirasi alir.
            // Her emir, kendisinden onceki emirlerin biraktigi guncel kontrol ve ordularla cozulur.
            int currentTurn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 0;
            _pendingMoveActors.Sort((left, right) =>
            {
                uint leftInitiative = GetTurnInitiative(left, currentTurn);
                uint rightInitiative = GetTurnInitiative(right, currentTurn);
                int comparison = leftInitiative.CompareTo(rightInitiative);
                return comparison != 0 ? comparison : string.CompareOrdinal(left, right);
            });

            for (int actorIndex = 0; actorIndex < _pendingMoveActors.Count; actorIndex++)
            {
                List<PendingMoveOrder> orders = _pendingMoveOrdersByActor[_pendingMoveActors[actorIndex]];
                orders.Sort((left, right) => left.routeId.CompareTo(right.routeId));
                for (int orderIndex = 0; orderIndex < orders.Count; orderIndex++)
                {
                    PendingMoveOrder o = orders[orderIndex];
                    using var profileScope = new ProfileScope(this, o.fromId, o.actorTag, o.commandTier,
                        o.hasLandProfile ? o.landExperienceRank : -1, o.hasLandProfile ? (bool?)o.profileTransport : null);
                    GameplayActionValidation validation = null;
                    resolvingMovementOrderId = o.routeId;
                    bool applied;
                    try {
                        RetargetBotNavalOrder(o);
                        validation = o.sharedCommand ? EvaluateArmyAction(new ArmyActionRequest(o.actorTag,
                            o.fromId, o.toId, o.amount, o.commandTier, o.commandKind,
                            o.hasLandProfile ? o.landExperienceRank : -1, o.hasLandProfile ? (bool?)o.profileTransport : null), true) : null;
                        applied = (validation == null || validation.Legal) && ExecuteCommandMovement(o.actorTag, o.fromId, o.toId, o.amount,
                        o.sharedCommand && o.commandKind == ArmyActionKind.LandAttack ? o.routeId : 0,
                         o.sharedCommand && (o.commandKind == ArmyActionKind.NavalAttack || o.commandKind == ArmyActionKind.Bombardment) ? o.routeId : 0); }
                    finally { resolvingMovementOrderId = 0; resolvingLandRank = -1; }
                    if (!applied)
                        CountryActionPoints.Current?.RefundHP(o.actorTag, o.paidHP, o.hpPaidTurn);
                    if (o.sharedCommand) OnCommandMovementResolved?.Invoke(new GameplayActionOutcome(
                        applied ? ActionOutcomeKind.Applied : ActionOutcomeKind.FailedDuringResolution,
                        applied ? validation : new GameplayActionValidation(validation != null && !validation.Legal
                            ? validation.Failure : ActionFailure.ResolutionRejected,
                            validation != null && !validation.Legal ? validation.Reason : "Hareket güncel dünyada çözülemedi."), o.routeId));
                }
            }

            _pendingMoveProcessingBuffer.Clear();
            _pendingMoveOrdersByActor.Clear();
            _pendingMoveActors.Clear();
            // Direct-only turns must also release resolved orders from the bot read cache.
            MarkMovementOrdersChanged();
        }

        if (_pendingRouteMoveOrders.Count == 0) return;

        _pendingRouteMoveProcessingBuffer.Clear();
        _pendingRouteMoveProcessingBuffer.AddRange(_pendingRouteMoveOrders);
        _pendingRouteMoveOrders.Clear();
        _pendingRouteMoveProcessingBuffer.Sort((left, right) => left.routeId.CompareTo(right.routeId));

        for (int i = 0; i < _pendingRouteMoveProcessingBuffer.Count; i++)
        {
            PendingRouteMoveOrder order = _pendingRouteMoveProcessingBuffer[i];
            if (order == null || order.path == null || order.path.Count < 2) continue;
            using var profileScope = new ProfileScope(this, order.path[order.nextHopIndex], order.actorTag, order.commandTier,
                order.hasLandProfile ? order.landExperienceRank : -1, order.hasLandProfile ? (bool?)order.profileTransport : null);
            resolvingRoute = order;
            try
            {
                if (order.actorTag != playerTag && !order.sharedCommand)
                {
                    CountryActionPoints.Current?.RefundHP(order.actorTag, order.paidHP, order.hpPaidTurn);
                    continue;
                }
                if (order.nextHopIndex >= order.path.Count - 1) continue;

                string fromId = order.path[order.nextHopIndex];
                string toId = order.path[order.nextHopIndex + 1];

                // A repeated phase call or a merged arriving army must wait for the next turn,
                // without losing its remaining route or gaining an extra movement step.
                if (GetAvailableTroopsForCountry(fromId, order.actorTag) < order.amount)
                {
                    _pendingRouteMoveOrders.Add(order);
                    continue;
                }

                int currentTier = IsSeaProvince(fromId) ? GetSeaTroopStack(fromId, order.actorTag).Tier
                    : GetCommandLandStack(fromId, order.actorTag).Tier;
                int hops = 1;
                if (IsCombatFleet(fromId, order.actorTag))
                {
                    int budget = Math.Min(MilitaryTierRules.ShipRange(currentTier), order.path.Count - 1 - order.nextHopIndex);
                    for (int step = 1; step <= budget; step++)
                    {
                        string next = order.path[order.nextHopIndex + step];
                        string previous = order.path[order.nextHopIndex + step - 1];
                        if (!IsSeaProvince(next) || !CanTransitStep(order.actorTag, previous, next, fromId)) break;
                        hops = step;
                        if (HasHostileFleetOrTransport(next, order.actorTag)) break;
                    }
                    toId = order.path[order.nextHopIndex + hops];
                }
                resolvingMovementOrderId = order.routeId;
                bool applied;
                try { applied = (!order.sharedCommand || currentTier == order.commandTier)
                    && MoveTroopsTransit(order, order.actorTag, fromId, toId, order.amount, hops); }
                finally { resolvingMovementOrderId = 0; }
                if (applied)
                {
                    if (order.nextHopIndex < order.path.Count - 1)
                    {
                        _pendingRouteMoveOrders.Add(order);
                    }
                }
                else if (order.nextHopIndex == 0)
                    CountryActionPoints.Current?.RefundHP(order.actorTag, order.paidHP, order.hpPaidTurn);
                if (order.sharedCommand) OnCommandMovementResolved?.Invoke(new GameplayActionOutcome(
                    applied ? (order.nextHopIndex < order.path.Count - 1 ? ActionOutcomeKind.Queued : ActionOutcomeKind.Applied)
                        : ActionOutcomeKind.FailedDuringResolution,
                    new GameplayActionValidation(applied ? ActionFailure.None : ActionFailure.ResolutionRejected,
                        applied ? "Rota adımı çözüldü." : "Rota güncel dünyada çözülemedi."), order.routeId));
            }
            finally { resolvingLandRank = -1; resolvingRoute = null; }
        }

        _pendingRouteMoveProcessingBuffer.Clear();
        MarkMovementOrdersChanged();
    }

    public bool CanMoveFrom(string provinceId)
    {
        return GetMovementAvailability(provinceId, GetDefaultMovementActor(provinceId)).CanIssueMove;
    }

    /// <summary>
    /// UI ve emir verenler icin konum/aktor bazli tek hareket okuma noktasi.
    /// Deniz askerleri ProvinceRuntimeData yerine deniz yiginindan okunur.
    /// </summary>
    public MovementAvailability GetMovementAvailability(string provinceId, string actorTag)
    {
        ProvinceRuntimeData runtime = EconomyManager.Instance?.GetProvince(provinceId);
        if (runtime == null || string.IsNullOrEmpty(actorTag))
            return new MovementAvailability(0, false, string.Empty);

        if (IsSeaProvince(provinceId))
        {
            int seaTroops = GetAvailableTroops(provinceId, actorTag, runtime);
            bool canMove = seaTroops > 0;
            return new MovementAvailability(seaTroops, canMove, seaTroops > 0 ? actorTag : string.Empty);
        }

        string troopOwner = GetLandTroopCount(provinceId, actorTag) > 0 ? actorTag : runtime.TroopOwnerTag;
        if (string.IsNullOrEmpty(troopOwner))
            troopOwner = MapManager.Instance?.GetProvince(provinceId)?.OwnerTag ?? string.Empty;

        int troops = GetAvailableTroops(provinceId, actorTag, runtime);
        bool canIssue = troops > 0
            && runtime.RebellionState != RebellionState.Active;
        return new MovementAvailability(troops, canIssue, troopOwner);
    }

    public List<LandTroopStack> GetLandTroopStacks(string provinceId)
    {
        List<LandTroopStack> result = new List<LandTroopStack>();
        GetLandTroopStacks(provinceId, result);
        return result;
    }

    public void GetLandTroopStacks(string provinceId, List<LandTroopStack> result)
    {
        if (result == null) return;
        result.Clear();
        ProvinceRuntimeData runtime = EconomyManager.Instance?.GetProvince(provinceId);
        if (runtime != null && runtime.Troops > 0)
        {
            string ownerTag = runtime.TroopOwnerTag;
            if (string.IsNullOrEmpty(ownerTag)) ownerTag = MapManager.Instance?.GetProvince(provinceId)?.OwnerTag;
            if (!string.IsNullOrEmpty(ownerTag))
                result.Add(new LandTroopStack(ownerTag, runtime.Troops, runtime.UnitTier,
                    runtime.ExperienceTier, runtime.Morale, runtime.BattleWins));
        }

        if (!string.IsNullOrEmpty(provinceId) &&
            _additionalLandTroopsByProvince.TryGetValue(provinceId, out Dictionary<string, SeaTroopStackData> stacks))
        {
            foreach (var entry in stacks)
                if (!string.IsNullOrEmpty(entry.Key) && entry.Value != null && entry.Value.amount > 0)
                    result.Add(new LandTroopStack(LandStackOwner(entry.Key), entry.Value.amount, entry.Value.tier,
                        entry.Value.experienceTier, entry.Value.morale, entry.Value.battleWins));
        }
        if (result.Count > 1)
            result.Sort((left, right) =>
            {
                int ownerOrder = string.CompareOrdinal(left.OwnerTag, right.OwnerTag);
                if (ownerOrder != 0) return ownerOrder;
                string primaryOwner = !string.IsNullOrEmpty(runtime?.TroopOwnerTag) ? runtime.TroopOwnerTag : MapManager.Instance?.GetProvince(provinceId)?.OwnerTag;
                bool leftPrimary = runtime != null && runtime.Troops > 0 && left.OwnerTag == primaryOwner && left.Tier == runtime.UnitTier && left.ExperienceTier == runtime.ExperienceTier;
                bool rightPrimary = runtime != null && runtime.Troops > 0 && right.OwnerTag == primaryOwner && right.Tier == runtime.UnitTier && right.ExperienceTier == runtime.ExperienceTier;
                if (leftPrimary != rightPrimary) return leftPrimary ? -1 : 1;
                int tierOrder = left.Tier.CompareTo(right.Tier);
                return tierOrder != 0 ? tierOrder : left.ExperienceTier.CompareTo(right.ExperienceTier);
            });
    }

    public int GetLandTroopCount(string provinceId, string ownerTag)
    {
        if (string.IsNullOrEmpty(provinceId) || string.IsNullOrEmpty(ownerTag)) return 0;
        int total = 0;
        ProvinceRuntimeData runtime = EconomyManager.Instance?.GetProvince(provinceId);
        string primaryOwner = runtime?.TroopOwnerTag;
        if (string.IsNullOrEmpty(primaryOwner)) primaryOwner = MapManager.Instance?.GetProvince(provinceId)?.OwnerTag;
        if (runtime != null && runtime.Troops > 0 && primaryOwner == ownerTag) total += runtime.Troops;
        if (_additionalLandTroopsByProvince.TryGetValue(provinceId, out Dictionary<string, SeaTroopStackData> stacks))
            foreach (var entry in stacks)
                if (LandStackOwner(entry.Key) == ownerTag && entry.Value != null) total += Mathf.Max(0, entry.Value.amount);
        return total;
    }

    public int GetAdditionalLandTroopCount(string ownerTag)
    {
        if (string.IsNullOrEmpty(ownerTag)) return 0;
        int total = 0;
        foreach (var provinceEntry in _additionalLandTroopsByProvince)
            if (provinceEntry.Value != null)
                foreach (var entry in provinceEntry.Value)
                    if (LandStackOwner(entry.Key) == ownerTag && entry.Value != null) total += Mathf.Max(0, entry.Value.amount);
        return total;
    }

    public List<LandTroopStackSaveItem> ExportAdditionalLandTroopState()
    {
        List<LandTroopStackSaveItem> result = new List<LandTroopStackSaveItem>();
        foreach (var provinceEntry in _additionalLandTroopsByProvince)
            foreach (var stackEntry in provinceEntry.Value)
            {
                SeaTroopStackData stack = stackEntry.Value;
                if (string.IsNullOrEmpty(provinceEntry.Key) || string.IsNullOrEmpty(stackEntry.Key) || stack == null || stack.amount <= 0) continue;
                result.Add(new LandTroopStackSaveItem { provinceId = provinceEntry.Key, ownerTag = LandStackOwner(stackEntry.Key),
                    amount = stack.amount, tier = stack.tier, experienceTier = stack.experienceTier, morale = stack.morale, battleWins = stack.battleWins });
            }
        return result;
    }

    public bool ImportAdditionalLandTroopState(List<LandTroopStackSaveItem> savedStacks)
    {
        FinanceWorldRevision.Changed();
        var removedLocations = new List<string>(_additionalLandTroopsByProvince.Keys);
        _additionalLandTroopsByProvince.Clear();
        foreach (string id in removedLocations) FinanceWorldRevision.ProvinceChanged(id);
        if (savedStacks == null) return true;
        foreach (LandTroopStackSaveItem saved in savedStacks)
        {
            if (saved == null || string.IsNullOrEmpty(saved.provinceId) || string.IsNullOrEmpty(saved.ownerTag) || saved.amount <= 0) continue;
            AddAdditionalLandTroops(saved.provinceId, saved.ownerTag, saved.amount,
                saved.tier <= 0 ? 1 : saved.tier, saved.experienceTier, saved.morale, saved.battleWins);
        }
        return true;
    }

    void AddAdditionalLandTroops(string provinceId, string ownerTag, int amount, int tier, int experienceTier, float morale, int battleWins = -1)
    {
        FinanceWorldRevision.Changed();
        if (string.IsNullOrEmpty(provinceId) || string.IsNullOrEmpty(ownerTag) || amount <= 0) return;
        battleWins = ArmyExperienceRules.NormalizeWins(experienceTier, battleWins);
        experienceTier = ArmyExperienceRules.RankForWins(battleWins);
        if (!CanShareExperience(provinceId, experienceTier)) return;
        if (!_additionalLandTroopsByProvince.TryGetValue(provinceId, out Dictionary<string, SeaTroopStackData> stacks))
            _additionalLandTroopsByProvince[provinceId] = stacks = new Dictionary<string, SeaTroopStackData>();
        string profileKey = LandProfileKey(ownerTag, tier, experienceTier);
        if (!stacks.TryGetValue(profileKey, out SeaTroopStackData stack) || stack == null)
        {
            stacks[profileKey] = new SeaTroopStackData { amount = amount, tier = Mathf.Clamp(tier, 1, 3),
                experienceTier = ArmyExperienceRules.RankForWins(ArmyExperienceRules.NormalizeWins(experienceTier, battleWins)),
                battleWins = ArmyExperienceRules.NormalizeWins(experienceTier, battleWins), morale = Mathf.Clamp(morale, 0f, 100f) };
            FinanceWorldRevision.ProvinceChanged(provinceId);
            return;
        }
        int oldAmount = Mathf.Max(0, stack.amount);
        int newAmount = oldAmount + amount;
        stack.tier = Mathf.Clamp(Mathf.RoundToInt(((long)oldAmount * stack.tier + (long)amount * tier) / (float)Mathf.Max(1, newAmount)), 1, 3);
        stack.battleWins = ArmyExperienceRules.MergeWins(oldAmount, stack.battleWins, amount, ArmyExperienceRules.NormalizeWins(experienceTier, battleWins));
        stack.experienceTier = ArmyExperienceRules.RankForWins(stack.battleWins);
        stack.morale = Mathf.Clamp((oldAmount * stack.morale + amount * morale) / Mathf.Max(1f, newAmount), 0f, 100f);
        stack.amount = newAmount;
        FinanceWorldRevision.ProvinceChanged(provinceId);
    }

    bool RemoveLandTroops(string provinceId, string ownerTag, int amount)
    {
        FinanceWorldRevision.Changed();
        if (amount <= 0 || GetLandTroopCount(provinceId, ownerTag) < amount) return false;
        if (GetCommandLandStack(provinceId, ownerTag).Amount < amount) return false;
        ProvinceRuntimeData runtime = EconomyManager.Instance?.GetProvince(provinceId);
        string primaryOwner = runtime?.TroopOwnerTag;
        if (string.IsNullOrEmpty(primaryOwner)) primaryOwner = MapManager.Instance?.GetProvince(provinceId)?.OwnerTag;
        if (runtime != null && runtime.Troops > 0 && primaryOwner == ownerTag
            && MatchesCommandProfile(provinceId, ownerTag, runtime.UnitTier, runtime.ExperienceTier))
        {
            int removed = Mathf.Min(amount, runtime.Troops);
            runtime.Troops -= removed;
            amount -= removed;
            if (runtime.Troops <= 0) { runtime.ClearTroopOwnerTag(); runtime.SetProgressStats(runtime.SuccessfulMoves, 0); }
        }
        if (amount > 0 && _additionalLandTroopsByProvince.TryGetValue(provinceId, out Dictionary<string, SeaTroopStackData> stacks))
        {
            var keys = new List<string>(stacks.Keys);
            keys.Sort((left, right) =>
            {
                int tierOrder = stacks[left].tier.CompareTo(stacks[right].tier);
                return tierOrder != 0 ? tierOrder : stacks[left].experienceTier.CompareTo(stacks[right].experienceTier);
            });
            foreach (string key in keys)
            {
                if (amount <= 0) break;
                if (LandStackOwner(key) != ownerTag || stacks[key] == null) continue;
                if (!MatchesCommandProfile(provinceId, ownerTag, stacks[key].tier, stacks[key].experienceTier)) continue;
                int removed = Math.Min(amount, stacks[key].amount);
                stacks[key].amount -= removed; amount -= removed;
                if (stacks[key].amount <= 0) stacks.Remove(key);
            }
            if (stacks.Count == 0) _additionalLandTroopsByProvince.Remove(provinceId);
        }
        FinanceWorldRevision.ProvinceChanged(provinceId); return true;
    }

    bool SetAdditionalLandStackState(string provinceId, string ownerTag, int amount, int tier, int experienceTier, float morale, int battleWins = -1, int originalRank = -1)
    {
        FinanceWorldRevision.Changed();
        string key = FindAdditionalLandKey(provinceId, ownerTag, tier, originalRank);
        if (key == null || !_additionalLandTroopsByProvince.TryGetValue(provinceId, out var stacks)) return false;
        stacks.Remove(key);
        if (stacks.Count == 0) _additionalLandTroopsByProvince.Remove(provinceId);
        if (amount > 0) AddAdditionalLandTroops(provinceId, ownerTag, amount, tier, experienceTier, morale, battleWins);
        FinanceWorldRevision.ProvinceChanged(provinceId); return true;
    }

    public List<SeaTroopStack> GetSeaTroopStacks(string seaProvinceId)
    {
        List<SeaTroopStack> result = new List<SeaTroopStack>();
        if (string.IsNullOrEmpty(seaProvinceId)) return result;

        if (!_seaTroopsByProvince.TryGetValue(seaProvinceId, out Dictionary<string, SeaTroopStackData> stacks))
        {
            var legacy = EconomyManager.Instance?.GetProvince(seaProvinceId);
            if (legacy != null && legacy.Troops > 0 && !string.IsNullOrEmpty(legacy.TroopOwnerTag))
                result.Add(new SeaTroopStack(legacy.TroopOwnerTag, legacy.Troops, legacy.UnitTier,
                    legacy.ExperienceTier, legacy.Morale, legacy.BattleWins));
            return result;
        }

        foreach (var entry in stacks)
        {
            if (!string.IsNullOrEmpty(entry.Key) && entry.Value != null && entry.Value.amount > 0)
                result.Add(new SeaTroopStack(LandStackOwner(entry.Key), entry.Value.amount, entry.Value.tier,
                    entry.Value.experienceTier, entry.Value.morale, entry.Value.battleWins, entry.Value.isTransport));
        }
        result.Sort((left, right) => {
            int order = string.CompareOrdinal(left.OwnerTag, right.OwnerTag);
            if (order == 0) order = left.Tier.CompareTo(right.Tier);
            if (order == 0) order = left.ExperienceTier.CompareTo(right.ExperienceTier);
            return order != 0 ? order : left.IsTransport.CompareTo(right.IsTransport);
        });
        return result;
    }

    public int GetSeaTroopCount(string seaProvinceId, string ownerTag)
    {
        if (string.IsNullOrEmpty(seaProvinceId) || string.IsNullOrEmpty(ownerTag)) return 0;
        long total = 0;
        foreach (var stack in GetSeaTroopStacks(seaProvinceId)) if (stack.OwnerTag == ownerTag) total += stack.Amount;
        return (int)Math.Min(int.MaxValue, total);
    }

    public List<SeaTroopStackSaveItem> ExportSeaTroopState()
    {
        List<SeaTroopStackSaveItem> result = new List<SeaTroopStackSaveItem>();
        foreach (var provinceEntry in _seaTroopsByProvince)
        {
            foreach (var stackEntry in provinceEntry.Value)
            {
                if (string.IsNullOrEmpty(stackEntry.Key) || stackEntry.Value == null || stackEntry.Value.amount <= 0) continue;
                result.Add(new SeaTroopStackSaveItem
                {
                    seaProvinceId = provinceEntry.Key,
                    ownerTag = LandStackOwner(stackEntry.Key),
                    amount = stackEntry.Value.amount,
                    tier = stackEntry.Value.tier,
                    experienceTier = stackEntry.Value.experienceTier,
                    morale = stackEntry.Value.morale,
                    battleWins = stackEntry.Value.battleWins,
                    isTransport = stackEntry.Value.isTransport
                });
            }
        }
        return result;
    }

    public void ImportSeaTroopState(List<SeaTroopStackSaveItem> savedStacks)
    {
        FinanceWorldRevision.Changed();
        var removedLocations = new List<string>(_seaTroopsByProvince.Keys);
        _seaTroopsByProvince.Clear();
        foreach (string id in removedLocations) FinanceWorldRevision.ProvinceChanged(id);
        if (savedStacks == null) return;

        foreach (SeaTroopStackSaveItem saved in savedStacks)
        {
            if (saved == null || string.IsNullOrEmpty(saved.seaProvinceId) || string.IsNullOrEmpty(saved.ownerTag) || saved.amount <= 0)
                continue;
            AddSeaTroops(saved.seaProvinceId, saved.ownerTag, saved.amount,
                saved.tier <= 0 ? 1 : saved.tier, saved.experienceTier,
                saved.morale, saved.battleWins, saved.isTransport);
        }
    }

    public void RecruitTroops(string provinceId, string ownerTag, int amount)
    {
        RecruitTroopsWithTier(provinceId, ownerTag, amount, 1);
    }

    /// <summary>
    /// Building-gated tier production uses the existing manpower and training queue.
    /// </summary>
    public void RecruitTroopsWithTier(string provinceId, string ownerTag, int amount, int requestedTier)
    {
        RecruitTroopsWithTier(provinceId, ownerTag, amount, requestedTier, false);
    }

    // Eski çağrı imzası korunur; acil seferberlik ayrı bir üretim politikası çalıştırmaz.
    public void RecruitTroopsWithTier(string provinceId, string ownerTag, int amount, int requestedTier, bool emergencyMobilization)
    { TryRecruitTroopsWithTier(provinceId, ownerTag, amount, requestedTier); }

    public RecruitmentResult TryRecruitTroopsWithTier(string provinceId, string ownerTag, int amount, int requestedTier)
    {
        // Oyuncunun mevcut kısmi üretim davranışı korunur; açık komut sözleşmesi miktarı değiştirmez.
        int actual = Math.Min(amount, GetRecruitableTroops(provinceId, ownerTag, requestedTier));
        var request = new RecruitmentActionRequest(ownerTag, provinceId, actual, requestedTier);
        var quote = GameplayActionCommands.Evaluate(request);
        if (!quote.Legal) return RecruitmentFailure(quote.Reason);
        var outcome = GameplayActionCommands.Execute(request, quote.Cost);
        return outcome.Kind == ActionOutcomeKind.Queued ? new RecruitmentResult(actual, (float)quote.Cost.Money, "")
            : RecruitmentFailure(outcome.Validation.Reason);
    }

    public bool TryBuildTransitPath(string fromId, string toId, out List<string> path)
    {
        return TryBuildTransitPathForCountry(GetDefaultMovementActor(fromId), fromId, toId, out path);
    }

    public bool TryBuildTransitPathForCountry(string actorTag, string fromId, string toId, out List<string> path,
        Func<string, bool> allowedStep = null)
    {
        path = null;
        if (string.IsNullOrEmpty(fromId) || string.IsNullOrEmpty(toId) || fromId == toId) return false;

        MapManager mm = MapManager.Instance;
        if (mm == null) return false;

        ProvinceData start = mm.GetProvince(fromId);
        ProvinceData goal = mm.GetProvince(toId);
        if (start == null || goal == null || (allowedStep != null && (!allowedStep(fromId) || !allowedStep(toId)))) return false;
        if (string.IsNullOrEmpty(actorTag)) return false;
        Queue<string> queue = new Queue<string>();
        Dictionary<string, string> cameFrom = new Dictionary<string, string>();
        HashSet<string> visited = new HashSet<string>();

        queue.Enqueue(fromId);
        visited.Add(fromId);

        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            if (current == toId) break;

            IReadOnlyList<string> neighbors = GetTransitNeighbors(current);
            for (int neighborIndex = 0; neighborIndex < neighbors.Count; neighborIndex++)
            {
                string next = neighbors[neighborIndex];
                if (visited.Contains(next) || (allowedStep != null && !allowedStep(next))) continue;
                if (IsCombatFleet(fromId, actorTag) && (!IsSeaProvince(next)
                    || (next != toId && HasHostileFleetOrTransport(next, actorTag)))) continue;
                if (!CanTransitStep(actorTag, current, next, fromId) ||
                    !CanEnterWithExperience(actorTag, next, GetArmyExperienceRank(fromId, actorTag))) continue;

                visited.Add(next);
                cameFrom[next] = current;
                queue.Enqueue(next);
            }
        }

        if (!visited.Contains(toId)) return false;

        List<string> result = new List<string>();
        string step = toId;
        result.Add(step);
        while (cameFrom.TryGetValue(step, out string prev))
        {
            result.Add(prev);
            step = prev;
        }
        result.Reverse();

        if (result.Count < 2) return false;
        path = result;
        return true;
    }

    internal readonly struct TransitPathMetrics
    {
        public readonly int Hops;
        public readonly bool ContainsSea;

        public TransitPathMetrics(int hops, bool containsSea)
        {
            Hops = hops;
            ContainsSea = containsSea;
        }
    }

    // A local BFS tree for one source, with the same neighbor order and transit
    // rules as TryBuildTransitPathForCountry. Do not reuse after state changes.
    internal Dictionary<string, TransitPathMetrics> BuildTransitMetricsForCountry(
        string actorTag, string fromId, List<string> targetIds)
    {
        var metrics = new Dictionary<string, TransitPathMetrics>();
        MapManager map = MapManager.Instance;
        if (map == null || string.IsNullOrEmpty(actorTag) || string.IsNullOrEmpty(fromId) || targetIds == null)
            return metrics;
        ProvinceData start = map.GetProvince(fromId);
        if (start == null) return metrics;

        var remaining = new HashSet<string>();
        foreach (string targetId in targetIds)
            if (!string.IsNullOrEmpty(targetId) && targetId != fromId && map.GetProvince(targetId) != null)
                remaining.Add(targetId);
        if (remaining.Count == 0) return metrics;

        var queue = new Queue<string>();
        metrics[fromId] = new TransitPathMetrics(0, start.IsSea);
        queue.Enqueue(fromId);
        while (queue.Count > 0 && remaining.Count > 0)
        {
            string current = queue.Dequeue();
            TransitPathMetrics previous = metrics[current];
            IReadOnlyList<string> neighbors = GetTransitNeighbors(current);
            for (int neighborIndex = 0; neighborIndex < neighbors.Count; neighborIndex++)
            {
                string next = neighbors[neighborIndex];
                if (metrics.ContainsKey(next) || !CanTransitStep(actorTag, current, next) ||
                    !CanEnterWithExperience(actorTag, next, GetArmyExperienceRank(fromId, actorTag))) continue;
                ProvinceData province = map.GetProvince(next);
                metrics[next] = new TransitPathMetrics(previous.Hops + 1, previous.ContainsSea || province == null || province.IsSea);
                queue.Enqueue(next);
                remaining.Remove(next);
            }
        }
        return metrics;
    }

    public bool TryGetActiveRoutePath(out List<string> path)
    {
        path = null;
        if (!TryGetActiveRoutePaths(out List<RoutePathSnapshot> paths) || paths == null || paths.Count == 0)
        {
            return false;
        }

        path = new List<string>(paths[0].Path);
        return true;
    }

    public bool TryGetActiveRoutePaths(out List<RoutePathSnapshot> routes)
    {
        routes = new List<RoutePathSnapshot>();

        AppendActiveRouteSnapshots(_pendingRouteMoveOrders, routes, null);
        AppendActiveRouteSnapshots(_pendingRouteMoveProcessingBuffer, routes, null);
        AppendPendingMoveSnapshots(_pendingMoveOrders, routes, null);
        AppendPendingMoveSnapshots(_pendingMoveProcessingBuffer, routes, null);

        return routes.Count > 0;
    }

    public bool TryGetActiveRoutePathsForActor(string actorTag, out List<RoutePathSnapshot> routes)
    {
        routes = new List<RoutePathSnapshot>();
        if (string.IsNullOrEmpty(actorTag)) return false;

        AppendActiveRouteSnapshots(_pendingRouteMoveOrders, routes, actorTag);
        AppendActiveRouteSnapshots(_pendingRouteMoveProcessingBuffer, routes, actorTag);
        AppendPendingMoveSnapshots(_pendingMoveOrders, routes, actorTag);
        AppendPendingMoveSnapshots(_pendingMoveProcessingBuffer, routes, actorTag);
        return routes.Count > 0;
    }

    void AppendActiveRouteSnapshots(List<PendingRouteMoveOrder> source, List<RoutePathSnapshot> target, string actorTag)
    {
        if (source == null || target == null) return;

        for (int i = 0; i < source.Count; i++)
        {
            PendingRouteMoveOrder order = source[i];
            if (order == null || order.path == null || order.path.Count < 2) continue;
            if (!string.IsNullOrEmpty(actorTag) && order.actorTag != actorTag) continue;
            if (order.nextHopIndex >= order.path.Count) continue;

            int startIndex = Mathf.Clamp(order.nextHopIndex, 0, order.path.Count - 1);
            if (startIndex >= order.path.Count - 1 && order.path.Count < 2) continue;

            List<string> remaining = new List<string>();
            for (int p = startIndex; p < order.path.Count; p++)
                remaining.Add(order.path[p]);

            if (remaining.Count < 2) continue;

            target.Add(new RoutePathSnapshot
            {
                ExperienceRank = order.hasLandProfile ? order.landExperienceRank : -1,
                Tier = order.commandTier, Transport = order.profileTransport,
                RouteId = order.routeId,
                ActorTag = order.actorTag,
                Amount = order.amount,
                Path = remaining
            });
        }
    }

    static void AppendPendingMoveSnapshots(List<PendingMoveOrder> source, List<RoutePathSnapshot> target, string actorTag)
    {
        if (source == null || target == null) return;
        for (int i = 0; i < source.Count; i++)
        {
            PendingMoveOrder order = source[i];
            if (order == null || string.IsNullOrEmpty(order.fromId) || string.IsNullOrEmpty(order.toId)) continue;
            if (!string.IsNullOrEmpty(actorTag) && order.actorTag != actorTag) continue;
            target.Add(new RoutePathSnapshot
            {
                ExperienceRank = order.hasLandProfile ? order.landExperienceRank : -1,
                Tier = order.commandTier, Transport = order.profileTransport,
                RouteId = order.routeId,
                ActorTag = order.actorTag,
                Amount = order.amount,
                Path = new List<string> { order.fromId, order.toId }
            });
        }
    }

    bool MoveTroopsTransit(PendingRouteMoveOrder routeOrder, string actorTag, string fromId, string toId, int amount, int hops = 1)
    {
        EconomyManager eco = EconomyManager.Instance;
        if (eco == null) return false;

        ProvinceRuntimeData fromR = eco.GetProvince(fromId);
        ProvinceRuntimeData toR = eco.GetProvince(toId);
        if (fromR == null || toR == null)
        {
            OnMoveFailed?.Invoke("Gecersiz vilayet veya deniz bolgesi!");
            return false;
        }

        if (!CanTransitStep(actorTag, fromId, toId))
        {
            OnMoveFailed?.Invoke("Bu uzun hareket yolu artik kullanilamaz!");
            return false;
        }

        bool transport = !IsSeaProvince(fromId) || GetSeaTroopStack(fromId, actorTag).IsTransport;
        bool result = ExecuteTroopMovement(actorTag, fromId, toId, amount);
        if (result && routeOrder != null && routeOrder.nextHopIndex < routeOrder.path.Count - 1)
        {
            routeOrder.nextHopIndex += hops;
            routeOrder.profileTransport = IsSeaProvince(toId) && transport;
        }
        return result;
    }

    IReadOnlyList<string> GetTransitNeighbors(string provinceId)
    {
        AdjacencyManager adj = AdjacencyManager.Instance;
        if (adj != null)
            return adj.GetAllNeighborsReadOnly(provinceId);

        ProvinceData pd = MapManager.Instance?.GetProvince(provinceId);
        return pd != null && pd.neighbors != null ? (IReadOnlyList<string>)pd.neighbors : Array.Empty<string>();
    }

    string GetDefaultMovementActor(string fromId)
    {
        CountryManager cm = CountryManager.Instance;
        if (!string.IsNullOrEmpty(cm?.PlayerTag)) return cm.PlayerTag;

        ProvinceData sourceProvince = MapManager.Instance?.GetProvince(fromId);
        if (sourceProvince != null && sourceProvince.IsSea)
        {
            List<SeaTroopStack> stacks = GetSeaTroopStacks(fromId);
            return stacks.Count == 1 ? stacks[0].OwnerTag : "";
        }

        ProvinceRuntimeData runtime = EconomyManager.Instance?.GetProvince(fromId);
        if (runtime != null && !string.IsNullOrEmpty(runtime.TroopOwnerTag)) return runtime.TroopOwnerTag;

        ProvinceData province = MapManager.Instance?.GetProvince(fromId);
        return province != null ? province.OwnerTag : "";
    }

    bool CanActorMoveFrom(string actorTag, string fromId, ProvinceRuntimeData fromRuntime)
    {
        if (string.IsNullOrEmpty(actorTag) || fromRuntime == null) return false;

        if (IsSeaProvince(fromId))
            return GetSeaTroopCount(fromId, actorTag) > 0;

        return GetLandTroopCount(fromId, actorTag) > 0;
    }

    int GetAvailableTroops(string provinceId, string actorTag, ProvinceRuntimeData runtime)
    {
        bool sea = IsSeaProvince(provinceId);
        LandTroopStack profile = sea ? default : GetCommandLandStack(provinceId, actorTag);
        int total = sea ? GetSeaTroopStack(provinceId, actorTag).Amount : profile.Amount;
        // One stack may feed several targets using only its uncommitted troops.
        // Only its uncommitted original troops may receive another order; arrivals stay spent.
        int stationary = GetStationaryCommittedTroops(provinceId, actorTag);
        long available = Math.Max(0, total - stationary);
        for (int index = 0; index < _pendingMoveOrders.Count; index++)
        {
            PendingMoveOrder order = _pendingMoveOrders[index];
            if (order != null && order.fromId == provinceId && order.actorTag == actorTag
                && OrderMatchesProfile(provinceId, actorTag, order.hasLandProfile, order.commandTier, order.landExperienceRank, order.profileTransport))
            {
                available -= order.amount;
            }
        }
        // Etkin rota adimi, bu vilayetteki birligi emir tamamlanana kadar rezerve eder.
        for (int index = 0; index < _pendingRouteMoveOrders.Count; index++)
        {
            PendingRouteMoveOrder order = _pendingRouteMoveOrders[index];
            if (order != null && order.actorTag == actorTag && order.path != null &&
                order.nextHopIndex >= 0 && order.nextHopIndex < order.path.Count - 1 &&
                order.path[order.nextHopIndex] == provinceId
                && OrderMatchesProfile(provinceId, actorTag, order.hasLandProfile, order.commandTier, order.landExperienceRank, order.profileTransport))
                available -= order.amount;
        }
        return (int)Math.Max(0L, available);
    }

    public bool TryGetEditableMovement(string actor, string source, string target, out int orderId, out int amount)
    {
        orderId = amount = 0;
        int turn = TurnManager.Instance?.CurrentTurn ?? 1;
        foreach (var order in _pendingMoveOrders)
            if (order != null && order.actorTag == actor && order.fromId == source
                && OrderMatchesProfile(source, actor, order.hasLandProfile, order.commandTier, order.landExperienceRank, order.profileTransport)
                && (string.IsNullOrEmpty(target) || order.toId == target) && order.hpPaidTurn == turn)
            { orderId = order.routeId; amount = order.amount; return true; }
        foreach (var order in _pendingRouteMoveOrders)
            if (order != null && order.actorTag == actor && order.nextHopIndex == 0 && order.hpPaidTurn == turn
                && order.path != null && order.path.Count > 1 && order.path[0] == source
                && OrderMatchesProfile(source, actor, order.hasLandProfile, order.commandTier, order.landExperienceRank, order.profileTransport)
                && (string.IsNullOrEmpty(target) || order.path[order.path.Count - 1] == target))
            { orderId = order.routeId; amount = order.amount; return true; }
        return false;
    }

    public bool UpdatePendingMovementAmount(string actor, int orderId, int amount)
    {
        if (placingMovementOrder || amount <= 0 || TurnManager.Instance?.IsTransitioning == true) return false;
        var direct = _pendingMoveOrders.Find(order => order != null && order.routeId == orderId && order.actorTag == actor);
        var route = _pendingRouteMoveOrders.Find(order => order != null && order.routeId == orderId && order.actorTag == actor && order.nextHopIndex == 0);
        if (direct == null && route == null) return false;
        if (direct == null && (route.path == null || route.path.Count < 2)) return false;
        int turn = TurnManager.Instance?.CurrentTurn ?? 1;
        if ((direct != null ? direct.hpPaidTurn : route.hpPaidTurn) != turn) return false;
        string source = direct != null ? direct.fromId : route.path[0];
        string target = direct != null ? direct.toId : route.path[route.path.Count - 1];
        int previous = direct != null ? direct.amount : route.amount;
        bool applied = false;
        placingMovementOrder = true;
        using var profileScope = new ProfileScope(this, source, actor, direct != null ? direct.commandTier : route.commandTier,
            (direct != null ? direct.hasLandProfile : route.hasLandProfile) ? (direct != null ? direct.landExperienceRank : route.landExperienceRank) : -1,
            (direct != null ? direct.hasLandProfile : route.hasLandProfile) ? (bool?)(direct != null ? direct.profileTransport : route.profileTransport) : null);
        try
        {
            // Release only this reservation while validating its replacement; the order and HP receipt stay intact.
            if (direct != null) direct.amount = 0; else route.amount = 0;
            string firstStep = direct != null ? target : route.path[1];
            if (!TryValidateTroopMovement(actor, source, firstStep, amount, out _, out _)) return false;
            if (direct != null) direct.amount = amount; else route.amount = amount;
            applied = true;
            MarkMovementOrdersChanged();
            OnTroopsMoveQueued?.Invoke(source, target, amount);
            return true;
        }
        finally
        {
            if (!applied) { if (direct != null) direct.amount = previous; else route.amount = previous; }
            placingMovementOrder = false;
        }
    }

    /// <summary>
    /// Yeni emir yazilmis ama henuz hareket fazinda islenmemis askerleri de
    /// duserek bot planlamasi/UI icin gercek sevk edilebilir kuvveti verir.
    /// </summary>
    public int GetAvailableTroopsForCountry(string provinceId, string actorTag)
    {
        ProvinceRuntimeData runtime = EconomyManager.Instance?.GetProvince(provinceId);
        if (runtime == null || string.IsNullOrEmpty(actorTag) || !CanActorMoveFrom(actorTag, provinceId, runtime)) return 0;
        return GetAvailableTroops(provinceId, actorTag, runtime);
    }

    // İlhak mevcut ordunun aktörünü değiştirirse aynı turdaki taahhüt kaybolmaz.
    // Boşta orduya yeni bekleme kuralı koymaz; mevcut pending/stationary kilidini taşır.
    internal void PreserveTroopActionOnOwnerChange(string provinceId, string previousOwner, string newOwner)
    {
        var runtime = EconomyManager.Instance?.GetProvince(provinceId);
        if (runtime == null || runtime.Troops <= 0 || string.IsNullOrEmpty(previousOwner)
            || string.IsNullOrEmpty(newOwner) || previousOwner == newOwner) return;
        if (GetAvailableTroopsForCountry(provinceId, previousOwner) == 0)
            CommitStationaryTroops(provinceId, newOwner, runtime.Troops);
    }

    bool IsSeaProvince(string provinceId)
    {
        return MapManager.Instance?.GetProvince(provinceId)?.IsSea == true;
    }

    void EnsureSeaTroopStorage(string seaProvinceId)
    {
        if (string.IsNullOrEmpty(seaProvinceId) || _seaTroopsByProvince.ContainsKey(seaProvinceId)) return;

        Dictionary<string, SeaTroopStackData> stacks = new Dictionary<string, SeaTroopStackData>();
        ProvinceRuntimeData runtime = EconomyManager.Instance?.GetProvince(seaProvinceId);
        if (runtime != null && runtime.Troops > 0 && !string.IsNullOrEmpty(runtime.TroopOwnerTag))
        {
            stacks[SeaProfileKey(runtime.TroopOwnerTag, runtime.UnitTier, runtime.ExperienceTier, false)] = new SeaTroopStackData
            {
                amount = runtime.Troops,
                tier = runtime.UnitTier,
                experienceTier = runtime.ExperienceTier,
                morale = runtime.Morale,
                battleWins = runtime.BattleWins
            };
            runtime.Troops = 0;
            runtime.ClearTroopOwnerTag();
            runtime.SetProgressStats(runtime.SuccessfulMoves, 0);
        }
        _seaTroopsByProvince[seaProvinceId] = stacks;
        FinanceWorldRevision.ProvinceChanged(seaProvinceId);
    }

    void AddSeaTroops(string seaProvinceId, string ownerTag, int amount, int tier = 1,
        int experienceTier = 0, float morale = 75f, int battleWins = -1, bool isTransport = false)
    {
        FinanceWorldRevision.Changed();
        if (string.IsNullOrEmpty(seaProvinceId) || string.IsNullOrEmpty(ownerTag) || amount <= 0) return;
        battleWins = ArmyExperienceRules.NormalizeWins(experienceTier, battleWins);
        experienceTier = ArmyExperienceRules.RankForWins(battleWins);
        EnsureSeaTroopStorage(seaProvinceId);
        if (!CanShareExperience(seaProvinceId, experienceTier, ownerTag)) return;
        Dictionary<string, SeaTroopStackData> stacks = _seaTroopsByProvince[seaProvinceId];
        string profileKey = SeaProfileKey(ownerTag, tier, experienceTier, isTransport);
        if (!stacks.TryGetValue(profileKey, out SeaTroopStackData stack) || stack == null)
        {
            stacks[profileKey] = new SeaTroopStackData
            {
                amount = amount,
                isTransport = isTransport,
                tier = Mathf.Clamp(tier, 1, 3),
                experienceTier = ArmyExperienceRules.RankForWins(ArmyExperienceRules.NormalizeWins(experienceTier, battleWins)),
                battleWins = ArmyExperienceRules.NormalizeWins(experienceTier, battleWins),
                morale = Mathf.Clamp(morale, 0f, 100f)
            };
            FinanceWorldRevision.ProvinceChanged(seaProvinceId);
            return;
        }

        if (stack.isTransport != isTransport)
            throw new InvalidOperationException("Transport troops cannot merge with a combat fleet.");
        int oldAmount = Mathf.Max(0, stack.amount);
        int newAmount = oldAmount + amount;
        stack.tier = Mathf.Clamp(Mathf.RoundToInt(((long)oldAmount * stack.tier + (long)amount * tier) / (float)Mathf.Max(1, newAmount)), 1, 3);
        stack.battleWins = ArmyExperienceRules.MergeWins(oldAmount, stack.battleWins, amount, ArmyExperienceRules.NormalizeWins(experienceTier, battleWins));
        stack.experienceTier = ArmyExperienceRules.RankForWins(stack.battleWins);
        stack.morale = Mathf.Clamp(((oldAmount * stack.morale) + (amount * morale)) / Mathf.Max(1f, newAmount), 0f, 100f);
        stack.amount = newAmount;
        FinanceWorldRevision.ProvinceChanged(seaProvinceId);
    }

    bool RemoveSeaTroops(string seaProvinceId, string ownerTag, int amount)
    {
        FinanceWorldRevision.Changed();
        EnsureSeaTroopStorage(seaProvinceId);
        var profile = GetSeaTroopStack(seaProvinceId, ownerTag);
        if (profile.Amount < amount || amount <= 0) return false;
        Dictionary<string, SeaTroopStackData> stacks = _seaTroopsByProvince[seaProvinceId];
        string key = SeaProfileKey(ownerTag, profile.Tier, profile.ExperienceTier, profile.IsTransport);
        SeaTroopStackData stack = stacks[key];
        int remaining = stack.amount - amount;
        if (remaining > 0) stack.amount = remaining;
        else stacks.Remove(key);
        FinanceWorldRevision.ProvinceChanged(seaProvinceId); return true;
    }

    bool CanTransitStep(string attackerTag, string fromProvinceId, string toProvinceId, string routeSourceId = null)
    {
        MapManager mm = MapManager.Instance;
        if (mm == null || string.IsNullOrEmpty(attackerTag)) return false;

        ProvinceData to = mm.GetProvince(toProvinceId);
        if (to == null) return false;

        string profileId = routeSourceId ?? fromProvinceId;
        bool profileAtSea = mm.GetProvince(profileId)?.IsSea == true;
        SeaTroopStack seaProfile = profileAtSea ? GetSeaTroopStack(profileId, attackerTag) : default;
        bool transport = mm.GetProvince(profileId)?.IsLand == true || seaProfile.IsTransport;
        if (to.IsSea)
            return CanEnterSeaProvince(attackerTag, fromProvinceId, toProvinceId)
                && CanEnterSeaWithTransport(attackerTag, toProvinceId, transport);

        if (!to.IsLand) return false;
        if (mm.GetProvince(fromProvinceId)?.IsSea == true &&
            !NavalRules.CanDisembark(seaProfile.Tier, transport)) return false;
        return CanTransitToProvince(attackerTag, to);
    }

    bool CanEnterSeaWithTransport(string actor, string toId, bool isTransport, string departingTag = null, int departingAmount = 0)
    {
        foreach (SeaTroopStack resident in GetSeaTroopStacks(toId))
        {
            if (resident.Amount <= 0) continue;
            if (resident.OwnerTag == departingTag && resident.Amount <= departingAmount) continue;
            if (isTransport && resident.OwnerTag != actor &&
                DiplomacyManager.Instance?.IsAtWar(actor, resident.OwnerTag) == true) return false;
        }
        return true;
    }

    bool CanTransitToProvince(string attackerTag, ProvinceData toProvince)
    {
        if (toProvince == null || string.IsNullOrEmpty(attackerTag)) return false;
        if (!toProvince.IsLand) return false;

        string owner = toProvince.OwnerTag;
        if (string.IsNullOrEmpty(owner)) return false;
        if (owner == attackerTag) return true;

        DiplomacyManager dip = DiplomacyManager.Instance;
        if (dip == null) return false;
        return dip.IsMilitaryAccessActive(attackerTag, owner) || dip.IsAtWar(attackerTag, owner);
    }

    bool CanTransitToProvince(string attackerTag, string toProvinceId)
    {
        ProvinceData toProvince = MapManager.Instance?.GetProvince(toProvinceId);
        return CanTransitToProvince(attackerTag, toProvince);
    }

    public bool MoveTroops(string fromId, string toId, int amount)
    {
        return MoveTroopsForCountry(GetDefaultMovementActor(fromId), fromId, toId, amount);
    }

    public bool MoveTroopsForCountry(string attackerTag, string fromId, string toId, int amount)
    {
        if (placingMovementOrder) return false;
        placingMovementOrder = true;
        try { return MoveTroopsForCountryCore(attackerTag, fromId, toId, amount); }
        finally { placingMovementOrder = false; }
    }

    bool MoveTroopsForCountryCore(string attackerTag, string fromId, string toId, int amount)
    {
        if (!TryValidateTroopMovement(attackerTag, fromId, toId, amount, out _, out string reason))
        { if (!string.IsNullOrEmpty(reason)) OnMoveFailed?.Invoke(reason); return false; }
        var points = CountryActionPoints.Current;
        if (!TryGetMovementHPCost(attackerTag, fromId, toId, out float cost)
            || points == null || !points.TrySpendHP(attackerTag, cost))
        { OnMoveFailed?.Invoke("Gecersiz hareket veya yetersiz hareket puani (HP)."); return false; }
        int paidTurn = points.RenewedTurn;
        bool moved = ExecuteTroopMovement(attackerTag, fromId, toId, amount);
        if (!moved) points.RefundHP(attackerTag, cost, paidTurn);
        return moved;
    }

    struct MovementApplicationContext
    {
        public ProvinceRuntimeData fromR;
        public ProvinceRuntimeData toR;
        public bool isSeaSource;
        public string toOwner;
        public bool isSeaTarget;
        public string targetControllerBefore;
        public bool isRebellionTarget;
        public bool isEnemyLand;
        public bool needsLandOccupation;
        public LandTroopStack hostileLandStack;
        public bool hasHostileLandArmy;
        public string targetTroopOwner;
        public bool hasSidecarHostileLandArmy;
        public SeaTroopStack sourceSeaStack;
    }

    bool TryValidateTroopMovement(string attackerTag, string fromId, string toId, int amount,
        out MovementApplicationContext context, out string failureReason)
    {
        context = default; failureReason = "";
        if (string.IsNullOrEmpty(attackerTag) || string.IsNullOrEmpty(fromId) || string.IsNullOrEmpty(toId))
        { failureReason = "Geçerli ülke, kaynak ve hedef gerekli."; return false; }

        EconomyManager eco = EconomyManager.Instance;
        if (eco == null) return false;

        if (amount <= 0)
        {
            failureReason = "Gecerli asker sayisi gir.";
            return false;
        }

        ProvinceRuntimeData fromR = eco.GetProvince(fromId);
        ProvinceRuntimeData toR = eco.GetProvince(toId);
        if (fromR == null || toR == null)
        {
            failureReason = "Gecersiz vilayet veya deniz bolgesi!";
            return false;
        }

        MapManager mm = MapManager.Instance;
        ProvinceData fromPd = mm?.GetProvince(fromId);
        ProvinceData toPd = mm?.GetProvince(toId);

        bool isSeaSource = fromPd != null && fromPd.IsSea;
        if (GetAvailableTroops(fromId, attackerTag, fromR) < amount)
        {
            failureReason = "Yetersiz asker!";
            return false;
        }

        string toOwner = toPd?.OwnerTag;
        if (string.IsNullOrEmpty(attackerTag) || !CanActorMoveFrom(attackerTag, fromId, fromR))
        {
            failureReason = "Bu ordunun sahibi hareket emrini veremez!";
            return false;
        }

        bool isSeaTarget = toPd != null && toPd.IsSea;
        // Revalidate orders against the live topology and garrisons, including ranged targets.
        if (!TryGetMovementHPCost(attackerTag, fromId, toId, out _)) return false;
        if (IsCoastalFireOrder(attackerTag, fromId, toId))
            return true;
        int ownTargetAmount = isSeaTarget ? GetSeaTroopCount(toId, attackerTag) : GetLandTroopCount(toId, attackerTag);
        if ((long)ownTargetAmount + amount > int.MaxValue)
        { failureReason = "Hedef ordunun miktar üst sınırı aşılır."; return false; }
        string targetControllerBefore = toPd?.ControllerTag;
        if (isSeaSource && toPd != null && toPd.IsLand &&
            !NavalRules.CanDisembark(GetSeaTroopStack(fromId, attackerTag).Tier,
                GetSeaTroopStack(fromId, attackerTag).IsTransport))
        {
            failureReason = "Karaya cikarma yalnizca asker tasima gemileriyle yapilabilir.";
            return false;
        }
        bool isRebellionTarget = !isSeaTarget && toPd != null && toPd.IsLand
            && toPd.OwnerTag == attackerTag && toR.RebellionState == RebellionState.Active
            && toR.RebelTroops > 0;
        if (!isSeaSource && fromR.RebellionState == RebellionState.Active && fromId != toId)
        {
            failureReason = "Aktif isyan bulunan vilayetten birlik sevki yapilamaz.";
            return false;
        }
        bool isForeignLand = toPd != null && toPd.IsLand && !string.IsNullOrEmpty(attackerTag) && !string.IsNullOrEmpty(toOwner) && attackerTag != toOwner;
        bool isAccessLand = isForeignLand
            && (DiplomacyManager.Instance?.IsMilitaryAccessActive(attackerTag, toOwner) ?? false);
        bool isEnemyLand = isForeignLand && !isAccessLand;
        bool isRecapturingOwnOccupiedProvince = toPd != null && toPd.IsLand && toOwner == attackerTag
            && toPd.ControllerTag != attackerTag;
        bool needsLandOccupation = (isEnemyLand || isRecapturingOwnOccupiedProvince)
            && toPd.ControllerTag != attackerTag;
        string primaryTroopOwner = !string.IsNullOrEmpty(toR.TroopOwnerTag) ? toR.TroopOwnerTag : toOwner;
        List<LandTroopStack> targetLandStacks = toPd != null && toPd.IsLand ? GetLandTroopStacks(toId) : new List<LandTroopStack>();
        bool hasForeignLandArmy = false;
        LandTroopStack hostileLandStack = default;
        DiplomacyManager diplomacyAtTarget = DiplomacyManager.Instance;
        foreach (LandTroopStack stack in targetLandStacks)
        {
            if (stack.OwnerTag == attackerTag) continue;
            hasForeignLandArmy = true;
            if (hostileLandStack.Amount <= 0 && diplomacyAtTarget != null && diplomacyAtTarget.IsAtWar(attackerTag, stack.OwnerTag))
                hostileLandStack = stack;
        }
        bool hasHostileLandArmy = hostileLandStack.Amount > 0;
        string targetTroopOwner = hasHostileLandArmy ? hostileLandStack.OwnerTag : primaryTroopOwner;
        bool hasSidecarHostileLandArmy = hasHostileLandArmy && targetTroopOwner != primaryTroopOwner;

        if (mm == null || fromPd == null || toPd == null)
        {
            failureReason = "Gecersiz hareket hedefi!";
            return false;
        }

        if (!isSeaTarget && !isEnemyLand && !isAccessLand && toOwner != attackerTag)
        {
            failureReason = "Bu hedefe hareket edemezsiniz.";
            return false;
        }

        if (isEnemyLand)
        {
            DiplomacyManager diplomacy = DiplomacyManager.Instance;
            if (diplomacy == null || !diplomacy.IsAtWar(attackerTag, toOwner))
            {
                failureReason = "Dusman topragina girmek icin once savas ilan etmelisiniz!";
                return false;
            }

        }

        if (hasForeignLandArmy && !isAccessLand && !isEnemyLand && toOwner != attackerTag)
        {
            DiplomacyManager diplomacy = DiplomacyManager.Instance;
            if (diplomacy == null || !diplomacy.IsAtWar(attackerTag, targetTroopOwner))
            {
                failureReason = "Yabanci birlige savas halinde olmadiginiz icin girilemez.";
                return false;
            }
        }

        if (isSeaTarget)
        {
            if (!CanEnterSeaProvince(attackerTag, fromId, toId))
            {
                failureReason = "Bu karasularina erisim izniniz yok! (Yakin kiyi / ticari anlasma / savas gerekli)";
                return false;
            }

        }

        LandTroopStack sourceLandStack = GetCommandLandStack(fromId, attackerTag);
        SeaTroopStack sourceSeaStack = isSeaSource ? GetSeaTroopStack(fromId, attackerTag) :
            new SeaTroopStack(attackerTag, amount,
                sourceLandStack.Amount > 0 ? sourceLandStack.Tier : fromR.UnitTier,
                sourceLandStack.Amount > 0 ? sourceLandStack.ExperienceTier : fromR.ExperienceTier,
                sourceLandStack.Amount > 0 ? sourceLandStack.Morale : fromR.Morale,
                sourceLandStack.Amount > 0 ? sourceLandStack.BattleWins : fromR.BattleWins, true);
        if (isSeaTarget && !CanEnterSeaWithTransport(attackerTag, toId, sourceSeaStack.IsTransport))
        { failureReason = "Tasima gemileri denizde saldiramaz veya savas filosuyla birlesemez."; return false; }
        if (!CanEnterWithExperience(attackerTag, toId, sourceSeaStack.ExperienceTier))
        { failureReason = ExperienceConflictMessage; return false; }
        if (isSeaTarget && !CanFinishNavalEntryWithExperience(attackerTag, toId, amount, sourceSeaStack, fromId == toId))
        { failureReason = ExperienceConflictMessage; return false; }

        context = new MovementApplicationContext
        {
            fromR = fromR,
            toR = toR,
            isSeaSource = isSeaSource,
            toOwner = toOwner,
            isSeaTarget = isSeaTarget,
            targetControllerBefore = targetControllerBefore,
            isRebellionTarget = isRebellionTarget,
            isEnemyLand = isEnemyLand,
            needsLandOccupation = needsLandOccupation,
            hostileLandStack = hostileLandStack,
            hasHostileLandArmy = hasHostileLandArmy,
            targetTroopOwner = targetTroopOwner,
            hasSidecarHostileLandArmy = hasSidecarHostileLandArmy,
            sourceSeaStack = sourceSeaStack,
        };
        return true;
    }

    bool ExecuteTroopMovement(string attackerTag, string fromId, string toId, int amount)
    {
        if (!TryValidateTroopMovement(attackerTag, fromId, toId, amount, out var context, out string reason))
        { if (!string.IsNullOrEmpty(reason)) OnMoveFailed?.Invoke(reason); return false; }
        if (IsCoastalFireOrder(attackerTag, fromId, toId)) return ExecuteCoastalFire(attackerTag, fromId, toId, amount);
        ProvinceRuntimeData fromR = context.fromR;
        ProvinceRuntimeData toR = context.toR;
        bool isSeaSource = context.isSeaSource;
        string toOwner = context.toOwner;
        bool isSeaTarget = context.isSeaTarget;
        string targetControllerBefore = context.targetControllerBefore;
        bool isRebellionTarget = context.isRebellionTarget;
        bool isEnemyLand = context.isEnemyLand;
        bool needsLandOccupation = context.needsLandOccupation;
        LandTroopStack hostileLandStack = context.hostileLandStack;
        bool hasHostileLandArmy = context.hasHostileLandArmy;
        string targetTroopOwner = context.targetTroopOwner;
        bool hasSidecarHostileLandArmy = context.hasSidecarHostileLandArmy;
        SeaTroopStack sourceSeaStack = context.sourceSeaStack;


        if (isSeaSource)
        {
            if (!RemoveSeaTroops(fromId, attackerTag, amount)) return false;
        }
        else
        {
            if (!RemoveLandTroops(fromId, attackerTag, amount)) return false;
        }

        if (!isSeaTarget && !isRebellionTarget)
        {
            var hostileStacks = GetLandTroopStacks(toId).FindAll(stack => stack.Amount > 0 && stack.OwnerTag != attackerTag
                && DiplomacyManager.Instance?.IsAtWar(attackerTag, stack.OwnerTag) == true);
            if (hostileStacks.Count > 0)
                return ExecuteMultiStackLandBattle(fromId, toId, attackerTag, amount, context, hostileStacks);
        }

        if (!isSeaTarget && hasSidecarHostileLandArmy)
        {
            float landingModifier = isSeaSource ? CombatRules.ApplyNavalLandingModifier(1f) : 1f;
            CombatReport sidecarReport = BuildCombatReport(fromId, toId, attackerTag, targetTroopOwner,
                amount, hostileLandStack.Amount,
                sourceSeaStack.Tier, sourceSeaStack.ExperienceTier, sourceSeaStack.Morale,
                hostileLandStack.Tier, hostileLandStack.ExperienceTier, hostileLandStack.Morale,
                false, landingModifier, toR);
            sidecarReport.attackerIsTransport = sourceSeaStack.IsTransport;
            int attackerWins = sourceSeaStack.BattleWins;
            int defenderWins = hostileLandStack.BattleWins;
            int attackerExperience = ArmyExperienceRules.RankForWins(attackerWins);
            sidecarReport.attackerExperienceAfter = attackerExperience;
            sidecarReport.defenderExperienceAfter = hostileLandStack.ExperienceTier;
            float attackerMorale = sidecarReport.attackerWon
                ? Mathf.Min(100f, sourceSeaStack.Morale + 3f)
                : Mathf.Max(0f, sourceSeaStack.Morale - 4f);

            if (sidecarReport.attackerWon)
            {
                SetAdditionalLandStackState(toId, targetTroopOwner, 0, hostileLandStack.Tier,
                    hostileLandStack.ExperienceTier, hostileLandStack.Morale, hostileLandStack.BattleWins, hostileLandStack.ExperienceTier);
                if (ArmyExperienceRules.EarnsExperience(sidecarReport.defenderInitial, sidecarReport.defenderSurvivors, sidecarReport.attackerSurvivors))
                    attackerWins++;
                attackerExperience = ArmyExperienceRules.RankForWins(attackerWins);
                sidecarReport.attackerExperienceAfter = attackerExperience;
                if (sidecarReport.attackerSurvivors > 0)
                    AddLandTroops(toR, attackerTag, sidecarReport.attackerSurvivors, sourceSeaStack.Tier,
                        attackerExperience, attackerMorale, attackerWins);
                if (needsLandOccupation)
                {
                    CountryManager.Instance?.OccupyProvince(toId, attackerTag);
                    if (isEnemyLand)
                    {
                        RecordProvinceCapture(toId, toOwner);
                        OnProvinceCaptured?.Invoke(fromId, toId, toOwner, attackerTag, sidecarReport.attackerSurvivors);
                    }
                    OnProvinceConquered?.Invoke(fromId, toId, attackerTag, sidecarReport.attackerSurvivors);
                }
            }
            else
            {
                if (ArmyExperienceRules.EarnsExperience(sidecarReport.attackerSent, sidecarReport.attackerSurvivors, sidecarReport.defenderSurvivors))
                    defenderWins++;
                sidecarReport.defenderExperienceAfter = ArmyExperienceRules.RankForWins(defenderWins);
                SetAdditionalLandStackState(toId, targetTroopOwner, sidecarReport.defenderSurvivors,
                    hostileLandStack.Tier, sidecarReport.defenderExperienceAfter,
                    Mathf.Min(100f, hostileLandStack.Morale + 2f), defenderWins, hostileLandStack.ExperienceTier);
            }

            PublishCombatReport(sidecarReport);
            CommitMovementAction(fromId, toId, attackerTag, sourceSeaStack.Tier, sourceSeaStack.ExperienceTier,
                sourceSeaStack.IsTransport, sidecarReport.attackerExperienceAfter);
            fromR.AddSuccessfulMove();
            OnTroopsMoved?.Invoke(fromId, toId, amount);
            OnArmyMovementResolved?.Invoke(fromId, toId, attackerTag);
            return true;
        }

        if (isSeaTarget)
        {
            if (!TryResolveNavalBattlesOnEntry(
                    fromId, toId, attackerTag, amount, sourceSeaStack))
            {
                AddSeaTroops(toId, attackerTag, amount, sourceSeaStack.Tier,
                    sourceSeaStack.ExperienceTier, sourceSeaStack.Morale, sourceSeaStack.BattleWins, sourceSeaStack.IsTransport);
                if (!isSeaSource && SoundEffectManager.IsLocalPlayer(attackerTag))
                    SoundEffectManager.Play(SoundEffectManager.Effect.ShipLaunch);
            }
        }
        // Ownership persists during occupation. Only a hostile army (or rebels)
        // can defend in combat; our garrison on foreign land is a merge target.
        else if (hasHostileLandArmy || isRebellionTarget)
        {
            // Asama 3: Savas artik sadece asker sayisiyla degil,
            // seviye + tecrube + savunma bonusuyla cozuluyor.
            int defenderCount = isRebellionTarget ? toR.RebelTroops : toR.Troops;
            string defenderTag = isRebellionTarget ? "REBELS" :
                (!string.IsNullOrEmpty(targetTroopOwner) ? targetTroopOwner : toOwner);
            if (defenderCount <= 0)
            {
                // Savunucu yoksa direkt fetih
                CombatReport emptyReport = new CombatReport { fromId = fromId, toId = toId,
                    attackerTag = attackerTag, defenderTag = defenderTag, attackerSent = amount,
                    attackerSurvivors = amount, attackerWon = true, attackerTier = sourceSeaStack.Tier,
                    attackerIsTransport = sourceSeaStack.IsTransport,
                    attackerExperience = sourceSeaStack.ExperienceTier, attackerExperienceAfter = sourceSeaStack.ExperienceTier,
                    controllerBefore = targetControllerBefore,
                    combatType = isSeaSource ? CombatReportType.NavalLanding : CombatReportType.Land };
                toR.Troops = amount;
                SetArmyProfile(toR, sourceSeaStack.Tier, sourceSeaStack.ExperienceTier, sourceSeaStack.Morale, sourceSeaStack.BattleWins);
                toR.SetTroopOwnerTag(attackerTag);
                if (needsLandOccupation)
                {
                    CountryManager.Instance?.OccupyProvince(toId, attackerTag);
                    if (isEnemyLand)
                    {
                        RecordProvinceCapture(toId, toOwner);
                        OnProvinceCaptured?.Invoke(fromId, toId, toOwner, attackerTag, amount);
                    }
                    OnProvinceConquered?.Invoke(fromId, toId, attackerTag, amount);
                }
                PublishCombatReport(emptyReport, true);
            }
            else
            {
                CombatReport report = isSeaSource
                    ? BuildCombatReport(fromId, toId, attackerTag, defenderTag, amount, defenderCount,
                        sourceSeaStack.Tier, sourceSeaStack.ExperienceTier, sourceSeaStack.Morale,
                        toR.UnitTier, toR.ExperienceTier, toR.Morale,
                        false, CombatRules.ApplyNavalLandingModifier(1f), toR)
                    : BuildCombatReport(fromId, toId, attackerTag, defenderTag, amount, defenderCount,
                        sourceSeaStack.Tier, sourceSeaStack.ExperienceTier, sourceSeaStack.Morale,
                        toR.UnitTier, toR.ExperienceTier, toR.Morale, false, 1f, toR);
                report.attackerIsTransport = sourceSeaStack.IsTransport;
                if (isRebellionTarget) report.combatType = CombatReportType.Rebellion;
                int attackerSurvivors = report.attackerSurvivors;
                int defenderSurvivors = report.defenderSurvivors;
                float defenderMorale = toR.Morale;

                if (report.attackerWon)
                {
                    // Saldiran kazandi: vilayet fethedilir, kalan savasci vilayete yerlesir.
                    if (isRebellionTarget)
                    {
                        toR.ResolveRebellion(TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 1);
                        toR.Troops += attackerSurvivors;
                    }
                    else
                    {
                        toR.Troops = attackerSurvivors;
                    }
                    if (toR.Troops > 0)
                    {
                        SetArmyProfile(toR, sourceSeaStack.Tier, sourceSeaStack.ExperienceTier,
                            Mathf.Min(100f, sourceSeaStack.Morale + 3f), sourceSeaStack.BattleWins);
                        toR.SetTroopOwnerTag(attackerTag);
                    }
                    if (ArmyExperienceRules.EarnsExperience(report.defenderInitial, report.defenderSurvivors, attackerSurvivors))
                    {
                        toR.AddBattleWin();
                        UpdateExperienceTier(toR);
                    }
                    report.attackerExperienceAfter = toR.ExperienceTier;
                    if (needsLandOccupation)
                    {
                        CountryManager.Instance?.OccupyProvince(toId, attackerTag);
                        if (isEnemyLand)
                        {
                            RecordProvinceCapture(toId, toOwner);
                            OnProvinceCaptured?.Invoke(fromId, toId, toOwner, attackerTag, attackerSurvivors);
                        }
                        OnProvinceConquered?.Invoke(fromId, toId, attackerTag, attackerSurvivors);
                    }
                    PublishCombatReport(report);
                }
                else
                {
                    // Savunucu tuttu: kalan savunucu vilayette kalir.
                    if (isRebellionTarget)
                    {
                        toR.SetRebellionState(RebellionState.Active, defenderSurvivors,
                            toR.RebellionStartTurn, toR.RebellionCooldownUntilTurn);
                    }
                    else
                    {
                        toR.Troops = defenderSurvivors;
                        toR.SetTroopOwnerTag(defenderTag);
                        if (defenderSurvivors > 0)
                        {
                            toR.Morale = Mathf.Min(100f, defenderMorale + 2f);
                            if (ArmyExperienceRules.EarnsExperience(report.attackerSent, report.attackerSurvivors, defenderSurvivors))
                            {
                                toR.AddBattleWin();
                                UpdateExperienceTier(toR);
                            }
                            report.defenderExperienceAfter = toR.ExperienceTier;
                        }
                        else
                        {
                            toR.ClearTroopOwnerTag();
                        }
                    }
                    PublishCombatReport(report);
                }
            }
        }
        else
        {
            AddLandTroops(toR, attackerTag, amount, sourceSeaStack.Tier,
                sourceSeaStack.ExperienceTier, sourceSeaStack.Morale, sourceSeaStack.BattleWins);
            if (needsLandOccupation)
            {
                CombatReport emptyReport = new CombatReport { fromId = fromId, toId = toId,
                        attackerTag = attackerTag, defenderTag = targetControllerBefore, attackerSent = amount,
                        attackerSurvivors = amount, attackerWon = true, attackerTier = sourceSeaStack.Tier,
                        attackerIsTransport = sourceSeaStack.IsTransport,
                    attackerExperience = sourceSeaStack.ExperienceTier, attackerExperienceAfter = sourceSeaStack.ExperienceTier,
                        controllerBefore = targetControllerBefore,
                        combatType = isSeaSource ? CombatReportType.NavalLanding : CombatReportType.Land };
                CountryManager.Instance?.OccupyProvince(toId, attackerTag);
                int occupyingTroops = GetLandTroopCount(toId, attackerTag);
                if (isEnemyLand)
                {
                    RecordProvinceCapture(toId, toOwner);
                    OnProvinceCaptured?.Invoke(fromId, toId, toOwner, attackerTag, occupyingTroops);
                }
                OnProvinceConquered?.Invoke(fromId, toId, attackerTag, occupyingTroops);
                PublishCombatReport(emptyReport, true);
            }
        }

        CommitMovementAction(fromId, toId, attackerTag, sourceSeaStack.Tier, sourceSeaStack.ExperienceTier, sourceSeaStack.IsTransport);
        fromR.AddSuccessfulMove();

        OnTroopsMoved?.Invoke(fromId, toId, amount);
        OnArmyMovementResolved?.Invoke(fromId, toId, attackerTag);
        return true;
    }

    int resolvingMovementOrderId;

    bool ExecuteMultiStackLandBattle(string fromId, string toId, string actor, int amount,
        MovementApplicationContext context, List<LandTroopStack> defenders)
    {
        SeaTroopStack source = context.sourceSeaStack;
        int remaining = amount, wins = source.BattleWins;
        float morale = source.Morale;
        var reports = new List<CombatReport>();
        foreach (LandTroopStack defender in defenders)
        {
            if (remaining <= 0) break;
            int rank = ArmyExperienceRules.RankForWins(wins);
            CombatReport report = BuildCombatReport(fromId, toId, actor, defender.OwnerTag, remaining, defender.Amount,
                source.Tier, rank, morale, defender.Tier, defender.ExperienceTier, defender.Morale, false,
                context.isSeaSource ? CombatRules.NavalLandingAttackModifier : 1f, context.toR);
            report.attackerIsTransport = context.isSeaSource && source.IsTransport;
            int defenderWins = defender.BattleWins;
            if (ArmyExperienceRules.EarnsExperience(defender.Amount, report.defenderSurvivors, report.attackerSurvivors)) wins++;
            if (ArmyExperienceRules.EarnsExperience(remaining, report.attackerSurvivors, report.defenderSurvivors)) defenderWins++;
            report.attackerExperienceAfter = ArmyExperienceRules.RankForWins(wins);
            report.defenderExperienceAfter = ArmyExperienceRules.RankForWins(defenderWins);
            ApplyStationaryCombatState(toId, defender.OwnerTag, defender.Amount, report.defenderSurvivors,
                defenderWins, defender.ExperienceTier, defender.Tier,
                report.defenderSurvivors > 0 ? Mathf.Min(100f, defender.Morale + 2f) : defender.Morale);
            remaining = report.attackerSurvivors;
            morale = report.attackerWon ? Mathf.Min(100f, morale + 3f) : Mathf.Max(0f, morale - 4f);
            reports.Add(report);
        }
        if (remaining > 0)
        {
            AddLandTroops(context.toR, actor, remaining, source.Tier, ArmyExperienceRules.RankForWins(wins), morale, wins);
            if (context.needsLandOccupation)
            {
                CountryManager.Instance?.OccupyProvince(toId, actor);
                int occupying = GetLandTroopCount(toId, actor);
                if (context.isEnemyLand)
                {
                    RecordProvinceCapture(toId, context.toOwner);
                    OnProvinceCaptured?.Invoke(fromId, toId, context.toOwner, actor, occupying);
                }
                OnProvinceConquered?.Invoke(fromId, toId, actor, occupying);
            }
        }
        CommitMovementAction(fromId, toId, actor, source.Tier, source.ExperienceTier, source.IsTransport, ArmyExperienceRules.RankForWins(wins));
        context.fromR?.AddSuccessfulMove();
        foreach (CombatReport report in reports) PublishCombatReport(report);
        OnTroopsMoved?.Invoke(fromId, toId, amount);
        OnArmyMovementResolved?.Invoke(fromId, toId, actor);
        return true;
    }

    void CommitMovementAction(string fromId, string toId, string actor, int tier = 0, int rank = -1, bool transport = false, int arrivalRank = -1)
    {
        if (tier <= 0) tier = CommandTier(fromId, actor);
        if (rank < 0) rank = GetArmyExperienceRank(fromId, actor);
        using (new ProfileScope(this, fromId, actor, tier, rank, transport))
        {
            int remaining = CommandAmount(fromId, actor);
            CommitStationaryTroops(fromId, actor, (int)Math.Max(0L, remaining - QueuedMovementBranches(fromId, actor) - GetStationaryCommittedTroops(fromId, actor)));
        }
        using (new ProfileScope(this, toId, actor, tier, arrivalRank >= 0 ? arrivalRank : rank, IsSeaProvince(toId) && transport))
        {
            int arrived = CommandAmount(toId, actor);
            CommitStationaryTroops(toId, actor, (int)Math.Max(0L, arrived - QueuedMovementBranches(toId, actor) - GetStationaryCommittedTroops(toId, actor)));
        }
    }

    long QueuedMovementBranches(string provinceId, string actor)
    {
        long queuedBranches = 0;
        if (resolvingMovementOrderId > 0
            && _pendingMoveOrdersByActor.TryGetValue(actor, out var branches))
            foreach (var order in branches)
                if (order != null && order.routeId > resolvingMovementOrderId && order.actorTag == actor
                    && order.fromId == provinceId && OrderMatchesProfile(provinceId, actor, order.hasLandProfile, order.commandTier, order.landExperienceRank, order.profileTransport)) queuedBranches += order.amount;
        foreach (var order in _pendingRouteMoveOrders)
            if (order != null && order.routeId != resolvingMovementOrderId && order.actorTag == actor
                && order.path != null && order.nextHopIndex < order.path.Count - 1
                && order.path[order.nextHopIndex] == provinceId && OrderMatchesProfile(provinceId, actor, order.hasLandProfile, order.commandTier, order.landExperienceRank, order.profileTransport)) queuedBranches += order.amount;
        foreach (var order in _pendingRouteMoveProcessingBuffer)
            if (order != null && order.routeId > resolvingMovementOrderId && order.actorTag == actor
                && !_pendingRouteMoveOrders.Contains(order) && order.path != null && order.nextHopIndex < order.path.Count - 1
                && order.path[order.nextHopIndex] == provinceId && OrderMatchesProfile(provinceId, actor, order.hasLandProfile, order.commandTier, order.landExperienceRank, order.profileTransport)) queuedBranches += order.amount;
        return queuedBranches;
    }

    void SetArmyProfile(ProvinceRuntimeData runtime, int tier, int experienceTier, float morale, int battleWins = -1)
    {
        if (runtime == null) return;
        runtime.SetArmyTier(tier);
        runtime.SetProgressStats(runtime.SuccessfulMoves, ArmyExperienceRules.NormalizeWins(experienceTier, battleWins));
        runtime.Morale = Mathf.Clamp(morale, 0f, 100f);
    }

    void MergeArmyProfile(ProvinceRuntimeData runtime, int previousTroops, int addedTroops,
        int tier, int experienceTier, float morale, int battleWins = -1)
    {
        if (runtime == null || addedTroops <= 0) return;
        if (previousTroops <= 0)
        {
            SetArmyProfile(runtime, tier, experienceTier, morale, battleWins);
            return;
        }

        int totalTroops = Mathf.Max(1, previousTroops + addedTroops);
        int mergedTier = Mathf.RoundToInt(((long)previousTroops * runtime.UnitTier + (long)addedTroops * tier) / (float)totalTroops);
        int mergedWins = ArmyExperienceRules.MergeWins(previousTroops, runtime.BattleWins, addedTroops,
            ArmyExperienceRules.NormalizeWins(experienceTier, battleWins));
        int mergedExperience = ArmyExperienceRules.RankForWins(mergedWins);
        float mergedMorale = ((previousTroops * runtime.Morale) + (addedTroops * morale)) / totalTroops;
        SetArmyProfile(runtime, mergedTier, mergedExperience, mergedMorale, mergedWins);
    }

    void AddLandTroops(ProvinceRuntimeData runtime, string ownerTag, int amount,
        int tier, int experienceTier, float morale, int battleWins = -1)
    {
        if (runtime == null || string.IsNullOrEmpty(ownerTag) || amount <= 0) return;
        battleWins = ArmyExperienceRules.NormalizeWins(experienceTier, battleWins);
        experienceTier = ArmyExperienceRules.RankForWins(battleWins);
        string provinceId = runtime.Id;
        if (!CanShareExperience(provinceId, experienceTier)) return;
        string primaryOwner = runtime.TroopOwnerTag;
        if (string.IsNullOrEmpty(primaryOwner)) primaryOwner = MapManager.Instance?.GetProvince(provinceId)?.OwnerTag;
        if (runtime.Troops > 0 && (primaryOwner != ownerTag || runtime.UnitTier != tier || runtime.ExperienceTier != experienceTier))
        {
            AddAdditionalLandTroops(provinceId, ownerTag, amount, tier, experienceTier, morale, battleWins);
            return;
        }
        if (runtime.Troops <= 0 && FindAdditionalLandKey(provinceId, ownerTag, tier, experienceTier) != null)
        {
            AddAdditionalLandTroops(provinceId, ownerTag, amount, tier, experienceTier, morale, battleWins);
            return;
        }
        int previousTroops = Mathf.Max(0, runtime.Troops);
        runtime.Troops = previousTroops + amount;
        MergeArmyProfile(runtime, previousTroops, amount, tier, experienceTier, morale, battleWins);
        runtime.SetTroopOwnerTag(ownerTag);
    }


    bool TryResolveNavalBattlesOnEntry(string fromId, string toId, string attackerTag, int amount,
        SeaTroopStack attackerStack)
    {
        if (attackerStack.IsTransport) return false;
        DiplomacyManager diplomacy = DiplomacyManager.Instance;
        if (diplomacy == null) return false;

        List<SeaTroopStack> targetStacks = GetSeaTroopStacks(toId);
        List<SeaTroopStack> enemyStacks = new List<SeaTroopStack>();
        foreach (SeaTroopStack stack in targetStacks)
            if (stack.Amount > 0 && stack.OwnerTag != attackerTag && diplomacy.IsAtWar(attackerTag, stack.OwnerTag))
                enemyStacks.Add(stack);
        if (enemyStacks.Count == 0) return false;

        int remainingAttackers = amount;
        int attackerTier = attackerStack.Tier;
        int attackerExperienceTier = attackerStack.ExperienceTier;
        int attackerWins = attackerStack.BattleWins;
        float attackerMorale = attackerStack.Morale;
        bool attackerAdvances = true;
        var reports = new List<CombatReport>();

        foreach (SeaTroopStack enemyStack in enemyStacks)
        {
            using var defenderScope = new ProfileScope(this, toId, enemyStack.OwnerTag, enemyStack.Tier, enemyStack.ExperienceTier, enemyStack.IsTransport);
            int currentDefenderCount = GetSeaTroopStack(toId, enemyStack.OwnerTag).Amount;
            if (!attackerAdvances || remainingAttackers <= 0 || currentDefenderCount <= 0) break;

            SeaTroopStack currentDefender = GetSeaTroopStack(toId, enemyStack.OwnerTag);
            int defenderWins = currentDefender.BattleWins;
            CombatReport report = BuildCombatReport(fromId, toId, attackerTag, enemyStack.OwnerTag,
                remainingAttackers, currentDefenderCount,
                attackerTier, attackerExperienceTier, attackerMorale,
                currentDefender.Tier, currentDefender.ExperienceTier, currentDefender.Morale,
                true, 1f, null, currentDefender.IsTransport);

            if (!RemoveSeaTroops(toId, enemyStack.OwnerTag, currentDefenderCount))
                continue;

            if (report.attackerWon)
            {
                remainingAttackers = report.attackerSurvivors;
                if (ArmyExperienceRules.EarnsExperience(report.defenderInitial, report.defenderSurvivors, report.attackerSurvivors))
                    attackerWins++;
                attackerExperienceTier = ArmyExperienceRules.RankForWins(attackerWins);
                attackerMorale = Mathf.Min(100f, attackerMorale + 3f);
            }
            else
            {
                remainingAttackers = report.attackerSurvivors;
                attackerMorale = Mathf.Max(0f, attackerMorale - 4f);
                attackerAdvances = false;

                if (ArmyExperienceRules.EarnsExperience(report.attackerSent, report.attackerSurvivors, report.defenderSurvivors))
                    defenderWins++;
                if (report.defenderSurvivors > 0)
                    AddSeaTroops(toId, enemyStack.OwnerTag, report.defenderSurvivors,
                        currentDefender.Tier, ArmyExperienceRules.RankForWins(defenderWins),
                        Mathf.Min(100f, currentDefender.Morale + 2f), defenderWins, currentDefender.IsTransport);
            }

            report.attackerExperienceAfter = attackerExperienceTier;
            report.defenderExperienceAfter = ArmyExperienceRules.RankForWins(defenderWins);
            reports.Add(report);
        }

        if (attackerAdvances && remainingAttackers > 0)
        {
            AddSeaTroops(toId, attackerTag, remainingAttackers,
                attackerTier, attackerExperienceTier, attackerMorale, attackerWins);
            using (new ProfileScope(this, toId, attackerTag, attackerTier, attackerExperienceTier, false))
                CommitStationaryTroops(toId, attackerTag, remainingAttackers);
        }
        else if (remainingAttackers > 0)
        {
            // A partial strike on transports returns the unharmed ships to their sea.
            AddSeaTroops(fromId, attackerTag, remainingAttackers, attackerTier,
                attackerExperienceTier, attackerMorale, attackerWins);
            using (new ProfileScope(this, fromId, attackerTag, attackerTier, attackerExperienceTier, false))
                CommitStationaryTroops(fromId, attackerTag, remainingAttackers);
        }
        foreach (CombatReport report in reports) PublishCombatReport(report);
        return true;
    }

    public int GetProductionTurnsForTier(int tier)
    {
        switch (tier)
        {
            case 2: return 2;
            case 3: return 3;
            default: return 1;
        }
    }

    void EnqueueRecruit(string provinceId, string ownerTag, int amount, int tier, int turns, float paidCost,
        bool isShip = false, string launchSeaId = null)
    {
        FinanceWorldRevision.ProductionQueueChanged();
        if (!_recruitQueues.TryGetValue(provinceId, out Queue<RecruitQueueItem> q))
        {
            q = new Queue<RecruitQueueItem>();
            _recruitQueues[provinceId] = q;
        }

        q.Enqueue(new RecruitQueueItem
        {
            amount = amount,
            tier = tier,
            remainingTurns = Mathf.Max(1, turns),
            queuedAtTurn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : -1,
            ownerTag = ownerTag,
            isShip = isShip, launchSeaId = launchSeaId,
            paidCost = Mathf.Max(0f, paidCost)
        });
    }

    int GetReservedRecruitAmount(string provinceId, RecruitQueueItem excludedItem = null)
    {
        if (!_recruitQueues.TryGetValue(provinceId, out Queue<RecruitQueueItem> queue) || queue == null) return 0;

        int reserved = 0;
        foreach (RecruitQueueItem item in queue)
            if (item != null && item != excludedItem)
                reserved += Mathf.Max(0, item.amount);
        return reserved;
    }

    static int GetUnreservedRecruitCapacity(ProvinceRuntimeData runtime, float treasury, int tier, int reserved, bool isShip = false)
    {
        if (runtime == null || runtime.RebellionState == RebellionState.Active) return 0;
        int manpower = Math.Max(0, runtime.GetRemainingRecruitmentCapacity() - Math.Max(0, reserved));
        float cost = MilitaryTierRules.UnitCost(tier, isShip);
        int affordable = cost > 0f ? (int)Math.Min(int.MaxValue, Math.Floor(Math.Max(0f, treasury) / (double)cost)) : 0;
        return Math.Min(manpower, affordable);
    }

    public int GetRecruitableTroops(string provinceId, string ownerTag, int tier)
    {
        EconomyManager economy = EconomyManager.Instance;
        ProvinceRuntimeData runtime = economy?.GetProvince(provinceId);
        ProvinceData province = MapManager.Instance?.GetProvince(provinceId);
        if (economy == null || runtime == null || province == null || !province.IsLand || province.OwnerTag != ownerTag)
            return 0;
        if (runtime.RebellionState == RebellionState.Active || !economy.CanRecruitTroops(ownerTag))
            return 0;
        if (!CanProduceMilitaryUnit(provinceId, ownerTag, tier, false, out _) || !CanShareExperience(provinceId, 0)
            || !CanShareUnitTier(provinceId, ownerTag, tier)) return 0;

        float availableTreasury = Mathf.Max(0f, economy.GetTreasury(ownerTag));
        return LimitRecruitmentByUpkeep(ownerTag, GetUnreservedRecruitCapacity(runtime, availableTreasury, tier, GetReservedRecruitAmount(provinceId)), tier, false);
    }

    void RefundRecruitItem(RecruitQueueItem item, EconomyManager economy, int unproducedAmount = -1)
    {
        if (item == null || economy == null || string.IsNullOrEmpty(item.ownerTag)) return;
        int amount = unproducedAmount < 0 ? item.amount : unproducedAmount;
        if (amount <= 0) return;

        float costPerTroop = item.amount > 0 && item.paidCost > 0f
            ? item.paidCost / item.amount
            : MilitaryTierRules.UnitCost(item.tier, item.isShip);
        economy.SpendTreasury(item.ownerTag, -Mathf.Max(0f, amount * costPerTroop));
    }

    /// <summary>
    /// Bir vilayetin kuyrugunu disariya okuma amacli verir (kopya liste).
    /// </summary>
    public List<RecruitQueueSnapshot> GetRecruitQueue(string provinceId)
    {
        List<RecruitQueueSnapshot> result = new List<RecruitQueueSnapshot>();
        if (!_recruitQueues.TryGetValue(provinceId, out Queue<RecruitQueueItem> q) || q == null) return result;

        foreach (RecruitQueueItem item in q)
        {
            result.Add(new RecruitQueueSnapshot
            {
                ProvinceId = provinceId,
                Amount = item.amount,
                Tier = item.tier,
                RemainingTurns = item.remainingTurns,
                OwnerTag = item.ownerTag,
                IsShip = item.isShip, LaunchSeaId = item.launchSeaId
            });
        }
        return result;
    }

    public bool TryGetQueuePreview(string provinceId, out int amount, out int remainingTurns)
        => TryGetQueuePreview(provinceId, out amount, out remainingTurns, out _);

    public bool TryGetQueuePreview(string provinceId, out int amount, out int remainingTurns, out int tier)
    {
        amount = 0;
        remainingTurns = 0;
        tier = 1;
        if (string.IsNullOrEmpty(provinceId)) return false;
        if (!_recruitQueues.TryGetValue(provinceId, out Queue<RecruitQueueItem> q) || q == null || q.Count == 0)
            return false;

        RecruitQueueItem first = q.Peek();
        if (first == null) return false;
        amount = Mathf.Max(0, first.amount);
        remainingTurns = Mathf.Max(0, first.remainingTurns);
        tier = first.tier;
        return amount > 0;
    }

    public int GetQueuedTroopCountForCountry(string countryTag)
    {
        if (string.IsNullOrEmpty(countryTag)) return 0;

        int total = 0;
        foreach (KeyValuePair<string, Queue<RecruitQueueItem>> entry in _recruitQueues)
        {
            if (entry.Value == null) continue;
            foreach (RecruitQueueItem item in entry.Value)
                if (item != null && item.ownerTag == countryTag)
                    total += Mathf.Max(0, item.amount);
        }
        return total;
    }

    public void RemoveAllTroopsForCountry(string countryTag)
    {
        FinanceWorldRevision.Changed();
        if (string.IsNullOrEmpty(countryTag)) return;

        EconomyManager economy = EconomyManager.Instance;
        MapManager map = MapManager.Instance;
        if (economy == null || map == null) return;

        HashSet<string> clearedProvinceIds = new HashSet<string>();
        foreach (ProvinceData province in map.GetAllProvinces())
        {
            if (province == null) continue;
            ProvinceRuntimeData runtime = economy.GetProvince(province.id);
            if (runtime == null || runtime.TroopOwnerTag != countryTag) continue;

            runtime.Troops = 0;
            runtime.ClearTroopOwnerTag();
            clearedProvinceIds.Add(province.id);
        }

        foreach (var seaEntry in _seaTroopsByProvince)
            foreach (string key in new List<string>(seaEntry.Value.Keys))
                if (LandStackOwner(key) == countryTag && seaEntry.Value.Remove(key)) FinanceWorldRevision.ProvinceChanged(seaEntry.Key);

        foreach (var landEntry in _additionalLandTroopsByProvince)
            if (landEntry.Value != null)
                foreach (string key in new List<string>(landEntry.Value.Keys))
                    if (LandStackOwner(key) == countryTag && landEntry.Value.Remove(key)) FinanceWorldRevision.ProvinceChanged(landEntry.Key);
        List<string> emptyLandEntries = new List<string>();
        foreach (var landEntry in _additionalLandTroopsByProvince)
            if (landEntry.Value == null || landEntry.Value.Count == 0) emptyLandEntries.Add(landEntry.Key);
        foreach (string provinceId in emptyLandEntries) _additionalLandTroopsByProvince.Remove(provinceId);

        var cancelledIds = CaptureCancelledMovementIds(countryTag, true);
        _pendingMoveOrders.RemoveAll(order => order != null && order.actorTag == countryTag);
        _pendingRouteMoveOrders.RemoveAll(order => order != null && order.actorTag == countryTag);
        NotifyMovementCancelled(cancelledIds);

        List<string> queueProvinceIds = new List<string>(_recruitQueues.Keys);
        foreach (string provinceId in queueProvinceIds)
        {
            if (!_recruitQueues.TryGetValue(provinceId, out Queue<RecruitQueueItem> queue)) continue;
            if (queue == null) continue;

            List<RecruitQueueItem> remaining = new List<RecruitQueueItem>();
            foreach (RecruitQueueItem item in queue)
            {
                if (item != null && item.ownerTag != countryTag)
                    remaining.Add(item);
            }

            if (remaining.Count == 0) _recruitQueues.Remove(provinceId);
            else _recruitQueues[provinceId] = new Queue<RecruitQueueItem>(remaining);
        }

        TroopLabelManager.Instance?.RefreshAllLabels();
        MarkMovementOrdersChanged();
    }

    // Derive unfinished evacuations from the armies themselves, including loaded saves.
    public void ProcessPeaceEvacuations()
    {
        MapManager map = MapManager.Instance;
        DiplomacyManager diplomacy = DiplomacyManager.Instance;
        if (map == null || diplomacy == null || EconomyManager.Instance == null) return;
        var pairs = new SortedSet<(string owner, string controller)>(Comparer<(string owner, string controller)>.Create((a, b) => {
            int order = StringComparer.Ordinal.Compare(a.owner, b.owner);
            return order != 0 ? order : StringComparer.Ordinal.Compare(a.controller, b.controller);
        }));
        var stacks = new List<LandTroopStack>();
        foreach (ProvinceData province in map.GetAllProvinces())
        {
            if (province == null || !province.IsLand || string.IsNullOrEmpty(province.ControllerTag)) continue;
            GetLandTroopStacks(province.id, stacks);
            foreach (var stack in stacks)
            {
                if (stack.Amount <= 0 || string.IsNullOrEmpty(stack.OwnerTag) || stack.OwnerTag == province.ControllerTag
                    || diplomacy.IsAtWar(stack.OwnerTag, province.ControllerTag)
                    || diplomacy.IsMilitaryAccessActive(stack.OwnerTag, province.ControllerTag)) continue;
                pairs.Add((stack.OwnerTag, province.ControllerTag));
            }
        }
        foreach (var pair in pairs) EvacuateTroopsAfterPeace(pair.owner, pair.controller, true);
    }

    /// <summary>
    /// Barisla iade edilen dusman topraginda kalmis iki tarafin birliklerini,
    /// en yakin kendi denetimindeki kara vilayetine geri ceker.
    /// </summary>
    public void EvacuateTroopsAfterPeace(string countryA, string countryB, bool onlyWithoutAccess = false)
    {
        EconomyManager eco = EconomyManager.Instance;
        MapManager map = MapManager.Instance;
        if (eco == null || map == null || string.IsNullOrEmpty(countryA) || string.IsNullOrEmpty(countryB)) return;

        HashSet<string> evacuationProvinceIds = new HashSet<string>(eco.GetOwnedProvinces(countryA));
        foreach (string provinceId in eco.GetOwnedProvinces(countryB))
            evacuationProvinceIds.Add(provinceId);
        var orderedEvacuationIds = new List<string>(evacuationProvinceIds);
        orderedEvacuationIds.Sort(StringComparer.Ordinal);

        foreach (string provinceId in orderedEvacuationIds)
        {
            ProvinceData province = map.GetProvince(provinceId);
            if (province == null || !province.IsLand) continue;
            ProvinceRuntimeData runtime = eco.GetProvince(province.id);
            if (runtime == null || runtime.Troops <= 0) continue;

            bool aInB = runtime.TroopOwnerTag == countryA && province.ControllerTag == countryB;
            bool bInA = runtime.TroopOwnerTag == countryB && province.ControllerTag == countryA;
            if (!aInB && !bInA) continue;

            string strandedTag = runtime.TroopOwnerTag;
            if (onlyWithoutAccess && DiplomacyManager.Instance?.IsMilitaryAccessActive(strandedTag, province.ControllerTag) == true) continue;
            int strandedTroops = runtime.Troops;
            using var profileScope = new ProfileScope(this, province.id, strandedTag, runtime.UnitTier, runtime.ExperienceTier, false);
            bool committedAction = GetAvailableTroopsForCountry(province.id, strandedTag) == 0;
            int tier = runtime.UnitTier, rank = runtime.ExperienceTier, wins = runtime.BattleWins;
            float morale = runtime.Morale;
            string nearestSafeProvinceId = FindNearestControlledProvince(province.id, strandedTag, map, eco, rank);
            if (string.IsNullOrEmpty(nearestSafeProvinceId)) continue;

            // Bu bir dagitma degil, konum transferidir: DisbandTroops burada
            // nufusu geri ekleyecegi icin kullanilmaz.
            runtime.Troops = 0;
            runtime.ClearTroopOwnerTag();

            if (!string.IsNullOrEmpty(nearestSafeProvinceId))
            {
                ProvinceRuntimeData safeRuntime = eco.GetProvince(nearestSafeProvinceId);
                if (safeRuntime != null)
                {
                    AddLandTroops(safeRuntime, strandedTag, strandedTroops, tier, rank, morale, wins);
                    if (committedAction) CommitMovementAction(province.id, nearestSafeProvinceId, strandedTag, tier, rank);
                }
            }
        }

        foreach (string provinceId in orderedEvacuationIds)
        {
            ProvinceData province = map.GetProvince(provinceId);
            ProvinceRuntimeData runtime = eco.GetProvince(provinceId);
            if (province == null || runtime == null || !province.IsLand) continue;
            List<LandTroopStack> stacks = GetLandTroopStacks(provinceId);
            foreach (LandTroopStack stack in stacks)
            {
                if (stack.OwnerTag != countryA && stack.OwnerTag != countryB) continue;
                bool crossesPeaceFront = (stack.OwnerTag == countryA && province.ControllerTag == countryB) ||
                    (stack.OwnerTag == countryB && province.ControllerTag == countryA);
                if (!crossesPeaceFront) continue;
                if (onlyWithoutAccess && DiplomacyManager.Instance?.IsMilitaryAccessActive(stack.OwnerTag, province.ControllerTag) == true) continue;
                string primaryOwner = runtime.TroopOwnerTag;
                if (string.IsNullOrEmpty(primaryOwner)) primaryOwner = province.OwnerTag;
                if (runtime.Troops > 0 && primaryOwner == stack.OwnerTag && runtime.UnitTier == stack.Tier && runtime.ExperienceTier == stack.ExperienceTier) continue;

                using var profileScope = new ProfileScope(this, provinceId, stack.OwnerTag, stack.Tier, stack.ExperienceTier, false);
                string safeProvinceId = FindNearestControlledProvince(provinceId, stack.OwnerTag, map, eco, stack.ExperienceTier);
                bool committedAction = GetAvailableTroopsForCountry(provinceId, stack.OwnerTag) == 0;
                if (string.IsNullOrEmpty(safeProvinceId) || !RemoveLandTroops(provinceId, stack.OwnerTag, stack.Amount)) continue;
                ProvinceRuntimeData safeRuntime = eco.GetProvince(safeProvinceId);
                AddLandTroops(safeRuntime, stack.OwnerTag, stack.Amount, stack.Tier,
                    stack.ExperienceTier, stack.Morale, stack.BattleWins);
                if (committedAction) CommitMovementAction(provinceId, safeProvinceId, stack.OwnerTag, stack.Tier, stack.ExperienceTier);
            }
        }

        TroopLabelManager.Instance?.RefreshAllLabels();
    }

    string FindNearestControlledProvince(string startProvinceId, string ownerTag, MapManager map, EconomyManager economy, int experienceTier = 0)
    {
        ProvinceData startNode = map?.GetProvince(startProvinceId);
        if (startNode == null || string.IsNullOrEmpty(ownerTag)) return null;

        string bestId = null;
        float minDistance = float.MaxValue;
        Vector2 startPos = new Vector2(startNode.cx, startNode.cy);
        foreach (string provinceId in economy.GetOwnedProvinces(ownerTag))
        {
            ProvinceData province = map.GetProvince(provinceId);
            if (province == null || !province.IsLand || province.ControllerTag != ownerTag ||
                !CanShareExperience(provinceId, experienceTier)) continue;
            float distance = Vector2.Distance(startPos, new Vector2(province.cx, province.cy));
            if (distance < minDistance || (distance == minDistance && string.CompareOrdinal(province.id, bestId) < 0))
            {
                minDistance = distance;
                bestId = province.id;
            }
        }
        return bestId;
    }

    /// <summary>
    /// Kuyruktaki bir kaydi index ile iptal eder.
    /// </summary>
    public bool CancelRecruitQueueItem(string provinceId, int index)
    {
        FinanceWorldRevision.Changed();
        if (!_recruitQueues.TryGetValue(provinceId, out Queue<RecruitQueueItem> q) || q == null || q.Count == 0) return false;
        if (index < 0 || index >= q.Count) return false;

        List<RecruitQueueItem> items = new List<RecruitQueueItem>(q);
        RecruitQueueItem cancelled = items[index];
        items.RemoveAt(index);
        _recruitQueues[provinceId] = new Queue<RecruitQueueItem>(items);
        RefundRecruitItem(cancelled, EconomyManager.Instance);
        return true;
    }

    /// <summary>
    /// Kuyruktaki bir kaydin adet/tier degerini gunceller.
    /// üretim ilerlemesi korunur; tier değişirse süre farkı uygulanır.
    /// </summary>
    public bool UpdateRecruitQueueItem(string provinceId, int index, int newAmount, int newTier)
    {
        FinanceWorldRevision.Changed();
        if (!_recruitQueues.TryGetValue(provinceId, out Queue<RecruitQueueItem> q) || q == null || q.Count == 0) return false;
        if (index < 0 || index >= q.Count) return false;
        if (newAmount <= 0) return false;

        List<RecruitQueueItem> items = new List<RecruitQueueItem>(q);
        RecruitQueueItem item = items[index];
        EconomyManager economy = EconomyManager.Instance;
        ProvinceRuntimeData runtime = economy?.GetProvince(provinceId);
        ProvinceData province = MapManager.Instance?.GetProvince(provinceId);
        if (item == null || economy == null || runtime == null || province == null || !province.IsLand || province.OwnerTag != item.ownerTag)
            return false;

        int tier = Mathf.Clamp(newTier, 1, 3);
        if (!CanProduceMilitaryUnit(provinceId, item.ownerTag, newTier, item.isShip, out _)) return false;
        float currentCost = item.paidCost > 0f ? item.paidCost : item.amount * MilitaryTierRules.UnitCost(item.tier, item.isShip);
        int available = GetUnreservedRecruitCapacity(runtime, economy.GetTreasury(item.ownerTag) + currentCost,
            tier, GetReservedRecruitAmount(provinceId, item), item.isShip);
        if (newAmount > available) return false;

        float newCost = newAmount * MilitaryTierRules.UnitCost(tier, item.isShip);
        float difference = newCost - currentCost;
        if (difference > 0f && !economy.SpendTreasury(item.ownerTag, difference)) return false;
        if (difference < 0f) economy.SpendTreasury(item.ownerTag, difference);
        int durationChange = GetProductionTurnsForTier(tier) - GetProductionTurnsForTier(item.tier);
        item.remainingTurns = Mathf.Max(1, item.remainingTurns + durationChange);
        item.amount = newAmount;
        item.tier = tier;
        item.paidCost = newCost;
        items[index] = item;
        _recruitQueues[provinceId] = new Queue<RecruitQueueItem>(items);
        return true;
    }

    public List<RecruitQueueSaveItem> ExportRecruitQueueState()
    {
        List<RecruitQueueSaveItem> list = new List<RecruitQueueSaveItem>();
        foreach (var kv in _recruitQueues)
        {
            string provinceId = kv.Key;
            Queue<RecruitQueueItem> q = kv.Value;
            if (q == null) continue;
            foreach (RecruitQueueItem it in q)
            {
                list.Add(new RecruitQueueSaveItem
                {
                    provinceId = provinceId,
                    amount = it.amount,
                    tier = it.tier,
                    remainingTurns = it.remainingTurns,
                    queuedAtTurn = it.queuedAtTurn, lastAdvancedTurn = it.lastAdvancedTurn,
                    ownerTag = it.ownerTag,
                    paidCost = it.paidCost,
                    isShip = it.isShip, launchSeaId = it.launchSeaId
                });
            }
        }
        return list;
    }

    public void ImportRecruitQueueState(List<RecruitQueueSaveItem> items)
    {
        FinanceWorldRevision.Changed();
        recruitPhaseTurn = -1;
        _recruitQueues.Clear();
        if (items == null) return;

        foreach (RecruitQueueSaveItem s in items)
        {
            if (s == null || string.IsNullOrEmpty(s.provinceId) || s.amount <= 0) continue;
            if (!_recruitQueues.TryGetValue(s.provinceId, out Queue<RecruitQueueItem> q))
            {
                q = new Queue<RecruitQueueItem>();
                _recruitQueues[s.provinceId] = q;
            }
            q.Enqueue(new RecruitQueueItem
            {
                amount = s.amount,
                tier = Mathf.Clamp(s.tier, 1, 3),
                isShip = s.isShip, launchSeaId = s.launchSeaId,
                remainingTurns = Mathf.Max(1, s.remainingTurns),
                // Eski kayitlarda bu alan yoktur (JsonUtility varsayilan olarak
                // 0 verir); -1, eski emrin mevcut turda yeni eklenmedigini belirtir.
                queuedAtTurn = s.queuedAtTurn > 0 ? s.queuedAtTurn : -1,
                lastAdvancedTurn = s.lastAdvancedTurn > 0 ? s.lastAdvancedTurn : -1,
                ownerTag = s.ownerTag,
                paidCost = s.paidCost > 0f ? s.paidCost : s.amount * MilitaryTierRules.UnitCost(s.tier, s.isShip)
            });
        }
    }

    void ProcessRecruitQueues()
    {
        FinanceWorldRevision.Changed();
        if (_recruitQueues.Count == 0) return;
        EconomyManager eco = EconomyManager.Instance;
        if (eco == null) return;

        List<string> provinceIds = new List<string>(_recruitQueues.Keys);
        provinceIds.Sort(StringComparer.Ordinal);
        foreach (string provinceId in provinceIds)
        {
            Queue<RecruitQueueItem> q = _recruitQueues[provinceId];
            if (q == null || q.Count == 0) continue;

            ProvinceRuntimeData queuedProvince = eco.GetProvince(provinceId);
            if (queuedProvince != null && queuedProvince.RebellionState == RebellionState.Active)
                continue;
            RecruitQueueItem item = q.Peek();
            if (item == null) continue;
            int processingTurn = TurnManager.Instance?.CurrentTurn ?? 1;
            if (item.lastAdvancedTurn == processingTurn) continue;
            item.lastAdvancedTurn = processingTurn;
            ProvinceRuntimeData r = eco.GetProvince(provinceId);
            ProvinceData province = MapManager.Instance?.GetProvince(provinceId);
            if (r == null || province == null || !province.IsLand || province.OwnerTag != item.ownerTag || province.ControllerTag != item.ownerTag ||
                (r.Troops > 0 && !string.IsNullOrEmpty(r.TroopOwnerTag) && r.TroopOwnerTag != item.ownerTag))
            {
                q.Dequeue();
                RefundRecruitItem(item, eco);
                OnRecruitFailed?.Invoke("Uretim emri artik gecerli degil; bedel iade edildi.");
                OnProductionActionResolved?.Invoke(provinceId, item.ownerTag, 0, 0,
                    new GameplayActionOutcome(ActionOutcomeKind.FailedDuringResolution,
                        new GameplayActionValidation(ActionFailure.InvalidAuthority, "Üretim konumu veya denetimi değişti; mevcut üretim iade kuralı uygulandı.")));
                continue;
            }

            // Lost/downgraded buildings suspend training without consuming more resources.
            if (!CanProduceMilitaryUnitConditions(provinceId, item.ownerTag, item.tier, item.isShip, false, out _)) continue;

            // Oyuncu ve bot emri aynı üretim fazında bir kez ilerler. Bot sunumu
            // üretimden önce biter; bu fazda doğan birlikleri sonraki karar turunda görür.
            if (item.remainingTurns > 1)
            {
                item.remainingTurns--;
                continue;
            }

            // Completed inexperienced recruits wait until the veteran army leaves.
            string deploymentId = item.isShip ? item.launchSeaId : provinceId;
            if (item.isShip && !CanLaunchShips(provinceId, deploymentId, item.ownerTag, item.tier)) continue;
            if (!CanShareExperience(deploymentId, 0, item.isShip ? item.ownerTag : null)
                || !CanShareUnitTier(deploymentId, item.ownerTag, item.tier)) continue;
            // The province's shared turn quota applies at completion too, including
            // old saves and repeated processing calls in the same turn.
            if (r.GetRemainingRecruitmentCapacity() <= 0) continue;

            int existingTroops = r.Troops;
            int deployable = item.isShip ? Math.Min(item.amount, GetShipLaunchCapacity(item.launchSeaId, item.ownerTag)) : item.amount;
            int actual = r.RecruitTroops(deployable);
            if (actual <= 0) continue;

            int ordered = item.amount;
            item.amount -= actual;
            item.paidCost *= item.amount / (float)ordered;
            if (item.amount <= 0) q.Dequeue();
            // Untrained troops and their paid cost stay queued for a later turn.
            if (item.isShip)
            {
                // RecruitTroops owns the shared population/quota bookkeeping; ships deploy at sea.
                r.Troops -= actual;
                AddSeaTroops(item.launchSeaId, item.ownerTag, actual, item.tier);
                if (SoundEffectManager.IsLocalPlayer(item.ownerTag))
                    SoundEffectManager.Play(SoundEffectManager.Effect.ShipLaunch);
            }
            else
            {
                r.Troops -= actual;
                AddLandTroops(r, item.ownerTag, actual, item.tier, 0, NewRecruitMorale);
            }
            OnTroopsRecruited?.Invoke(provinceId, actual);
            OnProductionActionResolved?.Invoke(provinceId, item.ownerTag, actual, item.amount,
                new GameplayActionOutcome(item.amount > 0 ? ActionOutcomeKind.Queued : ActionOutcomeKind.Applied,
                    new GameplayActionValidation(ActionFailure.None, item.amount > 0 ? "Kısmi üretim tamamlandı; kalan miktar kuyrukta." : "Üretim tamamlandı.")));
        }
    }

    void UpdateExperienceTier(ProvinceRuntimeData r)
    {
        if (r == null) return;
        r.SetProgressStats(r.SuccessfulMoves, r.BattleWins);
    }

    // Counts actual owners once, preserving tier and transport/ship identity.
    public readonly struct CountryArmyUpkeep
    {
        public readonly double Force, BaseCost, Cost, Population, SeaForce;
        public CountryArmyUpkeep(double force, double baseCost, double population, double seaForce = 0)
        { Force = force; BaseCost = baseCost; Population = population; SeaForce = seaForce; Cost = baseCost * CountryFinanceRules.Logistics(population, force); }
    }

    public Dictionary<string, CountryArmyUpkeep> CaptureArmyUpkeep(bool includeQueue = false)
        => CaptureArmyUpkeepCore(includeQueue, null, null);

    long upkeepReadRevision = long.MinValue;
    Dictionary<string, CountryArmyUpkeep> activeUpkeepRead, queuedUpkeepRead;
    MapManager upkeepReadMap;
    EconomyManager upkeepReadEconomy;
    Build upkeepReadBuildings;
    CountryArmyUpkeep ReadArmyUpkeep(string country, bool includeQueue)
    {
        if (upkeepReadRevision != FinanceWorldRevision.Value || upkeepReadMap != MapManager.Instance
            || upkeepReadEconomy != EconomyManager.Instance || upkeepReadBuildings != Build.Instance)
        {
            activeUpkeepRead = null; queuedUpkeepRead = null; upkeepReadRevision = FinanceWorldRevision.Value;
            upkeepReadMap = MapManager.Instance; upkeepReadEconomy = EconomyManager.Instance; upkeepReadBuildings = Build.Instance;
        }
        if (includeQueue && queuedUpkeepRead == null) queuedUpkeepRead = CaptureArmyUpkeep(true);
        if (!includeQueue && activeUpkeepRead == null) activeUpkeepRead = CaptureArmyUpkeep();
        var values = includeQueue ? queuedUpkeepRead : activeUpkeepRead;
        if (country == null) return default;
        if (values.TryGetValue(country, out var result)) return result;
        double population = 0;
        if (upkeepReadEconomy != null && upkeepReadMap != null)
            foreach (string id in upkeepReadEconomy.GetOwnedProvinces(country))
                if (upkeepReadMap.GetProvince(id)?.IsLand == true) population += Math.Max(0, upkeepReadEconomy.GetProvince(id)?.Population ?? 0);
        result = new CountryArmyUpkeep(0, 0, population);
        values[country] = result;
        return result;
    }

    internal CountryArmyUpkeep CaptureCountryUpkeep(string countryTag, IEnumerable<string> troopProvinceIds)
    {
        CaptureArmyUpkeepCore(true, countryTag, troopProvinceIds).TryGetValue(countryTag, out var value);
        return value;
    }

    Dictionary<string, CountryArmyUpkeep> CaptureArmyUpkeepCore(bool includeQueue, string countryTag,
        IEnumerable<string> troopProvinceIds)
    {
        var sums = new Dictionary<string, (double force, double cost, double seaForce)>();
        EconomyManager eco = EconomyManager.Instance;
        MapManager map = MapManager.Instance;
        if (eco == null || map == null) return new Dictionary<string, CountryArmyUpkeep>();
        void Add(string owner, string provinceId, int amount, int tier, bool ship, bool activeLand)
        {
            if (string.IsNullOrEmpty(owner) || (countryTag != null && owner != countryTag) || amount <= 0 || !MilitaryTierRules.ValidTier(tier)
                || eco.GetOwnedProvinces(owner).Count == 0) return;
            double camp = 1d;
            ProvinceData province = activeLand ? map.GetProvince(provinceId) : null;
            if (province?.IsLand == true && province.OwnerTag == owner && province.ControllerTag == owner && Build.Instance != null)
            {
                int level = Build.Instance.GetLevel(provinceId, BuildingKind.ArmyCamp);
                if (level >= 0 && level <= EconomyRules.MaxLevel(BuildingKind.ArmyCamp))
                    camp = BuildingEffectRules.GetArmyCampUpkeepMultiplier(level);
            }
            sums.TryGetValue(owner, out var sum);
            sums[owner] = (sum.force + amount, sum.cost + amount * CountryFinanceRules.UnitUpkeep(tier, ship) * camp,
                sum.seaForce + (map.GetProvince(provinceId)?.IsSea == true ? amount : 0));
        }
        IEnumerable<ProvinceData> primaryProvinces = map.GetAllProvinces();
        if (troopProvinceIds != null)
        {
            var selected = new List<ProvinceData>();
            foreach (string id in troopProvinceIds) selected.Add(map.GetProvince(id));
            primaryProvinces = selected;
        }
        foreach (var p in primaryProvinces)
        {
            if (p == null) continue;
            if (p.IsSea && !_seaTroopsByProvince.ContainsKey(p.id))
            {
                var legacy = eco.GetProvince(p.id);
                if (legacy != null) Add(legacy.TroopOwnerTag, p.id, legacy.Troops, legacy.UnitTier, true, false);
            }
            if (!p.IsLand) continue;
            var r = eco.GetProvince(p.id);
            if (r != null) Add(string.IsNullOrEmpty(r.TroopOwnerTag) ? p.OwnerTag : r.TroopOwnerTag,
                p.id, r.Troops, r.UnitTier, false, true);
        }
        foreach (var entry in _additionalLandTroopsByProvince)
            if (map.GetProvince(entry.Key)?.IsLand == true && entry.Value != null)
                foreach (var stack in entry.Value)
                    if (stack.Value != null) Add(LandStackOwner(stack.Key), entry.Key, stack.Value.amount, stack.Value.tier, false, true);
        foreach (var entry in _seaTroopsByProvince)
            if (map.GetProvince(entry.Key)?.IsSea == true && entry.Value != null)
                foreach (var stack in entry.Value)
                    if (stack.Value != null) Add(LandStackOwner(stack.Key), entry.Key, stack.Value.amount, stack.Value.tier, !stack.Value.isTransport, false);
        if (includeQueue)
            foreach (var entry in _recruitQueues)
                if (entry.Value != null) foreach (var item in entry.Value)
                    if (item != null) Add(item.ownerTag, entry.Key, item.amount, item.tier, item.isShip, !item.isShip);
        var result = new Dictionary<string, CountryArmyUpkeep>();
        foreach (var entry in sums)
        {
            double population = 0d;
            foreach (string id in eco.GetOwnedProvinces(entry.Key))
                if (map.GetProvince(id)?.IsLand == true) population += Math.Max(0, eco.GetProvince(id)?.Population ?? 0);
            result[entry.Key] = new CountryArmyUpkeep(entry.Value.force, entry.Value.cost, population, entry.Value.seaForce);
        }
        return result;
    }

    void ApplyArmyUpkeepCosts()
    {
        EconomyManager eco = EconomyManager.Instance;
        if (eco == null) return;
        foreach (var entry in CaptureArmyUpkeep()) eco.ApplyMilitaryUpkeep(entry.Key, entry.Value.Cost);
    }
    public double GetEstimatedUpkeepForCountryExact(string countryTag) => ReadArmyUpkeep(countryTag, false).Cost;
    public float GetEstimatedUpkeepForCountry(string countryTag) => (float)GetEstimatedUpkeepForCountryExact(countryTag);
    public double GetProjectedUpkeepForCountryExact(string countryTag, int additionalTroops = 0, int tier = 1, bool ship = false)
    {
        if (string.IsNullOrEmpty(countryTag) || EconomyManager.Instance == null) return 0d;
        var value = ReadArmyUpkeep(countryTag, true);
        double population = value.Population;
        return (value.BaseCost + Math.Max(0, additionalTroops) * CountryFinanceRules.UnitUpkeep(tier, ship))
            * CountryFinanceRules.Logistics(population, value.Force + Math.Max(0, additionalTroops));
    }
    public float GetProjectedUpkeepForCountry(string countryTag) => (float)GetProjectedUpkeepForCountryExact(countryTag);
    public float GetProjectedUpkeepForCountry(string countryTag, int additionalTroops) =>
        (float)GetProjectedUpkeepForCountryExact(countryTag, additionalTroops);
    public float GetProjectedUpkeepForCountry(string countryTag, int additionalTroops, int tier, bool ship) =>
        (float)GetProjectedUpkeepForCountryExact(countryTag, additionalTroops, tier, ship);
    public int GetCountryTroopCount(string countryTag, EconomyManager economy) => (int)Math.Min(int.MaxValue, ReadArmyUpkeep(countryTag, false).Force);
    public int GetSeaTroopTotalForCountry(string countryTag) => (int)Math.Min(int.MaxValue, ReadArmyUpkeep(countryTag, false).SeaForce);

    // Production reserves the future upkeep at the actual tier/type, without billing the queue today.
    int LimitRecruitmentByUpkeep(string owner, int maximum, int tier, bool ship)
    {
        double gross = EconomyManager.Instance?.GetCurrentGrossIncomeExact(owner) ?? 0d;
        var army = ReadArmyUpkeep(owner, true);
        double population = army.Population;
        double unitCost = CountryFinanceRules.UnitUpkeep(tier, ship);
        int low = 0, high = Math.Max(0, maximum);
        while (low < high)
        {
            int mid = low + (int)(((long)high - low + 1) / 2);
            if ((army.BaseCost + mid * unitCost) * CountryFinanceRules.Logistics(population, army.Force + mid) <= gross) low = mid;
            else high = mid - 1;
        }
        return low;
    }

    float GetTierAttackMultiplier(int tier)
    {
        return MilitaryTierRules.Strength(tier, false);
    }

    float GetExperienceAttackMultiplier(int expTier)
    {
        return ArmyExperienceRules.CombatMultiplier(expTier);
    }

    float GetTierDefenseMultiplier(int tier)
    {
        return MilitaryTierRules.Strength(tier, false);
    }

    float GetExperienceDefenseMultiplier(int expTier)
    {
        return ArmyExperienceRules.CombatMultiplier(expTier);
    }

    void RecordProvinceCapture(string provinceId, string previousOwnerTag)
    {
        if (!string.IsNullOrEmpty(provinceId))
            _capturedProvinceIdsThisTurn.Add(provinceId);
    }

    void PublishCombatReport(CombatReport report, bool undefended = false)
    {
        if (report == null) return;
        if (resolvingRoute != null && resolvingRoute.hasLandProfile && report.attackerTag == resolvingRoute.actorTag && report.attackerWon)
        {
            resolvingRoute.landExperienceRank = report.attackerExperienceAfter;
            resolvingRoute.amount = report.attackerSurvivors;
        }
        ProvinceData from = MapManager.Instance?.GetProvince(report.fromId);
        ProvinceData to = MapManager.Instance?.GetProvince(report.toId);
        report.controllerAfter = to?.ControllerTag;
        report.attackerSourceAfter = ProfileAmount(report.fromId, report.attackerTag, report.attackerTier,
            report.attackerExperience, from?.IsSea == true && report.attackerIsTransport);
        report.attackerTargetAfter = ProfileAmount(report.toId, report.attackerTag, report.attackerTier,
            report.attackerExperienceAfter, to?.IsSea == true && report.attackerIsTransport);
        report.defenderTargetAfter = ProfileAmount(report.toId, report.defenderTag, report.defenderTier,
            report.defenderExperienceAfter, to?.IsSea == true && report.defenderIsTransport);
        report.hasPresentationState = true;
        PublishCommandLandCombat(report);
        PublishCommandNavalCombat(resolvingNavalOrderId, report);
        if (undefended) OnUndefendedAttackResolved?.Invoke(report);
        else
        {
            if ((SoundEffectManager.IsLocalPlayer(report.attackerTag) || SoundEffectManager.IsLocalPlayer(report.defenderTag))
                && (TroopLabelManager.Instance == null || !TroopLabelManager.Instance.CanPlayBattlePresentation))
            {
                bool attackerShip = from != null && from.IsSea && report.combatType != CombatReportType.NavalLanding;
                SoundEffectManager.Play(attackerShip ? SoundEffectManager.Effect.ShipAttack : SoundEffectManager.Effect.AttackingSoldier);
                if (to != null && to.IsSea && !report.defenderIsTransport && report.defenderInitial > 0)
                    SoundEffectManager.Play(SoundEffectManager.Effect.DefendingShipCannon);
                else if (to != null && !to.IsSea && report.defenderInitial > 0)
                    SoundEffectManager.Play(SoundEffectManager.Effect.DefendingSoldier);
            }
            OnCombatResolved?.Invoke(report);
        }
    }

    public SeaTroopStack GetSeaTroopStack(string seaProvinceId, string ownerTag)
    {
        if (string.IsNullOrEmpty(seaProvinceId) || string.IsNullOrEmpty(ownerTag)) return default;
        return GetSeaTroopStacks(seaProvinceId).Find(stack => stack.OwnerTag == ownerTag
            && MatchesCommandProfile(seaProvinceId, ownerTag, stack.Tier, stack.ExperienceTier, stack.IsTransport));
    }

    CombatReport BuildCombatReport(
        string fromId,
        string toId,
        string attackerTag,
        string defenderTag,
        int attackerCount,
        int defenderCount,
        ProvinceRuntimeData attackerRuntime,
        ProvinceRuntimeData defenderRuntime,
        bool neutralTerrain)
    {
        return BuildCombatReport(fromId, toId, attackerTag, defenderTag, attackerCount, defenderCount,
            attackerRuntime != null ? attackerRuntime.UnitTier : 1,
            attackerRuntime != null ? attackerRuntime.ExperienceTier : 0,
            attackerRuntime != null ? attackerRuntime.Morale : 75f,
            defenderRuntime != null ? defenderRuntime.UnitTier : 1,
            defenderRuntime != null ? defenderRuntime.ExperienceTier : 0,
            defenderRuntime != null ? defenderRuntime.Morale : 75f,
            neutralTerrain, 1f, defenderRuntime);
    }

    CombatReport BuildCombatReport(
        string fromId,
        string toId,
        string attackerTag,
        string defenderTag,
        int attackerCount,
        int defenderCount,
        int attackerTier,
        int attackerExperienceTier,
        float attackerMorale,
        int defenderTier,
        int defenderExperienceTier,
        float defenderMorale,
        bool neutralTerrain,
        float attackerModifier,
        ProvinceRuntimeData defenderRuntime, bool defenderIsTransport = false)
    {
        float castleMultiplier = !neutralTerrain ? GetLandCastleDefenseMultiplier(toId) : 1f;
        CombatEstimate estimate = EstimateCombatWithProfiles(attackerCount, defenderCount,
            attackerTier, attackerExperienceTier, attackerMorale, defenderTier, defenderExperienceTier, defenderMorale,
            neutralTerrain, attackerModifier, defenderRuntime, castleMultiplier);
        if (neutralTerrain && defenderIsTransport)
        {
            estimate = EstimateTransportStrike(attackerCount, defenderCount, attackerTier, attackerExperienceTier,
                defenderTier, defenderExperienceTier);
        }
        return new CombatReport
        {
            combatType = neutralTerrain ? CombatReportType.Naval
                : (Mathf.Abs(attackerModifier - CombatRules.NavalLandingAttackModifier) < 0.001f
                    ? CombatReportType.NavalLanding : CombatReportType.Land),
            fromId = fromId, toId = toId, attackerTag = attackerTag, defenderTag = defenderTag,
            controllerBefore = MapManager.Instance?.GetProvince(toId)?.ControllerTag,
            attackerPower = estimate.attackerPower, defenderPower = estimate.defenderPower,
            attackerSent = attackerCount, defenderInitial = defenderCount,
            attackerLosses = estimate.attackerLosses, defenderLosses = estimate.defenderLosses,
            attackerSurvivors = estimate.attackerSurvivors, defenderSurvivors = estimate.defenderSurvivors,
            attackerWon = estimate.attackerWon, attackerTier = attackerTier, defenderTier = defenderTier,
            defenderIsTransport = neutralTerrain && defenderIsTransport,
            attackerExperience = attackerExperienceTier, defenderExperience = defenderExperienceTier,
            attackerExperienceAfter = attackerExperienceTier, defenderExperienceAfter = defenderExperienceTier
        };
    }

    // AI ve gercek savas ayni kayip/galibiyet hesabini kullanir. RNG, durum
    // degisikligi ve aday basina CombatReport tahsisi yoktur.
    public struct CombatEstimate
    {
        public float attackerPower, defenderPower;
        public int attackerLosses, defenderLosses, attackerSurvivors, defenderSurvivors;
        public bool attackerWon;
    }

    public float GetLandAttackMultiplier(LandTroopStack stack)
    {
        return GetTierAttackMultiplier(stack.Tier) * GetExperienceAttackMultiplier(stack.ExperienceTier)
            * GetMoraleCombatMultiplier(stack.Morale);
    }

    public float GetLandDefenseMultiplier(LandTroopStack stack)
    {
        return GetTierDefenseMultiplier(stack.Tier) * GetExperienceDefenseMultiplier(stack.ExperienceTier)
            * GetMoraleCombatMultiplier(stack.Morale);
    }

    public static float GetLandCastleDefenseMultiplier(string provinceId)
    {
        return Build.Instance != null
            ? BuildingEffectRules.GetCastleDefenseMultiplier(Build.Instance.GetLevel(provinceId, BuildingKind.Castle)) : 1f;
    }

    public CombatEstimate EstimateLandCombat(LandTroopStack attacker, int amount,
        LandTroopStack defender, ProvinceRuntimeData target, float castleMultiplier = -1f)
    {
        if (defender.Amount <= 0)
            return new CombatEstimate { attackerSurvivors = Mathf.Max(0, amount), attackerWon = amount > 0 };
        return EstimateCombatWithProfiles(amount, defender.Amount, attacker.Tier, attacker.ExperienceTier, attacker.Morale,
            defender.Tier, defender.ExperienceTier, defender.Morale, false, 1f, target,
            castleMultiplier >= 0f ? castleMultiplier : GetLandCastleDefenseMultiplier(target?.Id));
    }

    CombatEstimate EstimateCombatWithProfiles(int attackerCount, int defenderCount,
        int attackerTier, int attackerExperienceTier, float attackerMorale,
        int defenderTier, int defenderExperienceTier, float defenderMorale,
        bool neutralTerrain, float attackerModifier, ProvinceRuntimeData defenderRuntime, float castleMultiplier)
    {
        if (neutralTerrain)
            return EstimatePowerCombat(attackerCount, defenderCount, ShipPower(attackerCount, attackerTier, attackerExperienceTier),
                ShipPower(defenderCount, defenderTier, defenderExperienceTier));
        float attackerTierMultiplier = GetTierAttackMultiplier(attackerTier);
        float attackerExperienceMultiplier = GetExperienceAttackMultiplier(attackerExperienceTier);
        float attackerMoraleMultiplier = GetMoraleCombatMultiplier(attackerMorale);
        float terrainAttackMultiplier = neutralTerrain || defenderRuntime == null
            ? 1f
            : defenderRuntime.GetTerrainAttackMultiplier();
        float attackerPower = neutralTerrain
            ? NavalRules.GetSeaAttackPower(attackerCount, attackerTierMultiplier,
                attackerExperienceMultiplier, attackerMoraleMultiplier) * attackerModifier
                * terrainAttackMultiplier
            : attackerCount * attackerTierMultiplier * attackerExperienceMultiplier * attackerMoraleMultiplier
                * attackerModifier * terrainAttackMultiplier;

        float defenderPower = defenderCount
            * GetTierDefenseMultiplier(defenderTier)
            * GetExperienceDefenseMultiplier(defenderExperienceTier)
            * GetMoraleCombatMultiplier(defenderMorale)
            * (neutralTerrain || defenderRuntime == null ? 1f : defenderRuntime.GetTerrainDefenseMultiplier());
        if (!neutralTerrain) defenderPower *= castleMultiplier;

        CombatEstimate estimate = EstimateCombat(attackerCount, defenderCount, attackerPower, defenderPower);
        estimate.attackerPower = attackerPower; estimate.defenderPower = defenderPower;
        return estimate;
    }

    public static CombatEstimate EstimateCombat(int attackerCount, int defenderCount,
        float attackerPower, float defenderPower)
    {
        float strongestPower = Mathf.Max(1f, Mathf.Max(attackerPower, defenderPower));
        float powerGap = Mathf.Clamp01(Mathf.Abs(attackerPower - defenderPower) / strongestPower);
        float attackerLossRate;
        float defenderLossRate;
        if (attackerPower >= defenderPower)
        {
            // Yakın galibiyetler pahalıdır; ezici üstünlükte kazanan %5-%12,
            // muharebe galibi belirlendikten sonra yenilen taraf tamamen kaybedilir.
            attackerLossRate = Mathf.Lerp(0.30f, 0.05f, powerGap);
            defenderLossRate = Mathf.Lerp(0.35f, 0.65f, powerGap);
        }
        else
        {
            attackerLossRate = Mathf.Lerp(0.35f, 0.65f, powerGap);
            defenderLossRate = Mathf.Lerp(0.30f, 0.05f, powerGap);
        }
        int attackerLosses = Mathf.Clamp(Mathf.RoundToInt(attackerCount * attackerLossRate), 1, attackerCount);
        int defenderLosses = Mathf.Clamp(Mathf.RoundToInt(defenderCount * defenderLossRate), 1, defenderCount);
        int attackerSurvivors = Mathf.Max(0, attackerCount - attackerLosses);
        int defenderSurvivors = Mathf.Max(0, defenderCount - defenderLosses);
        float attackerSurvivorPower = attackerCount > 0
            ? attackerPower * (attackerSurvivors / (float)attackerCount)
            : 0f;
        float defenderSurvivorPower = defenderCount > 0
            ? defenderPower * (defenderSurvivors / (float)defenderCount)
            : 0f;

        bool attackerWon = attackerSurvivors > 0 &&
            (defenderSurvivors <= 0 || attackerSurvivorPower > defenderSurvivorPower);
        // No automatic retreat: all committed troops on the losing side are lost.
        // Use this same result in AI forecasts and actual combat resolution.
        if (attackerWon) { defenderLosses = defenderCount; defenderSurvivors = 0; }
        else { attackerLosses = attackerCount; attackerSurvivors = 0; }

        return new CombatEstimate
        {
            attackerLosses = attackerLosses,
            defenderLosses = defenderLosses,
            attackerSurvivors = attackerSurvivors,
            defenderSurvivors = defenderSurvivors,
            attackerWon = attackerWon
        };
    }

    float GetMoraleCombatMultiplier(float morale)
    {
        float normalized = Mathf.Clamp01(morale / 100f);
        return 0.88f + (normalized * 0.24f);
    }

    static uint GetTurnInitiative(string actorTag, int turn)
    {
        unchecked
        {
            uint hash = 2166136261u;
            if (!string.IsNullOrEmpty(actorTag))
            {
                for (int index = 0; index < actorTag.Length; index++)
                    hash = (hash ^ actorTag[index]) * 16777619u;
            }
            hash = (hash ^ (uint)turn) * 16777619u;
            hash ^= hash >> 16;
            return hash;
        }
    }

    /// <summary>
    /// Asama 4: Deniz erisim kurali
    /// - Ulke kendi kiyi komsulugundaki karasularina girebilir.
    /// - Deniz bolgesine komsu ulkeyle savas veya ticari anlasma varsa girebilir.
    /// - Acik deniz gibi sahipsiz/kiyi baglantisiz bolgeler serbest birakilir.
    /// </summary>
    bool CanEnterSeaProvince(string attackerTag, string fromProvinceId, string seaProvinceId)
    {
        var map = MapManager.Instance;
        return !string.IsNullOrEmpty(attackerTag) && map != null
            && map.GetProvince(fromProvinceId) != null && map.GetProvince(seaProvinceId)?.IsSea == true;
    }
}
