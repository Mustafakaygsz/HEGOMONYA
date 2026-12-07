using System;
using System.Collections.Generic;
using System.Globalization;

[Serializable]
public sealed class CountryResearchState
{
    public string countryTag;
    public double score, initialEconomy, initialPopulation, development, infrastructure;
    public bool initialized;
    public int lastProcessedTurn = -1;
    public ResearchTurnReport lastReport;
    public CountryResearchState Copy()
    {
        var copy = (CountryResearchState)MemberwiseClone();
        copy.lastReport = lastReport?.Copy();
        return copy;
    }
}

[Serializable]
public sealed class ResearchTurnReport
{
    public int turn;
    public bool fundedAsCivilExpense;
    public double grossIncome, availableIncome, requestedRate, requestedPayment, payment, actualRate, gain;
    public double scoreBefore, scoreAfter;
    public ResearchTurnReport Copy() => (ResearchTurnReport)MemberwiseClone();
}

/// <summary>Dimensionless, deterministic rules. Never converts money or changes combat statistics.</summary>
public static class ResearchRules
{
    public const int SchemaVersion = 1;
    public const double MinScore = 1d, MaxScore = 5d, DefaultRate = .10d, MaxRate = .20d;
    static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    // BuildingKind persisted IDs: Port, Lighthouse, Castle, Headquarters, Watchtower, ArmyCamp, Farm.
    // Gemi 1 (AR-GE 2.00) için gereken üç seviye-2 tesis ek araştırma istemez.
    static readonly double[][] Buildings = {
        new[] { 1d, 2d, 3.2d, 4.5d }, new[] { 1d, 2d, 3.1d, 4.2d },
        new[] { 1d, 2.3d, 3.3d, 4.4d }, new[] { 1d, 2d, 3.4d, 4.6d },
        new[] { 1d, 2d, 2.9d, 3.9d }, new[] { 1d, 2.2d }, new[] { 1d, 1.8d, 2.6d, 3.5d, 4.8d }
    };
    static readonly string[] Names = { "Liman", "Deniz Feneri", "Kale", "Ordugâh", "Gözetleme Kulesi", "Ordu Kampı", "Çiftlik" };
    static readonly double[] Soldiers = { 1d, 2.5d, 4.7d }, Ships = { 2d, 3.5d, 5d };
    static readonly double[] Milestones = BuildMilestones();
    static double[] BuildMilestones()
    {
        var values = new SortedSet<double>();
        foreach (var levels in Buildings) foreach (double threshold in levels) values.Add(threshold);
        foreach (double threshold in Soldiers) values.Add(threshold);
        foreach (double threshold in Ships) values.Add(threshold);
        var result = new double[values.Count]; values.CopyTo(result); return result;
    }

    public static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    public static double ClampRate(double value) => Finite(value) ? Math.Max(0d, Math.Min(MaxRate, value)) : 0d;
    public static int VisibleHundredths(double score) => (int)Math.Floor(
        (Finite(score) ? Math.Max(MinScore, Math.Min(MaxScore, score)) : MinScore) * 100d + 1e-9d);
    public static string FormatScore(double score) => (VisibleHundredths(score) / 100d).ToString("F2", Turkish);
    public static bool Unlocked(double score, double threshold) => Finite(score) && Finite(threshold)
        && threshold >= MinScore && threshold <= MaxScore
        && VisibleHundredths(score) >= (int)Math.Round(threshold * 100d, MidpointRounding.ToEven);
    public static double BuildingThreshold(BuildingKind kind, int targetLevel)
    {
        int index = (int)kind;
        return index >= 0 && index < Buildings.Length && targetLevel > 0 && targetLevel <= Buildings[index].Length
            ? Buildings[index][targetLevel - 1] : double.NaN;
    }
    public static double UnitThreshold(int tier, bool ship) => tier >= 1 && tier <= 3
        ? (ship ? Ships : Soldiers)[tier - 1] : double.NaN;
    public static string BuildingName(BuildingKind kind) => (int)kind >= 0 && (int)kind < Names.Length ? Names[(int)kind] : "Geçersiz bina";
    public static string Requirement(string subject, double threshold, double score) => Finite(threshold)
        ? $"{subject} için AR-GE {FormatScore(threshold)} gerekli. Mevcut: {FormatScore(score)}."
        : "Desteklenmeyen araştırma seviyesi.";
    public static CountryResearchState Create(string tag, double economy, double population, out bool invalidSnapshot)
    {
        invalidSnapshot = !Finite(economy) || !Finite(population) || economy <= 0d || population <= 0d;
        double d = 0d;
        if (!invalidSnapshot)
        {
            double q = economy / population;
            invalidSnapshot = !Finite(q) || q <= 0d;
            if (!invalidSnapshot) d = Math.Max(0d, Math.Min(1d, Math.Log(q / .02d) / Math.Log(.55d / .02d)));
        }
        return new CountryResearchState { countryTag = tag, initialized = true,
            initialEconomy = Finite(economy) ? Math.Max(0d, economy) : 0d,
            initialPopulation = Finite(population) ? Math.Max(0d, population) : 0d,
            development = d, infrastructure = .90d + .20d * d,
            score = Math.Round(1d + .60d * d, 2, MidpointRounding.ToEven) };
    }
    public static double Coordination(int provinces) => 1d / (1d + .025d *
        (Math.Log(Math.Max(1d, provinces / 4d)) / Math.Log(2d)));
    public static ResearchTurnReport Preview(CountryResearchState state, int provinces, double gross, double available, double rate, int turn,
        bool fundAsCivilExpense = false)
    {
        gross = Finite(gross) ? Math.Max(0d, gross) : 0d;
        available = Finite(available) ? Math.Max(0d, available) : 0d;
        var report = new ResearchTurnReport { turn = turn, fundedAsCivilExpense = fundAsCivilExpense, grossIncome = gross, availableIncome = available,
            requestedRate = ClampRate(rate), scoreBefore = state?.score ?? MinScore, scoreAfter = state?.score ?? MinScore };
        if (state == null || !state.initialized || provinces <= 0 || state.score >= MaxScore) return report;
        report.requestedPayment = gross * report.requestedRate;
        // A player's selected investment is a civil expense, financed by savings/credit
        // when recurring income is insufficient. Autonomous budgets retain their income limit.
        report.payment = fundAsCivilExpense ? report.requestedPayment : Math.Min(report.requestedPayment, available);
        report.actualRate = gross > 0d ? report.payment / gross : 0d;
        double gain = 2d * (.003d + .027d * Math.Sqrt(report.actualRate / .10d)) * state.infrastructure * Coordination(provinces)
            / (1d + .25d * (state.score - MinScore));
        report.scoreAfter = Math.Min(MaxScore, state.score + gain);
        report.gain = report.scoreAfter - state.score;
        return report;
    }
    public static void Progress(double score, out double lower, out double upper, out double progress)
    {
        lower = MinScore; upper = MaxScore;
        foreach (double threshold in Milestones)
        {
            if (Unlocked(score, threshold)) lower = threshold;
            else { upper = threshold; break; }
        }
        progress = lower >= MaxScore ? 1d : Math.Max(0d, Math.Min(1d, (score - lower) / (upper - lower)));
    }
    public static string UnlocksAt(double threshold)
    {
        var labels = new List<string>();
        for (int kind = 0; kind < Buildings.Length; kind++)
            for (int level = 0; level < Buildings[kind].Length; level++)
                if (Buildings[kind][level] == threshold) labels.Add(Names[kind] + " " + (level + 1));
        for (int tier = 1; tier <= 3; tier++)
        {
            if (UnitThreshold(tier, false) == threshold) labels.Add("Asker " + tier);
            if (UnitThreshold(tier, true) == threshold) labels.Add("Gemi " + tier);
        }
        return string.Join(" · ", labels);
    }
    public static bool ValidateState(CountryResearchState state, int currentTurn, out string error)
    {
        error = "Geçersiz ülke araştırma kaydı.";
        if (state == null || string.IsNullOrWhiteSpace(state.countryTag) || !state.initialized
            || !Finite(state.score) || state.score < MinScore || state.score > MaxScore
            || !Finite(state.initialEconomy) || state.initialEconomy < 0d || !Finite(state.initialPopulation) || state.initialPopulation < 0d
            || !Finite(state.development) || state.development < 0d || state.development > 1d
            || !Finite(state.infrastructure) || Math.Abs(state.infrastructure - (.9d + .2d * state.development)) > 1e-12d
            || state.lastProcessedTurn < -1 || state.lastProcessedTurn >= currentTurn) return false;
        var expected = Create(state.countryTag, state.initialEconomy, state.initialPopulation, out _);
        if (Math.Abs(expected.development - state.development) > 1e-12d || state.score < expected.score) return false;
        var r = state.lastReport;
        if (r != null)
        {
            foreach (double v in new[] { r.grossIncome, r.availableIncome, r.requestedRate, r.requestedPayment, r.payment, r.actualRate, r.gain, r.scoreBefore, r.scoreAfter })
                if (!Finite(v) || v < 0d) return false;
            if (r.turn != state.lastProcessedTurn || r.requestedRate > MaxRate || r.actualRate > MaxRate + 1e-12d
                || (!r.fundedAsCivilExpense && r.payment > r.availableIncome)
                || (r.fundedAsCivilExpense && r.payment != r.requestedPayment)
                || r.payment > r.requestedPayment || r.scoreBefore < MinScore
                || r.scoreAfter != state.score || Math.Abs(r.scoreAfter - r.scoreBefore - r.gain) > 1e-12d
                || Math.Abs(r.actualRate - (r.grossIncome > 0d ? r.payment / r.grossIncome : 0d)) > 1e-12d) return false;
        }
        error = ""; return true;
    }
}
