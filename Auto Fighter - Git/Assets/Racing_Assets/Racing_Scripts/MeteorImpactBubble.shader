Shader "Racing/MeteorImpactBubble"
{
    Properties
    {
        [MainColor] _Color("Color", Color) = (1, 0.55, 0.15, 0.85)
        _RimPower("Rim Power", Range(0.5, 8)) = 2.4
        _RimIntensity("Rim Intensity", Range(0, 6)) = 2.2
        _Fill("Fill", Range(0, 0.4)) = 0.07
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
        }

        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            Name "MeteorImpactBubble"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half _RimPower;
                half _RimIntensity;
                half _Fill;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float3 n = normalize(input.normalWS);
                float3 v = GetWorldSpaceNormalizeViewDir(input.positionWS);
                float ndv = saturate(abs(dot(n, v)));
                float fresnel = pow(1.0 - ndv, _RimPower);
                half4 col = _Color;
                col.a *= saturate(_Fill + fresnel * _RimIntensity);
                col.rgb *= 1.0 + fresnel * 1.35;
                return col;
            }
            ENDHLSL
        }
    }

    FallBack Off
}
