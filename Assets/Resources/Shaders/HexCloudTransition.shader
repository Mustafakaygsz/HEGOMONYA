Shader "Hegomonya/HexCloudTransition"
{
    Properties
    {
        _Coverage ("Cloud Coverage (0=clear, 1=full cover)", Range(0, 1)) = 0
        _CloudColor ("Cloud Color", Color) = (0.95, 0.97, 1.0, 1.0)
        _ShadowColor ("Cloud Underside Tint", Color) = (0.76, 0.84, 0.94, 1.0)
        _DriftSpeed ("Drift Speed", Float) = 0.18
    }

    SubShader
    {
        Tags { "Queue"="Overlay" "RenderType"="Transparent" "IgnoreProjector"="True" }
        ZWrite Off
        ZTest Always
        Cull Off
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float _Coverage;
            fixed4 _CloudColor;
            fixed4 _ShadowColor;
            float _DriftSpeed;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            float hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float noise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = hash21(i);
                float b = hash21(i + float2(1.0, 0.0));
                float c = hash21(i + float2(0.0, 1.0));
                float d = hash21(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            float fbm(float2 p)
            {
                float v = 0.0;
                float amp = 0.5;
                for (int k = 0; k < 4; k++)
                {
                    v += amp * noise(p);
                    p = p * 2.03 + float2(17.1, 31.7);
                    amp *= 0.5;
                }
                return v;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                if (_Coverage <= 0.001) return fixed4(0, 0, 0, 0);

                float2 centered = i.uv - 0.5;
                // Subtle zoom-out puff illusion as clouds open/close
                float scale = lerp(3.4, 2.2, _Coverage);
                float2 uv1 = centered * scale + float2(_Time.y * _DriftSpeed, _Time.y * _DriftSpeed * 0.4);
                float2 uv2 = centered * (scale * 1.65) - float2(_Time.y * _DriftSpeed * 0.7, -_Time.y * _DriftSpeed * 0.5);

                float n = fbm(uv1) * 0.65 + fbm(uv2) * 0.35;
                // Radial feather so clouds rush in from edges and part cleanly from center
                float dist = length(centered) * 1.15;
                float field = n * 0.7 + dist * 0.3;

                // At _Coverage == 1.0, alpha is guaranteed 1.0 everywhere (zero black frame or pop during swap!)
                float threshold = lerp(1.35, -0.35, _Coverage);
                float alpha = smoothstep(threshold, threshold + 0.35, field);
                alpha = saturate(max(alpha, smoothstep(0.82, 0.98, _Coverage)));

                fixed3 col = lerp(_ShadowColor.rgb, _CloudColor.rgb, saturate(n * 1.25));
                return fixed4(col, alpha);
            }
            ENDCG
        }
    }
}
