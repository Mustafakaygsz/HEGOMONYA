using System;
using System.Collections.Generic;

internal sealed partial class BotCommitmentLedger
{
    readonly Dictionary<int, GameplayActionOutcome> earlyResults = new Dictionary<int, GameplayActionOutcome>();
    readonly HashSet<int> earlyCancellations = new HashSet<int>();

    GameplayActionValidation Block(string code, ActionFailure failure = ActionFailure.RequirementUnmet)
        => GameplayActionCommands.Reject(failure, BotCommitmentExplanation.Format(code));
    // Bütün bot girişleri bu sınırı kullanır; oyuncunun ortak komut sözleşmesine rezerv şartı eklenmez.
    internal GameplayActionValidation CheckUnreserved(BotCountryTurnContext context, GameplayActionRequest request, GameplayActionCost expected)
    {
        if (executing || GameplayActionCommands.IsExecuting) return Block("commitment_executing", ActionFailure.ReentrantExecution);
        ReconcileCountry(context.CountryTag);
        var quote = GameplayActionCommands.Evaluate(request);
        if (!quote.Legal) return quote;
        if (!quote.Cost.Equals(expected)) return Block("commitment_quote_stale", ActionFailure.StaleQuote);
        if ((request is ArmyActionRequest || request is ArmyRouteActionRequest)
            && context.SpendingArbitrator != null && !context.SpendingArbitrator.CanSpendMilitaryMovement(context, quote.Cost.MovementPoints, false))
            return Block("attack_wait_points", ActionFailure.InsufficientMovementPoints);
        if (!CommandRequirements(request, quote.Cost, out var needed)) return Block("commitment_force_missing", ActionFailure.InvalidUnit);
        var fits = Fits(context.CountryTag, needed, 0);
        return fits.Success ? null : Block(fits.ReasonCode);
    }
    internal void AfterUnreserved() => ReconcileChanged();
    void ReconcileChanged()
    {
        var tags = new List<string>(dirtyCountries); tags.Sort(StringComparer.Ordinal);
        foreach (string tag in tags) ReconcileCountry(tag);
    }
    bool CommandRequirements(GameplayActionRequest request, GameplayActionCost cost, out BotCommitmentRequest needed)
    {
        // Barışın nominal bedeli tamamen peşin para değildir: yetkili finans sahibi
        // mevcut nakdi alır, kalanı tazminat borcuna yazar. Yabancı hazinesi ayrılamaz.
        double payerCash = cost.Counterparty == request.Actor
            ? Math.Min(Math.Max(0d, owner.economyManager.GetTreasuryExact(request.Actor)), cost.CounterpartyMoney) : 0d;
        needed = new BotCommitmentRequest { money = cost.Money + payerCash,
            movementPoints = cost.MovementPoints, diplomacyPoints = cost.DiplomacyPoints };
        if (!BotCommitmentValidation.Amounts(needed)) return false;
        string province = null; int quantity = 0, tier = 0, rank = -1; bool? transport = null;
        if (request is ArmyActionRequest army) { province = army.SourceId; quantity = army.Quantity; tier = army.Tier; rank = army.ExperienceRank; transport = army.Transport; }
        else if (request is ArmyRouteActionRequest route)
        { if (route.Path == null || route.Path.Count < 2) return false; province = route.Path[0]; quantity = route.Quantity; tier = route.Tier; rank = route.ExperienceRank; transport = route.Transport; }
        else if (request is DisbandActionRequest disband) { province = disband.ProvinceId; quantity = disband.Quantity; tier = disband.Tier; }
        if (province == null) return true;
        var location = owner.economyManager?.mapManager?.GetProvince(province);
        if (location == null || owner.armyManager == null) return false;
        BotForceRequirement force = null;
        if (location.IsSea)
        {
            foreach (var stack in owner.armyManager.GetSeaTroopStacks(province)) if (stack.OwnerTag == request.Actor && stack.Tier == tier && (rank < 0 || stack.ExperienceTier == rank))
            {
                if (transport.HasValue && stack.IsTransport != transport.Value) continue;
                if (force != null) continue;
                force = new BotForceRequirement { provinceId = province, quantity = quantity, tier = tier,
                    experienceTier = stack.ExperienceTier, atSea = true, transport = stack.IsTransport };
            }
        }
        else if (location.IsLand) foreach (var stack in owner.armyManager.GetLandTroopStacks(province)) if (stack.OwnerTag == request.Actor && stack.Tier == tier && (rank < 0 || stack.ExperienceTier == rank))
        {
            if (force != null) continue;
            force = new BotForceRequirement { provinceId = province, quantity = quantity, tier = tier, experienceTier = stack.ExperienceTier };
        }
        if (force == null) return false; needed.forces.Add(force); return true;
    }
    static bool Covers(BotCommitmentRequest held, BotCommitmentRequest needed)
    {
        if (held.money < needed.money || BotCommitmentValidation.Tenths(held.movementPoints) < BotCommitmentValidation.Tenths(needed.movementPoints)
            || BotCommitmentValidation.Tenths(held.diplomacyPoints) < BotCommitmentValidation.Tenths(needed.diplomacyPoints)
            || held.forces.Count != needed.forces.Count) return false;
        foreach (var force in needed.forces)
        {
            bool covered = false;
            foreach (var assigned in held.forces) if (assigned.provinceId == force.provinceId && assigned.atSea == force.atSea
                && assigned.tier == force.tier && assigned.experienceTier == force.experienceTier && assigned.transport == force.transport
                && assigned.quantity >= force.quantity) covered = true;
            if (!covered) return false;
        }
        return true;
    }

    internal GameplayActionOutcome Execute(BotCountryTurnContext context, BotCommitmentKey key, GameplayActionRequest request,
        GameplayActionCost expected, BotCommitmentRejectionPolicy policy, BotDecisionInput decision = null)
    {
        if (executing || GameplayActionCommands.IsExecuting) return new GameplayActionOutcome(ActionOutcomeKind.Rejected,
            Block("commitment_executing", ActionFailure.ReentrantExecution));
        ReconcileCountry(context.CountryTag);
        var found = Find(context, key, out var entry);
        if (!found.Success) return new GameplayActionOutcome(ActionOutcomeKind.Rejected, Block(found.ReasonCode));
        if (entry.status != BotCommitmentStatus.Held || entry.request.kind != BotCommitmentKind.Action)
            return new GameplayActionOutcome(ActionOutcomeKind.Rejected, Block("commitment_not_held"));
        GameplayActionValidation rejection = null;
        if (!BotMemoryValidation.EnumRange((int)policy, 1) || request == null || request.Actor != context.CountryTag
            || (decision != null && decision.PlanId != entry.request.planId))
            rejection = Block("commitment_owner_invalid", ActionFailure.InvalidAuthority);
        else
        {
            var quote = GameplayActionCommands.Evaluate(request);
            if (!quote.Legal) rejection = quote;
            else if (!quote.Cost.Equals(expected)) rejection = Block("commitment_quote_stale", ActionFailure.StaleQuote);
            else if ((request is ArmyActionRequest || request is ArmyRouteActionRequest)
                && context.SpendingArbitrator != null && !context.SpendingArbitrator.CanSpendMilitaryMovement(context, quote.Cost.MovementPoints, true))
                rejection = Block("attack_wait_points", ActionFailure.InsufficientMovementPoints);
            else if (!CommandRequirements(request, quote.Cost, out var needed) || !Covers(entry.request, needed))
                rejection = Block("commitment_coverage_insufficient");
            else if (!Validate(entry.countryTag, entry.request).Success || entry.status != BotCommitmentStatus.Held)
                rejection = Block("commitment_plan_closed");
        }
        if (rejection != null)
        {
            long rejectedRecord = memory.TryRecord(context.CountryTag, context.Turn,
                decision ?? new BotDecisionInput { CategoryCode = "commitment", ActionCode = "commitment_submit", ReasonCode = "commitment_command_rejected",
                    PlanId = entry.request.planId }, BotDecisionChoice.Action, expected, request);
            var outcome = new GameplayActionOutcome(ActionOutcomeKind.Rejected, rejection);
            memory.TrySubmission(rejectedRecord, outcome);
            RejectCommitment(entry, policy, "commitment_command_rejected");
            return outcome;
        }
        // Rezerv, gerçek tahsilat ve bütün callback'ler dönene kadar hesapta kalır.
        // Facade/lifecycle bu süre boyunca yeniden girişe kapalıdır; erken serbestleştirme yoktur.
        executing = true; earlyResults.Clear(); earlyCancellations.Clear();
        long record = 0;
        try
        {
            Finish(entry, BotCommitmentStatus.Executing, "commitment_executing");
            record = memory.TryRecord(context.CountryTag, context.Turn, decision ?? new BotDecisionInput { CategoryCode = "commitment",
                ActionCode = "commitment_submit", ReasonCode = "commitment_command_submit", PlanId = entry.request.planId },
                BotDecisionChoice.Action, expected, request);
            memory.BeginSubmission(record);
            var outcome = GameplayActionCommands.Execute(request, expected);
            memory.TrySubmission(record, outcome);
            if (outcome.Kind == ActionOutcomeKind.Queued || outcome.Kind == ActionOutcomeKind.Applied)
            {
                entry.movementOrderId = outcome.OrderId ?? 0;
                Finish(entry, outcome.Kind == ActionOutcomeKind.Applied ? BotCommitmentStatus.Resolved
                    : outcome.OrderId.HasValue ? BotCommitmentStatus.Accepted : BotCommitmentStatus.Unknown,
                    outcome.Kind == ActionOutcomeKind.Queued && !outcome.OrderId.HasValue ? "commitment_result_uncorrelated" : "commitment_accepted");
                if (entry.status == BotCommitmentStatus.Accepted)
                {
                    if (earlyCancellations.Contains(entry.movementOrderId)) MovementCancelled(entry.movementOrderId);
                    else if (earlyResults.TryGetValue(entry.movementOrderId, out var result)) MovementResolved(result);
                }
            }
            else RejectCommitment(entry, policy, "commitment_command_rejected");
            return outcome;
        }
        catch
        {
            // Gerçek kısmi tahsilatın rollback'i tahmin edilmez; aynı kimlikle retry yoktur.
            memory.TrySubmissionException(record);
            Finish(entry, BotCommitmentStatus.Unknown, "commitment_command_exception"); throw;
        }
        finally
        {
            executing = false; earlyResults.Clear(); earlyCancellations.Clear();
            dirtyCountries.Add(context.CountryTag); ReconcileChanged();
        }
    }
    void RejectCommitment(BotCommitmentEntry entry, BotCommitmentRejectionPolicy policy, string reason)
    {
        // Geçici sahip için Preserve bile faz sonunu aşamaz.
        Finish(entry, policy == BotCommitmentRejectionPolicy.Preserve ? BotCommitmentStatus.Held : BotCommitmentStatus.Rejected, reason);
    }
    void MovementResolved(GameplayActionOutcome outcome)
    {
        if (!outcome.OrderId.HasValue || outcome.Kind == ActionOutcomeKind.Queued) return;
        int order = outcome.OrderId.Value;
        if (orders.TryGetValue(order, out long id)) Finish(entries[id],
            outcome.Kind == ActionOutcomeKind.Applied ? BotCommitmentStatus.Resolved : BotCommitmentStatus.Rejected,
            outcome.Kind == ActionOutcomeKind.Applied ? "commitment_resolved" : "commitment_resolution_failed");
        else if (executing && earlyResults.Count < 64) earlyResults[order] = outcome;
    }
    void MovementCancelled(int order)
    {
        if (orders.TryGetValue(order, out long id)) Finish(entries[id], BotCommitmentStatus.Cancelled, "commitment_cancelled");
        else if (executing && earlyCancellations.Count < 64) earlyCancellations.Add(order);
    }
    internal BotCommitmentSaveState Export()
    {
        if (executing) throw new InvalidOperationException("Komut uygulanırken taahhüt kaydı alınamaz.");
        var saved = new BotCommitmentSaveState { sessionId = memory.SessionId, nextId = nextId };
        foreach (var country in countries.Values) foreach (var entry in country.Values) saved.entries.Add(entry.Copy());
        return saved;
    }
    internal void Restore(BotCommitmentSaveState saved)
    {
        Clear(); if (saved == null) return;
        if (saved.sessionId != memory.SessionId) throw new InvalidOperationException("Bellek ve taahhüt oturumu eşleşmiyor.");
        nextId = saved.nextId;
        foreach (var entry in saved.entries) Add(entry.Copy());
        // Dünya/read model hazır olduğunda Reconcile(afterLoad:true); burada komut yoktur.
    }
}
