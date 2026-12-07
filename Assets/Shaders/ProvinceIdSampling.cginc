#ifndef HEGEMONYA_PROVINCE_ID_SAMPLING
#define HEGEMONYA_PROVINCE_ID_SAMPLING

struct ProvinceIdSample
{
    float4 id;
    float2 sampleUv;
    float2 otherUv;
    float gap;
    float2 gradient;
    float hasOther;
};

bool sameProvinceId(float4 a, float4 b)
{
    return all(abs(round(a.rgb * 255) - round(b.rgb * 255)) < 0.5);
}

ProvinceIdSample sampleProvinceId(float2 uv)
{
    float2 size = _IdMap_TexelSize.zw;
    uv.x = _HorizontalWrap > 0.5 ? frac(uv.x) : saturate(uv.x);
    uv.y = saturate(uv.y);
    float2 p = uv * size - 0.5;
    float2 origin = floor(p), t = frac(p);
    float2 coords[4];
    coords[0] = origin; coords[1] = origin + float2(1,0);
    coords[2] = origin + float2(0,1); coords[3] = origin + 1;
    float4 ids[4];
    float weights[4];
    weights[0]=(1-t.x)*(1-t.y); weights[1]=t.x*(1-t.y);
    weights[2]=(1-t.x)*t.y; weights[3]=t.x*t.y;
    float2 gradients[4];
    gradients[0]=float2(t.y-1,t.x-1); gradients[1]=float2(1-t.y,-t.x);
    gradients[2]=float2(-t.y,1-t.x); gradients[3]=float2(t.y,t.x);
    [unroll] for (int i=0;i<4;i++)
    {
        coords[i].x = _HorizontalWrap > 0.5 ? coords[i].x - floor(coords[i].x/size.x)*size.x : clamp(coords[i].x,0,size.x-1);
        coords[i].y = clamp(coords[i].y,0,size.y-1);
        coords[i]=(coords[i]+0.5)/size;
        ids[i]=tex2Dlod(_IdMap,float4(coords[i],0,0));
    }
    ProvinceIdSample result = (ProvinceIdSample)0;
    // One initialized result avoids spurious uninitialized return warnings across shader backends.
    [branch] if (sameProvinceId(ids[0], ids[1]) && sameProvinceId(ids[0], ids[2]) && sameProvinceId(ids[0], ids[3]))
    {
        result.id = ids[0];
        result.sampleUv = coords[0];
        result.otherUv = coords[0];
        result.gap = 2.0;
    }
    else
    {
    float scores[4]; float2 totals[4];
    [unroll] for (int a=0;a<4;a++)
    {
        scores[a]=0; totals[a]=0;
        [unroll] for (int b=0;b<4;b++)
        {
            float same = sameProvinceId(ids[a],ids[b]) ? 1 : 0;
            scores[a] += same*weights[b]; totals[a] += same*gradients[b];
        }
    }
    float4 bestId = ids[0];
    float2 bestUv = coords[0];
    float bestScore = scores[0];
    float2 bestTotal = totals[0];
    [unroll] for (int j = 1; j < 4; j++)
    {
        if (scores[j] > bestScore)
        {
            bestId = ids[j];
            bestUv = coords[j];
            bestScore = scores[j];
            bestTotal = totals[j];
        }
    }
    float2 otherUv = bestUv;
    float otherScore = -1.0;
    float2 otherTotal = bestTotal;
    [unroll] for (int k = 0; k < 4; k++)
    {
        if (!sameProvinceId(ids[k], bestId) && scores[k] > otherScore)
        {
            otherUv = coords[k];
            otherScore = scores[k];
            otherTotal = totals[k];
        }
    }
    result.id = bestId;
    result.sampleUv = bestUv;
    result.otherUv = otherUv;
    result.gap = bestScore - otherScore;
    result.gradient = bestTotal - otherTotal;
    result.hasOther = otherScore >= 0.0 ? 1.0 : 0.0;
    }
    return result;
}
#endif
