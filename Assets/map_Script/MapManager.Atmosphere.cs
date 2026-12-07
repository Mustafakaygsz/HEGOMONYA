using UnityEngine;

public partial class MapManager
{
    // Retain serialized fields for existing scenes; regional weather and birds are retired.
    [HideInInspector] public bool atmosphereEnabled = false;
    [HideInInspector, Range(.1f, 1f)] public float atmosphereMaxZoom = .65f;
    [HideInInspector, Range(0f, 1f)] public float atmosphereIntensity = .8f;
    MapAtmosphereManager atmosphere;

    void UpdateAtmosphere()
    {
        DisposeAtmosphere();
    }
    void DisposeAtmosphere() { atmosphere?.Dispose(); atmosphere = null; }
}
