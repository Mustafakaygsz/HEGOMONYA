using UnityEngine;

public enum DiplomacyPointAction
{
    Trade, ImproveRelations, DeteriorateRelations, WhitePeace,
    MilitaryAccess, NonAggression, Ultimatum, PeaceTerms, Alliance, DeclareWar
}

// Raw production formulas; the bank quantizes their results to one decimal place.
public static class ActionPointRules
{
    public const float RecruitmentHP = 1f;
    public const float FriendlyMovementHP = 1f;
    public const float AssaultHP = 1.2f;
    public const float RetreatHP = 1f;
    public static float OneDecimal(float value) => Mathf.Round(value * 10f) / 10f;
    public static int MaxHP(int provinces, float economy, float population) => Mathf.Clamp(Mathf.RoundToInt(
        3.5f + Mathf.Log(1f + Mathf.Max(0, provinces), 2f) * 2.2f
        + Mathf.Min(2f, Mathf.Max(0f, economy) / 80000f * 1.5f)
        + Mathf.Min(1.5f, Mathf.Max(0f, population) / 500000f)), 6, 25);
    public static int StartHP(int max) => Mathf.RoundToInt(max / 3f);
    public static float HPPerTurn(int max, float economy) => Mathf.Clamp(max / 3.5f
        + Mathf.Min(1f, Mathf.Max(0f, economy) / 100000f), 1.5f, 7f);
    public static int MaxDP(int provinces, float economy) => Mathf.Clamp(Mathf.RoundToInt(2f
        + Mathf.Log10(Mathf.Max(10f, economy)) * 2.2f
        + Mathf.Min(3f, Mathf.Sqrt(Mathf.Max(0, provinces)) * .25f)), 8, 18);
    public static int StartDP(int max) => Mathf.RoundToInt(max / 3f);
    public static float DPPerTurn(int max, float economy, bool atWar) => (.5f + max / 10f
        + Mathf.Min(.6f, Mathf.Max(0f, economy) / 120000f)) * (atWar ? .7f : 1f);
    public static float RouteHP(int friendlySteps, int hostileSteps) =>
        (friendlySteps > 0 ? FriendlyMovementHP + (friendlySteps - 1) * .2f : 0f)
        + Mathf.Max(0, hostileSteps) * AssaultHP;
    public static float BuildingHP(BuildingKind kind, bool upgrade)
    {
        if (kind == BuildingKind.Headquarters) return upgrade ? 2f : 3f;
        if (kind == BuildingKind.Castle || kind == BuildingKind.ArmyCamp || kind == BuildingKind.Port)
            return upgrade ? 1f : 2f;
        return 1f;
    }
    public static float DiplomacyDP(DiplomacyPointAction action)
    {
        switch (action)
        {
            case DiplomacyPointAction.ImproveRelations: return .5f;
            case DiplomacyPointAction.DeteriorateRelations: return .2f;
            case DiplomacyPointAction.MilitaryAccess: return 2f;
            case DiplomacyPointAction.Ultimatum:
            case DiplomacyPointAction.DeclareWar: return 0f;
            case DiplomacyPointAction.NonAggression:
            case DiplomacyPointAction.PeaceTerms: return 3f;
            case DiplomacyPointAction.Alliance: return 5f;
            default: return 1f;
        }
    }
}
