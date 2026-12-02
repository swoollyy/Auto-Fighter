Shader "Racing/VoidTunnelFade"
{
    Properties
    {
        _Color("Darkness", Color) = (0.04, 0.04, 0.045, 1)
        _Density("Density", Range(0.05, 6)) = 3.2
        _FadePower("Fade Power", Range(0.4, 4)) = 1.35
        _EdgeSoft("Side Softness", Range(0.02, 0.5)) = 0.28
        _MaxAlpha("Max Opacity", Range(0.05, 1)) = 1
        _LookAlpha("Look Alpha", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline"="UniversalPipeline"
            "RenderType"="Transparent"
            "Queue"="Transparent+50"
            "IgnoreProjector"="True"
        }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        ZTest LEqual
        Cull Off

        Pass
        {
            Name "VoidTunnelFade"
            Tags { "LightMode"="UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                float _Density;
                float _FadePower;
                float _EdgeSoft;
                float _MaxAlpha;
                float _LookAlpha;
            CBUFFER_END

            float _VoidCamFadeStart;
            float _VoidCamFadeEnd;

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionOS : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
            };

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionOS = input.positionOS.xyz;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                // +Z faces the player, -Z sits on the wall. 0 at the mouth, 1 at the wall.
                float along = saturate(0.5 - i.positionOS.z);
                float veil = pow(along, max(_FadePower, 0.4));

                float2 radial = abs(i.positionOS.xy) * 2.0;
                float soft = max(_EdgeSoft, 0.02);
                float side = 1.0 - smoothstep(1.0 - soft, 1.0, radial.x);
                float vert = 1.0 - smoothstep(1.0 - soft * 1.4, 1.0, radial.y);
                float edge = saturate(side * lerp(0.55, 1.0, vert));

                float fadeEnd = max(_VoidCamFadeEnd, 0.05);
                float fadeStart = max(_VoidCamFadeStart, fadeEnd + 0.05);
                float camFade = smoothstep(fadeEnd, fadeStart, length(i.positionWS - GetCameraPositionWS()));

                float alpha = saturate(veil * max(_Density, 0.2) * 0.62);
                alpha *= edge;
                alpha *= saturate(_MaxAlpha) * saturate(_LookAlpha) * camFade;
                if (alpha < 0.008)
                    discard;

                return half4(_Color.rgb, alpha);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
