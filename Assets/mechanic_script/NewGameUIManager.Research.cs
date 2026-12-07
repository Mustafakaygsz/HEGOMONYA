using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public partial class NewGameUIManager
{
    // Retain the old serialized path solely to migrate existing assignments.
    [SerializeField, HideInInspector] private TMP_Text researchGainText;
    static readonly CultureInfo ResearchCulture = CultureInfo.GetCultureInfo("tr-TR");

    void OnValidate()
    {
        MigrateResearchGainReference();
        MigrateMilitaryReferences();
#if UNITY_EDITOR
        if (altPaneller != null)
        {
            if (altPaneller.aktifDurumGorseli == null)
                altPaneller.aktifDurumGorseli = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Ui/Simgeler/Durum/Aktif.svg");
            if (altPaneller.pasifDurumGorseli == null)
                altPaneller.pasifDurumGorseli = UnityEditor.AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Ui/Simgeler/Durum/Pasif.svg");
        }
#endif
    }

    void MigrateResearchGainReference()
    {
        if (researchGainText == null) return;
        if (yonetimPaneli == null) yonetimPaneli = new ManagementPanel();
        if (yonetimPaneli.researchGainText == null) yonetimPaneli.researchGainText = researchGainText;
        researchGainText = null;
    }

    void BindResearchControls(bool bind)
    {
        if (bind) MigrateResearchGainReference();
        Bind(yonetimPaneli?.bureaucracySlider, OnResearchInvestmentChanged, bind);
    }

    void OnResearchInvestmentChanged(float value)
    {
        if (updatingManagementSliders || !HasPlayerCountry || EconomyManager.Instance == null
            || TurnManager.Instance?.IsTransitioning == true) return;
        SoundEffectManager.Play(SoundEffectManager.Effect.GoldSlider);
        EconomyManager.Instance.SetResearchInvestmentRate(PlayerTag, value / 100d);
        RefreshAll();
    }

    void RefreshResearch()
    {
        MigrateResearchGainReference();
        EconomyManager economy = EconomyManager.Instance;
        var state = economy != null && HasPlayerCountry ? economy.GetResearchState(PlayerTag) : null;
        var preview = state != null ? economy.GetResearchBudgetPreview(PlayerTag) : null;
        bool complete = state != null && state.score >= ResearchRules.MaxScore;
        double rate = state != null ? ResearchRules.ClampRate(economy.GetManagementBudget(PlayerTag).researchRate) : 0d;
        Slider researchInvestmentSlider = yonetimPaneli?.bureaucracySlider;
        if (researchInvestmentSlider != null)
        {
            updatingManagementSliders = true;
            try
            {
                researchInvestmentSlider.minValue = 0f;
                researchInvestmentSlider.maxValue = 20f;
                researchInvestmentSlider.wholeNumbers = false;
                researchInvestmentSlider.SetValueWithoutNotify((float)(rate * 100d));
                researchInvestmentSlider.interactable = state != null && !complete
                    && economy.GetOwnedProvinces(PlayerTag).Count > 0 && TurnManager.Instance?.IsTransitioning != true;
            }
            finally { updatingManagementSliders = false; }
        }
        SetText(yonetimPaneli?.toplamArgeSeviyesiText, state != null ? ResearchRules.FormatScore(state.score) : "—");
        SetText(yonetimPaneli?.researchGainText, state != null ? "+" + (preview?.gain ?? 0d).ToString("F4", ResearchCulture) : "—");
        TMP_Text costText = yonetimPaneli?.bureaucracyPercentText;
        if (costText == null) costText = ResolveManagementSummaryText(researchInvestmentSlider, null);
        string cost = "—";
        if (preview != null)
        {
            cost = "-" + preview.payment.ToString("N0", ResearchCulture);
        }
        SetText(costText, cost);
    }
}
