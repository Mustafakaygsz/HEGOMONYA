using System;
using System.Collections.Generic;

// Facade yalnız etkin ülke/faz bağlamında kullanılabilir; dışarıda ledger koleksiyonu yoktur.
public sealed class BotCountryCommitments
{
    readonly BotCommitmentLedger ledger;
    readonly BotCountryTurnContext context;
    readonly Action requireActive;
    internal BotCountryCommitments(BotCommitmentLedger ledger, BotCountryTurnContext context, Action requireActive)
    { this.ledger = ledger; this.context = context; this.requireActive = requireActive; }
    public BotCommitmentKey CreateIdentity() { requireActive(); return ledger.CreateIdentity(context); }
    public BotPlanningAvailability InspectAvailability() { requireActive(); return ledger.Availability(context.CountryTag); }
    public BotCommitmentResult InspectForce(BotForceRequirement scope, out int available)
    { requireActive(); return ledger.ForceAvailability(context.CountryTag, scope, out available); }
    internal BotCommitmentResult InspectProvinceForce(BotForceRequirement scope, out int available, out int assigned)
    { requireActive(); return ledger.ProvinceDefenseAvailability(context.CountryTag, scope, out available, out assigned); }
    internal BotCommitmentResult UpdateProvinceProtection(string id, BotForceRequirement scope)
    { requireActive(); return ledger.ReplaceProvinceProtection(context.CountryTag, id, scope); }
    internal BotCommitmentResult InspectNavalForce(BotForceRequirement scope, out int available)
    { requireActive(); return ledger.NavalDefenseAvailability(context.CountryTag, scope, out available); }
    internal BotCommitmentResult UpdateNavalProtection(BotForceRequirement scope)
    { requireActive(); return ledger.ReplaceNavalProtection(context.CountryTag, scope); }
    internal void ReleaseNavalProtections(ISet<string> retained)
    { requireActive(); ledger.ReleaseNavalProtections(context.CountryTag, retained); }
    public BotCommitmentResult Acquire(BotCommitmentKey key, BotCommitmentRequest request)
    { requireActive(); return ledger.Acquire(context, key, request); }
    public BotCommitmentResult Replace(BotCommitmentKey key, BotCommitmentRequest request)
    { requireActive(); return ledger.Replace(context, key, request); }
    public BotCommitmentResult Inspect(BotCommitmentKey key)
    { requireActive(); return ledger.Inspect(context, key); }
    public BotCommitmentResult Release(BotCommitmentKey key)
    { requireActive(); return ledger.Release(context, key); }
    public GameplayActionOutcome Execute(BotCommitmentKey key, GameplayActionRequest request, GameplayActionCost expectedCost,
        BotCommitmentRejectionPolicy rejectionPolicy = BotCommitmentRejectionPolicy.Release, BotDecisionInput decision = null)
    { requireActive(); return ledger.Execute(context, key, request, expectedCost, rejectionPolicy, decision); }
}

// Tek sahibi mevcut BotTurnLifecycle. Kaynak bakiyesi, emir kuyruğu veya yenilenme sahibi değildir.
internal sealed partial class BotCommitmentLedger
{
    readonly TurnManager owner;
    readonly BotMemoryStore memory;
    readonly Dictionary<long, BotCommitmentEntry> entries = new Dictionary<long, BotCommitmentEntry>();
    readonly SortedDictionary<string, SortedDictionary<long, BotCommitmentEntry>> countries
        = new SortedDictionary<string, SortedDictionary<long, BotCommitmentEntry>>(StringComparer.Ordinal);
    readonly Dictionary<(string, long), HashSet<long>> plans = new Dictionary<(string, long), HashSet<long>>();
    readonly Dictionary<string, HashSet<long>> locations = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
    readonly Dictionary<(string, string, bool), HashSet<long>> assignments = new Dictionary<(string, string, bool), HashSet<long>>();
    readonly Dictionary<int, long> orders = new Dictionary<int, long>();
    readonly Dictionary<long, BotCountryTurnContext> issued = new Dictionary<long, BotCountryTurnContext>();
    readonly HashSet<long> changedForces = new HashSet<long>();
    readonly List<WorldPendingMovement> pendingBuffer = new List<WorldPendingMovement>();
    readonly HashSet<int> pendingIds = new HashSet<int>();
    long nextId = 1;
    bool attached, executing;
    internal bool IsExecuting => executing;
    internal long AvailabilityVersion { get; private set; }

    internal BotCommitmentLedger(TurnManager owner, BotMemoryStore memory)
    { this.owner = owner; this.memory = memory; memory.PlanUnavailable += ReleasePlan; }
    static bool Counts(BotCommitmentEntry entry) => entry.status == BotCommitmentStatus.Held || entry.status == BotCommitmentStatus.Executing;
    static bool Terminal(BotCommitmentEntry entry) => (int)entry.status >= (int)BotCommitmentStatus.Released;
    static int CompareCommitments(BotCommitmentEntry a, BotCommitmentEntry b)
    {
        int order = b.request.priority.CompareTo(a.request.priority);
        if (order == 0) order = b.request.kind.CompareTo(a.request.kind);
        return order != 0 ? order : a.id.CompareTo(b.id);
    }
    List<BotCommitmentEntry> Allocations(string tag, long excluding)
    {
        var result = new List<BotCommitmentEntry>();
        if (countries.TryGetValue(tag, out var country)) foreach (var entry in country.Values)
            if (entry.id != excluding && Counts(entry)) result.Add(entry);
        result.Sort(CompareCommitments); return result;
    }
    static BotCommitmentResult Fail(BotCommitmentFailure failure, string code) => new BotCommitmentResult(failure, code);
    static BotCommitmentResult Ok(BotCommitmentEntry entry) => new BotCommitmentResult(BotCommitmentFailure.None, entry.reasonCode, entry);

    internal void Attach()
    {
        if (attached) return;
        FinanceWorldRevision.ProvinceStateChanged += StackChanged;
        FinanceWorldRevision.ProvinceTerritoryChanged += StackChanged;
        EconomyManager.OnTreasuryChanged += TreasuryChanged;
        CountryActionPoints.Changed += PointsChanged;
        ArmyManager.OnCommandMovementResolved += MovementResolved;
        ArmyManager.OnCommandMovementCancelled += MovementCancelled;
        attached = true;
    }
    internal void Detach()
    {
        ClearProvinceProtections();
        if (!attached) return;
        FinanceWorldRevision.ProvinceStateChanged -= StackChanged;
        FinanceWorldRevision.ProvinceTerritoryChanged -= StackChanged;
        EconomyManager.OnTreasuryChanged -= TreasuryChanged;
        CountryActionPoints.Changed -= PointsChanged;
        ArmyManager.OnCommandMovementResolved -= MovementResolved;
        ArmyManager.OnCommandMovementCancelled -= MovementCancelled;
        foreach (var indexed in locations.Values) foreach (long id in indexed) changedForces.Add(id);
        issued.Clear(); attached = false;
    }
    internal void Clear()
    {
        AvailabilityVersion++;
        Detach(); entries.Clear(); countries.Clear(); plans.Clear(); locations.Clear(); assignments.Clear(); orders.Clear();
        changedForces.Clear(); dirtyCountries.Clear(); pendingBuffer.Clear(); pendingIds.Clear();
        earlyResults.Clear(); earlyCancellations.Clear(); issued.Clear(); nextId = 1;
    }
    readonly HashSet<string> dirtyCountries = new HashSet<string>(StringComparer.Ordinal);
    void TreasuryChanged(string tag, float unused) => PointsChanged(tag);
    void PointsChanged(string tag) { if (tag != null && countries.ContainsKey(tag)) dirtyCountries.Add(tag); }
    void StackChanged(string province)
    {
        InvalidateProvinceProtection(province);
        if (province == null || !locations.TryGetValue(province, out var indexed)) return;
        foreach (long id in indexed) { changedForces.Add(id); dirtyCountries.Add(entries[id].countryTag); }
    }

    internal BotCommitmentKey CreateIdentity(BotCountryTurnContext context)
    {
        if (!BotMemoryValidation.Identity(context.PhaseId)) throw new InvalidOperationException("Taahhüt sahibinin faz kimliği geçersiz.");
        if (issued.Count >= BotCommitmentLimits.IssuedPerPhase || nextId == long.MaxValue)
            throw new InvalidOperationException("Faz taahhüt kimliği kapasitesi dolu.");
        long id = nextId++; issued.Add(id, context);
        return new BotCommitmentKey(memory.SessionId, id);
    }
    bool Identity(BotCommitmentKey key) => key.SessionId == memory.SessionId && key.Id > 0;
    bool Owns(BotCountryTurnContext context, BotCommitmentEntry entry)
        => entry.countryTag == context.CountryTag && (entry.request.planId != 0
            || (entry.phaseId == context.PhaseId && entry.createdTurn == context.Turn));
    BotCommitmentResult Find(BotCountryTurnContext context, BotCommitmentKey key, out BotCommitmentEntry entry)
    {
        entry = null;
        if (!Identity(key) || !entries.TryGetValue(key.Id, out entry)) return Fail(BotCommitmentFailure.InvalidIdentity, "commitment_identity_invalid");
        return Owns(context, entry) ? Ok(entry) : Fail(BotCommitmentFailure.InvalidOwner, "commitment_owner_invalid");
    }
    bool CountryValid(string tag)
    {
        var manager = CountryManager.Instance;
        return BotMemoryValidation.Identity(tag) && manager != null && owner.economyManager != null && manager.countries != null
            && manager.countries.TryGetValue(tag, out var country) && country != null
            && manager.PlayerTag != tag && owner.economyManager.GetOwnedProvinceCount(tag) > 0;
    }
    BotCommitmentResult Validate(string tag, BotCommitmentRequest request)
    {
        if (!BotCommitmentValidation.Request(request)) return Fail(BotCommitmentFailure.InvalidRequest, "commitment_request_invalid");
        if (!CountryValid(tag) || (request.planId != 0 && !memory.CanSubmitForPlan(tag, request.planId, owner.CurrentTurn)))
            return Fail(BotCommitmentFailure.InvalidOwner, "commitment_owner_invalid");
        return new BotCommitmentResult(BotCommitmentFailure.None, "commitment_valid");
    }
    internal BotCommitmentResult Acquire(BotCountryTurnContext context, BotCommitmentKey key, BotCommitmentRequest requested)
    {
        if (!Identity(key)) return Fail(BotCommitmentFailure.InvalidIdentity, "commitment_identity_invalid");
        if (!issued.TryGetValue(key.Id, out var issuingContext)) return Fail(BotCommitmentFailure.Duplicate, "commitment_identity_consumed");
        if (!ReferenceEquals(issuingContext, context)) return Fail(BotCommitmentFailure.InvalidOwner, "commitment_owner_invalid");
        var request = requested?.Copy(); var validation = Validate(context.CountryTag, request);
        ReconcileCountry(context.CountryTag);
        if (validation.Success && (entries.Count >= BotCommitmentLimits.SessionEntries
            || (!countries.ContainsKey(context.CountryTag) && countries.Count >= BotMemoryLimits.Countries)
            || (countries.TryGetValue(context.CountryTag, out var existing) && existing.Count >= BotCommitmentLimits.PerCountry)))
            validation = Fail(BotCommitmentFailure.Capacity, "commitment_capacity");
        if (validation.Success) validation = Fits(context.CountryTag, request, 0, key.Id);
        if (!validation.Success) { Record(context.CountryTag, request?.planId ?? 0, "commitment_rejected", validation.ReasonCode); return validation; }
        var entry = new BotCommitmentEntry { id = key.Id, countryTag = context.CountryTag, phaseId = context.PhaseId,
            createdTurn = context.Turn, updatedTurn = context.Turn, allocationTurn = context.Turn, status = BotCommitmentStatus.Held,
            request = request, reasonCode = "commitment_acquired" };
        Add(entry); issued.Remove(key.Id); Record(entry, entry.reasonCode); return Ok(entry);
    }
    internal BotCommitmentResult Replace(BotCountryTurnContext context, BotCommitmentKey key, BotCommitmentRequest requested)
    {
        ReconcileCountry(context.CountryTag);
        var found = Find(context, key, out var entry); if (!found.Success) return found;
        if (entry.status != BotCommitmentStatus.Held) return Fail(BotCommitmentFailure.Stale, "commitment_not_held");
        if (!BotMemoryValidation.Identity(context.PhaseId)) return Fail(BotCommitmentFailure.InvalidRequest, "commitment_phase_invalid");
        var request = requested?.Copy(); var validation = Validate(context.CountryTag, request);
        if (validation.Success && (request.planId != entry.request.planId || request.kind != entry.request.kind))
            validation = Fail(BotCommitmentFailure.InvalidOwner, "commitment_owner_immutable");
        if (validation.Success) validation = Fits(context.CountryTag, request, entry.id, entry.id);
        if (!validation.Success) { Record(entry, validation.ReasonCode); return validation; }
        if (entry.status != BotCommitmentStatus.Held) return Fail(BotCommitmentFailure.Stale, "commitment_not_held");
        Index(entry, false); entry.request = request; Index(entry, true);
        entry.updatedTurn = entry.allocationTurn = context.Turn; entry.phaseId = context.PhaseId; entry.reasonCode = "commitment_resized";
        Record(entry, entry.reasonCode); return Ok(entry);
    }
    internal BotCommitmentResult Inspect(BotCountryTurnContext context, BotCommitmentKey key)
    { ReconcileCountry(context.CountryTag); return Find(context, key, out _); }
    internal BotCommitmentResult Release(BotCountryTurnContext context, BotCommitmentKey key)
    {
        var found = Find(context, key, out var entry); if (!found.Success) return found;
        if (entry.status == BotCommitmentStatus.Executing) return Fail(BotCommitmentFailure.Busy, "commitment_executing");
        if (entry.status == BotCommitmentStatus.Accepted) return Fail(BotCommitmentFailure.Busy, "commitment_authoritative_order");
        if (!Terminal(entry)) Finish(entry, BotCommitmentStatus.Released, "commitment_released");
        return Ok(entry);
    }
    internal BotPlanningAvailability Availability(string tag)
    { ReconcileCountry(tag); return Available(tag, 0); }
    BotPlanningAvailability Available(string tag, long excluding)
    {
        if (!CountryValid(tag) || owner.economyManager != EconomyManager.Instance || CountryActionPoints.Current == null)
            return new BotPlanningAvailability(BotCommitmentFailure.InvalidOwner, "commitment_owner_invalid");
        var points = CountryActionPoints.Current.GetView(tag);
        double money = owner.economyManager.GetTreasuryExact(tag);
        if (!EconomyRules.IsFinite(money) || money < 0 || float.IsNaN(points.HP) || float.IsInfinity(points.HP)
            || points.HP < 0 || points.HP > 25 || float.IsNaN(points.DP) || float.IsInfinity(points.DP) || points.DP < 0 || points.DP > 18
            || ActionPointRules.OneDecimal(points.HP) != points.HP || ActionPointRules.OneDecimal(points.DP) != points.DP)
            return new BotPlanningAvailability(BotCommitmentFailure.Stale, "commitment_authoritative_amount_invalid");
        int hp = BotCommitmentValidation.Tenths(points.HP), dp = BotCommitmentValidation.Tenths(points.DP);
        double reservedMoney = 0, protectedMoney = 0, actionMoney = 0;
        foreach (var entry in Allocations(tag, excluding))
        {
            reservedMoney += entry.request.money;
            if (entry.request.kind == BotCommitmentKind.Protection) protectedMoney += entry.request.money;
            else actionMoney += entry.request.money;
            hp -= BotCommitmentValidation.Tenths(entry.request.movementPoints); dp -= BotCommitmentValidation.Tenths(entry.request.diplomacyPoints);
        }
        money -= reservedMoney;
        if (!EconomyRules.IsFinite(money) || money < 0 || hp < 0 || dp < 0)
            return new BotPlanningAvailability(BotCommitmentFailure.Stale, "commitment_totals_inconsistent", money, hp / 10f, dp / 10f);
        return new BotPlanningAvailability(BotCommitmentFailure.None, "commitment_available", money, hp / 10f, dp / 10f, protectedMoney, actionMoney);
    }
    bool ReadForce(string tag, BotForceRequirement force, out int capacity)
    {
        capacity = 0;
        var army = owner.armyManager; var province = owner.economyManager?.mapManager?.GetProvince(force.provinceId);
        if (army == null || army != ArmyManager.Instance || province == null || province.IsSea != force.atSea
            || (!province.IsLand && !province.IsSea)) return false;
        bool found = false;
        if (force.atSea)
        {
            foreach (var stack in army.GetSeaTroopStacks(force.provinceId)) if (stack.OwnerTag == tag)
            {
                if (stack.Tier != force.tier || stack.ExperienceTier != force.experienceTier || stack.IsTransport != force.transport) continue;
                found = true;
            }
        }
        else foreach (var stack in army.GetLandTroopStacks(force.provinceId)) if (stack.OwnerTag == tag)
        {
            if (stack.Tier != force.tier || stack.ExperienceTier != force.experienceTier || force.transport) continue;
            found = true;
        }
        if (!found) return false;
        // Bu miktar mevcut pending/stationary kilitlerini zaten dışlar.
        capacity = army.GetAvailableTroopsForProfile(force.provinceId, tag, force.tier, force.experienceTier, force.transport); return true;
    }
    internal BotCommitmentResult ForceAvailability(string tag, BotForceRequirement force, out int available)
    {
        available = 0; ReconcileCountry(tag);
        if (force == null || !BotMemoryValidation.Identity(force.provinceId)) return Fail(BotCommitmentFailure.InvalidRequest, "commitment_force_invalid");
        if (!ReadForce(tag, force, out int capacity)) return Fail(BotCommitmentFailure.MissingEntity, "commitment_force_missing");
        long used = UsedForce(tag, force, 0); long free = (long)capacity - used;
        if (free < 0) return Fail(BotCommitmentFailure.Stale, "commitment_force_inconsistent");
        available = (int)free; return new BotCommitmentResult(BotCommitmentFailure.None, "commitment_available");
    }
    long UsedForce(string tag, BotForceRequirement force, long excluding)
    {
        long result = 0;
        if (assignments.TryGetValue((tag, force.provinceId, force.atSea), out var indexed)) foreach (long id in indexed)
        {
            var entry = entries[id]; if (id == excluding || entry.countryTag != tag || !Counts(entry)) continue;
            foreach (var component in entry.request.forces)
                if (component.provinceId == force.provinceId && component.atSea == force.atSea
                    && component.tier == force.tier && component.experienceTier == force.experienceTier && component.transport == force.transport) result += component.quantity;
        }
        return result + ProvinceProtectedForce(tag, force);
    }
    BotCommitmentResult Fits(string tag, BotCommitmentRequest request, long excluding, long proposedId = long.MaxValue)
    {
        var available = Available(tag, excluding);
        if (available.Failure != BotCommitmentFailure.None) return Fail(available.Failure, available.ReasonCode);
        if (available.Money < request.money || BotCommitmentValidation.Tenths(available.MovementPoints) < BotCommitmentValidation.Tenths(request.movementPoints)
            || BotCommitmentValidation.Tenths(available.DiplomacyPoints) < BotCommitmentValidation.Tenths(request.diplomacyPoints))
            return Fail(BotCommitmentFailure.InsufficientResources, "commitment_resources_insufficient");
        // Double toplama sırası okuma ve uzlaştırmayla aynıdır; yeni tolerans/clamp yoktur.
        var proposed = Allocations(tag, excluding);
        proposed.Add(new BotCommitmentEntry { id = proposedId, request = request }); proposed.Sort(CompareCommitments);
        double totalMoney = 0;
        foreach (var allocation in proposed) totalMoney += allocation.request.money;
        if (!EconomyRules.IsFinite(totalMoney) || totalMoney > owner.economyManager.GetTreasuryExact(tag))
            return Fail(BotCommitmentFailure.InsufficientResources, "commitment_resources_insufficient");
        foreach (var force in request.forces)
        {
            if (!ReadForce(tag, force, out int capacity)) return Fail(BotCommitmentFailure.MissingEntity, "commitment_force_missing");
            if ((long)capacity - UsedForce(tag, force, excluding) < force.quantity)
                return Fail(BotCommitmentFailure.InsufficientForce, "commitment_force_insufficient");
        }
        return new BotCommitmentResult(BotCommitmentFailure.None, "commitment_valid");
    }
    void Add(BotCommitmentEntry entry)
    {
        entries.Add(entry.id, entry);
        if (!countries.TryGetValue(entry.countryTag, out var country))
            countries.Add(entry.countryTag, country = new SortedDictionary<long, BotCommitmentEntry>());
        country.Add(entry.id, entry); Index(entry, true);
    }
    static void IndexKey<TKey>(Dictionary<TKey, HashSet<long>> index, TKey key, long id, bool add)
    {
        if (!index.TryGetValue(key, out var set)) { if (!add) return; index.Add(key, set = new HashSet<long>()); }
        if (add) set.Add(id); else set.Remove(id);
        if (set.Count == 0) index.Remove(key);
    }
    void Index(BotCommitmentEntry entry, bool add)
    {
        if (Counts(entry)) { AvailabilityVersion++; memory.MarkStrategyDirty(entry.countryTag); }
        if (Counts(entry))
        {
            if (entry.request.planId != 0) IndexKey(plans, (entry.countryTag, entry.request.planId), entry.id, add);
            foreach (var force in entry.request.forces)
            {
                IndexKey(locations, force.provinceId, entry.id, add);
                IndexKey(assignments, (entry.countryTag, force.provinceId, force.atSea), entry.id, add);
            }
        }
        if (entry.status == BotCommitmentStatus.Accepted && entry.movementOrderId > 0)
        { if (add) orders.Add(entry.movementOrderId, entry.id); else orders.Remove(entry.movementOrderId); }
    }
    void Finish(BotCommitmentEntry entry, BotCommitmentStatus status, string reason)
    {
        if (entry.status == status && entry.reasonCode == reason) return;
        Index(entry, false); entry.status = status; entry.reasonCode = reason; entry.updatedTurn = owner.CurrentTurn; Index(entry, true);
        if (!Counts(entry)) changedForces.Remove(entry.id);
        Record(entry, reason); Trim(entry.countryTag);
    }
    void Trim(string tag)
    {
        var country = countries[tag]; int terminal = 0;
        foreach (var entry in country.Values) if (Terminal(entry)) terminal++;
        while (terminal > BotCommitmentLimits.TerminalPerCountry)
        {
            BotCommitmentEntry oldest = null;
            foreach (var entry in country.Values) if (Terminal(entry) && (oldest == null || entry.updatedTurn < oldest.updatedTurn
                || (entry.updatedTurn == oldest.updatedTurn && entry.id < oldest.id))) oldest = entry;
            country.Remove(oldest.id); entries.Remove(oldest.id); terminal--;
        }
    }
    void Record(BotCommitmentEntry entry, string reason) => Record(entry.countryTag, entry.request.planId, "commitment_event", reason, entry.id);
    void Record(string tag, long plan, string action, string reason, long id = 0)
    {
        memory.TryRecord(tag, owner.CurrentTurn, new BotDecisionInput { CategoryCode = "commitment", ActionCode = action,
            ReasonCode = reason, PlanId = memory.HasPlan(tag, plan) ? plan : 0, SourceId = id > 0 ? id.ToString(System.Globalization.CultureInfo.InvariantCulture) : null },
            BotDecisionChoice.Commitment, null);
    }
    void ReleasePlan(string tag, long plan, string reason)
    {
        if (!plans.TryGetValue((tag, plan), out var indexed)) return;
        var ids = new List<long>(indexed); ids.Sort();
        foreach (long id in ids) if (entries[id].status == BotCommitmentStatus.Held)
            Finish(entries[id], BotCommitmentStatus.Released, "commitment_plan_closed");
        // Executing bileşen, tahsilat dönene kadar ayrılmış kalır. Accepted emir sahibine dokunulmaz.
    }
    internal void EndPhase(BotCountryTurnContext context)
    {
        issued.Clear();
        if (!countries.TryGetValue(context.CountryTag, out var country)) return;
        var snapshot = new List<BotCommitmentEntry>(country.Values);
        foreach (var entry in snapshot) if (entry.status == BotCommitmentStatus.Held && entry.allocationTurn == context.Turn
            && entry.phaseId == context.PhaseId && entry.request.lifetime == BotCommitmentLifetime.Phase)
            Finish(entry, BotCommitmentStatus.Expired, "commitment_expired");
    }
    internal void EndTurn(int turn)
    {
        foreach (var tag in new List<string>(countries.Keys)) foreach (var entry in new List<BotCommitmentEntry>(countries[tag].Values))
            if (entry.status == BotCommitmentStatus.Held && entry.allocationTurn <= turn && entry.request.lifetime != BotCommitmentLifetime.Persistent)
                Finish(entry, BotCommitmentStatus.Expired, "commitment_expired");
    }

    internal void Reconcile(string onlyCountry = null, bool afterLoad = false)
    {
        if (executing || owner == null || !owner.isActiveAndEnabled) return;
        if (owner != null && owner.isActiveAndEnabled) Attach();
        if (onlyCountry != null) ReconcileCountry(onlyCountry, afterLoad);
        else foreach (var tag in new List<string>(countries.Keys)) ReconcileCountry(tag, afterLoad);
    }
    void ReconcileCountry(string tag, bool afterLoad = false)
    {
        if (executing || owner == null || !owner.isActiveAndEnabled || !countries.TryGetValue(tag, out var country)) return;
        var held = new List<BotCommitmentEntry>(); var accepted = new List<BotCommitmentEntry>();
        foreach (var entry in country.Values)
        { if (entry.status == BotCommitmentStatus.Held) held.Add(entry); else if (entry.status == BotCommitmentStatus.Accepted) accepted.Add(entry); }
        // Plan uzlaştırması birden fazla bileşeni bırakabilir; toplamları bundan SONRA kur.
        foreach (var entry in held) if (entry.status == BotCommitmentStatus.Held && entry.request.planId != 0
            && !memory.CanSubmitForPlan(tag, entry.request.planId, owner.CurrentTurn) && entry.status == BotCommitmentStatus.Held)
            Finish(entry, BotCommitmentStatus.Invalidated, "commitment_plan_closed");
        held.Sort(CompareCommitments);
        double usedMoney = 0; int usedHP = 0, usedDP = 0;
        var usedForce = new Dictionary<(string, bool, int, int, bool), long>();
        double treasury = owner.economyManager?.GetTreasuryExact(tag) ?? double.NaN;
        var points = CountryActionPoints.Current?.GetView(tag) ?? default;
        bool validAmounts = owner.economyManager == EconomyManager.Instance && CountryActionPoints.Current != null
            && EconomyRules.IsFinite(treasury) && treasury >= 0 && !float.IsNaN(points.HP) && !float.IsInfinity(points.HP)
            && !float.IsNaN(points.DP) && !float.IsInfinity(points.DP) && points.HP >= 0 && points.HP <= 25 && points.DP >= 0 && points.DP <= 18
            && ActionPointRules.OneDecimal(points.HP) == points.HP && ActionPointRules.OneDecimal(points.DP) == points.DP;
        foreach (var entry in held)
        {
            if (entry.status != BotCommitmentStatus.Held) continue;
            var request = entry.request;
            if (!CountryValid(tag))
            { Finish(entry, BotCommitmentStatus.Invalidated, "commitment_plan_closed"); continue; }
            if (request.lifetime != BotCommitmentLifetime.Persistent && (entry.allocationTurn != owner.CurrentTurn
                || (afterLoad && request.lifetime == BotCommitmentLifetime.Phase)))
            { Finish(entry, BotCommitmentStatus.Expired, "commitment_expired"); continue; }
            if (request.forces.Count > 0 && (afterLoad || changedForces.Contains(entry.id)))
            { Finish(entry, BotCommitmentStatus.Invalidated, afterLoad ? "commitment_load_rebind" : "commitment_stack_changed"); continue; }
            bool fit = validAmounts && EconomyRules.IsFinite(usedMoney + request.money) && usedMoney + request.money <= treasury
                && usedHP + BotCommitmentValidation.Tenths(request.movementPoints) <= BotCommitmentValidation.Tenths(points.HP)
                && usedDP + BotCommitmentValidation.Tenths(request.diplomacyPoints) <= BotCommitmentValidation.Tenths(points.DP);
            foreach (var force in request.forces)
            {
                usedForce.TryGetValue((force.provinceId, force.atSea, force.tier, force.experienceTier, force.transport), out long used);
                if (!ReadForce(tag, force, out int capacity) || used + force.quantity > capacity) fit = false;
            }
            if (!fit) { Finish(entry, BotCommitmentStatus.Invalidated, "commitment_resource_loss"); continue; }
            usedMoney += request.money; usedHP += BotCommitmentValidation.Tenths(request.movementPoints); usedDP += BotCommitmentValidation.Tenths(request.diplomacyPoints);
            foreach (var force in request.forces)
            { var key = (force.provinceId, force.atSea, force.tier, force.experienceTier, force.transport); usedForce.TryGetValue(key, out long used); usedForce[key] = used + force.quantity; }
        }
        if (accepted.Count > 0 && owner.armyManager != null)
        {
            pendingIds.Clear(); owner.armyManager.CopyPendingMovementForWorldRead(tag, pendingBuffer);
            foreach (var pending in pendingBuffer) pendingIds.Add(pending.OrderId);
            foreach (var entry in accepted) if (!pendingIds.Contains(entry.movementOrderId))
                Finish(entry, BotCommitmentStatus.Unknown, "commitment_unobserved");
            pendingBuffer.Clear(); pendingIds.Clear();
        }
        dirtyCountries.Remove(tag);
    }
}
