using System;
using UnityEngine;

// JSON is resolved once. Runtime animation reads cached map coordinates, never province/UI objects.
public sealed class AtmosphereMapLayout
{
    public const int MaxRegions = 32, MaxRoutes = 32;
    public const int MaxClustersPerRegion = 12;
    [Serializable] public sealed class Definition
    {
        public RegionDefinition[] regions;
        public RouteDefinition[] birdRoutes;
    }
    [Serializable] public class References
    {
        public string id;
        public string[] provinceIds;
        public float[] fallbackU, fallbackV;
    }
    [Serializable] public sealed class RegionDefinition : References
    {
        public float width = .055f, height = .04f;
        public float areaMinU = -1f, areaMinV = -1f, areaMaxU = -1f, areaMaxV = -1f;
        public float areaPerCloud = .002f;
        public float travelSeconds = 35f, weatherSeconds = 35f, fadeSeconds = 8f, phaseSeconds;
        public string[] weatherCycle;
    }
    [Serializable] public sealed class RouteDefinition : References
    {
        public string species;
        public int count = 3;
        public float circuitSeconds = 24f, phaseSeconds;
    }
    public sealed class Region
    {
        public RegionDefinition settings;
        public Vector2[] points;
        public Rect Area { get; private set; }
        public int ClusterCount { get; private set; }
        Vector2[] seeds;
        float[] phases;
        Vector2 referenceCenter;
        public void InitializeClusters()
        {
            Vector2 min = points[0], max = points[0]; referenceCenter = Vector2.zero;
            for (int i=0;i<points.Length;i++)
            { min=Vector2.Min(min,points[i]); max=Vector2.Max(max,points[i]); referenceCenter+=points[i]; }
            referenceCenter /= points.Length;
            Area = settings.areaMinU>=0f && settings.areaMaxU>settings.areaMinU && settings.areaMaxV>settings.areaMinV
                ? Rect.MinMaxRect(settings.areaMinU-.5f,settings.areaMinV-.5f,settings.areaMaxU-.5f,settings.areaMaxV-.5f)
                : Rect.MinMaxRect(min.x-.035f,min.y-.04f,max.x+.035f,max.y+.04f);
            ClusterCount = Mathf.Clamp(Mathf.CeilToInt(Area.width*Area.height / Mathf.Max(.0001f,settings.areaPerCloud)),3,MaxClustersPerRegion);
            seeds = new Vector2[ClusterCount]; phases = new float[ClusterCount];
            int columns = Mathf.Clamp(Mathf.CeilToInt(Mathf.Sqrt(ClusterCount*Area.width/Mathf.Max(.001f,Area.height))),1,ClusterCount);
            int rows = Mathf.CeilToInt((float)ClusterCount/columns);
            for (int i=0;i<ClusterCount;i++)
            {
                float jitter = Mathf.Sin(i*12.9898f+points[0].x*78.233f);
                seeds[i] = new Vector2((i%columns+.5f+jitter*.17f)/columns*Area.width,
                    (i/columns+.5f-jitter*.17f)/rows*Area.height);
                phases[i] = i*17.31f;
            }
        }
        public Vector2 ClusterCenter(int index,float time)
        {
            Vector2 drift = Center(time+phases[index])-referenceCenter;
            drift.x = WrappedDelta(drift.x);
            return new Vector2(Area.xMin+Mathf.Repeat(seeds[index].x+drift.x,Area.width),
                Area.yMin+Mathf.Repeat(seeds[index].y+drift.y,Area.height));
        }
        public void SampleCluster(int index,float time,out Vector2 center,out int kind,out float strength)
        {
            center = ClusterCenter(index,time); Weather(time+phases[index],out kind,out strength);
            // Fade at area edges before wrapping, rather than teleporting a visible cloud.
            float x = Mathf.Min(center.x-Area.xMin,Area.xMax-center.x)/Mathf.Max(.001f,settings.width*.625f);
            float y = Mathf.Min(center.y-Area.yMin,Area.yMax-center.y)/Mathf.Max(.001f,settings.height*.515f);
            strength *= Mathf.SmoothStep(0f,1f,Mathf.Clamp01(Mathf.Min(x,y)));
        }
        public Vector2 Center(float time)
        {
            if (points.Length == 1) return points[0];
            float travel = Mathf.Max(8f, settings.travelSeconds), timeOnRoute = Mathf.Max(0f, time + settings.phaseSeconds);
            int step = Mathf.FloorToInt(timeOnRoute / travel) % points.Length;
            Vector2 a = points[step], b = points[(step + 1) % points.Length];
            Vector2 previous = points[(step + points.Length - 1) % points.Length], next = points[(step + 2) % points.Length];
            b.x = a.x + WrappedDelta(b.x - a.x);
            previous.x = a.x + WrappedDelta(previous.x - a.x); next.x = b.x + WrappedDelta(next.x - b.x);
            float t = timeOnRoute % travel / travel;
            // Continuous closed spline: no stationary dwell or camera-triggered teleport.
            return .5f * (2f * a + (-previous+b)*t + (2f*previous-5f*a+4f*b-next)*t*t
                + (-previous+3f*a-3f*b+next)*t*t*t);
        }
        public void Weather(float time, out int kind, out float strength)
        {
            string[] cycle = settings.weatherCycle;
            float period = Mathf.Max(10f, settings.weatherSeconds), t = Mathf.Max(0f, time + settings.phaseSeconds);
            int step = Mathf.FloorToInt(t / period);
            string name = cycle != null && cycle.Length > 0 ? cycle[step % cycle.Length] : "cloud";
            kind = name == "rain" ? 0 : name == "snow" ? 1 : name == "dust" ? 2 : name == "clear" ? -1 : 4;
            float phase = t % period;
            float fade = Mathf.Clamp(settings.fadeSeconds, 1f, period * .45f);
            // Consecutive identical weather is one continuous event, not an artificial fade-out/fade-in.
            float entry = cycle != null && cycle.Length > 0 && cycle[(step+cycle.Length-1)%cycle.Length]==name ? 1f : phase/fade;
            float exit = cycle != null && cycle.Length > 0 && cycle[(step+1)%cycle.Length]==name ? 1f : (period-phase)/fade;
            strength = kind < 0 ? 0f : Mathf.SmoothStep(0f, 1f, Mathf.Min(1f,Mathf.Min(entry,exit)));
        }
    }
    public sealed class Route
    {
        public RouteDefinition settings;
        public Vector2[] points;
        public const int CurveSamples = 48;
        public float[] cumulativeLengths;
        public float length;
        public Vector2 Curve(float phase, out Vector2 heading)
        {
            Vector2 a = points[0], b = points[1]; b.x = a.x + WrappedDelta(b.x-a.x);
            Vector2 along = (b-a)*.5f, across = new Vector2(along.y,-along.x)*.24f;
            float angle = phase * Mathf.PI * 2f, sin = Mathf.Sin(angle), cos = Mathf.Cos(angle);
            heading = (along*sin + across*cos).normalized;
            return (a+b)*.5f - along*cos + across*sin;
        }
        public Vector2 Position(float time, float offset, out Vector2 heading)
        {
            float distance = Mathf.Repeat((time + settings.phaseSeconds) / Mathf.Max(8f, settings.circuitSeconds) + offset, 1f) * length;
            int low = 0, high = CurveSamples;
            while (high-low > 1)
            { int middle = (low+high)/2; if (cumulativeLengths[middle] <= distance) low = middle; else high = middle; }
            float fraction = (distance-cumulativeLengths[low]) / Mathf.Max(.000001f,cumulativeLengths[high]-cumulativeLengths[low]);
            return Curve((low+fraction)/CurveSamples, out heading);
        }
    }
    public readonly Region[] regions;
    public readonly Route[] routes;
    public readonly int FallbackReferences;

    public AtmosphereMapLayout(MapManager owner)
    {
        TextAsset json = Resources.Load<TextAsset>("Atmosphere/Regions");
        Definition definition = null;
        try { if (json != null) definition = JsonUtility.FromJson<Definition>(json.text); }
        catch (Exception e) { Debug.LogWarning("[Atmosphere] Invalid Regions.json: " + e.Message); }
        var regionList = new System.Collections.Generic.List<Region>(MaxRegions);
        var routeList = new System.Collections.Generic.List<Route>(MaxRoutes);
        int fallbacks = 0;
        if (definition != null && definition.regions != null)
            foreach (RegionDefinition source in definition.regions)
            {
                if (source == null || regionList.Count >= MaxRegions) continue;
                Vector2[] points = Resolve(owner, source, ref fallbacks);
                if (points.Length > 0)
                {
                    var region = new Region { settings = source, points = points };
                    region.InitializeClusters(); regionList.Add(region);
                }
            }
        if (definition != null && definition.birdRoutes != null)
            foreach (RouteDefinition source in definition.birdRoutes)
            {
                if (source == null || routeList.Count >= MaxRoutes) continue;
                Vector2[] points = Resolve(owner, source, ref fallbacks);
                if (points.Length != 2 || Vector2.Distance(points[0],points[1]) < .001f) continue;
                var route = new Route { settings = source, points = points, cumulativeLengths = new float[Route.CurveSamples+1] };
                Vector2 previous = route.Curve(0f,out _);
                for (int i = 1; i <= Route.CurveSamples; i++)
                {
                    Vector2 point = route.Curve((float)i/Route.CurveSamples,out _);
                    route.length += Vector2.Distance(previous,point);
                    route.cumulativeLengths[i] = route.length; previous = point;
                }
                routeList.Add(route);
            }
        regions = regionList.ToArray(); routes = routeList.ToArray(); FallbackReferences = fallbacks;
        if (json == null) Debug.LogWarning("[Atmosphere] Regions.json is missing; regional atmosphere disabled.");
        if (fallbacks > 0) Debug.LogWarning("[Atmosphere] " + fallbacks + " missing province references use saved map UV coordinates.");
    }
    static Vector2[] Resolve(MapManager owner, References source, ref int fallbacks)
    {
        var points = new System.Collections.Generic.List<Vector2>();
        if (source.provinceIds == null) return points.ToArray();
        for (int i = 0; i < Mathf.Min(16, source.provinceIds.Length); i++)
        {
            ProvinceData province = owner != null && !string.IsNullOrEmpty(source.provinceIds[i]) ? owner.GetProvince(source.provinceIds[i]) : null;
            if (province != null) points.Add(new Vector2(province.cx - .5f, province.cy - .5f));
            else if (source.fallbackU != null && source.fallbackV != null && i < source.fallbackU.Length && i < source.fallbackV.Length)
            { points.Add(new Vector2(Mathf.Clamp01(source.fallbackU[i]) - .5f, Mathf.Clamp01(source.fallbackV[i]) - .5f)); fallbacks++; }
        }
        return points.ToArray();
    }
    public static float WrappedDelta(float delta) => Mathf.Repeat(delta + .5f, 1f) - .5f;
    public static Vector2 VisibleCopy(Vector2 point, Rect view, bool wrap)
    {
        if (wrap) point.x += Mathf.Round(view.center.x - point.x);
        return point;
    }
}
