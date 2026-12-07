using System;
using System.Collections.Generic;

// Aşama 5'in aynı ülke belleği; ikinci plan/strateji deposu değildir.
internal sealed partial class BotMemoryStore
{
    internal BotStrategicMemory StrategicMemory(string tag) => GetCountry(tag).strategic;
    internal BotStrategicAssessment ReadAssessment(string tag)
        => countries.TryGetValue(tag, out var country) ? country.assessment : null;
    internal bool StrategyDirty(string tag) => !countries.TryGetValue(tag, out var country) || country.strategicDirty;
    internal void MarkStrategyDirty(string tag)
    { if (tag != null && countries.TryGetValue(tag, out var country)) country.strategicDirty = true; }
    internal void ClearAssessments()
    { foreach (var country in countries.Values) { country.assessment = null; country.strategicDirty = true; } }
    internal void WaitForStrategyInputs(string tag)
    { var country = GetCountry(tag); country.assessment = null; country.strategicDirty = true; }
    internal List<string> StrategicCountries() => new List<string>(countries.Keys);
    internal void PublishAssessment(string tag, BotStrategicAssessment assessment, BotStrategicMemory state)
    { var country = GetCountry(tag); country.strategic = state; country.assessment = assessment; country.strategicDirty = false; }
    internal void SuspendStrategy(string tag)
    {
        if (!countries.TryGetValue(tag, out var country)) return;
        country.assessment = null; country.strategicDirty = true;
        // İnsan denetiminden dönerse eski stratejiye/gözlem dönemine körlemesine dönmez.
        country.strategic = new BotStrategicMemory { reasonCode = "strategic_owner_inactive" };
    }
    internal bool SetPreparationIntent(string tag, long id, string target, int turn)
    {
        if (!countries.TryGetValue(tag, out var country) || !country.plans.TryGetValue(id, out var plan)
            || plan.status != BotPlanStatus.Active) return false;
        if (target != null)
        {
            if (!BotMemoryValidation.Identity(target) || target == tag) return false;
            bool supported = false;
            foreach (var reference in plan.references)
                if (reference.kind == BotReferenceKind.Country && reference.countryTag == target
                    && reference.state == BotReferenceState.Resolved) supported = true;
            if (!supported) return false;
            owner.WorldRead.GetMemoryCountry(target, out bool exists, out bool active, out bool unused);
            if (!exists || !active) return false;
        }
        plan.preparationTargetCountryTag = target; plan.updatedTurn = turn;
        country.strategicDirty = true; return true;
    }
    internal bool TryPreparationIntent(string tag, IWorldReadView world, long preferred, out long planId, out string target)
    {
        planId = 0; target = null;
        if (!countries.TryGetValue(tag, out var country)) return false;
        if (preferred != 0 && country.plans.TryGetValue(preferred, out var retained) && PreparationValid(retained, tag, world))
        { planId = retained.id; target = retained.preparationTargetCountryTag; return true; }
        // Önce mevcut geçerli niyet, yoksa en küçük gerçek plan ID'si. Yeni hedef/plan üretilmez.
        foreach (var plan in country.plans.Values) if (PreparationValid(plan, tag, world))
        { planId = plan.id; target = plan.preparationTargetCountryTag; return true; }
        return false;
    }
    internal bool PreparationValid(string tag, long id, IWorldReadView world)
        => countries.TryGetValue(tag, out var country) && country.plans.TryGetValue(id, out var plan) && PreparationValid(plan, tag, world);
    static bool PreparationValid(BotPlanMemory plan, string tag, IWorldReadView world)
    {
        string target = plan.preparationTargetCountryTag;
        if (plan.status != BotPlanStatus.Active || string.IsNullOrEmpty(target) || target == tag
            || !world.TryGetCountry(target, out var identity) || !identity.IsActive) return false;
        bool supported = false;
        foreach (var reference in plan.references)
        {
            if (reference.state != BotReferenceState.Resolved) return false;
            if (reference.kind == BotReferenceKind.Country && reference.countryTag == target) supported = true;
        }
        var relationship = world.GetRelationship(target);
        // Politika: savaş başladıysa hazırlık bitmiştir; etkin dostluk/saldırmazlıkta bu niyet kullanılmaz.
        return supported && !relationship.AtWar && !relationship.Allied && !relationship.NonAggression;
    }
}
