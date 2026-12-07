using System;
using UnityEngine;

// Cosmetic state follows map time. Camera affects visibility only, never geography or motion.
public sealed class MapAtmosphereManager : IDisposable
{
    public static MapAtmosphereManager Instance { get; private set; }
    public readonly WeatherParticleController Weather;
    public readonly FlockController Flock;
    public readonly AtmosphereMapLayout Layout;
    readonly MapManager owner;
    readonly Camera camera;
    readonly MeshRenderer map;
    readonly Material weatherMaterial, birdMaterial;
    readonly Texture2D coastFade;
    static readonly int MapMatrixId = Shader.PropertyToID("_AtmosphereWorldToMap");
    static readonly int WrapId = Shader.PropertyToID("_AtmosphereWrap");
    static readonly int TimeId = Shader.PropertyToID("_AtmosphereTime");
    static readonly int LandMapId = Shader.PropertyToID("_AtmosphereLandMap");
    static readonly int LakeMaskId = Shader.PropertyToID("_AtmosphereLakeMask");
    static readonly int LandClipId = Shader.PropertyToID("_AtmosphereLandClip");
    float zoomRatio, visibility, elapsed;
    bool disposed;
    public bool IsReady => weatherMaterial != null && birdMaterial != null;
    public float Visibility => visibility;
    public float Elapsed => elapsed;
    public Vector3 AnchorPosition { get; private set; }
    public Vector2 ViewSize { get; private set; }
    public Rect ViewRect { get; private set; }

    public MapAtmosphereManager(MapManager owner, Camera camera, MeshRenderer map)
    {
        this.owner = owner; this.camera = camera; this.map = map;
        Layout = new AtmosphereMapLayout(owner);
        Weather = new WeatherParticleController(Layout);
        Flock = new FlockController(Layout);
        var weather = Resources.Load<Material>("Atmosphere/WeatherParticles");
        var birds = Resources.Load<Material>("Atmosphere/BirdFlock");
        if (weather != null) weatherMaterial = new Material(weather) { hideFlags = HideFlags.HideAndDontSave };
        if (birds != null) birdMaterial = new Material(birds) { hideFlags = HideFlags.HideAndDontSave };
        // Transparent weather must composite over the flock, independent of camera distance.
        if (weatherMaterial != null && birdMaterial != null)
            birdMaterial.renderQueue = weatherMaterial.renderQueue - 1;
        if (weatherMaterial != null) {
            Material source = map != null ? map.sharedMaterial : null;
            Texture land = source != null && source.HasProperty("_PaintTex") ? source.GetTexture("_PaintTex") : null;
            if (land is Texture2D landPixels && landPixels.isReadable) {
                weatherMaterial.SetTexture(LandMapId,land);
                Texture2D lakes = source.HasProperty("_LakeMask") ? source.GetTexture("_LakeMask") as Texture2D : null;
                if (lakes != null) weatherMaterial.SetTexture(LakeMaskId,lakes);
                Vector3 scale=map.transform.lossyScale;
                coastFade=CreateCoastFade(landPixels,lakes,Mathf.Abs(scale.x)/Mathf.Max(.001f,Mathf.Abs(scale.y)));
                weatherMaterial.SetTexture("_AtmosphereCoastFade",coastFade);
                weatherMaterial.SetFloat(LandClipId,1f);
            }
        }
        Instance = this;
        if (!IsReady) Debug.LogWarning("[Atmosphere] Atlas materials are missing; atmosphere rendering is disabled.");
    }
    // Small distance field built once. It permits a short coastal spill without clipping cloud edges.
    public static Texture2D CreateCoastFade(Texture2D land,Texture2D lakes,float mapAspect)
    {
        const int width=256,height=128;
        const float spill=.016f;
        if (land==null || !land.isReadable) return null;
        bool sampleLakes=lakes!=null && lakes.isReadable;
        var distances=new float[width*height];
        float dx=Mathf.Max(.25f,mapAspect)/width,dy=1f/height,diagonal=Mathf.Sqrt(dx*dx+dy*dy);
        for(int y=0;y<height;y++)
            for(int x=0;x<width;x++)
            {
                float u=(x+.5f)/width,v=(y+.5f)/height;
                Color32 p=land.GetPixel(Mathf.Min(land.width-1,(int)(u*land.width)),Mathf.Min(land.height-1,(int)(v*land.height)));
                bool onLand=p.a>0 && !(p.r==8 && p.g==14 && p.b==28);
                if (onLand && sampleLakes) {
                    Color lake=lakes.GetPixel(Mathf.Min(lakes.width-1,(int)(u*lakes.width)),Mathf.Min(lakes.height-1,(int)(v*lakes.height)));
                    onLand=!(lake.g>=.5f && lake.r<=.1f && lake.b<=.1f);
                }
                distances[y*width+x]=onLand ? 0f : spill*2f;
            }
        // Two chamfer sweeps bound all startup work to this fixed grid, independent of map pixel count.
        for(int pass=0;pass<2;pass++)
            for(int row=0;row<height;row++)
                for(int column=0;column<width;column++)
                {
                    int step=pass==0 ? 1 : -1;
                    int x=pass==0 ? column : width-1-column,y=pass==0 ? row : height-1-row;
                    int index=y*width+x,neighbor=(x-step+width)%width;
                    float distance=Mathf.Min(distances[index],distances[y*width+neighbor]+dx);
                    int previousY=y-step;
                    if(previousY>=0 && previousY<height) {
                        distance=Mathf.Min(distance,distances[previousY*width+x]+dy);
                        distance=Mathf.Min(distance,distances[previousY*width+neighbor]+diagonal);
                        distance=Mathf.Min(distance,distances[previousY*width+(x+step+width)%width]+diagonal);
                    }
                    distances[index]=distance;
                }
        var pixels=new byte[distances.Length];
        for(int i=0;i<pixels.Length;i++)
            pixels[i]=(byte)Mathf.RoundToInt(255f*(1f-Mathf.SmoothStep(0f,1f,Mathf.Clamp01(distances[i]/spill))));
        var texture=new Texture2D(width,height,TextureFormat.R8,false,true) {
            name="Atmosphere soft coast",hideFlags=HideFlags.HideAndDontSave,
            filterMode=FilterMode.Bilinear,wrapModeU=TextureWrapMode.Repeat,wrapModeV=TextureWrapMode.Clamp
        };
        texture.LoadRawTextureData(pixels); texture.Apply(false,true);
        return texture;
    }
    public void SetZoomRatio(float value) => zoomRatio = Mathf.Clamp01(value);
    public static float LatitudeFromMapLocalY(float localY) => Mathf.Clamp(localY * 180f, -90f, 90f);

    public void Tick(float dt, bool enabled, float maxZoom, float intensity, bool render = true)
    {
        if (disposed || !IsReady || owner == null || camera == null || map == null) return;
        dt = Mathf.Clamp(dt, 0f, .1f);
        if (!enabled || owner.CurrentMapMode != MapMode.Political || !camera.isActiveAndEnabled || !map.enabled || !map.gameObject.activeInHierarchy)
        { Suspend(); return; }
        elapsed += dt; // Hidden regions also advance; panning/zooming never restarts their cycles.
        // Distance crossfades are shared with country labels and borders; legacy maxZoom stays serialized.
        float zoomVisibility=MapZoomPresentation.Evaluate(zoomRatio,owner.VisibilitySettings).Atmosphere;
        bool maximumOpacity=owner.VisibilitySettings!=null && owner.VisibilitySettings.maximumAtmosphereOpacity;
        float target = zoomVisibility*(maximumOpacity ? 1f : Mathf.Clamp01(intensity))
            * owner.StartupPresentationAlpha;
        // Shared spatial fades must also apply immediately when a wheel step skips
        // the weather window; a separate temporal fade would break the handoff.
        visibility = target;
        if (visibility <= .001f && target <= .001f) { Weather.Clear(); Flock.Clear(); return; }
        Plane plane = new Plane(map.transform.forward, map.transform.position);
        if (!Intersect(plane, Vector2.zero, out Vector3 bottom)
            || !Intersect(plane, Vector2.one, out Vector3 top)) { Suspend(); return; }
        Vector3 a = map.transform.InverseTransformPoint(bottom), b = map.transform.InverseTransformPoint(top);
        ViewRect = Rect.MinMaxRect(Mathf.Min(a.x,b.x), Mathf.Min(a.y,b.y), Mathf.Max(a.x,b.x), Mathf.Max(a.y,b.y));
        ViewSize = ViewRect.size;
        float side = Mathf.Sign(Vector3.Dot(camera.transform.position - map.transform.position, map.transform.forward));
        AnchorPosition = map.transform.position + map.transform.forward * (side * .005f);
        Matrix4x4 anchor = map.transform.localToWorldMatrix;
        anchor.SetColumn(3, new Vector4(AnchorPosition.x, AnchorPosition.y, AnchorPosition.z, 1f));
        Configure(weatherMaterial); Configure(birdMaterial);
        Weather.Tick(elapsed, visibility, ViewRect, owner.horizontalWrapEnabled, render ? weatherMaterial : null, anchor, camera, map.gameObject.layer);
        Flock.Tick(elapsed, visibility, ViewRect, owner.horizontalWrapEnabled, render ? birdMaterial : null, anchor, camera, map.gameObject.layer);
    }
    bool Intersect(Plane plane, Vector2 uv, out Vector3 position)
    {
        Ray ray = camera.ViewportPointToRay(new Vector3(uv.x, uv.y));
        bool hit = plane.Raycast(ray, out float distance);
        position = hit ? ray.GetPoint(distance) : Vector3.zero;
        return hit;
    }
    void Configure(Material material)
    {
        material.SetMatrix(MapMatrixId, map.transform.worldToLocalMatrix);
        material.SetFloat(WrapId, owner.horizontalWrapEnabled ? 1f : 0f);
        material.SetFloat(TimeId, elapsed);
    }
    public void Suspend() { Weather.Clear(); Flock.Clear(); visibility = 0f; }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Weather.Dispose(); Flock.Dispose();
        DestroyMaterial(weatherMaterial); DestroyMaterial(birdMaterial);
        if(coastFade!=null) {
            if(Application.isPlaying) UnityEngine.Object.Destroy(coastFade);
            else UnityEngine.Object.DestroyImmediate(coastFade);
        }
        if (ReferenceEquals(Instance, this)) Instance = null;
    }
    static void DestroyMaterial(Material material)
    {
        if (material == null) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(material);
        else UnityEngine.Object.DestroyImmediate(material);
    }
}
