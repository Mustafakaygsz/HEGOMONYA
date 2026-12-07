using System.Collections.Generic;

public sealed partial class WarManager
{
    internal bool CanPleadForPeace(PeaceConferenceView view)
    {
        if (view == null || IsCountryDefeated(view.payerTag) || !TryGetWar(view.firstTag, view.secondTag, out var war)
            || war.processedTurns < 3) return false;
        var economy = EconomyManager.Instance;
        var map = MapManager.Instance;
        if (economy == null || map == null) return false;
        int owned = economy.GetOwnedProvinces(view.payerTag).Count;
        int lost = GetOccupiedProvinces(view.beneficiaryTag, view.payerTag, map).Count;
        return lost > 0 && lost < owned && (lost * 3 >= owned * 2
            || lost * 2 >= owned && IsCapitalOccupiedBy(view.payerTag, view.beneficiaryTag));
    }

    bool CanContinueAfterPlea(PeaceConferenceView view)
    {
        var economy = EconomyManager.Instance;
        var army = ArmyManager.Instance;
        if (army == null || economy == null) return true;
        long forces = (long)army.GetCountryTroopCount(view.beneficiaryTag, economy)
            + army.GetQueuedTroopCountForCountry(view.beneficiaryTag);
        int losses = view.firstTag == view.beneficiaryTag ? view.firstCasualties : view.secondCasualties;
        // Include paid reinforcements when assessing whether the campaign can continue.
        return forces > 0 && (losses < forces || GetPeaceDesire(view.beneficiaryTag, view.payerTag) < 80);
    }

    public GameplayActionValidation EvaluatePeaceAction(PeaceActionRequest request)
        => EvaluatePeaceAction(request, false);

    GameplayActionValidation EvaluatePeaceAction(PeaceActionRequest request, bool responding)
    {
        var terms = request?.GetTerms();
        if (terms == null || !GameplayActionCommands.CountryExists(terms.firstTag)
            || !GameplayActionCommands.CountryExists(terms.secondTag)
            || (request.Actor != terms.firstTag && request.Actor != terms.secondTag))
            return GameplayActionCommands.Reject(ActionFailure.InvalidAuthority, "Barış isteğini savaşın bir katılımcısı vermeli.");
        RefreshNegotiationPoints(); // Yalnız sürümlü türetilmiş puan önbelleği; savaş/dünya değişmez.
        if (!TryGetPeaceConference(terms.firstTag, terms.secondTag, out var view)
            || terms.startedTurn != view.startedTurn || terms.beneficiaryTag != view.beneficiaryTag)
            return GameplayActionCommands.Reject(ActionFailure.InvalidWarState, "Barış konferansı veya savaş kimliği artık geçerli değil.");
        string player = CountryManager.Instance?.PlayerTag;
        bool playerWar = player == terms.firstTag || player == terms.secondTag;
        bool plea = !playerWar && request.Actor == view.payerTag && CanPleadForPeace(view);
        string authorized = playerWar ? player : plea ? view.payerTag : view.beneficiaryTag;
        if (request.Actor != authorized) return GameplayActionCommands.Reject(ActionFailure.InvalidAuthority, "Bu konferansta şartları sunma yetkisi bu ülkede değil.");
        if (!responding && HasPendingPeaceOffer(terms.firstTag, terms.secondTag))
            return GameplayActionCommands.Reject(ActionFailure.AgreementRestriction, "Barış teklifinin yanıtı gelecek tur beklenecek.");
        if ((responding || request.Actor != player) && !view.ready && !plea)
            return GameplayActionCommands.Reject(ActionFailure.AgreementRestriction, "Karşı ülke barış masasına hazır değil.");
        if (terms.provinceIds == null) return GameplayActionCommands.Reject(ActionFailure.InvalidPeaceDemand, "Toprak talebi listesi geçersiz.");
        var unique = new HashSet<string>();
        foreach (string id in terms.provinceIds)
            if (string.IsNullOrEmpty(id) || !unique.Add(id) || !IsPeaceProvinceEligible(id, view))
                return GameplayActionCommands.Reject(ActionFailure.InvalidPeaceDemand, "Toprak talebi yinelenmiş veya yetkili işgal koşulunu sağlamıyor.");
        int demand = GetPeaceTermsCost(terms, view);
        if (demand > view.budget) return GameplayActionCommands.Reject(ActionFailure.InvalidPeaceDemand, "Müzakere puanı bütçesi yetersiz.");
        if (EconomyManager.Instance == null || DiplomacyManager.Instance == null)
            return GameplayActionCommands.Reject(ActionFailure.MechanicUnavailable, "Barışın oyun bağımlılıkları hazır değil.");
        if (terms.provinceIds.Count > 0 && (CountryManager.Instance == null || CountryManager.Instance.mapManager != MapManager.Instance))
            return GameplayActionCommands.Reject(ActionFailure.MechanicUnavailable, "Vilayet devri için ülke-harita bağlantısı hazır değil.");
        if (terms.reparations && !EconomyManager.Instance.CanTransferPeaceReparations(view.payerTag, view.beneficiaryTag, view.reparationsAmount))
            return GameplayActionCommands.Reject(ActionFailure.InvalidPeaceDemand, "Tazminat aktarımı mevcut finans kurallarına uymuyor.");
        bool negotiated = terms.provinceIds.Count > 0 || terms.reparations || terms.militaryAccess || terms.nonAggression;
        var cost = new GameplayActionCost(diplomacyPoints:
            ActionPointRules.DiplomacyDP(negotiated ? DiplomacyPointAction.PeaceTerms : DiplomacyPointAction.WhitePeace), demandPoints: demand,
            counterpartyMoney: terms.reparations ? view.reparationsAmount : 0d, counterparty: terms.reparations ? view.payerTag : null);
        // Diplomacy points were paid when the proposal was sent.
        return responding ? new GameplayActionValidation(ActionFailure.None, "", cost)
            : GameplayActionCommands.Resources(request.Actor, cost);
    }

    public bool TrySubmitPeaceTermsForCountry(string requester, PeaceTreatyTerms terms, out string reason)
    {
        var request = new PeaceActionRequest(requester, terms);
        terms = request.GetTerms();
        var validation = EvaluatePeaceAction(request);
        reason = validation.Reason;
        if (!validation.Legal) return false;
        if (!TryGetPeaceConference(terms.firstTag, terms.secondTag, out var view)) return false;
        if (requester == CountryManager.Instance?.PlayerTag)
        {
            if (!TryGetWar(terms.firstTag, terms.secondTag, out var war)
                || CountryActionPoints.Current?.TrySpendDP(requester, validation.Cost.DiplomacyPoints) != true) return false;
            war.pendingPeaceOffer = new PeaceOfferSave { requester = requester,
                issuedTurn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 1, terms = terms };
            FinanceWorldRevision.Changed();
            reason = "Barış teklifi gönderildi. Yanıt gelecek tur gelecek.";
            return true;
        }
        if (requester == view.payerTag && CanContinueAfterPlea(view))
        {
            if (CountryActionPoints.Current?.TrySpendDP(requester, validation.Cost.DiplomacyPoints) != true)
            { reason = "Insufficient diplomacy points"; return false; }
            reason = "peace_refused_continue_war";
            return false;
        }
        bool negotiated = terms.provinceIds.Count > 0 || terms.reparations || terms.militaryAccess || terms.nonAggression;
        var diplomacy = DiplomacyManager.Instance;
        if (diplomacy == null || !diplomacy.MakePeace(terms.firstTag, terms.secondTag, terms.provinceIds, view.beneficiaryTag,
            view.payerTag, view.beneficiaryTag, terms.reparations ? view.reparationsAmount : 0f, true, requester, negotiated))
        { reason = "Yetkili barış uygulaması isteği reddetti."; return false; }
        diplomacy.ApplyPeaceTreatyPacts(view.beneficiaryTag, view.payerTag,
            terms.militaryAccess ? view.accessTurns : 0, terms.nonAggression ? view.pactTurns : 0);
        reason = "Barış antlaşması imzalandı.";
        return true;
    }

    [System.Serializable]
    public sealed class PeaceOfferSave
    {
        public string requester;
        public int issuedTurn;
        public PeaceTreatyTerms terms;
        public PeaceOfferSave Copy() => new PeaceOfferSave { requester = requester, issuedTurn = issuedTurn,
            terms = new PeaceActionRequest(requester, terms).GetTerms() };
    }

    public bool IsResolvingPeaceOffer { get; private set; }

    bool TryPrepareMandatoryBotPeace(WarState war, out PeaceTreatyTerms terms, out PeaceConferenceView view)
    {
        terms = null; view = null;
        string player = CountryManager.Instance?.PlayerTag;
        if (war == null || string.IsNullOrEmpty(player) || player == war.firstTag || player == war.secondTag
            || string.IsNullOrEmpty(war.forcedPeaceWinner)) return false;
        string winner = war.forcedPeaceWinner;
        if (winner != war.firstTag && winner != war.secondTag) return false;
        string loser = winner == war.firstTag ? war.secondTag : war.firstTag;
        if (!IsCountryDefeated(loser)
            || !TryGetPeaceConference(war.firstTag, war.secondTag, out view)) return false;

        terms = CreatePeaceTerms(view);
        terms.provinceIds = AutoSelectPeaceProvinces(view, view.budget);
        var request = new PeaceActionRequest(winner, terms);
        return EvaluatePeaceAction(request, true).Legal;
    }

    bool TryApplyMandatoryBotPeace(WarState war, PeaceTreatyTerms terms, PeaceConferenceView view)
    {
        if (war == null || terms == null || view == null || !TryGetWar(war.firstTag, war.secondTag, out var current)
            || current != war || DiplomacyManager.Instance?.IsAtWar(war.firstTag, war.secondTag) != true) return false;
        // Şartlar bu fazın başında doğrulandı. Güncel savaş ve fiilî işgal yine korunmalı.
        foreach (string id in terms.provinceIds) if (!IsPeaceProvinceEligible(id, view)) return false;
        bool previous = IsResolvingPeaceOffer;
        IsResolvingPeaceOffer = true;
        try { return DiplomacyManager.Instance?.ApplyAcceptedPeaceOffer(view.beneficiaryTag, terms, view) == true; }
        finally { IsResolvingPeaceOffer = previous; }
    }

    public bool HasPendingPeaceOffer(string first, string second)
        => TryGetWar(first, second, out var war) && war.pendingPeaceOffer != null;

    internal void ResolveOutgoingPeaceOffers(int completedTurn)
    {
        string player = CountryManager.Instance?.PlayerTag;
        foreach (var war in new List<WarState>(_wars.Values))
        {
            var offer = war.pendingPeaceOffer;
            if (offer == null || offer.requester != player || offer.issuedTurn > completedTurn) continue;
            war.pendingPeaceOffer = null;
            FinanceWorldRevision.Changed();
            var request = new PeaceActionRequest(offer.requester, offer.terms);
            var validation = EvaluatePeaceAction(request, true);
            bool accepted = false;
            bool previous = IsResolvingPeaceOffer;
            IsResolvingPeaceOffer = true;
            try
            {
                if (validation.Legal && TryGetPeaceConference(war.firstTag, war.secondTag, out var view))
                {
                    var diplomacy = DiplomacyManager.Instance;
                    accepted = diplomacy != null && diplomacy.ApplyAcceptedPeaceOffer(offer.requester, offer.terms, view);
                    if (accepted) diplomacy.ApplyPeaceTreatyPacts(view.beneficiaryTag, view.payerTag,
                        offer.terms.militaryAccess ? view.accessTurns : 0, offer.terms.nonAggression ? view.pactTurns : 0);
                }
            }
            finally { IsResolvingPeaceOffer = previous; }
            string opponent = war.firstTag == player ? war.secondTag : war.firstTag;
            string receipt = "peace:" + MakeKey(war.firstTag, war.secondTag) + ":" + war.startedTurn + ":" + offer.issuedTurn;
            GameNotificationPanel.Instance?.ReportOutgoingOfferResult(receipt, GameNotificationKind.Peace,
                opponent, accepted, completedTurn + 1);
        }
    }
}
