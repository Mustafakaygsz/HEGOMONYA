using System;

// Komut yürütümü eşzamanlıdır. Olay abonelerinin aynı tahsilat içinde yeniden
// komut vermesi engellenir; tur orkestrasyonu veya stratejik karar üretmez.
public static class GameplayActionCommands
{
    static bool executing;
    static bool preparingResponse;
    internal static bool IsExecuting => executing;
    internal static GameplayActionValidation Reject(ActionFailure failure, string reason, GameplayActionCost cost = default)
        => new GameplayActionValidation(failure, reason, cost);

    internal static bool CountryExists(string tag) => !string.IsNullOrEmpty(tag)
        && CountryManager.Instance?.countries != null && CountryManager.Instance.countries.ContainsKey(tag);

    internal static GameplayActionValidation Resources(string actor, GameplayActionCost cost,
        int maximum = 0, int range = 0, bool alreadyPaid = false)
    {
        var economy = EconomyManager.Instance;
        var points = CountryActionPoints.Current;
        var available = points?.GetView(actor) ?? default;
        double money = economy?.GetTreasuryExact(actor) ?? 0d;
        ActionFailure failure = ActionFailure.None;
        string reason = "";
        if (!EconomyRules.IsFinite(cost.Money) || !EconomyRules.IsFinite(cost.MaintenanceDelta)
            || !EconomyRules.IsFinite(cost.DeferredMoney) || !EconomyRules.IsFinite(cost.CounterpartyMoney) || float.IsNaN(cost.MovementPoints)
            || float.IsInfinity(cost.MovementPoints) || float.IsNaN(cost.DiplomacyPoints)
            || float.IsInfinity(cost.DiplomacyPoints))
        { failure = ActionFailure.MechanicUnavailable; reason = "Yetkili maliyet verisi geçersiz."; }
        else if (!alreadyPaid && cost.Money > 0 && (economy == null || money < cost.Money))
        { failure = ActionFailure.InsufficientTreasury; reason = "Yeterli altın yok."; }
        else if (!alreadyPaid && cost.MovementPoints > 0 && (points == null || available.HP < cost.MovementPoints))
        { failure = ActionFailure.InsufficientMovementPoints; reason = "Yeterli hareket puanı (HP) yok."; }
        else if (!alreadyPaid && cost.DiplomacyPoints > 0 && (points == null || available.DP < cost.DiplomacyPoints))
        { failure = ActionFailure.InsufficientDiplomacyPoints; reason = "Yeterli diplomasi puanı (DP) yok."; }
        return new GameplayActionValidation(failure, reason, cost, maximum, range, money, available.HP, available.DP);
    }

    public static GameplayActionValidation Evaluate(GameplayActionRequest request)
    {
        if (request == null || !CountryExists(request.Actor)) return Reject(ActionFailure.EntityMissing, "Eylemi yapan ülke bulunamadı.");
        if (request.Actor == CountryManager.Instance?.PlayerTag && NewGameUIManager.Instance?.IsDiplomaticDialogOpen == true)
            return Reject(ActionFailure.PendingOrderConflict, "Önce açık diplomatik teklifi yanıtla.");
        var turn = TurnManager.Instance;
        if (turn != null && (turn.IsTransitioning || turn.IsLoadingGame || turn.HasTurnFailure))
            return Reject(ActionFailure.TurnTransition, "Tur çözülürken, kayıt yüklenirken veya tur hatasından sonra yeni komut verilemez.");
        switch (request)
        {
            case RecruitmentActionRequest recruit: return ArmyManager.Instance != null ? ArmyManager.Instance.EvaluateRecruitment(recruit) : Unavailable();
            case ArmyActionRequest army: return ArmyManager.Instance != null ? ArmyManager.Instance.EvaluateArmyAction(army) : Unavailable();
            case ArmyRouteActionRequest route: return ArmyManager.Instance != null ? ArmyManager.Instance.EvaluateArmyRoute(route) : Unavailable();
            case DisbandActionRequest disband: return ArmyManager.Instance != null ? ArmyManager.Instance.EvaluateDisband(disband) : Unavailable();
            case BuildingActionRequest building: return Build.Instance != null ? Build.Instance.EvaluateAction(building) : Unavailable();
            case InvestmentActionRequest investment: return EconomyManager.Instance != null ? EconomyManager.Instance.EvaluateInvestment(investment) : Unavailable();
            case DiplomaticActionRequest diplomatic: return DiplomacyManager.Instance != null ? DiplomacyManager.Instance.EvaluateAction(diplomatic) : Unavailable();
            case PeaceActionRequest peace: return WarManager.Instance != null ? WarManager.Instance.EvaluatePeaceAction(peace) : Unavailable();
            default: return Unavailable();
        }
    }
    static GameplayActionValidation Unavailable() => Reject(ActionFailure.MechanicUnavailable, "Yetkili oyun işlemi hazır değil.");

    // Beklenen maliyet zorunludur. Çağıran önce Evaluate sonucundaki Cost'u onaylar.
    public static GameplayActionOutcome Execute(GameplayActionRequest request, GameplayActionCost expectedCost)
    {
        if (executing || preparingResponse) return new GameplayActionOutcome(ActionOutcomeKind.Rejected,
            Reject(ActionFailure.ReentrantExecution, "Bir komutun olayları işlenirken yeni komut verilemez."));
        preparingResponse = true;
        var responseOwner = TurnManager.Instance;
        try
        {
            // Salt bot cevap görüntüsü Stage 4 okuması açıkken hazırlanır; arada yield/oyun uygulaması yoktur.
            // İç Execute yeniden giriş kilidi bu hazırlıkta da açıktır. Uygunluk ve maliyet aşağıda yine doğrulanır.
            if (request is DiplomaticActionRequest proposalRequest && proposalRequest.Actor != CountryManager.Instance?.PlayerTag)
                responseOwner?.PrepareBotDiplomaticResponse(request);
            executing = true;
            var validation = Evaluate(request);
            if (!validation.Legal) return new GameplayActionOutcome(ActionOutcomeKind.Rejected, validation);
            if (!validation.Cost.Equals(expectedCost)) return new GameplayActionOutcome(ActionOutcomeKind.Rejected,
                Reject(ActionFailure.StaleQuote, "Maliyet değişti; güncel teklifi yeniden onaylayın.", validation.Cost));
            // Bot orkestrasyonu sınırı; düşük seviye DeclareWar oyuncu/script kurallarına açık kalır.
            if (request is DiplomaticActionRequest declaration && declaration.Kind == DiplomaticActionKind.DeclareWar
                && declaration.Actor != CountryManager.Instance?.PlayerTag
                && TurnManager.Instance?.IsBotDeclarationAuthorized(declaration.Actor, declaration.Target) != true)
                return new GameplayActionOutcome(ActionOutcomeKind.Rejected,
                    Reject(ActionFailure.RequirementUnmet, "Otonom savaş ilanı güncel hazırlık ve ilan kapısını geçmedi.", validation.Cost));
            bool applied = false;
            bool queued = false;
            int? orderId = null;
            string reason = "Yetkili oyun işlemi isteği reddetti.";
            switch (request)
            {
                case RecruitmentActionRequest recruit:
                    var recruitment = ArmyManager.Instance.ApplyRecruitmentAction(recruit);
                    applied = recruitment.Success; queued = true; reason = recruitment.FailureReason; break;
                case ArmyActionRequest army:
                    applied = ArmyManager.Instance.SubmitArmyAction(army, out int id);
                    queued = true; if (applied) orderId = id; break;
                case ArmyRouteActionRequest route:
                    applied = ArmyManager.Instance.SubmitArmyRoute(route, out int routeId);
                    queued = true; if (applied) orderId = routeId; break;
                case DisbandActionRequest disband:
                    applied = ArmyManager.Instance.TryDisbandTroops(disband.ProvinceId, disband.Actor, disband.Quantity, out reason); break;
                case BuildingActionRequest building:
                    applied = building.TargetLevel == 1
                        ? Build.Instance.TryBuild(building.ProvinceId, building.Building, building.Actor, out reason)
                        : Build.Instance.TryUpgrade(building.ProvinceId, building.Building, building.Actor, out reason);
                    queued = true; break;
                case InvestmentActionRequest investment:
                    EconomyManager.Instance.ApplyInvestmentAction(investment); applied = true; break;
                case DiplomaticActionRequest diplomatic:
                    applied = DiplomacyManager.Instance.ApplyDiplomaticAction(diplomatic, out reason);
                    if (applied && (diplomatic.Kind == DiplomaticActionKind.NonAggression || diplomatic.Kind == DiplomaticActionKind.Alliance
                        || diplomatic.Kind == DiplomaticActionKind.MilitaryAccess || diplomatic.Kind == DiplomaticActionKind.Trade))
                    {
                        var type = diplomatic.Kind == DiplomaticActionKind.Trade ? Hegemonya.Diplomacy.DiplomaticAgreementType.Trade
                            : diplomatic.Kind == DiplomaticActionKind.Alliance ? Hegemonya.Diplomacy.DiplomaticAgreementType.Alliance
                            : diplomatic.Kind == DiplomaticActionKind.MilitaryAccess ? Hegemonya.Diplomacy.DiplomaticAgreementType.MilitaryAccess
                            : Hegemonya.Diplomacy.DiplomaticAgreementType.NonAggression;
                        queued = DiplomacyManager.Instance.HasPendingOffer(diplomatic.Actor, diplomatic.Target, type);
                    }
                    break;
                case PeaceActionRequest peace:
                    applied = WarManager.Instance.TrySubmitPeaceTermsForCountry(peace.Actor, peace.GetTerms(), out reason);
                    queued = applied && WarManager.Instance.HasPendingPeaceOffer(peace.GetTerms().firstTag, peace.GetTerms().secondTag);
                    break;
            }
            return new GameplayActionOutcome(applied ? (queued ? ActionOutcomeKind.Queued : ActionOutcomeKind.Applied) : ActionOutcomeKind.Rejected,
                applied ? validation : Reject(request is DiplomaticActionRequest proposal
                    && (proposal.Kind == DiplomaticActionKind.NonAggression || proposal.Kind == DiplomaticActionKind.MilitaryAccess || proposal.Kind == DiplomaticActionKind.Alliance)
                    ? ActionFailure.AgreementRejected : ActionFailure.ResolutionRejected, reason, validation.Cost), orderId);
        }
        finally
        {
            responseOwner?.ClearBotDiplomaticResponse(); executing = false; preparingResponse = false;
            FinanceWorldRevision.ReadChanged();
            responseOwner?.FlushWarReactions();
        }
    }
}
