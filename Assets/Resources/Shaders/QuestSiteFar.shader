Shader "HBP/Quest/Site Far"
{
    Properties { [PerRendererData] _SiteIndex("Site index", Float) = 0 }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+2" "HBPQuestComposition"="Peel" }
        Pass
        {
            Name "HBPQuestSiteFar"
            Tags { "LightMode"="HBPQuestSiteFar" }
            Cull Off
            ZWrite Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment SiteFragment
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nolightprobe nolightmap nolodfade
            #include "../../Shaders/HBP/Includes/HBPQuestBufferedSites.hlsl"
            UNITY_INSTANCING_BUFFER_START(SiteIndices)
                UNITY_DEFINE_INSTANCED_PROP(float, _SiteIndex)
            UNITY_INSTANCING_BUFFER_END(SiteIndices)
            SiteVaryings Vert(SiteVertex input)
            {
                SiteVaryings output = (SiteVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                ProjectBufferedSite((uint)UNITY_ACCESS_INSTANCED_PROP(SiteIndices, _SiteIndex), input.positionOS.xy, output);
                return output;
            }
            ENDHLSL
        }
    }
}
