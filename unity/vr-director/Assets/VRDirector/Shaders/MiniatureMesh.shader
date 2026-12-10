// Unlit double-sided textured mesh shader for the World-in-Miniature copy of
// Puffin depth meshes (and generic Scene-layer meshes).
// Clips every fragment strictly to the 3D diorama box bounds and optional 1:1
// ceiling-cut plane so zoomed-in scenes and distant sky triangles stay neatly
// contained inside the black diorama space.
Shader "VRDirector/MiniatureMesh"
{
    Properties
    {
        _BaseMap ("Texture", 2D) = "white" {}
        _BaseColor ("Color", Color) = (1, 1, 1, 1)
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-480" }

        Pass
        {
            Name "MiniatureMesh"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
            CBUFFER_END

            // Globals updated every frame by MiniatureModeTool.
            float4x4 _VRDMiniBoxInvMatrix;
            float4 _VRDMiniBoxHalfExtents;
            float4x4 _VRDMiniWorldInvMatrix;
            float _VRDMiniCeilingCutEnabled;
            float _VRDMiniCeilingMaxY;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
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
                o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float3 boxLocal = mul(_VRDMiniBoxInvMatrix, float4(i.positionWS, 1.0)).xyz;
                float3 margin = _VRDMiniBoxHalfExtents.xyz - abs(boxLocal);
                clip(min(margin.x, min(margin.y, margin.z)));

                if (_VRDMiniCeilingCutEnabled > 0.5)
                {
                    float canonY = mul(_VRDMiniWorldInvMatrix, float4(i.positionWS, 1.0)).y;
                    clip(_VRDMiniCeilingMaxY - canonY);
                }

                half4 tex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv);
                return half4(tex.rgb * _BaseColor.rgb, 1.0);
            }
            ENDHLSL
        }
    }
}
