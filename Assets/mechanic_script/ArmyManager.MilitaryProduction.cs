using System;
using UnityEngine;

public partial class ArmyManager
{
    public void ResetProductionPhaseGuard()
    {
        recruitPhaseTurn = -1;
    }

    static readonly BuildingKind[] MilitaryBuildings = {
        BuildingKind.Headquarters, BuildingKind.Castle, BuildingKind.Watchtower,
        BuildingKind.Port, BuildingKind.Lighthouse
    };

    public bool CanProduceMilitaryUnit(string provinceId, string owner, int tier, bool ship, out string reason)
        => CanProduceMilitaryUnitConditions(provinceId, owner, tier, ship, true, out reason);

    internal bool CanProduceMilitaryUnitConditions(string provinceId, string owner, int tier, bool ship, bool newOrder, out string reason)
    {
        reason = "";
        ProvinceData province = MapManager.Instance?.GetProvince(provinceId);
        ProvinceRuntimeData runtime = EconomyManager.Instance?.GetProvince(provinceId);
        if (!MilitaryTierRules.ValidTier(tier)) reason = "Geçersiz birlik seviyesi.";
        else if (string.IsNullOrEmpty(owner) || province == null || runtime == null || !province.IsLand
            || province.OwnerTag != owner || province.ControllerTag != owner)
            reason = "Üretim için sahibi olduğun ve kontrol ettiğin bir kara vilayeti seç.";
        else if (runtime.RebellionState == RebellionState.Active) reason = "İsyan bulunan vilayette üretim yapılamaz.";
        else if (newOrder && !EconomyManager.Instance.CheckUnitResearch(owner, tier, ship, out string researchReason)) reason = researchReason;
        else if (newOrder && owner != CountryManager.Instance?.PlayerTag && tier != GetHighestProductionTier(owner, ship))
            reason = "Bot yalnız mevcut üretim merkezlerinin desteklediği en yüksek seviyeyi üretir.";
        else
        {
            foreach (BuildingKind building in MilitaryBuildings)
            {
                int required = MilitaryTierRules.RequiredLevel(tier, ship, building);
                if (required > 0 && (Build.Instance == null || Build.Instance.GetLevel(provinceId, building) < required))
                { reason = MilitaryTierRules.RequirementsText(tier, ship); return false; }
            }
        }
        return reason.Length == 0;
    }

    public int GetHighestProductionTier(string owner, bool ship)
    {
        using var timing = TurnManager.Instance?.Performance.Measure("ArmyManager.GetHighestProductionTier", owner);
        var economy = EconomyManager.Instance;
        if (economy == null || string.IsNullOrEmpty(owner)) return 0;
        for (int tier = 3; tier >= 1; tier--)
        {
            if (!economy.CheckUnitResearch(owner, tier, ship, out _)) continue;
            foreach (string id in economy.GetOwnedProvinces(owner))
                if (CanProduceMilitaryUnitConditions(id, owner, tier, ship, false, out _)) return tier;
        }
        return 0;
    }

    bool CanShareUnitTier(string provinceId, string owner, int tier) => MilitaryTierRules.ValidTier(tier);

    internal int GetShipLaunchCapacity(string seaId, string owner) => string.IsNullOrEmpty(seaId) || string.IsNullOrEmpty(owner)
        ? 0 : Math.Max(0, int.MaxValue - GetSeaTroopCount(seaId, owner));

    bool CanLaunchShips(string portId, string seaId, string owner, int tier)
    {
        if (string.IsNullOrEmpty(seaId) || !IsSeaProvince(seaId)) return false;
        if (GetShipLaunchCapacity(seaId, owner) == 0) return false;
        bool adjacent = false;
        foreach (string id in GetTransitNeighbors(portId)) if (id == seaId) { adjacent = true; break; }
        if (!adjacent || !CanEnterSeaProvince(owner, portId, seaId)
            || !CanEnterSeaWithTransport(owner, seaId, false)
            || !CanShareUnitTier(seaId, owner, tier) || !CanEnterWithExperience(owner, seaId, 0)) return false;
        foreach (SeaTroopStack stack in GetSeaTroopStacks(seaId))
            if (stack.OwnerTag != owner && DiplomacyManager.Instance?.IsAtWar(owner, stack.OwnerTag) == true) return false;
        return true;
    }

    public string GetShipLaunchSea(string portId, string owner, int tier)
    {
        string result = null;
        foreach (string id in GetTransitNeighbors(portId))
            if (CanLaunchShips(portId, id, owner, tier)
                && (result == null || string.CompareOrdinal(id, result) < 0)) result = id;
        return result;
    }

    public int GetRecruitableShips(string provinceId, string owner, int tier)
    {
        EconomyManager economy = EconomyManager.Instance;
        if (economy == null || !CanProduceMilitaryUnit(provinceId, owner, tier, true, out _)
            || !economy.CanRecruitTroops(owner) || GetShipLaunchSea(provinceId, owner, tier) == null) return 0;
        string seaId = GetShipLaunchSea(provinceId, owner, tier);
        return Math.Min(GetShipLaunchCapacity(seaId, owner), LimitRecruitmentByUpkeep(owner,
            GetUnreservedRecruitCapacity(economy.GetProvince(provinceId), economy.GetTreasury(owner), tier,
                GetReservedRecruitAmount(provinceId), true), tier, true));
    }

    public bool RecruitShipsWithTier(string provinceId, string owner, int amount, int tier)
        => TryRecruitShipsWithTier(provinceId, owner, amount, tier).Success;

    public RecruitmentResult TryRecruitShipsWithTier(string provinceId, string owner, int amount, int tier)
    {
        int actual = Math.Min(amount, GetRecruitableShips(provinceId, owner, tier));
        var request = new RecruitmentActionRequest(owner, provinceId, actual, tier, true, GetShipLaunchSea(provinceId, owner, tier));
        var quote = GameplayActionCommands.Evaluate(request);
        if (!quote.Legal) return RecruitmentFailure(quote.Reason);
        var outcome = GameplayActionCommands.Execute(request, quote.Cost);
        return outcome.Kind == ActionOutcomeKind.Queued ? new RecruitmentResult(actual, (float)quote.Cost.Money, "")
            : RecruitmentFailure(outcome.Validation.Reason);
    }

    private static RecruitmentResult RecruitmentFailure(string reason)
        => new RecruitmentResult(0, 0f, reason);
}

public readonly struct RecruitmentResult
{
    public int ActualAmount { get; }
    public float Cost { get; }
    public string FailureReason { get; }
    public bool Success => ActualAmount > 0 && string.IsNullOrEmpty(FailureReason);

    public RecruitmentResult(int actualAmount, float cost, string failureReason)
    {
        ActualAmount = actualAmount;
        Cost = cost;
        FailureReason = failureReason ?? string.Empty;
    }
}
