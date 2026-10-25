#ifndef REIMU_OCEAN_WATER_OPTICS_INCLUDED
#define REIMU_OCEAN_WATER_OPTICS_INCLUDED

struct OceanWaterOptics
{
    float3 bottomTransmission;
    float3 scattering;
};

// HG後方散乱率、往復距離の係数、深水の反射率はC#で設定変更時だけ計算する。
float3 _OceanAttenuation;
float3 _OceanBottomFactor;
float3 _OceanColumnFactor;
float4 _OceanDeepReflectance;

OceanWaterOptics EvaluateOceanWaterOptics(float waterDistance, float waterDepth) {
    // Leeら(1998)の、海底反射と水柱の散乱を分ける半解析モデルをRGB用に近似する
    // 論文は主に上方からの観測を扱うため、斜めの視線には実際の視線距離を代入する
    OceanWaterOptics result = (OceanWaterOptics)0;
    // 距離と水深は、背景を取得する側で非負にして渡す。
    float distance = waterDistance;
    float depth = waterDepth;
    float3 attenuation = _OceanAttenuation;

    Light sun = GetOceanMainLight();
    float sunElevation = saturate(sun.direction.y);
    float sunCosine = sqrt(1.0f - (1.0f - sunElevation * sunElevation) / (1.333f * 1.333f));
    float sunDistance = depth / sunCosine;

    // 一様な空の余弦重み付き入射を、屈折後の平均鉛直方向余弦で代表させる
    const float skyCosine = 0.842f;
    float skyDistance = depth / skyCosine;
    float3 sunLighting = sun.color * (sun.distanceAttenuation * sunElevation);
    float3 skyLighting = SampleWaterAmbient(float3(0, 1, 0));

    // 背景はすでに照明済みの海底色。材質を再描画せず、太陽・空の照明比で入射の減衰を掛ける
    // 海底を水平な拡散面とする近似なので、鏡面反射や発光を分離するものではない。
    // 太陽光と環境光が両方0のチャンネルでも、照明比が0/0にならないようにする。
    float3 sunWeight = sunLighting / max(sunLighting + skyLighting, 1e-5f);
    float3 downSun = exp(-attenuation * sunDistance);
    float3 downSky = exp(-attenuation * skyDistance);
    float3 returnBottom = exp(-attenuation * _OceanBottomFactor * distance);
    result.bottomTransmission = lerp(downSky, downSun, sunWeight) * returnBottom;

    // 深い水の水中リモートセンシング反射率。照明を掛け、Unityの拡散照明の単位へ揃える
    // 元論文の1.03は深さ0で負の値を作るため1へ変更し、薄膜では寄与が0になるようにする
    float3 columnSun = 1.0f - exp(-attenuation * (sunDistance + _OceanColumnFactor * distance));
    float3 columnSky = 1.0f - exp(-attenuation * (skyDistance + _OceanColumnFactor * distance));
    result.scattering = PI * _OceanDeepReflectance.rgb * (sunLighting * columnSun + skyLighting * columnSky);
    return result;
}

float3 EvaluateDistantWaterScattering() {
    // 十分に減衰する設定では距離依存の指数関数を省く。極端に透明な設定では元の式を使う
    float3 scattering = 0.0f;
    [branch]
    if (_OceanDeepReflectance.w < 0.5f) {
        OceanWaterOptics optics = EvaluateOceanWaterOptics(100000.0f, 100000.0f);
        scattering = optics.scattering;
    } else {
        Light sun = GetOceanMainLight();
        float3 sunLighting = sun.color * (sun.distanceAttenuation * saturate(sun.direction.y));
        scattering = PI * _OceanDeepReflectance.rgb * (sunLighting + SampleWaterAmbient(float3(0, 1, 0)));
    }
    return scattering;
}

float3 ApplyOceanWaterOptics(float3 bottomColor, OceanWaterOptics optics) {
    // 海底由来の透過光と、水柱で方向を変えて届いた光を一度ずつ合成する
    return bottomColor * optics.bottomTransmission + optics.scattering;
}

#endif
