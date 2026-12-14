// Lightweight stereo-safe Sky-to-Horizon-to-Ground backdrop dome for opaque Mesh and Point Cloud worlds.
// Renders strictly behind scene geometry (ZTest LEqual, ZWrite Off) to eliminate harsh black voids in
// uncaptured skies or under-foot floor gaps.
Shader "VRDirector/BackdropDome"
{
    Properties
    {
        _SkyColor ("Sky Zenith Color", Color) = (0.31, 0.54, 0.80, 1.0)
        _HorizonColor ("Horizon Color", Color) = (0.78, 0.86, 0.93, 1.0)
        _GroundColor ("Ground Color", Color) = (0.31, 0.38, 0.25, 1.0)
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+50" }

        Pass
        {
            Name "VRBackdropDome"
            Tags { "LightMode" = "UniversalForward" }
            Cull Front
            ZWrite Off
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _SkyColor;
                half4 _HorizonColor;
                half4 _GroundColor;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 dir : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.dir = normalize(v.positionOS.xyz);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float h = normalize(i.dir).y;
                half3 col;
                if (h >= 0.0)
                {
                    float t = pow(saturate(h), 0.55);
                    col = lerp(_HorizonColor.rgb, _SkyColor.rgb, t);
                }
                else
                {
                    float t = smoothstep(0.0, 0.22, -h);
                    col = lerp(_HorizonColor.rgb, _GroundColor.rgb, t);
                }
                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }
}
