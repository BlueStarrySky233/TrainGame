Shader "BrokenTracks/WaterSurface"
{
    Properties
    {
        [Header(Colors)]
        _ShallowColor ("Shallow Color", Color) = (0.32, 0.58, 0.64, 1)
        _DeepColor ("Deep Color", Color) = (0.04, 0.14, 0.22, 1)
        _Opacity ("Opacity", Range(0, 1)) = 0.92

        [Header(Depth)]
        _DepthRange ("Deep Water Distance", Float) = 5
        _ShoreWidth ("Shore Fade Width", Float) = 2

        [Header(Waves)]
        _NormalMap ("Normal Map", 2D) = "bump" {}
        _NormalTiling ("Normal Tiling", Float) = 6
        _FlowSpeed ("Flow Speed", Float) = 0.03
        _WaveStrength ("Wave Strength", Range(0, 1)) = 0.35
        _WaveHeight ("Vertex Wave Height", Float) = 0.09
        _WaveFrequency ("Vertex Wave Frequency", Float) = 0.05

        [Header(Reflection)]
        _FresnelPower ("Fresnel Power", Range(0.5, 8)) = 3
        _ReflectionStrength ("Reflection Strength", Range(0, 2)) = 1

        [Header(Specular)]
        _SpecPower ("Specular Power", Range(8, 512)) = 128
        _SpecStrength ("Specular Strength", Range(0, 4)) = 1

        [Header(Rain)]
        _RainRipple ("Rain Ripple", Range(0, 1)) = 0
        _RainDarken ("Rain Darken", Range(0, 1)) = 0

        [Header(Fog)]
        _FogTint ("Fog Tint Multiplier", Range(0, 2)) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "WaterForward"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            TEXTURE2D(_NormalMap);
            SAMPLER(sampler_NormalMap);

            CBUFFER_START(UnityPerMaterial)
                half4 _ShallowColor;
                half4 _DeepColor;
                float _Opacity;
                float _DepthRange;
                float _ShoreWidth;
                float4 _NormalMap_ST;
                float _NormalTiling;
                float _FlowSpeed;
                float _WaveStrength;
                float _WaveHeight;
                float _WaveFrequency;
                float _FresnelPower;
                float _ReflectionStrength;
                float _SpecPower;
                float _SpecStrength;
                float _RainRipple;
                float _RainDarken;
                float _FogTint;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float4 screenPos : TEXCOORD2;
                float fogCoord : TEXCOORD3;
            };

            Varyings vert (Attributes v)
            {
                Varyings o;

                VertexPositionInputs p = GetVertexPositionInputs(v.positionOS.xyz);

                // 顶点波浪：让水面不是一块绝对平的板。
                // 轮廓边缘衰减到 0，否则岸边会上下摆动着和地面脱开
                float2 centered = v.uv - 0.5;
                float edgeMask = saturate(length(centered) * 2.0);
                float edgeFade = 1.0 - edgeMask * edgeMask;

                float wave = sin(_Time.y * 1.7 + p.positionWS.x * _WaveFrequency)
                           + sin(_Time.y * 1.3 + p.positionWS.z * _WaveFrequency * 1.4);

                wave *= 0.5 * _WaveHeight * edgeFade;

                float3 positionWS = p.positionWS + float3(0.0, wave, 0.0);

                o.positionCS = TransformWorldToHClip(positionWS);
                o.positionWS = positionWS;
                o.uv = v.uv;
                o.screenPos = ComputeScreenPos(o.positionCS);
                o.fogCoord = ComputeFogFactor(o.positionCS.z);

                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                float2 screenUV = i.screenPos.xy / max(1e-5, i.screenPos.w);

                // 水面到场景的距离。深度纹理是 URP 的 _CameraDepthTexture
                float sceneEyeZ = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                float waterEyeZ = i.screenPos.w;
                float depthDiff = max(0.0, sceneEyeZ - waterEyeZ);

                // ── 双法线滚动 ──
                float2 tiled = i.uv * _NormalTiling;

                float2 uv1 = tiled + _Time.y * _FlowSpeed;
                float2 uv2 = tiled * 1.73 + _Time.y * _FlowSpeed * 0.67;

                half3 n1 = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv1));
                half3 n2 = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv2));

                // 雨天额外加一层高频扰动，做涟漪
                if (_RainRipple > 0.001)
                {
                    float2 uv3 = tiled * 3.1 + _Time.y * _FlowSpeed * 1.8;
                    half3 n3 = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv3));
                    n1.xy = lerp(n1.xy, n3.xy, _RainRipple * 0.6);
                }

                half3 normalTS = normalize(half3(n1.xy + n2.xy, n1.z * n2.z));

                // 水面法线基本朝上，扰动只作用在水平方向
                half strength = lerp(_WaveStrength, _WaveStrength * 2.2, saturate(_RainRipple));
                half3 normalWS = normalize(half3(normalTS.x * strength, 1.0, normalTS.y * strength));

                half3 viewDirWS = normalize(_WorldSpaceCameraPos - i.positionWS);

                // 径向边缘因子：1 = 圆心，0 = 轮廓边缘。
                // 网格 UV 就是从中心按半径归一的，所以这个值可靠，
                // 不像深度纹理那样受水面高度影响
                float2 centered = i.uv - 0.5;
                float rim = 1.0 - saturate(length(centered) * 2.0);

                // ── 浅深色 ──
                // 优先用真实水深；深度差测不出来时（水面几乎贴着地面）
                // 退化成从中心到边缘的径向渐变
                float depthFactor = saturate(depthDiff / max(0.01, _DepthRange));
                depthFactor = max(depthFactor, (1.0 - rim) * 0.75);

                half3 waterCol = lerp(_ShallowColor.rgb, _DeepColor.rgb, depthFactor);

                // 雨天压暗
                waterCol *= lerp(1.0, 0.62, saturate(_RainDarken));

                // ── 菲涅耳反射：走天空盒 / 反射探针，不做平面反射 ──
                float fresnel = pow(1.0 - saturate(dot(normalWS, viewDirWS)), _FresnelPower);

                half3 reflectDir = reflect(-viewDirWS, normalWS);
                half3 reflection = GlossyEnvironmentReflection(reflectDir, 0.08, 1.0);

                // ── 太阳高光 ──
                Light mainLight = GetMainLight();

                half3 halfDir = normalize(mainLight.direction + viewDirWS);
                float spec = pow(saturate(dot(normalWS, halfDir)), _SpecPower) * _SpecStrength;

                half3 color = waterCol;
                color += reflection * fresnel * _ReflectionStrength;
                color += mainLight.color * spec;

                // ── 岸线淡出 ──
                // 地形真的挖了水盆，所以深度差在岸边是可靠的：
                // 水面越接近岸坡，depthDiff 越小，alpha 平滑降到 0
                float shoreBlend = saturate(depthDiff / max(0.01, _ShoreWidth));

                half alpha = saturate(_Opacity) * shoreBlend;

                // ── 雾 ──
                // 远处水必须融进雾色，否则世界边缘会露出硬边
                color = MixFog(color, i.fogCoord * _FogTint);

                return half4(color, alpha);
            }
            ENDHLSL
        }
    }

    FallBack "Universal Render Pipeline/Unlit"
}
