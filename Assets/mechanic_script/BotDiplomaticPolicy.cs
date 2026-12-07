using System;
using System.Collections.Generic;
using Hegemonya.Diplomacy;

// Tek stratejik teklif sahibi. Kabulün oyun kuralları ve uygulaması DiplomacyManager'da kalır.
internal sealed class BotDiplomaticPolicy
{
    readonly TurnManager owner;
    readonly BotMemoryStore memory;
    // Tek eşzamanlı ortak komutun cevap görüntüsü; kuyruk veya tur ömürlü kabul önbelleği değildir.
    sealed class CommandResponse
    {
        internal string requester, recipient, code;
        internal DiplomaticAgreementType type;
        internal int turn;
        internal Guid session;
        internal long version;
        internal bool accepted;
    }
    CommandResponse commandResponse;
    internal BotDiplomaticPolicy(TurnManager owner, BotMemoryStore memory) { this.owner = owner; this.memory = memory; }

    sealed class Candidate
    {
        internal string target, benefit;
        internal DiplomaticActionKind action;
        internal GameplayActionCost cost;
        internal double score;
        internal long needPlanId;
        internal bool acceptanceUnknown;
    }

    internal static SortedSet<string> Neighbors(IWorldReadView world)
    {
        var result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string id in world.ControlledProvinceIds)
        {
            if (!world.TryGetProvince(id, out var source) || !source.IsLand) continue;
            foreach (var edge in world.GetBoundaries(id))
                if (!string.IsNullOrEmpty(edge.NeighborControllerTag) && edge.NeighborControllerTag != world.ObserverTag
                    && world.TryGetProvince(edge.NeighborProvinceId, out var next) && next.IsLand)
                    result.Add(edge.NeighborControllerTag);
        }
        return result;
    }

    // Yalnız mevcut Stage 10 niyetinin SIRADAKİ kenarı. Yeni stratejik rota aranmaz.
    internal static long AccessNeed(IWorldReadView world, IReadOnlyList<BotPlanMemory> plans, string partner)
    {
        var relation = world.GetRelationship(partner);
        if (relation.AtWar || relation.MilitaryAccess) return 0;
        foreach (var plan in plans)
        {
            var move = plan.landMovement;
            if (BotMemoryStore.Terminal(plan.status) || move?.remainingPath == null || move.remainingPath.Count < 2
                || move.stepStatus == BotLandStepStatus.Pending || move.remainingPath[0] != move.currentId) continue;
            string nextId = move.remainingPath[1];
            if (!world.TryGetProvince(nextId, out var next) || !next.IsLand
                || next.OwnerTag != partner || next.ControllerTag != partner) continue;
            var topology = world.GetTopology(move.currentId);
            if (topology == null || !Contains(topology.LandNeighbors, nextId)) continue;
            // Diğer görünür engeller erişim anlaşmasıyla çözülmüş gibi gösterilmez.
            var units = world.GetUnitsAt(nextId);
            if (!units.IsComplete || !world.TryGetLocalDefense(nextId, out var local) || local.Rebellion == RebellionState.Active) continue;
            bool compatible = true;
            foreach (var unit in units.KnownUnits)
                if (unit.Amount > 0 && (world.GetRelationship(unit.OwnerTag).AtWar || unit.ExperienceTier != move.experienceTier
                    || unit.OwnerTag == world.ObserverTag && unit.Tier != move.tier)) compatible = false;
            if (compatible) return plan.id;
        }
        return 0;
    }
    internal static bool Contains(IReadOnlyList<string> list, string value)
    { foreach (string item in list) if (item == value) return true; return false; }

    static bool Conflicts(IReadOnlyList<BotPlanMemory> plans, string partner)
    {
        foreach (var plan in plans) if (!BotMemoryStore.Terminal(plan.status) && plan.preparationTargetCountryTag == partner) return true;
        return false;
    }
    static bool CommonWar(IWorldReadView world, string partner)
    {
        var wars = new List<WorldStrategicWarRead>(); world.CopyActiveWars(wars);
        foreach (var war in wars) if (DiplomacyManager.Instance?.IsAtWar(partner, war.OpponentTag) == true) return true;
        return false;
    }
    static bool Exposure(IWorldReadView world, BotStrategicPosture posture)
    {
        var wars = new List<WorldStrategicWarRead>(); world.CopyActiveWars(wars);
        return wars.Count > 0 || posture == BotStrategicPosture.Recovery || posture == BotStrategicPosture.Defense;
    }
    internal bool EvaluateIncoming(string requester, string recipient, DiplomaticAgreementType type, out string code)
    {
        code = "dip_no_supported_benefit";
        if (GameplayActionCommands.IsExecuting)
        {
            // Stage 4 yarım komut dünyasını okumaz. Yanıt komut kilidi alınmadan hemen önce hazırlanmıştır.
            var prepared = commandResponse;
            if (prepared == null || owner == null || prepared.requester != requester || prepared.recipient != recipient
                || prepared.type != type || prepared.turn != owner.CurrentTurn || prepared.session != owner.WorldRead.SessionId
                || prepared.version != FinanceWorldRevision.ReadValue) return false;
            code = prepared.code; return prepared.accepted;
        }
        var diplomacy = DiplomacyManager.Instance;
        if (diplomacy == null) return false;
        if (!TryWorld(recipient, out var world)) return false;
        if (!world.TryGetCountry(recipient, out var country) || country.IsHuman || !country.IsActive) return false;
        var plans = memory.ReadPlans(recipient);
        if (Conflicts(plans, requester)) { code = "dip_offer_conflict"; return false; }
        if (diplomacy.HasAllianceConflict(requester, recipient)) { code = "dip_offer_conflict"; return false; }
        // AoH2 responses reject a conflicting war plan, not a lack of personal corridor need.
        code = "dip_offer_compatible";
        return true;
    }

    internal void PrepareCommandResponse(GameplayActionRequest request)
    {
        commandResponse = null;
        if (!(request is DiplomaticActionRequest proposal) || proposal.Target == CountryManager.Instance?.PlayerTag
            || proposal.Kind != DiplomaticActionKind.NonAggression && proposal.Kind != DiplomaticActionKind.MilitaryAccess
                && proposal.Kind != DiplomaticActionKind.Alliance) return;
        if (owner == null || !owner.isActiveAndEnabled || owner.IsLoadingGame || owner.IsTransitioning || owner.HasTurnFailure
            || !owner.TryInitializeWorldRead() || !owner.WorldRead.IsReady) return;
        var type = Type(proposal.Kind);
        bool accepted = EvaluateIncoming(proposal.Actor, proposal.Target, type, out string code);
        if (owner == null || !owner.WorldRead.IsReady) return;
        commandResponse = new CommandResponse { requester = proposal.Actor, recipient = proposal.Target, type = type,
            accepted = accepted, code = code, turn = owner.CurrentTurn, session = owner.WorldRead.SessionId, version = FinanceWorldRevision.ReadValue };
    }
    internal void ClearCommandResponse() => commandResponse = null;
    bool TryWorld(string tag, out IWorldReadView world)
    {
        world = null;
        if (owner == null || !owner.isActiveAndEnabled || owner.IsLoadingGame || owner.IsTransitioning || owner.HasTurnFailure
            || !owner.TryInitializeWorldRead() || !owner.WorldRead.IsReady) return false;
        world = owner.WorldRead.CreateView(tag, () => owner != null && owner.isActiveAndEnabled
            && !owner.IsLoadingGame && !owner.IsTransitioning && owner.WorldRead.IsReady);
        return true;
    }

    internal void RecordIncoming(string requester, string recipient, DiplomaticAgreementType type, bool applied)
    {
        if (owner == null || recipient == CountryManager.Instance?.PlayerTag || owner.IsLoadingGame) return;
        // Bu bildirim gerçek Make*Core/RejectNotification sonucudur; CanMakeAgreement önizlemesi kaydedilmez.
        var input = new BotDecisionInput { CategoryCode = BotDiplomaticTuning.Category, ActionCode = "incoming_" + type,
            ReasonCode = applied ? "dip_offer_applied" : "dip_offer_rejected", TargetId = requester,
            Diplomatic = new BotDiplomaticDecisionSummary { incoming = true, accepted = applied,
                benefitCode = applied ? "dip_offer_applied" : "dip_offer_rejected" } };
        long id = memory.TryRecord(recipient, owner.CurrentTurn, input, BotDecisionChoice.Action, new GameplayActionCost());
        memory.TrySubmission(id, new GameplayActionOutcome(applied ? ActionOutcomeKind.Applied : ActionOutcomeKind.Rejected,
            applied ? new GameplayActionValidation(ActionFailure.None, "", new GameplayActionCost())
                : GameplayActionCommands.Reject(ActionFailure.AgreementRejected, "Teklif kabul edilmedi.")), preserveOuterSubmission: true);
    }

    internal void Process(BotCountryTurnContext context)
    {
        var state = memory.ReadDiplomacy(context.CountryTag);
        if (state.lastPolicyTurn == context.Turn) return;
        state.lastPolicyTurn = context.Turn; memory.WriteDiplomacy(context.CountryTag, state);
        var diplomacy = DiplomacyManager.Instance;
        if (diplomacy == null || context.Strategy == null) return;
        var world = context.World;
        var plans = context.Memory.ReadPlans();
        var personality = diplomacy.GetCountryPersonality(context.CountryTag);
        int activeCampaigns = diplomacy.ActiveRelationImprovementCount(context.CountryTag);
        int rivalLimit = Math.Min(2, Math.Max(1, world.OwnedProvinceIds.Count));
        int activeRivals = state.attempts.FindAll(a => a.action == DiplomaticActionKind.DeteriorateRelations
            && a.rejections == 0 && a.retryAfterTurn > context.Turn).Count;
        var adjacent = Neighbors(world);
        var partners = new SortedSet<string>(adjacent, StringComparer.Ordinal);
        diplomacy.CopyAgreementPartners(context.CountryTag, partners);
        // Bloke edilen geçişler önce; diğer adayların sırası 20 turda bir seed ile değişir.
        var ordered = new List<string>(partners);
        ordered.Sort((a, b) => {
            int accessOrder = (AccessNeed(world, plans, b) > 0).CompareTo(AccessNeed(world, plans, a) > 0);
            if (accessOrder != 0) return accessOrder;
            float left = DeterministicRandom.HashToUnit(context.Turn / 20, context.CountryTag + "|" + a, "diplomacy_order");
            float right = DeterministicRandom.HashToUnit(context.Turn / 20, context.CountryTag + "|" + b, "diplomacy_order");
            int order = left.CompareTo(right);
            return order != 0 ? order : string.CompareOrdinal(a, b);
        });
        Candidate best = null; var alternatives = new List<BotDecisionAlternative>();
        int examined = 0;
        foreach (string partner in ordered)
        {
            if (++examined > BotDiplomaticTuning.Partners) break;
            if (!world.TryGetCountry(partner, out var identity) || !identity.IsActive || Conflicts(plans, partner)) continue;
            var relation = world.GetRelationship(partner);
            if (relation.AtWar || diplomacy.IsEmbassyClosed(context.CountryTag, partner)) continue;
            float opinion = diplomacy.GetRelationScore(context.CountryTag, partner);
            float receivedOpinion = diplomacy.GetRelationScore(partner, context.CountryTag);
            var connection = diplomacy.GetScenarioConnection(context.CountryTag, partner);
            long access = AccessNeed(world, plans, partner);
            bool common = CommonWar(world, partner);
            bool allianceGoal = diplomacy.CanPursueAlliance(context.CountryTag, partner)
                && (common || personality.AllianceAffinity >= .5f && opinion > AoH2RelationRules.FriendlyEnter
                    && receivedOpinion > AoH2RelationRules.FriendlyEnter);
            DiplomaticActionKind desired; string benefit; double score;
            if (!relation.MilitaryAccess && (access > 0 || adjacent.Contains(partner) && common))
            {
                desired = !relation.Allied && common
                    && diplomacy.GetRelationScore(context.CountryTag, partner) >= DiplomacyManager.MinimumAllianceRelation
                    && diplomacy.GetRelationScore(partner, context.CountryTag) >= DiplomacyManager.MinimumAllianceRelation
                    ? DiplomaticActionKind.Alliance : DiplomaticActionKind.MilitaryAccess;
                benefit = desired == DiplomaticActionKind.Alliance ? "dip_allied_corridor" : "dip_access_route"; score = 80;
            }
            else if (!relation.Allied && !relation.NonAggression && adjacent.Contains(partner)
                && Exposure(world, context.Strategy.Posture))
            { desired = DiplomaticActionKind.NonAggression; benefit = "dip_exposure_reduction"; score = 55; }
            else if (!relation.Allied && adjacent.Contains(partner)
                && opinion >= DiplomacyManager.MinimumAllianceRelation && receivedOpinion >= DiplomacyManager.MinimumAllianceRelation)
            { desired = DiplomaticActionKind.Alliance; benefit = "dip_friendship_alliance"; score = 45; }
            else if (!relation.Trade && opinion >= 10 && receivedOpinion >= 10)
            { desired = DiplomaticActionKind.Trade; benefit = "dip_trade_partner"; score = 35; }
            else if (adjacent.Contains(partner) && !relation.Allied && !relation.NonAggression && !relation.Trade && !relation.MilitaryAccess
                && !common && !allianceGoal && activeRivals < rivalLimit && personality.Aggression >= .5f
                && (connection == DiplomaticConnectionKind.Rivalry || opinion < AoH2RelationRules.HatedBelow
                    || DeterministicRandom.HashToUnit(context.Turn / 20, context.CountryTag + "|" + partner, "rival_choice") < .45f)
                && opinion > BotDiplomaticTuning.WarRelationThreshold(context.CountryTag)
                && !diplomacy.HasWarReconsiderationCooldown(context.CountryTag, partner, context.Turn))
            { desired = DiplomaticActionKind.DeteriorateRelations; benefit = "dip_rival_pressure"; score = 30 + personality.Aggression * 10; }
            else if (!relation.Allied && (allianceGoal || adjacent.Contains(partner)
                && opinion <= 55 && receivedOpinion <= 55 && opinion >= AoH2RelationRules.HatedBelow
                && connection != DiplomaticConnectionKind.Rivalry && personality.AllianceAffinity >= .58f))
            { desired = DiplomaticActionKind.ImproveRelations;
                benefit = allianceGoal ? "dip_alliance_cultivation" : "dip_friendship_maintenance";
                score = (allianceGoal ? 30 : 15) + personality.AllianceAffinity * 5 + (common ? 10 : 0); }
            else continue;

            if (desired == DiplomaticActionKind.ImproveRelations
                && (activeCampaigns >= 1 || diplomacy.IsImprovingRelations(context.CountryTag, partner))) continue;

            int band = (int)Math.Floor(diplomacy.GetRelationScore(context.CountryTag, partner) / 10);
            BotDiplomaticAttempt prior = state.attempts.Find(a => a.targetTag == partner);
            if (prior == null && state.attempts.Count >= BotDiplomaticTuning.Partners
                && state.attempts.TrueForAll(a => context.Turn < a.retryAfterTurn)) continue;
            if (prior != null && (context.Turn < prior.retryAfterTurn
                || prior.rejections >= BotDiplomaticTuning.Attempts && prior.relationBand == band && prior.purposeCode == benefit))
            { AddAlternative(alternatives, partner, "dip_policy_cooldown"); continue; }
            var request = new DiplomaticActionRequest(context.CountryTag, partner, desired);
            var quote = context.Evaluate(request);
            if (!quote.Legal) { AddAlternative(alternatives, partner, "dip_ineligible"); continue; }
            bool relationshipAction = desired == DiplomaticActionKind.ImproveRelations || desired == DiplomaticActionKind.DeteriorateRelations;
            var response = relationshipAction ? quote : diplomacy.GetAgreementResponsePreview(request);
            // Stratejik ret ilişki harcamasıyla çözülmüş sayılmaz. Yalnız alıcı niyeti uyumluysa ilişki desteklenir.
            bool strategicInterest = !relationshipAction && EvaluateIncoming(context.CountryTag, partner, Type(desired), out _);
            if (!response.Legal)
            {
                if (!strategicInterest || !diplomacy.CanImprovementSupportAgreement(context.CountryTag, partner, Type(desired)))
                { AddAlternative(alternatives, partner, "dip_acceptance_unfavorable"); continue; }
                desired = DiplomaticActionKind.ImproveRelations; benefit = "dip_partner_maintenance"; score -= 20;
                if (activeCampaigns >= 1 || diplomacy.IsImprovingRelations(context.CountryTag, partner)) continue;
                relationshipAction = true;
                request = new DiplomaticActionRequest(context.CountryTag, partner, desired); quote = context.Evaluate(request);
                if (!quote.Legal) continue;
            }
            var candidate = new Candidate { target = partner, action = desired, benefit = benefit,
                cost = quote.Cost, score = score, needPlanId = access, acceptanceUnknown = relationshipAction };
            if (best == null || candidate.score > best.score) best = candidate;
        }
        if (best == null)
        {
            if (state.lastReason != "dip_no_supported_benefit") context.Memory.RecordWait(new BotDecisionInput {
                CategoryCode = BotDiplomaticTuning.Category, ActionCode = "diplomacy_pass", ReasonCode = "dip_no_supported_benefit",
                Alternatives = alternatives }, true);
            state.lastReason = "dip_no_supported_benefit"; memory.WriteDiplomacy(context.CountryTag, state); return;
        }
        var action = new DiplomaticActionRequest(context.CountryTag, best.target, best.action);
        var key = context.Commitments.CreateIdentity();
        var held = context.Commitments.Acquire(key, new BotCommitmentRequest { kind = BotCommitmentKind.Action,
            lifetime = BotCommitmentLifetime.Phase, priority = BotCommitmentPriority.Discretionary,
            purposeCode = BotDiplomaticTuning.Category, reasonCode = best.benefit,
            money = best.cost.Money, diplomacyPoints = best.cost.DiplomacyPoints });
        if (!held.Success) return;
        GameplayActionOutcome outcome;
        try { outcome = context.Commitments.Execute(key, action, best.cost, decision: new BotDecisionInput {
            CategoryCode = BotDiplomaticTuning.Category, ActionCode = best.action.ToString(), ReasonCode = best.benefit,
            TargetId = best.target, Alternatives = alternatives,
            Diplomatic = new BotDiplomaticDecisionSummary { benefitCode = best.benefit, needPlanId = best.needPlanId, acceptanceUnknown = best.acceptanceUnknown } }); }
        finally { if (context.Commitments.Inspect(key).Entry?.status == BotCommitmentStatus.Held) context.Commitments.Release(key); }
        bool accepted = outcome.Kind == ActionOutcomeKind.Applied || outcome.Kind == ActionOutcomeKind.Queued;
        state = memory.ReadDiplomacy(context.CountryTag);
        var attempt = state.attempts.Find(a => a.targetTag == best.target);
        if (attempt == null)
        {
            if (state.attempts.Count == BotDiplomaticTuning.Partners)
            {
                state.attempts.Sort((a, b) => {
                    int n = (context.Turn < a.retryAfterTurn).CompareTo(context.Turn < b.retryAfterTurn);
                    if (n == 0) n = a.attemptedTurn.CompareTo(b.attemptedTurn);
                    return n != 0 ? n : string.CompareOrdinal(a.targetTag, b.targetTag);
                });
                state.attempts.RemoveAt(0);
            }
            state.attempts.Add(attempt = new BotDiplomaticAttempt { targetTag = best.target });
        }
        attempt.rejections = accepted ? 0 : Math.Min(BotDiplomaticTuning.Attempts, attempt.rejections + 1);
        attempt.action = best.action; attempt.purposeCode = best.benefit; attempt.attemptedTurn = context.Turn;
        // Influence and rival objectives persist; neither becomes a new one-turn insult loop.
        int quietTurns = !accepted ? BotDiplomaticTuning.RetryTurns
            : best.action == DiplomaticActionKind.ImproveRelations ? AoH2RelationRules.ImprovementTurns
            : best.action == DiplomaticActionKind.DeteriorateRelations ? 8 + context.NextInt(8)
            : BotDiplomaticTuning.SuccessTurns;
        attempt.retryAfterTurn = (int)Math.Min(int.MaxValue, (long)context.Turn + quietTurns);
        attempt.relationBand = (int)Math.Floor(diplomacy.GetRelationScore(context.CountryTag, best.target) / 10);
        state.lastReason = best.benefit; memory.WriteDiplomacy(context.CountryTag, state);
    }
    static void AddAlternative(List<BotDecisionAlternative> list, string target, string code)
    { if (list.Count < BotMemoryLimits.Alternatives) list.Add(new BotDecisionAlternative { candidateId = target, rejectionCode = code }); }
    static DiplomaticAgreementType Type(DiplomaticActionKind action) => action == DiplomaticActionKind.Trade ? DiplomaticAgreementType.Trade
        : action == DiplomaticActionKind.Alliance ? DiplomaticAgreementType.Alliance
        : action == DiplomaticActionKind.MilitaryAccess ? DiplomaticAgreementType.MilitaryAccess : DiplomaticAgreementType.NonAggression;
}
