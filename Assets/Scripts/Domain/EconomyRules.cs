using System;

/// <summary>Approved economy settings. No scene/Inspector migration is required.</summary>
public sealed class EconomySettings
{
    public double LegacyMoneyFactor = 0.1d;
    public double IncomePerEconomy = 0.01d;
    public double TradeRate = 0.01d, PartnerIncomeMultipleLimit = 2d;
    public double TradeLinearShare = 0.05d, TradeMaximumShare = 0.20d;
    public double FarmIncomePerValue = 0.025d, PortIncomePerValue = 0.05d;
    public double BuildingUpkeepValueRate = 0.0003d, MilitaryReplacementUpkeepRate = 0.02d;
    public double EconomicInvestmentMaximumBonus = 0.003d, EconomicInvestmentHalfEffect = 0.10d;
    public double EconomyGrowth = 0.003d;
    public double CoastalBonus = 0.08d, OpenSeaBonus = 0.12d;
    public double PopulationGrowth = 0.0015d;
    public double MaximumInvestmentGrowthBonus = 0.0015d;
    public double InvestmentHalfEffectShare = 0.10d;
    public double FarmGrowthBonusPerLevel = 0.05d;
    public int MaximumFarmLevel = 5;
    public bool StartWithStandardIncome = true;
    public double SmallReserveTurns = 65d, LargeReserveTurns = 42d;
    public double ProvinceReserveEffect = 7.5d, SmallCountryProvinces = 4d;
    public double ReserveCalibrationGrowth = 0.00312d;
    public double PopulationPerProvince = 23334.7d, PopulationExponent = 0.02d;
    public double MinPopulationFactor = 0.98d, MaxPopulationFactor = 1.02d;
    public double EconomyCapacityStep = 1.5d, PopulationCapacityStep = 2d;
    public double InstallationOrdinalRate = 0.10d;
    public double UpgradeLinearRate = 0.15d, UpgradeQuadraticRate = 0.05d, UpgradeOrdinalRate = 0.20d;
    public double[] BuildingIncomeMultipliers = { 4d, 2d, 16d / 3d, 10d / 3d, 4d / 3d, 7d / 3d, 5d / 3d };
    public int[] BuildingMaxLevels = { 4, 4, 4, 4, 4, 2, 5 };
}

public readonly struct PopulationGrowthResult
{
    public readonly int Births;
    public readonly double Remainder, Rate;
    public PopulationGrowthResult(int births, double remainder, double rate)
    { Births = births; Remainder = remainder; Rate = rate; }
}

/// <summary>Pure population rule shared by settlement, province state and the HUD.</summary>
public static class PopulationRules
{
    public const int PrecisionVersion = 1;
    public static bool IsValidRemainder(double value) => EconomyRules.IsFinite(value) && value >= 0d && value < 1d;
    public static double InvestmentShare(double gross, double expense) =>
        EconomyRules.IsFinite(gross) && gross > 0d ? Math.Min(1d, EconomyRules.NonNegative(expense) / gross) : 0d;
    public static PopulationGrowthResult Calculate(int population, int farmLevel, double gross, double expense, double remainder)
    {
        var s = EconomyRules.Settings;
        double share = InvestmentShare(gross, expense);
        double halfEffect = EconomyRules.NonNegative(s.InvestmentHalfEffectShare);
        double effect = share > 0d ? share / (share + halfEffect) : 0d;
        double rate = (EconomyRules.NonNegative(s.PopulationGrowth) + EconomyRules.NonNegative(s.MaximumInvestmentGrowthBonus) * effect)
            * (1d + EconomyRules.NonNegative(s.FarmGrowthBonusPerLevel) * Math.Max(0, Math.Min(Math.Max(0, s.MaximumFarmLevel), farmLevel)));
        if (!EconomyRules.IsFinite(rate)) rate = 0d;
        if (population <= 0 || population == int.MaxValue) return new PopulationGrowthResult(0, 0d, rate);
        double raw = population * rate + (IsValidRemainder(remainder) ? remainder : 0d);
        int room = int.MaxValue - population;
        if (!EconomyRules.IsFinite(raw) || raw >= room) return new PopulationGrowthResult(room, 0d, rate);
        int births = (int)Math.Floor(raw);
        return new PopulationGrowthResult(births, raw - births, rate);
    }
}

public static class EconomyRules
{
    public const int MoneyScaleVersion = 1;
    public static EconomySettings Settings { get; } = new EconomySettings();
    public static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    public static double NonNegative(double value) => IsFinite(value) ? Math.Max(0d, value) : 0d;
    public static double FromLegacy(double value) => value * Settings.LegacyMoneyFactor;
    public static double StandardIncome(double economy) => NonNegative(economy) * Settings.IncomePerEconomy;
    public static double NetIncome(double gross, double upkeep) => Math.Max(0d, gross - upkeep);
    public static double UpkeepShortfall(double gross, double upkeep) => Math.Max(0d, upkeep - gross);
    public static double ClampTreasury(double calculated, double capacity, out double discarded)
    {
        // Capacity limits savings above zero; an overdraft remains a signed balance.
        calculated = IsFinite(calculated) ? calculated : 0d;
        capacity = NonNegative(capacity);
        discarded = Math.Max(0d, calculated - capacity);
        return Math.Min(calculated, capacity);
    }
    public static int MaxLevel(BuildingKind kind)
    {
        int index = (int)kind;
        return index >= 0 && index < Settings.BuildingMaxLevels.Length ? Settings.BuildingMaxLevels[index] : 0;
    }
    public static double BuildingPrice(double economy, BuildingKind kind, int ordinal, int upgradeStep = 0)
    {
        int index = (int)kind;
        if (index < 0 || index >= Settings.BuildingIncomeMultipliers.Length || ordinal < 1 ||
            upgradeStep < 0 || upgradeStep >= MaxLevel(kind)) return double.NaN;
        double basis = StandardIncome(economy) * Settings.BuildingIncomeMultipliers[index] * .5d;
        return basis * (upgradeStep == 0
            ? 1d + Settings.InstallationOrdinalRate * (ordinal - 1d)
            : 1d + Settings.UpgradeLinearRate * upgradeStep + Settings.UpgradeQuadraticRate * upgradeStep * upgradeStep
                + Settings.UpgradeOrdinalRate * (ordinal - 1d));
    }
    public static double Capacity(int provinces, double economyReference, double populationReference)
    {
        if (provinces <= 0) return 0d;
        var s = Settings;
        double turns = Math.Max(s.LargeReserveTurns, Math.Min(s.SmallReserveTurns,
            s.SmallReserveTurns - s.ProvinceReserveEffect * Math.Log(Math.Max(1d, provinces / s.SmallCountryProvinces), 2d)));
        double g = s.ReserveCalibrationGrowth;
        double q = g == 0d ? 1d + turns : 1d + ((1d + g) / g) * (Math.Pow(1d + g, turns) - 1d);
        double f = Math.Max(s.MinPopulationFactor, Math.Min(s.MaxPopulationFactor,
            Math.Pow(NonNegative(populationReference) / (provinces * s.PopulationPerProvince), s.PopulationExponent)));
        return StandardIncome(economyReference) * q * f;
    }
}

[Serializable]
public sealed class TreasuryCapacityState
{
    public string countryTag;
    public double economyReference, populationReference;
    public int provinceCount;
    public bool initialized;
    public double capacity;

    public bool Evaluate(int count, double economy, double population)
    {
        economy = EconomyRules.NonNegative(economy);
        population = EconomyRules.NonNegative(population);
        if (count <= 0)
        {
            bool changed = initialized || capacity != 0d;
            initialized = false; provinceCount = 0;
            economyReference = populationReference = capacity = 0d;
            return changed;
        }
        bool reset = !initialized || count != provinceCount;
        bool economyStep = reset || economy >= economyReference * EconomyRules.Settings.EconomyCapacityStep
            || economy <= economyReference / EconomyRules.Settings.EconomyCapacityStep;
        bool populationStep = reset || population >= populationReference * EconomyRules.Settings.PopulationCapacityStep
            || population <= populationReference / EconomyRules.Settings.PopulationCapacityStep;
        if (economyStep) economyReference = economy;
        if (populationStep) populationReference = population;
        initialized = true; provinceCount = count;
        if (economyStep || populationStep) capacity = EconomyRules.Capacity(count, economyReference, populationReference);
        return economyStep || populationStep;
    }
    public TreasuryCapacityState Copy() => (TreasuryCapacityState)MemberwiseClone();
}
