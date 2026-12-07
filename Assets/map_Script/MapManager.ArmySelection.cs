using System.Collections.Generic;
using System;
using System.Collections;
using UnityEngine;

public partial class MapManager
{
    [Header("Askerli Vilayet - Komşu Vurgusu")]
    [Range(0f, .9f)] public float armyNeighborGlowRatio = .45f;
    Texture2D armyNeighborData;
    Color32[] armyNeighborPixels;
    readonly Dictionary<string, int> armyProvinceSlots = new Dictionary<string, int>();
    readonly List<string> armyNeighborIds = new List<string>();
    readonly List<string> armyReachableIds = new List<string>();
    readonly Dictionary<string, int> armyReachableDistances = new Dictionary<string, int>();
    readonly Dictionary<string, int> armyNeighborDistances = new Dictionary<string, int>();
    string armySelectionId;
    bool armySelectionHasTroops, armySelectionHidden;
    float nextArmySelectionRefresh;
    public Camera MapCamera => cam;

    public void ResetCameraInputForArmySelection() => ResetCameraInputState();

    public void SelectArmyProvince(string provinceId)
    {
        var province = GetProvince(provinceId);
        if (province == null) return;
        SelectProvince(province);
    }

    bool SelectedProvinceHasArmy(ProvinceData province)
    {
        string player = CountryManager.Instance?.PlayerTag;
        if (province == null || string.IsNullOrEmpty(player)) return false;
        var army = ArmyManager.Instance;
        return army != null && army.GetMovementAvailability(province.id, player).CanIssueMove;
    }

    void CollectReachableArmyNeighbors(ProvinceData province)
    {
        armyReachableIds.Clear();
        armyReachableDistances.Clear();
        if (!SelectedProvinceHasArmy(province)) return;
        string player = CountryManager.Instance?.PlayerTag;
        var army = ArmyManager.Instance;
        var points = CountryActionPoints.Current;
        if (army == null || points == null) return;
        army.GetMilitaryReachableDistances(province.id, player, armyReachableDistances);
        foreach (var reachable in armyReachableDistances)
        {
            string id = reachable.Key;
            var neighbor = GetProvince(id);
            if (id == province.id || neighbor == null || (!neighbor.IsLand && !neighbor.IsSea) ||
                armyReachableIds.Contains(id)) continue;
            // Use the same access and HP rules as an actual direct movement order.
            if (army.TryGetMilitaryPreviewHPCost(player, province.id, id, reachable.Value, out float cost) && points.CanSpendHP(player, cost))
                armyReachableIds.Add(id);
        }
    }

    void UpdateArmySelection()
    {
        if (armySelectionHidden || Time.unscaledTime < nextArmySelectionRefresh) return;
        nextArmySelectionRefresh = Time.unscaledTime + .25f;
        bool hasArmy = SelectedProvinceHasArmy(selected);
        CollectReachableArmyNeighbors(selected);
        bool changed = armyNeighborIds.Count != armyReachableIds.Count;
        for (int i = 0; !changed && i < armyNeighborIds.Count; i++)
            changed = armyNeighborIds[i] != armyReachableIds[i]
                || !armyNeighborDistances.TryGetValue(armyNeighborIds[i], out int oldDistance)
                || !armyReachableDistances.TryGetValue(armyNeighborIds[i], out int newDistance) || oldDistance != newDistance;
        if (armySelectionId != selected?.id || armySelectionHasTroops != hasArmy || changed)
            RefreshArmySelection(selected);
    }

    void RefreshArmySelection(ProvinceData province)
    {
        ClearArmyNeighborSelection();
        armySelectionHidden = false;
        armySelectionId = province?.id;
        armySelectionHasTroops = SelectedProvinceHasArmy(province);
        CollectReachableArmyNeighbors(province);
        if (!armySelectionHasTroops || armyReachableIds.Count == 0 || !EnsureMapModeTextures()) return;
        if (armyNeighborData == null)
        {
            armyNeighborData = new Texture2D(ModeTableSize, ModeTableSize, TextureFormat.RGBA32, false, true)
                { name = "Army neighbor highlights", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            armyNeighborPixels = new Color32[ModeTableSize * ModeTableSize];
            for (int i = 0; i < all.Count; i++)
                if (all[i] != null) armyProvinceSlots[all[i].id] = i + 1;
        }
        foreach (string id in armyReachableIds)
        {
            var neighbor = GetProvince(id);
            if (id == province.id || neighbor == null || neighbor.IsLake || !armyProvinceSlots.TryGetValue(id, out int slot)) continue;
            armyNeighborIds.Add(id);
            int distance = armyReachableDistances.TryGetValue(id, out int steps) ? steps : 1;
            armyNeighborDistances[id] = distance;
            byte intensity = (byte)Mathf.RoundToInt(255f * Mathf.Pow(.6f, distance - 1));
            armyNeighborPixels[slot] = new Color32(intensity, 0, 0, 255);
        }
        armyNeighborData.SetPixels32(armyNeighborPixels);
        armyNeighborData.Apply(false);
        ApplyArmyNeighborShaderState();
        MapArrowDrawer.Instance?.DrawArmyNeighborLinks(province.id, armyNeighborIds);
    }

    void ApplyArmyNeighborShaderState()
    {
        if (mat == null) return;
        if (armyNeighborData != null) mat.SetTexture("_ArmyNeighborData", armyNeighborData);
        mat.SetFloat("_ArmyNeighborEnabled", !armySelectionHidden && armyNeighborIds.Count > 0 ? 1f : 0f);
        mat.SetFloat("_ArmyNeighborGlowRatio", Mathf.Clamp(armyNeighborGlowRatio, 0f, .9f));
    }

    void ClearArmyNeighborSelection()
    {
        if (armyNeighborPixels != null)
            foreach (string id in armyNeighborIds)
                if (armyProvinceSlots.TryGetValue(id, out int slot)) armyNeighborPixels[slot] = default;
        armyNeighborIds.Clear();
        armyNeighborDistances.Clear();
        armySelectionId = null;
        armySelectionHasTroops = false;
        armySelectionHidden = true;
        if (mat != null) mat.SetFloat("_ArmyNeighborEnabled", 0f);
        MapArrowDrawer.Instance?.ClearArmyNeighborLinks();
    }

    void DisposeArmySelection()
    {
        ClearArmyNeighborSelection();
        if (armyNeighborData != null) Destroy(armyNeighborData);
        armyNeighborData = null;
    }

    public Vector3 GetWorldPositionNear(Vector3 point, Vector3 reference)
    {
        point.x = WrapWorldXNear(point.x, reference.x);
        return point;
    }

    public IEnumerator FocusBattleCamera(string provinceId, float duration, Func<bool> skip, string sourceId = null)
    {
        ResetCameraInputState();
        Vector3? center = GetProvinceWorldCenter(provinceId);
        if (!center.HasValue || cam == null || skip == null) yield break;
        Vector3 from = cam.transform.position;
        Vector3 to = new Vector3(center.Value.x, center.Value.y, from.z);
        float initialZoom = cam.orthographicSize, targetZoom = initialZoom;
        Vector3? source = string.IsNullOrEmpty(sourceId) ? null : GetProvinceWorldCenter(sourceId);
        if (source.HasValue)
        {
            Vector3 nearSource = GetWorldPositionNear(source.Value, center.Value);
            Vector3 middle = (nearSource + center.Value) * .5f;
            to = new Vector3(middle.x, middle.y, from.z);
            Vector3 span = Quaternion.Inverse(cam.transform.rotation) * (center.Value - nearSource);
            targetZoom = Mathf.Max(initialZoom, Mathf.Max(Mathf.Abs(span.y), Mathf.Abs(span.x) / Mathf.Max(.1f, cam.aspect)) * .65f);
        }
        float elapsed = 0;
        duration = Mathf.Max(.01f, duration);
        while (elapsed < duration && !skip() && cam != null)
        {
            float t = Mathf.Clamp01(elapsed / duration);
            t = t * t * (3f - 2f * t);
            cam.transform.position = Vector3.Lerp(from, to, t);
            if (source.HasValue) cam.orthographicSize = Mathf.Lerp(initialZoom, targetZoom, t);
            elapsed += Time.unscaledDeltaTime;
            yield return null;
        }
        if (cam != null && !skip())
        {
            cam.transform.position = to;
            if (source.HasValue) cam.orthographicSize = targetZoom;
        }
    }
}
