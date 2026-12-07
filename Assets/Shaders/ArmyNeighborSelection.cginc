// Compact province table shares the existing map-mode index texture.
sampler2D _ArmyNeighborData;
float _ArmyNeighborEnabled, _ArmyNeighborGlowRatio;

float4 armyNeighborSample(float2 provinceUv)
{
    if (_ArmyNeighborEnabled < .5) return 0;
    float2 index = round(tex2Dlod(_ProvinceModeIndex, float4(provinceUv, 0, 0)).rg * 255.0);
    float2 tableUv = (index + .5) / 256.0;
    return tex2Dlod(_ArmyNeighborData, float4(tableUv, 0, 0));
}

float armyNeighborGlow(float2 provinceUv)
{
    return armyNeighborSample(provinceUv).r * saturate(_SelTint) *
        clamp(_ArmyNeighborGlowRatio, 0.0, .9);
}

bool armyNeighborMarked(float2 provinceUv)
{
    return armyNeighborSample(provinceUv).a > .5;
}
