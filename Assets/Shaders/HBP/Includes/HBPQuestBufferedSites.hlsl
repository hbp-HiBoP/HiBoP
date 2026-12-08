#include "HBPQuestSiteSphere.hlsl"

struct SiteData { float4 positionRadius; float4 color; };
StructuredBuffer<SiteData> _Sites;
float4x4 _SiteFrame;

void ProjectBufferedSite(uint index, float2 corner, inout SiteVaryings output)
{
    SiteData site = _Sites[index];
    if (site.positionRadius.w <= 0)
    {
        output.positionCS = float4(2, 2, 2, 1);
        return;
    }
    ProjectSite(corner, mul(_SiteFrame, float4(site.positionRadius.xyz, 1)).xyz,
        site.positionRadius.w * length(_SiteFrame._m00_m10_m20), site.color, output);
}
