#ifndef COUPLING_FLUID_OCEAN_LIGHTING_INCLUDED
#define COUPLING_FLUID_OCEAN_LIGHTING_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

// RenderSettings.ambientProbeをC#から渡す。全画面描画でも同じ環境照明を使う
float4 _WaterAmbientSH[7];

float3 SampleWaterAmbient(float3 normal) {
    // SH近似は明暗差の大きい環境で負になることがあるため、光としての下限0を保つ
    return max(SHEvalLinearL0L1(normal, _WaterAmbientSH[0], _WaterAmbientSH[1], _WaterAmbientSH[2])
        + SHEvalLinearL2(normal, _WaterAmbientSH[3], _WaterAmbientSH[4],
            _WaterAmbientSH[5], _WaterAmbientSH[6]), 0.0f);
}

Light GetOceanMainLight() {
    Light sun = GetMainLight();
    // 通常のGetMainLightは、Rendererごとのunity_LightData.zで光を無効にする
    // 海は手続き描画・全画面描画でも共通の主光源を使うため、その値には依存しない
    // URPが選んだ光の方向・色・強さはそのまま使う。主光源がなければ色は0になる
    sun.distanceAttenuation = 1.0f;
    return sun;
}

float GetOceanMainLightVisibility(float3 worldPosition) {
    // シャドウ距離のフェードを含め、URPの主光源の影を水面の位置で評価する
    return MainLightShadow(TransformWorldToShadowCoord(worldPosition), worldPosition,
        half4(1, 1, 1, 1), half4(0, 0, 0, 0));
}

float3 EvaluateOceanFoamLighting(float3 normal, float strength, float lightVisibility) {
    if (strength <= 0.0f) return 1.0f;
    Light sun = GetOceanMainLight();
    float diffuse = saturate(dot(normal, sun.direction)) * saturate(lightVisibility);

    // URPがRealtime Shadow Colorを、色空間変換済みで渡している
    // 影色も光の量として使うので、負のRGBを照明へ持ち込まない
    float3 ambient = lerp(max(_SubtractiveShadowColor.rgb, 0.0f), SampleWaterAmbient(normal), diffuse);
    float3 lighting = ambient + sun.color * (sun.distanceAttenuation * diffuse);
    return lerp(1.0f, lighting, saturate(strength));
}

float3 EvaluateOceanFoamLighting(float3 normal, float strength) {
    return EvaluateOceanFoamLighting(normal, strength, 1.0f);
}

#endif
