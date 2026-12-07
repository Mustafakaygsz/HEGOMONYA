Shader "Strategy/MapVectorBorders"
{
    Properties
    {
        _PaintTex ("Paint", 2D) = "black" {}
        _IdMap ("ID", 2D) = "black" {}
        _HorizontalWrap ("Horizontal Wrap", Float) = 0
        _LakeMask ("Lakes", 2D) = "black" {}
        _BorderWidth ("Province Width", Float) = 1
        _CountryBorderWidth ("Country Width", Float) = 1.5
        _BorderColor ("Color", Color) = (0,0,0,1)
        _InnerBorderAlpha ("Province Alpha", Float) = 0.35
        _CountryBorderAlpha ("Country Alpha", Float) = 1
        _IntroBorderReveal ("Intro Border Reveal", Range(0,1)) = 1
        _IntroPlayerUv ("Intro Player Center UV", Vector) = (0.5,0.5,0,0)
        _IntroMapAspect ("Intro Map Aspect", Float) = 1
    }
    SubShader
    {
        Tags { "Queue"="Geometry+10" "RenderType"="Transparent" "DisableBatching"="True" }
        Cull Off ZWrite Off ZTest LEqual
        Offset -1, -1
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _PaintTex, _LakeMask;
            float4 _IdMap_TexelSize;
            float _HorizontalWrap;
            float _BorderWidth, _CountryBorderWidth, _InnerBorderAlpha, _CountryBorderAlpha;
            float _IntroBorderReveal;
            fixed4 _BorderColor;
            struct appdata { float4 vertex:POSITION; float4 other:TEXCOORD0; float4 samples:TEXCOORD1; };
            struct v2f
            {
                float4 pos:SV_POSITION;
                float2 stroke:TEXCOORD0;
                float3 style:TEXCOORD1; // length, radius, opacity
                float2 uv:TEXCOORD2;
            };
            v2f vert(appdata v)
            {
                v2f o;
                float4 p = UnityObjectToClipPos(v.vertex);
                float4 q = UnityObjectToClipPos(float4(v.other.xy, 0, 1));
                float2 delta = (q.xy / q.w - p.xy / p.w) * _ScreenParams.xy * 0.5;
                float len = max(length(delta), 0.0001);
                float2 tangent = delta / len * -v.other.z;
                float2 normal = float2(-tangent.y, tangent.x);
                float alphaA = tex2Dlod(_PaintTex, float4(v.samples.xy,0,0)).a;
                float alphaB = tex2Dlod(_PaintTex, float4(v.samples.zw,0,0)).a;
                float major = step(0.003, abs(alphaA - alphaB));
                float width = max(0, lerp(_BorderWidth, _CountryBorderWidth, major));
                float radius = width; // Matches the old shader's offset on each side.
                float pad = radius + 1;
                p.xy += (tangent * v.other.z + normal * v.other.w) * pad * 2 / _ScreenParams.xy * p.w;
                o.pos = p;
                o.stroke = float2(v.other.z < 0 ? -pad : len + pad, v.other.w * pad);
                o.style = float3(len, radius, width > 0 ? lerp(_InnerBorderAlpha, _CountryBorderAlpha, major) : 0);
                o.uv = v.vertex.xy + 0.5;
                return o;
            }

            fixed4 frag(v2f i):SV_Target
            {
                float cap=max(max(-i.stroke.x,i.stroke.x-i.style.x),0);
                float distance=length(float2(cap,i.stroke.y));
                float aa=max(fwidth(distance),0.5);
                float alpha=(1-smoothstep(i.style.y-aa*0.5,i.style.y+aa*0.5,distance))*i.style.z;
                fixed3 lake=tex2Dlod(_LakeMask,float4(i.uv,0,0)).rgb;
                alpha *= 1-step(0.5,lake.g)*step(lake.r,0.1)*step(lake.b,0.1);
                if (_HorizontalWrap > 0.5)
                    alpha *= step(max(_IdMap_TexelSize.x*2, fwidth(i.uv.x)*2), min(frac(i.uv.x),1-frac(i.uv.x)));
                alpha *= saturate(_IntroBorderReveal);
                return fixed4(_BorderColor.rgb,_BorderColor.a*alpha);
            }
            ENDCG
        }
    }
}
