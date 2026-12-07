using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Spatial 16x8 UV chunk grid for viewport-based visual loading/culling.
/// Simulation continues globally; visuals only touch chunks intersecting the active camera view.
/// </summary>
public static class MapViewportChunks
{
    public const int Columns = 16;
    public const int Rows = 8;
    public const int TotalChunks = Columns * Rows;

    public static int ChunkIndexFromUv(float u, float v)
    {
        float wrappedU = Mathf.Repeat(u, 1f);
        float clampedV = Mathf.Clamp01(v);
        int x = Mathf.Clamp(Mathf.FloorToInt(wrappedU * Columns), 0, Columns - 1);
        int y = Mathf.Clamp(Mathf.FloorToInt(clampedV * Rows), 0, Rows - 1);
        return y * Columns + x;
    }

    public static int ChunkIndexFromProvince(ProvinceData province, Texture2D idMap)
    {
        if (province == null) return 0;
        float u = province.cx;
        float v = province.cy;
        if (idMap != null)
        {
            if (u > 1f) u /= Mathf.Max(1, idMap.width);
            if (v > 1f) v /= Mathf.Max(1, idMap.height);
        }
        return ChunkIndexFromUv(u, v);
    }

    public static bool TryComputeVisibleChunks(Camera camera, MapManager map, float uvPaddingX, float uvPaddingY, List<int> results)
    {
        if (results == null) return false;
        results.Clear();
        if (camera == null || map == null || map.mapQuad == null) return false;

        Transform surface = map.mapQuad.transform;
        Plane plane = new Plane(surface.forward, surface.position);
        float minU = float.PositiveInfinity, maxU = float.NegativeInfinity;
        float minV = float.PositiveInfinity, maxV = float.NegativeInfinity;

        for (int i = 0; i < 4; i++)
        {
            Ray ray = camera.ViewportPointToRay(new Vector3(i & 1, (i >> 1) & 1, 0f));
            if (!plane.Raycast(ray, out float distance))
            {
                FillAllChunks(results);
                return true;
            }
            Vector3 local = surface.InverseTransformPoint(ray.GetPoint(distance));
            float u = local.x + 0.5f;
            float v = local.y + 0.5f;
            if (u < minU) minU = u;
            if (u > maxU) maxU = u;
            if (v < minV) minV = v;
            if (v > maxV) maxV = v;
        }

        minU -= Mathf.Max(0f, uvPaddingX);
        maxU += Mathf.Max(0f, uvPaddingX);
        minV -= Mathf.Max(0f, uvPaddingY);
        maxV += Mathf.Max(0f, uvPaddingY);

        int minRow = Mathf.Clamp(Mathf.FloorToInt(minV * Rows), 0, Rows - 1);
        int maxRow = Mathf.Clamp(Mathf.FloorToInt(maxV * Rows), 0, Rows - 1);
        if (maxV < 0f || minV > 1f) return false;

        if (map.horizontalWrapEnabled)
        {
            uint colMask = 0u;
            if (maxU - minU >= 1f)
            {
                colMask = (1u << Columns) - 1u;
            }
            else
            {
                int startCol = Mathf.FloorToInt(minU * Columns);
                int endCol = Mathf.FloorToInt(maxU * Columns);
                for (int c = startCol; c <= endCol; c++)
                {
                    int wrapped = ((c % Columns) + Columns) % Columns;
                    colMask |= 1u << wrapped;
                }
            }

            for (int row = minRow; row <= maxRow; row++)
            {
                int rowOffset = row * Columns;
                for (int col = 0; col < Columns; col++)
                {
                    if ((colMask & (1u << col)) != 0u)
                        results.Add(rowOffset + col);
                }
            }
        }
        else
        {
            if (maxU < 0f || minU > 1f) return false;
            int minCol = Mathf.Clamp(Mathf.FloorToInt(minU * Columns), 0, Columns - 1);
            int maxCol = Mathf.Clamp(Mathf.FloorToInt(maxU * Columns), 0, Columns - 1);
            for (int row = minRow; row <= maxRow; row++)
            {
                int rowOffset = row * Columns;
                for (int col = minCol; col <= maxCol; col++)
                    results.Add(rowOffset + col);
            }
        }

        return results.Count > 0;
    }

    static void FillAllChunks(List<int> results)
    {
        for (int i = 0; i < TotalChunks; i++)
            results.Add(i);
    }
}
