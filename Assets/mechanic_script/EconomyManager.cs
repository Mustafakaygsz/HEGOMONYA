using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

/// <summary>
/// Ekonomi sistemi.
/// Sahiplik iÃ§in ProvinceData.OwnerTag standardÄ±nÄ± kullanÄ±r.
/// </summary>
public partial class EconomyManager : MonoBehaviour
{
    public static EconomyManager Instance { get; private set; }

    [Header("Referanslar")]
    public MapManager mapManager;

    [Header("Ekonomi ve NÃ¼fus AyarlarÄ±")]
    [Tooltip("Eski Inspector uyumluluÄŸu. GÃ¼ncel bÃ¼yÃ¼me ayarÄ± EconomyRules.Settings iÃ§indedir.")]
    public float defaultGrowthRate = 0.003f;

    [Serializable]
    public struct ManagementBudget
    {
        public string countryTag;
        public double taxRate;
        public double bureaucracyRate;
        public double populationRate;
        public double researchRate;
        public double economicInvestmentRate;
    }

    private readonly Dictionary<string, ManagementBudget> _managementBudgets = new();

    public ManagementBudget GetManagementBudget(string tag) =>
        !string.IsNullOrEmpty(tag) && _managementBudgets.TryGetValue(tag, out var budget)
            ? budget : new ManagementBudget { countryTag = tag, taxRate = 1f, researchRate = ResearchRules.DefaultRate };

    public void SetManagementBudget(string tag, float tax, float bureaucracy, float population) =>
        SetManagementBudget(tag, (double)tax, bureaucracy, population);
    public void SetManagementBudget(string tag, double tax, double bureaucracy, double population)
    {
        if (string.IsNullOrEmpty(tag)) return;
        _managementBudgets[tag] = new ManagementBudget
        {
            countryTag = tag,
            taxRate = SanitizeBudgetRate(tax),
            bureaucracyRate = SanitizeBudgetRate(bureaucracy),
            populationRate = SanitizeBudgetRate(population),
            researchRate = GetManagementBudget(tag).researchRate,
            economicInvestmentRate = GetManagementBudget(tag).economicInvestmentRate
        };
        InvalidateFinanceSnapshot();
        OnTreasuryChanged?.Invoke(tag, GetTreasury(tag));
    }

    static double SanitizeBudgetRate(double value) => CountryFinanceRules.Rate(value);

    public List<ManagementBudget> ExportManagementBudgets() => new List<ManagementBudget>(_managementBudgets.Values);

    public void ImportManagementBudgets(List<ManagementBudget> budgets)
    {
        _managementBudgets.Clear();
        if (budgets == null) return;
        foreach (var budget in budgets)
        {
            SetManagementBudget(budget.countryTag, budget.taxRate, budget.bureaucracyRate, budget.populationRate);
            SetResearchInvestmentRate(budget.countryTag, budget.researchRate);
            SetEconomicInvestmentRate(budget.countryTag, budget.economicInvestmentRate);
        }
    }

    public float GetCurrentGrossIncome(string tag) => (float)GetCurrentGrossIncomeExact(tag);
    public double GetCurrentGrossIncomeExact(string tag) => GetIncomeBreakdown(tag).GrossIncome;

    public float GetCivilExpenses(string tag, float grossIncome)
    {
        return (float)CreatePopulationFinancePlan(grossIncome, GetManagementBudget(tag)).CivilExpense;
    }

    // Eyalet runtime verisi
    private Dictionary<string, ProvinceRuntimeData> _provinces = new();
    // Ãœlke hazinesi
    private Dictionary<string, double> _treasury = new();
    // Ãœlke borcu
    private Dictionary<string, double> _debt = new();
    // Bir sonraki asker Ã¼retim emrinin kullanacaÄŸÄ± son kesinleÅŸmiÅŸ finans sonucu.
    private Dictionary<string, float> _lastCompletedNet = new();
    private readonly HashSet<string> _hasCompletedFinance = new HashSet<string>();
    // Ãœlke â†’ eyalet listesi
    private Dictionary<string, List<string>> _ownerToProvinces = new();
    // 1. tur baslangic degerleri; 100. tur dengeleme raporunun karsilastirma tabani.
    private Dictionary<string, (int startPop, float startEco)> _initialStats =
        new Dictionary<string, (int, float)>();
    // Ulke askeri teknoloji seviyesi
    private Dictionary<string, int> _militaryTech = new();

    // Asama 1: Kiyi bonuslari

    public static event Action<string, float> OnTreasuryChanged;
    public static event Action OnEconomyInitialized;
    public static event Action<string, float, float, float> OnTreasuryReport; // tag, income, upkeep, net
    public static event Action<TurnFinanceReport> OnTurnFinanceReportReady;
    public static event Action<string, string, float, RebellionState, int> OnRebellionTriggered;

    private readonly Dictionary<string, float> _lastIncome = new();
    private readonly Dictionary<string, float> _lastUpkeep = new();
    private readonly List<TurnFinanceReport> _lastTurnReports = new();

    // Tur bazli ekonomi icin faiz dusuk tutulur; %3/tur 500 turda borcu milyonlarca kat buyutuyordu.
    private const float DEBT_INTEREST_RATE = 0.0025f;
    private const float DEBT_REPAYMENT_SHARE = 0.60f;
    private static float MIN_DEBT_CEILING => (float)EconomyRules.FromLegacy(2000d);
    private const float DEBT_INCOME_CEILING_MULTIPLIER = 100f;
    private const float MAX_DEBT_STRESS = 0.25f;
    // Legacy source-JSON fallback; converted only when the source-treasury option is selected.
    private const float DEFAULT_STARTING_TREASURY = 1000f;

    /// <summary>Vilayetin baris konferansi degeri (1-10 yildiz).</summary>
    public int GetProvinceStarValue(ProvinceRuntimeData runtime)
    {
        if (runtime == null) return 1;
        float rawScore = runtime.Economy + (runtime.Population * 0.01f);
        return Mathf.Clamp(Mathf.CeilToInt(rawScore / 1000f), 1, 10);
    }

    void Awake()
    {
        // Singleton deseni: YalnÄ±zca bir EconomyManager olmasÄ±nÄ± saÄŸlar
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    public CountryActionPoints ActionPoints { get; private set; }
    public bool IsWorldInitialized { get; private set; }
    readonly Dictionary<string, IReadOnlyList<string>> ownedReadViews = new Dictionary<string, IReadOnlyList<string>>();
    public int GetOwnedProvinceCount(string tag) => !string.IsNullOrEmpty(tag)
        && _ownerToProvinces.TryGetValue(tag, out var ids) ? ids.Count : 0;

    // Yetkili sahiplik indeksinden korumalı, sıralı görüntü; yalnız sahiplik değişince yenilenir.
    public IReadOnlyList<string> GetOwnedProvinceIdsReadOnly(string tag)
    {
        if (string.IsNullOrEmpty(tag) || !_ownerToProvinces.TryGetValue(tag, out var list)) return Array.Empty<string>();
        if (!ownedReadViews.TryGetValue(tag, out var view)) {
            var ordered = new List<string>(list); ordered.Sort(StringComparer.Ordinal);
            ownedReadViews[tag] = view = ordered.AsReadOnly();
        }
        return view;
    }

    public void Initialize()
    {
        IsWorldInitialized = false;
        TurnManager.Instance?.InvalidateWorldRead();
        ownedReadViews.Clear();
        ArmyManager.Instance?.ResetProductionPhaseGuard();
        ResetFinancePlans();
        researchStates.Clear(); lastPeaceIncomePayments.Clear();
        peaceReparationsDebt.Clear();
        _provinces.Clear();
        _managementBudgets.Clear();
        _treasury.Clear();
        _debt.Clear();
        _lastCompletedNet.Clear();
        _hasCompletedFinance.Clear();
        _ownerToProvinces.Clear();
        _militaryTech.Clear();
        _lastIncome.Clear();
        _lastUpkeep.Clear();
        _lastTurnReports.Clear();
        treasuryCapacities.Clear(); discardedTreasury.Clear(); pendingGrossIncome.Clear(); militaryShortfalls.Clear(); lastCivilExpenses.Clear();
        lastDebtRepayments.Clear();
        processedFinanceTurn = finalizedFinanceTurn = -1; incomeSettled = true;
        ResetPopulationTurnState();

        if (mapManager == null)
        {
            Debug.LogError("[EconomyManager] MapManager referansÄ± yok!");
            return;
        }

        int count = 0;
        foreach (ProvinceData pd in mapManager.GetAllProvinces())
        {
            // 1. GÃœNCELLEME: ArtÄ±k kara veya deniz fark etmeksizin her bÃ¶lge iÃ§in veri oluÅŸturuyoruz
            // Bu sayede denizler de askerleri iÃ§inde tutabilecek bir yapÄ±ya kavuÅŸuyor.
            var runtime = new ProvinceRuntimeData(
                id: pd.id,
                baseEconomy: pd.ekonomi,
                basePopulation: pd.nufus,
                loyalty: pd.sadakat,
                growthRate: (float)EconomyRules.Settings.EconomyGrowth
            );

            CoastalType coastalType = DetectCoastalType(pd);
            runtime.SetCoastalEconomyProfile(coastalType, GetCoastalGrowthBonus(coastalType));

            _provinces[pd.id] = runtime; // Veriyi sisteme kaydediyoruz

            // 2. GÃœNCELLEME: Ancak SADECE kara parÃ§asÄ± olan ve bir Ã¼lkeye ait olan yerleri ekonomiye ekliyoruz.
            // Yani denizlerden vergi almÄ±yoruz veya onlara sahip olmuyoruz.
            if (pd.IsLand && pd.HasOwner)
            {
                // Debug logu: YÃ¼klenen eyaletin baÅŸlangÄ±Ã§ deÄŸerlerini gÃ¶sterir


                string tag = pd.OwnerTag;

                // Ãœlke-eyalet baÄŸlantÄ±sÄ±nÄ± kuruyoruz
                if (!_ownerToProvinces.ContainsKey(tag))
                    _ownerToProvinces[tag] = new List<string>();
                _ownerToProvinces[tag].Add(pd.id);

                // Ãœlke hazinesini baÅŸlatÄ±yoruz
                // Treasury is initialized after the complete ownership index is ready.

                if (!_militaryTech.ContainsKey(tag))
                {
                    int tech = CountryManager.Instance != null
                        ? CountryManager.Instance.GetMilitaryTechLevel(tag)
                        : 1;
                    _militaryTech[tag] = Mathf.Max(1, tech);
                }

                count++;
            }
        }

        foreach (string tag in _ownerToProvinces.Keys) EnsureTreasuryInitialized(tag);
        InitializeResearchCountries();
        RecordInitialStats();
        ActionPoints = new CountryActionPoints(this, mapManager, TurnManager.Instance?.CurrentTurn ?? 1);
        IsWorldInitialized = true;
        OnEconomyInitialized?.Invoke();

    }

    // Initialize once, after all owned provinces are indexed. Source JSON remains in legacy units.
    void EnsureTreasuryInitialized(string tag)
    {
        if (string.IsNullOrEmpty(tag) || _treasury.ContainsKey(tag)) return;

        double startingTreasury = GetStandardIncome(tag);
        if (!EconomyRules.Settings.StartWithStandardIncome)
        {
            float source = DEFAULT_STARTING_TREASURY;
            if (CountryManager.Instance != null && CountryManager.Instance.TryGetConfiguredTreasury(tag, out float configured)) source = configured;
            startingTreasury = EconomyRules.FromLegacy(source);
        }
        double capacity = GetTreasuryCapacity(tag);
        StoreClampedTreasury(tag, startingTreasury, capacity);
    }

    public void RecordInitialStats()
    {
        _initialStats.Clear();
        CountryManager countryManager = CountryManager.Instance;
        if (countryManager == null) return;

        foreach (KeyValuePair<string, CountryData> country in countryManager.GetAllCountries())
        {
            string tag = country.Key;
            _initialStats[tag] = (GetTotalPopulation(tag), GetTotalEconomy(tag));
        }
    }

    public void PrintBalancingReport()
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("=== 100. TUR SÄ°MÃœLASYON DENGELEME RAPORU ===");
        sb.AppendLine(string.Format("{0,-15} | {1,-20} | {2,-20}",
            "ÃœLKE", "NÃœFUS (BaÅŸlangÄ±Ã§ -> Son)", "EKONOMÄ° (BaÅŸlangÄ±Ã§ -> Son)"));
        sb.AppendLine("-------------------------------------------------------------------------");

        CountryManager countryManager = CountryManager.Instance;
        if (countryManager != null)
        {
            foreach (KeyValuePair<string, CountryData> country in countryManager.GetAllCountries())
            {
                string tag = country.Key;
                if (!_initialStats.TryGetValue(tag, out (int startPop, float startEco) initial)) continue;

                int finalPop = GetTotalPopulation(tag);
                float finalEco = GetTotalEconomy(tag);
                float popGrowth = initial.startPop > 0
                    ? ((float)(finalPop - initial.startPop) / initial.startPop) * 100f
                    : 0f;
                float ecoGrowth = initial.startEco > 0f
                    ? ((finalEco - initial.startEco) / initial.startEco) * 100f
                    : 0f;

                sb.AppendLine(string.Format("{0,-15} | {1,-20} | {2,-20}",
                    tag,
                    $"{initial.startPop} -> {finalPop} (%{popGrowth:F1})",
                    $"{initial.startEco:F0} -> {finalEco:F0} (%{ecoGrowth:F1})"));
            }
        }

        sb.AppendLine("============================================");
        Debug.Log(sb.ToString());
    }

    // â”€â”€ TurnManager Ã§aÄŸÄ±rÄ±r â”€â”€

    public void ProcessTurn()
    {
        int financeTurn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : processedFinanceTurn + 1;
        if (processedFinanceTurn == financeTurn) return;
        InitializeResearchCountries(); // Snapshot before the first growth of a new country.
        processedFinanceTurn = financeTurn; incomeSettled = false;
        pendingPopulationBudgets.Clear(); lastPopulationInvestments.Clear(); lastPopulationBirths.Clear();
        lastPeaceIncomePayments.Clear();
        pendingGrossIncome.Clear(); militaryShortfalls.Clear(); lastCivilExpenses.Clear();
        lastDebtRepayments.Clear();
        _lastIncome.Clear();
        _lastUpkeep.Clear();
        _lastTurnReports.Clear();

        DeterministicRandom.EnsureWorldSeed();

        turnNaturalDeltas.Clear();
        turnDiscardedBefore.Clear();
        foreach (string tag in _ownerToProvinces.Keys) turnDiscardedBefore[tag] = GetDiscardedTreasury(tag);
        // Her turda tÃ¼m eyaletleri bÃ¼yÃ¼t
        foreach (var runtime in _provinces.Values)
        {
            double before = EconomyRules.NonNegative(runtime.EconomyExact);
            runtime.GrowEconomy();
            var data = (mapManager != null ? mapManager : MapManager.Instance)?.GetProvince(runtime.Id);
            if (data?.IsLand == true && data.HasOwner)
            {
                turnNaturalDeltas.TryGetValue(data.OwnerTag, out double delta);
                turnNaturalDeltas[data.OwnerTag] = delta + EconomyRules.NonNegative(runtime.EconomyExact - before);
            }
            runtime.RecoverPopulationTurnState();
        }

        // Isyan zari vergi toplamadan once atilir; boylece huzursuzluk ve aktif
        // isyan ayni turdaki geliri/uretimi dogrudan etkiler.
        int currentTurn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 1;
        foreach (var entry in _ownerToProvinces)
        {
            foreach (string provinceId in entry.Value)
                if (_provinces.TryGetValue(provinceId, out ProvinceRuntimeData runtime))
                    TryTriggerRebellion(entry.Key, runtime, currentTurn);
        }

        CaptureTurnFinancePlans();
    }

    // â”€â”€ PUBLIC API â”€â”€

    public float GetTreasury(string tag) => (float)GetTreasuryExact(tag);
    public double GetDebtExact(string tag) => tag != null && _debt.TryGetValue(tag, out double v) ? v : 0d;
    public float GetDebt(string tag) => (float)GetDebtExact(tag);

    public bool SpendTreasury(string tag, float amount) => SpendTreasury(tag, (double)amount);
    public bool SpendTreasury(string tag, double amount)
    {
        if (string.IsNullOrEmpty(tag) || !EconomyRules.IsFinite(amount)) return false;
        if (amount < 0d) { CreditTreasury(tag, -amount); return true; }
        GetTreasuryCapacity(tag);
        if (!_treasury.ContainsKey(tag) || GetTreasuryExact(tag) < amount) return false;
        _treasury[tag] = GetTreasuryExact(tag) - amount;
        if (SoundEffectManager.IsLocalPlayer(tag) && (TurnManager.Instance == null || !TurnManager.Instance.IsTransitioning) && !SoundEffectManager.WasSpecificEffectPlayedThisFrame)
            SoundEffectManager.Play(SoundEffectManager.Effect.GoldPayment);
        OnTreasuryChanged?.Invoke(tag, GetTreasury(tag));
        return true;
    }

    public bool TransferTreasury(string fromTag, string toTag, float amount)
    {
        if (string.IsNullOrEmpty(fromTag) || string.IsNullOrEmpty(toTag) || fromTag == toTag ||
            !EconomyRules.IsFinite(amount) || amount <= 0f) return false;
        GetTreasuryCapacity(fromTag);
        if (GetTreasuryExact(fromTag) < amount) return false;
        _treasury[fromTag] = GetTreasuryExact(fromTag) - amount;
        if (SoundEffectManager.IsLocalPlayer(fromTag) && (TurnManager.Instance == null || !TurnManager.Instance.IsTransitioning) && !SoundEffectManager.WasSpecificEffectPlayedThisFrame)
            SoundEffectManager.Play(SoundEffectManager.Effect.GoldPayment);
        CreditTreasury(toTag, amount);
        OnTreasuryChanged?.Invoke(fromTag, GetTreasury(fromTag));
        return true;
    }

    /// <summary>Registers the army snapshot once. Upkeep never spends savings or creates credit.</summary>
    public void ApplyMilitaryUpkeep(string tag, float upkeepCost) => ApplyMilitaryUpkeep(tag, (double)upkeepCost);
    public void ApplyMilitaryUpkeep(string tag, double upkeepCost)
    {
        if (incomeSettled || string.IsNullOrEmpty(tag) || !EconomyRules.IsFinite(upkeepCost)) return;
        if (!_lastUpkeep.ContainsKey(tag)) _lastUpkeep[tag] = (float)Math.Max(0d, upkeepCost);
    }

    void ApplyMandatoryExpense(string tag, float upkeepCost)
    {
        if (string.IsNullOrEmpty(tag) || !EconomyRules.IsFinite(upkeepCost) || upkeepCost <= 0f) return;
        lastCivilExpenses[tag] = upkeepCost;
        CreditTreasury(tag, -(double)upkeepCost);
    }

    /// <summary>
    /// Tur kapanisinda faiz ve ekonomik stres cezalarini uygular.
    /// </summary>
    public void FinalizeTurnEconomy()
    {
        if (finalizedFinanceTurn == processedFinanceTurn) return;
        SettleTurnIncome();
        finalizedFinanceTurn = processedFinanceTurn;
        ClearDefeatedCountryBalances();

        foreach (var kv in _ownerToProvinces)
        {
            string tag = kv.Key;
            float income = _lastIncome.TryGetValue(tag, out float i) ? i : 0f;
            float upkeep = _lastUpkeep.TryGetValue(tag, out float u) ? u : 0f;
            float debtRepayment = lastDebtRepayments.TryGetValue(tag, out float paid) ? paid : 0f;

            // Negatif finans stresi: borc arttikca sadakat/moral/security baskilanir.
            float stress = Mathf.Clamp01(GetDebt(tag) / GetDebtCeiling(income)) * MAX_DEBT_STRESS;
            if (stress > 0f)
            {
                foreach (string pid in kv.Value)
                {
                    if (_provinces.TryGetValue(pid, out ProvinceRuntimeData r))
                    {
                        r.ApplyEconomicStress(stress);
                    }
                }
            }

            completedFinancePlans.TryGetValue(tag, out var plan);
            var rep = FinanceReport(plan); rep.tag = tag;
            rep.treasuryAfter = GetTreasury(tag); rep.debtAfter = GetDebt(tag); rep.stressLevel = stress;
            rep.treasuryCapacity = GetTreasuryCapacity(tag); rep.discarded = GetDiscardedTreasury(tag);
            rep.treasuryDiscarded = Math.Max(0d, GetDiscardedTreasury(tag) - (turnDiscardedBefore.TryGetValue(tag, out double discardedBefore) ? discardedBefore : 0d));
            float net = rep.net;
            _lastCompletedNet[tag] = net; _hasCompletedFinance.Add(tag);
            OnTreasuryReport?.Invoke(tag, income, upkeep, net);

            _lastTurnReports.Add(rep);
            OnTurnFinanceReportReady?.Invoke(rep);
        }
    }

    static float GetDebtCeiling(float income)
    {
        return Mathf.Max(MIN_DEBT_CEILING, Mathf.Max(0f, income) * DEBT_INCOME_CEILING_MULTIPLIER);
    }

    void ClearDefeatedCountryBalances()
    {
        List<string> tags = new List<string>(_treasury.Keys);
        foreach (string tag in tags)
        {
            if (_ownerToProvinces.TryGetValue(tag, out List<string> provinces) && provinces.Count > 0)
                continue;

            _debt[tag] = 0f;
            _treasury[tag] = 0f;
        }
    }

    void TryTriggerRebellion(string ownerTag, ProvinceRuntimeData province, int currentTurn)
    {
        if (province == null) return;
        if (province.RebellionState != RebellionState.None) return;
        if (currentTurn < province.RebellionCooldownUntilTurn) return;
        float risk = province.RebellionRisk;
        if (risk < RebellionRules.UnrestRiskThreshold) return;

        float chance = RebellionRules.GetChance(risk);
        float roll = DeterministicRandom.HashToUnit(currentTurn, province.Id, "Rebellion");
        if (roll >= chance) return;

        province.Loyalty = Mathf.Max(0f, province.Loyalty - 15f);
        province.SecurityLevel = Mathf.Max(0f, province.SecurityLevel - 10f);
        province.Morale = Mathf.Max(0f, province.Morale - 12f);
        RebellionState state = risk >= RebellionRules.ActiveRiskThreshold
            ? RebellionState.Active
            : RebellionState.Unrest;
        int rebelForce = state == RebellionState.Active
            ? RebellionRules.GetRebelForce(province.GetPopulationRecruitCap(), risk)
            : 0;
        province.StartRebellion(state, rebelForce, currentTurn);
        province.UpdateRebellionRisk();
        OnRebellionTriggered?.Invoke(ownerTag, province.Id, risk, state, rebelForce);
    }

    public ProvinceRuntimeData GetProvince(string id) =>
        _provinces.TryGetValue(id, out var r) ? r : null;

    public float GetTotalEconomy(string tag)
    {
        if (!_ownerToProvinces.TryGetValue(tag, out var ids)) return 0f;
        float total = 0f;
        foreach (string id in ids)
            if (_provinces.TryGetValue(id, out var r)) total += r.Economy;
        return total;
    }

    public int GetTotalPopulation(string tag)
    {
        if (!_ownerToProvinces.TryGetValue(tag, out var ids)) return 0;
        int total = 0;
        foreach (string id in ids)
            if (_provinces.TryGetValue(id, out var r)) total += r.Population;
        return total;
    }

    public int GetTotalTroops(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return 0;

        MapManager map = MapManager.Instance != null ? MapManager.Instance : mapManager;
        int total = 0;
        foreach (var entry in _provinces)
        {
            ProvinceRuntimeData runtime = entry.Value;
            if (runtime == null || runtime.Troops <= 0) continue;

            ProvinceData province = map?.GetProvince(entry.Key);
            if (province != null && !province.IsLand) continue;

            string troopOwnerTag = runtime.TroopOwnerTag;
            if (string.IsNullOrEmpty(troopOwnerTag))
                troopOwnerTag = province?.OwnerTag;

            if (troopOwnerTag == tag)
                total += runtime.Troops;
        }
        ArmyManager army = ArmyManager.Instance;
        if (army != null) total += army.GetAdditionalLandTroopCount(tag);
        return total;
    }

    public List<string> GetOwnedProvinces(string tag) =>
        _ownerToProvinces.TryGetValue(tag, out var list) ? list : new List<string>();

    public void TransferProvinceOwnership(string provinceId, string oldOwnerTag, string newOwnerTag)
    {
        if (string.IsNullOrEmpty(provinceId) || string.IsNullOrEmpty(newOwnerTag) ||
            (MapManager.Instance != null ? MapManager.Instance : mapManager)?.GetProvince(provinceId)?.IsLand != true) return;

        if (!string.IsNullOrEmpty(oldOwnerTag) && _ownerToProvinces.TryGetValue(oldOwnerTag, out var oldList))
        {
            oldList.Remove(provinceId);
            if (oldList.Count == 0)
            {
                // Devlet ortadan kalktiysa tasinabilir borcu da oyunda kalmamali.
                _treasury[oldOwnerTag] = 0f;
                _debt[oldOwnerTag] = 0f;
            }
        }

        if (!_ownerToProvinces.TryGetValue(newOwnerTag, out var newList))
        {
            newList = new List<string>();
            _ownerToProvinces[newOwnerTag] = newList;
        }
        if (!newList.Contains(provinceId)) newList.Add(provinceId);
        if (!string.IsNullOrEmpty(oldOwnerTag)) ownedReadViews.Remove(oldOwnerTag);
        ownedReadViews.Remove(newOwnerTag);

        InvalidateFinanceSnapshot(true);
        EnsureTreasuryInitialized(newOwnerTag);
        EnsureResearchInitialized(newOwnerTag);
        GetTreasuryCapacity(newOwnerTag);
        if (!string.IsNullOrEmpty(oldOwnerTag)) GetTreasuryCapacity(oldOwnerTag);
    }

    public void RebuildOwnershipIndexFromMap()
    {
        ownedReadViews.Clear();
        InvalidateFinanceSnapshot(true);
        _ownerToProvinces.Clear();
        MapManager mm = MapManager.Instance != null ? MapManager.Instance : mapManager;
        if (mm == null) return;

        foreach (ProvinceData pd in mm.GetAllProvinces())
        {
            if (pd == null || !pd.IsLand || string.IsNullOrEmpty(pd.OwnerTag)) continue;
            if (!_ownerToProvinces.TryGetValue(pd.OwnerTag, out List<string> list))
            {
                list = new List<string>();
                _ownerToProvinces[pd.OwnerTag] = list;
            }
            if (!list.Contains(pd.id))
                list.Add(pd.id);

            // Eski bir kayÄ±t hazine satÄ±rÄ±nÄ± iÃ§ermiyorsa mevcut sahibin yeni
            // oyun deÄŸerini kullan; kayÄ±t satÄ±rÄ± varsa LoadGame bunu hemen
            // ardÄ±ndan Ã¼zerine yazar.
            EnsureTreasuryInitialized(pd.OwnerTag);
        }
    }


    // ?? Asama 1 Yardimci Metotlar ??

    CoastalType DetectCoastalType(ProvinceData pd)
    {
        if (pd == null || pd.IsSea) return CoastalType.Inland;

        MapManager mm = MapManager.Instance;
        if (mm == null || pd.neighbors == null || pd.neighbors.Count == 0)
            return CoastalType.Inland;

        bool hasInnerSeaNeighbor = false;
        bool hasOpenSeaNeighbor = false;

        foreach (string nid in pd.neighbors)
        {
            ProvinceData n = mm.GetProvince(nid);
            if (n == null || !n.IsSea) continue;

            // Acik deniz id'leri ada bonusu icin daha guclu kabul edilir.
            if (!string.IsNullOrEmpty(n.id) && n.id.StartsWith("Acik_denizler_SEA_"))
                hasOpenSeaNeighbor = true;
            else
                hasInnerSeaNeighbor = true;
        }

        if (hasOpenSeaNeighbor) return CoastalType.CoastalOpenIsland;
        if (hasInnerSeaNeighbor) return CoastalType.CoastalInner;
        return CoastalType.Inland;
    }

    float GetCoastalGrowthBonus(CoastalType type)
    {
        switch (type)
        {
            case CoastalType.CoastalOpenIsland:
                return (float)EconomyRules.Settings.OpenSeaBonus;
            case CoastalType.CoastalInner:
                return (float)EconomyRules.Settings.CoastalBonus;
            default:
                return 0f;
        }
    }

    public int GetMilitaryTechLevel(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return 1;
        return _militaryTech.TryGetValue(tag, out int v) ? Mathf.Max(1, v) : 1;
    }

    public void SetMilitaryTechLevel(string tag, int level)
    {
        if (string.IsNullOrEmpty(tag)) return;
        _militaryTech[tag] = Mathf.Max(1, level);
    }

    public List<TurnFinanceReport> GetLastTurnReports()
    {
        return new List<TurnFinanceReport>(_lastTurnReports);
    }

    public Dictionary<string, ProvinceRuntimeData> GetAllProvinceRuntime()
    {
        return _provinces;
    }

    public Dictionary<string, float> GetAllTreasury()
    {
        var result = new Dictionary<string, float>();
        foreach (var pair in _treasury) result[pair.Key] = (float)pair.Value;
        return result;
    }

    public Dictionary<string, float> GetAllDebt()
    {
        var result = new Dictionary<string, float>();
        foreach (var entry in _debt) result[entry.Key] = (float)entry.Value;
        return result;
    }

    public Dictionary<string, int> GetAllMilitaryTech()
    {
        return new Dictionary<string, int>(_militaryTech);
    }

    public float GetLastIncome(string tag)
    {
        return !string.IsNullOrEmpty(tag) && _lastIncome.TryGetValue(tag, out float v) ? v : 0f;
    }

    public float GetGrossIncomeForRecruitment(string tag)
    {
        return GetCurrentGrossIncome(tag);
    }

    public float GetLastUpkeep(string tag)
    {
        return !string.IsNullOrEmpty(tag) && _lastUpkeep.TryGetValue(tag, out float v) ? v : 0f;
    }

    public float GetLastNet(string tag)
    {
        return !string.IsNullOrEmpty(tag) && _lastCompletedNet.TryGetValue(tag, out float net) ? net : 0f;
    }
    public bool CanRecruitTroops(string tag, float cost = 0f)
    {
        if (string.IsNullOrEmpty(tag)) return false;
        if (CountryManager.Instance?.countries == null || !CountryManager.Instance.countries.ContainsKey(tag)) return false;

        double grossIncome = GetCurrentGrossIncomeExact(tag);
        // Kuyruktaki birlikler henÃ¼z aktif olmadÄ±ÄŸÄ± iÃ§in barÄ±ÅŸ eÅŸiÄŸine dahil
        // edilmez. EÅŸik yalnÄ±zca mevcut aktif ordunun teorik bakÄ±mÄ±na bakar.
        double currentUpkeep = ArmyManager.Instance?.GetEstimatedUpkeepForCountryExact(tag) ?? 0d;
        double netIncome = grossIncome - currentUpkeep;

        bool atWar = DiplomacyManager.Instance != null && (DiplomacyManager.Instance.IsCountryAtWar(tag) || DiplomacyManager.Instance.IsCountryPreparingForWar(tag));

        if (ArmyManager.Instance != null && ArmyManager.Instance.GetProjectedUpkeepForCountryExact(tag) > grossIncome) return false;
        // Botun barış hedefini ve sivil gider sonrası sınırını üretim politikası denetler.
        if (atWar || tag != CountryManager.Instance.PlayerTag)
        {
            return GetTreasury(tag) >= cost;
        }
        else
        {
            return GetTreasury(tag) >= cost && netIncome > (grossIncome * 0.50f);
        }
    }
    public void SetTreasury(string tag, float value) => SetTreasury(tag, (double)value);
    public void SetTreasury(string tag, double value)
    {
        if (string.IsNullOrEmpty(tag) || !EconomyRules.IsFinite(value)) return;
        double capacity = GetTreasuryCapacity(tag);
        StoreClampedTreasury(tag, value, capacity);
        OnTreasuryChanged?.Invoke(tag, GetTreasury(tag));
    }

    public void SetDebt(string tag, float value) => SetDebt(tag, (double)value);
    public void SetDebt(string tag, double value)
    {
        if (string.IsNullOrEmpty(tag)) return;
        _debt[tag] = EconomyRules.NonNegative(value);
    }
    
    public class TurnFinanceReport
    {
        public string tag;
        public float income;
        public float upkeep;
        public float net;
        public float treasuryAfter;
        public float debtAfter;
        public float stressLevel;
        public double militaryShortfall;
        public float civilExpenses;
        public double treasuryCapacity, discarded;
        public double researchPayment, peaceIncomePayment, cashNetBeforeDebt, debtRepayment, cashNetAfterDebt;
        public double populationInvestment;
        public long populationBirths;
        public double taxIncome, farmIncome, portIncome, domesticIncome, tradeIncome, grossIncome;
        public double militaryDue, militaryPaid, buildingUpkeep, bureaucracyExpense, peacePayment;
        public double researchDesired, researchPaid, economicInvestmentDesired, economicInvestmentPaid;
        public double productiveInvestmentShare, extraGrowth, investmentEconomyDelta, totalEconomyDelta, investmentIncomeDelta;
        public double projectedIncomeWithoutInvestment, projectedIncomeWithInvestment, cashBeforeDebt, cashAfterDebt, treasuryDiscarded;
    }
}
