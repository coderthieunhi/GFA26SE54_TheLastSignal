Shader "Universal Render Pipeline/2D/Sprite-Lit-PixelSmooth"
{
    Properties
    {
        _MainTex("Diffuse", 2D) = "white" {}
        _MaskTex("Mask", 2D) = "white" {}
        _NormalMap("Normal Map", 2D) = "bump" {}
        _AutoNormalStrength("Auto Relief Normal Strength", Range(0, 4)) = 1.35
        _AutoEmissiveStrength("Auto Emissive Strength", Range(0, 4)) = 0.0
        _AutoEmissiveSatThreshold("Auto Emissive Sat Threshold", Range(0, 1)) = 0.44
        _AutoEmissiveLumThreshold("Auto Emissive Lum Threshold", Range(0, 1)) = 0.36
        _GlassSheenStrength("Glass Sheen & Scanline Strength", Range(0, 1)) = 0.0
        [MaterialToggle] _ZWrite("ZWrite", Float) = 0

        // Legacy properties. They're here so that materials using this shader can gracefully fallback to the legacy sprite shader.
        [HideInInspector] _Color("Tint", Color) = (1,1,1,1)
        [HideInInspector] _RendererColor("RendererColor", Color) = (1,1,1,1)
        [HideInInspector] _AlphaTex("External Alpha", 2D) = "white" {}
        [HideInInspector] _EnableExternalAlpha("Enable External Alpha", Float) = 0
    }

    SubShader
    {
        Tags {"Queue" = "Transparent" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }

        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        Cull Off
        ZWrite [_ZWrite]

        Pass
        {
            Tags { "LightMode" = "Universal2D" }

            HLSLPROGRAM
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"

            #pragma vertex LitVertex
            #pragma fragment LitFragment

            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/ShapeLightShared.hlsl"

            // GPU Instancing
            #pragma multi_compile_instancing
            #pragma multi_compile _ DEBUG_DISPLAY
            #pragma multi_compile _ SKINNED_SPRITE

            struct Attributes
            {
                COMMON_2D_INPUTS
                half4 color        : COLOR;
                UNITY_SKINNED_VERTEX_INPUTS
            };

            struct Varyings
            {
                COMMON_2D_LIT_OUTPUTS
                half4 color        : COLOR;
            };

            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/CombinedShapeLightShared.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            UNITY_TEXTURE_STREAMING_DEBUG_VARS_FOR_TEX(_MainTex);

            TEXTURE2D(_MaskTex);
            SAMPLER(sampler_MaskTex);

            TEXTURE2D(_NormalMap);
            SAMPLER(sampler_NormalMap);

            // NOTE: Do not ifdef the properties here as SRP batcher can not handle different layouts.
            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float4 _MainTex_TexelSize;
                half _AutoNormalStrength;
                half _AutoEmissiveStrength;
                half _AutoEmissiveSatThreshold;
                half _AutoEmissiveLumThreshold;
                half _GlassSheenStrength;
            CBUFFER_END

            Varyings LitVertex(Attributes input)
            {
                UNITY_SKINNED_VERTEX_COMPUTE(input);
                SetUpSpriteInstanceProperties();
                input.positionOS = UnityFlipSprite(input.positionOS, unity_SpriteProps.xy);

                Varyings o = (Varyings) 0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                o.positionCS = TransformObjectToHClip(input.positionOS);
#if defined(DEBUG_DISPLAY)
                o.positionWS = TransformObjectToWorld(input.positionOS);
                o.normalWS = TransformObjectToWorldDir(input.normal);
#endif
                o.uv = input.uv;
                o.lightingUV = half2(ComputeScreenPos(o.positionCS / o.positionCS.w).xy);
                o.color = input.color * _Color * unity_SpriteColor;

                return o;
            }

            float4 GetBoundMainTexelSize(float4 fallbackTexelSize)
            {
                float texW = 0.0;
                float texH = 0.0;
                _MainTex.GetDimensions(texW, texH);
                if (texW > 4.0 && texH > 4.0)
                {
                    return float4(1.0 / texW, 1.0 / texH, texW, texH);
                }
                return fallbackTexelSize;
            }

            float2 SmoothPointUV(float2 uv, float4 texelSize)
            {
                float2 pixel = uv * texelSize.zw;
                float2 duv = max(fwidth(pixel), 0.0001);
                float maxDuv = max(duv.x, duv.y);
                float2 seam = floor(pixel + 0.5);
                float2 fracCoord = pixel - seam;
                float2 smoothFrac = clamp(fracCoord / duv, -0.5, 0.5);
                float2 snapped = (seam + smoothFrac) * texelSize.xy;
                return lerp(snapped, uv, saturate((maxDuv - 0.75) * 2.0));
            }

            half4 LitFragment(Varyings input) : SV_Target
            {
                float4 realTexelSize = GetBoundMainTexelSize(_MainTex_TexelSize);
                float2 smoothUV = SmoothPointUV(input.uv, realTexelSize);
                const half4 main = input.color * SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, smoothUV);
                const half4 mask = half4(1, 1, 1, 1);
                const half3 normalTS = half3(0, 0, 1);

                SurfaceData2D surfaceData;
                InputData2D inputData;

                InitializeSurfaceData(main.rgb, main.a, mask, normalTS, surfaceData);
                InitializeInputData(input.uv, input.lightingUV, inputData);

#if defined(DEBUG_DISPLAY)
                SETUP_DEBUG_TEXTURE_DATA_2D_NO_TS(inputData, input.positionWS, input.positionCS, _MainTex);
                surfaceData.normalWS = input.normalWS;
#endif

                half4 litColor = CombinedShapeLightShared(surfaceData, inputData);
                if (_AutoEmissiveStrength > 0.001h)
                {
                    half maxC = max(main.r, max(main.g, main.b));
                    half minC = min(main.r, min(main.g, main.b));
                    half sat = maxC > 0.001h ? (maxC - minC) / maxC : 0.0h;
                    half colorMask = smoothstep(_AutoEmissiveSatThreshold, _AutoEmissiveSatThreshold + 0.16h, sat)
                                   * smoothstep(_AutoEmissiveLumThreshold, _AutoEmissiveLumThreshold + 0.16h, maxC);
                    half hotCoreMask = smoothstep(0.86h, 0.98h, maxC) * smoothstep(0.18h, 0.35h, sat + (maxC - 0.85h) * 2.0h);
                    half emissiveMask = saturate(max(colorMask, hotCoreMask * 0.65h)) * main.a;
                    if (_GlassSheenStrength > 0.001h && emissiveMask > 0.02h)
                    {
                        half scan = lerp(1.0h, 0.90h + 0.10h * sin(input.uv.y * 240.0 + _Time.y * 6.0), _GlassSheenStrength);
                        half diag = frac((input.uv.x + input.uv.y * 0.65h) * 0.45h - _Time.y * 0.13h);
                        half sheenBand = pow(saturate(1.0h - abs(diag - 0.5h) * 9.0h), 3.0h);
                        half3 emissiveRgb = main.rgb * (emissiveMask * _AutoEmissiveStrength * scan)
                                          + half3(0.75h, 0.92h, 1.0h) * (sheenBand * emissiveMask * _GlassSheenStrength * 0.42h);
                        litColor.rgb += emissiveRgb;
                    }
                    else
                    {
                        litColor.rgb += main.rgb * (emissiveMask * _AutoEmissiveStrength);
                    }
                }
                return litColor;
            }
            ENDHLSL
        }

        Pass
        {
            Tags { "LightMode" = "NormalsRendering"}

            HLSLPROGRAM
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"

            #pragma vertex NormalsRenderingVertex
            #pragma fragment NormalsRenderingFragment

            // GPU Instancing
            #pragma multi_compile_instancing
            #pragma multi_compile _ SKINNED_SPRITE

            struct Attributes
            {
                COMMON_2D_NORMALS_INPUTS
                float4 color        : COLOR;
                UNITY_SKINNED_VERTEX_INPUTS
            };

            struct Varyings
            {
                COMMON_2D_NORMALS_OUTPUTS
                half4   color           : COLOR;
            };

            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/NormalsRenderingShared.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            UNITY_TEXTURE_STREAMING_DEBUG_VARS_FOR_TEX(_MainTex);

            TEXTURE2D(_NormalMap);
            SAMPLER(sampler_NormalMap);

            // NOTE: Do not ifdef the properties here as SRP batcher can not handle different layouts.
            CBUFFER_START( UnityPerMaterial )
                half4 _Color;
                float4 _MainTex_TexelSize;
                half _AutoNormalStrength;
                half _AutoEmissiveStrength;
                half _AutoEmissiveSatThreshold;
                half _AutoEmissiveLumThreshold;
                half _GlassSheenStrength;
            CBUFFER_END

            Varyings NormalsRenderingVertex(Attributes input)
            {
                UNITY_SKINNED_VERTEX_COMPUTE(input);
                SetUpSpriteInstanceProperties();
                input.positionOS = UnityFlipSprite(input.positionOS, unity_SpriteProps.xy);

                Varyings o = (Varyings) 0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                o.positionCS = TransformObjectToHClip(input.positionOS);
                o.uv = input.uv;
                o.normalWS = TransformObjectToWorldDir(input.normal);
                o.tangentWS = TransformObjectToWorldDir(input.tangent.xyz);
                o.bitangentWS = cross(o.normalWS, o.tangentWS) * input.tangent.w;
                o.color = input.color * _Color * unity_SpriteColor;

                return o;
            }

            float4 GetBoundMainTexelSize(float4 fallbackTexelSize)
            {
                float texW = 0.0;
                float texH = 0.0;
                _MainTex.GetDimensions(texW, texH);
                if (texW > 4.0 && texH > 4.0)
                {
                    return float4(1.0 / texW, 1.0 / texH, texW, texH);
                }
                return fallbackTexelSize;
            }

            float2 SmoothPointUV(float2 uv, float4 texelSize)
            {
                float2 pixel = uv * texelSize.zw;
                float2 duv = max(fwidth(pixel), 0.0001);
                float maxDuv = max(duv.x, duv.y);
                float2 seam = floor(pixel + 0.5);
                float2 fracCoord = pixel - seam;
                float2 smoothFrac = clamp(fracCoord / duv, -0.5, 0.5);
                float2 snapped = (seam + smoothFrac) * texelSize.xy;
                return lerp(snapped, uv, saturate((maxDuv - 0.75) * 2.0));
            }

            half4 NormalsRenderingFragment(Varyings input) : SV_Target
            {
                // Setup instancing for SpriteFlip is used in NormalsRenderingShared
                SetUpSpriteInstanceProperties();

                float4 realTexelSize = GetBoundMainTexelSize(_MainTex_TexelSize);
                float2 smoothUV = SmoothPointUV(input.uv, realTexelSize);
                const half4 mainTex = input.color * SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, smoothUV);
                half3 normalTS = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_LinearClamp, smoothUV));
                if (abs(normalTS.x) + abs(normalTS.y) < 0.015h && _AutoNormalStrength > 0.001h)
                {
                    float2 stepUV = max(realTexelSize.xy, fwidth(input.uv));
                    half4 sL = SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, smoothUV - float2(stepUV.x, 0));
                    half4 sR = SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, smoothUV + float2(stepUV.x, 0));
                    half4 sD = SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, smoothUV - float2(0, stepUV.y));
                    half4 sU = SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, smoothUV + float2(0, stepUV.y));
                    const half3 lumW = half3(0.299h, 0.587h, 0.114h);
                    half hL = dot(sL.rgb, lumW) * sL.a;
                    half hR = dot(sR.rgb, lumW) * sR.a;
                    half hD = dot(sD.rgb, lumW) * sD.a;
                    half hU = dot(sU.rgb, lumW) * sU.a;
                    normalTS = normalize(half3((hL - hR) * _AutoNormalStrength, (hD - hU) * _AutoNormalStrength, 1.0h));
                }

                return NormalsRenderingShared(mainTex, normalTS, input.tangentWS.xyz, input.bitangentWS.xyz, input.normalWS.xyz);
            }
            ENDHLSL
        }

        Pass
        {
            Tags { "LightMode" = "UniversalForward" "Queue"="Transparent" "RenderType"="Transparent"}

            HLSLPROGRAM
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"

            #pragma vertex UnlitVertex
            #pragma fragment UnlitFragment

            struct Attributes
            {
                COMMON_2D_INPUTS
                half4 color : COLOR;
                UNITY_SKINNED_VERTEX_INPUTS
            };

            struct Varyings
            {
                COMMON_2D_OUTPUTS
                half4 color : COLOR;
            };

            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/2DCommon.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"

            // GPU Instancing
            #pragma multi_compile_instancing
            #pragma multi_compile _ DEBUG_DISPLAY SKINNED_SPRITE

            // NOTE: Do not ifdef the properties here as SRP batcher can not handle different layouts.
            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float4 _MainTex_TexelSize;
                half _AutoNormalStrength;
                half _AutoEmissiveStrength;
                half _AutoEmissiveSatThreshold;
                half _AutoEmissiveLumThreshold;
                half _GlassSheenStrength;
            CBUFFER_END

            Varyings UnlitVertex(Attributes input)
            {
                UNITY_SKINNED_VERTEX_COMPUTE(input);
                SetUpSpriteInstanceProperties();
                input.positionOS = UnityFlipSprite(input.positionOS, unity_SpriteProps.xy);

                Varyings o = CommonUnlitVertex(input);
                o.color = input.color *_Color * unity_SpriteColor;
                return o;
            }

            float4 GetBoundMainTexelSize(float4 fallbackTexelSize)
            {
                float texW = 0.0;
                float texH = 0.0;
                _MainTex.GetDimensions(texW, texH);
                if (texW > 4.0 && texH > 4.0)
                {
                    return float4(1.0 / texW, 1.0 / texH, texW, texH);
                }
                return fallbackTexelSize;
            }

            float2 SmoothPointUV(float2 uv, float4 texelSize)
            {
                float2 pixel = uv * texelSize.zw;
                float2 duv = max(fwidth(pixel), 0.0001);
                float maxDuv = max(duv.x, duv.y);
                float2 seam = floor(pixel + 0.5);
                float2 fracCoord = pixel - seam;
                float2 smoothFrac = clamp(fracCoord / duv, -0.5, 0.5);
                float2 snapped = (seam + smoothFrac) * texelSize.xy;
                return lerp(snapped, uv, saturate((maxDuv - 0.75) * 2.0));
            }

            half4 UnlitFragment(Varyings input) : SV_Target
            {
                float4 realTexelSize = GetBoundMainTexelSize(_MainTex_TexelSize);
                float2 smoothUV = SmoothPointUV(input.uv, realTexelSize);
                float4 mainTex = input.color * SAMPLE_TEXTURE2D(_MainTex, sampler_LinearClamp, smoothUV);

#if defined(DEBUG_DISPLAY)
                SurfaceData2D surfaceData;
                InputData2D inputData;
                half4 debugColor = 0;

                InitializeSurfaceData(mainTex.rgb, mainTex.a, surfaceData);
                InitializeInputData(input.uv, inputData);
                SETUP_DEBUG_TEXTURE_DATA_2D_NO_TS(inputData, input.positionWS, input.positionCS, _MainTex);

                if (CanDebugOverrideOutputColor(surfaceData, inputData, debugColor))
                {
                    return debugColor;
                }
#endif

                return mainTex;
            }
            ENDHLSL
        }
    }
}
