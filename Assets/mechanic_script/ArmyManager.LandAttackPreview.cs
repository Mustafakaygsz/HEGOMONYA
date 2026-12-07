using System;
using System.Collections.Generic;
using UnityEngine;

// Anlık yetkili kara karşılaşması; gelecekteki kuyruk sonucu değildir.
public sealed class GameplayLandAttackPreview
{
    public ArmyManager.CombatEstimate Estimate { get; }
    public ArmyManager.LandTroopStack Defender { get; }
    public int HostileStacks { get; }
    public bool OccupiesOnVictory { get; }
    internal GameplayLandAttackPreview(ArmyManager.CombatEstimate estimate,
        ArmyManager.LandTroopStack defender, int hostileStacks, bool occupies)
    { Estimate = estimate; Defender = defender; HostileStacks = hostileStacks; OccupiesOnVictory = occupies; }
}

public partial class ArmyManager
{
    // Doğrudan shared LandAttack emrinin gerçek routeId'si. Callback ömrünü aşmaz.
    int resolvingLandAttackOrderId;
    int resolvingNavalOrderId;
    internal static event Action<int, CombatReport> OnCommandLandCombatResolved;

    bool ExecuteCommandMovement(string actor, string source, string target, int amount, int landAttackOrderId, int navalOrderId = 0)
    {
        int previous = resolvingLandAttackOrderId; int previousNaval = resolvingNavalOrderId;
        resolvingNavalOrderId = navalOrderId;
        resolvingLandAttackOrderId = landAttackOrderId;
        try { return ExecuteTroopMovement(actor, source, target, amount); }
        finally { resolvingLandAttackOrderId = previous; resolvingNavalOrderId = previousNaval; }
    }

    void PublishCommandLandCombat(CombatReport report)
    {
        if (resolvingLandAttackOrderId <= 0 || report == null) return;
        try { OnCommandLandCombatResolved?.Invoke(resolvingLandAttackOrderId, report); }
        catch (Exception) { /* Tanılama gerçek savaş uygulamasını kesmez. */ }
    }

    // İlk savunmacı tanılama içindir; sonuç bütün grupların ardışık savaş hesabıdır.
    public GameplayActionValidation GetLandAttackPreview(ArmyActionRequest request, out GameplayLandAttackPreview preview)
    {
        preview = null;
        using var profile = new ProfileScope(this, request?.SourceId, request?.Actor, request?.Tier ?? 0,
            request?.ExperienceRank ?? -1, request?.Transport);
        if (request == null || request.Kind != ArmyActionKind.LandAttack)
            return GameplayActionCommands.Reject(ActionFailure.InvalidUnit, "Önizleme yalnız doğrudan kara saldırısı içindir.");
        var validation = EvaluateArmyAction(request);
        if (!validation.Legal) return validation;
        if (!TryValidateTroopMovement(request.Actor, request.SourceId, request.TargetId, request.Quantity,
            out var context, out string reason))
            return GameplayActionCommands.Reject(ActionFailure.InvalidRoute, reason);
        if (context.isRebellionTarget)
            return GameplayActionCommands.Reject(ActionFailure.InvalidWarState, "Bu kara önizlemesi mevcut devletler arası savaş içindir.");
        var defenders = ReadHostileLandStacks(request.Actor, request.TargetId);
        var defender = context.hostileLandStack;
        if (context.hasHostileLandArmy && !context.hasSidecarHostileLandArmy)
            defender = new LandTroopStack(context.targetTroopOwner, context.toR.Troops,
                context.toR.UnitTier, context.toR.ExperienceTier, context.toR.Morale, context.toR.BattleWins);
        var source = context.sourceSeaStack;
        var estimate = EstimateLandBattle(new LandTroopStack(source.OwnerTag, source.Amount, source.Tier,
            source.ExperienceTier, source.Morale, source.BattleWins), request.Quantity, defenders, context.toR);
        preview = new GameplayLandAttackPreview(estimate, defender, defenders.Count, context.needsLandOccupation);
        return validation;
    }

    List<LandTroopStack> ReadHostileLandStacks(string actor, string target)
        => GetLandTroopStacks(target).FindAll(s => s.Amount > 0 && s.OwnerTag != actor
            && DiplomacyManager.Instance?.IsAtWar(actor, s.OwnerTag) == true);

    // ExecuteMultiStackLandBattle ile aynı sıra, kalan kuvvet, moral ve terfi kuralları.
    internal CombatEstimate EstimateLandBattle(LandTroopStack attacker, int amount, string target, bool landing = false)
        => EstimateLandBattle(attacker, amount, ReadHostileLandStacks(attacker.OwnerTag, target),
            EconomyManager.Instance?.GetProvince(target), landing ? CombatRules.NavalLandingAttackModifier : 1f);

    CombatEstimate EstimateLandBattle(LandTroopStack attacker, int amount, IReadOnlyList<LandTroopStack> defenders,
        ProvinceRuntimeData target, float modifier = 1f)
    {
        var total = new CombatEstimate { attackerSurvivors = Math.Max(0, amount), attackerWon = amount > 0 };
        int wins = attacker.BattleWins; float morale = attacker.Morale; bool first = true;
        foreach (var defender in defenders)
        {
            if (total.attackerSurvivors <= 0)
            { total.defenderSurvivors = (int)Math.Min(int.MaxValue, (long)total.defenderSurvivors + defender.Amount); continue; }
            var step = EstimateCombatWithProfiles(total.attackerSurvivors, defender.Amount, attacker.Tier,
                ArmyExperienceRules.RankForWins(wins), morale, defender.Tier, defender.ExperienceTier, defender.Morale,
                false, modifier, target, GetLandCastleDefenseMultiplier(target?.Id));
            if (first) { total.attackerPower = step.attackerPower; first = false; }
            total.defenderPower += step.defenderPower;
            total.attackerLosses += step.attackerLosses;
            total.defenderLosses = (int)Math.Min(int.MaxValue, (long)total.defenderLosses + step.defenderLosses);
            total.defenderSurvivors = (int)Math.Min(int.MaxValue, (long)total.defenderSurvivors + step.defenderSurvivors);
            total.attackerSurvivors = step.attackerSurvivors;
            total.attackerWon = step.attackerWon && step.attackerSurvivors > 0;
            if (ArmyExperienceRules.EarnsExperience(defender.Amount, step.defenderSurvivors, step.attackerSurvivors)) wins++;
            morale = step.attackerWon ? Mathf.Min(100f, morale + 3f) : Mathf.Max(0f, morale - 4f);
        }
        return total;
    }
}
