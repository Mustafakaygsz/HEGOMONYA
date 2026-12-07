using System.Collections.Generic;
using UnityEngine;

public partial class EconomyManager
{
    // Separate from ordinary credit: bot upkeep must never erase treaty debt.
    readonly Dictionary<string, double> peaceReparationsDebt = new Dictionary<string, double>();
    public float GetPeaceReparationsDebt(string tag)
        => (float)GetPeaceReparationsDebtExact(tag);
    double GetPeaceReparationsDebtExact(string tag) => tag != null && peaceReparationsDebt.TryGetValue(tag, out double value) ? value : 0d;
    public float GetPeaceAdjustedTreasury(string tag) => GetTreasury(tag) - GetPeaceReparationsDebt(tag);

    public bool CanTransferPeaceReparations(string payer, string receiver, float amount)
    {
        if (string.IsNullOrEmpty(payer) || string.IsNullOrEmpty(receiver) || payer == receiver ||
            float.IsNaN(amount) || float.IsInfinity(amount) || amount < 0f) return false;
        float credit = GetTreasury(receiver) + amount;
        float debt = GetPeaceReparationsDebt(payer) + Mathf.Max(0, amount - GetTreasury(payer));
        return !float.IsNaN(credit) && !float.IsInfinity(credit) && !float.IsNaN(debt) && !float.IsInfinity(debt);
    }

    public bool TransferPeaceReparations(string payer, string receiver, float amount)
    {
        if (!CanTransferPeaceReparations(payer, receiver, amount)) return false;
        double available = System.Math.Max(0d, GetTreasuryExact(payer));
        double cash = System.Math.Min(available, amount);
        _treasury[payer] = GetTreasuryExact(payer) - cash;
        peaceReparationsDebt[payer] = GetPeaceReparationsDebtExact(payer) + amount - cash;
        CreditTreasury(receiver, amount);
        OnTreasuryChanged?.Invoke(payer, GetTreasury(payer));
        return true;
    }

    double RepayPeaceReparations(string tag, double income)
    {
        double paid = System.Math.Min(System.Math.Max(0d, income), GetPeaceReparationsDebtExact(tag));
        if (paid > 0) peaceReparationsDebt[tag] = System.Math.Max(0d, GetPeaceReparationsDebtExact(tag) - paid);
        return income - paid;
    }

    public List<SaveGameManager.FloatEntry> ExportPeaceReparations()
    {
        var result = new List<SaveGameManager.FloatEntry>();
        foreach (var pair in peaceReparationsDebt)
            if (pair.Value > 0) result.Add(new SaveGameManager.FloatEntry { key = pair.Key, value = pair.Value });
        return result;
    }

    public void ImportPeaceReparations(List<SaveGameManager.FloatEntry> entries)
    {
        peaceReparationsDebt.Clear();
        if (entries == null) return;
        foreach (var entry in entries)
            if (entry != null && !string.IsNullOrEmpty(entry.key) && entry.value > 0 && EconomyRules.IsFinite(entry.value))
                peaceReparationsDebt[entry.key] = entry.value;
    }
}
