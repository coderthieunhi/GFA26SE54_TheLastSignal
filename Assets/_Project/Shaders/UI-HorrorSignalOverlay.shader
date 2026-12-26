Shader "TheLastSignal/UI/HorrorSignalOverlay"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _GlitchIntensity ("Glitch Intensity", Range(0, 1)) = 0
        _ScanlineIntensity ("Scanline Intensity", Range(0, 1)) = 0.04
        _VeinIntensity ("Vein Intensity", Range(0, 1)) = 0
        _Pulse ("Heartbeat Pulse", Range(0, 1)) = 0
        _BreathFog ("Breath Condensation", Range(0, 1)) = 0
        _SlashProgress ("Slash Progress", Range(0, 1)) = 0
        _SlashAngle ("Slash Angle Rad", Float) = -0.55
        _UnscaledTime ("Unscaled Time", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            Name "HorrorSignalOverlay"

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float4 _MainTex_ST;
                half _GlitchIntensity;
                half _ScanlineIntensity;
                half _VeinIntensity;
                half _Pulse;
                half _BreathFog;
                half _SlashProgress;
                float _SlashAngle;
                float _UnscaledTime;
            CBUFFER_END

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float Hash11(float p)
            {
                p = frac(p * 0.1031);
                p *= p + 33.33;
                p *= p + p;
                return frac(p);
            }

            float ValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                float a = Hash21(i);
                float b = Hash21(i + float2(1.0, 0.0));
                float c = Hash21(i + float2(0.0, 1.0));
                float d = Hash21(i + float2(1.0, 1.0));
                return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
            }

            float Fbm(float2 p)
            {
                float v = 0.0;
                float a = 0.5;
                for (int i = 0; i < 3; i++)
                {
                    v += a * ValueNoise(p);
                    p = p * 2.07 + float2(13.1, 7.7);
                    a *= 0.5;
                }
                return v;
            }

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.uv = TRANSFORM_TEX(input.uv, _MainTex);
                o.color = input.color * _Color;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 uv = i.uv;
                float2 centered = uv - 0.5;
                float dist = length(centered * float2(1.0, 1.15));
                float edgeMask = smoothstep(0.26, 0.72, dist);
                float t = _UnscaledTime;

                float3 rgb = float3(0.0, 0.0, 0.0);
                float alpha = 0.0;

                // 1. Subtle CRT / Helmet Visor Scanlines (stronger near edges, keeps center crisp)
                if (_ScanlineIntensity > 0.001)
                {
                    float lineWave = 0.5 + 0.5 * sin(uv.y * 540.0 + t * 14.0);
                    float scan = lineWave * lineWave * _ScanlineIntensity * lerp(0.18, 1.0, edgeMask);
                    rgb = lerp(rgb, float3(0.02, 0.03, 0.04), scan);
                    alpha = max(alpha, scan * 0.85);
                }

                // 2. VHS / Signal Glitch Tear Bands & RGB Channel-Split Static
                if (_GlitchIntensity > 0.005)
                {
                    float g = saturate(_GlitchIntensity);
                    float frameTick = floor(t * 18.0);
                    float bandId = floor(uv.y * 26.0 + Hash11(frameTick) * 3.0);
                    float bandSeed = Hash21(float2(bandId, frameTick));
                    float bandOn = step(1.0 - g * 0.42, bandSeed);

                    float fineSlice = floor(uv.y * 120.0);
                    float sliceSeed = Hash21(float2(fineSlice, floor(t * 32.0)));
                    float sliceOn = step(1.0 - g * 0.16, sliceSeed);

                    float staticNoise = Hash21(uv * float2(320.0, 190.0) + frameTick * 17.3);

                    // RGB split chromatic streaks along active tear bands
                    float rgbPhase = sin(uv.x * 48.0 + bandSeed * 40.0 + t * 65.0);
                    float3 splitCol = float3(
                        step(0.25, rgbPhase) * 0.95,
                        step(-0.1, abs(rgbPhase)) * 0.25,
                        step(0.25, -rgbPhase) * 0.95);

                    float bandAlpha = bandOn * (0.14 + 0.22 * staticNoise) * g * lerp(0.45, 1.0, edgeMask);
                    float sliceAlpha = sliceOn * 0.20 * g * step(0.45, staticNoise);
                    float snowAlpha = g * g * 0.085 * step(0.84, staticNoise) * lerp(0.25, 1.0, edgeMask);

                    float totalGlitchA = saturate(bandAlpha + sliceAlpha + snowAlpha);
                    if (totalGlitchA > 0.001)
                    {
                        float3 gCol = lerp(float3(0.85, 0.92, 0.98), splitCol, bandOn * 0.78);
                        rgb = lerp(rgb, gCol, totalGlitchA);
                        alpha = saturate(alpha + totalGlitchA * 0.72);
                    }
                }

                // 3. Organic Branching Capillary / Blood Veins from the 4 corners
                if (_VeinIntensity > 0.005)
                {
                    float vStr = saturate(_VeinIntensity);
                    float cornerDist = length(abs(centered) * float2(1.05, 1.25));
                    float reach = smoothstep(0.68 - vStr * 0.42 - _Pulse * 0.06, 0.78, cornerDist);

                    float n1 = Fbm(uv * 9.5 + float2(0.0, 1.7));
                    float n2 = Fbm(uv * 22.0 + float2(3.1, -2.4) + n1 * 0.9);
                    float ridge1 = 1.0 - abs(n1 * 2.0 - 1.0);
                    float ridge2 = 1.0 - abs(n2 * 2.0 - 1.0);
                    float veins = smoothstep(0.76, 0.94, ridge1) * 0.75 + smoothstep(0.82, 0.96, ridge2) * 0.55;
                    float veinAlpha = saturate(veins * reach * vStr * (0.68 + 0.38 * _Pulse));

                    float darkRim = smoothstep(0.42, 0.85, cornerDist) * vStr * (0.16 + 0.10 * _Pulse);
                    float3 arterial = float3(0.48, 0.02, 0.04) * (0.85 + 0.45 * _Pulse);
                    rgb = lerp(rgb, arterial * 0.25, darkRim);
                    alpha = saturate(alpha + darkRim * 0.75);

                    rgb = lerp(rgb, arterial, veinAlpha);
                    alpha = saturate(alpha + veinAlpha * 0.88);
                }

                // 4. Cold Helmet Visor Breath Condensation along bottom corners
                if (_BreathFog > 0.005)
                {
                    float breathPulse = 0.65 + 0.35 * sin(t * (2.2 + _BreathFog * 2.1));
                    float bottom = smoothstep(0.32, 0.0, uv.y);
                    float side = smoothstep(0.12, 0.48, abs(uv.x - 0.5));
                    float fogNoise = Fbm(uv * float2(6.0, 4.0) + float2(t * 0.04, -t * 0.05));
                    float fogA = saturate(bottom * (0.45 + 0.55 * side) * fogNoise * _BreathFog * breathPulse * 0.38);
                    rgb = lerp(rgb, float3(0.72, 0.85, 0.94), fogA);
                    alpha = saturate(alpha + fogA * 0.85);
                }

                // 5. Three Parallel Fierce, Needle-Tapered Claw Lacerations on Visor Impact
                if (_SlashProgress > 0.01)
                {
                    float sp = saturate(_SlashProgress);
                    float2 p = centered;

                    float coreMask = 0.0;
                    float bruiseMask = 0.0;
                    [unroll]
                    for (int k = -1; k <= 1; k++)
                    {
                        float fk = (float)k;
                        float angleK = _SlashAngle + fk * 0.055;
                        float ca = cos(angleK);
                        float sa = sin(angleK);
                        float2 rp = float2(p.x * ca - p.y * sa, p.x * sa + p.y * ca);
                        rp.x -= fk * 0.04;

                        float offsetY = fk * 0.072;
                        float arc = rp.x * rp.x * 0.18;
                        float microJitter = (ValueNoise(float2(rp.x * 46.0 + fk * 7.3, fk * 5.1)) - 0.5) * 0.0035;
                        float dY = abs(rp.y - offsetY - arc - microJitter);

                        float halfLen = 0.36 - abs(fk) * 0.045;
                        float u = saturate((rp.x + halfLen) / (2.0 * halfLen));
                        float distPeak = abs(rp.x + 0.04) / halfLen;
                        float taper = pow(saturate(1.0 - distPeak), 1.65);
                        float tipFade = smoothstep(0.0, 0.10, u) * smoothstep(1.0, 0.90, u);
                        float thickness = lerp(0.0008, 0.011, taper) * (0.72 + 0.42 * sp);

                        float strokeCore = smoothstep(thickness, thickness * 0.12, dY) * tipFade;
                        float strokeBruise = smoothstep(thickness * 2.8, thickness * 0.5, dY) * tipFade;
                        coreMask = max(coreMask, strokeCore);
                        bruiseMask = max(bruiseMask, strokeBruise);
                    }

                    // Tight dark-crimson bruised halo around a sharp white-hot/arterial core cut
                    float fadeLife = smoothstep(0.0, 0.22, sp);
                    float bruiseA = saturate(bruiseMask * fadeLife * 0.58);
                    rgb = lerp(rgb, float3(0.36, 0.01, 0.02), bruiseA);
                    alpha = saturate(alpha + bruiseA * 0.85);

                    float flash = smoothstep(0.58, 0.98, sp);
                    float3 slashCol = lerp(float3(0.68, 0.02, 0.03), float3(1.0, 0.92, 0.88), flash);
                    float slashA = saturate(coreMask * fadeLife * 0.96);
                    rgb = lerp(rgb, slashCol, slashA);
                    alpha = saturate(alpha + slashA);
                }

                return half4(rgb, alpha * i.color.a);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
