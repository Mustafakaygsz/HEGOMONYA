using Hegemonya.Diplomacy;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Unity.VectorGraphics;

public partial class NewGameUIManager
{
    DiplomacyManager.DiplomaticOfferSave diplomaticDialog;
    DiplomaticActionKind? diplomaticCancellation;
    string cancellationTarget;
    public bool IsDiplomaticDialogOpen => diplomaticDialog != null || diplomaticCancellation.HasValue;

    void ResolveDiplomacyResearchText()
    {
        if (diplomacyResearchText != null || diplomacyPanel == null) return;
        foreach (TMP_Text text in diplomacyPanel.GetComponentsInChildren<TMP_Text>(true))
        {
            if (text != null && text.name == "ArgeSeviyesi")
            {
                diplomacyResearchText = text;
                return;
            }
        }
    }

    void RefreshDiplomacyLayout()
    {
        var rect = diplomacyPanel != null ? diplomacyPanel.transform as RectTransform : null;
        if (rect == null) return;
        if (!diplomacyHeightCaptured)
        {
            diplomacyExpandedHeightDelta = rect.sizeDelta.y;
            diplomacyPanelBackground = rect.GetComponent<SVGImage>();
            diplomacyExpandedBackground = diplomacyPanelBackground != null ? diplomacyPanelBackground.sprite : null;
            diplomacyHeightCaptured = true;
        }
        bool ownCountry = HasPlayerCountry && selectedCountryTag == PlayerTag;
        SetVisible(diplomacyActionHeader, !ownCountry);
        SetVisible(diplomacyActionList, !ownCountry);
        SetVisible(diplomacyActionHint, !ownCountry);
        if (diplomacyPanelBackground != null && diplomacySelfPanelBackground != null)
        {
            var background = ownCountry ? diplomacySelfPanelBackground : diplomacyExpandedBackground;
            if (background != null && diplomacyPanelBackground.sprite != background) diplomacyPanelBackground.sprite = background;
        }
        var parent = rect.parent as RectTransform;
        if (parent == null) return;
        // The scene's top pivot keeps the header fixed while the own-country view contracts.
        float height = ownCountry ? diplomacySelfPanelHeight - parent.rect.height * (rect.anchorMax.y - rect.anchorMin.y)
            : diplomacyExpandedHeightDelta;
        if (!Mathf.Approximately(rect.sizeDelta.y, height))
            rect.sizeDelta = new Vector2(rect.sizeDelta.x, height);
    }

    void SelectDiplomacyCountry(string tag)
    {
        var map = MapManager.Instance;
        var countries = CountryManager.Instance;
        if (map == null || countries == null || !countries.countries.ContainsKey(tag)
            || !CanOpenDiplomacyPanel() || IsDiplomaticDialogOpen || peaceTerms != null || BlocksArmySelectionMapInput) return;
        var province = map.GetProvince(countries.GetCapitalProvinceId(tag));
        if (province == null || !province.IsLand || province.DisplayedOwnerTag != tag)
        {
            province = null;
            foreach (var candidate in map.GetAllProvinces())
                if (candidate != null && candidate.IsLand && candidate.DisplayedOwnerTag == tag)
                { province = candidate; break; }
        }
        if (province == null) return;
        CancelRecruit();
        CancelMove();
        map.SetMapMode(MapMode.Diplomatic);
        map.SelectArmyProvince(province.id);
        map.ResetCameraInputForArmySelection();
    }

    void ResolveDiplomacyActionButtons()
    {
        declareWarButton = ResolveDiplomacyButton(declareWarButton, "SavasAc");
        peaceAgreementButton = ResolveDiplomacyButton(peaceAgreementButton, "Baris");
        allianceButton = ResolveDiplomacyButton(allianceButton, "Ittifak");
        nonAggressionButton = ResolveDiplomacyButton(nonAggressionButton, "Saldirmazlik");
        tradePactButton = ResolveDiplomacyButton(tradePactButton, "Ticaret");
        ultimatumButton = ResolveDiplomacyButton(ultimatumButton, "Ultimatom");
        militaryAccessButton = ResolveDiplomacyButton(militaryAccessButton, "AskeriGecis");
        improveRelationshipButton = ResolveDiplomacyButton(improveRelationshipButton, "IliskiGelistir");
        deteriorateRelationshipButton = ResolveDiplomacyButton(deteriorateRelationshipButton, "IliskiBoz");
    }

    Button ResolveDiplomacyButton(Button assigned, string name)
        => assigned != null ? assigned : FindDescendant(diplomacyPanel != null ? diplomacyPanel.transform : transform, name)?.GetComponent<Button>();

    public void MakeNonAggression() => RunDiplomaticCommand(DiplomaticActionKind.NonAggression);
    public void IssueUltimatum() => RunDiplomaticCommand(DiplomaticActionKind.Ultimatum);

    void RunDiplomaticCommand(DiplomaticActionKind kind)
    {
        if (!HasForeignTarget || IsDiplomaticDialogOpen) return;
        var diplomacy = DiplomacyManager.Instance;
        if (diplomacy != null)
        {
            if (kind == DiplomaticActionKind.Alliance && diplomacy.IsAllianceActive(PlayerTag, selectedCountryTag)) diplomaticCancellation = DiplomaticActionKind.LeaveAlliance;
            else if (kind == DiplomaticActionKind.Trade && diplomacy.IsTradePactActive(PlayerTag, selectedCountryTag)) diplomaticCancellation = DiplomaticActionKind.CancelTrade;
            else if (kind == DiplomaticActionKind.MilitaryAccess && diplomacy.CanCancelAgreement(PlayerTag, selectedCountryTag, DiplomaticAgreementType.MilitaryAccess)) diplomaticCancellation = DiplomaticActionKind.RevokeAccess;
        }
        if (diplomaticCancellation.HasValue) { cancellationTarget = selectedCountryTag; return; }
        ExecuteDiplomaticCommand(kind, selectedCountryTag);
    }

    void ExecuteDiplomaticCommand(DiplomaticActionKind kind, string target)
    {
        var request = new DiplomaticActionRequest(PlayerTag, target, kind);
        var validation = GameplayActionCommands.Evaluate(request);
        string country = DiplomaticCountryName(target);
        if (!validation.Legal) { ShowFeedback(country + ": " + validation.Reason); return; }
        var result = GameplayActionCommands.Execute(request, validation.Cost);
        ShowFeedback(result.Kind == ActionOutcomeKind.Queued ? country + " ile " + DiplomaticRequestLabel(kind) + " talebi gönderildi."
            : result.Kind != ActionOutcomeKind.Applied ? country + ": " + result.Validation.Reason
            : kind == DiplomaticActionKind.Ultimatum ? "Ültimatom gönderildi. Beş tur sonra savaş ilan edilir."
            : kind == DiplomaticActionKind.ImproveRelations ? DiplomacyManager.Instance?.IsImprovingRelations(PlayerTag, target) == true
                ? "İlişki geliştirme başladı: " + DiplomacyManager.Instance.GetRelationImprovementTurns(PlayerTag, target)
                    + " tur, adım başına 0,5 DP. Aynı butonla durdurabilirsin."
                : "İlişki geliştirme durduruldu."
            : kind == DiplomaticActionKind.DeteriorateRelations ? "Hakaret gönderildi; diplomatik ilişkiler "
                + DiplomacyManager.Instance?.GetEmbassyClosedTurns(PlayerTag, target) + " tur askıya alındı."
            : "Diplomasi işlemi tamamlandı. İlişki: " + DiplomacyManager.Instance?.GetRelationScore(PlayerTag, target).ToString("0.##"));
        RefreshAll();
    }

    static string DiplomaticRequestLabel(DiplomaticActionKind kind)
        => kind == DiplomaticActionKind.Trade ? "ticaret anlaşması"
            : kind == DiplomaticActionKind.MilitaryAccess ? "askerî geçiş"
            : kind == DiplomaticActionKind.NonAggression ? "saldırmazlık paktı" : "ittifak";

    public bool OpenDiplomaticOffer(string fromTag, GameNotificationKind kind, string receipt = null)
    {
        if (DiplomacyManager.Instance == null) return false;
        foreach (var offer in DiplomacyManager.Instance.GetIncomingOffers(PlayerTag))
        {
            var expected = offer.type == DiplomaticAgreementType.Trade ? GameNotificationKind.Trade
                : offer.type == DiplomaticAgreementType.MilitaryAccess ? GameNotificationKind.MilitaryAccess
                : offer.type == DiplomaticAgreementType.NonAggression ? GameNotificationKind.NonAggression : GameNotificationKind.Alliance;
            if (offer.actor != fromTag || expected != kind || receipt != null && receipt != "offer:" + offer.id) continue;
            diplomaticDialog = offer; return true;
        }
        return false;
    }

    void CloseDiplomaticDialog()
    {
        diplomaticDialog = null; diplomaticCancellation = null; cancellationTarget = null;
        diplomaticDialogScroll = Vector2.zero;
        if (diplomaticDialogBlocker != null) Destroy(diplomaticDialogBlocker);
    }

    void RespondToDiplomaticDialog(bool accept)
    {
        if (diplomaticCancellation.HasValue)
        {
            var kind = diplomaticCancellation.Value; string target = cancellationTarget;
            CloseDiplomaticDialog();
            if (accept) ExecuteDiplomaticCommand(kind, target);
            return;
        }
        var offer = diplomaticDialog;
        var diplomacy = DiplomacyManager.Instance;
        if (offer == null || diplomacy == null) { CloseDiplomaticDialog(); return; }
        bool resolved = diplomacy.RespondToOffer(offer.id, accept, out string reason);
        ShowFeedback(resolved ? DiplomaticCountryName(offer.actor) + " ülkesinin "
            + (offer.IsCallToArms ? "savaşa katılma çağrısı" : Hegemonya.Diplomacy.DiplomaticOfferEvaluator.GetAgreementLabel(offer.type))
            + (accept ? " kabul edildi." : " reddedildi.") : reason);
        if (resolved || !diplomacy.GetIncomingOffers(PlayerTag).Exists(p => p.id == offer.id)) CloseDiplomaticDialog();
        RefreshAll();
    }
}
