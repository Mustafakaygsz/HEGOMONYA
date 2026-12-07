using System;
using System.Collections.Generic;

// Aşama 3 iki çağrının sahibidir; değişiklikler Aşama 2 komutu ve Aşama 6 defterinden geçer.
internal sealed class BotPeaceRecovery
{
    readonly BotMemoryStore memory;
    internal BotPeaceRecovery(BotMemoryStore memory) { this.memory = memory; }
    internal const string PeaceCategory = "peace_negotiation";
    internal const string DemobilizationCategory = "demobilization";
    // İlk politika sınırlarıdır; oyun kuralı veya kalibre edilmiş denge değeri değildir.
    const int MaximumWars = 4;
    const int DemobilizationInterval = 5, MaximumDisband = 16;

    internal void Negotiate(BotCountryTurnContext context)
    {
        var warManager = WarManager.Instance;
        var diplomacy = DiplomacyManager.Instance;
        if (warManager == null || diplomacy == null || context.Strategy == null) return;
        var wars = new List<WorldStrategicWarRead>();
        context.World.CopyActiveWars(wars);
        wars.Sort((a, b) => string.CompareOrdinal(a.OpponentTag, b.OpponentTag));
        var continuity = memory.ReadPeace(context.CountryTag);
        for (int index = continuity.attempts.Count - 1; index >= 0; index--)
        {
            var old = continuity.attempts[index];
            if (!diplomacy.IsAtWar(context.CountryTag, old.opponentTag)
                || !warManager.TryGetPeaceConference(context.CountryTag, old.opponentTag, out var current)
                || current.startedTurn != old.startedTurn) continuity.attempts.RemoveAt(index);
        }
        memory.WritePeace(context.CountryTag, continuity);
        int considered = 0;
        foreach (var war in wars)
        {
            if (++considered > MaximumWars) break;
            if (!warManager.TryGetPeaceConference(context.CountryTag, war.OpponentTag, out var view)) continue;
            // Oyuncunun katıldığı masada şart sunma yetkisi oyuncudadır.
            // Bot teklifini oyuncuya ileten bir istek/yanıt komutu bulunmuyor.
            string player = CountryManager.Instance?.PlayerTag;
            if (view.firstTag == player || view.secondTag == player) continue;
            bool full = view.countryPoints > 0 && view.occupiedPoints == view.countryPoints;
            // Tam işgalde zorunlu konferansı ortak savaş aşaması çözer.
            if (full) continue;
            bool plea = !full && view.payerTag == context.CountryTag && warManager.CanPleadForPeace(view);
            if (!plea) continue;

            var prior = continuity.attempts.Find(x => x.opponentTag == war.OpponentTag && x.startedTurn == view.startedTurn);
            if (prior != null && context.Turn - prior.attemptedTurn < 5) continue;
            if (prior == null && continuity.attempts.Count >= BotPeacePolicyLimits.Attempts) continue;
            var terms = warManager.CreatePeaceTerms(view);
            terms.provinceIds = warManager.AutoSelectPeaceProvinces(view, view.budget);
            var request = new PeaceActionRequest(context.CountryTag, terms);
            var quote = context.Evaluate(request);
            if (!quote.Legal) continue;
            if (!HasPlanCapacity(context.Memory.ReadPlans())) continue;
            var references = new List<BotPlanReference> {
                new BotPlanReference { kind = BotReferenceKind.Relationship, countryTag = war.OpponentTag,
                    relationship = BotRelationshipRequirement.War,
                    intentCode = "peace_war_" + view.startedTurn }
            };
            long planId = context.Memory.CreatePlan(PeaceCategory, references);
            var attempt = new BotPeaceAttempt { opponentTag = war.OpponentTag,
                startedTurn = view.startedTurn, attemptedTurn = context.Turn,
                submission = BotSubmissionState.NotSubmitted, reasonCode = "peace_attempted" };
            if (prior != null) continuity.attempts.Remove(prior);
            continuity.attempts.Add(attempt);
            memory.WritePeace(context.CountryTag, continuity);
            var input = new BotDecisionInput { CategoryCode = PeaceCategory,
                ActionCode = "plead_for_peace",
                ReasonCode = "impending_defeat",
                PlanId = planId, SourceId = context.CountryTag, TargetId = war.OpponentTag,
                ExpectedOutcomeCode = "peace_application_uncertain", ExpectedValue = quote.Cost.DemandPoints,
                Peace = new BotPeaceDecisionSummary { opponentTag = war.OpponentTag, startedTurn = view.startedTurn,
                    budget = view.budget, demandPoints = quote.Cost.DemandPoints,
                    reparations = terms.reparations, militaryAccess = terms.militaryAccess,
                    nonAggression = terms.nonAggression, provinceIds = terms.provinceIds.GetRange(0, Math.Min(4, terms.provinceIds.Count)) } };
            var allocation = new BotCommitmentRequest { planId = planId, kind = BotCommitmentKind.Action,
                lifetime = BotCommitmentLifetime.Phase, priority = BotCommitmentPriority.Normal,
                purposeCode = PeaceCategory, reasonCode = input.ReasonCode,
                diplomacyPoints = quote.Cost.DiplomacyPoints, money = quote.Cost.Money };
            var key = context.Commitments.CreateIdentity();
            var held = context.Commitments.Acquire(key, allocation);
            if (!held.Success)
            {
                attempt.submission = BotSubmissionState.Rejected;
                attempt.reasonCode = "peace_resources_unavailable";
                memory.WritePeace(context.CountryTag, continuity);
                context.Memory.SetPlanStatus(planId, BotPlanStatus.Cancelled, "peace_resources_unavailable");
                continue;
            }
            // Execute işgali, bütçeyi, DP'yi ve tazminatı bütün set için yeniden değerlendirir.
            var outcome = context.Commitments.Execute(key, request, quote.Cost,
                BotCommitmentRejectionPolicy.Release, input);
            bool applied = outcome.Kind == ActionOutcomeKind.Applied
                && !diplomacy.IsAtWar(view.firstTag, view.secondTag);
            attempt.submission = applied ? BotSubmissionState.Applied
                : outcome.Kind == ActionOutcomeKind.Rejected ? BotSubmissionState.Rejected : BotSubmissionState.Unknown;
            attempt.reasonCode = applied ? "peace_applied" : "peace_rejected";
            memory.WritePeace(context.CountryTag, continuity);
            context.Memory.SetPlanStatus(planId, applied ? BotPlanStatus.Completed : BotPlanStatus.Cancelled,
                applied ? "peace_applied" : "peace_rejected");
            if (applied) return; // Sonraki Aşama 3 fazları terhisten önce savunmayı yeniler.
        }
    }

    static bool HasPlanCapacity(IReadOnlyList<BotPlanMemory> plans)
    {
        int open = 0;
        foreach (var plan in plans) if (!BotMemoryStore.Terminal(plan.status)) open++;
        return open < BotMemoryLimits.OpenPlans;
    }

    internal void Demobilize(BotCountryTurnContext context)
    {
        var strategy = context.Strategy;
        var defense = context.Defense;
        if (strategy == null || defense == null || strategy.Posture != BotStrategicPosture.Recovery
            || defense.Turn != context.Turn || defense.WorldSessionId != context.World.SessionId) return;
        var wars = new List<WorldStrategicWarRead>(); context.World.CopyActiveWars(wars);
        if (wars.Count != 0 || strategy.Evidence.Wars != 0) return;
        var evidence = strategy.Evidence;
        // AoH2 armyOverBudget_Disband: an affordable army is retained, even if large.
        bool costly = evidence.MilitaryShortfall > 0 || evidence.NetCashFlow < 0;
        if (!costly || evidence.PressureShare > 0 || defense.ProductionNeed > 0) return;
        var plans = context.Memory.ReadPlans();
        var continuity = memory.ReadPeace(context.CountryTag);
        if (continuity.lastDemobilizationTurn > 0
            && context.Turn - continuity.lastDemobilizationTurn < DemobilizationInterval) return;
        foreach (var plan in plans)
        {
            if (!BotMemoryStore.Terminal(plan.status) && (plan.frontOperation != null || plan.naval != null
                || plan.escort != null || plan.joint != null || plan.preparation != null)) return;
        }
        if (!HasPlanCapacity(plans)) return;
        var army = ArmyManager.Instance;
        if (army == null) return;
        long totalLand = 0;
        bool transported = false;
        foreach (var unit in context.World.OwnUnits)
        { if (!unit.IsAtSea) totalLand += unit.Amount; else transported |= unit.IsTransport && unit.Amount > 0; }
        WorldUnitRead? choice = null;
        int quantity = 0;
        double bestScore = 0;
        foreach (var province in defense.Provinces)
        {
            if (!province.OwnStack.HasValue || province.Uncertainty != BotDefenseUncertainty.None
                || province.Threats.Count > 0 || province.ReleasableQuantity < 2
                || (province.Roles & BotProvinceRole.Interior) == 0
                || (province.Roles & (BotProvinceRole.Capital | BotProvinceRole.Occupied
                    | BotProvinceRole.ActiveRebellion | BotProvinceRole.Unrest | BotProvinceRole.Coastal)) != 0) continue;
            var unit = province.OwnStack.Value;
            if (!context.World.TryGetProvince(unit.ProvinceId, out var location)
                || location.OwnerTag != context.CountryTag || location.ControllerTag != context.CountryTag) continue;
            var scope = new BotForceRequirement { provinceId = unit.ProvinceId, tier = unit.Tier,
                experienceTier = unit.ExperienceTier };
            if (!context.Commitments.InspectForce(scope, out int free).Success) continue;
            int count = Math.Min(MaximumDisband, Math.Min(free, province.ReleasableQuantity));
            count = (int)Math.Min(count, Math.Max(0L,
                totalLand - Math.Max(8L, (long)context.World.OwnedProvinceIds.Count * 2)));
            count = Math.Min(count, Math.Max(0, unit.Amount / 4));
            if (count < 1) continue;
            var request = new DisbandActionRequest(context.CountryTag, unit.ProvinceId, count, unit.Tier);
            var quote = context.Evaluate(request);
            if (!quote.Legal || quote.Cost.MaintenanceDelta >= 0) continue;
            double score = -quote.Cost.MaintenanceDelta * 4
                - MilitaryTierRules.UnitCost(unit.Tier, false) * count * .03
                - unit.ExperienceTier * count * .5;
            if (score > bestScore) { bestScore = score; choice = unit; quantity = count; }
        }
        // Deniz dağıtması desteklenen tek filo azaltma işlemidir; muharip yığın kara yükü taşımaz.
        if (!choice.HasValue && !transported && context.World.CoastalProvinceIds.Count == 0)
            foreach (var unit in context.World.OwnUnits)
            {
                if (!unit.IsAtSea || unit.IsTransport || unit.Amount < 4) continue;
                var scope = new BotForceRequirement { provinceId = unit.ProvinceId, tier = unit.Tier,
                    experienceTier = unit.ExperienceTier, atSea = true, transport = false };
                if (!context.Commitments.InspectNavalForce(scope, out int free).Success) continue;
                int count = Math.Min(MaximumDisband, Math.Min(free, unit.Amount / 4));
                if (count < 1) continue;
                var quote = context.Evaluate(new DisbandActionRequest(context.CountryTag, unit.ProvinceId, count, unit.Tier));
                if (!quote.Legal || quote.Cost.MaintenanceDelta >= 0) continue;
                choice = unit; quantity = count; break;
            }
        if (!choice.HasValue || quantity <= 0) return;
        var selected = choice.Value;
        var disband = new DisbandActionRequest(context.CountryTag, selected.ProvinceId, quantity, selected.Tier);
        var finalQuote = context.Evaluate(disband);
        if (!finalQuote.Legal || finalQuote.Cost.MaintenanceDelta >= 0) return;
        long planId = context.Memory.CreatePlan(DemobilizationCategory, new[] {
            new BotPlanReference { kind = BotReferenceKind.OwnStackLocation, entityId = selected.ProvinceId,
                countryTag = context.CountryTag, atSea = selected.IsAtSea, intentCode = "excess_force" }
        });
        var input = new BotDecisionInput { CategoryCode = DemobilizationCategory,
            ActionCode = selected.IsAtSea ? "disband_combat_fleet" : "disband_land",
            ReasonCode = selected.IsAtSea ? "peace_landlocked_fleet" : "peace_excess_land",
            PlanId = planId, SourceId = selected.ProvinceId,
            ExpectedOutcomeCode = "demobilization_application_uncertain", ExpectedValue = quantity,
            Peace = new BotPeaceDecisionSummary { quantity = quantity, atSea = selected.IsAtSea,
                maintenanceDelta = finalQuote.Cost.MaintenanceDelta } };
        var allocation = new BotCommitmentRequest { planId = planId, kind = BotCommitmentKind.Action,
            lifetime = BotCommitmentLifetime.Phase, priority = BotCommitmentPriority.Discretionary,
            purposeCode = DemobilizationCategory, reasonCode = input.ReasonCode,
            movementPoints = finalQuote.Cost.MovementPoints };
        allocation.forces.Add(new BotForceRequirement { provinceId = selected.ProvinceId,
            quantity = quantity, tier = selected.Tier, experienceTier = selected.ExperienceTier,
            atSea = selected.IsAtSea, transport = false });
        var key = context.Commitments.CreateIdentity();
        continuity.lastDemobilizationTurn = context.Turn;
        memory.WritePeace(context.CountryTag, continuity);
        if (!context.Commitments.Acquire(key, allocation).Success)
        { context.Memory.SetPlanStatus(planId, BotPlanStatus.Cancelled, "peace_resources_unavailable"); return; }
        var result = context.Commitments.Execute(key, disband, finalQuote.Cost,
            BotCommitmentRejectionPolicy.Release, input);
        context.Memory.SetPlanStatus(planId, result.Kind == ActionOutcomeKind.Applied
            ? BotPlanStatus.Completed : BotPlanStatus.Cancelled,
            result.Kind == ActionOutcomeKind.Applied ? "demobilization_applied" : "demobilization_rejected");
    }
}

internal static class BotPeaceExplanation
{
    internal static string Format(BotPeaceDecisionSummary data)
    {
        if (data == null) return "";
        if (data.quantity > 0)
            return " Azaltılan kuvvet: " + data.quantity + (data.atSea ? " muharip deniz birimi" : " kara askeri")
                + "; hesaplanan bakım değişimi: " + data.maintenanceDelta.ToString("0.####") + ".";
        return " Savaş başlangıç turu: " + data.startedTurn + "; talep edilen vilayetler: "
            + (data.provinceIds.Count == 0 ? "yok" : string.Join(", ", data.provinceIds))
            + "; müzakere puanı: " + data.demandPoints + "/" + data.budget
            + (data.reparations ? "; tazminat" : "")
            + (data.militaryAccess ? "; askeri geçiş" : "")
            + (data.nonAggression ? "; saldırmazlık" : "") + ". Kabul/uygulama ayrı doğrulanır.";
    }
    internal static string Reason(string code)
    {
        switch (code)
        {
            case "peace_occupied_gain": return "Yetkili konferansta gözlenen, savunulabilir işgal kazanımı için sınırlı talep seçildi; uygulama yeniden doğrulanır.";
            case "peace_recovery_need": return "Savaş yükü ve mevcut savunma/ekonomi durumu beyaz barışı destekliyor.";
            case "peace_war_option_preferred": return "Mevcut savunma, kayıp, ekonomi ve harekât kanıtı bu masada barışı yeterince desteklemiyor; savaş sürüyor.";
            case "peace_excess_land": return "Güncel savunma ve taahhütlerden arta kalan kara kuvvetinin sınırlı bölümü dağıtıldı.";
            case "peace_landlocked_fleet": return "Kıyı, savaş, taşıma ve aktif deniz görevi olmayan muharip yığının sınırlı bölümü kaldırıldı.";
            case "peace_applied": return "Barış ortak oyun komutuyla uygulandı; ilgili savaşın bittiği doğrulandı.";
            case "peace_rejected": return "Barış komutu reddedildi; aynı savaş için otomatik tekrar yok.";
            case "demobilization_applied": return "Birim azaltma ortak oyun komutuyla uygulandı.";
            case "demobilization_rejected": return "Birim azaltma yeniden doğrulamada reddedildi.";
            default: return "Barış ve toparlanma gerekçesi: " + code;
        }
    }
}
