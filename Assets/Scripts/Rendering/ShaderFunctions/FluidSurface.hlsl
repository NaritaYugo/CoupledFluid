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
float _FoamLightingStrength;

struct FluidSurfaceData {
    float3 emission;
    float alpha;
    float foamCoverage;
    float foamLightness;
};

FluidSurfaceData EvaluateFluidSurface(float3 worldPos, float3 worldNormal, float4 positionCS, float surfaceEyeDepth, float foamMask)
{
    FluidSurfaceData result = (FluidSurfaceData)0;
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

    result.alpha = 1.0f;
    result.foamCoverage = foam;
    // 明暗は泡色だけに掛け、泡と水の境界や透過率は変えない。
    float shade = smoothstep(0.25f, 0.75f, noise);
    result.foamLightness = lerp(1.0f, 0.65f + 0.6f * shade, _FoamInteriorContrast);
    // 完全に泡で覆われる画素では、水中の色は最終的に0倍される。
    [branch]
    if (foam < 1.0f)
    {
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
        float visibleFoam = foam;
        bool hasSeabed = sceneEyeDepth < _ProjectionParams.z - 0.1f;
        // 視点空間のZ差では斜めの視線の経路を短く見積もるので、ワールド座標の距離を使う。
        float waterDistance = hasSeabed ? distance(worldPos, seabedPos) : 100000.0f;
        float3 viewDirection = GetWorldSpaceNormalizeViewDir(worldPos);
        float verticalDepth = hasSeabed ? waterDepth : waterDistance * abs(viewDirection.y);
        OceanWaterOptics optics = EvaluateOceanWaterOptics(waterDistance, verticalDepth);
        float maxTransmittance = max(optics.bottomTransmission.r,
            max(optics.bottomTransmission.g, optics.bottomTransmission.b));
        if (maxTransmittance * (1.0f - visibleFoam) > 0.005f && hasSeabed)
            background = ApplyWaterCaustics(background, seabedPos, worldPos, worldNormal, _FoamIntensity);

        float3 bottomColor = hasSeabed ? background : 0.0f;
        result.emission = ApplyOceanWaterOptics(bottomColor, optics) * (1.0f - visibleFoam);
    }
    return result;
}

half4 ShadeFluidSurface(FluidSurfaceData fluid, float3 normalWS, float3 worldPos)
{
    // 水中の消散・散乱はEvaluateFluidSurface、界面の反射はApplySkyReflectionで計算する。
    // ここでさらにURP Litの鏡面反射を足すと、SWEだけ反射が二重になってしまう。
    float3 foam = _FoamColor.rgb * (_FoamBrightness * fluid.foamLightness);
    if (fluid.foamCoverage > 0.001f && _FoamLightingStrength > 0.0f)
    {
        float visibility = GetOceanMainLightVisibility(worldPos);
        // 内部ノイズの暗部も、無彩色の明度変化だけにせず指定した影色へ寄せる。
        visibility *= saturate(fluid.foamLightness);
        foam *= EvaluateOceanFoamLighting(normalWS, _FoamLightingStrength, visibility);
    }
    return half4(fluid.emission + foam * saturate(fluid.foamCoverage), fluid.alpha);
}

#endif
