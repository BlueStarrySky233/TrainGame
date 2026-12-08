Shader "BrokenTracks/ShoreOverlay"
{
    Properties
    {
        [MainTexture] _BaseMap ("Shore Map", 2D) = "white" {}
        [MainColor] _BaseColor ("Shore Color", Color) = (0.40, 0.36, 0.28, 1)
        _AmbientBoost ("Ambient Boost", Range(0, 2)) = 0.7
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Geometry+1"
            "RenderPipeline" = "UniversalPipeline"
        }

        Pass
        {
            Name "ShoreForward"
            Tags { "LightMode" = "UniversalForward" }

            // 顶点色的 alpha 就是岸边程度，逐顶点插值出来是平滑的，
            // 不会像按三角形分类那样出现直角台阶
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual

            // 和地形共面，靠一点多边形偏移压过去，避免 z-fighting
            Offset -1, -1
            Cull Back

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

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                float _AmbientBoost;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float shoreT : TEXCOORD2;
                float fogCoord : TEXCOORD3;
            };

            Varyings vert (Attributes v)
            {
                Varyings o;

                VertexPositionInputs p = GetVertexPositionInputs(v.positionOS.xyz);
                VertexNormalInputs n = GetVertexNormalInputs(v.normalOS);

                o.positionCS = p.positionCS;
                o.normalWS = n.normalWS;
                o.uv = TRANSFORM_TEX(v.uv, _BaseMap);
                o.shoreT = saturate(v.color.a);
                o.fogCoord = ComputeFogFactor(p.positionCS.z);

                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                // 完全干燥的地方直接丢弃，省掉混合开销，也不会有任何残留
                if (i.shoreT < 0.004) discard;

                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb;
                half3 baseCol = albedo * _BaseColor.rgb;

                Light mainLight = GetMainLight();

                half3 normalWS = normalize(i.normalWS);
                half ndl = saturate(dot(normalWS, mainLight.direction));

                half3 ambient = SampleSH(normalWS);

                half3 color = baseCol * (mainLight.color * ndl + ambient * _AmbientBoost);

                color = MixFog(color, i.fogCoord);

                return half4(color, i.shoreT);
            }
            ENDHLSL
        }
    }

    FallBack "Universal Render Pipeline/Unlit"
}
