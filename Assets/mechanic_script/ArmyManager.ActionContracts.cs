using System;
using System.Collections.Generic;
using UnityEngine;

public sealed class GameplayCombatPreview
{
    public readonly IReadOnlyList<ArmyManager.CombatEstimate> Encounters;
    public bool IsExact => false;
    public string Limitation => "Anlık karşılaşma tahmini; kuyruk çözümü ve ardışık zafer/moral/deneyim değişimleri için kesin sonuç değildir.";
    public GameplayCombatPreview(IReadOnlyList<ArmyManager.CombatEstimate> encounters) { Encounters = encounters; }
}

public partial class ArmyManager
{
    public static event Action<GameplayActionOutcome> OnCommandMovementResolved;
    // Yalnız tanılama; gerçek kuyruktan silme tamamlandıktan sonra gerçek routeId bildirilir.
    internal static event Action<int> OnCommandMovementCancelled;

    List<int> CaptureCancelledMovementIds(string country, bool includeSeaRoutes)
    {
        if (OnCommandMovementCancelled == null) return null;
        var ids = new HashSet<int>();
        foreach (var order in _pendingMoveOrders) if (order != null && order.sharedCommand && order.actorTag == country) ids.Add(order.routeId);
        foreach (var order in _pendingRouteMoveOrders)
            if (order != null && order.sharedCommand && order.actorTag == country && (includeSeaRoutes || !RouteUsesSea(order))) ids.Add(order.routeId);
        // Çözüm tamponunda o anda uygulanan emir bulunabilir; silme isteği nihai
        // iptal kanıtı değildir. Bildirimsiz kaybolan çözüm Unobserved kalır.
        var ordered = new List<int>(ids); ordered.Sort(); return ordered;
    }

    void NotifyMovementCancelled(List<int> ids)
    {
        if (ids == null || OnCommandMovementCancelled == null) return;
        foreach (int id in ids)
        {
            try { OnCommandMovementCancelled.Invoke(id); }
            catch (Exception) { /* Tanılama hatası gerçek silme/iade işlemini kesmez. */ }
        }
    }
    public static event Action<string, string, int, int, GameplayActionOutcome> OnProductionActionResolved;

    public GameplayActionValidation EvaluateRecruitment(RecruitmentActionRequest request)
    {
        using var timing = TurnManager.Instance?.Performance.Measure("ArmyManager.EvaluateRecruitment", request?.Actor);
        if (request == null || string.IsNullOrEmpty(request.ProvinceId)) return GameplayActionCommands.Reject(ActionFailure.EntityMissing, "Üretim vilayeti belirtilmedi.");
        var economy = EconomyManager.Instance;
        var province = MapManager.Instance?.GetProvince(request.ProvinceId);
        var runtime = economy?.GetProvince(request.ProvinceId);
        if (province == null || runtime == null || !GameplayActionCommands.CountryExists(request.Actor))
            return GameplayActionCommands.Reject(ActionFailure.EntityMissing, "Ülke veya üretim vilayeti bulunamadı.");
        if (!province.IsLand || province.OwnerTag != request.Actor || province.ControllerTag != request.Actor)
            return GameplayActionCommands.Reject(ActionFailure.InvalidAuthority, "Üretim vilayetinin sahibi ve denetleyicisi aynı ülke olmalı.");
        if (!MilitaryTierRules.ValidTier(request.Tier)) return GameplayActionCommands.Reject(ActionFailure.InvalidUnit, "Geçersiz birlik seviyesi.");
        if (request.Quantity <= 0) return GameplayActionCommands.Reject(ActionFailure.InvalidQuantity, "Üretim miktarı pozitif olmalı.");
        if (!request.Ship && request.LaunchSeaId != null)
            return GameplayActionCommands.Reject(ActionFailure.InvalidRoute, "Kara üretimine çıkış denizi verilemez.");
        if (!CanProduceMilitaryUnit(request.ProvinceId, request.Actor, request.Tier, request.Ship, out string reason))
            return GameplayActionCommands.Reject(ActionFailure.RequirementUnmet, reason);
        if (!request.Ship && (!CanShareExperience(request.ProvinceId, 0) || !CanShareUnitTier(request.ProvinceId, request.Actor, request.Tier)))
            return GameplayActionCommands.Reject(ActionFailure.InvalidUnit, "Üretim mevcut ordunun seviye veya deneyim profiliyle uyumsuz.");
        if (request.Ship && !CanLaunchShips(request.ProvinceId, request.LaunchSeaId, request.Actor, request.Tier))
            return GameplayActionCommands.Reject(ActionFailure.InvalidRoute, "Belirtilen çıkış denizi mevcut filo profili veya üretim konumuyla uyumsuz.");
        if (request.Ship && request.Quantity > GetShipLaunchCapacity(request.LaunchSeaId, request.Actor))
            return GameplayActionCommands.Reject(ActionFailure.InvalidQuantity, "Çıkış denizindeki filo miktar sınırı aşılır.");
        double maintenance = GetProjectedUpkeepForCountryExact(request.Actor, request.Quantity, request.Tier, request.Ship)
            - GetProjectedUpkeepForCountryExact(request.Actor);
        var cost = new GameplayActionCost(request.Quantity * MilitaryTierRules.UnitCost(request.Tier, request.Ship),
            MilitaryTierRules.RecruitmentHP(request.Tier, request.Ship), maintenanceDelta: maintenance,
            turns: GetProductionTurnsForTier(request.Tier), maintenanceIsProjection: true);
        var resources = GameplayActionCommands.Resources(request.Actor, cost);
        if (!resources.Legal) return resources;
        if (!economy.CanRecruitTroops(request.Actor)) return GameplayActionCommands.Reject(ActionFailure.RequirementUnmet,
            "Mevcut gelir ve bakım koşulları üretime izin vermiyor.", cost);
        int maximum = LimitRecruitmentByUpkeep(request.Actor, GetUnreservedRecruitCapacity(runtime,
            economy.GetTreasury(request.Actor), request.Tier, GetReservedRecruitAmount(request.ProvinceId), request.Ship), request.Tier, request.Ship);
        if (request.Ship) maximum = Math.Min(maximum, GetShipLaunchCapacity(request.LaunchSeaId, request.Actor));
        if (request.Quantity > maximum) return new GameplayActionValidation(ActionFailure.InvalidQuantity,
            "İstenen miktar nüfus, kuyruk, hazine veya bakım kapasitesini aşıyor.", cost, maximum);
        return GameplayActionCommands.Resources(request.Actor, cost, maximum);
    }

    internal RecruitmentResult ApplyRecruitmentAction(RecruitmentActionRequest request)
    {
        var validation = EvaluateRecruitment(request);
        if (!validation.Legal) return RecruitmentFailure(validation.Reason);
        var points = CountryActionPoints.Current;
        if (points == null || !points.TrySpendHP(request.Actor, validation.Cost.MovementPoints)) return RecruitmentFailure("Yeterli HP yok.");
        int paidTurn = points.RenewedTurn;
        if (EconomyManager.Instance?.SpendTreasury(request.Actor, validation.Cost.Money) != true)
        { points.RefundHP(request.Actor, validation.Cost.MovementPoints, paidTurn); return RecruitmentFailure("Yeterli altın yok."); }
        EnqueueRecruit(request.ProvinceId, request.Actor, request.Quantity, request.Tier, validation.Cost.Turns,
            (float)validation.Cost.Money, request.Ship, request.LaunchSeaId);
        EconomyManager.Instance.InvalidateProductionFinancePlans();
        OnTroopsQueued?.Invoke(request.ProvinceId, request.Quantity, request.Tier, validation.Cost.Turns, request.Quantity);
        return new RecruitmentResult(request.Quantity, (float)validation.Cost.Money, "");
    }

    public GameplayActionValidation EvaluateArmyAction(ArmyActionRequest request) => EvaluateArmyAction(request, false);

    internal GameplayActionValidation EvaluateArmyAction(ArmyActionRequest request, bool alreadyPaid)
    {
        using var profile = new ProfileScope(this, request?.SourceId, request?.Actor, request?.Tier ?? 0,
            request?.ExperienceRank ?? -1, request?.Transport);
        if (placingMovementOrder) return GameplayActionCommands.Reject(ActionFailure.ReentrantExecution, "Hareket emrinin olayları işleniyor.");
        if (request == null || string.IsNullOrEmpty(request.SourceId) || string.IsNullOrEmpty(request.TargetId)
            || !GameplayActionCommands.CountryExists(request.Actor)) return GameplayActionCommands.Reject(ActionFailure.EntityMissing, "Ülke, kaynak veya hedef belirtilmedi.");
        var map = MapManager.Instance;
        var from = map?.GetProvince(request.SourceId);
        var to = map?.GetProvince(request.TargetId);
        if (from == null || to == null || EconomyManager.Instance?.GetProvince(request.SourceId) == null)
            return GameplayActionCommands.Reject(ActionFailure.EntityMissing, "Kaynak veya hedef vilayet bulunamadı.");
        int total = CommandAmount(request.SourceId, request.Actor);
        int tier = from.IsSea ? GetSeaTroopStack(request.SourceId, request.Actor).Tier
            : GetCommandLandStack(request.SourceId, request.Actor).Tier;
        if (total <= 0) return GameplayActionCommands.Reject(ActionFailure.InvalidAuthority, "Kaynakta ülkeye ait ordu yok.");
        if (!MilitaryTierRules.ValidTier(request.Tier) || tier != request.Tier)
            return GameplayActionCommands.Reject(ActionFailure.InvalidUnit, "İstenen seviye kaynak ordunun seviyesiyle aynı değil.");
        int available = GetAvailableTroopsForCountry(request.SourceId, request.Actor);
        if (available == 0) return GameplayActionCommands.Reject(ActionFailure.PendingOrderConflict, "Ordu bu tur başka emre ayrılmış.");
        if (request.Quantity <= 0 || request.Quantity > available)
            return GameplayActionCommands.Reject(ActionFailure.InvalidQuantity, "İstenen miktar sevk edilebilir kuvveti aşıyor.");
        bool hostile = to.IsSea ? HasHostileFleetOrTransport(request.TargetId, request.Actor)
            : HasHostileLandArmy(request.TargetId, request.Actor) || (to.ControllerTag != request.Actor
                && DiplomacyManager.Instance?.IsAtWar(request.Actor, to.ControllerTag) == true)
                || (to.OwnerTag == request.Actor && EconomyManager.Instance?.GetProvince(to.id)?.RebellionState == RebellionState.Active);
        bool coastal = IsCoastalFireOrder(request.Actor, request.SourceId, request.TargetId);
        bool transport = from.IsSea && GetSeaTroopStack(request.SourceId, request.Actor).IsTransport;
        bool attackRequested = request.Kind == ArmyActionKind.LandAttack || request.Kind == ArmyActionKind.NavalAttack
            || request.Kind == ArmyActionKind.Bombardment || request.Kind == ArmyActionKind.LandingAttack || request.Kind == ArmyActionKind.CoastalDefense;
        // Earlier same-country attacks may already have captured this target in the batch.
        bool landSupport = alreadyPaid && request.Kind == ArmyActionKind.LandAttack && from.IsLand && to.IsLand
            && !hostile && to.ControllerTag == request.Actor;
        if (attackRequested && !hostile && !landSupport)
            return GameplayActionCommands.Reject(ActionFailure.InvalidWarState, "Hedefte savaş veya mevcut isyan kurallarının izin verdiği bir saldırı hedefi yok.");
        if (!coastal && to.IsLand && to.OwnerTag != request.Actor && DiplomacyManager.Instance?.IsAtWar(request.Actor, to.OwnerTag) != true
            && DiplomacyManager.Instance?.IsMilitaryAccessActive(request.Actor, to.OwnerTag) != true)
            return GameplayActionCommands.Reject(ActionFailure.AgreementRestriction, "Hedef ülkeye askerî geçiş hakkı yok.");
        bool shape;
        switch (request.Kind)
        {
            case ArmyActionKind.LandMovement: shape = from.IsLand && to.IsLand && !hostile; break;
            case ArmyActionKind.Embark: shape = from.IsLand && to.IsSea && !coastal && !hostile; break;
            case ArmyActionKind.SeaMovement: shape = from.IsSea && to.IsSea && !hostile; break;
            case ArmyActionKind.Disembark: shape = transport && to.IsLand && !hostile; break;
            case ArmyActionKind.LandAttack: shape = from.IsLand && to.IsLand && (hostile || landSupport); break;
            case ArmyActionKind.NavalAttack: shape = from.IsSea && to.IsSea && hostile; break;
            case ArmyActionKind.Bombardment: shape = from.IsSea && to.IsLand && coastal; break;
            case ArmyActionKind.LandingAttack: shape = transport && to.IsLand && hostile; break;
            case ArmyActionKind.CoastalDefense: shape = from.IsLand && to.IsSea && coastal; break;
            case ArmyActionKind.Merge:
                shape = !hostile && !coastal && (to.IsSea ? GetSeaTroopCount(to.id, request.Actor) : GetLandTroopCount(to.id, request.Actor)) > 0; break;
            case ArmyActionKind.SplitMovement: shape = !hostile && !coastal && request.Quantity < total; break;
            default: shape = false; break;
        }
        if (!shape) return GameplayActionCommands.Reject(ActionFailure.InvalidUnit, "İstenen eylem kaynak, hedef veya ordu türüne uymuyor.");
        if (!TryGetMovementHPCost(request.Actor, request.SourceId, request.TargetId, out float hp))
            return GameplayActionCommands.Reject(ActionFailure.InvalidRoute, "Komşuluk, menzil, geçiş hakkı veya hedef profili geçersiz.");
        if (!TryValidateTroopMovement(request.Actor, request.SourceId, request.TargetId, request.Quantity, out _, out string applicationReason))
            return GameplayActionCommands.Reject(ActionFailure.InvalidRoute, string.IsNullOrEmpty(applicationReason)
                ? "Yetkili hareket uygulamasının profil, erişim veya çatışma sonrası birleşme koşulu sağlanmıyor." : applicationReason);
        return GameplayActionCommands.Resources(request.Actor, new GameplayActionCost(movementPoints: hp), available,
            IsCombatFleet(from.id, request.Actor) ? MilitaryTierRules.ShipRange(tier) : 1, alreadyPaid);
    }

    bool HasHostileFleetOrTransport(string province, string actor)
    {
        foreach (var stack in GetSeaTroopStacks(province))
            if (stack.Amount > 0 && stack.OwnerTag != actor && DiplomacyManager.Instance?.IsAtWar(actor, stack.OwnerTag) == true) return true;
        return false;
    }

    internal bool SubmitArmyAction(ArmyActionRequest request, out int orderId)
    {
        orderId = 0;
        using var profile = new ProfileScope(this, request?.SourceId, request?.Actor, request?.Tier ?? 0,
            request?.ExperienceRank ?? -1, request?.Transport);
        if (!EvaluateArmyAction(request).Legal) return false;
        orderId = _nextRouteOrderId;
        return QueueDirectMoveTroops(request.Actor, request.SourceId, request.TargetId, request.Quantity, request);
    }

    public GameplayActionValidation EvaluateArmyRoute(ArmyRouteActionRequest request)
    {
        using var profile = new ProfileScope(this, request?.Path != null && request.Path.Count > 0 ? request.Path[0] : null,
            request?.Actor, request?.Tier ?? 0, request?.ExperienceRank ?? -1, request?.Transport);
        if (placingMovementOrder) return GameplayActionCommands.Reject(ActionFailure.ReentrantExecution, "Hareket emrinin olayları işleniyor.");
        var path = request?.CopyPath();
        if (path == null || path.Count < 2 || !GameplayActionCommands.CountryExists(request.Actor))
            return GameplayActionCommands.Reject(ActionFailure.EntityMissing, "Ülke ve en az iki vilayetli açık rota gerekli.");
        var map = MapManager.Instance;
        if (map == null || string.IsNullOrEmpty(path[0])) return GameplayActionCommands.Reject(ActionFailure.EntityMissing, "Rota kaynağı bulunamadı.");
        var from = map.GetProvince(path[0]);
        if (from == null) return GameplayActionCommands.Reject(ActionFailure.EntityMissing, "Rota kaynağı bulunamadı.");
        int tier = from.IsSea ? GetSeaTroopStack(from.id, request.Actor).Tier
            : GetCommandLandStack(from.id, request.Actor).Tier;
        if (tier != request.Tier || !MilitaryTierRules.ValidTier(tier)) return GameplayActionCommands.Reject(ActionFailure.InvalidUnit, "Rota ordusunun seviyesi uyuşmuyor.");
        int available = GetAvailableTroopsForCountry(from.id, request.Actor);
        if (available == 0) return GameplayActionCommands.Reject(ActionFailure.PendingOrderConflict, "Rota kaynağında kullanılabilir birlik yok.");
        if (request.Quantity <= 0 || request.Quantity > available) return GameplayActionCommands.Reject(ActionFailure.InvalidQuantity, "Rota miktarı geçersiz.");
        var seen = new HashSet<string> { from.id };
        int rank = GetArmyExperienceRank(from.id, request.Actor);
        for (int i = 1; i < path.Count; i++)
        {
            if (string.IsNullOrEmpty(path[i]) || !seen.Add(path[i]) || map.GetProvince(path[i]) == null
                || !CanTransitStep(request.Actor, path[i - 1], path[i], from.id)
                || !CanEnterWithExperience(request.Actor, path[i], rank))
                return GameplayActionCommands.Reject(ActionFailure.InvalidRoute, "Açık rotada geçersiz, yinelenen veya izinsiz adım var.");
        }
        float hp = GetRouteMovementHPCost(request.Actor, from.id, path);
        if (float.IsInfinity(hp)) return GameplayActionCommands.Reject(ActionFailure.InvalidRoute, "Rota profili veya HP hesabı geçersiz.");
        if (!TryValidateTroopMovement(request.Actor, path[0], path[1], request.Quantity, out _, out string firstStepReason))
            return GameplayActionCommands.Reject(ActionFailure.InvalidRoute, string.IsNullOrEmpty(firstStepReason)
                ? "Rotanın ilk adımı güncel dünyada uygulanamıyor." : firstStepReason);
        return GameplayActionCommands.Resources(request.Actor, new GameplayActionCost(movementPoints: hp), available);
    }

    internal bool SubmitArmyRoute(ArmyRouteActionRequest request, out int orderId)
    {
        orderId = 0;
        using var profile = new ProfileScope(this, request?.Path != null && request.Path.Count > 0 ? request.Path[0] : null,
            request?.Actor, request?.Tier ?? 0, request?.ExperienceRank ?? -1, request?.Transport);
        if (!EvaluateArmyRoute(request).Legal) return false;
        var path = request.CopyPath();
        orderId = _nextRouteOrderId;
        return QueueRouteMoveTroopsForCountry(request.Actor, path[0], path[path.Count - 1], request.Quantity, path, true, request.Tier);
    }

    public GameplayActionValidation EvaluateDisband(DisbandActionRequest request)
    {
        if (disbandInProgress) return GameplayActionCommands.Reject(ActionFailure.ReentrantExecution, "Dağıtma işleminin olayları işleniyor.");
        if (request == null || string.IsNullOrEmpty(request.ProvinceId) || !GameplayActionCommands.CountryExists(request.Actor))
            return GameplayActionCommands.Reject(ActionFailure.EntityMissing, "Ülke veya dağıtma vilayeti belirtilmedi.");
        var province = MapManager.Instance?.GetProvince(request.ProvinceId);
        var runtime = EconomyManager.Instance?.GetProvince(request.ProvinceId);
        if (province == null || runtime == null) return GameplayActionCommands.Reject(ActionFailure.EntityMissing, "Vilayet bulunamadı.");
        int tier = province.IsSea ? GetSeaTroopStack(province.id, request.Actor).Tier
            : GetLandTroopStacks(province.id).Find(s => s.OwnerTag == request.Actor).Tier;
        if (tier != request.Tier || !MilitaryTierRules.ValidTier(tier))
            return GameplayActionCommands.Reject(ActionFailure.InvalidUnit, "Dağıtılacak ordunun seviyesi uyuşmuyor.");
        int available = GetDisbandableTroops(province.id, request.Actor);
        if (available == 0) return GameplayActionCommands.Reject(ActionFailure.PendingOrderConflict, "Dağıtılabilecek boşta birlik yok.");
        if (request.Quantity <= 0 || request.Quantity > available || (province.IsLand && (long)runtime.Population + request.Quantity > int.MaxValue))
            return GameplayActionCommands.Reject(ActionFailure.InvalidQuantity, "Dağıtma miktarı veya nüfus sınırı geçersiz.");
        var army = ReadArmyUpkeep(request.Actor, false);
        bool ship = province.IsSea && !GetSeaTroopStack(province.id, request.Actor).IsTransport;
        double camp = province.IsLand && province.OwnerTag == request.Actor && province.ControllerTag == request.Actor && Build.Instance != null
            ? BuildingEffectRules.GetArmyCampUpkeepMultiplier(Build.Instance.GetLevel(province.id, BuildingKind.ArmyCamp)) : 1d;
        double baseAfter = Math.Max(0d, army.BaseCost - request.Quantity * CountryFinanceRules.UnitUpkeep(tier, ship) * camp);
        double populationAfter = army.Population + (province.IsLand && province.OwnerTag == request.Actor ? request.Quantity : 0);
        double maintenance = baseAfter * CountryFinanceRules.Logistics(populationAfter, Math.Max(0d, army.Force - request.Quantity)) - army.Cost;
        return GameplayActionCommands.Resources(request.Actor, new GameplayActionCost(movementPoints: DisbandHPCost, maintenanceDelta: maintenance), available);
    }

    // Her karşılaşma mevcut profillerle ayrı gösterilir; ardışık zafer, moral ve
    // deneyim değişimleri nedeniyle çoklu hedef için birleşik sonuç vaadi değildir.
    public GameplayActionValidation GetCombatPreview(ArmyActionRequest request, out GameplayCombatPreview preview)
        => GetCombatPreview(request, out preview, false);

    internal GameplayActionValidation GetCombatPreview(ArmyActionRequest request, out GameplayCombatPreview preview, bool alreadyPaid)
    {
        preview = new GameplayCombatPreview(Array.Empty<CombatEstimate>());
        using var profile = new ProfileScope(this, request?.SourceId, request?.Actor, request?.Tier ?? 0,
            request?.ExperienceRank ?? -1, request?.Transport);
        var validation = EvaluateArmyAction(request, alreadyPaid);
        if (!validation.Legal) return validation;
        var result = new List<CombatEstimate>();
        var from = MapManager.Instance.GetProvince(request.SourceId);
        var to = MapManager.Instance.GetProvince(request.TargetId);
        var land = GetCommandLandStack(from.id, request.Actor);
        var sea = from.IsSea ? GetSeaTroopStack(from.id, request.Actor)
            : new SeaTroopStack(request.Actor, land.Amount, land.Tier, land.ExperienceTier, land.Morale, land.BattleWins, true);
        bool coastal = IsCoastalFireOrder(request.Actor, from.id, to.id);
        bool adjacent = !coastal || GetMilitaryTargetDistance(request.Actor, from.id, to.id) == 1;
        if (to.IsLand)
        {
            foreach (var defender in GetLandTroopStacks(to.id))
            {
                if (defender.OwnerTag == request.Actor || DiplomacyManager.Instance?.IsAtWar(request.Actor, defender.OwnerTag) != true) continue;
                result.Add(coastal ? EstimateCoastalFire(true, adjacent, request.Quantity, sea, defender, to.id)
                    : EstimateCombatWithProfiles(request.Quantity, defender.Amount, sea.Tier, sea.ExperienceTier, sea.Morale,
                        defender.Tier, defender.ExperienceTier, defender.Morale, false,
                        from.IsSea ? CombatRules.NavalLandingAttackModifier : 1f, EconomyManager.Instance.GetProvince(to.id), GetLandCastleDefenseMultiplier(to.id)));
                if (coastal) break;
            }
            var runtime = EconomyManager.Instance.GetProvince(to.id);
            if (!coastal && to.OwnerTag == request.Actor && runtime?.RebellionState == RebellionState.Active && runtime.RebelTroops > 0)
                result.Add(EstimateCombatWithProfiles(request.Quantity, runtime.RebelTroops, sea.Tier, sea.ExperienceTier, sea.Morale,
                    runtime.UnitTier, runtime.ExperienceTier, runtime.Morale, false,
                    from.IsSea ? CombatRules.NavalLandingAttackModifier : 1f, runtime, GetLandCastleDefenseMultiplier(to.id)));
        }
        else
        {
            foreach (var defender in GetSeaTroopStacks(to.id))
            {
                if (defender.OwnerTag == request.Actor || DiplomacyManager.Instance?.IsAtWar(request.Actor, defender.OwnerTag) != true) continue;
                if (coastal && !defender.IsTransport) result.Add(EstimateCoastalFire(false, adjacent, request.Quantity, defender, land, to.id));
                else if (!coastal) result.Add(defender.IsTransport
                    ? EstimateTransportStrike(request.Quantity, defender.Amount, sea.Tier, sea.ExperienceTier, defender.Tier, defender.ExperienceTier)
                    : EstimatePowerCombat(request.Quantity, defender.Amount, ShipPower(request.Quantity, sea.Tier, sea.ExperienceTier),
                        ShipPower(defender.Amount, defender.Tier, defender.ExperienceTier)));
                if (coastal && !defender.IsTransport) break;
            }
        }
        preview = new GameplayCombatPreview(result.AsReadOnly());
        return validation;
    }
}
