Shader "BrokenTracks/GroundSurface"
{
    Properties
    {
        [MainTexture] _BaseMap ("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor ("Base Color", Color) = (0.34, 0.40, 0.26, 1)

        [Header(Shore)]
        _ShoreMap ("Shore Map", 2D) = "white" {}
        _ShoreColor ("Shore Color", Color) = (0.40, 0.36, 0.28, 1)

        _Smoothness ("Smoothness", Range(0, 1)) = 0.08

        [Header(Shading)]
        _AmbientBoost ("Ambient Boost", Range(0, 2)) = 0.35
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "RenderPipeline" = "UniversalPipeline"
        }

        Pass
        {
            Name "GroundForward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            TEXTURE2D(_ShoreMap);
            SAMPLER(sampler_ShoreMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _ShoreMap_ST;
                half4 _BaseColor;
                half4 _ShoreColor;
                float _Smoothness;
                float _AmbientBoost;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                // 顶点色的 alpha 表示「岸边程度」：0 草地，1 湿岸
                float4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uvBase : TEXCOORD0;
                float2 uvShore : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
                float3 positionWS : TEXCOORD3;
                float shoreT : TEXCOORD4;
                float fogCoord : TEXCOORD5;
            };

            Varyings vert (Attributes v)
            {
                Varyings o;

                VertexPositionInputs p = GetVertexPositionInputs(v.positionOS.xyz);
                VertexNormalInputs n = GetVertexNormalInputs(v.normalOS);

                o.positionCS = p.positionCS;
                o.positionWS = p.positionWS;
                o.normalWS = n.normalWS;
                o.uvBase = TRANSFORM_TEX(v.uv, _BaseMap);
                o.uvShore = TRANSFORM_TEX(v.uv, _ShoreMap);
                o.shoreT = saturate(v.color.a);
                o.fogCoord = ComputeFogFactor(p.positionCS.z);

                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uvBase).rgb;
                half3 baseCol = albedo * _BaseColor.rgb;

                // 岸边用自己的一套贴图和颜色，不是把草地调暗
                half3 shoreAlbedo = SAMPLE_TEXTURE2D(_ShoreMap, sampler_ShoreMap, i.uvShore).rgb;
                half3 shoreCol = shoreAlbedo * _ShoreColor.rgb;

                baseCol = lerp(baseCol, shoreCol, i.shoreT);

                Light mainLight = GetMainLight();

                half3 normalWS = normalize(i.normalWS);
                half ndl = saturate(dot(normalWS, mainLight.direction));

                // 球谐环境光。少了这一项背光面会直接压到接近全黑，
                // 而 URP Lit 是有环境光的，两边观感会对不上
                half3 ambient = SampleSH(normalWS);

                half3 color = baseCol * (mainLight.color * ndl + ambient * _AmbientBoost + _AmbientBoost * 0.25);
                color += mainLight.color * ndl * 0.06;

                color = MixFog(color, i.fogCoord);

                return half4(color, 1.0);
            }
            ENDHLSL
        }

        // 阴影投射，否则地面不会挡住太阳
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half4 _ShoreColor;
                float _Smoothness;
                float _AmbientBoost;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings vert (Attributes v)
            {
                Varyings o;

                // 必须复用 URP 的阴影偏移，否则会自阴影走样
                float3 positionWS = TransformObjectToWorld(v.positionOS.xyz);

                o.positionCS = ApplyShadowBias(positionWS, v.normalOS, _LightDirection);

                #if UNITY_REVERSED_Z
                    o.positionCS.z = min(o.positionCS.z, o.positionCS.w * UNITY_NEAR_CLIP_VALUE);
                #else
                    o.positionCS.z = max(o.positionCS.z, o.positionCS.w * UNITY_NEAR_CLIP_VALUE);
                #endif

                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }
    }

    FallBack "Universal Render Pipeline/Lit"
}
