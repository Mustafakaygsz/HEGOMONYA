using System;
using System.Collections.Generic;
using UnityEngine;

[Serializable]
public class CountryActionPointState
{
    public string countryTag;
    public float hp, dp;
}

[Serializable]
public class ActionPointSaveState
{
    public int schemaVersion = 1;
    public int renewedTurn;
    public List<CountryActionPointState> countries = new List<CountryActionPointState>();
}

public struct ActionPointView
{
    public float HP, DP, HPPerTurn, DPPerTurn;
    public int MaxHP, MaxDP;
}

// Owned by EconomyManager. No GameObject, singleton, scene reference or UI wiring.
public sealed class CountryActionPoints
{
    sealed class Balance
    {
        public float hp, dp;
        public ActionPointView capacity;
    }
    readonly Dictionary<string, Balance> balances = new Dictionary<string, Balance>();
    readonly EconomyManager economy;
    readonly MapManager map;
    int renewedTurn;
    public static CountryActionPoints Current => EconomyManager.Instance?.ActionPoints;
    public static event Action<string> Changed;
    public int RenewedTurn => renewedTurn;
    void NotifyChanged(string tag) { FinanceWorldRevision.ReadChanged(); Changed?.Invoke(tag); }

    public CountryActionPoints(EconomyManager economy, MapManager map, int turn)
    {
        this.economy = economy; this.map = map;
        renewedTurn = Mathf.Max(1, turn);
        RefreshCapacities();
    }
    ActionPointView Capacity(string tag)
    {
        int count = 0; float totalEconomy = 0f, population = 0f;
        if (economy != null && map != null)
            foreach (string id in economy.GetOwnedProvinces(tag))
            {
                if (map.GetProvince(id)?.IsLand != true) continue;
                count++;
                var runtime = economy.GetProvince(id);
                if (runtime == null) continue;
                totalEconomy += Mathf.Max(0f, runtime.Economy);
                population += Mathf.Max(0, runtime.Population);
            }
        int maxHP = ActionPointRules.MaxHP(count, totalEconomy, population);
        int maxDP = ActionPointRules.MaxDP(count, totalEconomy);
        return new ActionPointView { MaxHP = maxHP, MaxDP = maxDP,
            HPPerTurn = ActionPointRules.OneDecimal(ActionPointRules.HPPerTurn(maxHP, totalEconomy)),
            DPPerTurn = ActionPointRules.OneDecimal(Mathf.Max(0f, ActionPointRules.DPPerTurn(maxDP, totalEconomy,
                DiplomacyManager.Instance?.IsCountryAtWar(tag) == true) - (DiplomacyManager.Instance?.GetDiplomaticUpkeep(tag) ?? 0f))) };
    }
    Balance Get(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return null;
        if (!balances.TryGetValue(tag, out var balance))
        {
            var capacity = Capacity(tag);
            balance = new Balance { capacity = capacity,
                hp = ActionPointRules.StartHP(capacity.MaxHP), dp = ActionPointRules.StartDP(capacity.MaxDP) };
            balances.Add(tag, balance);
        }
        return balance;
    }
    public void RefreshCapacities()
    {
        if (CountryManager.Instance?.countries != null)
            foreach (string tag in CountryManager.Instance.countries.Keys) Get(tag);
        foreach (var entry in balances)
        {
            var balance = entry.Value;
            balance.capacity = Capacity(entry.Key);
            balance.hp = ActionPointRules.OneDecimal(Mathf.Min(balance.hp, balance.capacity.MaxHP));
            balance.dp = ActionPointRules.OneDecimal(Mathf.Min(balance.dp, balance.capacity.MaxDP));
        }
        FinanceWorldRevision.ReadChanged();
    }
    public void BeginTurn(int turn)
    {
        // Repeated UI/start/load callbacks cannot grant extra points.
        if (turn <= renewedTurn) return;
        RefreshCapacities();
        foreach (var balance in balances.Values)
        {
            balance.hp = ActionPointRules.OneDecimal(Mathf.Min(balance.capacity.MaxHP, balance.hp + balance.capacity.HPPerTurn));
            balance.dp = ActionPointRules.OneDecimal(Mathf.Min(balance.capacity.MaxDP, balance.dp + balance.capacity.DPPerTurn));
        }
        renewedTurn = turn;
        NotifyBalancesChanged();
    }
    public ActionPointView GetView(string tag, bool currentCapacity = false)
    {
        if (string.IsNullOrEmpty(tag)) return default;
        if (!balances.TryGetValue(tag, out var balance))
        {
            var initial = Capacity(tag);
            initial.HP = ActionPointRules.StartHP(initial.MaxHP);
            initial.DP = ActionPointRules.StartDP(initial.MaxDP);
            return initial;
        }
        // UI may request current metrics (e.g. the war DP penalty) without changing stored balances.
        var view = currentCapacity ? Capacity(tag) : balance.capacity;
        view.HP = balance.hp; view.DP = balance.dp;
        return view;
    }
    public bool CanSpendHP(string tag, float amount) => !string.IsNullOrEmpty(tag) && Valid(amount) && GetView(tag).HP >= ActionPointRules.OneDecimal(amount);
    public bool CanSpendDP(string tag, float amount) => !string.IsNullOrEmpty(tag) && Valid(amount) && GetView(tag).DP >= ActionPointRules.OneDecimal(amount);
    static bool Valid(float amount) => !float.IsNaN(amount) && !float.IsInfinity(amount) && amount >= 0f;
    public bool TrySpendHP(string tag, float amount)
    {
        if (!CanSpendHP(tag, amount)) return false;
        var balance = Get(tag);
        balance.hp = ActionPointRules.OneDecimal(balance.hp - ActionPointRules.OneDecimal(amount));
        NotifyChanged(tag); return true;
    }
    public bool TrySpendDP(string tag, float amount)
    {
        if (!CanSpendDP(tag, amount)) return false;
        var balance = Get(tag);
        balance.dp = ActionPointRules.OneDecimal(balance.dp - ActionPointRules.OneDecimal(amount));
        NotifyChanged(tag); return true;
    }
    public void RefundHP(string tag, float amount, int paidTurn)
    {
        if (!Valid(amount) || paidTurn != renewedTurn) return;
        var balance = Get(tag);
        if (balance == null) return;
        balance.hp = ActionPointRules.OneDecimal(Mathf.Min(balance.capacity.MaxHP, balance.hp + ActionPointRules.OneDecimal(amount)));
        NotifyChanged(tag);
    }
    public ActionPointSaveState ExportState()
    {
        var state = new ActionPointSaveState { renewedTurn = renewedTurn };
        var tags = new List<string>(balances.Keys); tags.Sort(StringComparer.Ordinal);
        foreach (string tag in tags) state.countries.Add(new CountryActionPointState
            { countryTag = tag, hp = balances[tag].hp, dp = balances[tag].dp });
        return state;
    }
    public static bool IsValidSave(ActionPointSaveState state, int turn)
    {
        if (state == null) return true; // Legacy saves start at one third; no retroactive regeneration.
        if (state.schemaVersion != 1 || state.renewedTurn < 1 || state.renewedTurn > Mathf.Max(1, turn)
            || state.countries == null) return false;
        var tags = new HashSet<string>();
        foreach (var entry in state.countries)
            if (entry == null || string.IsNullOrEmpty(entry.countryTag) || !tags.Add(entry.countryTag)
                || !Valid(entry.hp) || !Valid(entry.dp) || entry.hp > 25f || entry.dp > 18f) return false;
        return true;
    }
    public void ImportState(ActionPointSaveState state, int turn)
    {
        if (!IsValidSave(state, turn)) return;
        balances.Clear(); renewedTurn = Mathf.Max(1, turn); RefreshCapacities();
        if (state != null) foreach (var entry in state.countries)
        {
            var balance = Get(entry.countryTag);
            balance.hp = ActionPointRules.OneDecimal(Mathf.Min(balance.capacity.MaxHP, entry.hp));
            balance.dp = ActionPointRules.OneDecimal(Mathf.Min(balance.capacity.MaxDP, entry.dp));
        }
        NotifyBalancesChanged();
    }
    void NotifyBalancesChanged()
    {
        if (Changed == null) return;
        // Snapshot keys so subscribers cannot invalidate the iteration by requesting a new country.
        foreach (string tag in new List<string>(balances.Keys)) NotifyChanged(tag);
    }
}
