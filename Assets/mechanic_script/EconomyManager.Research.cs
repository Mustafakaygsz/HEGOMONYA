using System;
using System.Collections.Generic;
using UnityEngine;

public partial class EconomyManager
{
    readonly Dictionary<string, CountryResearchState> researchStates = new Dictionary<string, CountryResearchState>();
    readonly Dictionary<string, double> lastPeaceIncomePayments = new Dictionary<string, double>();

    public CountryResearchState GetResearchState(string tag) => tag != null && researchStates.TryGetValue(tag, out var state) ? state.Copy() : null;
    public double GetResearchScore(string tag) => GetResearchState(tag)?.score ?? ResearchRules.MinScore;
    public ResearchTurnReport GetLastResearchReport(string tag) => tag != null && researchStates.TryGetValue(tag, out var state) ? state.lastReport?.Copy() : null;
    public double GetLastResearchPayment(string tag) => tag != null && researchStates.TryGetValue(tag, out var state)
        && state.lastProcessedTurn == processedFinanceTurn ? state.lastReport?.payment ?? 0d : 0d;
    public double GetLastPeaceIncomePayment(string tag) => tag != null && lastPeaceIncomePayments.TryGetValue(tag, out double value) ? value : 0d;

    public void SetResearchInvestmentRate(string tag, double rate)
    {
        if (string.IsNullOrEmpty(tag)) return;
        var budget = GetManagementBudget(tag);
        budget.researchRate = ResearchRules.ClampRate(rate);
        _managementBudgets[tag] = budget;
        InvalidateFinanceSnapshot();
        OnTreasuryChanged?.Invoke(tag, GetTreasury(tag));
    }

    int ResearchProvinceCount(string tag)
    {
        if (tag == null || !_ownerToProvinces.TryGetValue(tag, out var ids)) return 0;
        int count = 0;
        MapManager map = mapManager != null ? mapManager : MapManager.Instance;
        foreach (string id in ids)
        {
            var p = map?.GetProvince(id);
            if (p != null && p.IsLand && p.OwnerTag == tag) count++;
        }
        return count;
    }

    void EnsureResearchInitialized(string tag)
    {
        if (string.IsNullOrEmpty(tag) || researchStates.ContainsKey(tag) || ResearchProvinceCount(tag) <= 0) return;
        double economy = 0d, population = 0d;
        MapManager map = mapManager != null ? mapManager : MapManager.Instance;
        foreach (string id in _ownerToProvinces[tag])
        {
            var p = map?.GetProvince(id);
            if (p == null || !p.IsLand || p.OwnerTag != tag || !_provinces.TryGetValue(id, out var runtime)) continue;
            economy += runtime.EconomyExact;
            population += runtime.Population;
        }
        researchStates[tag] = ResearchRules.Create(tag, economy, population, out bool invalid);
        if (invalid) Debug.LogWarning($"[AR-GE] {tag}: geçersiz başlangıç ekonomi/nüfus verisi; A=1,00, D=0, K=0,90 kullanıldı.");
    }
    void InitializeResearchCountries()
    {
        foreach (string tag in _ownerToProvinces.Keys) EnsureResearchInitialized(tag);
    }

    public ResearchTurnReport GetResearchBudgetPreview(string tag) => GetCountryFinancePlan(tag)?.Research;

    // Policy selection is a pure planning step: settlement applies this exact report.
    ResearchTurnReport PlanResearch(string tag, double gross, double available, double selectedRate, int turn, bool fundAsCivilExpense)
    {
        researchStates.TryGetValue(tag, out var state);
        return ResearchRules.Preview(state, ResearchProvinceCount(tag), gross, available, selectedRate, turn, fundAsCivilExpense);
    }
    void ApplyPlannedResearch(CountryFinancePlan plan)
    {
        if (!researchStates.TryGetValue(plan.Tag, out var state) || state.lastProcessedTurn >= plan.Turn) return;
        var report = plan.Research; if (report == null) return;
        state.score = report.scoreAfter; state.lastProcessedTurn = plan.Turn; state.lastReport = report;
        if (CountryManager.Instance != null && plan.Tag != CountryManager.Instance.PlayerTag)
        {
            var budget = GetManagementBudget(plan.Tag); budget.researchRate = report.requestedRate;
            _managementBudgets[plan.Tag] = budget;
        }
    }

    public bool CheckBuildingResearch(string tag, BuildingKind kind, int targetLevel, out string reason)
        => CheckResearch(tag, ResearchRules.BuildingThreshold(kind, targetLevel),
            ResearchRules.BuildingName(kind) + " Seviye " + targetLevel, out reason);
    public bool CheckUnitResearch(string tag, int tier, bool ship, out string reason)
        => CheckResearch(tag, ResearchRules.UnitThreshold(tier, ship), (ship ? "Gemi" : "Asker") + " Seviye " + tier, out reason);
    bool CheckResearch(string tag, double threshold, string subject, out string reason)
    {
        if (tag == null || !researchStates.TryGetValue(tag, out var state) || !state.initialized)
        { reason = "Ülkenin AR-GE başlangıç kaydı hazır değil."; return false; }
        reason = ResearchRules.Requirement(subject, threshold, state.score);
        return ResearchRules.Unlocked(state.score, threshold);
    }

    public List<CountryResearchState> ExportResearchStates()
    {
        var result = new List<CountryResearchState>();
        foreach (var state in researchStates.Values) result.Add(state.Copy());
        result.Sort((a, b) => string.CompareOrdinal(a.countryTag, b.countryTag));
        return result;
    }
    public bool ImportResearchStates(List<CountryResearchState> states, int currentTurn, bool legacy = false)
    {
        if (!legacy)
        {
            if (states == null) return false;
            var tags = new HashSet<string>();
            foreach (var state in states)
                if (!ResearchRules.ValidateState(state, currentTurn, out _) || !tags.Add(state.countryTag)) return false;
            foreach (string tag in _ownerToProvinces.Keys)
                if (ResearchProvinceCount(tag) > 0 && !tags.Contains(tag)) return false;
        }
        researchStates.Clear(); InvalidateFinanceSnapshot();
        if (legacy)
        {
            InitializeResearchCountries();
            foreach (var state in researchStates.Values) state.lastProcessedTurn = currentTurn - 1;
        }
        else foreach (var state in states) researchStates[state.countryTag] = state.Copy();
        // Saved games are outside transitions: the next economy cycle is currentTurn.
        processedFinanceTurn = finalizedFinanceTurn = currentTurn - 1;
        incomeSettled = true; pendingGrossIncome.Clear(); lastPeaceIncomePayments.Clear();
        return true;
    }
}
