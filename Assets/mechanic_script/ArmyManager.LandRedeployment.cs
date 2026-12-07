using System;
using System.Collections.Generic;

public partial class ArmyManager
{
    // Aynı yetkili navigasyonun sınırlı, çok hedefli kara görünümü. Hareket yürütmez.
    // Güvenli aday kenarlarının tamamı FriendlyMovementHP: BFS bu alt grafikte
    // hem adım hem doğrudan emir HP toplamını küçültür. Rota indirimi uygulanmaz.
    internal Dictionary<string, List<string>> BuildLandRedeploymentPaths(string actor, string source,
        IReadOnlyList<string> targets, Func<string, bool> allowed, int maximumVisited, int maximumPath, out bool limited,
        int plannedTier = 0, int plannedExperience = -1)
    {
        limited = false;
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (maximumVisited < 1 || maximumPath < 2 || targets == null || allowed == null || !allowed(source)) return result;
        var wanted = new HashSet<string>(targets, StringComparer.Ordinal); wanted.Remove(source);
        var parents = new Dictionary<string, string>(StringComparer.Ordinal) { [source] = null };
        var depths = new Dictionary<string, int>(StringComparer.Ordinal) { [source] = 1 };
        var queue = new Queue<string>(); queue.Enqueue(source);
        while (queue.Count > 0 && wanted.Count > 0)
        {
            string current = queue.Dequeue();
            if (depths[current] >= maximumPath) { limited = true; continue; }
            foreach (string next in GetRedeploymentNeighbors(current))
            {
                if (parents.ContainsKey(next) || !allowed(next) || !CanRedeployLandStep(actor, source, current, next, plannedTier, plannedExperience)) continue;
                if (parents.Count >= maximumVisited) { limited = true; continue; }
                parents.Add(next, current); depths.Add(next, depths[current] + 1); queue.Enqueue(next);
                if (!wanted.Remove(next)) continue;
                var path = new List<string>();
                for (string cursor = next; cursor != null; cursor = parents[cursor]) path.Add(cursor);
                path.Reverse(); result.Add(next, path);
            }
        }
        return result;
    }

    internal bool CanRedeployLandStep(string actor, string profileSource, string from, string to, int plannedTier = 0, int plannedExperience = -1)
    {
        var map = MapManager.Instance;
        if (map?.GetProvince(from)?.IsLand != true || map.GetProvince(to)?.IsLand != true
            || !CanTransitStep(actor, from, to, profileSource)
            || !CanEnterWithExperience(actor, to, plannedExperience >= 0 ? plannedExperience : GetArmyExperienceRank(profileSource, actor))
            || plannedTier > 0 && !CanShareUnitTier(to, actor, plannedTier)) return false;
        return TryGetMovementHPCost(actor, from, to, out float cost, plannedExperience, -1, profileSource)
            && cost == ActionPointRules.FriendlyMovementHP;
    }
    IReadOnlyList<string> GetRedeploymentNeighbors(string id)
    {
        var adjacency = AdjacencyManager.Instance;
        if (adjacency != null) return adjacency.GetAllNeighborsDeterministicReadOnly(id);
        var ordered = new List<string>(GetTransitNeighbors(id)); ordered.Sort(StringComparer.Ordinal); return ordered;
    }

    internal bool HasBoundedLandConnection(string source, string destination, int maximumVisited, out bool limited)
    {
        limited = false;
        var map = MapManager.Instance;
        if (map?.GetProvince(source)?.IsLand != true || map.GetProvince(destination)?.IsLand != true) return false;
        var visited = new HashSet<string>(StringComparer.Ordinal) { source };
        var queue = new Queue<string>(); queue.Enqueue(source);
        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            if (current == destination) return true;
            foreach (string next in GetRedeploymentNeighbors(current))
            {
                if (visited.Contains(next) || map.GetProvince(next)?.IsLand != true) continue;
                if (visited.Count >= maximumVisited) { limited = true; continue; }
                visited.Add(next); queue.Enqueue(next);
            }
        }
        return false;
    }
}
