// Unlit vertex colors for URP (Poisson surfaces from puffin_fusion/points_to_mesh.py).
// The colors already hold the scene's lighting, so no lights. Both sides drawn.
// Follows the World state color modes (photo / height / depth).
// Single-pass instanced / multiview stereo safe (Galaxy XR).
Shader "VRDirector/VertexColorUnlit"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }
        Pass
        {
            Name "VertexColor"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            ZWrite On

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "VRDColorModes.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half3 color : COLOR;
                float3 positionWS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                // Colors are sRGB bytes; the project renders in linear space.
                #if UNITY_COLORSPACE_GAMMA
                    o.color = v.color.rgb;
                #else
                    o.color = SRGBToLinear(v.color.rgb);
                #endif
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                return half4(VRDModeColor(i.color, i.positionWS), 1);
            }
            ENDHLSL
        }
    }
}
