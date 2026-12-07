using System;
using System.Collections.Generic;

/// <summary>Scene-independent peace rules. All monetary/point limits are proportional.</summary>
public static class PeaceNegotiationRules
{
    public static double Normalize(double value, double min, double max)
        => max <= min ? 0d : Math.Max(0d, Math.Min(1d, (value - min) / (max - min)));

    public static double ProvinceValue(double economy, double population,
        double minEconomy, double maxEconomy, double minPopulation, double maxPopulation)
        => .65d * Normalize(economy, minEconomy, maxEconomy)
         + .35d * Normalize(population, minPopulation, maxPopulation);

    public static int ProvincePoints(double value, double minValue, double maxValue)
        => 1 + Math.Min(19, (int)Math.Floor(Normalize(value, minValue, maxValue) * 20d));

    // Bounds are percentiles of log(1 + value), not percentiles of raw values.
    // Interpolating before taking the logarithm gives a different result.
    public static double QuantileSorted(IList<double> sortedValues, double fraction)
    {
        if (sortedValues == null || sortedValues.Count == 0) return 0d;
        double index = (sortedValues.Count - 1) * Math.Max(0d, Math.Min(1d, fraction));
        int lower = (int)Math.Floor(index), upper = (int)Math.Ceiling(index);
        return sortedValues[lower] + (sortedValues[upper] - sortedValues[lower]) * (index - lower);
    }

    public static double LogProvinceValue(double economy, double population,
        double lowLogEconomy, double highLogEconomy, double lowLogPopulation, double highLogPopulation)
        => .65d * Normalize(Math.Log(1d + Math.Max(0d, economy)), lowLogEconomy, highLogEconomy)
         + .35d * Normalize(Math.Log(1d + Math.Max(0d, population)), lowLogPopulation, highLogPopulation);

    // First three wars are counted per country pair, as in the existing war history.
    public static double TerritoryShare(double winnerPower, double loserPower, int warNumber)
    {
        double ratio = Math.Max(0d, loserPower) / Math.Max(1d, winnerPower);
        double share = ratio >= .9d ? .45d : .45d + .55d * Math.Min(1d, (.9d - ratio) / .7d);
        if (warNumber <= 3 && ratio > .2d) share = Math.Min(share, .999999d);
        return share;
    }

    public static int Budget(int countryPoints, int occupiedPoints, double share)
        => Math.Max(0, Math.Min(occupiedPoints, (int)Math.Floor(countryPoints * share + 1e-9d)));

    public static double PointRatio(int earned, int maximum)
        => maximum <= 0 ? 0d : Math.Max(0d, Math.Min(1d, earned / (double)maximum));

    public static int Cost(int countryPoints, double share)
        => Math.Max(1, (int)Math.Ceiling(countryPoints * share));

    // Hash uses no session-dependent string.GetHashCode or mutable random stream.
    public static int Duration(string first, string second, int turn, string purpose)
    {
        uint hash = 2166136261;
        string key = first + ":" + second + ":" + turn + ":" + purpose;
        unchecked { foreach (char c in key) hash = (hash ^ c) * 16777619; }
        return 30 + (int)(hash % 5) * 5;
    }

    public sealed class Province
    {
        public string id;
        public int points;
        public bool coastal, border;
        public double distance;
        public readonly List<string> neighbors = new List<string>();
        // Eligible land destinations across exactly one adjacent sea province.
        // Sea provinces themselves never enter the candidate set.
        public readonly List<string> seaNeighbors = new List<string>();
    }

    /// <summary>Multi-source breadth-first waves; no jump across an unaffordable gap.</summary>
    public static List<string> Select(IList<Province> candidates, int budget)
    {
        var result = new List<string>();
        var remaining = new Dictionary<string, Province>(StringComparer.Ordinal);
        var wave = new List<Province>();
        foreach (var p in candidates)
        {
            remaining[p.id] = p;
            if (p.border) wave.Add(p);
        }
        bool overseas = wave.Count == 0;
        var seaWave = new HashSet<string>(StringComparer.Ordinal);
        if (overseas)
        {
            Province seed = null;
            foreach (var p in candidates)
                if (p.coastal && p.points <= budget && (seed == null || p.distance < seed.distance ||
                    (p.distance == seed.distance && string.CompareOrdinal(p.id, seed.id) < 0))) seed = p;
            if (seed != null) wave.Add(seed);
        }
        while (wave.Count > 0)
        {
            wave.Sort((a, b) => {
                int sea = overseas ? seaWave.Contains(b.id).CompareTo(seaWave.Contains(a.id)) : 0;
                if (sea != 0) return sea;
                int coast = overseas ? b.coastal.CompareTo(a.coastal) : 0;
                return coast != 0 ? coast : string.CompareOrdinal(a.id, b.id);
            });
            var next = new List<Province>();
            var queued = new HashSet<string>();
            var nextSeaWave = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in wave)
            {
                if (!remaining.Remove(p.id) || p.points > budget) continue;
                result.Add(p.id);
                budget -= p.points;
                if (overseas)
                    foreach (string id in p.seaNeighbors)
                        if (remaining.TryGetValue(id, out Province coast) && coast.coastal)
                        {
                            // A second route may promote an already queued land neighbor.
                            nextSeaWave.Add(id);
                            if (queued.Add(id)) next.Add(coast);
                        }
                foreach (string id in p.neighbors)
                    if (remaining.TryGetValue(id, out Province neighbor) && queued.Add(id)) next.Add(neighbor);
            }
            wave = next;
            seaWave = nextSeaWave;
        }
        return result;
    }
}

[Serializable]
public sealed class PeaceTreatyTerms
{
    public string firstTag, secondTag, beneficiaryTag;
    public int startedTurn;
    public List<string> provinceIds = new List<string>();
    public bool reparations, militaryAccess, nonAggression;
}

public sealed class PeaceConferenceView
{
    public string firstTag, secondTag, beneficiaryTag, payerTag;
    public int startedTurn, budget, countryPoints, occupiedPoints, accessTurns, pactTurns;
    public int firstNegotiationPoints, secondNegotiationPoints;
    public int firstMaxNegotiationPoints, secondMaxNegotiationPoints;
    public int reparationsCost, accessCost, pactCost;
    public float reparationsAmount, balance;
    public bool ready;
    public int firstCasualties, secondCasualties, firstTerritoryDelta, secondTerritoryDelta;
    public int firstPopulationLoss, secondPopulationLoss;
    public float firstEconomyLoss, secondEconomyLoss;
}
