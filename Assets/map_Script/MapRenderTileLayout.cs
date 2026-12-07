using System.Collections.Generic;
using UnityEngine;

// Map-space pages, independent of scene objects and of the gameplay ID texture.
public static class MapRenderTileLayout
{
    public const int MaxLevel = 5;
    public const int PageWidth = 4 << MaxLevel, PageHeight = (2 << (MaxLevel + 1)) - 2, PageCount = PageWidth * PageHeight;
    public const int SlotSize = 512, Gutter = 2, Interior = SlotSize - Gutter * 2;
    public const int AtlasColumns = 8, AtlasRows = 4, Capacity = AtlasColumns * AtlasRows;
    public const int AtlasWidth = SlotSize * AtlasColumns, AtlasHeight = SlotSize * AtlasRows;
    public const long TextureBytes = (long)AtlasWidth * AtlasHeight * 4 + SlotSize * SlotSize * 4 + PageCount * 4;

    public static int Columns(int level) => 4 << Mathf.Clamp(level, 0, MaxLevel);
    public static int Rows(int level) => 2 << Mathf.Clamp(level, 0, MaxLevel);
    public static int RowOffset(int level) => Rows(level) - 2;
    public static int Page(int level, int x, int y) => (RowOffset(level) + y) * PageWidth + x;
    public static Rect Bounds(int level, int x, int y)
        => new Rect((float)x / Columns(level), (float)y / Rows(level), 1f / Columns(level), 1f / Rows(level));

    public static int ChooseLevel(float projectedMapWidth, int previous)
    {
        // Separate enter/leave thresholds prevent repeated rebuilds near a zoom boundary.
        int level = Mathf.Clamp(previous, 0, MaxLevel);
        while (level < MaxLevel && projectedMapWidth > Columns(level) * Interior * 1.4f) level++;
        while (level > 0 && projectedMapWidth < Columns(level - 1) * Interior * 1.1f) level--;
        return level;
    }

    public static void Collect(Rect view, int level, bool wrap, int ring, List<int> pages)
    {
        pages.Clear();
        if (view.yMax < 0 || view.yMin > 1 || (!wrap && (view.xMax < 0 || view.xMin > 1))) return;
        int columns = Columns(level), rows = Rows(level);
        int y0 = Mathf.Max(0, Mathf.FloorToInt(view.yMin * rows) - ring);
        int y1 = Mathf.Min(rows - 1, Mathf.FloorToInt(view.yMax * rows) + ring);
        int x0 = Mathf.FloorToInt(view.xMin * columns) - ring;
        int x1 = Mathf.FloorToInt(view.xMax * columns) + ring;
        if (!wrap) { x0 = Mathf.Max(0, x0); x1 = Mathf.Min(columns - 1, x1); }
        if (x1 - x0 >= columns) x1 = x0 + columns - 1;
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                pages.Add(Page(level, ((x % columns) + columns) % columns, y));
    }

    public static bool Intersects(Rect tile, Rect changed, bool wrap)
    {
        if (tile.Overlaps(changed)) return true;
        if (!wrap) return false;
        changed.x += 1; if (tile.Overlaps(changed)) return true;
        changed.x -= 2; return tile.Overlaps(changed);
    }
}
