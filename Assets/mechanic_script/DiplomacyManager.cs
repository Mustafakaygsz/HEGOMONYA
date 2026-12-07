using System;
using System.Collections.Generic;
using Hegemonya.Diplomacy;
using UnityEngine;

public partial class DiplomacyManager : MonoBehaviour
{
    const int PeaceCooldownTurns = 24;
    const int MaxMaritimeHopsForWar = 4;
    const int MaritimeTargetRefreshIntervalTurns = 5;

    public static DiplomacyManager Instance { get; private set; }

    public enum DiplomaticApproach
    {
        Hostile,
        Wary,
        Moderate,
        Friendly
    }

    public enum DiplomaticEventType
    {
        WarDeclared,
        PeaceMade,
        TradePactMade,
        MilitaryAccessGranted,
        NonAggressionMade,
        AllianceMade
    }

    [Serializable]
    public struct DiplomaticEvent
    {
        public DiplomaticEventType type;
        public string actorTag;
        public string targetTag;
        public float severity;
        public int turn;
    }

    [Serializable]
    public class RelationshipProfileSnapshot
    {
        public string fromTag;
        public string toTag;
        public float trust;
        public float grievance;
        public float threat;
        public DiplomaticApproach approach;
        public int lastUpdatedTurn;
        public bool friendly;
    }

    [Serializable]
    public class PeaceCooldownSnapshot
    {
        public string pairKey;
        public int untilTurn;
    }

    [Serializable]
    public class WarHistorySnapshot
    {
        public string pairKey;
        public int declarationCount;
    }

    [Serializable]
    public class RelationshipActionUsageSnapshot
    {
        public string fromTag;
        public string toTag;
        public int improvedTurn = -1;
        public int deterioratedTurn = -1;
    }

    [Serializable]
    public class BotUltimatumSnapshot
    {
        public string attackerTag;
        public string defenderTag;
        public bool isOverseas;
        public int issuedTurn;
        public int resolveTurn;
        public float urgency;
    }

    private class RelationshipProfile
    {
        public float trust;
        public float grievance;
        public float threat;
        public DiplomaticApproach approach = DiplomaticApproach.Moderate;
        public int lastUpdatedTurn = 1;
        public int maintenanceGroup;
        public bool friendly;
    }

    private readonly HashSet<string> _wars = new HashSet<string>();
    // Asama 4: Deniz gecisinde istisna olarak kullanilacak ticari anlasmalar
    private readonly HashSet<string> _tradePacts = new HashSet<string>();
    // Asama 6 altyapisi: askeri gecis anlasmasi
    private readonly HashSet<string> _militaryAccessPacts = new HashSet<string>();
    // Asama 6: saldirmazlik pakti
    private readonly HashSet<string> _nonAggressionPacts = new HashSet<string>();
    // Asama 6: ittifak
    private readonly HashSet<string> _alliances = new HashSet<string>();
    // Iliskiler yonludur: A'nin B'ye bakisi, B'nin A'ya bakisindan farkli olabilir.
    private readonly Dictionary<RelationshipKey, RelationshipProfile> _relationships = new Dictionary<RelationshipKey, RelationshipProfile>();
    private class RelationshipActionUsage
    {
        public int improvedTurn = -1;
        public int deterioratedTurn = -1;
    }
    private readonly Dictionary<RelationshipKey, RelationshipActionUsage> _relationshipActionUsage =
        new Dictionary<RelationshipKey, RelationshipActionUsage>();
    private readonly Dictionary<string, int> _peaceCooldownUntilTurn = new Dictionary<string, int>();
    // Tekrarlanan savaslar kalici kin biriktirir; aktif savasin tur sayisiyla sisirilmez.
    private readonly Dictionary<string, int> _warDeclarationCounts = new Dictionary<string, int>();
    // Savas karari ile fiili savas arasindaki hazirlik donemi. Anahtar yonludur;
    // saldiran ve savunan ayni ikili iliskide farkli stratejik roldedir.
    private readonly Dictionary<string, BotUltimatumSnapshot> _botUltimatums = new Dictionary<string, BotUltimatumSnapshot>();
    private Dictionary<string, Dictionary<string, int>> _maritimeTargetDegrees = new Dictionary<string, Dictionary<string, int>>();
    private int _maritimeTargetDegreesTurn = -1;
    private readonly HashSet<string> _landBorderDirectionsScratch = new HashSet<string>();
    private readonly Dictionary<string, int> _activeWarCountsScratch = new Dictionary<string, int>();
    
    [Serializable]
    public class DiplomacySnapshot
    {
        public int networkVersion;
        public int diplomacyRulesVersion, lastDiplomaticTurn;
        public long nextOfferId;
        public List<AgreementTermSave> agreementTerms = new List<AgreementTermSave>();
        public List<DiplomaticOfferSave> pendingOffers = new List<DiplomaticOfferSave>();
        public int scenarioId;
        public int scenarioSeed;
        public List<string> wars = new List<string>();
        public List<string> tradePacts = new List<string>();
        public List<string> militaryAccessPacts = new List<string>();
        public List<string> nonAggressionPacts = new List<string>();
        public List<string> alliances = new List<string>();
        public List<RelationshipProfileSnapshot> relationshipProfiles = new List<RelationshipProfileSnapshot>();
        public List<RelationImprovementSave> relationImprovements = new List<RelationImprovementSave>();
        public List<ClosedEmbassySave> closedEmbassies = new List<ClosedEmbassySave>();
        public List<PeaceCooldownSnapshot> peaceCooldowns = new List<PeaceCooldownSnapshot>();
        public List<WarHistorySnapshot> warHistory = new List<WarHistorySnapshot>();
        public List<RelationshipActionUsageSnapshot> relationshipActionUsage = new List<RelationshipActionUsageSnapshot>();
        public List<BotUltimatumSnapshot> botUltimatums = new List<BotUltimatumSnapshot>();
        public List<MilitaryBudgetSnapshot> militaryBudgets = new List<MilitaryBudgetSnapshot>();
        public int lastPolarizationTurn;
        // Eski kayitlarla uyumluluk icin tutulur. Yeni kayitlar relationshipProfiles kullanir.
        public List<string> relationKeys = new List<string>();
        public List<int> relationValues = new List<int>();
    }

    public static event Action<string, string> OnWarDeclared;
    public static event Action<string, string> OnPeaceMade;
    public static event Action<string, string> OnRelationshipChanged;
    public static event Action<DiplomaticEvent> OnGlobalDiplomaticEvent;
    public static event Action OnTradePactsChanged;
    public static event Action<DiplomaticEventType, string, string> OnDiplomaticRequestRejected;
    public static event Action<string, string> OnUltimatumIssued;

    bool RejectNotification(DiplomaticEventType type, string actor, string target)
    {
        RecordStrategicAgreementOutcome(type, actor, target, false);
        if (!string.IsNullOrEmpty(actor) && !string.IsNullOrEmpty(target) && actor != target)
            OnDiplomaticRequestRejected?.Invoke(type, actor, target);
        return false;
    }

    // Gorsel tuketiciler tum diplomasi snapshot'ini kopyalamadan paktlari okuyabilir.
    public void CopyTradePactKeys(List<string> destination)
    {
        destination.Clear();
        destination.AddRange(_tradePacts);
        destination.Sort(StringComparer.Ordinal);
    }

    public bool CancelTradePact(string a, string b)
        => RunDiplomaticMutation(() => CancelAgreementCore(a, b, DiplomaticAgreementType.Trade));

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
        InitializeNewGameScenario();
    }

    static string MakeKey(string a, string b)
    {
        return string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a;
    }

    static int GetCurrentDiplomacyTurn()
    {
        return TurnManager.Instance != null ? Mathf.Max(1, TurnManager.Instance.CurrentTurn) : 1;
    }

    void AdvanceProfileToCurrentTurn(RelationshipProfile profile)
    {
        if (profile == null) return;

        int currentTurn = GetCurrentDiplomacyTurn();
        int elapsedTurns = Mathf.Max(0, currentTurn - profile.lastUpdatedTurn);
        if (elapsedTurns == 0) return;

        // Sinir gerilimi bir tur sonra tamamen unutulmamalidir. Yavas bozunum,
        // yeni olaylar olmadiginda diplomatik hafizayi yine de zamanla temizler.
        profile.trust = AoH2RelationRules.Normalize(profile.trust,
            AoH2RelationRules.MaintenanceSteps(profile.lastUpdatedTurn, currentTurn, profile.maintenanceGroup));
        profile.friendly = AoH2RelationRules.Friendly(profile.trust, profile.friendly);
        profile.grievance = Mathf.MoveTowards(profile.grievance, 0f, 0.12f * elapsedTurns);
        profile.threat = Mathf.MoveTowards(profile.threat, 0f, 0.18f * elapsedTurns);
        profile.lastUpdatedTurn = currentTurn;
    }

    static bool TrySplitPairKey(string key, out string a, out string b)
    {
        a = "";
        b = "";
        int separator = string.IsNullOrEmpty(key) ? -1 : key.IndexOf('|');
        if (separator <= 0 || separator >= key.Length - 1) return false;
        a = key.Substring(0, separator);
        b = key.Substring(separator + 1);
        return true;
    }

    void ApplyProfileChange(string fromTag, string toTag, float trustDelta, float grievanceDelta, float threatDelta)
    {
        if (string.IsNullOrEmpty(fromTag) || string.IsNullOrEmpty(toTag) || fromTag == toTag) return;

        RelationshipProfile profile = GetOrCreateRelationship(fromTag, toTag);
        AdvanceProfileToCurrentTurn(profile);
        profile.trust = AoH2RelationRules.ClampOpinion(profile.trust + trustDelta);
        profile.friendly = AoH2RelationRules.Friendly(profile.trust, profile.friendly);
        profile.grievance = Mathf.Clamp(profile.grievance + grievanceDelta, 0f, 100f);
        profile.threat = Mathf.Clamp(profile.threat + threatDelta, 0f, 100f);
        FinanceWorldRevision.Changed(); OnRelationshipChanged?.Invoke(fromTag, toTag);
    }

    void SetApproachInternal(string fromTag, string toTag, DiplomaticApproach approach)
    {
        RelationshipProfile profile = GetOrCreateRelationship(fromTag, toTag);
        AdvanceProfileToCurrentTurn(profile);
        if (profile.approach == approach) return;
        profile.approach = approach;
        FinanceWorldRevision.Changed(); OnRelationshipChanged?.Invoke(fromTag, toTag);
    }

    void EmitGlobalDiplomaticEvent(
        DiplomaticEventType type,
        string actorTag,
        string targetTag,
        float severity,
        float? actorToTargetBefore = null,
        float? targetToActorBefore = null)
    {
        CountryManager countryManager = CountryManager.Instance;
        if (countryManager == null || countryManager.countries == null) return;

        float clampedSeverity = Mathf.Clamp(severity, 0.1f, 5f);
        // The reference package omits Game.declareWar's caller coefficient. Reuse the existing event severity at a single 30-point scale.
        if (type == DiplomaticEventType.WarDeclared)
            ApplyAoH2WorldReaction(actorTag, targetTag, Mathf.RoundToInt(30f * clampedSeverity));

        OnGlobalDiplomaticEvent?.Invoke(new DiplomaticEvent
        {
            type = type,
            actorTag = actorTag,
            targetTag = targetTag,
            severity = clampedSeverity,
            turn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 0
        });
    }

    public bool IsAtWar(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        if (a == b) return false;
        return _wars.Contains(MakeKey(a, b));
    }

    public bool IsCountryAtWar(string countryTag)
    {
        if (string.IsNullOrEmpty(countryTag)) return false;
        foreach (string warKey in _wars)
        {
            if (!TrySplitPairKey(warKey, out string firstTag, out string secondTag)) continue;
            if (firstTag == countryTag || secondTag == countryTag) return true;
        }
        return false;
    }

    // Mevcut gerçek savaş kümesini okur; bütün ülke çiftlerini sorgulamaz, politika çalıştırmaz.
    internal void CopyActiveWarOpponents(string countryTag, List<string> destination)
    {
        destination.Clear();
        foreach (string key in _wars)
        {
            if (!TrySplitPairKey(key, out string first, out string second)) continue;
            if (first == countryTag) destination.Add(second);
            else if (second == countryTag) destination.Add(first);
        }
        destination.Sort(StringComparer.Ordinal);
    }

    public bool CanBotInitiateOffensiveWar(string attackerTag, string defenderTag, out string reason)
    {
        bool allowed = TurnManager.Instance?.IsBotDeclarationAuthorized(attackerTag, defenderTag) == true;
        reason = allowed ? "" : "Otonom ilan yalnız etkin hazırlık kapısında verilebilir.";
        return allowed;
    }

    public bool DeclareWar(string attackerTag, string defenderTag) => RunDiplomaticMutation(() => DeclareWarCore(attackerTag, defenderTag));

    bool DeclareWarCore(string attackerTag, string defenderTag)
    {
        if (string.IsNullOrEmpty(attackerTag) || string.IsNullOrEmpty(defenderTag)) return false;
        if (attackerTag == defenderTag) return false;
        if (!CanDeclareDiplomaticWar(attackerTag, defenderTag, out _)) return false;
        string key = MakeKey(attackerTag, defenderTag);
        if (_wars.Contains(key)) return false;

        float attackerBefore = GetRelationScore(attackerTag, defenderTag);
        float defenderBefore = GetRelationScore(defenderTag, attackerTag);
        // Savas ilaninda tum is birligi anlasmalari otomatik bozulur.
        if (_nonAggressionPacts.Contains(key)) _nonAggressionPacts.Remove(key);
        if (_alliances.Contains(key)) _alliances.Remove(key);
        if (_tradePacts.Remove(key)) { FinanceWorldRevision.Changed(); OnTradePactsChanged?.Invoke(); }
        if (_militaryAccessPacts.Contains(key)) _militaryAccessPacts.Remove(key);
        RemoveDiplomaticPairState(attackerTag, defenderTag);
        _wars.Add(key); FinanceWorldRevision.Changed();
        int declarationCount = RecordWarDeclaration(key);
        // Kalici kin GetWarHistoryGrievance tarafinda okunur. Buradaki deger yalnizca
        // yeni savas ilaninin anlik diplomatik sokudur; ikisini ust uste bindirmeyiz.
        float warGrievance = 8f;
        SetApproachInternal(attackerTag, defenderTag, DiplomaticApproach.Hostile);
        SetApproachInternal(defenderTag, attackerTag, DiplomaticApproach.Hostile);
        ApplyProfileChange(attackerTag, defenderTag, -30f, warGrievance, +10f);
        ApplyProfileChange(defenderTag, attackerTag, -45f, warGrievance, +35f);
        SetWarDeclarationRelation(attackerTag, defenderTag);
        SetWarDeclarationRelation(defenderTag, attackerTag);
        EmitGlobalDiplomaticEvent(DiplomaticEventType.WarDeclared, attackerTag, defenderTag, 1f, attackerBefore, defenderBefore);
        relationImprovements.Remove(new RelationshipKey(attackerTag, defenderTag));
        relationImprovements.Remove(new RelationshipKey(defenderTag, attackerTag));
        _botUltimatums.Remove(MakeUltimatumKey(attackerTag, defenderTag));
        _botUltimatums.Remove(MakeUltimatumKey(defenderTag, attackerTag));
        if (SoundEffectManager.IsLocalPlayer(attackerTag) || SoundEffectManager.IsLocalPlayer(defenderTag) || (NewGameUIManager.Instance != null && NewGameUIManager.Instance.IsSpectatorMode))
            SoundEffectManager.Play(SoundEffectManager.Effect.WarDeclared);
        OnWarDeclared?.Invoke(attackerTag, defenderTag);
        TurnManager.Instance?.QueueWarReaction(defenderTag);
        CallAlliesToWar(attackerTag, defenderTag);
        return true;
    }

    void SetWarDeclarationRelation(string fromTag, string toTag)
    {
        RelationshipProfile profile = GetOrCreateRelationship(fromTag, toTag);
        AdvanceProfileToCurrentTurn(profile);
        profile.trust = -100f;
        profile.friendly = false;
        FinanceWorldRevision.Changed(); OnRelationshipChanged?.Invoke(fromTag, toTag);
    }

    int RecordWarDeclaration(string pairKey)
    {
        int count = _warDeclarationCounts.TryGetValue(pairKey, out int existing) ? existing + 1 : 1;
        _warDeclarationCounts[pairKey] = count;
        return count;
    }

    float GetWarHistoryGrievance(string firstTag, string secondTag)
    {
        if (string.IsNullOrEmpty(firstTag) || string.IsNullOrEmpty(secondTag) || firstTag == secondTag)
            return 0f;

        int declarations = _warDeclarationCounts.TryGetValue(MakeKey(firstTag, secondTag), out int count) ? count : 0;
        if (declarations <= 0) return 0f;

        // Ilk savas 5 kalici kin birakir; tekrar eden savaslar bu hafizayi
        // arttirir ancak iliskiyi sonsuza kadar -100'e kilitlemez.
        return Mathf.Clamp(5f + ((declarations - 1) * 10f), 0f, 60f);
    }

    public bool MakePeace(string a, string b)
    {
        // Legacy HUD/API calls must not bypass the same readiness rule as the table.
        if (WarManager.Instance != null && WarManager.Instance.TryGetPeaceConference(a, b, out var conference)
            && !conference.ready) return false;
        return MakePeace(a, b, null, null, null, null, 0f);
    }

    public bool MakePeace(string a, string b, List<string> provincesToAnnex, string annexToTag,
        string indemnityPayerTag, string indemnityReceiverTag, float indemnityAmount, bool allowTreatyDebt = false, string requesterTag = null, bool negotiatedTerms = false)
    {
        return RunDiplomaticMutation(() => MakePeaceCore(a, b, provincesToAnnex, annexToTag,
            indemnityPayerTag, indemnityReceiverTag, indemnityAmount, allowTreatyDebt, requesterTag, negotiatedTerms));
    }

    internal bool ApplyAcceptedPeaceOffer(string requester, PeaceTreatyTerms terms, PeaceConferenceView view)
    {
        if (WarManager.Instance?.IsResolvingPeaceOffer != true || terms?.provinceIds == null || view == null) return false;
        bool negotiated = terms.provinceIds.Count > 0 || terms.reparations || terms.militaryAccess || terms.nonAggression;
        return RunDiplomaticMutation(() => MakePeaceCore(terms.firstTag, terms.secondTag, terms.provinceIds,
            view.beneficiaryTag, view.payerTag, view.beneficiaryTag, terms.reparations ? view.reparationsAmount : 0f,
            true, requester, negotiated, true));
    }

    bool MakePeaceCore(string a, string b, List<string> provincesToAnnex, string annexToTag,
        string indemnityPayerTag, string indemnityReceiverTag, float indemnityAmount, bool allowTreatyDebt = false, string requesterTag = null, bool negotiatedTerms = false, bool diplomacyPaid = false)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a == b) return false;

        string key = MakeKey(a, b);
        if (!_wars.Contains(key)) return false;

        bool hasTerritoryTerms = provincesToAnnex != null && provincesToAnnex.Count > 0;
        if (hasTerritoryTerms && (string.IsNullOrEmpty(annexToTag) || (annexToTag != a && annexToTag != b)))
            return false;
        if (float.IsNaN(indemnityAmount) || float.IsInfinity(indemnityAmount) || indemnityAmount < 0f)
            return false;

        bool hasIndemnityTerms = indemnityAmount > 0f;
        EconomyManager economy = EconomyManager.Instance;
        if (hasIndemnityTerms &&
            (string.IsNullOrEmpty(indemnityPayerTag) || string.IsNullOrEmpty(indemnityReceiverTag) ||
             indemnityPayerTag == indemnityReceiverTag ||
             (indemnityPayerTag != a && indemnityPayerTag != b) ||
             (indemnityReceiverTag != a && indemnityReceiverTag != b) || economy == null ||
             (!allowTreatyDebt && economy.GetTreasury(indemnityPayerTag) < indemnityAmount) ||
             (allowTreatyDebt && !economy.CanTransferPeaceReparations(indemnityPayerTag, indemnityReceiverTag, indemnityAmount))))
            return false;

        CountryManager countries = CountryManager.Instance;
        if (hasTerritoryTerms && countries == null) return false;

        string payer = string.IsNullOrEmpty(requesterTag) ? a : requesterTag;
        if (payer != a && payer != b) return false;
        var peaceAction = negotiatedTerms || hasTerritoryTerms || hasIndemnityTerms
            ? DiplomacyPointAction.PeaceTerms : DiplomacyPointAction.WhitePeace;
        if (!diplomacyPaid && !SpendDiplomacyPoints(payer, peaceAction)) return false;
        float aBefore = GetRelationScore(a, b);
        float bBefore = GetRelationScore(b, a);
        WarManager warManager = WarManager.Instance;
        if (!hasTerritoryTerms && !hasIndemnityTerms && warManager != null && warManager.ShouldUseWhitePeace(a, b))
        {
            warManager.RestoreOccupiedCoreProvincesForWhitePeace(a, b);
        }
        if (!_wars.Remove(key)) return false;

        // Tazminatı ilhaklardan önce aktar: son vilayetin devri eski devletin
        // hazine bakiyesini sıfırlayabilir.
        if (hasIndemnityTerms)
        {
            if (allowTreatyDebt) economy.TransferPeaceReparations(indemnityPayerTag, indemnityReceiverTag, indemnityAmount);
            else economy.TransferTreasury(indemnityPayerTag, indemnityReceiverTag, indemnityAmount);
        }

        if (hasTerritoryTerms)
        {
            foreach (string provinceId in provincesToAnnex)
                if (!string.IsNullOrEmpty(provinceId))
                    countries.AnnexProvince(provinceId, annexToTag);
        }

        // Her iki tarafın da ilhak edilmeyen işgal altındaki vilayetlerini
        // barış imzalanınca anayasal sahibine geri döndür.
        if (warManager != null)
            warManager.RestoreUnannexedOccupation(a, b);

        // Baris savas dusmanligini tamamen silmez; kin ve tehdit sadece kismen azalir.
        bool bothCountriesRemain = countries == null ||
                                   (countries.HasOwnedLandProvinces(a) && countries.HasOwnedLandProvinces(b));
        if (bothCountriesRemain)
        {
            SetApproachInternal(a, b, DiplomaticApproach.Wary);
            SetApproachInternal(b, a, DiplomaticApproach.Wary);
            ApplyProfileChange(a, b, +12f, -10f, -8f);
            ApplyProfileChange(b, a, +12f, -10f, -8f);
        }
        // Aynı ateşkes kuralı HUD, bot ve düşük seviyeli ilan API'sinde geçerlidir.
        int recoveryTurns = AgreementDuration;
        _peaceCooldownUntilTurn[key] = GetCurrentDiplomacyTurn() + recoveryTurns;
        if (SoundEffectManager.IsLocalPlayer(a) || SoundEffectManager.IsLocalPlayer(b))
            SoundEffectManager.Play(SoundEffectManager.Effect.PeaceSigned);
        EmitGlobalDiplomaticEvent(DiplomaticEventType.PeaceMade, a, b, 0.8f, aBefore, bBefore);
        OnPeaceMade?.Invoke(a, b);
        return true;
    }

    // Zorunlu baris konferansi, sabit diplomatik bekleme suresini burada
    // tek noktadan yazar; snapshot mevcut alanla otomatik saklanir.
    public void SetForcedTruce(string a, string b, int turns)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a == b) return;
        _peaceCooldownUntilTurn[MakeKey(a, b)] = GetCurrentDiplomacyTurn() + Mathf.Clamp(turns, 30, 50);
    }

    public void ResolveCountryElimination(string countryTag)
    {
        agreementTerms.RemoveAll(p => p.actor == countryTag || p.target == countryTag);
        pendingOffers.RemoveAll(p => p.actor == countryTag || p.target == countryTag || p.enemy == countryTag);
        if (string.IsNullOrEmpty(countryTag)) return;

        RemoveCountryRelationActivities(countryTag);

        List<string> warsToClose = new List<string>();
        foreach (string key in _wars)
        {
            if (!TrySplitPairKey(key, out string firstTag, out string secondTag)) continue;
            if (firstTag == countryTag || secondTag == countryTag)
                warsToClose.Add(key);
        }

        foreach (string key in warsToClose)
        {
            if (!TrySplitPairKey(key, out string firstTag, out string secondTag)) continue;
            _wars.Remove(key);
            OnPeaceMade?.Invoke(firstTag, secondTag);
        }

        RemoveCountryFromPacts(_tradePacts, countryTag);
        FinanceWorldRevision.Changed(); OnTradePactsChanged?.Invoke();
        RemoveCountryFromPacts(_militaryAccessPacts, countryTag);
        RemoveCountryFromPacts(_nonAggressionPacts, countryTag);
        RemoveCountryFromPacts(_alliances, countryTag);

        List<RelationshipKey> profilesToRemove = new List<RelationshipKey>();
        foreach (RelationshipKey key in _relationships.Keys)
        {
            if (key.FromTag == countryTag || key.ToTag == countryTag)
                profilesToRemove.Add(key);
        }
        foreach (RelationshipKey key in profilesToRemove)
            _relationships.Remove(key);

        List<string> cooldownsToRemove = new List<string>();
        foreach (string key in _peaceCooldownUntilTurn.Keys)
        {
            if (TrySplitPairKey(key, out string firstTag, out string secondTag) &&
                (firstTag == countryTag || secondTag == countryTag))
                cooldownsToRemove.Add(key);
        }
        foreach (string key in cooldownsToRemove)
            _peaceCooldownUntilTurn.Remove(key);

        List<string> ultimatumsToRemove = new List<string>();
        foreach (KeyValuePair<string, BotUltimatumSnapshot> entry in _botUltimatums)
        {
            BotUltimatumSnapshot ultimatum = entry.Value;
            if (ultimatum != null && (ultimatum.attackerTag == countryTag || ultimatum.defenderTag == countryTag))
                ultimatumsToRemove.Add(entry.Key);
        }
        foreach (string key in ultimatumsToRemove)
            _botUltimatums.Remove(key);
    }

    static void RemoveCountryFromPacts(HashSet<string> pactKeys, string countryTag)
    {
        List<string> keysToRemove = new List<string>();
        foreach (string key in pactKeys)
        {
            if (TrySplitPairKey(key, out string firstTag, out string secondTag) &&
                (firstTag == countryTag || secondTag == countryTag))
                keysToRemove.Add(key);
        }
        foreach (string key in keysToRemove)
            pactKeys.Remove(key);
    }

    /// <summary>
    /// Iki ulke arasinda ticari anlasma olusturur.
    /// Simdilik deniz gecis izni icin kullaniliyor.
    /// </summary>
    public bool MakeTradePact(string a, string b) => RunDiplomaticMutation(() => MakeTradePactCore(a, b));

    bool MakeTradePactCore(string a, string b)
    {
        return SubmitAgreementCore(a, b, DiplomaticAgreementType.Trade);
    }

    public bool IsTradePactActive(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        if (a == b) return true;
        return _tradePacts.Contains(MakeKey(a, b));
    }

    public bool MakeMilitaryAccessPact(string a, string b) => RunDiplomaticMutation(() => MakeMilitaryAccessPactCore(a, b));

    bool MakeMilitaryAccessPactCore(string a, string b)
    {
        return SubmitAgreementCore(a, b, DiplomaticAgreementType.MilitaryAccess);
    }

    public bool IsMilitaryAccessActive(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        if (a == b) return true;
        if (IsAtWar(a, b)) return false;
        return IsAllianceActive(a, b) || HasNormalAgreement(a, b, DiplomaticAgreementType.MilitaryAccess) || HasPeaceMilitaryAccess(a, b);
    }

    public bool MakeNonAggressionPact(string a, string b) => RunDiplomaticMutation(() => MakeNonAggressionPactCore(a, b));

    bool MakeNonAggressionPactCore(string a, string b)
    {
        return SubmitAgreementCore(a, b, DiplomaticAgreementType.NonAggression);
    }

    public bool IsNonAggressionActive(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a == b) return false;
        return HasNormalAgreement(a, b, DiplomaticAgreementType.NonAggression) || HasPeaceNonAggression(a, b);
    }

    public bool MakeAlliance(string a, string b) => RunDiplomaticMutation(() => MakeAllianceCore(a, b));

    bool MakeAllianceCore(string a, string b)
    {
        return SubmitAgreementCore(a, b, DiplomaticAgreementType.Alliance);
    }

    public bool IsAllianceActive(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a == b) return false;
        return _alliances.Contains(MakeKey(a, b));
    }

    public bool CanMakeAgreement(string requesterTag, string targetTag, DiplomaticAgreementType type, out string reason)
    {
        if (!CanSubmitAgreement(requesterTag, targetTag, type, out reason)) return false;
        return CanAcceptSubmittedAgreement(requesterTag, targetTag, type, out reason);
    }

    bool CanAcceptSubmittedAgreement(string requesterTag, string targetTag, DiplomaticAgreementType type, out string reason)
    {
        reason = "";
        if (!ActiveDiplomaticCountry(requesterTag) || !ActiveDiplomaticCountry(targetTag)
            || IsAtWar(requesterTag, targetTag) || IsAgreementActive(requesterTag, targetTag, type)) return false;
        if (IsEmbassyClosed(requesterTag, targetTag))
        { reason = "Diplomatik ilişkiler askıda."; return false; }
        if (type == DiplomaticAgreementType.Alliance && !CanFormAlliance(requesterTag, targetTag, out reason)) return false;
        if (EconomyManager.Instance == null || MapManager.Instance == null)
        { reason = "Ülke ve harita verileri hazır değil."; return false; }
        if (HasAllianceConflict(requesterTag, targetTag))
        { reason = "Teklif mevcut ittifakın savaşıyla çelişiyor."; return false; }
        if (type == DiplomaticAgreementType.Trade)
        {
            if (GetRelationScore(requesterTag, targetTag) < 10 || GetRelationScore(targetTag, requesterTag) < 10)
            { reason = "Ticaret için iki yönlü ilişki en az +10 olmalı."; return false; }
            if (!CanTradeBetween(requesterTag, targetTag, out reason)) return false;
        }
        // Human recipients decide explicitly; the sender cannot accept on their behalf.
        if (targetTag == CountryManager.Instance?.PlayerTag) return true;
        var evaluation = EvaluateAgreement(requesterTag, targetTag, type);
        reason = evaluation.RejectionReason;
        if (!evaluation.Accepted) return false;
        if (type != DiplomaticAgreementType.Trade && TurnManager.Instance != null
            && !TurnManager.Instance.EvaluateBotAgreement(requesterTag, targetTag, type, out _))
        { reason = "Ülke bu hedefe karşı savaş hazırlıyor."; return false; }
        return true;
    }

    void RecordStrategicAgreementOutcome(DiplomaticEventType type, string actor, string target, bool applied)
    {
        if (string.IsNullOrEmpty(actor) || string.IsNullOrEmpty(target) || actor == target
            || target == CountryManager.Instance?.PlayerTag || TurnManager.Instance == null) return;
        DiplomaticAgreementType agreement;
        switch (type)
        {
            case DiplomaticEventType.NonAggressionMade: agreement = DiplomaticAgreementType.NonAggression; break;
            case DiplomaticEventType.MilitaryAccessGranted: agreement = DiplomaticAgreementType.MilitaryAccess; break;
            case DiplomaticEventType.AllianceMade: agreement = DiplomaticAgreementType.Alliance; break;
            default: return;
        }
        TurnManager.Instance.RecordBotAgreement(actor, target, agreement, applied);
    }

    bool IsAgreementActive(string a, string b, DiplomaticAgreementType type)
    {
        switch (type)
        {
            case DiplomaticAgreementType.Trade: return IsTradePactActive(a, b);
            case DiplomaticAgreementType.MilitaryAccess: return IsMilitaryAccessActive(a, b);
            case DiplomaticAgreementType.NonAggression: return IsNonAggressionActive(a, b);
            case DiplomaticAgreementType.Alliance: return IsAllianceActive(a, b);
            default: return false;
        }
    }

    DiplomaticCountryMetrics GetCountryDiplomaticMetrics(string tag, EconomyManager economyManager, MapManager mapManager)
    {
        List<string> provinceIds = economyManager.GetOwnedProvinces(tag);
        Vector2 centerSum = Vector2.zero;
        int provinceCount = 0;
        int battleWins = 0;
        for (int i = 0; i < provinceIds.Count; i++)
        {
            ProvinceData province = mapManager.GetProvince(provinceIds[i]);
            if (province == null || !province.IsLand) continue;

            provinceCount++;
            centerSum += new Vector2(province.cx, province.cy);
            ProvinceRuntimeData runtime = economyManager.GetProvince(province.id);
            if (runtime != null) battleWins += runtime.BattleWins;
        }

        bool hasCenter = provinceCount > 0;
        Vector2 center = hasCenter ? centerSum / provinceCount : Vector2.zero;
        return new DiplomaticCountryMetrics(
            provinceCount,
            economyManager.GetTotalEconomy(tag),
            economyManager.GetTotalPopulation(tag),
            economyManager.GetTotalTroops(tag),
            battleWins,
            GetActiveWarCount(tag),
            economyManager.GetMilitaryTechLevel(tag),
            center.x,
            center.y,
            hasCenter);
    }

    int GetActiveWarCount(string tag)
    {
        int count = 0;
        foreach (string key in _wars)
        {
            if (TrySplitPairKey(key, out string a, out string b) && (a == tag || b == tag))
                count++;
        }
        return count;
    }

    float GetGeographicProximity(string a, string b, DiplomaticCountryMetrics aMetrics, DiplomaticCountryMetrics bMetrics, MapManager mapManager)
    {
        if (ShareLandBorder(a, b, mapManager)) return 1f;
        if (!aMetrics.HasCenter || !bMetrics.HasCenter) return 0f;

        float centerDistance = Vector2.Distance(
            new Vector2(aMetrics.CenterX, aMetrics.CenterY),
            new Vector2(bMetrics.CenterX, bMetrics.CenterY));
        return Mathf.Clamp01(1f - (centerDistance / 0.75f));
    }

    static bool ShareLandBorder(string a, string b, MapManager mapManager)
    {
        EconomyManager economy = EconomyManager.Instance;
        if (economy == null) return false;
        foreach (string provinceId in economy.GetOwnedProvinces(a))
        {
            ProvinceData province = mapManager.GetProvince(provinceId);
            if (province == null || !province.IsLand || province.OwnerTag != a) continue;
            for (int i = 0; i < province.neighbors.Count; i++)
            {
                ProvinceData neighbor = mapManager.GetProvince(province.neighbors[i]);
                if (neighbor != null && neighbor.IsLand && neighbor.OwnerTag == b)
                    return true;
            }
        }
        return false;
    }

    public bool CanTradeBetween(string requesterTag, string targetTag, out string reason)
    {
        reason = "";
        if (string.IsNullOrEmpty(requesterTag) || string.IsNullOrEmpty(targetTag) || requesterTag == targetTag)
        { reason = "Geçerli iki farklı ülke gerekli."; return false; }
        MapManager map = MapManager.Instance;
        CountryManager countries = CountryManager.Instance;
        if (map == null || countries == null)
        {
            reason = "Harita veya ulke verileri henuz hazir degil.";
            return false;
        }

        // Dogrudan kara komsulugu her zaman yeterlidir; bu durumda gorsel rota
        // da denize sapmadan iki ulkenin kara sinirini kullanir.
        if (ShareLandBorderFromMap(requesterTag, targetTag, map)) return true;

        string start = countries.GetCapitalProvinceId(requesterTag);
        string goal = countries.GetCapitalProvinceId(targetTag);
        bool landReachable = HasLandPath(map, start, goal);
        bool seaReachable = HasSeaPath(map, requesterTag, targetTag);
        if (landReachable || seaReachable) return true;

        reason = "Bu iki ulke arasinda kara veya deniz uzerinden ulasilabilir bir ticaret yolu yok.";
        return false;
    }

    static bool ShareLandBorderFromMap(string a, string b, MapManager map)
    {
        if (map == null || string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a == b) return false;
        foreach (ProvinceData province in map.GetAllProvinces())
        {
            if (province == null || !province.IsLand || province.OwnerTag != a || province.neighbors == null) continue;
            foreach (string neighborId in province.neighbors)
            {
                ProvinceData neighbor = map.GetProvince(neighborId);
                if (neighbor != null && neighbor.IsLand && neighbor.OwnerTag == b) return true;
            }
        }
        return false;
    }

    static bool HasLandPath(MapManager map, string start, string goal)
    {
        if (map == null || string.IsNullOrEmpty(start) || string.IsNullOrEmpty(goal)) return false;
        ProvinceData source = map.GetProvince(start), target = map.GetProvince(goal);
        if (source == null || target == null || !source.IsLand || !target.IsLand) return false;
        var visited = new HashSet<string> { start };
        var queue = new Queue<string>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            ProvinceData current = map.GetProvince(queue.Dequeue());
            if (current == null || current.neighbors == null) continue;
            foreach (string neighborId in current.neighbors)
            {
                if (neighborId == goal) return true;
                if (!visited.Add(neighborId)) continue;
                ProvinceData neighbor = map.GetProvince(neighborId);
                if (neighbor != null && neighbor.IsLand) queue.Enqueue(neighborId);
            }
        }
        return false;
    }

    static bool HasSeaPath(MapManager map, string ownerA, string ownerB)
    {
        if (map == null || string.IsNullOrEmpty(ownerA) || string.IsNullOrEmpty(ownerB)) return false;
        var starts = new HashSet<string>();
        var goals = new HashSet<string>();
        foreach (ProvinceData province in map.GetAllProvinces())
        {
            if (province == null || !province.IsLand || province.neighbors == null) continue;
            bool isA = province.OwnerTag == ownerA, isB = province.OwnerTag == ownerB;
            if (!isA && !isB) continue;
            foreach (string neighborId in province.neighbors)
            {
                ProvinceData neighbor = map.GetProvince(neighborId);
                if (neighbor == null || !neighbor.IsSea) continue;
                if (isA) starts.Add(neighbor.id);
                if (isB) goals.Add(neighbor.id);
            }
        }
        if (starts.Count == 0 || goals.Count == 0) return false;
        var visited = new HashSet<string>(starts);
        var queue = new Queue<string>(starts);
        while (queue.Count > 0)
        {
            string id = queue.Dequeue();
            if (goals.Contains(id)) return true;
            ProvinceData current = map.GetProvince(id);
            if (current == null || current.neighbors == null) continue;
            foreach (string neighborId in current.neighbors)
            {
                if (!visited.Add(neighborId)) continue;
                ProvinceData neighbor = map.GetProvince(neighborId);
                if (neighbor != null && neighbor.IsSea) queue.Enqueue(neighborId);
            }
        }
        return false;
    }

    public int GetRelation(string a, string b)
    {
        return Mathf.RoundToInt(GetRelationScore(a, b));
    }

    public float GetRelationScore(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a == b) return 0f;
        return GetDirectionalRelationScore(a, b);
    }

    float GetDirectionalRelationScore(string a, string b)
    {
        GetRelationshipValues(a, b, out float opinion, out _, out _, out _);
        return Mathf.Clamp(opinion, -100f, 100f);
    }

    public bool TryImproveRelationship(string fromTag, string toTag, out int delta, out string failureReason)
    {
        return TryApplyPlayerRelationshipAction(fromTag, toTag, true, out delta, out failureReason);
    }

    public bool TryDeteriorateRelationship(string fromTag, string toTag, out int delta, out string failureReason)
    {
        return TryApplyPlayerRelationshipAction(fromTag, toTag, false, out delta, out failureReason);
    }

    bool TryApplyPlayerRelationshipAction(
        string fromTag,
        string toTag,
        bool improve,
        out int delta,
        out string failureReason)
    {
        delta = 0; failureReason = "Diplomasi eylemi işleniyor.";
        if (diplomaticActionInProgress) return false;
        diplomaticActionInProgress = true;
        try { return TryApplyRelationshipActionCore(fromTag, toTag, improve, out delta, out failureReason); }
        finally { diplomaticActionInProgress = false; }
    }

    bool TryApplyRelationshipActionCore(
        string fromTag, string toTag, bool improve, out int delta, out string failureReason)
    {
        delta = 0; failureReason = "";
        if (!CanApplyRelationshipAction(fromTag, toTag, improve, out failureReason)) return false;
        var key = new RelationshipKey(fromTag, toTag);
        if (improve && IsImprovingRelations(fromTag, toTag))
        { relationImprovements.Remove(key); FinanceWorldRevision.ReadChanged(); return true; }
        if (!SpendDiplomacyPoints(fromTag, improve ? DiplomacyPointAction.ImproveRelations : DiplomacyPointAction.DeteriorateRelations))
        { failureReason = "Yeterli diplomasi puanı (DP) yok."; return false; }
        if (!_relationshipActionUsage.TryGetValue(key, out var usage)) _relationshipActionUsage[key] = usage = new RelationshipActionUsage();
        int turn = GetCurrentDiplomacyTurn();
        float before = GetRelationScore(fromTag, toTag);
        if (improve)
        {
            relationImprovements[key] = new RelationImprovementSave { actor = fromTag, target = toTag, startedTurn = turn,
                untilTurn = (int)Math.Min(int.MaxValue, (long)turn + AoH2RelationRules.ImprovementTurns), processedTurn = turn };
            ApplyRelationImprovement(fromTag, toTag);
            usage.improvedTurn = turn;
        }
        else
        {
            float change = AoH2RelationRules.Decrease(GetRelationScore(toTag, fromTag), RelationRoll(fromTag, toTag, "relation_insult", 27));
            SuspendDiplomaticRelations(fromTag, toTag);
            ApplyProfileChange(fromTag, toTag, change, 0, 0);
            ApplyProfileChange(toTag, fromTag, change * .415f, 0, 0);
            int modifier = (int)Math.Min(30f, GetRelationScore(fromTag, toTag) + 100f) / 3;
            ApplyAoH2WorldReaction(fromTag, toTag, modifier);
            usage.deterioratedTurn = turn;
        }
        // Legacy API reports whole points; the authoritative profile retains fractional changes.
        delta = Mathf.RoundToInt(GetRelationScore(fromTag, toTag) - before);
        return true;
    }


    public void AdjustRelation(string a, string b, int delta)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a == b) return;
        // Eski cagrilarin simetrik davranisini korur; yeni kod yonlu API'leri kullanmali.
        ApplyProfileChange(a, b, delta, 0f, 0f);
        ApplyProfileChange(b, a, delta, 0f, 0f);
    }

    public DiplomaticApproach GetApproach(string fromTag, string toTag)
    {
        if (string.IsNullOrEmpty(fromTag) || string.IsNullOrEmpty(toTag) || fromTag == toTag)
            return DiplomaticApproach.Moderate;
        GetRelationshipValues(fromTag, toTag, out _, out _, out _, out DiplomaticApproach approach);
        return approach;
    }

    public void SetApproach(string fromTag, string toTag, DiplomaticApproach approach)
    {
        if (string.IsNullOrEmpty(fromTag) || string.IsNullOrEmpty(toTag) || fromTag == toTag) return;
        SetApproachInternal(fromTag, toTag, approach);
    }

    public float GetTrust(string fromTag, string toTag)
    {
        if (string.IsNullOrEmpty(fromTag) || string.IsNullOrEmpty(toTag) || fromTag == toTag) return 0f;
        GetRelationshipValues(fromTag, toTag, out float trust, out _, out _, out _);
        return trust;
    }

    public float GetGrievance(string fromTag, string toTag)
    {
        if (string.IsNullOrEmpty(fromTag) || string.IsNullOrEmpty(toTag) || fromTag == toTag) return 0f;
        GetRelationshipValues(fromTag, toTag, out _, out float grievance, out _, out _);
        return Mathf.Clamp(grievance + GetWarHistoryGrievance(fromTag, toTag), 0f, 100f);
    }

    public float GetThreat(string fromTag, string toTag)
    {
        if (string.IsNullOrEmpty(fromTag) || string.IsNullOrEmpty(toTag) || fromTag == toTag) return 0f;
        GetRelationshipValues(fromTag, toTag, out _, out _, out float threat, out _);
        return threat;
    }

    public void ProcessTurn(int completedTurn)
    {
        if (completedTurn <= lastDiplomaticTurn) return;
        lastDiplomaticTurn = completedTurn;
        ProcessAgreementExpiry(GetCurrentDiplomacyTurn());
        // Profile normalization is projected on demand; paid relation campaigns advance here.
        ProcessRelationImprovements(completedTurn);
        ResolvePlayerUltimatums(completedTurn);
    }

    Dictionary<string, List<string>> GetLandBorderTargets(MapManager mapManager, HashSet<string> directions = null)
    {
        Dictionary<string, HashSet<string>> targetSets = new Dictionary<string, HashSet<string>>();
        Dictionary<string, List<string>> result = new Dictionary<string, List<string>>();
        if (directions != null) directions.Clear();
        if (mapManager == null) return result;

        foreach (ProvinceData province in mapManager.GetAllProvinces())
        {
            if (province == null || !province.IsLand || string.IsNullOrEmpty(province.OwnerTag) || province.neighbors == null)
                continue;

            foreach (string neighborId in province.neighbors)
            {
                ProvinceData neighbor = mapManager.GetProvince(neighborId);
                if (neighbor == null || !neighbor.IsLand || string.IsNullOrEmpty(neighbor.OwnerTag) || neighbor.OwnerTag == province.OwnerTag)
                    continue;

                if (!targetSets.TryGetValue(province.OwnerTag, out HashSet<string> targets))
                {
                    targets = new HashSet<string>();
                    targetSets[province.OwnerTag] = targets;
                }
                targets.Add(neighbor.OwnerTag);
                if (directions != null)
                {
                    directions.Add(MakeDirectionKey(province.OwnerTag, neighbor.OwnerTag));
                    directions.Add(MakeDirectionKey(neighbor.OwnerTag, province.OwnerTag));
                }
            }
        }

        foreach (var entry in targetSets)
        {
            result[entry.Key] = new List<string>(entry.Value);
        }
        return result;
    }

    Dictionary<string, Dictionary<string, int>> GetMaritimeTargetDegrees(MapManager mapManager)
    {
        int currentTurn = GetCurrentDiplomacyTurn();
        if (_maritimeTargetDegreesTurn >= 0 &&
            currentTurn >= _maritimeTargetDegreesTurn &&
            currentTurn - _maritimeTargetDegreesTurn < MaritimeTargetRefreshIntervalTurns)
            return _maritimeTargetDegrees;

        _maritimeTargetDegrees = BuildMaritimeTargetDegrees(mapManager);
        _maritimeTargetDegreesTurn = currentTurn;
        return _maritimeTargetDegrees;
    }

    static Dictionary<string, Dictionary<string, int>> BuildMaritimeTargetDegrees(MapManager mapManager, int maximumHops = MaxMaritimeHopsForWar)
    {
        Dictionary<string, Dictionary<string, int>> result = new Dictionary<string, Dictionary<string, int>>();
        if (mapManager == null) return result;

        AdjacencyManager adjacency = AdjacencyManager.Instance;
        Dictionary<string, HashSet<string>> coastalSeaZones = new Dictionary<string, HashSet<string>>();
        foreach (ProvinceData province in mapManager.GetAllProvinces())
        {
            if (province == null || !province.IsLand || string.IsNullOrEmpty(province.OwnerTag)) continue;

            IReadOnlyList<string> neighbours = GetProvinceNeighbours(adjacency, province);
            for (int index = 0; index < neighbours.Count; index++)
            {
                ProvinceData neighbour = mapManager.GetProvince(neighbours[index]);
                if (neighbour == null || !neighbour.IsSea) continue;

                if (!coastalSeaZones.TryGetValue(province.OwnerTag, out HashSet<string> seaZones))
                {
                    seaZones = new HashSet<string>();
                    coastalSeaZones[province.OwnerTag] = seaZones;
                }
                seaZones.Add(neighbour.id);
            }
        }

        foreach (var coastalEntry in coastalSeaZones)
        {
            string attackerTag = coastalEntry.Key;
            Dictionary<string, int> targets = new Dictionary<string, int>();
            Dictionary<string, int> seaDepths = new Dictionary<string, int>();
            Queue<string> frontier = new Queue<string>();

            foreach (string seaId in coastalEntry.Value)
            {
                seaDepths[seaId] = 1;
                frontier.Enqueue(seaId);
            }

            while (frontier.Count > 0)
            {
                string seaId = frontier.Dequeue();
                int seaHops = seaDepths[seaId];
                ProvinceData seaProvince = mapManager.GetProvince(seaId);
                if (seaProvince == null || !seaProvince.IsSea) continue;

                IReadOnlyList<string> neighbours = GetProvinceNeighbours(adjacency, seaProvince);
                for (int index = 0; index < neighbours.Count; index++)
                {
                    ProvinceData neighbour = mapManager.GetProvince(neighbours[index]);
                    if (neighbour == null) continue;

                    if (neighbour.IsSea)
                    {
                        int nextHops = seaHops + 1;
                        if (nextHops > maximumHops || seaDepths.ContainsKey(neighbour.id)) continue;

                        seaDepths[neighbour.id] = nextHops;
                        frontier.Enqueue(neighbour.id);
                        continue;
                    }

                    if (!neighbour.IsLand || string.IsNullOrEmpty(neighbour.OwnerTag) || neighbour.OwnerTag == attackerTag)
                        continue;

                    if (!targets.TryGetValue(neighbour.OwnerTag, out int knownHops) || seaHops < knownHops)
                        targets[neighbour.OwnerTag] = seaHops;
                }
            }

            if (targets.Count > 0)
                result[attackerTag] = targets;
        }

        return result;
    }

    static IReadOnlyList<string> GetProvinceNeighbours(AdjacencyManager adjacency, ProvinceData province)
    {
        if (province == null) return Array.Empty<string>();
        return adjacency != null ? adjacency.GetAllNeighborsReadOnly(province.id)
            : (province.neighbors != null ? (IReadOnlyList<string>)province.neighbors : Array.Empty<string>());
    }

    bool IsPeaceCooldownActive(string firstTag, string secondTag, int currentTurn)
    {
        string key = MakeKey(firstTag, secondTag);
        if (!_peaceCooldownUntilTurn.TryGetValue(key, out int untilTurn)) return false;
        if (untilTurn > currentTurn) return true;

        _peaceCooldownUntilTurn.Remove(key);
        return false;
    }

    static string MakeUltimatumKey(string attackerTag, string defenderTag)
    {
        return attackerTag + ">" + defenderTag;
    }

    public bool HasBotUltimatum(string attackerTag, string defenderTag)
    {
        return _botUltimatums.ContainsKey(MakeUltimatumKey(attackerTag, defenderTag));
    }

    public bool IsCountryPreparingForWar(string countryTag)
    {
        if (string.IsNullOrEmpty(countryTag)) return false;

        foreach (BotUltimatumSnapshot ultimatum in _botUltimatums.Values)
        {
            if (ultimatum != null && (ultimatum.attackerTag == countryTag || ultimatum.defenderTag == countryTag))
                return true;
        }
        return false;
    }

    public bool TryGetBotUltimatumForCountry(string countryTag, out BotUltimatumSnapshot result)
    {
        result = null;
        if (string.IsNullOrEmpty(countryTag)) return false;

        foreach (BotUltimatumSnapshot ultimatum in _botUltimatums.Values)
        {
            if (ultimatum == null || (ultimatum.attackerTag != countryTag && ultimatum.defenderTag != countryTag))
                continue;
            result = ultimatum;
            return true;
        }
        return false;
    }

    public List<BotUltimatumSnapshot> GetBotUltimatumSnapshots()
    {
        List<BotUltimatumSnapshot> snapshots = new List<BotUltimatumSnapshot>(_botUltimatums.Count);
        foreach (BotUltimatumSnapshot ultimatum in _botUltimatums.Values)
        {
            if (ultimatum == null) continue;
            snapshots.Add(new BotUltimatumSnapshot
            {
                attackerTag = ultimatum.attackerTag,
                defenderTag = ultimatum.defenderTag,
                isOverseas = ultimatum.isOverseas,
                issuedTurn = ultimatum.issuedTurn,
                resolveTurn = ultimatum.resolveTurn,
                urgency = ultimatum.urgency
            });
        }
        return snapshots;
    }

    bool SpendDiplomacyPoints(string requester, DiplomacyPointAction action) =>
        CountryActionPoints.Current?.TrySpendDP(requester, ActionPointRules.DiplomacyDP(action)) == true;

    public bool TryIssueUltimatum(string requester, string target, out string reason)
    {
        if (!CanIssueUltimatum(requester, target, out reason)) return false;
        bool started = RunDiplomaticMutation(() => StartPlayerUltimatum(requester, target,
            ShareLandBorder(requester, target, MapManager.Instance), GetCurrentDiplomacyTurn()));
        if (!started) reason = "Bu iki ülke arasında hazırlık zaten aktif.";
        return started;
    }

    bool StartPlayerUltimatum(string attackerTag, string defenderTag, bool sharesLandBorder, int currentTurn)
    {
        if (HasBotUltimatum(attackerTag, defenderTag) ||
            HasBotUltimatum(defenderTag, attackerTag))
            return false;

        EconomyManager economy = EconomyManager.Instance;
        if (economy == null) return false;

        int preparationTurns = 5;
        _botUltimatums[MakeUltimatumKey(attackerTag, defenderTag)] = new BotUltimatumSnapshot
        {
            attackerTag = attackerTag,
            defenderTag = defenderTag,
            isOverseas = !sharesLandBorder,
            issuedTurn = currentTurn,
            resolveTurn = currentTurn + preparationTurns,
            urgency = .5f
        };
        OnUltimatumIssued?.Invoke(attackerTag, defenderTag);
        return true;
    }

    void ResolvePlayerUltimatums(int completedTurn)
    {
        if (_botUltimatums.Count == 0) return;
        var countries = CountryManager.Instance;
        if (countries == null || string.IsNullOrEmpty(countries.PlayerTag)) return;
        // Old bot warnings are discarded; only explicit player ultimatums can declare war.
        var warnings = new List<BotUltimatumSnapshot>(_botUltimatums.Values);
        foreach (var warning in warnings)
        {
            if (warning == null) continue;
            string key = MakeUltimatumKey(warning.attackerTag, warning.defenderTag);
            if (warning.attackerTag != countries.PlayerTag)
            {
                if (completedTurn > warning.resolveTurn + BotDiplomaticTuning.MaximumPlanAge) _botUltimatums.Remove(key);
                continue;
            }
            if (completedTurn < warning.resolveTurn) continue;
            if (countries.HasOwnedLandProvinces(warning.attackerTag)
                && countries.HasOwnedLandProvinces(warning.defenderTag)
                && !IsPeaceCooldownActive(warning.attackerTag, warning.defenderTag, completedTurn))
                DeclareWar(warning.attackerTag, warning.defenderTag);
            _botUltimatums.Remove(key);
        }
    }

    static List<string> GetCountryTags(CountryManager countryManager)
    {
        List<string> tags = new List<string>();
        foreach (string tag in countryManager.countries.Keys)
        {
            if (!string.IsNullOrEmpty(tag) && countryManager.HasOwnedLandProvinces(tag)) tags.Add(tag);
        }
        tags.Sort(StringComparer.Ordinal);
        return tags;
    }

    static string MakeDirectionKey(string attackerTag, string defenderTag)
    {
        return attackerTag + ">" + defenderTag;
    }

    Dictionary<string, int> GetActiveWarCounts()
    {
        Dictionary<string, int> result = new Dictionary<string, int>();
        GetActiveWarCounts(result);
        return result;
    }

    void GetActiveWarCounts(Dictionary<string, int> result)
    {
        if (result == null) return;
        result.Clear();
        foreach (string key in _wars)
        {
            if (!TrySplitPairKey(key, out string firstTag, out string secondTag)) continue;
            result[firstTag] = GetWarCount(result, firstTag) + 1;
            result[secondTag] = GetWarCount(result, secondTag) + 1;
        }
    }

    static void IncrementWarCount(Dictionary<string, int> warCounts, string countryTag)
    {
        if (warCounts == null || string.IsNullOrEmpty(countryTag)) return;
        warCounts[countryTag] = GetWarCount(warCounts, countryTag) + 1;
    }

    static int GetWarCount(Dictionary<string, int> warCounts, string countryTag)
    {
        return warCounts != null && warCounts.TryGetValue(countryTag, out int count) ? count : 0;
    }

    public struct WarDecisionBreakdown
    {
        public float relation;
        public float grievance;
        public float threat;
        public float hostility;
        public float aggression;
        public float proximity;
        public float targetValue;
        public float deterrence;
        public float overextension;
        public float containment;
        public float overseasPressure;
        public int maritimeHops;
        public float score;
        public float threshold;
    }

    public struct WarDecisionCandidateSnapshot
    {
        public string attackerTag;
        public string defenderTag;
        public bool isOverseas;
        public WarDecisionBreakdown decision;
        public float urgency;
    }

    public struct WarDecisionDiagnostic
    {
        public string countryTag;
        public int activeWars;
        public int warInitiationCapacity;
        public int directNeighbourCount;
        public string targetTag;
        public bool targetIsOverseas;
        public DiplomaticApproach approach;
        public WarDecisionBreakdown decision;
        public float urgency;
        public string status;
    }

    // Development reporting needs the directed relationship state without exposing
    // the mutable relationship profiles themselves.
    public struct RelationshipDebugSnapshot
    {
        public string fromTag;
        public string toTag;
        public float relation;
        public float trust;
        public float grievance;
        public float threat;
        public DiplomaticApproach approach;
        public string scenarioConnection;
        public bool atWar;
        public bool tradePact;
        public bool militaryAccess;
        public bool nonAggression;
        public bool alliance;
        public bool sharesLandBorder;
        public int maritimeHops;
        public int peaceCooldownRemaining;
        public bool hasWarDecision;
        public WarDecisionBreakdown warDecision;
    }

    public List<RelationshipDebugSnapshot> GetRelationshipDebugSnapshots(bool includeEliminatedCountries = false)
    {
        List<RelationshipDebugSnapshot> snapshots = new List<RelationshipDebugSnapshot>();
        CountryManager countries = CountryManager.Instance;
        EconomyManager economy = EconomyManager.Instance;
        MapManager map = MapManager.Instance;
        if (countries == null || countries.countries == null || economy == null || map == null)
            return snapshots;

        List<string> tags = GetCountryTags(countries);
        if (!includeEliminatedCountries)
            tags.RemoveAll(tag => economy.GetOwnedProvinces(tag).Count <= 0);

        Dictionary<string, List<string>> borders = GetLandBorderTargets(map);
        Dictionary<string, Dictionary<string, int>> maritimeTargets = GetMaritimeTargetDegrees(map);
        int currentTurn = GetCurrentDiplomacyTurn();

        for (int fromIndex = 0; fromIndex < tags.Count; fromIndex++)
        {
            string fromTag = tags[fromIndex];
            for (int toIndex = 0; toIndex < tags.Count; toIndex++)
            {
                string toTag = tags[toIndex];
                if (fromTag == toTag) continue;

                bool sharesLandBorder = borders.TryGetValue(fromTag, out List<string> directTargets) && directTargets.Contains(toTag);
                int maritimeHops = maritimeTargets.TryGetValue(fromTag, out Dictionary<string, int> overseasTargets) &&
                                   overseasTargets.TryGetValue(toTag, out int hops)
                    ? hops
                    : 0;
                int cooldownRemaining = 0;
                if (_peaceCooldownUntilTurn.TryGetValue(MakeKey(fromTag, toTag), out int untilTurn))
                    cooldownRemaining = Mathf.Max(0, untilTurn - currentTurn);

                RelationshipDebugSnapshot snapshot = new RelationshipDebugSnapshot
                {
                    fromTag = fromTag,
                    toTag = toTag,
                    relation = GetRelationScore(fromTag, toTag),
                    trust = GetTrust(fromTag, toTag),
                    grievance = GetGrievance(fromTag, toTag),
                    threat = GetThreat(fromTag, toTag),
                    approach = GetApproach(fromTag, toTag),
                    scenarioConnection = GetScenarioConnection(fromTag, toTag).ToString(),
                    atWar = IsAtWar(fromTag, toTag),
                    tradePact = IsTradePactActive(fromTag, toTag),
                    militaryAccess = IsMilitaryAccessActive(fromTag, toTag),
                    nonAggression = IsNonAggressionActive(fromTag, toTag),
                    alliance = IsAllianceActive(fromTag, toTag),
                    sharesLandBorder = sharesLandBorder,
                    maritimeHops = maritimeHops,
                    peaceCooldownRemaining = cooldownRemaining
                };

                snapshot.hasWarDecision = TryBuildWarDecisionBreakdown(
                    fromTag,
                    toTag,
                    sharesLandBorder,
                    economy,
                    map,
                    borders,
                    out snapshot.warDecision);
                snapshots.Add(snapshot);
            }
        }

        return snapshots;
    }

    public List<WarDecisionCandidateSnapshot> GetTopWarDecisionCandidates(int maximumCount)
    {
        List<WarDecisionCandidateSnapshot> candidates = new List<WarDecisionCandidateSnapshot>();
        CountryManager countries = CountryManager.Instance;
        EconomyManager economy = EconomyManager.Instance;
        MapManager map = MapManager.Instance;
        if (countries == null || economy == null || map == null) return candidates;

        Dictionary<string, List<string>> borders = GetLandBorderTargets(map);
        Dictionary<string, Dictionary<string, int>> maritimeTargets = GetMaritimeTargetDegrees(map);
        int currentTurn = GetCurrentDiplomacyTurn();
        foreach (string attackerTag in GetCountryTags(countries))
        {
            if (attackerTag == countries.PlayerTag) continue;

            List<string> targets = GetWarDecisionTargets(attackerTag, borders, maritimeTargets);
            for (int index = 0; index < targets.Count; index++)
            {
                string defenderTag = targets[index];
                if (IsAtWar(attackerTag, defenderTag) || IsAllianceActive(attackerTag, defenderTag) ||
                    IsNonAggressionActive(attackerTag, defenderTag) || IsPeaceCooldownActive(attackerTag, defenderTag, currentTurn))
                    continue;
                bool sharesLandBorder = borders.TryGetValue(attackerTag, out List<string> directTargets) && directTargets.Contains(defenderTag);
                if (!TryBuildWarDecisionBreakdown(attackerTag, defenderTag, sharesLandBorder, economy, map, borders, out WarDecisionBreakdown decision))
                    continue;

                candidates.Add(new WarDecisionCandidateSnapshot
                {
                    attackerTag = attackerTag,
                    defenderTag = defenderTag,
                    isOverseas = !sharesLandBorder,
                    decision = decision,
                    urgency = decision.score - decision.threshold
                });
            }
        }

        candidates.Sort((left, right) =>
        {
            int comparison = right.urgency.CompareTo(left.urgency);
            if (comparison == 0) comparison = string.CompareOrdinal(left.attackerTag, right.attackerTag);
            return comparison != 0 ? comparison : string.CompareOrdinal(left.defenderTag, right.defenderTag);
        });
        if (maximumCount >= 0 && candidates.Count > maximumCount)
            candidates.RemoveRange(maximumCount, candidates.Count - maximumCount);
        return candidates;
    }

    public List<WarDecisionDiagnostic> GetWarDecisionDiagnostics()
    {
        List<WarDecisionDiagnostic> diagnostics = new List<WarDecisionDiagnostic>();
        CountryManager countries = CountryManager.Instance;
        EconomyManager economy = EconomyManager.Instance;
        MapManager map = MapManager.Instance;
        if (countries == null || economy == null || map == null) return diagnostics;

        Dictionary<string, List<string>> borders = GetLandBorderTargets(map);
        Dictionary<string, Dictionary<string, int>> maritimeTargets = GetMaritimeTargetDegrees(map);
        Dictionary<string, int> activeWarCounts = GetActiveWarCounts();
        int currentTurn = GetCurrentDiplomacyTurn();
        List<string> countryTags = GetCountryTags(countries);
        foreach (string countryTag in countryTags)
        {
            int activeWars = GetWarCount(activeWarCounts, countryTag);
            int warInitiationCapacity = Mathf.Max(0, MaximumWarOpponents - GetAllianceWarOpponentCount(countryTag));
            borders.TryGetValue(countryTag, out List<string> targets);
            int neighbourCount = targets != null ? targets.Count : 0;
            WarDecisionDiagnostic diagnostic = new WarDecisionDiagnostic
            {
                countryTag = countryTag,
                activeWars = activeWars,
                warInitiationCapacity = warInitiationCapacity,
                directNeighbourCount = neighbourCount,
                status = "Sinir hedefi yok."
            };

            if (countryTag == countries.PlayerTag)
            {
                diagnostic.status = "Oyuncu/izleyici: bot savas karari kapali.";
                diagnostics.Add(diagnostic);
                continue;
            }

            bool foundCandidate = false;
            int pacts = 0;
            int cooldowns = 0;
            float bestUrgency = float.NegativeInfinity;
            List<string> decisionTargets = GetWarDecisionTargets(countryTag, borders, maritimeTargets);
            for (int index = 0; index < decisionTargets.Count; index++)
            {
                string targetTag = decisionTargets[index];
                if (IsAtWar(countryTag, targetTag)) continue;
                if (IsAllianceActive(countryTag, targetTag) || IsNonAggressionActive(countryTag, targetTag))
                {
                    pacts++;
                    continue;
                }
                if (IsPeaceCooldownActive(countryTag, targetTag, currentTurn))
                {
                    cooldowns++;
                    continue;
                }
                bool sharesLandBorder = targets != null && targets.Contains(targetTag);
                if (!TryBuildWarDecisionBreakdown(countryTag, targetTag, sharesLandBorder, economy, map, borders, out WarDecisionBreakdown decision))
                    continue;

                float urgency = decision.score - decision.threshold;
                if (foundCandidate && urgency <= bestUrgency) continue;

                foundCandidate = true;
                bestUrgency = urgency;
                diagnostic.targetTag = targetTag;
                diagnostic.targetIsOverseas = !sharesLandBorder;
                diagnostic.approach = GetApproach(countryTag, targetTag);
                diagnostic.decision = decision;
                diagnostic.urgency = urgency;
            }

            if (foundCandidate)
                diagnostic.status = diagnostic.urgency >= 0f ? "Savas esigi asildi; siradaki turda ilan edilebilir." : "Karar skoru esigin altinda.";
            else if (pacts > 0)
                diagnostic.status = "Sinir hedefleri anlasma ile kapali.";
            else if (cooldowns > 0)
                diagnostic.status = "Baris bekleme suresi aktif.";
            else if (!foundCandidate && neighbourCount == 0)
                diagnostic.status = "Deniz asiri aday bulunamadi.";
            diagnostics.Add(diagnostic);
        }

        diagnostics.Sort((left, right) => string.CompareOrdinal(left.countryTag, right.countryTag));
        return diagnostics;
    }

    List<string> GetWarDecisionTargets(
        string attackerTag,
        Dictionary<string, List<string>> borderTargets,
        Dictionary<string, Dictionary<string, int>> maritimeTargets)
    {
        HashSet<string> result = new HashSet<string>();
        if (borderTargets != null && borderTargets.TryGetValue(attackerTag, out List<string> directTargets))
        {
            for (int index = 0; index < directTargets.Count; index++)
                result.Add(directTargets[index]);
        }

        if (maritimeTargets != null && maritimeTargets.TryGetValue(attackerTag, out Dictionary<string, int> overseasTargets))
        {
            foreach (string targetTag in overseasTargets.Keys)
                result.Add(targetTag);
        }

        List<string> targets = new List<string>(result);
        targets.Sort(StringComparer.Ordinal);
        return targets;
    }

    public bool TryGetWarDecisionBreakdown(string attackerTag, string defenderTag, out WarDecisionBreakdown breakdown)
    {
        breakdown = default;
        EconomyManager economyManager = EconomyManager.Instance;
        MapManager mapManager = MapManager.Instance;
        if (economyManager == null || mapManager == null) return false;

        Dictionary<string, List<string>> borders = GetLandBorderTargets(mapManager);
        bool sharesLandBorder = borders.TryGetValue(attackerTag, out List<string> directTargets) && directTargets.Contains(defenderTag);
        return TryBuildWarDecisionBreakdown(attackerTag, defenderTag, sharesLandBorder, economyManager, mapManager, borders, out breakdown);
    }

    bool TryBuildWarDecisionBreakdown(
        string attackerTag,
        string defenderTag,
        bool sharesLandBorder,
        EconomyManager economyManager,
        MapManager mapManager,
        Dictionary<string, List<string>> borderTargets,
        out WarDecisionBreakdown breakdown,
        Dictionary<string, DiplomaticCountryMetrics> countryMetrics = null)
    {
        breakdown = default;
        if (economyManager == null || mapManager == null) return false;

        DiplomaticCountryMetrics attacker = GetWarDecisionCountryMetrics(attackerTag, economyManager, mapManager, countryMetrics);
        DiplomaticCountryMetrics defender = GetWarDecisionCountryMetrics(defenderTag, economyManager, mapManager, countryMetrics);
        if (attacker.ProvinceCount <= 0 || defender.ProvinceCount <= 0) return false;

        Dictionary<string, Dictionary<string, int>> maritimeTargets = GetMaritimeTargetDegrees(mapManager);
        int maritimeHops = maritimeTargets.TryGetValue(attackerTag, out Dictionary<string, int> overseasTargets) &&
                           overseasTargets.TryGetValue(defenderTag, out int hops)
            ? hops
            : 0;
        if (!sharesLandBorder && maritimeHops <= 0) return false;

        int proximityDegree = sharesLandBorder ? 1 : maritimeHops + 1;
        float relation = GetRelationScore(attackerTag, defenderTag);
        float grievance = GetGrievance(attackerTag, defenderTag);
        float threat = GetThreat(attackerTag, defenderTag);
        DiplomaticPersonality personality = GetCountryPersonality(attackerTag);
        DiplomaticConnectionKind connection = GetScenarioConnection(attackerTag, defenderTag);

        float hostility = Mathf.Clamp01((-relation + 10f) / 110f);
        float grievancePressure = Mathf.Clamp01(grievance / 100f);
        float threatPressure = Mathf.Clamp01(threat / 100f);
        float aggression = Mathf.Clamp01((personality.Aggression * 0.55f) + (personality.Opportunism * 0.30f) + (personality.RiskTolerance * 0.15f));
        float proximity = proximityDegree == 1 ? 1f :
                          maritimeHops == 1 ? 0.82f :
                          maritimeHops == 2 ? 0.65f :
                          maritimeHops == 3 ? 0.50f : 0.38f;
        float targetValue = GetTargetValue(attacker, defender);
        float deterrence = GetDeterrence(attacker, defender);
        // Buyuk devletler savas disina itilmez; yayilmalarinin maliyeti, onlara
        // karsi diger ulkelerde olusan dengeleme baskisidir.
        float overextension = Mathf.Clamp01((attacker.ProvinceCount - 18f) / 72f);
        float containment = CalculateExpansionPressure(attacker, defender);
        bool overseasTarget = maritimeHops > 0;
        bool attackerIsIsland = !borderTargets.TryGetValue(attackerTag, out List<string> attackerBorders) || attackerBorders.Count == 0;
        bool defenderIsIsland = !borderTargets.TryGetValue(defenderTag, out List<string> defenderBorders) || defenderBorders.Count == 0;
        float maritimeReach = overseasTarget
            ? Mathf.Lerp(1f, 0.45f, (maritimeHops - 1f) / Mathf.Max(1f, MaxMaritimeHopsForWar - 1f))
            : 0f;
        float overseasPressure = overseasTarget
            ? Mathf.Clamp01(0.25f + (aggression * 0.45f) + (targetValue * 0.25f) +
                            (attackerIsIsland ? 0.15f : 0f) + (defenderIsIsland ? 0.10f : 0f)) * maritimeReach
            : 0f;
        float scenarioPressure = connection == DiplomaticConnectionKind.Rivalry ? 0.10f :
                                 connection == DiplomaticConnectionKind.Cooperative ? -0.06f :
                                 connection == DiplomaticConnectionKind.SameBloc ? -0.04f : 0f;
        float volatility = (GetBotWarRoll(attackerTag, defenderTag, GetCurrentDiplomacyTurn()) - 0.5f) * 0.08f;

        float score = Mathf.Clamp01(
            (hostility * 0.30f) +
            (grievancePressure * 0.20f) +
            (threatPressure * 0.20f) +
            (aggression * 0.15f) +
            (proximity * 0.10f) +
            (targetValue * 0.10f) +
            (containment * 0.22f) -
            (deterrence * 0.15f) +
            (overextension * -0.08f) +
            (overseasPressure * 0.38f) +
            scenarioPressure +
            (ActiveScenario.GlobalTension * 0.06f));

        float threshold = Mathf.Clamp(
            0.45f +
            (personality.Loyalty * 0.08f) +
            (personality.Forgiveness * 0.06f) -
            (personality.Aggression * 0.08f) -
            (personality.Opportunism * 0.05f) +
            (overextension * 0.03f) +
            (overseasPressure * -0.10f) +
            volatility,
            0.34f,
            0.82f);

        breakdown = new WarDecisionBreakdown
        {
            relation = relation,
            grievance = grievance,
            threat = threat,
            hostility = hostility,
            aggression = aggression,
            proximity = proximity,
            targetValue = targetValue,
            deterrence = deterrence,
            overextension = overextension,
            containment = containment,
            overseasPressure = overseasPressure,
            maritimeHops = maritimeHops,
            score = score,
            threshold = threshold
        };
        return true;
    }

    DiplomaticCountryMetrics GetWarDecisionCountryMetrics(string tag, EconomyManager economyManager,
        MapManager mapManager, Dictionary<string, DiplomaticCountryMetrics> countryMetrics)
    {
        if (countryMetrics != null && countryMetrics.TryGetValue(tag, out DiplomaticCountryMetrics metrics))
            return metrics;
        metrics = GetCountryDiplomaticMetrics(tag, economyManager, mapManager);
        if (countryMetrics != null) countryMetrics[tag] = metrics;
        return metrics;
    }

    static float CalculateExpansionPressure(DiplomaticCountryMetrics observer, DiplomaticCountryMetrics subject)
    {
        if (observer.ProvinceCount <= 0 || subject.ProvinceCount <= 0) return 0f;

        float territoryDominance = Mathf.Clamp01(
            (subject.ProvinceCount - (observer.ProvinceCount * 1.15f)) /
            Mathf.Max(6f, subject.ProvinceCount));
        float economyDominance = Mathf.Clamp01(
            (subject.Economy - (observer.Economy * 1.35f)) /
            Mathf.Max(1f, subject.Economy));
        float armyDominance = Mathf.Clamp01(
            (subject.Troops - (observer.Troops * 1.50f)) /
            Mathf.Max(150f, subject.Troops));
        float regionalScale = Mathf.Clamp01((subject.ProvinceCount - 10f) / 70f);

        return Mathf.Clamp01(
            (territoryDominance * 0.42f) +
            (economyDominance * 0.25f) +
            (armyDominance * 0.18f) +
            (regionalScale * 0.15f));
    }

    static float GetTargetValue(DiplomaticCountryMetrics attacker, DiplomaticCountryMetrics defender)
    {
        float territoryValue = defender.ProvinceCount / (float)Mathf.Max(1, attacker.ProvinceCount + defender.ProvinceCount);
        float economyValue = defender.Economy / Mathf.Max(1f, attacker.Economy + defender.Economy);
        float populationValue = defender.Population / Mathf.Max(1f, attacker.Population + defender.Population);
        return Mathf.Clamp01((territoryValue * 0.40f) + (economyValue * 0.35f) + (populationValue * 0.25f));
    }

    static float GetDeterrence(DiplomaticCountryMetrics attacker, DiplomaticCountryMetrics defender)
    {
        float attackerPower = (attacker.ProvinceCount * 0.3f) + (attacker.Troops * 0.01f);
        float defenderPower = (defender.ProvinceCount * 0.3f) + (defender.Troops * 0.01f);
        return defenderPower / Mathf.Max(1f, attackerPower + defenderPower);
    }

    float GetBotWarRoll(string attackerTag, string defenderTag, int turn)
    {
        unchecked
        {
            uint hash = (uint)ActiveScenarioSeed;
            hash = HashBotWarValue(hash, attackerTag);
            hash = HashBotWarValue(hash, defenderTag);
            hash = (hash ^ (uint)turn) * 16777619u;
            hash ^= hash >> 16;
            return (hash & 0x00FFFFFFu) / 16777215f;
        }
    }

    static uint HashBotWarValue(uint hash, string value)
    {
        if (string.IsNullOrEmpty(value)) return hash;
        for (int index = 0; index < value.Length; index++)
            hash = (hash ^ value[index]) * 16777619u;
        return hash;
    }

    public DiplomacySnapshot ExportSnapshot()
    {
        DiplomacySnapshot snap = new DiplomacySnapshot
        {
            networkVersion = _useLegacyInitialRelations ? 0 : initialRelationsVersion,
            scenarioId = _activeScenarioId,
            scenarioSeed = _activeScenarioSeed,
            wars = new List<string>(_wars),
            tradePacts = new List<string>(_tradePacts),
            militaryAccessPacts = new List<string>(_militaryAccessPacts),
            nonAggressionPacts = new List<string>(_nonAggressionPacts),
            alliances = new List<string>(_alliances),
        };

        foreach (var entry in _warDeclarationCounts)
        {
            if (entry.Value <= 0) continue;
            snap.warHistory.Add(new WarHistorySnapshot
            {
                pairKey = entry.Key,
                declarationCount = entry.Value
            });
        }

        int currentTurn = GetCurrentDiplomacyTurn();
        foreach (var kv in _relationshipActionUsage)
        {
            if (kv.Value.improvedTurn != currentTurn && kv.Value.deterioratedTurn != currentTurn) continue;
            snap.relationshipActionUsage.Add(new RelationshipActionUsageSnapshot
            {
                fromTag = kv.Key.FromTag,
                toTag = kv.Key.ToTag,
                improvedTurn = kv.Value.improvedTurn,
                deterioratedTurn = kv.Value.deterioratedTurn
            });
        }

        foreach (var kv in _relationships)
        {
            AdvanceProfileToCurrentTurn(kv.Value);

            snap.relationshipProfiles.Add(new RelationshipProfileSnapshot
            {
                fromTag = kv.Key.FromTag,
                toTag = kv.Key.ToTag,
                trust = kv.Value.trust,
                grievance = kv.Value.grievance,
                threat = kv.Value.threat,
                approach = kv.Value.approach, lastUpdatedTurn = currentTurn, friendly = kv.Value.friendly
            });
        }
        foreach (var kv in _peaceCooldownUntilTurn)
        {
            if (kv.Value <= GetCurrentDiplomacyTurn()) continue;
            snap.peaceCooldowns.Add(new PeaceCooldownSnapshot
            {
                pairKey = kv.Key,
                untilTurn = kv.Value
            });
        }
        foreach (BotUltimatumSnapshot ultimatum in _botUltimatums.Values)
        {
            if (ultimatum == null || (ultimatum.attackerTag == CountryManager.Instance?.PlayerTag
                ? ultimatum.resolveTurn <= GetCurrentDiplomacyTurn() : ultimatum.resolveTurn + BotDiplomaticTuning.MaximumPlanAge < GetCurrentDiplomacyTurn())) continue;
            snap.botUltimatums.Add(new BotUltimatumSnapshot
            {
                attackerTag = ultimatum.attackerTag,
                defenderTag = ultimatum.defenderTag,
                isOverseas = ultimatum.isOverseas,
                issuedTurn = ultimatum.issuedTurn,
                resolveTurn = ultimatum.resolveTurn,
                urgency = ultimatum.urgency
            });
        }
        ExportAgreementState(snap);
        ExportRelationState(snap);
        return snap;
    }

    public void ImportSnapshot(DiplomacySnapshot snap)
    {
        _wars.Clear();
        _tradePacts.Clear();
        _militaryAccessPacts.Clear();
        _nonAggressionPacts.Clear();
        _alliances.Clear();
        _relationships.Clear();
        relationImprovements.Clear(); closedEmbassies.Clear();
        _relationshipActionUsage.Clear();
        _peaceCooldownUntilTurn.Clear();
        _warDeclarationCounts.Clear();
        _botUltimatums.Clear();
        agreementTerms.Clear(); pendingOffers.Clear(); nextOfferId = 0; lastDiplomaticTurn = 0;
        // militaryBudgets eski botun rezervleridir; ortak hazine ve borçtan bağımsız olarak yok sayılır.
        // lastPolarizationTurn da eski otomatik blok politikasına aittir; yeniden başlatılmaz.

        if (snap == null)
        {
            FinanceWorldRevision.Changed(); OnTradePactsChanged?.Invoke();
            return;
        }

        if (snap.networkVersion >= 2 && snap.scenarioSeed != 0)
            ConfigureScenario(snap.scenarioId, snap.scenarioSeed, snap.networkVersion);
        else
            ConfigureLegacyScenario();

        if (snap.wars != null) foreach (string k in snap.wars) if (!string.IsNullOrEmpty(k)) _wars.Add(k);
        if (snap.tradePacts != null) foreach (string k in snap.tradePacts) if (!string.IsNullOrEmpty(k)) _tradePacts.Add(k);
        if (snap.militaryAccessPacts != null) foreach (string k in snap.militaryAccessPacts) if (!string.IsNullOrEmpty(k)) _militaryAccessPacts.Add(k);
        if (snap.nonAggressionPacts != null) foreach (string k in snap.nonAggressionPacts) if (!string.IsNullOrEmpty(k)) _nonAggressionPacts.Add(k);
        if (snap.alliances != null) foreach (string k in snap.alliances) if (!string.IsNullOrEmpty(k)) _alliances.Add(k);
        if (snap.relationshipActionUsage != null)
        {
            foreach (RelationshipActionUsageSnapshot saved in snap.relationshipActionUsage)
            {
                if (saved == null || string.IsNullOrEmpty(saved.fromTag) || string.IsNullOrEmpty(saved.toTag) ||
                    saved.fromTag == saved.toTag)
                    continue;

                _relationshipActionUsage[new RelationshipKey(saved.fromTag, saved.toTag)] = new RelationshipActionUsage
                {
                    improvedTurn = saved.improvedTurn,
                    deterioratedTurn = saved.deterioratedTurn
                };
            }
        }
        if (snap.peaceCooldowns != null)
        {
            foreach (PeaceCooldownSnapshot saved in snap.peaceCooldowns)
            {
                if (saved == null || string.IsNullOrEmpty(saved.pairKey) || saved.untilTurn <= GetCurrentDiplomacyTurn()) continue;
                _peaceCooldownUntilTurn[saved.pairKey] = saved.untilTurn;
            }
        }
        if (snap.warHistory != null)
        {
            foreach (WarHistorySnapshot saved in snap.warHistory)
            {
                if (saved == null || string.IsNullOrEmpty(saved.pairKey) || saved.declarationCount <= 0) continue;
                _warDeclarationCounts[saved.pairKey] = saved.declarationCount;
            }
        }
        if (snap.botUltimatums != null)
        {
            foreach (BotUltimatumSnapshot saved in snap.botUltimatums)
            {
                if (saved == null || string.IsNullOrEmpty(saved.attackerTag) || string.IsNullOrEmpty(saved.defenderTag) ||
                    saved.attackerTag == saved.defenderTag || (saved.attackerTag == CountryManager.Instance?.PlayerTag
                        ? saved.resolveTurn <= GetCurrentDiplomacyTurn() : saved.resolveTurn + BotDiplomaticTuning.MaximumPlanAge < GetCurrentDiplomacyTurn())
                    )
                    continue;
                _botUltimatums[MakeUltimatumKey(saved.attackerTag, saved.defenderTag)] = new BotUltimatumSnapshot
                {
                    attackerTag = saved.attackerTag,
                    defenderTag = saved.defenderTag,
                    isOverseas = saved.isOverseas,
                    issuedTurn = saved.issuedTurn,
                    resolveTurn = saved.resolveTurn,
                    urgency = saved.urgency
                };
            }
        }

        if (snap.relationshipProfiles != null && snap.relationshipProfiles.Count > 0)
        {
            foreach (RelationshipProfileSnapshot saved in snap.relationshipProfiles)
            {
                if (saved == null || string.IsNullOrEmpty(saved.fromTag) || string.IsNullOrEmpty(saved.toTag) || saved.fromTag == saved.toTag) continue;
                RelationshipProfile profile = GetOrCreateRelationship(saved.fromTag, saved.toTag);
                profile.trust = AoH2RelationRules.ClampOpinion(saved.trust);
                profile.grievance = EconomyRules.IsFinite(saved.grievance) ? Mathf.Clamp(saved.grievance, 0f, 100f) : 0;
                profile.threat = EconomyRules.IsFinite(saved.threat) ? Mathf.Clamp(saved.threat, 0f, 100f) : 0;
                profile.approach = saved.approach;
                profile.lastUpdatedTurn = snap.diplomacyRulesVersion >= RelationRulesVersion && saved.lastUpdatedTurn >= 1
                    ? Math.Min(saved.lastUpdatedTurn, GetCurrentDiplomacyTurn()) : GetCurrentDiplomacyTurn();
                profile.friendly = snap.diplomacyRulesVersion >= RelationRulesVersion ? saved.friendly : profile.trust > AoH2RelationRules.FriendlyEnter;
            }
        }
        else
        {
            int count = Mathf.Min(
                snap.relationKeys != null ? snap.relationKeys.Count : 0,
                snap.relationValues != null ? snap.relationValues.Count : 0
            );
            for (int i = 0; i < count; i++)
            {
                if (!TrySplitPairKey(snap.relationKeys[i], out string a, out string b)) continue;
                float legacyRelation = Mathf.Clamp(snap.relationValues[i], -100, 100);
                GetOrCreateRelationship(a, b).trust = legacyRelation;
                GetOrCreateRelationship(b, a).trust = legacyRelation;
                GetOrCreateRelationship(a, b).friendly = legacyRelation > AoH2RelationRules.FriendlyEnter;
                GetOrCreateRelationship(b, a).friendly = legacyRelation > AoH2RelationRules.FriendlyEnter;
            }
        }
        ImportAgreementState(snap);
        ImportRelationState(snap);
        FinanceWorldRevision.Changed(); OnTradePactsChanged?.Invoke();
    }
}
