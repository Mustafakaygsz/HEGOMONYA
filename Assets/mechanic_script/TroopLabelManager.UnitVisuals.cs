using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Unity.Profiling;

public partial class TroopLabelManager
{
    static readonly ProfilerMarker MovementVisualMarker = new ProfilerMarker("Hegomonya.ArmyTransit");
    [Header("Birlik ikonlarÄ± (sayÄ± etiketinin Ã¼stÃ¼nde)")]
    [Min(12f)] public float unitIconPixelSize = 72f;
    [Min(1f)] public float unitIconScaleMultiplier = 2.25f;
    [Min(0f)] public float unitIconGapPixels = 3f;
    [Min(0)] public int maxAnimatedUnitIcons = 128;
    [Range(8f, 60f)] public float unitAnimationFrameRate = 30f;

    [Header("Asker boyutu — uzak / orta / yakın")]
    [Min(1f)] public float soldierFarScale = 4f / 3f;
    [Min(1f)] public float soldierMediumScale = 5f / 3f;
    [Min(1f)] public float soldierNearScale = 2f;
    [Range(0f, 1f)] public float soldierMediumDistance = .10f;
    [Range(0f, 1f)] public float soldierNearDistance = .05f;

    public int SoldierZoomStage
    {
        get
        {
            float distance = MapZoomPresentation.Distance(cam, mapQuad != null ? mapQuad.transform : null);
            float near = Mathf.Min(soldierNearDistance, soldierMediumDistance);
            float medium = Mathf.Max(soldierNearDistance, soldierMediumDistance);
            return distance <= near ? 2 : distance <= medium ? 1 : 0;
        }
    }

    public float SoldierIconPixelSize => GetUnitIconPixelSize(false);

    float GetUnitIconPixelSize(bool ship, bool transport = false, string provinceId = null)
    {
        float size = unitIconPixelSize * unitIconScaleMultiplier;
        // Only the art changes. Label layout, hit areas and troop text keep their scale.
        if (ship) size *= 2f * (transport ? .85f * .75f : 1.15f);
        else
        {
            float far = Mathf.Max(1f, soldierFarScale);
            float medium = Mathf.Max(far, soldierMediumScale);
            float near = Mathf.Max(medium, soldierNearScale);
            int stage = SoldierZoomStage;
            size *= stage == 0 ? far : stage == 1 ? medium : near;
        }
        float cellWidth = MapManager.Instance != null ? MapManager.Instance.HexCellWidth : 0f;
        if (cellWidth <= 0f || LabelWorldUnitsPerPixel <= 0f) return size;
        float span = !string.IsNullOrEmpty(provinceId) && MapManager.Instance != null
            ? MapManager.Instance.GetProvinceHexSpan(provinceId) : 1f;
        float maxWorldSize = cellWidth * span * (ship ? 1.35f : 1.25f);
        return Mathf.Min(size, maxWorldSize / LabelWorldUnitsPerPixel);
    }

    float LabelWorldUnitsPerPixel => cam != null
        ? cam.orthographicSize * 2f / Mathf.Max(1, cam.pixelHeight) : 0f;

    float LabelWorldScale => targetPixelHeight * LabelWorldUnitsPerPixel / CANVAS_UNIT_H;

    float GetLabelWorldScale(LabelRefs label)
    {
        float cellWidth = MapManager.Instance != null ? MapManager.Instance.HexCellWidth : 0f;
        if (cellWidth <= 0f || label.bgRect == null) return LabelWorldScale;
        float span = label.unit != null && !string.IsNullOrEmpty(label.unit.province) && MapManager.Instance != null
            ? MapManager.Instance.GetProvinceHexSpan(label.unit.province) : 1f;
        Vector2 box = label.bgRect.sizeDelta;
        float maxWorldWidth = cellWidth * Mathf.Max(1.85f, span * 1.65f);
        float minReadableScale = LabelWorldUnitsPerPixel > 0f
            ? Mathf.Min(LabelWorldScale, 15f * LabelWorldUnitsPerPixel / CANVAS_UNIT_H) : LabelWorldScale;
        return Mathf.Min(LabelWorldScale, Mathf.Max(minReadableScale, maxWorldWidth / Mathf.Max(1f, box.x)));
    }

    public bool TryGetUnitIconWorldPosition(string province, string owner, out Vector3 position, int tier = 0, int rank = -1, bool? transport = null)
    {
        position = Vector3.zero;
        if (!_initialized || string.IsNullOrEmpty(province) || !_labelsByProvince.TryGetValue(province, out var keys)) return false;
        UnitIconView representative = null;
        foreach (string key in keys)
            if (_labels.TryGetValue(key, out var label) && label.root != null && label.root.activeSelf
                && label.unit != null && label.unit.enabled && label.unit.art != null)
            {
                if (label.unit.owner != owner || (tier > 0 && label.unit.tier != tier)
                    || (rank >= 0 && label.unit.experienceRank != rank)
                    || (transport.HasValue && label.unit.transport != transport.Value)) continue;
                representative = label.unit;
                if (tier > 0 || ArmyManager.Instance?.IsArmyProfileSelected(province, owner, label.unit.tier,
                    label.unit.experienceRank, label.unit.transport) == true) break;
            }
        if (representative == null)
            return rank >= 0 && TryGetUnitIconWorldPosition(province, owner, out position, tier, -1, transport);
        position = UnitIconWorldPosition(representative);
        return true;
    }

    // Shared material/frame cache and one update loop; no per-unit Animator or coroutine.
    sealed class UnitIconView
    {
        public Transform art;
        public SpriteRenderer renderer;
        public string owner, pulseKey, province;
        public int tier, experienceRank, direction = 6;
        public Vector3 groupOffset;
        public bool ship, transport, enabled, animated;
        public Vector3 rest;
        public float size, phase;
        public Vector2 heading = Vector2.down;
    }

    struct UnitPulse
    {
        public Vector2 heading;
        public float start, until;
        public bool combat, damaged, defending;
    }

    sealed class ArmyTransitVisual
    {
        public int routeId;
        public string fromId, toId, ownerTag;
        public string pulseKey;
        public int amount, tier;
        public int direction = 6;
        public bool ship, transport;
        public GameObject root;
        public Text text;
        public SpriteRenderer icon;
        public LabelRefs label;
        public Vector3 fromPosition, toPosition, labelOffset;
        public float arrivalUntil;
        public float segmentStartProgress, progress;
        public bool moving, arriving;
    }

    readonly Sprite[] _unitSprites = new Sprite[48];
    readonly Dictionary<string, UnitPulse> _unitPulses = new Dictionary<string, UnitPulse>();
    readonly List<string> _expiredUnitPulses = new List<string>();
    readonly Dictionary<int, ArmyTransitVisual> _armyTransitVisuals = new Dictionary<int, ArmyTransitVisual>();
    readonly List<ArmyManager.RoutePathSnapshot> _requestedMovementVisuals = new List<ArmyManager.RoutePathSnapshot>();
    readonly HashSet<string> _projectedMovementSources = new HashSet<string>();
    readonly Dictionary<string, int> _outgoingMovementAmounts = new Dictionary<string, int>();
    bool _movementVisualsDirty;
    bool _movementProjectionDirty;
    bool _movementOrdersDirty;
    bool _wasLandTransitMoving;
    bool _wasShipTransitMoving;
    readonly HashSet<int> _movementKeep = new HashSet<int>();
    readonly Dictionary<string, int> _movementOutgoingScratch = new Dictionary<string, int>();
    readonly List<int> _movementRemovals = new List<int>();
    readonly HashSet<int> _turnResetMovementRoutes = new HashSet<int>();
    Material _unitMaterial;
    LandUnitSpriteAnimationSet _landUnitAnimations;
    LandUnitSpriteAnimationSet _shipUnitAnimations;
    LandUnitSpriteAnimationSet _transportUnitAnimations;
    float _nextUnitFrame, _nextUnitPrune;

    void InitializeUnitVisuals()
    {
        Texture2D atlas = Resources.Load<Texture2D>("Icons/Units/UnitAtlas");
        if (atlas == null || atlas.width != 1024 || atlas.height != 768)
        {
            Debug.LogError("[TroopLabelManager] Resources/Icons/Units/UnitAtlas.png eksik veya 1024x768 boyutunda değil. Birlik SVG'lerinden tools/RenderUnitDirections.cjs ile üretin.", this);
            return;
        }
        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null) return;
        _unitMaterial = new Material(shader);
        UpdateStartupPresentation();
        for (int row = 0; row < 6; row++)
            for (int direction = 0; direction < 8; direction++)
                _unitSprites[row * 8 + direction] = Sprite.Create(atlas,
                    new Rect(direction * 128, (5 - row) * 128, 128, 128),
                    new Vector2(.5f, .5f), 128, 0, SpriteMeshType.FullRect);
        _landUnitAnimations = LandUnitSpriteAnimationSet.Load();
        _shipUnitAnimations = LandUnitSpriteAnimationSet.Load("Icons/Units/AnimatedShips/");
        _transportUnitAnimations = LandUnitSpriteAnimationSet.Load("Icons/Units/TransportShip/");
    }

    LandUnitSpriteAnimationSet UnitAnimations(bool ship, bool transport = false)
        => ship ? (transport ? _transportUnitAnimations : _shipUnitAnimations) : _landUnitAnimations;

    Sprite GetUnitSprite(int tier, bool ship, int direction, LandUnitMotion motion = LandUnitMotion.Idle, float elapsed = 0f, bool transport = false)
    {
        LandUnitSpriteAnimationSet animations = UnitAnimations(ship, transport);
        if (animations != null)
            return animations.GetFrame(tier, direction, motion, elapsed);
        return _unitSprites[(ship ? 24 : 0) + (Mathf.Clamp(tier, 1, 3) - 1) * 8 + (direction % 8 + 8) % 8];
    }

    UnitIconView CreateUnitIcon(Transform parent, string province)
    {
        GameObject art = new GameObject("UnitIcon");
        art.transform.SetParent(parent, false);
        SpriteRenderer renderer = art.AddComponent<SpriteRenderer>();
        renderer.sharedMaterial = _unitMaterial;
        renderer.sortingOrder = 51; // Models render above the troop label Canvas (50).
        renderer.enabled = false;
        return new UnitIconView { art = art.transform, renderer = renderer, province = province,
            phase = (parent.GetInstanceID() & 255) * .0245437f };
    }

    void SetUnitIcon(LabelRefs label, string owner, int tier, bool ship, bool show, bool transport = false)
    {
        if (label.unitTypeImage != null)
        {
            label.unitTypeImage.sprite = LabelUnitTypeSprite(ship, transport);
            label.unitTypeImage.gameObject.SetActive(label.unitTypeImage.sprite != null);
        }
        UnitIconView view = label.unit;
        if (view == null || view.renderer == null) return;
        int clampedTier = Mathf.Clamp(tier, 1, 3);
        bool enabled = show && _unitMaterial != null;
        transport = ship && transport;
        if (view.owner == owner && view.tier == clampedTier && view.ship == ship && view.transport == transport && view.enabled == enabled)
            return;
        if (view.owner != owner || view.ship != ship || view.transport != transport)
        {
            ResetUnitPose(view);
            // Face down the map so neighboring ships show their hulls vertically.
            view.direction = 6;
            view.heading = Vector2.down;
        }
        view.owner = owner;
        view.pulseKey = UnitPulseKey(view.province, owner);
        view.tier = Mathf.Clamp(tier, 1, 3);
        view.ship = ship;
        view.transport = transport;
        view.enabled = show && _unitMaterial != null;
        view.renderer.enabled = view.enabled;
        view.renderer.sprite = GetUnitSprite(view.tier, ship, view.direction, transport: view.transport);
        LayoutUnitIcon(label);
    }

    void LayoutUnitIcon(LabelRefs label)
        => LayoutUnitIcon(label, GetUnitIconPixelSize(label.unit != null && label.unit.ship,
            label.unit != null && label.unit.transport, label.unit != null ? label.unit.province : null));

    void LayoutUnitIcon(LabelRefs label, float pixelSize)
    {
        UnitIconView view = label.unit;
        if (view == null || label.bgRect == null) return;
        float previousSize = view.size;
        Vector3 previousRest = view.rest;
        float unitsPerPixel = CANVAS_UNIT_H / Mathf.Max(1f, targetPixelHeight);
        if (MapManager.Instance != null && MapManager.Instance.UsesHexWorld && LabelWorldUnitsPerPixel > 0f)
            unitsPerPixel = LabelWorldUnitsPerPixel / Mathf.Max(.000001f, GetLabelWorldScale(label));
        view.size = pixelSize * unitsPerPixel;
        float pivotY = UnitAnimations(view.ship, view.transport)?.Pivot.y ?? .5f;
        // Keep the visible hull/feet close to the label instead of preserving
        // the animation frame's transparent lower margin as empty map space.
        float bottomInset = UnitAnimations(view.ship, view.transport) != null ? (view.ship ? .18f : .035f) : 0f;
        view.rest = new Vector3(0, label.bgRect.sizeDelta.y * .5f +
            unitIconGapPixels * unitsPerPixel + view.size * (pivotY - bottomInset), -.02f) + view.groupOffset;
        // Resize without restarting the current frame or changing the sword pose.
        if (view.art == null || (Mathf.Approximately(previousSize, view.size) && previousRest == view.rest)) return;
        if (view.art.localPosition != view.rest) view.art.localPosition = view.rest;
        Vector3 scale = Vector3.one * view.size;
        if (view.art.localScale != scale) view.art.localScale = scale;
    }

    Vector3 UnitLabelWorldOffset(LabelRefs label)
    {
        if (label.root == null || label.unit == null || !label.unit.enabled || label.unit.art == null)
            return Vector3.zero;
        // Center the label until the large art appears, then hand the center over to the art.
        float centerY = label.unit.rest.y - label.unit.groupOffset.y + UnitArtCenterOffset(label.unit);
        return label.root.transform.TransformVector(Vector3.up * centerY)
            * UnitIconVisibility(label.unit);
    }

    float UnitArtCenterOffset(UnitIconView unit)
    {
        if (MapManager.Instance == null || !MapManager.Instance.UsesHexWorld) return 0f;
        float pivotY = UnitAnimations(unit.ship, unit.transport)?.Pivot.y ?? .5f;
        return unit.size * (.5f - pivotY);
    }

    float UnitIconVisibility(UnitIconView unit)
    {
        Material material = unit?.renderer != null ? unit.renderer.sharedMaterial : null;
        return material != null ? Mathf.Clamp01(material.color.a) : 0f;
    }

    Vector3 UnitIconWorldPosition(UnitIconView unit)
    {
        if (unit?.art == null) return Vector3.zero;
        Transform parent = unit.art.parent;
        if (parent == null) return unit.art.position;
        Vector3 center = unit.art.position + parent.TransformVector(Vector3.up * UnitArtCenterOffset(unit));
        return Vector3.Lerp(parent.position, center, UnitIconVisibility(unit));
    }

    void ResetUnitPose(UnitIconView view)
    {
        if (view == null || view.art == null || view.renderer == null) return;
        view.art.localPosition = view.rest;
        view.art.localRotation = Quaternion.identity;
        view.art.localScale = Vector3.one * view.size;
        view.renderer.color = Color.white;
        Sprite idle = GetUnitSprite(view.tier, view.ship, view.direction, transport: view.transport);
        if (view.renderer.sprite != idle) view.renderer.sprite = idle;
        view.animated = false;
    }

    static string UnitPulseKey(string province, string owner) => province + "|" + owner;

    Vector2 UnitHeading(string fromId, string toId)
    {
        MapManager map = MapManager.Instance;
        ProvinceData from = map != null ? map.GetProvince(fromId) : null;
        ProvinceData to = map != null ? map.GetProvince(toId) : null;
        if (from == null || to == null) return Vector2.down;
        Vector3 delta = UVToWorldPos(to.cx, to.cy) - UVToWorldPos(from.cx, from.cy);
        if (map.horizontalWrapEnabled && _quadW > .001f)
            delta.x -= Mathf.Round(delta.x / _quadW) * _quadW;
        // Art and labels use the map plane; match headings in that local plane.
        delta = _worldCanvas.transform.InverseTransformDirection(delta);
        return ((Vector2)delta).sqrMagnitude > .0000001f ? ((Vector2)delta).normalized : Vector2.right;
    }

    void QueueUnitPulse(string province, string owner, Vector2 heading, bool combat, bool damaged, bool defending = false)
    {
        if (!_initialized || !isActiveAndEnabled || string.IsNullOrEmpty(province) || string.IsNullOrEmpty(owner)) return;
        ProvinceData data = MapManager.Instance?.GetProvince(province);
        // Hidden wars retain gameplay state but never allocate animation objects.
        if (data == null || !IsProvinceOnScreen(data)) return;
        if (!IsForeignTroopLabelVisible(data, owner, HasPlayerArmyInProvince(data))) return;
        string key = UnitPulseKey(province, owner);
        if (_unitPulses.TryGetValue(key, out UnitPulse previous) && previous.combat &&
            previous.until > Time.time && !combat) return;
        _unitPulses[key] = new UnitPulse { heading = heading, start = Time.time,
            until = Time.time + (combat ? 1.6f : .8f), combat = combat, damaged = damaged, defending = defending };
    }

    void OnArmyVisualMovement(string fromId, string toId, string owner)
    {
        if (!_initialized) return;
        foreach (ArmyTransitVisual view in _armyTransitVisuals.Values)
        {
            if (view == null || view.fromId != fromId || view.toId != toId || view.ownerTag != owner || view.arriving) continue;
            view.arriving = true;
            view.segmentStartProgress = view.progress;
            view.arrivalUntil = Time.unscaledTime;
        }
        Vector2 heading = UnitHeading(fromId, toId);
        QueueUnitPulse(fromId, owner, heading, false, false);
        QueueUnitPulse(toId, owner, heading, false, false);
    }

    void OnUnitCombat(ArmyManager.CombatReport report)
    {
        if (!_initialized || report == null) return;
        // Reports are emitted synchronously by the same turn-button call, before replay.
        if (TurnManager.Instance?.IsTransitioning == true)
            ResetAttackMovementVisuals(report.fromId, report.toId, report.attackerTag);
        _dirtyProvinceIds.Add(report.fromId);
        _dirtyProvinceIds.Add(report.toId);
        string player = CountryManager.Instance?.PlayerTag;
        if (string.IsNullOrEmpty(player) || (report.attackerTag != player && report.defenderTag != player) ||
            TurnManager.Instance?.IsTransitioning == true) return;
        Vector2 heading = UnitHeading(report.fromId, report.toId);
        QueueUnitPulse(report.fromId, report.attackerTag, heading, true, report.attackerLosses > 0);
        QueueUnitPulse(report.toId, report.defenderTag, -heading, true, report.defenderLosses > 0, true);
        if (report.attackerWon)
            QueueUnitPulse(report.toId, report.attackerTag, heading, true, report.attackerLosses > 0);
        // Failed attacks do not always emit OnTroopsMoved; refresh counts too.
        _dirtyProvinceIds.Add(report.fromId);
        _dirtyProvinceIds.Add(report.toId);
    }

    public void PrepareMovementVisualsForTurn()
    {
        if (!_initialized) return;
        foreach (ArmyManager.RoutePathSnapshot route in _requestedMovementVisuals)
        {
            if (route?.Path == null || route.Path.Count < 2 || !IsAttackMovement(route)) continue;
            ResetAttackMovementVisuals(route.Path[0], route.Path[1], route.ActorTag);
        }
        // Refresh while the turn has not yet suppressed presentation updates.
        foreach (string provinceId in _projectedMovementSources)
        {
            RefreshLabel(provinceId);
            ApplyOutgoingMovementProjection(provinceId);
        }
    }

    bool IsAttackMovement(ArmyManager.RoutePathSnapshot route)
    {
        ProvinceData target = MapManager.Instance?.GetProvince(route.Path[1]);
        ArmyManager army = ArmyManager.Instance;
        if (target == null || army == null) return false;
        DiplomacyManager diplomacy = DiplomacyManager.Instance;
        if (target.IsLand)
        {
            ProvinceRuntimeData runtime = EconomyManager.Instance?.GetProvince(target.id);
            if (target.OwnerTag == route.ActorTag && runtime != null &&
                runtime.RebellionState == RebellionState.Active && runtime.RebelTroops > 0) return true;
            if (target.ControllerTag != route.ActorTag &&
                diplomacy != null && diplomacy.IsAtWar(route.ActorTag, target.ControllerTag)) return true;
            foreach (ArmyManager.LandTroopStack stack in army.GetLandTroopStacks(target.id))
                if (stack.Amount > 0 && diplomacy != null && diplomacy.IsAtWar(route.ActorTag, stack.OwnerTag)) return true;
        }
        else if (target.IsSea)
            foreach (ArmyManager.SeaTroopStack stack in army.GetSeaTroopStacks(target.id))
                if (stack.Amount > 0 && diplomacy != null && diplomacy.IsAtWar(route.ActorTag, stack.OwnerTag)) return true;
        return false;
    }

    void ResetAttackMovementVisuals(string fromId, string toId, string owner)
    {
        foreach (ArmyManager.RoutePathSnapshot route in _requestedMovementVisuals)
        {
            if (route?.Path == null || route.Path.Count < 2 || route.Path[0] != fromId ||
                route.Path[1] != toId || route.ActorTag != owner) continue;
            _turnResetMovementRoutes.Add(route.RouteId);
            RemoveArmyTransitVisual(route.RouteId);
        }
    }

    public void FinishMovementVisualsForTurn()
    {
        _turnResetMovementRoutes.Clear();
        _movementVisualsDirty = true;
        _movementOrdersDirty = true;
    }

    public void SetActiveMovementVisuals(IReadOnlyList<ArmyManager.RoutePathSnapshot> routes)
    {
        bool unchanged = (routes?.Count ?? 0) == _requestedMovementVisuals.Count;
        if (unchanged && routes != null)
            for (int index = 0; index < routes.Count; index++)
            {
                ArmyManager.RoutePathSnapshot next = routes[index], previous = _requestedMovementVisuals[index];
                if (next == null || next.Path == null || next.RouteId != previous.RouteId || next.Amount != previous.Amount ||
                    next.ActorTag != previous.ActorTag || next.ExperienceRank != previous.ExperienceRank || next.Tier != previous.Tier || next.Transport != previous.Transport
                    || next.Path.Count != previous.Path.Count) { unchanged = false; break; }
                for (int hop = 0; hop < next.Path.Count; hop++)
                    if (next.Path[hop] != previous.Path[hop]) { unchanged = false; break; }
                if (!unchanged) break;
            }
        if (unchanged) return;
        _requestedMovementVisuals.Clear();
        if (routes != null)
        {
            for (int index = 0; index < routes.Count; index++)
            {
                ArmyManager.RoutePathSnapshot route = routes[index];
                if (route == null || route.Path == null || route.Path.Count < 2) continue;
                _requestedMovementVisuals.Add(new ArmyManager.RoutePathSnapshot
                {
                    RouteId = route.RouteId,
                    ExperienceRank = route.ExperienceRank, Tier = route.Tier, Transport = route.Transport,
                    ActorTag = route.ActorTag,
                    Amount = route.Amount,
                    Path = new List<string>(route.Path)
                });
            }
        }
        _movementVisualsDirty = true;
        _movementOrdersDirty = true;
    }

    void ReconcileMovementVisuals()
    {
        _movementVisualsDirty = false;
        bool ordersChanged = _movementOrdersDirty;
        _movementOrdersDirty = false;
        if (ordersChanged)
        {
            foreach (string provinceId in _projectedMovementSources)
                RefreshProvinceAndNeighbors(provinceId);
            _projectedMovementSources.Clear();
            _outgoingMovementAmounts.Clear();
        }

        HashSet<int> keep = _movementKeep;
        Dictionary<string, int> outgoing = _movementOutgoingScratch;
        keep.Clear(); outgoing.Clear();
        for (int index = 0; index < _requestedMovementVisuals.Count; index++)
        {
            ArmyManager.RoutePathSnapshot route = _requestedMovementVisuals[index];
            if (route == null || route.Path == null || route.Path.Count < 2 || route.Amount <= 0) continue;
            string fromId = route.Path[0];
            string toId = route.Path[1];
            if (string.IsNullOrEmpty(fromId) || string.IsNullOrEmpty(toId) || string.IsNullOrEmpty(route.ActorTag)) continue;
            if (_turnResetMovementRoutes.Contains(route.RouteId)) continue;
            keep.Add(route.RouteId);
            outgoing[fromId] = (outgoing.TryGetValue(fromId, out int alreadyQueued) ? alreadyQueued : 0) + route.Amount;
            ProvinceData from = MapManager.Instance?.GetProvince(fromId);
            ProvinceData to = MapManager.Instance?.GetProvince(toId);
            bool authorized = from != null && IsForeignTroopLabelVisible(from, route.ActorTag, HasPlayerArmyInProvince(from));
            bool inView = IsProvinceOnScreen(from) || IsProvinceOnScreen(to);
            if (!authorized || !inView || !IsWithinLabelZoomRange(cam))
            {
                keep.Remove(route.RouteId);
                continue;
            }

            if (!_armyTransitVisuals.TryGetValue(route.RouteId, out ArmyTransitVisual view) || view == null || view.root == null)
            {
                view = CreateArmyTransitVisual(route, fromId, toId);
                if (view != null)
                {
                    view.arrivalUntil = Time.unscaledTime;
                    _armyTransitVisuals[route.RouteId] = view;
                }
                else _movementVisualsDirty = true; // Retry when the template creation budget becomes available.
                continue;
            }

            if (view.arriving) continue; // Finish the previous hop before beginning the next one.
            if (view.fromId != fromId || view.toId != toId || view.ownerTag != route.ActorTag)
            {
                bool arrivedAtPreviousHop = view.toId == fromId;
                view.ownerTag = route.ActorTag;
                SetTransitSegment(view, route, fromId, toId);
                view.arrivalUntil = Time.unscaledTime + (arrivedAtPreviousHop ? 0.30f : 0f);
                view.segmentStartProgress = 0f;
            }

            if (view.amount != route.Amount)
            {
                view.amount = route.Amount;
                SetLandLabelText(ref view.label, FormatUnitCount(view.amount, view.tier, view.ship), Color.white);
            }
        }

        List<int> removals = _movementRemovals;
        removals.Clear();
        foreach (var entry in _armyTransitVisuals)
            if (!keep.Contains(entry.Key) && !entry.Value.arriving) removals.Add(entry.Key);
        foreach (int routeId in removals)
            RemoveArmyTransitVisual(routeId);

        foreach (KeyValuePair<string, int> entry in outgoing)
        {
            if (ordersChanged && !battleReplayActive) ApplyOutgoingMovementProjection(entry.Key);
            _projectedMovementSources.Add(entry.Key);
            _outgoingMovementAmounts[entry.Key] = entry.Value;
        }
    }

    ArmyTransitVisual CreateArmyTransitVisual(ArmyManager.RoutePathSnapshot route, string fromId, string toId)
    {
        if (_worldCanvas == null || route == null ||
            !TryGetTransitTemplate(fromId, route.ActorTag, out LabelRefs template, route.ExperienceRank, route.Tier, route.Transport) || template.root == null)
            return null;

        GameObject root = Instantiate(template.root, _worldCanvas.transform, false);
        if (root == null) return null;
        root.name = $"ArmyTransit_{route.RouteId}";
        root.SetActive(true);
        // Isolate moving UI geometry from the static province label canvas.
        Canvas transitCanvas = root.AddComponent<Canvas>();
        transitCanvas.overrideSorting = true;
        transitCanvas.sortingOrder = _worldCanvas.sortingOrder;
        Text text = root.GetComponentInChildren<Text>(true);
        SpriteRenderer icon = root.GetComponentInChildren<SpriteRenderer>(true);
        if (text == null || icon == null)
        {
            Destroy(root);
            return null;
        }

        text.text = FormatTroopCount(route.Amount);
        text.color = Color.white;
        text.raycastTarget = false;
        foreach (Graphic graphic in root.GetComponentsInChildren<Graphic>(true))
            if (graphic != null) graphic.raycastTarget = false;

        ArmyTransitVisual view = new ArmyTransitVisual
        {
            routeId = route.RouteId,
            ownerTag = route.ActorTag,
            amount = route.Amount,
            root = root,
            text = text,
            icon = icon,
        };
        Image flag = root.transform.Find("Flag")?.GetComponent<Image>();
        RectTransform background = root.transform.Find("BG")?.GetComponent<RectTransform>();
        view.label = new LabelRefs
        {
            root = root, text = text, textRect = text.rectTransform,
            bgRect = background, flagRoot = flag != null ? flag.gameObject : null,
            flagRect = flag != null ? flag.rectTransform : null, flagImage = flag,
            unitTypeImage = root.transform.Find("UnitType")?.GetComponent<Image>(),
            experienceImage = root.transform.Find("Experience")?.GetComponent<Image>(),
            unit = new UnitIconView { art = icon.transform, renderer = icon, province = fromId,
                phase = (root.GetInstanceID() & 255) * .0245437f }
        };
        SetLandLabelText(ref view.label, FormatTroopCount(route.Amount), Color.white);
        SetTransitSegment(view, route, fromId, toId);
        return view;
    }

    bool TryGetTransitTemplate(string provinceId, string ownerTag, out LabelRefs label, int rank = -1, int tier = 0, bool? transport = null)
    {
        label = default;
        ProvinceData province = MapManager.Instance?.GetProvince(provinceId);
        if (province == null) return false;
        string key = FindProfileLabelKey(provinceId, ownerTag, tier, rank, transport);
        if (!_labels.TryGetValue(key, out label) || label.root == null)
        {
            RefreshLabel(provinceId);
            key = FindProfileLabelKey(provinceId, ownerTag, tier, rank, transport);
            if (!_labels.TryGetValue(key, out label) || label.root == null) return false;
        }
        return true;
    }

    void SetTransitSegment(ArmyTransitVisual view, ArmyManager.RoutePathSnapshot route, string fromId, string toId)
    {
        if (view == null || view.root == null) return;
        if (!TryGetTransitTemplate(fromId, route.ActorTag, out LabelRefs template, route.ExperienceRank, route.Tier, route.Transport) || template.root == null) return;

        MapManager map = MapManager.Instance;
        ProvinceData from = map?.GetProvince(fromId);
        ProvinceData to = map?.GetProvince(toId);
        if (from == null || to == null) return;

        Vector3 fromCenter = UVToWorldPos(from.cx, from.cy);
        Vector3 toCenter = UVToWorldPos(to.cx, to.cy);
        Vector3 delta = toCenter - fromCenter;
        if (map.horizontalWrapEnabled && _quadW > .001f)
        {
            delta.x -= Mathf.Round(delta.x / _quadW) * _quadW;
            toCenter = fromCenter + delta;
        }

        view.fromId = fromId;
        view.toId = toId;
        view.pulseKey = UnitPulseKey(toId, view.ownerTag);
        view.fromPosition = fromCenter;
        view.toPosition = toCenter;
        string templateKey = FindProfileLabelKey(fromId, route.ActorTag, route.Tier, route.ExperienceRank, route.Transport);
        PositionSeaLabel(templateKey, template.root);
        view.fromPosition = template.unit?.art != null ? UnitIconWorldPosition(template.unit) : fromCenter;
        view.labelOffset = Vector3.zero;
        view.ship = from.IsSea;
        view.transport = view.ship && (route.Tier > 0 ? route.Transport : IsTransportAt(fromId, route.ActorTag));
        view.tier = route.Tier > 0 ? route.Tier : GetTransitTier(fromId, route.ActorTag, view.ship);
        SetLabelExperience(view.label, route.ExperienceRank >= 0 ? route.ExperienceRank
            : ArmyManager.Instance?.GetArmyExperienceRank(fromId, route.ActorTag) ?? 0);
        view.label.unit.province = fromId;
        SetUnitIcon(view.label, route.ActorTag, view.tier, view.ship, true, view.transport);
        ApplyLabelLayout(view.label, FormatUnitCount(route.Amount, view.tier, view.ship), view.label.flagRoot != null && view.label.flagRoot.activeSelf);
        if (view.text != null) view.text.text = FormatUnitCount(route.Amount, view.tier, view.ship);
        if (view.icon != null)
        {
            view.direction = 6;
            if (view.label.unit != null) view.label.unit.direction = view.direction;
            view.icon.sprite = GetUnitSprite(view.tier, view.ship, view.direction, transport: view.transport);
        }
        view.root.transform.localScale = template.root.transform.localScale;
    }

    bool IsTransportAt(string provinceId, string ownerTag)
    {
        ArmyManager army = ArmyManager.Instance;
        if (army == null) return false;
        foreach (ArmyManager.SeaTroopStack stack in army.GetSeaTroopStacks(provinceId))
            if (stack.OwnerTag == ownerTag) return stack.IsTransport;
        return false;
    }

    int GetTransitTier(string provinceId, string ownerTag, bool ship)
    {
        if (ship)
        {
            ArmyManager army = ArmyManager.Instance;
            if (army != null)
            {
                List<ArmyManager.SeaTroopStack> stacks = army.GetSeaTroopStacks(provinceId);
                for (int index = 0; index < stacks.Count; index++)
                    if (stacks[index].OwnerTag == ownerTag) return stacks[index].Tier;
            }
            return 1;
        }

        ArmyManager landArmy = ArmyManager.Instance;
        if (landArmy != null)
            foreach (ArmyManager.LandTroopStack stack in landArmy.GetLandTroopStacks(provinceId))
                if (stack.OwnerTag == ownerTag) return stack.Tier;
        return 1;
    }

    void ApplyOutgoingMovementProjection(string provinceId)
    {
        ProvinceData province = MapManager.Instance?.GetProvince(provinceId);
        ArmyManager army = ArmyManager.Instance;
        if (province == null || army == null) return;

        foreach (ArmyManager.RoutePathSnapshot route in _requestedMovementVisuals)
        {
            if (route == null || route.Path == null || route.Path.Count < 2 || route.Path[0] != provinceId) continue;
            string key = FindProfileLabelKey(provinceId, route.ActorTag, route.Tier, route.ExperienceRank, route.Transport);
            if (!_labels.TryGetValue(key, out LabelRefs label) || label.root == null) continue;
            int total = province.IsSea ? army.GetSeaTroopStacks(provinceId).Find(stack => stack.OwnerTag == route.ActorTag
                    && (route.Tier <= 0 || stack.Tier == route.Tier) && (route.ExperienceRank < 0 || stack.ExperienceTier == route.ExperienceRank)
                    && stack.IsTransport == route.Transport).Amount :
                army.GetLandTroopStacks(provinceId).Find(stack => stack.OwnerTag == route.ActorTag && (route.Tier <= 0 || stack.Tier == route.Tier)
                    && (route.ExperienceRank < 0 || stack.ExperienceTier == route.ExperienceRank)).Amount;
            int moving = GetProjectedMovementAmount(provinceId, route.ActorTag, route.ExperienceRank, route.Tier, route.Transport);
            int remaining = Mathf.Max(0, total - moving);
            UpdateProjectedLabel(ref label, remaining);
            bool showIcon = remaining > 0;
            SetUnitIcon(label, route.ActorTag, label.unit != null ? label.unit.tier : 1, province.IsSea, showIcon,
                province.IsSea && label.unit != null && label.unit.transport);
        }
        RefreshProvinceUnitIcon(provinceId);
    }

    int GetProjectedMovementAmount(string provinceId, string owner, int rank = -1, int tier = 0, bool? transport = null)
    {
        int moving = 0;
        foreach (ArmyManager.RoutePathSnapshot route in _requestedMovementVisuals)
            if (route?.Path != null && route.Path.Count >= 2 && route.Path[0] == provinceId &&
                route.ActorTag == owner && !_turnResetMovementRoutes.Contains(route.RouteId) &&
                (rank < 0 || route.ExperienceRank < 0 || route.ExperienceRank == rank) &&
                (tier <= 0 || route.Tier <= 0 || route.Tier == tier) && (!transport.HasValue || route.Transport == transport.Value) &&
                !(_armyTransitVisuals.TryGetValue(route.RouteId, out ArmyTransitVisual transit) && transit.arriving))
                moving += route.Amount;
        foreach (ArmyTransitVisual view in _armyTransitVisuals.Values)
            if (view.arriving && view.toId == provinceId && view.ownerTag == owner
                && (rank < 0 || view.label.unit != null && view.label.unit.experienceRank == rank)
                && (tier <= 0 || view.tier == tier) && (!transport.HasValue || view.transport == transport.Value)) moving += view.amount;
        return moving;
    }

    void ApplyIncomingMovementProjection(ArmyTransitVisual view)
    {
        ProvinceData target = MapManager.Instance?.GetProvince(view.toId);
        ArmyManager army = ArmyManager.Instance;
        if (target == null || army == null) return;
        string key = FindProfileLabelKey(view.toId, view.ownerTag, view.tier, view.label.unit != null ? view.label.unit.experienceRank : -1, view.transport);
        if (!_labels.TryGetValue(key, out LabelRefs label) || label.root == null) return;
        int rank = view.label.unit != null ? view.label.unit.experienceRank : -1;
        int total = target.IsSea ? army.GetSeaTroopStacks(view.toId).Find(s => s.OwnerTag == view.ownerTag && s.Tier == view.tier && s.ExperienceTier == rank && s.IsTransport == view.transport).Amount
            : army.GetLandTroopStacks(view.toId).Find(s => s.OwnerTag == view.ownerTag && s.Tier == view.tier && s.ExperienceTier == rank).Amount;
        UpdateProjectedLabel(ref label, Mathf.Max(0, total - GetProjectedMovementAmount(view.toId, view.ownerTag, rank, view.tier, view.transport)));
    }

    void UpdateProjectedLabel(ref LabelRefs label, int remaining)
    {
        if (label.root == null) return;
        if (remaining <= 0)
        {
            // Hide the entire source marker, including its background and flag.
            // Retain its content so it remains a valid template for another order.
            label.root.SetActive(false);
            return;
        }
        string value = FormatUnitCount(remaining, label.unit != null ? label.unit.tier : 1, label.unit != null && label.unit.ship);
        if (label.text != null && label.text.text != value)
            SetLandLabelText(ref label, value, Color.white);
        else ApplyScale(label);
    }

    void UpdateMovementTransitVisuals()
    {
        using var profile = MovementVisualMarker.Auto();
        if (_movementVisualsDirty) ReconcileMovementVisuals();
        float now = Time.unscaledTime;
        _movementRemovals.Clear();
        foreach (ArmyTransitVisual view in _armyTransitVisuals.Values)
        {
            if (view == null || view.root == null || view.icon == null) continue;
            Vector3 worldHeading = view.toPosition - view.fromPosition;
            Vector3 cameraHeading = cam != null ? cam.transform.InverseTransformDirection(worldHeading) : worldHeading;
            int direction = DirectionForUnit(new Vector2(cameraHeading.x, cameraHeading.y));
            if (_unitPulses.TryGetValue(view.pulseKey, out UnitPulse attackPulse)
                && attackPulse.combat && attackPulse.until > Time.time)
                direction = CombatFacingDirection(attackPulse.heading, view.ship && !view.transport);
            if (view.direction != direction)
            {
                view.direction = direction;
                if (view.label.unit != null) view.label.unit.direction = direction;
                view.icon.sprite = GetUnitSprite(view.tier, view.ship, direction, transport: view.transport);
            }
            float progress = now < view.arrivalUntil
                ? 0f
                : Mathf.Lerp(view.segmentStartProgress, view.arriving ? 1f : .5f,
                    Mathf.Clamp01((now - view.arrivalUntil) / 1.25f));
            view.progress = progress;
            view.moving = now >= view.arrivalUntil && now < view.arrivalUntil + 1.25f;
            Vector3 position = Vector3.Lerp(view.fromPosition, view.toPosition, progress);
            MapManager map = MapManager.Instance;
            if (map != null) position = map.GetWorldPositionNearestToCamera(position);
            float scale = cam != null ? GetLabelWorldScale(view.label) : view.root.transform.localScale.x;
            position += view.labelOffset * scale;
            view.root.transform.localScale = Vector3.one * scale;
            LayoutUnitIcon(view.label);
            if (cam != null && view.root.transform.rotation != cam.transform.rotation) view.root.transform.rotation = cam.transform.rotation;
            position -= UnitLabelWorldOffset(view.label);
            if (view.root.transform.position != position) view.root.transform.position = position;
            ApplyScale(view.label);
            if (view.arriving)
            {
                ApplyIncomingMovementProjection(view);
                if (progress >= 1f) _movementRemovals.Add(view.routeId);
            }
            if (!view.root.activeInHierarchy) continue;
            Vector3 arrowStart = view.label.unit?.art != null ? UnitIconWorldPosition(view.label.unit)
                : view.root.transform.position + UnitLabelWorldOffset(view.label);
            MapArrowDrawer.Instance?.UpdateActiveRouteStart(view.routeId, arrowStart);
        }
        foreach (int routeId in _movementRemovals)
        {
            string arrivedProvince = _armyTransitVisuals[routeId].toId;
            RemoveArmyTransitVisual(routeId);
            RefreshLabel(arrivedProvince);
            ApplyOutgoingMovementProjection(arrivedProvince);
            foreach (ArmyTransitVisual incoming in _armyTransitVisuals.Values)
                if (incoming.arriving && incoming.toId == arrivedProvince) ApplyIncomingMovementProjection(incoming);
            _movementVisualsDirty = true;
        }
        // Camera/dirty-label refreshes may reactivate source roots earlier this frame.
        if (_movementProjectionDirty && !battleReplayActive)
        {
            foreach (var entry in _outgoingMovementAmounts)
                ApplyOutgoingMovementProjection(entry.Key);
            _movementProjectionDirty = false;
        }
        UpdateTransitMovementSoundState();
    }

    void UpdateTransitMovementSoundState()
    {
        if (battleReplayActive) return;
        bool landMoving = false;
        bool shipMoving = false;
        foreach (ArmyTransitVisual view in _armyTransitVisuals.Values)
        {
            if (view == null || !view.moving || view.root == null || !view.root.activeInHierarchy) continue;
            if (!SoundEffectManager.IsLocalPlayer(view.ownerTag)) continue;
            if (view.ship) shipMoving = true;
            else landMoving = true;
        }
        if (landMoving && !_wasLandTransitMoving)
            SoundEffectManager.Play(SoundEffectManager.Effect.LandArmyMove);
        else if (!landMoving && _wasLandTransitMoving)
            SoundEffectManager.Stop(SoundEffectManager.Effect.LandArmyMove);

        if (shipMoving && !_wasShipTransitMoving)
            SoundEffectManager.Play(SoundEffectManager.Effect.ShipMove);
        else if (!shipMoving && _wasShipTransitMoving)
            SoundEffectManager.Stop(SoundEffectManager.Effect.ShipMove);

        _wasLandTransitMoving = landMoving;
        _wasShipTransitMoving = shipMoving;
    }

    void RemoveArmyTransitVisual(int routeId)
    {
        if (!_armyTransitVisuals.TryGetValue(routeId, out ArmyTransitVisual view)) return;
        if (view != null && view.root != null)
        {
            view.root.SetActive(false); // Destroy is deferred; hide immediately on the button's frame.
            Destroy(view.root);
        }
        _armyTransitVisuals.Remove(routeId);
    }

    void ClearArmyTransitVisuals(bool clearOrders = true, bool refreshSources = true)
    {
        if (_armyTransitVisuals.Count == 0 && _projectedMovementSources.Count == 0 &&
            (!clearOrders || _requestedMovementVisuals.Count == 0)) return;
        _movementRemovals.Clear();
        foreach (int routeId in _armyTransitVisuals.Keys) _movementRemovals.Add(routeId);
        foreach (int routeId in _movementRemovals)
            RemoveArmyTransitVisual(routeId);
        if (refreshSources && mapQuad != null && cam != null)
            foreach (string provinceId in _projectedMovementSources)
                RefreshProvinceAndNeighbors(provinceId);
        _projectedMovementSources.Clear();
        _outgoingMovementAmounts.Clear();
        if (clearOrders) _turnResetMovementRoutes.Clear();
        if (clearOrders) _requestedMovementVisuals.Clear();
        if (_wasLandTransitMoving) { SoundEffectManager.Stop(SoundEffectManager.Effect.LandArmyMove); _wasLandTransitMoving = false; }
        if (_wasShipTransitMoving) { SoundEffectManager.Stop(SoundEffectManager.Effect.ShipMove); _wasShipTransitMoving = false; }
        _movementVisualsDirty = !clearOrders;
        _movementOrdersDirty = false;
    }

    void LateUpdate()
    {
        if (_initialized && !battleReplayActive) UpdateStartupPresentation();
        if (!_initialized) return;
        if (!ShouldShowTroopLabels())
        {
            ClearArmyTransitVisuals(false);
            return;
        }
        UpdateMovementTransitVisuals();
        if (Time.time < _nextUnitFrame) return;
        _nextUnitFrame = Time.time + 1f / Mathf.Max(8f, unitAnimationFrameRate);
        if (Time.time >= _nextUnitPrune)
        {
            _nextUnitPrune = Time.time + .5f;
            _expiredUnitPulses.Clear();
            foreach (var entry in _unitPulses)
                if (entry.Value.until <= Time.time) _expiredUnitPulses.Add(entry.Key);
            foreach (string key in _expiredUnitPulses) _unitPulses.Remove(key);
        }
        int animated = 0;
        foreach (ArmyTransitVisual transit in _armyTransitVisuals.Values)
        {
            UnitIconView unit = transit?.label.unit;
            if (unit == null || unit.art == null || unit.renderer == null) continue;
            if (transit.root == null || !transit.root.activeInHierarchy || animated >= maxAnimatedUnitIcons)
            {
                if (unit.animated) ResetUnitPose(unit);
                continue;
            }
            if (!transit.moving) continue;
            animated++;
            AnimateUnitPose(unit, Time.unscaledTime - transit.arrivalUntil, false, default, true);
        }
        if (battleReplayActive) return;
        // First pass reserves the animation budget for combat/movement, then idle units.
        for (int pass = 0; pass < 2; pass++)
        foreach (LabelRefs label in _visibleUnitLabels)
        {
            if (label.root == null) continue;
            UnitIconView view = label.unit;
            if (view == null || view.art == null || view.renderer == null || !view.enabled) continue;
            if (!label.root.activeInHierarchy)
            {
                if (view.animated) ResetUnitPose(view);
                continue;
            }
            bool pulse = _unitPulses.TryGetValue(view.pulseKey, out UnitPulse state) && state.until > Time.time;
            if ((pass == 0) != pulse) continue;
            if (pulse)
            {
                view.heading = state.heading;
                int direction = state.combat ? CombatFacingDirection(state.heading, view.ship && !view.transport) : DirectionForUnit(state.heading);
                if (direction != view.direction)
                {
                    view.direction = direction;
                    view.renderer.sprite = GetUnitSprite(view.tier, view.ship, direction, transport: view.transport);
                }
            }
            else if (view.direction != 6)
            {
                view.direction = 6;
                view.heading = Vector2.down;
                view.renderer.sprite = GetUnitSprite(view.tier, view.ship, view.direction, transport: view.transport);
            }
            if ((!pulse && !view.ship && _landUnitAnimations == null) || animated >= maxAnimatedUnitIcons)
            {
                if (view.animated) ResetUnitPose(view);
                continue;
            }
            animated++;
            AnimateUnitPose(view, pulse ? Time.time - state.start : Time.time, pulse, state);
        }
        // Waiting route icons also use the ready loop, after moving/combat icons get their budget.
        foreach (ArmyTransitVisual transit in _armyTransitVisuals.Values)
        {
            UnitIconView unit = transit?.label.unit;
            if (unit == null || unit.art == null || unit.renderer == null || transit.moving ||
                transit.root == null || !transit.root.activeInHierarchy) continue;
            if (animated >= maxAnimatedUnitIcons)
            {
                if (unit.animated) ResetUnitPose(unit);
                continue;
            }
            animated++;
            AnimateUnitPose(unit, Time.time, false, default);
        }
    }

    public void ResetMovementVisualsForLoad()
    {
        ClearArmyTransitVisuals(refreshSources: false);
        _unitPulses.Clear();
        foreach (LabelRefs label in _labels.Values) ResetUnitPose(label.unit);
    }

    void AnimateUnitPose(UnitIconView view, float elapsed, bool pulse, UnitPulse state, bool walking = false)
    {
        if (view == null || view.art == null || view.renderer == null) return;
        if (UnitAnimations(view.ship, view.transport) != null)
        {
            if (view.art.localPosition != view.rest) view.art.localPosition = view.rest;
            if (view.art.localRotation != Quaternion.identity) view.art.localRotation = Quaternion.identity;
            Vector3 scale = Vector3.one * view.size;
            if (view.art.localScale != scale) view.art.localScale = scale;
            LandUnitMotion motion = pulse && state.combat
                ? (state.defending ? LandUnitMotion.Defend : LandUnitMotion.Attack)
                : (pulse || walking ? LandUnitMotion.Walk : LandUnitMotion.Idle);
            float clock = elapsed + (motion == LandUnitMotion.Idle || motion == LandUnitMotion.Walk ? view.phase : 0);
            Sprite frame = GetUnitSprite(view.tier, view.ship, view.direction, motion, clock, view.transport);
            if (view.transport)
            {
                // The unarmed native hull uses the existing shared update budget.
                float sway = Mathf.Sin(clock * 3f);
                view.art.localPosition = view.rest + Vector3.up * (sway * view.size * .008f);
                view.art.localRotation = Quaternion.Euler(0, 0, sway * 1.5f);
            }
            if (view.renderer.sprite != frame) view.renderer.sprite = frame;
            Color color = pulse && state.combat && state.damaged && elapsed >= .35f && elapsed < .55f
                ? new Color(1f, .6f, .5f) : Color.white;
            if (view.renderer.color != color) view.renderer.color = color;
            view.animated = true;
            return;
        }
        float wave = Mathf.Sin(elapsed * (view.ship ? 4f : 14f) + view.phase);
        Vector3 offset = Vector3.zero;
        float rotation = 0f;
        if (pulse && state.combat)
        {
            float strike = Mathf.Max(0, Mathf.Sin(elapsed * 12f));
            offset = (Vector3)view.heading * (view.size * .075f * strike);
            rotation = (view.ship ? 3f : 7f) * strike * -view.heading.x;
            view.renderer.color = state.damaged && strike > .82f ? new Color(1f, .6f, .5f) : Color.white;
        }
        else
        {
            offset.y = Mathf.Abs(wave) * view.size * (view.ship ? .013f : .026f);
            rotation = view.ship ? wave * 2f : wave * 1.5f;
            view.renderer.color = Color.white;
        }
        view.art.localPosition = view.rest + offset;
        view.art.localRotation = Quaternion.Euler(0, 0, rotation);
        view.animated = true;
    }

    public static int CombatFacingDirection(Vector2 enemyHeading, bool ship)
        => (DirectionForUnit(enemyHeading) + (ship ? 2 : 0)) % 8;

    public static int DirectionForUnit(Vector2 heading)
    {
        int index = Mathf.RoundToInt(Mathf.Atan2(heading.y, heading.x) / 45f * Mathf.Rad2Deg);
        return (index % 8 + 8) % 8;
    }

    void DisposeUnitVisuals()
    {
        ClearArmyTransitVisuals(refreshSources: false);
        _unitPulses.Clear();
        foreach (Sprite sprite in _unitSprites) if (sprite != null) Destroy(sprite);
        _landUnitAnimations?.Dispose();
        _landUnitAnimations = null;
        _shipUnitAnimations?.Dispose();
        _shipUnitAnimations = null;
        _transportUnitAnimations?.Dispose();
        _transportUnitAnimations = null;
        if (_unitMaterial != null) Destroy(_unitMaterial);
    }
}
