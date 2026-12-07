// Shared geometry, borders and effects; each map shader compiles its own palette.
            #include "UnityCG.cginc"
            #include "MapSurfaceLayers.cginc"

            sampler2D _IdMap, _PaintTex, _WaterTex, _RiverTex, _ReliefTex, _LakeMask;
            sampler2D _ProvinceModeIndex;
            float4 _IdMap_TexelSize;
            float4 _WaterTex_TexelSize;
            float4 _LakeMask_TexelSize;
            float _SelR, _SelG, _SelB, _HovR, _HovG, _HovB, _SelTint;
            float _SelectionTraceProgress;
            float4 _SelectionTraceCenter;
            #include "ArmyNeighborSelection.cginc"
            float _BorderWidth, _CountryBorderWidth, _InnerBorderAlpha, _CountryBorderAlpha;
            float _HorizontalWrap;
            float _MapVisualDetail;
            #if defined(MAP_TILE_BAKE)
            float4 _MapTileBakeRect;
            #else
            #include "MapTileSampling.cginc"
            #endif


            float _WaterStrength, _RiverStrength, _RiverSimplify, _ReliefStrength;
            float _IntroBorderReveal, _IntroColorProgress, _IntroWaveRadius, _IntroWaveSoftness;
            float _IntroMapAspect;
            float4 _IntroPlayerUv;
            float4 _BorderColor;
            float4 _RiverColor;
            #include "ProvinceIdSampling.cginc"
            #if MAP_VIEW_MODE == 0
            #include "PoliticalMapTheme.cginc"
            #include "OccupationStripes.cginc"
            #endif
            #include "MapHydrology.cginc"

            struct v2f { float4 pos:SV_POSITION; float2 uv:TEXCOORD0; };

            v2f vert(float4 v:POSITION, float2 uv:TEXCOORD0) {
                v2f o; o.pos = UnityObjectToClipPos(v); o.uv = uv;
                #if defined(MAP_TILE_BAKE)
                o.uv = _MapTileBakeRect.xy + uv * _MapTileBakeRect.zw;
                #endif
                return o;
            }

            // Seçili vilayeti bulma
            bool isProv(float4 col, float r, float g, float b) {
                return abs(round(col.r*255.0)-r)<0.1 && abs(round(col.g*255.0)-g)<0.1 && abs(round(col.b*255.0)-b)<0.1;
            }

            // Harita renkleri su vilayetlerini ayirt etmek icin kullanilir.
            // ID/paint texture'lari point kaldigi icin bu kontrol karisim uretmez.
            bool isWater(float3 c) {
                float3 navy = float3(21.0/255.0, 38.0/255.0, 66.0/255.0);
                // PaintTex is an sRGB texture; Unity decodes its samples in Linear projects.
                #if !defined(UNITY_COLORSPACE_GAMMA)
                navy = (navy * (navy * (navy * 0.305306011 + 0.682171111) + 0.012522878));
                #endif
                float tol2 = 0.018 * 0.018;
                float3 dNavy = c - navy;
                return dot(dNavy, dNavy) < tol2;
            }

            // İki piksel arasında ÜLKE / KONTROLÖR sınırı olup olmadığını test eder
            bool isMajorBorder(float4 cA, float4 cB) {
                // Aynı controller aynı alpha ID'sine sahiptir; renkleri farklı olsa bile
                // işgal bölgesi ile ana ülke arasında kalın sınır çizilmez.
                return abs(cA.a - cB.a) > 0.003;
            }



            #include "MapModePalette.cginc"

            float4 mapBaseColor(float2 uv, float2 uvDx, float2 uvDy, ProvinceIdSample smoothId,
                float4 basePaintCol, float isLakePixel)
            {
                float4 idCol = smoothId.id;
                bool isLandPixel = !isWater(basePaintCol.rgb);
                float4 finalCol = basePaintCol;
                if (!isLandPixel)
                    finalCol.rgb = mapWaterColor(uv, finalCol.rgb, uvDx, uvDy);

                // Yesil maske province'i bolmeden tekil gol piksellerini su olarak cizer.

                #if MAP_VIEW_MODE != 0
                // The ID contour picks the same province for fills, borders and thematic data.
                float2 slot = round(tex2Dlod(_ProvinceModeIndex, float4(smoothId.sampleUv,0,0)).rg * 255.0);
                float4 modeData = tex2Dlod(_MapModeData, float4((slot + 0.5) / 256.0,0,0));
                if (modeData.a > 0.5)
                {
                    finalCol.rgb = mapModeColor(modeData);
                }
                #endif

                if (isLakePixel > 0.5)
                    finalCol = float4(mapLakeColor(uv), 1);

                // 1. Arkaplan
                if (idCol.r < 0.01 && idCol.g < 0.01 && idCol.b < 0.01 && isLakePixel < 0.5)
                    return float4(0.05, 0.07, 0.13, 1);

                #if MAP_VIEW_MODE == 0
                if (isLakePixel < 0.5 && isLandPixel)
                {
                    finalCol.rgb = occupationStripes(finalCol.rgb, uv, smoothId.sampleUv, uvDx, uvDy);
                    finalCol.rgb = _MapVisualDetail < 0.5 ? saturate(finalCol.rgb * (1.0 - saturate(_PoliticalInteriorDarkening))) :
                        politicalMapTheme(finalCol.rgb, uv, basePaintCol.a);
                }
                #endif

                if (_MapVisualDetail > 0.5 && isLakePixel < 0.5 && isLandPixel && _ReliefStrength > 0.001)
                {
                    // Siyasi ve tematik renkleri koruyan nötr yükselti gölgesi.
                    float4 reliefFx = tex2Dgrad(_ReliefTex, uv, uvDx, uvDy);
                    finalCol.rgb = mapMountainReliefColor(finalCol.rgb, reliefFx, _ReliefStrength);
                }

                if (_MapVisualDetail > 0.5 && _RiverStrength > 0.001 && isLakePixel < 0.5 && isLandPixel)
                {
                    finalCol.rgb = mapRiverColor(uv, finalCol.rgb);
                }

                return finalCol;
            }

            float4 frag(v2f i) : SV_Target {
                float2 uv = i.uv;
                float2 uvDx = ddx(uv), uvDy = ddy(uv);
                #if !defined(MAP_TILE_BAKE)
                float4 cached = 0;
                bool cacheHit = mapCachedColor(uv, cached);
                // With no live outlines/highlights the far map needs only its cached image.
                [branch] if (cacheHit && _IntroColorProgress >= 1.0 && _SelR < 0 && _HovR < 0 &&
                    _ArmyNeighborEnabled < 0.5 && _BorderColor.a * max(_CountryBorderAlpha, _InnerBorderAlpha) * _IntroBorderReveal < 0.0001)
                    return float4(cached.rgb, 1);
                #endif
                
                // One contour reconstruction for both fills and strokes.
                ProvinceIdSample smoothId = sampleProvinceId(uv);
                float4 idCol = smoothId.id;
                float4 basePaintCol = tex2Dlod(_PaintTex, float4(smoothId.sampleUv,0,0));
                bool isLandPixel = !isWater(basePaintCol.rgb);
                float isLakePixel = mapLakeAt(uv);
                float4 finalCol;
                #if defined(MAP_TILE_BAKE)
                finalCol = mapBaseColor(uv, uvDx, uvDy, smoothId, basePaintCol, isLakePixel);
                // Controller metadata rejects filtered colours crossing an ownership boundary.
                return float4(finalCol.rgb, basePaintCol.a);
                #else
                // Stay below half an 8-bit controller step while tolerating mobile filtering precision.
                [branch] if (cacheHit && smoothId.hasOther < 0.5 && abs(cached.a - basePaintCol.a) < 0.0018)
                    finalCol = float4(cached.rgb, isLakePixel > 0.5 ? 1 : basePaintCol.a);
                else
                    finalCol = mapBaseColor(uv, uvDx, uvDy, smoothId, basePaintCol, isLakePixel);
                if (idCol.r < 0.01 && idCol.g < 0.01 && idCol.b < 0.01 && isLakePixel < 0.5)
                    return float4(0.05, 0.07, 0.13, 1);

                // Rölyefi koruyan nötr mat taban; siyasi renkler başkentten yayılır.
                // Tamamlandığında bu hesap atlanır ve normal harita rengi aynen korunur.
                if (_IntroColorProgress < 1.0)
                {
                    float3 fullColor = finalCol.rgb;
                    float luma = dot(fullColor, float3(0.2126, 0.7152, 0.0722));
                    float3 matteBase = lerp(luma.xxx * 0.88 + 0.08, fullColor, 0.10);
                    // Su kimliği rölyef/texture karışımından önceki paint verisinden okunur.
                    if (!isLandPixel || isLakePixel > 0.5)
                        matteBase = fullColor * 0.82;
                    float dx = uv.x - _IntroPlayerUv.x;
                    if (_HorizontalWrap > 0.5) dx = frac(dx + 0.5) - 0.5;
                    float distanceFromPlayer = length(float2(dx * _IntroMapAspect, uv.y - _IntroPlayerUv.y));
                    float softness = max(0.01, _IntroWaveSoftness);
                    float waveFactor = (1.0 - smoothstep(_IntroWaveRadius - softness,
                        _IntroWaveRadius + softness, distanceFromPlayer)) *
                        smoothstep(0.0, softness, _IntroWaveRadius);
                    finalCol.rgb = lerp(matteBase, fullColor,
                        saturate(max(waveFactor, _IntroColorProgress)));
                }

                // Göl piksellerinde vilayet sınırı ve seçim vurgusu çizilmez.
                if (isLakePixel > 0.5) return finalCol;

                // 2. Hover ve Seçim Efektleri
                if (isProv(idCol, _SelR, _SelG, _SelB))
                    finalCol.rgb = lerp(finalCol.rgb, float3(1, .93, .76), saturate(_SelTint) * .34);
                else
                {
                    float neighbor = armyNeighborGlow(smoothId.sampleUv) * .3;
                    float hover = isProv(idCol, _HovR, _HovG, _HovB) ? min(.04, saturate(_SelTint) * .16) : 0;
                    float3 highlight = neighbor > 0 ? float3(1, .94, .80) : float3(1,1,1);
                    finalCol.rgb = lerp(finalCol.rgb, highlight, max(neighbor, hover));
                }

                // Stroke the reconstructed coverage boundary, never a separate
                // simplified polyline or a point-sampled staircase.
                {
                    // Gradients were captured before per-pixel cache and lake branches.
                    float2 dpx = uvDx * _IdMap_TexelSize.zw;
                    float2 dpy = uvDy * _IdMap_TexelSize.zw;
                    float fwU = abs(uvDx.x) + abs(uvDy.x);
                    [branch] if (smoothId.hasOther > 0.5)
                    {
                    float4 otherPaint = tex2Dlod(_PaintTex, float4(smoothId.otherUv,0,0));
                    float2 screenGradient = float2(dot(smoothId.gradient, dpx), dot(smoothId.gradient, dpy));
                    float distancePixels = smoothId.gap / max(length(screenGradient),0.00001);
                    bool major = isMajorBorder(basePaintCol,otherPaint);
                    float width = major ? _CountryBorderWidth : _BorderWidth;
                    float opacity = major ? _CountryBorderAlpha : _InnerBorderAlpha;
                    float stroke = width > 0 ? (1-smoothstep(max(0,width-0.5),width+0.5,distancePixels)) : 0;
                    float seam = min(frac(uv.x),1-frac(uv.x));
                    float seamMask = _HorizontalWrap > 0.5 ? step(max(_IdMap_TexelSize.x*2,fwU*2),seam) : 1;
                    finalCol.rgb = lerp(finalCol.rgb,_BorderColor.rgb,stroke*opacity*_BorderColor.a*seamMask*
                        saturate(_IntroBorderReveal));
                    if (distancePixels < 3)
                    {
                        float4 otherId = tex2Dlod(_IdMap, float4(smoothId.otherUv, 0, 0));
                        bool selectedHere = isProv(idCol, _SelR, _SelG, _SelB);
                        bool selectedOther = isProv(otherId, _SelR, _SelG, _SelB);
                        bool selectedEdge = selectedHere != selectedOther;
                        if (selectedEdge)
                        {
                            float2 selectedUv = selectedHere ? smoothId.sampleUv : smoothId.otherUv;
                            float2 delta = selectedUv - _SelectionTraceCenter.xy;
                            if (_HorizontalWrap > .5) delta.x = frac(delta.x + .5) - .5;
                            delta *= _IdMap_TexelSize.zw;
                            float phase = frac(atan2(delta.x, delta.y) / 6.2831853 + 1);
                            float reveal = _SelectionTraceProgress >= 1 ? 1 :
                                1 - smoothstep(_SelectionTraceProgress - .008,
                                    _SelectionTraceProgress + .008, phase);
                            float selectedStroke = 1 - smoothstep(1, 2, distancePixels);
                            finalCol.rgb = lerp(finalCol.rgb, float3(1, .72, .26),
                                selectedStroke * reveal * seamMask * saturate(_IntroBorderReveal) * .92);
                        }
                        if (_ArmyNeighborEnabled > .5 && !selectedEdge)
                        {
                            bool areaHere = selectedHere || armyNeighborMarked(smoothId.sampleUv);
                            bool areaOther = selectedOther || armyNeighborMarked(smoothId.otherUv);
                            if (areaHere != areaOther)
                            {
                                float outerStroke = 1 - smoothstep(.35, 1.1, distancePixels);
                                finalCol.rgb = lerp(finalCol.rgb, float3(1, .69, .22),
                                    outerStroke * seamMask * saturate(_IntroBorderReveal) * .84);
                            }
                        }
                    }
                    }
                }
                return finalCol;
                #endif
            }
