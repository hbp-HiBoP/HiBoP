Shader "HBP/Quest/Site Layers"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+2" "HBPQuestComposition"="Peel" }
        Pass
        {
            Name "HBPQuestSiteLayers"
            Tags { "LightMode"="HBPQuestSiteLayers" }
            Cull Off
            ZWrite On
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment SiteFragment
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:SetupSite
            #include "../../Shaders/HBP/Includes/HBPQuestBufferedSites.hlsl"
            void SetupSite() { }
            StructuredBuffer<uint> _VisibleSites;
            SiteVaryings Vert(SiteVertex input)
            {
                SiteVaryings output = (SiteVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                uint index = 0;
                #if UNITY_ANY_INSTANCING_ENABLED
                    index = unity_InstanceID;
                #endif
                ProjectBufferedSite(_VisibleSites[index], input.positionOS.xy, output);
                return output;
            }
            ENDHLSL
        }
    }
}
