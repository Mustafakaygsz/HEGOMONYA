using System;
using System.Collections.Generic;
using Hegemonya.Diplomacy;
using UnityEngine;

public partial class DiplomacyManager
{
    public const int AgreementDuration = 30, OfferLifetime = 10;
    public const int MaximumAllianceMembers = 3, MaximumWarOpponents = 3;
    public const float MinimumAllianceRelation = 95f;
    [Serializable]
    public sealed class AgreementTermSave
    {
        public string actor, target;
        public DiplomaticAgreementType type;
        public int untilTurn;
    }
    [Serializable]
    public sealed class DiplomaticOfferSave
    {
        public long id;
        public string actor, target, enemy;
        public DiplomaticAgreementType type;
        public int issuedTurn, expiresTurn;
        public bool IsCallToArms => !string.IsNullOrEmpty(enemy);
        public DiplomaticOfferSave Copy() => (DiplomaticOfferSave)MemberwiseClone();
    }

    readonly List<AgreementTermSave> agreementTerms = new List<AgreementTermSave>();
    readonly List<DiplomaticOfferSave> pendingOffers = new List<DiplomaticOfferSave>();
    long nextOfferId;
    int lastDiplomaticTurn;
    bool joiningAllianceWar;
    public bool IsResolvingDiplomaticOffer { get; private set; }

    public bool CanDeclareDiplomaticWar(string actor, string target, out string reason)
    {
        reason = "";
        if (actor == target || !ActiveDiplomaticCountry(actor) || !ActiveDiplomaticCountry(target))
        { reason = "Toprağı bulunan iki farklı ülke gerekli."; return false; }
        if (IsAtWar(actor, target)) { reason = "Ülkeler zaten savaşta."; return false; }
        if (IsNonAggressionActive(actor, target)) { reason = "Saldırmazlık antlaşması devam ediyor."; return false; }
        if (IsAllianceActive(actor, target)) { reason = "Müttefike savaş ilan edilemez."; return false; }
        if (IsPeaceCooldownActive(actor, target, GetCurrentDiplomacyTurn()))
        { reason = "Barış sonrası ateşkes süresi devam ediyor."; return false; }
        if (!CanReachWarTarget(actor, target))
        { reason = "Yalnız kara komşusuna veya denizden erişilen ülkeye savaş ilan edilebilir."; return false; }
        if (!FitsAllianceWarLimit(actor, AllianceMembers(target))
            || !FitsAllianceWarLimit(target, AllianceMembers(actor)))
        { reason = "Bir ülke veya ittifak aynı anda en fazla 3 düşman ülkeyle savaşabilir."; return false; }
        return true;
    }

    long warGeographyRevision = -1;
    MapManager warGeographyMap;
    Dictionary<string, List<string>> warLandTargets;
    Dictionary<string, Dictionary<string, int>> warSeaTargets;
    bool CanReachWarTarget(string actor, string target)
    {
        var map = MapManager.Instance;
        if (map == null) return false;
        if (warGeographyMap != map || warGeographyRevision != FinanceWorldRevision.MapValue)
        {
            warGeographyMap = map; warGeographyRevision = FinanceWorldRevision.MapValue;
            warLandTargets = GetLandBorderTargets(map);
            warSeaTargets = BuildMaritimeTargetDegrees(map, int.MaxValue);
        }
        return warLandTargets != null && warLandTargets.TryGetValue(actor, out var land) && land.Contains(target)
            || warSeaTargets != null && warSeaTargets.TryGetValue(actor, out var sea) && sea.ContainsKey(target);
    }

    HashSet<string> AllianceWarOpponents(string actor)
    {
        var members = new HashSet<string>(AllianceMembers(actor), StringComparer.Ordinal);
        var enemies = new HashSet<string>(StringComparer.Ordinal);
        foreach (string pair in _wars)
            if (TrySplitPairKey(pair, out string a, out string b))
            {
                if (members.Contains(a) && !members.Contains(b)) enemies.Add(b);
                if (members.Contains(b) && !members.Contains(a)) enemies.Add(a);
            }
        return enemies;
    }

    public int GetAllianceWarOpponentCount(string actor) => AllianceWarOpponents(actor).Count;

    bool FitsAllianceWarLimit(string actor, IEnumerable<string> additionalEnemies)
    {
        var enemies = AllianceWarOpponents(actor);
        enemies.UnionWith(additionalEnemies);
        enemies.ExceptWith(AllianceMembers(actor));
        return enemies.Count <= MaximumWarOpponents;
    }

    internal bool CanPursueAlliance(string actor, string target)
        => !IsAllianceActive(actor, target) && ActiveDiplomaticCountry(actor) && ActiveDiplomaticCountry(target)
            && !IsAtWar(actor, target) && CanFormAlliance(actor, target, out _, false);

    bool CanFormAlliance(string actor, string target, out string reason, bool requireRelation = true)
    {
        reason = "";
        if (requireRelation && (GetRelationScore(actor, target) < MinimumAllianceRelation || GetRelationScore(target, actor) < MinimumAllianceRelation))
        { reason = "Müttefiklik için karşılıklı en az +95 ilişki gerekli."; return false; }
        var first = AllianceMembers(actor); var second = AllianceMembers(target);
        if (first.Count > 1 && second.Count > 1)
        { reason = "İki farklı müttefik grubu birleşemez."; return false; }
        var combined = new HashSet<string>(first, StringComparer.Ordinal); combined.UnionWith(second);
        if (combined.Count > MaximumAllianceMembers)
        { reason = "Bir müttefik grubunda en fazla 3 ülke olabilir."; return false; }
        foreach (string a in first)
        foreach (string b in second)
            if (requireRelation && (GetRelationScore(a, b) < MinimumAllianceRelation || GetRelationScore(b, a) < MinimumAllianceRelation))
            { reason = "Gruba katılmak için tüm üyelerle karşılıklı en az +95 ilişki gerekli."; return false; }
        var enemies = AllianceWarOpponents(actor); enemies.UnionWith(AllianceWarOpponents(target));
        enemies.ExceptWith(combined);
        if (enemies.Count > MaximumWarOpponents)
        { reason = "İttifakın toplam düşman ülke sayısı 3'ü aşamaz."; return false; }
        if (HasAllianceConflict(actor, target))
        { reason = "Mevcut ittifakın savaşıyla çelişiyor."; return false; }
        return true;
    }

    public bool CanIssueUltimatum(string actor, string target, out string reason)
    {
        if (!CanDeclareDiplomaticWar(actor, target, out reason)) return false;
        if (HasBotUltimatum(actor, target) || HasBotUltimatum(target, actor))
        { reason = "Bu iki ülke arasında ültimatom zaten aktif."; return false; }
        if (GetRelationScore(target, actor) > -10)
        { reason = "Ültimatom için ilişki en fazla -10 olmalı."; return false; }
        return true;
    }

    public bool HasPendingOffer(string actor, string target, DiplomaticAgreementType type)
        => pendingOffers.Exists(p => !p.IsCallToArms && p.type == type && GetCurrentDiplomacyTurn() < p.expiresTurn
            && (p.actor == actor && p.target == target || type != DiplomaticAgreementType.MilitaryAccess
                && p.actor == target && p.target == actor));

    public List<DiplomaticOfferSave> GetIncomingOffers(string target)
    {
        var result = new List<DiplomaticOfferSave>();
        foreach (var offer in pendingOffers)
            if (offer.target == target && IsOfferCurrent(offer)) result.Add(offer.Copy());
        return result;
    }

    bool IsOfferCurrent(DiplomaticOfferSave offer)
        => offer != null && GetCurrentDiplomacyTurn() < offer.expiresTurn && ActiveDiplomaticCountry(offer.actor)
            && ActiveDiplomaticCountry(offer.target) && !IsAtWar(offer.actor, offer.target)
            && (offer.IsCallToArms || !IsEmbassyClosed(offer.actor, offer.target))
            && (!offer.IsCallToArms || IsAtWar(offer.actor, offer.enemy) && !IsAtWar(offer.target, offer.enemy)
                && IsAllianceActive(offer.actor, offer.target));

    bool ActiveDiplomaticCountry(string tag) => GameplayActionCommands.CountryExists(tag)
        && CountryManager.Instance.HasOwnedLandProvinces(tag);

    static DiplomacyPointAction AgreementAction(DiplomaticAgreementType type)
        => type == DiplomaticAgreementType.Trade ? DiplomacyPointAction.Trade
            : type == DiplomaticAgreementType.MilitaryAccess ? DiplomacyPointAction.MilitaryAccess
            : type == DiplomaticAgreementType.NonAggression ? DiplomacyPointAction.NonAggression : DiplomacyPointAction.Alliance;

    static DiplomaticEventType AgreementEvent(DiplomaticAgreementType type)
        => type == DiplomaticAgreementType.Trade ? DiplomaticEventType.TradePactMade
            : type == DiplomaticAgreementType.MilitaryAccess ? DiplomaticEventType.MilitaryAccessGranted
            : type == DiplomaticAgreementType.NonAggression ? DiplomaticEventType.NonAggressionMade : DiplomaticEventType.AllianceMade;

    static GameNotificationKind AgreementNotification(DiplomaticAgreementType type)
        => type == DiplomaticAgreementType.Trade ? GameNotificationKind.Trade
            : type == DiplomaticAgreementType.MilitaryAccess ? GameNotificationKind.MilitaryAccess
            : type == DiplomaticAgreementType.NonAggression ? GameNotificationKind.NonAggression : GameNotificationKind.Alliance;

    bool SubmitAgreementCore(string actor, string target, DiplomaticAgreementType type)
    {
        bool outgoing = actor == CountryManager.Instance?.PlayerTag;
        if (!(outgoing ? CanSubmitAgreement(actor, target, type, out _) : CanMakeAgreement(actor, target, type, out _)))
            return RejectNotification(AgreementEvent(type), actor, target);
        if (!SpendDiplomacyPoints(actor, AgreementAction(type))) return false;
        if (outgoing || target == CountryManager.Instance?.PlayerTag)
        {
            QueueDiplomaticOffer(actor, target, type);
            return true;
        }
        ApplyAgreementCore(actor, target, type);
        return true;
    }

    void ApplyAgreementCore(string actor, string target, DiplomaticAgreementType type)
    {
        string key = MakeKey(actor, target);
        float before = GetRelationScore(actor, target), reverse = GetRelationScore(target, actor);
        switch (type)
        {
            case DiplomaticAgreementType.Trade:
                _tradePacts.Add(key); FinanceWorldRevision.Changed(); OnTradePactsChanged?.Invoke(); break;
            case DiplomaticAgreementType.MilitaryAccess:
                _militaryAccessPacts.Add(key); AddAgreementTerm(actor, target, type); break;
            case DiplomaticAgreementType.NonAggression:
                _nonAggressionPacts.Add(key); AddAgreementTerm(actor, target, type); break;
            case DiplomaticAgreementType.Alliance:
                MergeAlliance(actor, target);
                SetApproachInternal(actor, target, DiplomaticApproach.Friendly);
                SetApproachInternal(target, actor, DiplomaticApproach.Friendly); break;
        }
        _botUltimatums.Remove(MakeUltimatumKey(actor, target));
        _botUltimatums.Remove(MakeUltimatumKey(target, actor));
        // Agreements do not grant an automatic opinion bonus.
        if (type == DiplomaticAgreementType.MilitaryAccess)
        {
            // Asking for passage carries the reference's diplomatic concession cost.
            if (before > 0) ApplyProfileChange(actor, target, -Mathf.Max(before / 9.325f, 1.127f), 0, 0);
            if (reverse > 0) ApplyProfileChange(target, actor, -Mathf.Max(reverse / 9.325f, 1.127f), 0, 0);
        }
        EmitGlobalDiplomaticEvent(AgreementEvent(type), actor, target, .35f, before, reverse);
        RecordStrategicAgreementOutcome(AgreementEvent(type), actor, target, true);
    }

    void AddAgreementTerm(string actor, string target, DiplomaticAgreementType type)
    {
        agreementTerms.RemoveAll(p => p.actor == actor && p.target == target && p.type == type);
        agreementTerms.Add(new AgreementTermSave { actor = actor, target = target, type = type,
            untilTurn = GetCurrentDiplomacyTurn() + AgreementDuration });
    }

    bool HasNormalAgreement(string actor, string target, DiplomaticAgreementType type)
    {
        int turn = GetCurrentDiplomacyTurn();
        return agreementTerms.Exists(p => p.type == type && turn < p.untilTurn &&
            (p.actor == actor && p.target == target || type == DiplomaticAgreementType.NonAggression
                && p.actor == target && p.target == actor));
    }

    public int GetAgreementTurnsRemaining(string actor, string target, DiplomaticAgreementType type)
    {
        int turn = GetCurrentDiplomacyTurn();
        int turns = 0;
        foreach (var term in agreementTerms)
            if (term.type == type && (term.actor == actor && term.target == target
                || type == DiplomaticAgreementType.NonAggression && term.actor == target && term.target == actor))
                turns = Mathf.Max(turns, term.untilTurn - turn);
        foreach (var pact in peaceTreatyPacts)
        {
            bool forward = pact.beneficiaryTag == actor && pact.payerTag == target;
            bool reverse = pact.beneficiaryTag == target && pact.payerTag == actor;
            if (type == DiplomaticAgreementType.MilitaryAccess && forward)
                turns = Mathf.Max(turns, pact.accessUntil - turn);
            else if (type == DiplomaticAgreementType.NonAggression && (forward || reverse))
                turns = Mathf.Max(turns, pact.nonAggressionUntil - turn);
        }
        return turns;
    }

    internal bool CanCancelAgreement(string actor, string target, DiplomaticAgreementType type)
        => actor != target && ActiveDiplomaticCountry(actor) && ActiveDiplomaticCountry(target)
            && (type == DiplomaticAgreementType.Trade ? IsTradePactActive(actor, target)
                : type == DiplomaticAgreementType.Alliance ? IsAllianceActive(actor, target)
                : type == DiplomaticAgreementType.MilitaryAccess && HasNormalAgreement(actor, target, type));

    public bool RevokeMilitaryAccess(string actor, string target)
        => RunDiplomaticMutation(() => CancelAgreementCore(actor, target, DiplomaticAgreementType.MilitaryAccess));

    public bool LeaveAlliance(string actor, string target)
        => RunDiplomaticMutation(() => CancelAgreementCore(actor, target, DiplomaticAgreementType.Alliance));

    bool CancelAgreementCore(string actor, string target, DiplomaticAgreementType type)
    {
        if (!CanCancelAgreement(actor, target, type)) return false;
        if (type == DiplomaticAgreementType.Trade)
        { _tradePacts.Remove(MakeKey(actor, target)); OnTradePactsChanged?.Invoke(); }
        else if (type == DiplomaticAgreementType.MilitaryAccess)
        {
            agreementTerms.RemoveAll(p => p.type == type && p.actor == actor && p.target == target);
            if (!HasNormalAgreement(target, actor, type)) _militaryAccessPacts.Remove(MakeKey(actor, target));
        }
        else
        {
            var partners = AllianceMembers(actor);
            _alliances.RemoveWhere(key => TrySplitPairKey(key, out string a, out string b) && (a == actor || b == actor));
            TroopLabelManager.Instance?.RefreshAllLabels();
            foreach (string partner in partners)
            {
                if (partner == actor) continue;
                ApplyProfileChange(partner, actor, -10, 0, 0);
                ApplyProfileChange(actor, partner, -10, 0, 0);
                EvacuateWithoutAccess(actor, partner);
            }
        }
        EvacuateWithoutAccess(actor, target);
        FinanceWorldRevision.Changed(); OnRelationshipChanged?.Invoke(actor, target);
        return true;
    }

    void EvacuateWithoutAccess(string actor, string target)
    {
        if (!IsAtWar(actor, target)) ArmyManager.Instance?.EvacuateTroopsAfterPeace(actor, target, true);
    }

    List<string> AllianceMembers(string tag)
    {
        var members = new SortedSet<string>(StringComparer.Ordinal) { tag };
        var queue = new Queue<string>(); queue.Enqueue(tag);
        while (queue.Count > 0)
        {
            string member = queue.Dequeue();
            foreach (string key in _alliances)
                if (TrySplitPairKey(key, out string a, out string b))
                {
                    string other = a == member ? b : b == member ? a : null;
                    if (other != null && members.Add(other)) queue.Enqueue(other);
                }
        }
        return new List<string>(members);
    }

    void MergeAlliance(string actor, string target)
    {
        var members = new SortedSet<string>(AllianceMembers(actor), StringComparer.Ordinal);
        members.UnionWith(AllianceMembers(target));
        var ordered = new List<string>(members);
        for (int i = 0; i < ordered.Count; i++)
            for (int j = i + 1; j < ordered.Count; j++) _alliances.Add(MakeKey(ordered[i], ordered[j]));
        TroopLabelManager.Instance?.RefreshAllLabels();
    }

    internal bool HasAllianceConflict(string actor, string target)
    {
        foreach (string member in AllianceMembers(target)) if (IsAtWar(actor, member)) return true;
        foreach (string member in AllianceMembers(actor)) if (IsAtWar(target, member)) return true;
        return false;
    }

    bool HasCommonEnemy(string actor, string target)
    {
        foreach (string key in _wars)
            if (TrySplitPairKey(key, out string a, out string b))
            {
                string enemy = a == actor ? b : b == actor ? a : null;
                if (enemy != null && IsAtWar(target, enemy)) return true;
            }
        return false;
    }

    DiplomaticOfferEvaluation EvaluateAgreement(string actor, string target, DiplomaticAgreementType type, float? relation = null)
    {
        var economy = EconomyManager.Instance; var map = MapManager.Instance;
        var requester = GetCountryDiplomaticMetrics(actor, economy, map);
        var recipient = GetCountryDiplomaticMetrics(target, economy, map);
        return DiplomaticOfferEvaluator.Evaluate(type, requester, recipient, relation ?? GetRelationScore(target, actor),
            GetGeographicProximity(actor, target, requester, recipient, map), GetCountryPersonality(target).AllianceAffinity,
            HasCommonEnemy(actor, target), HasAllianceConflict(actor, target));
    }

    void QueueDiplomaticOffer(string actor, string target, DiplomaticAgreementType type, string enemy = null)
    {
        if (pendingOffers.Exists(p => p.actor == actor && p.target == target && p.type == type && p.enemy == enemy
            && GetCurrentDiplomacyTurn() < p.expiresTurn)) return;
        pendingOffers.Add(new DiplomaticOfferSave { id = ++nextOfferId, actor = actor, target = target, type = type,
            enemy = enemy, issuedTurn = GetCurrentDiplomacyTurn(), expiresTurn = GetCurrentDiplomacyTurn() + OfferLifetime });
        FinanceWorldRevision.Changed(); PublishPendingDiplomaticOffers();
    }

    public void PublishPendingDiplomaticOffers()
    {
        var panel = GameNotificationPanel.Instance;
        if (panel == null) return;
        var offers = GetIncomingOffers(CountryManager.Instance?.PlayerTag);
        var receipts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var offer in offers) receipts.Add("offer:" + offer.id);
        panel.RetainDiplomaticOffers(receipts);
        foreach (var offer in offers)
            panel.ReceiveDiplomaticOffer(offer.id.ToString(), AgreementNotification(offer.type), offer.actor,
                offer.IsCallToArms ? NewGameUIManager.DiplomaticCountryName(offer.actor) + ", "
                    + NewGameUIManager.DiplomaticCountryName(offer.enemy) + " ülkesine karşı savaşa katılmanı istiyor." : null);
    }

    public bool RespondToOffer(long id, bool accept, out string reason)
    {
        string response = "Teklif artık geçerli değil.";
        bool previous = IsResolvingDiplomaticOffer;
        IsResolvingDiplomaticOffer = true;
        bool result;
        try { result = RunDiplomaticMutation(() => {
            var offer = pendingOffers.Find(p => p.id == id && p.target == CountryManager.Instance?.PlayerTag);
            if (offer == null || !IsOfferCurrent(offer)) return false;
            var turn = TurnManager.Instance;
            if (turn != null && (turn.IsTransitioning || turn.IsLoadingGame || turn.HasTurnFailure))
            { response = "Tur işlemi tamamlanınca yanıtlayabilirsin."; return false; }
            if (accept)
            {
                if (offer.IsCallToArms)
                {
                    if (!CanJoinAlliedWar(offer.target, offer.actor, offer.enemy))
                    { response = "Mevcut saldırmazlık veya barış koşulları savaşa katılmayı engelliyor."; return false; }
                    joiningAllianceWar = true;
                    try { if (!DeclareWarCore(offer.target, offer.enemy)) return false; }
                    finally { joiningAllianceWar = false; }
                    ApplyCallToArmsAcceptance(offer.actor, offer.target);
                }
                else
                {
                    if (IsAgreementActive(offer.actor, offer.target, offer.type))
                    { pendingOffers.Remove(offer); return false; }
                    if (HasAllianceConflict(offer.actor, offer.target) || offer.type == DiplomaticAgreementType.Trade
                        && !CanTradeBetween(offer.actor, offer.target, out response)) return false;
                    if (IsEmbassyClosed(offer.actor, offer.target))
                    { response = "Diplomatik ilişkiler askıda."; return false; }
                    if (offer.type == DiplomaticAgreementType.Alliance && !CanFormAlliance(offer.actor, offer.target, out response)) return false;
                    ApplyAgreementCore(offer.actor, offer.target, offer.type);
                }
            }
            else
            {
                RejectNotification(AgreementEvent(offer.type), offer.actor, offer.target);
                if (offer.IsCallToArms)
                {
                    ApplyProfileChange(offer.actor, offer.target, -15, 0, 0);
                    ApplyProfileChange(offer.target, offer.actor, -15, 0, 0);
                }
            }
            pendingOffers.Remove(offer); FinanceWorldRevision.Changed();
            GameNotificationPanel.Instance?.ReportIncomingOfferResult(id.ToString(), AgreementNotification(offer.type), offer.actor, accept,
                offer.IsCallToArms ? NewGameUIManager.DiplomaticCountryName(offer.actor) + " ülkesinin savaşa katılma çağrısı "
                    + (accept ? "kabul edildi." : "reddedildi.") : null);
            response = accept ? "Teklif kabul edildi." : "Teklif reddedildi.";
            return true;
        });
        }
        finally { IsResolvingDiplomaticOffer = previous; }
        reason = response; return result;
    }

    internal void ResolveOutgoingDiplomaticOffers(int completedTurn)
    {
        string player = CountryManager.Instance?.PlayerTag;
        var due = pendingOffers.FindAll(p => p.actor == player && p.target != player && p.issuedTurn <= completedTurn);
        foreach (var offer in due)
        {
            bool accepted = false;
            bool resolved = false;
            bool previous = IsResolvingDiplomaticOffer;
            IsResolvingDiplomaticOffer = true;
            try
            {
                resolved = RunDiplomaticMutation(() => {
                    if (!pendingOffers.Remove(offer)) return false;
                    FinanceWorldRevision.Changed();
                    accepted = IsOfferCurrent(offer) && CanAcceptSubmittedAgreement(offer.actor, offer.target, offer.type, out _);
                    if (accepted) ApplyAgreementCore(offer.actor, offer.target, offer.type);
                    else RejectNotification(AgreementEvent(offer.type), offer.actor, offer.target);
                    return true;
                });
            }
            finally { IsResolvingDiplomaticOffer = previous; }
            if (resolved) GameNotificationPanel.Instance?.ReportOutgoingOfferResult(offer.id.ToString(), AgreementNotification(offer.type),
                offer.target, accepted, completedTurn + 1);
        }
    }

    bool CanJoinAlliedWar(string ally, string caller, string enemy)
        => ActiveDiplomaticCountry(ally) && ActiveDiplomaticCountry(enemy) && ally != enemy
            && IsAllianceActive(ally, caller) && !IsAllianceActive(ally, enemy) && !IsAtWar(ally, enemy)
            && CanDeclareDiplomaticWar(ally, enemy, out _);

    void CallAlliesToWar(string actor, string target)
    {
        if (joiningAllianceWar) return;
        // Resolve the original sides once. A helper joining does not recursively start unrelated wars.
        foreach (var side in new[] { new[] { actor, target }, new[] { target, actor } })
        foreach (string ally in AllianceMembers(side[0]))
        {
            if (ally == side[0] || !CanJoinAlliedWar(ally, side[0], side[1])) continue;
            if (ally == CountryManager.Instance?.PlayerTag)
            { QueueDiplomaticOffer(side[0], ally, DiplomaticAgreementType.Alliance, side[1]); continue; }
            if (GetRelationScore(ally, side[0]) < 0 || GetCountryPersonality(ally).Loyalty < .25f) continue;
            joiningAllianceWar = true;
            try { if (DeclareWarCore(ally, side[1])) ApplyCallToArmsAcceptance(side[0], ally); }
            finally { joiningAllianceWar = false; }
        }
    }

    void ApplyCallToArmsAcceptance(string caller, string ally)
    {
        ApplyProfileChange(caller, ally, 10f, 0, 0);
        ApplyProfileChange(ally, caller, 10f, 0, 0);
    }

    void RemoveDiplomaticPairState(string a, string b)
    {
        agreementTerms.RemoveAll(p => MakeKey(p.actor, p.target) == MakeKey(a, b));
        pendingOffers.RemoveAll(p => MakeKey(p.actor, p.target) == MakeKey(a, b));
    }

    internal void CancelPreparationWarning(string actor, string target, int preparationTurn)
    {
        string key = MakeUltimatumKey(actor, target);
        if (_botUltimatums.TryGetValue(key, out var warning) && warning != null && warning.issuedTurn >= preparationTurn)
        { _botUltimatums.Remove(key); FinanceWorldRevision.ReadChanged(); }
    }

    void ProcessAgreementExpiry(int turn)
    {
        var expiredAccess = new HashSet<string>();
        foreach (var term in agreementTerms)
        {
            if (term.untilTurn > turn) continue;
            string key = MakeKey(term.actor, term.target);
            if (term.type == DiplomaticAgreementType.MilitaryAccess) expiredAccess.Add(key);
            if (term.type == DiplomaticAgreementType.NonAggression)
            {
                if (!agreementTerms.Exists(p => p.type == term.type && p.untilTurn > turn
                    && MakeKey(p.actor, p.target) == key)) _nonAggressionPacts.Remove(key);
            }
            else if (!agreementTerms.Exists(p => p.type == term.type && p.untilTurn > turn
                && MakeKey(p.actor, p.target) == key)) _militaryAccessPacts.Remove(key);
        }
        bool changed = agreementTerms.RemoveAll(p => p.untilTurn <= turn) > 0;
        changed |= pendingOffers.RemoveAll(p => !IsOfferCurrent(p)) > 0;
        foreach (string key in expiredAccess)
            if (TrySplitPairKey(key, out string actor, out string target)) EvacuateWithoutAccess(actor, target);
        if (changed) FinanceWorldRevision.Changed();
        PublishPendingDiplomaticOffers();
    }

    void ExportAgreementState(DiplomacySnapshot snapshot)
    {
        snapshot.diplomacyRulesVersion = RelationRulesVersion; snapshot.lastDiplomaticTurn = lastDiplomaticTurn;
        snapshot.nextOfferId = nextOfferId;
        foreach (var term in agreementTerms) snapshot.agreementTerms.Add(new AgreementTermSave {
            actor = term.actor, target = term.target, type = term.type, untilTurn = term.untilTurn });
        foreach (var offer in pendingOffers) if (IsOfferCurrent(offer)) snapshot.pendingOffers.Add(offer.Copy());
    }

    void ImportAgreementState(DiplomacySnapshot snapshot)
    {
        agreementTerms.Clear(); pendingOffers.Clear(); nextOfferId = 0; lastDiplomaticTurn = 0;
        if (snapshot == null) return;
        NormalizeDiplomaticPairs(_wars, false);
        foreach (var pairs in new[] { _tradePacts, _militaryAccessPacts, _nonAggressionPacts, _alliances })
            NormalizeDiplomaticPairs(pairs, true);
        NormalizeAllianceSize();
        lastDiplomaticTurn = Mathf.Min(snapshot.lastDiplomaticTurn, GetCurrentDiplomacyTurn());
        nextOfferId = Math.Max(0, snapshot.nextOfferId);
        if (snapshot.diplomacyRulesVersion == 0)
        {
            // Old military access was mutual. Preserve both directions during migration.
            foreach (string key in _militaryAccessPacts)
                if (TrySplitPairKey(key, out string a, out string b))
                { AddAgreementTerm(a, b, DiplomaticAgreementType.MilitaryAccess); AddAgreementTerm(b, a, DiplomaticAgreementType.MilitaryAccess); }
            foreach (string key in _nonAggressionPacts)
                if (TrySplitPairKey(key, out string a, out string b)) AddAgreementTerm(a, b, DiplomaticAgreementType.NonAggression);
            foreach (var item in _relationships)
            {
                var profile = item.Value;
                profile.trust = Mathf.Clamp(profile.trust - profile.grievance - GetWarHistoryGrievance(item.Key.FromTag, item.Key.ToTag)
                    - profile.threat * .4f, -100, 100);
                profile.friendly = profile.trust > AoH2RelationRules.FriendlyEnter;
            }
        }
        else if (snapshot.agreementTerms != null)
            foreach (var term in snapshot.agreementTerms)
                if (term != null && term.actor != term.target && ActiveDiplomaticCountry(term.actor) && ActiveDiplomaticCountry(term.target)
                    && !IsAtWar(term.actor, term.target)
                    && (term.type == DiplomaticAgreementType.MilitaryAccess || term.type == DiplomaticAgreementType.NonAggression))
                    agreementTerms.Add(new AgreementTermSave { actor = term.actor, target = term.target, type = term.type, untilTurn = term.untilTurn });
        if (snapshot.pendingOffers != null)
        {
            var ids = new HashSet<long>();
            foreach (var offer in snapshot.pendingOffers)
                if (offer != null && offer.actor != offer.target && offer.id > 0 && ids.Add(offer.id) && Enum.IsDefined(typeof(DiplomaticAgreementType), offer.type)
                    && IsOfferCurrent(offer))
                { pendingOffers.Add(offer.Copy()); nextOfferId = Math.Max(nextOfferId, offer.id); }
        }
        ProcessAgreementExpiry(GetCurrentDiplomacyTurn());
        _militaryAccessPacts.RemoveWhere(key => !agreementTerms.Exists(p => p.type == DiplomaticAgreementType.MilitaryAccess && MakeKey(p.actor, p.target) == key));
        _nonAggressionPacts.RemoveWhere(key => !agreementTerms.Exists(p => p.type == DiplomaticAgreementType.NonAggression && MakeKey(p.actor, p.target) == key));
    }

    void NormalizeDiplomaticPairs(HashSet<string> pairs, bool peaceful)
    {
        var saved = new List<string>(pairs); pairs.Clear();
        foreach (string key in saved)
            if (TrySplitPairKey(key, out string a, out string b) && a != b && ActiveDiplomaticCountry(a)
                && ActiveDiplomaticCountry(b) && (!peaceful || !IsAtWar(a, b))) pairs.Add(MakeKey(a, b));
    }

    void NormalizeAllianceSize()
    {
        var pairs = new List<string>(_alliances); pairs.Sort(StringComparer.Ordinal);
        _alliances.Clear();
        foreach (string pair in pairs)
        {
            if (!TrySplitPairKey(pair, out string a, out string b) || IsAllianceActive(a, b)) continue;
            var first = AllianceMembers(a); var second = AllianceMembers(b);
            if (first.Contains(b)) { _alliances.Add(pair); continue; }
            if (first.Count > 1 && second.Count > 1 || first.Count + second.Count > MaximumAllianceMembers) continue;
            _alliances.Add(pair);
        }
    }
}
