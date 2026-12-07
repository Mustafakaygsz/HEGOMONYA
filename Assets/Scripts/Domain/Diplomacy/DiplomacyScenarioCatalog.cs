using System;

namespace Hegemonya.Diplomacy
{
public enum DiplomacyScenarioArchetype
{
    BalancedMultipolar,
    BipolarWorld,
    RegionalRivalries,
    TradeNetwork,
    FracturedAlliances,
    PostWarTension,
    RisingHegemons,
    IsolationistWorld,
    PowderKeg,
    UncertainOrder
}

public readonly struct DiplomacyScenarioDescriptor
{
    public readonly int Id;
    public readonly int Variant;
    public readonly string Name;
    public readonly DiplomacyScenarioArchetype Archetype;
    public readonly float GlobalTension;
    public readonly int BlocCount;
    public readonly float BlocCohesion;
    public readonly float RivalryDensity;
    public readonly float CooperationDensity;
    public readonly float RelationVariance;
    public readonly float PersonalityVariance;
    public readonly float AggressionBias;
    public readonly float TradeBias;
    public readonly float AllianceBias;
    public readonly float LoyaltyBias;
    public readonly float OpportunismBias;
    public readonly float ThreatSensitivityBias;

    public DiplomacyScenarioDescriptor(
        int id,
        int variant,
        string name,
        DiplomacyScenarioArchetype archetype,
        float globalTension,
        int blocCount,
        float blocCohesion,
        float rivalryDensity,
        float cooperationDensity,
        float relationVariance,
        float personalityVariance,
        float aggressionBias,
        float tradeBias,
        float allianceBias,
        float loyaltyBias,
        float opportunismBias,
        float threatSensitivityBias)
    {
        Id = id;
        Variant = variant;
        Name = name ?? "Diplomasi Senaryosu";
        Archetype = archetype;
        GlobalTension = Clamp01(globalTension);
        BlocCount = Math.Max(0, blocCount);
        BlocCohesion = Clamp01(blocCohesion);
        RivalryDensity = Clamp(rivalryDensity, 0f, 0.2f);
        CooperationDensity = Clamp(cooperationDensity, 0f, 0.2f);
        RelationVariance = Clamp(relationVariance, 0.25f, 2f);
        PersonalityVariance = Clamp(personalityVariance, 0.25f, 2f);
        AggressionBias = Clamp(aggressionBias, -0.4f, 0.4f);
        TradeBias = Clamp(tradeBias, -0.4f, 0.4f);
        AllianceBias = Clamp(allianceBias, -0.4f, 0.4f);
        LoyaltyBias = Clamp(loyaltyBias, -0.4f, 0.4f);
        OpportunismBias = Clamp(opportunismBias, -0.4f, 0.4f);
        ThreatSensitivityBias = Clamp(threatSensitivityBias, -0.4f, 0.4f);
    }

    static float Clamp01(float value)
    {
        return Clamp(value, 0f, 1f);
    }

    static float Clamp(float value, float min, float max)
    {
        if (value < min) return min;
        return value > max ? max : value;
    }
}

public static class DiplomacyScenarioCatalog
{
    public const int ScenarioCount = 100;
    const int VariantsPerArchetype = 10;

    public static DiplomacyScenarioDescriptor GetScenario(int scenarioId)
    {
        int id = NormalizeScenarioId(scenarioId);
        int archetypeIndex = id / VariantsPerArchetype;
        int variant = id % VariantsPerArchetype;
        float variantSigned = ((variant / 9f) * 2f) - 1f;
        DiplomacyScenarioArchetype archetype = (DiplomacyScenarioArchetype)archetypeIndex;
        string name = GetArchetypeName(archetype) + " " + (variant + 1);

        switch (archetype)
        {
            case DiplomacyScenarioArchetype.BipolarWorld:
                return Create(id, variant, name, archetype,
                    0.60f + variantSigned * 0.07f, 2, 0.78f,
                    0.035f, 0.035f, 0.90f, 0.85f,
                    0.06f, -0.02f, 0.12f, 0.12f, -0.03f, 0.08f);

            case DiplomacyScenarioArchetype.RegionalRivalries:
                return Create(id, variant, name, archetype,
                    0.62f + variantSigned * 0.08f, 4 + variant % 2, 0.38f,
                    0.060f, 0.022f, 1.05f, 1.00f,
                    0.12f, -0.04f, -0.03f, -0.02f, 0.10f, 0.12f);

            case DiplomacyScenarioArchetype.TradeNetwork:
                return Create(id, variant, name, archetype,
                    0.28f + variantSigned * 0.06f, 3, 0.42f,
                    0.018f, 0.060f, 0.82f, 0.82f,
                    -0.10f, 0.24f, 0.08f, 0.05f, -0.03f, -0.10f);

            case DiplomacyScenarioArchetype.FracturedAlliances:
                return Create(id, variant, name, archetype,
                    0.55f + variantSigned * 0.10f, 4, 0.24f,
                    0.050f, 0.028f, 1.12f, 1.12f,
                    0.05f, -0.02f, -0.10f, -0.18f, 0.20f, 0.08f);

            case DiplomacyScenarioArchetype.PostWarTension:
                return Create(id, variant, name, archetype,
                    0.72f + variantSigned * 0.07f, 3, 0.52f,
                    0.052f, 0.030f, 0.95f, 0.92f,
                    0.04f, -0.05f, 0.02f, 0.08f, -0.02f, 0.20f);

            case DiplomacyScenarioArchetype.RisingHegemons:
                return Create(id, variant, name, archetype,
                    0.66f + variantSigned * 0.08f, 3, 0.34f,
                    0.048f, 0.024f, 1.02f, 1.15f,
                    0.18f, -0.04f, -0.04f, -0.08f, 0.18f, 0.10f);

            case DiplomacyScenarioArchetype.IsolationistWorld:
                return Create(id, variant, name, archetype,
                    0.42f + variantSigned * 0.08f, variant % 3 == 0 ? 0 : 2, 0.20f,
                    0.028f, 0.012f, 0.88f, 0.95f,
                    -0.02f, -0.18f, -0.24f, 0.02f, -0.06f, 0.08f);

            case DiplomacyScenarioArchetype.PowderKeg:
                return Create(id, variant, name, archetype,
                    0.86f + variantSigned * 0.07f, 4, 0.50f,
                    0.072f, 0.016f, 1.15f, 1.12f,
                    0.22f, -0.12f, -0.04f, -0.10f, 0.16f, 0.24f);

            case DiplomacyScenarioArchetype.UncertainOrder:
                return Create(id, variant, name, archetype,
                    0.50f + variantSigned * 0.18f, 1 + variant % 4, 0.30f,
                    0.038f + variant * 0.0015f, 0.036f - variant * 0.001f,
                    1.30f, 1.35f,
                    0.02f, 0.02f, 0.01f, -0.04f, 0.12f, 0.04f);

            default:
                return Create(id, variant, name, DiplomacyScenarioArchetype.BalancedMultipolar,
                    0.45f + variantSigned * 0.08f, 3 + variant % 2, 0.48f,
                    0.034f, 0.042f, 0.92f, 0.90f,
                    0f, 0.04f, 0.04f, 0.04f, 0f, 0f);
        }
    }

    public static int NormalizeScenarioId(int scenarioId)
    {
        int normalized = scenarioId % ScenarioCount;
        return normalized < 0 ? normalized + ScenarioCount : normalized;
    }

    static DiplomacyScenarioDescriptor Create(
        int id,
        int variant,
        string name,
        DiplomacyScenarioArchetype archetype,
        float tension,
        int blocs,
        float cohesion,
        float rivalryDensity,
        float cooperationDensity,
        float relationVariance,
        float personalityVariance,
        float aggressionBias,
        float tradeBias,
        float allianceBias,
        float loyaltyBias,
        float opportunismBias,
        float threatSensitivityBias)
    {
        return new DiplomacyScenarioDescriptor(
            id,
            variant,
            name,
            archetype,
            tension,
            blocs,
            cohesion,
            rivalryDensity,
            cooperationDensity,
            relationVariance,
            personalityVariance,
            aggressionBias,
            tradeBias,
            allianceBias,
            loyaltyBias,
            opportunismBias,
            threatSensitivityBias);
    }

    static string GetArchetypeName(DiplomacyScenarioArchetype archetype)
    {
        switch (archetype)
        {
            case DiplomacyScenarioArchetype.BipolarWorld: return "Iki Blok";
            case DiplomacyScenarioArchetype.RegionalRivalries: return "Bolgesel Rekabet";
            case DiplomacyScenarioArchetype.TradeNetwork: return "Ticaret Agi";
            case DiplomacyScenarioArchetype.FracturedAlliances: return "Parcalanmis Ittifaklar";
            case DiplomacyScenarioArchetype.PostWarTension: return "Savas Sonrasi Gerilim";
            case DiplomacyScenarioArchetype.RisingHegemons: return "Yukselen Hegemonlar";
            case DiplomacyScenarioArchetype.IsolationistWorld: return "Izolasyoncu Dunya";
            case DiplomacyScenarioArchetype.PowderKeg: return "Barut Ficisi";
            case DiplomacyScenarioArchetype.UncertainOrder: return "Belirsiz Duzen";
            default: return "Dengeli Cok Kutuplu";
        }
    }
}
}
