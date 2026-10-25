#ifndef REIMU_WATER_OPTICS_INCLUDED
#define REIMU_WATER_OPTICS_INCLUDED

#include "Assets/Scripts/Rendering/ShaderFunctions/OceanLighting.hlsl"

float4 _WaterColor;
float4 _AbsorptionColor;
float _Density;
float _SingleScattering;
float _ScatteringAnisotropy;
float _ReflectionStrength;
// C#で設定変更時に更新する。Colorの色空間変換も更新側で済ませる。
float3 _WaterAbsorptionCoefficient;
float3 _WaterScatteringCoefficient;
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

float WaterEntryFresnel(float cosine)
{
    // 空気と水の界面。正面の反射率は約2%、すれすれの角度では100%へ近づく。
    float ci = saturate(cosine);
    float ct = sqrt(1.0f - (1.0f - ci * ci) / (1.333f * 1.333f));
    float rs = (ci - 1.333f * ct) / max(ci + 1.333f * ct, 1e-6f);
    float rp = (1.333f * ci - ct) / max(1.333f * ci + ct, 1e-6f);
    return 0.5f * (rs * rs + rp * rp);
}

float WaterReflectionAmount(float cosIncident)
{
    // 1でフレネルの値。SWEとAPICで同じ界面として扱う。
    return saturate(_ReflectionStrength * WaterEntryFresnel(cosIncident));
}

float3 SampleWaterEnvironment(float3 direction)
{
    float3 result = 0.0f;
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
    else
        result = SampleWaterSky(direction);
    return result;
}

float3 GetWaterScatteringCoefficient()
{
    // RGB別の散乱係数。色を変えても、ここから吸収を追加しない。
    return _WaterScatteringCoefficient;
}

float3 GetWaterAbsorptionCoefficient()
{
    // 吸収色の各成分は、1m進む間にその色の光を失う強さを表す。
    return _WaterAbsorptionCoefficient;
}

float3 GetWaterExtinctionCoefficient()
{
    // 一度も散乱せずに届く背景には、吸収と全散乱を使う。
    return GetWaterAbsorptionCoefficient() + GetWaterScatteringCoefficient();
}

float3 EvaluateWaterTransmittance(float waterDistance)
{
    return exp(-GetWaterExtinctionCoefficient() * max(waterDistance, 0.0f));
}

#include "Assets/Scripts/Rendering/ShaderFunctions/WaterScattering.hlsl"
#include "Assets/Scripts/Rendering/ShaderFunctions/OceanWaterOptics.hlsl"

#endif
