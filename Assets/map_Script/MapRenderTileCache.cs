using System;
using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

// Bounded texture cache on the existing map surface; no renderers or hierarchy changes.
public sealed class MapRenderTileCache : IDisposable
{
    public int Level { get; private set; }
    public int ResidentCount { get; private set; }
    public int BakesLastTick { get; private set; }
    public int Evictions { get; private set; }
    public bool IsSupported => atlas != null && bake != null;
    readonly RenderTexture atlas, staging;
    readonly Texture2D pageTable;
    readonly Material bake;
    readonly Color32[] entries = new Color32[MapRenderTileLayout.PageCount];
    readonly int[] slotPages = new int[MapRenderTileLayout.Capacity];
    readonly int[] lastUsed = new int[MapRenderTileLayout.Capacity];
    readonly bool[] protectedPages = new bool[MapRenderTileLayout.PageCount];
    readonly List<int> visible = new List<int>(128), nearby = new List<int>(128);
    readonly Rect[] pageBounds = new Rect[MapRenderTileLayout.PageCount];
    readonly int[] pageLevels = new int[MapRenderTileLayout.PageCount];
    bool tableDirty;
    bool sourceDetail;
    int tick;
    static readonly ProfilerMarker BakeMarker = new ProfilerMarker("Hegomonya.MapTileBake");
    static readonly int EnabledId = Shader.PropertyToID("_MapTileCacheEnabled");
    static readonly int DetailId = Shader.PropertyToID("_MapVisualDetail");
    static readonly int AtlasId = Shader.PropertyToID("_MapTileAtlas");
    static readonly int PagesId = Shader.PropertyToID("_MapTilePages");
    static readonly int GridId = Shader.PropertyToID("_MapTileGrid");
    static readonly int RectId = Shader.PropertyToID("_MapTileBakeRect");

    public MapRenderTileCache()
    {
        for (int i = 0; i < slotPages.Length; i++) slotPages[i] = -1;
        for (int level = 0; level <= MapRenderTileLayout.MaxLevel; level++)
            for (int y = 0; y < MapRenderTileLayout.Rows(level); y++)
                for (int x = 0; x < MapRenderTileLayout.Columns(level); x++)
                {
                    int page = MapRenderTileLayout.Page(level, x, y);
                    pageBounds[page] = MapRenderTileLayout.Bounds(level, x, y);
                    pageLevels[page] = level;
                }
        if (SystemInfo.maxTextureSize < MapRenderTileLayout.AtlasWidth ||
            (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) == 0 ||
            !SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGB32)) return;
        Shader shader = Resources.Load<Shader>("MapTileBake");
        if (shader == null || !shader.isSupported) return;
        bake = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        atlas = MakeTarget(MapRenderTileLayout.AtlasWidth, MapRenderTileLayout.AtlasHeight, "Map tile atlas (32 MiB)");
        staging = MakeTarget(MapRenderTileLayout.SlotSize, MapRenderTileLayout.SlotSize, "Map tile staging");
        pageTable = new Texture2D(MapRenderTileLayout.PageWidth, MapRenderTileLayout.PageHeight, TextureFormat.RGBA32, false, true)
            { name = "Map tile residency", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
        InvalidateAll();
    }

    static RenderTexture MakeTarget(int width, int height, string name)
    {
        var target = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
            { name = name, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, useMipMap = false };
        if (target.Create()) return target;
        Destroy(target); return null;
    }

    public void InvalidateAll()
    {
        Array.Clear(entries, 0, entries.Length);
        for (int i = 0; i < slotPages.Length; i++) slotPages[i] = -1;
        ResidentCount = 0; tableDirty = true;
    }

    public void Invalidate(Rect changed, bool wrap)
    {
        for (int slot = 0; slot < slotPages.Length; slot++)
        {
            int page = slotPages[slot];
            if (page < 0 || !MapRenderTileLayout.Intersects(pageBounds[page], changed, wrap)) continue;
            entries[page] = default; slotPages[slot] = -1; ResidentCount--; tableDirty = true;
        }
    }

    public void Bind(Material target, bool enabled)
    {
        if (target == null || !target.HasProperty(EnabledId)) return;
        UploadTable();
        target.SetFloat(EnabledId, enabled && IsSupported ? 1 : 0);
        if (!IsSupported) return;
        target.SetTexture(AtlasId, atlas); target.SetTexture(PagesId, pageTable);
        target.SetVector(GridId, new Vector4(MapRenderTileLayout.Columns(Level), MapRenderTileLayout.Rows(Level), MapRenderTileLayout.RowOffset(Level), 0));
    }

    public void Tick(Material source, int mapMode, Rect view, float projectedWidth, bool wrap)
    {
        BakesLastTick = 0;
        if (!IsSupported || staging == null || source == null || mapMode < 0 || mapMode > 6) { Bind(source, false); return; }
        if (!atlas.IsCreated() || !staging.IsCreated())
        {
            InvalidateAll();
            if (!atlas.IsCreated() && !atlas.Create() || !staging.IsCreated() && !staging.Create()) { Bind(source, false); return; }
        }
        Level = MapRenderTileLayout.ChooseLevel(projectedWidth, Level);
        // At extreme close zoom keep source-resolution contours/colour instead of magnifying cached pixels.
        float closeThreshold = MapRenderTileLayout.Columns(MapRenderTileLayout.MaxLevel) * MapRenderTileLayout.Interior;
        sourceDetail = projectedWidth > closeThreshold * (sourceDetail ? 1.15f : 1.35f);
        if (sourceDetail)
        { source.SetFloat(DetailId, 2); Bind(source, false); return; }
        MapRenderTileLayout.Collect(view, Level, wrap, 0, visible);
        while (visible.Count > MapRenderTileLayout.Capacity * 2 && Level > 0)
        { Level--; MapRenderTileLayout.Collect(view, Level, wrap, 0, visible); }
        source.SetFloat(DetailId, Mathf.Min(Level, 2));
        MapRenderTileLayout.Collect(view, Level, wrap, 1, nearby);
        Array.Clear(protectedPages, 0, protectedPages.Length);
        tick++;
        foreach (int page in visible)
        {
            protectedPages[page] = true;
            int slot = FindSlot(page); if (slot >= 0) lastUsed[slot] = tick;
        }
        int prefetchRoom = Mathf.Max(0, MapRenderTileLayout.Capacity - visible.Count);
        for (int i = 0; i < nearby.Count;)
        {
            int page = nearby[i];
            if (protectedPages[page] || prefetchRoom == 0) { nearby.RemoveAt(i); continue; }
            protectedPages[page] = true; prefetchRoom--; i++;
            int slot = FindSlot(page); if (slot >= 0) lastUsed[slot] = tick;
        }
        // Submit at most one 512x512 bake per frame: a CPU stopwatch cannot bound queued GPU time.
        int next = FindMissing(visible);
        if (next < 0) next = FindMissing(nearby);
        if (next >= 0)
        {
            int slot = FindVictim();
            if (slot >= 0) Bake(source, mapMode, next, slot);
        }
        Bind(source, visible.Count > 0);
    }

    int FindSlot(int page)
    {
        Color32 entry = entries[page];
        return entry.b == 0 ? -1 : entry.g * MapRenderTileLayout.AtlasColumns + entry.r;
    }

    int FindMissing(List<int> pages)
    {
        // Start in the middle of the viewport before filling its edges.
        for (int d = 0; d < pages.Count; d++)
        {
            int index = (pages.Count / 2 + (d % 2 == 0 ? d / 2 : -(d + 1) / 2) + pages.Count) % pages.Count;
            if (FindSlot(pages[index]) < 0) return pages[index];
        }
        return -1;
    }

    int FindVictim()
    {
        int victim = -1;
        for (int i = 0; i < slotPages.Length; i++)
        {
            if (slotPages[i] < 0) return i;
            if (!protectedPages[slotPages[i]] && (victim < 0 || lastUsed[i] < lastUsed[victim])) victim = i;
        }
        return victim;
    }

    void Bake(Material source, int mode, int page, int slot)
    {
        using var profile = BakeMarker.Auto();
        bake.CopyPropertiesFromMaterial(source);
        bake.SetFloat(DetailId, Mathf.Min(pageLevels[page], 2));
        // The owner invalidates resident tiles when a refreshed glow mask becomes ready.
        Rect area = pageBounds[page];
        float gx = area.width * MapRenderTileLayout.Gutter / MapRenderTileLayout.Interior;
        float gy = area.height * MapRenderTileLayout.Gutter / MapRenderTileLayout.Interior;
        bake.SetVector(RectId, new Vector4(area.x - gx, area.y - gy, area.width + 2 * gx, area.height + 2 * gy));
        RenderTexture previous = RenderTexture.active;
        try
        {
            Graphics.Blit(Texture2D.whiteTexture, staging, bake, mode);
            Graphics.CopyTexture(staging, 0, 0, 0, 0, staging.width, staging.height, atlas, 0, 0,
                slot % MapRenderTileLayout.AtlasColumns * MapRenderTileLayout.SlotSize,
                slot / MapRenderTileLayout.AtlasColumns * MapRenderTileLayout.SlotSize);
        }
        finally { RenderTexture.active = previous; }
        int old = slotPages[slot];
        if (old >= 0) { entries[old] = default; Evictions++; }
        else ResidentCount++;
        slotPages[slot] = page; lastUsed[slot] = tick;
        entries[page] = new Color32((byte)(slot % MapRenderTileLayout.AtlasColumns), (byte)(slot / MapRenderTileLayout.AtlasColumns), 255, 255);
        tableDirty = true; BakesLastTick = 1;
    }

    void UploadTable()
    {
        if (!tableDirty || pageTable == null) return;
        pageTable.SetPixels32(entries); pageTable.Apply(false); tableDirty = false;
    }

    static void Destroy(UnityEngine.Object value)
    {
        if (value == null) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(value); else UnityEngine.Object.DestroyImmediate(value);
    }

    public void Dispose()
    {
        if (atlas != null) atlas.Release(); if (staging != null) staging.Release();
        Destroy(atlas); Destroy(staging); Destroy(pageTable); Destroy(bake);
    }
}
