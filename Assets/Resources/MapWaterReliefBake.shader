Shader "Hidden/MapWaterReliefBake"
{
    Properties { _WaterTex ("Ocean source", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            sampler2D _WaterTex;
            float4 _WaterTex_TexelSize;
            float4 frag(v2f_img input) : SV_Target
            {
                float2 uv = input.uv;
                float4 depth = tex2Dlod(_WaterTex, float4(uv, 0, 0));
                float relief = dot(depth.rgb, float3(.2126, .7152, .0722));
                if (depth.a < .98)
                {
                    float2 delta = _WaterTex_TexelSize.xy * 96.0;
                    float4 east = tex2Dlod(_WaterTex, float4(uv + float2(delta.x, 0), 0, 0));
                    float4 west = tex2Dlod(_WaterTex, float4(uv - float2(delta.x, 0), 0, 0));
                    float4 north = tex2Dlod(_WaterTex, float4(uv + float2(0, delta.y), 0, 0));
                    float4 south = tex2Dlod(_WaterTex, float4(uv - float2(0, delta.y), 0, 0));
                    float weight = east.a + west.a + north.a + south.a;
                    float nearby = (east.r * east.a + west.r * west.a + north.r * north.a + south.r * south.a) / max(weight, .001);
                    relief = lerp(weight > .001 ? nearby : .22, relief, saturate(depth.a));
                }
                return relief.xxxx;
            }
            ENDCG
        }
    }
}
