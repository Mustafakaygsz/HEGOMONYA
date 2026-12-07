using System;
using UnityEngine;
using UnityEngine.Rendering;

// Fixed buffers: transparent, unused quads are degenerate; no per-frame arrays or objects.
public sealed class AtmosphereMeshBuffer : IDisposable
{
    public Mesh Mesh { get; private set; }
    readonly Vector3[] vertices;
    readonly Vector3[] uv;
    readonly Vector4[] flap;
    readonly Vector4[] regionBounds;
    readonly Color32[] colors;
    readonly int columns, verticesPerSprite;
    int count;
    Vector2 minimum, maximum;

    public AtmosphereMeshBuffer(string name, int capacity, bool birds)
    {
        columns = birds ? 2 : 1;
        verticesPerSprite = (columns + 1) * 2;
        vertices = new Vector3[capacity * verticesPerSprite];
        uv = new Vector3[vertices.Length];
        flap = new Vector4[vertices.Length];
        regionBounds = birds ? null : new Vector4[vertices.Length];
        colors = new Color32[vertices.Length];
        var triangles = new int[capacity * columns * 6];
        for (int i = 0; i < capacity; i++)
            for (int c = 0; c < columns; c++)
            {
                int v = i * verticesPerSprite + c * 2, t = (i * columns + c) * 6;
                triangles[t] = v; triangles[t + 1] = v + 1; triangles[t + 2] = v + 2;
                triangles[t + 3] = v + 2; triangles[t + 4] = v + 1; triangles[t + 5] = v + 3;
            }
        Mesh = new Mesh { name = name, hideFlags = HideFlags.HideAndDontSave };
        Mesh.MarkDynamic();
        Mesh.vertices = vertices;
        Mesh.triangles = triangles;
    }

    public void Begin()
    {
        count = 0; Array.Clear(vertices, 0, vertices.Length);
        minimum = new Vector2(float.MaxValue, float.MaxValue);
        maximum = new Vector2(float.MinValue, float.MinValue);
    }

    public void Add(Vector2 center, Vector2 size, Vector2 heading, Rect rect, float alpha,
        float phase = 0f, float flapAmplitude = 0f, Vector4 clipRegion = default, Vector2 weatherOrigin = default,
        Vector2 weatherSize = default)
    {
        if ((count + 1) * verticesPerSprite > vertices.Length) return;
        int start = count++ * verticesPerSprite;
        Vector2 side = new Vector2(heading.y, -heading.x);
        Color32 color = new Color(1f, 1f, 1f, Mathf.Clamp01(alpha));
        for (int x = 0; x <= columns; x++)
            for (int y = 0; y < 2; y++)
            {
                int i = start + x * 2 + y;
                float u = (float)x / columns;
                Vector2 point = center + side * ((u - 0.5f) * size.x) + heading * ((y - 0.5f) * size.y);
                vertices[i] = new Vector3(point.x, point.y, 0f);
                minimum = Vector2.Min(minimum, point - Vector2.one * Mathf.Abs(flapAmplitude));
                maximum = Vector2.Max(maximum, point + Vector2.one * Mathf.Abs(flapAmplitude));
                uv[i] = new Vector3(rect.x + u * rect.width, rect.y + y * rect.height,weatherSize.y);
                colors[i] = color;
                flap[i] = new Vector4(Mathf.Abs(u - 0.5f) * 2f, phase,
                    heading.x * flapAmplitude, heading.y * flapAmplitude);
                if(regionBounds != null) { flap[i].x=weatherSize.x; flap[i].z=weatherOrigin.x; flap[i].w=weatherOrigin.y; }
                if (regionBounds != null) regionBounds[i] = clipRegion;
            }
    }

    public void Draw(Material material, Matrix4x4 anchor, Camera camera, int layer, Vector2 viewSize)
    {
        if (count == 0 || material == null || camera == null || Mesh == null) return;
        Mesh.SetVertices(vertices);
        Mesh.SetUVs(0, uv);
        Mesh.SetUVs(1, flap);
        if (regionBounds != null) Mesh.SetUVs(2, regionBounds);
        Mesh.SetColors(colors);
        Vector2 center = (minimum + maximum) * .5f, extent = maximum - minimum;
        Mesh.bounds = new Bounds(new Vector3(center.x, center.y, 0f), new Vector3(extent.x, extent.y, .02f));
        Graphics.DrawMesh(Mesh, anchor, material, layer, camera, 0, null,
            ShadowCastingMode.Off, false, null, LightProbeUsage.Off);
    }

    public void Dispose()
    {
        if (Mesh != null)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(Mesh);
            else UnityEngine.Object.DestroyImmediate(Mesh);
            Mesh = null;
        }
    }
}
