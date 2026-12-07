using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// HEGOMONYA Aşama 16: Otonom bina inşası, yükseltmesi, AR-GE/nüfus yatırımları
/// ve birim açılış zincirlerini (Unit Unlock Chains) yöneten politika sınıfı.
/// Tek sahibi BotTurnLifecycle'dır.
/// </summary>
internal sealed class BotDevelopmentPolicy
{
    readonly TurnManager owner;

    internal BotDevelopmentPolicy(TurnManager owner)
    {
        this.owner = owner;
    }

    internal void PrepareMilitaryBudget(BotCountryTurnContext context)
    {
        using var timing = owner.Performance.Measure("BotDevelopmentPolicy.PrepareMilitaryBudget", context.CountryTag);
        if (owner?.economyManager == null || context?.Strategy == null || !context.World.IsReady) return;
        var economy = BuildEconomyContext(context);
        if (economy != null && economy.isAtWar)
        {
            var adjustments = new List<BotDevelopmentCandidate>();
            AddResearchFundingCandidate(context, economy, adjustments);
            AddPopulationInvestmentCandidate(context, economy, adjustments);
            foreach (var adjustment in adjustments) if (adjustment.targetRate < adjustment.currentRate)
                ExecuteCandidate(context, economy, adjustment);
            economy = BuildEconomyContext(context);
        }
        if (economy != null && Build.Instance != null)
        {
            ReconcileUnlockChains(context, economy);
            ConsiderNewUnlockChain(context, economy);
        }
        context.SpendingArbitrator?.PrepareMilitaryBudget(context, economy);
        var envelope = context.SpendingArbitrator?.GetEnvelope(context);
        if (envelope != null && economy != null && economy.isAtWar) envelope.wartimeBudgetAdjusted = true;
        if (economy == null || economy.isAtWar || envelope == null || envelope.distressActive || Build.Instance == null) return;
        var candidate = PickBestCandidate(GenerateCandidates(context, economy, out _), isSlider: false);
        if (candidate == null) return;
        var quote = context.Evaluate(new BuildingActionRequest(context.CountryTag, candidate.provinceId, candidate.building, candidate.targetLevel));
        if (quote.Legal)
        {
            // Asgari savunma eksikken üretim HP'sini koru; açık kapanınca altyapı da ilerleyebilsin.
            float available = context.Commitments.InspectAvailability().MovementPoints;
            bool defenseNeeded = context.Defense != null && context.Defense.ProductionNeed > 0;
            envelope.developmentMovementReserve = !defenseNeeded
                || available >= quote.Cost.MovementPoints + MilitaryTierRules.RecruitmentHP(3, true)
                ? quote.Cost.MovementPoints : 0;
        }
    }

    BotDevelopmentPlan ActiveUnlockChain(BotCountryTurnContext context)
    {
        foreach (var plan in context.Memory.ReadPlans())
            if (plan.status == BotPlanStatus.Active && plan.development != null && plan.development.isUnitUnlockChain)
                return plan.development;
        return null;
    }

    internal void Process(BotCountryTurnContext context)
    {
        if (owner == null || owner.economyManager == null || Build.Instance == null
            || context?.Strategy == null || context.World == null || !context.World.IsReady)
        {
            context?.Memory?.RecordWait(new BotDecisionInput
            {
                CategoryCode = "development",
                ActionCode = "development_pass",
                ReasonCode = "dev_no_affordable_candidate"
            }, true);
            return;
        }

        var econCtx = BuildEconomyContext(context);
        if (econCtx == null)
        {
            context.Memory.RecordWait(new BotDecisionInput
            {
                CategoryCode = "development",
                ActionCode = "development_pass",
                ReasonCode = "dev_no_affordable_candidate"
            }, true);
            return;
        }

        var env = context.SpendingArbitrator?.GetEnvelope(context);
        if (env != null) env.distressActive |= econCtx.isDistressed;

        // 1. Mali Kriz (Distress) Kontrolü — Kriz varsa önce ihtiyari sürgüler kısılır; yalnız acil sınır kalesi değerlendirilebilir
        if (env != null && env.distressActive)
        {
            string mitigationCode = null;
            bool mitigated = !env.militaryBudgetPrepared
                && context.SpendingArbitrator.TryMitigateDistress(context, econCtx, out mitigationCode);
            bool builtEmergencyCastle = false;
            if (env.emergencyDefenseEarmark > 0)
            {
                var emergencyCandidates = new List<BotDevelopmentCandidate>();
                AddEmergencyFrontierCastleCandidates(context, econCtx, emergencyCandidates);
                BotDevelopmentCandidate bestEmergency = PickBestCandidate(emergencyCandidates, isSlider: false);
                if (bestEmergency != null)
                {
                    builtEmergencyCastle = ExecuteCandidate(context, econCtx, bestEmergency);
                }
            }

            if (!mitigated && !builtEmergencyCastle)
            {
                RecordWaitWithSummary(context, econCtx, env, mitigationCode ?? "dev_distress_active");
            }
            return;
        }

        // 2. Mevcut Birim Açılış Zincirlerini Uzlaştır ve İlerlet
        ReconcileUnlockChains(context, econCtx);

        // 3. İhtiyaç Halinde Yeni Birim Açılış Zinciri Planla (Kara T2/T3 ve Gemi T1/T2/T3)
        ConsiderNewUnlockChain(context, econCtx);

        // 4. Sınırlı Aday Listesi Üret (En fazla 16 aday)
        var candidates = GenerateCandidates(context, econCtx, out string emptyReasonCode);
        if (candidates.Count == 0)
        {
            RecordWaitWithSummary(context, econCtx, env, emptyReasonCode ?? "dev_no_affordable_candidate");
            return;
        }

        // Sürgü bir kez; inşaatlar gerçek para/HP ve güncel adaylar tükenene kadar ilerler.
        BotDevelopmentCandidate chosenSlider = PickBestCandidate(candidates, isSlider: true);

        bool anyExecuted = false;
        if (chosenSlider != null)
        {
            if (ExecuteCandidate(context, econCtx, chosenSlider))
            {
                anyExecuted = true;
                if (chosenSlider.actionKind == BotDevelopmentActionKind.ChangeResearchFunding)
                    econCtx.currentResearchRate = chosenSlider.targetRate;
                else if (chosenSlider.actionKind == BotDevelopmentActionKind.ChangePopulationInvestment)
                    econCtx.currentPopulationRate = chosenSlider.targetRate;
            }
        }

        while (context.Commitments.InspectAvailability().MovementPoints > 0)
        {
            econCtx = BuildEconomyContext(context);
            if (econCtx == null || econCtx.isDistressed) break;
            var chosenBuilding = PickBestCandidate(GenerateCandidates(context, econCtx, out _), isSlider: false);
            if (chosenBuilding == null || !ExecuteCandidate(context, econCtx, chosenBuilding)) break;
            anyExecuted = true;
        }

        if (!anyExecuted)
        {
            RecordWaitWithSummary(context, econCtx, env, emptyReasonCode ?? "dev_no_affordable_candidate");
        }
    }

    static BotDevelopmentCandidate PickBestCandidate(List<BotDevelopmentCandidate> candidates, bool isSlider)
    {
        BotDevelopmentCandidate best = null;
        double bestScore = double.NegativeInfinity;
        for (int i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            bool cIsSlider = c.actionKind == BotDevelopmentActionKind.ChangeResearchFunding
                || c.actionKind == BotDevelopmentActionKind.ChangePopulationInvestment;
            if (cIsSlider != isSlider) continue;
            if (c.score > bestScore)
            {
                bestScore = c.score;
                best = c;
            }
        }
        return best;
    }

    void RecordWaitWithSummary(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx, BotSpendingEnvelope env, string reasonCode)
    {
        var summary = new BotDevelopmentDecisionSummary
        {
            posture = econCtx.posture,
            actionKind = BotDevelopmentActionKind.None,
            currentRate = econCtx.currentResearchRate,
            targetRate = econCtx.currentResearchRate,
            immediateCost = 0,
            maintenanceDelta = 0,
            deferredCost = 0,
            buildTurns = 0,
            gross = econCtx.grossIncome,
            net = econCtx.netIncome,
            treasury = econCtx.treasury,
            planningMoney = econCtx.planningMoney,
            protectedMoney = econCtx.protectedMoney,
            score = 0,
            paybackTurns = 0,
            emergencyDefenseFundProtected = env != null && env.emergencyDefenseEarmark > 0,
            financialDistressActive = econCtx.isDistressed
        };

        context.Memory.RecordWait(new BotDecisionInput
        {
            CategoryCode = "development",
            ActionCode = "development_pass",
            ReasonCode = reasonCode ?? "dev_no_affordable_candidate",
            Development = summary
        }, true);
    }

    BotDevelopmentEconomyContext BuildEconomyContext(BotCountryTurnContext context)
    {
        using var timing = owner.Performance.Measure("BotDevelopmentPolicy.BuildEconomyContext", context.CountryTag);
        string tag = context.CountryTag;
        var finance = owner.economyManager.GetCountryFinancePlan(tag);
        var budget = owner.economyManager.GetManagementBudget(tag);
        var researchState = owner.economyManager.GetResearchState(tag);
        var availability = context.Commitments.InspectAvailability();
        var prodEcon = context.World.GetOwnProductionEconomy();

        double treasury = owner.economyManager.GetTreasury(tag);
        double net = finance != null ? finance.CashAfterDebt : 0;
        double gross = owner.economyManager.GetIncomeBreakdown(tag).StandardIncome;
        double queuedUpkeep = Math.Max(0, prodEcon.CompletedQueueUpkeep - (finance?.MilitaryDue ?? 0));

        bool isDistressed = false;
        double burn = -(net - queuedUpkeep);
        double runway = burn > 1e-6 ? treasury / burn : 1e9;
        if ((finance != null && finance.MilitaryShortfall > 1e-6) || treasury < 0
            || (net - queuedUpkeep < 0 && (runway < BotProductionTuning.EmergencyRunwayTurns || treasury < 5.0)))
        {
            isDistressed = true;
        }

        return new BotDevelopmentEconomyContext
        {
            countryTag = tag,
            turn = context.Turn,
            treasury = treasury,
            grossIncome = gross,
            netIncome = net - queuedUpkeep,
            planningMoney = availability.Money,
            protectedMoney = availability.ProtectedMoney,
            actionMoney = availability.ActionMoney,
            existingBuildingUpkeep = finance?.Income.BuildingUpkeep ?? 0,
            existingArmyUpkeep = finance?.MilitaryDue ?? 0,
            projectedQueuedUpkeep = queuedUpkeep,
            currentResearchRate = budget.researchRate,
            currentPopulationRate = budget.populationRate,
            currentResearchScore = researchState?.score ?? 1.0,
            immediateDeficit = Math.Max(0, -(net - queuedUpkeep)),
            isDistressed = isDistressed,
            isAtWar = context.Strategy?.Evidence?.Wars > 0 || context.IsPreparingForWar,
            posture = context.Strategy?.Posture ?? BotStrategicPosture.Development
        };
    }

    void ReconcileUnlockChains(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx)
    {
        using var timing = owner.Performance.Measure("BotDevelopmentPolicy.ReconcileUnlockChains", context.CountryTag);
        var plans = context.Memory.ReadPlans();
        if (plans == null) return;

        foreach (var plan in plans)
        {
            if (plan.status != BotPlanStatus.Active || plan.development == null || !plan.development.isUnitUnlockChain)
                continue;

            var chain = plan.development;
            // Eski kayıtlardaki erken planlar, henüz araştırılmamış birimde odağı kilitlemesin.
            if (!ResearchRules.Unlocked(econCtx.currentResearchScore, ResearchRules.UnitThreshold(chain.targetTier, chain.isShip)))
            {
                chain.status = BotDevelopmentPlanStatus.Abandoned;
                context.Memory.UpdateDevelopment(plan.id, chain);
                context.Memory.SetPlanStatus(plan.id, BotPlanStatus.Cancelled, "dev_chain_abandoned");
                continue;
            }
            if (chain.steps == null || chain.steps.Count == 0)
            {
                chain.status = BotDevelopmentPlanStatus.Completed;
                context.Memory.UpdateDevelopment(plan.id, chain);
                context.Memory.SetPlanStatus(plan.id, BotPlanStatus.Completed, "dev_chain_completed");
                continue;
            }

            // Hedef vilayetlerin hukuki sahiplik, kontrol ve isyan durumunu doğrula
            bool provinceValid = IsProvinceOwnedAndControlled(context, chain.targetProvinceId);
            if (provinceValid)
            {
                for (int i = 0; i < chain.steps.Count; i++)
                {
                    var s = chain.steps[i];
                    if ((s.kind == BotUnlockStepKind.BuildingConstruction || s.kind == BotUnlockStepKind.BuildingUpgrade)
                        && !IsProvinceOwnedAndControlled(context, s.provinceId))
                    {
                        provinceValid = false;
                        break;
                    }
                }
            }

            if (!provinceValid)
            {
                chain.status = BotDevelopmentPlanStatus.Abandoned;
                context.Memory.UpdateDevelopment(plan.id, chain);
                context.Memory.SetPlanStatus(plan.id, BotPlanStatus.Cancelled, "dev_chain_abandoned");
                continue;
            }

            bool anyProgressOrActiveWork = false;
            for (int i = 0; i < chain.steps.Count; i++)
            {
                var step = chain.steps[i];
                if (step.completed) continue;

                bool stepDone = false;
                if (step.kind == BotUnlockStepKind.ResearchScore)
                {
                    step.targetResearchScore = ResearchRules.UnitThreshold(chain.targetTier, chain.isShip);
                    stepDone = ResearchRules.Unlocked((float)econCtx.currentResearchScore, (float)step.targetResearchScore);
                    if (!stepDone && econCtx.currentResearchRate > 0.01)
                        anyProgressOrActiveWork = true;
                }
                else if (step.kind == BotUnlockStepKind.BuildingConstruction || step.kind == BotUnlockStepKind.BuildingUpgrade)
                {
                    int currentLevel = GetCompletedBuildingLevel(context, step.provinceId, step.building);
                    stepDone = currentLevel >= step.targetLevel;
                    if (!stepDone && IsBuildingConstructing(context, step.provinceId, step.building))
                        anyProgressOrActiveWork = true;
                }

                if (stepDone)
                {
                    step.completed = true;
                    anyProgressOrActiveWork = true;
                }
            }

            while (chain.currentStepIndex < chain.steps.Count && chain.steps[chain.currentStepIndex].completed)
            {
                chain.currentStepIndex++;
            }

            if (chain.currentStepIndex >= chain.steps.Count)
            {
                chain.status = BotDevelopmentPlanStatus.Completed;
                chain.lastActiveTurn = context.Turn;
                context.Memory.UpdateDevelopment(plan.id, chain);
                context.Memory.SetPlanStatus(plan.id, BotPlanStatus.Completed, "dev_chain_completed");
                continue;
            }

            if (!anyProgressOrActiveWork && !econCtx.isAtWar && Build.Instance != null
                && !IsChainSustainable(context, econCtx, chain.targetTier, chain.isShip, chain.targetProvinceId, out _, out _))
            {
                chain.status = BotDevelopmentPlanStatus.Abandoned;
                context.Memory.UpdateDevelopment(plan.id, chain);
                context.Memory.SetPlanStatus(plan.id, BotPlanStatus.Cancelled, "dev_chain_abandoned");
                continue;
            }

            if (anyProgressOrActiveWork)
            {
                chain.lastActiveTurn = context.Turn;
                chain.status = BotDevelopmentPlanStatus.Active;
                context.Memory.UpdateDevelopment(plan.id, chain);
            }
            else
            {
                // Para veya barış beklemek hedefi düşürmez; tesisler tamamlanana kadar aynı plan sürer.
                chain.status = econCtx.planningMoney < 24.0
                    ? BotDevelopmentPlanStatus.AwaitingBudget
                    : BotDevelopmentPlanStatus.AwaitingPrerequisites;
                context.Memory.UpdateDevelopment(plan.id, chain);
            }
        }
    }

    void ConsiderNewUnlockChain(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx)
    {
        using var timing = owner.Performance.Measure("BotDevelopmentPolicy.ConsiderNewUnlockChain", context.CountryTag);
        // Yeni altyapı yalnız barışta ve araştırması açılmış birlik için hazırlanır.
        if (econCtx.isAtWar || ActiveUnlockChain(context) != null) return;

        // Araştırması hazır en yüksek seviye kalıcı hedeftir; harcama her bina adımında ayrıca doğrulanır.
        for (int tier = 3; tier >= 2; tier--)
        {
            if (!ResearchRules.Unlocked(econCtx.currentResearchScore, ResearchRules.UnitThreshold(tier, false))
                || HasCapableProvince(context, tier, isShip: false)) continue;
            string landProvinceId = FindBestLandChainProvince(context, tier);
            if (!string.IsNullOrEmpty(landProvinceId))
            {
                if (!IsChainSustainable(context, econCtx, tier, isShip: false, landProvinceId,
                    out double totalCost, out double recurringUpkeep)) continue;
                CreateUnitUnlockChain(context, econCtx, tier, isShip: false, landProvinceId, totalCost, recurringUpkeep);
                return;
            }
        }

        // Kıyısı olan ülke, deniz savaşı planı beklemeden araştırılmış gemi altyapısını hazırlar.
        if (context.World.CoastalProvinceIds.Count > 0)
        {
            for (int tier = 3; tier >= 1; tier--)
            {
                if (!ResearchRules.Unlocked(econCtx.currentResearchScore, ResearchRules.UnitThreshold(tier, true))
                    || HasCapableProvince(context, tier, isShip: true)) continue;
                string portProvinceId = FindBestPortProvince(context, tier);
                if (!string.IsNullOrEmpty(portProvinceId))
                {
                    if (!IsChainSustainable(context, econCtx, tier, isShip: true, portProvinceId,
                        out double totalCost, out double recurringUpkeep)) continue;
                    CreateUnitUnlockChain(context, econCtx, tier, isShip: true, portProvinceId, totalCost, recurringUpkeep);
                    return;
                }
            }
        }
    }

    static readonly BuildingKind[] LandChainBuildings = { BuildingKind.Headquarters, BuildingKind.Castle, BuildingKind.Watchtower };
    static readonly BuildingKind[] ShipChainBuildings = { BuildingKind.Port, BuildingKind.Headquarters, BuildingKind.Lighthouse };

    bool HasCapableProvince(BotCountryTurnContext context, int tier, bool isShip)
    {
        var facilities = isShip ? ShipChainBuildings : LandChainBuildings;
        var sourceList = isShip ? context.World.CoastalProvinceIds : context.World.OwnedProvinceIds;
        for (int i = 0; i < sourceList.Count; i++)
        {
            string id = sourceList[i];
            if (!IsProvinceOwnedAndControlled(context, id)) continue;
            if (isShip && context.World.GetTopology(id)?.IsCoastal != true) continue;

            bool allMet = true;
            for (int b = 0; b < facilities.Length; b++)
            {
                BuildingKind kind = facilities[b];
                int req = MilitaryTierRules.RequiredLevel(tier, isShip, kind);
                if (req > 0 && GetCompletedBuildingLevel(context, id, kind) < req)
                {
                    allMet = false;
                    break;
                }
            }
            if (allMet) return true;
        }
        return false;
    }

    bool IsChainSustainable(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx,
        int tier, bool isShip, string provinceId, out double estimatedTotalCost, out double estimatedRecurringUpkeep)
    {
        estimatedTotalCost = 0;
        estimatedRecurringUpkeep = 0;

        var facilities = isShip ? ShipChainBuildings : LandChainBuildings;
        for (int i = 0; i < facilities.Length; i++)
        {
            BuildingKind kind = facilities[i];
            int reqLevel = MilitaryTierRules.RequiredLevel(tier, isShip, kind);
            int curLevel = GetCompletedBuildingLevel(context, provinceId, kind);
            if (curLevel >= reqLevel) continue;

            var quote = Build.Instance.GetQuote(provinceId, kind, context.CountryTag, curLevel > 0);
            double countryEconomy = owner.economyManager.GetTotalEconomyExact(context.CountryTag);
            for (int lv = curLevel + 1; lv <= reqLevel; lv++)
            {
                estimatedTotalCost += EconomyRules.BuildingPrice(countryEconomy, kind, quote.ordinal, lv - 1) * .5d;
            }
            double maintenanceScale = econCtx.grossIncome * EconomyRules.Settings.BuildingUpkeepValueRate;
            double maintDelta = maintenanceScale * (CountryFinanceRules.MaintenanceValue(kind, reqLevel)
                - CountryFinanceRules.MaintenanceValue(kind, curLevel));
            estimatedRecurringUpkeep += Math.Max(0.0, maintDelta);
        }

        // Açılış sonrası örnek birim üretim ve bakım yükü (Aşama 16 İş Paketi I: 8 kara askeri veya 1 savaş gemisi)
        int sampleUnits = isShip ? 1 : 8;
        double unitPurchaseCost = sampleUnits * (double)MilitaryTierRules.UnitCost(tier, isShip);
        var prodEcon = context.World.GetOwnProductionEconomy();
        double unitRecurringUpkeep = Math.Max(0d,
            prodEcon.WithAdditional(sampleUnits, tier, isShip) - prodEcon.CompletedQueueUpkeep);

        estimatedTotalCost += unitPurchaseCost;
        estimatedRecurringUpkeep += unitRecurringUpkeep;

        double requiredNetMargin = econCtx.grossIncome * 0.05;
        bool upkeepSustainable = econCtx.netIncome - estimatedRecurringUpkeep >= requiredNetMargin;
        bool hasInitialCapital = econCtx.planningMoney >= Math.Min(35.0, estimatedTotalCost * 0.20)
            || econCtx.netIncome >= 6.0;

        return upkeepSustainable && hasInitialCapital;
    }

    void CreateUnitUnlockChain(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx,
        int tier, bool isShip, string provinceId, double estimatedTotalCost, double estimatedRecurringUpkeep)
    {
        var steps = new List<BotUnlockStep>();
        var facilities = isShip ? ShipChainBuildings : LandChainBuildings;

        // 1. Gerekli en yüksek araştırma eşiğini (birim eşiği + gerekli tüm bina seviyesi eşikleri) hesapla
        double requiredResearchScore = ResearchRules.UnitThreshold(tier, isShip);
        for (int i = 0; i < facilities.Length; i++)
        {
            BuildingKind kind = facilities[i];
            int reqLevel = MilitaryTierRules.RequiredLevel(tier, isShip, kind);
            int curLevel = GetCompletedBuildingLevel(context, provinceId, kind);
            if (curLevel < reqLevel)
            {
                double bThreshold = ResearchRules.BuildingThreshold(kind, reqLevel);
                if (bThreshold > requiredResearchScore)
                    requiredResearchScore = bThreshold;
            }
        }

        if (!ResearchRules.Unlocked((float)econCtx.currentResearchScore, requiredResearchScore))
        {
            steps.Add(new BotUnlockStep
            {
                kind = BotUnlockStepKind.ResearchScore,
                targetResearchScore = requiredResearchScore,
                provinceId = provinceId
            });
        }

        // 2. Tüm gerekli tesisler aynı hedef vilayette (provinceId) kurulur (ArmyManager.CanProduceMilitaryUnitConditions kuralı)
        for (int i = 0; i < facilities.Length; i++)
        {
            BuildingKind kind = facilities[i];
            int reqLevel = MilitaryTierRules.RequiredLevel(tier, isShip, kind);
            int curLevel = GetCompletedBuildingLevel(context, provinceId, kind);
            for (int lv = curLevel + 1; lv <= reqLevel; lv++)
            {
                if (steps.Count >= BotDevelopmentTuning.MaxChainSteps) break;
                steps.Add(new BotUnlockStep
                {
                    kind = lv == 1 ? BotUnlockStepKind.BuildingConstruction : BotUnlockStepKind.BuildingUpgrade,
                    building = kind,
                    targetLevel = lv,
                    provinceId = provinceId
                });
            }
        }

        if (steps.Count == 0) return;

        string domainLabel = isShip ? "ship" : "land";
        string purposeCode = "unlock_" + domainLabel + "_tier_" + tier;
        var chain = new BotDevelopmentPlan
        {
            planId = "chain_" + domainLabel + "_t" + tier + "_" + context.Turn,
            countryTag = context.CountryTag,
            isUnitUnlockChain = true,
            targetTier = tier,
            isShip = isShip,
            targetProvinceId = provinceId,
            targetResearchRate = Math.Min(BotDevelopmentTuning.MaxChainResearchRate,
                Math.Max(econCtx.currentResearchRate, BotDevelopmentTuning.DefaultPeaceResearchRate)),
            targetPopulationRate = econCtx.currentPopulationRate,
            status = BotDevelopmentPlanStatus.Active,
            currentStepIndex = 0,
            steps = steps,
            estimatedTotalCost = estimatedTotalCost,
            estimatedRecurringUpkeep = estimatedRecurringUpkeep,
            purposeCode = purposeCode,
            createdTurn = context.Turn,
            lastActiveTurn = context.Turn
        };

        var refs = new List<BotPlanReference>
        {
            new BotPlanReference { kind = BotReferenceKind.Province, entityId = provinceId, intentCode = isShip ? "port_base" : "chain_base" }
        };

        long planId = context.Memory.CreatePlan("development", refs);
        if (planId > 0)
        {
            context.Memory.UpdateDevelopment(planId, chain);
        }
    }

    List<BotDevelopmentCandidate> GenerateCandidates(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx, out string emptyReasonCode)
    {
        using var timing = owner.Performance.Measure("BotDevelopmentPolicy.GenerateCandidates", context.CountryTag);
        emptyReasonCode = "dev_no_affordable_candidate";
        var list = new List<BotDevelopmentCandidate>();
        bool sawCashBlockedBuilding = false;
        bool sawUnsustainableUpkeep = false;

        // A. Aktif Açılış Zincirinin Adımları (Araştırma ve hazır bina adımları paralel ilerleyebilir)
        AddChainStepCandidate(context, econCtx, list, ref sawCashBlockedBuilding);
        bool unlockPriority = !econCtx.isAtWar && ActiveUnlockChain(context) != null;

        // B. AR-GE Sürgüsü Ayar Adayı (Artırma veya savaş/tavan sonrası kısma)
        AddResearchFundingCandidate(context, econCtx, list);

        // C. Nüfus Yatırım Sürgüsü Ayar Adayı (Artırma veya savaş/bütçe darlığında kısma)
        AddPopulationInvestmentCandidate(context, econCtx, list);
        if (unlockPriority) list.RemoveAll(c => (c.actionKind == BotDevelopmentActionKind.ChangeResearchFunding
            || c.actionKind == BotDevelopmentActionKind.ChangePopulationInvestment) && c.targetRate > c.currentRate);

        // D. Ekonomik Binalar (Çiftlik / Liman)
        if (!econCtx.isAtWar && !unlockPriority) AddEconomicBuildingCandidates(context, econCtx, list, ref sawCashBlockedBuilding);

        // E. Savunma, Görüş ve Askerî Bakım Binaları (Kale, Gözetleme Kulesi, Deniz Feneri, Ordu Kampı)
        if (econCtx.isAtWar) AddEmergencyFrontierCastleCandidates(context, econCtx, list);
        else if (!unlockPriority) AddMilitaryBuildingCandidates(context, econCtx, list, ref sawCashBlockedBuilding, ref sawUnsustainableUpkeep);

        if (list.Count == 0)
        {
            var env = context.SpendingArbitrator?.GetEnvelope(context);
            if (env != null && env.emergencyDefenseEarmark > 0 && sawCashBlockedBuilding)
                emptyReasonCode = "dev_emergency_defense_priority";
            else if (sawUnsustainableUpkeep && !sawCashBlockedBuilding)
                emptyReasonCode = "dev_unsustainable_upkeep";
            else
                emptyReasonCode = "dev_no_affordable_candidate";
        }

        return list;
    }

    void AddChainStepCandidate(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx,
        List<BotDevelopmentCandidate> list, ref bool sawCashBlockedBuilding)
    {
        if (econCtx.isAtWar) return;
        var plans = context.Memory.ReadPlans();
        if (plans == null) return;

        foreach (var plan in plans)
        {
            if (plan.status != BotPlanStatus.Active || plan.development == null || !plan.development.isUnitUnlockChain)
                continue;

            var chain = plan.development;
            if (chain.steps == null || chain.currentStepIndex >= chain.steps.Count) continue;

            bool needsResearch = false;
            bool addedBuildingStep = false;

            for (int i = chain.currentStepIndex; i < chain.steps.Count; i++)
            {
                var step = chain.steps[i];
                if (step.completed) continue;

                if (step.kind == BotUnlockStepKind.ResearchScore)
                {
                    if (!ResearchRules.Unlocked((float)econCtx.currentResearchScore, (float)step.targetResearchScore))
                        needsResearch = true;
                    continue;
                }

                if (step.kind == BotUnlockStepKind.BuildingConstruction || step.kind == BotUnlockStepKind.BuildingUpgrade)
                {
                    int curLevel = GetCompletedBuildingLevel(context, step.provinceId, step.building);
                    if (curLevel >= step.targetLevel) continue;
                    // Yalnız bir sonraki ardışık seviye (curLevel + 1 == step.targetLevel) hemen inşa edilebilir
                    if (step.targetLevel != curLevel + 1) continue;
                    if (IsBuildingConstructing(context, step.provinceId, step.building)) continue;

                    double reqResearch = ResearchRules.BuildingThreshold(step.building, step.targetLevel);
                    if (!ResearchRules.Unlocked((float)econCtx.currentResearchScore, reqResearch))
                    {
                        needsResearch = true;
                        continue;
                    }

                    if (!addedBuildingStep)
                    {
                        var req = new BuildingActionRequest(context.CountryTag, step.provinceId, step.building, step.targetLevel);
                        var quote = context.Evaluate(req);
                        if (quote.Legal)
                        {
                            if (CanAffordCandidate(context, quote.Cost.Money, false)
                                && IsBuildingUpkeepSustainable(econCtx, quote.Cost.MaintenanceDelta, false))
                            {
                                list.Add(new BotDevelopmentCandidate
                                {
                                    countryTag = context.CountryTag,
                                    actionKind = step.targetLevel == 1 ? BotDevelopmentActionKind.ConstructBuilding : BotDevelopmentActionKind.UpgradeBuilding,
                                    building = step.building,
                                    targetLevel = step.targetLevel,
                                    provinceId = step.provinceId,
                                    immediateCost = quote.Cost.Money,
                                    maintenanceDelta = quote.Cost.MaintenanceDelta,
                                    buildTurns = quote.Cost.Turns,
                                    score = 70.0,
                                    chainId = chain.planId,
                                    demandObjective = chain.purposeCode
                                });
                                addedBuildingStep = true;
                            }
                            else
                            {
                                sawCashBlockedBuilding = true;
                            }
                        }
                    }
                }
            }

            if (needsResearch && econCtx.currentResearchRate < BotDevelopmentTuning.MaxChainResearchRate - 1e-4)
            {
                double maxDelta = MaxAffordableRateIncrease(econCtx);
                if (maxDelta >= 0.02)
                {
                    double stepDelta = Math.Min(BotDevelopmentTuning.ResearchStepSize, maxDelta);
                    double targetRate = Math.Min(BotDevelopmentTuning.MaxChainResearchRate, econCtx.currentResearchRate + stepDelta);
                    var req = new InvestmentActionRequest(context.CountryTag, InvestmentActionKind.Research, targetRate);
                    var quote = context.Evaluate(req);
                    if (quote.Legal)
                    {
                        list.Add(new BotDevelopmentCandidate
                        {
                            countryTag = context.CountryTag,
                            actionKind = BotDevelopmentActionKind.ChangeResearchFunding,
                            currentRate = econCtx.currentResearchRate,
                            targetRate = targetRate,
                            immediateCost = 0,
                            deferredMoney = quote.Cost.DeferredMoney,
                            score = 52.0,
                            chainId = chain.planId,
                            demandObjective = chain.purposeCode
                        });
                    }
                }
            }

            break; // Aynı anda tek bir aktif zincir işlenir
        }
    }

    void AddResearchFundingCandidate(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx, List<BotDevelopmentCandidate> list)
    {
        if (econCtx.isAtWar && context.SpendingArbitrator?.GetEnvelope(context)?.wartimeBudgetAdjusted == true) return;
        // 1. Tüm birim/bina teknoloji eşikleri (5.00) açılmışsa gereksiz AR-GE harcamasını sıfıra indir
        if (ResearchRules.Unlocked((float)econCtx.currentResearchScore, 5.0f))
        {
            if (econCtx.currentResearchRate > 0.01)
            {
                var req = new InvestmentActionRequest(context.CountryTag, InvestmentActionKind.Research, 0.0);
                var quote = context.Evaluate(req);
                if (quote.Legal)
                {
                    list.Add(new BotDevelopmentCandidate
                    {
                        countryTag = context.CountryTag,
                        actionKind = BotDevelopmentActionKind.ChangeResearchFunding,
                        currentRate = econCtx.currentResearchRate,
                        targetRate = 0.0,
                        immediateCost = 0,
                        deferredMoney = quote.Cost.DeferredMoney,
                        score = 50.0,
                        demandObjective = "research_tree_completed"
                    });
                }
            }
            return;
        }

        bool hasActiveChainResearch = false;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].actionKind == BotDevelopmentActionKind.ChangeResearchFunding)
            {
                hasActiveChainResearch = true;
                break;
            }
        }
        if (hasActiveChainResearch) return;

        // 2. Savaş durumunda veya net gelir marjı daraldığında aktif zincir yoksa AR-GE oranını kontrollü kıs (C++ researchAusterityReflex)
        if ((econCtx.isAtWar && (econCtx.currentResearchRate > BotDevelopmentTuning.DefaultWarResearchRate + 1e-4
                || econCtx.netIncome < econCtx.grossIncome * 0.05 && econCtx.currentResearchRate > 1e-4))
            || (econCtx.netIncome < econCtx.grossIncome * 0.05 && econCtx.currentResearchRate > 0.02))
        {
            double floorRate = econCtx.isAtWar && econCtx.netIncome >= econCtx.grossIncome * 0.05
                ? BotDevelopmentTuning.DefaultWarResearchRate : 0.0;
            double targetRate = econCtx.isAtWar ? floorRate
                : Math.Max(floorRate, econCtx.currentResearchRate - BotDevelopmentTuning.ResearchStepSize);
            if (targetRate < econCtx.currentResearchRate - 1e-4)
            {
                var req = new InvestmentActionRequest(context.CountryTag, InvestmentActionKind.Research, targetRate);
                var quote = context.Evaluate(req);
                if (quote.Legal)
                {
                    list.Add(new BotDevelopmentCandidate
                    {
                        countryTag = context.CountryTag,
                        actionKind = BotDevelopmentActionKind.ChangeResearchFunding,
                        currentRate = econCtx.currentResearchRate,
                        targetRate = targetRate,
                        immediateCost = 0,
                        deferredMoney = quote.Cost.DeferredMoney,
                        score = 40.0,
                        demandObjective = "wartime_research_moderation"
                    });
                }
            }
            return;
        }

        // 3. Barışta veya bina yükseltmeleri araştırma eşiğine takıldığında AR-GE oranını güvenli marj içinde artır
        if (!econCtx.isAtWar)
        {
            bool researchCappedBuildings = HasResearchCappedBuildings(context, (float)econCtx.currentResearchScore);
            double desiredCeiling = researchCappedBuildings ? ResearchRules.MaxRate : BotDevelopmentTuning.DefaultPeaceResearchRate;
            if (econCtx.currentResearchRate < desiredCeiling - 1e-4)
            {
                double maxDelta = MaxAffordableRateIncrease(econCtx);
                if (maxDelta >= 0.02 && econCtx.netIncome > 3.0)
                {
                    double stepDelta = Math.Min(BotDevelopmentTuning.ResearchStepSize, maxDelta);
                    double targetRate = Math.Min(desiredCeiling, econCtx.currentResearchRate + stepDelta);
                    var req = new InvestmentActionRequest(context.CountryTag, InvestmentActionKind.Research, targetRate);
                    var quote = context.Evaluate(req);
                    if (quote.Legal)
                    {
                        list.Add(new BotDevelopmentCandidate
                        {
                            countryTag = context.CountryTag,
                            actionKind = BotDevelopmentActionKind.ChangeResearchFunding,
                            currentRate = econCtx.currentResearchRate,
                            targetRate = targetRate,
                            immediateCost = 0,
                            deferredMoney = quote.Cost.DeferredMoney,
                            score = researchCappedBuildings ? 42.0 : 28.0,
                            demandObjective = researchCappedBuildings ? "unlock_building_thresholds" : "peace_research_growth"
                        });
                    }
                }
            }
        }
    }

    void AddPopulationInvestmentCandidate(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx, List<BotDevelopmentCandidate> list)
    {
        if (econCtx.isAtWar && context.SpendingArbitrator?.GetEnvelope(context)?.wartimeBudgetAdjusted == true) return;
        // 1. Savaşta, savunma baskısında veya net gelir marjı daraldığında nüfus yatırımını kıs
        if ((econCtx.isAtWar || econCtx.posture == BotStrategicPosture.Defense || econCtx.netIncome < econCtx.grossIncome * 0.06)
            && econCtx.currentPopulationRate > (econCtx.isAtWar ? 1e-6 : 0.01))
        {
            double targetRate = econCtx.isAtWar ? 0.0 : Math.Max(0.0, econCtx.currentPopulationRate - BotDevelopmentTuning.PopulationStepSize);
            var req = new InvestmentActionRequest(context.CountryTag, InvestmentActionKind.Population, targetRate);
            var quote = context.Evaluate(req);
            if (quote.Legal)
            {
                list.Add(new BotDevelopmentCandidate
                {
                    countryTag = context.CountryTag,
                    actionKind = BotDevelopmentActionKind.ChangePopulationInvestment,
                    currentRate = econCtx.currentPopulationRate,
                    targetRate = targetRate,
                    immediateCost = 0,
                    deferredMoney = quote.Cost.DeferredMoney,
                    score = 38.0,
                    demandObjective = "wartime_population_trim"
                });
            }
            return;
        }

        // 2. Barışta ve güçlü net gelirde nüfus yatırımını güvenli marj içinde artır
        if (!econCtx.isAtWar
            && (econCtx.posture == BotStrategicPosture.Development || econCtx.posture == BotStrategicPosture.Recovery)
            && econCtx.currentPopulationRate < 0.20 - 1e-4
            && econCtx.netIncome > 6.0)
        {
            double maxDelta = MaxAffordableRateIncrease(econCtx);
            if (maxDelta >= 0.025)
            {
                double stepDelta = Math.Min(BotDevelopmentTuning.PopulationStepSize, maxDelta);
                double targetRate = Math.Min(0.20, econCtx.currentPopulationRate + stepDelta);
                var req = new InvestmentActionRequest(context.CountryTag, InvestmentActionKind.Population, targetRate);
                var quote = context.Evaluate(req);
                if (quote.Legal)
                {
                    list.Add(new BotDevelopmentCandidate
                    {
                        countryTag = context.CountryTag,
                        actionKind = BotDevelopmentActionKind.ChangePopulationInvestment,
                        currentRate = econCtx.currentPopulationRate,
                        targetRate = targetRate,
                        immediateCost = 0,
                        deferredMoney = quote.Cost.DeferredMoney,
                        score = 22.0,
                        demandObjective = "population_growth"
                    });
                }
            }
        }
    }

    static double MaxAffordableRateIncrease(BotDevelopmentEconomyContext econCtx)
    {
        if (econCtx.grossIncome <= 1e-3) return 0.0;
        double minNetRequired = econCtx.grossIncome * BotDevelopmentTuning.MinNetMarginAfterInvestment;
        double spareIncome = econCtx.netIncome - minNetRequired;
        if (spareIncome <= 0) return 0.0;
        return spareIncome / econCtx.grossIncome;
    }

    bool HasResearchCappedBuildings(BotCountryTurnContext context, float currentResearchScore)
    {
        foreach (string id in context.World.OwnedProvinceIds)
        {
            if (!IsProvinceOwnedAndControlled(context, id)) continue;
            int farmLvl = GetCompletedBuildingLevel(context, id, BuildingKind.Farm);
            if (farmLvl < EconomyRules.MaxLevel(BuildingKind.Farm)
                && !ResearchRules.Unlocked(currentResearchScore, ResearchRules.BuildingThreshold(BuildingKind.Farm, farmLvl + 1)))
                return true;

            if (context.World.GetTopology(id)?.IsCoastal == true)
            {
                int portLvl = GetCompletedBuildingLevel(context, id, BuildingKind.Port);
                if (portLvl < EconomyRules.MaxLevel(BuildingKind.Port)
                    && !ResearchRules.Unlocked(currentResearchScore, ResearchRules.BuildingThreshold(BuildingKind.Port, portLvl + 1)))
                    return true;
            }
        }
        return false;
    }

    readonly struct ProvinceCandidateRank : IComparable<ProvinceCandidateRank>
    {
        public readonly string ProvinceId;
        public readonly int CurrentLevel;
        public readonly double RankScore;

        public ProvinceCandidateRank(string provinceId, int currentLevel, double rankScore)
        {
            ProvinceId = provinceId;
            CurrentLevel = currentLevel;
            RankScore = rankScore;
        }

        public int CompareTo(ProvinceCandidateRank other)
        {
            int cmp = other.RankScore.CompareTo(RankScore);
            if (cmp != 0) return cmp;
            return string.CompareOrdinal(ProvinceId, other.ProvinceId);
        }
    }

    void AddEconomicBuildingCandidates(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx,
        List<BotDevelopmentCandidate> list, ref bool sawCashBlockedBuilding)
    {
        using var timing = owner.Performance.Measure("BotDevelopmentPolicy.AddEconomicBuildingCandidates", context.CountryTag);
        if (econCtx.posture == BotStrategicPosture.Defense && econCtx.isAtWar) return; // Savaş savunmasında sivil inşaat durur

        var farmRanks = new List<ProvinceCandidateRank>();
        var portRanks = new List<ProvinceCandidateRank>();

        foreach (string id in context.World.OwnedProvinceIds)
        {
            if (!IsProvinceOwnedAndControlled(context, id, out var prov)) continue;
            bool threatened = IsProvinceThreatened(context, id);
            int pop = prov.Population ?? 0;

            // 1. Çiftlik (Farm) ön sıralaması: yüksek nüfuslu, güvenli ve düşük çiftlik seviyeli vilayetler
            int farmLevel = GetCompletedBuildingLevel(context, id, BuildingKind.Farm);
            if (farmLevel < EconomyRules.MaxLevel(BuildingKind.Farm)
                && !IsBuildingConstructing(context, id, BuildingKind.Farm)
                && ResearchRules.Unlocked((float)econCtx.currentResearchScore, ResearchRules.BuildingThreshold(BuildingKind.Farm, farmLevel + 1)))
            {
                double rank = (pop / 1000.0) - (farmLevel * 6.0) - (threatened ? 15.0 : 0.0);
                farmRanks.Add(new ProvinceCandidateRank(id, farmLevel, rank));
            }

            // 2. Liman (Port) ön sıralaması: kıyı vilayetleri, yüksek nüfus, mevcut deniz tesisleri ve güvenlik
            if (context.World.GetTopology(id)?.IsCoastal == true)
            {
                int portLevel = GetCompletedBuildingLevel(context, id, BuildingKind.Port);
                if (portLevel < EconomyRules.MaxLevel(BuildingKind.Port)
                    && !IsBuildingConstructing(context, id, BuildingKind.Port)
                    && ResearchRules.Unlocked((float)econCtx.currentResearchScore, ResearchRules.BuildingThreshold(BuildingKind.Port, portLevel + 1)))
                {
                    int hqLvl = GetCompletedBuildingLevel(context, id, BuildingKind.Headquarters);
                    int lightLvl = GetCompletedBuildingLevel(context, id, BuildingKind.Lighthouse);
                    double rank = (pop / 1000.0) + (hqLvl + lightLvl) * 4.0 - (portLevel * 5.0) - (threatened ? 15.0 : 0.0);
                    portRanks.Add(new ProvinceCandidateRank(id, portLevel, rank));
                }
            }
        }

        farmRanks.Sort();
        int farmLimit = Math.Min(farmRanks.Count, BotDevelopmentTuning.MaxProvinceEvaluationsPerKind);
        for (int i = 0; i < farmLimit; i++)
        {
            string id = farmRanks[i].ProvinceId;
            int farmLevel = farmRanks[i].CurrentLevel;
            var req = new BuildingActionRequest(context.CountryTag, id, BuildingKind.Farm, farmLevel + 1);
            var quote = context.Evaluate(req);
            if (!quote.Legal) continue;
            if (!CanAffordCandidate(context, quote.Cost.Money, false))
            {
                sawCashBlockedBuilding = true;
                continue;
            }
            if (Build.Instance.TryGetActionEffects(req, out var effects))
            {
                context.World.TryGetProvince(id, out var prov);
                double popBonusValue = (prov.Population ?? 0) * EconomyRules.Settings.FarmGrowthBonusPerLevel * 0.00055;
                double netGain = (effects.FarmIncomeDelta - effects.MaintenanceDelta) + popBonusValue;
                double payback = netGain > 0.05 ? quote.Cost.Money / netGain : 999.0;
                if (payback <= BotDevelopmentTuning.PaybackHorizonTurns)
                {
                    double score = 30.0 + Math.Max(0, BotDevelopmentTuning.PaybackHorizonTurns - payback)
                        + Math.Min(6.0, Math.Max(0.0, farmRanks[i].RankScore * 0.25));
                    list.Add(new BotDevelopmentCandidate
                    {
                        countryTag = context.CountryTag,
                        actionKind = farmLevel == 0 ? BotDevelopmentActionKind.ConstructBuilding : BotDevelopmentActionKind.UpgradeBuilding,
                        building = BuildingKind.Farm,
                        targetLevel = farmLevel + 1,
                        provinceId = id,
                        immediateCost = quote.Cost.Money,
                        maintenanceDelta = quote.Cost.MaintenanceDelta,
                        buildTurns = quote.Cost.Turns,
                        paybackTurns = payback,
                        score = score,
                        demandObjective = "economic_farm_income"
                    });
                }
            }
        }

        portRanks.Sort();
        int portLimit = Math.Min(portRanks.Count, BotDevelopmentTuning.MaxProvinceEvaluationsPerKind);
        for (int i = 0; i < portLimit; i++)
        {
            string id = portRanks[i].ProvinceId;
            int portLevel = portRanks[i].CurrentLevel;
            var req = new BuildingActionRequest(context.CountryTag, id, BuildingKind.Port, portLevel + 1);
            var quote = context.Evaluate(req);
            if (!quote.Legal) continue;
            if (!CanAffordCandidate(context, quote.Cost.Money, false))
            {
                sawCashBlockedBuilding = true;
                continue;
            }
            if (Build.Instance.TryGetActionEffects(req, out var effects))
            {
                double netGain = effects.PortIncomeDelta - effects.MaintenanceDelta;
                double payback = netGain > 0.05 ? quote.Cost.Money / netGain : 999.0;
                if (payback <= BotDevelopmentTuning.PaybackHorizonTurns)
                {
                    double score = 28.0 + Math.Max(0, BotDevelopmentTuning.PaybackHorizonTurns - payback)
                        + Math.Min(6.0, Math.Max(0.0, portRanks[i].RankScore * 0.25));
                    list.Add(new BotDevelopmentCandidate
                    {
                        countryTag = context.CountryTag,
                        actionKind = portLevel == 0 ? BotDevelopmentActionKind.ConstructBuilding : BotDevelopmentActionKind.UpgradeBuilding,
                        building = BuildingKind.Port,
                        targetLevel = portLevel + 1,
                        provinceId = id,
                        immediateCost = quote.Cost.Money,
                        maintenanceDelta = quote.Cost.MaintenanceDelta,
                        buildTurns = quote.Cost.Turns,
                        paybackTurns = payback,
                        score = score,
                        demandObjective = "economic_port_trade"
                    });
                }
            }
        }
    }

    void AddEmergencyFrontierCastleCandidates(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx,
        List<BotDevelopmentCandidate> list)
    {
        using var timing = owner.Performance.Measure("BotDevelopmentPolicy.AddEmergencyFrontierCastleCandidates", context.CountryTag);
        if (context.Defense == null) return;
        foreach (var p in context.Defense.Provinces)
        {
            if (p.Threats.Count == 0 || !IsProvinceOwnedAndControlled(context, p.ProvinceId)) continue;
            int castleLevel = GetCompletedBuildingLevel(context, p.ProvinceId, BuildingKind.Castle);
            float currentDefBonus = BuildingEffectRules.GetCastleDefenseMultiplier(castleLevel) - 1f;
            float maxDefenseBonus = BuildingEffectRules.GetCastleDefenseMultiplier(Build.GetMaxLevel(BuildingKind.Castle)) - 1f;
            if (currentDefBonus >= maxDefenseBonus - 1e-4f) continue;
            if (castleLevel >= Build.GetMaxLevel(BuildingKind.Castle)
                || IsBuildingConstructing(context, p.ProvinceId, BuildingKind.Castle)) continue;

            var req = new BuildingActionRequest(context.CountryTag, p.ProvinceId, BuildingKind.Castle, castleLevel + 1);
            var quote = context.Evaluate(req);
            if (quote.Legal && CanAffordCandidate(context, quote.Cost.Money, isEmergencyCastle: true))
            {
                list.Add(new BotDevelopmentCandidate
                {
                    countryTag = context.CountryTag,
                    actionKind = castleLevel == 0 ? BotDevelopmentActionKind.ConstructBuilding : BotDevelopmentActionKind.UpgradeBuilding,
                    building = BuildingKind.Castle,
                    targetLevel = castleLevel + 1,
                    provinceId = p.ProvinceId,
                    immediateCost = quote.Cost.Money,
                    maintenanceDelta = quote.Cost.MaintenanceDelta,
                    buildTurns = quote.Cost.Turns,
                    score = 70.0 + Math.Min(20.0, p.Unmet) - (castleLevel * 4.0),
                    demandObjective = "frontier_fortification",
                    isEmergency = true
                });
            }
        }
    }

    void AddMilitaryBuildingCandidates(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx,
        List<BotDevelopmentCandidate> list, ref bool sawCashBlockedBuilding, ref bool sawUnsustainableUpkeep)
    {
        using var timing = owner.Performance.Measure("BotDevelopmentPolicy.AddMilitaryBuildingCandidates", context.CountryTag);
        var castleRanks = new List<ProvinceCandidateRank>();
        var watchtowerRanks = new List<ProvinceCandidateRank>();
        var lighthouseRanks = new List<ProvinceCandidateRank>();

        if (context.Defense != null)
        {
            foreach (var p in context.Defense.Provinces)
            {
                string id = p.ProvinceId;
                if (!IsProvinceOwnedAndControlled(context, id)) continue;

                int castleLevel = GetCompletedBuildingLevel(context, id, BuildingKind.Castle);
                int watchLevel = GetCompletedBuildingLevel(context, id, BuildingKind.Watchtower);
                float currentDefBonus = BuildingEffectRules.GetCastleDefenseMultiplier(castleLevel) - 1f;
                float maxDefenseBonus = BuildingEffectRules.GetCastleDefenseMultiplier(Build.GetMaxLevel(BuildingKind.Castle)) - 1f;
                bool underDefenseCap = currentDefBonus < maxDefenseBonus - 1e-4f;

                bool isCapital = (p.Roles & BotProvinceRole.Capital) != 0;
                bool isWarContact = (p.Roles & BotProvinceRole.ActiveWarContact) != 0 || p.Threats.Count > 0;
                bool isHostileBorder = (p.Roles & (BotProvinceRole.PotentialHostileBoundary | BotProvinceRole.ForeignBoundary)) != 0;

                // 1. Kale (Castle) — Savaş cephesi, tehdit altındaki sınır veya hazırlıkta başkent (C++ fortifyReflex eşdeğeri)
                if (underDefenseCap
                    && (isWarContact || ((econCtx.isAtWar || econCtx.posture == BotStrategicPosture.WarPreparation) && isCapital)
                        || (econCtx.posture == BotStrategicPosture.Defense && isHostileBorder && p.Unmet > 0))
                    && castleLevel < Build.GetMaxLevel(BuildingKind.Castle)
                    && !IsBuildingConstructing(context, id, BuildingKind.Castle)
                    && ResearchRules.Unlocked((float)econCtx.currentResearchScore, ResearchRules.BuildingThreshold(BuildingKind.Castle, castleLevel + 1)))
                {
                    double threatWeight = (isWarContact ? 25.0 : 0.0) + (isCapital ? 10.0 : 0.0)
                        + Math.Min(25.0, p.Unmet) - (castleLevel * 5.0);
                    castleRanks.Add(new ProvinceCandidateRank(id, castleLevel, threatWeight));
                }

                // 2. Gözetleme Kulesi (Watchtower) — Sınırda eksik görüş (IncompleteObservation) veya cephe savunması
                bool needsLandVision = (p.Uncertainty & BotDefenseUncertainty.IncompleteObservation) != 0;
                if ((isWarContact || (isHostileBorder && needsLandVision))
                    && watchLevel < Build.GetMaxLevel(BuildingKind.Watchtower)
                    && !IsBuildingConstructing(context, id, BuildingKind.Watchtower)
                    && ResearchRules.Unlocked((float)econCtx.currentResearchScore, ResearchRules.BuildingThreshold(BuildingKind.Watchtower, watchLevel + 1)))
                {
                    double rank = (needsLandVision ? 15.0 : 5.0) + (isWarContact ? 10.0 : 0.0) - (watchLevel * 5.0);
                    watchtowerRanks.Add(new ProvinceCandidateRank(id, watchLevel, rank));
                }

                // 3. Deniz Feneri (Lighthouse) — Kıyıda eksik deniz ufku (NavalHorizonIncomplete) veya liman gözetlemesi
                bool isCoastal = (p.Roles & BotProvinceRole.Coastal) != 0 && context.World.GetTopology(id)?.IsCoastal == true;
                bool needsSeaVision = (p.Uncertainty & BotDefenseUncertainty.NavalHorizonIncomplete) != 0;
                if (isCoastal && (needsSeaVision || (econCtx.isAtWar && GetCompletedBuildingLevel(context, id, BuildingKind.Port) > 0))
                    && GetCompletedBuildingLevel(context, id, BuildingKind.Lighthouse) < Build.GetMaxLevel(BuildingKind.Lighthouse)
                    && !IsBuildingConstructing(context, id, BuildingKind.Lighthouse))
                {
                    int lightLevel = GetCompletedBuildingLevel(context, id, BuildingKind.Lighthouse);
                    if (ResearchRules.Unlocked((float)econCtx.currentResearchScore, ResearchRules.BuildingThreshold(BuildingKind.Lighthouse, lightLevel + 1)))
                    {
                        double rank = (needsSeaVision ? 15.0 : 6.0) + (p.Threats.Count * 5.0) - (lightLevel * 5.0);
                        lighthouseRanks.Add(new ProvinceCandidateRank(id, lightLevel, rank));
                    }
                }
            }
        }

        castleRanks.Sort();
        int castleLimit = Math.Min(castleRanks.Count, BotDevelopmentTuning.MaxProvinceEvaluationsPerKind);
        for (int i = 0; i < castleLimit; i++)
        {
            string id = castleRanks[i].ProvinceId;
            int castleLevel = castleRanks[i].CurrentLevel;
            bool isEmergency = econCtx.isAtWar && IsProvinceThreatened(context, id);
            var req = new BuildingActionRequest(context.CountryTag, id, BuildingKind.Castle, castleLevel + 1);
            var quote = context.Evaluate(req);
            if (!quote.Legal) continue;
            if (!CanAffordCandidate(context, quote.Cost.Money, isEmergency))
            {
                sawCashBlockedBuilding = true;
                continue;
            }
            if (!IsBuildingUpkeepSustainable(econCtx, quote.Cost.MaintenanceDelta, isEmergency))
            {
                sawUnsustainableUpkeep = true;
                continue;
            }
            list.Add(new BotDevelopmentCandidate
            {
                countryTag = context.CountryTag,
                actionKind = castleLevel == 0 ? BotDevelopmentActionKind.ConstructBuilding : BotDevelopmentActionKind.UpgradeBuilding,
                building = BuildingKind.Castle,
                targetLevel = castleLevel + 1,
                provinceId = id,
                immediateCost = quote.Cost.Money,
                maintenanceDelta = quote.Cost.MaintenanceDelta,
                buildTurns = quote.Cost.Turns,
                score = (isEmergency ? 60.0 : 44.0) + Math.Min(15.0, Math.Max(0.0, castleRanks[i].RankScore * 0.4)),
                demandObjective = "frontier_fortification",
                isEmergency = isEmergency
            });
        }

        watchtowerRanks.Sort();
        int watchLimit = Math.Min(watchtowerRanks.Count, 2);
        for (int i = 0; i < watchLimit; i++)
        {
            string id = watchtowerRanks[i].ProvinceId;
            int watchLevel = watchtowerRanks[i].CurrentLevel;
            var req = new BuildingActionRequest(context.CountryTag, id, BuildingKind.Watchtower, watchLevel + 1);
            var quote = context.Evaluate(req);
            if (!quote.Legal) continue;
            if (!CanAffordCandidate(context, quote.Cost.Money, false))
            {
                sawCashBlockedBuilding = true;
                continue;
            }
            if (!IsBuildingUpkeepSustainable(econCtx, quote.Cost.MaintenanceDelta, false))
            {
                sawUnsustainableUpkeep = true;
                continue;
            }
            list.Add(new BotDevelopmentCandidate
            {
                countryTag = context.CountryTag,
                actionKind = watchLevel == 0 ? BotDevelopmentActionKind.ConstructBuilding : BotDevelopmentActionKind.UpgradeBuilding,
                building = BuildingKind.Watchtower,
                targetLevel = watchLevel + 1,
                provinceId = id,
                immediateCost = quote.Cost.Money,
                maintenanceDelta = quote.Cost.MaintenanceDelta,
                buildTurns = quote.Cost.Turns,
                score = 34.0 + Math.Min(10.0, Math.Max(0.0, watchtowerRanks[i].RankScore * 0.4)),
                demandObjective = "border_recon_defense"
            });
        }

        lighthouseRanks.Sort();
        int lightLimit = Math.Min(lighthouseRanks.Count, 2);
        for (int i = 0; i < lightLimit; i++)
        {
            string id = lighthouseRanks[i].ProvinceId;
            int lightLevel = lighthouseRanks[i].CurrentLevel;
            var req = new BuildingActionRequest(context.CountryTag, id, BuildingKind.Lighthouse, lightLevel + 1);
            var quote = context.Evaluate(req);
            if (!quote.Legal) continue;
            if (!CanAffordCandidate(context, quote.Cost.Money, false))
            {
                sawCashBlockedBuilding = true;
                continue;
            }
            if (!IsBuildingUpkeepSustainable(econCtx, quote.Cost.MaintenanceDelta, false))
            {
                sawUnsustainableUpkeep = true;
                continue;
            }
            list.Add(new BotDevelopmentCandidate
            {
                countryTag = context.CountryTag,
                actionKind = lightLevel == 0 ? BotDevelopmentActionKind.ConstructBuilding : BotDevelopmentActionKind.UpgradeBuilding,
                building = BuildingKind.Lighthouse,
                targetLevel = lightLevel + 1,
                provinceId = id,
                immediateCost = quote.Cost.Money,
                maintenanceDelta = quote.Cost.MaintenanceDelta,
                buildTurns = quote.Cost.Turns,
                score = 32.0 + Math.Min(10.0, Math.Max(0.0, lighthouseRanks[i].RankScore * 0.4)),
                demandObjective = "coastal_recon_support"
            });
        }

        // 4. Ordu Kampı (ArmyCamp) — Gerçek yerel garnizon bakım indirimi (%7 / %14) sağlayan vilayetler
        var localUpkeepByProvince = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var unit in context.World.OwnUnits)
        {
            if (unit.IsAtSea || unit.Amount <= 0 || string.IsNullOrEmpty(unit.ProvinceId)) continue;
            localUpkeepByProvince.TryGetValue(unit.ProvinceId, out double existing);
            localUpkeepByProvince[unit.ProvinceId] = existing + unit.Amount * CountryFinanceRules.UnitUpkeep(unit.Tier, false);
        }

        var campRanks = new List<ProvinceCandidateRank>();
        foreach (var kv in localUpkeepByProvince)
        {
            string id = kv.Key;
            double baseUpkeep = kv.Value;
            if (!IsProvinceOwnedAndControlled(context, id)) continue;
            int campLevel = GetCompletedBuildingLevel(context, id, BuildingKind.ArmyCamp);
            if (campLevel >= Build.GetMaxLevel(BuildingKind.ArmyCamp)
                || IsBuildingConstructing(context, id, BuildingKind.ArmyCamp)
                || !ResearchRules.Unlocked((float)econCtx.currentResearchScore, ResearchRules.BuildingThreshold(BuildingKind.ArmyCamp, campLevel + 1)))
                continue;

            double upkeepBefore = BuildingEffectRules.GetArmyCampUpkeepMultiplier(campLevel);
            double upkeepAfter = BuildingEffectRules.GetArmyCampUpkeepMultiplier(campLevel + 1);
            double savingPerLevel = upkeepBefore - upkeepAfter;
            double grossSaving = baseUpkeep * savingPerLevel;
            int hqLevel = GetCompletedBuildingLevel(context, id, BuildingKind.Headquarters);
            if (grossSaving >= 0.15 || (hqLevel > 0 && baseUpkeep >= 1.5))
            {
                campRanks.Add(new ProvinceCandidateRank(id, campLevel, grossSaving + hqLevel * 0.2));
            }
        }

        campRanks.Sort();
        int campLimit = Math.Min(campRanks.Count, 2);
        for (int i = 0; i < campLimit; i++)
        {
            string id = campRanks[i].ProvinceId;
            int campLevel = campRanks[i].CurrentLevel;
            var req = new BuildingActionRequest(context.CountryTag, id, BuildingKind.ArmyCamp, campLevel + 1);
            var quote = context.Evaluate(req);
            if (!quote.Legal) continue;
            if (!CanAffordCandidate(context, quote.Cost.Money, false))
            {
                sawCashBlockedBuilding = true;
                continue;
            }
            localUpkeepByProvince.TryGetValue(id, out double localBaseUpkeep);
            double savingPerLevel = BuildingEffectRules.GetArmyCampUpkeepMultiplier(campLevel)
                - BuildingEffectRules.GetArmyCampUpkeepMultiplier(campLevel + 1);
            double netUpkeepDelta = quote.Cost.MaintenanceDelta - (localBaseUpkeep * savingPerLevel);
            if (!IsBuildingUpkeepSustainable(econCtx, Math.Max(0.0, netUpkeepDelta), false))
            {
                sawUnsustainableUpkeep = true;
                continue;
            }
            double netSaving = Math.Max(0.05, -netUpkeepDelta);
            double payback = quote.Cost.Money / netSaving;
            list.Add(new BotDevelopmentCandidate
            {
                countryTag = context.CountryTag,
                actionKind = campLevel == 0 ? BotDevelopmentActionKind.ConstructBuilding : BotDevelopmentActionKind.UpgradeBuilding,
                building = BuildingKind.ArmyCamp,
                targetLevel = campLevel + 1,
                provinceId = id,
                immediateCost = quote.Cost.Money,
                maintenanceDelta = quote.Cost.MaintenanceDelta,
                buildTurns = quote.Cost.Turns,
                paybackTurns = payback,
                score = 35.0 + Math.Min(15.0, campRanks[i].RankScore * 12.0),
                demandObjective = "garrison_upkeep_discount"
            });
        }
    }

    static bool IsBuildingUpkeepSustainable(BotDevelopmentEconomyContext econCtx, double netMaintenanceIncrease, bool isEmergency)
    {
        if (isEmergency || netMaintenanceIncrease <= 0) return true;
        double minMargin = econCtx.grossIncome * 0.03;
        return econCtx.netIncome - netMaintenanceIncrease >= minMargin;
    }

    bool CanAffordCandidate(BotCountryTurnContext context, double immediateCost, bool isEmergencyCastle)
    {
        if (context.SpendingArbitrator == null) return context.Commitments.InspectAvailability().Money >= immediateCost;
        return context.SpendingArbitrator.CanSpendOnDevelopment(context, immediateCost, isEmergencyCastle);
    }

    bool ExecuteCandidate(BotCountryTurnContext context, BotDevelopmentEconomyContext econCtx, BotDevelopmentCandidate candidate)
    {
        using var timing = owner.Performance.Measure("BotDevelopmentPolicy.ExecuteCandidate", context.CountryTag);
        GameplayActionRequest req = null;
        string reasonCode;
        if (candidate.actionKind == BotDevelopmentActionKind.ConstructBuilding || candidate.actionKind == BotDevelopmentActionKind.UpgradeBuilding)
        {
            req = new BuildingActionRequest(context.CountryTag, candidate.provinceId, candidate.building, candidate.targetLevel);
            reasonCode = !string.IsNullOrEmpty(candidate.chainId) ? "dev_chain_advanced" : "dev_building_selected";
        }
        else if (candidate.actionKind == BotDevelopmentActionKind.ChangeResearchFunding)
        {
            req = new InvestmentActionRequest(context.CountryTag, InvestmentActionKind.Research, candidate.targetRate);
            reasonCode = candidate.targetRate >= candidate.currentRate ? "dev_research_funded" : "dev_research_trimmed";
        }
        else if (candidate.actionKind == BotDevelopmentActionKind.ChangePopulationInvestment)
        {
            req = new InvestmentActionRequest(context.CountryTag, InvestmentActionKind.Population, candidate.targetRate);
            reasonCode = candidate.targetRate >= candidate.currentRate ? "dev_population_funded" : "dev_population_trimmed";
        }
        else return false;

        var quote = context.Evaluate(req);
        if (!quote.Legal) return false;
        if (quote.Cost.Money > 0 && !CanAffordCandidate(context, quote.Cost.Money, candidate.isEmergency))
            return false;

        var commitments = context.Commitments;
        var key = commitments.CreateIdentity();
        var held = commitments.Acquire(key, new BotCommitmentRequest
        {
            kind = BotCommitmentKind.Action,
            lifetime = BotCommitmentLifetime.Phase,
            planId = 0,
            priority = candidate.isEmergency ? BotCommitmentPriority.Emergency : BotCommitmentPriority.Normal,
            purposeCode = "development",
            reasonCode = reasonCode,
            money = quote.Cost.Money,
            movementPoints = quote.Cost.MovementPoints,
            diplomacyPoints = quote.Cost.DiplomacyPoints
        });

        if (!held.Success) return false;

        var env = context.SpendingArbitrator?.GetEnvelope(context);
        var decisionSummary = new BotDevelopmentDecisionSummary
        {
            posture = econCtx.posture,
            actionKind = candidate.actionKind,
            building = candidate.building,
            targetLevel = candidate.targetLevel,
            provinceId = candidate.provinceId,
            currentRate = candidate.currentRate,
            targetRate = candidate.targetRate,
            immediateCost = quote.Cost.Money,
            maintenanceDelta = quote.Cost.MaintenanceDelta,
            deferredCost = quote.Cost.DeferredMoney,
            buildTurns = quote.Cost.Turns,
            gross = econCtx.grossIncome,
            net = econCtx.netIncome,
            treasury = econCtx.treasury,
            planningMoney = econCtx.planningMoney,
            protectedMoney = econCtx.protectedMoney,
            score = candidate.score,
            paybackTurns = candidate.paybackTurns,
            emergencyDefenseFundProtected = env != null && env.emergencyDefenseEarmark > 0,
            financialDistressActive = econCtx.isDistressed,
            planId = candidate.chainId,
            unlockChainPurpose = candidate.demandObjective
        };

        var decisionInput = new BotDecisionInput
        {
            CategoryCode = "development",
            ActionCode = candidate.actionKind.ToString(),
            ReasonCode = reasonCode,
            SourceId = candidate.provinceId,
            Development = decisionSummary
        };

        GameplayActionOutcome outcome;
        try
        {
            outcome = commitments.Execute(key, req, quote.Cost, decision: decisionInput);
        }
        finally
        {
            var state = commitments.Inspect(key);
            if (state.Success && state.Entry != null && state.Entry.status == BotCommitmentStatus.Held)
                commitments.Release(key);
        }

        if (outcome.Kind == ActionOutcomeKind.Queued || outcome.Kind == ActionOutcomeKind.Applied)
        {
            if (quote.Cost.Money > 0 && context.SpendingArbitrator != null)
            {
                context.SpendingArbitrator.RecordDevelopmentSpent(context.CountryTag, quote.Cost.Money);
                econCtx.planningMoney = Math.Max(0, econCtx.planningMoney - quote.Cost.Money);
            }
            return true;
        }
        return false;
    }

    string FindBestLandChainProvince(BotCountryTurnContext context, int targetTier)
    {
        string best = null;
        double bestScore = double.NegativeInfinity;
        foreach (string id in context.World.OwnedProvinceIds)
        {
            if (!IsProvinceOwnedAndControlled(context, id, out var prov)) continue;
            bool threatened = IsProvinceThreatened(context, id);
            int hqLvl = GetCompletedBuildingLevel(context, id, BuildingKind.Headquarters);
            int castleLvl = GetCompletedBuildingLevel(context, id, BuildingKind.Castle);
            int watchLvl = GetCompletedBuildingLevel(context, id, BuildingKind.Watchtower);
            int existingSum = Math.Min(targetTier == 3 ? 4 : 2, hqLvl)
                + Math.Min(targetTier == 3 ? 4 : 2, castleLvl)
                + Math.Min(targetTier == 3 ? 4 : 2, watchLvl);
            int pop = prov.Population ?? 0;

            double score = (existingSum * 25.0) + (pop / 1000.0) - (threatened ? 40.0 : 0.0);
            if (score > bestScore)
            {
                bestScore = score;
                best = id;
            }
        }
        return best;
    }

    string FindBestPortProvince(BotCountryTurnContext context, int targetTier)
    {
        string best = null;
        double bestScore = double.NegativeInfinity;
        int reqCap = MilitaryTierRules.RequiredLevel(targetTier, true, BuildingKind.Port);
        foreach (string id in context.World.CoastalProvinceIds)
        {
            if (!IsProvinceOwnedAndControlled(context, id, out var prov)) continue;
            if (context.World.GetTopology(id)?.IsCoastal != true) continue;

            bool threatened = IsProvinceThreatened(context, id);
            int portLvl = GetCompletedBuildingLevel(context, id, BuildingKind.Port);
            int hqLvl = GetCompletedBuildingLevel(context, id, BuildingKind.Headquarters);
            int lightLvl = GetCompletedBuildingLevel(context, id, BuildingKind.Lighthouse);
            int existingSum = Math.Min(reqCap, portLvl) + Math.Min(reqCap, hqLvl) + Math.Min(reqCap, lightLvl);
            int pop = prov.Population ?? 0;

            double score = (existingSum * 25.0) + (pop / 1000.0) - (threatened ? 35.0 : 0.0);
            if (score > bestScore)
            {
                bestScore = score;
                best = id;
            }
        }
        return best;
    }

    static bool IsProvinceOwnedAndControlled(BotCountryTurnContext context, string provinceId)
        => IsProvinceOwnedAndControlled(context, provinceId, out _);

    static bool IsProvinceOwnedAndControlled(BotCountryTurnContext context, string provinceId, out WorldProvinceRead prov)
    {
        prov = default;
        if (string.IsNullOrEmpty(provinceId) || !context.World.TryGetProvince(provinceId, out prov))
            return false;
        if (!prov.IsLand || prov.OwnerTag != context.CountryTag || prov.ControllerTag != context.CountryTag)
            return false;
        if (context.World.TryGetLocalDefense(provinceId, out var local) && local.Rebellion == RebellionState.Active)
            return false;
        return true;
    }

    static bool IsProvinceThreatened(BotCountryTurnContext context, string provinceId)
    {
        if (context.Defense == null) return false;
        var provinces = context.Defense.Provinces;
        for (int i = 0; i < provinces.Count; i++)
        {
            if (provinces[i].ProvinceId == provinceId)
                return provinces[i].Threats.Count > 0 || (provinces[i].Roles & BotProvinceRole.ActiveWarContact) != 0;
        }
        return false;
    }

    static int GetCompletedBuildingLevel(BotCountryTurnContext context, string provinceId, BuildingKind kind)
    {
        if (context.World != null && context.World.TryGetBuilding(provinceId, kind, out var bRead))
            return bRead.CompletedLevel;
        return Build.Instance != null ? Build.Instance.GetLevel(provinceId, kind) : 0;
    }

    static bool IsBuildingConstructing(BotCountryTurnContext context, string provinceId, BuildingKind kind)
    {
        if (context.World != null && context.World.TryGetBuilding(provinceId, kind, out var bRead))
            return bRead.RemainingTurns.GetValueOrDefault() > 0;
        return Build.Instance != null && Build.Instance.GetRemainingTurns(provinceId, kind) > 0;
    }
}
