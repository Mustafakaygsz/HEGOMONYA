using System;
using Unity.Profiling;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Bot komut sunumu, ortak oyun fazları ve sonraki turun tek sahibi.
/// </summary>
public class TurnManager : MonoBehaviour
{
    static readonly ProfilerMarker TurnMarker = new ProfilerMarker("Hegemonya.Turn.Total");
    static readonly ProfilerMarker EconomyMarker = new ProfilerMarker("Hegemonya.Turn.1.Economy");
    static readonly ProfilerMarker UpkeepMarker = new ProfilerMarker("Hegemonya.Turn.2.Upkeep");
    static readonly ProfilerMarker DiplomacyMarker = new ProfilerMarker("Hegemonya.Turn.3.Diplomacy");
    static readonly ProfilerMarker ProductionMarker = new ProfilerMarker("Hegemonya.Turn.4.Production");
    static readonly ProfilerMarker MovementMarker = new ProfilerMarker("Hegemonya.Turn.5.Movement");
    static readonly ProfilerMarker WarMarker = new ProfilerMarker("Hegemonya.Turn.6.War");
    static readonly ProfilerMarker FinalizeMarker = new ProfilerMarker("Hegemonya.Turn.7.FinalizeEconomy");
    static readonly ProfilerMarker PresentationMarker = new ProfilerMarker("Hegemonya.Turn.Presentation");
    public static TurnManager Instance { get; private set; }

    [Header("Sistem Referanslari")]
    public EconomyManager economyManager;
    public ArmyManager armyManager;
    public NewGameUIManager uiManager;

    [Header("Tur performansi (Editor / Development Build)")]
    public bool logTurnPerformance = true;
    internal readonly TurnPerformanceTrace Performance = new TurnPerformanceTrace();

    public int CurrentTurn { get; private set; } = 1;
    int presentationRefreshSuppressionDepth;
    public bool IsPresentationRefreshSuppressed => presentationRefreshSuppressionDepth > 0;

    public static event Action<int> OnTurnStarted;
    public static event Action<int> OnTurnEnded;
    public static event Action<bool> OnTurnTransitionChanged;
    public bool IsTransitioning { get; private set; }
    public bool IsBattlePlaybackActive { get; private set; }
    public static event Action<bool> OnBattlePlaybackChanged;
    readonly List<ArmyManager.CombatReport> playerBattles = new List<ArmyManager.CombatReport>();
    bool skipBattlePlayback, pendingTurnCompletion;
    Coroutine battlePlayback;
    BotTurnLifecycle botTurns;
    WorldReadModel worldRead;
    internal WorldReadModel WorldRead => worldRead ?? (worldRead = new WorldReadModel(this));
    internal void InvalidateWorldRead() { worldRead?.Dispose(); worldRead = null; }
    internal void InitializeWorldRead() { WorldRead.Synchronize(); }
    internal bool TryInitializeWorldRead()
    {
        try { InitializeWorldRead(); return true; }
        catch (Exception exception) { Debug.LogError("[WorldReadModel] Dünya okuması hazırlanamadı. " + exception); return false; }
    }
    bool advancingTurn, loadingGame, turnFaulted, transitionCleanupPending;
    string lastWorldReadinessWarning;
    public bool IsLoadingGame => loadingGame;
    public bool HasTurnFailure => turnFaulted;
    internal bool IsAdvancingTurn => advancingTurn || IsTransitioning;
    public BotTurnStatus BotStatus => botTurns?.Status ?? BotTurnStatus.NotStarted;
    public double LastBotDecisionElapsedMilliseconds { get; private set; }
    internal bool CanSaveWorld => !advancingTurn && !loadingGame && !IsTransitioning && !turnFaulted
        && BotStatus != BotTurnStatus.Running && BotStatus != BotTurnStatus.Submitted;
    internal bool CanLoadWorld => !advancingTurn && !loadingGame && !IsTransitioning && BotStatus != BotTurnStatus.Running;

    // Mevcut sistem sahibi Start/kurulum sırasında kaydeder; keşif veya sahne araması yoktur.
    public void RegisterBotPhase(string id, int priority, Action<BotCountryTurnContext> process, params string[] dependencies)
        => BotTurns.Register(id, priority, process, dependencies);
    BotTurnLifecycle BotTurns => botTurns ?? (botTurns = new BotTurnLifecycle(this));
    internal void QueueWarReaction(string defender) => BotTurns.QueueWarReaction(defender);
    internal void FlushWarReactions()
    {
        if (!isActiveAndEnabled || IsLoadingGame || IsAdvancingTurn || HasTurnFailure || GameplayActionCommands.IsExecuting) return;
        botTurns?.FlushWarReactions();
    }
    internal bool IsBotDeclarationAuthorized(string actor, string target)
        => botTurns != null && botTurns.IsDeclarationAuthorized(actor, target);
    internal bool EvaluateBotAgreement(string requester, string recipient, Hegemonya.Diplomacy.DiplomaticAgreementType type, out string code)
        => BotTurns.EvaluateIncoming(requester, recipient, type, out code);
    internal void RecordBotAgreement(string requester, string recipient, Hegemonya.Diplomacy.DiplomaticAgreementType type, bool applied)
        => BotTurns.RecordIncoming(requester, recipient, type, applied);
    internal void PrepareBotDiplomaticResponse(GameplayActionRequest request) => BotTurns.PrepareDiplomaticResponse(request);
    internal void ClearBotDiplomaticResponse() => botTurns?.ClearDiplomaticResponse();
    internal BotTurnSaveState ExportBotTurnState() => BotTurns.Export();
    internal BotMemorySaveState ExportBotMemory() => BotTurns.ExportMemory();
    internal BotCommitmentSaveState ExportBotCommitments() => BotTurns.ExportCommitments();
    internal void RestoreBotCommitments(BotCommitmentSaveState saved) => BotTurns.RestoreCommitments(saved);
    internal void RestoreBotMemory(BotMemorySaveState saved) => BotTurns.RestoreMemory(saved);
    public void ConfigureBotDecisionRecording(bool enabled, bool persist = true, string categoryCode = null)
        => BotTurns.ConfigureRecording(enabled, persist, categoryCode);
    // Tanılama görüntüsü kopyadır; yeni panel, olay tüketicisi veya bellek mutasyon yetkisi yaratmaz.
    public IReadOnlyList<BotDecisionRecord> GetBotDecisionRecords(string countryTag)
        => botTurns != null && !loadingGame && !string.IsNullOrEmpty(countryTag)
            ? botTurns.ReadDecisionRecords(countryTag) : Array.Empty<BotDecisionRecord>();

    public void SkipBattleAnimations()
    {
        if (IsBattlePlaybackActive) skipBattlePlayback = true;
    }

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    void OnEnable() { botTurns?.ReactivateIfSafe(); }

    void Start()
    {
        CountryActionPoints.Current?.BeginTurn(CurrentTurn);
        OnTurnStarted?.Invoke(CurrentTurn);
        RefreshUI();
    }

    public void EndTurn()
    {
        if (IsBattlePlaybackActive) { SkipBattleAnimations(); return; }
        AdvanceTurn(refreshPresentation: true);
    }

    // Debug simülasyonu yüzlerce turu işlerken UI'yı her turda yeniden kurmaz.
    internal void EndTurnForSimulation()
    {
        AdvanceTurn(refreshPresentation: false);
    }

    internal void BeginSimulationPresentationSuppression()
    {
        if (presentationRefreshSuppressionDepth == 0)
            MapArrowDrawer.Instance?.ClearAllRouteVisuals();
        presentationRefreshSuppressionDepth++;
    }

    internal void EndSimulationPresentationSuppression()
    {
        presentationRefreshSuppressionDepth = Mathf.Max(0, presentationRefreshSuppressionDepth - 1);
    }

    internal void RefreshPresentationAfterSimulation()
    {
        RefreshPresentation();
    }

    void AdvanceTurn(bool refreshPresentation)
    {
        if (Instance != this || !isActiveAndEnabled || advancingTurn || loadingGame || IsTransitioning || turnFaulted) return;
        string readinessError = WorldReadModel.OwnerReadinessError(this);
        if (readinessError != null)
        {
            // Reject before AP renewal or bot submission; no command has run and
            // the bot turn must remain retryable once initialization completes.
            if (readinessError != lastWorldReadinessWarning)
                Debug.LogWarning("[TurnManager] Dünya hazır olmadığı için tur başlatılmadı. " + readinessError, this);
            lastWorldReadinessWarning = readinessError;
            return;
        }
        lastWorldReadinessWarning = null;
        advancingTurn = true;
        Performance.Begin(CurrentTurn, logTurnPerformance && refreshPresentation);
        try
        {
            using (Performance.Measure("TurnManager.AdvanceTurnCore"))
            using (TurnMarker.Auto()) AdvanceTurnCore(refreshPresentation);
        }
        catch (Exception exception)
        {
            // Ortak oyun işlemleri işlemsel değildir; bütün turu yeniden yürütmek güvenli olmaz.
            turnFaulted = true;
            Debug.LogError("[TurnManager] Tur durduruldu; ortak fazlar otomatik tekrarlanmayacak. Güvenli bir kayıt yükleyin. " + exception);
        }
        finally
        {
            advancingTurn = false;
            if (!pendingTurnCompletion) FinishPerformanceTrace();
        }
    }

    void FinishPerformanceTrace() => Performance.Finish(turnFaulted ? "HATA / kısmi tur"
        : CurrentTurn > 0 && BotStatus == BotTurnStatus.Completed ? "tamamlandı" : "kesildi / gönderilemedi", this);

    void AdvanceTurnCore(bool refreshPresentation)
    {
        // Aşama 1 sınırı: IsTransitioning açılmadan önce, mevcut tur dünyasında tek sunum.
        // Banka aynı turda tekrar yenilemez. Scheduler gelir/üretim/HP/DP uygulamaz.
        using (Performance.Measure("CountryActionPoints.BeginTurn (mevcut tur)"))
            CountryActionPoints.Current?.BeginTurn(CurrentTurn);
        // Resolve paid proposals once the player advances, before bots plan against the resulting agreements.
        using (Performance.Measure("WarManager.ResolveOutgoingPeaceOffers"))
            WarManager.Instance?.ResolveOutgoingPeaceOffers(CurrentTurn);
        using (Performance.Measure("DiplomacyManager.ResolveOutgoingDiplomaticOffers"))
            DiplomacyManager.Instance?.ResolveOutgoingDiplomaticOffers(CurrentTurn);
        long botDecisionStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        bool botSubmitted;
        try
        {
            using (Performance.Measure("BotTurnLifecycle.SubmitTurn (tüm botlar)"))
                botSubmitted = BotTurns.SubmitTurn(CurrentTurn);
        }
        finally
        {
            LastBotDecisionElapsedMilliseconds =
                (System.Diagnostics.Stopwatch.GetTimestamp() - botDecisionStarted) * 1000.0
                / System.Diagnostics.Stopwatch.Frequency;
        }
        if (!botSubmitted) return;
        // Restore attack markers before simulation/replay can move the camera.
        if (refreshPresentation)
            using (Performance.Measure("TroopLabelManager.PrepareMovementVisualsForTurn"))
                TroopLabelManager.Instance?.PrepareMovementVisualsForTurn();
        presentationRefreshSuppressionDepth++;
        transitionCleanupPending = true;
        bool deferred = false;
        bool capture = refreshPresentation && TroopLabelManager.Instance != null &&
            TroopLabelManager.Instance.CanPlayBattlePresentation;
        playerBattles.Clear();
        skipBattlePlayback = false;
        if (capture)
        {
            ArmyManager.OnCombatResolved += CapturePlayerBattle;
            ArmyManager.OnUndefendedAttackResolved += CapturePlayerBattle;
        }
        try
        {
            IsTransitioning = true;
            InvokeMeasuredTurnEvent(OnTurnTransitionChanged, true, "OnTurnTransitionChanged(true)");
            RequireTurnOwnerActive();
            // 1. Ekonomi Fazı
            using (Performance.Measure("EconomyManager.ProcessTurn"))
            using (EconomyMarker.Auto()) economyManager?.ProcessTurn();
            RequireTurnOwnerActive();
            // 2. Mevcut Ordu Bakım Fazı
            using (Performance.Measure("ArmyManager.ProcessUpkeepPhase"))
            using (UpkeepMarker.Auto()) armyManager?.ProcessUpkeepPhase();
            using (Performance.Measure("EconomyManager.SettleTurnIncome")) economyManager?.SettleTurnIncome();
            RequireTurnOwnerActive();
            // 3. Diplomasi / Savaş Durumu Fazı
            using (Performance.Measure("DiplomacyManager.ProcessTurn"))
            using (DiplomacyMarker.Auto()) DiplomacyManager.Instance?.ProcessTurn(CurrentTurn);
            RequireTurnOwnerActive();
            // 4. Asker Üretim Fazı
            using (Performance.Measure("ArmyManager.ProcessProductionPhase"))
            using (ProductionMarker.Auto())
            {
                armyManager?.ProcessProductionPhase();
            }
            RequireTurnOwnerActive();
            if (refreshPresentation)
                using (Performance.Measure("TroopLabelManager.RefreshProductionLabelsForTurn"))
                    TroopLabelManager.Instance?.RefreshProductionLabelsForTurn();
            // 5. İç hareket ve rota emirleri.
            using (Performance.Measure("ArmyManager.ProcessMovementPhase"))
            using (MovementMarker.Auto()) armyManager?.ProcessMovementPhase();
            RequireTurnOwnerActive();
            // 6. Savaş emirleri ve çözümü.
            using (Performance.Measure("WarManager.ProcessWarPhase"))
            using (WarMarker.Auto()) WarManager.Instance?.ProcessWarPhase(CurrentTurn);
            // A later treaty in this phase may restore a home for an earlier stranded army.
            using (Performance.Measure("ArmyManager.ProcessPeaceEvacuations")) armyManager?.ProcessPeaceEvacuations();
            RequireTurnOwnerActive();
            // 7. Tur Sonu Ekonomisi / UI Fazı
            using (Performance.Measure("EconomyManager.FinalizeTurnEconomy"))
            using (FinalizeMarker.Auto()) economyManager?.FinalizeTurnEconomy();
            RequireTurnOwnerActive();

            if (capture && playerBattles.Count > 0 && isActiveAndEnabled)
            {
                using (Performance.Measure("CountryManager.BeginBattleOccupationPresentation"))
                    CountryManager.Instance?.BeginBattleOccupationPresentation(playerBattles);
                pendingTurnCompletion = true;
                IsBattlePlaybackActive = true;
                InvokeMeasuredTurnEvent(OnBattlePlaybackChanged, true, "OnBattlePlaybackChanged(true)");
                RequireTurnOwnerActive();
                Performance.BeginPlayback();
                battlePlayback = StartCoroutine(ReplayPlayerBattles());
                deferred = battlePlayback != null;
                if (!deferred) { Performance.EndPlayback(); pendingTurnCompletion = false; CompleteTurn(); }
            }
            else CompleteTurn();
        }
        finally
        {
            if (capture)
            {
                ArmyManager.OnCombatResolved -= CapturePlayerBattle;
                ArmyManager.OnUndefendedAttackResolved -= CapturePlayerBattle;
            }
            if (!deferred) FinishTransition();
        }

        if (refreshPresentation && !deferred)
            RefreshPresentation();
    }

    void CapturePlayerBattle(ArmyManager.CombatReport report)
    {
        string player = CountryManager.Instance?.PlayerTag;
        if (report == null || string.IsNullOrEmpty(player) ||
            (report.attackerTag != player && report.defenderTag != player)) return;
        playerBattles.Add(report);
    }

    IEnumerator ReplayPlayerBattles()
    {
        // Let the HUD show Atla before moving the camera.
        yield return null;
        try
        {
            var visuals = TroopLabelManager.Instance;
            if (visuals != null) visuals.BeginBattleReplay();
            foreach (var report in playerBattles)
            {
                if (skipBattlePlayback || visuals == null || !visuals.CanPlayBattlePresentation) break;
                yield return visuals.PlayBattlePresentation(report, () => skipBattlePlayback);
            }
        }
        finally
        {
            Performance.EndPlayback();
            try
            {
                using (Performance.Measure("ReplayPlayerBattles kapanış"))
                try { TroopLabelManager.Instance?.EndBattleReplay(); }
                finally
                {
                    if (pendingTurnCompletion)
                    {
                        pendingTurnCompletion = false;
                        CompleteTurn();
                    }
                    battlePlayback = null;
                    FinishTransition();
                    RefreshPresentation();
                }
            }
            finally { FinishPerformanceTrace(); }
        }
    }

    void CompleteTurn()
    {
        // Yinelenen kapanış callback'i inşa ve bildirimleri ikinci kez çalıştırmaz.
        if (!BotTurns.AwaitsResolution(CurrentTurn)) return;
        try
        {
            InvokeMeasuredTurnEvent(OnTurnEnded, CurrentTurn, "OnTurnEnded");
            using (Performance.Measure("WorldReadModel.Synchronize (tur kapanış)")) worldRead?.Synchronize();
            if (worldRead != null)
                using (Performance.Measure("BotTurnLifecycle.ReconcileMemory (tur kapanış)")) BotTurns.ReconcileMemory();
            using (Performance.Measure("BotTurnLifecycle.CompleteResolvedTurn")) BotTurns.CompleteResolvedTurn(CurrentTurn);
            CurrentTurn++;
            using (Performance.Measure("CountryActionPoints.BeginTurn (yeni tur)")) CountryActionPoints.Current?.BeginTurn(CurrentTurn);
            InvokeMeasuredTurnEvent(OnTurnStarted, CurrentTurn, "OnTurnStarted");
            if (CurrentTurn == 100)
                using (Performance.Measure("EconomyManager.PrintBalancingReport")) EconomyManager.Instance?.PrintBalancingReport();
        }
        catch (Exception exception)
        {
            turnFaulted = true;
            Debug.LogError("[TurnManager] Tur kapanışı tamamlanamadı; kabul edilmiş işler tekrarlanmayacak. " + exception);
        }
    }

    void InvokeMeasuredTurnEvent<T>(Action<T> handlers, T value, string eventName)
    {
        if (handlers == null) return;
        if (!Performance.IsActive) { handlers.Invoke(value); return; }
        foreach (Action<T> handler in handlers.GetInvocationList())
        {
            var method = handler.Method;
            using (Performance.Measure(eventName + " -> " + method.DeclaringType?.Name + "." + method.Name))
                handler(value);
        }
    }

    void RequireTurnOwnerActive()
    {
        if (!isActiveAndEnabled || BotTurns.CancellationRequested) throw new OperationCanceledException("Tur sahibi kapatıldı.");
    }

    void FinishTransition()
    {
        if (!transitionCleanupPending) return;
        transitionCleanupPending = false;
        bool alreadyAdvancing = advancingTurn;
        advancingTurn = true;
        try
        {
            using (Performance.Measure("CountryManager.EndBattleOccupationPresentation"))
                CountryManager.Instance?.EndBattleOccupationPresentation();
        }
        catch (Exception exception)
        {
            turnFaulted = true;
            Debug.LogError("[TurnManager] Tur sunumu kapatılamadı. " + exception);
        }
        finally
        {
            playerBattles.Clear();
            pendingTurnCompletion = false;
            battlePlayback = null;
            presentationRefreshSuppressionDepth = Mathf.Max(0, presentationRefreshSuppressionDepth - 1);
            IsBattlePlaybackActive = false;
            IsTransitioning = false;
            try
            {
                InvokeMeasuredTurnEvent(OnBattlePlaybackChanged, false, "OnBattlePlaybackChanged(false)");
                using (Performance.Measure("TroopLabelManager.FinishMovementVisualsForTurn"))
                    TroopLabelManager.Instance?.FinishMovementVisualsForTurn();
                InvokeMeasuredTurnEvent(OnTurnTransitionChanged, false, "OnTurnTransitionChanged(false)");
            }
            catch (Exception exception)
            {
                turnFaulted = true;
                Debug.LogError("[TurnManager] Tur sonu bildirimi tamamlanamadı. " + exception);
            }
            finally { advancingTurn = alreadyAdvancing; }
        }
    }

    void OnDisable()
    {
        botTurns?.DetachMemory();
        InvalidateWorldRead();
        botTurns?.Cancel();
        ArmyManager.OnCombatResolved -= CapturePlayerBattle;
        ArmyManager.OnUndefendedAttackResolved -= CapturePlayerBattle;
        try { if (battlePlayback != null) StopCoroutine(battlePlayback); }
        finally
        {
            battlePlayback = null;
            try { TroopLabelManager.Instance?.EndBattleReplay(); }
            finally
            {
                if (pendingTurnCompletion)
                {
                    pendingTurnCompletion = false;
                    Performance.EndPlayback();
                    try
                    {
                        using (Performance.Measure("OnDisable tur kapanış"))
                        try { CompleteTurn(); }
                        finally { FinishTransition(); RefreshPresentation(); }
                    }
                    finally { if (!advancingTurn) FinishPerformanceTrace(); }
                }
            }
        }
    }

    void OnDestroy()
    {
        InvalidateWorldRead();
        botTurns?.Shutdown();
        if (Instance == this) Instance = null;
    }

    void RefreshPresentation()
    {
        using (Performance.Measure("TurnManager.RefreshPresentation"))
        using (PresentationMarker.Auto())
        {
            using (Performance.Measure("NewGameUIManager.RefreshAll")) RefreshUI();
            using (Performance.Measure("TroopLabelManager.RefreshAllLabels")) TroopLabelManager.Instance?.RefreshAllLabels();
        }
    }

    void RefreshUI()
    {
        NewGameUIManager ui = uiManager != null ? uiManager : NewGameUIManager.Instance;
        ui?.RefreshAll();
    }

    public void SetCurrentTurnForLoad(int turn)
    {
        // Gerçek çağıran SaveGameManager'dır; bu yöntem yaşam döngüsü guard'ını sıfırlayan ikinci giriş değildir.
        if (!loadingGame || advancingTurn || IsTransitioning) return;
        CurrentTurn = Mathf.Max(1, turn);
    }

    internal bool BeginWorldLoad()
    {
        if (!CanLoadWorld) return false;
        loadingGame = true;
        botTurns?.DetachMemory();
        InvalidateWorldRead();
        botTurns?.Cancel();
        return true;
    }

    internal void RestoreBotTurnState(BotTurnSaveState saved) => BotTurns.Restore(saved, CurrentTurn);

    internal void EndWorldLoad(bool succeeded)
    {
        // Kısmi yükleme bir rollback değildir; yeni tur ancak başarılı yüklemeden sonra açılır.
        turnFaulted = !succeeded;
        if (!succeeded) { loadingGame = false; return; }
        // Bildirim sırası korunur, ancak artık bütün ortak dünya yüklenmiştir.
        advancingTurn = true;
        try
        {
            InitializeWorldRead(); OnTurnStarted?.Invoke(CurrentTurn); worldRead?.Synchronize();
            BotTurns.ReconcileMemory(afterLoad: true); RefreshUI();
        }
        catch (Exception exception)
        {
            turnFaulted = true;
            Debug.LogError("[TurnManager] Yükleme sonrası bildirim tamamlanamadı. " + exception);
        }
        finally { advancingTurn = false; loadingGame = false; }
        // Observer sözleşmesi loadingGame sırasında kapalıdır. Strateji ancak dünya tamamen hazır olunca doğrulanır.
        if (!turnFaulted)
        {
            try { BotTurns.RevalidateStrategies(); }
            catch (Exception exception)
            {
                turnFaulted = true;
                Debug.LogError("[TurnManager] Yükleme sonrası stratejik durum doğrulanamadı. " + exception);
            }
        }
    }
}
