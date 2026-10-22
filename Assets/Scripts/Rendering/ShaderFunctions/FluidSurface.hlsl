#ifndef FLUID_SURFACE_INCLUDED
#define FLUID_SURFACE_INCLUDED

// 流体の水面に共通する計算。位置と法線はワールド座標系で扱う。
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
#include "Assets/Scripts/Math/Noise.hlsl"
#include "Assets/Scripts/Rendering/ShaderFunctions/Caustics.hlsl"
#include "Assets/Scripts/Rendering/ShaderFunctions/WaterOptics.hlsl"

float _FoamIntensity;
float _FoamNoiseScale;
float _FoamNoiseStrength;
float _FoamInteriorContrast;
float4 _FoamColor;
float _FoamBrightness;
float _ReflectionStrength;

struct FluidSurfaceData {
    float3 color;
    float3 emission;
    float smoothness;
    float alpha;
    float foamCoverage;
    float foamLightness;
};

FluidSurfaceData EvaluateFluidSurface(float3 worldPos, float3 worldNormal, float4 positionCS, float surfaceEyeDepth, float foamMask, bool isAPIC)
{
    FluidSurfaceData result;
    float2 screenUV = GetNormalizedScreenSpaceUV(positionCS.xy);
    float2 worldUV = worldPos.xz;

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
        noise = FractalRidgeNoise2D(worldUV * _FoamNoiseScale,
            pixelSize * _FoamNoiseScale);
        if (foamMask >= thresholdHigh + edgeWidth)
            foam = 1.0f;
        else {
            float threshold = _FoamIntensity + (noise - 0.5f) * _FoamNoiseStrength;
            foam = smoothstep(threshold - edgeWidth, threshold + edgeWidth, foamMask);
        }
    }

    // 海底の色と深度を同じ位置から取得し、コースティクスが海底の模様からずれないようにする。
    float2 sceneUV = saturate(screenUV + worldNormal.xz * 0.05f);
    float rawDepth = SampleSceneDepth(sceneUV);
    float sceneEyeDepth = LinearEyeDepth(rawDepth, _ZBufferParams);
    if (sceneEyeDepth <= surfaceEyeDepth)
    {
        // 屈折先が水面より手前の人物や陸地なら、元の画素に戻す。
        sceneUV = screenUV;
        rawDepth = SampleSceneDepth(sceneUV);
        sceneEyeDepth = LinearEyeDepth(rawDepth, _ZBufferParams);
    }
    float3 seabedPos;
    float waterDepth;
    GetSeabedData_float(sceneUV, rawDepth, worldPos, seabedPos, waterDepth);

    float3 background = SampleSceneColor(sceneUV);
    float visibleFoam = isAPIC ? foamMask : foam;
    bool hasSeabed = sceneEyeDepth < _ProjectionParams.z - 0.1f;
    float3 viewDirection = GetWorldSpaceNormalizeViewDir(worldPos);
    // 視点空間のZ差では斜めの視線の経路を短く見積もるので、ワールド座標の距離を使う。
    float waterDistance = hasSeabed ? distance(worldPos, seabedPos) : 100000.0f;
    float verticalDepth = hasSeabed ? waterDepth : waterDistance * abs(viewDirection.y);
    WaterOptics optics = EvaluateWaterOptics(waterDistance, verticalDepth);
    float maxTransmittance = max(optics.transmittance.r,
        max(optics.transmittance.g, optics.transmittance.b));
    if (maxTransmittance * (1.0f - visibleFoam) > 0.005f && hasSeabed)
        background = ApplyWaterCaustics(background, seabedPos, worldPos, worldNormal, _FoamIntensity);

    result.color = isAPIC ? lerp(optics.scattering, float3(1.0, 1.0, 1.0), foam) : float3(foam, foam, foam);
    result.emission = ApplyWaterOptics(background, optics) * (1.0f - visibleFoam);
    result.smoothness = lerp(0.3, 0.9, 1.0 - foam);
    result.alpha = 1.0;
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
