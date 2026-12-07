using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Hegemonya.Diplomacy;
using UnityEngine;

// Development-only keyboard tool. It creates no scene object or normal-game UI.
public sealed class DiplomacySimulationDebugRunner : MonoBehaviour
{
    const int TurnsPerFrame = 20;
    const int MaxReportRows = 12;
    const int MaxWarEventRows = 24;
    const int MaxStoredReports = 16;
    const int MaxCaptureDetailsPerTurn = 12;
    const string ReportFolderName = "SimulationReports";

    Coroutine _simulation;
    readonly List<SimulationReport> _reportHistory = new List<SimulationReport>();

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void CreateForDevelopment()
    {
        GameObject root = new GameObject("[Debug] Diplomacy Simulation");
        DontDestroyOnLoad(root);
        root.AddComponent<DiplomacySimulationDebugRunner>();
    }
#endif

    void Update()
    {
        if (_simulation != null) return;

        if (Input.GetKeyDown(KeyCode.F7)) PrintStoredReports();
        else if (Input.GetKeyDown(KeyCode.F8)) _reportHistory.Clear();
        else if (Input.GetKeyDown(KeyCode.F1)) StartSimulation(10);
        else if (Input.GetKeyDown(KeyCode.F2)) StartSimulation(50);
        else if (Input.GetKeyDown(KeyCode.F3)) StartSimulation(100);
        else if (Input.GetKeyDown(KeyCode.F4)) StartSimulation(200);
        else if (Input.GetKeyDown(KeyCode.F5)) StartSimulation(500);
        else if (Input.GetKeyDown(KeyCode.F6)) StartSimulation(1000);
    }

    void StartSimulation(int turnCount)
    {
        if (TurnManager.Instance == null || DiplomacyManager.Instance == null || CountryManager.Instance == null)
        {
            return;
        }

        _simulation = StartCoroutine(RunSimulation(turnCount));
    }

    IEnumerator RunSimulation(int turnCount)
    {
        TurnManager turnManager = TurnManager.Instance;
        DiplomacyManager diplomacy = DiplomacyManager.Instance;
        List<string> countryTags = GetCountryTags();
        if (turnManager == null || diplomacy == null || countryTags.Count < 2)
        {
            _simulation = null;
            yield break;
        }

        int firstTurn = turnManager.CurrentTurn;
        WarSimulationTrace warTrace = new WarSimulationTrace();
        TurnSimulationTrace turnTrace = new TurnSimulationTrace(GetActiveCountryTags());
        Action<string, string> warDeclared = (attackerTag, defenderTag) =>
        {
            int turn = turnManager != null ? turnManager.CurrentTurn : 0;
            warTrace.AddDeclaration(turn, attackerTag, defenderTag);
            turnTrace.AddDeclaration(turn, attackerTag, defenderTag, diplomacy);
        };
        Action<string, string> peaceMade = (firstTag, secondTag) =>
        {
            int turn = turnManager != null ? turnManager.CurrentTurn : 0;
            warTrace.AddPeace(turn, firstTag, secondTag);
            turnTrace.AddPeace(turn, firstTag, secondTag);
        };
        Action<string, string, string, string, int> provinceCaptured = (fromId, toId, previousOwner, newOwner, survivors) =>
            turnTrace.AddCapture(turnManager != null ? turnManager.CurrentTurn : 0, previousOwner, newOwner, toId, survivors);
        Action<ArmyManager.CombatReport> combatResolved = report =>
            turnTrace.AddCombat(turnManager != null ? turnManager.CurrentTurn : 0, report);
        Action<string, int> troopsRecruited = (provinceId, amount) =>
            turnTrace.AddRecruitment(turnManager != null ? turnManager.CurrentTurn : 0, amount);

        DiplomacyManager.OnWarDeclared += warDeclared;
        DiplomacyManager.OnPeaceMade += peaceMade;
        ArmyManager.OnProvinceCaptured += provinceCaptured;
        ArmyManager.OnCombatResolved += combatResolved;
        ArmyManager.OnTroopsRecruited += troopsRecruited;

        turnManager.BeginSimulationPresentationSuppression();
        try
        {
            for (int i = 0; i < turnCount; i++)
            {
                if (turnManager == null)
                {
                    _simulation = null;
                    yield break;
                }

                turnManager.EndTurnForSimulation();
                turnTrace.CompleteTurn(turnManager.CurrentTurn - 1);
                if ((i + 1) % TurnsPerFrame == 0)
                    yield return null;
            }
        }
        finally
        {
            turnManager?.EndSimulationPresentationSuppression();
            DiplomacyManager.OnWarDeclared -= warDeclared;
            DiplomacyManager.OnPeaceMade -= peaceMade;
            ArmyManager.OnProvinceCaptured -= provinceCaptured;
            ArmyManager.OnCombatResolved -= combatResolved;
            ArmyManager.OnTroopsRecruited -= troopsRecruited;
        }

        turnManager.RefreshPresentationAfterSimulation();
        AddStoredReport(new SimulationReport(
            firstTurn,
            turnManager.CurrentTurn,
            turnCount,
            BuildWarReport(firstTurn, turnManager.CurrentTurn, turnCount, warTrace),
            BuildEconomyReport(firstTurn, turnManager.CurrentTurn, turnCount, countryTags),
            turnTrace.BuildLedger(firstTurn, turnManager.CurrentTurn)));
        _simulation = null;
    }

    void AddStoredReport(SimulationReport report)
    {
        if (_reportHistory.Count >= MaxStoredReports)
            _reportHistory.RemoveAt(0);

        _reportHistory.Add(report);
    }

    public void PrintStoredReports()
    {
        if (_reportHistory.Count == 0)
        {
            return;
        }

        StringBuilder report = new StringBuilder();
        report.AppendLine("[SimulationHistory] ==================================");
        report.Append("Olusturma zamani: ").Append(System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).AppendLine();
        report.Append("Mevcut tur: ").Append(TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : 0).AppendLine();
        report.Append("Kayitli simulasyon: ").Append(_reportHistory.Count).AppendLine();
        report.AppendLine("Bu dosya her turdaki savas/baris, fetih, muharebe, asker alimi, elenme ve mevcut diplomasi agini icerir.");
        for (int index = 0; index < _reportHistory.Count; index++)
        {
            SimulationReport item = _reportHistory[index];
            report.AppendLine();
            report.Append("KAYIT ").Append(index + 1).Append(" | Tur ")
                .Append(item.firstTurn).Append(" -> ").Append(item.finalTurn)
                .Append(" | ").Append(item.simulatedTurns).AppendLine(" tur");
            report.AppendLine(item.warReport);
            report.AppendLine(item.economyReport);
            report.AppendLine(item.turnLedger);
        }
        AppendCurrentCountrySnapshot(report);
        AppendCurrentWarSnapshot(report);
        AppendBilateralDiplomacySnapshot(report);
        report.Append("======================================================");

        string path = WriteReportToFile(report.ToString());
        if (string.IsNullOrEmpty(path)) return;
    }

    static string WriteReportToFile(string contents)
    {
        try
        {
            string directory = Path.Combine(Application.persistentDataPath, ReportFolderName);
            Directory.CreateDirectory(directory);
            string fileName = "SimulationHistory_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";
            string path = Path.Combine(directory, fileName);
            File.WriteAllText(path, contents, new UTF8Encoding(false));
            return path;
        }
        catch (System.Exception exception)
        {
            Debug.LogError("[SimulationHistory] Rapor dosyasi yazilamadi: " + exception.Message);
            return "";
        }
    }

    static void AppendCurrentCountrySnapshot(StringBuilder report)
    {
        report.AppendLine();
        report.AppendLine("[CurrentCountryState] =================================");
        report.AppendLine("ULKE | DURUM | HAZINE | GELIR/T | BAKIM/T | NET/T | BORC | ORDU | NUFUS | EKONOMI | TEKNOLOJI | VILAYET | SEFERBERLIK | AGG | RISK | FIRSAT | SADAKAT | TEHDIT-HAS | AFFET | TICARET | ITTIFAK");

        CountryManager countries = CountryManager.Instance;
        EconomyManager economy = EconomyManager.Instance;
        if (countries == null || countries.countries == null || economy == null)
        {
            report.AppendLine("Ulke veya ekonomi yoneticisi hazir degil.");
            return;
        }

        List<string> tags = GetCountryTags();
        DiplomacyManager diplomacy = DiplomacyManager.Instance;
        WarManager warManager = WarManager.Instance;
        tags.Sort((left, right) => economy.GetTreasury(right).CompareTo(economy.GetTreasury(left)));
        for (int index = 0; index < tags.Count; index++)
        {
            string tag = tags[index];
            int provinceCount = economy.GetOwnedProvinces(tag).Count;
            DiplomaticPersonality personality = diplomacy != null
                ? diplomacy.GetCountryPersonality(tag)
                : default;
            report.Append(tag).Append(" | ").Append(provinceCount > 0 ? "Aktif" : "Elendi")
                .Append(" | ").Append(FormatNumber(economy.GetTreasury(tag)))
                .Append(" | ").Append(FormatNumber(economy.GetLastIncome(tag)))
                .Append(" | ").Append(FormatNumber(economy.GetLastUpkeep(tag)))
                .Append(" | ").Append(FormatSignedNumber(economy.GetLastNet(tag)))
                .Append(" | ").Append(FormatNumber(economy.GetDebt(tag)))
                .Append(" | ").Append(economy.GetTotalTroops(tag))
                .Append(" | ").Append(FormatNumber(economy.GetTotalPopulation(tag)))
                .Append(" | ").Append(FormatNumber(economy.GetTotalEconomy(tag)))
                .Append(" | ").Append(economy.GetMilitaryTechLevel(tag))
                .Append(" | ").Append(provinceCount)
                .Append(" | ").Append(FormatNumber(warManager != null ? warManager.GetEmergencyMobilizationFactor(tag) : 0f))
                .Append(" | ").Append(FormatNumber(personality.Aggression))
                .Append(" | ").Append(FormatNumber(personality.RiskTolerance))
                .Append(" | ").Append(FormatNumber(personality.Opportunism))
                .Append(" | ").Append(FormatNumber(personality.Loyalty))
                .Append(" | ").Append(FormatNumber(personality.ThreatSensitivity))
                .Append(" | ").Append(FormatNumber(personality.Forgiveness))
                .Append(" | ").Append(FormatNumber(personality.TradeAffinity))
                .Append(" | ").Append(FormatNumber(personality.AllianceAffinity)).AppendLine();
        }
    }

    static void AppendCurrentWarSnapshot(StringBuilder report)
    {
        report.AppendLine();
        report.AppendLine("[CurrentWars] =========================================");
        WarManager warManager = WarManager.Instance;
        if (warManager == null)
        {
            report.AppendLine("Savas yoneticisi hazir degil.");
            return;
        }

        List<WarManager.WarDebugSnapshot> wars = warManager.GetActiveWarDebugSnapshots();
        if (wars.Count == 0)
        {
            report.AppendLine("Aktif savas yok.");
            return;
        }

        for (int index = 0; index < wars.Count; index++)
        {
            WarManager.WarDebugSnapshot war = wars[index];
            report.Append(war.firstTag).Append(" <-> ").Append(war.secondTag)
                .Append(" | Sure ").Append(war.duration)
                .Append(" | Kayip ").Append(war.firstCasualties).Append('/').Append(war.secondCasualties)
                .Append(" | Fetih ").Append(war.firstCaptures).Append('/').Append(war.secondCaptures)
                .Append(" | Yorgunluk ").Append(FormatNumber(war.firstFatigue.total)).Append('/').Append(FormatNumber(war.secondFatigue.total))
                .Append(" | Vilayet ").Append(FormatNumber(war.firstFatigue.territoryLoss)).Append('/').Append(FormatNumber(war.secondFatigue.territoryLoss))
                .Append(" | Sure-etki ").Append(FormatNumber(war.firstFatigue.duration)).Append('/').Append(FormatNumber(war.secondFatigue.duration))
                .Append(" | Kayip-etki ").Append(FormatNumber(war.firstFatigue.casualtyLoss)).Append('/').Append(FormatNumber(war.secondFatigue.casualtyLoss))
                .Append(" | Gelir-etki ").Append(FormatNumber(war.firstFatigue.incomeLoss)).Append('/').Append(FormatNumber(war.secondFatigue.incomeLoss))
                .Append(" | Tikanma ").Append(FormatNumber(war.firstFatigue.stalemate)).Append('/').Append(FormatNumber(war.secondFatigue.stalemate))
                .Append(" | Baris-istegi ").Append(FormatNumber(war.firstPeaceDesire)).Append('/').Append(FormatNumber(war.secondPeaceDesire))
                .Append(" | Son fetih turu ").Append(war.lastProvinceCaptureTurn).AppendLine();
        }
    }

    static void AppendBilateralDiplomacySnapshot(StringBuilder report)
    {
        report.AppendLine();
        report.AppendLine("[BilateralDiplomacy] ==================================");
        report.AppendLine("Yonlu satirlar: A->B, A ulkesinin B ulkesine bakisidir.");
        report.AppendLine("A->B | ILISKI | GUVEN | KIN | TEHDIT | YAKLASIM | SENARYO | SAVAS | TICARET | GECIS | SALDIRMAZLIK | ITTIFAK | KARA | DENIZ | BARIS-BEKLEME | SKOR/ESIK | HOS | AGG | YAKINLIK | HEDEF | CAY | YAY | DENGELEME | DENIZ-BASKI");

        DiplomacyManager diplomacy = DiplomacyManager.Instance;
        if (diplomacy == null)
        {
            report.AppendLine("Diplomasi yoneticisi hazir degil.");
            return;
        }

        List<DiplomacyManager.RelationshipDebugSnapshot> snapshots = diplomacy.GetRelationshipDebugSnapshots();
        for (int index = 0; index < snapshots.Count; index++)
        {
            DiplomacyManager.RelationshipDebugSnapshot item = snapshots[index];
            report.Append(item.fromTag).Append("->").Append(item.toTag)
                .Append(" | ").Append(FormatSignedNumber(item.relation))
                .Append(" | ").Append(FormatNumber(item.trust))
                .Append(" | ").Append(FormatNumber(item.grievance))
                .Append(" | ").Append(FormatNumber(item.threat))
                .Append(" | ").Append(item.approach)
                .Append(" | ").Append(item.scenarioConnection)
                .Append(" | ").Append(FormatFlag(item.atWar))
                .Append(" | ").Append(FormatFlag(item.tradePact))
                .Append(" | ").Append(FormatFlag(item.militaryAccess))
                .Append(" | ").Append(FormatFlag(item.nonAggression))
                .Append(" | ").Append(FormatFlag(item.alliance))
                .Append(" | ").Append(FormatFlag(item.sharesLandBorder))
                .Append(" | ").Append(item.maritimeHops > 0 ? item.maritimeHops.ToString() : "-")
                .Append(" | ").Append(item.peaceCooldownRemaining)
                .Append(" | ");

            if (!item.hasWarDecision)
            {
                report.Append("-");
            }
            else
            {
                DiplomacyManager.WarDecisionBreakdown decision = item.warDecision;
                report.Append(FormatNumber(decision.score)).Append('/').Append(FormatNumber(decision.threshold))
                    .Append(" | ").Append(FormatNumber(decision.hostility))
                    .Append(" | ").Append(FormatNumber(decision.aggression))
                    .Append(" | ").Append(FormatNumber(decision.proximity))
                    .Append(" | ").Append(FormatNumber(decision.targetValue))
                    .Append(" | ").Append(FormatNumber(decision.deterrence))
                    .Append(" | ").Append(FormatNumber(decision.overextension))
                    .Append(" | ").Append(FormatNumber(decision.containment))
                    .Append(" | ").Append(FormatNumber(decision.overseasPressure));
            }
            report.AppendLine();
        }
    }

    static string FormatFlag(bool value)
    {
        return value ? "EVET" : "-";
    }

    static string FormatNumber(float value)
    {
        return value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
    }

    static string FormatSignedNumber(float value)
    {
        return value.ToString("+0.0;-0.0;0.0", System.Globalization.CultureInfo.InvariantCulture);
    }

    static List<string> GetCountryTags()
    {
        List<string> tags = new List<string>();
        CountryManager countries = CountryManager.Instance;
        if (countries == null || countries.countries == null) return tags;

        foreach (string tag in countries.countries.Keys)
        {
            if (!string.IsNullOrEmpty(tag)) tags.Add(tag);
        }

        tags.Sort(StringComparer.Ordinal);
        return tags;
    }

    static HashSet<string> GetActiveCountryTags()
    {
        HashSet<string> tags = new HashSet<string>();
        CountryManager countries = CountryManager.Instance;
        if (countries == null || countries.countries == null) return tags;

        foreach (string tag in countries.countries.Keys)
        {
            if (!string.IsNullOrEmpty(tag) && countries.HasOwnedLandProvinces(tag))
                tags.Add(tag);
        }

        return tags;
    }

    static string BuildEconomyReport(int firstTurn, int finalTurn, int simulatedTurns, List<string> countryTags)
    {
        EconomyManager economy = EconomyManager.Instance;
        CountryManager countries = CountryManager.Instance;
        ArmyManager army = ArmyManager.Instance;
        MapManager map = MapManager.Instance;
        if (economy == null || countries == null) return "[EconomySimulation] Ekonomi veya ulke yoneticisi bulunamadi.";

        List<EconomyRow> rows = new List<EconomyRow>();
        foreach (string tag in countryTags)
        {
            int seaTroops = 0;
            if (army != null && map != null)
            {
                foreach (ProvinceData province in map.GetAllProvinces())
                {
                    if (province != null && province.IsSea)
                        seaTroops += army.GetSeaTroopCount(province.id, tag);
                }
            }

            rows.Add(new EconomyRow
            {
                tag = tag,
                active = countries.HasOwnedLandProvinces(tag),
                treasury = economy.GetTreasury(tag),
                income = economy.GetLastIncome(tag),
                upkeep = economy.GetLastUpkeep(tag),
                net = economy.GetLastNet(tag),
                debt = economy.GetDebt(tag),
                troops = economy.GetTotalTroops(tag) + seaTroops,
                provinceCount = economy.GetOwnedProvinces(tag).Count
            });
        }
        rows.Sort((left, right) => right.treasury.CompareTo(left.treasury));

        StringBuilder report = new StringBuilder();
        report.AppendLine("[EconomySimulation] ================================");
        report.Append("Simulasyon: ").Append(simulatedTurns).Append(" tur | Tur ")
            .Append(firstTurn).Append(" -> ").Append(finalTurn).AppendLine();
        report.AppendLine("ULKE | DURUM | HAZINE | GELIR/T | BAKIM/T | NET/T | BORC | ORDU | VILAYET");

        foreach (EconomyRow row in rows)
        {
            report.Append(row.tag).Append(" | ")
                .Append(row.active ? "Aktif" : "Elendi")
                .Append(" | ").Append(row.treasury.ToString("N0"))
                .Append(" | ").Append(row.income.ToString("N1"))
                .Append(" | ").Append(row.upkeep.ToString("N1"))
                .Append(" | ").Append(row.net.ToString("+0.0;-0.0;0.0"))
                .Append(" | ").Append(row.debt.ToString("N1"))
                .Append(" | ").Append(row.troops.ToString("N0"))
                .Append(" | ").Append(row.provinceCount)
                .AppendLine();
        }

        report.AppendLine("Not: Gelir, bakim ve net son simule edilen turun degeridir.");
        report.Append("=====================================================");
        return report.ToString();
    }

    static string BuildWarReport(int firstTurn, int finalTurn, int simulatedTurns, WarSimulationTrace trace)
    {
        WarManager warManager = WarManager.Instance;
        DiplomacyManager diplomacy = DiplomacyManager.Instance;
        List<WarManager.WarDebugSnapshot> activeWars = warManager != null
            ? warManager.GetActiveWarDebugSnapshots()
            : new List<WarManager.WarDebugSnapshot>();
        activeWars.Sort((left, right) => right.duration.CompareTo(left.duration));

        StringBuilder report = new StringBuilder();
        report.AppendLine("[WarSimulation] ======================================");
        report.Append("Simulasyon: ").Append(simulatedTurns).Append(" tur | Tur ")
            .Append(firstTurn).Append(" -> ").Append(finalTurn).AppendLine();
        report.Append("Savas ilani: ").Append(trace.declarationCount)
            .Append(" | Baris: ").Append(trace.peaceCount)
            .Append(" | Aktif savas: ").Append(activeWars.Count).AppendLine();

        report.AppendLine("OLAYLAR:");
        if (trace.events.Count == 0)
        {
            report.AppendLine("  Yeni savas veya baris olayi yok.");
        }
        else
        {
            for (int index = 0; index < trace.events.Count; index++)
            {
                WarSimulationEvent item = trace.events[index];
                report.Append("  Tur ").Append(item.turn).Append(" | ")
                    .Append(item.isPeace ? "BARIS " : "SAVAS ")
                    .Append(item.firstTag).Append(item.isPeace ? " <-> " : " -> ")
                    .Append(item.secondTag).AppendLine();
            }
            if (trace.omittedEventCount > 0)
                report.Append("  ... ").Append(trace.omittedEventCount).AppendLine(" olay daha var.");
        }

        List<DiplomacyManager.BotUltimatumSnapshot> ultimatums = diplomacy != null
            ? diplomacy.GetBotUltimatumSnapshots()
            : new List<DiplomacyManager.BotUltimatumSnapshot>();
        ultimatums.Sort((left, right) => left.resolveTurn.CompareTo(right.resolveTurn));
        report.AppendLine("AKTIF ULTIMATOMLAR:");
        if (ultimatums.Count == 0)
        {
            report.AppendLine("  Aktif ultimatom yok.");
        }
        else
        {
            for (int index = 0; index < ultimatums.Count; index++)
            {
                DiplomacyManager.BotUltimatumSnapshot ultimatum = ultimatums[index];
                report.Append("  ").Append(ultimatum.attackerTag).Append(" -> ").Append(ultimatum.defenderTag)
                    .Append(" | Tip: ").Append(ultimatum.isOverseas ? "Deniz" : "Kara")
                    .Append(" | Hazirlik: ").Append(ultimatum.issuedTurn).Append(" -> ").Append(ultimatum.resolveTurn)
                    .Append(" | Kalan: ").Append(Mathf.Max(0, ultimatum.resolveTurn - finalTurn))
                    .Append(" | Karar farki: ").Append(ultimatum.urgency.ToString("+0.00;-0.00;0.00"))
                    .AppendLine();
            }
        }

        List<DiplomacyManager.WarDecisionCandidateSnapshot> candidates = diplomacy != null
            ? diplomacy.GetTopWarDecisionCandidates(MaxReportRows)
            : new List<DiplomacyManager.WarDecisionCandidateSnapshot>();
        report.AppendLine("SAVASA EN YAKIN ADAYLAR:");
        if (candidates.Count == 0)
        {
            report.AppendLine("  Uygun kara veya deniz asiri aday yok.");
        }
        else
        {
            for (int index = 0; index < candidates.Count; index++)
            {
                DiplomacyManager.WarDecisionCandidateSnapshot candidate = candidates[index];
                report.Append("  ").Append(candidate.attackerTag).Append(" -> ").Append(candidate.defenderTag)
                    .Append(" | Skor ").Append(candidate.decision.score.ToString("0.00"))
                    .Append("/Esik ").Append(candidate.decision.threshold.ToString("0.00"))
                    .Append(" | Fark ").Append(candidate.urgency.ToString("+0.00;-0.00;0.00"))
                    .Append(" | ").Append(candidate.isOverseas ? "Deniz-" + candidate.decision.maritimeHops : "Kara")
                    .Append(" | Iliski ").Append(candidate.decision.relation.ToString("0.0"))
                    .Append(" | Kin ").Append(candidate.decision.grievance.ToString("0.0"))
                    .Append(" | Tehdit ").Append(candidate.decision.threat.ToString("0.0"))
                    .AppendLine();
            }
        }

        List<DiplomacyManager.WarDecisionDiagnostic> diagnostics = diplomacy != null
            ? diplomacy.GetWarDecisionDiagnostics()
            : new List<DiplomacyManager.WarDecisionDiagnostic>();
        report.AppendLine("ULKE BAZLI SAVAS KARARI:");
        report.AppendLine("ULKE | SAVAS | SINIR | HEDEF | TIP | ILISKI | KIN | TEHDIT | HOS | AGG | HEDEF | CAY | YAY | DENIZ-HOP | SKOR/ESIK | FARK | DURUM");
        if (diagnostics.Count == 0)
        {
            report.AppendLine("  Diplomasi karari icin aktif ulke bulunamadi.");
        }
        else
        {
            for (int index = 0; index < diagnostics.Count; index++)
            {
                DiplomacyManager.WarDecisionDiagnostic item = diagnostics[index];
                report.Append("  ").Append(item.countryTag)
                    .Append(" | ").Append(item.activeWars).Append("/").Append(item.warInitiationCapacity)
                    .Append(" | ").Append(item.directNeighbourCount)
                    .Append(" | ").Append(string.IsNullOrEmpty(item.targetTag) ? "-" : item.targetTag)
                    .Append(" | ").Append(string.IsNullOrEmpty(item.targetTag) ? "-" : item.targetIsOverseas ? "Deniz" : "Kara")
                    .Append(" | ").Append(item.decision.relation.ToString("0.0"))
                    .Append(" | ").Append(item.decision.grievance.ToString("0.0"))
                    .Append(" | ").Append(item.decision.threat.ToString("0.0"))
                    .Append(" | ").Append(string.IsNullOrEmpty(item.targetTag) ? "-" : item.decision.hostility.ToString("0.00"))
                    .Append(" | ").Append(string.IsNullOrEmpty(item.targetTag) ? "-" : item.decision.aggression.ToString("0.00"))
                    .Append(" | ").Append(string.IsNullOrEmpty(item.targetTag) ? "-" : item.decision.targetValue.ToString("0.00"))
                    .Append(" | ").Append(string.IsNullOrEmpty(item.targetTag) ? "-" : item.decision.deterrence.ToString("0.00"))
                    .Append(" | ").Append(string.IsNullOrEmpty(item.targetTag) ? "-" : item.decision.overextension.ToString("0.00"))
                    .Append(" | ").Append(string.IsNullOrEmpty(item.targetTag) ? "-" : item.targetIsOverseas ? item.decision.maritimeHops + "/" + item.decision.overseasPressure.ToString("0.00") : "-")
                    .Append(" | ").Append(string.IsNullOrEmpty(item.targetTag) ? "-" : item.decision.score.ToString("0.00") + "/" + item.decision.threshold.ToString("0.00"))
                    .Append(" | ").Append(string.IsNullOrEmpty(item.targetTag) ? "-" : item.urgency.ToString("+0.00;-0.00;0.00"))
                    .Append(" | ").Append(item.status)
                    .AppendLine();
            }
        }

        report.AppendLine("AKTIF SAVASLAR:");
        if (activeWars.Count == 0)
        {
            report.AppendLine("  Aktif savas yok.");
        }
        else
        {
            int count = Mathf.Min(MaxReportRows, activeWars.Count);
            for (int index = 0; index < count; index++)
            {
                WarManager.WarDebugSnapshot war = activeWars[index];
                report.Append("  ").Append(war.firstTag).Append(" <-> ").Append(war.secondTag)
                    .Append(" | Sure: ").Append(war.duration)
                    .Append(" | Kayip: ").Append(war.firstCasualties).Append("/").Append(war.secondCasualties)
                    .Append(" | Fetih: ").Append(war.firstCaptures).Append("/").Append(war.secondCaptures).AppendLine();
                AppendFatigue(report, war.firstTag, war.firstFatigue, war.firstPeaceDesire);
                AppendFatigue(report, war.secondTag, war.secondFatigue, war.secondPeaceDesire);

                if (diplomacy != null && diplomacy.TryGetWarDecisionBreakdown(war.firstTag, war.secondTag, out DiplomacyManager.WarDecisionBreakdown decision))
                {
                    report.Append("    Karar sinyali ").Append(war.firstTag).Append(" -> ").Append(war.secondTag)
                        .Append(" | Skor ").Append(decision.score.ToString("0.00"))
                        .Append("/Esik ").Append(decision.threshold.ToString("0.00"))
                        .Append(" | Iliski ").Append(decision.relation.ToString("0.0"))
                        .Append(" | Kin ").Append(decision.grievance.ToString("0.0"))
                        .Append(" | Tehdit ").Append(decision.threat.ToString("0.0"))
                        .Append(" | Hedef ").Append(decision.targetValue.ToString("0.00"))
                        .Append(" | Caydiricilik ").Append(decision.deterrence.ToString("0.00"))
                        .AppendLine();
                }
            }
            if (activeWars.Count > count)
                report.Append("  ... ").Append(activeWars.Count - count).AppendLine(" aktif savas daha var.");
        }

        report.Append("Yorgunluk: vilayet %35 | sure %16 | kayip %25 | gelir kaybi %20 | isgal yuku %34 | cephe tikanmasi %24.").AppendLine();
        report.Append("======================================================");
        return report.ToString();
    }

    static void AppendFatigue(StringBuilder report, string tag, WarManager.WarFatigueBreakdown fatigue, float peaceDesire)
    {
        report.Append("    ").Append(tag)
            .Append(" | Yorgunluk ").Append(fatigue.total.ToString("0.0"))
            .Append(" | Vilayet ").Append(fatigue.territoryLoss.ToString("0.0"))
            .Append(" | Sure ").Append(fatigue.duration.ToString("0.0"))
            .Append(" | Kayip ").Append(fatigue.casualtyLoss.ToString("0.0"))
            .Append(" | Gelir ").Append(fatigue.incomeLoss.ToString("0.0"))
            .Append(" | Isgal ").Append(fatigue.occupation.ToString("0.0"))
            .Append(" | Tikanma ").Append(fatigue.stalemate.ToString("0.0"))
            .Append(" | Baris istegi ").Append(peaceDesire.ToString("0.0"))
            .AppendLine();
    }

    sealed class WarSimulationTrace
    {
        public readonly List<WarSimulationEvent> events = new List<WarSimulationEvent>();
        public int declarationCount;
        public int peaceCount;
        public int omittedEventCount;

        public void AddDeclaration(int turn, string attackerTag, string defenderTag)
        {
            declarationCount++;
            AddEvent(turn, attackerTag, defenderTag, false);
        }

        public void AddPeace(int turn, string firstTag, string secondTag)
        {
            peaceCount++;
            AddEvent(turn, firstTag, secondTag, true);
        }

        void AddEvent(int turn, string firstTag, string secondTag, bool isPeace)
        {
            if (events.Count >= MaxWarEventRows)
            {
                omittedEventCount++;
                return;
            }
            events.Add(new WarSimulationEvent(turn, firstTag, secondTag, isPeace));
        }
    }

    readonly struct WarSimulationEvent
    {
        public readonly int turn;
        public readonly string firstTag;
        public readonly string secondTag;
        public readonly bool isPeace;

        public WarSimulationEvent(int turn, string firstTag, string secondTag, bool isPeace)
        {
            this.turn = turn;
            this.firstTag = firstTag;
            this.secondTag = secondTag;
            this.isPeace = isPeace;
        }
    }

    sealed class TurnSimulationTrace
    {
        readonly Dictionary<int, TurnChange> _changesByTurn = new Dictionary<int, TurnChange>();
        HashSet<string> _activeCountries;

        public TurnSimulationTrace(HashSet<string> activeCountries)
        {
            _activeCountries = activeCountries ?? new HashSet<string>();
        }

        public void AddDeclaration(int turn, string attackerTag, string defenderTag, DiplomacyManager diplomacy)
        {
            TurnChange change = GetOrCreate(turn);
            float relation = diplomacy != null ? diplomacy.GetRelationScore(attackerTag, defenderTag) : 0f;
            float grievance = diplomacy != null ? diplomacy.GetGrievance(attackerTag, defenderTag) : 0f;
            float threat = diplomacy != null ? diplomacy.GetThreat(attackerTag, defenderTag) : 0f;
            change.declarations.Add(attackerTag + ">" + defenderTag + " (I:" + relation.ToString("0.0") + " K:" + grievance.ToString("0.0") + " T:" + threat.ToString("0.0") + ")");
        }

        public void AddPeace(int turn, string firstTag, string secondTag)
        {
            GetOrCreate(turn).peaces.Add(firstTag + "<->" + secondTag);
        }

        public void AddCapture(int turn, string previousOwner, string newOwner, string provinceId, int survivors)
        {
            TurnChange change = GetOrCreate(turn);
            change.captureCount++;
            if (change.captureDetails.Count < MaxCaptureDetailsPerTurn)
                change.captureDetails.Add(previousOwner + ">" + newOwner + " " + provinceId + " (" + survivors + ")");
            else
                change.omittedCaptureDetails++;
        }

        public void AddCombat(int turn, ArmyManager.CombatReport report)
        {
            if (report == null) return;
            TurnChange change = GetOrCreate(turn);
            change.combatCount++;
            change.attackerLosses += Mathf.Max(0, report.attackerLosses);
            change.defenderLosses += Mathf.Max(0, report.defenderLosses);
            if (report.attackerWon) change.attackerWins++;
        }

        public void AddRecruitment(int turn, int amount)
        {
            TurnChange change = GetOrCreate(turn);
            change.recruitmentOrders++;
            change.recruitedTroops += Mathf.Max(0, amount);
        }

        public void CompleteTurn(int turn)
        {
            TurnChange change = GetOrCreate(turn);
            HashSet<string> activeNow = GetActiveCountryTags();
            foreach (string tag in _activeCountries)
            {
                if (!activeNow.Contains(tag))
                    change.eliminatedCountries.Add(tag);
            }

            _activeCountries = activeNow;
            change.activeCountryCount = activeNow.Count;
            change.activeWarCount = WarManager.Instance != null ? WarManager.Instance.GetActiveWarDebugSnapshots().Count : 0;
        }

        public string BuildLedger(int firstTurn, int finalTurn)
        {
            StringBuilder report = new StringBuilder();
            report.AppendLine("[TurnLedger] =========================================");
            report.Append("Tur bazli olaylar | ").Append(firstTurn).Append(" -> ").Append(finalTurn).AppendLine();

            for (int turn = firstTurn; turn < finalTurn; turn++)
            {
                if (!_changesByTurn.TryGetValue(turn, out TurnChange change))
                    change = new TurnChange();

                report.Append("Tur ").Append(turn).Append(" | ");
                bool wroteEvent = false;
                AppendList(report, "Savas+", change.declarations, ref wroteEvent);
                AppendList(report, "Baris", change.peaces, ref wroteEvent);
                if (change.captureCount > 0)
                {
                    AppendSeparator(report, ref wroteEvent);
                    report.Append("Fetih ").Append(change.captureCount).Append(": ");
                    for (int index = 0; index < change.captureDetails.Count; index++)
                    {
                        if (index > 0) report.Append(", ");
                        report.Append(change.captureDetails[index]);
                    }
                    if (change.omittedCaptureDetails > 0)
                        report.Append(" +").Append(change.omittedCaptureDetails).Append(" ayrinti");
                }
                if (change.combatCount > 0)
                {
                    AppendSeparator(report, ref wroteEvent);
                    report.Append("Muharebe ").Append(change.combatCount)
                        .Append(" | Kayip ").Append(change.attackerLosses).Append('/').Append(change.defenderLosses)
                        .Append(" | Saldiran galibiyet ").Append(change.attackerWins);
                }
                if (change.recruitmentOrders > 0)
                {
                    AppendSeparator(report, ref wroteEvent);
                    report.Append("Asker+ ").Append(change.recruitedTroops).Append(" (").Append(change.recruitmentOrders).Append(" emir)");
                }
                if (change.eliminatedCountries.Count > 0)
                    AppendList(report, "Elendi", change.eliminatedCountries, ref wroteEvent);
                if (!wroteEvent) report.Append("Olay yok");

                report.Append(" | Aktif ulke ").Append(change.activeCountryCount)
                    .Append(" | Aktif savas ").Append(change.activeWarCount).AppendLine();
            }

            report.Append("======================================================");
            return report.ToString();
        }

        TurnChange GetOrCreate(int turn)
        {
            if (!_changesByTurn.TryGetValue(turn, out TurnChange change))
            {
                change = new TurnChange();
                _changesByTurn[turn] = change;
            }
            return change;
        }

        static void AppendList(StringBuilder report, string title, List<string> values, ref bool wroteEvent)
        {
            if (values == null || values.Count == 0) return;
            AppendSeparator(report, ref wroteEvent);
            report.Append(title).Append(' ');
            for (int index = 0; index < values.Count; index++)
            {
                if (index > 0) report.Append(", ");
                report.Append(values[index]);
            }
        }

        static void AppendSeparator(StringBuilder report, ref bool wroteEvent)
        {
            if (wroteEvent) report.Append(" | ");
            wroteEvent = true;
        }

        sealed class TurnChange
        {
            public readonly List<string> declarations = new List<string>();
            public readonly List<string> peaces = new List<string>();
            public readonly List<string> captureDetails = new List<string>();
            public readonly List<string> eliminatedCountries = new List<string>();
            public int captureCount;
            public int omittedCaptureDetails;
            public int combatCount;
            public int attackerLosses;
            public int defenderLosses;
            public int attackerWins;
            public int recruitmentOrders;
            public int recruitedTroops;
            public int activeCountryCount;
            public int activeWarCount;
        }
    }

    sealed class SimulationReport
    {
        public readonly int firstTurn;
        public readonly int finalTurn;
        public readonly int simulatedTurns;
        public readonly string warReport;
        public readonly string economyReport;
        public readonly string turnLedger;

        public SimulationReport(int firstTurn, int finalTurn, int simulatedTurns, string warReport, string economyReport, string turnLedger)
        {
            this.firstTurn = firstTurn;
            this.finalTurn = finalTurn;
            this.simulatedTurns = simulatedTurns;
            this.warReport = warReport;
            this.economyReport = economyReport;
            this.turnLedger = turnLedger;
        }
    }

    sealed class EconomyRow
    {
        public string tag;
        public bool active;
        public float treasury;
        public float income;
        public float upkeep;
        public float net;
        public float debt;
        public int troops;
        public int provinceCount;
    }

}
