// Unlit color shader clipped to the 3D miniature diorama box, used for the
// miniature Catmull-Rom camera path line so it never pokes outside the box when zoomed.
Shader "VRDirector/MiniatureLine"
{
    Properties
    {
        _BaseColor ("Color", Color) = (0.3, 0.85, 1, 1)
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-450" }

        Pass
        {
            Name "MiniatureLine"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
            CBUFFER_END

            float4x4 _VRDMiniBoxInvMatrix;
            float4 _VRDMiniBoxHalfExtents;

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 posWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionWS = posWS;
                o.positionCS = TransformWorldToHClip(posWS);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 boxLocal = mul(_VRDMiniBoxInvMatrix, float4(i.positionWS, 1.0)).xyz;
                float3 margin = _VRDMiniBoxHalfExtents.xyz - abs(boxLocal);
                clip(min(margin.x, min(margin.y, margin.z)));
                return half4(_BaseColor.rgb, 1.0);
            }
            ENDHLSL
        }
    }
}
