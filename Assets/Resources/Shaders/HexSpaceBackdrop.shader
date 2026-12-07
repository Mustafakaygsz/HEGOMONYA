Shader "Hegomonya/HexSpaceBackdrop"
{
    Properties
    {
        _SunDir ("Sun Direction", Vector) = (-0.45, 0.35, 0.82, 0)
        _SpaceTop ("Deep Space Color", Color) = (0.015, 0.028, 0.062, 1.0)
        _NebulaA ("Nebula Color A", Color) = (0.07, 0.11, 0.24, 1.0)
        _NebulaB ("Nebula Color B", Color) = (0.14, 0.07, 0.20, 1.0)
    }

    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Opaque" }
        Cull Front
        ZWrite Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float4 _SunDir;
            fixed4 _SpaceTop, _NebulaA, _NebulaB;

            struct appdata { float4 vertex : POSITION; };
            struct v2f { float4 pos : SV_POSITION; float3 dir : TEXCOORD0; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.dir = normalize(v.vertex.xyz);
                return o;
            }

            float hash31(float3 p)
            {
                p = frac(p * float3(443.897, 441.423, 437.195));
                p += dot(p, p.yzx + 19.19);
                return frac((p.x + p.y) * p.z);
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 d = normalize(i.dir);

                // Subtle 360-degree cosmic nebula gradient
                float band = exp(-pow(d.y * 1.9 + sin(d.x * 3.0) * 0.35, 2.0));
                float swirl = sin(d.x * 5.0 + d.z * 4.0) * 0.5 + 0.5;
                fixed3 col = _SpaceTop.rgb + lerp(_NebulaA.rgb, _NebulaB.rgb, swirl) * band * 0.55;

                // Two crisp star layers visible in every direction
                float3 g1 = floor(d * 170.0);
                float r1 = hash31(g1);
                if (r1 > 0.992)
                {
                    float b = saturate((r1 - 0.992) / 0.008);
                    fixed3 starTint = lerp(fixed3(0.82, 0.90, 1.0), fixed3(1.0, 0.93, 0.78), frac(r1 * 97.0));
                    col += starTint * (0.45 + 0.55 * b);
                }

                float3 g2 = floor(d * 85.0);
                float r2 = hash31(g2 + 13.7);
                if (r2 > 0.9965)
                {
                    float b2 = saturate((r2 - 0.9965) / 0.0035);
                    col += fixed3(0.95, 0.97, 1.0) * (0.65 + 0.35 * b2);
                }

                // Bright Sun + warm corona glow in the exact _SunDir direction
                float sunDot = saturate(dot(d, normalize(_SunDir.xyz)));
                float sunCore = smoothstep(0.9982, 0.9995, sunDot);
                float sunGlow = pow(sunDot, 28.0) * 0.55 + pow(sunDot, 260.0) * 0.9;
                col += fixed3(1.0, 0.90, 0.65) * sunGlow + fixed3(1.0, 0.98, 0.90) * sunCore;

                return fixed4(col, 1.0);
            }
            ENDCG
        }
    }
}
