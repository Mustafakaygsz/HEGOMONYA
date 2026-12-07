using UnityEngine;

[System.Serializable]
public struct MapZoomTransition
{
    [Range(0f,1f), InspectorName("Geçiş Başlangıcı (Uzak)")]
    public float start;
    [Range(0f,1f), InspectorName("Geçiş Bitişi (Yakın)")]
    public float end;
    public MapZoomTransition(float start,float end) { this.start=start; this.end=end; }
    public float NearVisibility(float distance)
    {
        float far=Mathf.Clamp01(Mathf.Max(start,end)), near=Mathf.Clamp01(Mathf.Min(start,end));
        if(Mathf.Approximately(far,near)) return distance<=near ? 1f : 0f;
        return 1f-Mathf.SmoothStep(0f,1f,Mathf.InverseLerp(near,far,distance));
    }
}

[System.Serializable]
public sealed class MapVisibilitySettings
{
    [InspectorName("Hava ve Kuşlar — Güçlü Opaklık, Yumuşak Geçiş")]
    [Tooltip("Hava grubunun opaklığını atmosfer yoğunluğundan bağımsız tutar. İki grubun arasındaki zoom aralığında hava tam görünür olur.")]
    public bool maximumAtmosphereOpacity=true;
    [InspectorName("Ülke Yazıları ve Ticaret — Sönme")]
    public MapZoomTransition countryLabels=new MapZoomTransition(.367f,.229f);
    // Serialized legacy ranges are retained. The three groups now share two transitions.
    [HideInInspector]
    public MapZoomTransition weatherAppear=new MapZoomTransition(.301f,.224f);
    [HideInInspector]
    public MapZoomTransition weatherDisappear=new MapZoomTransition(.285f,.165f);
    [InspectorName("Dış / Ülke Sınırları — Belirme")]
    public MapZoomTransition outerBorders=new MapZoomTransition(1f,.30f);
    [HideInInspector]
    public MapZoomTransition innerBorders=new MapZoomTransition(.20f,.11f);
    [InspectorName("İç Sınırlar, Askerler ve Binalar — Belirme")]
    public MapZoomTransition troops=new MapZoomTransition(.155f,.15f);
    [HideInInspector]
    public MapZoomTransition buildings=new MapZoomTransition(.155f,.15f);
    [HideInInspector]
    public MapZoomTransition tradeRoutes=new MapZoomTransition(.23f,.13f);

    public MapZoomTransition CountryTransition => Ordered(countryLabels);
    public MapZoomTransition DetailTransition
    {
        get {
            var transition=Ordered(troops);
            // Keep the near group below the country group, including runtime edits
            // and old/reversed serialized ranges. Retain its fade width when possible.
            float start=Mathf.Min(transition.start,CountryTransition.end);
            return new MapZoomTransition(start,Mathf.Max(0f,start-(transition.start-transition.end)));
        }
    }
    static MapZoomTransition Ordered(MapZoomTransition transition)
        => new MapZoomTransition(Mathf.Clamp01(Mathf.Max(transition.start,transition.end)),
            Mathf.Clamp01(Mathf.Min(transition.start,transition.end)));

    public float WeatherVisibility(float distance)
        => Mathf.Clamp01(CountryTransition.NearVisibility(distance)-DetailTransition.NearVisibility(distance));
}

// One camera-distance contract for every map layer. No scene objects or per-frame allocations.
public readonly struct MapZoomPresentation
{
    static readonly MapVisibilitySettings Defaults=new MapVisibilitySettings();
    public readonly float Country, Atmosphere, Borders, InnerBorders, Details, Buildings, TradeRoutes;
    MapZoomPresentation(float country,float atmosphere,float borders,float innerBorders,float details,float buildings,float tradeRoutes)
    { Country=country; Atmosphere=atmosphere; Borders=borders; InnerBorders=innerBorders;
        Details=details; Buildings=buildings; TradeRoutes=tradeRoutes; }
    public static MapZoomPresentation Evaluate(float distance,MapVisibilitySettings settings=null)
    {
        distance=Mathf.Clamp01(distance);
        var s=settings ?? Defaults;
        float country=1f-s.CountryTransition.NearVisibility(distance);
        float details=s.DetailTransition.NearVisibility(distance);
        float atmosphere=Mathf.Clamp01(1f-country-details);
        return new MapZoomPresentation(country,atmosphere,s.outerBorders.NearVisibility(distance),
            details,details,details,country);
    }
    public static float Distance(Camera camera,Transform map)
    {
        if(camera==null || map==null || !camera.orthographic) return 0f;
        float height=map.TransformVector(Vector3.up).magnitude;
        return Mathf.Clamp01(camera.orthographicSize*2f/Mathf.Max(.001f,height*1.05f));
    }
    public static MapZoomPresentation ForCamera(Camera camera,Transform map,MapVisibilitySettings settings=null)
        => Evaluate(Distance(camera,map),settings);
}
