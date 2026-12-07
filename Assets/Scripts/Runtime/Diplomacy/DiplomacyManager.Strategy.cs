using System;
using System.Collections.Generic;
using Hegemonya.Diplomacy;
using UnityEngine;

public partial class DiplomacyManager
{
    // Eski JSON alanının tipi korunur; bu rezervler artık geri yüklenmez veya harcanmaz.
    [Serializable]
    public sealed class MilitaryBudgetSnapshot
    {
        public string countryTag;
        public int turn;
        public float remaining;
    }

    // Actual alliance components, independent of scenario labels. Recomputed from saved pacts.
    public Dictionary<string, string> GetPowerBlocLeaders()
    {
        var result = new Dictionary<string, string>();
        var countries = CountryManager.Instance;
        if (countries?.countries == null) return result;
        var tags = GetCountryTags(countries);
        var links = new Dictionary<string, List<string>>();
        foreach (string tag in tags) links[tag] = new List<string>();
        foreach (string pair in _alliances)
            if (TrySplitPairKey(pair, out string a, out string b) && links.ContainsKey(a) && links.ContainsKey(b))
            { links[a].Add(b); links[b].Add(a); }
        var queue = new Queue<string>();
        foreach (string tag in tags)
        {
            if (result.ContainsKey(tag)) continue;
            // Sorted traversal chooses a stable identity; it is not a forced overlord.
            result[tag] = tag; queue.Enqueue(tag);
            while (queue.Count > 0)
            {
                string member = queue.Dequeue();
                foreach (string neighbor in links[member])
                    if (!result.ContainsKey(neighbor)) { result[neighbor] = tag; queue.Enqueue(neighbor); }
            }
        }
        return result;
    }

}
