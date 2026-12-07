using System;

internal sealed partial class BotMemoryStore
{
    internal BotDiplomaticMemory ReadDiplomacy(string tag) => GetCountry(tag).diplomatic.Copy();
    internal void WriteDiplomacy(string tag, BotDiplomaticMemory data) => GetCountry(tag).diplomatic = data.Copy();
    void RecordPreparationClosure(BotPlanMemory plan, int turn, string reason)
    {
        var data = plan.preparation;
        data.reasonCode = reason;
        TryRecord(plan.countryTag, turn, new BotDecisionInput { CategoryCode = BotDiplomaticTuning.Preparation,
            ActionCode = "preparation_closed", ReasonCode = reason, PlanId = plan.id, SourceId = data.stagingId, TargetId = data.objectiveId,
            Diplomatic = new BotDiplomaticDecisionSummary { benefitCode = reason, creationTurn = plan.createdTurn,
                earliestDeclarationTurn = data.earliestDeclarationTurn, requiredQuantity = data.requiredQuantity,
                presentQuantity = data.presentQuantity, pendingQuantity = data.pendingQuantity, ready = data.ready,
                warningChoice = data.warningChoice, opponentStrengthIncomplete = data.opponentStrengthIncomplete } }, BotDecisionChoice.NoAction, null);
    }
    internal bool LinkPreparationOperation(string tag, long preparationId, long operationId, int turn)
    {
        if (!countries.TryGetValue(tag, out var country) || !country.plans.TryGetValue(preparationId, out var preparation)
            || !country.plans.TryGetValue(operationId, out var operation) || preparation.status != BotPlanStatus.Completed
            || preparation.preparation == null || preparation.preparation.declaredTurn == 0 || Terminal(operation.status)
            || operation.frontOperation?.enemyTag != preparation.preparation.targetTag) return false;
        // Kapanmış niyet tekrar açılmaz; yalnız gerçekleşmiş savaşın gerçek cephe kimliği bağlanır.
        preparation.preparation.operationPlanId = operationId; preparation.updatedTurn = turn; return true;
    }
    internal bool UpdatePreparation(string tag, long id, int turn, BotWarPreparationMemory data)
    {
        if (data == null || !countries.TryGetValue(tag, out var country) || !country.plans.TryGetValue(id, out var plan)
            || Terminal(plan.status) || plan.categoryCode != BotDiplomaticTuning.Preparation) return false;
        if (!BotDiplomaticValidation.Preparation(data, plan, turn)) throw new ArgumentException("Savaş hazırlığı verisi geçersiz.");
        if (plan.preparation != null && (plan.preparation.earliestDeclarationTurn != data.earliestDeclarationTurn
            || plan.preparation.warningChoice != data.warningChoice || plan.preparation.targetTag != data.targetTag))
            throw new InvalidOperationException("Hazırlık süresi, hedefi veya saklanmış uyarı tercihi yeniden başlatılamaz.");
        plan.preparation = data.Copy(); plan.updatedTurn = turn; plan.reasonCode = data.reasonCode;
        country.strategicDirty = true; return true;
    }
}
