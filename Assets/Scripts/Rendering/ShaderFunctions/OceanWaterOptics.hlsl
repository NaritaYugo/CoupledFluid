#ifndef REIMU_OCEAN_WATER_OPTICS_INCLUDED
#define REIMU_OCEAN_WATER_OPTICS_INCLUDED

struct OceanWaterOptics
{
    float3 bottomTransmission;
    float3 scattering;
};

float WaterBackscatterFraction()
{
    // HG位相関数を後方半球で積分する。前方へ少し曲がった光まで吸収として捨てない。
    float g = clamp(_ScatteringAnisotropy, -0.9f, 0.9f);
    if (abs(g) < 0.01f) return 0.5f - 0.75f * g;
    return saturate((1.0f - g * g) / (2.0f * g)
        * (rsqrt(1.0f + g * g) - 1.0f / (1.0f + g)));
}

OceanWaterOptics EvaluateOceanWaterOptics(float waterDistance, float waterDepth)
{
    // Leeら(1998)の、海底反射と水柱の散乱を分ける半解析モデルをRGB用に近似する。
    // 論文は主に上方からの観測を扱うため、斜めの視線には実際の視線距離を代入する。
    OceanWaterOptics result = (OceanWaterOptics)0;
    float distance = max(waterDistance, 0.0f);
    float depth = max(waterDepth, 0.0f);
    float3 absorption = GetWaterAbsorptionCoefficient();
    float3 backscattering = GetWaterScatteringCoefficient() * WaterBackscatterFraction();
    float3 attenuation = absorption + backscattering;
    float3 u = saturate(backscattering / max(attenuation, 1e-6f));

    // 水中での往復距離は同じではない。海底由来の光と水柱由来の光にも別の係数を使う。
    // 元の1.1 * sqrt(...)をu=0で1へ合わせ、散乱ゼロではBeer-Lambert則へ戻す。
    float3 bottomFactor = 1.0f + 1.1f * (sqrt(1.0f + 4.9f * u) - 1.0f);
    float3 columnFactor = 1.2f * sqrt(1.0f + 2.0f * u);

    Light sun = GetOceanMainLight();
    float sunElevation = saturate(sun.direction.y);
    float sunCosine = sqrt(1.0f - (1.0f - sunElevation * sunElevation) / (1.333f * 1.333f));
    float sunDistance = depth / sunCosine;
    // 一様な空の余弦重み付き入射を、屈折後の平均鉛直方向余弦で代表させる。
    const float skyCosine = 0.842f;
    float skyDistance = depth / skyCosine;
    float3 sunLighting = sun.color * (sun.distanceAttenuation * sunElevation);
    float3 skyLighting = SampleWaterAmbient(float3(0, 1, 0));

    // 背景はすでに照明済みの海底色。材質を再描画せず、太陽・空の照明比で入射の減衰を掛ける。
    // 海底を水平な拡散面とする近似なので、鏡面反射や発光を分離するものではない。
    float3 sunWeight = sunLighting / max(sunLighting + skyLighting, 1e-5f);
    float3 downSun = exp(-attenuation * sunDistance);
    float3 downSky = exp(-attenuation * skyDistance);
    float3 returnBottom = exp(-attenuation * bottomFactor * distance);
    result.bottomTransmission = lerp(downSky, downSun, sunWeight) * returnBottom;

    // 深い水の水中リモートセンシング反射率。照明を掛け、Unityの拡散照明の単位へ揃える。
    float3 deepReflectance = (0.070f + 0.155f * pow(max(u, 0.0f), 0.752f)) * u;
    // 元論文の1.03は深さ0で負の値を作るため1へ変更し、薄膜では寄与が0になるようにする。
    float3 columnSun = 1.0f - exp(-attenuation * (sunDistance + columnFactor * distance));
    float3 columnSky = 1.0f - exp(-attenuation * (skyDistance + columnFactor * distance));
    result.scattering = PI * deepReflectance * (sunLighting * columnSun + skyLighting * columnSky);
    return result;
}

float3 ApplyOceanWaterOptics(float3 bottomColor, OceanWaterOptics optics)
{
    // 海底由来の透過光と、水柱で方向を変えて届いた光を一度ずつ合成する。
    return bottomColor * optics.bottomTransmission + optics.scattering;
}

#endif
