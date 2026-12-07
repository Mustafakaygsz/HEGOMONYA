using System.Globalization;

public partial class NewGameUIManager
{
    void BindEconomicInvestmentControls(bool bind)
    {
        var slider = yonetimPaneli?.economicInvestmentSlider;
        Bind(slider, OnEconomicInvestmentChanged, false);
        if (bind) Bind(slider, OnEconomicInvestmentChanged, true);
    }
    void OnEconomicInvestmentChanged(float value)
    {
        if (updatingManagementSliders || !HasPlayerCountry || HasForeignTarget || EconomyManager.Instance == null
            || TurnManager.Instance?.IsTransitioning == true) return;
        SoundEffectManager.Play(SoundEffectManager.Effect.GoldSlider);
        EconomyManager.Instance.SetEconomicInvestmentRate(PlayerTag, value / 100d);
        RefreshAll();
    }
    void RefreshEconomicInvestment()
    {
        if (yonetimPaneli == null) return;
        var economy = EconomyManager.Instance;
        bool ready = economy != null && HasPlayerCountry;
        var slider = yonetimPaneli.economicInvestmentSlider;
        if (slider != null)
        {
            updatingManagementSliders = true;
            try
            {
                slider.minValue = 0f; slider.maxValue = 100f; slider.wholeNumbers = false;
                slider.SetValueWithoutNotify(ready ? (float)(economy.GetManagementBudget(PlayerTag).economicInvestmentRate * 100d) : 0f);
                slider.interactable = ready && !HasForeignTarget && TurnManager.Instance?.IsTransitioning != true;
            }
            finally { updatingManagementSliders = false; }
        }
        // All labels use one immutable plan; missing optional references leave the backend operational.
        var plan = ready ? economy.GetCountryFinancePlan(PlayerTag) : null;
        var g = plan?.Growth ?? default;
        var culture = CultureInfo.GetCultureInfo("tr-TR");
        SetText(yonetimPaneli.economicInvestmentGoldText, plan != null
            ? g.paidGold.ToString("0", culture) : "—");
        // Keep existing scene assignments; publish total economy growth in one label.
        var growthText = yonetimPaneli.economicIncomeGainPerTurnText != null
            ? yonetimPaneli.economicIncomeGainPerTurnText : yonetimPaneli.economicGrowthPerTurnText;
        SetText(growthText, plan != null
            ? g.totalEconomyDelta.ToString("+0;-0;+0", culture) : "—");
        if (yonetimPaneli.economicGrowthPerTurnText != null && yonetimPaneli.economicGrowthPerTurnText != growthText)
            SetText(yonetimPaneli.economicGrowthPerTurnText, "");
    }
}
