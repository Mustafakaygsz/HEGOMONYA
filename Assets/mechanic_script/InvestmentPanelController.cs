using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class InvestmentPanelController : MonoBehaviour
{
    [Header("Panel References")]
    public GameObject managementPanelRoot;
    public string playerTag = "TR";
    public Button backButton;
    public TMP_Text feedbackText;

    [Header("Kategori Column")]
    public TMP_Text categoryHeaderText;
    public TMP_Text categoryMilitaryText;
    public TMP_Text categoryEconomyText;
    public TMP_Text categoryPopulationText;
    public TMP_Text categoryBureaucracyText;
    public TMP_Text categoryTaxText;

    [Header("Seviye Column")]
    public TMP_Text levelHeaderText;
    public TMP_Text levelMilitaryText;
    public TMP_Text levelEconomyText;
    public TMP_Text levelPopulationText;
    public TMP_Text levelBureaucracyText;
    public TMP_Text levelTaxText;

    [Header("Maliyet Column")]
    public TMP_Text costHeaderText;
    public TMP_Text costMilitaryText;
    public TMP_Text costEconomyText;
    public TMP_Text costPopulationText;
    public TMP_Text costBureaucracyText;
    public TMP_Text costTaxText;

    [Header("Bonus Column")]
    public TMP_Text bonusHeaderText;
    public TMP_Text bonusMilitaryText;
    public TMP_Text bonusEconomyText;
    public TMP_Text bonusPopulationText;
    public TMP_Text bonusBureaucracyText;
    public TMP_Text bonusTaxText;

    [Header("Islem Column")]
    public TMP_Text actionHeaderText;
    public TMP_Text actionMilitaryText;
    public TMP_Text actionEconomyText;
    public TMP_Text actionPopulationText;
    public TMP_Text actionBureaucracyText;
    public TMP_Text actionTaxText;
    public Button buyMilitaryButton;
    public Button buyEconomyButton;
    public Button buyPopulationButton;
    public Button buyBureaucracyButton;
    public Button buyTaxButton;

    bool _buttonsBound;

    struct InvestmentRow
    {
        public string Key;
        public string Category;
        public int Level;
        public float Cost;
        public string Bonus;
    }

    public void Initialize(string ownerTag, GameObject managementRoot)
    {
        playerTag = string.IsNullOrEmpty(ownerTag) ? playerTag : ownerTag;
        if (managementRoot != null) managementPanelRoot = managementRoot;
        BindButtons();
        Refresh();
    }

    void Awake()
    {
        BindButtons();
    }

    void OnEnable()
    {
        Refresh();
    }

    public void Refresh()
    {
        Dictionary<string, InvestmentRow> rows = BuildRows();

        SetText(categoryHeaderText, "Kategori");
        SetText(levelHeaderText, "Seviye");
        SetText(costHeaderText, "Maliyet");
        SetText(bonusHeaderText, "Bonus");
        SetText(actionHeaderText, "Islem");

        WriteRow(rows["askeri"], categoryMilitaryText, levelMilitaryText, costMilitaryText, bonusMilitaryText, actionMilitaryText);
        WriteRow(rows["ekonomi"], categoryEconomyText, levelEconomyText, costEconomyText, bonusEconomyText, actionEconomyText);
        WriteRow(rows["nufus"], categoryPopulationText, levelPopulationText, costPopulationText, bonusPopulationText, actionPopulationText);
        WriteRow(rows["burokrasi"], categoryBureaucracyText, levelBureaucracyText, costBureaucracyText, bonusBureaucracyText, actionBureaucracyText);
        WriteRow(rows["vergi"], categoryTaxText, levelTaxText, costTaxText, bonusTaxText, actionTaxText);

        if (feedbackText != null && string.IsNullOrWhiteSpace(feedbackText.text))
            feedbackText.text = "Yatirimlar hazir.";
    }

    void BindButtons()
    {
        if (_buttonsBound) return;
        _buttonsBound = true;

        if (backButton != null) backButton.onClick.AddListener(ShowManagementPanel);
        if (buyMilitaryButton != null) buyMilitaryButton.onClick.AddListener(() => Buy("askeri"));
        if (buyEconomyButton != null) buyEconomyButton.onClick.AddListener(() => Buy("ekonomi"));
        if (buyPopulationButton != null) buyPopulationButton.onClick.AddListener(() => Buy("nufus"));
        if (buyBureaucracyButton != null) buyBureaucracyButton.onClick.AddListener(() => Buy("burokrasi"));
        if (buyTaxButton != null) buyTaxButton.onClick.AddListener(() => Buy("vergi"));
    }

    Dictionary<string, InvestmentRow> BuildRows()
    {
        EconomyManager eco = EconomyManager.Instance;
        int militaryTech = eco != null ? eco.GetMilitaryTechLevel(playerTag) : 1;
        float totalEconomy = eco != null ? eco.GetTotalEconomy(playerTag) : 0f;
        int totalPopulation = eco != null ? eco.GetTotalPopulation(playerTag) : 0;
        float debt = eco != null ? eco.GetDebt(playerTag) : 0f;

        int economyLevel = Mathf.Max(1, Mathf.FloorToInt(totalEconomy / 1000f) + 1);
        int populationLevel = Mathf.Max(1, Mathf.FloorToInt(totalPopulation / 1000000f) + 1);
        int bureaucracyLevel = Mathf.Max(1, Mathf.FloorToInt(debt / (float)EconomyRules.FromLegacy(500d)) + 1);
        int taxLevel = Mathf.Max(1, Mathf.FloorToInt(totalEconomy / 1500f) + 1);

        return new Dictionary<string, InvestmentRow>
        {
            ["askeri"] = new InvestmentRow { Key = "askeri", Category = "Askeri", Level = militaryTech, Cost = CostFor(250f, militaryTech), Bonus = "+1 askeri teknoloji" },
            ["ekonomi"] = new InvestmentRow { Key = "ekonomi", Category = "Ekonomi", Level = economyLevel, Cost = CostFor(200f, economyLevel), Bonus = "+%1 ekonomi" },
            ["nufus"] = new InvestmentRow { Key = "nufus", Category = "Nufus", Level = populationLevel, Cost = CostFor(180f, populationLevel), Bonus = "+%0.5 nufus" },
            ["burokrasi"] = new InvestmentRow { Key = "burokrasi", Category = "Burokrasi", Level = bureaucracyLevel, Cost = CostFor(160f, bureaucracyLevel), Bonus = "borc ve risk azalir" },
            ["vergi"] = new InvestmentRow { Key = "vergi", Category = "Vergi", Level = taxLevel, Cost = CostFor(150f, taxLevel), Bonus = "+%0.5 vergi tabani" },
        };
    }

    static float CostFor(float baseCost, int level)
    {
        return (float)EconomyRules.FromLegacy(Mathf.Ceil(baseCost * Mathf.Pow(Mathf.Max(1, level), 1.25f)));
    }

    static void WriteRow(InvestmentRow row, TMP_Text categoryText, TMP_Text levelText, TMP_Text costText, TMP_Text bonusText, TMP_Text actionText)
    {
        SetText(categoryText, row.Category);
        SetText(levelText, row.Level.ToString());
        SetText(costText, row.Cost.ToString("F2"));
        SetText(bonusText, row.Bonus);
        SetText(actionText, "Yukselt");
    }

    void Buy(string key)
    {
        EconomyManager eco = EconomyManager.Instance;
        if (eco == null)
        {
            SetFeedback("Ekonomi sistemi hazir degil.", Color.red);
            return;
        }

        InvestmentRow row = BuildRows()[key];
        if (!eco.SpendTreasury(playerTag, row.Cost))
        {
            SetFeedback("Hazine yetersiz.", Color.red);
            Refresh();
            return;
        }

        ApplyInvestmentEffect(eco, key);
        SetFeedback($"{row.Category} yatirimi tamamlandi.", Color.green);
        Refresh();
        NewGameUIManager.Instance?.RefreshAll();
    }

    void ApplyInvestmentEffect(EconomyManager eco, string key)
    {
        List<string> provinceIds = eco.GetOwnedProvinces(playerTag);

        if (key == "askeri")
        {
            eco.SetMilitaryTechLevel(playerTag, eco.GetMilitaryTechLevel(playerTag) + 1);
            return;
        }

        foreach (string id in provinceIds)
        {
            ProvinceRuntimeData province = eco.GetProvince(id);
            if (province == null) continue;

            if (key == "ekonomi")
            {
                province.Economy *= 1.01f;
            }
            else if (key == "nufus")
            {
                province.Population += Mathf.Max(1, Mathf.FloorToInt(province.Population * 0.005f));
            }
            else if (key == "burokrasi")
            {
                province.Loyalty = Mathf.Min(100f, province.Loyalty + 2f);
                province.SecurityLevel = Mathf.Min(100f, province.SecurityLevel + 2f);
                province.UpdateRebellionRisk();
            }
            else if (key == "vergi")
            {
                province.Economy *= 1.005f;
                province.Loyalty = Mathf.Min(100f, province.Loyalty + 0.5f);
            }
        }

        if (key == "burokrasi")
            eco.SetDebt(playerTag, Mathf.Max(0f, eco.GetDebt(playerTag) * 0.9f));
    }

    void ShowManagementPanel()
    {
        if (managementPanelRoot != null) managementPanelRoot.SetActive(true);
        gameObject.SetActive(false);
    }

    void SetFeedback(string message, Color color)
    {
        if (feedbackText == null)
        {
            return;
        }

        feedbackText.text = message;
        feedbackText.color = color;
    }

    static void SetText(TMP_Text text, string value)
    {
        if (text != null) text.text = value;
    }
}
