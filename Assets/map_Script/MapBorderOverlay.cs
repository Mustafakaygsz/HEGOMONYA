using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Owned by MapManager. All wrap tiles share the baked meshes and one material.
public sealed class MapBorderOverlay
{
    private readonly List<GameObject> roots = new List<GameObject>();
    private readonly Material material;
    private readonly BakedMapBorders data;

    public static MapBorderOverlay Create(Texture2D source)
    {
        if (source == null) return null;
        var data = Resources.Load<BakedMapBorders>("Data/MapV2/vector_borders");
        var shader = Resources.Load<Shader>("MapVectorBorders");
        if (data == null || data.source != source || data.width != source.width ||
            data.height != source.height || data.meshes == null || data.meshes.Length == 0 || shader == null)
        {
            Debug.LogWarning("Vector border bake missing or incompatible; using raster borders. Tools/Hegemonya/Bake Vector Borders rebuilds it.");
            return null;
        }
        foreach (var mesh in data.meshes)
            if (mesh == null) return null;
        return new MapBorderOverlay(data, shader);
    }

    private MapBorderOverlay(BakedMapBorders data, Shader shader)
    {
        this.data = data;
        material = new Material(shader) { name = "Map Vector Borders (Runtime)" };
    }

    public void Attach(MeshRenderer map)
    {
        var root = new GameObject("Baked Vector Borders");
        root.layer = map.gameObject.layer;
        root.transform.SetParent(map.transform, false);
        roots.Add(root);
        foreach (var mesh in data.meshes)
        {
            var go = new GameObject(mesh.name);
            go.layer = map.gameObject.layer;
            go.transform.SetParent(root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.sortingLayerID = map.sortingLayerID;
            renderer.sortingOrder = map.sortingOrder;
        }
    }

    public void Sync(Material map, bool visible)
    {
        material.CopyPropertiesFromMaterial(map);
        foreach (var root in roots)
            if (root != null && root.activeSelf != visible) root.SetActive(visible);
    }

    public void Dispose()
    {
        foreach (var root in roots) if (root != null) Object.Destroy(root);
        Object.Destroy(material);
    }
}
