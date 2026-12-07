using System;

namespace Hegemonya.Diplomacy
{
public enum InitialDiplomaticApproach
{
    Wary,
    Moderate,
    Friendly
}

public enum DiplomaticConnectionKind
{
    Neutral,
    SameBloc,
    Cooperative,
    Rivalry
}

public readonly struct DiplomaticPersonality
{
    public readonly float Aggression;
    public readonly float RiskTolerance;
    public readonly float Loyalty;
    public readonly float Opportunism;
    public readonly float TradeAffinity;
    public readonly float ThreatSensitivity;
    public readonly float Forgiveness;
    public readonly float AllianceAffinity;

    public DiplomaticPersonality(
        float aggression,
        float riskTolerance,
        float loyalty,
        float opportunism,
        float tradeAffinity,
        float threatSensitivity,
        float forgiveness,
        float allianceAffinity)
    {
        Aggression = Clamp01(aggression);
        RiskTolerance = Clamp01(riskTolerance);
        Loyalty = Clamp01(loyalty);
        Opportunism = Clamp01(opportunism);
        TradeAffinity = Clamp01(tradeAffinity);
        ThreatSensitivity = Clamp01(threatSensitivity);
        Forgiveness = Clamp01(forgiveness);
        AllianceAffinity = Clamp01(allianceAffinity);
    }

    static float Clamp01(float value)
    {
        if (value < 0f) return 0f;
        return value > 1f ? 1f : value;
    }
}

public readonly struct InitialDiplomaticRelationship
{
    public readonly float Trust;
    public readonly InitialDiplomaticApproach Approach;
    public readonly DiplomaticConnectionKind Connection;
    public readonly int FromBloc;
    public readonly int ToBloc;

    public InitialDiplomaticRelationship(
        float trust,
        InitialDiplomaticApproach approach,
        DiplomaticConnectionKind connection,
        int fromBloc,
        int toBloc)
    {
        Trust = Clamp(trust, -100f, 100f);
        Approach = approach;
        Connection = connection;
        FromBloc = fromBloc;
        ToBloc = toBloc;
    }

    static float Clamp(float value, float min, float max)
    {
        if (value < min) return min;
        return value > max ? max : value;
    }
}

public static class DiplomacyNetworkGenerator
{
    const uint BlocSalt = 0xA341316Cu;
    const uint LinkSalt = 0xC8013EA4u;
    const uint PairNoiseSalt = 0xAD90777Du;
    const uint DirectionNoiseSalt = 0x7E95761Eu;
    const uint AggressionSalt = 0x9E3779B9u;
    const uint RiskSalt = 0x85EBCA6Bu;
    const uint LoyaltySalt = 0xC2B2AE35u;
    const uint OpportunismSalt = 0x27D4EB2Fu;
    const uint TradeSalt = 0x165667B1u;
    const uint ThreatSalt = 0xD3A2646Cu;
    const uint ForgivenessSalt = 0xFD7046C5u;
    const uint AllianceSalt = 0xB55A4F09u;

    public static InitialDiplomaticRelationship CreateInitialRelationship(
        DiplomacyScenarioDescriptor scenario,
        int scenarioSeed,
        string fromTag,
        string toTag,
        bool legacyOpinion = false)
    {
        if (string.IsNullOrEmpty(fromTag) || string.IsNullOrEmpty(toTag) || fromTag == toTag)
        {
            return new InitialDiplomaticRelationship(
                0f,
                InitialDiplomaticApproach.Moderate,
                DiplomaticConnectionKind.Neutral,
                -1,
                -1);
        }

        int fromBloc = GetCountryBloc(scenario, scenarioSeed, fromTag);
        int toBloc = GetCountryBloc(scenario, scenarioSeed, toTag);
        bool sameBloc = fromBloc >= 0 && fromBloc == toBloc;
        float linkRoll = ToUnit(HashPair(scenarioSeed, fromTag, toTag, LinkSalt));

        DiplomaticConnectionKind connection = DiplomaticConnectionKind.Neutral;
        if (linkRoll < scenario.RivalryDensity)
            connection = DiplomaticConnectionKind.Rivalry;
        else if (linkRoll > 1f - scenario.CooperationDensity)
            connection = DiplomaticConnectionKind.Cooperative;
        else if (sameBloc)
            connection = DiplomaticConnectionKind.SameBloc;

        // Preserve scenario metadata; only older saves use its generated opinion bonuses.
        if (!legacyOpinion)
            return new InitialDiplomaticRelationship(AoH2RelationRules.InitialOpinion,
                InitialDiplomaticApproach.Moderate, connection, fromBloc, toBloc);

        DiplomaticPersonality from = GetCountryPersonality(scenario, scenarioSeed, fromTag);
        DiplomaticPersonality to = GetCountryPersonality(scenario, scenarioSeed, toTag);

        float trust = (0.5f - scenario.GlobalTension) * 3f;
        trust += ToSigned(HashPair(scenarioSeed, fromTag, toTag, PairNoiseSalt)) *
            3.2f * scenario.RelationVariance;
        trust += ToSigned(HashDirectional(scenarioSeed, fromTag, toTag, DirectionNoiseSalt)) *
            1.8f * scenario.RelationVariance;

        if (sameBloc)
            trust += 25f + scenario.BlocCohesion * 30f;
        else if (scenario.BlocCount > 1)
            trust -= scenario.GlobalTension * 20f;

        if (connection == DiplomaticConnectionKind.Cooperative)
            trust += 25f + ((1f - scenario.GlobalTension) * 15f);
        else if (connection == DiplomaticConnectionKind.Rivalry)
            trust -= 25f + scenario.GlobalTension * 15f;

        float tradeCompatibility = 1f - Math.Abs(from.TradeAffinity - to.TradeAffinity);
        float allianceCompatibility = 1f - Math.Abs(from.AllianceAffinity - to.AllianceAffinity);
        float loyaltyCompatibility = 1f - Math.Abs(from.Loyalty - to.Loyalty);
        float personalityCompatibility =
            ((tradeCompatibility - 0.5f) * 0.8f) +
            ((allianceCompatibility - 0.5f) * 0.7f) +
            ((loyaltyCompatibility - 0.5f) * 0.5f);
        trust += personalityCompatibility;
        trust -= (from.ThreatSensitivity - from.RiskTolerance) * scenario.GlobalTension * 1.5f;
        trust = Clamp(trust, -80f, 80f);

        InitialDiplomaticApproach approach = InitialDiplomaticApproach.Moderate;
        if (connection == DiplomaticConnectionKind.Rivalry || trust <= -20f)
            approach = InitialDiplomaticApproach.Wary;
        else if (trust >= 25f)
            approach = InitialDiplomaticApproach.Friendly;

        // Keep the scenario's actual relationship distribution; older compressed saves are adapted by the runtime.
        return new InitialDiplomaticRelationship(trust, approach, connection, fromBloc, toBloc);
    }

    public static DiplomaticPersonality GetCountryPersonality(
        DiplomacyScenarioDescriptor scenario,
        int scenarioSeed,
        string countryTag)
    {
        float variance = scenario.PersonalityVariance;
        return new DiplomaticPersonality(
            PersonalityValue(scenarioSeed, countryTag, AggressionSalt, scenario.AggressionBias, variance),
            PersonalityValue(scenarioSeed, countryTag, RiskSalt, scenario.AggressionBias * 0.45f, variance),
            PersonalityValue(scenarioSeed, countryTag, LoyaltySalt, scenario.LoyaltyBias, variance),
            PersonalityValue(scenarioSeed, countryTag, OpportunismSalt, scenario.OpportunismBias, variance),
            PersonalityValue(scenarioSeed, countryTag, TradeSalt, scenario.TradeBias, variance),
            PersonalityValue(scenarioSeed, countryTag, ThreatSalt, scenario.ThreatSensitivityBias, variance),
            PersonalityValue(scenarioSeed, countryTag, ForgivenessSalt, -scenario.GlobalTension * 0.12f, variance),
            PersonalityValue(scenarioSeed, countryTag, AllianceSalt, scenario.AllianceBias, variance));
    }

    public static int GetCountryBloc(
        DiplomacyScenarioDescriptor scenario,
        int scenarioSeed,
        string countryTag)
    {
        if (scenario.BlocCount <= 0 || string.IsNullOrEmpty(countryTag)) return -1;
        float roll = ToUnit(HashCountry(scenarioSeed, countryTag, BlocSalt));
        int bloc = (int)(roll * scenario.BlocCount);
        return bloc >= scenario.BlocCount ? scenario.BlocCount - 1 : bloc;
    }

    static float PersonalityValue(int seed, string tag, uint salt, float bias, float variance)
    {
        return Clamp(0.5f + bias + (ToSigned(HashCountry(seed, tag, salt)) * 0.34f * variance), 0f, 1f);
    }

    static uint HashCountry(int seed, string tag, uint salt)
    {
        uint hash = BeginHash(seed, salt);
        AddString(ref hash, tag);
        return FinalizeHash(hash);
    }

    static uint HashDirectional(int seed, string fromTag, string toTag, uint salt)
    {
        uint hash = BeginHash(seed, salt);
        AddString(ref hash, fromTag);
        AddByte(ref hash, (byte)'>');
        AddString(ref hash, toTag);
        return FinalizeHash(hash);
    }

    static uint HashPair(int seed, string a, string b, uint salt)
    {
        string first = string.CompareOrdinal(a, b) <= 0 ? a : b;
        string second = ReferenceEquals(first, a) ? b : a;
        uint hash = BeginHash(seed, salt);
        AddString(ref hash, first);
        AddByte(ref hash, (byte)'|');
        AddString(ref hash, second);
        return FinalizeHash(hash);
    }

    static uint BeginHash(int seed, uint salt)
    {
        unchecked
        {
            uint hash = 2166136261u;
            AddByte(ref hash, (byte)seed);
            AddByte(ref hash, (byte)(seed >> 8));
            AddByte(ref hash, (byte)(seed >> 16));
            AddByte(ref hash, (byte)(seed >> 24));
            hash ^= salt;
            hash *= 16777619u;
            return hash;
        }
    }

    static void AddString(ref uint hash, string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            AddByte(ref hash, 0);
            return;
        }

        unchecked
        {
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                AddByte(ref hash, (byte)c);
                AddByte(ref hash, (byte)(c >> 8));
            }
        }
    }

    static void AddByte(ref uint hash, byte value)
    {
        unchecked
        {
            hash ^= value;
            hash *= 16777619u;
        }
    }

    static uint FinalizeHash(uint hash)
    {
        unchecked
        {
            hash ^= hash >> 16;
            hash *= 0x7FEB352Du;
            hash ^= hash >> 15;
            hash *= 0x846CA68Bu;
            hash ^= hash >> 16;
            return hash;
        }
    }

    static float ToUnit(uint hash)
    {
        return (hash & 0x00FFFFFFu) / 16777215f;
    }

    static float ToSigned(uint hash)
    {
        return (ToUnit(hash) * 2f) - 1f;
    }

    static float Clamp(float value, float min, float max)
    {
        if (value < min) return min;
        return value > max ? max : value;
    }
}
}
