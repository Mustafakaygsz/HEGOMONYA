using System.Collections.Generic;
using UnityEngine;
using Unity.Profiling;

public class MapArrowDrawer : MonoBehaviour
{
    static readonly ProfilerMarker RouteGeometryMarker = new ProfilerMarker("Hegomonya.RouteGeometry");
    const float ActiveRouteLineWidthMultiplier = 1.8f;
    const float MovementArrowWidthScale = .5f;
    bool battlePlaybackActive;
    const int MaxPooledLineRenderers = 1024;
    public static MapArrowDrawer Instance { get; private set; }

    [Header("Map")]
    public MeshRenderer mapQuad;
    public float planeOffset = 0.12f;

    [Header("Route Visual")]
    public float lineWidth = 0.015f;
    public float dashLength = 0.03f;
    public float gapLength = 0.02f;
    public float arrowHeadLength = 0.08f;
    public float arrowHeadAngle = 155f;
    public float arrowHeadWidth = 0.022f;
    public float blinkSpeed = 3f;
    public float blinkMinAlpha = 0.72f;
    public float blinkMaxAlpha = 1f;
    public float blinkMinWidthMultiplier = 0.95f;
    public float blinkMaxWidthMultiplier = 1.06f;
    public Color lineColor = Color.white;
    public string sortingLayerName = "Default";
    public int sortingOrder = 60;

    private Transform _previewRoot;
    private readonly List<GameObject> _previewSegments = new List<GameObject>();
    private sealed class ActiveRouteVisual
    {
        public Transform root;
        public Vector3 destination;
        public readonly List<Vector3> waypoints = new List<Vector3>();
        public LineRenderer line;
        public LineRenderer leftHead;
        public LineRenderer rightHead;
        public List<string> provinceIds;
        public Vector3 lastMarker;
        public bool hasMarker;
    }
    private readonly Dictionary<int, ActiveRouteVisual> _activeRouteRoots = new Dictionary<int, ActiveRouteVisual>();
    private readonly List<LineRenderer> _lineRenderers = new List<LineRenderer>();
    private readonly Stack<LineRenderer> _lineRendererPool = new Stack<LineRenderer>();
    private Material _lineMaterial;
    private Material _dashedLineMaterial;
    private readonly HashSet<int> _keptRoutes = new HashSet<int>();
    private readonly List<int> _removedRoutes = new List<int>();
    private Coroutine _blinkRoutine;
    [Header("Askerli Vilayet - Komşu Çizgileri")]
    [Range(.1f, .9f)] public float armyNeighborLineWidthRatio = .45f;
    [Range(0f, 1f)] public float armyNeighborLineAlpha = .78f;
    readonly List<LineRenderer> _armyNeighborLines = new List<LineRenderer>();
    readonly List<string> _armyNeighborIds = new List<string>();
    Transform _armyNeighborRoot;
    string _armyNeighborSource;
    Vector3 _armyNeighborCameraPosition;

    public void DrawArmyNeighborLinks(string source, IReadOnlyList<string> neighbors)
    {
        ClearArmyNeighborLinks();
        if (battlePlaybackActive) return;
        if (string.IsNullOrEmpty(source) || neighbors == null) return;
        _armyNeighborSource = source;
        if (_armyNeighborRoot == null)
        {
            var root = new GameObject("ArmyNeighborLinks_Runtime");
            root.transform.SetParent(transform, false);
            _armyNeighborRoot = root.transform;
        }
        foreach (string id in neighbors)
        {
            int index = _armyNeighborIds.Count;
            _armyNeighborIds.Add(id);
            if (index >= _armyNeighborLines.Count)
            {
                // Keep these out of the route blink list: thin, solid and headless.
                var line = CreateDynamicLine(_armyNeighborRoot, "Neighbor", lineWidth * armyNeighborLineWidthRatio);
                _lineRenderers.Remove(line);
                _armyNeighborLines.Add(line);
            }
            LineRenderer current = _armyNeighborLines[index];
            current.startWidth = current.endWidth = Mathf.Max(.0001f, lineWidth * armyNeighborLineWidthRatio);
            current.startColor = current.endColor = new Color(lineColor.r, lineColor.g, lineColor.b, armyNeighborLineAlpha);
            current.enabled = true;
        }
        UpdateArmyNeighborGeometry();
    }

    public void ClearArmyNeighborLinks()
    {
        _armyNeighborSource = null;
        _armyNeighborIds.Clear();
        foreach (var line in _armyNeighborLines) if (line != null) line.enabled = false;
    }

    void LateUpdate()
    {
        var map = MapManager.Instance;
        Camera camera = map != null ? map.MapCamera : null;
        if (_armyNeighborSource != null && camera != null && camera.transform.position != _armyNeighborCameraPosition)
            UpdateArmyNeighborGeometry();
    }

    void UpdateArmyNeighborGeometry()
    {
        var map = MapManager.Instance;
        if (map == null || _armyNeighborSource == null) return;
        Vector3? source = map.GetProvinceWorldCenter(_armyNeighborSource);
        if (!source.HasValue) { ClearArmyNeighborLinks(); return; }
        if (map.MapCamera != null) _armyNeighborCameraPosition = map.MapCamera.transform.position;
        for (int i = 0; i < _armyNeighborIds.Count; i++)
        {
            Vector3? destination = map.GetProvinceWorldCenter(_armyNeighborIds[i]);
            LineRenderer line = _armyNeighborLines[i];
            if (line == null) continue;
            line.enabled = destination.HasValue;
            if (destination.HasValue)
                SetDynamicLine(line, OffsetToVisiblePlane(source.Value),
                    OffsetToVisiblePlane(map.GetWorldPositionNear(destination.Value, source.Value)));
        }
    }

    public bool HasRouteVisual => HasAnyRouteVisual;
    public bool HasAnyRouteVisual => _previewRoot != null || _activeRouteRoots.Count > 0;
    public bool HasPreviewRouteVisual => _previewRoot != null;
    public bool HasActiveRouteVisual => _activeRouteRoots.Count > 0;

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        lineColor = Color.white;
        lineWidth = 0.004f;
        arrowHeadWidth = 0.006f;
        arrowHeadLength = 0.045f;
        Instance = this;
    }

    void OnDestroy()
    {
        StopBlink();
        if (Instance == this) Instance = null;
        if (_lineMaterial != null) Destroy(_lineMaterial);
        if (_dashedLineMaterial != null) Destroy(_dashedLineMaterial);
    }

    void OnEnable()
    {
        TurnManager.OnBattlePlaybackChanged += OnBattlePlaybackChanged;
        TurnManager.OnTurnTransitionChanged += OnTurnTransitionChanged;
        OnBattlePlaybackChanged(TurnManager.Instance?.IsBattlePlaybackActive == true);
    }

    void OnDisable()
    {
        TurnManager.OnBattlePlaybackChanged -= OnBattlePlaybackChanged;
        TurnManager.OnTurnTransitionChanged -= OnTurnTransitionChanged;
        ClearAllRouteVisuals();
        ClearArmyNeighborLinks();
    }

    void OnBattlePlaybackChanged(bool active)
    {
        battlePlaybackActive = active;
        ClearAllRouteVisuals();
        ClearArmyNeighborLinks();
    }

    void OnTurnTransitionChanged(bool transitioning)
    {
        if (transitioning) return;
        ClearAllRouteVisuals();
        ClearArmyNeighborLinks();
    }

    Vector3 ArrowOrigin(string province, string owner, Vector3 fallback, int tier = 0, int rank = -1, bool? transport = null)
        => TroopLabelManager.Instance != null && TroopLabelManager.Instance.TryGetUnitIconWorldPosition(province, owner, out var position, tier, rank, transport)
            ? position : fallback;

    public void DrawArrow(string fromProvinceId, string toProvinceId)
    {
        ClearPreviewRoute();
        if (battlePlaybackActive) return;

        MapManager map = MapManager.Instance;
        if (map == null) return;

        Vector3? fromCenter = map.GetProvinceWorldCenter(fromProvinceId);
        Vector3? toCenter = map.GetProvinceWorldCenter(toProvinceId);
        if (!fromCenter.HasValue || !toCenter.HasValue) return;

        Vector3 start = OffsetToVisiblePlane(ArrowOrigin(fromProvinceId, CountryManager.Instance?.PlayerTag, fromCenter.Value));
        Vector3 end = OffsetToVisiblePlane(toCenter.Value);
        Vector3 delta = end - start;
        float distance = delta.magnitude;
        if (distance <= 0.001f) return;

        Vector3 direction = delta / distance;
        float arrowLength = Mathf.Min(arrowHeadLength, distance * 0.10f);
        float lineEndDistance = Mathf.Max(0f, distance - arrowLength * 0.9f);

        GameObject root = new GameObject("MoveRouteArrow");
        root.transform.SetParent(transform, false);
        _previewRoot = root.transform;

        DrawDashedLine(_previewRoot, start, direction, lineEndDistance);
        DrawArrowHead(_previewRoot, end, direction, arrowLength);
        StartBlink();
    }

    public void DrawRoutePath(IReadOnlyList<string> provinceIds)
    {
        DrawPreviewRoutePath(provinceIds);
    }

    public void DrawPreviewRoutePath(IReadOnlyList<string> provinceIds)
    {
        ClearPreviewRoute();
        if (battlePlaybackActive) return;

        if (provinceIds == null || provinceIds.Count < 2) return;

        MapManager map = MapManager.Instance;
        if (map == null) return;

        GameObject root = new GameObject("MoveRouteArrow");
        root.transform.SetParent(transform, false);
        _previewRoot = root.transform;

        for (int i = 0; i < provinceIds.Count - 1; i++)
        {
            Vector3? fromCenter = map.GetProvinceWorldCenter(provinceIds[i]);
            Vector3? toCenter = map.GetProvinceWorldCenter(provinceIds[i + 1]);
            if (!fromCenter.HasValue || !toCenter.HasValue) continue;

            bool isLastSegment = i == provinceIds.Count - 2;
            Vector3 start = i == 0 ? ArrowOrigin(provinceIds[i], CountryManager.Instance?.PlayerTag, fromCenter.Value) : fromCenter.Value;
            DrawRouteSegment(root.transform, start, toCenter.Value, $"PreviewRoute_{i}", isLastSegment);
        }

        if (_previewSegments.Count > 0)
        {
            EnsureBlinking();
        }
        else
        {
            ClearPreviewRoute();
        }
    }

    public void ClearArrow()
    {
        ClearPreviewRoute();
    }

    public void ClearPreviewRoute()
    {
        if (_previewRoot == null)
        {
            _previewSegments.Clear();
            if (!HasAnyRouteVisual) StopBlink();
            return;
        }

        RemoveLineRenderersUnder(_previewRoot);
        Destroy(_previewRoot.gameObject);
        _previewRoot = null;
        _previewSegments.Clear();
        if (!HasAnyRouteVisual) StopBlink();
    }

    public void ClearActiveRoutePaths()
    {
        foreach (var kv in _activeRouteRoots)
        {
            if (kv.Value == null || kv.Value.root == null) continue;
            RemoveLineRenderersUnder(kv.Value.root);
            Destroy(kv.Value.root.gameObject);
        }

        _activeRouteRoots.Clear();
        if (!HasAnyRouteVisual) StopBlink();
    }

    public void ClearAllRouteVisuals()
    {
        ClearPreviewRoute();
        ClearActiveRoutePaths();
        StopBlink();
    }

    public void SetActiveRoutePaths(IReadOnlyList<ArmyManager.RoutePathSnapshot> routes)
    {
        if (battlePlaybackActive) { ClearAllRouteVisuals(); return; }
        if (routes == null || routes.Count == 0)
        {
            ClearActiveRoutePaths();
            return;
        }

        MapManager map = MapManager.Instance;
        if (map == null)
        {
            return;
        }

        _keptRoutes.Clear();
        for (int i = 0; i < routes.Count; i++)
        {
            ArmyManager.RoutePathSnapshot route = routes[i];
            if (route == null || route.Path == null || route.Path.Count < 2) continue;
            if (!_keptRoutes.Add(route.RouteId)) continue;
            if (_activeRouteRoots.TryGetValue(route.RouteId, out ActiveRouteVisual existing))
            {
                bool unchanged = existing.provinceIds != null && existing.provinceIds.Count == route.Path.Count;
                if (unchanged)
                    for (int index = 0; index < route.Path.Count; index++)
                        if (existing.provinceIds[index] != route.Path[index]) { unchanged = false; break; }
                if (unchanged) continue;
                RemoveActiveRoute(route.RouteId);
            }

            DrawActiveRoutePath(map, route);
        }
        _removedRoutes.Clear();
        foreach (int routeId in _activeRouteRoots.Keys)
            if (!_keptRoutes.Contains(routeId)) _removedRoutes.Add(routeId);
        foreach (int routeId in _removedRoutes) RemoveActiveRoute(routeId);

        EnsureBlinking();

    }

    void RemoveActiveRoute(int routeId)
    {
        if (!_activeRouteRoots.TryGetValue(routeId, out ActiveRouteVisual visual)) return;
        if (visual != null && visual.root != null)
        {
            visual.root.gameObject.SetActive(false);
            RemoveLineRenderersUnder(visual.root);
            Destroy(visual.root.gameObject);
        }
        _activeRouteRoots.Remove(routeId);
    }

    void DrawDashedLine(Transform parent, Vector3 start, Vector3 direction, float maxDistance)
    {
        if (parent == null || maxDistance <= 0f) return;
        LineRenderer line = CreateDynamicLine(parent, "Dash", lineWidth * MovementArrowWidthScale);
        line.sharedMaterial = GetDashedLineMaterial();
        line.textureMode = LineTextureMode.Tile;
        SetDynamicLine(line, start, start + direction * maxDistance);
    }

    void DrawArrowHead(Transform parent, Vector3 tip, Vector3 direction, float length)
    {
        Vector3 normal = GetPlaneNormal(tip);
        Quaternion leftRotation = Quaternion.AngleAxis(arrowHeadAngle, normal);
        Quaternion rightRotation = Quaternion.AngleAxis(-arrowHeadAngle, normal);

        Vector3 leftEnd = tip + (leftRotation * direction) * length;
        Vector3 rightEnd = tip + (rightRotation * direction) * length;

        CreateLineSegment(parent, tip, leftEnd, "ArrowHeadLeft", arrowHeadWidth * MovementArrowWidthScale);
        CreateLineSegment(parent, tip, rightEnd, "ArrowHeadRight", arrowHeadWidth * MovementArrowWidthScale);
    }

    void DrawActiveRoutePath(MapManager map, ArmyManager.RoutePathSnapshot route)
    {
        if (map == null || route == null || route.Path == null || route.Path.Count < 2) return;

        Vector3? fromCenter = map.GetProvinceWorldCenter(route.Path[0]);
        Vector3? toCenter = map.GetProvinceWorldCenter(route.Path[route.Path.Count - 1]);
        if (!fromCenter.HasValue || !toCenter.HasValue) return;

        GameObject root = new GameObject($"ActiveRoute_{route.RouteId}");
        root.transform.SetParent(transform, false);
        ActiveRouteVisual visual = new ActiveRouteVisual
        {
            root = root.transform,
            destination = toCenter.Value,
            provinceIds = new List<string>(route.Path),
            line = CreateDynamicLine(root.transform, $"Active_{route.RouteId}_Line", lineWidth * ActiveRouteLineWidthMultiplier * MovementArrowWidthScale),
            leftHead = CreateDynamicLine(root.transform, $"Active_{route.RouteId}_HeadL", arrowHeadWidth * MovementArrowWidthScale),
            rightHead = CreateDynamicLine(root.transform, $"Active_{route.RouteId}_HeadR", arrowHeadWidth * MovementArrowWidthScale)
        };
        visual.line.sharedMaterial = GetDashedLineMaterial();
        visual.line.textureMode = LineTextureMode.Tile;
        for (int index = 1; index < route.Path.Count; index++)
        {
            Vector3? waypoint = map.GetProvinceWorldCenter(route.Path[index]);
            if (!waypoint.HasValue)
            {
                RemoveLineRenderersUnder(root.transform);
                Destroy(root);
                return;
            }
            visual.waypoints.Add(waypoint.Value);
        }
        _activeRouteRoots[route.RouteId] = visual;
        UpdateActiveRouteVisual(visual, ArrowOrigin(route.Path[0], route.ActorTag, fromCenter.Value, route.Tier, route.ExperienceRank, route.Tier > 0 ? (bool?)route.Transport : null));
    }

    public void UpdateActiveRouteStart(int routeId, Vector3 markerPosition)
    {
        if (!_activeRouteRoots.TryGetValue(routeId, out ActiveRouteVisual visual) || visual == null) return;
        UpdateActiveRouteVisual(visual, markerPosition);
    }

    void UpdateActiveRouteVisual(ActiveRouteVisual visual, Vector3 markerPosition)
    {
        using var profile = RouteGeometryMarker.Auto();
        if (visual == null || visual.root == null || visual.line == null || visual.leftHead == null || visual.rightHead == null)
            return;
        if (visual.hasMarker && (visual.lastMarker - markerPosition).sqrMagnitude < .000000000001f) return;
        visual.lastMarker = markerPosition;
        visual.hasMarker = true;

        Vector3 start = OffsetToVisiblePlane(markerPosition);
        visual.line.positionCount = visual.waypoints.Count + 1;
        visual.line.SetPosition(0, start);
        Vector3 previous = start;
        MapManager map = MapManager.Instance;
        float wrapWidth = map != null && map.mapQuad != null ? map.mapQuad.bounds.size.x : 0f;
        for (int index = 0; index < visual.waypoints.Count; index++)
        {
            Vector3 point = OffsetToVisiblePlane(visual.waypoints[index]);
            if (map != null && map.horizontalWrapEnabled && wrapWidth > .001f)
                point.x -= Mathf.Round((point.x - previous.x) / wrapWidth) * wrapWidth;
            visual.line.SetPosition(index + 1, point);
            previous = point;
        }
        Vector3 end = previous;
        Vector3 lastStart = visual.line.GetPosition(visual.line.positionCount - 2);
        Vector3 delta = end - lastStart;
        float distance = delta.magnitude;
        if (distance <= 0.001f)
        {
            visual.line.enabled = visual.leftHead.enabled = visual.rightHead.enabled = false;
            return;
        }

        Vector3 direction = delta / distance;
        float headLength = Mathf.Min(arrowHeadLength, distance * 0.35f);
        float bodyLength = Mathf.Max(0f, distance - headLength * 0.9f);
        Vector3 bodyEnd = lastStart + direction * bodyLength;
        Vector3 normal = GetPlaneNormal(end);
        Vector3 leftEnd = end + (Quaternion.AngleAxis(arrowHeadAngle, normal) * direction) * headLength;
        Vector3 rightEnd = end + (Quaternion.AngleAxis(-arrowHeadAngle, normal) * direction) * headLength;

        visual.line.SetPosition(visual.line.positionCount - 1, bodyEnd);
        visual.line.enabled = true;
        SetDynamicLine(visual.leftHead, end, leftEnd);
        SetDynamicLine(visual.rightHead, end, rightEnd);
    }

    LineRenderer CreateDynamicLine(Transform parent, string name, float width)
    {
        LineRenderer line = null;
        while (_lineRendererPool.Count > 0 && line == null)
            line = _lineRendererPool.Pop();

        if (line == null)
        {
            GameObject go = new GameObject(name);
            line = go.AddComponent<LineRenderer>();
        }
        line.transform.SetParent(parent, false);
        line.gameObject.SetActive(true);
        line.enabled = true;
        line.useWorldSpace = true;
        line.positionCount = 2;
        line.startWidth = Mathf.Max(0.001f, width);
        line.endWidth = Mathf.Max(0.001f, width);
        line.widthMultiplier = 1f;
        line.numCapVertices = 2;
        line.numCornerVertices = 2;
        line.alignment = LineAlignment.View;
        line.textureMode = LineTextureMode.Stretch;
        line.sortingLayerName = sortingLayerName;
        line.sortingOrder = sortingOrder;
        line.sharedMaterial = GetLineMaterial();
        line.startColor = lineColor;
        line.endColor = lineColor;
        _lineRenderers.Add(line);
        return line;
    }

    static void SetDynamicLine(LineRenderer line, Vector3 start, Vector3 end)
    {
        if (line == null) return;
        line.enabled = true;
        line.SetPosition(0, start);
        line.SetPosition(1, end);
    }

    void DrawRouteSegment(Transform parent, Vector3 start, Vector3 end, string name, bool includeArrowHead)
    {
        if (parent == null) return;

        Vector3 startVisible = OffsetToVisiblePlane(start);
        Vector3 endVisible = OffsetToVisiblePlane(end);
        Vector3 delta = endVisible - startVisible;
        float distance = delta.magnitude;
        if (distance <= 0.001f) return;

        GameObject segmentRoot = new GameObject(name);
        segmentRoot.transform.SetParent(parent, false);
        if (parent == _previewRoot)
            _previewSegments.Add(segmentRoot);


        Vector3 direction = delta / distance;
        float arrowLength = Mathf.Min(arrowHeadLength, distance * 0.10f);
        float lineEndDistance = Mathf.Max(0f, distance - arrowLength * 0.9f);

        DrawDashedLine(segmentRoot.transform, startVisible, direction, lineEndDistance);
        if (includeArrowHead)
            DrawArrowHead(segmentRoot.transform, endVisible, direction, arrowLength);
    }

    void CreateLineSegment(Transform parent, Vector3 a, Vector3 b, string name, float width = -1f)
    {
        if (parent == null) return;

        GameObject go = new GameObject(name);
        go.transform.SetParent(parent, false);

        LineRenderer lr = go.AddComponent<LineRenderer>();
        float segmentWidth = width > 0f ? width : lineWidth;
        lr.useWorldSpace = true;
        lr.positionCount = 2;
        lr.SetPosition(0, a);
        lr.SetPosition(1, b);
        lr.startWidth = segmentWidth;
        lr.endWidth = segmentWidth;
        lr.numCapVertices = 2;
        lr.numCornerVertices = 2;
        lr.alignment = LineAlignment.View;
        lr.textureMode = LineTextureMode.Stretch;
        lr.sortingLayerName = sortingLayerName;
        lr.sortingOrder = sortingOrder;
        lr.material = GetLineMaterial();
        lr.startColor = lineColor;
        lr.endColor = lineColor;
        _lineRenderers.Add(lr);
    }

    Material GetLineMaterial()
    {
        if (_lineMaterial != null) return _lineMaterial;

        Shader shader = Shader.Find("Sprites/Default");
        if (shader == null) shader = Shader.Find("Unlit/Color");

        _lineMaterial = new Material(shader);
        _lineMaterial.color = lineColor;
        _lineMaterial.renderQueue = 4000;
        return _lineMaterial;
    }

    Material GetDashedLineMaterial()
    {
        if (_dashedLineMaterial != null) return _dashedLineMaterial;
        Shader shader = Resources.Load<Shader>("Shaders/DashedRoute");
        if (shader == null)
        {
            Debug.LogError("[MapArrowDrawer] Resources/Shaders/DashedRoute.shader is missing.", this);
            return GetLineMaterial();
        }
        _dashedLineMaterial = new Material(shader);
        _dashedLineMaterial.color = lineColor;
        _dashedLineMaterial.SetFloat("_DashLength", Mathf.Max(.01f, dashLength));
        _dashedLineMaterial.SetFloat("_GapLength", Mathf.Max(0f, gapLength));
        return _dashedLineMaterial;
    }

    void StartBlink()
    {
        EnsureBlinking();
    }

    void EnsureBlinking()
    {
        if (_lineMaterial == null) return;
        if (!HasAnyRouteVisual)
        {
            StopBlink();
            return;
        }

        if (_blinkRoutine != null) return;
        _blinkRoutine = StartCoroutine(BlinkRoutine());
    }

    void StopBlink()
    {
        if (_blinkRoutine != null)
        {
            StopCoroutine(_blinkRoutine);
            _blinkRoutine = null;
        }

        ResetBlinkVisuals();

        if (_lineMaterial != null)
        {
            Color color = lineColor;
            color.a = lineColor.a;
            _lineMaterial.color = color;
            if (_dashedLineMaterial != null) _dashedLineMaterial.color = color;
        }
    }

    System.Collections.IEnumerator BlinkRoutine()
    {
        while (HasAnyRouteVisual && _lineMaterial != null)
        {
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * blinkSpeed);
            ApplyBlinkVisuals(pulse);
            yield return null;
        }

        _blinkRoutine = null;
    }

    void ApplyBlinkVisuals(float pulse)
    {
        Color color = lineColor;
        color.a = Mathf.Lerp(blinkMinAlpha, blinkMaxAlpha, pulse);
        _lineMaterial.color = color;
        if (_dashedLineMaterial != null) _dashedLineMaterial.color = color;
        // Shared tint pulses without rebuilding every route's line mesh each frame.
    }

    void ResetBlinkVisuals()
    {
        for (int i = _lineRenderers.Count - 1; i >= 0; i--)
        {
            LineRenderer line = _lineRenderers[i];
            if (line == null)
            {
                _lineRenderers.RemoveAt(i);
                continue;
            }

            line.widthMultiplier = 1f;
        }
    }

    void RemoveLineRenderersUnder(Transform root)
    {
        if (root == null) return;
        for (int i = _lineRenderers.Count - 1; i >= 0; i--)
        {
            LineRenderer line = _lineRenderers[i];
            if (line == null)
            {
                _lineRenderers.RemoveAt(i);
                continue;
            }
            if (!line.transform.IsChildOf(root)) continue;

            _lineRenderers.RemoveAt(i);
            line.enabled = false;
            line.gameObject.SetActive(false);
            line.transform.SetParent(transform, false);
            if (_lineRendererPool.Count < MaxPooledLineRenderers)
                _lineRendererPool.Push(line);
            else
                Destroy(line.gameObject);
        }
    }

    Vector3 OffsetToVisiblePlane(Vector3 point)
    {
        return point + GetPlaneNormal(point) * Mathf.Max(0f, planeOffset);
    }

    Vector3 GetPlaneNormal(Vector3 point)
    {
        Transform reference = mapQuad != null ? mapQuad.transform : transform;
        Vector3 normal = reference.forward;
        Camera cam = Camera.main;

        if (cam != null && Vector3.Dot(cam.transform.position - point, normal) < 0f)
            normal = -normal;

        return normal;
    }
}
