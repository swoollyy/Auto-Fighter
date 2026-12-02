Shader "Racing/VoidWallGoo"
{
    Properties
    {
        [HDR] _Color("Fill Color", Color) = (0.012, 0.012, 0.012, 1)
        [HDR] _RimColor("Rim / Blob Color", Color) = (0.04, 0.04, 0.045, 1)

        _CoreHalf("Core Half Size", Vector) = (8, 8, 2, 0)
        _MeshScale("Mesh Scale", Vector) = (12, 12, 3, 0)

        _CornerRadius("Corner Radius", Range(0.05, 4)) = 1.1
        _EdgeSoftness("Hit Softness", Range(0.001, 0.08)) = 0.012

        _AnimTime("Anim Time (auto)", Float) = 0
        _WarpAmount("Edge Warp", Range(0, 2)) = 0.7
        _WarpDepth("Warp Edge Depth", Range(0.05, 4)) = 1.6
        _NoiseScale("Blob Size Scale", Range(0.05, 4)) = 0.42
        _NoiseSpeed("Blob Speed", Range(0, 6)) = 1.14
        _DetailScale("Detail Scale", Range(0.1, 8)) = 1.35
        _DetailAmount("Detail Warp", Range(0, 1)) = 0.28
        _DetailSpeed("Detail Speed", Range(0, 8)) = 1.54

        _IslandAmount("Island Amount", Range(0, 2)) = 0.55
        _IslandScale("Island Scale", Range(0.05, 4)) = 0.28
        _IslandSpeed("Island Speed", Range(0, 4)) = 0.7
        _IslandBlend("Island Merge", Range(0.05, 1.2)) = 0.45

        _RimWidth("Rim Width", Range(0.0, 0.4)) = 0.16
        _RimStrength("Rim Strength", Range(0, 2)) = 0.85
        _LookAlpha("Look Alpha", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline"="UniversalPipeline"
            "RenderType"="Transparent"
            "Queue"="Transparent"
            "IgnoreProjector"="True"
        }
        Cull Off
        ZWrite Off
        ZTest LEqual
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode"="UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half4 _RimColor;
                float4 _CoreHalf;
                float4 _MeshScale;
                float _CornerRadius;
                float _EdgeSoftness;
                float _AnimTime;
                float _WarpAmount;
                float _WarpDepth;
                float _NoiseScale;
                float _NoiseSpeed;
                float _DetailScale;
                float _DetailAmount;
                float _DetailSpeed;
                float _IslandAmount;
                float _IslandScale;
                float _IslandSpeed;
                float _IslandBlend;
                float _RimWidth;
                float _RimStrength;
                float _LookAlpha;
            CBUFFER_END

            float4 _VoidCarWorld; // xyz car world center, w = screen-space radius
            float _VoidCarFeather;
            float _VoidCamFadeStart;
            float _VoidCamFadeEnd;

            float VoidCamNearFade(float3 posWS)
            {
                float fadeEnd = max(_VoidCamFadeEnd, 0.05);
                float fadeStart = max(_VoidCamFadeStart, fadeEnd + 0.05);
                return smoothstep(fadeEnd, fadeStart, length(posWS - _WorldSpaceCameraPos));
            }

            float VoidCarSeeThrough(float4 positionCS)
            {
                float r = _VoidCarWorld.w;
                if (r < 0.001)
                    return 1.0;

                float2 fragUV = GetNormalizedScreenSpaceUV(positionCS.xy);
                float4 carCS = TransformWorldToHClip(_VoidCarWorld.xyz);
                if (carCS.w < 0.01)
                    return 1.0;
                float4 carSS = ComputeScreenPos(carCS);
                float2 carUV = carSS.xy / max(carSS.w, 1e-5);
                float dist = length(fragUV - carUV);
                float feather = max(_VoidCarFeather, r * 0.4);
                return smoothstep(r, r + feather, dist);
            }

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionOS : TEXCOORD0;
            };

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 345.45));
                p += dot(p, p + 34.345);
                return frac(p.x * p.y);
            }

            float Hash31(float3 p)
            {
                return Hash21(p.xy + p.z * 17.13);
            }

            float ValueNoise3(float3 p)
            {
                float3 i = floor(p);
                float3 f = frac(p);
                float3 u = f * f * (3.0 - 2.0 * f);

                float n000 = Hash31(i);
                float n100 = Hash31(i + float3(1, 0, 0));
                float n010 = Hash31(i + float3(0, 1, 0));
                float n110 = Hash31(i + float3(1, 1, 0));
                float n001 = Hash31(i + float3(0, 0, 1));
                float n101 = Hash31(i + float3(1, 0, 1));
                float n011 = Hash31(i + float3(0, 1, 1));
                float n111 = Hash31(i + float3(1, 1, 1));

                float nx00 = lerp(n000, n100, u.x);
                float nx10 = lerp(n010, n110, u.x);
                float nx01 = lerp(n001, n101, u.x);
                float nx11 = lerp(n011, n111, u.x);
                return lerp(lerp(nx00, nx10, u.y), lerp(nx01, nx11, u.y), u.z);
            }

            float Fbm3(float3 p)
            {
                float v = 0.0;
                float a = 0.5;
                v += ValueNoise3(p) * a; p = p * 2.02 + 17.1; a *= 0.5;
                v += ValueNoise3(p) * a;
                return v;
            }

            float SdRoundBox(float3 p, float3 b, float r)
            {
                float3 q = abs(p) - b + r;
                return length(max(q, 0.0)) + min(max(q.x, max(q.y, q.z)), 0.0) - r;
            }

            float Smin(float a, float b, float k)
            {
                float h = saturate(0.5 + 0.5 * (b - a) / max(k, 1e-4));
                return lerp(b, a, h) - k * h * (1.0 - h);
            }

            float DriftingBlobsN(float3 pn, float t)
            {
                float d = 1e9;
                [unroll]
                for (int i = 0; i < 8; i++)
                {
                    float fi = (float)i;
                    float ang = fi * 0.9 + t * (0.17 + fi * 0.02);
                    float elev = sin(t * 0.29 + fi * 1.7) * 0.85;
                    float3 dir = normalize(float3(cos(ang), elev, sin(ang * 1.21)));
                    float orbit = 0.68 + 0.22 * sin(t * 0.33 + fi * 1.4);
                    float3 c = dir * orbit;
                    float pulse = saturate(0.05 + 0.95 * sin(t * 0.58 + fi * 1.35));
                    float r = (0.10 + 0.14 * saturate(0.5 + 0.5 * sin(t * 0.8 + fi * 2.1))) * pulse;
                    d = Smin(d, length(pn - c) - r, 0.14);
                }
                return d;
            }

            float Map(float3 p, float t)
            {
                float3 core = max(_CoreHalf.xyz, float3(0.2, 0.2, 0.2));
                float s = min(core.x, min(core.y, core.z));
                float3 pn = p / core;

                float r = saturate(_CornerRadius);
                float sdfN = SdRoundBox(pn, float3(1, 1, 1) * 0.86, r);

                sdfN = Smin(sdfN, DriftingBlobsN(pn, t), 0.16);

                float nIsle = Fbm3(pn * max(_IslandScale, 0.8) + float3(t * _IslandSpeed * 0.45, -t * _IslandSpeed * 0.32, t * _IslandSpeed * 0.2));
                float nearEdge = 1.0 - smoothstep(0.0, max(_WarpDepth, 0.05), -sdfN);
                float islandSdf = (0.56 - nIsle) * max(_IslandAmount, 0.15);
                sdfN = Smin(sdfN, lerp(4.0, islandSdf, nearEdge), 0.14);

                float edgeMask = 1.0 - smoothstep(0.0, max(_WarpDepth, 1e-4), abs(sdfN));
                float3 nUV = pn * max(_NoiseScale, 0.8) + float3(t * _NoiseSpeed * 0.55, t * _NoiseSpeed * 0.32, -t * _NoiseSpeed * 0.21);
                float n1 = Fbm3(nUV) * 2.0 - 1.0;
                float3 dUV = pn * max(_DetailScale, 1.5) + float3(-t * _DetailSpeed * 0.7, t * _DetailSpeed * 0.45, t * _DetailSpeed * 0.2);
                float n2 = Fbm3(dUV) * 2.0 - 1.0;
                sdfN -= (n1 * _WarpAmount + n2 * _DetailAmount) * edgeMask;
                return sdfN * s;
            }

            float3 CalcNormal(float3 p, float t)
            {
                float e = 0.04;
                return normalize(float3(
                    Map(p + float3(e, 0, 0), t) - Map(p - float3(e, 0, 0), t),
                    Map(p + float3(0, e, 0), t) - Map(p - float3(0, e, 0), t),
                    Map(p + float3(0, 0, e), t) - Map(p - float3(0, 0, e), t)));
            }

            bool RayBox(float3 ro, float3 rd, float3 b, out float t0, out float t1)
            {
                float3 inv = 1.0 / max(abs(rd), float3(1e-5, 1e-5, 1e-5)) * sign(rd);
                float3 tmin = (-b - ro) * inv;
                float3 tmax = (b - ro) * inv;
                float3 t1s = min(tmin, tmax);
                float3 t2s = max(tmin, tmax);
                t0 = max(max(t1s.x, t1s.y), t1s.z);
                t1 = min(min(t2s.x, t2s.y), t2s.z);
                return t1 >= max(t0, 0.0);
            }

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionOS = input.positionOS.xyz;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return o;
            }

            half4 frag(Varyings i, out float outDepth : SV_Depth) : SV_Target
            {
                float t = _AnimTime;
                if (t <= 0.0001)
                    t = _Time.y;

                float3 meshScale = max(_MeshScale.xyz, float3(0.01, 0.01, 0.01));
                float3 ro = mul(GetWorldToObjectMatrix(), float4(_WorldSpaceCameraPos, 1.0)).xyz * meshScale;
                float3 start = i.positionOS * meshScale;
                float3 rd = start - ro;
                float rdLen = max(length(rd), 1e-5);
                rd /= rdLen;

                float t0, t1;
                if (!RayBox(ro, rd, meshScale * 0.5, t0, t1))
                    discard;

                t0 = max(t0, 0.0);
                float dist = t0;
                float hitDist = -1.0;
                float lastSdf = 1.0;

                [loop]
                for (int s = 0; s < 72; s++)
                {
                    float3 p = ro + rd * dist;
                    float sdf = Map(p, t);
                    lastSdf = sdf;
                    if (sdf < _EdgeSoftness)
                    {
                        hitDist = dist;
                        break;
                    }
                    dist += max(sdf * 0.55, 0.012);
                    if (dist > t1)
                        break;
                }

                if (hitDist < 0.0)
                    discard;

                float3 hit = ro + rd * hitDist;
                float3 n = CalcNormal(hit, t);
                float3 hitOS = hit / meshScale;
                float4 clip = TransformObjectToHClip(hitOS);
                outDepth = clip.z / max(clip.w, 1e-6);

                float3 V = normalize(ro - hit);
                float ndv = saturate(dot(n, V));
                float rim = 0.0;
                if (_RimWidth > 1e-5 && _RimStrength > 1e-5)
                    rim = saturate(pow(1.0 - ndv, 1.4) * _RimStrength);

                half3 rgb = lerp(_Color.rgb, _RimColor.rgb, rim * saturate(_RimWidth * 6.0));
                float alpha = saturate(_LookAlpha);
                float3 hitWS = TransformObjectToWorld(hitOS);
                alpha *= VoidCarSeeThrough(i.positionCS);
                alpha *= VoidCamNearFade(hitWS);
                if (alpha < 0.004)
                    discard;
                return half4(rgb, alpha);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
