Shader "Hegomonya/Atmosphere/BirdFlock"
{
    Properties { _MainTex ("Atmosphere Atlas", 2D) = "white" {} }
    SubShader {
        Tags { "Queue"="Transparent+39" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off ZWrite Off ZTest LEqual Blend SrcAlpha OneMinusSrcAlpha
        Pass {
            CGPROGRAM
            #pragma target 2.0
            #pragma vertex AtmosphereVertex
            #pragma fragment AtmosphereFragment
            #define ATMOSPHERE_BIRDS 1
            #include "AtmosphereCommon.cginc"
            ENDCG
        }
    }
}
