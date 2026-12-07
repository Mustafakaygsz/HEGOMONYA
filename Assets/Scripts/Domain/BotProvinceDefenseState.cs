using System;
using System.Collections.Generic;

[Flags]
public enum BotProvinceRole
{
    None = 0, Land = 1, Coastal = 2, Interior = 4, ForeignBoundary = 8,
    FriendlyBoundary = 16, AgreementProtectedBoundary = 32, PotentialHostileBoundary = 64,
    ActiveWarContact = 128, Capital = 256, Occupied = 512, ProductionFacility = 1024,
    TransportFacility = 2048, Unrest = 4096, ActiveRebellion = 8192, AgreementWarConflict = 16384, OtherCapital = 32768,
    LegalBoundary = 65536
}

[Flags]
public enum BotDefenseUncertainty
{
    None = 0, IncompleteObservation = 1, ApproachUnknown = 2, EnemyAvailabilityUnknown = 4,
    ReinforcementConditional = 8, PendingArrivalUnknown = 16, ProductionCompletionConditional = 32,
    NavalHorizonIncomplete = 64, AssignmentConflict = 128, InputsUnavailable = 256
}

public static class BotProvinceDefenseTuning
{
    // Politika; oyun kuralı veya kalibre edilmiş denge değildir.
    public const double ThreatMargin = 1, CapitalMinimumRecruitStrength = 1;
    public static int NavalObservationHorizon => MilitaryTierRules.ShipRange(3);
    public const double MaterialChangeFraction = .20;
    public const double MaterialChangeMinimum = 1; // Kuvvet/güç gösteriminde küçük yuvarlama değişimlerini kaydetmeme eşiği.
}

public readonly struct BotLocalThreat
{
    public readonly WorldUnitRead Unit;
    public readonly double RequiredRecruitStrength;
    public readonly bool Bombardment, Landing, ApproachVerified;
    public readonly int MinimumApproachPasses;
    public BotLocalThreat(WorldUnitRead unit, double required, bool bombardment, bool landing, bool verified, int passes = 1)
    { Unit = unit; RequiredRecruitStrength = required; Bombardment = bombardment; Landing = landing;
      ApproachVerified = verified; MinimumApproachPasses = passes; }
}

public readonly struct BotProvinceBoundary
{
    public readonly WorldBoundaryRead Territory;
    public readonly WorldRelationshipRead ControllerRelationship;
    public BotProvinceBoundary(WorldBoundaryRead territory, WorldRelationshipRead relationship)
    { Territory = territory; ControllerRelationship = relationship; }
}

// Küçük tanılama kaydıdır; dünya/aday/yığın dizileri kayda yazılmaz.
[Serializable]
public sealed class BotDefenseDecisionSummary
{
    public BotProvinceRole roles;
    public BotDefenseUncertainty uncertainty;
    public string legalOwner, controller, mainThreatSource, mainThreatOwner;
    public int quantity, tier, experienceTier, outgoing, incoming, protectedQuantity, releasableQuantity, assignedQuantity, unavailableQuantity;
    public int threatCount, pendingQuantity, minimumProductionPasses;
    public string reinforcementSourceId;
    public int reinforcementQuantity, minimumReinforcementPasses;
    public BotStrategicPosture posture;
    public int rebelTroops;
    public bool requiresExternalSuppression, maySuppressByLegalOwnership;
    public double required, available, unmet, productionNeed, loyalty, security, rebellionRisk;
    public double acceptedIncomingRecruitStrength, timelyPendingRecruitStrength, timedReinforcementNeed;
    public BotDefenseDecisionSummary Copy() => (BotDefenseDecisionSummary)MemberwiseClone();
}

public sealed class BotProvinceDefenseAssessment
{
    readonly BotDefenseDecisionSummary data;
    public string ProvinceId { get; }
    public int Turn { get; }
    public long Version { get; }
    public Guid WorldSessionId { get; }
    public BotProvinceRole Roles => data.roles;
    public BotDefenseUncertainty Uncertainty => data.uncertainty;
    public double Required => data.required;
    public double Available => data.available;
    public double Unmet => data.unmet;
    public double ProductionNeed => data.productionNeed;
    public int ProtectedQuantity => data.protectedQuantity;
    public int ReleasableQuantity => data.releasableQuantity;
    public bool CanRecruitByTerritory { get; }
    public WorldUnitRead? OwnStack { get; }
    public double PendingRecruitStrength { get; }
    // Yalnız kabul edilmiş doğrudan kara adımı, en erken mevcut kapanışta.
    // Fiziksel Available/Unmet değişmez; varış başarısı garanti edilmez.
    public double AcceptedIncomingRecruitStrength => data.acceptedIncomingRecruitStrength;
    public double TimedReinforcementNeed => data.timedReinforcementNeed;
    public string ReinforcementSourceId { get; }
    public int PotentialReinforcementQuantity { get; }
    // Yalnız aynı kararın kapanışındaki tek yasal adım için alt sınır; garanti değildir.
    public int? MinimumReinforcementPasses => ReinforcementSourceId == null ? (int?)null : 1;
    public IReadOnlyList<BotLocalThreat> Threats { get; }
    public IReadOnlyList<BotProvinceBoundary> Boundaries { get; }
    public BotDefenseDecisionSummary Summary => data.Copy();
    internal BotProvinceDefenseAssessment(string id, int turn, long version, Guid session, BotDefenseDecisionSummary summary,
        bool recruit, WorldUnitRead? own, double pending, List<BotLocalThreat> threats,
        string reinforcement = null, int reinforcementQuantity = 0, IReadOnlyList<BotProvinceBoundary> boundaries = null)
    { ProvinceId = id; Turn = turn; Version = version; WorldSessionId = session; data = summary.Copy();
      CanRecruitByTerritory = recruit; OwnStack = own; PendingRecruitStrength = pending;
      Threats = new List<BotLocalThreat>(threats).AsReadOnly(); ReinforcementSourceId = reinforcement;
      PotentialReinforcementQuantity = reinforcementQuantity;
      Boundaries = boundaries == null ? Array.Empty<BotProvinceBoundary>() : new List<BotProvinceBoundary>(boundaries).AsReadOnly(); }
}

public sealed class BotDefenseProductionDemand
{
    // Kararlı kimlik (CountryTag, ProvinceId, "province_defense"); tek değerlendirmede değiştirilir.
    public string CountryTag { get; }
    public string ProvinceId { get; }
    public string ReasonCode => "defense_local_deficit";
    public double RequiredRecruitStrength { get; }
    public double PendingRecruitStrength { get; }
    public double AcceptedIncomingRecruitStrength { get; }
    public double TimedReinforcementNeed { get; }
    public BotCommitmentPriority Priority { get; }
    public BotDefenseUncertainty Uncertainty { get; }
    public double RequiredCapability { get; }
    public double AvailableCapability { get; }
    public double UnmetCapability { get; }
    public IReadOnlyList<BotLocalThreat> Threats { get; }
    public int Turn { get; }
    public int ExpiresAfterTurn => Turn;
    public long Version { get; }
    public Guid WorldSessionId { get; }
    internal BotDefenseProductionDemand(string tag, BotProvinceDefenseAssessment province)
    { CountryTag = tag; ProvinceId = province.ProvinceId; RequiredRecruitStrength = province.ProductionNeed;
      PendingRecruitStrength = province.PendingRecruitStrength; Turn = province.Turn; Version = province.Version; WorldSessionId = province.WorldSessionId;
      AcceptedIncomingRecruitStrength = province.AcceptedIncomingRecruitStrength; TimedReinforcementNeed = province.TimedReinforcementNeed;
      Uncertainty = province.Uncertainty; RequiredCapability = province.Required; AvailableCapability = province.Available;
      UnmetCapability = province.Unmet; Threats = province.Threats;
      bool immediate = false; foreach (var threat in province.Threats) immediate |= threat.MinimumApproachPasses <= 1;
      Priority = (province.Roles & BotProvinceRole.Capital) != 0 || immediate
        || (province.Summary.posture == BotStrategicPosture.Defense && province.Threats.Count > 0)
            ? BotCommitmentPriority.Emergency : BotCommitmentPriority.Normal; }
}

public sealed class BotCountryDefenseAssessment
{
    public string CountryTag { get; }
    public int Turn { get; }
    public Guid WorldSessionId { get; }
    public long Version { get; }
    public double ProductionNeed { get; }
    public IReadOnlyList<BotProvinceDefenseAssessment> Provinces { get; }
    public IReadOnlyList<BotDefenseProductionDemand> Demands { get; }
    internal BotCountryDefenseAssessment(string tag, int turn, long version, Guid session,
        List<BotProvinceDefenseAssessment> provinces, List<BotDefenseProductionDemand> demands, double need)
    { CountryTag = tag; Turn = turn; Version = version; WorldSessionId = session; ProductionNeed = need;
      Provinces = provinces.AsReadOnly(); Demands = demands.AsReadOnly(); }
}

public static class BotProvinceDefenseExplanation
{
    public static string Format(BotDefenseDecisionSummary data)
    {
        if (data == null) return "Vilayet savunması değerlendirilmedi.";
        var labels = new List<string>();
        Add(labels, data.roles, BotProvinceRole.Interior, "iç bölge");
        Add(labels, data.roles, BotProvinceRole.FriendlyBoundary, "dost sınırı");
        Add(labels, data.roles, BotProvinceRole.AgreementProtectedBoundary, "anlaşmayla korunan sınır");
        Add(labels, data.roles, BotProvinceRole.PotentialHostileBoundary, "potansiyel düşman erişimi olan sınır");
        Add(labels, data.roles, BotProvinceRole.ActiveWarContact, "aktif savaş teması");
        Add(labels, data.roles, BotProvinceRole.Capital, "başkent");
        Add(labels, data.roles, BotProvinceRole.OtherCapital, "başka ülkenin başkenti");
        Add(labels, data.roles, BotProvinceRole.Coastal, "kıyı");
        Add(labels, data.roles, BotProvinceRole.Occupied, "işgal altında");
        Add(labels, data.roles, BotProvinceRole.ActiveRebellion, "aktif isyan; ayrı bastırma gerekiyor");
        Add(labels, data.roles, BotProvinceRole.Unrest, "huzursuzluk");
        Add(labels, data.roles, BotProvinceRole.ProductionFacility, "askerî üretim tesisi");
        Add(labels, data.roles, BotProvinceRole.TransportFacility, "liman");
        Add(labels, data.roles, BotProvinceRole.AgreementWarConflict, "savaş ve koruma anlaşması tutarsızlığı");
        return string.Join(", ", labels) + ". Gereken/mevcut kara savunması eşdeğeri: " + data.required.ToString("0.##")
            + "/" + data.available.ToString("0.##") + "; açık: " + data.unmet.ToString("0.##")
            + "; korunan/serbest bırakılabilir asker: " + data.protectedQuantity + "/" + data.releasableQuantity
            + (data.quantity > 0 ? "; seviye/deneyim: " + data.tier + "/" + data.experienceTier : "")
            + (data.mainThreatSource == null ? "" : ". Ana görünür tehdit: " + data.mainThreatOwner + ", " + data.mainThreatSource)
            + (data.reinforcementSourceId == null ? "" : ". Koşullu takviye: " + data.reinforcementSourceId
                + ", " + data.reinforcementQuantity + " asker; en erken bir hareket çözümü, garanti değildir")
            + (data.pendingQuantity == 0 ? "" : ". Kuyrukta " + data.pendingQuantity + " asker; eğitim alt sınırı "
                + data.minimumProductionPasses + " üretim fazı, tamamlanma gecikebilir")
            + (!data.requiresExternalSuppression || data.maySuppressByLegalOwnership ? "" : ". Mevcut isyan bastırma kuralı hukukî sahipliği istiyor")
            + (data.uncertainty == BotDefenseUncertainty.None ? "." : ". Belirsizlikler mevcut; takviye ve üretim garanti değildir.")
            + " Bu değerlendirme savaş sonucu veya hareket emri değildir.";
    }
    static void Add(List<string> labels, BotProvinceRole roles, BotProvinceRole flag, string text)
    { if ((roles & flag) != 0) labels.Add(text); }
}
