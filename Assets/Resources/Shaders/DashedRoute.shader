Shader "HEGOMONYA/DashedRoute"
{
    Properties
    {
        _Color ("Tint", Color) = (1,1,1,1)
        _DashLength ("Dash length", Float) = 0.03
        _GapLength ("Gap length", Float) = 0.02
    }
    SubShader
    {
        Tags { "Queue"="Overlay" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
            struct v2f { float4 vertex : SV_POSITION; float2 uv : TEXCOORD0; fixed4 color : COLOR; };
            fixed4 _Color;
            float _DashLength, _GapLength;
            v2f vert(appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color * _Color;
                return o;
            }
            fixed4 frag(v2f i) : SV_Target
            {
                float dash = max(0.01, _DashLength);
                float cycle = dash + max(0.0, _GapLength);
                clip(dash - frac(i.uv.x / cycle) * cycle);
                return i.color;
            }
            ENDCG
        }
    }
}
