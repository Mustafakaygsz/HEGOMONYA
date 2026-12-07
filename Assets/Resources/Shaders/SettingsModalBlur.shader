Shader "HEGOMONYA/SettingsModalBlur"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _BlurRadius ("Blur Radius (Pixels)", Range(0, 8)) = 3.5
        _DimAmount ("Background Dimming", Range(0, 1)) = 0.08
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off
        ZWrite Off
        ZTest Always
        Blend SrcAlpha OneMinusSrcAlpha

        GrabPass { "_SettingsModalBackground" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _SettingsModalBackground;
            float4 _SettingsModalBackground_TexelSize;
            float _BlurRadius;
            half _DimAmount;

            struct appdata
            {
                float4 vertex : POSITION;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float4 grabPosition : TEXCOORD0;
                fixed4 color : COLOR;
            };

            v2f vert(appdata input)
            {
                v2f output;
                output.vertex = UnityObjectToClipPos(input.vertex);
                output.grabPosition = ComputeGrabScreenPos(output.vertex);
                output.color = input.color;
                return output;
            }

            fixed4 frag(v2f input) : SV_Target
            {
                float2 uv = input.grabPosition.xy / input.grabPosition.w;
                float2 step = abs(_SettingsModalBackground_TexelSize.xy) * _BlurRadius;
                half3 color = tex2D(_SettingsModalBackground, uv).rgb * 4;
                color += tex2D(_SettingsModalBackground, uv + float2(step.x, 0)).rgb * 2;
                color += tex2D(_SettingsModalBackground, uv - float2(step.x, 0)).rgb * 2;
                color += tex2D(_SettingsModalBackground, uv + float2(0, step.y)).rgb * 2;
                color += tex2D(_SettingsModalBackground, uv - float2(0, step.y)).rgb * 2;
                color += tex2D(_SettingsModalBackground, uv + step).rgb;
                color += tex2D(_SettingsModalBackground, uv - step).rgb;
                color += tex2D(_SettingsModalBackground, uv + float2(step.x, -step.y)).rgb;
                color += tex2D(_SettingsModalBackground, uv + float2(-step.x, step.y)).rgb;
                return fixed4(color * (1.0h / 16.0h) * (1 - _DimAmount), input.color.a);
            }
            ENDCG
        }
    }
}
