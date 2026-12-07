using System;
using System.Collections.Generic;
using UnityEngine;

// Her işlem etkin Aşama 3 bağlamını yeniden doğrular; saklanan facade yükleme sonrası kullanılamaz.
public sealed class BotCountryMemory
{
    readonly BotMemoryStore store;
    readonly BotCountryTurnContext context;
    readonly Action requireActive;
    internal BotCountryMemory(BotMemoryStore store, BotCountryTurnContext context, Action requireActive)
    { this.store = store; this.context = context; this.requireActive = requireActive; }
    public string SessionId { get { requireActive(); return store.SessionId; } }
    public bool ShouldRecord(string category) { requireActive(); return store.ShouldRecord(category); }
    public IReadOnlyList<BotPlanMemory> ReadPlans() { requireActive(); return store.ReadPlans(context.CountryTag); }
    public IReadOnlyList<BotDecisionRecord> ReadDecisions() { requireActive(); return store.ReadDecisions(context.CountryTag); }
    public long CreatePlan(string category, IReadOnlyList<BotPlanReference> references = null, long parentId = 0)
    { requireActive(); return store.CreatePlan(context.CountryTag, context.Turn, category, references, parentId); }
    public bool SetPlanStatus(long id, BotPlanStatus status, string reasonCode)
    { requireActive(); return store.SetStatus(context.CountryTag, id, context.Turn, status, reasonCode); }
    public bool ReplaceReferences(long id, IReadOnlyList<BotPlanReference> references)
    { requireActive(); return store.ReplaceReferences(context.CountryTag, id, context.Turn, references); }
    public bool SetPreparationIntent(long planId, string targetCountryTag)
    { requireActive(); return store.SetPreparationIntent(context.CountryTag, planId, targetCountryTag, context.Turn); }
    internal bool UpdateLandMovement(long planId, BotLandMovementMemory data)
    { requireActive(); return store.UpdateLandMovement(context.CountryTag, planId, context.Turn, data); }
    internal bool UpdateFrontOperation(long planId, BotFrontOperationMemory data)
    { requireActive(); return store.UpdateFrontOperation(context.CountryTag, planId, context.Turn, data); }
    internal bool UpdateNaval(long planId, BotNavalIntent data)
    { requireActive(); return store.UpdateNaval(context.CountryTag, planId, context.Turn, data); }
    internal bool UpdateEscort(long planId, BotEscortMission data)
    { requireActive(); return store.UpdateEscort(context.CountryTag, planId, context.Turn, data); }
    internal bool UpdateJoint(long planId, BotJointOperation data)
    { requireActive(); return store.UpdateJoint(context.CountryTag, planId, context.Turn, data); }
    internal bool UpdateDevelopment(long planId, BotDevelopmentPlan data)
    { requireActive(); return store.UpdateDevelopment(context.CountryTag, planId, context.Turn, data); }
    internal bool UpdatePreparation(long planId, BotWarPreparationMemory data)
    { requireActive(); return store.UpdatePreparation(context.CountryTag, planId, context.Turn, data); }
    internal bool LinkPreparationOperation(long preparationId, long operationId)
    { requireActive(); return store.LinkPreparationOperation(context.CountryTag, preparationId, operationId, context.Turn); }
    public long RecordWait(BotDecisionInput input, bool noAction = false)
    { requireActive(); return store.TryRecord(context.CountryTag, context.Turn, input, noAction ? BotDecisionChoice.NoAction : BotDecisionChoice.Wait, null); }
}

// Tek sahibi BotTurnLifecycle. İç veri yalnız dar API'lerle değişir; dışarı daima kopya verilir.
internal sealed partial class BotMemoryStore
{
    readonly TurnManager owner;
    internal event Action<string, long, string> PlanUnavailable;
    internal bool HasPlan(string tag, long id) => id != 0 && countries.TryGetValue(tag, out var country) && country.plans.ContainsKey(id);
    internal BotMemoryStore(TurnManager owner) { this.owner = owner; }
    sealed class Country
    {
        internal BotStrategicMemory strategic = new BotStrategicMemory();
        internal BotDiplomaticMemory diplomatic = new BotDiplomaticMemory();
        internal BotPeaceMemory peace = new BotPeaceMemory();
        internal BotStrategicAssessment assessment;
        internal bool strategicDirty = true;
        internal readonly SortedDictionary<long, BotPlanMemory> plans = new SortedDictionary<long, BotPlanMemory>();
        internal readonly LinkedList<BotDecisionRecord> decisions = new LinkedList<BotDecisionRecord>();
        internal readonly SortedDictionary<int, BotDecisionRecord> pendingMovement = new SortedDictionary<int, BotDecisionRecord>();
    }
    readonly SortedDictionary<string, Country> countries = new SortedDictionary<string, Country>(StringComparer.Ordinal);
    readonly SortedDictionary<long, LinkedListNode<BotDecisionRecord>> decisions = new SortedDictionary<long, LinkedListNode<BotDecisionRecord>>();
    readonly Dictionary<int, BotDecisionRecord> movement = new Dictionary<int, BotDecisionRecord>();
    readonly Dictionary<string, HashSet<BotPlanReference>> stackReferences = new Dictionary<string, HashSet<BotPlanReference>>(StringComparer.Ordinal);
    readonly List<WorldPendingMovement> pendingBuffer = new List<WorldPendingMovement>();
    readonly HashSet<int> pendingIds = new HashSet<int>();
    readonly Dictionary<int, GameplayActionOutcome> earlyMovementResults = new Dictionary<int, GameplayActionOutcome>();
    readonly HashSet<int> earlyMovementCancellations = new HashSet<int>();
    long submittingRecord;
    long nextPlanId = 1, nextDecisionId = 1;
    bool attached, enabled = true, persistDecisions = true, diagnosticFailureReported;
    string categoryFilter;
    internal string SessionId { get; private set; } = Guid.NewGuid().ToString("N");

    internal void ConfigureRecording(bool record, bool persist, string category)
    {
        if (category != null && !BotMemoryValidation.Code(category)) throw new ArgumentException("Karar kategori filtresi geçersiz.");
        enabled = record; persistDecisions = persist; categoryFilter = category;
    }
    internal bool ShouldRecord(string category) => enabled && (categoryFilter == null || categoryFilter == category);
    internal void Attach()
    {
        if (attached) return;
        FinanceWorldRevision.ProvinceStateChanged += StackChanged;
        FinanceWorldRevision.ProvinceTerritoryChanged += StackChanged;
        ArmyManager.OnCommandMovementResolved += MovementResolved;
        ArmyManager.OnCommandMovementCancelled += MovementCancelled;
        ArmyManager.OnCommandLandCombatResolved += LandCombatResolved;
        ArmyManager.OnCommandNavalCombatResolved += NavalCombatResolved;
        ArmyManager.OnCommandNavalRetargeted += NavalRetargeted;
        ArmyManager.OnCombatResolved += EscortCombatObserved;
        ArmyManager.OnCombatResolved += JointCombatObserved;
        attached = true;
    }
    internal void Detach()
    {
        if (!attached) return;
        FinanceWorldRevision.ProvinceStateChanged -= StackChanged;
        FinanceWorldRevision.ProvinceTerritoryChanged -= StackChanged;
        ArmyManager.OnCommandMovementResolved -= MovementResolved;
        ArmyManager.OnCommandMovementCancelled -= MovementCancelled;
        ArmyManager.OnCommandLandCombatResolved -= LandCombatResolved;
        ArmyManager.OnCommandNavalCombatResolved -= NavalCombatResolved;
        ArmyManager.OnCommandNavalRetargeted -= NavalRetargeted;
        ArmyManager.OnCombatResolved -= EscortCombatObserved;
        ArmyManager.OnCombatResolved -= JointCombatObserved;
        EndSubmission();
        // Kapalıyken gözlenmeyen birleşme/yeniden doğmayı aynı birlik sayma.
        foreach (var indexed in stackReferences.Values) foreach (var reference in indexed) reference.state = BotReferenceState.Unresolved;
        attached = false;
    }
    internal void Clear()
    {
        Detach(); countries.Clear(); decisions.Clear(); movement.Clear(); landOrders.Clear(); frontOrders.Clear(); navalOrders.Clear(); escortOrders.Clear(); jointOrders.Clear(); stackReferences.Clear();
        pendingBuffer.Clear(); pendingIds.Clear(); nextPlanId = nextDecisionId = 1;
        SessionId = Guid.NewGuid().ToString("N"); diagnosticFailureReported = false;
    }
    Country GetCountry(string tag)
    {
        if (!countries.TryGetValue(tag, out var country))
        {
            if (countries.Count >= BotMemoryLimits.Countries) throw new InvalidOperationException("Bot ülke belleği kapasitesi dolu.");
            countries.Add(tag, country = new Country());
        }
        return country;
    }
    internal IReadOnlyList<BotPlanMemory> ReadPlans(string tag)
    {
        var result = new List<BotPlanMemory>();
        owner.WorldRead.Synchronize();
        if (countries.TryGetValue(tag, out var country))
        {
            var snapshot = new List<BotPlanMemory>(country.plans.Values);
            foreach (var plan in snapshot) ReconcilePlan(owner.WorldRead, tag, plan, owner.CurrentTurn, false);
            foreach (var plan in country.plans.Values) result.Add(plan.Copy());
        }
        return result.AsReadOnly();
    }
    internal IReadOnlyList<BotDecisionRecord> ReadDecisions(string tag)
    {
        var result = new List<BotDecisionRecord>();
        if (countries.TryGetValue(tag, out var country)) foreach (var record in country.decisions) result.Add(record.Copy());
        return result.AsReadOnly();
    }
    internal static bool Terminal(BotPlanStatus status) => (int)status >= (int)BotPlanStatus.Completed;
    List<BotPlanReference> PrepareReferences(string tag, IReadOnlyList<BotPlanReference> references)
    {
        if (references?.Count > BotMemoryLimits.References) throw new ArgumentException("Plan referans sınırı aşıldı.");
        var prepared = new List<BotPlanReference>();
        owner.WorldRead.Synchronize();
        if (references != null) foreach (var reference in references)
        {
            if (!BotMemoryValidation.Reference(reference, tag)) throw new ArgumentException("Plan referansı geçersiz.");
            var copy = reference.Copy(); copy.state = BotReferenceState.Resolved;
            copy.state = owner.WorldRead.ResolveMemoryReference(copy, tag);
            if (copy.state == BotReferenceState.Missing) throw new ArgumentException("Plan hedefi mevcut değil.");
            prepared.Add(copy);
        }
        return prepared;
    }
    internal bool ReplaceReferences(string tag, long id, int turn, IReadOnlyList<BotPlanReference> references)
    {
        if (!countries.TryGetValue(tag, out var country) || !country.plans.TryGetValue(id, out var plan) || Terminal(plan.status)) return false;
        var prepared = PrepareReferences(tag, references);
        Index(plan, false); plan.references = prepared; Index(plan, true); plan.updatedTurn = turn;
        if (plan.preparationTargetCountryTag != null)
        {
            bool supported = false;
            foreach (var reference in prepared) if (reference.kind == BotReferenceKind.Country
                && reference.countryTag == plan.preparationTargetCountryTag) supported = true;
            if (!supported) plan.preparationTargetCountryTag = null;
        }
        country.strategicDirty = true;
        ReconcilePlan(owner.WorldRead, tag, plan, turn, false);
        // Açık yeniden bağlama otomatik stratejik devam değildir; Suspended durumunu tüketici açar.
        return true;
    }
    internal long CreatePlan(string tag, int turn, string category, IReadOnlyList<BotPlanReference> references, long parentId)
    {
        if (!BotMemoryValidation.Code(category) || references?.Count > BotMemoryLimits.References)
            throw new ArgumentException("Plan kategorisi veya referans sınırı geçersiz.");
        var country = GetCountry(tag);
        int active = 0;
        foreach (var existing in country.plans.Values) if (!Terminal(existing.status)) active++;
        if (active >= BotMemoryLimits.OpenPlans || nextPlanId == long.MaxValue) throw new InvalidOperationException("Açık plan kapasitesi dolu.");
        if (parentId != 0 && (!country.plans.TryGetValue(parentId, out var parent) || Terminal(parent.status)))
            throw new ArgumentException("Üst plan aynı ülkenin açık planı olmalıdır.");
        var prepared = PrepareReferences(tag, references);
        var plan = new BotPlanMemory { envelopeVersion = BotMemoryLimits.EnvelopeVersion, id = nextPlanId++, countryTag = tag,
            categoryCode = category, status = BotPlanStatus.Active, createdTurn = turn, updatedTurn = turn,
            parentId = parentId, references = prepared };
        foreach (var copy in prepared)
        {
            if (copy.state != BotReferenceState.Resolved)
            { plan.status = BotPlanStatus.Suspended; plan.reasonCode = copy.state == BotReferenceState.LegallyBlocked ? BotMemoryReason.LegalContext : BotMemoryReason.StackChanged; }
        }
        country.plans.Add(plan.id, plan); Index(plan, true);
        return plan.id;
    }
    internal bool SetStatus(string tag, long id, int turn, BotPlanStatus status, string reason)
    {
        if (!BotMemoryValidation.EnumRange((int)status, 4) || !BotMemoryValidation.Code(reason)) throw new ArgumentException("Plan durum/gerekçe kodu geçersiz.");
        if (!countries.TryGetValue(tag, out var country) || !country.plans.TryGetValue(id, out var plan) || Terminal(plan.status)) return false;
        // Çözülemeyen referansı yalnız durum değiştirerek geçerli saymak yasaktır.
        if (status == BotPlanStatus.Active)
        {
            owner.WorldRead.Synchronize();
            foreach (var reference in plan.references)
            {
                reference.state = owner.WorldRead.ResolveMemoryReference(reference, tag);
                if (reference.state != BotReferenceState.Resolved) return false;
            }
        }
        bool changed = plan.status != status || plan.reasonCode != reason;
        plan.status = status; plan.reasonCode = reason; plan.updatedTurn = turn;
        country.strategicDirty = true;
        if (changed && status != BotPlanStatus.Active && plan.preparation != null) RecordPreparationClosure(plan, turn, reason);
        if (status != BotPlanStatus.Active) PlanUnavailable?.Invoke(tag, id, reason);
        if (Terminal(status))
        {
            if (plan.preparation != null)
            {
                foreach (var child in new List<BotPlanMemory>(country.plans.Values))
                    if (child.parentId == plan.id && !Terminal(child.status) && child.landMovement?.purposeCode == BotDiplomaticTuning.Gather)
                        SetStatus(tag, child.id, turn, BotPlanStatus.Cancelled, "prep_invalid");
                country.diplomatic.nextWarSelectionTurn = (int)Math.Min(int.MaxValue, (long)turn + BotDiplomaticTuning.RetryTurns);
            }
            if (plan.joint != null)
            {
                if (plan.joint.orderId > 0) jointOrders.Remove(plan.joint.orderId);
                plan.joint.orderId = 0; plan.joint.nextId = null; plan.joint.assignmentId = 0;
                if (plan.joint.result == BotResolutionState.Pending) plan.joint.result = BotResolutionState.Unobserved;
                plan.joint.productionDeficit = 0;
                foreach (var child in new List<BotPlanMemory>(country.plans.Values))
                    if (!Terminal(child.status) && (child.parentId == plan.id && child.landMovement != null
                        || child.escort?.originPlanId == plan.id || child.naval?.jointOperationId == plan.id))
                        SetStatus(tag, child.id, turn, BotPlanStatus.Cancelled, "joint_closed");
            }
            if (plan.escort != null)
            {
                if (plan.escort.forceOrderId > 0) escortOrders.Remove(plan.escort.forceOrderId);
                plan.escort.forceOrderId = 0; plan.escort.nextForceId = null; plan.escort.forceOrderIsRoute = false;
                plan.escort.assignmentId = 0; plan.escort.assigned = plan.escort.effective = 0; plan.escort.deficit = plan.escort.required;
                foreach (var child in new List<BotPlanMemory>(country.plans.Values))
                    if (child.naval?.escortMissionId == plan.id && !Terminal(child.status))
                        SetStatus(tag, child.id, turn, BotPlanStatus.Cancelled, "escort_closed");
            }
            // Yalnız Aşama 12'nin kendi alt niyetleri. Accepted oyun emri iptal edilmez.
            if (plan.frontOperation != null) foreach (var child in new List<BotPlanMemory>(country.plans.Values))
                if (child.parentId == plan.id && child.landMovement != null
                    && child.landMovement.purposeCode != BotLandMovementPolicy.Demand && !Terminal(child.status))
                    SetStatus(tag, child.id, turn, BotPlanStatus.Cancelled, "front_closed");
            Index(plan, false); TrimClosed(country);
            // Plan kapanışı mevcut yetkili pending emirlerini silmez.
        }
        return true;
    }
    void Index(BotPlanMemory plan, bool add)
    {
        foreach (var reference in plan.references)
        {
            if (reference.kind != BotReferenceKind.OwnStackLocation) continue;
            if (!stackReferences.TryGetValue(reference.entityId, out var indexed))
            { if (!add) continue; stackReferences.Add(reference.entityId, indexed = new HashSet<BotPlanReference>()); }
            if (add) indexed.Add(reference); else indexed.Remove(reference);
            if (indexed.Count == 0) stackReferences.Remove(reference.entityId);
        }
    }
    void StackChanged(string id)
    {
        if (id != null && stackReferences.TryGetValue(id, out var indexed))
            foreach (var reference in indexed) reference.state = BotReferenceState.Unresolved;
    }
    void TrimClosed(Country country)
    {
        int count = 0; BotPlanMemory oldest = null;
        foreach (var plan in country.plans.Values) if (Terminal(plan.status))
        {
            count++;
            if (oldest == null || plan.updatedTurn < oldest.updatedTurn || (plan.updatedTurn == oldest.updatedTurn && plan.id < oldest.id)) oldest = plan;
        }
        if (count > BotMemoryLimits.ClosedPlans && oldest != null)
        { if (oldest.landMovement?.orderId > 0) landOrders.Remove(oldest.landMovement.orderId);
          if (oldest.frontOperation?.orderId > 0) frontOrders.Remove(oldest.frontOperation.orderId);
          if (oldest.naval?.orderId > 0) navalOrders.Remove(oldest.naval.orderId);
          if (oldest.joint?.orderId > 0) jointOrders.Remove(oldest.joint.orderId);
          if (oldest.escort?.forceOrderId > 0) escortOrders.Remove(oldest.escort.forceOrderId); country.plans.Remove(oldest.id); }
    }

    // Genel uzlaştırma mevcut lifecycle sınırındadır; olay dinleyicileri yalnız ilgili emir/ülkeyi işler.
    IEnumerable<KeyValuePair<string, Country>> SelectedCountries(string tag)
    {
        if (tag == null) { foreach (var item in countries) yield return item; }
        else if (countries.TryGetValue(tag, out var country)) yield return new KeyValuePair<string, Country>(tag, country);
    }
    internal void Reconcile(WorldReadModel world, ArmyManager army, int turn, bool afterLoad = false, string onlyCountry = null)
    {
        world.Synchronize();
        foreach (var item in SelectedCountries(onlyCountry))
        {
            world.GetMemoryCountry(item.Key, out bool exists, out bool active, out bool human);
            if (!exists || !active || human) SuspendStrategy(item.Key);
            var snapshot = new List<BotPlanMemory>(item.Value.plans.Values);
            foreach (var plan in snapshot) ReconcilePlan(world, item.Key, plan, turn, afterLoad);
            ReconcileLandMovement(item.Value, army, item.Key, turn);
            ReconcileFrontOrders(item.Value, army, item.Key);
            ReconcileNavalOrders(item.Value, army, item.Key);
            ReconcileEscortOrders(item.Value, army, item.Key, afterLoad);
            ReconcileJointOrders(item.Value, army, item.Key, afterLoad);
            // Yalnız tanılama bağlantısı: kaybolan emre başarı/iptal uydurulmaz ve replay yapılmaz.
            pendingIds.Clear();
            if (army != null && item.Value.pendingMovement.Count > 0)
            {
                army.CopyPendingMovementForWorldRead(item.Key, pendingBuffer);
                foreach (var pending in pendingBuffer) pendingIds.Add(pending.OrderId);
            }
            List<BotDecisionRecord> absent = null;
            if (army != null) foreach (var record in item.Value.pendingMovement.Values)
                if (!pendingIds.Contains(record.movementOrderId))
                { if (absent == null) absent = new List<BotDecisionRecord>(); absent.Add(record); }
            if (absent != null) foreach (var record in absent)
                Resolve(record, BotResolutionState.Unobserved, ActionFailure.None, BotMemoryReason.CommandUnobserved, turn);
        }
        pendingBuffer.Clear(); pendingIds.Clear();
        if (owner != null && owner.isActiveAndEnabled) Attach();
    }

    void ReconcilePlan(WorldReadModel world, string tag, BotPlanMemory plan, int turn, bool afterLoad)
    {
        if (Terminal(plan.status)) return;
        world.GetMemoryCountry(tag, out bool exists, out bool active, out bool human);
        if (!exists || !active)
        { SetStatus(tag, plan.id, turn, BotPlanStatus.Invalidated, exists ? BotMemoryReason.OwnerEliminated : BotMemoryReason.OwnerMissing); return; }
        if (human) SetStatus(tag, plan.id, turn, BotPlanStatus.Suspended, BotMemoryReason.OwnerHuman);
        foreach (var reference in plan.references)
        {
            if (afterLoad && reference.kind == BotReferenceKind.OwnStackLocation) reference.state = BotReferenceState.Unresolved;
            reference.state = world.ResolveMemoryReference(reference, tag);
            if (reference.state == BotReferenceState.Missing)
            { SetStatus(tag, plan.id, turn, BotPlanStatus.Invalidated, BotMemoryReason.ReferenceMissing); return; }
            if (plan.frontOperation != null && reference.kind == BotReferenceKind.Relationship
                && reference.relationship == BotRelationshipRequirement.War && reference.state == BotReferenceState.LegallyBlocked)
            {
                plan.frontOperation.reasonCode = "front_closed";
                TryRecord(tag, turn, new BotDecisionInput { CategoryCode = BotFrontPolicy.Category, ActionCode = "front_operation",
                    ReasonCode = "front_closed", PlanId = plan.id, FrontOperation = plan.frontOperation }, BotDecisionChoice.NoAction, null);
                SetStatus(tag, plan.id, turn, BotPlanStatus.Cancelled, "front_closed"); return;
            }
            if (reference.state != BotReferenceState.Resolved)
                SetStatus(tag, plan.id, turn, BotPlanStatus.Suspended,
                    reference.state == BotReferenceState.LegallyBlocked ? BotMemoryReason.LegalContext
                    : afterLoad ? BotMemoryReason.LoadStack : BotMemoryReason.StackChanged);
        }
    }
    internal bool CanSubmitForPlan(string tag, long id, int turn)
    {
        if (id == 0) return true;
        if (!countries.TryGetValue(tag, out var country) || !country.plans.TryGetValue(id, out var plan)) return false;
        owner.WorldRead.Synchronize(); ReconcilePlan(owner.WorldRead, tag, plan, turn, false);
        return plan.status == BotPlanStatus.Active;
    }

    internal long TryRecord(string tag, int turn, BotDecisionInput input, BotDecisionChoice choice, GameplayActionCost? cost, GameplayActionRequest request = null)
    {
        if (input == null || !ShouldRecord(input.CategoryCode)) return 0;
        try
        {
            BotMemoryValidation.RequireInput(input);
            var country = GetCountry(tag);
            if (input.PlanId != 0 && !country.plans.ContainsKey(input.PlanId))
                throw new ArgumentException("Kararın ilişkili planı aynı ülkeye ait olmalıdır.");
            if (nextDecisionId == long.MaxValue) throw new InvalidOperationException("Karar kimliği sınırı dolu.");
            var record = new BotDecisionRecord { id = nextDecisionId++, countryTag = tag, turn = turn, planId = input.PlanId,
                categoryCode = input.CategoryCode, actionCode = input.ActionCode, reasonCode = input.ReasonCode,
                sourceId = input.SourceId, targetId = input.TargetId, choice = choice, expectedOutcomeCode = input.ExpectedOutcomeCode,
                hasExpectedValue = input.ExpectedValue.HasValue, expectedValue = input.ExpectedValue ?? 0,
                hasEvaluatedCost = cost.HasValue, immediateMoney = cost?.Money ?? 0, movementPoints = cost?.MovementPoints ?? 0,
                diplomacyPoints = cost?.DiplomacyPoints ?? 0, counterpartyMoney = cost?.CounterpartyMoney ?? 0, counterparty = cost?.Counterparty,
                strategic = input.Strategic?.Copy(),
                production = input.Production?.Copy(),
                defense = input.Defense?.Copy(),
                landMovement = input.LandMovement?.Copy(),
                landAttack = input.LandAttack?.Copy(),
                frontOperation = input.FrontOperation?.Copy(),
                naval = input.Naval?.Copy(),
                escort = input.Escort?.Copy(),
                joint = input.Joint?.Copy(),
                development = input.Development?.Copy(),
                diplomatic = input.Diplomatic?.Copy(),
                peace = input.Peace?.Copy(),
                alternatives = new List<BotDecisionAlternative>() };
            DescribeCommand(record, request);
            if (input.Alternatives != null) for (int i = 0; i < Math.Min(input.Alternatives.Count, BotMemoryLimits.Alternatives); i++)
            {
                if (!BotMemoryValidation.Alternative(input.Alternatives[i])) throw new ArgumentException("Karar alternatifi geçersiz.");
                record.alternatives.Add(input.Alternatives[i].Copy());
            }
            if (!BotMemoryValidation.Decision(record, turn)) throw new ArgumentException("Karar maliyeti veya kimlikleri geçersiz.");
            AddRecord(country, record);
            return record.id;
        }
        catch (Exception exception) { ReportDiagnosticFailure(exception); return 0; }
    }
    static void DescribeCommand(BotDecisionRecord record, GameplayActionRequest request)
    {
        switch (request)
        {
            case ArmyActionRequest army:
                record.commandCode = "army." + army.Kind; record.sourceId = army.SourceId; record.targetId = army.TargetId; break;
            case ArmyRouteActionRequest route:
                record.commandCode = "army.route";
                var path = route.Path;
                if (path != null && path.Count > 0)
                { record.sourceId = path[0]; record.targetId = path[path.Count - 1]; }
                break;
            case RecruitmentActionRequest recruit:
                record.commandCode = recruit.Ship ? "recruitment.ship" : "recruitment.land";
                record.sourceId = recruit.ProvinceId; record.targetId = recruit.LaunchSeaId; break;
            case BuildingActionRequest building:
                record.commandCode = "building." + building.Building; record.targetId = building.ProvinceId; break;
            case DisbandActionRequest disband:
                record.commandCode = "army.disband"; record.sourceId = disband.ProvinceId; break;
            case InvestmentActionRequest investment: record.commandCode = "investment." + investment.Kind; break;
            case DiplomaticActionRequest diplomacy:
                record.commandCode = "diplomacy." + diplomacy.Kind; record.targetId = diplomacy.Target; break;
            case PeaceActionRequest peace:
                record.commandCode = "diplomacy.peace";
                var terms = peace.GetTerms();
                if (terms != null) record.targetId = terms.firstTag == record.countryTag ? terms.secondTag : terms.firstTag;
                break;
        }
    }
    void AddRecord(Country country, BotDecisionRecord record)
    {
        decisions.Add(record.id, country.decisions.AddLast(record));
        if (record.movementOrderId > 0 && record.resolution == BotResolutionState.Pending)
        { movement.Add(record.movementOrderId, record); country.pendingMovement.Add(record.movementOrderId, record); }
        while (country.decisions.Count > BotMemoryLimits.DecisionsPerCountry) RemoveRecord(country.decisions.First);
        while (decisions.Count > BotMemoryLimits.DecisionsPerSession)
        {
            LinkedListNode<BotDecisionRecord> oldest = null;
            foreach (var pair in decisions) { oldest = pair.Value; break; }
            RemoveRecord(oldest);
        }
    }
    void RemoveRecord(LinkedListNode<BotDecisionRecord> node)
    {
        var record = node.Value; decisions.Remove(record.id);
        if (record.movementOrderId > 0)
        { movement.Remove(record.movementOrderId); countries[record.countryTag].pendingMovement.Remove(record.movementOrderId); }
        node.List.Remove(node);
    }
    internal void TrySubmission(long id, GameplayActionOutcome outcome, bool preserveOuterSubmission = false)
    {
        if (id == 0) return;
        try
        {
            if (!decisions.TryGetValue(id, out var node)) return;
            var record = node.Value;
            if (record.submission != BotSubmissionState.NotSubmitted) return;
            record.failure = outcome.Validation?.Failure ?? ActionFailure.None;
            if (outcome.Validation != null)
            {
                var cost = outcome.Validation.Cost;
                record.hasEvaluatedCost = true; record.immediateMoney = cost.Money; record.movementPoints = cost.MovementPoints;
                record.diplomacyPoints = cost.DiplomacyPoints; record.counterpartyMoney = cost.CounterpartyMoney; record.counterparty = cost.Counterparty;
            }
            record.submission = outcome.Kind == ActionOutcomeKind.Queued ? BotSubmissionState.Accepted
                : outcome.Kind == ActionOutcomeKind.Applied ? BotSubmissionState.Applied : BotSubmissionState.Rejected;
            record.resolution = outcome.Kind == ActionOutcomeKind.Queued ? BotResolutionState.Pending
                : outcome.Kind == ActionOutcomeKind.Applied ? BotResolutionState.Applied : BotResolutionState.None;
            if (outcome.Kind == ActionOutcomeKind.Applied) record.resolvedTurn = record.turn;
            record.correlation = outcome.Kind == ActionOutcomeKind.Queued ? BotCommandCorrelation.Unavailable : BotCommandCorrelation.None;
            if (outcome.OrderId.HasValue && outcome.Kind == ActionOutcomeKind.Queued)
            {
                record.movementOrderId = outcome.OrderId.Value; record.correlation = BotCommandCorrelation.MovementOrder;
                movement.Add(record.movementOrderId, record); countries[record.countryTag].pendingMovement.Add(record.movementOrderId, record);
                if (earlyMovementCancellations.Contains(record.movementOrderId)) MovementCancelled(record.movementOrderId);
                else if (earlyMovementResults.TryGetValue(record.movementOrderId, out var early)) MovementResolved(early);
            }
        }
        catch (Exception exception) { ReportDiagnosticFailure(exception); }
        finally { if (!preserveOuterSubmission) EndSubmission(); }
    }
    internal void BeginSubmission(long id) { EndSubmission(); submittingRecord = id; }
    void EndSubmission() { submittingRecord = 0; earlyMovementResults.Clear(); earlyMovementCancellations.Clear(); }
    internal void TrySubmissionException(long id)
    {
        if (id != 0 && decisions.TryGetValue(id, out var node))
        { node.Value.submission = BotSubmissionState.Unknown; node.Value.failureCode = BotMemoryReason.CommandException; }
        EndSubmission();
    }
    void LandCombatResolved(int orderId, ArmyManager.CombatReport report)
    {
        try
        {
            FrontCombatResolved(orderId, report);
            if (report == null || !movement.TryGetValue(orderId, out var record) || record.landAttack == null
                || record.resolution != BotResolutionState.Pending || record.countryTag != report.attackerTag
                || record.sourceId != report.fromId || record.targetId != report.toId) return;
            var data = record.landAttack;
            data.hasActualOutcome = true; data.actualVictory = report.attackerWon;
            data.actualAttackerLosses += report.attackerLosses;
            data.actualDefenderLosses = (int)Math.Min(int.MaxValue, (long)data.actualDefenderLosses + report.defenderLosses);
            data.actualSurvivors = report.attackerSurvivors; data.actualController = report.controllerAfter;
        }
        catch (Exception exception) { ReportDiagnosticFailure(exception); }
    }
    void MovementResolved(GameplayActionOutcome outcome)
    {
        try
        {
            LandMovementResolved(outcome);
            NavalMovementResolved(outcome);
            if (outcome.OrderId.HasValue && outcome.Kind != ActionOutcomeKind.Queued)
                CompleteJointOrder(outcome.OrderId.Value, outcome.Kind == ActionOutcomeKind.Applied ? BotResolutionState.Applied : BotResolutionState.Failed);
            if (outcome.OrderId.HasValue && outcome.Kind == ActionOutcomeKind.Queued) AdvanceEscortRoute(outcome.OrderId.Value);
            if (outcome.OrderId.HasValue && outcome.Kind != ActionOutcomeKind.Queued)
                CompleteEscortOrder(outcome.OrderId.Value, outcome.Kind == ActionOutcomeKind.Applied ? BotResolutionState.Applied : BotResolutionState.Failed);
            FrontAttackResolved(outcome);
            if (!outcome.OrderId.HasValue) return;
            if (!movement.TryGetValue(outcome.OrderId.Value, out var record))
            {
                // Kabul callback'i dönüş kimliğinden önce çözüm bildirirse yalnız bu çağrı boyunca tut.
                if (submittingRecord != 0 && earlyMovementResults.Count < BotMemoryLimits.DecisionsPerCountry)
                    earlyMovementResults[outcome.OrderId.Value] = outcome;
                return;
            }
            if (outcome.Kind == ActionOutcomeKind.Queued) return; // Ara rota adımı, nihai başarı değildir.
            Resolve(record, outcome.Kind == ActionOutcomeKind.Applied ? BotResolutionState.Applied : BotResolutionState.Failed,
                outcome.Validation?.Failure ?? ActionFailure.None, null, TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : record.turn);
        }
        catch (Exception exception) { ReportDiagnosticFailure(exception); }
    }
    void MovementCancelled(int id)
    {
        try
        {
            LandMovementCancelled(id);
            CompleteNavalOrder(id, BotResolutionState.Cancelled);
            CompleteEscortOrder(id, BotResolutionState.Cancelled);
            CompleteJointOrder(id, BotResolutionState.Cancelled);
            CompleteFrontOrder(id, BotResolutionState.Cancelled);
            if (movement.TryGetValue(id, out var record)) Resolve(record, BotResolutionState.Cancelled, ActionFailure.None,
                "movement_cancelled", TurnManager.Instance != null ? TurnManager.Instance.CurrentTurn : record.turn);
            else if (submittingRecord != 0 && earlyMovementCancellations.Count < BotMemoryLimits.DecisionsPerCountry)
                earlyMovementCancellations.Add(id);
        }
        catch (Exception exception) { ReportDiagnosticFailure(exception); }
    }
    void Resolve(BotDecisionRecord record, BotResolutionState state, ActionFailure failure, string code, int turn)
    {
        if (record.resolution != BotResolutionState.Pending) return;
        record.resolution = state; record.failure = failure; record.failureCode = code; record.resolvedTurn = turn;
        movement.Remove(record.movementOrderId); // Yinelenen nihai olay artık kayda ulaşmaz.
        countries[record.countryTag].pendingMovement.Remove(record.movementOrderId);
    }
    void ReportDiagnosticFailure(Exception exception)
    {
        if (diagnosticFailureReported) return;
        diagnosticFailureReported = true;
        Debug.LogWarning("[BotMemory] Karar tanılaması kaydedilemedi; oyun komutu tekrar çalıştırılmadı. " + exception.Message);
    }
    internal BotMemorySaveState Export()
    {
        var saved = new BotMemorySaveState { sessionId = SessionId, nextPlanId = nextPlanId, nextDecisionId = nextDecisionId,
            countries = new List<BotCountryMemoryState>() };
        foreach (var item in countries)
        {
            var country = new BotCountryMemoryState { countryTag = item.Key, plans = new List<BotPlanMemory>(), decisions = new List<BotDecisionRecord>() };
            country.strategic = item.Value.strategic.Copy();
            country.diplomatic = item.Value.diplomatic.Copy();
            country.peace = item.Value.peace.Copy();
            foreach (var plan in item.Value.plans.Values) country.plans.Add(plan.Copy());
            if (persistDecisions) foreach (var record in item.Value.decisions) country.decisions.Add(record.Copy());
            saved.countries.Add(country);
        }
        return saved;
    }
    internal void Restore(BotMemorySaveState saved)
    {
        Clear();
        if (saved == null) return;
        SessionId = saved.sessionId; nextPlanId = saved.nextPlanId; nextDecisionId = saved.nextDecisionId;
        foreach (var entry in saved.countries)
        {
            var country = GetCountry(entry.countryTag);
            country.strategic = entry.strategic?.Copy() ?? new BotStrategicMemory();
            country.diplomatic = entry.diplomatic?.Copy() ?? new BotDiplomaticMemory();
            country.peace = entry.peace?.Copy() ?? new BotPeaceMemory();
            foreach (var plan in entry.plans)
            { var copy = plan.Copy(); copy.envelopeVersion = BotMemoryLimits.EnvelopeVersion; country.plans.Add(copy.id, copy); if (!Terminal(copy.status)) Index(copy, true);
              if (copy.landMovement?.stepStatus == BotLandStepStatus.Pending) landOrders[copy.landMovement.orderId] = copy;
              if (copy.frontOperation?.orderId > 0) frontOrders[copy.frontOperation.orderId] = copy;
              if (copy.naval?.orderId > 0) navalOrders[copy.naval.orderId] = copy;
              if (copy.joint?.orderId > 0) jointOrders[copy.joint.orderId] = copy;
              if (copy.escort?.forceOrderId > 0) escortOrders[copy.escort.forceOrderId] = copy; }
            if (entry.decisions != null) foreach (var record in entry.decisions) AddRecord(country, record.Copy());
        }
    }
}
