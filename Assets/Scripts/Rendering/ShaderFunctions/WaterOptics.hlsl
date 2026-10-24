#ifndef REIMU_WATER_OPTICS_INCLUDED
#define REIMU_WATER_OPTICS_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

float4 _WaterColor;
float4 _AbsorptionColor;
float _Density;
float _ReflectionStrength;
// 従来の反射用パノラマに合わせた固定の回転角。表示中の空の回転は別途C#から渡す。
static const float WATER_SKY_REFLECTION_ROTATION = 95.0f;
TEXTURE2D(_SkyReflectionTex);
SAMPLER(sampler_SkyReflectionTex);
float4 _SkyReflectionTex_TexelSize;
TEXTURE2D(_WaterEnvironmentTex);
SAMPLER(sampler_WaterEnvironmentTex);
float4 _WaterEnvironmentScale;
float4 _WaterEnvironmentRotation;
float4 _WaterEnvironmentTex_TexelSize;

float3 SampleWaterSky(float3 direction)
{
    // SWEとAPICで同じ空・回転・色を使う。従来のSWEのパノラマ配置を保つ。
    float s, c;
    sincos(radians(WATER_SKY_REFLECTION_ROTATION), s, c);
    direction.xz = float2(c * direction.x - s * direction.z,
        s * direction.x + c * direction.z);
    float pole = dot(direction.xz, direction.xz) < 1e-8f ? 1e-4f : 0.0f;
    float2 uv = float2(atan2(direction.x, direction.z + pole) / (2.0f * PI) + 0.5f,
        asin(clamp(direction.y, -1.0f, 1.0f)) / PI + 0.5f);
    float halfTexel = 0.5f * max(_SkyReflectionTex_TexelSize.y, 1e-5f);
    uv.y = clamp(uv.y, halfTexel, 1.0f - halfTexel);
    return SAMPLE_TEXTURE2D_LOD(_SkyReflectionTex, sampler_SkyReflectionTex, uv, 0).rgb;
}

float WaterReflectionAmount(float cosIncident)
{
    // 既存のSWEとAPICに共通の表面反射。水中の吸収とは独立して扱う。
    float fresnel = pow(1.0f - saturate(cosIncident), 3.0f);
    return saturate(_ReflectionStrength * (0.25f + 0.65f * fresnel));
}

float3 SampleWaterEnvironment(float3 direction)
{
    float3 result = SampleWaterSky(direction);
    // 表示中のPanoramicと同じ経緯度・逆回転・色を使う。
    // 従来の反射用パノラマ配置とは異なるので、透過先の空は別に対応させる。
    if (_WaterEnvironmentRotation.y > 0.5f)
    {
        float s, c;
        sincos(radians(_WaterEnvironmentRotation.x), s, c);
        direction.xz = float2(c * direction.x + s * direction.z,
            -s * direction.x + c * direction.z);
        float pole = dot(direction.xz, direction.xz) < 1e-8f ? 1e-4f : 0.0f;
        float2 uv = float2(0.5f - atan2(direction.z, direction.x + pole) / (2.0f * PI),
            asin(clamp(direction.y, -1.0f, 1.0f)) / PI + 0.5f);
        // 空のテクスチャはRepeat設定なので、天頂のv=1が地面側へ折り返すのを防ぐ。
        float halfTexel = 0.5f * max(_WaterEnvironmentTex_TexelSize.y, 1e-5f);
        uv.y = clamp(uv.y, halfTexel, 1.0f - halfTexel);
        result = SAMPLE_TEXTURE2D_LOD(_WaterEnvironmentTex, sampler_WaterEnvironmentTex, uv, 0).rgb
            * _WaterEnvironmentScale.rgb;
    }
    return result;
}

float3 EvaluateWaterTransmittance(float waterDistance)
{
    // 吸収色の各成分は、1m進む間にその色の光を失う強さを表す。
    float3 absorption = max(_AbsorptionColor.rgb, 0.0f) * max(_Density, 0.0f);
    return exp(-absorption * max(waterDistance, 0.0f));
}

float3 EvaluateOceanTransmittance(float waterDistance, float waterDepth)
{
    Light sun = GetMainLight();
    float sunElevation = saturate(sun.direction.y);
    float sunCosine = sqrt(1.0f - (1.0f - sunElevation * sunElevation) / (1.333f * 1.333f));
    // 描画済みの地面を使うため、水面から海底への入射経路もここで減衰させる。
    float opticalDistance = max(waterDistance, 0.0f) + max(waterDepth, 0.0f) / sunCosine;
    return EvaluateWaterTransmittance(opticalDistance);
}

#endif
