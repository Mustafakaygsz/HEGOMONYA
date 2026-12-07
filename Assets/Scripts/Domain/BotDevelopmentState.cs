using System;
using System.Collections.Generic;

public enum BotDevelopmentActionKind
{
    None = 0,
    ConstructBuilding = 1,
    UpgradeBuilding = 2,
    ChangeResearchFunding = 3,
    ChangePopulationInvestment = 4
}

public enum BotDevelopmentPlanStatus
{
    Evaluating = 0,
    Active = 1,
    AwaitingPrerequisites = 2,
    AwaitingBudget = 3,
    Completed = 4,
    Abandoned = 5
}

public enum BotUnlockStepKind
{
    ResearchScore = 0,
    BuildingConstruction = 1,
    BuildingUpgrade = 2
}

public enum BotSpendingCategory
{
    None = 0,
    LandRecruitment = 1,
    ShipProduction = 2,
    BuildingConstruction = 3,
    BuildingUpgrade = 4,
    ResearchInvestment = 5,
    PopulationInvestment = 6
}

[Serializable]
public sealed class BotUnlockStep
{
    public BotUnlockStepKind kind;
    public BuildingKind building;
    public int targetLevel;
    public double targetResearchScore;
    public string provinceId;
    public bool completed;

    public BotUnlockStep Copy() => (BotUnlockStep)MemberwiseClone();
}

[Serializable]
public sealed class BotDevelopmentPlan
{
    public string planId;
    public string countryTag;
    public bool isUnitUnlockChain;
    public int targetTier;
    public bool isShip;
    public BuildingKind standaloneBuilding;
    public int standaloneTargetLevel;
    public string targetProvinceId;
    public double targetResearchRate;
    public double targetPopulationRate;
    public BotDevelopmentPlanStatus status;
    public int currentStepIndex;
    public List<BotUnlockStep> steps;
    public double estimatedTotalCost;
    public double estimatedRecurringUpkeep;
    public string purposeCode;
    public int createdTurn;
    public int lastActiveTurn;

    public BotDevelopmentPlan Copy()
    {
        var copy = (BotDevelopmentPlan)MemberwiseClone();
        copy.steps = new List<BotUnlockStep>();
        if (steps != null)
        {
            foreach (var s in steps)
            {
                if (s != null) copy.steps.Add(s.Copy());
            }
        }
        return copy;
    }
}

// Sınırlı tanılama verisi; aday veya emir değildir.
[Serializable]
public sealed class BotDevelopmentDecisionSummary
{
    public BotStrategicPosture posture;
    public BotDevelopmentActionKind actionKind;
    public BuildingKind building;
    public int targetLevel;
    public string provinceId;
    public double currentRate, targetRate;
    public double immediateCost, maintenanceDelta, deferredCost;
    public int buildTurns;
    public double gross, net, treasury, planningMoney, protectedMoney;
    public double score, paybackTurns;
    public bool emergencyDefenseFundProtected;
    public bool financialDistressActive;
    public string planId, unlockChainPurpose;

    public BotDevelopmentDecisionSummary Copy() => (BotDevelopmentDecisionSummary)MemberwiseClone();
}

// Geçici aday değerlendirme nesnesi; tur içinde sınırlı üretilir ve atılır.
public sealed class BotDevelopmentCandidate
{
    public string countryTag;
    public BotDevelopmentActionKind actionKind;
    public BuildingKind building;
    public int targetLevel;
    public string provinceId;
    public double currentRate;
    public double targetRate;
    public double immediateCost;
    public double maintenanceDelta;
    public double deferredMoney;
    public int buildTurns;
    public double score;
    public double paybackTurns;
    public string rejectionCode;
    public string chainId;
    public string demandObjective;
    public bool isEmergency;
}

// Bounded context; tek bir ülke gelişim geçişinde geçerli anlık finansal ve durumsal özet.
public sealed class BotDevelopmentEconomyContext
{
    public string countryTag;
    public int turn;
    public double treasury;
    public double grossIncome;
    public double netIncome;
    public double planningMoney;
    public double protectedMoney;
    public double actionMoney;
    public double existingBuildingUpkeep;
    public double existingArmyUpkeep;
    public double projectedQueuedUpkeep;
    public double currentResearchRate;
    public double currentPopulationRate;
    public double currentResearchScore;
    public double immediateDeficit;
    public bool isDistressed;
    public bool isAtWar;
    public BotStrategicPosture posture;
}

// Ortak harcama tahkimi teklif nesnesi (Aşama 8 üretim ile Aşama 16 gelişim arasında).
public sealed class BotSharedSpendingProposal
{
    public string proposalId;
    public string countryTag;
    public BotSpendingCategory category;
    public double urgency;
    public double score;
    public double immediateCost;
    public double maintenanceDelta;
    public int turns;
    public GameplayActionRequest actionRequest;
    public BotDecisionInput decisionInput;
    public string rejectionReason;
}

// Ülke turu başına paylaşımlı harcama zarfı; üretim ve gelişim harcama sınırlarını koordine eder.
public sealed class BotSpendingEnvelope
{
    public string countryTag;
    public int turn;
    public double planningMoney;
    public double emergencyDefenseEarmark;
    public double developmentEarmark;
    public double militarySpent;
    public double developmentSpent;
    public float developmentMovementReserve;
    public bool distressActive, militaryBudgetPrepared, wartimeBudgetAdjusted;
    public BotStrategicPosture posture;

    public double AvailableForMilitary(bool emergency)
    {
        double unspentDevReserve = emergency ? 0.0 : Math.Max(0.0, developmentEarmark - developmentSpent);
        return Math.Max(0.0, planningMoney - militarySpent - developmentSpent - unspentDevReserve);
    }

    public double AvailableForDevelopment(bool emergencyCastle)
    {
        if (distressActive && !emergencyCastle) return 0.0;
        double unspentDefReserve = emergencyCastle ? 0.0 : Math.Max(0.0, emergencyDefenseEarmark - militarySpent);
        return Math.Max(0.0, planningMoney - militarySpent - developmentSpent - unspentDefReserve);
    }
}

// Oyun kuralı değildir. İlk değerler kalibre edilmemiştir; birimler ve açıklamalar Aşama 16 belgesindedir.
public static class BotDevelopmentTuning
{
    public const int MaxCandidatesEvaluated = 16;
    public const int MaxProvinceEvaluationsPerKind = 4;
    public const int MaxChainsPerCountry = 2;
    public const int MaxChainSteps = 16;
    public const double ResearchStepSize = 0.05; // %5 adım (C++ AISystem.cpp:6091 ile uyumlu)
    public const double PopulationStepSize = 0.05; // %5 adım
    public const double DefaultPeaceResearchRate = 0.15;
    public const double MaxChainResearchRate = ResearchRules.MaxRate;
    public const double DefaultWarResearchRate = 0.05;
    public const double DistressResearchCut = 0.10;
    public const double DistressPopulationCut = 0.10;
    public const double MinNetMarginAfterInvestment = 0.08;
    public const double MinPeacetimeTreasuryReserveRatio = 0.15;
    public const double MinWartimeTreasuryReserveRatio = 0.40;
    public const double MaxPeacetimeDevelopmentShare = 0.65;
    public const double MaxWartimeDevelopmentShare = 0.25;
    public const double PaybackHorizonTurns = 30;
    public const int PlanIdleTimeoutTurns = 12;
    public const int MaxPlanAgeTurns = 60;
}

public static class BotDevelopmentExplanation
{
    public static string Reason(string code)
    {
        switch (code)
        {
            case "dev_building_selected": return "Yasal, karlı veya desteklenen amaca uygun bina inşası/yükseltmesi seçildi.";
            case "dev_research_funded": return "Desteklenen teknoloji veya birim açılış hedefi için AR-GE ödeneği artırıldı.";
            case "dev_research_trimmed": return "Mali baskı veya savaş önceliği nedeniyle AR-GE ödeneği kontrollü kısıldı.";
            case "dev_population_funded": return "Ekonomik büyüme ve insan gücü tabanı için nüfus yatırımı tahsis edildi.";
            case "dev_population_trimmed": return "Mali kriz veya acil savunma zorunluluğu nedeniyle nüfus yatırımı kısıldı.";
            case "dev_chain_advanced": return "Çok turlu birim açılış zincirinin sonraki önkoşul adımı yürütüldü.";
            case "dev_chain_completed": return "Birim açılış zincirinin tüm önkoşulları tamamlandı.";
            case "dev_chain_paused": return "Bütçe kısıtı veya savaş baskısı nedeniyle zincir geçici olarak beklemeye alındı.";
            case "dev_chain_abandoned": return "Mali sürdürülebilirlik, ihtiyaç veya vilayet koşulları sağlanmadığından zincir kapatıldı.";
            case "dev_distress_active": return "Mali kriz (distress); ihtiyari yatırımlar kısıldı, zorunlu borç/bakım korundu.";
            case "dev_emergency_defense_priority": return "Acil kara/kıyı savunması nedeniyle gelişim harcaması askıya alındı.";
            case "dev_no_affordable_candidate": return "Kullanılabilir planlama parasını aşmayan yasal gelişim adayı bulunamadı.";
            case "dev_unsustainable_upkeep": return "Ek bina/birim bakım yükü uzun vadeli net geliri riske atıyor.";
            case "dev_no_legal_location": return "İlgili bina türü için sahiplik, kontrol veya yuva şartını sağlayan vilayet yok.";
            case "dev_processing_cap": return "Geçiş başına azami inşa/gelişim sınırına ulaşıldı.";
            default: return "Gelişim gerekçe kodu: " + code;
        }
    }

    public static string Format(BotDevelopmentDecisionSummary data)
    {
        if (data == null) return "";
        return " Duruş: " + BotStrategicExplanation.Name(data.posture)
            + "; eylem: " + data.actionKind
            + (data.actionKind == BotDevelopmentActionKind.ConstructBuilding || data.actionKind == BotDevelopmentActionKind.UpgradeBuilding
                ? "; bina: " + data.building + " seviye " + data.targetLevel + " (" + data.provinceId + ")" : "")
            + (data.actionKind == BotDevelopmentActionKind.ChangeResearchFunding
                ? "; AR-GE oranı: %" + (data.targetRate * 100).ToString("0.#") : "")
            + (data.actionKind == BotDevelopmentActionKind.ChangePopulationInvestment
                ? "; nüfus oranı: %" + (data.targetRate * 100).ToString("0.#") : "")
            + "; anlık maliyet: " + data.immediateCost.ToString("0.##")
            + "; bakım farkı: " + data.maintenanceDelta.ToString("0.####")
            + (data.emergencyDefenseFundProtected ? "; acil savunma rezervi korundu." : ".");
    }
}
