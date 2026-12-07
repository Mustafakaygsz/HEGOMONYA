using System;
using System.Collections.Generic;

// Yalnız JSON verisi. RNG, dünya önbelleği, Unity nesnesi ve emir kuyruğu içermez.
public enum BotPlanStatus { Active = 0, Suspended = 1, Completed = 2, Cancelled = 3, Invalidated = 4 }
public enum BotReferenceKind { Country = 0, Province = 1, OwnStackLocation = 2, Relationship = 3 }
public enum BotReferenceState { Resolved = 0, Unresolved = 1, Missing = 2, LegallyBlocked = 3 }
public enum BotRelationshipRequirement { None = 0, War = 1, Alliance = 2, MilitaryAccess = 3, NonAggression = 4, Trade = 5 }
public enum BotDecisionChoice { Action = 0, Wait = 1, NoAction = 2, Commitment = 3, StrategicPosture = 4 }
public enum BotSubmissionState { NotSubmitted = 0, Rejected = 1, Accepted = 2, Applied = 3, Unknown = 4 }
public enum BotResolutionState { None = 0, Pending = 1, Applied = 2, Failed = 3, Cancelled = 4, Unobserved = 5 }
public enum BotCommandCorrelation { None = 0, MovementOrder = 1, Unavailable = 2 }

public static class BotMemoryLimits
{
    public const int SchemaVersion = 13, EnvelopeVersion = 2;
    public const int Countries = 1024, OpenPlans = 64, ClosedPlans = 32;
    public const int DecisionsPerCountry = 64, DecisionsPerSession = 4096, Alternatives = 3, References = 8;
    public const int CodeLength = 96, IdentityLength = 128;
}

public static class BotMemoryReason
{
    public const string OwnerMissing = "owner_missing", OwnerEliminated = "owner_eliminated", OwnerHuman = "owner_human";
    public const string ReferenceMissing = "reference_missing", StackChanged = "stack_identity_unresolved";
    public const string LegalContext = "required_relationship_inactive", LoadStack = "stack_rebind_required_after_load";
    public const string CommandUnobserved = "command_resolution_unobserved", CommandException = "command_submission_exception";
}

[Serializable]
public sealed class BotMemorySaveState
{
    public string sessionId;
    public long nextPlanId, nextDecisionId;
    public List<BotCountryMemoryState> countries;
}

[Serializable]
public sealed class BotCountryMemoryState
{
    public string countryTag;
    public BotStrategicMemory strategic;
    public BotDiplomaticMemory diplomatic;
    public BotPeaceMemory peace;
    public List<BotPlanMemory> plans;
    public List<BotDecisionRecord> decisions;
}

[Serializable]
public sealed class BotPlanReference
{
    public BotReferenceKind kind;
    public string entityId, countryTag, intentCode;
    public BotRelationshipRequirement relationship;
    public BotReferenceState state;
    // Konum referansıdır; münhasır atama, rezervasyon veya hareket eden birlik ID'si değildir.
    public bool atSea;
    public BotPlanReference Copy() => (BotPlanReference)MemberwiseClone();
}

[Serializable]
public sealed class BotPlanMemory
{
    public int envelopeVersion;
    public long id, parentId;
    public string countryTag, categoryCode, reasonCode;
    public BotPlanStatus status;
    public int createdTurn, updatedTurn;
    public List<BotPlanReference> references;
    // Açık hazırlık niyeti; aynı hedefin mevcut Country referansı zorunludur. Hedef seçmez/emir vermez.
    public string preparationTargetCountryTag;
    public BotLandMovementMemory landMovement;
    public BotFrontOperationMemory frontOperation;
    public BotNavalIntent naval;
    public BotEscortMission escort;
    public BotJointOperation joint;
    public BotDevelopmentPlan development;
    public BotWarPreparationMemory preparation;
    public BotPlanMemory Copy()
    {
        var copy = (BotPlanMemory)MemberwiseClone();
        copy.landMovement = landMovement?.Copy();
        copy.frontOperation = frontOperation?.Copy();
        copy.naval = naval?.Copy();
        copy.escort = escort?.Copy();
        copy.joint = joint?.Copy();
        copy.development = development?.Copy();
        copy.preparation = preparation?.Copy();
        copy.references = new List<BotPlanReference>();
        if (references != null) foreach (var reference in references) copy.references.Add(reference.Copy());
        return copy;
    }
}

[Serializable]
public sealed class BotDecisionAlternative
{
    public string candidateId, rejectionCode;
    public bool hasScore, hasCost, hasRisk;
    public double score, cost, risk;
    public BotDecisionAlternative Copy() => (BotDecisionAlternative)MemberwiseClone();
}

[Serializable]
public sealed class BotDecisionRecord
{
    public long id, planId;
    public string countryTag, categoryCode, actionCode, commandCode, reasonCode, sourceId, targetId;
    public int turn;
    public BotDecisionChoice choice;
    public bool hasEvaluatedCost;
    public double immediateMoney, counterpartyMoney;
    public string counterparty;
    public float movementPoints, diplomacyPoints;
    public string expectedOutcomeCode;
    public bool hasExpectedValue;
    public double expectedValue;
    public BotSubmissionState submission;
    public BotResolutionState resolution;
    public BotCommandCorrelation correlation;
    public ActionFailure failure;
    public string failureCode;
    public int movementOrderId, resolvedTurn;
    public List<BotDecisionAlternative> alternatives;
    public BotStrategicDecisionSummary strategic;
    public BotProductionDecisionSummary production;
    public BotDefenseDecisionSummary defense;
    public BotLandMovementDecision landMovement;
    public BotLandAttackDecision landAttack;
    public BotFrontOperationMemory frontOperation;
    public BotNavalDecision naval;
    public BotEscortMission escort;
    public BotJointOperation joint;
    public BotDevelopmentDecisionSummary development;
    public BotDiplomaticDecisionSummary diplomatic;
    public BotPeaceDecisionSummary peace;
    public BotDecisionRecord Copy()
    {
        var copy = (BotDecisionRecord)MemberwiseClone();
        copy.strategic = strategic?.Copy();
        copy.production = production?.Copy();
        copy.defense = defense?.Copy();
        copy.landMovement = landMovement?.Copy();
        copy.landAttack = landAttack?.Copy();
        copy.frontOperation = frontOperation?.Copy();
        copy.naval = naval?.Copy();
        copy.escort = escort?.Copy();
        copy.joint = joint?.Copy();
        copy.development = development?.Copy();
        copy.diplomatic = diplomatic?.Copy();
        copy.peace = peace?.Copy();
        copy.alternatives = new List<BotDecisionAlternative>();
        if (alternatives != null) foreach (var alternative in alternatives) copy.alternatives.Add(alternative.Copy());
        return copy;
    }
}

// Girdi yalnız çağıranın zaten değerlendirdiği özeti taşır. Kaydedici aday üretmez.
public sealed class BotDecisionInput
{
    public string CategoryCode, ActionCode, ReasonCode, SourceId, TargetId, ExpectedOutcomeCode;
    public long PlanId;
    public double? ExpectedValue;
    public IReadOnlyList<BotDecisionAlternative> Alternatives;
    public BotStrategicDecisionSummary Strategic;
    public BotProductionDecisionSummary Production;
    public BotDefenseDecisionSummary Defense;
    public BotLandMovementDecision LandMovement;
    public BotLandAttackDecision LandAttack;
    public BotFrontOperationMemory FrontOperation;
    public BotNavalDecision Naval;
    public BotEscortMission Escort;
    public BotJointOperation Joint;
    public BotDevelopmentDecisionSummary Development;
    public BotDiplomaticDecisionSummary Diplomatic;
    public BotPeaceDecisionSummary Peace;
}

public static class BotDecisionExplanation
{
    // Serileştirilen makine kodu açıklama metninden bağımsızdır.
    public static string Format(BotDecisionRecord record, Func<string, string> reasonInTurkish = null)
    {
        if (record == null) return "Karar kaydı bulunamadı.";
        if (record.frontOperation != null)
        {
            var front = record.frontOperation;
            return "Tur " + record.turn + ", ülke " + record.countryTag + ", cephe " + record.planId
                + ", operasyon " + record.planId + "." + front.generation + ": " + BotFrontExplanation.Purpose(front.purpose)
                + ". " + BotFrontExplanation.Reason(record.reasonCode) + " Gereken/mevcut/gelen: "
                + front.quantity + "/" + front.presentQuantity + "/" + front.incomingQuantity
                + "; seviye/deneyim: " + front.tier + "/" + front.experienceTier
                + "; koşullu beklenen kayıp/kalan: " + front.expectedLosses + "/" + front.expectedSurvivors
                + "; korunacak miktar: " + front.retainedProtection + "; önce kapanacak savunma açığı: " + front.defenseGapQuantity
                + (front.holdUncertain ? ". Yakın hedef savunulabilirliği eksik görüş nedeniyle belirsiz." : "")
                + (front.earliestArrivalPasses > 0 ? "; koşullu varış alt sınırı: " + front.earliestArrivalPasses + " çözüm geçişi." : ".");
        }
        if (record.defense != null) return "Tur " + record.turn + ", ülke " + record.countryTag
            + ", vilayet " + record.sourceId + ": " + BotProvinceDefenseExplanation.Format(record.defense);
        if (record.choice == BotDecisionChoice.StrategicPosture)
            return "Tur " + record.turn + ", ülke " + record.countryTag + ": " + BotStrategicExplanation.Format(record.strategic, record.reasonCode);
        if (record.choice == BotDecisionChoice.Commitment)
            return "Tur " + record.turn + ", ülke " + record.countryTag + ": " + BotCommitmentExplanation.Format(record.reasonCode);
        string choice = record.choice == BotDecisionChoice.Wait ? "Bekleme" : record.choice == BotDecisionChoice.NoAction ? "Eylemsizlik" : "Eylem";
        string outcome = record.resolution == BotResolutionState.Pending ? (record.correlation == BotCommandCorrelation.Unavailable
            ? "Komut kabul edildi; tekil emir kimliği olmadığı için nihai sonuç izlenemiyor." : "Çözüm bekleniyor.")
            : record.resolution == BotResolutionState.Applied ? "İşlem uygulandı; bu bilgi zafer garantisi değildir."
            : record.resolution == BotResolutionState.Cancelled ? "Emir iptal edildi."
            : record.resolution == BotResolutionState.Failed ? "İşlem çözülemedi."
            : record.resolution == BotResolutionState.Unobserved ? "Nihai sonuç gözlenemedi."
            : record.submission == BotSubmissionState.Unknown ? "Komutun uygulanma sonucu belirsiz; otomatik tekrar yapılmaz."
            : record.submission == BotSubmissionState.Rejected ? "Komut reddedildi." : "Komut sunulmadı.";
        string reason = reasonInTurkish?.Invoke(record.reasonCode);
        if (string.IsNullOrEmpty(reason) && record.categoryCode == "production") reason = BotProductionExplanation.Reason(record.reasonCode);
        if (string.IsNullOrEmpty(reason) && record.categoryCode == "development") reason = BotDevelopmentExplanation.Reason(record.reasonCode);
        if (string.IsNullOrEmpty(reason) && (record.categoryCode == BotDiplomaticTuning.Category || record.categoryCode == BotDiplomaticTuning.Preparation))
            reason = BotDiplomaticExplanation.Reason(record.reasonCode);
        if (string.IsNullOrEmpty(reason) && (record.categoryCode == BotPeaceRecovery.PeaceCategory
            || record.categoryCode == BotPeaceRecovery.DemobilizationCategory))
            reason = BotPeaceExplanation.Reason(record.reasonCode);
        if (string.IsNullOrEmpty(reason) && record.categoryCode == BotLandMovementPolicy.Category) reason = BotLandMovementExplanation.Reason(record.reasonCode);
        if (string.IsNullOrEmpty(reason) && record.categoryCode == BotLandAttackPolicy.Category) reason = BotLandAttackExplanation.Reason(record.reasonCode);
        if (string.IsNullOrEmpty(reason) && record.categoryCode == BotNavalPolicy.Category) reason = BotNavalExplanation.Reason(record.reasonCode);
        if (string.IsNullOrEmpty(reason) && record.categoryCode == BotTransportPolicy.Category) reason = BotEscortExplanation.Reason(record.reasonCode);
        if (string.IsNullOrEmpty(reason) && record.categoryCode == BotJointPolicy.Category) reason = BotJointExplanation.Reason(record.reasonCode);
        if (string.IsNullOrEmpty(reason)) reason = "Karar modülünün bildirdiği gerekçe kodu: " + record.reasonCode;
        return "Tur " + record.turn + ", ülke " + record.countryTag + ": " + choice + ". " + outcome
            + " " + reason + BotProductionExplanation.Format(record.production) + BotLandMovementExplanation.Format(record.landMovement)
            + BotLandAttackExplanation.Format(record.landAttack) + BotNavalExplanation.Format(record.naval) + BotEscortExplanation.Format(record.escort)
            + BotJointExplanation.Format(record.joint) + BotDevelopmentExplanation.Format(record.development)
            + BotDiplomaticExplanation.Format(record.diplomatic) + BotPeaceExplanation.Format(record.peace)
            + (record.diplomatic != null && record.hasEvaluatedCost ? " Peşin altın/DP: " + record.immediateMoney.ToString("0.##") + "/" + record.diplomacyPoints.ToString("0.#") + "." : "")
            + (record.hasEvaluatedCost && (record.production != null || record.development != null) ? " Peşin altın: " + record.immediateMoney.ToString("0.####") + "." : "")
            + (record.hasEvaluatedCost && record.landMovement != null ? " Bu adımın HP bedeli: " + record.movementPoints.ToString("0.#") + "." : "")
            + (record.hasEvaluatedCost && record.landAttack != null ? " Saldırının HP bedeli: " + record.movementPoints.ToString("0.#") + "." : "")
            + (record.hasEvaluatedCost && record.naval != null ? " Bu emrin HP bedeli: " + record.movementPoints.ToString("0.#") + "." : "")
            + (record.expectedOutcomeCode == "naval_future_action_projection" ? " Kayıp değerlendirmesi mevziye varıştan sonraki koşullu eyleme aittir." : "")
            + (record.failure == ActionFailure.None ? "" : ". Ret kodu: " + record.failure);
    }
}
