using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>Ekonomiyi degistirmeyen, gercek zamanli ticaret sunumu.</summary>
public sealed class TradeRouteVisualManager : MonoBehaviour
{
    const int MaxRoutesPerCountry = 3;
    [Header("E, NE, N, NW, W, SW, S, SE")]
    [SerializeField] Sprite[] caravanSprites = new Sprite[8];
    [SerializeField] Sprite[] shipSprites = new Sprite[8];
    [SerializeField] Material sharedSpriteMaterial;
    [SerializeField] Material sharedRouteMaterial;
    [Header("Hareket (dunya birimi / saniye)")]
    [Min(0.001f)] public float caravanSpeed = 0.12f;
    [Min(0.001f)] public float shipSpeed = 0.2f;
    [Min(0f)] public float stopDuration = 2f;
    [Range(0.01f, 1f)] public float turnTransitionMultiplier = 0.4f;
    [Min(0f)] public float turnRecoveryDuration = 0.6f;
    [Min(1f)] public float directionDegreesPerSecond = 360f;
    [Header("Harita sunumu")]
    [Min(0.001f)] public float iconWorldSize = 0.36f;
    [Min(0f)] public float caravanBounceHeight = 0.003f;
    [Min(0.001f)] public float routeLineWidth = 0.012f;
    public Color seaRouteColor = new Color(0.388f, 0.459f, 0.541f, 0.65f);
    public Color landRouteColor = new Color(0.784f, 0.612f, 0.329f, 0.65f);
    [Min(0f)] public float planeOffset = 0.08f;
    public int sortingOrder = -100;
    [Min(16)] public int searchStepsPerFrame = 128;

    MapManager map;
    CountryManager countries;
    DiplomacyManager diplomacy;
    TurnManager turns;
    Camera mapCamera;
    bool initialized, dirty;
    Coroutine rebuild;
    float pacing = 1f;
    readonly Dictionary<string, Visual> visuals = new Dictionary<string, Visual>();
    readonly List<string> removalKeys = new List<string>();
    readonly Dictionary<string, TradeRouteGraph.Node> nodes = new Dictionary<string, TradeRouteGraph.Node>();
    readonly Dictionary<string, List<TradeRouteGraph.Node>> coasts = new Dictionary<string, List<TradeRouteGraph.Node>>();
    readonly Dictionary<string, string> provinceOwners = new Dictionary<string, string>();
    readonly Dictionary<string, RoutePlan> routeCache = new Dictionary<string, RoutePlan>();
    readonly List<string> cacheRemovalKeys = new List<string>();
    readonly List<string> countryTags = new List<string>();
    readonly HashSet<string> landBorders = new HashSet<string>();
    bool geographyDirty = true;
    TradeRouteNetworkRenderer network;
    Quaternion lastCameraRotation;
    int cameraDirectionRevision;
    bool tradeVisualsShown = true;
    TradeRouteGraph graph;

    sealed class RoutePlan
    {
        public string a, b, capitalA, capitalB;
        public bool ship;
        public float iconSize, length;
        public List<string> ids, landIds;
        public List<Vector3> points;
    }

    sealed class Visual
    {
        public string a, b;
        public bool ship;
        public List<string> ids;
        public List<Vector3> points;
        public TradeRouteMotion motion;
        public SpriteRenderer renderer;
        public Transform art;
        public Transform root;
        public float phase;
        public int direction = -1;
        public float alpha = -1f, headingAngle = float.NaN;
        public int cameraRevision = -1;
        public Vector3 scale;
    }

    public int ActiveRouteCount => visuals.Count;
    public long RouteSearchCount { get; private set; }
    public int UniqueRouteSegmentCount => network != null ? network.SegmentCount : 0;

    public void Initialize(MapManager mapManager, CountryManager countryManager,
        DiplomacyManager diplomacyManager, TurnManager turnManager)
    {
        ClearVisuals();
        map = mapManager;
        countries = countryManager;
        diplomacy = diplomacyManager;
        turns = turnManager;
        mapCamera = Camera.main;
        initialized = map != null && map.mapQuad != null && countries != null && diplomacy != null;
        if (!initialized || !ValidSprites(caravanSprites) || !ValidSprites(shipSprites) || sharedSpriteMaterial == null || sharedRouteMaterial == null)
        {
            initialized = false;
            Debug.LogError("[TradeRouteVisuals] Harita/ulke/diplomasi veya 8 yon SVG/material referanslari eksik.", this);
            return;
        }
        RequestRefresh();
    }

    static bool ValidSprites(Sprite[] sprites)
    {
        if (sprites == null || sprites.Length != 8) return false;
        for (int i = 0; i < sprites.Length; i++) if (sprites[i] == null) return false;
        return true;
    }

    void OnEnable()
    {
        DiplomacyManager.OnTradePactsChanged += RequestEligibilityRefresh;
        DiplomacyManager.OnRelationshipChanged += OnRelationship;
        DiplomacyManager.OnWarDeclared += OnWar;
        CountryManager.OnProvinceControllerChanged += OnProvinceChanged;
        TurnManager.OnTurnStarted += OnTurn;
        TurnManager.OnTurnTransitionChanged += OnTransition;
        if (initialized) RequestRefresh();
    }

    void OnDisable()
    {
        DiplomacyManager.OnTradePactsChanged -= RequestEligibilityRefresh;
        DiplomacyManager.OnRelationshipChanged -= OnRelationship;
        DiplomacyManager.OnWarDeclared -= OnWar;
        CountryManager.OnProvinceControllerChanged -= OnProvinceChanged;
        TurnManager.OnTurnStarted -= OnTurn;
        TurnManager.OnTurnTransitionChanged -= OnTransition;
        ClearVisuals();
        pacing = 1f;
    }

    void OnTurn(int _) { RequestEligibilityRefresh(); }
    void OnProvinceChanged(string id, string owner)
    {
        if (id != null && provinceOwners.TryGetValue(id, out string previousOwner))
        {
            cacheRemovalKeys.Clear();
            foreach (var pair in routeCache)
                if (pair.Value.a == previousOwner || pair.Value.b == previousOwner ||
                    pair.Value.a == owner || pair.Value.b == owner ||
                    (pair.Value.landIds != null && pair.Value.landIds.Contains(id))) cacheRemovalKeys.Add(pair.Key);
            foreach (string key in cacheRemovalKeys) routeCache.Remove(key);
        }
        else routeCache.Clear();
        geographyDirty = true;
        RequestEligibilityRefresh();
    }
    void OnWar(string _, string __) { RequestEligibilityRefresh(); }
    void OnRelationship(string a, string b)
    {
        if (!initialized || diplomacy == null) return;
        string key = string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a;
        // Most diplomacy events do not cross the threshold. Do not restart long searches for them.
        bool eligible = IsActive(a, b);
        if (!eligible && visuals.ContainsKey(key)) { RemoveVisual(key); RequestEligibilityRefresh(); }
        else if (eligible && !visuals.ContainsKey(key)) RequestEligibilityRefresh();
    }
    void OnTransition(bool active)
    {
        if (active) pacing = turnTransitionMultiplier;
        // Senkron tur ayni karede biter; Update kisa, gorunur bir toparlanma yapar.
    }

    public void RequestRefresh()
    {
        // Explicit refresh also covers map reloads, edited adjacency and changed geometry.
        geographyDirty = true;
        routeCache.Clear();
        if (network != null) network.Dispose();
        network = null;
        RequestEligibilityRefresh();
    }

    void RequestEligibilityRefresh()
    {
        dirty = true;
        if (rebuild != null) { StopCoroutine(rebuild); rebuild = null; }
        if (diplomacy == null) return;
        removalKeys.Clear();
        foreach (var entry in visuals)
            if (!IsActive(entry.Value.a, entry.Value.b)) removalKeys.Add(entry.Key);
        foreach (string key in removalKeys) RemoveVisual(key);
    }

    bool IsActive(string a, string b)
    {
        return diplomacy != null && !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && a != b
            && !diplomacy.IsAtWar(a, b)
            && (diplomacy.IsTradePactActive(a, b) || diplomacy.GetRelationScore(a, b) >= 10f);
    }

    void RemoveVisual(string key)
    {
        Visual visual = visuals[key];
        if (network != null) network.RemoveRoute(key);
        if (visual.root != null)
        {
            visual.root.gameObject.SetActive(false); // Destroy kare sonunda calisir.
            Destroy(visual.root.gameObject);
        }
        visuals.Remove(key);
    }

    void ClearVisuals()
    {
        if (rebuild != null) { StopCoroutine(rebuild); rebuild = null; }
        foreach (Visual visual in visuals.Values)
            if (visual.root != null)
            {
                visual.root.gameObject.SetActive(false);
                Destroy(visual.root.gameObject);
            }
        visuals.Clear();
        if (network != null) network.Dispose();
        network = null;
        routeCache.Clear();
        graph = null;
        geographyDirty = true;
    }

    void Update()
    {
        if (!initialized || map == null || diplomacy == null || countries == null) return;
        if (dirty)
        {
            dirty = false;
            rebuild = StartCoroutine(RebuildRoutes());
        }
        float dt = Time.deltaTime;
        if (turns != null && turns.IsTransitioning) pacing = turnTransitionMultiplier;
        else pacing = Mathf.MoveTowards(pacing, 1f,
            turnRecoveryDuration <= 0f ? 1f : dt * (1f - turnTransitionMultiplier) / turnRecoveryDuration);
        foreach (Visual visual in visuals.Values)
            visual.motion.Advance(visual.points, dt, (visual.ship ? shipSpeed : caravanSpeed) * pacing,
                stopDuration, directionDegreesPerSecond);
    }

    void LateUpdate()
    {
        if (!initialized || map == null || map.mapQuad == null) return;
        if (mapCamera == null) mapCamera = Camera.main;
        Vector3 normal = map.mapQuad.transform.forward;
        if (mapCamera != null && Vector3.Dot(mapCamera.transform.position - map.mapQuad.transform.position, normal) < 0f)
            normal = -normal;
        Vector3 up = mapCamera != null ? mapCamera.transform.up : Vector3.up;
        Quaternion facing = mapCamera != null ? mapCamera.transform.rotation : Quaternion.identity;
        if (facing != lastCameraRotation) { lastCameraRotation = facing; cameraDirectionRevision++; }
        // Ticaret ikonlari ve cizgileri ulke yazilariyla birlikte belirip soner.
        float detailAlpha = mapCamera != null && mapCamera.orthographic
            ? MapZoomPresentation.ForCamera(mapCamera, map.mapQuad.transform, map.VisibilitySettings).Country * map.StartupPresentationAlpha
            : 0f;
        if (network != null) network.UpdatePresentation(mapCamera, map, detailAlpha,
            normal, planeOffset * .75f, routeLineWidth, seaRouteColor, landRouteColor, sortingOrder);
        Vector3 right = mapCamera != null ? mapCamera.transform.right : Vector3.right;
        Vector3 cameraPosition = mapCamera != null ? mapCamera.transform.position : Vector3.zero;
        float halfHeight = mapCamera != null ? mapCamera.orthographicSize : 0f;
        float halfWidth = mapCamera != null ? halfHeight * mapCamera.aspect : 0f;
        float margin = iconWorldSize + caravanBounceHeight;
        // Sub-pixel rocking and squash add work and visual noise at world-map scale.
        if (detailAlpha <= .001f)
        {
            if (tradeVisualsShown)
            {
                foreach (Visual visual in visuals.Values)
                    if (visual.root != null && visual.root.gameObject.activeSelf) visual.root.gameObject.SetActive(false);
                tradeVisualsShown = false;
            }
            return;
        }
        tradeVisualsShown = true;
        bool animateDetails = mapCamera != null && iconWorldSize * mapCamera.pixelHeight / Mathf.Max(.001f, 2f * halfHeight) >= 12f;
        foreach (Visual visual in visuals.Values)
        {
            Vector3 position = map.GetWorldPositionNearestToCamera(visual.motion.Position);
            Vector3 relative = position - cameraPosition;
            bool visible = detailAlpha > .001f && Mathf.Abs(Vector3.Dot(relative, right)) <= halfWidth + margin &&
                Mathf.Abs(Vector3.Dot(relative, up)) <= halfHeight + margin;
            if(visual.root!=null && visual.root.gameObject.activeSelf!=visible) visual.root.gameObject.SetActive(visible);
            if(!visible) continue;
            if (visual.renderer == null || visual.art == null) continue;
            if (visual.alpha != detailAlpha) {
                Color tint=visual.renderer.color; tint.a=detailAlpha; visual.renderer.color=tint;
                visual.alpha = detailAlpha;
            }
            bool moving = visual.motion.Moving && animateDetails;
            float phase = Time.time + visual.phase;
            float bounce = moving ? Mathf.Sin(phase * (visual.ship ? 3f : 8f)) * (visual.ship ? 0.015f * (iconWorldSize / 0.22f) : caravanBounceHeight) : 0f;
            float squash = !visual.ship && moving ? Mathf.Sin(phase * 8f) * 0.012f : 0f;
            visual.art.position = position + normal * planeOffset + up * bounce;
            visual.art.rotation = facing * Quaternion.Euler(0f, 0f, visual.ship && moving ? Mathf.Sin(phase * 3f) * 4f : 0f);
            Vector3 scale = new Vector3(1f - squash, 1f + squash, 1f) * (iconWorldSize / 2.56f);
            if (visual.scale != scale) { visual.art.localScale = scale; visual.scale = scale; }
            // Yon sprites'i ekran uzayinda sec; harita/kamera donusu desteklenir.
            if (visual.headingAngle == visual.motion.Angle && visual.cameraRevision == cameraDirectionRevision) continue;
            visual.headingAngle = visual.motion.Angle;
            visual.cameraRevision = cameraDirectionRevision;
            Vector3 heading = Quaternion.Euler(0f, 0f, visual.motion.Angle) * Vector3.right;
            if (mapCamera != null) heading = mapCamera.transform.InverseTransformDirection(heading);
            int index = TradeRouteMotion.DirectionIndex(Mathf.Atan2(heading.y, heading.x) * Mathf.Rad2Deg);
            if (index == visual.direction) continue;
            visual.direction = index;
            visual.renderer.sprite = (visual.ship ? shipSprites : caravanSprites)[index];
        }
    }

    IEnumerator RebuildRoutes()
    {
        // Ilk yield, tamamlanmis Coroutine handle'inin yanlislikla saklanmasini onler.
        yield return null;
        int work = 0;
        if (geographyDirty || graph == null)
        {
            nodes.Clear();
            coasts.Clear();
            provinceOwners.Clear();
            landBorders.Clear();
            EconomyManager economy = EconomyManager.Instance;
            foreach (ProvinceData province in map.GetAllProvinces())
            {
                if (province == null || string.IsNullOrEmpty(province.id)) continue;
                Vector3? center = map.GetProvinceWorldCenter(province.id);
                if (!center.HasValue) continue;
                var runtime = province.IsLand && economy != null ? economy.GetProvince(province.id) : null;
                bool coastalHint = runtime != null && runtime.CoastalRegionType != CoastalType.Inland;
                nodes[province.id] = new TradeRouteGraph.Node(province, center.Value, coastalHint);
                provinceOwners[province.id] = province.OwnerTag;
                if (++work % Mathf.Max(16, searchStepsPerFrame) == 0) yield return null;
            }
            float wrapWidth = map.horizontalWrapEnabled ? map.mapQuad.bounds.size.x : 0f;
            // Sample more densely than an ID-map pixel, including narrow islands.
            float seaSampleStep = map.idMap != null
                ? Mathf.Min(map.mapQuad.transform.TransformVector(Vector3.right).magnitude / map.idMap.width,
                    map.mapQuad.transform.TransformVector(Vector3.up).magnitude / map.idMap.height) * .4f
                : .001f;
            graph = new TradeRouteGraph(nodes, wrapWidth, IsSeaAtWorld, seaSampleStep, iconWorldSize * .5f);
            foreach (var node in nodes.Values)
            {
                if (node.province.IsLand && !string.IsNullOrEmpty(node.province.OwnerTag) && graph.IsCoast(node))
                {
                    if (!coasts.TryGetValue(node.province.OwnerTag, out var list))
                        coasts.Add(node.province.OwnerTag, list = new List<TradeRouteGraph.Node>());
                    list.Add(node);
                }
                if (node.province.IsLand && !string.IsNullOrEmpty(node.province.OwnerTag) && node.province.neighbors != null)
                    foreach (string id in node.province.neighbors)
                    {
                        if (id != null && nodes.TryGetValue(id, out var neighbor) && neighbor.province.IsLand &&
                            !string.IsNullOrEmpty(neighbor.province.OwnerTag) && node.province.OwnerTag != neighbor.province.OwnerTag)
                        {
                            string a = node.province.OwnerTag, b = neighbor.province.OwnerTag;
                            landBorders.Add(string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a);
                        }
                        if (++work % Mathf.Max(16, searchStepsPerFrame) == 0) yield return null;
                    }
                if (++work % Mathf.Max(16, searchStepsPerFrame) == 0) yield return null;
            }
            foreach (var list in coasts.Values)
                list.Sort((x, y) => string.CompareOrdinal(x.province.id, y.province.id));
            geographyDirty = false;
        }
        graph.SetDockClearance(iconWorldSize * .5f);
        if (network == null)
        {
            network = new TradeRouteNetworkRenderer(transform, map.mapQuad.transform.position,
                map.horizontalWrapEnabled ? map.mapQuad.bounds.size.x : 0f, sharedRouteMaterial);
            foreach (var pair in visuals) network.AddRoute(pair.Key, pair.Value.points, pair.Value.ship);
        }
        var keys = new List<string>();
        diplomacy.CopyTradePactKeys(keys);
        var uniqueKeys = new HashSet<string>(keys);
        var tags = countryTags;
        tags.Clear();
        foreach (string tag in countries.countries.Keys)
            if (nodes.ContainsKey(countries.GetCapitalProvinceId(tag) ?? string.Empty)) tags.Add(tag);
        tags.Sort(StringComparer.Ordinal);
        for (int i = 0; i < tags.Count; i++)
            for (int j = i + 1; j < tags.Count; j++)
            {
                string key = tags[i] + "|" + tags[j];
                if (IsActive(tags[i], tags[j]) && uniqueKeys.Add(key)) keys.Add(key);
                if (++work % Mathf.Max(16, searchStepsPerFrame) == 0) yield return null;
            }
        keys.Sort(StringComparer.Ordinal);
        var candidates = new List<string>();
        int routeSearchesThisFrame = 0;
        int maxRouteSearchesPerFrame = Mathf.Max(1, searchStepsPerFrame / 16);
        foreach (string key in keys)
        {
            int separator = key.IndexOf('|');
            if (separator <= 0 || separator == key.Length - 1) continue;
            string a = key.Substring(0, separator), b = key.Substring(separator + 1);
            if (!IsActive(a, b)) continue;
            string capitalA = countries.GetCapitalProvinceId(a), capitalB = countries.GetCapitalProvinceId(b);
            bool cached = routeCache.TryGetValue(key, out RoutePlan plan) && plan.capitalA == capitalA &&
                plan.capitalB == capitalB && plan.iconSize == iconWorldSize;
            if (!cached)
            {
                if (routeSearchesThisFrame >= maxRouteSearchesPerFrame)
                {
                    routeSearchesThisFrame = 0;
                    yield return null;
                }
                routeSearchesThisFrame++;
                RouteSearchCount++;
                var route = new List<string>();
                var landRoute = new List<string>();
                yield return graph.FindPath(capitalA, capitalB, false, landRoute, searchStepsPerFrame);
                bool allowedLandRoute = graph.IsLandRouteAllowed(landRoute, a, b);
                List<Vector3> seaPoints = null;
                bool directLandNeighbour = landBorders.Contains(key);
                if ((!directLandNeighbour || !allowedLandRoute) && coasts.TryGetValue(a, out var firstCoasts) && coasts.TryGetValue(b, out var secondCoasts))
                {
                    yield return graph.FindShortestSeaPath(firstCoasts, secondCoasts, route, searchStepsPerFrame);
                    if (route.Count > 2)
                    {
                        seaPoints = graph.SeaWorldPoints(route);
                    }
                }
                var landPoints = allowedLandRoute ? graph.WorldPoints(landRoute) : null;
                // Kara siniri olan komsular ticareti dogrudan komsu vilayetlerden
                // yapar; deniz rotasi ancak kara komsulugu yoksa alternatif olur.
                bool sea = (!directLandNeighbour || !allowedLandRoute) && TradeRouteGraph.PreferSea(landPoints, seaPoints);
                if (!sea) route = landRoute;
                plan = new RoutePlan { a = a, b = b, capitalA = capitalA, capitalB = capitalB,
                    iconSize = iconWorldSize, ship = sea, ids = route, landIds = landRoute,
                    points = sea ? seaPoints : landPoints };
                plan.length = TradeRouteGraph.PathLength(plan.points);
                routeCache[key] = plan; // Failed paths are cached as well until their geography changes.
            }
            if (!TradeRouteGraph.ShouldDrawRoute(plan.ids) || plan.points == null || !IsActive(a, b)) continue;
            candidates.Add(key);
        }
        candidates.Sort((x, y) =>
        {
            int order = routeCache[y].length.CompareTo(routeCache[x].length);
            return order != 0 ? order : string.CompareOrdinal(x, y);
        });
        var keep = new HashSet<string>();
        var routeCounts = new Dictionary<string, int>();
        foreach (string key in candidates)
        {
            RoutePlan plan = routeCache[key];
            routeCounts.TryGetValue(plan.a, out int countA);
            routeCounts.TryGetValue(plan.b, out int countB);
            // Count both endpoints so a popular trade partner cannot exceed the visual cap.
            if (countA >= MaxRoutesPerCountry || countB >= MaxRoutesPerCountry) continue;
            keep.Add(key);
            routeCounts[plan.a] = countA + 1;
            routeCounts[plan.b] = countB + 1;
        }
        removalKeys.Clear();
        foreach (string key in visuals.Keys) if (!keep.Contains(key)) removalKeys.Add(key);
        foreach (string key in removalKeys) RemoveVisual(key);
        foreach (string key in candidates)
        {
            if (!keep.Contains(key)) continue;
            RoutePlan plan = routeCache[key];
            if (visuals.TryGetValue(key, out Visual existing) && existing.ship == plan.ship &&
                SamePath(existing.ids, plan.ids) && SamePoints(existing.points, plan.points)) continue;
            if (existing != null) RemoveVisual(key);
            var points = plan.points;
            if (points == null) continue;
            GameObject root = new GameObject("Trade_" + key);
            root.transform.SetParent(transform, false);
            GameObject obj = new GameObject(plan.ship ? "Ship" : "Caravan");
            obj.transform.SetParent(root.transform, false);
            SpriteRenderer renderer = obj.AddComponent<SpriteRenderer>();
            renderer.sharedMaterial = sharedSpriteMaterial;
            renderer.sortingOrder = Mathf.Min(sortingOrder, -100);
            renderer.sprite = (plan.ship ? shipSprites : caravanSprites)[0];
            root.SetActive(false); // LateUpdate applies visibility before the first rendered frame.
            network.AddRoute(key, points, plan.ship);
            visuals.Add(key, new Visual
            {
                a = plan.a, b = plan.b, ship = plan.ship, ids = plan.ids, points = points,
                motion = new TradeRouteMotion(points), art = obj.transform, renderer = renderer,
                root = root.transform,
                phase = visuals.Count * 0.73f
            });
            yield return null;
        }
        rebuild = null;
    }

    bool IsSeaAtWorld(Vector3 position)
    {
        if (map == null || map.mapQuad == null) return false;
        Vector3 local = map.mapQuad.transform.InverseTransformPoint(position);
        if (local.y < -.5f || local.y > .5f ||
            (!map.horizontalWrapEnabled && (local.x < -.5f || local.x > .5f))) return false;
        ProvinceData province = map.GetProvinceAtUV(local.x + 0.5f, local.y + 0.5f);
        return province != null && province.IsSea;
    }

    static bool SamePoints(List<Vector3> a, List<Vector3> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
        return true;
    }

    static bool SamePath(List<string> a, List<string> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
        return true;
    }
}

// Mantiksal konum animasyon ofsetinden bagimsizdir; adimlama rotayi suruklemez.
public sealed class TradeRouteMotion
{
    public Vector3 Position { get; private set; }
    public float Angle { get; private set; }
    public bool Moving { get; private set; }
    public float WaitRemaining { get; private set; }
    int target = 1, step = 1;

    public TradeRouteMotion(IReadOnlyList<Vector3> points)
    {
        Position = points[0];
        Vector3 direction = points[1] - points[0];
        Angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
    }

    public static int DirectionIndex(float angle)
    {
        return Mathf.RoundToInt(Mathf.Repeat(angle, 360f) / 45f) % 8;
    }

    public void Advance(IReadOnlyList<Vector3> points, float dt, float speed, float pause, float angleSpeed)
    {
        Moving = false;
        if (dt <= 0f || speed <= 0f || points.Count < 2) return;
        if (WaitRemaining > 0f)
        {
            float consumed = Mathf.Min(WaitRemaining, dt);
            WaitRemaining -= consumed;
            dt -= consumed;
        }
        // Kisa kenarlarda kalan zamani koru; kare hizina bagli yavaslama olmasin.
        int budget = points.Count * 2;
        while (dt > 0f && budget-- > 0)
        {
            Vector3 delta = points[target] - Position;
            float distance = delta.magnitude;
            float used = Mathf.Min(dt, distance / speed);
            if (distance > 0.00001f)
            {
                Angle = Mathf.MoveTowardsAngle(Angle, Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg, angleSpeed * used);
                Position = Vector3.MoveTowards(Position, points[target], speed * used);
                Moving = used > 0f;
            }
            dt -= used;
            if (distance > speed * used + 0.00001f) break;
            Position = points[target];
            if (target == points.Count - 1 || target == 0)
            {
                step = -step;
                target += step;
                WaitRemaining = Mathf.Max(0f, pause);
                float consumed = Mathf.Min(WaitRemaining, dt);
                WaitRemaining -= consumed;
                dt -= consumed;
                Moving = false;
                if (WaitRemaining > 0f) break;
            }
            else target += step;
        }
    }
}

/// <summary>Vilayet komsulugu uzerinde mesafe agirlikli, karelere bolunen Dijkstra.</summary>
public sealed class TradeRouteGraph
{
    public sealed class Node
    {
        public readonly ProvinceData province;
        public readonly Vector3 center;
        public readonly bool coastalHint;
        public Node(ProvinceData province, Vector3 center, bool coastalHint = false)
        { this.province = province; this.center = center; this.coastalHint = coastalHint; }
    }
    readonly Dictionary<string, Node> nodes;
    readonly float wrapWidth;
    readonly Func<Vector3, bool> isSea;
    readonly float seaSampleStep;
    float dockClearance;
    readonly Dictionary<(string, string), SeaLink> seaLinks = new Dictionary<(string, string), SeaLink>();
    struct SeaLink { public bool valid; public Vector3 start, end; public List<Vector3> points; }
    public TradeRouteGraph(Dictionary<string, Node> nodes, float wrapWidth,
        Func<Vector3, bool> isSea = null, float seaSampleStep = .001f, float dockClearance = 0f)
    {
        this.nodes = nodes; this.wrapWidth = wrapWidth; this.isSea = isSea;
        this.seaSampleStep = Mathf.Max(.000001f, seaSampleStep); this.dockClearance = Mathf.Max(0f, dockClearance);
    }

    public void SetDockClearance(float clearance)
    {
        clearance = Mathf.Max(0f, clearance);
        if (dockClearance == clearance) return;
        dockClearance = clearance;
        seaLinks.Clear();
    }

    // Province adjacency does not imply that the line between its centers is water.
    // Cache both accepted and rejected links so every country pair reuses this work.
    bool TrySeaLink(Node from, Node to, out Vector3 start, out Vector3 end)
    {
        var key = (from.province.id, to.province.id);
        if (!seaLinks.TryGetValue(key, out SeaLink link))
        {
            link.start = from.center; link.end = Near(to.center, link.start);
            link.valid = from.province.IsSea || to.province.IsSea;
            if (link.valid && isSea != null)
            {
                if (!from.province.IsSea)
                    link.valid = TryFindWaterStop(link.start, link.end, isSea, dockClearance, out link.start, seaSampleStep);
                else if (!to.province.IsSea)
                    link.valid = TryFindWaterStop(link.end, link.start, isSea, dockClearance, out link.end, seaSampleStep);
                if (link.valid && !IsWaterSegment(link.start, link.end, isSea, seaSampleStep))
                {
                    link.points = FindWaterDetour(link.start, link.end);
                    link.valid = link.points != null;
                }
            }
            if (link.valid && link.points == null) link.points = new List<Vector3> { link.start, link.end };
            seaLinks.Add(key, link);
            Vector3 reverseStart = Near(link.end, to.center);
            Vector3 shift = reverseStart - link.end;
            List<Vector3> reverse = null;
            if (link.points != null)
            {
                reverse = new List<Vector3>(link.points.Count);
                for (int i = link.points.Count - 1; i >= 0; i--) reverse.Add(link.points[i] + shift);
            }
            seaLinks[(to.province.id, from.province.id)] = new SeaLink
                { valid = link.valid, start = reverseStart, end = link.start + shift, points = reverse };
        }
        start = link.start; end = link.end;
        return link.valid;
    }

    public static bool IsWaterSegment(Vector3 start, Vector3 end, Func<Vector3, bool> isSea, float sampleStep)
    {
        if (isSea == null) return false;
        int samples = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(start, end) / Mathf.Max(.000001f, sampleStep)));
        for (int i = 0; i <= samples; i++)
            if (!isSea(Vector3.Lerp(start, end, i / (float)samples))) return false;
        return true;
    }

    public List<Vector3> SeaWorldPoints(List<string> ids)
    {
        if (ids == null || ids.Count < 3) return null;
        var points = new List<Vector3>(ids.Count);
        for (int i = 1; i < ids.Count; i++)
        {
            if (!nodes.TryGetValue(ids[i - 1], out Node from) || !nodes.TryGetValue(ids[i], out Node to) ||
                !TrySeaLink(from, to, out Vector3 start, out Vector3 end)) return null;
            if (points.Count == 0) points.Add(start);
            var link = seaLinks[(from.province.id, to.province.id)];
            Vector3 shift = Near(start, points[points.Count - 1]) - start;
            for (int j = 1; j < link.points.Count; j++) points.Add(link.points[j] + shift);
        }
        return points;
    }

    // A strait or concave coast can have adjacent sea provinces whose centers
    // cannot see each other. Search locally on water, then retain only visible bends.
    // Both resolution passes and the search budget are bounded; failure hides the link.
    List<Vector3> FindWaterDetour(Vector3 start, Vector3 end)
    {
        if (!isSea(start) || !isSea(end)) return null;
        for (int pass = 0; pass < 2; pass++)
        {
            float step = seaSampleStep * (pass == 0 ? 10f : 2.5f);
            float margin = Mathf.Max(Vector3.Distance(start, end) * .5f, step * 8);
            float minX = Mathf.Min(start.x, end.x) - margin, minY = Mathf.Min(start.y, end.y) - margin;
            int width = Mathf.CeilToInt((Mathf.Abs(end.x - start.x) + 2 * margin) / step) + 1;
            int height = Mathf.CeilToInt((Mathf.Abs(end.y - start.y) + 2 * margin) / step) + 1;
            if ((long)width * height > 262144) continue;
            int first = Mathf.RoundToInt((start.y - minY) / step) * width + Mathf.RoundToInt((start.x - minX) / step);
            int last = Mathf.RoundToInt((end.y - minY) / step) * width + Mathf.RoundToInt((end.x - minX) / step);
            if (first == last) continue;
            Vector3 Point(int id) => id == first ? start : id == last ? end :
                new Vector3(minX + id % width * step, minY + id / width * step, start.z);
            var costs = new Dictionary<int, float> { [first] = 0f };
            var previous = new Dictionary<int, int>();
            var open = new SortedSet<(float score, int id)> { (Vector3.Distance(start, end), first) };
            var closed = new HashSet<int>();
            int budget = 16384;
            while (open.Count > 0 && budget-- > 0)
            {
                var item = open.Min; open.Remove(item);
                if (!closed.Add(item.id)) continue;
                if (item.id == last)
                {
                    var path = new List<Vector3> { end };
                    int id = last;
                    while (id != first) { id = previous[id]; path.Add(Point(id)); }
                    path.Reverse();
                    var bends = new List<Vector3> { start };
                    int anchor = 0;
                    while (anchor < path.Count - 1)
                    {
                        int next = path.Count - 1;
                        while (next > anchor + 1 && !IsWaterSegment(path[anchor], path[next], isSea, seaSampleStep)) next--;
                        bends.Add(path[next]); anchor = next;
                    }
                    return bends;
                }
                int x = item.id % width, y = item.id / width;
                Vector3 current = Point(item.id);
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if ((dx == 0 && dy == 0) || x + dx < 0 || x + dx >= width || y + dy < 0 || y + dy >= height) continue;
                        int next = (y + dy) * width + x + dx;
                        if (closed.Contains(next)) continue;
                        Vector3 point = Point(next);
                        float cost = costs[item.id] + Vector3.Distance(current, point);
                        if (costs.TryGetValue(next, out float old) && cost >= old) continue;
                        if (!IsWaterSegment(current, point, isSea, seaSampleStep)) continue;
                        costs[next] = cost; previous[next] = item.id;
                        open.Add((cost + Vector3.Distance(point, end), next));
                    }
            }
        }
        return null;
    }

    Vector3 Near(Vector3 point, Vector3 reference)
    {
        if (wrapWidth > 0.001f) point.x -= Mathf.Round((point.x - reference.x) / wrapWidth) * wrapWidth;
        return point;
    }
    public float Distance(Vector3 a, Vector3 b) { return Vector3.Distance(a, Near(b, a)); }

    public static float PathLength(IReadOnlyList<Vector3> points)
    {
        if (points == null || points.Count < 2) return float.PositiveInfinity;
        float distance = 0f;
        for (int i = 1; i < points.Count; i++) distance += Vector3.Distance(points[i - 1], points[i]);
        return distance;
    }

    public static bool PreferSea(IReadOnlyList<Vector3> land, IReadOnlyList<Vector3> sea)
    {
        // Esitlikte kara: gereksiz deniz gecisine yonelme.
        return PathLength(sea) < PathLength(land);
    }

    // Baslangic ve bitis vilayetleri dahil; uc vilayetlik rota gorunur.
    public static bool ShouldDrawRoute(IReadOnlyList<string> ids)
    {
        return ids != null && ids.Count >= 3;
    }

    public bool IsLandRouteAllowed(IReadOnlyList<string> ids, string ownerA, string ownerB)
    {
        if (ids == null || ids.Count < 2) return false;
        var transitCountries = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in ids)
        {
            if (string.IsNullOrEmpty(id) || !nodes.TryGetValue(id, out Node node) || !node.province.IsLand) return false;
            string owner = node.province.OwnerTag;
            // Ticaretin taraflari ve sahipsiz vilayetler ara ulke sayilmaz.
            if (string.IsNullOrEmpty(owner) || owner == ownerA || owner == ownerB) continue;
            if (transitCountries.Add(owner) && transitCountries.Count > 3) return false;
        }
        return true;
    }

    public static bool TryFindWaterStop(Vector3 land, Vector3 offshore, Func<Vector3, bool> isSea,
        float clearance, out Vector3 stop, float sampleStep = 0f)
    {
        stop = offshore;
        // Vilayet merkezleri sinirin kendisi degildir. Karadan denize dogru ilk
        // su ornegini bul; konkav vilayetlerde merkez de karada olabilir.
        if (isSea == null || !isSea(offshore)) return false;
        int samples = sampleStep > 0f
            ? Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(land, offshore) / sampleStep)) : 512;
        Vector3 previous = land;
        for (int i = 1; i <= samples; i++)
        {
            Vector3 candidate = Vector3.Lerp(land, offshore, i / (float)samples);
            if (!isSea(candidate)) { previous = candidate; continue; }
            Vector3 dry = previous, wet = candidate;
            for (int j = 0; j < 12; j++)
            {
                Vector3 middle = (dry + wet) * 0.5f;
                if (isSea(middle)) wet = middle; else dry = middle;
            }
            // Ikonun yarisi karaya tasmasin; yalniz denizde kalan ofseti kullan.
            Vector3 inset = Vector3.MoveTowards(wet, offshore, Mathf.Max(0f, clearance));
            stop = isSea(inset) ? inset : wet;
            return true;
        }
        return false;
    }
    public bool IsCoast(Node node)
    {
        if (node.coastalHint) return true;
        if (node.province.neighbors == null) return false;
        foreach (string id in node.province.neighbors)
            if (nodes.TryGetValue(id, out Node other) && other.province.IsSea) return true;
        return false;
    }

    public bool ShareLandBorder(string ownerA, string ownerB)
    {
        if (string.IsNullOrEmpty(ownerA) || string.IsNullOrEmpty(ownerB) || ownerA == ownerB) return false;
        foreach (Node node in nodes.Values)
        {
            if (!node.province.IsLand || node.province.OwnerTag != ownerA || node.province.neighbors == null) continue;
            foreach (string neighborId in node.province.neighbors)
            {
                if (!nodes.TryGetValue(neighborId, out Node neighbor)) continue;
                if (neighbor.province.IsLand && neighbor.province.OwnerTag == ownerB) return true;
            }
        }
        return false;
    }

    public List<Vector3> WorldPoints(List<string> ids)
    {
        var points = new List<Vector3>(ids.Count);
        foreach (string id in ids)
        {
            Vector3 point = nodes[id].center;
            if (points.Count > 0) point = Near(point, points[points.Count - 1]);
            points.Add(point);
        }
        return points;
    }

    public IEnumerator FindPath(string start, string goal, bool sea, List<string> output, int stepsPerFrame)
    {
        output.Clear();
        if (string.IsNullOrEmpty(start) || string.IsNullOrEmpty(goal) || start == goal ||
            !nodes.ContainsKey(start) || !nodes.ContainsKey(goal)) yield break;
        if (!nodes[start].province.IsLand || !nodes[goal].province.IsLand) yield break;
        var costs = new Dictionary<string, float> { [start] = 0f };
        var previous = new Dictionary<string, string>();
        var queue = new MinHeap();
        queue.Push(start, 0f);
        int work = 0;
        while (queue.Count > 0)
        {
            var item = queue.Pop();
            if (item.cost > costs[item.id]) continue;
            if (item.id == goal)
            {
                string id = goal;
                while (id != start) { output.Add(id); id = previous[id]; }
                output.Add(start);
                output.Reverse();
                yield break;
            }
            Node current = nodes[item.id];
            if (current.province.neighbors == null) continue;
            foreach (string id in current.province.neighbors)
            {
                if (++work % Mathf.Max(16, stepsPerFrame) == 0) yield return null;
                if (string.IsNullOrEmpty(id) || !nodes.TryGetValue(id, out Node next)) continue;
                if (sea)
                {
                    if (!next.province.IsSea && !(id == goal && current.province.IsSea)) continue;
                    if (!TrySeaLink(current, next, out _, out _)) continue;
                }
                else if (!next.province.IsLand) continue;
                float cost = item.cost + (sea ? PathLength(seaLinks[(current.province.id, next.province.id)].points) : Distance(current.center, next.center));
                if (costs.TryGetValue(id, out float old) && cost >= old) continue;
                costs[id] = cost;
                previous[id] = item.id;
                queue.Push(id, cost);
            }
        }
    }

    // Tum baslangic kiyilarini sifir maliyetle kuyruga koy: ilk ulasilan hedef,
    // iki ulke arasindaki gercekten en kisa deniz yolunu ve uc vilayetlerini verir.
    public IEnumerator FindShortestSeaPath(List<Node> starts, List<Node> goals, List<string> output, int stepsPerFrame)
    {
        output.Clear();
        var targets = new HashSet<string>();
        foreach (Node node in goals) if (node.province.IsLand) targets.Add(node.province.id);
        var costs = new Dictionary<string, float>();
        var previous = new Dictionary<string, string>();
        var queue = new MinHeap();
        foreach (Node node in starts)
        {
            if (!node.province.IsLand || costs.ContainsKey(node.province.id)) continue;
            costs.Add(node.province.id, 0f);
            queue.Push(node.province.id, 0f);
        }
        int work = 0;
        while (queue.Count > 0)
        {
            var item = queue.Pop();
            if (item.cost > costs[item.id]) continue;
            if (targets.Contains(item.id) && previous.ContainsKey(item.id))
            {
                string id = item.id;
                output.Add(id);
                while (previous.TryGetValue(id, out string parent)) { id = parent; output.Add(id); }
                output.Reverse();
                yield break;
            }
            Node current = nodes[item.id];
            if (current.province.neighbors == null) continue;
            foreach (string id in current.province.neighbors)
            {
                if (++work % Mathf.Max(16, stepsPerFrame) == 0) yield return null;
                if (string.IsNullOrEmpty(id) || !nodes.TryGetValue(id, out Node next)) continue;
                if (!next.province.IsSea && !(current.province.IsSea && targets.Contains(id))) continue;
                if (!TrySeaLink(current, next, out _, out _)) continue;
                float cost = item.cost + PathLength(seaLinks[(current.province.id, next.province.id)].points);
                if (costs.TryGetValue(id, out float old) && cost >= old) continue;
                costs[id] = cost;
                previous[id] = item.id;
                queue.Push(id, cost);
            }
        }
    }

    sealed class MinHeap
    {
        internal struct Entry { public string id; public float cost; }
        readonly List<Entry> entries = new List<Entry>();
        public int Count => entries.Count;
        public void Push(string id, float cost)
        {
            var item = new Entry { id = id, cost = cost };
            int index = entries.Count;
            entries.Add(item);
            while (index > 0)
            {
                int parent = (index - 1) / 2;
                if (entries[parent].cost <= cost) break;
                entries[index] = entries[parent];
                index = parent;
            }
            entries[index] = item;
        }
        public Entry Pop()
        {
            Entry result = entries[0], last = entries[entries.Count - 1];
            entries.RemoveAt(entries.Count - 1);
            if (entries.Count == 0) return result;
            int index = 0;
            while (index * 2 + 1 < entries.Count)
            {
                int child = index * 2 + 1;
                if (child + 1 < entries.Count && entries[child + 1].cost < entries[child].cost) child++;
                if (last.cost <= entries[child].cost) break;
                entries[index] = entries[child];
                index = child;
            }
            entries[index] = last;
            return result;
        }
    }
}
