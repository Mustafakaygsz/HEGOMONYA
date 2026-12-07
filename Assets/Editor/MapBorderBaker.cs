using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public static class MapBorderBaker
{
    public const string OutputPath = "Assets/Resources/Data/MapV2/vector_borders.asset";
    public const string SourcePath = "Assets/HegomonyaHaritaVerileri/HegomonyaMapV2_1x.bmp";
    private const int SegmentsPerMesh = 15000; // 60k vertices, 16-bit indices on older mobile GPUs.

    private struct Edge
    {
        public int a, b, left, right;
        public ulong pair;
    }

    [MenuItem("Tools/Hegemonya/Bake Vector Borders")]
    public static void BakeActiveMap()
    {
        var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(SourcePath);
        if (texture == null || !texture.isReadable)
            throw new InvalidOperationException("Map ID texture must exist and have Read/Write enabled.");
        Bake(texture, OutputPath, 0f, true);
    }

    public static BakedMapBorders Bake(Texture2D texture, string output, float tolerance, bool progress = false)
    {
        if (texture == null || !texture.isReadable)
            throw new InvalidOperationException("Map ID texture must exist and have Read/Write enabled.");
        if (tolerance < 0 || tolerance > 1) throw new ArgumentOutOfRangeException(nameof(tolerance));
        var meshes = new List<Mesh>();
        BakedMapBorders result = null;
        try
        {
            int w = texture.width, h = texture.height, stride = w + 1;
            var pixels = texture.GetPixels32();
            var edges = new List<Edge>();
            var adjacent = new Dictionary<int, List<int>>();
            Action<int, int, int, int> add = (a, b, left, right) =>
            {
                uint ca = Encode(pixels[left]), cb = Encode(pixels[right]);
                if (ca == cb) return;
                ulong pair = ((ulong)Math.Min(ca, cb) << 32) | Math.Max(ca, cb);
                int index = edges.Count;
                edges.Add(new Edge { a = a, b = b, left = left, right = right, pair = pair });
                if (!adjacent.TryGetValue(a, out var aa)) adjacent[a] = aa = new List<int>(2);
                if (!adjacent.TryGetValue(b, out var bb)) adjacent[b] = bb = new List<int>(2);
                aa.Add(index); bb.Add(index);
            };
            for (int y = 0; y < h; y++)
            {
                if (progress && y % 64 == 0 && EditorUtility.DisplayCancelableProgressBar(
                    "Vector borders", "Extracting shared pixel edges", (float)y / h * 0.5f))
                    throw new OperationCanceledException();
                for (int x = 0; x < w; x++)
                {
                    int p = y * w + x;
                    if (x + 1 < w) add(y * stride + x + 1, (y + 1) * stride + x + 1, p, p + 1);
                    if (y + 1 < h) add((y + 1) * stride + x, (y + 1) * stride + x + 1, p, p + w);
                }
                // Keep both ends of the cylindrical seam in their own local tile.
                add(y * stride, (y + 1) * stride, y * w + w - 1, y * w);
                add(y * stride + w, (y + 1) * stride + w, y * w + w - 1, y * w);
            }

            var visited = new bool[edges.Count];
            var vertices = new List<Vector3>();
            var directions = new List<Vector4>();
            var samples = new List<Vector4>();
            var indices = new List<int>();
            int segmentCount = 0;
            Action flush = () =>
            {
                if (vertices.Count == 0) return;
                var mesh = new Mesh { name = "BorderChunk" + meshes.Count };
                mesh.SetVertices(vertices); mesh.SetUVs(0, directions); mesh.SetUVs(1, samples);
                mesh.SetTriangles(indices, 0);
                // Screen-space stroke expansion extends beyond center-line bounds.
                mesh.RecalculateBounds();
                var bounds = mesh.bounds;
                bounds.Expand(0.05f);
                mesh.bounds = bounds;
                meshes.Add(mesh);
                vertices.Clear(); directions.Clear(); samples.Clear(); indices.Clear();
            };
            Func<int, ulong, bool> stop = (point, pair) =>
            {
                var list = adjacent[point];
                return list.Count != 2 || edges[list[0]].pair != pair || edges[list[1]].pair != pair;
            };
            Action<int, int> trace = (first, start) =>
            {
                var edge = edges[first];
                var points = new List<Vector2>();
                int current = start, index = first;
                points.Add(new Vector2(current % stride, current / stride));
                while (!visited[index])
                {
                    visited[index] = true;
                    var e = edges[index];
                    current = e.a == current ? e.b : e.a;
                    points.Add(new Vector2(current % stride, current / stride));
                    if (current == start || stop(current, edge.pair)) break;
                    var list = adjacent[current];
                    index = list[0] == index ? list[1] : list[0];
                }
                var simple = Simplify(points, tolerance);
                var pairUv = new Vector4((edge.left % w + 0.5f) / w, (edge.left / w + 0.5f) / h,
                    (edge.right % w + 0.5f) / w, (edge.right / w + 0.5f) / h);
                for (int i = 1; i < simple.Count; i++)
                {
                    Vector2 a = new Vector2(simple[i - 1].x / w - 0.5f, simple[i - 1].y / h - 0.5f);
                    Vector2 b = new Vector2(simple[i].x / w - 0.5f, simple[i].y / h - 0.5f);
                    if (a == b) continue;
                    int n = vertices.Count;
                    vertices.Add(a); vertices.Add(a); vertices.Add(b); vertices.Add(b);
                    directions.Add(new Vector4(b.x, b.y, -1, -1));
                    directions.Add(new Vector4(b.x, b.y, -1, 1));
                    directions.Add(new Vector4(a.x, a.y, 1, -1));
                    directions.Add(new Vector4(a.x, a.y, 1, 1));
                    for (int j = 0; j < 4; j++) samples.Add(pairUv);
                    indices.Add(n); indices.Add(n + 1); indices.Add(n + 2);
                    indices.Add(n + 2); indices.Add(n + 1); indices.Add(n + 3);
                    segmentCount++;
                    if (vertices.Count >= SegmentsPerMesh * 4) flush();
                }
            };
            // Trace open chains first so a random starting edge never splits a chain in half.
            for (int i = 0; i < edges.Count; i++)
            {
                if (progress && i % 4096 == 0 && EditorUtility.DisplayCancelableProgressBar(
                    "Vector borders", "Simplifying chains", 0.5f + (float)i / edges.Count * 0.45f))
                    throw new OperationCanceledException();
                if (visited[i]) continue;
                var e = edges[i];
                if (stop(e.a, e.pair)) trace(i, e.a);
                else if (stop(e.b, e.pair)) trace(i, e.b);
            }
            for (int i = 0; i < edges.Count; i++) if (!visited[i]) trace(i, edges[i].a);
            flush();

            result = AssetDatabase.LoadAssetAtPath<BakedMapBorders>(output);
            if (result == null)
            {
                result = ScriptableObject.CreateInstance<BakedMapBorders>();
                AssetDatabase.CreateAsset(result, output);
            }
            // Preserve the main asset GUID on rebake. Replace only owned mesh subassets.
            if (result.meshes != null)
                foreach (var old in result.meshes) if (old != null) UnityEngine.Object.DestroyImmediate(old, true);
            result.source = texture; result.width = w; result.height = h; result.tolerance = tolerance;
            result.sourceContentHash = ContentHash(AssetDatabase.GetAssetPath(texture));
            result.rawEdges = edges.Count; result.segments = segmentCount; result.meshes = meshes.ToArray();
            foreach (var mesh in meshes) AssetDatabase.AddObjectToAsset(mesh, result);
            EditorUtility.SetDirty(result);
            AssetDatabase.SaveAssets();
            Debug.Log($"Vector borders baked: {edges.Count:N0} pixel edges -> {segmentCount:N0} segments, {meshes.Count} meshes: {output}");
            return result;
        }
        finally
        {
            if (progress) EditorUtility.ClearProgressBar();
            foreach (var mesh in meshes)
                if (mesh != null && !AssetDatabase.Contains(mesh)) UnityEngine.Object.DestroyImmediate(mesh);
        }
    }

    private static uint Encode(Color32 c) => c.a < 128 ? 0u : (uint)(c.r | c.g << 8 | c.b << 16);

    public static string ContentHash(string path)
    {
        using (var hash = System.Security.Cryptography.SHA256.Create())
        using (var stream = System.IO.File.OpenRead(path))
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
    }

    // Iterative Douglas-Peucker: bounded stack depth, fixed junctions, preserved closed islands.
    public static List<Vector2> Simplify(List<Vector2> points, float tolerance)
    {
        if (points.Count < 3) return new List<Vector2>(points);
        var keep = new bool[points.Count];
        keep[0] = keep[points.Count - 1] = true;
        var stack = new Stack<Vector2Int>();
        if (points[0] == points[points.Count - 1])
        {
            int split = points.Count / 2;
            keep[split] = true;
            stack.Push(new Vector2Int(0, split)); stack.Push(new Vector2Int(split, points.Count - 1));
        }
        else stack.Push(new Vector2Int(0, points.Count - 1));
        while (stack.Count > 0)
        {
            var range = stack.Pop();
            Vector2 a = points[range.x], d = points[range.y] - a;
            float best = tolerance * tolerance;
            int index = -1;
            for (int i = range.x + 1; i < range.y; i++)
            {
                float t = d.sqrMagnitude > 0 ? Mathf.Clamp01(Vector2.Dot(points[i] - a, d) / d.sqrMagnitude) : 0;
                float distance = (points[i] - a - d * t).sqrMagnitude;
                if (distance > best) { best = distance; index = i; }
            }
            if (index < 0) continue;
            keep[index] = true;
            stack.Push(new Vector2Int(range.x, index)); stack.Push(new Vector2Int(index, range.y));
        }
        var result = new List<Vector2>();
        for (int i = 0; i < points.Count; i++) if (keep[i]) result.Add(points[i]);
        // Never collapse a closed one-pixel island to a double line.
        if (points[0] == points[points.Count - 1] && result.Count < 4) return new List<Vector2>(points);
        return result;
    }
}

public sealed class MapBorderBakeBuildCheck : UnityEditor.Build.IPreprocessBuildWithReport
{
    public int callbackOrder => 0;
    public void OnPreprocessBuild(UnityEditor.Build.Reporting.BuildReport report)
    {
        var data = AssetDatabase.LoadAssetAtPath<BakedMapBorders>(MapBorderBaker.OutputPath);
        string hash = MapBorderBaker.ContentHash(MapBorderBaker.SourcePath);
        if (data == null || data.source == null || data.sourceContentHash != hash ||
            data.width != data.source.width || data.height != data.source.height)
            throw new UnityEditor.Build.BuildFailedException("Vector border bake missing/stale. Run Tools/Hegemonya/Bake Vector Borders before building.");
    }
}
