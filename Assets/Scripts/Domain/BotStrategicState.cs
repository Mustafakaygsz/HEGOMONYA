using System;
using System.Collections.Generic;

public enum BotStrategicPosture
{ Unassessed = 0, Development = 1, Defense = 2, WarPreparation = 3, OffensiveOperations = 4, Recovery = 5, PeaceSeeking = 6 }

[Flags]
public enum BotStrategicConstraint
{
    None = 0, ActiveWar = 1, DefensivePressure = 2, CapitalLost = 4, TerritoryLoss = 8,
    ForceLoss = 16, FinancialStrain = 32, SevereFinancialStrain = 64, EnemyInformationIncomplete = 128,
    AvailabilityUnknown = 256, ForcesCommitted = 512, PreparationIntentInvalid = 1024, WarEvidenceUnknown = 2048
}

// Oyun kuralı değil, ilk stratejik politika varsayılanlarıdır. Birimler ve gerekçeler devir belgesindedir.
public static class BotStrategicPolicy
{
    public const int MinimumDwellTurns = 2;
    public const double SwitchImprovement = 15;
    public const double SignificantLossFraction = .20, SeriousPressureShare = .60;
    public const double StrainedRunwayTurns = 3, SevereRunwayTurns = 1;
    public const double OffensiveOwnShare = .60, PeaceExhaustion = 60;
    public const double OffensiveRetentionOwnShare = .55, PeaceRetentionExhaustion = 50;
    public const double SevereShortfallFraction = .20;
    public const int SustainedWarTurns = 3;
    public const double DevelopmentScore = 40, DefenseScore = 60, PreparationScore = 55;
    public const double OffenseScore = 60, RecoveryScore = 65, PeaceScore = 75, EvidenceBonus = 20;
}

// İki küçük gözlem: önceki tur açılışı ve bu tur açılışı. Aynı tur tekrarında dönüştürülmez.
[Serializable]
public sealed class BotStrategicObservation
{
    public int turn, owned, held, wars;
    public double land, navy, transported;
    public BotStrategicObservation Copy() => (BotStrategicObservation)MemberwiseClone();
}

[Serializable]
public sealed class BotStrategicMemory
{
    public BotStrategicPosture posture;
    public int entryTurn, lastAssessedTurn;
    public string reasonCode;
    public long intentPlanId;
    public BotStrategicObservation previous, opening;
    public BotStrategicMemory Copy()
    {
        var copy = (BotStrategicMemory)MemberwiseClone();
        copy.previous = previous?.Copy(); copy.opening = opening?.Copy(); return copy;
    }
}

public readonly struct BotPosturePreference
{
    public readonly BotStrategicPosture Posture;
    public readonly bool Eligible;
    public readonly double Score;
    public readonly string ReasonCode;
    internal BotPosturePreference(BotStrategicPosture posture, bool eligible, double score, string reason)
    { Posture = posture; Eligible = eligible; Score = score; ReasonCode = reason; }
}

// Kaydedicide bu küçük kanıt saklanır; dünya bağlamı veya bütün adaylar saklanmaz.
[Serializable]
public sealed class BotStrategicDecisionSummary
{
    public long invalidatedIntentPlanId;
    public BotStrategicPosture previous, selected;
    public BotStrategicConstraint constraints;
    public string continuityCode;
    public int wars, lostProvinces;
    public double forceLossFraction;
    public bool hasNet, hasRunway;
    public double net, runway;
    public BotStrategicDecisionSummary Copy() => (BotStrategicDecisionSummary)MemberwiseClone();
}

// Bütün alanlar sorgu anına aittir. Nullable değerler bilinmeyeni sıfırdan ayırır.
public sealed class BotStrategicEvidence
{
    public WorldLevelQuantities LandComposition { get; }
    public WorldLevelQuantities NavalComposition { get; }
    public WorldLevelQuantities TransportedComposition { get; }
    public int Wars { get; }
    public int HeldOwnProvinces { get; }
    public int LostProvinces { get; }
    public int GainedProvinces { get; }
    public double LandEstimate { get; }
    public double NavalEstimate { get; }
    public double TransportedLandEstimate { get; }
    public double? AvailableLandEstimate { get; }
    public double? AvailableNavalEstimate { get; }
    public double? AvailableTransportedEstimate { get; }
    public double VisibleLocalEnemyLand { get; }
    public double VisibleLocalEnemyNavy { get; }
    public double VisibleLocalEnemyTransported { get; }
    public double LandLossFraction { get; }
    public double NavalLossFraction { get; }
    public double TransportLossFraction { get; }
    public double PressureShare { get; }
    public double Treasury { get; }
    public double? PlanningMoney { get; }
    public double GrossIncome { get; }
    public double BuildingUpkeep { get; }
    public double MilitaryUpkeep { get; }
    public double MilitaryShortfall { get; }
    public double? ProjectedGrossIncome { get; }
    public double? KnownPayments { get; }
    public double? NetCashFlow { get; }
    public double? RunwayTurns { get; }
    public double? OwnWarExhaustion { get; }
    public int? LongestWarTurns { get; }
    public bool EnemyObservationComplete { get; }
    public bool OffensiveOpportunity { get; }
    internal BotStrategicEvidence(BotStrategicInputs input)
    {
        LandComposition = input.LandComposition; NavalComposition = input.NavalComposition;
        TransportedComposition = input.TransportedComposition;
        Wars = input.Wars;
        HeldOwnProvinces = input.HeldOwnProvinces;
        LostProvinces = input.LostProvinces;
        GainedProvinces = input.GainedProvinces;
        LandEstimate = input.LandEstimate;
        NavalEstimate = input.NavalEstimate;
        TransportedLandEstimate = input.TransportedLandEstimate;
        AvailableLandEstimate = input.AvailableLandEstimate;
        AvailableNavalEstimate = input.AvailableNavalEstimate;
        AvailableTransportedEstimate = input.AvailableTransportedEstimate;
        VisibleLocalEnemyLand = input.VisibleLocalEnemyLand;
        VisibleLocalEnemyNavy = input.VisibleLocalEnemyNavy;
        VisibleLocalEnemyTransported = input.VisibleLocalEnemyTransported;
        LandLossFraction = input.LandLossFraction;
        NavalLossFraction = input.NavalLossFraction;
        TransportLossFraction = input.TransportLossFraction;
        PressureShare = input.PressureShare;
        Treasury = input.Treasury;
        PlanningMoney = input.PlanningMoney;
        GrossIncome = input.GrossIncome;
        BuildingUpkeep = input.BuildingUpkeep;
        MilitaryUpkeep = input.MilitaryUpkeep;
        MilitaryShortfall = input.MilitaryShortfall;
        ProjectedGrossIncome = input.ProjectedGrossIncome;
        KnownPayments = input.KnownPayments;
        NetCashFlow = input.NetCashFlow;
        RunwayTurns = input.RunwayTurns;
        OwnWarExhaustion = input.OwnWarExhaustion;
        LongestWarTurns = input.LongestWarTurns;
        EnemyObservationComplete = input.EnemyObservationComplete;
        OffensiveOpportunity = input.OffensiveOpportunity;
    }
}

internal sealed class BotStrategicInputs
{
    internal WorldLevelQuantities LandComposition, NavalComposition, TransportedComposition;
    internal int Wars;
    internal int HeldOwnProvinces;
    internal int LostProvinces;
    internal int GainedProvinces;
    internal double LandEstimate;
    internal double NavalEstimate;
    internal double TransportedLandEstimate;
    internal double? AvailableLandEstimate;
    internal double? AvailableNavalEstimate;
    internal double? AvailableTransportedEstimate;
    internal double VisibleLocalEnemyLand;
    internal double VisibleLocalEnemyNavy;
    internal double VisibleLocalEnemyTransported;
    internal double LandLossFraction;
    internal double NavalLossFraction;
    internal double TransportLossFraction;
    internal double PressureShare;
    internal double Treasury;
    internal double? PlanningMoney;
    internal double GrossIncome;
    internal double BuildingUpkeep;
    internal double MilitaryUpkeep;
    internal double MilitaryShortfall;
    internal double? ProjectedGrossIncome;
    internal double? KnownPayments;
    internal double? NetCashFlow;
    internal double? RunwayTurns;
    internal double? OwnWarExhaustion;
    internal int? LongestWarTurns;
    internal bool EnemyObservationComplete;
    internal bool OffensiveOpportunity;
}

public sealed class BotStrategicAssessment
{
    public string CountryTag { get; }
    public int Turn { get; }
    public Guid WorldSessionId { get; }
    public long InputVersion { get; }
    public long CommitmentVersion { get; }
    public BotStrategicPosture Posture { get; }
    public string ReasonCode { get; }
    public string ContinuityCode { get; }
    public long IntentPlanId { get; }
    public string PreparationTargetTag { get; }
    public BotStrategicConstraint Constraints { get; }
    public BotStrategicEvidence Evidence { get; }
    public IReadOnlyList<BotPosturePreference> Preferences { get; }
    internal BotStrategicAssessment(string country, int turn, Guid session, long version, long commitmentVersion, BotStrategicPosture posture,
        string reason, string continuity, long intent, string target, BotStrategicConstraint constraints,
        BotStrategicEvidence evidence, BotPosturePreference[] preferences)
    {
        CountryTag = country; Turn = turn; WorldSessionId = session; InputVersion = version; CommitmentVersion = commitmentVersion; Posture = posture;
        ReasonCode = reason; ContinuityCode = continuity; IntentPlanId = intent; PreparationTargetTag = target;
        Constraints = constraints; Evidence = evidence; Preferences = Array.AsReadOnly(preferences);
    }
}

public static class BotStrategicExplanation
{
    public static string Name(BotStrategicPosture posture)
    {
        switch (posture)
        {
            case BotStrategicPosture.Development: return "Gelişim";
            case BotStrategicPosture.Defense: return "Savunma";
            case BotStrategicPosture.WarPreparation: return "Savaş hazırlığı";
            case BotStrategicPosture.OffensiveOperations: return "Taarruz önceliği";
            case BotStrategicPosture.Recovery: return "Toparlanma";
            case BotStrategicPosture.PeaceSeeking: return "Barış arayışı";
            default: return "Henüz değerlendirilmedi";
        }
    }
    public static string Reason(string code)
    {
        switch (code)
        {
            case "strategic_growth": return "Acil baskı ve ağır mali sıkıntı gelişime üstün gelmiyor.";
            case "strategic_defense": return "Savaş veya görünür yerel baskı savunmayı gerektiriyor.";
            case "strategic_capital_lost": return "Yetkili başkentin denetimi kaybedilmiş.";
            case "strategic_preparation": return "Etkin planın açık ve geçerli hazırlık niyeti var.";
            case "strategic_offense": return "Etkin savaşta görünür komşu cephede kullanılabilir kuvvet fırsatı var.";
            case "strategic_recovery": return "Kayıplar, çatışma sonu veya mali yük toparlanmayı gerektiriyor.";
            case "strategic_peace": return "Gerçek savaşta süreğen kayıp, mali yük veya yorgunluk barış değerlendirmesini destekliyor.";
            case "strategic_intent_invalid": return "Önceki hazırlık niyeti artık geçerli değil.";
            case "strategic_owner_inactive": return "Ülke elenmiş veya insan denetimine geçmiş; yeniden değerlendirme bekleniyor.";
            default: return "Stratejik gerekçe kodu: " + code;
        }
    }
    public static string Format(BotStrategicAssessment assessment) => assessment == null ? "Stratejik değerlendirme hazır değil."
        : "Tur " + assessment.Turn + ", ülke " + assessment.CountryTag + ": " + Name(assessment.Posture) + ". " + Reason(assessment.ReasonCode)
            + (assessment.Constraints == BotStrategicConstraint.None ? "" : " Etkin sinyaller: " + Constraints(assessment.Constraints) + ".");
    static string Constraints(BotStrategicConstraint constraints)
    {
        var labels = new List<string>();
        if ((constraints & BotStrategicConstraint.ActiveWar) != 0) labels.Add("savaş sürüyor");
        if ((constraints & BotStrategicConstraint.DefensivePressure) != 0) labels.Add("yerel savunma baskısı");
        if ((constraints & BotStrategicConstraint.CapitalLost) != 0) labels.Add("başkent denetimi kayıp");
        if ((constraints & BotStrategicConstraint.TerritoryLoss) != 0) labels.Add("net toprak/denetim azalması");
        if ((constraints & BotStrategicConstraint.ForceLoss) != 0) labels.Add("önemli net kuvvet azalması");
        if ((constraints & BotStrategicConstraint.SevereFinancialStrain) != 0) labels.Add("ağır mali sıkıntı");
        else if ((constraints & BotStrategicConstraint.FinancialStrain) != 0) labels.Add("mali yük");
        if ((constraints & BotStrategicConstraint.EnemyInformationIncomplete) != 0) labels.Add("düşman görüşü eksik");
        if ((constraints & BotStrategicConstraint.AvailabilityUnknown) != 0) labels.Add("kullanılabilirlik bilgisi eksik");
        if ((constraints & BotStrategicConstraint.ForcesCommitted) != 0) labels.Add("kuvvetin bir kısmı kullanıma kapalı");
        if ((constraints & BotStrategicConstraint.PreparationIntentInvalid) != 0) labels.Add("önceki hazırlık niyeti geçersiz");
        if ((constraints & BotStrategicConstraint.WarEvidenceUnknown) != 0) labels.Add("savaş geçmişi eksik");
        return string.Join(", ", labels);
    }
    public static string Format(BotStrategicDecisionSummary summary, string reason)
    {
        if (summary == null) return Reason(reason);
        return Name(summary.previous) + " → " + Name(summary.selected) + ". " + Reason(reason)
            + " Savaş: " + summary.wars + "; net azalan vilayet: " + summary.lostProvinces
            + "; kuvvet azalma payı: " + summary.forceLossFraction.ToString("P0")
            + (summary.hasNet ? "; net nakit akışı: " + summary.net.ToString("0.##") : "")
            + (summary.hasRunway ? "; mali dayanma süresi: " + summary.runway.ToString("0.##") + " tur" : "")
            + (summary.invalidatedIntentPlanId != 0 ? "; geçersiz hazırlık planı: " + summary.invalidatedIntentPlanId : "")
            + (summary.continuityCode == "strategic_emergency" ? ". Ciddi değişiklik bekleme süresini aştı."
                : summary.continuityCode == "strategic_ineligible" ? ". Önceki duruşun uygunluğu sona erdi."
                : summary.continuityCode == "strategic_initial" ? ". İlk seçim."
                : ". Olağan geçiş eşiği uygulandı.");
    }
}
