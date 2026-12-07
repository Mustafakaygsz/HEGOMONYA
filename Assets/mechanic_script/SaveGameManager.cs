using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public partial class SaveGameManager : MonoBehaviour
{
    public static SaveGameManager Instance { get; private set; }

    public static bool IsValidArmyExperienceState(SaveData save)
    {
        if (save == null) return false;
        if (save.provinces != null)
            foreach (var province in save.provinces)
                if (province != null && province.troops > 0 && string.IsNullOrEmpty(province.id)) return false;
        if (save.additionalLandTroops != null)
            foreach (var stack in save.additionalLandTroops)
                if (stack != null && stack.amount > 0 && (string.IsNullOrEmpty(stack.provinceId)
                    || string.IsNullOrEmpty(stack.ownerTag))) return false;
        if (save.seaTroops != null)
            foreach (var stack in save.seaTroops)
                if (stack != null && stack.amount > 0 && (string.IsNullOrEmpty(stack.seaProvinceId)
                    || string.IsNullOrEmpty(stack.ownerTag))) return false;
        return true;
    }

    [Header("Kayit Ayarlari")]
    public string saveFileName = "savegame.json";

    [Serializable]
    public class SaveData
    {
        public int moneyScaleVersion;
        public int economyPrecisionVersion;
        public int populationPrecisionVersion;
        public int lastProcessedEconomyTurn = -1;
        public int lastFinalizedEconomyTurn = -1;
        public int researchSchemaVersion;
        public List<CountryResearchState> researchStates;
        public int botPeaceSchemaVersion;
        public List<BotPeaceState> botPeaceStates;
        public List<TreasuryCapacityState> treasuryCapacities;
        public List<Build.BuildingOrdinalCounter> buildingOrdinals;
        public int worldSeed;
        public int rulesetVersion = 2;
        public int recruitmentSchemaVersion;
        public int buildingSchemaVersion = 1;
        public List<ProvinceBuildingState> buildings = new List<ProvinceBuildingState>();
        public int currentTurn;
        public BotTurnSaveState botTurn;
        public int botMemorySchemaVersion;
        public BotMemorySaveState botMemory;
        public int botCommitmentSchemaVersion;
        public BotCommitmentSaveState botCommitments;
        public ActionPointSaveState actionPoints;
        public List<ProvinceOwnerState> owners = new List<ProvinceOwnerState>();
        public List<ProvinceRuntimeState> provinces = new List<ProvinceRuntimeState>();
        public List<FloatEntry> treasury = new List<FloatEntry>();
        public List<FloatEntry> debt = new List<FloatEntry>();
        public List<EconomyManager.ManagementBudget> managementBudgets = new List<EconomyManager.ManagementBudget>();
        public List<IntEntry> militaryTech = new List<IntEntry>();
        public List<ArmyManager.RecruitQueueSaveItem> recruitQueue = new List<ArmyManager.RecruitQueueSaveItem>();
        public List<ArmyManager.SeaTroopStackSaveItem> seaTroops = new List<ArmyManager.SeaTroopStackSaveItem>();
        public List<ArmyManager.LandTroopStackSaveItem> additionalLandTroops = new List<ArmyManager.LandTroopStackSaveItem>();
        public ArmyManager.MovementOrderState movementOrders;
        public DiplomacyManager.DiplomacySnapshot diplomacy;
        public List<FloatEntry> peaceReparations = new List<FloatEntry>();
        public List<DiplomacyManager.PeacePactSave> peacePacts = new List<DiplomacyManager.PeacePactSave>();
        public List<WarManager.WarStateSave> wars = new List<WarManager.WarStateSave>();
    }

    [Serializable] public class ProvinceOwnerState { public string provinceId; public string ownerTag; public string controllerTag; public string coreOwnerTag; }
    [Serializable] public class FloatEntry { public string key; public double value; }
    [Serializable] public class IntEntry { public string key; public int value; }

    [Serializable]
    public class ProvinceRuntimeState
    {
        public string id;
        public float economy;
        public double economyExact;
        public int population;
        public double populationGrowthRemainder;
        public float loyalty;
        public int troops;
        public float securityLevel;
        public float morale;
        public int unitTier;
        public int experienceTier;
        public int successfulMoves;
        public int battleWins;
        public int spawnTurn;
        public int recruitmentTurn;
        public int recruitmentTurnLimit;
        public int recruitedThisTurn;
        public TerrainType terrainType;
        public CoastalType coastalType;
        public float coastalGrowthBonus;
        public string troopOwnerTag;
        public RebellionState rebellionState;
        public int rebelTroops;
        public int rebellionStartTurn;
        public int rebellionCooldownUntilTurn;
    }

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    string GetSavePath()
    {
        MapManager map = MapManager.Instance;
        string fileName = map != null && map.UsesHexWorld && saveFileName == "hexworld_savegame.json"
            ? "hexworld_588x252_savegame.json" : saveFileName;
        return Path.Combine(Application.persistentDataPath, fileName);
    }

    public bool SaveGame()
    {
        EconomyManager eco = EconomyManager.Instance;
        MapManager mm = MapManager.Instance;
        ArmyManager army = ArmyManager.Instance;
        DiplomacyManager dip = DiplomacyManager.Instance;
        WarManager warManager = WarManager.Instance;
        TurnManager tm = TurnManager.Instance;

        if (eco == null || mm == null || tm == null)
        {
            Debug.LogError("[SaveGameManager] Kayit icin manager eksik.");
            return false;
        }

        SaveData save = new SaveData();
        if (!tm.CanSaveWorld || eco.HasUnfinishedEconomyTurn)
        {
            Debug.LogWarning("[SaveGameManager] Tur gecisi tamamlanmadan kayit yapilamaz.");
            return false;
        }
        DeterministicRandom.EnsureWorldSeed();
        save.moneyScaleVersion = EconomyRules.MoneyScaleVersion;
        save.economyPrecisionVersion = 1;
        save.populationPrecisionVersion = PopulationRules.PrecisionVersion;
        save.lastProcessedEconomyTurn = eco.LastProcessedEconomyTurn;
        save.lastFinalizedEconomyTurn = eco.LastFinalizedEconomyTurn;
        save.researchSchemaVersion = ResearchRules.SchemaVersion;
        save.researchStates = eco.ExportResearchStates();
        save.treasuryCapacities = eco.ExportTreasuryCapacities();
        save.buildingOrdinals = Build.Instance?.ExportOrdinalCounters();
        save.worldSeed = DeterministicRandom.WorldSeed;
        save.rulesetVersion = 2;
        save.recruitmentSchemaVersion = 1;
        save.currentTurn = tm.CurrentTurn;
        save.botTurn = tm.ExportBotTurnState();
        save.botMemorySchemaVersion = BotMemoryLimits.SchemaVersion;
        try
        {
            save.botMemory = tm.ExportBotMemory();
            if (!BotMemoryValidation.Save(save.botMemorySchemaVersion, save.botMemory, save.currentTurn, out string memoryError))
            { Debug.LogWarning("[SaveGameManager] " + memoryError); return false; }
            save.botCommitmentSchemaVersion = BotCommitmentLimits.SchemaVersion;
            save.botCommitments = tm.ExportBotCommitments();
            if (!BotCommitmentValidation.Save(save.botCommitmentSchemaVersion, save.botCommitments, save.botMemory, save.currentTurn, out string commitmentError))
            { Debug.LogWarning("[SaveGameManager] " + commitmentError); return false; }
        }
        catch (Exception exception)
        {
            Debug.LogWarning("[SaveGameManager] Bot belleği kayıt için hazırlanamadı; mevcut dosya korunuyor. " + exception.Message);
            return false;
        }
        save.actionPoints = eco.ActionPoints?.ExportState();
        if (Build.Instance != null) save.buildings = Build.Instance.ExportState();

        foreach (ProvinceData pd in mm.GetAllProvinces())
        {
            if (pd == null || string.IsNullOrEmpty(pd.id)) continue;
            save.owners.Add(new ProvinceOwnerState { provinceId = pd.id, ownerTag = pd.OwnerTag, controllerTag = pd.ControllerTag, coreOwnerTag = pd.CoreOwnerTag });

            ProvinceRuntimeData r = eco.GetProvince(pd.id);
            if (r == null) continue;
            save.provinces.Add(new ProvinceRuntimeState
            {
                id = pd.id,
                economy = r.Economy,
                economyExact = r.EconomyExact,
                population = r.Population,
                populationGrowthRemainder = r.PopulationGrowthRemainder,
                loyalty = r.Loyalty,
                troops = r.Troops,
                securityLevel = r.SecurityLevel,
                morale = r.Morale,
                unitTier = r.UnitTier,
                experienceTier = r.ExperienceTier,
                successfulMoves = r.SuccessfulMoves,
                battleWins = r.BattleWins,
                spawnTurn = r.SpawnTurn,
                recruitmentTurn = r.RecruitmentTurn,
                recruitmentTurnLimit = r.RecruitmentTurnLimit,
                recruitedThisTurn = r.RecruitedThisTurn,
                terrainType = r.Terrain,
                coastalType = r.CoastalRegionType,
                coastalGrowthBonus = r.EconomicGrowthBonus,
                troopOwnerTag = r.TroopOwnerTag,
                rebellionState = r.RebellionState,
                rebelTroops = r.RebelTroops,
                rebellionStartTurn = r.RebellionStartTurn,
                rebellionCooldownUntilTurn = r.RebellionCooldownUntilTurn
            });
        }

        save.managementBudgets = eco.ExportManagementBudgets();
        save.peaceReparations = eco.ExportPeaceReparations();
        if (dip != null) save.peacePacts = dip.ExportPeaceTreatyPacts();
        foreach (var kv in eco.GetAllTreasury()) save.treasury.Add(new FloatEntry { key = kv.Key, value = eco.GetTreasuryExact(kv.Key) });
        foreach (var kv in eco.GetAllDebt()) save.debt.Add(new FloatEntry { key = kv.Key, value = eco.GetDebtExact(kv.Key) });
        foreach (var kv in eco.GetAllMilitaryTech()) save.militaryTech.Add(new IntEntry { key = kv.Key, value = kv.Value });

        if (army != null)
        {
            save.recruitQueue = army.ExportRecruitQueueState();
            save.seaTroops = army.ExportSeaTroopState();
            save.additionalLandTroops = army.ExportAdditionalLandTroopState();
            save.movementOrders = army.ExportMovementOrderState();
        }
        if (dip != null) save.diplomacy = dip.ExportSnapshot();
        if (warManager != null) save.wars = warManager.ExportState();

        string json = JsonUtility.ToJson(save, true);
        return TryWriteSaveFile(GetSavePath(), json);
    }

    internal static bool TryWriteSaveFile(string path, string json)
    {
        string temporaryPath = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temporaryPath, path, path + ".bak");
            else File.Move(temporaryPath, path);
            return true;
        }
        catch (IOException ex)
        {
            Debug.LogError("[SaveGameManager] Kayit yazilamadi; onceki kayit korunuyor. " + ex.Message);
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            Debug.LogError("[SaveGameManager] Kayit dosyasina yazma izni yok. " + ex.Message);
            return false;
        }
    }

    internal static bool TryReadSaveFile(string path, out SaveData save)
    {
        save = null;
        if (!File.Exists(path)) return false;
        try
        {
            save = JsonUtility.FromJson<SaveData>(File.ReadAllText(path));
            if (save != null && save.owners != null && save.owners.Count > 0)
            {
                RestoreMissingResearchReports(save);
                return true;
            }
            Debug.LogWarning("[SaveGameManager] Kayit bos veya gerekli dunya verisi eksik.");
        }
        catch (IOException ex)
        {
            Debug.LogWarning("[SaveGameManager] Kayit okunamadi. " + ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            Debug.LogWarning("[SaveGameManager] Kayit dosyasina okuma izni yok. " + ex.Message);
        }
        catch (ArgumentException ex)
        {
            Debug.LogWarning("[SaveGameManager] Kayit JSON verisi gecersiz. " + ex.Message);
        }
        save = null;
        return false;
    }

    public bool LoadGame()
    {
        EconomyManager eco = EconomyManager.Instance;
        MapManager mm = MapManager.Instance;
        ArmyManager army = ArmyManager.Instance;
        DiplomacyManager dip = DiplomacyManager.Instance;
        WarManager warManager = WarManager.Instance;
        TurnManager tm = TurnManager.Instance;

        if (eco == null || mm == null || tm == null)
        {
            Debug.LogError("[SaveGameManager] Yukleme icin manager eksik.");
            return false;
        }

        if (!tm.CanLoadWorld)
        {
            Debug.LogWarning("[SaveGameManager] Tur gecisi tamamlanmadan kayit yuklenemez.");
            return false;
        }
        string path = GetSavePath();
        if (!TryReadSaveFile(path, out SaveData save))
        {
            if (!TryReadSaveFile(path + ".bak", out save)) return false;
            Debug.LogWarning("[SaveGameManager] Ana kayit okunamadi; onceki basarili kayit yedeginden yukleniyor.");
        }

        if (!ValidatePopulationSave(save, out string populationError))
        {
            Debug.LogWarning("[SaveGameManager] " + populationError);
            return false;
        }

        if (!ValidateResearchSave(save, out string researchError))
        {
            Debug.LogWarning("[SaveGameManager] " + researchError);
            return false;
        }

        if (!ValidateBotPeaceSave(save, out string botPeaceError))
        {
            Debug.LogWarning("[SaveGameManager] " + botPeaceError);
            return false;
        }

        // A repartition retires province IDs. Never partially apply an old
        // world to the new raster: ownership, armies and buildings share IDs.
        var remainingIds = new HashSet<string>();
        foreach (ProvinceData province in mm.GetAllProvinces())
            if (province != null && !string.IsNullOrEmpty(province.id))
                remainingIds.Add(province.id);
        bool matchingLayout = save.owners != null && save.owners.Count == remainingIds.Count;
        if (matchingLayout)
            foreach (ProvinceOwnerState owner in save.owners)
                if (owner == null || !remainingIds.Remove(owner.provinceId))
                {
                    matchingLayout = false;
                    break;
                }
        if (!matchingLayout || remainingIds.Count != 0)
        {
            Debug.LogWarning("[SaveGameManager] Kayit farkli bir vilayet haritasina ait. Yeni oyun baslatin; eski kayit dosyasi korunuyor.");
            return false;
        }

        if (save.researchSchemaVersion > 0)
        {
            var researchTags = new HashSet<string>();
            foreach (var state in save.researchStates) researchTags.Add(state.countryTag);
            foreach (var owner in save.owners)
                if (mm.GetProvince(owner.provinceId)?.IsLand == true && !string.IsNullOrEmpty(owner.ownerTag)
                    && !researchTags.Contains(owner.ownerTag))
                {
                    Debug.LogWarning("[SaveGameManager] Sahip ülkenin AR-GE kaydı eksik; dünya durumu değiştirilmedi.");
                    return false;
                }
        }

        if (!CountryActionPoints.IsValidSave(save.actionPoints, save.currentTurn))
        {
            Debug.LogWarning("[SaveGameManager] HP/DP kaydi gecersiz; oyun durumu degistirilmedi.");
            return false;
        }

        if (!ArmyManager.IsValidMovementOrderState(save.movementOrders, mm))
        {
            Debug.LogWarning("[SaveGameManager] Kayit hareket emirleri gecersiz; oyun durumu degistirilmedi.");
            return false;
        }

        if (!IsValidArmyExperienceState(save))
        {
            Debug.LogWarning("[SaveGameManager] Kayitta ayni vilayette farkli yildiz kademeleri var; oyun durumu ve kayit dosyasi korunuyor.");
            return false;
        }

        if (!MigrateMoneyScale(save))
        {
            Debug.LogWarning("[SaveGameManager] Desteklenmeyen para ölçeği sürümü; kayıt korunuyor.");
            return false;
        }
        if (!BotTurnLifecycle.IsValidSave(save.botTurn, Math.Max(1, save.currentTurn)))
        {
            Debug.LogWarning("[SaveGameManager] Bot yaşam döngüsü veya RNG kaydı geçersiz; dünya değiştirilmedi.");
            return false;
        }
        if (!BotMemoryValidation.Save(save.botMemorySchemaVersion, save.botMemory, Math.Max(1, save.currentTurn), out string memoryError))
        {
            Debug.LogWarning("[SaveGameManager] " + memoryError);
            return false;
        }
        if (!BotCommitmentValidation.Save(save.botCommitmentSchemaVersion, save.botCommitments, save.botMemory,
            Math.Max(1, save.currentTurn), out string commitmentError))
        {
            Debug.LogWarning("[SaveGameManager] " + commitmentError);
            return false;
        }
        if (!tm.BeginWorldLoad()) return false;
        bool loadSucceeded = false;
        try
        {
            DeterministicRandom.SetWorldSeed(save.worldSeed);

            if (save.owners != null)
            {
                foreach (ProvinceOwnerState st in save.owners)
                {
                    ProvinceData pd = mm.GetProvince(st.provinceId);
                    if (pd == null) continue;
                    pd.OwnerTag = st.ownerTag;
                    pd.ControllerTag = string.IsNullOrEmpty(st.controllerTag) ? st.ownerTag : st.controllerTag;
                    if (!string.IsNullOrEmpty(st.coreOwnerTag))
                        pd.CoreOwnerTag = st.coreOwnerTag;
                    pd.hasOwner = !string.IsNullOrEmpty(st.ownerTag);
                }
                eco.RebuildOwnershipIndexFromMap();
                mm.RebuildPaintAll();
            }

            if (save.provinces != null)
            {
                foreach (ProvinceRuntimeState st in save.provinces)
                {
                    ProvinceRuntimeData r = eco.GetProvince(st.id);
                    if (r == null) continue;
                    r.ApplyRuntimeState(
                        st.economy,
                        st.population,
                        st.loyalty,
                        st.troops,
                        st.securityLevel,
                        st.morale,
                        st.unitTier,
                        st.experienceTier,
                        st.successfulMoves,
                        st.battleWins,
                        st.spawnTurn,
                        st.terrainType,
                        st.coastalType,
                        st.coastalGrowthBonus,
                        st.troopOwnerTag,
                        st.rebellionState,
                        st.rebelTroops,
                        st.rebellionStartTurn,
                        st.rebellionCooldownUntilTurn,
                        save.populationPrecisionVersion > 0 ? st.populationGrowthRemainder : 0d
                    );
                    if (save.economyPrecisionVersion > 0) r.EconomyExact = EconomyRules.NonNegative(st.economyExact);
                    r.RestoreRecruitmentState(st.recruitmentTurn, st.recruitmentTurnLimit, st.recruitedThisTurn);
                }
            }

            if (army != null)
            {
                army.ImportSeaTroopState(save.seaTroops);
                army.ImportAdditionalLandTroopState(save.additionalLandTroops);
            }

            MigrateLegacyResearchBudgets(save);
            eco.ImportManagementBudgets(save.managementBudgets);

            eco.ImportTreasuryCapacities(save.treasuryCapacities);
            if (save.treasury != null)
                foreach (FloatEntry e in save.treasury)
                    if (e != null) eco.SetTreasury(e.key, e.value);

            if (save.debt != null)
            {
                foreach (FloatEntry e in save.debt)
                {
                    if (e == null || string.IsNullOrEmpty(e.key)) continue;
                    eco.SetDebt(e.key, e.value);
                }
            }

            if (save.militaryTech != null)
                foreach (IntEntry e in save.militaryTech)
                    eco.SetMilitaryTechLevel(e.key, e.value);

            army?.ImportRecruitQueueState(save.recruitQueue);
            army?.ImportMovementOrderState(save.movementOrders);
            dip?.ImportSnapshot(save.diplomacy);
            warManager?.ImportState(save.wars);
            eco.ImportPeaceReparations(save.peaceReparations);
            eco.ImportResearchStates(save.researchStates, save.currentTurn, save.researchSchemaVersion == 0);
            dip?.ImportPeaceTreatyPacts(save.peacePacts);
            NewGameUIManager.Instance?.ClosePeaceConference();

            TroopLabelManager.Instance?.ResetMovementVisualsForLoad();
            eco.ActionPoints?.ImportState(save.actionPoints, save.currentTurn);
            tm.SetCurrentTurnForLoad(save.currentTurn);
            Build.Instance?.ImportState(save.buildings, save.buildingOrdinals);
            eco.RestoreCompletedEconomyTurn(save.populationPrecisionVersion > 0 ? save.lastProcessedEconomyTurn : -1,
                save.populationPrecisionVersion > 0 ? save.lastFinalizedEconomyTurn : -1);
            warManager?.PrepareRuleStateForLoad();
            tm.RestoreBotTurnState(save.botTurn);
            tm.RestoreBotMemory(save.botMemory);
            tm.RestoreBotCommitments(save.botCommitments);
            NewGameUIManager.Instance?.RefreshAll();
            TroopLabelManager.Instance?.RefreshAllLabels();

            // Loading mutates ownership/coasts in place, so cached trade paths need a full refresh.
            TradeRouteVisualManager tradeVisuals = FindObjectOfType<TradeRouteVisualManager>();
            if (tradeVisuals != null) tradeVisuals.RequestRefresh();

            loadSucceeded = true;
        }
        catch (Exception exception)
        {
            Debug.LogError("[SaveGameManager] Yükleme kısmen başarısız; yeni tur engellendi. Güvenli bir kayıt yeniden yükleyin. " + exception);
            return false;
        }
        finally { tm.EndWorldLoad(loadSucceeded); }
        return !tm.HasTurnFailure;
    }

    /// <summary>Preflight validation runs before ownership, RNG or runtime state is changed.</summary>
    public static bool ValidatePopulationSave(SaveData save, out string error)
    {
        error = "Geçersiz nüfus hassasiyeti/kesir kaydı; dünya durumu değiştirilmedi.";
        if (save == null || save.populationPrecisionVersion < 0 || save.populationPrecisionVersion > PopulationRules.PrecisionVersion) return false;
        if (save.populationPrecisionVersion > 0 && (save.lastProcessedEconomyTurn < -1
            || save.lastProcessedEconomyTurn > save.currentTurn || save.lastFinalizedEconomyTurn != save.lastProcessedEconomyTurn)) return false;
        if (save.provinces != null)
            foreach (var province in save.provinces)
                if (province == null || !PopulationRules.IsValidRemainder(province.populationGrowthRemainder)) return false;
        error = "";
        return true;
    }
}
