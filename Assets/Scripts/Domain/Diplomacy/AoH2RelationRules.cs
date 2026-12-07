using System;

namespace Hegemonya.Diplomacy
{
public static class AoH2RelationRules
{
    public const float InitialOpinion = 0f; // Civilization.buildDiplomacy(true).
    public const int ImprovementTurns = 35, MaintenanceInterval = 6;
    public const float FriendlyEnter = 44f, FriendlyLeave = 39f, HatedBelow = -25f;

    public static float Improve(float opinion, float powerRatio, int roll)
        => .125f + (.8425f + Math.Max(0, Math.Min(120, roll)) / 100f)
            * Math.Min(ClampOpinion(opinion) + 100f, 145f) / 200f
            * Math.Max(.325f, Math.Min(1f, powerRatio));

    public static float Decrease(float opinion, int roll)
        => -(26.25f + Math.Max(0, Math.Min(26, roll)) / 100f)
            * (.4f + .725f * (ClampOpinion(opinion) + 100f) / 200f);

    public static float WorldReaction(int modifier, float opinionOfTarget, float distance)
    {
        distance = Math.Max(0f, Math.Min(1f, distance));
        return -(distance < .375f ? modifier / 20f * (1f - distance) : 0f)
            + modifier * (-(ClampOpinion(opinionOfTarget) + modifier / 5) / 100f)
                * Math.Max(1f - distance * 1.35f, .01f);
    }

    public static int MaintenanceGroup(string country)
    {
        uint hash = 2166136261;
        foreach (char value in country ?? "") hash = unchecked((hash ^ value) * 16777619);
        return (int)(hash % MaintenanceInterval);
    }

    public static int MaintenanceSteps(int previousTurn, int currentTurn, int group)
    {
        if (currentTurn <= previousTurn) return 0;
        int first = previousTurn + 1;
        long next = (long)first + (group - first % MaintenanceInterval + MaintenanceInterval) % MaintenanceInterval;
        return next > currentTurn ? 0 : (int)(((long)currentTurn - next) / MaintenanceInterval + 1);
    }

    public static float Normalize(float opinion, int steps)
    {
        if (steps <= 0) return opinion;
        if (opinion > 15f) return opinion - .625f * Math.Min(steps, (int)Math.Ceiling((opinion - 15f) / .625f));
        if (opinion < -20f) return opinion + .535f * Math.Min(steps, (int)Math.Ceiling((-20f - opinion) / .535f));
        return opinion;
    }

    public static bool Friendly(float opinion, bool previous)
        => opinion > FriendlyEnter || previous && opinion >= FriendlyLeave;

    public static float ClampOpinion(float opinion)
        => float.IsNaN(opinion) || float.IsInfinity(opinion) ? 0f : Math.Max(-100f, Math.Min(100f, opinion));
}
}
