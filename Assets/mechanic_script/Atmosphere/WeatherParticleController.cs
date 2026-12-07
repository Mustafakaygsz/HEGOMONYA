using System;
using UnityEngine;

// Area-sized cloud populations, culled before drawing; fixed mesh/candidate budgets on mobile.
public sealed class WeatherParticleController : IDisposable
{
    public const int Capacity = 192, MaxVisibleClusters = 64, DropsPerCluster = 24, MaxDropCandidates = 512;
    struct Cloud
    {
        public int region, cluster, kind, seed;
        public float strength;
        public Vector2 center, size, velocity;
        public Vector4 mask, area;
        public Rect bounds;
    }
    static readonly Rect RainCell = new Rect(0f,.5f,.25f,.5f), SnowCell = new Rect(.25f,.75f,.25f,.25f),
        // Tight atlas alpha bounds (6..250, 33..223 in its 256px cell), removing the false gap below clouds.
        CloudCell = new Rect(.51171875f,.564453125f,.4765625f,.37109375f);
    readonly AtmosphereMapLayout layout;
    readonly AtmosphereMeshBuffer buffer = new AtmosphereMeshBuffer("Atmosphere regional weather", Capacity, false);
    readonly Cloud[] clouds = new Cloud[MaxVisibleClusters];
    readonly bool[] regionVisible = new bool[AtmosphereMapLayout.MaxRegions];
    public int ActiveCount { get; private set; }
    public int CloudCount { get; private set; }
    public int CloudClusterCount { get; private set; }
    public int ConfiguredClusterCount { get; private set; }
    public int PrecipitationCount { get; private set; }
    public int DropCandidates { get; private set; }
    public float RainRate { get; private set; }
    public float SnowRate { get; private set; }
    public float SandRate { get; private set; }
    public WeatherParticleController(AtmosphereMapLayout layout)
    {
        this.layout = layout;
        for(int r=0;r<layout.regions.Length;r++) ConfiguredClusterCount += layout.regions[r].ClusterCount;
    }
    public Vector2 RegionCenter(int index,float time) => layout.regions[index].Center(time);
    public Vector2 ClusterCenter(int region,int cluster,float time) => layout.regions[region].ClusterCenter(cluster,time);
    static float Scatter(int index)
    {
        uint value = unchecked((uint)index * 747796405u + 2891336453u);
        value = ((value >> (int)((value >> 28) + 4)) ^ value) * 277803737u;
        return ((value >> 22) ^ value) / (float)uint.MaxValue;
    }
    public static Rect CloudBounds(Vector2 center,Vector2 size) => new Rect(center-Vector2.Scale(size,new Vector2(.625f,.515f)),
        Vector2.Scale(size,new Vector2(1.25f,1.03f)));
    static int ClusterSeed(AtmosphereMapLayout.Region region,int cluster)
        => cluster*31+Mathf.RoundToInt(region.settings.phaseSeconds*17f);
    static float DropLifetime(int kind,int seed)
        => kind==1 ? Mathf.Lerp(4.8f,7.2f,Scatter(seed+71)) : Mathf.Lerp(.9f,1.4f,Scatter(seed+71));
    static Vector2 DropSize(int kind,int seed)
    {
        float depth=Scatter(seed+113);
        return kind==0 ? new Vector2(.00043f*Mathf.Lerp(.75f,1.25f,depth),.007f*Mathf.Lerp(.68f,1.22f,depth))
            : new Vector2(.00072f,.00144f)*Mathf.Lerp(.65f,1.45f,depth);
    }
    static Vector2 DropHeading(int kind,int seed,float time)
    {
        if(kind==0) return new Vector2(-Mathf.Lerp(.09f,.16f,Scatter(seed+97)),1f).normalized;
        float angle=Scatter(seed+97)*Mathf.PI*2f+time*Mathf.Lerp(-.8f,.8f,Scatter(seed+131));
        return new Vector2(Mathf.Sin(angle),Mathf.Cos(angle));
    }
    public static Vector2 DropPosition(AtmosphereMapLayout.Region region,int index,float time,int kind)
        => ClusterDropPosition(region,0,index,time,kind);
    public static Vector2 ClusterDropPosition(AtmosphereMapLayout.Region region,int cluster,int index,float time,int kind)
    {
        int seed=index+ClusterSeed(region,cluster);
        float lifetime=DropLifetime(kind,seed);
        float fall=Mathf.Repeat(time/lifetime+Scatter(seed*2+18),1f);
        // Fall from the cloud's earlier position, giving a moving shower a short natural trail.
        Vector2 origin=region.ClusterCenter(cluster,time-Mathf.Min(fall*lifetime,.6f));
        Vector2 size=new Vector2(Mathf.Clamp(region.settings.width,.005f,.15f),Mathf.Clamp(region.settings.height,.005f,.12f));
        return EmitterDrop(origin,size,seed,time,kind,fall);
    }
    static Vector2 EmitterDrop(Vector2 origin,Vector2 size,int seed,float time,int kind,float fall)
    {
        float x=(Scatter(seed*2+17)-.5f)*size.x*.78f - fall*Mathf.Lerp(.0013f,.0023f,Scatter(seed+97));
        if(kind==1) x+=(Mathf.Sin(time*Mathf.Lerp(.8f,1.5f,Scatter(seed+149))+seed)*.00075f
            +Mathf.Sin(time*.47f+seed*.37f)*.00035f)*Mathf.SmoothStep(0f,1f,fall*3f);
        // Spawn within the lower cloud interior. OcclusionFade hides whole drops until they emerge.
        return new Vector2(origin.x+x,origin.y-size.y*.10f-fall*size.y*1.15f);
    }
    float OcclusionFade(Rect drop,int kind,int emitter)
    {
        float fade=1f;
        float left=drop.xMin,right=drop.xMax,bottom=drop.yMin,top=drop.yMax;
        for(int i=0;i<CloudClusterCount;i++)
        {
            // Own rain is masked per pixel by its actual cloud alpha, so partial drops can emerge without a gap.
            if(kind==0 && i==emitter) continue;
            Vector4 cloud=clouds[i].mask;
            if(right<cloud.x || left>cloud.z || bottom>cloud.w) continue;
            float lowerFog=cloud.y;
            if(top>=lowerFog) return 0f;
            fade=Mathf.Min(fade,Mathf.SmoothStep(0f,1f,Mathf.Clamp01((lowerFog-top)/.001f)));
        }
        return fade;
    }
    public void Tick(float time,float visibility,Rect view,bool wrap,
        Material material,Matrix4x4 anchor,Camera camera,int layer)
    {
        buffer.Begin(); ActiveCount=CloudCount=CloudClusterCount=PrecipitationCount=DropCandidates=0;
        RainRate=SnowRate=SandRate=0f;
        for(int r=0;r<layout.regions.Length;r++)
        {
            var region=layout.regions[r];
            Vector2 center=AtmosphereMapLayout.VisibleCopy(region.Area.center,view,wrap);
            Vector2 half=region.Area.size*.5f;
            Rect area=Rect.MinMaxRect(center.x-half.x-region.settings.width*.7f,
                center.y-half.y-region.settings.height*1.4f-.012f,
                center.x+half.x+region.settings.width*.7f,center.y+half.y+region.settings.height*.55f);
            regionVisible[r]=view.Overlaps(area);
        }
        // Interleave areas so a wide viewport cannot spend its entire cloud budget in the first region.
        for(int cluster=0;cluster<AtmosphereMapLayout.MaxClustersPerRegion && CloudClusterCount<MaxVisibleClusters;cluster++)
            for(int r=0;r<layout.regions.Length && CloudClusterCount<MaxVisibleClusters;r++)
            {
                var region=layout.regions[r]; if(!regionVisible[r] || cluster>=region.ClusterCount) continue;
                region.SampleCluster(cluster,time,out Vector2 center,out int kind,out float strength);
                if(kind<0 || strength<.001f) continue;
                Vector2 canonicalCenter=center;
                center=AtmosphereMapLayout.VisibleCopy(center,view,wrap);
                Vector2 size=new Vector2(Mathf.Clamp(region.settings.width,.005f,.15f),Mathf.Clamp(region.settings.height,.005f,.12f));
                Rect bounds=CloudBounds(center,size);
                Rect weatherBounds=Rect.MinMaxRect(bounds.xMin-.004f,bounds.yMin-size.y*.8f-.012f,bounds.xMax+.004f,bounds.yMax);
                if(!view.Overlaps(weatherBounds)) continue;
                Vector2 next=region.ClusterCenter(cluster,time+.05f);
                Vector2 delta=next-canonicalCenter;
                // Remove area/wrap seam jumps from the cached short shower-trail velocity.
                delta.x-=Mathf.Round(delta.x/region.Area.width)*region.Area.width;
                delta.y-=Mathf.Round(delta.y/region.Area.height)*region.Area.height;
                clouds[CloudClusterCount++]=new Cloud {region=r,cluster=cluster,kind=kind,seed=ClusterSeed(region,cluster),strength=strength,
                    center=center,size=size,bounds=bounds,velocity=delta/.05f,
                    area=new Vector4(region.Area.xMin,region.Area.yMin,region.Area.xMax,region.Area.yMax),
                    mask=new Vector4(bounds.xMin,bounds.yMin,bounds.xMax,bounds.yMax)};
                if(kind==0) RainRate+=24f*strength;
                else if(kind==1) SnowRate+=8f*strength;
                else if(kind==2) SandRate+=4f*strength;
            }
        // Stable silhouettes at every zoom and fade phase: alpha changes, geometry does not pulse.
        const int puffs=2;
        int precipitationBudget=Capacity-CloudClusterCount*puffs;
        for(int drop=0;drop<DropsPerCluster && ActiveCount<precipitationBudget && DropCandidates<MaxDropCandidates;drop++)
            for(int c=0;c<CloudClusterCount && ActiveCount<precipitationBudget && DropCandidates<MaxDropCandidates;c++)
            {
                Cloud cloud=clouds[c]; if(cloud.kind<0 || cloud.kind>1) continue;
                DropCandidates++;
                int seed=drop+cloud.seed;
                float lifetime=DropLifetime(cloud.kind,seed);
                float fall=Mathf.Repeat(time/lifetime+Scatter(seed*2+18),1f);
                Vector2 position=EmitterDrop(cloud.center-cloud.velocity*Mathf.Min(fall*lifetime,.6f),
                    cloud.size,seed,time,cloud.kind,fall);
                Vector2 size=DropSize(cloud.kind,seed);
                Vector2 heading=DropHeading(cloud.kind,seed,time);
                // Rotating flakes and tilted streaks use their full axis-aligned corner bounds.
                Vector2 extent=new Vector2(Mathf.Abs(heading.y)*size.x+Mathf.Abs(heading.x)*size.y,
                    Mathf.Abs(heading.x)*size.x+Mathf.Abs(heading.y)*size.y);
                Rect dropBounds=new Rect(position-extent*.5f,extent);
                if(!view.Overlaps(dropBounds)) continue;
                float occlusion=OcclusionFade(dropBounds,cloud.kind,c); if(occlusion<=.001f) continue;
                float alpha=visibility*cloud.strength*occlusion*Mathf.Clamp01(fall*8f)*Mathf.Clamp01((1f-fall)*5f);
                alpha*=Mathf.Lerp(.68f,1f,Scatter(seed+113));
                buffer.Add(position,size,heading,
                    cloud.kind==0 ? RainCell : SnowCell,alpha,cloud.kind,clipRegion:cloud.area,weatherOrigin:cloud.center,weatherSize:cloud.size);
                ActiveCount++; PrecipitationCount++;
            }
        for(int c=0;c<CloudClusterCount;c++)
        {
            Cloud cloud=clouds[c];
            for(int puff=0;puff<puffs;puff++)
            {
                Vector2 offset=new Vector2((puff-.5f)*cloud.size.x*.40f,
                    (puff==0 ? -.02f : .03f)*cloud.size.y);
                Vector2 shape=new Vector2(.78f,.92f);
                float alpha=visibility*cloud.strength;
                buffer.Add(cloud.center+offset,Vector2.Scale(cloud.size,shape),
                    Vector2.up,CloudCell,alpha,cloud.kind==0 ? 5f : cloud.kind==1 ? 6f : cloud.kind==2 ? 2f : 4f,
                    clipRegion:cloud.area,weatherOrigin:cloud.center);
                CloudCount++; ActiveCount++;
            }
        }
        buffer.Draw(material,anchor,camera,layer,view.size);
    }
    public void Clear()
    { ActiveCount=CloudCount=CloudClusterCount=PrecipitationCount=DropCandidates=0; RainRate=SnowRate=SandRate=0f; }
    public void Dispose() => buffer.Dispose();
}
