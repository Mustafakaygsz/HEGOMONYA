using System.Collections.Generic;

public partial class SaveGameManager
{
    static void RestoreMissingResearchReports(SaveData save)
    {
        if (save.researchStates == null) return;
        // JsonUtility round-trips null nested objects as zero-valued records.
        foreach (var state in save.researchStates)
        {
            var report = state?.lastReport;
            if (report != null && state.lastProcessedTurn == -1 && report.turn == 0
                && !report.fundedAsCivilExpense && report.grossIncome == 0d && report.availableIncome == 0d
                && report.requestedRate == 0d && report.requestedPayment == 0d && report.payment == 0d
                && report.actualRate == 0d && report.gain == 0d && report.scoreBefore == 0d && report.scoreAfter == 0d)
                state.lastReport = null;
        }
    }

    /// <summary>Preflight only: rejects malformed/future research data before any live world mutation.</summary>
    public static bool ValidateResearchSave(SaveData save, out string error)
    {
        error = "Geçersiz AR-GE kayıt verisi; dünya durumu değiştirilmedi.";
        if (save == null || save.currentTurn < 1 || save.researchSchemaVersion < 0
            || save.researchSchemaVersion > ResearchRules.SchemaVersion) return false;
        if (save.provinces != null)
        {
            var ids = new HashSet<string>();
            foreach (var province in save.provinces)
                if (province == null || string.IsNullOrWhiteSpace(province.id) || !ids.Add(province.id)
                    || !ResearchRules.Finite(province.economy) || !ResearchRules.Finite(province.economyExact)
                    || province.economy < 0d || province.economyExact < 0d || province.population < 0) return false;
        }
        var budgets = new HashSet<string>();
        if (save.managementBudgets != null)
            foreach (var budget in save.managementBudgets)
                if (string.IsNullOrWhiteSpace(budget.countryTag) || !budgets.Add(budget.countryTag)
                    || !ResearchRules.Finite(budget.taxRate) || !ResearchRules.Finite(budget.bureaucracyRate)
                    || !ResearchRules.Finite(budget.populationRate)
                    || !ResearchRules.Finite(budget.economicInvestmentRate) || budget.economicInvestmentRate < 0d || budget.economicInvestmentRate > 1d
                    || (save.researchSchemaVersion > 0 && (!ResearchRules.Finite(budget.researchRate)
                        || budget.researchRate < 0d || budget.researchRate > ResearchRules.MaxRate))) return false;
        if (save.researchSchemaVersion == 0)
        {
            if (save.researchStates != null && save.researchStates.Count > 0) return false;
            error = ""; return true;
        }
        if (save.researchStates == null) return false;
        var tags = new HashSet<string>();
        foreach (var state in save.researchStates)
            if (!ResearchRules.ValidateState(state, save.currentTurn, out _) || !tags.Add(state.countryTag)) return false;
        error = ""; return true;
    }

    static void MigrateLegacyResearchBudgets(SaveData save)
    {
        if (save.researchSchemaVersion != 0 || save.managementBudgets == null) return;
        for (int i = 0; i < save.managementBudgets.Count; i++)
        {
            var budget = save.managementBudgets[i];
            budget.researchRate = ResearchRules.DefaultRate;
            save.managementBudgets[i] = budget;
        }
    }
}
