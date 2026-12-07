using System;
using System.Collections.Generic;

// Aynı Aşama 6 defterinin türetilmiş, puansız ve parasız koruma sahipliği.
// Anahtar ülke/vilayet; plan veya kalıcı birlik soy kimliği değildir. Save'e yazılmaz.
internal sealed partial class BotCommitmentLedger
{
    readonly Dictionary<(string country, string province), List<BotForceRequirement>> provinceProtections
        = new Dictionary<(string, string), List<BotForceRequirement>>();
    readonly Dictionary<string, HashSet<string>> protectionCountriesByProvince
        = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
    readonly Dictionary<string, HashSet<string>> protectionProvincesByCountry
        = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

    long ProvinceProtectedForce(string tag, BotForceRequirement scope)
    {
        ValidateProvinceProtection(tag, scope.provinceId);
        if (provinceProtections.TryGetValue((tag, scope.provinceId), out var held))
            foreach (var item in held) if (SameProtectionProfile(item, scope)) return item.quantity;
        return 0;
    }
    static bool SameProtectionProfile(BotForceRequirement a, BotForceRequirement b)
        => a.atSea == b.atSea && a.tier == b.tier && a.experienceTier == b.experienceTier && a.transport == b.transport;
    internal int InspectProvinceProtection(string tag, string id)
    {
        ValidateProvinceProtection(tag, id); long total = 0;
        if (provinceProtections.TryGetValue((tag, id), out var held)) foreach (var item in held) total += item.quantity;
        return (int)Math.Min(int.MaxValue, total);
    }
    internal BotCommitmentResult ProvinceDefenseAvailability(string tag, BotForceRequirement scope,
        out int free, out int assigned)
    {
        free = assigned = 0; ReconcileCountry(tag);
        if (scope == null || scope.atSea || scope.transport || !CountryValid(tag))
            return Fail(BotCommitmentFailure.InvalidOwner, "commitment_owner_invalid");
        if (!ReadForce(tag, scope, out int capacity)) return Fail(BotCommitmentFailure.MissingEntity, "commitment_force_missing");
        long other = UsedForce(tag, scope, 0) - ProvinceProtectedForce(tag, scope);
        if (other < 0 || other > capacity) return Fail(BotCommitmentFailure.Stale, "commitment_force_inconsistent");
        free = (int)(capacity - other); assigned = (int)other;
        return new BotCommitmentResult(BotCommitmentFailure.None, "commitment_available");
    }

    internal BotCommitmentResult ReplaceProvinceProtection(string tag, string id, BotForceRequirement requested)
    {
        if (executing) return Fail(BotCommitmentFailure.Busy, "commitment_executing");
        if (requested == null)
        { RemoveProvinceProtection(tag, id); return new BotCommitmentResult(BotCommitmentFailure.None, "defense_protection_released"); }
        var province = owner.economyManager?.mapManager?.GetProvince(id);
        if (requested.provinceId != id || requested.quantity < 0 || requested.atSea || requested.transport
            || province == null || !province.IsLand || province.ControllerTag != tag || !CountryValid(tag))
            return Fail(BotCommitmentFailure.InvalidOwner, "commitment_owner_invalid");
        var availability = ProvinceDefenseAvailability(tag, requested, out int free, out _);
        if (!availability.Success) return availability;
        if (requested.quantity > free) return Fail(BotCommitmentFailure.InsufficientForce, "commitment_force_insufficient");
        var updated = provinceProtections.TryGetValue((tag, id), out var current)
            ? new List<BotForceRequirement>(current) : new List<BotForceRequirement>();
        updated.RemoveAll(item => SameProtectionProfile(item, requested));
        if (requested.quantity > 0) updated.Add(requested.Copy());
        return StoreProtections(tag, id, updated, availability);
    }
    internal BotCommitmentResult ReplaceProvinceProtections(string tag, string id, List<BotForceRequirement> requested)
    {
        if (executing) return Fail(BotCommitmentFailure.Busy, "commitment_executing");
        var province = owner.economyManager?.mapManager?.GetProvince(id);
        if (!CountryValid(tag) || province?.IsLand != true || province.ControllerTag != tag)
            return Fail(BotCommitmentFailure.InvalidOwner, "commitment_owner_invalid");
        var copies = new List<BotForceRequirement>();
        foreach (var scope in requested)
        {
            if (scope == null || scope.provinceId != id || scope.atSea || scope.transport || scope.quantity < 0)
                return Fail(BotCommitmentFailure.InvalidRequest, "commitment_force_invalid");
            var availability = ProvinceDefenseAvailability(tag, scope, out int free, out _);
            if (!availability.Success) return availability;
            if (scope.quantity > free) return Fail(BotCommitmentFailure.InsufficientForce, "commitment_force_insufficient");
            if (copies.Exists(item => SameProtectionProfile(item, scope))) return Fail(BotCommitmentFailure.InvalidRequest, "commitment_force_invalid");
            if (scope.quantity > 0) copies.Add(scope.Copy());
        }
        return StoreProtections(tag, id, copies, new BotCommitmentResult(BotCommitmentFailure.None, "defense_protection_replaced"));
    }
    BotCommitmentResult StoreProtections(string tag, string id, List<BotForceRequirement> requested, BotCommitmentResult availability)
    {
        if (requested.Count == 0) { RemoveProvinceProtection(tag, id); return availability; }
        var key = (tag, id);
        if (provinceProtections.TryGetValue(key, out var old) && old.Count == requested.Count
            && requested.TrueForAll(item => old.Exists(before => SameProtectionProfile(before, item) && before.quantity == item.quantity))) return availability;
        // Bütün doğrulama tamamlandıktan sonra tek değiştirme; eski koruma önce bırakılmaz.
        provinceProtections[key] = requested;
        if (!protectionCountriesByProvince.TryGetValue(id, out var countriesAtProvince))
            protectionCountriesByProvince.Add(id, countriesAtProvince = new HashSet<string>(StringComparer.Ordinal));
        countriesAtProvince.Add(tag); AvailabilityVersion++; memory.MarkStrategyDirty(tag);
        if (!protectionProvincesByCountry.TryGetValue(tag, out var provincesOfCountry))
            protectionProvincesByCountry.Add(tag, provincesOfCountry = new HashSet<string>(StringComparer.Ordinal));
        provincesOfCountry.Add(id);
        return new BotCommitmentResult(BotCommitmentFailure.None, "defense_protection_replaced");
    }
    void RemoveProvinceProtection(string tag, string id)
    {
        if (!provinceProtections.Remove((tag, id))) return;
        if (protectionCountriesByProvince.TryGetValue(id, out var tags))
        { tags.Remove(tag); if (tags.Count == 0) protectionCountriesByProvince.Remove(id); }
        if (protectionProvincesByCountry.TryGetValue(tag, out var provinces))
        { provinces.Remove(id); if (provinces.Count == 0) protectionProvincesByCountry.Remove(tag); }
        AvailabilityVersion++; memory.MarkStrategyDirty(tag);
    }
    void InvalidateProvinceProtection(string id)
    {
        if (id == null || !protectionCountriesByProvince.TryGetValue(id, out var tags)) return;
        foreach (string tag in new List<string>(tags)) RemoveProvinceProtection(tag, id);
    }
    void ValidateProvinceProtection(string tag, string id)
    {
        if (!provinceProtections.TryGetValue((tag, id), out var protection)) return;
        var province = owner.economyManager?.mapManager?.GetProvince(id);
        if (!CountryValid(tag) || province == null || protection.Exists(item => !item.atSea && province.ControllerTag != tag))
        { RemoveProvinceProtection(tag, id); return; }
        var retained = protection.FindAll(item => ReadForce(tag, item, out int capacity) && capacity >= item.quantity);
        if (retained.Count != protection.Count) StoreProtections(tag, id, retained,
            new BotCommitmentResult(BotCommitmentFailure.None, "defense_protection_replaced"));
    }
    internal void ReleaseProvinceProtections(string tag, ISet<string> retained = null)
    {
        if (!protectionProvincesByCountry.TryGetValue(tag, out var indexed)) return;
        var obsolete = new List<string>();
        foreach (string id in indexed) if (provinceProtections.TryGetValue((tag, id), out var item)
                && item.Exists(scope => !scope.atSea) && (retained == null || !retained.Contains(id))) obsolete.Add(id);
        foreach (string id in obsolete) RemoveProvinceProtection(tag, id);
    }
    // Aynı Stage 6 muhasebesi; ayrı donanma rezervasyon motoru yoktur.
    internal BotCommitmentResult NavalDefenseAvailability(string tag, BotForceRequirement scope, out int free)
    {
        free = 0; ReconcileCountry(tag);
        if (scope == null || !scope.atSea || scope.transport || !CountryValid(tag))
            return Fail(BotCommitmentFailure.InvalidOwner, "commitment_owner_invalid");
        if (!ReadForce(tag, scope, out int capacity)) return Fail(BotCommitmentFailure.MissingEntity, "commitment_force_missing");
        long other = UsedForce(tag, scope, 0) - ProvinceProtectedForce(tag, scope);
        if (other < 0 || other > capacity) return Fail(BotCommitmentFailure.Stale, "commitment_force_inconsistent");
        free = (int)(capacity - other); return new BotCommitmentResult(BotCommitmentFailure.None, "commitment_available");
    }
    internal BotCommitmentResult ReplaceNavalProtection(string tag, BotForceRequirement requested)
    {
        if (executing) return Fail(BotCommitmentFailure.Busy, "commitment_executing");
        if (requested == null || !requested.atSea || requested.transport || requested.quantity < 0)
            return Fail(BotCommitmentFailure.InvalidRequest, "commitment_force_invalid");
        if (requested.quantity == 0) { RemoveProvinceProtection(tag, requested.provinceId); return new BotCommitmentResult(BotCommitmentFailure.None, "naval_protection"); }
        var availability = NavalDefenseAvailability(tag, requested, out int free);
        if (!availability.Success) return availability;
        if (requested.quantity > free) return Fail(BotCommitmentFailure.InsufficientForce, "commitment_force_insufficient");
        return StoreProtections(tag, requested.provinceId, new List<BotForceRequirement> { requested.Copy() }, availability);
    }
    internal void ReleaseNavalProtections(string tag, ISet<string> retained)
    {
        if (!protectionProvincesByCountry.TryGetValue(tag, out var indexed)) return;
        var obsolete = new List<string>();
        foreach (string id in indexed) if (provinceProtections.TryGetValue((tag, id), out var held)
            && held.Exists(item => item.atSea) && (retained == null || !retained.Contains(id))) obsolete.Add(id);
        foreach (string id in obsolete) RemoveProvinceProtection(tag, id);
    }
    void ClearProvinceProtections()
    {
        if (provinceProtections.Count > 0) AvailabilityVersion++;
        provinceProtections.Clear(); protectionCountriesByProvince.Clear(); protectionProvincesByCountry.Clear();
    }
}
