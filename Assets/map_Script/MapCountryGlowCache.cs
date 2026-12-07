using System;
using Unity.Profiling;
using UnityEngine;

// Ownership changes invalidate this map-space mask; camera movement never does.
public sealed class MapCountryGlowCache : IDisposable
{
    public int SourceWidth { get; }
    public int SourceHeight { get; }
    public Texture2D Texture { get; }
    public bool IsReady { get; private set; }
    readonly byte[] pixels;
    readonly Vector2[] offsets = new Vector2[4];
    readonly int width, height;
    int nextRow;
    float radius = -1f;
    bool wrap;
    static readonly ProfilerMarker BakeMarker = new ProfilerMarker("Hegomonya.CountryGlowBake");

    public MapCountryGlowCache(int sourceWidth, int sourceHeight)
    {
        if (sourceWidth < 1 || sourceHeight < 1) throw new ArgumentOutOfRangeException(nameof(sourceWidth));
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        // shortcut: quarter-resolution halos can soften tiny countries; increase resolution if device captures lose rim detail.
        width = Mathf.Min(2048, Mathf.Max(1, (sourceWidth + 3) / 4));
        height = Mathf.Max(1, Mathf.CeilToInt(sourceHeight * (float)width / sourceWidth));
        pixels = new byte[width * height];
        Texture = new Texture2D(width, height, TextureFormat.R8, false, true)
        {
            name = "Country edge glow cache", filterMode = FilterMode.Bilinear,
            wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp
        };
    }

    public void Invalidate() { nextRow = 0; IsReady = false; }

    public void Tick(Color32[] owners, float glowRadius, bool horizontalWrap, double budgetSeconds = .006)
    {
        if (owners == null || owners.Length != SourceWidth * SourceHeight || Texture == null) return;
        if (!Mathf.Approximately(radius, glowRadius) || wrap != horizontalWrap)
        {
            radius = Mathf.Max(0f, glowRadius);
            wrap = horizontalWrap;
            Texture.wrapModeU = wrap ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            for (int pair = 0; pair < 4; pair++)
            {
                float angle = pair * 2.39996323f;
                offsets[pair] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) *
                    (radius * Mathf.Sqrt((pair + .5f) / 4f));
            }
            Invalidate();
        }
        if (IsReady) return;
        using var profile = BakeMarker.Auto();

        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        double ticks = Math.Max(0, budgetSeconds) * System.Diagnostics.Stopwatch.Frequency;
        do
        {
            float y = (nextRow + .5f) * SourceHeight / height;
            for (int x = 0; x < width; x++)
            {
                float sourceX = (x + .5f) * SourceWidth / width;
                byte controller = OwnerAt(owners, sourceX, y);
                float edge = 0f;
                for (int pair = 0; pair < 4; pair++)
                {
                    Vector2 offset = offsets[pair];
                    float weight = (1f - (pair + .5f) / 4f) * .25f;
                    if (OwnerAt(owners, sourceX + offset.x, y + offset.y) != controller) edge += weight;
                    if (OwnerAt(owners, sourceX - offset.x, y - offset.y) != controller) edge += weight;
                }
                edge = Mathf.Clamp01(edge * 2f);
                pixels[nextRow * width + x] = (byte)Mathf.RoundToInt(edge * (2f - edge) * 255f);
            }
            nextRow++;
        } while (nextRow < height && System.Diagnostics.Stopwatch.GetTimestamp() - started < ticks);

        if (nextRow < height) return;
        Texture.LoadRawTextureData(pixels);
        Texture.Apply(false, false);
        IsReady = true;
    }

    byte OwnerAt(Color32[] owners, float x, float y)
    {
        int column = (int)x;
        if (x < column) column--;
        if ((uint)column >= (uint)SourceWidth)
        {
            if (wrap) { column %= SourceWidth; if (column < 0) column += SourceWidth; }
            else column = column < 0 ? 0 : SourceWidth - 1;
        }
        int row = (int)y;
        if ((uint)row >= (uint)SourceHeight) row = row < 0 ? 0 : SourceHeight - 1;
        return owners[row * SourceWidth + column].a;
    }

    public void Dispose()
    {
        IsReady = false;
        if (Texture == null) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(Texture);
        else UnityEngine.Object.DestroyImmediate(Texture);
    }
}
