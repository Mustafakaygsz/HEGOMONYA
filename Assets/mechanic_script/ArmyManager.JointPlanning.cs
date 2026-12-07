using System;
using System.Collections.Generic;

public partial class ArmyManager
{
    // Aynı topoloji/erişim/profil kuralları. Ne konum ne de authoritative emir değiştirir.
    internal bool CanJointTransportStep(string actor, string profileSource, string from, string to, int plannedTier = 0, int plannedRank = -1)
    {
        using var scope = new ProfileScope(this, profileSource, actor, plannedTier, plannedRank, IsSeaProvince(profileSource) ? (bool?)true : null);
        bool adjacent = false; foreach (string id in GetTransitNeighbors(from)) adjacent |= id == to;
        var map = MapManager.Instance;
        bool seaProfile = map?.GetProvince(profileSource)?.IsSea == true;
        var sea = seaProfile ? GetSeaTroopStack(profileSource, actor) : default;
        var land = seaProfile ? default : GetCommandLandStack(profileSource, actor);
        int tier = seaProfile ? sea.Tier : land.Tier, experience = seaProfile ? sea.ExperienceTier : land.ExperienceTier;
        if (!adjacent || !MilitaryTierRules.ValidTier(tier) || (seaProfile && !sea.IsTransport)
            || (seaProfile ? sea.Amount : land.Amount) <= 0) return false;
        return CanTransitStep(actor, from, to, profileSource) && CanEnterWithExperience(actor, to, experience)
            && CanShareUnitTier(to, actor, tier);
    }

    // Geography-only paths are uncertain intentions; actual steps still require native command validation.
    internal List<List<string>> ReadJointSeaPaths(string actor, string source, Func<string, bool> allowed, out bool limited,
        bool geographyOnly = false, int plannedTier = 0, int plannedRank = -1)
    {
        limited = false;
        var paths = new List<List<string>> { new List<string> { source } };
        var seen = new HashSet<string>(StringComparer.Ordinal) { source };
        for (int i = 0; i < paths.Count; i++)
        {
            var path = paths[i]; if (path.Count > BotJointPolicy.SeaSteps) continue;
            foreach (string next in GetRedeploymentNeighbors(path[path.Count - 1]))
            {
                if (seen.Contains(next) || MapManager.Instance?.GetProvince(next)?.IsSea != true
                    || !allowed(next) || !geographyOnly && !CanJointTransportStep(actor, source, path[path.Count - 1], next, plannedTier, plannedRank)) continue;
                if (paths.Count >= BotJointPolicy.SeaLocations) { limited = true; return paths; }
                seen.Add(next); var copy = new List<string>(path) { next }; paths.Add(copy);
            }
        }
        return paths;
    }

    // Salt okunur çıkarma projeksiyonu; bütün düşman grupları gerçek savaş sırasıyla değerlendirilir.
    internal bool ReadJointLandingProjection(string actor, string profileSource, string approach, string target,
        int quantity, out CombatEstimate estimate, float maximumMorale = 100f, int plannedTier = 0, int plannedRank = -1)
    {
        using var scope = new ProfileScope(this, profileSource, actor, plannedTier, plannedRank, IsSeaProvince(profileSource) ? (bool?)true : null);
        estimate = default;
        var map = MapManager.Instance; var to = map?.GetProvince(target);
        var runtime = EconomyManager.Instance?.GetProvince(target);
        if (quantity <= 0 || map?.GetProvince(approach)?.IsSea != true || to?.IsLand != true || runtime == null
            || runtime.RebellionState == RebellionState.Active || !CanJointTransportStep(actor, profileSource, approach, target, plannedTier, plannedRank)) return false;
        if ((long)GetLandTroopCount(target, actor) + quantity > int.MaxValue) return false;
        // Askerî erişimli yabancı arazide native zafer işgal olmayabilir; hedef seçimi bunu kullanmaz.
        if (to.OwnerTag != actor && DiplomacyManager.Instance?.IsMilitaryAccessActive(actor, to.OwnerTag) == true
            && to.ControllerTag != actor) return false;
        var land = GetCommandLandStack(profileSource, actor);
        var profile = map.GetProvince(profileSource)?.IsSea == true ? GetSeaTroopStack(profileSource, actor)
            : new SeaTroopStack(actor, land.Amount, land.Tier, land.ExperienceTier, land.Morale, land.BattleWins, true);
        estimate = EstimateLandBattle(new LandTroopStack(actor, profile.Amount, profile.Tier, profile.ExperienceTier,
            Math.Min(profile.Morale, maximumMorale), profile.BattleWins), quantity, target, landing: true);
        return true;
    }

    internal CombatEstimate ReadJointCounterattack(WorldUnitRead attacker, WorldUnitRead defender, string target, int defenders)
        => EstimateCombatWithProfiles(attacker.Amount, defenders, attacker.Tier, attacker.ExperienceTier, attacker.Morale,
            defender.Tier, defender.ExperienceTier, defender.Morale, false,
            attacker.IsAtSea ? CombatRules.NavalLandingAttackModifier : 1f,
            EconomyManager.Instance?.GetProvince(target), GetLandCastleDefenseMultiplier(target));
}
