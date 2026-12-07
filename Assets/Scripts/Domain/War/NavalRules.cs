public static class NavalRules
{
    public const float NavalModifier = 1.00f;
    public const float MinimumLandingSuperiority = 1.15f;

    public static bool CanDisembark(int shipTier, bool isTransport = false) => isTransport;

    public static float GetSeaAttackPower(float amount, float tierMultiplier, float experienceMultiplier, float moraleMultiplier)
    {
        // Naval combat has no terrain or morale modifiers.
        return amount * tierMultiplier * experienceMultiplier * NavalModifier;
    }

    public static bool CanAttemptLanding(float estimatedAttackPower, float estimatedDefenderPower)
    {
        return estimatedAttackPower >= estimatedDefenderPower * MinimumLandingSuperiority;
    }
}
