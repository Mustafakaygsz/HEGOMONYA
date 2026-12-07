using System;

namespace Hegemonya.Diplomacy
{
public enum DiplomaticAgreementType
{
    Trade,
    MilitaryAccess,
    NonAggression,
    Alliance
}

public readonly struct DiplomaticCountryMetrics
{
    public readonly int ProvinceCount;
    public readonly float Economy;
    public readonly int Population;
    public readonly int Troops;
    public readonly int BattleWins;
    public readonly int ActiveWars;
    public readonly int MilitaryTech;
    public readonly float CenterX;
    public readonly float CenterY;
    public readonly bool HasCenter;

    public DiplomaticCountryMetrics(
        int provinceCount,
        float economy,
        int population,
        int troops,
        int battleWins,
        int activeWars,
        int militaryTech,
        float centerX,
        float centerY,
        bool hasCenter)
    {
        ProvinceCount = provinceCount;
        Economy = economy;
        Population = population;
        Troops = troops;
        BattleWins = battleWins;
        ActiveWars = activeWars;
        MilitaryTech = militaryTech;
        CenterX = centerX;
        CenterY = centerY;
        HasCenter = hasCenter;
    }

    public float Power
    {
        get
        {
            double value =
                (ProvinceCount * 120d) +
                (Economy * 0.18d) +
                (Math.Sqrt(Math.Max(0, Population)) * 2.5d) +
                (Troops * 2d) +
                (BattleWins * 35d) +
                (MilitaryTech * 100d);
            return (float)Math.Max(1d, value);
        }
    }
}

public readonly struct DiplomaticOfferEvaluation
{
    public readonly bool Accepted;
    public readonly float Score;
    public readonly float Threshold;
    public readonly string RejectionReason;

    public DiplomaticOfferEvaluation(bool accepted, float score, float threshold, string rejectionReason)
    {
        Accepted = accepted;
        Score = score;
        Threshold = threshold;
        RejectionReason = rejectionReason ?? "";
    }
}

public static class DiplomaticOfferEvaluator
{
    // AoH2: opinion and relative strength determine willingness; access also depends on distance.
    // Government, vassal and HRE modifiers are absent because HEGOMONYA has no such mechanics.
    public static DiplomaticOfferEvaluation Evaluate(
        DiplomaticAgreementType type, DiplomaticCountryMetrics requester, DiplomaticCountryMetrics target,
        float targetRelationToRequester, float geographicProximity, float allianceAffinity = .5f,
        bool commonEnemy = false, bool conflictingAlliance = false)
    {
        if (float.IsNaN(targetRelationToRequester) || float.IsInfinity(targetRelationToRequester)
            || float.IsNaN(geographicProximity) || float.IsInfinity(geographicProximity)
            || float.IsNaN(allianceAffinity) || float.IsInfinity(allianceAffinity)
            || requester.ProvinceCount <= 0 || target.ProvinceCount <= 0
            || float.IsNaN(requester.Power) || float.IsInfinity(requester.Power)
            || float.IsNaN(target.Power) || float.IsInfinity(target.Power))
            return new DiplomaticOfferEvaluation(false, 0, 0, "Ülke verileri geçersiz.");
        float opinion = Math.Max(-100, Math.Min(100, targetRelationToRequester));
        float proximity = Clamp01(geographicProximity);
        float strength = Math.Max(.1f, Math.Min(2f, requester.Power / target.Power));
        float score;
        switch (type)
        {
            case DiplomaticAgreementType.NonAggression:
                score = opinion + 35f;
                break;
            case DiplomaticAgreementType.MilitaryAccess:
                score = -7.785f - 10f * (1f - proximity) + opinion * .3f
                    + (strength - 1f) * 6f + (commonEnemy ? 12.75f : 0f);
                break;
            case DiplomaticAgreementType.Alliance:
                if (opinion < 95f) return new DiplomaticOfferEvaluation(false, opinion - 95f, 0, "Müttefiklik için en az +95 ilişki gerekli.");
                float desiredOpinion = 25f + (1f - Clamp01(allianceAffinity)) * 20f;
                score = (opinion - desiredOpinion) / (opinion >= desiredOpinion ? 1.94f : 2f)
                    + (strength - 1f) * 10f - (1f - proximity) * 10f
                    - (opinion < 0 ? 5f : 0f) + (commonEnemy ? 8f : 0f)
                    - (requester.ActiveWars > 0 ? 250f : 0f);
                break;
            case DiplomaticAgreementType.Trade:
                score = opinion - 10f;
                break;
            default:
                return new DiplomaticOfferEvaluation(false, 0, 0, "Bilinmeyen anlaşma türü.");
        }
        if (conflictingAlliance) return new DiplomaticOfferEvaluation(false, score, 0, "Mevcut ittifakın savaşıyla çelişiyor.");
        bool accepted = type == DiplomaticAgreementType.Trade ? score >= 0 : score > 0;
        return new DiplomaticOfferEvaluation(accepted, score, 0, accepted ? ""
            : GetAgreementLabel(type) + " reddedildi. İlişki, mesafe veya mevcut savaşlar uygun değil.");
    }

    public static string GetAgreementLabel(DiplomaticAgreementType type)
    {
        switch (type)
        {
            case DiplomaticAgreementType.Trade: return "Ticari anlasma";
            case DiplomaticAgreementType.MilitaryAccess: return "Askeri gecis";
            case DiplomaticAgreementType.NonAggression: return "Saldirmazlik pakti";
            case DiplomaticAgreementType.Alliance: return "Ittifak";
            default: return "Anlasma";
        }
    }

    static float Clamp01(float value)
    {
        if (value < 0f) return 0f;
        return value > 1f ? 1f : value;
    }

    static float InverseLerp(float min, float max, float value)
    {
        if (Math.Abs(max - min) < 0.0001f) return 0f;
        return Clamp01((value - min) / (max - min));
    }

    static int Round(float value)
    {
        return (int)Math.Round(value);
    }
}
}
