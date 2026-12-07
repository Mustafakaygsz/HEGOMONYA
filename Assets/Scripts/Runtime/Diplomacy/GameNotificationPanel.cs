using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Unity.VectorGraphics;

/// <summary>Owns only cards created inside BildirimPopUplariYeri.</summary>
[DisallowMultipleComponent]
public sealed class GameNotificationPanel : MonoBehaviour
{
    public static GameNotificationPanel Instance { get; private set; }
    [SerializeField] Sprite friendlyBackground, neutralBackground, negativeBackground;
    [SerializeField] Sprite armyIcon, buildingIcon, investmentIcon, warIcon, ultimatumIcon;
    [SerializeField] Sprite tradeIcon, militaryAccessIcon, nonAggressionIcon, peaceIcon, allianceIcon;
    [SerializeField] Material vectorMaterial;
    [SerializeField] Material flatVectorMaterial;
    [SerializeField] float domesticWidth = 61, diplomaticWidth = 105, cardHeight = 49, spacing = 6;
    [SerializeField, Min(0f)] float leftPadding = 10, topPadding = 8;
    [SerializeField] float slideDuration = 0.16f;
    [SerializeField, Range(0f, 1f)] float backgroundOpacity = 0.8f;

    sealed class Card
    {
        public RectTransform Rect;
        public Vector2 From, Target;
        public float Started;
    }
    readonly NotificationInbox inbox = new NotificationInbox();
    readonly List<NotificationInbox.Entry> visible = new List<NotificationInbox.Entry>();
    readonly Dictionary<long, Card> cards = new Dictionary<long, Card>();
    readonly List<long> obsolete = new List<long>();
    RectTransform area;
    RectTransform content;
    string playerTag;
    float initialIncome;
    bool baselineReady, wasNegative, growthReported, dirty = true;
    int CurrentTurn => TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 1;
    string PlayerTag => CountryManager.Instance != null ? CountryManager.Instance.PlayerTag : null;

    void Awake()
    {
        if (Instance != null && Instance != this) { enabled = false; return; }
        Instance = this;
        area = transform as RectTransform;
        // Gradient UVs belong to our own nested canvas, never the existing HUD canvas.
        var contentObject = new GameObject("BildirimKartlari", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
        contentObject.layer = gameObject.layer;
        content = (RectTransform)contentObject.transform;
        content.SetParent(area, false);
        content.anchorMin = Vector2.zero; content.anchorMax = Vector2.one;
        content.offsetMin = content.offsetMax = Vector2.zero;
        contentObject.GetComponent<Canvas>().additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord2;
    }
    void OnEnable()
    {
        ArmyManager.OnTroopsRecruited += OnArmyReady;
        Build.OnConstructionCompleted += OnBuildingReady;
        DiplomacyManager.OnGlobalDiplomaticEvent += OnDiplomaticEvent;
        DiplomacyManager.OnDiplomaticRequestRejected += OnRequestRejected;
        DiplomacyManager.OnUltimatumIssued += OnUltimatum;
        EconomyManager.OnTreasuryReport += OnFinance;
        EconomyManager.OnEconomyInitialized += ResetSession;
        TurnManager.OnTurnStarted += OnTurnStarted;
        TurnManager.OnTurnTransitionChanged += OnTransition;
        dirty = true;
    }
    void OnDisable()
    {
        ArmyManager.OnTroopsRecruited -= OnArmyReady;
        Build.OnConstructionCompleted -= OnBuildingReady;
        DiplomacyManager.OnGlobalDiplomaticEvent -= OnDiplomaticEvent;
        DiplomacyManager.OnDiplomaticRequestRejected -= OnRequestRejected;
        DiplomacyManager.OnUltimatumIssued -= OnUltimatum;
        EconomyManager.OnTreasuryReport -= OnFinance;
        EconomyManager.OnEconomyInitialized -= ResetSession;
        TurnManager.OnTurnStarted -= OnTurnStarted;
        TurnManager.OnTurnTransitionChanged -= OnTransition;
    }
    void OnDestroy() { if (Instance == this) Instance = null; }
    IEnumerator Start() { yield return null; EnsureBaseline(); }
    void OnRectTransformDimensionsChange() { dirty = true; }

    void ResetSession()
    {
        inbox.Clear(); baselineReady = false; wasNegative = false; growthReported = false;
        playerTag = PlayerTag; dirty = true;
    }
    void EnsureBaseline()
    {
        if (playerTag != PlayerTag) ResetSession();
        var economy = EconomyManager.Instance;
        if (baselineReady || economy == null || string.IsNullOrEmpty(playerTag)
            || economy.GetOwnedProvinces(playerTag).Count == 0) return;
        initialIncome = economy.GetCurrentGrossIncome(playerTag);
        baselineReady = true;
    }
    void OnTransition(bool active) { if (active) EnsureBaseline(); }
    void OnTurnStarted(int turn)
    {
        // Loading a game is not an economic turn and must not replay old cards.
        if (TurnManager.Instance != null && !TurnManager.Instance.IsTransitioning) ResetSession();
        DiplomacyManager.Instance?.PublishPendingDiplomaticOffers();
        inbox.ExpireProduction(turn);
        dirty = true;
    }
    void LateUpdate()
    {
        EnsureBaseline();
        if (dirty && area != null) Reflow();
        foreach (Card card in cards.Values)
        {
            float t = slideDuration <= 0 ? 1 : Mathf.Clamp01((Time.unscaledTime - card.Started) / slideDuration);
            card.Rect.anchoredPosition = Vector2.Lerp(card.From, card.Target, t * t * (3 - 2 * t));
        }
    }

    void Publish(GameNotificationKind kind, GameNotificationTone tone, string otherTag = null,
        int availableTurn = 0, string receipt = null, string message = null)
    {
        if (playerTag != PlayerTag) ResetSession();
        if (string.IsNullOrEmpty(PlayerTag) || NewGameUIManager.IsSpectatorTag(PlayerTag)) return;
        int turn = availableTurn > 0 ? availableTurn : CurrentTurn + (TurnManager.Instance?.IsAdvancingTurn == true ? 1 : 0);
        if (inbox.Add(kind, tone, otherTag, turn, receipt, message)) dirty = true;
    }

    // Stable offer receipts survive a reflow; responding is owned by DiplomacyManager.
    public void PublishPeaceConference(string opponent, string receipt)
    {
        Publish(GameNotificationKind.PeaceConference, GameNotificationTone.Neutral, opponent, receipt: receipt);
    }

    public void ReceiveDiplomaticOffer(string offerId, GameNotificationKind kind, string fromTag, string message = null)
    {
        if (!IsOffer(kind) || string.IsNullOrWhiteSpace(offerId) || string.IsNullOrWhiteSpace(fromTag) || fromTag == PlayerTag) return;
        Publish(kind, GameNotificationTone.Neutral, fromTag, receipt: "offer:" + offerId, message: message);
    }
    public void RetainDiplomaticOffers(HashSet<string> receipts)
    { if (inbox.RetainOffers(receipts)) dirty = true; }
    public void ReportOutgoingOfferResult(string offerId, GameNotificationKind kind, string targetTag, bool accepted, int availableTurn = 0)
    {
        if (!IsOffer(kind) || string.IsNullOrWhiteSpace(offerId) || targetTag == PlayerTag) return;
        Publish(kind, accepted ? GameNotificationTone.Friendly : GameNotificationTone.Negative,
            targetTag, availableTurn, "outcome:" + offerId);
    }
    public void ReportIncomingOfferResult(string offerId, GameNotificationKind kind, string fromTag, bool accepted, string message = null)
    {
        if (!IsOffer(kind) || string.IsNullOrWhiteSpace(offerId) || fromTag == PlayerTag) return;
        inbox.RemoveReceipt("offer:" + offerId);
        dirty = true;
        Publish(kind, accepted ? GameNotificationTone.Friendly : GameNotificationTone.Negative,
            fromTag, CurrentTurn + 1, "outcome:" + offerId,
            message ?? (accepted ? null : NewGameUIManager.DiplomaticCountryName(fromTag) + " ülkesinin " + AgreementLabel(kind) + " talebini reddettin."));
    }
    static bool IsOffer(GameNotificationKind kind) => kind >= GameNotificationKind.Trade && kind <= GameNotificationKind.Alliance;
    void OnArmyReady(string provinceId, int amount)
    {
        if (amount > 0 && MapManager.Instance?.GetProvince(provinceId)?.OwnerTag == PlayerTag)
            Publish(GameNotificationKind.ArmyReady, GameNotificationTone.Neutral,
                availableTurn: CurrentTurn + (TurnManager.Instance != null && TurnManager.Instance.IsTransitioning ? 1 : 0));
    }
    void OnBuildingReady(string provinceId)
    {
        if (MapManager.Instance?.GetProvince(provinceId)?.OwnerTag == PlayerTag)
            Publish(GameNotificationKind.BuildingReady, GameNotificationTone.Neutral,
                availableTurn: CurrentTurn + (TurnManager.Instance != null && TurnManager.Instance.IsTransitioning ? 1 : 0));
    }
    void OnFinance(string tag, float income, float upkeep, float net)
    {
        if (tag != PlayerTag) return;
        EnsureBaseline();
        if (net < 0 && !wasNegative) Publish(GameNotificationKind.EconomicLoss, GameNotificationTone.Negative);
        wasNegative = net < 0;
        if (baselineReady && initialIncome > 0 && income >= initialIncome * 2 && !growthReported)
        {
            growthReported = true;
            Publish(GameNotificationKind.EconomicGrowth, GameNotificationTone.Friendly);
        }
    }
    void OnUltimatum(string actor, string target)
    {
        if (actor == PlayerTag || target == PlayerTag)
            Publish(GameNotificationKind.Ultimatum, GameNotificationTone.Negative, actor == PlayerTag ? target : actor);
    }
    void OnRequestRejected(DiplomacyManager.DiplomaticEventType type, string actor, string target)
    {
        if (DiplomacyManager.Instance?.IsResolvingDiplomaticOffer == true) return;
        if (actor == PlayerTag && target != actor)
            Publish(ToKind(type), GameNotificationTone.Negative, target);
    }
    void OnDiplomaticEvent(DiplomacyManager.DiplomaticEvent info)
    {
        if (info.actorTag != PlayerTag && info.targetTag != PlayerTag) return;
        DiplomacyManager.Instance?.PublishPendingDiplomaticOffers();
        if (info.type == DiplomacyManager.DiplomaticEventType.PeaceMade)
        {
            inbox.RemovePeaceConference(info.actorTag == PlayerTag ? info.targetTag : info.actorTag);
            dirty = true;
        }
        bool war = info.type == DiplomacyManager.DiplomaticEventType.WarDeclared;
        if (!war && (DiplomacyManager.Instance?.IsResolvingDiplomaticOffer == true
            || info.type == DiplomacyManager.DiplomaticEventType.PeaceMade && WarManager.Instance?.IsResolvingPeaceOffer == true)) return;
        Publish(ToKind(info.type), war ? GameNotificationTone.Negative : GameNotificationTone.Friendly,
            info.actorTag == PlayerTag ? info.targetTag : info.actorTag,
            war && TurnManager.Instance?.IsAdvancingTurn == true ? CurrentTurn + 1 : 0);
    }
    static GameNotificationKind ToKind(DiplomacyManager.DiplomaticEventType type)
    {
        switch (type)
        {
            case DiplomacyManager.DiplomaticEventType.WarDeclared: return GameNotificationKind.War;
            case DiplomacyManager.DiplomaticEventType.PeaceMade: return GameNotificationKind.Peace;
            case DiplomacyManager.DiplomaticEventType.TradePactMade: return GameNotificationKind.Trade;
            case DiplomacyManager.DiplomaticEventType.MilitaryAccessGranted: return GameNotificationKind.MilitaryAccess;
            case DiplomacyManager.DiplomaticEventType.NonAggressionMade: return GameNotificationKind.NonAggression;
            default: return GameNotificationKind.Alliance;
        }
    }

    void Reflow()
    {
        dirty = false;
        inbox.GetVisible(CurrentTurn, Mathf.Max(0, area.rect.width - leftPadding),
            Mathf.Max(0, area.rect.height - topPadding), domesticWidth, diplomaticWidth, cardHeight, spacing, visible);
        obsolete.Clear();
        foreach (var pair in cards)
            if (!visible.Exists(entry => entry.Id == pair.Key)) obsolete.Add(pair.Key);
        foreach (long id in obsolete)
        {
            cards[id].Rect.gameObject.SetActive(false);
            Destroy(cards[id].Rect.gameObject);
            cards.Remove(id);
        }
        float x = leftPadding;
        foreach (var entry in visible)
        {
            float width = entry.IsDiplomatic ? diplomaticWidth : domesticWidth;
            Vector2 target = new Vector2(x, -topPadding);
            if (!cards.TryGetValue(entry.Id, out Card card))
            {
                card = CreateCard(entry, width);
                cards.Add(entry.Id, card);
                card.Rect.anchoredPosition = target;
            }
            card.From = card.Rect.anchoredPosition;
            card.Target = target;
            card.Started = Time.unscaledTime;
            x += width + spacing;
        }
    }
    Card CreateCard(NotificationInbox.Entry entry, float width)
    {
        var root = new GameObject("Bildirim_" + entry.Kind + "_" + entry.Id, typeof(RectTransform), typeof(CanvasRenderer), typeof(SVGImage), typeof(Button));
        root.layer = gameObject.layer;
        var rect = (RectTransform)root.transform;
        rect.SetParent(content, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0, 1);
        rect.pivot = new Vector2(0, 1);
        rect.sizeDelta = new Vector2(width, cardHeight);
        var background = root.GetComponent<SVGImage>();
        background.sprite = entry.Tone == GameNotificationTone.Friendly ? friendlyBackground
            : entry.Tone == GameNotificationTone.Negative ? negativeBackground : neutralBackground;
        background.material = MaterialFor(background.sprite);
        background.color = new Color(1f, 1f, 1f, backgroundOpacity);
        var button = root.GetComponent<Button>();
        button.targetGraphic = background;
        button.transition = Selectable.Transition.None;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.onClick.AddListener(() => {
            NewGameUIManager.Instance?.ShowFeedback(Description(entry));
            if (IsOffer(entry.Kind) && entry.Tone == GameNotificationTone.Neutral)
            {
                NewGameUIManager.Instance?.OpenDiplomaticOffer(entry.CountryTag, entry.Kind, entry.Receipt);
                return;
            }
            if (entry.Kind == GameNotificationKind.PeaceConference)
            {
                NewGameUIManager.Instance?.OpenPeaceConference(entry.CountryTag);
                return;
            }
            if (inbox.Dismiss(entry.Id)) { dirty = true; Reflow(); }
        });
        var icon = NewGraphic<SVGImage>("DurumIkonu", rect, new Vector2(entry.IsDiplomatic ? 28 : width / 2, 0), new Vector2(38, 38));
        icon.sprite = IconFor(entry.Kind);
        icon.material = MaterialFor(icon.sprite);
        icon.preserveAspect = true;
        if (entry.IsDiplomatic)
        {
            var flag = NewGraphic<Image>("UlkeBayragi_" + entry.CountryTag, rect, new Vector2(width - 27, 0), new Vector2(38, 28));
            flag.sprite = CountryFlagDatabase.GetFlagSprite(entry.CountryTag);
            flag.preserveAspect = true;
            flag.enabled = flag.sprite != null;
        }
        return new Card { Rect = rect };
    }
    static string AgreementLabel(GameNotificationKind kind)
    {
        switch (kind)
        {
            case GameNotificationKind.Trade: return "ticaret anlaşması";
            case GameNotificationKind.MilitaryAccess: return "askerî geçiş";
            case GameNotificationKind.NonAggression: return "saldırmazlık paktı";
            case GameNotificationKind.Peace: return "barış anlaşması";
            default: return "ittifak";
        }
    }
    public static string Description(NotificationInbox.Entry entry)
    {
        if (!string.IsNullOrEmpty(entry.Message)) return entry.Message;
        string country = NewGameUIManager.DiplomaticCountryName(entry.CountryTag);
        switch (entry.Kind)
        {
            case GameNotificationKind.ArmyReady: return "Birlik üretimi tamamlandı.";
            case GameNotificationKind.BuildingReady: return "Bina inşası veya yükseltmesi tamamlandı.";
            case GameNotificationKind.EconomicLoss: return "Tur net geliri negatife düştü.";
            case GameNotificationKind.EconomicGrowth: return "Brüt gelir, oturum başlangıcının iki katına ulaştı.";
            case GameNotificationKind.War: return country + " ile savaş başladı.";
            case GameNotificationKind.Ultimatum: return country + " ile ilgili ültimatom verildi.";
            case GameNotificationKind.PeaceConference: return country + " ile barış görüşmeleri yapılabilir.";
        }
        string label = AgreementLabel(entry.Kind);
        return entry.Tone == GameNotificationTone.Neutral ? country + " ülkesinden " + label + " talebi geldi; yanıtın bekleniyor."
            : entry.Tone == GameNotificationTone.Negative ? country + " " + label + " talebini reddetti."
            : country + " ile " + label + (entry.Kind == GameNotificationKind.MilitaryAccess ? " anlaşması imzalandı." : " imzalandı.");
    }
    T NewGraphic<T>(string name, RectTransform parent, Vector2 position, Vector2 size) where T : Graphic
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(T));
        go.layer = gameObject.layer;
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position; rect.sizeDelta = size;
        T graphic = go.GetComponent<T>(); graphic.raycastTarget = false;
        return graphic;
    }
    Sprite IconFor(GameNotificationKind kind)
    {
        switch (kind)
        {
            case GameNotificationKind.ArmyReady: return armyIcon;
            case GameNotificationKind.BuildingReady: return buildingIcon;
            case GameNotificationKind.EconomicLoss:
            case GameNotificationKind.EconomicGrowth: return investmentIcon;
            case GameNotificationKind.War: return warIcon;
            case GameNotificationKind.Ultimatum: return ultimatumIcon;
            case GameNotificationKind.Trade: return tradeIcon;
            case GameNotificationKind.MilitaryAccess: return militaryAccessIcon;
            case GameNotificationKind.NonAggression: return nonAggressionIcon;
            case GameNotificationKind.PeaceConference:
            case GameNotificationKind.Peace: return peaceIcon;
            default: return allianceIcon;
        }
    }
    Material MaterialFor(Sprite sprite) => sprite != null && sprite.texture != null ? vectorMaterial : flatVectorMaterial;
}
