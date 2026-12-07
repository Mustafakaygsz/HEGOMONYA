#ifndef HEGOMONYA_MAP_MODE_PALETTE
#define HEGOMONYA_MAP_MODE_PALETTE
            #if MAP_VIEW_MODE != 0
            sampler2D _MapModeData;

            float3 mapModeRamp(float t, float3 low, float3 middle, float3 high)
            {
                return t < 0.5 ? lerp(low, middle, t * 2.0) : lerp(middle, high, (t - 0.5) * 2.0);
            }

            // Oklab: esit iliski adimlari esit algisal aciklik farki uretir.
            // Her iki ucun L degeri ayni; +100 ve -100 en koyu tonlardir.
            // Donusum: https://bottosson.github.io/posts/oklab/ (public domain).
            float3 diplomaticRelationColor(float intensity, bool hostile)
            {
                float3 endpoint = hostile ? float3(0.36, 0.12, 0.055)
                                          : float3(0.36, -0.075, 0.06);
                float3 lab = lerp(float3(0.93, 0.0, 0.0), endpoint, saturate(intensity));
                float3 lms = float3(
                    lab.x + 0.3963377774 * lab.y + 0.2158037573 * lab.z,
                    lab.x - 0.1055613458 * lab.y - 0.0638541728 * lab.z,
                    lab.x - 0.0894841775 * lab.y - 1.2914855480 * lab.z);
                lms = lms * lms * lms;
                float3 rgb = saturate(float3(
                     4.0767416621 * lms.x - 3.3077115913 * lms.y + 0.2309699292 * lms.z,
                    -1.2684380046 * lms.x + 2.6097574011 * lms.y - 0.3413193965 * lms.z,
                    -0.0041960863 * lms.x - 0.7034186147 * lms.y + 1.7076147010 * lms.z));
                #if defined(UNITY_COLORSPACE_GAMMA)
                    return max(1.055 * pow(max(rgb, 0.0), 0.416666667) - 0.055, 0.0);
                #else
                    return rgb;
                #endif
            }

            float3 mapModeColor(float4 data)
            {
                #if MAP_VIEW_MODE == 1
                    return mapModeRamp(data.r, float3(0.96,0.90,0.66), float3(0.39,0.68,0.34), float3(0.015,0.24,0.14));
                #elif MAP_VIEW_MODE == 2
                    return mapModeRamp(data.r, float3(0.91,0.90,0.85), float3(0.67,0.43,0.20), float3(1.0,0.79,0.12));
                #elif MAP_VIEW_MODE == 3
                    if (data.b < 0.5) return float3(0.28,0.29,0.31);
                    return mapModeRamp(data.r, float3(0.76,0.66,0.56), float3(0.98,0.53,0.24), float3(1.0,0.055,0.015));
                #elif MAP_VIEW_MODE == 4
                    return float3(0.70,0.72,0.66);
                #elif MAP_VIEW_MODE == 6
                    float peaceState = round(data.g * 255.0);
                    if (peaceState == 2.0) return lerp(float3(0.88,0.40,0.34), float3(0.72,0.23,0.20), data.r);
                    if (peaceState == 1.0) return mapModeRamp(data.r, float3(0.98,0.92,0.60), float3(0.96,0.75,0.27), float3(0.88,0.58,0.12));
                    return lerp(float3(0.19,0.27,0.40), float3(0.13,0.20,0.32), data.r);
                #elif MAP_VIEW_MODE == 5
                    float category = round(data.g * 255.0);
                    float relationByte = round(data.r * 255.0);
                    // Byte aktarimindaki yuvarlamayi geri al: tam 100 esit adim.
                    float relation = round((relationByte - 128.0) * (100.0 / 127.0));
                    if (category == 1.0) return float3(0.12,0.37,0.96);
                    if (category == 3.0) return float3(0.43,0.27,0.68);

                    // Savaş durumu ilişki skoru nötr görünse bile kırmızı kalır;
                    // daha düşük ilişkiler kırmızıyı kademeli olarak koyulaştırır.
                    if (category == 2.0)
                    {
                        float hostility = max(saturate(-relation / 100.0), 0.55);
                        return diplomaticRelationColor(hostility, true);
                    }
                    return diplomaticRelationColor(abs(relation) / 100.0, relation < 0.0);
                #else
                    return float3(1,1,1);
                #endif
            }
            #endif

#endif
