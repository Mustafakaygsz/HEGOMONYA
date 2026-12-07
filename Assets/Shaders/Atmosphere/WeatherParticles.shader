Shader "Hegomonya/Atmosphere/WeatherParticles"
{
    Properties {
        _MainTex ("Atmosphere Atlas", 2D) = "white" {}
        _CloudRelief ("Cloud volume and lighting", Range(0,1)) = .85
        _CloudFlow ("Cloud internal flow", Range(0,2)) = 1
        [HideInInspector] _AtmosphereLandMap ("Map land classification", 2D) = "white" {}
        [HideInInspector] _AtmosphereLakeMask ("Map lakes", 2D) = "black" {}
        [HideInInspector] _AtmosphereLandClip ("Clip water", Float) = 0
        [HideInInspector] _AtmosphereCoastFade ("Soft coastal falloff", 2D) = "white" {}
        [HideInInspector] _AtmosphereRainMask ("Hide rain inside clouds", Float) = 1
    }
    SubShader {
        Tags { "Queue"="Transparent+40" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off ZWrite Off ZTest LEqual Blend SrcAlpha OneMinusSrcAlpha
        Pass {
            CGPROGRAM
            #pragma target 2.0
            #pragma vertex AtmosphereVertex
            #pragma fragment AtmosphereFragment
            #define ATMOSPHERE_WEATHER
            #include "AtmosphereCommon.cginc"
            ENDCG
        }
    }
}
