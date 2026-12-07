Shader "Hegomonya/HexWorldGlobe"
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
        _SunDir ("Sun Direction", Vector) = (-0.45, 0.35, 0.82, 0)
        _AtmosphereColor ("Atmosphere Rim", Color) = (0.43, 0.72, 1.0, 1.0)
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
        _RegionBorderAlpha ("Region Border Visibility", Range(0, 1)) = 0.65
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

            float _SelectedRegionId, _RegionBorderAlpha;
            float4 _SunDir;
            fixed4 _AtmosphereColor;

            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; };
            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 objPos : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                float3 viewDir : TEXCOORD2;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.objPos = normalize(v.vertex.xyz);
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.viewDir = normalize(_WorldSpaceCameraPos - mul(unity_ObjectToWorld, v.vertex).xyz);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 p = normalize(i.objPos);
                float latDeg = degrees(asin(clamp(p.y, -1.0, 1.0)));
                float lonRad = atan2(p.x, -p.z);
                float lonDeg = degrees(lonRad);

                float ndotl = saturate(dot(normalize(i.worldNormal), normalize(_SunDir.xyz)));
                float ndotv = saturate(dot(normalize(i.worldNormal), normalize(i.viewDir)));
                float rimGlow = pow(saturate((0.35 - ndotv) / 0.35), 2.0) * 0.45;

                float u = frac((lonDeg + 180.0) / 360.0);
                float v = (latDeg - _GridParams.z) / (_GridParams.w - _GridParams.z);

                float2 mapUv = float2(u, v);
                float2 uvDx = ddx(mapUv), uvDy = ddy(mapUv);
                uvDx.x -= round(uvDx.x); uvDy.x -= round(uvDy.x);

                // Seamless, organic non-clickable Polar Regions (no pasted/blocky cap!)
                if (latDeg > _GridParams.w || latDeg < _GridParams.z)
                {
                    // Project pole onto tangent plane so ice textures never pinch at the pole
                    float2 polePlane = p.xz * 7.5;
                    float n1 = HexNoise(polePlane);
                    float n2 = HexNoise(polePlane * 2.3 + 11.4);
                    float iceDetail = n1 * 0.65 + n2 * 0.35;

                    if (latDeg > _GridParams.w)
                    {
                        // Arctic Sea: smooth blend from ocean into floating sea-ice pack around North Pole
                        float distFromEdge = (latDeg - _GridParams.w) / (90.0 - _GridParams.w);
                        float iceMask = smoothstep(0.18, 0.58, distFromEdge + (iceDetail - 0.5) * 0.42);
                        fixed3 arcticOcean = SampleOceanBaseColor(float2(u, 1.0), uvDx, uvDy);
                        fixed3 arcticIce = lerp(fixed3(0.76, 0.86, 0.94), fixed3(0.92, 0.96, 0.99), iceDetail);
                        fixed3 colP = lerp(arcticOcean, arcticIce, iceMask);
                        return fixed4(lerp(colP * (0.60 + 0.44 * ndotl), _AtmosphereColor.rgb, rimGlow), 1.0);
                    }
                    else
                    {
                        // Antarctica: Southern Ocean transitioning organically into the snow-white Antarctic continent
                        float distFromEdge = (_GridParams.z - latDeg) / (90.0 + _GridParams.z);
                        float coastNoise = (n1 - 0.5) * 0.28 + (n2 - 0.5) * 0.14;
                        float continentMask = smoothstep(0.28, 0.36, distFromEdge + coastNoise);
                        float coastLine = smoothstep(0.25, 0.30, distFromEdge + coastNoise) * (1.0 - continentMask);
                        fixed3 southOcean = SampleOceanBaseColor(float2(u, 0.0), uvDx, uvDy);
                        fixed3 antarctica = lerp(fixed3(0.80, 0.87, 0.94), fixed3(0.95, 0.97, 1.0), iceDetail);
                        fixed3 colP = lerp(southOcean, antarctica, continentMask);
                        colP = lerp(colP, southOcean * 1.15, coastLine * 0.65);
                        return fixed4(lerp(colP * (0.62 + 0.42 * ndotl), _AtmosphereColor.rgb, rimGlow), 1.0);
                    }
                }

                HexEvalResult h = EvaluatePointyHex(u, v);

                fixed3 col = (h.isLand > 0.5)
                    ? SampleLandBaseColor(h, mapUv, uvDx, uvDy)
                    : SampleOceanBaseColor(mapUv, uvDx, uvDy);

                float fw = max(fwidth(h.minEdgeDist), 0.008);
                float countryWidth = max(0.10, fw * 1.35);
                float sameOwner = step(abs(h.ownerIdx - h.nOwnerIdx), 0.1);
                float diffReg = step(0.5, abs(h.regId - h.nRegId));
                if (h.isLand > 0.5 && (h.nIsLand < 0.5 || sameOwner < 0.5))
                    col = lerp(col, fixed3(0.055, 0.065, 0.075), 1.0 - smoothstep(countryWidth - fw, countryWidth + fw, h.minEdgeDist));
                else if (h.isLand > 0.5 && h.nIsLand > 0.5 && sameOwner > 0.5 && diffReg > 0.5)
                    col = lerp(col, col * 0.72, (1.0 - smoothstep(0.045 - fw, 0.045 + fw, h.minEdgeDist)) * _RegionBorderAlpha);
                else if (h.isLand < 0.5 && h.nIsLand < 0.5 && diffReg > 0.5)
                    col = lerp(col, col * 1.20, (1.0 - smoothstep(0.045 - fw, 0.045 + fw, h.minEdgeDist)) * _RegionBorderAlpha * 0.65);

                col = HexGameplayHighlight(h, col);
                if (_SelectedRegionId >= 0.0 && abs(h.regId - _SelectedRegionId) < 0.5)
                    col = lerp(col, fixed3(1.0, 0.96, 0.65), 0.35);

                return fixed4(lerp(col * (0.58 + 0.48 * ndotl), _AtmosphereColor.rgb, rimGlow), 1.0);
            }
            ENDCG
        }
    }
}
