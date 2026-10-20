#ifndef REIMU_WATER_OPTICS_INCLUDED
#define REIMU_WATER_OPTICS_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

// 水の色は散乱光に使う。吸収色の各成分は、その色の光を失う強さを表す。
float4 _WaterColor;
float4 _AbsorptionColor;
float _Density;

// 散乱と吸収の基本的な比率は海水向けに固定し、調整項目を増やさない。
static const float WATER_SCATTERING_RATIO = 0.08f;

struct WaterOptics
{
    float3 transmittance;
    float3 scattering;
};

void GetWaterCoefficients(out float3 extinction, out float3 scattering)
{
    float density = max(_Density, 0.0f);
    float3 absorption = max(_AbsorptionColor.rgb, 0.0f) * density;
    scattering = saturate(_WaterColor.rgb) * (WATER_SCATTERING_RATIO * density);
    // 吸収に加え、視線の外へ散乱する光も透過光から差し引く。
    extinction = absorption + scattering;
}

float3 GetWaterIllumination(out float lightVerticalCosine)
{
    Light sun = GetMainLight();
    float sunElevation = saturate(sun.direction.y);
    // 平均的な水平水面へ入る光として、屈折後の太陽の角度を近似する。
    const float inverseIor = 1.0f / 1.333f;
    lightVerticalCosine = sqrt(1.0f - (1.0f - sunElevation * sunElevation)
        * inverseIor * inverseIor);
    float3 sunlight = max(sun.color, 0.0f) * sunElevation;
    float3 ambient = max(SampleSH(float3(0, 1, 0)), 0.0f);
    // 太陽と環境光を、等方的な一回散乱の入射光としてまとめる。
    return (sunlight + ambient) * (1.0f / (4.0f * PI));
}

WaterOptics EvaluateWaterOptics(float waterDistance, float waterDepth)
{
    float3 extinction, scattering;
    GetWaterCoefficients(extinction, scattering);
    float lightVerticalCosine;
    float3 illumination = GetWaterIllumination(lightVerticalCosine);
    float distance = max(waterDistance, 0.0f);
    // 海底から視点への経路と、水面から海底へ入射する経路を合わせる。
    float opticalDistance = distance + max(waterDepth, 0.0f) / lightVerticalCosine;
    WaterOptics result;
    result.transmittance = exp(-extinction * opticalDistance);
    // 均一な水の中で、入射光と視線方向の減衰を一回散乱の式で積分する。
    // 水の色を最終色として加算せず、照明と散乱係数から届く光を求める。
    result.scattering = illumination * scattering / max(extinction, 1e-6f)
        * (distance / max(opticalDistance, 1e-6f)) * (1.0f - result.transmittance);
    return result;
}

float3 EvaluateDeepWaterScattering(float3 viewDirection)
{
    float3 extinction, scattering;
    GetWaterCoefficients(extinction, scattering);
    float lightVerticalCosine;
    float3 illumination = GetWaterIllumination(lightVerticalCosine);
    // 海底が見えない遠景は、上の積分を十分長い経路へ延ばした極限を使う。
    // 深度テクスチャや反復計算を使わず、水面付近で散乱する光だけを残す。
    float pathFactor = 1.0f + abs(viewDirection.y) / lightVerticalCosine;
    return illumination * scattering / max(extinction, 1e-6f) / pathFactor;
}

float3 ApplyWaterOptics(float3 background, WaterOptics optics)
{
    return background * optics.transmittance + optics.scattering;
}

#endif
