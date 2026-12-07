using System;
using System.Collections.Generic;

public partial class ArmyManager
{
    // Aynı ProcessPendingMoveOrders ülke sırası. Düşman gizli emri okunmaz.
    internal bool ReadNavalOrderPrecedes(string actor, string opponent, int turn)
    {
        if (string.IsNullOrEmpty(actor) || string.IsNullOrEmpty(opponent) || actor == opponent) return false;
        uint left = GetTurnInitiative(actor, turn), right = GetTurnInitiative(opponent, turn);
        return left < right || (left == right && string.CompareOrdinal(actor, opponent) < 0);
    }

    internal CombatEstimate ReadTransportVulnerability(WorldUnitRead threat, WorldUnitRead cargo)
        => EstimateTransportStrike(threat.Amount, cargo.Amount, threat.Tier, threat.ExperienceTier, cargo.Tier, cargo.ExperienceTier);

    // Üretim için sınırlı tier-1 yetenek alt hedefi; gerçek kuvvet veya hazır filo yaratmaz.
    internal int ReadTransportInterceptionRequirement(WorldUnitRead cargo, int limit)
    {
        int low = 1, high = Math.Max(1, limit), selected = high;
        while (low <= high)
        {
            int quantity = low + (high - low) / 2;
            var preview = EstimateTransportStrike(quantity, cargo.Amount, 1, 0, cargo.Tier, cargo.ExperienceTier);
            if (preview.defenderSurvivors == 0) { selected = quantity; high = quantity - 1; } else low = quantity + 1;
        }
        return selected; // Tavan tam durdurmaya yetmeyebilir; güvence veya bugünün koruması değildir.
    }

    // Mevcut menzil çekirdeği; varsayımsal konumda da aynı profil, ara-deniz engeli ve görüş kapısı.
    internal bool ReadObservedNavalReach(string actor, string position, int tier, Dictionary<string, int> distances,
        Func<string, bool> observed)
        => MilitaryTierRules.ValidTier(tier) && GetMilitaryReachableDistancesCore(position, actor, distances, observed, tier, BotNavalPolicy.ReachLocations);

    // Kara kuvvetine bugünkü yasal ateş fırsatı stratejik risk/kota filtresine takılmaz.
    internal bool ReadNavalAttack(WorldUnitRead unit, int quantity, Func<string, bool> observed, bool alreadyPaid, bool landOnly,
        out ArmyActionRequest request, out GameplayCombatPreview preview, out int distance)
    {
        request = null; preview = null; distance = 0;
        if (!unit.IsAtSea || unit.IsTransport || quantity <= 0) return false;
        using var scope = new ProfileScope(this, unit.ProvinceId, unit.OwnerTag, unit.Tier, unit.ExperienceTier, false);
        var reach = new Dictionary<string, int>();
        GetMilitaryReachableDistancesCore(unit.ProvinceId, unit.OwnerTag, reach, observed);
        reach[unit.ProvinceId] = 0;
        var targets = new List<string>(reach.Keys); targets.Sort(StringComparer.Ordinal);
        double best = double.NegativeInfinity;
        bool bestLand = false;
        foreach (string target in targets)
        {
            if (observed != null && !observed(target)) continue;
            var province = MapManager.Instance?.GetProvince(target); if (province == null) continue;
            bool soldiers = province.IsLand && HasHostileLandArmy(target, unit.OwnerTag);
            if (province.IsSea)
                foreach (var resident in GetSeaTroopStacks(target))
                    if (resident.Amount > 0 && resident.IsTransport && resident.OwnerTag != unit.OwnerTag
                        && DiplomacyManager.Instance?.IsAtWar(unit.OwnerTag, resident.OwnerTag) == true) soldiers = true;
            if (!soldiers && (landOnly || bestLand || !province.IsSea)) continue;
            var action = new ArmyActionRequest(unit.OwnerTag, unit.ProvinceId, target, quantity, unit.Tier,
                province.IsLand ? ArmyActionKind.Bombardment : ArmyActionKind.NavalAttack, unit.ExperienceTier, false);
            if (!GetCombatPreview(action, out var combat, alreadyPaid).Legal || combat.Encounters.Count == 0) continue;
            // Çoklu deniz karşılaşmalarının bağımsız tahminleri toplanmaz.
            var estimate = combat.Encounters[0];
            double score = estimate.defenderLosses - estimate.attackerLosses * MilitaryTierRules.UnitCost(unit.Tier, true);
            if (!soldiers)
            {
                int enemyTier = 1;
                foreach (var resident in GetSeaTroopStacks(target))
                    if (resident.Amount > 0 && DiplomacyManager.Instance?.IsAtWar(unit.OwnerTag, resident.OwnerTag) == true) { enemyTier = resident.Tier; break; }
                double cost = estimate.attackerLosses * (double)MilitaryTierRules.UnitCost(unit.Tier, true);
                score = estimate.defenderLosses * (double)MilitaryTierRules.UnitCost(enemyTier, true) - cost * BotNavalPolicy.MinimumExchange;
                if (combat.Encounters.Count != 1 || !estimate.attackerWon || estimate.attackerSurvivors < 1
                    || estimate.attackerLosses / (double)quantity > BotNavalPolicy.MaximumLossFraction || score <= 0) continue;
            }
            if (request != null && soldiers == bestLand && score <= best) continue;
            best = score; bestLand = soldiers; request = action; preview = combat; distance = reach[target];
        }
        return request != null;
    }

    // Aynı ücretli emir çözülür; başka hedefe geçiş menzil/kuvvet/HP sınırını genişletmez.
    void RetargetBotNavalOrder(PendingMoveOrder order)
    {
        if (!order.sharedCommand || order.actorTag == CountryManager.Instance?.PlayerTag
            || (order.commandKind != ArmyActionKind.NavalAttack && order.commandKind != ArmyActionKind.Bombardment)) return;
        var original = new ArmyActionRequest(order.actorTag, order.fromId, order.toId, order.amount,
            order.commandTier, order.commandKind, order.hasLandProfile ? order.landExperienceRank : -1, order.profileTransport);
        if (EvaluateArmyAction(original, true).Legal) return;
        var fleet = GetSeaTroopStack(order.fromId, order.actorTag);
        var unit = new WorldUnitRead(order.fromId, order.actorTag, fleet.Amount, fleet.Tier, fleet.ExperienceTier, true, fleet.IsTransport, fleet.Morale);
        var map = MapManager.Instance;
        bool Observed(string id) => WorldVisibility.CanObserveAllUnits(order.actorTag, map?.GetProvince(id), map, this, Build.Instance);
        if (!ReadNavalAttack(unit, order.amount, Observed, true, false, out var replacement, out _, out _)) return;
        var quote = EvaluateArmyAction(replacement, true);
        if (!quote.Legal || quote.Cost.MovementPoints > order.paidHP) return;
        order.toId = replacement.TargetId; order.commandKind = replacement.Kind;
        OnCommandNavalRetargeted?.Invoke(order.routeId, replacement);
    }

    internal static event Action<int, ArmyActionRequest> OnCommandNavalRetargeted;

    // Stage 10'daki gibi sınırlı okuma adaptörü. CanTransitStep ve gerçek profil giriş kuralları tek sahip kalır.
    internal List<List<string>> ReadNavalPositions(string actor, string source, Func<string, bool> safe, out bool limited, WorldUnitRead? profile = null)
    {
        using var scope = new ProfileScope(this, source, actor, profile?.Tier ?? 0, profile?.ExperienceTier ?? -1, profile?.IsTransport);
        limited = false;
        var result = new List<List<string>> { new List<string> { source } };
        var fleet = GetSeaTroopStack(source, actor);
        if (fleet.Amount <= 0 || fleet.IsTransport) return result;
        var seen = new HashSet<string>(StringComparer.Ordinal) { source };
        for (int i = 0; i < result.Count; i++)
        {
            var path = result[i]; if (path.Count > BotNavalPolicy.SearchDepth) continue;
            var neighbors = new List<string>(GetTransitNeighbors(path[path.Count - 1])); neighbors.Sort(StringComparer.Ordinal);
            foreach (string next in neighbors)
            {
                if (seen.Contains(next) || MapManager.Instance?.GetProvince(next)?.IsSea != true || !safe(next)) continue;
                if (!CanTransitStep(actor, path[path.Count - 1], next, source)
                    || !CanEnterWithExperience(actor, next, fleet.ExperienceTier) || !CanShareUnitTier(next, actor, fleet.Tier)) continue;
                if (result.Count >= BotNavalPolicy.Positions) { limited = true; return result; }
                seen.Add(next); var copy = new List<string>(path) { next }; result.Add(copy);
            }
        }
        return result;
    }

    internal bool ReadNavalPathValid(string actor, string source, IReadOnlyList<string> path, Func<string, bool> safe, WorldUnitRead? profile = null)
    {
        using var scope = new ProfileScope(this, source, actor, profile?.Tier ?? 0, profile?.ExperienceTier ?? -1, profile?.IsTransport);
        if (path == null || path.Count < 1 || path.Count > BotNavalPolicy.SearchDepth + 1 || path[0] != source) return false;
        var fleet = GetSeaTroopStack(source, actor); if (fleet.Amount <= 0 || fleet.IsTransport) return false;
        for (int i = 1; i < path.Count; i++)
        {
            bool adjacent = false; foreach (string next in GetTransitNeighbors(path[i - 1])) adjacent |= next == path[i];
            if (!adjacent || MapManager.Instance?.GetProvince(path[i])?.IsSea != true || !safe(path[i])
                || !CanTransitStep(actor, path[i - 1], path[i], source) || !CanEnterWithExperience(actor, path[i], fleet.ExperienceTier)
                || !CanShareUnitTier(path[i], actor, fleet.Tier)) return false;
        }
        return true;
    }

    // Yalnız tek gözlenen düşman yığını. Sıralı çoklu savaşın bağımsız preview'ları toplanmaz.
    // distance aynı ortak reach çekirdeğinin çıktısıdır; bu projeksiyon komut yetkisi vermez.
    internal bool ReadNavalProjection(string actor, string profileSource, string position, string target, int quantity,
        int distance, WorldUnitRead defender, out CombatEstimate estimate, WorldUnitRead? profile = null)
    {
        using var scope = new ProfileScope(this, profileSource, actor, profile?.Tier ?? 0, profile?.ExperienceTier ?? -1, profile?.IsTransport);
        estimate = default;
        var fleet = GetSeaTroopStack(profileSource, actor);
        var from = MapManager.Instance?.GetProvince(position); var to = MapManager.Instance?.GetProvince(target);
        if (fleet.Amount < quantity || quantity <= 0 || fleet.IsTransport || from?.IsSea != true || to == null
            || distance < 1 || distance > MilitaryTierRules.ShipRange(fleet.Tier)
            || defender.ProvinceId != target || defender.Amount < 1
            || DiplomacyManager.Instance?.IsAtWar(actor, defender.OwnerTag) != true) return false;
        if (to.IsLand)
        {
            var soldiers = new LandTroopStack(defender.OwnerTag, defender.Amount, defender.Tier, defender.ExperienceTier, defender.Morale);
            estimate = EstimateCoastalFire(true, distance == 1, quantity, fleet, soldiers, target);
            return true;
        }
        if (!to.IsSea || !CanEnterSeaProvince(actor, position, target) || !CanEnterSeaWithTransport(actor, target, false)
            || !CanEnterWithExperience(actor, target, fleet.ExperienceTier) || !CanShareUnitTier(target, actor, fleet.Tier)) return false;
        estimate = defender.IsTransport
            ? EstimateTransportStrike(quantity, defender.Amount, fleet.Tier, fleet.ExperienceTier, defender.Tier, defender.ExperienceTier)
            : EstimatePowerCombat(quantity, defender.Amount, ShipPower(quantity, fleet.Tier, fleet.ExperienceTier),
                ShipPower(defender.Amount, defender.Tier, defender.ExperienceTier));
        return true;
    }

    internal static event Action<int, CombatReport> OnCommandNavalCombatResolved;
    void PublishCommandNavalCombat(int orderId, CombatReport report)
    {
        if (orderId <= 0 || report == null || MapManager.Instance?.GetProvince(report.fromId)?.IsSea != true
            || report.attackerIsTransport) return;
        try { OnCommandNavalCombatResolved?.Invoke(orderId, report); }
        catch (Exception) { /* Karar kaydı yetkili savaş çözümünü kesmez. */ }
    }
}
