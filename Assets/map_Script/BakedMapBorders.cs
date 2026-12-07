using UnityEngine;

// Geometry is produced in the Editor; players only upload serialized meshes.
[PreferBinarySerialization]
public sealed class BakedMapBorders : ScriptableObject
{
    public Texture2D source;
    public string sourceContentHash;
    public int width;
    public int height;
    public float tolerance;
    public int rawEdges;
    public int segments;
    public Mesh[] meshes;
}
