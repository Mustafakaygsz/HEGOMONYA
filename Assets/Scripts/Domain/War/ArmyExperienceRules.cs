using System;
using System.Collections.Generic;

/// <summary>Army history is independent of military technology and province ownership.</summary>
public static class ArmyExperienceRules
{
    // A win only advances army history when the opposing force is completely eliminated.
    public static bool EarnsExperience(int enemyInitial, int enemySurvivors, int ownSurvivors)
        => enemyInitial > 0 && enemySurvivors == 0 && ownSurvivors > 0;

    public static int RankForWins(int wins) => wins >= 7 ? 3 : wins >= 5 ? 2 : wins >= 3 ? 1 : 0;
    public static int MinimumWins(int rank) => rank >= 3 ? 7 : rank == 2 ? 5 : rank == 1 ? 3 : 0;
    public static int NormalizeWins(int rank, int wins) => wins < 0 ? MinimumWins(rank) : Math.Max(0, wins);
    public static float CombatMultiplier(int rank) => 1f + Math.Max(0, Math.Min(3, rank)) * 0.05f;
    public static bool TryRegisterProvinceRank(IDictionary<string, int> ranks, string provinceId, int rank)
    {
        if (string.IsNullOrEmpty(provinceId)) return false;
        if (ranks.TryGetValue(provinceId, out int existing)) return existing == rank;
        ranks.Add(provinceId, rank);
        return true;
    }
    public static int MergeWins(int firstAmount, int firstWins, int secondAmount, int secondWins)
    {
        long total = (long)Math.Max(0, firstAmount) + Math.Max(0, secondAmount);
        return total == 0 ? 0 : (int)(((long)Math.Max(0, firstAmount) * Math.Max(0, firstWins)
            + (long)Math.Max(0, secondAmount) * Math.Max(0, secondWins)) / total);
    }
}
