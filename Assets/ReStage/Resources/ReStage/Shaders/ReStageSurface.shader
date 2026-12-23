// ReStage surface recolor shader (URP).
// Keeps the real lighting of an empty wall/floor while replacing its color:
//   S(x) = L(x) / L~_W      L = luminance of the camera image at this pixel, L~_W = median luminance of the visible surface
//   C(x) = clamp(rho(x) * S(x))   rho = new paint color or texture
// The camera image is read from URP's opaque texture (_CameraOpaqueTexture), which holds the AR background when the
// background renders "Before Opaques". Requirements: URP asset > Opaque Texture ON (Opaque Downsampling: None).
// _MedianLum is set per wall by SurfaceShadingEstimator through a MaterialPropertyBlock.
// _Mode 1 is the fallback for patterned walls / harsh sun: blurred shading + alpha blend with the original image.
Shader "ReStage/Surface"
{
    Properties
    {
        _BaseColor ("Color (rho)", Color) = (1, 1, 1, 1)
        _BaseMap ("Texture (alpha = tint mask)", 2D) = "white" {}
        _TileSize ("Texture tile size in meters (xy)", Vector) = (1, 1, 0, 0)
        _MedianLum ("Median surface luminance (script)", Float) = 0.5
        _Mode ("Mode: 0 ratio, 1 blend fallback", Float) = 0
        _BlendAlpha ("Fallback blend alpha", Range(0, 1)) = 0.85
        _ShadingStrength ("Real shading strength", Range(0, 1)) = 1
        _MaxRatio ("Max shading ratio", Float) = 1.8
        _BlurPx ("Shading blur radius (pixels)", Float) = 0
        _ShadowStrength ("Virtual furniture shadow strength", Range(0, 1)) = 0.5
        _Opacity ("Opacity", Range(0, 1)) = 1
        _Highlight ("Highlight (selection)", Color) = (0, 0, 0, 0)
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-50" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "ReStageSurface"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite Off
            ZTest LEqual
            Cull Back
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _BaseMap_ST;
                float4 _TileSize;
                float _MedianLum;
                float _Mode;
                float _BlendAlpha;
                float _ShadingStrength;
                float _MaxRatio;
                float _BlurPx;
                float _ShadowStrength;
                float _Opacity;
                float4 _Highlight;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;   // meters: (along wall, height) or (plan x, plan y)
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                VertexPositionInputs p = GetVertexPositionInputs(v.positionOS.xyz);
                o.positionCS = p.positionCS;
                o.positionWS = p.positionWS;
                o.uv = v.uv;
                return o;
            }

            float Lum(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

            float4 frag(Varyings i) : SV_Target
            {
                float2 suv = GetNormalizedScreenSpaceUV(i.positionCS);
                float3 cam = SampleSceneColor(suv);

                // luminance used for shading; optionally low-pass filtered to suppress wall patterns
                float L = Lum(cam);
                if (_BlurPx > 0.5)
                {
                    float2 d = _BlurPx * _ScreenSize.zw;
                    L = (L * 2.0
                        + Lum(SampleSceneColor(suv + float2(d.x, 0))) + Lum(SampleSceneColor(suv - float2(d.x, 0)))
                        + Lum(SampleSceneColor(suv + float2(0, d.y))) + Lum(SampleSceneColor(suv - float2(0, d.y)))
                        + Lum(SampleSceneColor(suv + d)) + Lum(SampleSceneColor(suv - d))) / 8.0;
                }

                float S = L / max(_MedianLum, 1e-3);
                S = min(S, _MaxRatio);
                S = lerp(1.0, S, _ShadingStrength);

                float2 tuv = i.uv / max(_TileSize.xy, 1e-3);
                float4 tex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, tuv);
                float3 rho = tex.rgb * lerp(float3(1, 1, 1), _BaseColor.rgb, tex.a);

                float3 C = rho * S;

                // contact shadows from virtual furniture (main light shadow map)
                float4 shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                float atten = MainLightRealtimeShadow(shadowCoord);
                C *= lerp(1.0, atten, _ShadowStrength);

                if (_Mode > 0.5) C = lerp(cam, C, _BlendAlpha);
                C = lerp(C, _Highlight.rgb, _Highlight.a);
                return float4(saturate(C), _Opacity);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
