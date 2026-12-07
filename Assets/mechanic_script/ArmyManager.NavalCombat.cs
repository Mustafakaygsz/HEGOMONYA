using System;
using System.Collections.Generic;
using UnityEngine;

public partial class ArmyManager
{
    public bool IsCombatFleet(string provinceId, string owner)
        => IsSeaProvince(provinceId) && GetSeaTroopStack(provinceId, owner).Amount > 0
            && !GetSeaTroopStack(provinceId, owner).IsTransport;

    bool HasHostileFleet(string provinceId, string owner)
    {
        foreach (SeaTroopStack stack in GetSeaTroopStacks(provinceId))
            if (!stack.IsTransport && stack.Amount > 0 && stack.OwnerTag != owner
                && DiplomacyManager.Instance?.IsAtWar(owner, stack.OwnerTag) == true) return true;
        return false;
    }

    bool HasHostileLandArmy(string provinceId, string owner)
    {
        foreach (LandTroopStack stack in GetLandTroopStacks(provinceId))
            if (stack.Amount > 0 && stack.OwnerTag != owner
                && DiplomacyManager.Instance?.IsAtWar(owner, stack.OwnerTag) == true) return true;
        return false;
    }

    bool IsCoastalFireOrder(string owner, string fromId, string toId)
    {
        ProvinceData from = MapManager.Instance?.GetProvince(fromId), to = MapManager.Instance?.GetProvince(toId);
        return from != null && to != null && ((IsCombatFleet(fromId, owner) && to.IsLand)
            || (from.IsLand && to.IsSea && HasHostileFleetOrTransport(toId, owner)));
    }

    public bool CanAttackFleetInSameProvince(string owner, string province)
        => IsCombatFleet(province, owner) && HasHostileFleetOrTransport(province, owner);

    void ResolveCoLocatedNavalBattles()
    {
        var provinces = new List<string>(_seaTroopsByProvince.Keys);
        provinces.Sort(StringComparer.Ordinal);
        foreach (string province in provinces)
        {
            var fleets = GetSeaTroopStacks(province);
            foreach (var fleet in fleets)
            {
                if (fleet.IsTransport || !HasHostileFleetOrTransport(province, fleet.OwnerTag)) continue;
                using var profile = new ProfileScope(this, province, fleet.OwnerTag, fleet.Tier, fleet.ExperienceTier, false);
                var current = GetSeaTroopStack(province, fleet.OwnerTag);
                if (current.Amount <= 0 || !RemoveSeaTroops(province, fleet.OwnerTag, current.Amount)) continue;
                if (!TryResolveNavalBattlesOnEntry(province, province, fleet.OwnerTag, current.Amount, current))
                    AddSeaTroops(province, fleet.OwnerTag, current.Amount, current.Tier, current.ExperienceTier,
                        current.Morale, current.BattleWins);
            }
        }
    }

    // Sea-only BFS. Land may be a final firing target, never a transit shortcut.
    // Occupied intermediate seas cannot be jumped over to bypass a screening fleet.
    public void GetMilitaryReachableDistances(string fromId, string owner, Dictionary<string, int> result)
        => GetMilitaryReachableDistancesCore(fromId, owner, result);

    internal bool GetObservedMilitaryReachableDistances(WorldUnitRead unit, Dictionary<string, int> result,
        Func<string, bool> observed)
    {
        using var profile = new ProfileScope(this, unit.ProvinceId, unit.OwnerTag, unit.Tier, unit.ExperienceTier, unit.IsTransport);
        bool complete = true;
        GetMilitaryReachableDistancesCore(unit.ProvinceId, unit.OwnerTag, result, id => { bool known = observed(id); complete &= known; return known; });
        return complete;
    }

    bool GetMilitaryReachableDistancesCore(string fromId, string owner, Dictionary<string, int> result,
        Func<string, bool> observed = null, int plannedTier = 0, int maximumLocations = int.MaxValue)
    {
        if (result == null) return false;
        result.Clear();
        MapManager map = MapManager.Instance;
        ProvinceData from = map?.GetProvince(fromId);
        if (from == null || string.IsNullOrEmpty(owner)) return false;
        bool fleet = plannedTier > 0 || IsCombatFleet(fromId, owner);
        int range = fleet ? MilitaryTierRules.ShipRange(plannedTier > 0 ? plannedTier : GetSeaTroopStack(fromId, owner).Tier) : 1;
        var pending = new Queue<string>();
        var distances = new Dictionary<string, int> { [fromId] = 0 };
        pending.Enqueue(fromId);
        while (pending.Count > 0)
        {
            string current = pending.Dequeue();
            int distance = distances[current];
            if (distance >= range) continue;
            foreach (string next in GetTransitNeighbors(current))
            {
                if (distances.ContainsKey(next)) continue;
                ProvinceData province = map.GetProvince(next);
                if (province == null || (!province.IsSea && !province.IsLand)) continue;
                if (result.Count >= maximumLocations) return false;
                distances[next] = distance + 1;
                result[next] = distance + 1;
                if (!fleet || !province.IsSea || distance + 1 >= range) continue;
                if (observed != null && !observed(next)) continue;
                bool blocked = !CanEnterSeaProvince(owner, current, next);
                blocked |= !CanEnterSeaWithTransport(owner, next, false);
                foreach (SeaTroopStack resident in GetSeaTroopStacks(next))
                    if (resident.OwnerTag != owner && DiplomacyManager.Instance?.IsAtWar(owner, resident.OwnerTag) == true) blocked = true;
                if (!blocked) pending.Enqueue(next);
            }
        }
        return true;
    }

    public int GetMilitaryTargetDistance(string owner, string fromId, string toId)
    {
        var distances = new Dictionary<string, int>();
        GetMilitaryReachableDistances(fromId, owner, distances);
        return distances.TryGetValue(toId, out int distance) ? distance : 0;
    }

    bool TryGetSpecialMilitaryOrderCost(string owner, ProvinceData from, ProvinceData to,
        out bool handled, out float cost, int previewDistance = -1)
    {
        cost = 0f;
        bool fleet = IsCombatFleet(from.id, owner);
        bool coastalArmy = from.IsLand && to.IsSea && HasHostileFleetOrTransport(to.id, owner);
        handled = fleet || coastalArmy;
        if (!handled) return false;
        if ((previewDistance >= 0 ? previewDistance : GetMilitaryTargetDistance(owner, from.id, to.id)) <= 0) return false;
        if (to.IsLand)
        {
            if (!fleet || !HasHostileLandArmy(to.id, owner)) return false;
            cost = ActionPointRules.AssaultHP;
            return true;
        }
        if (!to.IsSea) return false;
        if (coastalArmy) { cost = ActionPointRules.AssaultHP; return true; }
        if (!CanEnterSeaProvince(owner, from.id, to.id) || !CanEnterSeaWithTransport(owner, to.id, false)
            || !CanEnterWithExperience(owner, to.id, GetArmyExperienceRank(from.id, owner))
            || !CanShareUnitTier(to.id, owner, GetSeaTroopStack(from.id, owner).Tier)) return false;
        bool hostile = false;
        foreach (SeaTroopStack target in GetSeaTroopStacks(to.id))
            if (target.OwnerTag != owner && DiplomacyManager.Instance?.IsAtWar(owner, target.OwnerTag) == true) hostile = true;
        cost = hostile ? ActionPointRules.AssaultHP : ActionPointRules.FriendlyMovementHP;
        return true;
    }

    static float ShipPower(int count, int tier, int rank)
        => Mathf.Max(0, count) * MilitaryTierRules.Strength(tier, true) * ArmyExperienceRules.CombatMultiplier(rank);

    static float CoastalLandDefensePower(int amount, int tier, int rank, string province)
        => amount * 2f * MilitaryTierRules.Strength(tier, false) * ArmyExperienceRules.CombatMultiplier(rank)
            * GetLandCastleDefenseMultiplier(province);

    internal static float ReadCoastalDefensePerUnit(int tier, int rank, string province)
        => CoastalLandDefensePower(1, tier, rank, province);

    static CombatEstimate EstimatePowerCombat(int attackerCount, int defenderCount, float attackerPower, float defenderPower)
    {
        // The defender wins exact power ties. Preserve at least one winning unit,
        // including a one-ship fight where rounding would otherwise kill both.
        bool won = attackerCount > 0 && (defenderCount <= 0 || attackerPower > defenderPower);
        float gap = Mathf.Clamp01(Mathf.Abs(attackerPower - defenderPower) / Mathf.Max(1f, Mathf.Max(attackerPower, defenderPower)));
        float lossRate = Mathf.Lerp(.30f, .05f, gap);
        int attackers = won ? Mathf.Max(1, attackerCount - Mathf.RoundToInt(attackerCount * lossRate)) : 0;
        int defenders = !won && defenderCount > 0 ? Mathf.Max(1, defenderCount - Mathf.RoundToInt(defenderCount * lossRate)) : 0;
        return new CombatEstimate { attackerPower = attackerPower, defenderPower = defenderPower, attackerWon = won,
            attackerSurvivors = attackers, defenderSurvivors = defenders,
            attackerLosses = attackerCount - attackers, defenderLosses = defenderCount - defenders };
    }

    CombatEstimate EstimateTransportStrike(int ships, int soldiers, int shipTier, int shipRank, int soldierTier, int soldierRank)
    {
        float power = ShipPower(ships, shipTier, shipRank);
        float soldierStrength = MilitaryTierRules.Strength(soldierTier, false) * ArmyExperienceRules.CombatMultiplier(soldierRank);
        int losses = Math.Min(soldiers, (int)Math.Floor(3d * power / Math.Max(.001f, soldierStrength) + .00001d));
        return new CombatEstimate { attackerPower = power, defenderPower = 0f, attackerWon = losses >= soldiers && ships > 0,
            attackerSurvivors = ships, attackerLosses = 0, defenderLosses = losses, defenderSurvivors = soldiers - losses };
    }

    CombatEstimate EstimateCoastalFire(bool attackingShip, bool adjacent, int amount,
        SeaTroopStack fleet, LandTroopStack soldiers, string toId)
    {
        int defenders = attackingShip ? soldiers.Amount : fleet.Amount;
        float attackerPower = attackingShip ? ShipPower(amount, fleet.Tier, fleet.ExperienceTier)
            : amount * 2f * MilitaryTierRules.Strength(soldiers.Tier, false) * ArmyExperienceRules.CombatMultiplier(soldiers.ExperienceTier);
        float defenderPower = attackingShip
            ? CoastalLandDefensePower(defenders, soldiers.Tier, soldiers.ExperienceTier, toId)
            : ShipPower(defenders, fleet.Tier, fleet.ExperienceTier);
        CombatEstimate estimate;
        if (attackingShip)
        {
            float unitDefense = defenders > 0 ? defenderPower / defenders : 1f;
            int losses = Math.Min(defenders, (int)Math.Floor(attackerPower / Math.Max(.001f, unitDefense) + .00001d));
            estimate = new CombatEstimate { attackerPower = attackerPower, defenderPower = defenderPower,
                attackerWon = losses == defenders, attackerSurvivors = amount,
                defenderLosses = losses, defenderSurvivors = defenders - losses };
        }
        else estimate = EstimatePowerCombat(amount, defenders, attackerPower, defenderPower);

        return estimate;
    }

    bool ExecuteCoastalFire(string owner, string fromId, string toId, int amount)
    {
        bool attackingShip = IsCombatFleet(fromId, owner);
        bool adjacent = GetMilitaryTargetDistance(owner, fromId, toId) == 1;
        SeaTroopStack fleet = attackingShip ? GetSeaTroopStack(fromId, owner) : default;
        LandTroopStack soldiers = !attackingShip ? GetCommandLandStack(fromId, owner) : default;
        string defenderOwner;
        int defenders, defenderTier, defenderRank, defenderWins;
        if (attackingShip)
        {
            soldiers = GetLandTroopStacks(toId).Find(s => s.Amount > 0 && s.OwnerTag != owner
                && DiplomacyManager.Instance?.IsAtWar(owner, s.OwnerTag) == true);
            if (soldiers.Amount <= 0) return false;
            defenderOwner = soldiers.OwnerTag; defenders = soldiers.Amount; defenderTier = soldiers.Tier;
            defenderRank = soldiers.ExperienceTier; defenderWins = soldiers.BattleWins;
        }
        else
        {
            foreach (SeaTroopStack target in GetSeaTroopStacks(toId))
                if (target.Amount > 0 && target.OwnerTag != owner
                    && DiplomacyManager.Instance?.IsAtWar(owner, target.OwnerTag) == true) { fleet = target; break; }
            if (fleet.Amount <= 0 || !adjacent) return false;
            defenderOwner = fleet.OwnerTag; defenders = fleet.Amount; defenderTier = fleet.Tier;
            defenderRank = fleet.ExperienceTier; defenderWins = fleet.BattleWins;
        }
        int attackerTier = attackingShip ? fleet.Tier : soldiers.Tier;
        int attackerRank = attackingShip ? fleet.ExperienceTier : soldiers.ExperienceTier;
        int attackerWins = attackingShip ? fleet.BattleWins : soldiers.BattleWins;
        CombatEstimate estimate = EstimateCoastalFire(attackingShip, adjacent, amount, fleet, soldiers, toId);

        if (ArmyExperienceRules.EarnsExperience(defenders, estimate.defenderSurvivors, estimate.attackerSurvivors)) attackerWins++;
        if (ArmyExperienceRules.EarnsExperience(amount, estimate.attackerSurvivors, estimate.defenderSurvivors)) defenderWins++;
        ApplyStationaryCombatState(fromId, owner, amount, estimate.attackerSurvivors, attackerWins, attackerRank, attackerTier);
        ApplyStationaryCombatState(toId, defenderOwner, defenders, estimate.defenderSurvivors, defenderWins, defenderRank, defenderTier);
        using (new ProfileScope(this, fromId, owner, attackerTier, ArmyExperienceRules.RankForWins(attackerWins), attackingShip ? (bool?)false : null))
            CommitStationaryTroops(fromId, owner, estimate.attackerSurvivors);
        var report = new CombatReport { combatType = CombatReportType.Naval, fromId = fromId, toId = toId,
            attackerTag = owner, defenderTag = defenderOwner, attackerStayedAtSource = true,
            attackerSent = amount, defenderInitial = defenders, attackerTier = attackerTier, defenderTier = defenderTier,
            defenderIsTransport = !attackingShip && fleet.IsTransport,
            attackerPower = estimate.attackerPower, defenderPower = estimate.defenderPower, attackerWon = estimate.attackerWon,
            attackerLosses = estimate.attackerLosses, defenderLosses = estimate.defenderLosses,
            attackerSurvivors = estimate.attackerSurvivors, defenderSurvivors = estimate.defenderSurvivors,
            attackerExperience = attackerRank, defenderExperience = defenderRank,
            attackerExperienceAfter = ArmyExperienceRules.RankForWins(attackerWins), defenderExperienceAfter = ArmyExperienceRules.RankForWins(defenderWins),
            controllerBefore = MapManager.Instance?.GetProvince(toId)?.ControllerTag };
        PublishCombatReport(report);
        OnTroopsMoved?.Invoke(fromId, toId, amount);
        OnArmyMovementResolved?.Invoke(fromId, toId, owner);
        return true;
    }

    void ApplyStationaryCombatState(string id, string owner, int committed, int survivors, int wins, int originalRank = -1, int tier = 0, float? morale = null)
    {
        FinanceWorldRevision.Changed();
        using var profileScope = new ProfileScope(this, id, owner, tier, originalRank, null);
        if (IsSeaProvince(id))
        {
            var profile = GetSeaTroopStack(id, owner);
            if (profile.Amount < committed || !RemoveSeaTroops(id, owner, committed)) return;
            if (survivors > 0) AddSeaTroops(id, owner, survivors, profile.Tier,
                ArmyExperienceRules.RankForWins(wins), morale ?? profile.Morale, wins, profile.IsTransport);
        }
        else
        {
            var runtime = EconomyManager.Instance?.GetProvince(id);
            var profile = GetCommandLandStack(id, owner);
            if (runtime == null || profile.Amount < committed || !RemoveLandTroops(id, owner, committed)) return;
            if (survivors > 0) AddLandTroops(runtime, owner, survivors, profile.Tier,
                ArmyExperienceRules.RankForWins(wins), morale ?? profile.Morale, wins);
        }
        FinanceWorldRevision.ProvinceChanged(id);
    }

    [Serializable] public class StationaryActionSaveItem { public string provinceId, ownerTag; public int amount; }
    readonly Dictionary<string, Dictionary<string, int>> stationaryCommitments = new Dictionary<string, Dictionary<string, int>>();
    int stationaryCommitmentTurn = -1;
    void RefreshStationaryCommitments()
    {
        int turn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 1;
        if (stationaryCommitmentTurn == turn) return;
        stationaryCommitmentTurn = turn; stationaryCommitments.Clear();
    }
    int GetStationaryCommittedTroops(string id, string owner)
    {
        int turn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 1;
        if (stationaryCommitmentTurn != turn) return 0;
        if (!stationaryCommitments.TryGetValue(id, out var owners)) return 0;
        owners.TryGetValue(owner, out int legacy);
        owners.TryGetValue(CommandProfileKey(id, owner), out int amount);
        return amount + legacy;
    }
    void CommitStationaryTroops(string id, string owner, int amount)
    {
        if (amount <= 0) return;
        RefreshStationaryCommitments();
        if (!stationaryCommitments.TryGetValue(id, out var owners)) stationaryCommitments[id] = owners = new Dictionary<string, int>();
        string key = CommandProfileKey(id, owner);
        owners.TryGetValue(key, out int previous);
        owners[key] = previous + amount;
    }
}
