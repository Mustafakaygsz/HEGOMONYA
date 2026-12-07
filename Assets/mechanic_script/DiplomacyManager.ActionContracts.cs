using System;
using Hegemonya.Diplomacy;

public partial class DiplomacyManager
{
    bool diplomaticActionInProgress;
    bool RunDiplomaticMutation(Func<bool> action)
    {
        if (diplomaticActionInProgress) return false;
        diplomaticActionInProgress = true;
        try { return action(); }
        finally
        {
            diplomaticActionInProgress = false;
            FinanceWorldRevision.ReadChanged();
            TurnManager.Instance?.FlushWarReactions();
        }
    }
    public GameplayActionValidation EvaluateAction(DiplomaticActionRequest request)
    {
        if (diplomaticActionInProgress) return GameplayActionCommands.Reject(ActionFailure.ReentrantExecution, "Diplomasi eyleminin olayları işleniyor.");
        if (request == null || !GameplayActionCommands.CountryExists(request.Actor) || !GameplayActionCommands.CountryExists(request.Target))
            return GameplayActionCommands.Reject(ActionFailure.EntityMissing, "Diplomasi ülkesi bulunamadı.");
        if (request.Actor == request.Target) return GameplayActionCommands.Reject(ActionFailure.InvalidAuthority, "İki farklı ülke seçilmeli.");
        if (request.Kind == DiplomaticActionKind.CancelTrade || request.Kind == DiplomaticActionKind.RevokeAccess
            || request.Kind == DiplomaticActionKind.LeaveAlliance)
        {
            var cancelType = request.Kind == DiplomaticActionKind.CancelTrade ? DiplomaticAgreementType.Trade
                : request.Kind == DiplomaticActionKind.RevokeAccess ? DiplomaticAgreementType.MilitaryAccess : DiplomaticAgreementType.Alliance;
            return CanCancelAgreement(request.Actor, request.Target, cancelType)
                ? GameplayActionCommands.Resources(request.Actor, new GameplayActionCost())
                : GameplayActionCommands.Reject(ActionFailure.AgreementRestriction, "İptal edilecek geçerli anlaşma yok.");
        }
        DiplomacyPointAction action;
        switch (request.Kind)
        {
            case DiplomaticActionKind.ImproveRelations: action = DiplomacyPointAction.ImproveRelations; break;
            case DiplomaticActionKind.DeteriorateRelations: action = DiplomacyPointAction.DeteriorateRelations; break;
            case DiplomaticActionKind.NonAggression: action = DiplomacyPointAction.NonAggression; break;
            case DiplomaticActionKind.MilitaryAccess: action = DiplomacyPointAction.MilitaryAccess; break;
            case DiplomaticActionKind.Alliance: action = DiplomacyPointAction.Alliance; break;
            case DiplomaticActionKind.DeclareWar: action = DiplomacyPointAction.DeclareWar; break;
            case DiplomaticActionKind.Trade: action = DiplomacyPointAction.Trade; break;
            case DiplomaticActionKind.Ultimatum: action = DiplomacyPointAction.Ultimatum; break;
            default: return GameplayActionCommands.Reject(ActionFailure.MechanicUnavailable, "Geçersiz diplomasi eylemi.");
        }
        float pointCost = request.Kind == DiplomaticActionKind.ImproveRelations
            ? RelationshipActionCost(request.Actor, request.Target, true) : ActionPointRules.DiplomacyDP(action);
        var cost = new GameplayActionCost(diplomacyPoints: pointCost);
        var resources = GameplayActionCommands.Resources(request.Actor, cost);
        if (!resources.Legal) return resources;
        if (request.Kind == DiplomaticActionKind.ImproveRelations || request.Kind == DiplomaticActionKind.DeteriorateRelations)
        {
            if (!CanApplyRelationshipAction(request.Actor, request.Target, request.Kind == DiplomaticActionKind.ImproveRelations, out string reason))
                return GameplayActionCommands.Reject(ActionFailure.PendingOrderConflict, reason, cost);
            return resources;
        }
        if (request.Kind == DiplomaticActionKind.Ultimatum)
            return CanIssueUltimatum(request.Actor, request.Target, out string warningReason) ? resources
                : GameplayActionCommands.Reject(ActionFailure.AgreementRestriction, warningReason, cost);
        if (request.Kind == DiplomaticActionKind.DeclareWar)
            return CanDeclareDiplomaticWar(request.Actor, request.Target, out string warReason) ? resources
                : GameplayActionCommands.Reject(ActionFailure.AgreementRestriction, warReason, cost);
        var type = request.Kind == DiplomaticActionKind.Trade ? DiplomaticAgreementType.Trade
            : request.Kind == DiplomaticActionKind.NonAggression ? DiplomaticAgreementType.NonAggression
            : request.Kind == DiplomaticActionKind.MilitaryAccess ? DiplomaticAgreementType.MilitaryAccess : DiplomaticAgreementType.Alliance;
        if (EconomyManager.Instance == null || MapManager.Instance == null)
            return GameplayActionCommands.Reject(ActionFailure.MechanicUnavailable, "Anlaşmanın ülke ve harita verileri hazır değil.", cost);
        if (IsAtWar(request.Actor, request.Target)) return GameplayActionCommands.Reject(ActionFailure.InvalidWarState, "Savaştaki ülkeler anlaşma yapamaz.", cost);
        if (IsAgreementActive(request.Actor, request.Target, type)) return GameplayActionCommands.Reject(ActionFailure.AgreementRestriction, "Anlaşma zaten aktif.", cost);
        // Sunma uygunluğu ve karşı tarafın yanıtı ayrı sorumluluklardır.
        return CanSubmitAgreement(request.Actor, request.Target, type, out string rejection) ? resources
            : GameplayActionCommands.Reject(ActionFailure.AgreementRestriction, rejection, cost);
    }

    public bool CanSubmitAgreement(string actor, string target, DiplomaticAgreementType type, out string reason)
    {
        reason = "";
        if (!GameplayActionCommands.CountryExists(actor) || !GameplayActionCommands.CountryExists(target) || actor == target)
        { reason = "Geçerli iki farklı ülke gerekli."; return false; }
        if (IsAtWar(actor, target)) { reason = "Aktif savaştaki ülkeye bu anlaşma sunulamaz."; return false; }
        if (IsAgreementActive(actor, target, type)) { reason = "Anlaşma zaten aktif."; return false; }
        if (!ActiveDiplomaticCountry(actor) || !ActiveDiplomaticCountry(target))
        { reason = "Toprağı kalmayan ülkeyle anlaşma yapılamaz."; return false; }
        if (IsEmbassyClosed(actor, target))
        { reason = "Diplomatik ilişkiler askıda: " + GetEmbassyClosedTurns(actor, target) + " tur."; return false; }
        if (type == DiplomaticAgreementType.Alliance && !CanFormAlliance(actor, target, out reason)) return false;
        if (HasPendingOffer(actor, target, type))
        { reason = "Bu teklif zaten yanıt bekliyor."; return false; }
        DiplomacyPointAction action;
        switch (type)
        {
            case DiplomaticAgreementType.Trade: action = DiplomacyPointAction.Trade; break;
            case DiplomaticAgreementType.MilitaryAccess: action = DiplomacyPointAction.MilitaryAccess; break;
            case DiplomaticAgreementType.NonAggression: action = DiplomacyPointAction.NonAggression; break;
            case DiplomaticAgreementType.Alliance: action = DiplomacyPointAction.Alliance; break;
            default: reason = "Geçersiz anlaşma türü."; return false;
        }
        if (CountryActionPoints.Current?.CanSpendDP(actor, ActionPointRules.DiplomacyDP(action)) != true)
        { reason = "Yeterli diplomasi puanı (DP) yok."; return false; }
        return true;
    }

    public GameplayActionValidation GetAgreementResponsePreview(DiplomaticActionRequest request)
    {
        var submission = EvaluateAction(request);
        if (!submission.Legal) return submission;
        if (request.Kind != DiplomaticActionKind.Trade && request.Kind != DiplomaticActionKind.NonAggression && request.Kind != DiplomaticActionKind.MilitaryAccess && request.Kind != DiplomaticActionKind.Alliance)
            return GameplayActionCommands.Reject(ActionFailure.InvalidUnit, "Bu eylem anlaşma teklifi değil.");
        var type = request.Kind == DiplomaticActionKind.Trade ? DiplomaticAgreementType.Trade
            : request.Kind == DiplomaticActionKind.NonAggression ? DiplomaticAgreementType.NonAggression
            : request.Kind == DiplomaticActionKind.MilitaryAccess ? DiplomaticAgreementType.MilitaryAccess : DiplomaticAgreementType.Alliance;
        return CanMakeAgreement(request.Actor, request.Target, type, out string rejection) ? submission
            : GameplayActionCommands.Reject(ActionFailure.AgreementRejected, rejection, submission.Cost);
    }

    internal bool CanApplyRelationshipAction(string actor, string target, bool improve, out string reason)
    {
        reason = "";
        if (!GameplayActionCommands.CountryExists(actor) || !GameplayActionCommands.CountryExists(target) || actor == target)
        { reason = "Geçerli iki farklı ülke gerekli."; return false; }
        if (improve && IsImprovingRelations(actor, target)) return true;
        if (!ActiveDiplomaticCountry(actor) || !ActiveDiplomaticCountry(target))
        { reason = "Toprağı bulunan iki ülke gerekli."; return false; }
        if (IsAtWar(actor, target)) { reason = "Savaş sırasında ilişki eylemi yapılamaz."; return false; }
        if (improve && IsEmbassyClosed(actor, target))
        { reason = "Diplomatik ilişkiler askıda: " + GetEmbassyClosedTurns(actor, target) + " tur."; return false; }
        if (improve && GetRelationScore(actor, target) >= 100 && GetRelationScore(target, actor) >= 100)
        { reason = "İlişkiler zaten en yüksek düzeyde."; return false; }
        if (_relationshipActionUsage.TryGetValue(new RelationshipKey(actor, target), out var usage)
            && (improve ? usage.improvedTurn : usage.deterioratedTurn) == GetCurrentDiplomacyTurn())
        { reason = "Bu ilişki eylemi aynı hedef için bu tur zaten kullanıldı."; return false; }
        return true;
    }

    internal bool ApplyDiplomaticAction(DiplomaticActionRequest request, out string reason)
    {
        var validation = EvaluateAction(request); reason = validation.Reason;
        if (!validation.Legal) return false;
        if (request.Actor != CountryManager.Instance?.PlayerTag && (request.Kind == DiplomaticActionKind.Trade || request.Kind == DiplomaticActionKind.NonAggression || request.Kind == DiplomaticActionKind.MilitaryAccess || request.Kind == DiplomaticActionKind.Alliance))
        {
            var response = GetAgreementResponsePreview(request);
            if (!response.Legal) { reason = response.Reason; return false; }
        }
        switch (request.Kind)
        {
            case DiplomaticActionKind.ImproveRelations: return TryImproveRelationship(request.Actor, request.Target, out _, out reason);
            case DiplomaticActionKind.DeteriorateRelations: return TryDeteriorateRelationship(request.Actor, request.Target, out _, out reason);
            case DiplomaticActionKind.NonAggression: return MakeNonAggressionPact(request.Actor, request.Target);
            case DiplomaticActionKind.MilitaryAccess: return MakeMilitaryAccessPact(request.Actor, request.Target);
            case DiplomaticActionKind.Alliance: return MakeAlliance(request.Actor, request.Target);
            case DiplomaticActionKind.DeclareWar: return DeclareWar(request.Actor, request.Target);
            case DiplomaticActionKind.Trade: return MakeTradePact(request.Actor, request.Target);
            case DiplomaticActionKind.CancelTrade: return CancelTradePact(request.Actor, request.Target);
            case DiplomaticActionKind.RevokeAccess: return RevokeMilitaryAccess(request.Actor, request.Target);
            case DiplomaticActionKind.LeaveAlliance: return LeaveAlliance(request.Actor, request.Target);
            case DiplomaticActionKind.Ultimatum: return TryIssueUltimatum(request.Actor, request.Target, out reason);
            default: return false;
        }
    }

    internal void CopyAgreementPartners(string actor, System.Collections.Generic.SortedSet<string> destination)
    {
        foreach (var pairs in new[] { _alliances, _militaryAccessPacts, _nonAggressionPacts })
            foreach (string key in pairs) if (TrySplitPairKey(key, out string a, out string b))
            { if (a == actor) destination.Add(b); else if (b == actor) destination.Add(a); }
    }

    internal bool CanImprovementSupportAgreement(string actor, string target, DiplomaticAgreementType type)
    {
        var economy = EconomyManager.Instance; var map = MapManager.Instance;
        if (economy == null || map == null) return false;
        if (IsEmbassyClosed(actor, target) || IsAtWar(actor, target)) return false;
        // One 35-turn campaign at the reference's maximum step is a possibility, not an acceptance guarantee.
        float forward = GetDirectionalRelationScore(actor, target), reverse = GetDirectionalRelationScore(target, actor);
        float ratio = RelationPowerRatio(actor, target);
        float possible = UnityEngine.Mathf.Min(forward + Hegemonya.Diplomacy.AoH2RelationRules.Improve(forward, 1f / UnityEngine.Mathf.Max(.001f, ratio), 120)
                * .9175f * Hegemonya.Diplomacy.AoH2RelationRules.ImprovementTurns,
            reverse + Hegemonya.Diplomacy.AoH2RelationRules.Improve(reverse, ratio, 120) * Hegemonya.Diplomacy.AoH2RelationRules.ImprovementTurns);
        possible = UnityEngine.Mathf.Clamp(possible, -100f, 100f);
        if (possible <= UnityEngine.Mathf.Min(forward, reverse)) return false;
        return EvaluateAgreement(actor, target, type, possible).Accepted;
    }

    // Salt mevcut gerçek uyarı kaydı okunur. Stage 17 talep, cevap veya teslim olgusu uydurmaz.
    internal bool HasResolvedPreparationWarning(string actor, string target, int preparationTurn, int turn)
        => _botUltimatums.TryGetValue(MakeUltimatumKey(actor, target), out var warning) && warning != null
            && warning.attackerTag == actor && warning.defenderTag == target && warning.issuedTurn >= preparationTurn
            && warning.resolveTurn >= warning.issuedTurn + (long)BotDiplomaticTuning.MinimumPreparationTurns
            && turn >= warning.resolveTurn;
    internal bool HasWarReconsiderationCooldown(string actor, string target, int turn)
        => _peaceCooldownUntilTurn.TryGetValue(MakeKey(actor, target), out int until) && turn < until;
}
