// World-in-Miniature twin of VRDirector/PointCloud: draws view-facing point quads
// clipped strictly to the 3D black diorama box (and optional ceiling-cut plane),
// while preserving WorldState color modes (Photo / Height / Depth) computed in
// canonical 1:1 coordinates.
Shader "VRDirector/MiniaturePointCloud"
{
    Properties
    {
        _SizeScale ("Size multiplier for per-point sizes", Float) = 1
        _SizePerMeter ("Point size per meter from capture camera", Float) = 0.003
        _MinSize ("Minimum point size (m)", Float) = 0.002
        _CaptureOrigin ("Capture camera position (object space)", Vector) = (0, 1.5, 0, 0)
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-480" }

        Pass
        {
            Name "MiniaturePointCloud"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _SizeScale;
                float _SizePerMeter;
                float _MinSize;
                float4 _CaptureOrigin;
            CBUFFER_END

            // WorldState color mode globals.
            float _VRDColorMode;
            float _VRDHeightMax;
            float _VRDDepthMax;

            // Miniature clipping globals.
            float4x4 _VRDMiniBoxInvMatrix;
            float4 _VRDMiniBoxHalfExtents;
            float4x4 _VRDMiniWorldInvMatrix;
            float _VRDMiniCeilingCutEnabled;
            float _VRDMiniCeilingMaxY;

            half3 Turbo(float t)
            {
                const float4 kR4 = float4(0.13572138, 4.61539260, -42.66032258, 132.13108234);
                const float4 kG4 = float4(0.09140261, 2.19418839, 4.84296658, -14.18503333);
                const float4 kB4 = float4(0.10667330, 12.64194608, -60.58204836, 110.36276771);
                const float2 kR2 = float2(-152.94239396, 59.28637943);
                const float2 kG2 = float2(4.27729857, 2.82956604);
                const float2 kB2 = float2(-89.90310912, 27.34824973);
                t = saturate(t);
                float4 v4 = float4(1.0, t, t * t, t * t * t);
                float2 v2 = v4.zw * v4.z;
                return half3(dot(v4, kR4) + dot(v2, kR2), dot(v4, kG4) + dot(v2, kG2), dot(v4, kB4) + dot(v2, kB2));
            }

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                float3 corner : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half3 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float3 positionWS = TransformObjectToWorld(v.positionOS.xyz);
                float3 boxLocal = mul(_VRDMiniBoxInvMatrix, float4(positionWS, 1.0)).xyz;
                float3 margin = _VRDMiniBoxHalfExtents.xyz - abs(boxLocal);

                bool culled = min(margin.x, min(margin.y, margin.z)) < 0.0;
                float3 canonPos = mul(_VRDMiniWorldInvMatrix, float4(positionWS, 1.0)).xyz;
                if (_VRDMiniCeilingCutEnabled > 0.5 && canonPos.y > _VRDMiniCeilingMaxY)
                    culled = true;

                if (culled)
                {
                    o.positionCS = float4(2.0, 2.0, 2.0, 1.0); // clipped outside NDC with zero fragment cost
                    return o;
                }

                float objectScale = length(GetObjectToWorldMatrix()._m00_m10_m20);
                float dist = length(v.positionOS.xyz - _CaptureOrigin.xyz);
                float size = v.corner.z > 0 ? v.corner.z * _SizeScale
                                            : max(_SizePerMeter * dist, _MinSize);
                // Keep a tiny floor so distant miniature points stay solid without gaps.
                float halfSize = max(0.5 * objectScale * size, 0.0008);

                float3 positionVS = TransformWorldToView(positionWS);
                positionVS.xy += v.corner.xy * halfSize;
                o.positionCS = TransformWViewToHClip(positionVS);

                half3 color = v.color.rgb;
                if (_VRDColorMode > 0.5 && _VRDColorMode < 1.5)
                    color = Turbo(canonPos.y / max(_VRDHeightMax, 0.01));
                else if (_VRDColorMode > 1.5)
                    color = Turbo(1.0 - length(canonPos - _CaptureOrigin.xyz) / max(_VRDDepthMax, 0.01));

                #if UNITY_COLORSPACE_GAMMA
                    o.color = color;
                #else
                    o.color = SRGBToLinear(color);
                #endif
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                return half4(i.color, 1.0);
            }
            ENDHLSL
        }
    }
}
