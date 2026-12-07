Shader "Hidden/MapTileBake"
{
    Properties
    {
        [HideInInspector] _MapTileBakeRect ("Map Tile Bake Rect", Vector) = (0,0,1,1)
        [HideInInspector] _MapVisualDetail ("Map Visual Detail", Float) = 2
        [HideInInspector] _MapTileCacheEnabled ("Map Tile Cache Enabled", Float) = 0
        [HideInInspector] _MapTileAtlas ("Map Tile Atlas", 2D) = "black" {}
        [HideInInspector] _MapTilePages ("Map Tile Residency", 2D) = "black" {}
        [HideInInspector] _MapTileGrid ("Map Tile Grid", Vector) = (4,2,0,0)

        [HideInInspector] _ArmyNeighborData ("Army Neighbor Data", 2D) = "black" {}
        [HideInInspector] _ArmyNeighborEnabled ("Army Neighbor Enabled", Float) = 0
        [HideInInspector] _ArmyNeighborGlowRatio ("Army Neighbor Glow Ratio", Float) = .45

        [HideInInspector] _ProvinceModeIndex ("Province Mode Index", 2D) = "black" {}
        [HideInInspector] _OccupationData ("Occupation Controller Colors", 2D) = "black" {}
        [HideInInspector] _HasOccupation ("Occupation Present", Float) = 1
        [HideInInspector] _CountryGlowTex ("Cached Country Glow", 2D) = "black" {}
        [HideInInspector] _CountryGlowCached ("Country Glow Cache Ready", Float) = 0
        [Header(Isgal Cizgileri)]
        _OccupationStripeSpacing ("Cizgi Araligi (Harita Pikseli)", Range(4,64)) = 18
        _OccupationStripeWidth ("Cizgi Kalinlik Orani", Range(0.05,0.6)) = 0.3
        _OccupationStripeOpacity ("Cizgi Opakligi", Range(0,1)) = 0.65
        [HideInInspector] _MapModeData ("Province Mode Data", 2D) = "black" {}
        _IdMap               ("ID Map",       2D)    = "black" {}
        _PaintTex            ("Paint Tex",    2D)    = "black" {}
        _WaterTex            ("Static Water Texture", 2D) = "black" {}
        [HideInInspector] _WaterReliefCache ("Cached Ocean Relief", 2D) = "black" {}
        [HideInInspector] _WaterReliefCached ("Ocean Cache Ready", Float) = 0
        _RiverTex            ("River Overlay", 2D) = "black" {}
        _RiverColor          ("River Color", Color) = (0.08235294,0.14901961,0.25882353,1)
        _ReliefTex           ("Mountain Relief Texture", 2D) = "black" {}
        _LakeMask            ("Lake Pixel Mask", 2D) = "black" {}
        [HideInInspector] _HorizontalWrap    ("Horizontal Wrap", Float) = 0
        _WaterStrength       ("Water Texture Strength", Range(0,1)) = 0
        _RiverStrength       ("River Overlay Strength", Range(0,1)) = 0
        _RiverSimplify       ("River Simplification", Range(0,1)) = 0.65
        _ReliefStrength      ("Mountain Relief Strength", Range(0,1)) = 0
        [Header(Siyasi Harita Temasi)]
        _PoliticalInteriorDarkening ("Ic Bolge Karartma", Range(0,0.5)) = 0.15
        _PoliticalEdgeGlow ("Ulke Kenari Parilti", Range(0,0.5)) = 0.014
        _PoliticalGlowWidth ("Parilti Yayilimi (Harita Pikseli)", Range(0,32)) = 16
        [Header(Kartografik Acilis)]
        [HideInInspector] _IntroBorderReveal ("Intro Border Reveal", Range(0,1)) = 1
        [HideInInspector] _IntroColorProgress ("Intro Global Saturation", Range(0,1)) = 1
        [HideInInspector] _IntroWaveRadius ("Intro Wave Radius", Float) = 2
        [HideInInspector] _IntroWaveSoftness ("Intro Wave Softness", Range(0.01,0.5)) = 0.22
        [HideInInspector] _IntroPlayerUv ("Intro Player Center UV", Vector) = (0.5,0.5,0,0)
        [HideInInspector] _IntroMapAspect ("Intro Map Aspect", Float) = 1
        _BorderWidth         ("Ic Sinir Kalinligi", Range(0.1, 3)) = 0.65
        _CountryBorderWidth  ("Dis Sinir Kalinligi", Range(0.5, 5)) = 1.35
        _BorderColor         ("Sinir Rengi", Color) = (0,0,0,1)
        _CountryBorderAlpha ("Ulke Siniri Zoom Opakligi", Range(0,1)) = 1
        _InnerBorderAlpha    ("Ic Sinir Opakligi", Range(0,1)) = 0.35

        _SelR ("Sel R", Float) = -1
        _SelG ("Sel G", Float) = -1
        _SelB ("Sel B", Float) = -1
        _HovR ("Hov R", Float) = -1
        _HovG ("Hov G", Float) = -1
        _HovB ("Hov B", Float) = -1
        _SelTint ("Beyazlik", Range(0,1)) = 0.25
        [HideInInspector] _SelectionTraceProgress ("Selection Trace Progress", Float) = 1
        [HideInInspector] _SelectionTraceCenter ("Selection Trace Center", Vector) = (0.5,0.5,0,0)
    }


    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #define MAP_TILE_BAKE 1
            #define MAP_VIEW_MODE 0
            #include "../Shaders/ProvinceMapPass.cginc"
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #define MAP_TILE_BAKE 1
            #define MAP_VIEW_MODE 1
            #include "../Shaders/ProvinceMapPass.cginc"
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #define MAP_TILE_BAKE 1
            #define MAP_VIEW_MODE 2
            #include "../Shaders/ProvinceMapPass.cginc"
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #define MAP_TILE_BAKE 1
            #define MAP_VIEW_MODE 3
            #include "../Shaders/ProvinceMapPass.cginc"
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #define MAP_TILE_BAKE 1
            #define MAP_VIEW_MODE 4
            #include "../Shaders/ProvinceMapPass.cginc"
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #define MAP_TILE_BAKE 1
            #define MAP_VIEW_MODE 5
            #include "../Shaders/ProvinceMapPass.cginc"
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #define MAP_TILE_BAKE 1
            #define MAP_VIEW_MODE 6
            #include "../Shaders/ProvinceMapPass.cginc"
            ENDCG
        }
    }
}
