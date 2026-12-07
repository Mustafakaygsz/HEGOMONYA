Shader "Hegomonya/HexWorldFlat"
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
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile __ HEX_POPULATION HEX_ECONOMY HEX_MILITARY HEX_BUILDINGS HEX_DIPLOMATIC HEX_PEACE
            #include "UnityCG.cginc"
            #include "HexWorldCommon.cginc"

            float _SelectedRegionId, _HoveredRegionId;
            float _CountryBorderWidth, _RegionBorderWidth, _RegionBorderAlpha;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 wrappedUv = float2(frac(i.uv.x), clamp(i.uv.y, 0.0, 0.9999));
                HexEvalResult h = EvaluatePointyHex(wrappedUv.x, wrappedUv.y);

                float2 uvDx = ddx(i.uv), uvDy = ddy(i.uv);
                fixed3 col = (h.isLand > 0.5)
                    ? SampleLandBaseColor(h, wrappedUv, uvDx, uvDy)
                    : SampleOceanBaseColor(wrappedUv, uvDx, uvDy);

                float fw = max(fwidth(h.minEdgeDist), 0.008);
                float countryWidth = max(_CountryBorderWidth, fw * 1.35);
                float regionWidth = max(_RegionBorderWidth, fw * 0.65);
                float sameOwner = step(abs(h.ownerIdx - h.nOwnerIdx), 0.1);
                float diffReg = step(0.5, abs(h.regId - h.nRegId));

                if (h.isLand > 0.5 && h.nIsLand > 0.5 && sameOwner < 0.5)
                    col = lerp(col, fixed3(0.07, 0.06, 0.06), 1.0 - smoothstep(countryWidth - fw, countryWidth + fw, h.minEdgeDist));
                else if (h.isLand > 0.5 && h.nIsLand < 0.5)
                    col = lerp(col, fixed3(0.05, 0.10, 0.17), 1.0 - smoothstep(countryWidth - fw, countryWidth + fw, h.minEdgeDist));
                else if (h.isLand > 0.5 && h.nIsLand > 0.5 && sameOwner > 0.5 && diffReg > 0.5)
                    col = lerp(col, col * 0.72, (1.0 - smoothstep(regionWidth - fw, regionWidth + fw, h.minEdgeDist)) * _RegionBorderAlpha);
                else if (h.isLand < 0.5 && h.nIsLand < 0.5 && diffReg > 0.5)
                    col = lerp(col, col * 1.24, (1.0 - smoothstep(regionWidth - fw, regionWidth + fw, h.minEdgeDist)) * _RegionBorderAlpha * 0.75);

                col = HexGameplayHighlight(h, col);
                if (_HoveredRegionId >= 0.0 && abs(h.regId - _HoveredRegionId) < 0.5)
                    col = lerp(col, fixed3(1.0, 1.0, 1.0), 0.16);
                if (_SelectedRegionId >= 0.0 && abs(h.regId - _SelectedRegionId) < 0.5)
                    col = lerp(col, fixed3(1.0, 0.95, 0.55), 0.28 + 0.10 * sin(_Time.y * 5.0));

                return fixed4(col, 1.0);
            }
            ENDCG
        }
    }
}
