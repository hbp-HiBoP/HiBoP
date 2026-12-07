#ifndef HBP_QUEST_SITE_SPHERE_INCLUDED
#define HBP_QUEST_SITE_SPHERE_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "HBPQuestPeel.hlsl"

struct SiteVertex
{
    float3 positionOS : POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct SiteVaryings
{
    float4 positionCS : SV_POSITION;
    float2 rayXY : TEXCOORD0;
    nointerpolation float3 centerVS : TEXCOORD1;
    nointerpolation float radius : TEXCOORD2;
    nointerpolation half4 color : COLOR0;
    UNITY_VERTEX_OUTPUT_STEREO
};

void ProjectSite(float2 corner, float3 centerWS, float radius, half4 color, inout SiteVaryings output)
{
    float3 center = TransformWorldToView(centerWS);
    // Project the enclosing box, including spheres crossing the near plane.
    // The asymmetric projection of each eye is applied after constructing its rays.
    float2 side = center.xy + corner * radius;
    float front = max(_ProjectionParams.y, -center.z - radius);
    float back = max(front, -center.z + radius);
    float2 slope = lerp(min(side / front, side / back), max(side / front, side / back), step(0, corner));
    bool ortho = unity_OrthoParams.w != 0;
    output.rayXY = ortho ? side : slope;
    output.positionCS = mul(UNITY_MATRIX_P, float4(ortho ? side : slope * front, -front, 1));
    output.centerVS = center;
    output.radius = radius;
    output.color = color;
}

half4 SiteFragment(SiteVaryings input, out float deviceDepth : SV_Depth) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    bool ortho = unity_OrthoParams.w != 0;
    float3 ray = ortho ? float3(0, 0, -1) : normalize(float3(input.rayXY, -1));
    float3 origin = ortho ? float3(input.rayXY, 0) : 0;
    float3 toCenter = input.centerVS - origin;
    float3 perpendicular = cross(toCenter, ray);
    float discriminant = input.radius * input.radius - dot(perpendicular, perpendicular);
    clip(discriminant);
    float3 hit = origin + ray * (dot(toCenter, ray) - sqrt(max(0, discriminant)));
    clip(-hit.z - _ProjectionParams.y);
    clip(_ProjectionParams.z + hit.z);
    float4 projected = mul(UNITY_MATRIX_P, float4(hit, 1));
    deviceDepth = projected.z / projected.w;
#if !UNITY_REVERSED_Z
    deviceDepth = (deviceDepth - UNITY_NEAR_CLIP_VALUE) / (1.0 - UNITY_NEAR_CLIP_VALUE);
#endif
    return HBP_QuestPeel(input.color, float4(input.positionCS.xy, deviceDepth, 1));
}
#endif
