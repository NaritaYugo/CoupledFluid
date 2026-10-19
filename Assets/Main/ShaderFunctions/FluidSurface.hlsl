#ifndef FLUID_SURFACE_INCLUDED
#define FLUID_SURFACE_INCLUDED

// 流体の水面に共通する計算。位置と法線はワールド座標系で扱う。
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
#include "Assets/Main/ShaderFunctions/FoamNoise.hlsl"

TEXTURE2D(_CausticsTexture);
SAMPLER(sampler_CausticsTexture);

float4 _WaterColor;
float _FoamIntensity;
float _FoamNoiseScale;
float _FoamNoiseStrength;
float _FoamInteriorContrast;
float4 _FoamColor;
float _FoamBrightness;
float _CausticsIntensity;
float _CausticsTexSize;
float _Density;
float _ReflectionStrength;

struct FluidSurfaceData
{
    float3 color;
    float3 emission;
    float smoothness;
    float alpha;
    float foamCoverage;
    float foamLightness;
};

float2 RotateAroundCenter(float2 uv, float radians)
{
    float s, c;
    sincos(radians, s, c);
    uv -= 0.5;
    return float2(c * uv.x - s * uv.y, s * uv.x + c * uv.y) + 0.5;
}

FluidSurfaceData EvaluateFluidSurface(float3 worldPos, float3 worldNormal, float4 positionCS, float surfaceEyeDepth, float foamMask, bool isAPIC)
{
    FluidSurfaceData result;
    float2 screenUV = GetNormalizedScreenSpaceUV(positionCS.xy);
    float2 worldUV = worldPos.xz;
    float t = _Time.y;

    // SWE/FFTの泡量を細かな境界へ変換する。明らかに水・泡の画素ではノイズを計算しない。
    float pixelSize = fwidth(worldUV.x) + fwidth(worldUV.y);
    float edgeWidth = max(0.5f * fwidth(foamMask)
        + 0.25f * _FoamNoiseStrength * _FoamNoiseScale * pixelSize, 0.015f);
    float thresholdLow = _FoamIntensity - _FoamNoiseStrength * 0.5f;
    float thresholdHigh = _FoamIntensity + _FoamNoiseStrength * 0.5f;
    float foam = 0.0f;
    float noise = 0.5f;
    if (foamMask > thresholdLow - edgeWidth)
    {
        // 境界と泡の内部で同じノイズ値を使い、二度計算しない。
        noise = CoastalFoamNoise(worldUV * _FoamNoiseScale,
            pixelSize * _FoamNoiseScale);
        if (foamMask >= thresholdHigh + edgeWidth)
            foam = 1.0f;
        else
        {
            float threshold = _FoamIntensity + (noise - 0.5f) * _FoamNoiseStrength;
            foam = smoothstep(threshold - edgeWidth, threshold + edgeWidth, foamMask);
        }
    }

    float rawDepth = SampleSceneDepth(screenUV);
    float3 seabedPos;
    float waterDepth;
    GetSeabedData_float(screenUV, rawDepth, worldPos, seabedPos, waterDepth);

    float2 causticsUV;
    float causticsMask;
    GetCausticsUVAndMask_float(seabedPos, waterDepth, worldNormal, 0.0, causticsUV, causticsMask);
    causticsUV *= 0.01;
    float2 causticsUV0 = causticsUV * _CausticsTexSize + t * float2(-0.05, 0.1);
    float2 causticsUV1 = RotateAroundCenter(causticsUV, 0.8) * _CausticsTexSize - t * float2(0.1, 0.05);
    float causticsSample = max(0.0, max(
        SAMPLE_TEXTURE2D(_CausticsTexture, sampler_CausticsTexture, causticsUV0).r,
        SAMPLE_TEXTURE2D(_CausticsTexture, sampler_CausticsTexture, causticsUV1).r));
    float caustics = pow(causticsSample, 1.5)
        * _CausticsIntensity * causticsMask;

    float3 background = SampleSceneColor(screenUV + worldNormal.xz * 0.05);
    // 以前のグラフと同様、視点空間のシーン深度を使って指数関数的に減衰させる。
    float sceneEyeDepth = LinearEyeDepth(rawDepth, _ZBufferParams);
    float visibleFoam = isAPIC ? foamMask : foam;
    float transmittance = (1.0 - visibleFoam) * exp(-_Density * (sceneEyeDepth - surfaceEyeDepth));

    result.color = isAPIC ? lerp(_WaterColor.rgb, float3(1.0, 1.0, 1.0), foam) : float3(foam, foam, foam);
    result.emission = lerp(_WaterColor.rgb, background + float3(caustics, caustics, caustics), transmittance);
    result.smoothness = lerp(0.3, 0.9, 1.0 - foam);
    result.alpha = isAPIC ? _Density : 1.0;
    result.foamCoverage = visibleFoam;
    // 明暗は泡色だけに掛け、泡と水の境界や透過率は変えない。
    float shade = smoothstep(0.25f, 0.75f, noise);
    result.foamLightness = isAPIC ? 1.0f
        : lerp(1.0f, 0.65f + 0.6f * shade, _FoamInteriorContrast);
    return result;
}

half4 ShadeFluidSurface(FluidSurfaceData fluid, float3 worldPos, float3 worldNormal, float4 positionCS, bool useProbeReflection)
{
    float3 viewDir = GetWorldSpaceNormalizeViewDir(worldPos);
    float3 normalWS = normalize(worldNormal);
    // 手続き的に生成した両面の三角形は向きが一定とは限らないため、見えている面を照らす。
    if (dot(normalWS, viewDir) < 0.0)
        normalWS = -normalWS;

    // 元の2種類のグラフと同様、金属度0.1と上で求めた滑らかさでURP Litを使う。
    SurfaceData surface = (SurfaceData)0;
    surface.albedo = fluid.color;
    surface.specular = half3(0.5, 0.5, 0.5);
    surface.metallic = 0.1;
    surface.smoothness = fluid.smoothness;
    surface.normalTS = half3(0, 0, 1);
    surface.emission = fluid.emission;
    surface.occlusion = 1.0;
    surface.alpha = fluid.alpha;

    InputData input = (InputData)0;
    input.positionWS = worldPos;
    input.positionCS = positionCS;
    input.normalWS = normalWS;
    input.viewDirectionWS = viewDir;
    input.shadowCoord = TransformWorldToShadowCoord(worldPos);
    input.bakedGI = SampleSH(input.normalWS);
    input.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(positionCS.xy);
    input.shadowMask = half4(1, 1, 1, 1);
    half4 color = UniversalFragmentPBR(input, surface);

    if (useProbeReflection)
    {
        float NoV = saturate(dot(normalWS, viewDir));
        float3 reflectDir = reflect(-viewDir, normalWS);
        float3 reflection = GlossyEnvironmentReflection(reflectDir, worldPos,
            1.0 - fluid.smoothness, 1.0, input.normalizedScreenSpaceUV);
        float fresnel = pow(1.0 - NoV, 3.0);
        color.rgb += reflection * (0.1 + 0.8 * fresnel) * _ReflectionStrength
            * (1.0 - saturate(fluid.foamCoverage));
    }

    // 泡の色と明るさをマテリアルから調整する。
    color.rgb = lerp(color.rgb, _FoamColor.rgb * _FoamBrightness * fluid.foamLightness,
        saturate(fluid.foamCoverage));
    return color;
}

#endif
