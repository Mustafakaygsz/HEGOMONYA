using System;
using UnityEngine;

public sealed class FlockController : IDisposable
{
    public const int Capacity = 25;
    readonly AtmosphereMapLayout layout;
    readonly AtmosphereMeshBuffer buffer = new AtmosphereMeshBuffer("Atmosphere regional birds", Capacity, true);
    readonly int[] routeIndices = new int[Capacity];
    readonly float[] offsets = new float[Capacity];
    readonly int configuredCount;
    public int ActiveCount { get; private set; }
    public int VisibleCount { get; private set; }
    public FlockController(AtmosphereMapLayout layout)
    {
        this.layout = layout;
        int count = 0;
        for (int r = 0; r < layout.routes.Length && count < Capacity; r++)
        {
            int flock = Mathf.Clamp(layout.routes[r].settings.count, 1, 5);
            for (int b = 0; b < flock && count < Capacity; b++)
            { routeIndices[count] = r; offsets[count] = b * .055f; count++; }
        }
        configuredCount = count;
    }
    public Vector2 BirdPosition(int index, float time)
    {
        Vector2 position = layout.routes[routeIndices[index]].Position(time, offsets[index], out Vector2 heading);
        return position + new Vector2(heading.y,-heading.x) * ((index % 3 - 1) * .0007f);
    }
    public void Tick(float time, float visibility, Rect view, bool wrap,
        Material material, Matrix4x4 anchor, Camera camera, int layer)
    {
        buffer.Begin(); ActiveCount = configuredCount; VisibleCount = 0;
        Rect expanded = Rect.MinMaxRect(view.xMin-.01f,view.yMin-.01f,view.xMax+.01f,view.yMax+.01f);
        for (int i = 0; i < configuredCount; i++)
        {
            var route = layout.routes[routeIndices[i]];
            Vector2 position = route.Position(time, offsets[i], out Vector2 heading);
            // A small V formation stays attached to the geographic route.
            position += new Vector2(heading.y,-heading.x) * ((i % 3 - 1) * .0007f);
            position = AtmosphereMapLayout.VisibleCopy(position, view, wrap);
            if (!expanded.Contains(position)) continue;
            bool eagle = route.settings.species == "eagle";
            Vector2 size = new Vector2(.0038f,.0034f);
            buffer.Add(position, size, heading, new Rect(eagle ? .25f : 0f,.25f,.25f,.25f),
                visibility, i * 1.79f, size.y * .12f);
            VisibleCount++;
        }
        buffer.Draw(material, anchor, camera, layer, view.size);
    }
    public void Clear() { ActiveCount = VisibleCount = 0; }
    public void Dispose() => buffer.Dispose();
}
