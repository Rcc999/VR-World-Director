// Interior pure-black backdrop for the World-in-Miniature diorama box.
// Applied to a unit cube scaled to the diorama box dimensions with Cull Front so
// only the interior far walls behind the miniature render from any viewing angle:
// the faces nearest your eyes stay automatically open so you can look and reach
// inside from any side while the 1:1 scene behind the miniature is cleanly occluded.
//
// Renders at Queue = Transparent-490 (2510): after 1:1 opaque geometry (2000) and
// 1:1 Gaussian splats (BeforeRenderingTransparents), before miniature geometry (2520)
// and miniature cameras/UI (2550+). Uses ZTest LEqual + ZWrite On so hands reaching
// in front of the far walls stay visible.
Shader "VRDirector/MiniatureBackdrop"
{
    Properties
    {
        _BaseColor ("Interior Color", Color) = (0.0, 0.0, 0.0, 1.0)
        _GridColor ("Floor Grid Color", Color) = (0.06, 0.11, 0.15, 1.0)
        _GridCells ("Floor Grid Subdivisions", Float) = 8.0
        _GridWidth ("Floor Grid Line Width", Float) = 0.018
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-490" }

        Pass
        {
            Name "MiniatureBackdrop"
            Tags { "LightMode" = "UniversalForward" }
            Cull Front
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half4 _GridColor;
                float _GridCells;
                float _GridWidth;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionOS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.positionOS = v.positionOS.xyz;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half3 col = _BaseColor.rgb;

                // Subtle grid only on the interior floor (y = -0.5) for stereo depth cues.
                if (i.positionOS.y < -0.495 && _GridCells > 0.5)
                {
                    float2 uv = (i.positionOS.xz + 0.5) * _GridCells;
                    float2 grid = abs(frac(uv - 0.5) - 0.5);
                    float lineDist = min(grid.x, grid.y);
                    float mask = 1.0 - smoothstep(_GridWidth * 0.5, _GridWidth, lineDist);
                    // Fade gently toward the box edges so the frame rim reads cleanly.
                    float edge = min(0.5 - abs(i.positionOS.x), 0.5 - abs(i.positionOS.z));
                    float edgeFade = smoothstep(0.0, 0.04, edge);
                    col = lerp(col, _GridColor.rgb, mask * edgeFade);
                }

                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }
}
