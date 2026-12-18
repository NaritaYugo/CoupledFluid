#ifndef COUPLING_FLUID_WATER_OPTICS_INCLUDED
#define COUPLING_FLUID_WATER_OPTICS_INCLUDED

#include "Assets/Scripts/Rendering/Shared/OceanLighting.hlsl"
#include "Assets/Scripts/Math/BasicFunctions.hlsl"
#include "Assets/Scripts/Math/LinearSampler.hlsl"

float _ReflectionStrength;
// C#で設定変更時に更新する。Colorの色空間変換も更新側で済ませる。
float3 _WaterAbsorptionCoefficient;
float3 _WaterScatteringCoefficient;
// 従来の反射用パノラマに合わせた固定の回転角。表示中の空の回転は別途C#から渡す
static const float WATER_SKY_REFLECTION_ROTATION = 0.0f;
TEXTURE2D(_SkyReflectionTex);
SAMPLER(sampler_SkyReflectionTex);
float4 _SkyReflectionTex_TexelSize;
TEXTURE2D(_WaterEnvironmentTex);
SAMPLER(sampler_WaterEnvironmentTex);
float4 _WaterEnvironmentScale;
float4 _WaterEnvironmentRotation;
float4 _WaterEnvironmentTex_TexelSize;

float3 SampleSphere(Texture2D<float4> tex, SamplerState sampler_, float3 direction, float4 texelSize) {
    // 天頂・天底の経度だけを固定し、atan2(0, 0)を避ける
    float pole = sq(direction.xz) < 1e-8f ? 1e-4f : 0;

    float2 uv;
    uv.x = 0.5f - atan2(direction.z, direction.x + pole) / (2 * PI);
    uv.y = asin(clamp(direction.y, -1, 1)) / PI + 0.5f;

    // 空のテクスチャはRepeat設定なので、天頂のv=1が地面側へ折り返すのを防ぐ
    float halfTexel = 0.5f * texelSize.y;
    uv.y = clamp(uv.y, halfTexel, 1 - halfTexel);
    return SAMPLE_TEXTURE2D_LOD(tex, sampler_, uv, 0).rgb;
}

float3 SampleWaterSky(float3 dir) {
    dir.xz = rotate(dir.xz, WATER_SKY_REFLECTION_ROTATION);

    return SampleSphere(_SkyReflectionTex, sampler_SkyReflectionTex, dir, _SkyReflectionTex_TexelSize);
}

float WaterEntryFresnel(float cosine) {
    // 空気と水の界面。正面の反射率は約2%、すれすれの角度では100%へ近づく
    float ci = saturate(cosine);
    float ct = sqrt(1 - (1 - sq(ci)) / sq(1.333));
    
    float rs = (ci - 1.333f * ct) / (ci + 1.333f * ct);
    float rp = (1.333f * ci - ct) / (1.333f * ci + ct);
    return 0.5f * (sq(rs) + sq(rp));
}

float WaterReflectionAmount(float cosIncident) {
    return saturate(_ReflectionStrength * WaterEntryFresnel(cosIncident));
}

float3 SampleWaterEnvironment(float3 dir){
    float3 result;
    
    if (_WaterEnvironmentRotation.y > 0.5f) {
        dir.xz = rotate(dir.xz, _WaterEnvironmentRotation.x);

        result = SampleSphere(_WaterEnvironmentTex, sampler_WaterEnvironmentTex, dir, _WaterEnvironmentTex_TexelSize);
        result *= _WaterEnvironmentScale.rgb;
    }
    else
        result = SampleWaterSky(dir);
    return result;
}

float3 EvaluateWaterTransmittance(float waterDistance) {
    // 背景から失われる光には、吸収と散乱の両方を含める。距離は呼び出し側で非負にする。
    return exp(-(_WaterAbsorptionCoefficient + _WaterScatteringCoefficient) * waterDistance);
}

#include "Assets/Scripts/Rendering/Shared/OceanWaterOptics.hlsl"

#endif
