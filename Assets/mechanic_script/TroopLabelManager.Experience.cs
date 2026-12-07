using UnityEngine;
using UnityEngine.UI;

public partial class TroopLabelManager
{
    static readonly Sprite[] ExperienceSprites = new Sprite[4];
    static readonly string[] ExperienceNames = { "", "Bronze", "Silver", "Gold" };

    public static Sprite ExperienceSprite(int rank)
    {
        rank = Mathf.Clamp(rank, 0, 3);
        if (rank == 0) return null;
        if (ExperienceSprites[rank] != null) return ExperienceSprites[rank];
        Texture2D texture = Resources.Load<Texture2D>("Icons/ArmyExperience/" + ExperienceNames[rank]);
        if (texture == null) return null;
        ExperienceSprites[rank] = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
            new Vector2(.5f, .5f), 100f);
        return ExperienceSprites[rank];
    }

    void SetLabelExperience(LabelRefs label, int rank)
    {
        if (label.unit != null) label.unit.experienceRank = rank;
        if (label.experienceImage == null) return;
        label.experienceImage.sprite = ExperienceSprite(rank);
        label.experienceImage.gameObject.SetActive(label.experienceImage.sprite != null);
    }

    string FindLandProfileLabelKey(string province, string owner, int rank, int tier = 0)
        => FindProfileLabelKey(province, owner, tier, rank);

    string FindProfileLabelKey(string province, string owner, int tier = 0, int rank = -1, bool? transport = null)
    {
        if (!_labelsByProvince.TryGetValue(province, out var keys)) return "";
        foreach (string key in keys)
            if (!key.EndsWith("|land_planned") && _labels.TryGetValue(key, out var label) && label.unit != null
                && label.unit.owner == owner && (tier <= 0 || label.unit.tier == tier)
                && (rank < 0 || label.unit.experienceRank == rank)
                && (!transport.HasValue || label.unit.transport == transport.Value)) return key;
        return "";
    }

    Color ProfileLabelColor(string province, string owner, int tier, int rank, bool transport = false)
        => ArmyManager.Instance?.IsArmyProfileSelected(province, owner, tier, rank, transport) == true
            ? new Color(1f, .85f, .3f) : Color.white;

    public bool TrySelectProvinceAtScreenPoint(Vector2 point)
    {
        if (cam == null) return false;
        foreach (var entry in _labels)
        {
            var label = entry.Value;
            var unit = label.unit;
            if (label.root == null || !label.root.activeInHierarchy || label.bgRect == null || unit == null
                || entry.Key.EndsWith("|land_planned")) continue;
            bool hit = RectTransformUtility.RectangleContainsScreenPoint(label.bgRect, point, cam);
            if (!hit && unit.enabled && unit.renderer != null)
            {
                var bounds = unit.renderer.bounds;
                Ray ray = cam.ScreenPointToRay(point);
                hit = bounds.IntersectRay(ray);
            }
            if (!hit) continue;
            MapManager.Instance?.SelectArmyProvince(unit.province);
            return true;
        }
        return false;
    }

    public void RefreshArmySelectionVisuals()
    {
        _movementVisualsDirty = true;
        foreach (var visible in _labels.Values)
            if (visible.text != null && visible.unit != null)
                visible.text.color = ProfileLabelColor(visible.unit.province, visible.unit.owner, visible.unit.tier,
                    visible.unit.experienceRank, visible.unit.transport);
    }

    void RefreshProvinceUnitIcon(string province)
    {
        if (!_labelsByProvince.TryGetValue(province, out var keys)) return;
        foreach (string key in keys)
            if (!key.EndsWith("|land_planned") && _labels.TryGetValue(key, out var label) && label.unit != null)
                SetUnitIcon(label, label.unit.owner, label.unit.tier, label.unit.ship, label.root != null && label.root.activeSelf, label.unit.transport);
    }
}
