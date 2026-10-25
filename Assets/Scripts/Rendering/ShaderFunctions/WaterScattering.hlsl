#ifndef REIMU_WATER_SCATTERING_INCLUDED
#define REIMU_WATER_SCATTERING_INCLUDED

#include "Assets/Scripts/Rendering/ShaderFunctions/OceanLighting.hlsl"

float WaterScatteringPhase(float cosine)
{
    // Henyey-Greenstein位相関数。正のgで、光の進行方向に散乱しやすくなる。
    float g = clamp(_ScatteringAnisotropy, -0.9f, 0.9f);
    float denominator = max(1.0f + g * g - 2.0f * g * clamp(cosine, -1.0f, 1.0f), 0.001f);
    return (1.0f - g * g) / (4.0f * PI * denominator * sqrt(denominator));
}

float3 IntegrateWaterSingleScattering(float distance, float nearLightPath, float farLightPath)
{
    // 視線上の位置sに対し、入射経路ell(s)を両端の値で線形近似する。
    // 積分 exp(-sigma_t * (s + ell(s))) ds を解析的に計算し、レイマーチを省く。
    float3 extinction = GetWaterExtinctionCoefficient();
    float3 nearOpticalDepth = extinction * max(nearLightPath, 0.0f);
    float3 farOpticalDepth = extinction * (max(distance, 0.0f) + max(farLightPath, 0.0f));
    float3 difference = abs(farOpticalDepth - nearOpticalDepth);
    float3 mean = (1.0f - exp(-difference)) / max(difference, 1e-4f);
    // 光路差が0に近いときの桁落ちと0除算を避ける。
    float3 series = 1.0f - difference * 0.5f + difference * difference / 6.0f;
    mean = lerp(series, mean, step(0.01f, difference));
    return max(distance, 0.0f) * exp(-min(nearOpticalDepth, farOpticalDepth)) * mean;
}

float2 WaterBoundaryDepths(float3 nearPosition, float3 farPosition,
    float3 boundaryPosition, float3 normal, float density)
{
    return max(float2(dot(boundaryPosition - nearPosition, normal),
        dot(boundaryPosition - farPosition, normal)), 0.0f) * density;
}

float3 EvaluateBoundarySkyScattering(float distance, float2 depths, float3 normal)
{
    // 半球の空を環境照明SHで平均化し、法線方向から入る代表光線にまとめる。
    // 位相関数の半球積分は等方散乱の1/2で近似する。雲の模様を直接貼らない。
    float3 lighting = 0.5f * SampleWaterAmbient(normal) * (1.0f - WaterEntryFresnel(1.0f));
    return lighting * IntegrateWaterSingleScattering(distance, depths.x, depths.y);
}

float3 EvaluateWaterSegmentScattering(float3 nearPosition, float3 farPosition, float opticalDistance,
    float3 frontPosition, float3 frontNormal, float3 backPosition, float3 backNormal, bool hasAirExit)
{
    if (_SingleScattering <= 0.0f || opticalDistance <= 0.0f) return 0.0f;

    float3 segment = farPosition - nearPosition;
    float geometricDistance = length(segment);
    if (geometricDistance <= 1e-5f) return 0.0f;
    float3 rayDirection = segment / geometricDistance;
    // SSFRの描画球を膨らませても、粒子体積から求めた光路を使う。
    float density = opticalDistance / geometricDistance;
    float2 frontDepths = WaterBoundaryDepths(nearPosition, farPosition,
        frontPosition, frontNormal, density);
    float3 scattering = EvaluateBoundarySkyScattering(opticalDistance, frontDepths, frontNormal);
    float2 backDepths = 0.0f;
    if (hasAirExit)
    {
        backDepths = WaterBoundaryDepths(nearPosition, farPosition, backPosition, backNormal, density);
        scattering += EvaluateBoundarySkyScattering(opticalDistance, backDepths, backNormal);
    }

    Light sun = GetOceanMainLight();
    float3 normal = frontNormal;
    float2 depths = frontDepths;
    float frontCosine = dot(frontNormal, sun.direction);
    float backCosine = dot(backNormal, sun.direction);
    // 太陽光は一つの入射面から取る。両面が光源を向く場合は近い側を使う。
    float2 airCosines = saturate(float2(frontCosine, backCosine));
    float2 waterCosines = sqrt(1.0f - (1.0f - airCosines * airCosines) / (1.333f * 1.333f));
    float frontPath = (frontDepths.x + frontDepths.y) / waterCosines.x;
    float backPath = (backDepths.x + backDepths.y) / waterCosines.y;
    if (hasAirExit && backCosine > 0.0f && (frontCosine <= 0.0f || backPath < frontPath))
    {
        normal = backNormal;
        depths = backDepths;
    }
    float incidence = dot(normal, sun.direction);
    if (incidence > 0.0f)
    {
        float3 toLightInside = -refract(-sun.direction, normal, 1.0f / 1.333f);
        float cosine = max(dot(toLightInside, normal), 0.001f);
        float2 lightPaths = depths / cosine;
        float phase = WaterScatteringPhase(dot(toLightInside, rayDirection));
        float3 lighting = sun.color * (sun.distanceAttenuation * (1.0f - WaterEntryFresnel(incidence)) * phase);
        scattering += lighting * IntegrateWaterSingleScattering(opticalDistance, lightPaths.x, lightPaths.y);
    }
    return GetWaterScatteringCoefficient() * scattering;
}

float3 EvaluateApicSingleScattering(float3 frontNormal, float3 viewDirection, float opticalDistance)
{
    // 照明側の形状を、平行な二面を持つ有限の層で近似する。
    // SSFRの遠い粒子やSWEによる裏面の切り取りを、入射面の切り替えに使わない。
    // 背景の取得方法や屈折追跡の成否によらず、同じ光路で一度だけ評価する。
    // 一様な媒質なので位置の原点は任意。視線に沿う実効厚みから層を作り、
    // 裏面深度が欠けた画素でも散乱が0へ切り替わらないようにする。
    float3 backPosition = -viewDirection * max(opticalDistance, 0.0f);
    return EvaluateWaterSegmentScattering(0.0f, backPosition, opticalDistance,
        0.0f, frontNormal, backPosition, -frontNormal, true);
}

#endif
