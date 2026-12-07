using UnityEngine;

public enum CoastalType
{
    Inland = 0,            // Ic bolge (denize komsu degil)
    CoastalInner = 1,      // Kara sularina komsu
    CoastalOpenIsland = 2, // Acik denize komsu ada/kucuk ada grubu
}

public enum TerrainType
{
    Plains = 0,   // Duz ova
    Hills = 1,    // Tepe
    Forest = 2,   // Orman
    Mountain = 3, // Dag
    Urban = 4,    // Sehirlesmis
}

public enum RebellionState
{
    None = 0,
    Unrest = 1,
    Active = 2,
}

public class ProvinceRuntimeData
{
    public string Id { get; private set; }
    double economyExact;
    public double EconomyExact
    {
        get => economyExact;
        set { if (economyExact.Equals(value)) return; economyExact = value; FinanceWorldRevision.ProvinceChanged(Id); }
    }
    public float Economy { get => (float)EconomyExact; set => EconomyExact = value; }
    int population;
    public int Population
    {
        get => population;
        set
        {
            population = Mathf.Max(0, value);
            if (population == 0 || population == int.MaxValue) PopulationGrowthRemainder = 0d;
            FinanceWorldRevision.ProvinceChanged(Id);
        }
    }
    public double PopulationGrowthRemainder { get; private set; }
    float loyalty;
    public float Loyalty { get => loyalty; set { if (loyalty.Equals(value)) return; loyalty = value; FinanceWorldRevision.ProvinceChanged(Id); } }
    int troops;
    public int Troops { get => troops; set { if (troops == value) return; troops = value; FinanceWorldRevision.ProvinceChanged(Id); } }
    public string TroopOwnerTag { get; private set; } = "";

    // Asama 1: Ekonomi/Kiyi altyapisi
    public CoastalType CoastalRegionType { get; private set; } = CoastalType.Inland;
    public float EconomicGrowthBonus { get; private set; } = 0f; // 0.08 = +%8
    float securityLevel = 50f, morale = 75f;
    public float SecurityLevel { get => securityLevel; set { if (securityLevel.Equals(value)) return; securityLevel = value; FinanceWorldRevision.ProvinceChanged(Id); } }
    public float Morale { get => morale; set { if (morale.Equals(value)) return; morale = value; FinanceWorldRevision.ProvinceChanged(Id); } }
    public TerrainType Terrain { get; private set; } = TerrainType.Plains;
    public float RebellionRisk { get; private set; } = 0f;       // 0-1
    public RebellionState RebellionState { get; private set; } = RebellionState.None;
    public int RebelTroops { get; private set; }
    public int RebellionStartTurn { get; private set; } = -1;
    public int RebellionCooldownUntilTurn { get; private set; }

    // Asama 1: Asker veri altyapisi
    // unit_tier: 1/2/3
    public int UnitTier { get; private set; } = 1;
    // experience_tier: 0/1/2/3
    public int ExperienceTier { get; private set; } = 0;
    public int SuccessfulMoves { get; private set; } = 0;
    public int BattleWins { get; private set; } = 0;
    public int SpawnTurn { get; private set; } = -1;

    public int RecruitmentTurn { get; private set; } = -1;
    public int RecruitmentTurnLimit { get; private set; }
    public int RecruitedThisTurn { get; private set; }

    public ProvinceRuntimeData(string id, float baseEconomy, int basePopulation, float loyalty, float growthRate)
    {
        Id = id;
        Economy = baseEconomy;
        Population = basePopulation;
        Loyalty = loyalty;
        Troops = 0;
        // growthRate is retained for source compatibility; EconomyRules owns the approved rate.
    }

    public void SetCoastalEconomyProfile(CoastalType coastalType, float growthBonus)
    {
        CoastalRegionType = coastalType;
        EconomicGrowthBonus = Mathf.Max(0f, growthBonus);
        FinanceWorldRevision.ProvinceChanged(Id);
    }

    public void SetTerrainType(TerrainType terrainType)
    {
        Terrain = terrainType;
    }

    public void SetArmyTier(int tier)
    {
        int value = Mathf.Clamp(tier, 1, 3);
        if (UnitTier == value) return;
        UnitTier = value; FinanceWorldRevision.ProvinceChanged(Id);
    }

    public void SetTroopOwnerTag(string tag)
    {
        string value = string.IsNullOrEmpty(tag) ? "" : tag;
        if (TroopOwnerTag == value) return;
        TroopOwnerTag = value; FinanceWorldRevision.ProvinceChanged(Id);
    }

    public void ClearTroopOwnerTag()
    {
        SetTroopOwnerTag(null);
    }

    public void SetExperienceTier(int expTier)
    {
        ExperienceTier = Mathf.Clamp(expTier, 0, 3);
        if (ArmyExperienceRules.RankForWins(BattleWins) != ExperienceTier)
            BattleWins = ArmyExperienceRules.MinimumWins(ExperienceTier);
        FinanceWorldRevision.ProvinceChanged(Id);
    }

    public void AddSuccessfulMove()
    {
        SuccessfulMoves++;
        FinanceWorldRevision.ProvinceChanged(Id);
    }

    public void AddBattleWin()
    {
        if (BattleWins < int.MaxValue) BattleWins++;
        ExperienceTier = ArmyExperienceRules.RankForWins(BattleWins);
        FinanceWorldRevision.ProvinceChanged(Id);
    }

    public void SetProgressStats(int successfulMoves, int battleWins)
    {
        SuccessfulMoves = Mathf.Max(0, successfulMoves);
        BattleWins = Mathf.Max(0, battleWins);
        ExperienceTier = ArmyExperienceRules.RankForWins(BattleWins);
        FinanceWorldRevision.ProvinceChanged(Id);
    }

    public void MarkSpawnedAtTurn(int turn)
    {
        SpawnTurn = turn;
        // Uretim Army fazinda, hareket emirlerinden sonra tamamlanir. Bu
        // nedenle yeni birlik zaten ayni turdaki hareket fazi kapandiktan sonra
        // eklenir; hareket uygunlugu emirlerdeki ayrilmis asker sayisiyla hesaplanir.
    }

    /// <summary>
    /// Save/Load ve test icin runtime durumunu tek noktadan yukler.
    /// </summary>
    public void ApplyRuntimeState(
        float economy,
        int population,
        float loyalty,
        int troops,
        float securityLevel,
        float morale,
        int unitTier,
        int experienceTier,
        int successfulMoves,
        int battleWins,
        int spawnTurn,
        TerrainType terrainType,
        CoastalType coastalType,
        float coastalGrowthBonus,
        string troopOwnerTag,
        RebellionState rebellionState = RebellionState.None,
        int rebelTroops = 0,
        int rebellionStartTurn = -1,
        int rebellionCooldownUntilTurn = 0,
        double populationGrowthRemainder = 0d
    )
    {
        Economy = Mathf.Max(0f, economy);
        Population = Mathf.Max(0, population);
        RestorePopulationGrowthRemainder(populationGrowthRemainder);
        Loyalty = Mathf.Clamp(loyalty, 0f, 100f);
        Troops = Mathf.Max(0, troops);
        SecurityLevel = Mathf.Clamp(securityLevel, 0f, 100f);
        Morale = Mathf.Clamp(morale, 0f, 100f);
        SetArmyTier(unitTier);
        SetExperienceTier(experienceTier);
        SetProgressStats(successfulMoves, battleWins);
        SpawnTurn = spawnTurn;
        SetTerrainType(terrainType);
        SetCoastalEconomyProfile(coastalType, coastalGrowthBonus);
        SetTroopOwnerTag(troopOwnerTag);
        SetRebellionState(rebellionState, rebelTroops, rebellionStartTurn, rebellionCooldownUntilTurn);
        RestoreRecruitmentState(-1, 0, 0);
        UpdateRebellionRisk();
    }

    public float GetTaxIncome() => (float)GetTaxIncomeExact();
    public double GetTaxIncomeExact() => GetTaxIncomeExact(Loyalty);
    // Finance previews must include the same loyalty recovery as ProcessTurn,
    // without changing the live province or consuming rebellion randomness.
    public double GetTaxIncomeAfterRecoveryExact() => GetTaxIncomeExact(Mathf.Min(100f, Loyalty + 1f));
    double GetTaxIncomeExact(float effectiveLoyalty)
    {
        if (RebellionState == RebellionState.Active) return 0f;
        float taxMultiplier = RebellionState == RebellionState.Unrest
            ? RebellionRules.UnrestTaxMultiplier
            : 1f;
        return EconomyRules.NonNegative(EconomyRules.StandardIncome(EconomyExact) * (effectiveLoyalty / 100d) * taxMultiplier);
    }

    public void GrowEconomy()
    {
        // Kiyi bonusu ekonomi buyumesine eklenir.
        double effectiveGrowth = EconomyRules.Settings.EconomyGrowth * (1d + (CoastalRegionType == CoastalType.CoastalOpenIsland
            ? EconomyRules.Settings.OpenSeaBonus : CoastalRegionType == CoastalType.CoastalInner ? EconomyRules.Settings.CoastalBonus : 0d));
        EconomyExact *= 1d + effectiveGrowth;
    }

    public void GrowPopulation()
    {
        GrowPopulation(0);
    }

    public void GrowPopulation(int farmLevel)
    {
        ApplyPopulationGrowth(farmLevel, 0d, 0d);
        RecoverPopulationTurnState();
    }

    public void RestorePopulationGrowthRemainder(double remainder)
    {
        PopulationGrowthRemainder = Population > 0 && Population < int.MaxValue && PopulationRules.IsValidRemainder(remainder) ? remainder : 0d;
    }

    public int ApplyPopulationGrowth(int farmLevel, double gross, double investmentExpense)
    {
        var result = PopulationRules.Calculate(Population, farmLevel, gross, investmentExpense, PopulationGrowthRemainder);
        Population = Mathf.Max(0, Population) + result.Births;
        PopulationGrowthRemainder = result.Remainder;
        return result.Births;
    }

    // Recovery and rebellion risk stay in ProcessTurn, before the existing rebellion roll.
    public void RecoverPopulationTurnState()
    {
        RecoverLoyaltyPerTurn();
        UpdateRebellionRisk();
    }

    public int RecruitTroops(int amount)
    {
        if (amount <= 0 || RebellionState == RebellionState.Active) return 0;

        int recruitCap = GetRemainingRecruitmentCapacity();
        if (recruitCap <= 0) return 0;

        int turn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 1;
        if (RecruitmentTurn != turn)
        {
            RecruitmentTurn = turn;
            RecruitmentTurnLimit = Mathf.Max(0, Population) / 2;
            RecruitedThisTurn = 0;
        }
        int actualRecruited = Mathf.Min(amount, recruitCap);
        Population -= actualRecruited;
        Troops += actualRecruited;
        RecruitedThisTurn += actualRecruited;
        return actualRecruited;
    }

    public static float GetRecruitCostPerTroop(int tier)
    {
        return MilitaryTierRules.UnitCost(tier, false);
    }

    /// <summary>
    /// Bu vilayetteki bos insan gucu ve ekonomik kapasiteye gore uretilabilecek
    /// maksimum askeri verir. Oyuncu ve bot ayni tur/nufus limitini kullanir.
    /// </summary>
    public int GetMaxRecruitableTroops(float treasury, int tier)
    {
        if (Population <= 0 || treasury <= 0f || RebellionState == RebellionState.Active) return 0;

        int populationLimited = GetRemainingRecruitmentCapacity();
        int affordableLimited = Mathf.FloorToInt(treasury / GetRecruitCostPerTroop(tier));

        return Mathf.Max(0, Mathf.Min(populationLimited, affordableLimited));
    }

    /// <summary>
    /// İstenen miktarın, şu anki şehir durumuna göre gerçekten üretilebilecek kısmını döndürür.
    /// </summary>
    public int PreviewRecruitableTroops(int requestedAmount, float treasury, int tier)
    {
        if (requestedAmount <= 0) return 0;
        return Mathf.Min(requestedAmount, GetMaxRecruitableTroops(treasury, tier));
    }

    public void DisbandTroops(int amount)
    {
        if (amount <= 0) return;
        int actualDisbanded = Mathf.Min(amount, Troops);
        Troops -= actualDisbanded;
        Population += actualDisbanded;
    }

    public int GetPopulationRecruitCap()
    {
        // Total manpower is also used by rebellion rules; the training quota
        // is a separate restriction and must not change rebel force calculation.
        return Mathf.Max(0, Population);
    }

    public int GetRemainingRecruitmentCapacity()
    {
        int turn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 1;
        int capacity = RecruitmentTurn != turn ? Mathf.Max(0, Population) / 2
            : Mathf.Min(Mathf.Max(0, Population), Mathf.Max(0, RecruitmentTurnLimit - RecruitedThisTurn));
        return Mathf.Min(capacity, int.MaxValue - Mathf.Max(0, Troops));
    }

    public void RestoreRecruitmentState(int turn, int limit, int recruited)
    {
        RecruitmentTurn = turn > 0 ? turn : -1;
        RecruitmentTurnLimit = RecruitmentTurn > 0 ? Mathf.Max(0, limit) : 0;
        RecruitedThisTurn = RecruitmentTurn > 0 ? Mathf.Clamp(recruited, 0, RecruitmentTurnLimit) : 0;
    }

    public void OnConquered()
    {
        int turn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 1;
        float roll = DeterministicRandom.HashToUnit(turn, Id, "ConquestLoyalty");
        // Fetih sonrasi sadakat dususu: 1-5 arasi, seed tabanli.
        Loyalty = 1 + Mathf.FloorToInt(roll * 5f);
        SetRebellionState(RebellionState.None, 0, -1, 0);
        UpdateRebellionRisk();
    }

    public void StartRebellion(RebellionState state, int rebelTroops, int currentTurn)
    {
        RebellionState = state;
        RebelTroops = state == RebellionState.Active ? Mathf.Max(50, rebelTroops) : 0;
        RebellionStartTurn = currentTurn;
        RebellionCooldownUntilTurn = 0;
        FinanceWorldRevision.ProvinceChanged(Id);
    }

    public void ResolveRebellion(int currentTurn)
    {
        RebelTroops = 0;
        RebellionState = RebellionState.None;
        RebellionStartTurn = -1;
        RebellionCooldownUntilTurn = Mathf.Max(0, currentTurn) + RebellionRules.RebellionCooldownTurns;
        Loyalty = Mathf.Min(100f, Loyalty + 10f);
        SecurityLevel = Mathf.Min(100f, SecurityLevel + 15f);
        Morale = Mathf.Min(100f, Morale + 10f);
        UpdateRebellionRisk();
        FinanceWorldRevision.ProvinceChanged(Id);
    }

    public void SetRebellionState(RebellionState state, int rebelTroops, int startTurn, int cooldownUntilTurn)
    {
        RebellionState = state;
        RebelTroops = state == RebellionState.Active ? Mathf.Max(0, rebelTroops) : 0;
        RebellionStartTurn = startTurn;
        RebellionCooldownUntilTurn = Mathf.Max(0, cooldownUntilTurn);
        FinanceWorldRevision.ProvinceChanged(Id);
    }

    public void RecoverLoyaltyPerTurn()
    {
        // Yavas iyilesme
        Loyalty = Mathf.Min(100f, Loyalty + 1f);
        Morale = Mathf.Min(100f, Morale + 0.5f);
    }

    public void ApplyEconomicStress(float stressLevel)
    {
        // stressLevel: 0-1
        float s = Mathf.Clamp01(stressLevel);
        Loyalty = Mathf.Max(0f, Loyalty - (3f * s));
        Morale = Mathf.Max(0f, Morale - (4f * s));
        SecurityLevel = Mathf.Max(0f, SecurityLevel - (2f * s));
        UpdateRebellionRisk();
    }

    public void UpdateRebellionRisk()
    {
        // Sadakat dustukce risk artar, guvenlik yuksekse risk azalir.
        float loyaltyPart = 1f - Mathf.Clamp01(Loyalty / 100f);
        float securityPart = 1f - Mathf.Clamp01(SecurityLevel / 100f);
        RebellionRisk = Mathf.Clamp01((loyaltyPart * 0.65f) + (securityPart * 0.35f));
    }

    public float GetTerrainAttackMultiplier()
    {
        switch (Terrain)
        {
            case TerrainType.Hills: return 0.98f;
            case TerrainType.Forest: return 0.95f;
            case TerrainType.Mountain: return 0.90f;
            case TerrainType.Urban: return 0.93f;
            default: return 1.00f;
        }
    }

    public float GetTerrainDefenseMultiplier()
    {
        switch (Terrain)
        {
            case TerrainType.Hills: return 1.06f;
            case TerrainType.Forest: return 1.08f;
            case TerrainType.Mountain: return 1.14f;
            case TerrainType.Urban: return 1.12f;
            default: return 1.00f;
        }
    }

    public float GetMoraleCombatMultiplier()
    {
        // 50 moral = 1.00, 100 moral ~1.12, 0 moral ~0.88
        float normalized = Mathf.Clamp01(Morale / 100f);
        return 0.88f + (normalized * 0.24f);
    }
}
