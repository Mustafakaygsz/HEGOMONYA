Shader "Hidden/Hegomonya/HexMinimap"
{
    Properties
    {
        [HideInInspector] _GameplayActive ("Gameplay Active", Float) = 0
        [HideInInspector] _GameRegionColors ("Gameplay Province Colors", 2D) = "white" {}
        [HideInInspector] _GameplayMapMode ("Gameplay Mode", Float) = 0
        [HideInInspector] _MapModeData ("Gameplay Mode Data", 2D) = "black" {}
        [HideInInspector] _OccupationData ("Gameplay Occupation", 2D) = "black" {}
        [HideInInspector] _ArmyNeighborData ("Army Reachable Provinces", 2D) = "black" {}
        [HideInInspector] _ArmyNeighborEnabled ("Army Selection", Float) = 0
        [HideInInspector] _ArmyNeighborGlowRatio ("Army Glow", Float) = 0.45
        [HideInInspector] _PaintTex ("Minimap Color", 2D) = "black" {}
        _OwnerTex ("Owner Data Tex", 2D) = "black" {}
        _RegionTex ("Region ID Tex", 2D) = "black" {}
        _PaletteTex ("Country Palette", 2D) = "white" {}
        _GridParams ("Cols, Rows, LatBottom, LatTop", Vector) = (392, 168, -60, 81)
        _SelectedRegionId ("Selected Region ID", Float) = -1
        _HoveredRegionId ("Hovered Region ID", Float) = -1
        _WaterTex ("Oyunun Ocean2 Deniz Katmani", 2D) = "black" {}
        _ReliefTex ("Oyunun Dag Roleyfi Katmani", 2D) = "black" {}
        _WaterStrength ("Deniz Katman Gucu", Range(0,1)) = 0.653
        _ReliefStrength ("Dag Katman Gucu", Range(0,1)) = 0.042
        _PoliticalInteriorDarkening ("Siyasi Ic Bolge Karartma", Range(0,1)) = 0.43
        _PoliticalEdgeGlow ("Siyasi Kenar Isigi", Range(0,1)) = 0.04
        _PoliticalGlowWidth ("Kenar Yayilimi", Float) = 16
        [HideInInspector] _MapLayerUv ("Atlas UV", Vector) = (1.002765,1.044444,-0.00138249,0)
        [HideInInspector] _TurkeyOwnerTex ("Turkey Owner", 2D) = "black" {}
        [HideInInspector] _TurkeyRegionTex ("Turkey Region", 2D) = "black" {}
        [HideInInspector] _TurkeyGrid ("Turkey Grid", Vector) = (0,0,0,0)
        [HideInInspector] _TurkeyRect ("Turkey Detail Rect", Vector) = (0,0,0,0)
        _CountryBorderWidth ("Country Border Width", Range(0.05, 0.35)) = 0.12
        _RegionBorderWidth ("Region Border Width", Range(0.02, 0.20)) = 0.045
        _RegionBorderAlpha ("Region Border Alpha", Range(0, 1)) = 0.85
    }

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
            #include "HexWorldCommon.cginc"
            fixed4 frag(v2f_img input) : SV_Target
            {
                HexEvalResult h = EvaluatePointyHex(input.uv.x, input.uv.y);
                float3 color = h.isLand > 0.5 ? HexProvinceColor(h) : float3(21.0/255.0,38.0/255.0,66.0/255.0);
                return fixed4(color,1);
            }
            ENDCG
        }
    }
}
