#include "UnityCG.cginc"
sampler2D _MainTex;
float4x4 _AtmosphereWorldToMap;
float _AtmosphereWrap, _AtmosphereTime;
#ifdef ATMOSPHERE_WEATHER
sampler2D _AtmosphereCoastFade;
float _AtmosphereLandClip;
float _AtmosphereRainMask;
float _CloudRelief, _CloudFlow;
// Small, texture-free value noise. Detail moves inside the original atlas silhouette.
float AtmosphereHash(float2 p) {
    float3 q = frac(float3(p.xyx) * .1031);
    q += dot(q,q.yzx+33.33);
    return frac((q.x+q.y)*q.z);
}
float AtmosphereNoise(float2 p) {
    float2 cell=floor(p), f=frac(p);
    f=f*f*(3.0-2.0*f);
    return lerp(lerp(AtmosphereHash(cell),AtmosphereHash(cell+float2(1,0)),f.x),
        lerp(AtmosphereHash(cell+float2(0,1)),AtmosphereHash(cell+1.0),f.x),f.y);
}
#endif
struct atmosphereInput {
    float4 vertex : POSITION;
    float3 uv : TEXCOORD0;
    float4 flap : TEXCOORD1;
    #ifdef ATMOSPHERE_WEATHER
    float4 region : TEXCOORD2;
    #endif
    fixed4 color : COLOR;
};
struct atmosphereOutput {
    float4 position : SV_POSITION;
    float2 uv : TEXCOORD0;
    float4 screen : TEXCOORD1;
    float2 map : TEXCOORD2;
    #ifdef ATMOSPHERE_WEATHER
    float kind : TEXCOORD3;
    float4 region : TEXCOORD4;
    float2 origin : TEXCOORD5;
    float2 cloudSize : TEXCOORD6;
    #endif
    fixed4 color : COLOR;
};
atmosphereOutput AtmosphereVertex(atmosphereInput v) {
    atmosphereOutput o;
    #ifdef ATMOSPHERE_BIRDS
    float wing = sin(_AtmosphereTime * 14.0 + v.flap.y) * v.flap.x;
    v.vertex.xy += wing * v.flap.zw;
    #endif
    o.position = UnityObjectToClipPos(v.vertex);
    o.screen = ComputeScreenPos(o.position);
    float4 world = mul(unity_ObjectToWorld, v.vertex);
    o.map = mul(_AtmosphereWorldToMap, world).xy;
    o.uv = v.uv.xy;
    o.color = v.color;
    #ifdef ATMOSPHERE_WEATHER
    o.kind = v.flap.y;
    o.region = v.region;
    o.origin = v.flap.zw;
    o.cloudSize = float2(v.flap.x,v.uv.z);
    #endif
    return o;
}
fixed4 AtmosphereFragment(atmosphereOutput i) : SV_Target {
    clip(.5 - abs(i.map.y));
    if (_AtmosphereWrap < .5) clip(.5 - abs(i.map.x));
    float2 uv = i.screen.xy / i.screen.w;
    float2 fade = smoothstep(0.0, .08, uv) * (1.0 - smoothstep(.92, 1.0, uv));
    fixed4 color = tex2D(_MainTex, i.uv) * i.color;
    #ifdef ATMOSPHERE_WEATHER
    // Sample geography at the parent cloud, never at individual pixels: preserve its entire silhouette.
    float2 mapUV = float2(frac(i.origin.x + .5), i.origin.y + .5);
    float2 localMap = mapUV - .5;
    if (i.region.z > i.region.x && i.region.w > i.region.y) {
        // Preserve the puff silhouette across the area edge, with a short soft spill band.
        float2 outside = max(max(i.region.xy-localMap,localMap-i.region.zw),0.0);
        float2 spill = smoothstep(float2(0,0),float2(.012,.020),outside);
        color.a *= (1.0-spill.x)*(1.0-spill.y);
    }
    if (_AtmosphereLandClip > .5) {
        // Cached once from map geography; one bilinear lookup, no per-pixel coast/lake cut.
        color.a *= tex2D(_AtmosphereCoastFade,mapUV).r;
    }
    if (i.kind > 3.5 || (i.kind > 1.5 && i.kind < 2.5)) {
        float2 local=saturate((i.uv-float2(.51171875,.564453125))/float2(.4765625,.37109375));
        float dust=i.kind < 2.5 ? 1.0 : 0.0;
        // Authored region bounds are stable through movement, camera wrap and zoom.
        float2 seed=frac(i.region.xy*float2(137.2,219.7))*23.0;
        float2 flow=float2(-.045,.012)*_AtmosphereTime*_CloudFlow;
        // Dust forms stretched wind bands; rain/snow clouds retain rounded billows.
        float2 p=local*lerp(float2(4.5,4.0),float2(3.0,7.5),dust)+seed+flow;
        float billow=AtmosphereNoise(p);
        float detail=AtmosphereNoise(p*2.1+float2(7.3,2.8)-flow*.6);
        fixed shade = dot(color.rgb, fixed3(.299,.587,.114));
        float relief=saturate(shade*.60+billow*.28+detail*.12);
        float light=saturate(local.y*.65+(1.0-local.x)*.35);
        float volume=saturate(relief*.80+light*.32-.12);
        float rainy=i.kind > 4.5 && i.kind < 5.5 ? 1.0 : 0.0;
        fixed3 shadow=lerp(fixed3(.58,.66,.76),fixed3(.32,.40,.51),rainy);
        fixed3 highlight=lerp(fixed3(.98,.99,1.0),fixed3(.82,.88,.95),rainy);
        shadow=lerp(shadow,fixed3(.46,.31,.17),dust);
        highlight=lerp(highlight,fixed3(.94,.78,.49),dust);
        fixed3 lit=lerp(shadow,highlight,smoothstep(.08,.88,volume));
        fixed3 legacy=dust>.5 ? lerp(color.rgb,fixed3(.85,.66,.38),.65)
            : lerp((rainy>.5 ? .67 : .94)*.78,(rainy>.5 ? .67 : .94),shade).xxx;
        color.rgb=lerp(legacy,lit,_CloudRelief);
    }
    if (i.kind < .5) color.rgb = lerp(color.rgb, fixed3(.78,.88,1), .55);
    if (i.kind > .5 && i.kind < 1.5) color.rgb=lerp(color.rgb,fixed3(.91,.96,1),.45);
    if (i.kind < .5 && _AtmosphereRainMask>.5 && i.cloudSize.x>0 && i.cloudSize.y>0) {
        float2 relative = (i.map-i.origin)/i.cloudSize;
        float2 first = (relative-float2(-.20,-.02))/float2(.78,.92)+.5;
        float2 second = (relative-float2(.20,.03))/float2(.78,.92)+.5;
        float firstInside = step(0,first.x)*step(first.x,1)*step(0,first.y)*step(first.y,1);
        float secondInside = step(0,second.x)*step(second.x,1)*step(0,second.y)*step(second.y,1);
        float a = tex2D(_MainTex,float2(.51171875,.564453125)+saturate(first)*float2(.4765625,.37109375)).a*firstInside;
        float b = tex2D(_MainTex,float2(.51171875,.564453125)+saturate(second)*float2(.4765625,.37109375)).a*secondInside;
        // Hide the part still inside the real two-puff silhouette; draw the same drop immediately below it.
        color.a *= 1.0-smoothstep(.003,.035,max(a,b));
    }
    #endif
    color.a *= fade.x * fade.y;
    return color;
}
