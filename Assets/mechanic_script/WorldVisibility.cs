using System.Collections.Generic;

// Birlik etiketleri ve bot okuması aynı mevcut coğrafi görüş kuralını kullanır.
// Kamera/zoom, gözlemci veya izleyici UI durumu bu oyun kuralının girdisi değildir.
internal static class WorldVisibility
{
    static bool SharesVision(string observer, string owner)
        => !string.IsNullOrEmpty(owner) && observer == CountryManager.Instance?.PlayerTag
            && DiplomacyManager.Instance?.IsAllianceActive(observer, owner) == true;

    internal static bool HasUnits(string observer, ProvinceData province, ArmyManager army)
    {
        if (province == null || army == null) return false;
        if (province.IsSea)
        {
            foreach (var stack in army.GetSeaTroopStacks(province.id))
                if (stack.Amount > 0 && (stack.OwnerTag == observer || SharesVision(observer, stack.OwnerTag))) return true;
        }
        else
        {
            foreach (var stack in army.GetLandTroopStacks(province.id))
                if (stack.Amount > 0 && (stack.OwnerTag == observer || SharesVision(observer, stack.OwnerTag))) return true;
        }
        return false;
    }

    static bool Territory(string observer, ProvinceData province)
        => province != null && (province.OwnerTag == observer || province.ControllerTag == observer
            || SharesVision(observer, province.OwnerTag) || SharesVision(observer, province.ControllerTag));

    internal static bool CanObserveProvince(string observer, ProvinceData province, MapManager map, ArmyManager army, Build buildings)
    {
        if (string.IsNullOrEmpty(observer) || province == null) return false;
        if (Territory(observer, province) || HasUnits(observer, province, army)) return true;
        return map != null && (HasLocalContact(observer, province, map, army) || (buildings != null && buildings.RevealsProvince(province.id, observer)));
    }

    // Tamlık işareti gizli yığının gerçekten var olup olmadığına bağlı değildir.
    // Kendi ordusunun yabancı karada olması diğer bütün aktörleri otomatik açmaz.
    internal static bool CanObserveAllUnits(string observer, ProvinceData province, MapManager map, ArmyManager army, Build buildings)
    {
        if (string.IsNullOrEmpty(observer) || province == null || map == null) return false;
        return Territory(observer, province) || (province.IsSea && HasUnits(observer, province, army))
            || HasLocalContact(observer, province, map, army) || (buildings != null && buildings.RevealsProvince(province.id, observer));
    }

    internal static bool CanObserveUnit(string observer, ProvinceData province, string owner, MapManager map, ArmyManager army, Build buildings,
        bool? observerPresent = null)
    {
        if (string.IsNullOrEmpty(observer) || province == null || string.IsNullOrEmpty(owner)) return false;
        if (owner == observer || SharesVision(observer, owner) || Territory(observer, province)) return true;
        DiplomacyManager diplomacy = DiplomacyManager.Instance;
        if (diplomacy != null && diplomacy.IsAtWar(observer, owner)) return true;
        if (map == null) return false;
        bool present = observerPresent ?? HasUnits(observer, province, army);
        if (province.IsSea && present) return true;
        if (HasLocalContact(observer, province, map, army) || (buildings != null && buildings.RevealsProvince(province.id, observer))) return true;
        return false;
    }

    static bool HasLocalContact(string observer, ProvinceData province, MapManager map, ArmyManager army)
    {
        IReadOnlyList<string> neighbors = AdjacencyManager.Instance != null
            ? AdjacencyManager.Instance.GetAllNeighborsReadOnly(province.id) : province.neighbors;
        if (neighbors == null) return false;
        for (int index = 0; index < neighbors.Count; index++)
        {
            var next = map.GetProvince(neighbors[index]);
            if (next != null && ((next.IsLand && Territory(observer, next)) || HasUnits(observer, next, army))) return true;
        }
        return false;
    }
}
