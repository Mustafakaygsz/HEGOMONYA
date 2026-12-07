using System;
using System.Collections.Generic;

internal static class BotCommitmentValidation
{
    internal static int Tenths(float value) => (int)Math.Round((double)ActionPointRules.OneDecimal(value) * 10d);
    internal static bool Amounts(BotCommitmentRequest request)
    {
        if (request == null || !EconomyRules.IsFinite(request.money) || request.money < 0
            || float.IsNaN(request.movementPoints) || float.IsInfinity(request.movementPoints)
            || float.IsNaN(request.diplomacyPoints) || float.IsInfinity(request.diplomacyPoints)
            || request.movementPoints < 0 || request.movementPoints > 25
            || request.diplomacyPoints < 0 || request.diplomacyPoints > 18
            || ActionPointRules.OneDecimal(request.movementPoints) != request.movementPoints
            || ActionPointRules.OneDecimal(request.diplomacyPoints) != request.diplomacyPoints) return false;
        return true;
    }
    internal static bool Request(BotCommitmentRequest request)
    {
        if (!Amounts(request) || request.planId < 0 || !BotMemoryValidation.EnumRange((int)request.kind, 1)
            || !BotMemoryValidation.EnumRange((int)request.lifetime, 2) || !BotMemoryValidation.EnumRange((int)request.priority, 2)
            || !BotMemoryValidation.Code(request.purposeCode) || !BotMemoryValidation.Code(request.reasonCode)
            || request.forces == null || request.forces.Count > BotCommitmentLimits.Forces
            || (request.planId == 0 && request.lifetime != BotCommitmentLifetime.Phase)
            || (request.lifetime == BotCommitmentLifetime.Persistent && (request.movementPoints != 0 || request.diplomacyPoints != 0))) return false;
        var scopes = new HashSet<(string, bool)>();
        foreach (var force in request.forces)
            if (force == null || !BotMemoryValidation.Identity(force.provinceId) || force.quantity < 1
                || force.tier < 1 || force.tier > 3 || force.experienceTier < 0 || force.experienceTier > 3
                || (!force.atSea && force.transport) || !scopes.Add((force.provinceId, force.atSea))) return false;
        return true;
    }

    internal static bool Save(int version, BotCommitmentSaveState saved, BotMemorySaveState memory, int turn, out string error)
    {
        error = "Bot taahhüt kaydı bozuk veya desteklenmiyor; yükleme uygulanmadı.";
        if (version == 0 && saved == null) { error = null; return true; }
        if (version != BotCommitmentLimits.SchemaVersion || saved == null || memory == null || memory.countries == null
            || saved.sessionId != memory.sessionId || !Guid.TryParseExact(saved.sessionId, "N", out var session)
            || session == Guid.Empty || saved.nextId < 1 || saved.entries == null
            || saved.entries.Count > BotCommitmentLimits.SessionEntries) return false;
        var plans = new Dictionary<long, BotPlanMemory>();
        foreach (var country in memory.countries)
        {
            if (country == null || country.plans == null) return false;
            foreach (var plan in country.plans)
            { if (plan == null || plans.ContainsKey(plan.id)) return false; plans.Add(plan.id, plan); }
        }
        var ids = new HashSet<long>(); var orders = new HashSet<int>();
        var counts = new Dictionary<string, int>(); var terminals = new Dictionary<string, int>();
        foreach (var entry in saved.entries)
        {
            if (entry == null || entry.id < 1 || entry.id >= saved.nextId || !ids.Add(entry.id)
                || !BotMemoryValidation.Identity(entry.countryTag) || !BotMemoryValidation.Identity(entry.phaseId)
                || !BotMemoryValidation.Code(entry.reasonCode) || !Request(entry.request)
                || !BotMemoryValidation.EnumRange((int)entry.status, 9) || entry.status == BotCommitmentStatus.Executing
                || entry.createdTurn < 1 || entry.createdTurn > turn || entry.updatedTurn < entry.createdTurn || entry.updatedTurn > turn
                || entry.allocationTurn < entry.createdTurn || entry.allocationTurn > entry.updatedTurn
                || entry.movementOrderId < 0 || (entry.movementOrderId > 0 && !orders.Add(entry.movementOrderId))) return false;
            if (entry.status == BotCommitmentStatus.Accepted && (entry.movementOrderId == 0 || entry.request.kind != BotCommitmentKind.Action)) return false;
            if (entry.movementOrderId > 0 && (entry.request.kind != BotCommitmentKind.Action || entry.request.forces.Count != 1
                || entry.status == BotCommitmentStatus.Held || entry.status == BotCommitmentStatus.Released
                || entry.status == BotCommitmentStatus.Expired || entry.status == BotCommitmentStatus.Invalidated)) return false;
            if (entry.status == BotCommitmentStatus.Held)
            {
                if (entry.movementOrderId != 0 || entry.request.planId == 0 || entry.request.lifetime == BotCommitmentLifetime.Phase
                    || !plans.TryGetValue(entry.request.planId, out var plan) || plan.countryTag != entry.countryTag
                    || plan.status != BotPlanStatus.Active) return false;
            }
            counts.TryGetValue(entry.countryTag, out int count); counts[entry.countryTag] = ++count;
            if (count > BotCommitmentLimits.PerCountry || counts.Count > BotMemoryLimits.Countries) return false;
            if ((int)entry.status >= (int)BotCommitmentStatus.Released)
            {
                terminals.TryGetValue(entry.countryTag, out int closed); terminals[entry.countryTag] = ++closed;
                if (closed > BotCommitmentLimits.TerminalPerCountry) return false;
            }
        }
        error = null; return true;
    }
}
