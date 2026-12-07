using System;
using System.Collections.Generic;
using UnityEngine;

// Tek bir eşzamanlı ülke/faz çağrısına aittir. Saklanan eski bağlam komut/RNG kullanamaz.
public sealed class BotCountryTurnContext
{
    readonly BotTurnLifecycle lifecycle;
    IWorldReadView world;
    bool? preparingForWar;
    public IWorldReadView World => world ?? (world = lifecycle.GetWorld(this));
    public int Session { get; }
    public int Turn { get; }
    public string CountryTag { get; }
    public string PhaseId { get; }
    public BotCountryMemory Memory => lifecycle.GetMemory(this);
    public BotCountryCommitments Commitments => lifecycle.GetCommitments(this);
    public BotStrategicAssessment Strategy => lifecycle.GetStrategy(this);
    public BotCountryDefenseAssessment Defense => lifecycle.GetDefense(this);
    internal BotFrontCoordinator FrontOperations => lifecycle.FrontOperations;
    internal BotNavalOperations NavalOperations => lifecycle.NavalOperations;
    internal BotTransportProtection TransportProtection => lifecycle.TransportProtection;
    internal BotJointOperations JointOperations => lifecycle.JointOperations;
    internal BotSharedSpendingArbitrator SpendingArbitrator => lifecycle.SpendingArbitrator;
    internal BotWarPreparation WarPreparation => lifecycle.WarPreparation;
    internal bool IsPreparingForWar => preparingForWar ??= BotWarPreparation.Active(Memory.ReadPlans())?.status == BotPlanStatus.Active;

    internal BotCountryTurnContext(BotTurnLifecycle lifecycle, int session, int turn, string country, string phase)
    { this.lifecycle = lifecycle; Session = session; Turn = turn; CountryTag = country; PhaseId = phase; }

    public GameplayActionValidation Evaluate(GameplayActionRequest request)
    {
        var rejection = lifecycle.ValidateContext(this, request);
        return rejection ?? GameplayActionCommands.Evaluate(request);
    }

    public GameplayActionOutcome Execute(GameplayActionRequest request, GameplayActionCost expectedCost)
    {
        return lifecycle.ExecuteUnreserved(this, request, expectedCost);
    }

    public int NextInt(int exclusiveMaximum) => lifecycle.NextInt(this, exclusiveMaximum);
    public double NextUnit() => lifecycle.NextUnit(this);

    // Kayıt başarısız olsa da aynı komut yalnız bir kez yürütülür. Girdi oluşturma isteğe bağlıdır.
    public GameplayActionOutcome ExecuteRecorded(GameplayActionRequest request, GameplayActionCost expectedCost, BotDecisionInput decision)
        => lifecycle.ExecuteRecorded(this, request, expectedCost, decision);
}

// MonoBehaviour değildir; kayıt/çağrı sahibi yalnız TurnManager'dır.
internal sealed class BotTurnLifecycle
{
    sealed class Phase
    {
        internal string id;
        internal int priority;
        internal string[] dependencies;
        internal Action<BotCountryTurnContext> process;
        internal string performanceLabel;
    }

    readonly TurnManager owner;
    readonly BotMemoryStore memory;
    readonly BotCommitmentLedger commitments;
    readonly BotStrategicEvaluator strategy;
    readonly BotProductionPolicy production;
    readonly BotDevelopmentPolicy development;
    readonly BotProvinceDefenseEvaluator defense;
    readonly BotLandRedeployment landRedeployment;
    readonly BotLandAttackPlanner landAttacks;
    readonly BotDiplomaticPolicy diplomatic;
    readonly BotPeaceRecovery peaceRecovery;
    internal BotWarPreparation WarPreparation { get; }
    internal BotFrontCoordinator FrontOperations { get; }
    internal BotNavalOperations NavalOperations { get; }
    internal BotTransportProtection TransportProtection { get; }
    internal BotJointOperations JointOperations { get; }
    internal BotSharedSpendingArbitrator SpendingArbitrator { get; }
    readonly Dictionary<string, BotStrategicAssessment> passStrategies = new Dictionary<string, BotStrategicAssessment>(StringComparer.Ordinal);
    readonly List<Phase> phases = new List<Phase>();
    readonly HashSet<string> phaseIds = new HashSet<string>(StringComparer.Ordinal);
    readonly List<string> countries = new List<string>();
    readonly HashSet<string> warReactions = new HashSet<string>(StringComparer.Ordinal);
    BotRandom random;
    BotCountryTurnContext activeContext;
    bool registrationClosed, registrationValidated, cancellationRequested;
    int session = 1, attemptedTurn, completedTurn;
    internal BotTurnStatus Status { get; private set; }
    internal bool CancellationRequested => cancellationRequested;

    internal BotTurnLifecycle(TurnManager owner)
    {
        this.owner = owner; memory = new BotMemoryStore(owner); commitments = new BotCommitmentLedger(owner, memory);
        strategy = new BotStrategicEvaluator(owner, memory, commitments);
        production = new BotProductionPolicy(owner);
        development = new BotDevelopmentPolicy(owner);
        defense = new BotProvinceDefenseEvaluator(owner, memory, commitments);
        landRedeployment = new BotLandRedeployment(owner);
        landAttacks = new BotLandAttackPlanner(owner);
        WarPreparation = new BotWarPreparation(owner, memory, landRedeployment);
        diplomatic = new BotDiplomaticPolicy(owner, memory);
        peaceRecovery = new BotPeaceRecovery(memory);
        FrontOperations = new BotFrontCoordinator(owner, landRedeployment, landAttacks);
        NavalOperations = new BotNavalOperations(owner);
        TransportProtection = new BotTransportProtection(owner);
        JointOperations = new BotJointOperations(owner, landRedeployment);
        SpendingArbitrator = new BotSharedSpendingArbitrator(owner);
        Register("strategic_state", int.MinValue, context => passStrategies[context.CountryTag]
            = strategy.Assess(context.CountryTag, countryBoundary: true), null);
        Register("diplomatic_strategy", int.MinValue + 1, context => {
            WarPreparation.Plan(context);
            diplomatic.Process(context);
            // Hedef/anlaşma değişimi sonrası bir kez; askerî/üretim fazları arasında yeniden duruş seçilmez.
            passStrategies[context.CountryTag] = strategy.Assess(context.CountryTag, countryBoundary: true);
        }, new[] { "strategic_state" });
        Register("peace_negotiation", int.MinValue + 2, context => {
            peaceRecovery.Negotiate(context);
            // Eşzamanlı barış askerî fazlardan önce gerçek toprak ve savaş durumunu değiştirir.
            passStrategies[context.CountryTag] = strategy.Assess(context.CountryTag, countryBoundary: true);
        }, new[] { "diplomatic_strategy" });
        Register("joint_priorities", int.MinValue + 3, JointOperations.Prepare, new[] { "peace_negotiation" });
        Register("province_defense", int.MinValue + 3, context => {
            development.PrepareMilitaryBudget(context);
            defense.Assess(context.CountryTag, context.Strategy, diagnosticCaller: "province_defense fazı");
        }, new[] { "joint_priorities" });
        // Urgent homeland reinforcement precedes the normal attack/support/recruitment flow.
        Register("front_priorities", -10, FrontOperations.Prepare, new[] { "province_defense" });
        Register("emergency_homeland_defense", -9, landRedeployment.ProcessEmergencyDefense, new[] { "front_priorities" });
        Register("legal_land_attack", -8, landAttacks.Process, new[] { "emergency_homeland_defense" });
        Register("war_preparation_work", -7, WarPreparation.Gather, new[] { "legal_land_attack" });
        Register("joint_planning", -6, JointOperations.Plan, new[] { "war_preparation_work" });
        Register("safe_land_redeployment", -4, landRedeployment.Process, new[] { "joint_planning" });
        Register("front_operations", -3, FrontOperations.Process, new[] { "safe_land_redeployment" });
        Register("legal_naval_land_attack", -2, NavalOperations.ProcessLandOpportunities, new[] { "front_operations" });
        Register(BotTransportPolicy.Category, -1, TransportProtection.Process, new[] { "legal_naval_land_attack" });
        Register("joint_execution", 0, JointOperations.Execute, new[] { BotTransportPolicy.Category });
        Register("basic_naval", 1, NavalOperations.Process, new[] { "joint_execution" });
        Register("basic_production", 2, production.Process, new[] { "basic_naval" });
        Register("development", 3, development.Process, new[] { "basic_production" });
        Register("demobilization", 4, context => {
            passStrategies[context.CountryTag] = strategy.Assess(context.CountryTag, countryBoundary: true);
            peaceRecovery.Demobilize(context);
        }, new[] { "development" });
        Register("war_declaration_gate", 5, context => { if (WarPreparation.FinalDeclaration(context))
            passStrategies[context.CountryTag] = strategy.Assess(context.CountryTag, countryBoundary: true); }, new[] { "demobilization" });
    }

    internal bool IsDeclarationAuthorized(string actor, string target) => activeContext != null && IsActive(activeContext)
        && activeContext.PhaseId == "war_declaration_gate" && WarPreparation.IsDeclarationAuthorized(actor, target);
    internal bool EvaluateIncoming(string requester, string recipient, Hegemonya.Diplomacy.DiplomaticAgreementType type, out string code)
        => diplomatic.EvaluateIncoming(requester, recipient, type, out code);
    internal void RecordIncoming(string requester, string recipient, Hegemonya.Diplomacy.DiplomaticAgreementType type, bool applied)
        => diplomatic.RecordIncoming(requester, recipient, type, applied);
    internal void PrepareDiplomaticResponse(GameplayActionRequest request) => diplomatic.PrepareCommandResponse(request);
    internal void ClearDiplomaticResponse() => diplomatic.ClearCommandResponse();

    internal BotMemorySaveState ExportMemory()
    {
        owner.InitializeWorldRead();
        memory.Reconcile(owner.WorldRead, owner.armyManager, owner.CurrentTurn);
        commitments.Reconcile();
        return memory.Export();
    }
    internal void RestoreMemory(BotMemorySaveState saved) { FrontOperations.Clear(); defense.Detach(); passStrategies.Clear(); strategy.Detach(); commitments.Clear(); SpendingArbitrator.Clear(); memory.Restore(saved); }
    internal BotCommitmentSaveState ExportCommitments() => commitments.Export();
    internal void RestoreCommitments(BotCommitmentSaveState saved) => commitments.Restore(saved);
    internal void ReconcileMemory(bool afterLoad = false, string country = null)
    {
        using (owner.Performance.Measure("BotMemoryStore.Reconcile", country))
            memory.Reconcile(owner.WorldRead, owner.armyManager, owner.CurrentTurn, afterLoad, country);
        using (owner.Performance.Measure("BotCommitmentLedger.Reconcile", country)) commitments.Reconcile(country, afterLoad);
        using (owner.Performance.Measure("BotProvinceDefenseEvaluator.PruneEligibility", country)) defense.PruneEligibility(country);
    }
    internal void DetachMemory() { FrontOperations.Clear(); defense.Detach(); passStrategies.Clear(); strategy.Detach(); commitments.Detach(); SpendingArbitrator.Detach(); memory.Detach(); }
    internal BotStrategicAssessment GetStrategy(BotCountryTurnContext context)
    { RequireMemoryContext(context); return passStrategies.TryGetValue(context.CountryTag, out var result) ? result : strategy.Assess(context.CountryTag); }
    internal BotCountryDefenseAssessment GetDefense(BotCountryTurnContext context)
    { RequireMemoryContext(context); return defense.Assess(context.CountryTag, GetStrategy(context), diagnosticCaller: "context.Defense"); }
    internal void RevalidateStrategies()
    {
        if (!owner.WorldRead.IsReady) return;
        var manager = CountryManager.Instance;
        if (manager == null || owner.economyManager == null) return;
        var tags = new List<string>(manager.GetAllCountries().Keys); tags.Sort(StringComparer.Ordinal);
        foreach (string tag in tags) if (Eligible(tag, manager, owner.economyManager))
        { var posture = strategy.Assess(tag); defense.Assess(tag, posture, recordChanges: false, diagnosticCaller: "RevalidateStrategies"); }
    }
    internal void ConfigureRecording(bool enabled, bool persist, string category) => memory.ConfigureRecording(enabled, persist, category);
    internal IReadOnlyList<BotDecisionRecord> ReadDecisionRecords(string country) => memory.ReadDecisions(country);
    internal BotCountryMemory GetMemory(BotCountryTurnContext context)
    {
        RequireMemoryContext(context);
        return new BotCountryMemory(memory, context, () => RequireMemoryContext(context));
    }
    internal BotCountryCommitments GetCommitments(BotCountryTurnContext context)
    {
        RequireMemoryContext(context);
        return new BotCountryCommitments(commitments, context, () => RequireMemoryContext(context));
    }
    void RequireMemoryContext(BotCountryTurnContext context)
    {
        if (!IsActive(context) || GameplayActionCommands.IsExecuting || commitments.IsExecuting || !owner.WorldRead.IsReady)
            throw new InvalidOperationException("Bot belleği yalnız hazır dünyanın etkin fazında kullanılabilir.");
    }
    internal GameplayActionOutcome ExecuteUnreserved(BotCountryTurnContext context, GameplayActionRequest request, GameplayActionCost expectedCost)
    {
        var rejection = ValidateContext(context, request);
        if (rejection == null) rejection = commitments.CheckUnreserved(context, request, expectedCost);
        if (rejection != null) return new GameplayActionOutcome(ActionOutcomeKind.Rejected, rejection);
        try { return GameplayActionCommands.Execute(request, expectedCost); }
        finally { commitments.AfterUnreserved(); }
    }
    internal GameplayActionOutcome ExecuteRecorded(BotCountryTurnContext context, GameplayActionRequest request,
        GameplayActionCost expectedCost, BotDecisionInput decision)
    {
        var rejection = ValidateContext(context, request);
        if (rejection != null) return new GameplayActionOutcome(ActionOutcomeKind.Rejected, rejection);
        if (GameplayActionCommands.IsExecuting || commitments.IsExecuting) return new GameplayActionOutcome(ActionOutcomeKind.Rejected,
            GameplayActionCommands.Reject(ActionFailure.ReentrantExecution, "Başka bir oyun komutu hâlen uygulanıyor."));
        if (decision != null && !memory.CanSubmitForPlan(context.CountryTag, decision.PlanId, context.Turn))
        {
            var blocked = new GameplayActionOutcome(ActionOutcomeKind.Rejected,
                GameplayActionCommands.Reject(ActionFailure.RequirementUnmet, "İlişkili plan etkin değil veya referansı çözülemiyor."));
            long rejectedRecord = memory.TryRecord(context.CountryTag, context.Turn, decision, BotDecisionChoice.Action, null, request);
            memory.TrySubmission(rejectedRecord, blocked); return blocked;
        }
        long record = memory.TryRecord(context.CountryTag, context.Turn, decision, BotDecisionChoice.Action, expectedCost, request);
        memory.BeginSubmission(record);
        try
        {
            var outcome = ExecuteUnreserved(context, request, expectedCost);
            memory.TrySubmission(record, outcome);
            return outcome;
        }
        catch { memory.TrySubmissionException(record); throw; }
    }

    void EnsureRandom()
    {
        if (random == null) random = new BotRandom(DeterministicRandom.WorldSeed == 0
            ? DeterministicRandom.DefaultWorldSeed : DeterministicRandom.WorldSeed);
    }

    // Kayıtlar kalıcı modül kimliğiyle, ilk tur girişinden önce mevcut sahip tarafından yapılır.
    internal void Register(string id, int priority, Action<BotCountryTurnContext> process, string[] dependencies)
    {
        if (registrationClosed) throw new InvalidOperationException("Bot faz kaydı ilk tur girişinden önce yapılmalıdır.");
        if (priority == int.MinValue && id != "strategic_state")
            throw new ArgumentException("En küçük faz önceliği stratejik ülke değerlendirmesine ayrılmıştır.");
        if (string.IsNullOrWhiteSpace(id) || process == null) throw new ArgumentException("Bot faz kimliği ve işlemi gerekli.");
        foreach (var phase in phases)
            if (phase.process == process) throw new InvalidOperationException("Aynı bot işlemi ikinci bir faz olarak kaydedilemez.");
        if (!phaseIds.Add(id)) throw new InvalidOperationException("Bot fazı zaten kayıtlı: " + id);
        var method = process.Method;
        phases.Add(new Phase { id = id, priority = priority, process = process,
            performanceLabel = "Bot " + id + " -> " + method.DeclaringType?.Name + "." + method.Name,
            dependencies = dependencies == null ? Array.Empty<string>() : (string[])dependencies.Clone() });
    }

    void CloseRegistration()
    {
        if (registrationValidated) return;
        registrationClosed = true;
        phases.Sort((a, b) => { int order = a.priority.CompareTo(b.priority); return order != 0 ? order : string.CompareOrdinal(a.id, b.id); });
        var earlier = new HashSet<string>(StringComparer.Ordinal);
        foreach (var phase in phases)
        {
            foreach (string dependency in phase.dependencies)
                if (dependency == null || !earlier.Contains(dependency))
                    throw new InvalidOperationException("Bot faz bağımlılığı eksik veya sırası geçersiz: " + phase.id + " → " + dependency);
            earlier.Add(phase.id);
        }
        registrationValidated = true;
    }

    bool Eligible(string tag, CountryManager countryManager, EconomyManager economy)
        => !string.IsNullOrEmpty(tag) && !string.Equals(tag, countryManager.PlayerTag, StringComparison.Ordinal)
            && countryManager.countries.TryGetValue(tag, out var country) && country != null
            && economy.GetOwnedProvinceCount(tag) > 0;

    internal void QueueWarReaction(string defender)
    {
        var manager = CountryManager.Instance;
        if (manager == null || owner.economyManager == null || !Eligible(defender, manager, owner.economyManager)) return;
        // Only successful declarations reach this boundary; allied declarations coalesce by defender.
        warReactions.Add(defender);
        memory.MarkStrategyDirty(defender);
        passStrategies.Remove(defender);
        SpendingArbitrator.InvalidateForWar(defender);
    }

    static bool WarReactionPhase(string id)
    {
        switch (id)
        {
            case "strategic_state": case "diplomatic_strategy": case "joint_priorities": case "province_defense":
            case "front_priorities": case "emergency_homeland_defense": case "legal_land_attack": case "legal_naval_land_attack":
            case "joint_planning": case "safe_land_redeployment": case "front_operations":
            case BotTransportPolicy.Category: case "joint_execution": case "basic_naval": case "basic_production": return true;
            default: return false;
        }
    }

    internal void FlushWarReactions()
    {
        if (warReactions.Count == 0 || Status == BotTurnStatus.Running || Status == BotTurnStatus.Submitted
            || Status == BotTurnStatus.Failed || Status == BotTurnStatus.Interrupted || cancellationRequested) return;
        if (WorldReadModel.OwnerReadinessError(owner) != null) return;
        var previous = Status;
        Status = BotTurnStatus.Running;
        try { EnsureRandom(); owner.InitializeWorldRead(); DrainWarReactions(owner.CurrentTurn); Status = previous; }
        catch (Exception exception)
        {
            attemptedTurn = owner.CurrentTurn;
            Status = exception is OperationCanceledException ? BotTurnStatus.Interrupted : BotTurnStatus.Failed;
            Debug.LogError("[BotTurnLifecycle] Acil savaş tepkisi kesildi; kabul edilen emirler tekrarlanmayacak. " + exception);
        }
        finally { activeContext = null; passStrategies.Clear(); }
    }

    void DrainWarReactions(int turn)
    {
        var pending = new List<string>(warReactions); pending.Sort(StringComparer.Ordinal);
        foreach (string country in pending)
        {
            warReactions.Remove(country);
            if (!Eligible(country, CountryManager.Instance, owner.economyManager)) continue;
            foreach (var phase in phases)
                if (WarReactionPhase(phase.id)) ProcessPhase(phase, country, turn, warReaction: true);
        }
    }

    void ProcessPhase(Phase phase, string country, int turn, bool warReaction = false)
    {
        RequireActiveTurn(turn);
        using (owner.Performance.Measure(phase.performanceLabel, country))
        {
            using (owner.Performance.Measure("WorldReadModel.Synchronize (bot öncesi)", country)) owner.WorldRead.Synchronize();
            ReconcileMemory(country: country);
            activeContext = new BotCountryTurnContext(this, session, turn, country, phase.id);
            var phaseContext = activeContext;
            try
            {
                if (phase.id != "strategic_state" && phase.id != "province_defense")
                    using (owner.Performance.Measure("BotProvinceDefenseEvaluator.Assess (faz öncesi)", country))
                        defense.Assess(country, GetStrategy(activeContext), diagnosticCaller: "faz öncesi kontrol");
                if (warReaction && phase.id == "strategic_state")
                    passStrategies[country] = strategy.Assess(country);
                else if (warReaction && phase.id == "diplomatic_strategy")
                {
                    // Close obsolete preparation through its owner, retaining existing front plans and paid orders.
                    WarPreparation.Plan(activeContext);
                    passStrategies[country] = strategy.Assess(country);
                }
                else phase.process(activeContext);
                using (owner.Performance.Measure("WorldReadModel.Synchronize (bot sonrası)", country)) owner.WorldRead.Synchronize();
                ReconcileMemory(country: country);
            }
            finally
            {
                using (owner.Performance.Measure("BotCommitmentLedger.EndPhase", country)) commitments.EndPhase(phaseContext);
                activeContext = null;
            }
            RequireActiveTurn(turn);
        }
    }

    // Tek çağıran TurnManager.AdvanceTurnCore; burada ikinci çözümleyici yoktur.
    internal bool SubmitTurn(int turn)
    {
        if (Status == BotTurnStatus.Running || cancellationRequested) return false;
        if (turn == attemptedTurn) return Status == BotTurnStatus.Submitted || Status == BotTurnStatus.Completed;
        if (Status == BotTurnStatus.Failed || Status == BotTurnStatus.Interrupted || turn <= completedTurn) return false;
        attemptedTurn = turn;
        Status = BotTurnStatus.Running;
        string currentCountry = "", currentPhase = "";
        try
        {
            CloseRegistration();
            owner.Performance.DefenseRegisteredPhases = phases.Count;
            EnsureRandom();
            using (owner.Performance.Measure("TurnManager.InitializeWorldRead")) owner.InitializeWorldRead();
            ReconcileMemory();
            var countryManager = CountryManager.Instance;
            var economy = owner.economyManager;
            if (countryManager == null || economy == null || economy != EconomyManager.Instance
                || owner.armyManager == null || owner.armyManager != ArmyManager.Instance || CountryActionPoints.Current == null)
                throw new InvalidOperationException("Bot turu için ülke, ortak ekonomi/ordu veya HP/DP sahibi hazır değil ya da tur referansları farklı.");
            var allCountries = countryManager.GetAllCountries();
            countries.Clear();
            foreach (var country in allCountries)
                if (Eligible(country.Key, countryManager, economy)) countries.Add(country.Key);
            countries.Sort(StringComparer.Ordinal);

            foreach (string country in countries)
            {
                // Countries still awaiting their normal pass already receive the new war there.
                warReactions.Remove(country);
                foreach (var phase in phases)
                {
                    currentCountry = country; currentPhase = phase.id;
                    owner.Performance.BotPhase = phase.id; owner.Performance.BotCountry = country;
                    RequireActiveTurn(turn);
                    // Anlık diplomasi/barış veya denetim değişimi sonrası tekrar doğrula.
                    if (!Eligible(country, countryManager, economy)) break;
                    ProcessPhase(phase, country, turn);
                }
            }
            // A bot processed earlier may be attacked by a later country's declaration gate.
            DrainWarReactions(turn);
            RequireActiveTurn(turn);
            Status = BotTurnStatus.Submitted;
            return true;
        }
        catch (OperationCanceledException)
        {
            Status = BotTurnStatus.Interrupted;
            Debug.LogWarning("[BotTurnLifecycle] Bot turu kesildi; kabul edilmiş komutlar korunur ve otomatik tekrar yapılmaz. Tur: " + turn);
            return false;
        }
        catch (Exception exception)
        {
            Status = BotTurnStatus.Failed;
            Debug.LogError("[BotTurnLifecycle] Bot turu durduruldu; kısmen kabul edilmiş komutlar yeniden gönderilmeyecek. Tur: "
                + turn + ", ülke: " + currentCountry + ", faz: " + currentPhase + ". " + exception);
            return false;
        }
        finally
        {
            activeContext = null;
            owner.Performance.BotPhase = owner.Performance.BotCountry = null;
            passStrategies.Clear();
            countries.Clear();
        }
    }

    void RequireActiveTurn(int turn)
    {
        if (cancellationRequested || owner == null || TurnManager.Instance != owner || !owner.isActiveAndEnabled
            || owner.IsLoadingGame || owner.CurrentTurn != turn)
            throw new OperationCanceledException();
    }

    internal GameplayActionValidation ValidateContext(BotCountryTurnContext context, GameplayActionRequest request)
    {
        if (!IsActive(context)) return GameplayActionCommands.Reject(ActionFailure.TurnTransition, "Bot tur bağlamı artık etkin değil.");
        if (commitments.IsExecuting || GameplayActionCommands.IsExecuting)
            return GameplayActionCommands.Reject(ActionFailure.ReentrantExecution, "Bir oyun komutu uygulanırken bot yeniden giremez.");
        if (request == null || !string.Equals(request.Actor, context.CountryTag, StringComparison.Ordinal))
            return GameplayActionCommands.Reject(ActionFailure.InvalidAuthority, "Bot fazı yalnız işlenen ülke için komut sunabilir.");
        return null;
    }

    internal IWorldReadView GetWorld(BotCountryTurnContext context)
    {
        if (!IsActive(context)) throw new OperationCanceledException();
        return owner.WorldRead.CreateView(context.CountryTag, () => IsActive(context));
    }

    bool IsActive(BotCountryTurnContext context)
    {
        var manager = CountryManager.Instance;
        return ReferenceEquals(activeContext, context) && Status == BotTurnStatus.Running && !cancellationRequested
            && owner != null && TurnManager.Instance == owner && owner.economyManager != null
            && owner.isActiveAndEnabled && !owner.IsLoadingGame && !owner.IsTransitioning
            && context.Session == session && context.Turn == owner.CurrentTurn && manager != null
            && Eligible(context.CountryTag, manager, owner.economyManager);
    }

    internal int NextInt(BotCountryTurnContext context, int maximum)
    {
        if (!IsActive(context)) throw new OperationCanceledException();
        return random.NextInt(context.CountryTag, maximum);
    }

    internal double NextUnit(BotCountryTurnContext context)
    {
        if (!IsActive(context)) throw new OperationCanceledException();
        return random.NextUnit(context.CountryTag);
    }

    // Ortak oyun fazları ve OnTurnEnded inşa tamamlaması başarılı olduktan sonra.
    internal bool AwaitsResolution(int turn) => attemptedTurn == turn && Status == BotTurnStatus.Submitted;

    internal void CompleteResolvedTurn(int turn)
    {
        if (!AwaitsResolution(turn))
            throw new InvalidOperationException("Bot komut sunumu bitmeden tur tamamlanamaz.");
        commitments.EndTurn(turn);
        completedTurn = turn;
        Status = BotTurnStatus.Completed;
    }

    internal void Cancel() { cancellationRequested = true; activeContext = null; }

    internal void ReactivateIfSafe()
    {
        // Boşta kapatılıp açılmak normal oyuncu turunu kilitlemez; kısmi iş yeniden başlamaz.
        if (Status == BotTurnStatus.NotStarted || Status == BotTurnStatus.Completed) cancellationRequested = false;
    }

    internal void Shutdown()
    {
        Cancel();
        FrontOperations.Clear();
        strategy.Detach();
        defense.Detach(); passStrategies.Clear();
        commitments.Clear();
        SpendingArbitrator.Clear();
        memory.Clear();
        phases.Clear(); phaseIds.Clear(); countries.Clear(); random = null;
        warReactions.Clear();
    }

    internal BotTurnSaveState Export()
    {
        if (Status == BotTurnStatus.Running || Status == BotTurnStatus.Submitted)
            throw new InvalidOperationException("Bot çalışması veya ortak çözüm sırasında kayıt alınamaz.");
        EnsureRandom();
        return new BotTurnSaveState { seed = random.Seed, attemptedTurn = attemptedTurn,
            completedTurn = completedTurn, status = Status, randomStreams = random.Export() };
    }

    internal static bool IsValidSave(BotTurnSaveState saved, int turn)
    {
        if (saved == null) return true; // Önceki aşama kayıtlarında replacement bot hiç çalışmadı.
        if (saved.schemaVersion != 1 || saved.randomStreams == null || saved.completedTurn < 0 || saved.completedTurn >= turn
            || saved.attemptedTurn < saved.completedTurn || saved.attemptedTurn > turn) return false;
        switch (saved.status)
        {
            case BotTurnStatus.NotStarted:
                if (turn != 1 || saved.attemptedTurn != 0 || saved.completedTurn != 0) return false;
                break;
            case BotTurnStatus.Completed:
                if (saved.attemptedTurn != saved.completedTurn || saved.completedTurn != turn - 1) return false;
                break;
            case BotTurnStatus.Failed:
            case BotTurnStatus.Interrupted:
                if (saved.attemptedTurn != turn || saved.completedTurn != turn - 1) return false;
                break;
            default: return false;
        }
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var stream in saved.randomStreams)
            if (stream == null || string.IsNullOrEmpty(stream.countryTag) || stream.state == 0 || !tags.Add(stream.countryTag)) return false;
        return true;
    }

    internal void Restore(BotTurnSaveState saved, int turn)
    {
        warReactions.Clear();
        session++;
        activeContext = null;
        cancellationRequested = false;
        countries.Clear();
        random = null;
        EnsureRandom();
        if (saved == null)
        {
            attemptedTurn = completedTurn = Math.Max(0, turn - 1);
            Status = completedTurn == 0 ? BotTurnStatus.NotStarted : BotTurnStatus.Completed;
        }
        else
        {
            attemptedTurn = saved.attemptedTurn;
            completedTurn = saved.completedTurn;
            Status = saved.status;
            random = new BotRandom(saved.seed);
            random.Import(saved.randomStreams);
        }
        // Fazlar kayıt dosyasından alınmaz; mevcut sahibin kayıtları korunur.
        if (Status == BotTurnStatus.Failed || Status == BotTurnStatus.Interrupted)
            Debug.LogWarning("[BotTurnLifecycle] Kayıttaki kesilmiş bot turu korundu; kabul edilmiş komutlar yeniden sunulmayacak. Tur: " + attemptedTurn);
    }
}
