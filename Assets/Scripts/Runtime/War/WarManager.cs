using System;
using System.Collections.Generic;
using UnityEngine;

// Owns per-war results. ArmyManager remains the authority for movement and combat resolution.
public sealed partial class WarManager : MonoBehaviour
{
    // Iki taraf da uzun savasin veya kayiplarin etkisini hissedince baris gorusmesine acik olur.
    // Bu bir tur limiti degil, 0-100 savas yorgunlugu esigidir.
    const float PeaceReadinessThreshold = 34f;

    [Serializable]
    public class WarStateSave
    {
        public PeaceOfferSave pendingPeaceOffer;
        public bool peaceInitialized, conferenceReady;
        public string forcedPeaceWinner;
        public float firstStartingPower, secondStartingPower, firstPeaceIncome, secondPeaceIncome;
        public int accessTurns, pactTurns, firstPopulationLoss, secondPopulationLoss;
        public float firstEconomyLoss, secondEconomyLoss;
        public string firstTag;
        public string secondTag;
        public int startedTurn;
        public int processedTurns;
        public int firstCasualties;
        public int secondCasualties;
        public int firstBattleWins;
        public int secondBattleWins;
        public int firstProvincesCaptured;
        public int secondProvincesCaptured;
        public float firstWarExhaustion;
        public float secondWarExhaustion;
        public int firstStartingProvinceCount;
        public int secondStartingProvinceCount;
        public int firstStartingTroops;
        public int secondStartingTroops;
        public float firstStartingIncome;
        public float secondStartingIncome;
        public int lastProvinceCaptureTurn;
        public int firstBestTerritoryGain;
        public int secondBestTerritoryGain;
        public int firstAnnexationLimit;
        public int secondAnnexationLimit;
        public int firstCapitalOccupiedTurns;
        public int secondCapitalOccupiedTurns;
        public List<string> firstTheatreProvinceIds = new List<string>();
        public List<string> secondTheatreProvinceIds = new List<string>();
    }

    sealed class WarState
    {
        public PeaceOfferSave pendingPeaceOffer;
        public WarState CopyForRead() => (WarState)MemberwiseClone();
        public bool conferenceNotified;
        public bool peaceInitialized, conferenceReady;
        public string forcedPeaceWinner;
        public float firstStartingPower, secondStartingPower, firstPeaceIncome, secondPeaceIncome;
        public int accessTurns, pactTurns, firstPopulationLoss, secondPopulationLoss;
        public float firstEconomyLoss, secondEconomyLoss;
        public string firstTag;
        public string secondTag;
        public int startedTurn;
        public int processedTurns;
        public int firstCasualties;
        public int secondCasualties;
        public int firstBattleWins;
        public int secondBattleWins;
        public int firstProvincesCaptured;
        public int secondProvincesCaptured;
        public float firstWarExhaustion;
        public float secondWarExhaustion;
        public int firstStartingProvinceCount;
        public int secondStartingProvinceCount;
        public int firstStartingTroops;
        public int secondStartingTroops;
        public float firstStartingIncome;
        public float secondStartingIncome;
        // Yalnizca bir taraf net toprak avantajini arttirdiginda guncellenir.
        // Geri alma donguleri savasi yapay olarak taze tutmamalidir.
        public int lastProvinceCaptureTurn;
        public int firstBestTerritoryGain;
        public int secondBestTerritoryGain;
        public int firstAnnexationLimit;
        public int secondAnnexationLimit;
        public int firstCapitalOccupiedTurns;
        public int secondCapitalOccupiedTurns;
        public List<string> firstTheatreProvinceIds = new List<string>();
        public List<string> secondTheatreProvinceIds = new List<string>();
    }

    public struct WarFatigueBreakdown
    {
        public float total;
        public float territoryLoss;
        public float duration;
        public float casualtyLoss;
        public float incomeLoss;
        public float stalemate;
        public float occupation;
    }

    public struct WarDebugSnapshot
    {
        public string firstTag;
        public string secondTag;
        public int duration;
        public int firstCasualties;
        public int secondCasualties;
        public int firstCaptures;
        public int secondCaptures;
        public int firstAnnexedProvinces;
        public int secondAnnexedProvinces;
        public int firstAnnexationLimit;
        public int secondAnnexationLimit;
        public int firstCapitalOccupiedTurns;
        public int secondCapitalOccupiedTurns;
        public int lastProvinceCaptureTurn;
        public WarFatigueBreakdown firstFatigue;
        public WarFatigueBreakdown secondFatigue;
        public float firstPeaceDesire;
        public float secondPeaceDesire;
    }

    public static WarManager Instance { get; private set; }
    public static event Action<string, string> OnWarStateChanged;

    readonly Dictionary<string, WarState> _wars = new Dictionary<string, WarState>();
    readonly List<WarState> _warProcessingBuffer = new List<WarState>();


    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateRuntimeManager()
    {
        GameObject root = new GameObject("[Runtime] War Manager");
        DontDestroyOnLoad(root);
        root.AddComponent<WarManager>();
    }

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
    }

    void OnEnable()
    {
        DiplomacyManager.OnWarDeclared += HandleWarDeclared;
        DiplomacyManager.OnPeaceMade += HandlePeaceMade;
        ArmyManager.OnCombatResolved += HandleCombatResolved;
        ArmyManager.OnProvinceCaptured += HandleProvinceCaptured;
    }

    void OnDisable()
    {
        DiplomacyManager.OnWarDeclared -= HandleWarDeclared;
        DiplomacyManager.OnPeaceMade -= HandlePeaceMade;
        ArmyManager.OnCombatResolved -= HandleCombatResolved;
        ArmyManager.OnProvinceCaptured -= HandleProvinceCaptured;
    }
    public void ProcessWarPhase(int completedTurn)
    {
        _warProcessingBuffer.Clear();
        foreach (WarState war in _wars.Values)
            _warProcessingBuffer.Add(war);

        var mandatory = new List<(WarState war, PeaceTreatyTerms terms, PeaceConferenceView view)>();
        for (int index = 0; index < _warProcessingBuffer.Count; index++)
        {
            WarState war = _warProcessingBuffer[index];
            if (!TryGetWar(war.firstTag, war.secondTag, out var currentWar) || currentWar != war
                || DiplomacyManager.Instance?.IsAtWar(war.firstTag, war.secondTag) != true) continue;
            war.processedTurns = Mathf.Max(war.processedTurns, Mathf.Max(0, completedTurn - war.startedTurn + 1));
            EnsureWarBaselines(war);
            UpdateWarExhaustion(war);
            UpdateForcedPeaceStatus(war);
            if (TryPrepareMandatoryBotPeace(war, out var terms, out var view)) mandatory.Add((war, terms, view));
        }
        // Bölünmüş işgalde ilk antlaşma, diğer işgalcinin bütçesini veya teslim durumunu değiştiremez.
        foreach (var peace in mandatory) TryApplyMandatoryBotPeace(peace.war, peace.terms, peace.view);
        foreach (WarState war in _warProcessingBuffer)
        {
            if (!TryGetWar(war.firstTag, war.secondTag, out var currentWar) || currentWar != war
                || DiplomacyManager.Instance?.IsAtWar(war.firstTag, war.secondTag) != true) continue;
            if (war.conferenceReady || war.pendingPeaceOffer != null) continue;
            string player = CountryManager.Instance?.PlayerTag;
            bool playerWar = player == war.firstTag || player == war.secondTag;
            string bot = player == war.firstTag ? war.secondTag : war.firstTag;
            bool ready = playerWar ? ShouldBotProposePeaceOffer(war, bot, player)
                : ShouldBotAcceptPeaceOffer(war, war.firstTag, war.secondTag)
                    || ShouldBotAcceptPeaceOffer(war, war.secondTag, war.firstTag);
            if (ready)
            {
                BeginPeaceConference(war);
            }
        }
        _warProcessingBuffer.Clear();

    }

    public bool TryGetWarScore(string countryTag, string opponentTag, out float score)
    {
        score = 0f;
        if (!TryGetWar(countryTag, opponentTag, out WarState war)) return false;

        war = war.CopyForRead();
        EnsureWarBaselines(war);

        bool isFirst = war.firstTag == countryTag;
        int ownCasualties = isFirst ? war.firstCasualties : war.secondCasualties;
        int enemyCasualties = isFirst ? war.secondCasualties : war.firstCasualties;
        int ownWins = isFirst ? war.firstBattleWins : war.secondBattleWins;
        int enemyWins = isFirst ? war.secondBattleWins : war.firstBattleWins;
        int ownCaptures = isFirst ? war.firstProvincesCaptured : war.secondProvincesCaptured;
        int enemyCaptures = isFirst ? war.secondProvincesCaptured : war.firstProvincesCaptured;

        int ownStartingTroops = Mathf.Max(1, isFirst ? war.firstStartingTroops : war.secondStartingTroops);
        int enemyStartingTroops = Mathf.Max(1, isFirst ? war.secondStartingTroops : war.firstStartingTroops);
        int ownStartingProvinces = Mathf.Max(1, isFirst ? war.firstStartingProvinceCount : war.secondStartingProvinceCount);
        int enemyStartingProvinces = Mathf.Max(1, isFirst ? war.secondStartingProvinceCount : war.firstStartingProvinceCount);

        float ownCasualtyRatio = Mathf.Clamp01(ownCasualties / (float)ownStartingTroops);
        float enemyCasualtyRatio = Mathf.Clamp01(enemyCasualties / (float)enemyStartingTroops);
        float ownCaptureRatio = Mathf.Clamp01(ownCaptures / (float)enemyStartingProvinces);
        float enemyCaptureRatio = Mathf.Clamp01(enemyCaptures / (float)ownStartingProvinces);
        int totalBattles = Mathf.Max(1, ownWins + enemyWins);
        float battleBalance = (ownWins - enemyWins) / (float)totalBattles;

        float ownCoreOccupation = GetCoreOccupationWarScore(countryTag, opponentTag, ownStartingProvinces);
        float enemyCoreOccupation = GetCoreOccupationWarScore(opponentTag, countryTag, enemyStartingProvinces);

        // Kayıplar ve fetihler iki tarafın savaş başındaki gücüne göre ölçülür.
        // Böylece tek bir kayıp veya vilayet, küçük devletlere mutlak sayılarla
        // yapay biçimde yüksek skor kazandırmaz.
        score = ((enemyCasualtyRatio - ownCasualtyRatio) * 40f) +
                (battleBalance * 10f) +
                ((ownCaptureRatio - enemyCaptureRatio) * 45f) +
                enemyCoreOccupation - ownCoreOccupation;
        return true;
    }

    float GetCoreOccupationWarScore(string countryTag, string opponentTag, int startingProvinceCount)
    {
        MapManager map = MapManager.Instance;
        if (map == null || string.IsNullOrEmpty(countryTag) || string.IsNullOrEmpty(opponentTag)) return 0f;
        EconomyManager economy = EconomyManager.Instance;
        if (economy == null) return 0f;

        float occupiedCoreWeight = 0f;
        foreach (string provinceId in economy.GetOwnedProvinces(countryTag))
        {
            ProvinceData province = map.GetProvince(provinceId);
            if (province == null || !province.IsLand || province.OwnerTag != countryTag ||
                province.CoreOwnerTag != countryTag || province.ControllerTag != opponentTag) continue;

            // Nüfus yalnızca sınırlı ek ağırlık verir; işgal oranı savaş
            // başındaki vilayet sayısına bölünerek normalize edilir.
            int population = economy.GetProvince(province.id)?.Population ?? 0;
            occupiedCoreWeight += 1f + (Mathf.Clamp(population / 1000f, 0f, 20f) / 80f);
        }
        return Mathf.Clamp01(occupiedCoreWeight / Mathf.Max(1, startingProvinceCount)) * 25f;
    }

    public int GetWarDuration(string countryTag, string opponentTag)
    {
        return TryGetWar(countryTag, opponentTag, out WarState war) ? war.processedTurns : 0;
    }

    internal bool TryGetStrategicWarRead(string countryTag, string opponentTag, out WorldStrategicWarRead evidence)
    {
        evidence = default;
        if (!TryGetWar(countryTag, opponentTag, out WarState war)) return false;
        double? exhaustion = war.peaceInitialized
            ? (double?)(war.firstTag == countryTag ? war.firstWarExhaustion : war.secondWarExhaustion) : null;
        evidence = new WorldStrategicWarRead(opponentTag, war.processedTurns, exhaustion);
        return true;
    }

    public float GetWarExhaustion(string countryTag, string opponentTag)
    {
        if (!TryGetWar(countryTag, opponentTag, out WarState war)) return 0f;
        return war.firstTag == countryTag ? war.firstWarExhaustion : war.secondWarExhaustion;
    }

    // Toprak kaybi ve yenilgi baskisi arttikca ulke savunma icin kaynaklarini
    // daha sert kullanir. Bu, savas baslatmak icin bir asker esigi degildir.
    public float GetEmergencyMobilizationFactor(string countryTag)
    {
        if (string.IsNullOrEmpty(countryTag)) return 0f;

        EconomyManager economy = EconomyManager.Instance;
        if (economy == null) return 0f;

        float strongestSignal = 0f;
        foreach (WarState war in _wars.Values)
        {
            if (war.firstTag != countryTag && war.secondTag != countryTag) continue;

            bool isFirst = war.firstTag == countryTag;
            int startingProvinces = isFirst ? war.firstStartingProvinceCount : war.secondStartingProvinceCount;
            int currentProvinces = economy.GetOwnedProvinces(countryTag).Count;
            float territoryLoss = Mathf.Clamp01((startingProvinces - currentProvinces) / (float)Mathf.Max(1, startingProvinces));
            TryGetWarScore(countryTag, isFirst ? war.secondTag : war.firstTag, out float warScore);
            float defeatPressure = Mathf.Clamp01(-warScore / 120f);
            float lastProvincePressure = currentProvinces <= 1 ? 1f : currentProvinces == 2 ? 0.55f : 0f;
            float signal = Mathf.Clamp01((territoryLoss * 0.70f) + (defeatPressure * 0.45f) + (lastProvincePressure * 0.45f));
            strongestSignal = Mathf.Max(strongestSignal, signal);
        }

        return strongestSignal;
    }

    public bool TryGetWarFatigueBreakdown(string countryTag, string opponentTag, out WarFatigueBreakdown breakdown)
    {
        breakdown = default;
        if (!TryGetWar(countryTag, opponentTag, out WarState war)) return false;

        breakdown = BuildFatigueBreakdown(war, countryTag);
        return true;
    }

    public float GetPeaceDesire(string countryTag, string opponentTag)
    {
        if (!TryGetWarFatigueBreakdown(countryTag, opponentTag, out WarFatigueBreakdown fatigue)) return 0f;
        TryGetWarScore(countryTag, opponentTag, out float warScore);
        float defeatPressure = Mathf.Clamp01(-warScore / 120f) * 30f;
        float militaryAdjustment = GetMilitaryPeaceAdjustment(countryTag, opponentTag);
        return Mathf.Clamp(fatigue.total + defeatPressure + militaryAdjustment, 0f, 100f);
    }

    float GetMilitaryPeaceAdjustment(string countryTag, string opponentTag)
    {
        EconomyManager economy = EconomyManager.Instance;
        ArmyManager army = ArmyManager.Instance;
        MapManager map = MapManager.Instance;
        if (economy == null || army == null || map == null) return 0f;

        int ownForce = GetCountryTroopCount(countryTag, economy, army, map);
        int opponentForce = GetCountryTroopCount(opponentTag, economy, army, map);
        float ratio = ownForce / (float)Mathf.Max(1, opponentForce);
        if (ratio >= 1f)
            return -Mathf.Clamp((ratio - 1f) * 18f, 0f, 28f);
        return Mathf.Clamp((1f - ratio) * 28f, 0f, 32f);
    }

    public List<WarDebugSnapshot> GetActiveWarDebugSnapshots()
    {
        List<WarDebugSnapshot> snapshots = new List<WarDebugSnapshot>(_wars.Count);
        foreach (WarState war in _wars.Values)
        {
            snapshots.Add(new WarDebugSnapshot
            {
                firstTag = war.firstTag,
                secondTag = war.secondTag,
                duration = war.processedTurns,
                firstCasualties = war.firstCasualties,
                secondCasualties = war.secondCasualties,
                firstCaptures = war.firstProvincesCaptured,
                secondCaptures = war.secondProvincesCaptured,
                firstAnnexedProvinces = GetAnnexedTheatreCount(war, war.firstTag),
                secondAnnexedProvinces = GetAnnexedTheatreCount(war, war.secondTag),
                firstAnnexationLimit = war.firstAnnexationLimit,
                secondAnnexationLimit = war.secondAnnexationLimit,
                firstCapitalOccupiedTurns = war.firstCapitalOccupiedTurns,
                secondCapitalOccupiedTurns = war.secondCapitalOccupiedTurns,
                lastProvinceCaptureTurn = war.lastProvinceCaptureTurn,
                firstFatigue = BuildFatigueBreakdown(war, war.firstTag),
                secondFatigue = BuildFatigueBreakdown(war, war.secondTag),
                firstPeaceDesire = GetPeaceDesire(war.firstTag, war.secondTag),
                secondPeaceDesire = GetPeaceDesire(war.secondTag, war.firstTag)
            });
        }
        snapshots.Sort((left, right) =>
        {
            int first = string.CompareOrdinal(left.firstTag, right.firstTag);
            return first != 0 ? first : string.CompareOrdinal(left.secondTag, right.secondTag);
        });
        return snapshots;
    }

    // Eski cagrilar icin API korunur; tur basina Console telemetry'si kapatildi.
    public void LogActiveWarDebug(int turn, string context)
    {
    }

    public List<WarStateSave> ExportState()
    {
        List<WarStateSave> result = new List<WarStateSave>();
        foreach (WarState war in _wars.Values)
        {
            result.Add(new WarStateSave
            {
                pendingPeaceOffer = war.pendingPeaceOffer?.Copy(),
                peaceInitialized = war.peaceInitialized,
                conferenceReady = war.conferenceReady,
                forcedPeaceWinner = war.forcedPeaceWinner,
                firstStartingPower = war.firstStartingPower,
                secondStartingPower = war.secondStartingPower,
                firstPeaceIncome = war.firstPeaceIncome,
                secondPeaceIncome = war.secondPeaceIncome,
                accessTurns = war.accessTurns,
                pactTurns = war.pactTurns,
                firstPopulationLoss = war.firstPopulationLoss,
                secondPopulationLoss = war.secondPopulationLoss,
                firstEconomyLoss = war.firstEconomyLoss,
                secondEconomyLoss = war.secondEconomyLoss,
                firstTag = war.firstTag,
                secondTag = war.secondTag,
                startedTurn = war.startedTurn,
                processedTurns = war.processedTurns,
                firstCasualties = war.firstCasualties,
                secondCasualties = war.secondCasualties,
                firstBattleWins = war.firstBattleWins,
                secondBattleWins = war.secondBattleWins,
                firstProvincesCaptured = war.firstProvincesCaptured,
                secondProvincesCaptured = war.secondProvincesCaptured,
                firstWarExhaustion = war.firstWarExhaustion,
                secondWarExhaustion = war.secondWarExhaustion,
                firstStartingProvinceCount = war.firstStartingProvinceCount,
                secondStartingProvinceCount = war.secondStartingProvinceCount,
                firstStartingTroops = war.firstStartingTroops,
                secondStartingTroops = war.secondStartingTroops,
                firstStartingIncome = war.firstStartingIncome,
                secondStartingIncome = war.secondStartingIncome,
                lastProvinceCaptureTurn = war.lastProvinceCaptureTurn,
                firstBestTerritoryGain = war.firstBestTerritoryGain,
                secondBestTerritoryGain = war.secondBestTerritoryGain,
                firstAnnexationLimit = war.firstAnnexationLimit,
                secondAnnexationLimit = war.secondAnnexationLimit,
                firstCapitalOccupiedTurns = war.firstCapitalOccupiedTurns,
                secondCapitalOccupiedTurns = war.secondCapitalOccupiedTurns,
                firstTheatreProvinceIds = new List<string>(war.firstTheatreProvinceIds),
                secondTheatreProvinceIds = new List<string>(war.secondTheatreProvinceIds)
            });
        }
        return result;
    }

    public void ImportState(List<WarStateSave> savedWars)
    {
        _wars.Clear();
        negotiationPoints.Clear();
        negotiationFinanceRevision = long.MinValue;
        if (savedWars == null) return;

        foreach (WarStateSave saved in savedWars)
        {
            if (saved == null || string.IsNullOrEmpty(saved.firstTag) || string.IsNullOrEmpty(saved.secondTag)) continue;
            _wars[MakeKey(saved.firstTag, saved.secondTag)] = new WarState
            {
                pendingPeaceOffer = saved.pendingPeaceOffer?.Copy(),
                peaceInitialized = saved.peaceInitialized,
                conferenceReady = saved.conferenceReady,
                forcedPeaceWinner = saved.forcedPeaceWinner,
                firstStartingPower = saved.firstStartingPower,
                secondStartingPower = saved.secondStartingPower,
                firstPeaceIncome = saved.firstPeaceIncome,
                secondPeaceIncome = saved.secondPeaceIncome,
                accessTurns = saved.accessTurns,
                pactTurns = saved.pactTurns,
                firstPopulationLoss = saved.firstPopulationLoss,
                secondPopulationLoss = saved.secondPopulationLoss,
                firstEconomyLoss = saved.firstEconomyLoss,
                secondEconomyLoss = saved.secondEconomyLoss,
                firstTag = saved.firstTag,
                secondTag = saved.secondTag,
                startedTurn = Mathf.Max(1, saved.startedTurn),
                processedTurns = Mathf.Max(0, saved.processedTurns),
                firstCasualties = Mathf.Max(0, saved.firstCasualties),
                secondCasualties = Mathf.Max(0, saved.secondCasualties),
                firstBattleWins = Mathf.Max(0, saved.firstBattleWins),
                secondBattleWins = Mathf.Max(0, saved.secondBattleWins),
                firstProvincesCaptured = Mathf.Max(0, saved.firstProvincesCaptured),
                secondProvincesCaptured = Mathf.Max(0, saved.secondProvincesCaptured),
                firstWarExhaustion = Mathf.Clamp(saved.firstWarExhaustion, 0f, 100f),
                secondWarExhaustion = Mathf.Clamp(saved.secondWarExhaustion, 0f, 100f),
                firstStartingProvinceCount = Mathf.Max(0, saved.firstStartingProvinceCount),
                secondStartingProvinceCount = Mathf.Max(0, saved.secondStartingProvinceCount),
                firstStartingTroops = Mathf.Max(0, saved.firstStartingTroops),
                secondStartingTroops = Mathf.Max(0, saved.secondStartingTroops),
                firstStartingIncome = Mathf.Max(0f, saved.firstStartingIncome),
                secondStartingIncome = Mathf.Max(0f, saved.secondStartingIncome),
                lastProvinceCaptureTurn = Mathf.Max(0, saved.lastProvinceCaptureTurn),
                firstBestTerritoryGain = Mathf.Max(0, saved.firstBestTerritoryGain),
                secondBestTerritoryGain = Mathf.Max(0, saved.secondBestTerritoryGain),
                firstAnnexationLimit = Mathf.Max(0, saved.firstAnnexationLimit),
                secondAnnexationLimit = Mathf.Max(0, saved.secondAnnexationLimit),
                firstCapitalOccupiedTurns = Mathf.Max(0, saved.firstCapitalOccupiedTurns),
                secondCapitalOccupiedTurns = Mathf.Max(0, saved.secondCapitalOccupiedTurns),
                firstTheatreProvinceIds = saved.firstTheatreProvinceIds != null ? new List<string>(saved.firstTheatreProvinceIds) : new List<string>(),
                secondTheatreProvinceIds = saved.secondTheatreProvinceIds != null ? new List<string>(saved.secondTheatreProvinceIds) : new List<string>()
            };
        }
    }

    public void PrepareRuleStateForLoad()
    {
        // Eski kaydın eksik başlangıçları, bütün ortak yükleme bittikten sonra
        // tamamlanır. İlk teklif/UI sorgusu yetkili savaş kaydını değiştirmez.
        foreach (var war in _wars.Values)
        {
            EnsureWarBaselines(war);
            InitializePeaceConference(war);
        }
    }

    void HandleWarDeclared(string attackerTag, string defenderTag)
    {
        string key = MakeKey(attackerTag, defenderTag);
        if (_wars.ContainsKey(key)) return;

        _wars[key] = new WarState
        {
            firstTag = attackerTag,
            secondTag = defenderTag,
            startedTurn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 1,
            lastProvinceCaptureTurn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 1
        };
        EnsureWarBaselines(_wars[key]);
        InitializePeaceConference(_wars[key]);
        OnWarStateChanged?.Invoke(attackerTag, defenderTag);
    }

    void HandlePeaceMade(string firstTag, string secondTag)
    {
        RestoreUnannexedOccupation(firstTag, secondTag);
        ArmyManager.Instance?.EvacuateTroopsAfterPeace(firstTag, secondTag);
        _wars.Remove(MakeKey(firstTag, secondTag));
        OnWarStateChanged?.Invoke(firstTag, secondTag);
    }

    void HandleCombatResolved(ArmyManager.CombatReport report)
    {
        if (report == null || !TryGetWar(report.attackerTag, report.defenderTag, out WarState war)) return;

        RecordPeaceCivilianLosses(war, report);
        AddCasualties(war, report.attackerTag, report.attackerLosses);
        AddCasualties(war, report.defenderTag, report.defenderLosses);
        if (report.attackerWon)
        {
            AddBattleWin(war, report.attackerTag);
        }
        else
        {
            AddBattleWin(war, report.defenderTag);
        }

        UpdateWarExhaustion(war);

        OnWarStateChanged?.Invoke(war.firstTag, war.secondTag);
    }

    void HandleProvinceCaptured(string fromId, string toId, string previousOwnerTag, string newOwnerTag, int survivors)
    {
        if (!TryGetWar(previousOwnerTag, newOwnerTag, out WarState war)) return;

        AddProvinceCapture(war, newOwnerTag);
        RecordStrategicTerritoryProgress(war, newOwnerTag);
        UpdateWarExhaustion(war);
        OnWarStateChanged?.Invoke(war.firstTag, war.secondTag);
    }

    void RecordStrategicTerritoryProgress(WarState war, string captorTag)
    {
        if (war == null || string.IsNullOrEmpty(captorTag)) return;

        EconomyManager economy = EconomyManager.Instance;
        if (economy == null) return;

        int currentTurn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : war.lastProvinceCaptureTurn;
        if (captorTag == war.firstTag)
        {
            int gain = economy.GetOwnedProvinces(war.firstTag).Count - war.firstStartingProvinceCount;
            if (gain > war.firstBestTerritoryGain)
            {
                war.firstBestTerritoryGain = gain;
                war.lastProvinceCaptureTurn = currentTurn;
            }
        }
        else if (captorTag == war.secondTag)
        {
            int gain = economy.GetOwnedProvinces(war.secondTag).Count - war.secondStartingProvinceCount;
            if (gain > war.secondBestTerritoryGain)
            {
                war.secondBestTerritoryGain = gain;
                war.lastProvinceCaptureTurn = currentTurn;
            }
        }
    }

    int GetAnnexedTheatreCount(WarState war, string countryTag)
    {
        if (war == null || string.IsNullOrEmpty(countryTag)) return 0;

        EconomyManager economy = EconomyManager.Instance;
        if (economy == null) return 0;

        bool isFirst = countryTag == war.firstTag;
        if (!isFirst && countryTag != war.secondTag) return 0;

        int startingProvinceCount = isFirst ? war.firstStartingProvinceCount : war.secondStartingProvinceCount;
        int currentProvinceCount = economy.GetOwnedProvinces(countryTag).Count;
        return Mathf.Max(0, currentProvinceCount - startingProvinceCount);
    }

    public bool ShouldUseWhitePeace(string firstTag, string secondTag)
    {
        if (!TryGetWar(firstTag, secondTag, out WarState war) || war.processedTurns >= 10) return false;
        if (!TryGetWarScore(firstTag, secondTag, out float score) || Mathf.Abs(score) >= 80f) return false;
        return true;
    }

    public int RestoreOccupiedCoreProvincesForWhitePeace(string firstTag, string secondTag)
    {
        MapManager map = MapManager.Instance;
        CountryManager countries = CountryManager.Instance;
        if (map == null || countries == null) return 0;

        EconomyManager economy = EconomyManager.Instance;
        if (economy == null) return 0;
        HashSet<string> restoreIds = new HashSet<string>();
        foreach (string provinceId in economy.GetOwnedProvinces(firstTag))
        {
            ProvinceData province = map.GetProvince(provinceId);
            if (province == null || !province.IsLand) continue;
            if ((province.CoreOwnerTag == firstTag && province.ControllerTag == secondTag) ||
                (province.CoreOwnerTag == secondTag && province.ControllerTag == firstTag))
                restoreIds.Add(province.id);
        }
        foreach (string provinceId in economy.GetOwnedProvinces(secondTag))
        {
            ProvinceData province = map.GetProvince(provinceId);
            if (province == null || !province.IsLand) continue;
            if ((province.CoreOwnerTag == firstTag && province.ControllerTag == secondTag) ||
                (province.CoreOwnerTag == secondTag && province.ControllerTag == firstTag))
                restoreIds.Add(province.id);
        }

        int restored = 0;
        foreach (string provinceId in restoreIds)
        {
            ProvinceData province = map.GetProvince(provinceId);
            if (province == null || string.IsNullOrEmpty(province.CoreOwnerTag) || province.ControllerTag == province.CoreOwnerTag)
                continue;
            if (countries.OccupyProvince(province.id, province.CoreOwnerTag)) restored++;
        }
        return restored;
    }

    void UpdateForcedPeaceStatus(WarState war)
    {
        if (war == null) return;
        bool firstCollapsed = IsCountryDefeated(war.firstTag);
        bool secondCollapsed = IsCountryDefeated(war.secondTag);
        war.firstCapitalOccupiedTurns = IsCapitalOccupiedBy(war.firstTag, war.secondTag)
            ? war.firstCapitalOccupiedTurns + 1 : 0;
        war.secondCapitalOccupiedTurns = IsCapitalOccupiedBy(war.secondTag, war.firstTag)
            ? war.secondCapitalOccupiedTurns + 1 : 0;

        if (secondCollapsed)
            ForcePeaceTreaty(war, war.firstTag, war.secondTag);
        else if (firstCollapsed)
            ForcePeaceTreaty(war, war.secondTag, war.firstTag);
    }

    bool IsCountryFullyOccupied(string ownerTag, string occupierTag)
    {
        MapManager map = MapManager.Instance;
        EconomyManager economy = EconomyManager.Instance;
        if (map == null || economy == null || string.IsNullOrEmpty(ownerTag) || string.IsNullOrEmpty(occupierTag)) return false;
        List<string> owned = economy.GetOwnedProvinces(ownerTag);
        if (owned == null || owned.Count == 0) return false;
        foreach (string provinceId in owned)
        {
            ProvinceData province = map.GetProvince(provinceId);
            if (province == null || !province.IsLand || province.ControllerTag != occupierTag) return false;
        }
        return true;
    }

    bool IsCountryDefeated(string ownerTag)
    {
        var map = MapManager.Instance; var economy = EconomyManager.Instance; var diplomacy = DiplomacyManager.Instance;
        if (map == null || economy == null || diplomacy == null || string.IsNullOrEmpty(ownerTag)) return false;
        var owned = economy.GetOwnedProvinces(ownerTag);
        if (owned == null || owned.Count == 0) return false;
        foreach (string id in owned)
        {
            var province = map.GetProvince(id);
            if (province?.IsLand != true || province.OwnerTag != ownerTag || province.ControllerTag == ownerTag
                || !diplomacy.IsAtWar(ownerTag, province.ControllerTag)) return false;
        }
        return true;
    }

    bool IsCapitalOccupiedBy(string ownerTag, string occupierTag)
    {
        CountryManager countries = CountryManager.Instance;
        ProvinceData capital = MapManager.Instance?.GetProvince(countries?.GetCapitalProvinceId(ownerTag));
        return capital != null && capital.IsLand && capital.OwnerTag == ownerTag && capital.ControllerTag == occupierTag;
    }

    // Zorunlu konferans: sadece fiilen isgal edilen vilayetler kalici olarak devredilebilir.
    void ForcePeaceTreaty(WarState war, string attackerTag, string defenderTag)
    {
        BeginPeaceConference(war, attackerTag);
    }

    void ForcePeaceTreaty(WarState war)
    {
        if (war != null) ForcePeaceTreaty(war, war.firstTag, war.secondTag);
    }

    List<ProvinceData> GetOccupiedProvinces(string occupierTag, string ownerTag, MapManager map)
    {
        List<ProvinceData> result = new List<ProvinceData>();
        EconomyManager economy = EconomyManager.Instance;
        if (economy == null) return result;
        foreach (string provinceId in economy.GetOwnedProvinces(ownerTag))
        {
            ProvinceData province = map.GetProvince(provinceId);
            if (province != null && province.IsLand && province.OwnerTag == ownerTag && province.ControllerTag == occupierTag)
                result.Add(province);
        }
        return result;
    }

    static bool IsCoastalProvince(ProvinceData province, MapManager map)
    {
        if (province?.neighbors == null) return false;
        foreach (string neighborId in province.neighbors)
            if (map.GetProvince(neighborId)?.IsSea == true) return true;
        return false;
    }

    public void RestoreUnannexedOccupation(string firstTag, string secondTag)
    {
        MapManager map = MapManager.Instance;
        CountryManager countries = CountryManager.Instance;
        if (map == null || countries == null) return;
        foreach (ProvinceData province in map.GetAllProvinces())
        {
            if (province == null || !province.IsLand || province.ControllerTag == province.OwnerTag) continue;
            bool isWarOccupation = (province.OwnerTag == firstTag && province.ControllerTag == secondTag) ||
                                   (province.OwnerTag == secondTag && province.ControllerTag == firstTag);
            if (isWarOccupation) countries.OccupyProvince(province.id, province.OwnerTag);
        }
    }

    bool ShouldBotProposePeaceOffer(WarState war, string actorTag, string enemyTag)
    {
        // Barışı kabul etmek, kazanılan veya henüz kayıp yaşanmayan savaşta teklif göndermek değildir.
        return ShouldBotAcceptPeaceOffer(war, actorTag, enemyTag)
            && TryGetWarScore(actorTag, enemyTag, out float score) && score < 0f;
    }

    bool ShouldBotAcceptPeaceOffer(WarState war, string actorTag, string enemyTag)
    {
        if (war == null || DiplomacyManager.Instance?.IsAtWar(actorTag, enemyTag) != true) return false;
        if (war.processedTurns >= 40 || IsCountryDefeated(actorTag) || IsCountryDefeated(enemyTag)) return true;
        var economy = EconomyManager.Instance;
        var army = ArmyManager.Instance;
        if (economy == null || army == null) return false;
        double ownPower = Math.Max(0, economy.GetTreasuryExact(actorTag)) / 5d
            + army.GetCountryTroopCount(actorTag, economy) + economy.GetOwnedProvinces(actorTag).Count;
        double enemyPower = Math.Max(0, economy.GetTreasuryExact(enemyTag)) / 5d
            + army.GetCountryTroopCount(enemyTag, economy) + economy.GetOwnedProvinces(enemyTag).Count;
        return ownPower < Math.Max(1, enemyPower) * .475d || GetPeaceDesire(actorTag, enemyTag) >= 80;
    }

    void EnsureWarBaselines(WarState war)
    {
        if (war == null) return;

        EconomyManager economy = EconomyManager.Instance;
        MapManager map = MapManager.Instance;
        ArmyManager army = ArmyManager.Instance;
        if (economy == null || map == null || army == null) return;

        if (war.firstStartingProvinceCount <= 0)
            war.firstStartingProvinceCount = Mathf.Max(1, economy.GetOwnedProvinces(war.firstTag).Count);
        if (war.secondStartingProvinceCount <= 0)
            war.secondStartingProvinceCount = Mathf.Max(1, economy.GetOwnedProvinces(war.secondTag).Count);
        if (war.firstStartingTroops <= 0)
            war.firstStartingTroops = Mathf.Max(1, GetCountryTroopCount(war.firstTag, economy, army, map));
        if (war.secondStartingTroops <= 0)
            war.secondStartingTroops = Mathf.Max(1, GetCountryTroopCount(war.secondTag, economy, army, map));
        if (war.firstStartingIncome <= 0f)
            war.firstStartingIncome = Mathf.Max((float)EconomyRules.FromLegacy(0.1d), economy.GetGrossIncomeForRecruitment(war.firstTag));
        if (war.secondStartingIncome <= 0f)
            war.secondStartingIncome = Mathf.Max((float)EconomyRules.FromLegacy(0.1d), economy.GetGrossIncomeForRecruitment(war.secondTag));
        if (war.lastProvinceCaptureTurn <= 0)
            war.lastProvinceCaptureTurn = war.startedTurn;
    }

    void UpdateWarExhaustion(WarState war)
    {
        if (war == null) return;
        WarFatigueBreakdown first = BuildFatigueBreakdown(war, war.firstTag);
        WarFatigueBreakdown second = BuildFatigueBreakdown(war, war.secondTag);
        war.firstWarExhaustion = first.total;
        war.secondWarExhaustion = second.total;
    }

    WarFatigueBreakdown BuildFatigueBreakdown(WarState war, string countryTag)
    {
        if (war == null || string.IsNullOrEmpty(countryTag)) return default;

        EconomyManager economy = EconomyManager.Instance;
        if (economy == null) return default;

        bool isFirst = war.firstTag == countryTag;
        int startingProvinces = isFirst ? war.firstStartingProvinceCount : war.secondStartingProvinceCount;
        int startingTroops = isFirst ? war.firstStartingTroops : war.secondStartingTroops;
        float startingIncome = isFirst ? war.firstStartingIncome : war.secondStartingIncome;
        int casualties = isFirst ? war.firstCasualties : war.secondCasualties;
        int currentProvinces = economy.GetOwnedProvinces(countryTag).Count;
        float currentIncome = Mathf.Max(0f, economy.GetGrossIncomeForRecruitment(countryTag));

        float territoryLossRatio = Mathf.Clamp01((startingProvinces - currentProvinces) / (float)Mathf.Max(1, startingProvinces));
        int territoryGain = Mathf.Max(0, currentProvinces - startingProvinces);
        float occupationRatio = Mathf.Clamp01(territoryGain / (float)Mathf.Max(6, Mathf.RoundToInt(startingProvinces * 0.6f)));
        float durationRatio = 1f - Mathf.Exp(-war.processedTurns / 180f);
        int currentTurn = TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : war.startedTurn + war.processedTurns;
        int stalledTurns = Mathf.Max(0, currentTurn - Mathf.Max(war.startedTurn, war.lastProvinceCaptureTurn));
        float stalemateRatio = 1f - Mathf.Exp(-stalledTurns / 120f);
        float casualtyLossRatio = Mathf.Clamp01(casualties / (float)Mathf.Max(1, startingTroops));
        float incomeLossRatio = Mathf.Clamp01((startingIncome - currentIncome) / Mathf.Max((float)EconomyRules.FromLegacy(0.1d), startingIncome));
        float occupationDisruption = GetOccupationDisruption(countryTag, economy);
        float occupationStrain = occupationRatio * occupationDisruption * 34f;

        return new WarFatigueBreakdown
        {
            territoryLoss = territoryLossRatio * 35f,
            duration = durationRatio * 16f,
            casualtyLoss = casualtyLossRatio * 25f,
            incomeLoss = incomeLossRatio * 20f,
            occupation = occupationStrain,
            stalemate = stalemateRatio * 24f,
            total = Mathf.Clamp((territoryLossRatio * 35f) + (durationRatio * 16f) + (casualtyLossRatio * 25f) + (incomeLossRatio * 20f) + occupationStrain + (stalemateRatio * 24f), 0f, 100f)
        };
    }

    static float GetOccupationDisruption(string countryTag, EconomyManager economy)
    {
        if (economy == null || string.IsNullOrEmpty(countryTag)) return 0f;

        List<string> provinceIds = economy.GetOwnedProvinces(countryTag);
        if (provinceIds.Count == 0) return 0f;

        float loyaltySum = 0f;
        for (int index = 0; index < provinceIds.Count; index++)
        {
            ProvinceRuntimeData province = economy.GetProvince(provinceIds[index]);
            if (province != null) loyaltySum += province.Loyalty;
        }

        float averageLoyalty = loyaltySum / provinceIds.Count;
        // Yeni isgal edilen alanlar ilk anda yuksek sadakatli eski vilayetlerin
        // ortalamasina karismaz. Bu taban, net toprak buyumesinin her durumda
        // yonetsel ve lojistik maliyet yaratmasini saglar.
        return Mathf.Lerp(0.55f, 1f, 1f - Mathf.Clamp01(averageLoyalty / 100f));
    }

    static int GetCountryTroopCount(string countryTag, EconomyManager economy, ArmyManager army, MapManager map)
    {
        int total = economy != null ? economy.GetTotalTroops(countryTag) : 0;
        if (army == null || map == null) return total;

        return total + army.GetSeaTroopTotalForCountry(countryTag);
    }

    static void AddCasualties(WarState war, string countryTag, int casualties)
    {
        if (countryTag == war.firstTag) war.firstCasualties += Mathf.Max(0, casualties);
        else if (countryTag == war.secondTag) war.secondCasualties += Mathf.Max(0, casualties);
    }

    static void AddBattleWin(WarState war, string countryTag)
    {
        if (countryTag == war.firstTag) war.firstBattleWins++;
        else if (countryTag == war.secondTag) war.secondBattleWins++;
    }

    static void AddProvinceCapture(WarState war, string countryTag)
    {
        if (countryTag == war.firstTag) war.firstProvincesCaptured++;
        else if (countryTag == war.secondTag) war.secondProvincesCaptured++;
    }

    bool TryGetWar(string firstTag, string secondTag, out WarState war)
    {
        return _wars.TryGetValue(MakeKey(firstTag, secondTag), out war);
    }

    static string MakeKey(string firstTag, string secondTag)
    {
        return string.CompareOrdinal(firstTag, secondTag) < 0
            ? firstTag + "|" + secondTag
            : secondTag + "|" + firstTag;
    }
}
