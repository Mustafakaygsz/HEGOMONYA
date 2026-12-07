using System;

public static class MilitaryTierRules
{
    public static bool ValidTier(int tier) => tier >= 1 && tier <= 3;
    public static float UnitCost(int tier, bool ship) => (float)EconomyRules.FromLegacy(ship
        ? (tier == 3 ? 100f : tier == 2 ? 70f : 50f)
        : (tier == 3 ? 20f : tier == 2 ? 15f : 10f));
    public static float Strength(int tier, bool ship) => ship
        ? (tier == 3 ? 3.3f : tier == 2 ? 1.6f : 1f)
        : (tier == 3 ? 3.4f : tier == 2 ? 1.8f : 1f);
    public static int ShipRange(int tier) => Math.Max(1, Math.Min(3, tier));
    public static float RecruitmentHP(int tier, bool ship) => ValidTier(tier)
        ? (ship ? 1.5f : 1f) : float.PositiveInfinity;

    public static int RequiredLevel(int tier, bool ship, BuildingKind building)
    {
        if (!ValidTier(tier)) return int.MaxValue;
        if (!ship)
            return tier == 1 || (building != BuildingKind.Headquarters && building != BuildingKind.Castle
                && building != BuildingKind.Watchtower) ? 0 : tier == 2 ? 2 : 4;
        if (building == BuildingKind.Port || building == BuildingKind.Headquarters || building == BuildingKind.Lighthouse)
            return tier + 1;
        return 0;
    }

    public static string RequirementsText(int tier, bool ship)
    {
        if (!ship) return tier == 1 ? "Bina şartı yok" : tier == 2
            ? "Ordugâh 2 · Kale 2 · Gözetleme Kulesi 2"
            : "Ordugâh 4 · Kale 4 · Gözetleme Kulesi 4";
        return tier == 1 ? "Liman 2 · Ordugâh 2 · Deniz Feneri 2" : tier == 2
            ? "Liman 3 · Ordugâh 3 · Deniz Feneri 3"
            : "Liman 4 · Ordugâh 4 · Deniz Feneri 4";
    }
}
