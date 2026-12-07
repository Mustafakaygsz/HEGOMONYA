public static class CombatRules
{
    public const float NavalLandingAttackModifier = 0.85f;

    public static float ApplyNavalLandingModifier(float navalAttackPower)
    {
        return navalAttackPower * NavalLandingAttackModifier;
    }
}
