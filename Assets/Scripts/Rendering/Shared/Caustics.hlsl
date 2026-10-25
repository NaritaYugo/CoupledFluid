#ifndef REIMU_CAUSTICS_INCLUDED
#define REIMU_CAUSTICS_INCLUDED

#include "Assets/Scripts/Rendering/Shared/OceanLighting.hlsl"

TEXTURE2D(_CausticsTexture);
SAMPLER(sampler_CausticsTexture);
TEXTURE2D(_SweOptics);
SAMPLER(sampler_SweOptics);
float4 _SweOpticsDomain;
float _SweOpticsCellSize;
float _CausticsIntensity, _CausticsTexSize;
float _CausticsDistortion, _CausticsFocusDepth, _CausticsWaveFocus;
float _CausticsFoamShadow, _CausticsAttenuation;

float GetCausticsSweWeight(float2 worldXZ) {
    float2 local = worldXZ - _SweOpticsDomain.xy;
    float2 edgeDistance = min(local, _SweOpticsDomain.zw - local);
    // 境界の勾配が数セルで急変しないよう、最低2セル分を混ぜる。
    float blendWidth = max(_SweFftBlendWidth, 2 * _SweOpticsCellSize);
    return smoothstep(0, blendWidth, min(edgeDistance.x, edgeDistance.y));
}

float2 GetCausticsSweUV(float2 worldXZ) {
    // 領域サイズは検証済みの格子数×格子幅で、両成分とも正。
    return saturate((worldXZ - _SweOpticsDomain.xy) / _SweOpticsDomain.zw);
}

float2 RotateCausticsUV(float2 uv) {
    // 2枚目だけを0.8ラジアン回転させ、同じ向きの繰り返しを抑える
    uv -= 0.5;
    return float2(0.6967067f * uv.x - 0.7173561f * uv.y,
        0.7173561f * uv.x + 0.6967067f * uv.y) + 0.5;
}

float3 ApplyWaterCaustics(float3 background, float3 seabedPos,
    float3 waterPos, float3 waterNormal, float foamThreshold)
{
    Light sun = GetOceanMainLight();
    if (sun.direction.y <= 0 || max(max(sun.color.r, sun.color.g), sun.color.b) <= 0)
        return background;
    if (_CausticsIntensity <= 0 && _CausticsFoamShadow <= 0) return background;

    // 海底のワールド位置で参照し、視点移動でSWE由来の歪みが泳がないようにする
    float sweWeight = GetCausticsSweWeight(seabedPos.xz);
    float4 optics = float4(0, 0, waterPos.y, 0);
    if (sweWeight > 0)
        optics = SAMPLE_TEXTURE2D_LOD(_SweOptics, sampler_SweOptics,
            GetCausticsSweUV(seabedPos.xz), 0);

    float surfaceHeight = lerp(waterPos.y, optics.z, sweWeight);
    float waterDepth = surfaceHeight - seabedPos.y;
    // 水深1mm以下では模様のコントラストがほぼ0なので、屈折とテクスチャ取得を省く。
    if (waterDepth <= 0.001f) return background;

    float3 sweNormal = normalize(float3(-optics.x, 1, -optics.y));
    float3 normal = normalize(lerp(waterNormal, sweNormal, sweWeight));
    float incidence = saturate(dot(normal, sun.direction));
    if (incidence <= 0) return background;

    // 太陽から水中へ入る光を一度だけ屈折させる。海底から逆にたどる近似なので反復は不要
    float3 refracted = refract(-sun.direction, normal, 1 / 1.333f);
    float3 flatRefracted = refract(-sun.direction, float3(0, 1, 0), 1 / 1.333f);
    // 海底へ向かわない光線や、ほぼ水平で交点が遠方へ飛ぶ光線は集光の近似に使わない。
    if (refracted.y >= -0.05f) return background;
    float lightPath = waterDepth / -refracted.y;
    float2 flatEntry = seabedPos.xz - flatRefracted.xz * (waterDepth / -flatRefracted.y);
    float2 waveEntry = seabedPos.xz - refracted.xz * lightPath;
    float2 entry = lerp(flatEntry, waveEntry, _CausticsDistortion);

    // 泡はカメラの視線上ではなく、太陽光が入る位置で調べる
    float foamShadow = 0;
    float entryWeight = GetCausticsSweWeight(entry);
    if (entryWeight > 0 && _CausticsFoamShadow > 0) {
        float foam = _SweStateRead.SampleLevel(sampler_SweOptics, GetCausticsSweUV(entry), 0).w;
        foamShadow = smoothstep(foamThreshold - 0.1f, foamThreshold + 0.1f, foam)
            * entryWeight * _CausticsFoamShadow;
    }

    float pattern = 0;
    if (_CausticsIntensity > 0) {
        float2 uv = entry * (_CausticsTexSize * 0.01f);
        float t = _Time.y;
        #if defined(CAUSTICS_EXPLICIT_LOD)
            float a = SAMPLE_TEXTURE2D_LOD(_CausticsTexture, sampler_CausticsTexture,
                uv + t * float2(-0.05f, 0.1f), 0).r;
            float b = SAMPLE_TEXTURE2D_LOD(_CausticsTexture, sampler_CausticsTexture,
                RotateCausticsUV(uv) - t * float2(0.1f, 0.05f), 0).r;
        #else
            float a = SAMPLE_TEXTURE2D(_CausticsTexture, sampler_CausticsTexture,
                uv + t * float2(-0.05f, 0.1f)).r;
            float b = SAMPLE_TEXTURE2D(_CausticsTexture, sampler_CausticsTexture,
                RotateCausticsUV(uv) - t * float2(0.1f, 0.05f)).r;
        #endif
        // 最小ミップの平均輝度で正規化し、模様の明部と暗部を照明の増減として扱う
        float mean = SAMPLE_TEXTURE2D_LOD(_CausticsTexture, sampler_CausticsTexture,
            float2(0.5, 0.5), 16).r;
        // 暗い/黒いテクスチャで正規化倍率が発散しないようにし、集光の過剰な明暗も制限する。
        pattern = clamp((a + b) * 0.5 / max(mean, 0.03f) - 1, -1, 4);
    }

    // 細波の集光が育つ距離を表す。薄膜では明暗差が0に近づくが、泡の遮光は残る
    // 最小の集光距離は1cm。0指定でも薄膜のコントラストが即座に最大にならないようにする。
    float contrast = waterDepth / (waterDepth + max(_CausticsFocusDepth, 0.01f));
    // SWEは大きな波による集光・散光だけを担当し、細かな線はテクスチャに任せる
    float waveFocus = clamp(1 + 0.25f * waterDepth * optics.w * sweWeight
        * _CausticsWaveFocus, 0.5, 2);
    // 負の減衰率による光の増幅を避ける。
    float attenuation = exp(-max(_CausticsAttenuation, 0) * lightPath);
    float modulation = _CausticsIntensity * contrast * waveFocus * pattern;
    modulation *= 1 - foamShadow;
    // 模様の暗部でも背景を完全な黒や負の色にせず、元の海底の明暗を残す。
    float3 gain = max(float3(0.1f, 0.1f, 0.1f), 1 + sun.color * (incidence * attenuation * modulation));

    // 海底は照明済みの画像なので、主光源が占める割合を見積もって遮光する
    // 環境光だけの海底に、太陽光を遮る泡の影を残さない
    float direct = Luminance(sun.color) * (sun.distanceAttenuation * incidence);
    float ambient = Luminance(SampleWaterAmbient(float3(0, 1, 0)));
    // 入射角や環境光次第では両方0になるので、照明比の0/0を避ける。
    float directShare = direct / max(direct + ambient, 1e-5f);
    float shadowAmount = foamShadow * attenuation * directShare;
    float3 shadowTransmission = lerp(1.0f, saturate(_SubtractiveShadowColor.rgb), shadowAmount);
    return background * gain * shadowTransmission;
}

#endif
