using System;
using System.Collections.Generic;

// Dünya mutasyonundan önce DTO doğrulaması; kurtarma amacıyla oyuncu verisi silmez.
internal static class BotMemoryValidation
{
    internal static bool EnumRange(int value, int maximum) => value >= 0 && value <= maximum;
    static bool Text(string value, int maximum) => value != null && value.Length <= maximum;
    internal static bool Identity(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= BotMemoryLimits.IdentityLength;
    static bool OptionalIdentity(string value) => string.IsNullOrEmpty(value) || Identity(value);
    internal static bool Code(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > BotMemoryLimits.CodeLength) return false;
        foreach (char ch in value) if (!(ch >= 'a' && ch <= 'z') && !(ch >= 'A' && ch <= 'Z')
            && !(ch >= '0' && ch <= '9') && ch != '_' && ch != '.' && ch != '-') return false;
        return true;
    }
    static bool OptionalCode(string value) => string.IsNullOrEmpty(value) || Code(value);
    static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    internal static bool Reference(BotPlanReference reference, string owner)
    {
        if (reference == null || !EnumRange((int)reference.kind, 3) || !EnumRange((int)reference.state, 3)
            || !EnumRange((int)reference.relationship, 5) || !Code(reference.intentCode)
            || !OptionalIdentity(reference.entityId) || !OptionalIdentity(reference.countryTag)) return false;
        switch (reference.kind)
        {
            case BotReferenceKind.Country: return Identity(reference.countryTag) && reference.relationship == BotRelationshipRequirement.None;
            case BotReferenceKind.Province: return Identity(reference.entityId) && reference.relationship == BotRelationshipRequirement.None;
            case BotReferenceKind.OwnStackLocation: return Identity(reference.entityId) && reference.countryTag == owner && reference.relationship == BotRelationshipRequirement.None;
            case BotReferenceKind.Relationship: return Identity(reference.countryTag) && reference.countryTag != owner && reference.relationship != BotRelationshipRequirement.None;
            default: return false;
        }
    }
    internal static bool Alternative(BotDecisionAlternative alternative) => alternative != null && Identity(alternative.candidateId)
        && Code(alternative.rejectionCode) && Finite(alternative.score) && Finite(alternative.cost) && Finite(alternative.risk);
    internal static void RequireInput(BotDecisionInput input)
    {
        if (input == null || !Code(input.CategoryCode) || !Code(input.ActionCode) || !Code(input.ReasonCode)
            || !OptionalIdentity(input.SourceId) || !OptionalIdentity(input.TargetId) || !OptionalCode(input.ExpectedOutcomeCode)
            || (input.ExpectedValue.HasValue && (!Finite(input.ExpectedValue.Value) || !Code(input.ExpectedOutcomeCode))))
            throw new ArgumentException("Karar özeti, gerekçe veya değerlendirme sonucu geçersiz.");
        if (input.Naval != null && (input.CategoryCode != BotNavalPolicy.Category || !NavalDecision(input.Naval)))
            throw new ArgumentException("Deniz karar kanıtı geçersiz.");
        if (input.Escort != null && (input.CategoryCode != BotTransportPolicy.Category || !Escort(input.Escort, int.MaxValue)))
            throw new ArgumentException("Deniz koruma kanıtı geçersiz.");
        if (input.Joint != null && (input.CategoryCode != BotJointPolicy.Category || !Joint(input.Joint, int.MaxValue)))
            throw new ArgumentException("Ortak operasyon kanıtı geçersiz.");
        if (input.Strategic != null && !StrategicDecision(input.Strategic))
            throw new ArgumentException("Stratejik karar kanıtı geçersiz.");
        if (input.Production != null && !ProductionDecision(input.Production))
            throw new ArgumentException("Üretim karar kanıtı geçersiz.");
        if (input.Defense != null && !DefenseDecision(input.Defense))
            throw new ArgumentException("Vilayet savunma kanıtı geçersiz.");
        if (input.LandMovement != null && !LandDecision(input.LandMovement))
            throw new ArgumentException("Kara sevk kanıtı geçersiz.");
        if (input.FrontOperation != null && (input.CategoryCode != BotFrontPolicy.Category || !FrontOperation(input.FrontOperation, int.MaxValue)))
            throw new ArgumentException("Cephe operasyon kanıtı geçersiz.");
        if (input.LandAttack != null && (input.CategoryCode != BotLandAttackPolicy.Category || !LandAttackDecision(input.LandAttack)))
            throw new ArgumentException("Kara saldırısı kanıtı geçersiz.");
        if (input.Development != null && (input.CategoryCode != "development" || !DevelopmentDecision(input.Development)))
            throw new ArgumentException("Gelişim karar kanıtı geçersiz.");
        if (input.Diplomatic != null && (!BotDiplomaticValidation.Decision(input.Diplomatic)
            || input.CategoryCode != BotDiplomaticTuning.Category && input.CategoryCode != BotDiplomaticTuning.Preparation))
            throw new ArgumentException("Diplomatik karar kanıtı geçersiz.");
        if (input.Peace != null && (!BotPeaceValidation.Decision(input.Peace)
            || input.CategoryCode != BotPeaceRecovery.PeaceCategory && input.CategoryCode != BotPeaceRecovery.DemobilizationCategory))
            throw new ArgumentException("Barış karar kanıtı geçersiz.");
    }
    internal static bool Decision(BotDecisionRecord record, int turn)
    {
        if (record == null || record.id < 1 || record.planId < 0 || record.turn < 1 || record.turn > turn
            || !Identity(record.countryTag) || !Code(record.categoryCode) || !Code(record.actionCode) || !Code(record.reasonCode)
            || !OptionalCode(record.commandCode)
            || !OptionalIdentity(record.sourceId) || !OptionalIdentity(record.targetId) || !OptionalIdentity(record.counterparty)
            || !OptionalCode(record.expectedOutcomeCode) || !OptionalCode(record.failureCode)
            || !EnumRange((int)record.choice, 4) || !EnumRange((int)record.submission, 4) || !EnumRange((int)record.resolution, 5)
            || !EnumRange((int)record.correlation, 2)
            || !EnumRange((int)record.failure, (int)ActionFailure.AgreementRejected)
            || !Finite(record.immediateMoney) || !Finite(record.counterpartyMoney) || !Finite(record.movementPoints)
            || !Finite(record.diplomacyPoints) || !Finite(record.expectedValue) || record.immediateMoney < 0
            || record.counterpartyMoney < 0 || record.movementPoints < 0 || record.diplomacyPoints < 0
            || (record.hasExpectedValue && !Code(record.expectedOutcomeCode))
            || record.movementOrderId < 0 || record.resolvedTurn < 0 || record.resolvedTurn > turn) return false;
        if ((record.choice == BotDecisionChoice.StrategicPosture) != (record.strategic != null)
            || (record.strategic != null && !StrategicDecision(record.strategic))) return false;
        if (record.defense != null && (record.categoryCode != "province_defense" || record.choice != BotDecisionChoice.NoAction
            || record.defense.controller != record.countryTag || !DefenseDecision(record.defense))) return false;
        if (record.production != null && (record.categoryCode != "production" || !ProductionDecision(record.production)
            || (record.choice != BotDecisionChoice.Action && record.choice != BotDecisionChoice.NoAction && record.choice != BotDecisionChoice.Wait))) return false;
        if (record.development != null && (record.categoryCode != "development" || !DevelopmentDecision(record.development)
            || (record.choice != BotDecisionChoice.Action && record.choice != BotDecisionChoice.NoAction && record.choice != BotDecisionChoice.Wait))) return false;
        if (record.diplomatic != null && (!BotDiplomaticValidation.Decision(record.diplomatic)
            || record.diplomatic.creationTurn > record.turn
            || record.categoryCode != BotDiplomaticTuning.Category && record.categoryCode != BotDiplomaticTuning.Preparation)) return false;
        if (record.peace != null && (!BotPeaceValidation.Decision(record.peace)
            || record.categoryCode != BotPeaceRecovery.PeaceCategory
                && record.categoryCode != BotPeaceRecovery.DemobilizationCategory)) return false;
        if (record.naval != null && (record.categoryCode != BotNavalPolicy.Category || !NavalDecision(record.naval))) return false;
        if (record.escort != null && (record.categoryCode != BotTransportPolicy.Category || !Escort(record.escort, turn))) return false;
        if (record.joint != null && (record.categoryCode != BotJointPolicy.Category || !Joint(record.joint, turn))) return false;
        if (record.landMovement != null && (record.categoryCode != BotLandMovementPolicy.Category || !LandDecision(record.landMovement))) return false;
        if (record.frontOperation != null && (record.categoryCode != BotFrontPolicy.Category || record.planId == 0
            || !FrontOperation(record.frontOperation, turn))) return false;
        if (record.landAttack != null && (record.categoryCode != BotLandAttackPolicy.Category || !LandAttackDecision(record.landAttack)
            || record.choice != BotDecisionChoice.Action
            || (record.landAttack.hasActualOutcome && record.submission != BotSubmissionState.Accepted))) return false;
        if (record.choice != BotDecisionChoice.Action && (record.submission != BotSubmissionState.NotSubmitted
            || record.resolution != BotResolutionState.None || record.movementOrderId != 0)) return false;
        if (record.resolution == BotResolutionState.Pending && (record.submission != BotSubmissionState.Accepted || record.resolvedTurn != 0)) return false;
        if ((int)record.resolution >= (int)BotResolutionState.Applied && (record.resolvedTurn < record.turn
            || (record.submission != BotSubmissionState.Accepted && record.submission != BotSubmissionState.Applied))) return false;
        if (record.movementOrderId > 0 && record.submission != BotSubmissionState.Accepted) return false;
        if ((record.movementOrderId > 0) != (record.correlation == BotCommandCorrelation.MovementOrder)) return false;
        if (record.submission == BotSubmissionState.Applied && record.resolution != BotResolutionState.Applied) return false;
        if (record.submission == BotSubmissionState.Rejected && record.resolution != BotResolutionState.None) return false;
        if (record.submission == BotSubmissionState.Accepted && (record.resolution == BotResolutionState.None || record.correlation == BotCommandCorrelation.None)) return false;
        if (record.submission != BotSubmissionState.Accepted && record.correlation != BotCommandCorrelation.None) return false;
        if ((record.submission == BotSubmissionState.NotSubmitted || record.submission == BotSubmissionState.Unknown
            || record.submission == BotSubmissionState.Rejected) && (record.resolution != BotResolutionState.None || record.resolvedTurn != 0)) return false;
        if (record.alternatives != null)
        {
            if (record.alternatives.Count > BotMemoryLimits.Alternatives) return false;
            foreach (var alternative in record.alternatives) if (!Alternative(alternative)) return false;
        }
        return true;
    }
    internal static bool Save(int version, BotMemorySaveState saved, int turn, out string error)
    {
        error = "Bot belleği bozuk veya desteklenmeyen biçimde; dünya ve kayıt dosyası değiştirilmedi.";
        if (version == 0 && saved == null) { error = null; return true; }
        if (version < 1 || version > BotMemoryLimits.SchemaVersion)
        { error = "Bot belleği şeması desteklenmiyor (sürüm " + version + "); yükleme uygulanmadı ve kayıt korunuyor."; return false; }
        if (saved == null || !Text(saved.sessionId, 32) || !Guid.TryParseExact(saved.sessionId, "N", out var session)
            || session == Guid.Empty || saved.nextPlanId < 1 || saved.nextDecisionId < 1 || saved.countries == null
            || saved.countries.Count > BotMemoryLimits.Countries) return false;
        var tags = new HashSet<string>(StringComparer.Ordinal);
        var planOwners = new Dictionary<long, string>();
        var decisionIds = new HashSet<long>();
        var orderIds = new HashSet<int>();
        var landPlanOrders = new HashSet<int>();
        
        int totalDecisions = 0;
        foreach (var country in saved.countries)
        {
            if (country == null || !Identity(country.countryTag) || !tags.Add(country.countryTag) || country.plans == null) return false;
            if ((version == 1 && country.strategic != null) || !StrategicMemory(country.strategic, turn, saved.nextPlanId)) return false;
            if (version < 12 && country.diplomatic != null || !BotDiplomaticValidation.Memory(country.diplomatic, turn)) return false;
            if (version < 13 && country.peace != null || !BotPeaceValidation.Memory(country.peace, turn)) return false;
            int open = 0, closed = 0;
            if (country.plans.Count > BotMemoryLimits.OpenPlans + BotMemoryLimits.ClosedPlans) return false;
            foreach (var plan in country.plans)
            {
                if (plan != null && plan.envelopeVersion != 1 && plan.envelopeVersion != BotMemoryLimits.EnvelopeVersion)
                {
                    error = "Plan zarfı desteklenmiyor: ülke " + country.countryTag + ", plan " + plan.id
                        + ", sürüm " + plan.envelopeVersion + ". Yükleme uygulanmadı; kayıt korunuyor.";
                    return false;
                }
                if (plan == null || plan.id < 1 || plan.id >= saved.nextPlanId
                    || (version == 1 && plan.envelopeVersion != 1)
                    || planOwners.ContainsKey(plan.id) || plan.countryTag != country.countryTag || !Code(plan.categoryCode)
                    || !EnumRange((int)plan.status, 4) || !OptionalCode(plan.reasonCode)
                    || (plan.status != BotPlanStatus.Active && !Code(plan.reasonCode))
                    || plan.createdTurn < 1 || plan.createdTurn > plan.updatedTurn || plan.updatedTurn > turn
                    || plan.parentId < 0 || plan.parentId >= plan.id || plan.references == null || plan.references.Count > BotMemoryLimits.References) return false;
                planOwners.Add(plan.id, country.countryTag);
                if ((int)plan.status >= (int)BotPlanStatus.Completed) closed++; else open++;
                foreach (var reference in plan.references) if (!Reference(reference, country.countryTag)) return false;
                if (plan.landMovement != null && (version < 5 || plan.categoryCode != BotLandMovementPolicy.Category
                    || !LandMovement(plan.landMovement, turn)
                    || (plan.landMovement.orderId > 0 && !landPlanOrders.Add(plan.landMovement.orderId)))) return false;
                if (plan.landMovement != null && plan.landMovement.purposeCode != BotLandMovementPolicy.Demand
                    && plan.landMovement.purposeCode != BotLandMovementPolicy.Front
                    && (version < 7 || plan.parentId == 0)) return false;
                if (plan.landMovement?.purposeCode == BotLandMovementPolicy.Front && (version < 13 || plan.parentId != 0)) return false;
                if (plan.landMovement?.purposeCode == BotJointPolicy.Gather && version < 10) return false;
                if (plan.landMovement != null)
                {
                    bool destinationReferenced = false;
                    foreach (var reference in plan.references) if (reference.kind == BotReferenceKind.Province
                        && reference.entityId == plan.landMovement.destinationId) destinationReferenced = true;
                    if (!destinationReferenced) return false;
                }
                if (plan.frontOperation != null && (version < 7 || plan.categoryCode != BotFrontPolicy.Category
                    || !FrontOperation(plan.frontOperation, turn)
                    || (plan.frontOperation.orderId > 0 && !landPlanOrders.Add(plan.frontOperation.orderId)))) return false;
                if (plan.naval != null)
                {
                    if (version < 8 || plan.categoryCode != BotNavalPolicy.Category || !NavalIntent(plan.naval, turn)
                        || (plan.naval.escortMissionId > 0 && (version < 9 || plan.parentId != plan.naval.escortMissionId))
                        || (plan.naval.jointOperationId > 0 && (version < 10 || plan.parentId != plan.naval.jointOperationId
                            || plan.naval.escortMissionId > 0 || plan.naval.action != ArmyActionKind.Bombardment))
                        || (plan.naval.orderId > 0 && !landPlanOrders.Add(plan.naval.orderId))) return false;
                    bool station = false, target = false, war = false;
                    foreach (var reference in plan.references)
                    {
                        station |= reference.kind == BotReferenceKind.Province && reference.entityId == plan.naval.stationId;
                        target |= reference.kind == BotReferenceKind.Province && reference.entityId == plan.naval.targetId;
                        war |= reference.kind == BotReferenceKind.Relationship && reference.countryTag == plan.naval.enemyTag
                            && reference.relationship == BotRelationshipRequirement.War;
                    }
                    if (!station || !target || (!war && plan.naval.escortMissionId == 0)
                        || (!war && plan.naval.action != ArmyActionKind.SeaMovement)) return false;
                }
                if (plan.escort != null && (version < 9 || plan.categoryCode != BotTransportPolicy.Category
                    || !Escort(plan.escort, turn) || plan.escort.originPlanId == plan.id
                    || plan.escort.originPlanId >= saved.nextPlanId || plan.escort.navalPlanId >= saved.nextPlanId)) return false;
                if (plan.joint != null)
                {
                    var joint = plan.joint;
                    if (version < 10 || plan.categoryCode != BotJointPolicy.Category || !Joint(joint, turn)
                        || joint.escortPlanId >= saved.nextPlanId || joint.firePlanId >= saved.nextPlanId
                        || joint.orderId > 0 && !landPlanOrders.Add(joint.orderId)) return false;
                    bool staging = false, target = false;
                    foreach (var reference in plan.references) if (reference.kind == BotReferenceKind.Province)
                    { staging |= reference.entityId == joint.stagingId; target |= reference.entityId == joint.targetId; }
                    if (!staging || !target || plan.landMovement != null || plan.naval != null || plan.escort != null || plan.frontOperation != null) return false;
                }
                if (plan.development != null)
                {
                    var dev = plan.development;
                    if (version < 11 || plan.categoryCode != "development" || !DevelopmentPlan(dev, turn)) return false;
                    if (plan.landMovement != null || plan.naval != null || plan.escort != null || plan.joint != null || plan.frontOperation != null) return false;
                }
                if (plan.preparation != null)
                {
                    if (version < 12 || !BotDiplomaticValidation.Preparation(plan.preparation, plan, turn)
                        || plan.preparation.gatheringPlanId >= saved.nextPlanId || plan.preparation.operationPlanId >= saved.nextPlanId
                        || plan.landMovement != null || plan.naval != null || plan.escort != null || plan.joint != null
                        || plan.frontOperation != null || plan.development != null) return false;
                    bool staging = false, objective = false;
                    foreach (var reference in plan.references) if (reference.kind == BotReferenceKind.Province)
                    { staging |= reference.entityId == plan.preparation.stagingId; objective |= reference.entityId == plan.preparation.objectiveId; }
                    if (!staging || !objective || plan.preparation.declaredTurn > 0 && plan.status != BotPlanStatus.Completed) return false;
                }
                if (plan.preparationTargetCountryTag != null)
                {
                    if (version == 1 || plan.envelopeVersion == 1 || !Identity(plan.preparationTargetCountryTag)
                        || plan.preparationTargetCountryTag == country.countryTag) return false;
                    bool supported = false;
                    foreach (var reference in plan.references)
                        if (reference.kind == BotReferenceKind.Country && reference.countryTag == plan.preparationTargetCountryTag) supported = true;
                    if (!supported) return false;
                }
            }
            if (open > BotMemoryLimits.OpenPlans || closed > BotMemoryLimits.ClosedPlans) return false;
            if (country.decisions == null) continue; // İsteğe bağlı tanılama alanı.
            if (country.decisions.Count > BotMemoryLimits.DecisionsPerCountry) return false;
            totalDecisions += country.decisions.Count;
            long previous = 0;
            foreach (var record in country.decisions)
            {
                if (!Decision(record, turn) || record.countryTag != country.countryTag || record.id >= saved.nextDecisionId
                    || record.id <= previous || !decisionIds.Add(record.id) || record.planId >= saved.nextPlanId
                    || (record.movementOrderId > 0 && !orderIds.Add(record.movementOrderId))) return false;
                if (version == 1 && record.choice == BotDecisionChoice.StrategicPosture) return false;
                if (version < 3 && record.production != null) return false;
                if (version < 4 && record.defense != null) return false;
                if (version < 5 && record.landMovement != null) return false;
                if (version < 6 && record.landAttack != null) return false;
                if (version < 7 && record.frontOperation != null) return false;
                if (version < 8 && record.naval != null) return false;
                if (version < 9 && (record.escort != null || record.naval?.escortMissionId > 0)) return false;
                if (version < 10 && record.joint != null) return false;
                if (version < 11 && record.development != null) return false;
                if (version < 12 && record.diplomatic != null) return false;
                if (version < 13 && record.peace != null) return false;
                if (record.strategic != null && record.strategic.invalidatedIntentPlanId >= saved.nextPlanId) return false;
                previous = record.id;
            }
        }
        if (totalDecisions > BotMemoryLimits.DecisionsPerSession) return false;
        foreach (var country in saved.countries)
        {
            int preparations = 0;
            var escortLocations = new HashSet<string>(StringComparer.Ordinal);
            var escortForces = new HashSet<string>(StringComparer.Ordinal);
            var escortWatches = new HashSet<int>();
            var escortAssignments = new HashSet<long>();
            int jointCount = 0;
            if (country.strategic != null && country.strategic.intentPlanId != 0
                && planOwners.TryGetValue(country.strategic.intentPlanId, out var intentOwner) && intentOwner != country.countryTag) return false;
            foreach (var plan in country.plans)
            {
                if (plan.preparation != null && (int)plan.status < (int)BotPlanStatus.Completed && ++preparations > 1) return false;
                if (plan.preparation != null)
                {
                    if (planOwners.TryGetValue(plan.preparation.gatheringPlanId, out var gatheringOwner) && gatheringOwner != country.countryTag
                        || planOwners.TryGetValue(plan.preparation.operationPlanId, out var operationOwner) && operationOwner != country.countryTag) return false;
                }
                if (plan.joint != null && (int)plan.status < (int)BotPlanStatus.Completed)
                {
                    if (++jointCount > BotJointPolicy.Operations) return false;
                    var joint = plan.joint;
                    foreach (var related in country.plans)
                    {
                        if (related.id == joint.escortPlanId && (int)related.status < (int)BotPlanStatus.Completed
                            && related.escort?.originPlanId != plan.id) return false;
                        if (related.id == joint.firePlanId && related.naval?.jointOperationId != plan.id) return false;
                        if (related.id != plan.id && (int)related.status < (int)BotPlanStatus.Completed && related.frontOperation != null
                            && related.frontOperation.quantity > 0 && related.frontOperation.stagingId == joint.currentId) return false;
                    }
                }
                if (plan.naval?.jointOperationId > 0 && (int)plan.status < (int)BotPlanStatus.Completed)
                {
                    BotPlanMemory fireOwner = null;
                    foreach (var candidate in country.plans) if (candidate.id == plan.naval.jointOperationId) fireOwner = candidate;
                    if (fireOwner?.joint == null || (int)fireOwner.status >= (int)BotPlanStatus.Completed) return false;
                }
                if (plan.escort != null)
                {
                    var escort = plan.escort;
                    if (escort.originPlanId != 0 && planOwners.TryGetValue(escort.originPlanId, out var originOwner) && originOwner != country.countryTag) return false;
                    if (escort.navalPlanId > 0)
                    {
                        BotPlanMemory child = null;
                        foreach (var candidate in country.plans) if (candidate.id == escort.navalPlanId) child = candidate;
                        if (child != null && child.naval?.escortMissionId != plan.id) return false;
                    }
                    if ((int)plan.status < (int)BotPlanStatus.Completed
                        && (!escortForces.Add(escort.forceId) || escort.escortId != null && !escortLocations.Add(escort.escortId)
                            || escort.forceOrderId > 0 && !escortWatches.Add(escort.forceOrderId)
                            || escort.assignmentId > 0 && !escortAssignments.Add(escort.assignmentId))) return false;
                }
                if (plan.naval?.escortMissionId > 0 && (int)plan.status < (int)BotPlanStatus.Completed)
                {
                    BotPlanMemory escortOwner = null;
                    foreach (var candidate in country.plans) if (candidate.id == plan.naval.escortMissionId) escortOwner = candidate;
                    if (escortOwner?.escort == null || (int)escortOwner.status >= (int)BotPlanStatus.Completed) return false;
                }
                if (plan.parentId != 0 && planOwners.TryGetValue(plan.parentId, out var parentOwner) && parentOwner != country.countryTag) return false;
                if (plan.landMovement == null || plan.landMovement.purposeCode == BotLandMovementPolicy.Demand
                    || plan.landMovement.purposeCode == BotLandMovementPolicy.Front) continue;
                BotPlanMemory parent = null;
                foreach (var candidate in country.plans) if (candidate.id == plan.parentId) { parent = candidate; break; }
                if (parent != null && parent.frontOperation == null && (parent.joint == null || plan.landMovement.purposeCode != BotJointPolicy.Gather)
                    && (parent.preparation == null || plan.landMovement.purposeCode != BotDiplomaticTuning.Gather)) return false;
                if (plan.landMovement.purposeCode == BotDiplomaticTuning.Gather && (version < 12 || parent?.preparation == null
                    || plan.landMovement.destinationId != parent.preparation.stagingId)) return false;
                if (plan.landMovement.purposeCode == BotJointPolicy.Gather && parent != null
                    && (parent.joint == null || plan.landMovement.quantity > BotJointPolicy.MaximumTroops)) return false;
                if ((int)plan.status < (int)BotPlanStatus.Completed && (parent == null || (int)parent.status >= (int)BotPlanStatus.Completed)) return false;
            }
            if (escortForces.Count > BotTransportPolicy.Missions) return false;
            if (country.decisions != null) foreach (var record in country.decisions)
                if (record.planId != 0 && planOwners.TryGetValue(record.planId, out var planOwner) && planOwner != country.countryTag) return false;
        }
        error = null; return true;
    }

    internal static bool NavalIntent(BotNavalIntent data, int turn)
    {
        return data != null && Identity(data.currentId) && Identity(data.stationId) && Identity(data.targetId)
            && (data.escortMissionId == 0 ? Identity(data.enemyTag) : OptionalIdentity(data.enemyTag))
            && data.escortMissionId >= 0 && data.jointOperationId >= 0 && Code(data.reasonCode) && data.quantity >= 0 && MilitaryTierRules.ValidTier(data.tier)
            && EnumRange(data.experienceTier, 3) && EnumRange(data.actualExperience, 3)
            && data.createdTurn >= 1 && data.createdTurn <= data.lastProgressTurn && data.lastProgressTurn <= turn
            && data.orderId >= 0 && EnumRange((int)data.result, 5)
            && (data.action == ArmyActionKind.SeaMovement || data.action == ArmyActionKind.NavalAttack || data.action == ArmyActionKind.Bombardment)
            && ((data.orderId > 0) == (data.result == BotResolutionState.Pending))
            && (data.orderId > 0 ? Identity(data.nextId) && data.quantity > 0 : data.nextId == null)
            && data.actualLosses >= 0 && data.actualEnemyLosses >= 0 && data.actualSurvivors >= 0
            && NavalPath(data);
    }
    static bool NavalPath(BotNavalIntent data)
    {
        if (data.remainingPath == null || data.remainingPath.Count > BotNavalPolicy.SearchDepth + 1) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in data.remainingPath) if (!Identity(id) || !seen.Add(id)) return false;
        return data.remainingPath.Count > 0 && data.remainingPath[0] == data.currentId
            && data.remainingPath[data.remainingPath.Count - 1] == data.stationId;
    }
    static bool NavalDecision(BotNavalDecision data) => data != null && data.quantity >= 0 && MilitaryTierRules.ValidTier(data.tier)
        && EnumRange(data.experienceTier, 3) && EnumRange(data.movementRange, 3) && EnumRange(data.attackRange, 3)
        && data.targetDistance >= 0 && data.targetDistance <= 3 && data.protectedQuantity >= 0
        && data.expectedLosses >= 0 && data.expectedEnemyLosses >= 0 && data.expectedSurvivors >= 0
        && data.actualLosses >= 0 && data.actualEnemyLosses >= 0 && data.actualSurvivors >= 0
        && OptionalIdentity(data.enemyTag) && OptionalIdentity(data.objectiveId) && OptionalIdentity(data.stationId) && OptionalCode(data.purposeCode)
        && Finite(data.demandRequired) && Finite(data.demandExisting) && Finite(data.demandAssigned) && Finite(data.demandPending) && Finite(data.demandUnmet)
        && data.demandRequired >= 0 && data.demandExisting >= 0 && data.demandAssigned >= 0 && data.demandPending >= 0 && data.demandUnmet >= 0
        && data.demandExpiresAfterTurn >= 0 && data.demandNeededByTurn >= 0 && data.escortMissionId >= 0;

    internal static bool Joint(BotJointOperation data, int turn)
    {
        if (data == null || !Identity(data.enemyTag) || !Identity(data.stagingId) || !Identity(data.targetId)
            || !Identity(data.currentId) || !OptionalIdentity(data.nextId) || !Code(data.reasonCode)
            || !EnumRange((int)data.phase, 10) || !EnumRange((int)data.result, 5)
            || data.requiredQuantity < 1 || data.requiredQuantity > BotJointPolicy.MaximumTroops
            || data.quantity < 0 || data.quantity > BotJointPolicy.MaximumTroops || !MilitaryTierRules.ValidTier(data.tier)
            || !EnumRange(data.experienceTier, 3) || data.orderId < 0 || (data.orderId > 0) != (data.result == BotResolutionState.Pending)
            || data.orderId > 0 && data.command != ArmyActionKind.Embark && data.command != ArmyActionKind.SeaMovement
                && data.command != ArmyActionKind.LandingAttack && data.command != ArmyActionKind.Disembark
            || (data.orderId > 0 ? !Identity(data.nextId) || data.quantity < 1 || data.acceptedTurn < 1 : data.nextId != null)
            || data.createdTurn < 1 || data.createdTurn > data.lastProgressTurn || data.lastProgressTurn > turn
            || data.acceptedTurn < 0 || data.acceptedTurn > turn || data.lastAttemptTurn < 0 || data.lastAttemptTurn > turn
            || data.waitingSinceTurn < 0 || data.waitingSinceTurn > turn || data.recoveryTurn < 0 || data.recoveryTurn > turn
            || data.wave < 0 || data.wave > BotJointPolicy.Reinforcements || data.handoffTurn < 0 || data.handoffTurn > turn
            || data.assignmentId < 0 || data.escortPlanId < 0 || data.firePlanId < 0 || data.assessmentEvidence < 0
            || data.expectedLosses < 0 || data.expectedSurvivors < 0 || data.actualLosses < 0 || data.actualSurvivors < 0
            || data.landedQuantity < 0 || data.productionPending < 0 || data.incomingQuantity < 0 || data.gatheringQuantity < 0
            || data.fireAttempts < 0 || data.fireAttempts > 1
            || data.productionDeficit < 0 || data.productionDeficit > BotJointPolicy.MaximumTroops || data.earliestArrivalPasses < 0
            || !Finite(data.protectionRequired) || !Finite(data.protectionAssigned) || !Finite(data.protectionEffective)
            || data.protectionRequired < 0 || data.protectionAssigned < 0 || data.protectionEffective < 0
            || data.protectionEffective > data.protectionAssigned
            || !Finite(data.loyalty) || !Finite(data.security) || !Finite(data.rebellionRisk)
            || data.seaPath == null || data.seaPath.Count < 1 || data.seaPath.Count > BotJointPolicy.SeaSteps + 1) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in data.seaPath) if (!Identity(id) || !seen.Add(id)) return false;
        return true;
    }

    internal static bool Escort(BotEscortMission data, int turn) => data != null && Identity(data.forceId)
        && Identity(data.seaId) && OptionalIdentity(data.nextForceId) && OptionalIdentity(data.escortId) && Code(data.reasonCode)
        && data.forceAmount > 0 && MilitaryTierRules.ValidTier(data.forceTier) && EnumRange(data.forceExperience, 3)
        && data.escortAmount >= 0 && (data.escortAmount == 0 ? data.escortTier == 0 : MilitaryTierRules.ValidTier(data.escortTier))
        && EnumRange(data.escortExperience, 3) && EnumRange((int)data.phase, 6)
        && data.originPlanId >= 0 && data.navalPlanId >= 0 && data.assignmentId >= 0 && data.forceOrderId >= 0
        && (data.forceOrderId > 0 ? Identity(data.nextForceId) : data.nextForceId == null)
        && (!data.forceOrderIsRoute || data.forceOrderId > 0)
        && data.createdTurn >= 1 && data.createdTurn <= data.lastProgressTurn && data.lastProgressTurn <= turn
        && data.lastAttemptTurn >= 0 && data.lastAttemptTurn <= turn && data.observedCargoReduction >= 0
        && Finite(data.required) && Finite(data.assigned) && Finite(data.effective) && Finite(data.deficit)
        && data.required >= 0 && data.assigned >= 0 && data.effective >= 0 && data.deficit >= 0
        && data.effective <= data.assigned && (data.escortAmount == 0 || Identity(data.escortId))
        && data.immediateThreats >= 0 && data.immediateThreats <= BotTransportPolicy.Threats
        && data.nextThreats >= 0 && data.nextThreats <= BotTransportPolicy.Threats
        && data.expectedCargoLoss >= 0 && data.expectedCargoLoss <= data.forceAmount;

    internal static bool FrontOperation(BotFrontOperationMemory data, int turn)
    {
        if (data == null || !Identity(data.enemyTag) || !Identity(data.anchorOwnId) || !Identity(data.anchorEnemyId)
            || !OptionalIdentity(data.stagingId) || !OptionalIdentity(data.targetId) || !Code(data.reasonCode)
            || !EnumRange((int)data.purpose, 5) || !EnumRange((int)data.phase, 5) || !EnumRange((int)data.result, 5)
            || data.generation < 0 || data.objectiveTurn < 0 || data.objectiveTurn > turn
            || data.lastProgressTurn < 1 || data.lastProgressTurn > turn || data.cooldownUntil < 0
            || data.quantity < 0 || data.quantity > BotFrontPolicy.MaximumQuantity || data.orderId < 0
            || data.commitmentId < 0 || data.objectiveEvidence < 0 || data.failedEvidence < 0 || !OptionalIdentity(data.failedTargetId)
            || data.acceptedTurn < 0 || data.acceptedTurn > turn
            || data.lastAttemptTurn < 0 || data.lastAttemptTurn > turn || data.followUps < 0 || data.followUps > BotFrontPolicy.FollowUps
            || data.expectedLosses < 0 || data.expectedSurvivors < 0 || (long)data.expectedLosses + data.expectedSurvivors != data.quantity
            || !Finite(data.opportunityScore) || data.opportunityScore < 0
            || data.actualLosses < 0 || data.actualSurvivors < 0 || data.assignedQuantity < 0 || data.retainedProtection < 0
            || data.defenseGapQuantity < 0 || data.unverifiedMobileQuantity < 0 || data.presentQuantity < 0 || data.incomingQuantity < 0 || data.earliestArrivalPasses < 0
            || !Finite(data.productionDeficit) || data.productionDeficit < 0 || data.productionDeficit > BotFrontPolicy.MaximumDemand) return false;
        if ((data.phase == BotFrontPhase.Pending) != (data.orderId > 0)) return false;
        if (data.quantity > 0 && (!MilitaryTierRules.ValidTier(data.tier) || !EnumRange(data.experienceTier, 3)
            || !Identity(data.stagingId) || !Identity(data.targetId) || data.objectiveTurn < 1)) return false;
        if (data.orderId > 0 && (data.acceptedTurn < 1 || data.result != BotResolutionState.Pending)) return false;
        return !data.hasActualCombat || ((long)data.actualLosses + data.actualSurvivors == data.quantity);
    }

    static bool LandAttackDecision(BotLandAttackDecision data)
    {
        if (data == null || data.quantity < 1 || !MilitaryTierRules.ValidTier(data.tier) || !EnumRange(data.experienceTier, 3)
            || !Finite(data.morale) || data.morale < 0 || data.morale > 100 || data.sourceRetained < 0
            || data.sourceProtected < 0 || data.sourceRetained < data.sourceProtected
            || data.defenderQuantity < 0 || !OptionalIdentity(data.defenderTag)
            || ((data.recapture || data.capital) && !data.expectsOccupation)
            || (data.defenderQuantity > 0 && (!Identity(data.defenderTag) || !MilitaryTierRules.ValidTier(data.defenderTier)))
            || !EnumRange(data.defenderExperience, 3) || !Finite(data.defenderMorale) || data.defenderMorale < 0 || data.defenderMorale > 100
            || !Finite(data.attackerPower) || !Finite(data.defenderPower) || data.attackerPower < 0 || data.defenderPower < 0
            || data.expectedLosses < 0 || data.expectedSurvivors < 0 || (long)data.expectedLosses + data.expectedSurvivors != data.quantity
            || !Finite(data.targetValue) || data.targetValue < 0 || !Finite(data.expectedLossValue) || data.expectedLossValue < 0
            || !Finite(data.score) || data.observedPopulation < 0 || (!data.populationKnown && data.observedPopulation != 0)
            || data.actualAttackerLosses < 0 || data.actualDefenderLosses < 0 || data.actualSurvivors < 0
            || !OptionalIdentity(data.actualController)) return false;
        // Kuyruk çözümüne kadar savunucu değişebilir; gerçek kaybı eski savunucu miktarıyla sınırlama.
        return data.hasActualOutcome ? (long)data.actualAttackerLosses + data.actualSurvivors == data.quantity
            : !data.actualVictory && data.actualAttackerLosses == 0 && data.actualDefenderLosses == 0
                && data.actualSurvivors == 0 && string.IsNullOrEmpty(data.actualController);
    }
    internal static bool LandMovement(BotLandMovementMemory data, int turn)
    {
        if (data == null || (data.purposeCode != BotLandMovementPolicy.Demand && data.purposeCode != BotLandMovementPolicy.Front && data.purposeCode != BotFrontPolicy.Gather
            && data.purposeCode != BotFrontPolicy.Recover && data.purposeCode != BotJointPolicy.Gather
            && data.purposeCode != BotDiplomaticTuning.Gather) || !Identity(data.sourceId)
            || !Identity(data.currentId) || !Identity(data.destinationId) || !OptionalIdentity(data.nextId)
            || !Code(data.reasonCode) || data.quantity < 1 || !MilitaryTierRules.ValidTier(data.tier)
            || !EnumRange(data.experienceTier, 3) || !EnumRange((int)data.stepStatus, 5) || data.orderId < 0
            || data.commitmentId < 0 || data.failedEvidence < 0 || data.acceptedTurn < 0 || data.acceptedTurn > turn
            || data.lastProgressTurn < 1 || data.lastProgressTurn > turn || data.lastAttemptTurn < 0 || data.lastAttemptTurn > turn
            || data.blockedSinceTurn < 0 || data.blockedSinceTurn > turn || data.failureRetries < 0
            || data.remainingPath == null || data.remainingPath.Count > BotLandMovementPolicy.RouteLocations) return false;
        if ((data.stepStatus == BotLandStepStatus.Pending) != (data.orderId > 0)
            || (data.orderIsRoute && (data.orderId == 0 || data.remainingPath.Count < 2 || data.remainingPath[1] != data.nextId))
            || (data.orderId > 0 && (data.acceptedTurn < 1 || !Identity(data.nextId) || data.nextId == data.currentId))) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in data.remainingPath) if (!Identity(id) || !seen.Add(id)) return false;
        return data.remainingPath.Count == 0 || (data.remainingPath[0] == data.currentId
            && data.remainingPath[data.remainingPath.Count - 1] == data.destinationId);
    }
    static bool LandDecision(BotLandMovementDecision data) => data != null && data.quantity >= 0
        && (data.quantity == 0 ? data.tier == 0 : MilitaryTierRules.ValidTier(data.tier)) && EnumRange(data.experienceTier, 3)
        && data.retainedProtection >= 0 && data.minimumArrivalPasses >= 0
        && Finite(data.requiredCapability) && data.requiredCapability >= 0
        && Finite(data.satisfiedCapability) && data.satisfiedCapability >= 0
        && Finite(data.acceptedIncomingCapability) && data.acceptedIncomingCapability >= 0
        && Finite(data.unmetCapability) && data.unmetCapability >= 0;

    static bool ProductionDecision(BotProductionDecisionSummary data) => data != null
        && EnumRange((int)data.posture, 6) && data.quantity >= 0 && data.minimumTurns >= 0
        && (data.quantity == 0 ? data.tier == 0 && data.minimumTurns == 0 : MilitaryTierRules.ValidTier(data.tier) && data.minimumTurns > 0)
        && Finite(data.need) && data.need >= 0 && Finite(data.incrementalUpkeep) && data.incrementalUpkeep >= 0
        && Finite(data.quotedUpkeep) && data.quotedUpkeep >= 0 && Finite(data.projectedNet)
        && Finite(data.gross) && data.gross >= 0 && Finite(data.net) && Finite(data.actualUpkeep) && data.actualUpkeep >= 0
        && Finite(data.pendingUpkeep) && data.pendingUpkeep >= 0 && Finite(data.planningMoney) && data.planningMoney >= 0
        && Finite(data.unavailableMoney) && data.unavailableMoney >= 0
        && Finite(data.protectedMoney) && data.protectedMoney >= 0 && Finite(data.outstandingMoney) && data.outstandingMoney >= 0
        && Finite(data.knownPayments) && data.knownPayments >= 0 && Finite(data.immediateCashDeficit) && data.immediateCashDeficit >= 0;

    static bool DefenseDecision(BotDefenseDecisionSummary data) => data != null
        && ((int)data.roles & ~131071) == 0 && ((int)data.uncertainty & ~511) == 0 && EnumRange((int)data.posture, 6)
        && OptionalIdentity(data.legalOwner) && OptionalIdentity(data.controller)
        && OptionalIdentity(data.mainThreatSource) && OptionalIdentity(data.mainThreatOwner)
        && OptionalIdentity(data.reinforcementSourceId) && data.reinforcementQuantity >= 0
        && data.minimumReinforcementPasses >= 0 && data.minimumReinforcementPasses <= 1 && data.unavailableQuantity >= 0
        && data.rebelTroops >= 0
        && data.quantity >= 0 && data.outgoing >= 0 && data.incoming >= 0 && data.assignedQuantity >= 0
        && data.protectedQuantity >= 0 && data.releasableQuantity >= 0
        && (long)data.protectedQuantity + data.releasableQuantity + data.assignedQuantity + data.unavailableQuantity <= data.quantity
        && (data.quantity == 0 ? data.tier == 0 && data.experienceTier == 0 : MilitaryTierRules.ValidTier(data.tier)
            && data.experienceTier >= 0 && data.experienceTier <= 3)
        && data.threatCount >= 0 && data.pendingQuantity >= 0 && data.minimumProductionPasses >= 0
        && Finite(data.required) && data.required >= 0 && Finite(data.available) && data.available >= 0
        && Finite(data.unmet) && data.unmet >= 0 && Finite(data.productionNeed) && data.productionNeed >= 0
        && Finite(data.acceptedIncomingRecruitStrength) && data.acceptedIncomingRecruitStrength >= 0
        && Finite(data.timelyPendingRecruitStrength) && data.timelyPendingRecruitStrength >= 0
        && Finite(data.timedReinforcementNeed) && data.timedReinforcementNeed >= 0
        && Finite(data.loyalty) && data.loyalty >= 0 && data.loyalty <= 100
        && Finite(data.security) && data.security >= 0 && data.security <= 100
        && Finite(data.rebellionRisk) && data.rebellionRisk >= 0 && data.rebellionRisk <= 1;

    static bool Observation(BotStrategicObservation observation, int turn) => observation != null
        && observation.turn >= 1 && observation.turn <= turn && observation.owned >= 0 && observation.held >= 0
        && observation.held <= observation.owned && observation.wars >= 0 && observation.wars < BotMemoryLimits.Countries
        && Finite(observation.land) && observation.land >= 0 && Finite(observation.navy) && observation.navy >= 0
        && Finite(observation.transported) && observation.transported >= 0;
    static bool StrategicMemory(BotStrategicMemory state, int turn, long nextPlanId)
    {
        if (state == null) return true; // Eski kayıt: henüz değerlendirilmedi.
        if (!EnumRange((int)state.posture, 6) || !OptionalCode(state.reasonCode) || state.intentPlanId < 0 || state.intentPlanId >= nextPlanId) return false;
        if (state.posture == BotStrategicPosture.Unassessed)
            return state.entryTurn == 0 && state.lastAssessedTurn == 0 && state.intentPlanId == 0 && state.previous == null && state.opening == null;
        if (state.entryTurn < 1 || state.lastAssessedTurn < state.entryTurn || state.lastAssessedTurn > turn || !Code(state.reasonCode)
            || (state.posture == BotStrategicPosture.WarPreparation && state.intentPlanId == 0)) return false;
        if (state.opening != null && !Observation(state.opening, state.lastAssessedTurn)) return false;
        return state.previous == null || (Observation(state.previous, state.lastAssessedTurn)
            && state.opening != null && state.previous.turn < state.opening.turn);
    }
    static bool StrategicDecision(BotStrategicDecisionSummary state) => state != null
        && state.invalidatedIntentPlanId >= 0
        && EnumRange((int)state.previous, 6) && (int)state.selected >= 1 && (int)state.selected <= 6
        && ((int)state.constraints & ~4095) == 0 && Code(state.continuityCode)
        && state.wars >= 0 && state.wars < BotMemoryLimits.Countries && state.lostProvinces >= 0
        && Finite(state.forceLossFraction) && state.forceLossFraction >= 0 && state.forceLossFraction <= 1
        && Finite(state.net) && Finite(state.runway) && state.runway >= 0;

    static bool DevelopmentDecision(BotDevelopmentDecisionSummary data) => data != null
        && EnumRange((int)data.posture, 6) && EnumRange((int)data.actionKind, 4)
        && EnumRange((int)data.building, 6) && data.targetLevel >= 0 && data.buildTurns >= 0
        && OptionalIdentity(data.provinceId) && OptionalIdentity(data.planId) && OptionalCode(data.unlockChainPurpose)
        && Finite(data.currentRate) && Finite(data.targetRate) && Finite(data.immediateCost) && data.immediateCost >= 0
        && Finite(data.maintenanceDelta) && Finite(data.deferredCost) && data.deferredCost >= 0
        && Finite(data.gross) && data.gross >= 0 && Finite(data.net) && Finite(data.treasury)
        && Finite(data.planningMoney) && data.planningMoney >= 0 && Finite(data.protectedMoney) && data.protectedMoney >= 0
        && Finite(data.score) && Finite(data.paybackTurns);

    static bool DevelopmentPlan(BotDevelopmentPlan data, int turn)
    {
        if (data == null || !Identity(data.planId) || !Identity(data.countryTag) || !EnumRange((int)data.status, 5)
            || !EnumRange((int)data.standaloneBuilding, 6) || data.standaloneTargetLevel < 0
            || !OptionalIdentity(data.targetProvinceId) || !OptionalCode(data.purposeCode)
            || (data.isUnitUnlockChain && !MilitaryTierRules.ValidTier(data.targetTier))
            || data.createdTurn < 1 || data.createdTurn > turn
            || data.lastActiveTurn < 0 || data.lastActiveTurn > turn
            || data.currentStepIndex < 0 || !Finite(data.estimatedTotalCost) || data.estimatedTotalCost < 0
            || !Finite(data.estimatedRecurringUpkeep) || data.estimatedRecurringUpkeep < 0
            || !Finite(data.targetResearchRate) || data.targetResearchRate < 0 || data.targetResearchRate > 1
            || !Finite(data.targetPopulationRate) || data.targetPopulationRate < 0 || data.targetPopulationRate > 1)
            return false;
        if (data.steps == null) return !data.isUnitUnlockChain && data.currentStepIndex == 0;
        if (data.steps.Count > BotDevelopmentTuning.MaxChainSteps || data.currentStepIndex > data.steps.Count)
            return false;
        for (int i = 0; i < data.steps.Count; i++)
            if (!UnlockStep(data.steps[i])) return false;
        return true;
    }

    static bool UnlockStep(BotUnlockStep step)
    {
        if (step == null || !EnumRange((int)step.kind, 2)) return false;
        if (step.kind == BotUnlockStepKind.ResearchScore)
            return Finite(step.targetResearchScore) && step.targetResearchScore >= 1.0 && step.targetResearchScore <= 10.0
                && OptionalIdentity(step.provinceId);
        return EnumRange((int)step.building, 6)
            && step.targetLevel >= 1 && step.targetLevel <= EconomyRules.MaxLevel(step.building)
            && Identity(step.provinceId);
    }
}
