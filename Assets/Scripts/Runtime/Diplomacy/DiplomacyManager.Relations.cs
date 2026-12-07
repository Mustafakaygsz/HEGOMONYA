using System;
using System.Collections.Generic;
using Hegemonya.Diplomacy;
using UnityEngine;

public partial class DiplomacyManager
{
    const int RelationRulesVersion = 2;
    [Serializable]
    public sealed class RelationImprovementSave
    {
        public string actor, target;
        public int startedTurn, untilTurn, processedTurn;
        public RelationImprovementSave Copy() => (RelationImprovementSave)MemberwiseClone();
    }
    [Serializable]
    public sealed class ClosedEmbassySave
    {
        public string first, second;
        public int untilTurn;
    }
    readonly Dictionary<RelationshipKey, RelationImprovementSave> relationImprovements = new Dictionary<RelationshipKey, RelationImprovementSave>();
    readonly Dictionary<string, int> closedEmbassies = new Dictionary<string, int>();

    public bool IsEmbassyClosed(string actor, string target)
        => closedEmbassies.TryGetValue(MakeKey(actor, target), out int until) && GetCurrentDiplomacyTurn() < until;

    public int GetEmbassyClosedTurns(string actor, string target)
        => closedEmbassies.TryGetValue(MakeKey(actor, target), out int until) ? Math.Max(0, until - GetCurrentDiplomacyTurn()) : 0;

    public bool IsImprovingRelations(string actor, string target)
        => relationImprovements.TryGetValue(new RelationshipKey(actor, target), out var work)
            && GetCurrentDiplomacyTurn() < work.untilTurn;

    public int GetRelationImprovementTurns(string actor, string target)
        => relationImprovements.TryGetValue(new RelationshipKey(actor, target), out var work)
            ? Math.Max(0, work.untilTurn - GetCurrentDiplomacyTurn()) : 0;

    public bool IsFriendlyCountry(string observer, string other)
    {
        if (observer == other || string.IsNullOrEmpty(observer) || string.IsNullOrEmpty(other)) return false;
        bool previous = _relationships.TryGetValue(new RelationshipKey(observer, other), out var profile)
            ? profile.friendly : InitiallyFriendly(observer, other);
        return AoH2RelationRules.Friendly(GetRelationScore(observer, other), previous);
    }

    bool InitiallyFriendly(string observer, string other)
        => !_useLegacyInitialRelations && initialRelationsVersion == 3
            && DiplomacyNetworkGenerator.CreateInitialRelationship(_activeScenario, _activeScenarioSeed, observer, other,
                legacyOpinion: true).Trust > AoH2RelationRules.FriendlyEnter;

    internal int ActiveRelationImprovementCount(string actor)
    {
        int count = 0;
        foreach (var work in relationImprovements.Values)
            if (work.actor == actor && GetCurrentDiplomacyTurn() < work.untilTurn) count++;
        return count;
    }

    void RemoveCountryRelationActivities(string tag)
    {
        var courses = new List<RelationshipKey>();
        foreach (var course in relationImprovements)
            if (course.Value.actor == tag || course.Value.target == tag) courses.Add(course.Key);
        foreach (var key in courses) relationImprovements.Remove(key);
        var embassies = new List<string>();
        foreach (string key in closedEmbassies.Keys)
            if (TrySplitPairKey(key, out string a, out string b) && (a == tag || b == tag)) embassies.Add(key);
        foreach (string key in embassies) closedEmbassies.Remove(key);
    }

    public bool IsHatedCountry(string observer, string other)
        => observer != other && GetRelationScore(observer, other) < AoH2RelationRules.HatedBelow;

    public float GetDiplomaticUpkeep(string actor)
    {
        var countries = CountryManager.Instance;
        if (string.IsNullOrEmpty(actor) || countries?.countries == null) return 0;
        float cost = 0; bool alliance = false;
        foreach (string other in countries.countries.Keys)
        {
            if (other == actor || !ActiveDiplomaticCountry(other)) continue;
            if (IsFriendlyCountry(actor, other)) cost += .3f;
            if (IsNonAggressionActive(actor, other)) cost += .2f;
            if (HasNormalAgreement(actor, other, DiplomaticAgreementType.MilitaryAccess)) cost += .1f;
            alliance |= IsAllianceActive(actor, other);
        }
        return ActionPointRules.OneDecimal(cost + (alliance ? .6f : 0));
    }

    internal float RelationshipActionCost(string actor, string target, bool improve)
        => improve && IsImprovingRelations(actor, target) ? 0f
            : ActionPointRules.DiplomacyDP(improve ? DiplomacyPointAction.ImproveRelations : DiplomacyPointAction.DeteriorateRelations);

    int RelationRoll(string actor, string target, string action, int maximum)
        => Math.Min(maximum - 1, (int)(DeterministicRandom.HashToUnit(GetCurrentDiplomacyTurn(), actor + "|" + target, action) * maximum));

    float RelationPowerRatio(string actor, string target)
    {
        var economy = EconomyManager.Instance; var map = MapManager.Instance;
        if (economy == null || map == null) return 1f;
        return GetCountryDiplomaticMetrics(actor, economy, map).Power / GetCountryDiplomaticMetrics(target, economy, map).Power;
    }

    void ApplyRelationImprovement(string actor, string target)
    {
        float ratio = RelationPowerRatio(actor, target);
        float received = AoH2RelationRules.Improve(GetRelationScore(target, actor), ratio, RelationRoll(actor, target, "relation_improve_received", 121));
        float reciprocal = AoH2RelationRules.Improve(GetRelationScore(actor, target), 1f / Math.Max(.001f, ratio),
            RelationRoll(target, actor, "relation_improve_reciprocal", 121)) * .9175f;
        ApplyProfileChange(actor, target, reciprocal, 0, 0);
        ApplyProfileChange(target, actor, received, 0, 0);
    }

    void SuspendDiplomaticRelations(string actor, string target)
    {
        int turn = GetCurrentDiplomacyTurn();
        int duration = actor == CountryManager.Instance?.PlayerTag
            ? 15 + RelationRoll(actor, target, "embassy_closed", 36)
            : 8 + RelationRoll(actor, target, "embassy_closed", 8);
        string pair = MakeKey(actor, target);
        closedEmbassies[pair] = (int)Math.Min(int.MaxValue, (long)turn + duration);
        relationImprovements.Remove(new RelationshipKey(actor, target));
        relationImprovements.Remove(new RelationshipKey(target, actor));
        FinanceWorldRevision.ReadChanged();
    }

    void ProcessRelationImprovements(int completedTurn)
    {
        var work = new List<RelationImprovementSave>(relationImprovements.Values);
        work.Sort((a, b) => { int order = string.CompareOrdinal(a.actor, b.actor); return order != 0 ? order : string.CompareOrdinal(a.target, b.target); });
        foreach (var campaign in work)
        {
            var key = new RelationshipKey(campaign.actor, campaign.target);
            if (!relationImprovements.ContainsKey(key)) continue;
            if (completedTurn >= campaign.untilTurn || !ActiveDiplomaticCountry(campaign.actor) || !ActiveDiplomaticCountry(campaign.target)
                || IsAtWar(campaign.actor, campaign.target) || IsEmbassyClosed(campaign.actor, campaign.target)
                || GetRelationScore(campaign.actor, campaign.target) >= 100f && GetRelationScore(campaign.target, campaign.actor) >= 100f)
            { relationImprovements.Remove(key); continue; }
            if (campaign.processedTurn >= completedTurn) continue;
            campaign.processedTurn = completedTurn;
            RunDiplomaticMutation(() => {
                if (SpendDiplomacyPoints(campaign.actor, DiplomacyPointAction.ImproveRelations))
                    ApplyRelationImprovement(campaign.actor, campaign.target);
                return true;
            });
        }
        var expired = new List<string>();
        foreach (var embassy in closedEmbassies) if (embassy.Value <= completedTurn) expired.Add(embassy.Key);
        foreach (string pair in expired) closedEmbassies.Remove(pair);
    }

    float CapitalDistance(string first, string second)
    {
        var countries = CountryManager.Instance; var map = MapManager.Instance;
        if (countries == null || map == null) return 1f;
        var a = map.GetProvince(countries.GetCapitalProvinceId(first));
        var b = map.GetProvince(countries.GetCapitalProvinceId(second));
        if (a == null || b == null) return 1f;
        float width = map.idMap != null ? Math.Max(1, map.idMap.width) : 1;
        float height = map.idMap != null ? Math.Max(1, map.idMap.height) : 1;
        Vector2 pa = new Vector2(a.cx > 1 ? a.cx / width : a.cx, a.cy > 1 ? a.cy / height : a.cy);
        Vector2 pb = new Vector2(b.cx > 1 ? b.cx / width : b.cx, b.cy > 1 ? b.cy / height : b.cy);
        float dx = Mathf.Abs(pa.x - pb.x);
        if (map.horizontalWrapEnabled) dx = Mathf.Min(dx, 1f - dx);
        return Mathf.Clamp01(new Vector2(dx, pa.y - pb.y).magnitude / (map.horizontalWrapEnabled ? 1.118034f : 1.414214f));
    }

    void ApplyAoH2WorldReaction(string actor, string target, int modifier)
    {
        var countries = CountryManager.Instance;
        if (modifier <= 0 || countries?.countries == null) return;
        foreach (string observer in GetCountryTags(countries))
        {
            if (observer == actor || observer == target || !ActiveDiplomaticCountry(observer) || IsAtWar(observer, actor)) continue;
            float delta = AoH2RelationRules.WorldReaction(modifier, GetRelationScore(observer, target), CapitalDistance(observer, target));
            ApplyProfileChange(observer, actor, delta, 0, 0);
            ApplyProfileChange(actor, observer, delta, 0, 0);
        }
    }

    void ExportRelationState(DiplomacySnapshot snapshot)
    {
        foreach (var campaign in relationImprovements.Values)
            if (campaign.untilTurn > GetCurrentDiplomacyTurn()) snapshot.relationImprovements.Add(campaign.Copy());
        foreach (var embassy in closedEmbassies)
            if (embassy.Value > GetCurrentDiplomacyTurn() && TrySplitPairKey(embassy.Key, out string a, out string b))
                snapshot.closedEmbassies.Add(new ClosedEmbassySave { first = a, second = b, untilTurn = embassy.Value });
    }

    void ImportRelationState(DiplomacySnapshot snapshot)
    {
        relationImprovements.Clear(); closedEmbassies.Clear();
        if (snapshot == null || snapshot.diplomacyRulesVersion < RelationRulesVersion) return;
        int turn = GetCurrentDiplomacyTurn();
        if (snapshot.closedEmbassies != null)
            foreach (var embassy in snapshot.closedEmbassies)
                if (embassy != null && embassy.first != embassy.second && ActiveDiplomaticCountry(embassy.first)
                    && ActiveDiplomaticCountry(embassy.second) && embassy.untilTurn > turn && (long)embassy.untilTurn - turn <= 50)
                    closedEmbassies[MakeKey(embassy.first, embassy.second)] = embassy.untilTurn;
        if (snapshot.relationImprovements != null)
            foreach (var campaign in snapshot.relationImprovements)
                if (campaign != null && campaign.actor != campaign.target && ActiveDiplomaticCountry(campaign.actor)
                    && ActiveDiplomaticCountry(campaign.target) && !IsAtWar(campaign.actor, campaign.target)
                    && !IsEmbassyClosed(campaign.actor, campaign.target) && campaign.startedTurn >= 1 && campaign.startedTurn <= turn
                    && campaign.untilTurn > turn && (long)campaign.untilTurn - campaign.startedTurn <= AoH2RelationRules.ImprovementTurns
                    && campaign.processedTurn >= campaign.startedTurn && campaign.processedTurn <= turn)
                    relationImprovements[new RelationshipKey(campaign.actor, campaign.target)] = campaign.Copy();
    }
}
