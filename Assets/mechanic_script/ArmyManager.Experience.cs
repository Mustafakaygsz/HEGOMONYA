using UnityEngine;

public partial class ArmyManager
{
    const string ExperienceConflictMessage = "Farkli yildiz kademesindeki ordular ayni vilayette bulunamaz.";

    static string LandStackOwner(string key)
    {
        int separator = key.IndexOf('|');
        return separator < 0 ? key : key.Substring(0, separator);
    }

    static string LandProfileKey(string owner, int tier, int rank) => owner + "|" + tier + "|" + rank;

    int resolvingLandRank = -1;
    PendingRouteMoveOrder resolvingRoute;
    LandTroopStack GetCommandLandStack(string province, string owner)
        => GetLandTroopStacks(province).Find(stack => stack.OwnerTag == owner
            && MatchesCommandProfile(province, owner, stack.Tier, stack.ExperienceTier));

    string FindAdditionalLandKey(string provinceId, string owner, int tier = 0, int rank = -1)
    {
        if (!_additionalLandTroopsByProvince.TryGetValue(provinceId, out var stacks) || stacks == null) return null;
        foreach (var entry in stacks)
            if (entry.Value != null && LandStackOwner(entry.Key) == owner && (tier <= 0 || entry.Value.tier == tier)
                && (rank < 0 || entry.Value.experienceTier == rank)) return entry.Key;
        return null;
    }

    public int GetArmyExperienceRank(string provinceId, string ownerTag)
    {
        if (MapManager.Instance?.GetProvince(provinceId)?.IsSea == true)
            return GetSeaTroopStack(provinceId, ownerTag).ExperienceTier;
        return GetCommandLandStack(provinceId, ownerTag).ExperienceTier;
    }

    bool CanShareExperience(string provinceId, int rank, string ownerTag = null)
    {
        return true;
    }

    // Tier and experience identify separate groups, including after a victory promotion.
    bool CanEnterWithExperience(string actor, string provinceId, int rank)
    {
        return true;
    }

    bool CanFinishNavalEntryWithExperience(string actor, string provinceId, int amount, SeaTroopStack source, bool departingFromTarget = false)
    {
        if (source.IsTransport) return CanEnterSeaWithTransport(actor, provinceId, true)
            && CanEnterWithExperience(actor, provinceId, source.ExperienceTier);
        int wins = source.BattleWins;
        int rank = source.ExperienceTier;
        float morale = source.Morale;
        int committed = amount;
        foreach (SeaTroopStack defender in GetSeaTroopStacks(provinceId))
        {
            if (defender.OwnerTag == actor || DiplomacyManager.Instance?.IsAtWar(actor, defender.OwnerTag) != true) continue;
            CombatEstimate forecast = defender.IsTransport
                ? EstimateTransportStrike(amount, defender.Amount, source.Tier, rank, defender.Tier, defender.ExperienceTier)
                : EstimateCombatWithProfiles(amount, defender.Amount, source.Tier, rank, morale,
                    defender.Tier, defender.ExperienceTier, defender.Morale, true, 1f, null, 1f);
            if (!forecast.attackerWon)
                return !defender.IsTransport || committed >= source.Amount || rank == source.ExperienceTier;
            amount = forecast.attackerSurvivors;
            if (ArmyExperienceRules.EarnsExperience(defender.Amount, forecast.defenderSurvivors, amount)) wins++;
            rank = ArmyExperienceRules.RankForWins(wins);
            morale = Mathf.Min(100f, morale + 3f);
        }
        return (departingFromTarget && committed >= source.Amount) || CanEnterWithExperience(actor, provinceId, rank);
    }
}
