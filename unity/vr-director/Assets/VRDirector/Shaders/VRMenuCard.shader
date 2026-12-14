// Anti-aliased SDF rounded-rectangle card with crisp hairline border for VR Director spatial menus.
// Stereo Single-Pass Instanced / Multiview safe; renders just before TextMeshPro (Queue = Transparent-10)
// with ZWrite On so text and front elements sort cleanly on top without z-fighting.
Shader "VRDirector/MenuCard"
{
    Properties
    {
        _FillColor ("Fill Color", Color) = (0.051, 0.071, 0.102, 1.0)
        _BorderColor ("Border Color", Color) = (0.169, 0.216, 0.294, 1.0)
        _Size ("Card Size (m)", Vector) = (0.14, 0.04, 0, 0)
        _Radius ("Corner Radius (m)", Float) = 0.008
        _Border ("Border Width (m)", Float) = 0.0014
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-10" }

        Pass
        {
            Name "VRMenuCard"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _FillColor;
                half4 _BorderColor;
                float4 _Size;
                float _Radius;
                float _Border;
            CBUFFER_END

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
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float2 halfSize = max(_Size.xy * 0.5, float2(0.001, 0.001));
                float r = clamp(_Radius, 0.0, min(halfSize.x, halfSize.y));
                float2 p = (i.uv - 0.5) * (halfSize * 2.0);
                float2 q = abs(p) - (halfSize - r);
                float dist = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;

                float aa = max(fwidth(dist), 0.0002);
                float outerAlpha = 1.0 - smoothstep(-aa, aa, dist);
                clip(outerAlpha - 0.02);

                float borderMask = 1.0 - smoothstep(-_Border - aa, -_Border + aa, dist);
                half3 rgb = lerp(_BorderColor.rgb, _FillColor.rgb, borderMask);
                // Whisper-subtle top-edge sheen in linear space for depth without washing out obsidian panels.
                float sheen = saturate((i.uv.y - 0.65) * 2.8) * 0.012;
                rgb = saturate(rgb + sheen);

                return half4(rgb, outerAlpha * _FillColor.a);
            }
            ENDHLSL
        }
    }
}
