Shader "Hegemonya/UI/Minimap"
{
    Properties
    {
        [PerRendererData] _MainTex ("Minimap", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }
        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask [_ColorMask]
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP
            #include "UnityCG.cginc"
            #include "UnityUI.cginc"
            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
            struct v2f { float4 vertex : SV_POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; float4 local : TEXCOORD1; };
            sampler2D _MainTex;
            fixed4 _Color;
            float4 _ClipRect;
            float4 politicalSample(float2 uv)
            {
                return tex2Dlod(_MainTex, float4(frac(uv.x), saturate(uv.y), 0, 0));
            }
            float3 politicalColor(float2 uv, float2 pixel)
            {
                float4 center = politicalSample(uv);
                // Alpha is controller identity, never province identity or opacity.
                float border = 0;
                border = max(border, step(0.5 / 255.0, abs(center.a - politicalSample(uv + float2(pixel.x, 0)).a)));
                border = max(border, step(0.5 / 255.0, abs(center.a - politicalSample(uv - float2(pixel.x, 0)).a)));
                border = max(border, step(0.5 / 255.0, abs(center.a - politicalSample(uv + float2(0, pixel.y)).a)));
                border = max(border, step(0.5 / 255.0, abs(center.a - politicalSample(uv - float2(0, pixel.y)).a)));
                return lerp(center.rgb, float3(0.025, 0.035, 0.055), border * 0.8);
            }
            v2f vert(appdata v)
            {
                v2f o;
                o.local = v.vertex;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _Color;
                return o;
            }
            fixed4 frag(v2f i) : SV_Target
            {
                // The map stores gameplay data in alpha; it is not UI transparency.
                float2 pixel = fwidth(i.uv);
                float3 color = 0;
                // Four subpixel samples keep tiny islands and thin coastlines legible.
                color += politicalColor(i.uv + pixel * float2(-0.25, -0.25), pixel * 0.45);
                color += politicalColor(i.uv + pixel * float2( 0.25, -0.25), pixel * 0.45);
                color += politicalColor(i.uv + pixel * float2(-0.25,  0.25), pixel * 0.45);
                color += politicalColor(i.uv + pixel * float2( 0.25,  0.25), pixel * 0.45);
                fixed4 result = fixed4(color * 0.25, 1) * i.color;
                #ifdef UNITY_UI_CLIP_RECT
                result.a *= UnityGet2DClipping(i.local.xy, _ClipRect);
                #endif
                #ifdef UNITY_UI_ALPHACLIP
                clip(result.a - 0.001);
                #endif
                return result;
            }
            ENDCG
        }
    }
}
