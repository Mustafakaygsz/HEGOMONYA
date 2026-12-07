using System;
using UnityEditor;
using UnityEngine;

public static class MapBorderBakeShortcut
{
    private static bool baking;

    [MenuItem("Tools/Hegemonya/Save Active Map Borders _F8")]
    public static void SaveActiveMapBorders()
    {
        if (baking || EditorApplication.isCompiling) return;
        baking = true;
        try
        {
            var map = MapManager.Instance != null ? MapManager.Instance : UnityEngine.Object.FindObjectOfType<MapManager>();
            var source = map != null ? map.idMap : AssetDatabase.LoadAssetAtPath<Texture2D>(MapBorderBaker.SourcePath);
            if (map != null) ValidateMapSurface(map.mapQuad);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            // Zero tolerance removes only collinear points; every pixel corner stays in place.
            var data = MapBorderBaker.Bake(source, MapBorderBaker.OutputPath, 0f, true);
            Debug.Log($"[Map Borders F8] Saved {AssetDatabase.GetAssetPath(source)} ({data.width}x{data.height}), " +
                $"{data.rawEdges:N0} edges -> {data.segments:N0} exact segments, {data.meshes.Length} meshes " +
                $"in {timer.Elapsed.TotalSeconds:F2}s. Output: {MapBorderBaker.OutputPath}", data);
        }
        catch (OperationCanceledException)
        {
            Debug.Log("[Map Borders F8] Cancelled; previous saved borders were preserved.");
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
        }
        finally
        {
            baking = false;
        }
    }

    private static void ValidateMapSurface(MeshRenderer renderer)
    {
        var filter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
        var mesh = filter != null ? filter.sharedMesh : null;
        if (mesh == null) throw new InvalidOperationException("Active map needs a mesh to verify border alignment.");
        var vertices = mesh.vertices;
        var uv = mesh.uv;
        if (vertices.Length == 0 || uv.Length != vertices.Length)
            throw new InvalidOperationException("Active map mesh has no matching UV coordinates.");
        for (int i = 0; i < vertices.Length; i++)
            if (Mathf.Abs(vertices[i].x + .5f - uv[i].x) > .00001f ||
                Mathf.Abs(vertices[i].y + .5f - uv[i].y) > .00001f || Mathf.Abs(vertices[i].z) > .00001f)
                throw new InvalidOperationException("Map mesh UVs differ from the border coordinate system; nothing was saved.");
    }
}
