using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class ManagementPanelController : MonoBehaviour
{
    [Header("Panel References")]
    public GameObject investmentPanelRoot;
    public InvestmentPanelController investmentPanel;
    public string playerTag = "TR";

    [Header("Vergi Row")]
    public Button taxButton;
    public TMP_Text taxTitleText;
    public TMP_Text taxValueText;

    [Header("Yatirim Row")]
    public Button investmentButton;
    public TMP_Text investmentTitleText;
    public TMP_Text investmentValueText;

    [Header("Nufus Row")]
    public Button populationButton;
    public TMP_Text populationTitleText;
    public TMP_Text populationValueText;

    [Header("Burokrasi Row")]
    public Button bureaucracyButton;
    public TMP_Text bureaucracyTitleText;
    public TMP_Text bureaucracyValueText;

    [Header("Askeri Row")]
    public Button militaryButton;
    public TMP_Text militaryTitleText;
    public TMP_Text militaryValueText;

    bool _buttonsBound;

    public void Initialize(string ownerTag, GameObject investmentRoot)
    {
        playerTag = string.IsNullOrEmpty(ownerTag) ? playerTag : ownerTag;
        if (investmentRoot != null) investmentPanelRoot = investmentRoot;
        if (investmentPanel == null && investmentPanelRoot != null)
            investmentPanel = investmentPanelRoot.GetComponent<InvestmentPanelController>();

        investmentPanel?.Initialize(playerTag, gameObject);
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
        EconomyManager eco = EconomyManager.Instance;
        if (eco == null)
        {
            SetRow(taxTitleText, taxValueText, "Vergi", "Ekonomi sistemi bekleniyor");
            SetRow(investmentTitleText, investmentValueText, "Yatirim", "Panel hazir");
            SetRow(populationTitleText, populationValueText, "Nufus", "Veri yok");
            SetRow(bureaucracyTitleText, bureaucracyValueText, "Burokrasi", "Veri yok");
            SetRow(militaryTitleText, militaryValueText, "Askeri", "Veri yok");
            return;
        }

        float taxIncome = 0f;
        foreach (string id in eco.GetOwnedProvinces(playerTag))
        {
            ProvinceRuntimeData province = eco.GetProvince(id);
            if (province != null) taxIncome += province.GetTaxIncome();
        }

        SetRow(taxTitleText, taxValueText, "Vergi", $"Gelir: {taxIncome:F0}");
        SetRow(investmentTitleText, investmentValueText, "Yatirim", $"Hazine: {eco.GetTreasury(playerTag):F0}");
        SetRow(populationTitleText, populationValueText, "Nufus", $"{eco.GetTotalPopulation(playerTag):N0}");
        SetRow(bureaucracyTitleText, bureaucracyValueText, "Burokrasi", $"Borc: {eco.GetDebt(playerTag):F0}");
        SetRow(militaryTitleText, militaryValueText, "Askeri", $"Teknoloji: {eco.GetMilitaryTechLevel(playerTag)}");

        investmentPanel?.Refresh();
    }

    void BindButtons()
    {
        if (_buttonsBound) return;
        _buttonsBound = true;

        if (taxButton != null) taxButton.onClick.AddListener(Refresh);
        if (populationButton != null) populationButton.onClick.AddListener(Refresh);
        if (bureaucracyButton != null) bureaucracyButton.onClick.AddListener(Refresh);
        if (militaryButton != null) militaryButton.onClick.AddListener(Refresh);
        if (investmentButton != null) investmentButton.onClick.AddListener(OpenInvestmentPanel);
    }

    void OpenInvestmentPanel()
    {
        if (investmentPanelRoot != null) investmentPanelRoot.SetActive(true);
        gameObject.SetActive(false);
        investmentPanel?.Refresh();
    }

    static void SetRow(TMP_Text titleText, TMP_Text valueText, string title, string value)
    {
        if (titleText != null) titleText.text = title;
        if (valueText != null)
        {
            valueText.text = value;
            return;
        }

        if (titleText != null) titleText.text = $"{title}\n{value}";
    }
}
