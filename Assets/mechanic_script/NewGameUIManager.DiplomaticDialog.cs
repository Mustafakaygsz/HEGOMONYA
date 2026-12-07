using UnityEngine;
using UnityEngine.UI;

public partial class NewGameUIManager
{
    [Header("Diplomatik Onay Penceresi")]
    [SerializeField] Font diplomaticTitleFont;
    [SerializeField] Font diplomaticBodyFont;
    [SerializeField] Font diplomaticEmphasisFont;
    GUIStyle diplomaticTitleStyle, diplomaticCountryStyle, diplomaticBodyStyle, diplomaticButtonStyle, diplomaticCaptionStyle;
    Vector2 diplomaticDialogScroll;
    GameObject diplomaticDialogBlocker;

    static readonly Color DialogGold = new Color32(216, 198, 143, 255);
    static readonly Color DialogInk = new Color32(16, 27, 42, 255);
    static readonly Color DialogPaper = new Color32(238, 231, 213, 255);

    void EnsureDiplomaticDialogStyles()
    {
        if (diplomaticBodyStyle != null) return;
        var fallback = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        Font titleFont = diplomaticTitleFont != null ? diplomaticTitleFont : fallback;
        Font bodyFont = diplomaticBodyFont != null ? diplomaticBodyFont : fallback;
        Font emphasisFont = diplomaticEmphasisFont != null ? diplomaticEmphasisFont : bodyFont;
        FontStyle emphasisStyle = diplomaticEmphasisFont != null ? FontStyle.Normal : FontStyle.Bold;
        diplomaticTitleStyle = DialogTextStyle(titleFont, 28, DialogGold);
        diplomaticCountryStyle = DialogTextStyle(emphasisFont, 25, DialogPaper, emphasisStyle);
        diplomaticBodyStyle = DialogTextStyle(bodyFont, 22, DialogPaper);
        diplomaticButtonStyle = DialogTextStyle(emphasisFont, 22, DialogPaper, emphasisStyle);
        diplomaticButtonStyle.alignment = TextAnchor.MiddleCenter;
        diplomaticButtonStyle.hover.textColor = Color.white;
        diplomaticButtonStyle.active.textColor = Color.white;
        diplomaticButtonStyle.focused.textColor = DialogGold;
        diplomaticCaptionStyle = DialogTextStyle(bodyFont, 14, new Color32(181, 154, 93, 255), FontStyle.Bold);
    }

    static GUIStyle DialogTextStyle(Font font, int size, Color color, FontStyle weight = FontStyle.Normal)
    {
        var style = new GUIStyle { font = font, fontSize = size, fontStyle = weight,
            wordWrap = true, alignment = TextAnchor.UpperLeft, richText = false };
        style.normal.textColor = style.hover.textColor = style.active.textColor = style.focused.textColor = color;
        return style;
    }

    public static string DiplomaticCountryName(string tag)
    {
        var countries = CountryManager.Instance;
        return !string.IsNullOrEmpty(tag) && countries != null && countries.countries.TryGetValue(tag, out var country)
            && country != null ? country.DisplayName : tag ?? "";
    }

    // Uses the HUD fonts and palette without adding or rearranging authored Canvas objects.
    void DrawDiplomaticOfferDialog()
    {
        if (!IsDiplomaticDialogOpen) return;
        if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
        { CloseDiplomaticDialog(); Event.current.Use(); return; }
        EnsureDiplomaticDialogStyles();
        EnsureDiplomaticDialogBlocker();
        bool cancellation = diplomaticCancellation.HasValue;
        var offer = diplomaticDialog;
        string title = cancellation ? "Anlaşmayı sonlandır" : offer != null && offer.IsCallToArms ? "Savaşa katılma çağrısı" : "Diplomatik teklif";
        string country = DiplomaticCountryName(cancellation ? cancellationTarget : offer?.actor);
        string message;
        if (cancellation)
        {
            string action = diplomaticCancellation == DiplomaticActionKind.LeaveAlliance ? "İttifaktan ayrılmak"
                : diplomaticCancellation == DiplomaticActionKind.CancelTrade ? "Ticaret anlaşmasını bitirmek" : "Askerî erişimi sonlandırmak";
            message = action + " istediğine emin misin?";
        }
        else
        {
            if (offer == null) return;
            message = offer.IsCallToArms ? DiplomaticCountryName(offer.enemy) + " ülkesine karşı savaşa katılmanı istiyor."
                : Hegemonya.Diplomacy.DiplomaticOfferEvaluator.GetAgreementLabel(offer.type)
                    + (offer.type == Hegemonya.Diplomacy.DiplomaticAgreementType.NonAggression
                        || offer.type == Hegemonya.Diplomacy.DiplomaticAgreementType.MilitaryAccess
                        ? " · " + DiplomacyManager.AgreementDuration + " tur" : "")
                    + (offer.type == Hegemonya.Diplomacy.DiplomaticAgreementType.MilitaryAccess
                        ? "\n\nBu ülkenin orduları senin topraklarından geçebilecek." : "");
        }

        float scale = Mathf.Min(Mathf.Clamp(Screen.height / 1080f, .85f, 1.35f), Mathf.Max(.1f, (Screen.height - 24f) / 340f));
        float width = Mathf.Min(620f, (Screen.width - 24f) / scale);
        bool stacked = width < 480f;
        float contentWidth = width - 80f;
        float titleHeight = diplomaticTitleStyle.CalcHeight(new GUIContent(title), width - 56f);
        float countryHeight = diplomaticCountryStyle.CalcHeight(new GUIContent(country), contentWidth);
        float messageHeight = diplomaticBodyStyle.CalcHeight(new GUIContent(message), contentWidth);
        float headerHeight = 52f + titleHeight;
        float footerHeight = stacked ? 116f : 52f;
        float height = Mathf.Min(headerHeight + countryHeight + messageHeight + footerHeight + 124f, (Screen.height - 24f) / scale);
        var bounds = new Rect((Screen.width / scale - width) * .5f, (Screen.height / scale - height) * .5f, width, height);
        Matrix4x4 previousMatrix = GUI.matrix;
        Color previousColor = GUI.color, previousContent = GUI.contentColor;
        int previousDepth = GUI.depth;
        try
        {
            GUI.depth = -1000;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            GUI.color = GUI.contentColor = Color.white;
            DialogFill(new Rect(0, 0, Screen.width / scale, Screen.height / scale), new Color(0.02f, .04f, .07f, .72f));
            GUI.ModalWindow(GetInstanceID(), bounds, _ => {
                DialogFill(new Rect(5, 7, width, height), new Color(0, 0, 0, .35f));
                DialogFrame(new Rect(0, 0, width, height), DialogInk, new Color32(82, 105, 128, 255));
                DialogFrame(new Rect(8, 8, width - 16, height - 16), new Color32(22, 34, 53, 255), new Color32(44, 61, 81, 255));
                DialogFill(new Rect(10, 10, width - 20, headerHeight - 2), new Color32(27, 43, 62, 255));
                DialogFill(new Rect(28, 0, width - 56, 2), DialogGold);
                GUI.Label(new Rect(28, 22, width - 56, 20), "DİPLOMASİ", diplomaticCaptionStyle);
                GUI.Label(new Rect(28, 45, width - 56, titleHeight), title, diplomaticTitleStyle);
                DialogFill(new Rect(28, headerHeight + 8, width - 56, 1), new Color32(82, 105, 128, 255));

                var card = new Rect(24, headerHeight + 24, width - 48, Mathf.Max(20, height - headerHeight - footerHeight - 76));
                DialogFrame(card, DialogInk, new Color32(44, 61, 81, 255));
                var viewport = new Rect(card.x + 16, card.y + 16, card.width - 32, Mathf.Max(1, card.height - 32));
                float textHeight = countryHeight + 14 + messageHeight;
                float scrollWidth = viewport.width - (textHeight > viewport.height ? 18 : 0);
                countryHeight = diplomaticCountryStyle.CalcHeight(new GUIContent(country), scrollWidth);
                messageHeight = diplomaticBodyStyle.CalcHeight(new GUIContent(message), scrollWidth);
                diplomaticDialogScroll = GUI.BeginScrollView(viewport, diplomaticDialogScroll,
                    new Rect(0, 0, scrollWidth, countryHeight + 14 + messageHeight));
                GUI.Label(new Rect(0, 0, scrollWidth, countryHeight), country, diplomaticCountryStyle);
                GUI.Label(new Rect(0, countryHeight + 14, scrollWidth, messageHeight), message, diplomaticBodyStyle);
                GUI.EndScrollView();

                float y = height - 28 - footerHeight;
                float buttonWidth = stacked ? width - 48 : (width - 60) * .5f;
                bool accept = DiplomaticDialogButton(new Rect(24, y, buttonWidth, 52), cancellation ? "Onayla" : "Kabul et", true, cancellation);
                bool decline = DiplomaticDialogButton(new Rect(stacked ? 24 : 36 + buttonWidth, stacked ? y + 64 : y, buttonWidth, 52),
                    cancellation ? "Vazgeç" : "Reddet", false, false);
                if (accept || decline) RespondToDiplomaticDialog(accept);
            }, "", GUIStyle.none);
        }
        finally { GUI.matrix = previousMatrix; GUI.color = previousColor; GUI.contentColor = previousContent; GUI.depth = previousDepth; }
    }

    void EnsureDiplomaticDialogBlocker()
    {
        if (diplomaticDialogBlocker != null) return;
        // IMGUI's modal window does not intercept uGUI HUD clicks behind the dimmed backdrop.
        diplomaticDialogBlocker = new GameObject("DiplomaticDialogBlocker_Runtime", typeof(RectTransform), typeof(Canvas), typeof(Image), typeof(GraphicRaycaster));
        diplomaticDialogBlocker.hideFlags = HideFlags.DontSave;
        var canvas = diplomaticDialogBlocker.GetComponent<Canvas>();
        if (canvas != null) { canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.sortingOrder = short.MaxValue; }
        var image = diplomaticDialogBlocker.GetComponent<Image>();
        if (image != null) { image.color = Color.clear; image.raycastTarget = true; }
    }

    bool DiplomaticDialogButton(Rect bounds, string label, bool primary, bool destructive)
    {
        bool hover = bounds.Contains(Event.current.mousePosition);
        Color fill = primary ? destructive ? new Color32(113, 50, 59, 255) : new Color32(49, 92, 67, 255)
            : new Color32(38, 58, 80, 255);
        if (hover) fill = Color.Lerp(fill, Color.white, .12f);
        DialogFrame(bounds, fill, primary ? DialogGold : new Color32(82, 105, 128, 255));
        DialogFrame(new Rect(bounds.x + 5, bounds.y + 5, bounds.width - 10, bounds.height - 10), fill,
            primary ? destructive ? new Color32(185, 90, 97, 255) : new Color32(105, 149, 102, 255)
                : new Color32(57, 75, 96, 255));
        return GUI.Button(bounds, label, diplomaticButtonStyle);
    }

    static void DialogFrame(Rect bounds, Color fill, Color edge)
    {
        DialogFill(bounds, edge);
        DialogFill(new Rect(bounds.x + 1, bounds.y + 1, bounds.width - 2, bounds.height - 2), fill);
    }

    static void DialogFill(Rect bounds, Color color)
    {
        Color previous = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(bounds, Texture2D.whiteTexture);
        GUI.color = previous;
    }
}
