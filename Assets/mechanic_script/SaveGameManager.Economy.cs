using System.Collections.Generic;

public partial class SaveGameManager
{
    /// <summary>In-memory load migration only. Missing version is the legacy money scale.</summary>
    public static bool MigrateMoneyScale(SaveData save)
    {
        if (save == null || save.moneyScaleVersion > EconomyRules.MoneyScaleVersion || save.moneyScaleVersion < 0) return false;
        if (save.moneyScaleVersion == EconomyRules.MoneyScaleVersion) return true;
        ScaleEntries(save.treasury);
        ScaleEntries(save.debt);
        ScaleEntries(save.peaceReparations);
        if (save.diplomacy?.militaryBudgets != null)
            foreach (var budget in save.diplomacy.militaryBudgets)
                if (budget != null) budget.remaining = (float)EconomyRules.FromLegacy(budget.remaining);
        if (save.recruitQueue != null)
            foreach (var order in save.recruitQueue)
                if (order != null) order.paidCost = (float)EconomyRules.FromLegacy(order.paidCost);
        if (save.buildings != null)
            foreach (var order in save.buildings)
                if (order != null) order.paidCost = EconomyRules.FromLegacy(order.paidCost);
        if (save.wars != null)
            foreach (var war in save.wars)
                if (war != null)
                {
                    war.firstStartingIncome = (float)EconomyRules.FromLegacy(war.firstStartingIncome);
                    war.secondStartingIncome = (float)EconomyRules.FromLegacy(war.secondStartingIncome);
                    war.firstPeaceIncome = (float)EconomyRules.FromLegacy(war.firstPeaceIncome);
                    war.secondPeaceIncome = (float)EconomyRules.FromLegacy(war.secondPeaceIncome);
                }
        save.moneyScaleVersion = EconomyRules.MoneyScaleVersion;
        return true;
    }
    static void ScaleEntries(List<FloatEntry> entries)
    {
        if (entries == null) return;
        foreach (var entry in entries)
            if (entry != null) entry.value = EconomyRules.FromLegacy(entry.value);
    }
}
