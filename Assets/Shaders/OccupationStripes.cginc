#ifndef HEGOMONYA_OCCUPATION_STRIPES
#define HEGOMONYA_OCCUPATION_STRIPES

sampler2D _OccupationData;
float _OccupationStripeSpacing, _OccupationStripeWidth, _OccupationStripeOpacity;
float _HasOccupation;

float3 occupationStripes(float3 color, float2 uv, float2 provinceUv, float2 uvDx, float2 uvDy)
{
    // Derivatives stay outside the uniform branch for GLES/Vulkan compatibility.
    float spacing = max(4.0, _OccupationStripeSpacing);
    float phase = uv.x * max(1.0, round(_IdMap_TexelSize.z / spacing)) -
        uv.y * _IdMap_TexelSize.w / spacing;
    float2 phaseGradient = float2(max(1.0, round(_IdMap_TexelSize.z / spacing)), -_IdMap_TexelSize.w / spacing);
    float footprint = max(abs(dot(phaseGradient, uvDx)) + abs(dot(phaseGradient, uvDy)), 0.0001);
    float3 result = color;
    [branch] if (_HasOccupation > 0.5 && _OccupationStripeOpacity > 0.0)
    {
    float2 slot = round(tex2Dlod(_ProvinceModeIndex, float4(provinceUv, 0, 0)).rg * 255.0);
    float4 occupation = tex2Dlod(_OccupationData, float4((slot + 0.5) / 256.0, 0, 0));
    occupation.a *= step(0.5, slot.x + slot.y);
    // Map-anchored diagonals stay aligned across provinces and the horizontal wrap seam.
    float distance = abs(frac(phase + 0.5) - 0.5);
    float halfWidth = saturate(_OccupationStripeWidth) * 0.5;
    float stripe = 1.0 - smoothstep(halfWidth - footprint * 0.5,
        halfWidth + footprint * 0.5, distance);
    // Fade subpixel stripes before they can shimmer at distant zoom levels.
    stripe *= 1.0 - smoothstep(0.3, 0.65, footprint);
    result = lerp(color, occupation.rgb, stripe * occupation.a * saturate(_OccupationStripeOpacity));
    }
    return result;
}
float3 occupationStripes(float3 color, float2 uv, float2 provinceUv)
{
    return occupationStripes(color, uv, provinceUv, ddx(uv), ddy(uv));
}
#endif
