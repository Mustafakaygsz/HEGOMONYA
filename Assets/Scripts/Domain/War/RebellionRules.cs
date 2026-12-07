using System;

public static class RebellionRules
{
    public const float UnrestRiskThreshold = 0.80f;
    public const float ActiveRiskThreshold = 0.90f;
    public const float UnrestTaxMultiplier = 0.50f;
    public const int RebellionCooldownTurns = 5;

    public static float GetChance(float risk)
    {
        float normalized = Math.Max(0f, Math.Min(1f, (risk - UnrestRiskThreshold) / 0.20f));
        return 0.05f + normalized * 0.20f;
    }

    public static int GetRebelForce(int populationRecruitCap, float risk)
    {
        float normalized = Math.Max(0f, Math.Min(1f, (risk - ActiveRiskThreshold) / 0.10f));
        float share = 0.25f + normalized * 0.35f;
        int force = (int)(populationRecruitCap * share);
        return Math.Max(50, Math.Min(5000, force));
    }
}
