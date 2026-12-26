Shader "TheLastSignal/2D/GroundFogHorror"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Fog Color", Color) = (0.55, 0.75, 0.85, 0.22)
        _Speed ("Scroll Speed (XY1, ZW2)", Vector) = (0.04, 0.015, -0.025, 0.02)
        _Scale ("Noise Scale", Float) = 3.2
        _Softness ("Edge Softness", Range(0.1, 2.0)) = 0.85
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
        }

        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off

        Pass
        {
            Name "Universal2D"
            Tags { "LightMode" = "Universal2D" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float4 _Speed;
                float _Scale;
                float _Softness;
            CBUFFER_END

            float FogHash(float2 p)
            {
                p = frac(p * float2(127.1, 311.7));
                p += dot(p, p + 34.23);
                return frac(p.x * p.y);
            }

            float FogNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = FogHash(i);
                float b = FogHash(i + float2(1.0, 0.0));
                float c = FogHash(i + float2(0.0, 1.0));
                float d = FogHash(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            float FogFbm(float2 p)
            {
                float sum = 0.0;
                float amp = 0.5;
                for (int i = 0; i < 3; i++)
                {
                    sum += amp * FogNoise(p);
                    p = p * 2.03 + float2(5.2, 1.3);
                    amp *= 0.5;
                }
                return sum;
            }

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.uv = input.uv;
                o.color = input.color;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 centered = (i.uv - 0.5) * 2.0;
                float dist = length(centered);
                float radialMask = pow(saturate(1.0 - dist), max(0.25, _Softness * 1.4));

                float t = _Time.y;
                float2 uv1 = i.uv * _Scale + _Speed.xy * t;
                float2 uv2 = i.uv * (_Scale * 1.65) + _Speed.zw * t;

                float n1 = FogFbm(uv1);
                float n2 = FogFbm(uv2 + float2(n1 * 0.45, -n1 * 0.35));
                float cloud = smoothstep(0.26, 0.86, n1 * 0.55 + n2 * 0.50);

                half4 col = _Color * i.color;
                col.a *= cloud * radialMask;
                return col;
            }
            ENDHLSL
        }

        Pass
        {
            Name "UniversalForwardFallback"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float4 _Speed;
                float _Scale;
                float _Softness;
            CBUFFER_END

            float FogHash(float2 p)
            {
                p = frac(p * float2(127.1, 311.7));
                p += dot(p, p + 34.23);
                return frac(p.x * p.y);
            }

            float FogNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                return lerp(
                    lerp(FogHash(i), FogHash(i + float2(1.0, 0.0)), u.x),
                    lerp(FogHash(i + float2(0.0, 1.0)), FogHash(i + float2(1.0, 1.0)), u.x),
                    u.y);
            }

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.uv = input.uv;
                o.color = input.color;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float dist = length((i.uv - 0.5) * 2.0);
                float radialMask = pow(saturate(1.0 - dist), max(0.25, _Softness * 1.4));
                float n = FogNoise(i.uv * _Scale + _Speed.xy * _Time.y);
                half4 col = _Color * i.color;
                col.a *= smoothstep(0.28, 0.86, n) * radialMask;
                return col;
            }
            ENDHLSL
        }
    }

    Fallback Off
}
