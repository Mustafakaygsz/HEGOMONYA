using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Every connection keeps its own moving icon. Only coincident, same-mode line segments
// share geometry; crossing or merely nearby lines are never merged or discarded.
internal sealed class TradeRouteNetworkRenderer : IDisposable
{
    const int SegmentsPerChunk = 256;
    const int MeshBuildsPerFrame = 4;
    const float CoordinatePrecision = 100000f;
    static readonly int ColorId = Shader.PropertyToID("_Color");
    readonly Transform root;
    readonly Vector3 origin;
    readonly float wrapWidth, cellSize;
    readonly Material material;
    readonly Dictionary<SegmentKey, Segment> segments = new Dictionary<SegmentKey, Segment>();
    readonly Dictionary<string, List<SegmentKey>> routes = new Dictionary<string, List<SegmentKey>>();
    readonly Dictionary<Vector3Int, List<Chunk>> cells = new Dictionary<Vector3Int, List<Chunk>>();
    readonly List<Chunk> chunks = new List<Chunk>();
    readonly Queue<Chunk> pending = new Queue<Chunk>();
    readonly List<Vector3> vertices = new List<Vector3>(SegmentsPerChunk * 4);
    readonly List<int> triangles = new List<int>(SegmentsPerChunk * 6);
    readonly List<Color32> colors = new List<Color32>(SegmentsPerChunk * 4);
    readonly Plane[] frustum = new Plane[6];
    readonly MaterialPropertyBlock seaProperties = new MaterialPropertyBlock();
    readonly MaterialPropertyBlock landProperties = new MaterialPropertyBlock();
    Matrix4x4 lastView;
    Vector3 lastNormal, lastPosition;
    Color lastSea, lastLand;
    float lastAlpha = -1f, lastWidth = -1f;
    int lastOrder = int.MaxValue;
    bool presentationReady;

    readonly struct SegmentKey : IEquatable<SegmentKey>
    {
        readonly Vector3Int a, b;
        readonly bool sea;
        public SegmentKey(Vector3 a, Vector3 b, bool sea)
        {
            var first = Quantize(a); var second = Quantize(b);
            if (Compare(first, second) > 0) { var swap = first; first = second; second = swap; }
            this.a = first; this.b = second; this.sea = sea;
        }
        static Vector3Int Quantize(Vector3 p) => new Vector3Int(Mathf.RoundToInt(p.x * CoordinatePrecision),
            Mathf.RoundToInt(p.y * CoordinatePrecision), Mathf.RoundToInt(p.z * CoordinatePrecision));
        static int Compare(Vector3Int x, Vector3Int y)
        { int order = x.x.CompareTo(y.x); if (order == 0) order = x.y.CompareTo(y.y); return order != 0 ? order : x.z.CompareTo(y.z); }
        public bool Equals(SegmentKey other) => sea == other.sea && a == other.a && b == other.b;
        public override bool Equals(object obj) => obj is SegmentKey other && Equals(other);
        public override int GetHashCode() { unchecked { return (a.GetHashCode() * 397 ^ b.GetHashCode()) * 397 ^ (sea ? 1 : 0); } }
    }
    sealed class Segment
    {
        public Vector3 a, b;
        public int references;
        public Chunk chunk;
    }
    sealed class Chunk
    {
        public bool sea, queued, presentationReady;
        public readonly Dictionary<SegmentKey, Segment> segments = new Dictionary<SegmentKey, Segment>();
        public Mesh mesh;
        public MeshRenderer[] renderers;
    }
    public int SegmentCount => segments.Count;

    public TradeRouteNetworkRenderer(Transform parent, Vector3 origin, float wrapWidth, Material material)
    {
        this.origin = origin; this.wrapWidth = wrapWidth; this.material = material;
        cellSize = Mathf.Max(1f, wrapWidth > .001f ? wrapWidth / 8f : 2f);
        root = new GameObject("TradeRouteNetwork").transform;
        root.SetParent(parent, true);
    }
    public void AddRoute(string key, List<Vector3> points, bool sea)
    {
        RemoveRoute(key);
        var keys = new List<SegmentKey>(points.Count - 1);
        var unique = new HashSet<SegmentKey>();
        for (int i = 1; i < points.Count; i++)
        {
            Vector3 a = points[i - 1] - origin, b = points[i] - origin;
            if ((a - b).sqrMagnitude < .0000000001f) continue;
            // Normalize whole segments together, keeping seam crossings short.
            if (wrapWidth > .001f)
            {
                float shift = Mathf.Floor((a.x + b.x) * .5f / wrapWidth + .5f) * wrapWidth;
                a.x -= shift; b.x -= shift;
            }
            var segmentKey = new SegmentKey(a, b, sea);
            if (!unique.Add(segmentKey)) continue;
            keys.Add(segmentKey);
            if (segments.TryGetValue(segmentKey, out Segment existing)) { existing.references++; continue; }
            Vector3 middle = (a + b) * .5f;
            var cell = new Vector3Int(Mathf.FloorToInt(middle.x / cellSize), Mathf.FloorToInt(middle.y / cellSize), sea ? 1 : 0);
            if (!cells.TryGetValue(cell, out var bucket)) cells.Add(cell, bucket = new List<Chunk>());
            Chunk chunk = null;
            foreach (var candidate in bucket) if (candidate.segments.Count < SegmentsPerChunk) { chunk = candidate; break; }
            if (chunk == null) { chunk = CreateChunk(sea); bucket.Add(chunk); chunks.Add(chunk); }
            var segment = new Segment { a = a, b = b, references = 1, chunk = chunk };
            segments.Add(segmentKey, segment); chunk.segments.Add(segmentKey, segment); Queue(chunk);
        }
        routes.Add(key, keys);
    }
    public void RemoveRoute(string key)
    {
        if (!routes.TryGetValue(key, out var keys)) return;
        foreach (var segmentKey in keys)
        {
            Segment segment = segments[segmentKey];
            if (--segment.references > 0) continue;
            segments.Remove(segmentKey); segment.chunk.segments.Remove(segmentKey);
            // No cancelled segment can render while its bounded mesh update waits.
            foreach (var renderer in segment.chunk.renderers) if (renderer != null) renderer.enabled = false;
            Queue(segment.chunk);
        }
        routes.Remove(key);
    }
    void Queue(Chunk chunk) { if (!chunk.queued) { chunk.queued = true; pending.Enqueue(chunk); } }
    Chunk CreateChunk(bool sea)
    {
        var chunk = new Chunk { sea = sea, mesh = new Mesh { name = "SharedTradeCorridors" } };
        int copies = wrapWidth > .001f ? 3 : 1;
        chunk.renderers = new MeshRenderer[copies];
        for (int i = 0; i < copies; i++)
        {
            var obj = new GameObject(sea ? "SeaCorridors" : "LandCorridors");
            obj.transform.SetParent(root, false);
            obj.AddComponent<MeshFilter>().sharedMesh = chunk.mesh;
            var renderer = obj.AddComponent<MeshRenderer>(); renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off; renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.enabled = false; chunk.renderers[i] = renderer;
        }
        return chunk;
    }
    void BuildMesh(Chunk chunk, Vector3 normal, float width)
    {
        vertices.Clear(); triangles.Clear(); colors.Clear();
        foreach (var segment in chunk.segments.Values)
        {
            Vector3 direction = (segment.b - segment.a).normalized;
            Vector3 side = Vector3.Cross(normal, direction).normalized * (width * .5f);
            // Small square caps close joins without extra cap/round-corner triangles.
            Vector3 cap = direction * (width * .5f), a = segment.a - cap, b = segment.b + cap;
            int index = vertices.Count;
            vertices.Add(a - side); vertices.Add(a + side); vertices.Add(b - side); vertices.Add(b + side);
            for (int i = 0; i < 4; i++) colors.Add(new Color32(255, 255, 255, 255));
            triangles.Add(index); triangles.Add(index + 1); triangles.Add(index + 2);
            triangles.Add(index + 2); triangles.Add(index + 1); triangles.Add(index + 3);
        }
        chunk.mesh.Clear(); chunk.mesh.SetVertices(vertices); chunk.mesh.SetColors(colors); chunk.mesh.SetTriangles(triangles, 0);
        chunk.mesh.RecalculateBounds();
    }
    public void UpdatePresentation(Camera camera, MapManager map, float alpha, Vector3 normal,
        float offset, float width, Color seaColor, Color landColor, int sortingOrder)
    {
        if (root == null || map == null) return;
        Vector3 position = map.GetWorldPositionNearestToCamera(origin) + normal * offset;
        Matrix4x4 view = camera != null ? camera.projectionMatrix * camera.worldToCameraMatrix : Matrix4x4.zero;
        bool geometryChanged = lastNormal != normal || lastWidth != width;
        bool cameraChanged = !presentationReady || !lastView.Equals(view) || lastPosition != position;
        bool colorsChanged = !presentationReady || lastAlpha != alpha || lastSea != seaColor || lastLand != landColor;
        bool orderChanged = lastOrder != sortingOrder;
        if (geometryChanged) foreach (var chunk in chunks) Queue(chunk);
        if (camera != null && (cameraChanged || pending.Count > 0)) GeometryUtility.CalculateFrustumPlanes(camera, frustum);
        if (colorsChanged)
        {
            Color seaTint = seaColor, landTint = landColor;
            seaTint.a *= alpha; landTint.a *= alpha;
            seaProperties.SetColor(ColorId, seaTint); landProperties.SetColor(ColorId, landTint);
        }
        if (cameraChanged || colorsChanged || orderChanged)
            foreach (var chunk in chunks) Present(chunk, camera, position, alpha, sortingOrder, colorsChanged, orderChanged);
        int budget = MeshBuildsPerFrame;
        while (budget-- > 0 && pending.Count > 0)
        {
            Chunk chunk = pending.Dequeue(); chunk.queued = false;
            BuildMesh(chunk, normal, width); Present(chunk, camera, position, alpha, sortingOrder, false, false);
        }
        lastView = view; lastPosition = position; lastNormal = normal; lastWidth = width;
        lastSea = seaColor; lastLand = landColor;
        lastAlpha = alpha; lastOrder = sortingOrder; presentationReady = true;
    }
    void Present(Chunk chunk, Camera camera, Vector3 position, float alpha, int order, bool colorsChanged, bool orderChanged)
    {
        for (int i = 0; i < chunk.renderers.Length; i++)
        {
            var renderer = chunk.renderers[i]; if (renderer == null) continue;
            int tile = chunk.renderers.Length == 1 ? 0 : i - 1;
            renderer.transform.position = position + Vector3.right * (tile * wrapWidth);
            if (orderChanged || !chunk.presentationReady) renderer.sortingOrder = Mathf.Min(order, -100) - 1;
            if (colorsChanged || !chunk.presentationReady) renderer.SetPropertyBlock(chunk.sea ? seaProperties : landProperties);
            renderer.enabled = camera != null && alpha > .001f && chunk.segments.Count > 0 &&
                !chunk.queued && GeometryUtility.TestPlanesAABB(frustum, renderer.bounds);
        }
        chunk.presentationReady = true;
    }
    public void Dispose()
    {
        foreach (var chunk in chunks) if (chunk.mesh != null) UnityEngine.Object.Destroy(chunk.mesh);
        if (root != null) { root.gameObject.SetActive(false); UnityEngine.Object.Destroy(root.gameObject); }
        chunks.Clear(); segments.Clear(); routes.Clear(); cells.Clear(); pending.Clear();
    }
}
