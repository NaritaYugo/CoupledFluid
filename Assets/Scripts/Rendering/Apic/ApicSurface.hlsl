#ifndef APIC_SURFACE_INCLUDED
#define APIC_SURFACE_INCLUDED

#include "Assets/Scripts/Rendering/Apic/ApicScreenSpaceCommon.hlsl"
#include "Assets/Scripts/Rendering/Apic/ApicRefraction.hlsl"

float3 ReconstructSurfaceNormal(float eyeDepth, float2 slope, float3 viewRay) {
    float2 projectionScale = 2.0f / float2(UNITY_MATRIX_P._m00, UNITY_MATRIX_P._m11);

    #if UNITY_UV_STARTS_AT_TOP
        projectionScale.y = -projectionScale.y;
    #endif

    float3 tangentX, tangentY;
    if (unity_OrthoParams.w > 0.5f) {
        tangentX = float3(projectionScale.x, 0, -slope.x);
        tangentY = float3(0, projectionScale.y, -slope.y);
    } else {
        tangentX = float3(projectionScale.x * eyeDepth, 0, 0) + viewRay * slope.x;
        tangentY = float3(0, projectionScale.y * eyeDepth, 0) + viewRay * slope.y;
    }
    float3 normalVS = cross(tangentY, tangentX);
    return normalize(mul((float3x3)UNITY_MATRIX_I_V, normalVS));
}

float2 ReadFrontDepthForNormal(float2 uv, float centerDepth) {
    float2 sampleValue = SAMPLE_TEXTURE2D_X_LOD(_SSFRFilteredDepth, sampler_LinearClamp, uv, 0).xy;
    // 隣接画素が空でも0/0を作らない。無効画素の法線への寄与はvalidで0にする。
    float valid = step(1e-5f, sampleValue.y);
    float depth = lerp(centerDepth, sampleValue.x / max(sampleValue.y, 1e-5f), valid);
    float difference = (depth - centerDepth) / _SSFRDepthEdgeScale;
    float weight = valid * saturate(sampleValue.y) * exp(-0.5f * difference * difference);
    return float2(depth, weight);
}

float3 ReconstructFrontNormal(float2 uv, float eyeDepth, float3 worldPosition) {
    // ddx/ddyの2x2画素単位の勾配を照明に使うと、強い散乱に格子状の線が残る。
    // 平滑化済みの深度を左右・上下から読み、離れた水塊は連続した重みで除く。
    float2 left = ReadFrontDepthForNormal(uv - float2(_SSFRInvSize.x, 0), eyeDepth);
    float2 right = ReadFrontDepthForNormal(uv + float2(_SSFRInvSize.x, 0), eyeDepth);
    float2 top = ReadFrontDepthForNormal(uv - float2(0, _SSFRInvSize.y), eyeDepth);
    float2 bottom = ReadFrontDepthForNormal(uv + float2(0, _SSFRInvSize.y), eyeDepth);

    float2 slope;
    // 輪郭では左右または上下の両方が無効になるため、重みの和には下限が必要。
    slope.x = ((eyeDepth - left.x) * left.y + (right.x - eyeDepth) * right.y)
        / max(left.y + right.y, 1e-5f) / _SSFRInvSize.x;
    slope.y = ((eyeDepth - top.x) * top.y + (bottom.x - eyeDepth) * bottom.y)
        / max(top.y + bottom.y, 1e-5f) / _SSFRInvSize.y;
    float3 viewRay = TransformWorldToView(worldPosition) / eyeDepth;
    return ReconstructSurfaceNormal(eyeDepth, slope, viewRay);
}

float2 GetFoamNoisePosition(float3 worldPosition) {
    // 高さも混ぜた斜めの投影で、側面の模様が縦縞になるのを避ける。
    return float2(worldPosition.x + worldPosition.y * 0.61f,
        worldPosition.z + worldPosition.y * 0.37f) * _FoamNoiseScale;
}

float GetFoamLightness(float noise) {
    return lerp(1.0f, 0.7f + 0.5f * smoothstep(0.25f, 0.75f, noise), _FoamInteriorContrast);
}

float GetFoamShadingDepth(float2 field) {
    // 法線用の近傍サンプルには密度0の空画素も含まれる。
    float eyeDepth = field.y / max(field.x, 1e-5f);
    // 密度が高い部分を少し手前へ膨らませ、結合後の泡全体の凹凸を近似する。
    // この深度は照明専用で、遮蔽や輪郭の位置は動かさない。
    float heightScale = _SSFRParticleRadius
        * max(_SSFRSprayRadiusScale, _SSFRFoamConnectionScale) * 0.35f;
    float height = heightScale * field.x / (1.0f + field.x);
    // 照明用の膨らみがカメラを越えないよう、元の深度の1/4までに留める。
    return eyeDepth - min(height, eyeDepth * 0.25f);
}

float2 ReadFoamDepthForNormal(float2 uv, float centerDepth) {
    float2 field = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0).rg;
    // ごく薄い密度の裾を法線に使うと、結合した泡の縁の陰影が不安定になる。
    float valid = step(0.01f, field.x);
    float depth = lerp(centerDepth, GetFoamShadingDepth(field), valid);
    float difference = (depth - centerDepth) / _SSFRDepthEdgeScale;
    float weight = valid * saturate(field.x * 2.0f) * exp(-0.5f * difference * difference);
    return float2(depth, weight);
}

float3 ReconstructFoamNormal(float2 uv, float2 field, float3 worldPosition) {
    float depth = GetFoamShadingDepth(field);

    // 半解像度の2画素間隔で読み、小さな粒子や画素ごとの法線の揺れを抑える
    float2 normalStep = _SSFRInvSize.xy * 2.0f;
    float2 left = ReadFoamDepthForNormal(uv - float2(normalStep.x, 0), depth);
    float2 right = ReadFoamDepthForNormal(uv + float2(normalStep.x, 0), depth);
    float2 top = ReadFoamDepthForNormal(uv - float2(0, normalStep.y), depth);
    float2 bottom = ReadFoamDepthForNormal(uv + float2(0, normalStep.y), depth);
    
    float2 slope;
    // 周囲がすべて空の孤立した泡でも、重みの和が0になる場合を扱う。
    slope.x = ((depth - left.x) * left.y + (right.x - depth) * right.y)
        / max(left.y + right.y, 1e-5f) / normalStep.x;
    slope.y = ((depth - top.x) * top.y + (bottom.x - depth) * bottom.y)
        / max(top.y + bottom.y, 1e-5f) / normalStep.y;
    // 中心の密度と深度はGetApicFoamDataで確認済み。
    float eyeDepth = field.y / field.x;
    float3 viewRay = TransformWorldToView(worldPosition) / eyeDepth;
    return ReconstructSurfaceNormal(depth, slope, viewRay);
}

// 色の合成に渡す値。背景取得・遮蔽判定・微分は、この値を作る側で完了する
struct ApicSurfaceData {
    float4 sceneColor;
    float3 waterBackground;
    float3 transmittance;
    float3 foamLighting;
    float foamLightness;
    float foamCoverage;
    float coverage;
    float visibility;
    float opacity;
    float reflectionWeight;
    float seamVisibility;
};

struct ApicFoamData {
    float3 lighting;
    float lightness;
    float opacity;
};

ApicFoamData GetApicFoamData(Varyings input) {
    float2 uv = ScreenUV(input);
    float2 field = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0).rg;
    // 下限は輪郭のちらつき防止、上限は泡の縁が白い膜のように広がるのを防ぐ幅。
    float edgeWidth = clamp(fwidth(field.x) * 0.5f, 0.005f, 0.1f);
    // ほぼ空の画素は密度による除算やノイズ計算の前に捨てる。
    clip(field.x - 0.01f);
    float eyeDepth = field.y / field.x;
    float visibility = GetFoamVisibility(uv, eyeDepth);
    // 見えない泡では位置復元・ノイズ・照明を計算しない。
    clip(visibility - 0.001f);

    float3 worldPosition = 0.0f;
    if (_FoamNoiseStrength > 0.0f || _FoamInteriorContrast > 0.0f || _SSFRFoamLightingStrength > 0.0f) {
        float4 clipPosition = mul(UNITY_MATRIX_P, float4(0, 0, -eyeDepth, 1));
        worldPosition = ComputeWorldSpacePosition(uv, clipPosition.z / clipPosition.w,
            UNITY_MATRIX_I_VP);
    }

    // ノイズを省く画素と同じ2x2画素群でも、微分は分岐前に揃えて求める
    float2 noisePosition = GetFoamNoisePosition(worldPosition);
    float noiseFootprint = length(fwidth(noisePosition));
    float thresholdRange = 0.25f * abs(_FoamNoiseStrength);
    clip(field.x - (0.5f - thresholdRange - edgeWidth));
    bool needsBoundaryNoise = field.x < 0.5f + thresholdRange + edgeWidth;
    float noise = 0.5f;

    [branch]
    if (_FoamInteriorContrast > 0.0f || (_FoamNoiseStrength > 0.0f && needsBoundaryNoise))
        noise = FractalRidgeNoise2D(noisePosition, noiseFootprint);
    // 密度の等値線で形を作る。淡い裾は白い半透明の膜として残さない
    float threshold = 0.5f * (1.0f + (noise - 0.5f) * _FoamNoiseStrength);
    float coverage = smoothstep(threshold - edgeWidth, threshold + edgeWidth, field.x);
    // ノイズ適用後も輪郭の外なら、法線の再構成と合成を省く。
    clip(coverage - 0.001f);
    float3 normal = float3(0, 1, 0);
    if (_SSFRFoamLightingStrength > 0.0f)
        normal = ReconstructFoamNormal(uv, field, worldPosition);
    ApicFoamData result;
    result.lightness = GetFoamLightness(noise);
    result.lighting = EvaluateOceanFoamLighting(normal, _SSFRFoamLightingStrength);
    result.opacity = coverage * visibility;
    return result;
}

bool GetApicSurfaceData(Varyings input, out ApicSurfaceData data) {
    data = (ApicSurfaceData)0;
    data.transmittance = 1.0f;

    float2 uv = ScreenUV(input);
    float4 background = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_LinearClamp, uv);
    data.sceneColor = background;
    
    float4 surface = SAMPLE_TEXTURE2D_X(_SSFRFilteredDepth, sampler_LinearClamp, uv);
    // 空画素と被覆率の薄い裾を除き、深度の復元と以降の屈折計算を省く。
    if (surface.x <= 0.0f || surface.y < 0.005f) return false;
    surface.x /= surface.y;
    float particleRadius = _SSFRParticleRadius;

    // 平滑化した水面から、画素の組み合わせに依存しない法線を求める
    float4 clipCenter = mul(UNITY_MATRIX_P, float4(0, 0, -surface.x, 1));
    float deviceDepth = clipCenter.z / clipCenter.w;
    float3 worldPos = ComputeWorldSpacePosition(uv, deviceDepth, UNITY_MATRIX_I_VP);
    float3 viewDirection = GetWorldSpaceNormalizeViewDir(worldPos);
    float3 normal = ReconstructFrontNormal(uv, surface.x, worldPos);
    if (dot(normal, viewDirection) < 0.0f) normal = -normal;
    float2 opticalSurface = SAMPLE_TEXTURE2D_X(
        _SSFROpticalThickness, sampler_LinearClamp, uv).rg / surface.y;
    // 別々に平滑化した前面と裏面が逆転して、負の厚みになるのを防ぐ。
    float backEyeDepth = max(opticalSurface.y, surface.x);
    float4 backClip = mul(UNITY_MATRIX_P, float4(0, 0, -backEyeDepth, 1));
    float3 backPosition = ComputeWorldSpacePosition(uv, backClip.z / backClip.w, UNITY_MATRIX_I_VP);
    float3 backCross = cross(ddy(backPosition), ddx(backPosition));

    // 継ぎ目で早期終了しても、残る画素のノイズの微分を変えない
    float2 noisePosition = GetFoamNoisePosition(worldPos);
    float noiseFootprint = length(fwidth(noisePosition));

    // 描画済みの水面も書き込まれた深度を使う。カメラ深度のコピーは
    // 不透明物だけを含む場合があり、水中の粒子を隠せない
    float sceneDeviceDepth = SAMPLE_TEXTURE2D_X_LOD(_SSFRSceneDepth, sampler_PointClamp, uv, 0).r;
    float sceneEyeDepth = LinearEyeDepth(sceneDeviceDepth, _ZBufferParams);
    float seamVisibility = GetSweSeamVisibility(uv, worldPos, sceneEyeDepth);
    [branch]
    if (seamVisibility <= 0.0f) return false;

    // 平滑化した輪郭が水面や地形の手前へにじんでも、元の粒子が
    // その奥なら描画しない
    float4 rawParticle = SAMPLE_TEXTURE2D_X(_SSFRParticleDepth, sampler_PointClamp, uv);
    // 平滑化済みの画素に対応する元の画素が空のこともあるので、ここでは下限が要る。
    float rawParticleDepth = rawParticle.r / max(rawParticle.g, 1e-5f);
    bool hasSceneSurface = sceneEyeDepth < _ProjectionParams.z - 0.1f;
    if ((rawParticleDepth <= 0.0f && hasSceneSurface) ||
        (rawParticleDepth > 0.0f && rawParticleDepth >= sceneEyeDepth - 0.02f))
        return false;
    if (surface.x >= sceneEyeDepth - 0.02f) return false;

    float thickness = SAMPLE_TEXTURE2D_X(_SSFRThickness, sampler_LinearClamp, uv).r;

    // 粒子半径で厚みを正規化し、粒子を小さくしても中心の濃さを保つ
    float coverage = smoothstep(0.015f, 0.15f, surface.y);
    // 内部は平滑化した厚みを使い、粒子の重なりによる濃さを球形の模様なしで残す
    float interior = smoothstep(0.6f, 0.95f, surface.y);
    float smoothThickness = lerp(thickness, surface.z, interior);

    // 吸収に使う厚みは描画球の大きさから独立させる
    // ぼかした被覆率を先に掛けた形式なので、補間後に戻す
    float opticalEyeThickness = opticalSurface.x;
    // 厚みは生成時から非負で、上の遮蔽判定を通った画素では背景までの距離も正。
    opticalEyeThickness = min(opticalEyeThickness, sceneEyeDepth - surface.x);

    // 深度方向の長さを視線に沿った距離へ変換し、SWEと同じメートル単位で吸収を評価する
    float viewCosine = abs(TransformWorldToViewDir(viewDirection, true).z);
    // 視錐台内の復元位置へ向かう視線なので、カメラ前方成分は0にならない。
    float waterDistance = opticalEyeThickness / viewCosine;

    // 被覆率から最低厚みを与え、輪郭の補間で水塊が過度に透明になるのを抑える。
    float normalizedThickness = max(smoothThickness
        / (2.0f * particleRadius), coverage * 0.8f);
    // 不透明度1でlog(0)を作らない。薄い輪郭で∞×0になるのも避ける。
    float opticalDepth = -log(max(1.0f - saturate(_SSFROpacity), 0.001f));
    float waterOpacity = 1.0f - exp(-opticalDepth * normalizedThickness);

    // 平滑化した被覆率から内側を判定し、横・縦の最小値による四角い泡帯を避ける
    float coreInterior = smoothstep(0.8f, 0.995f, surface.y);

    // 薄い飛沫と水塊の輪郭を泡色へ寄せ、厚い内部は水色を残す
    float thinFoam = 1.0f - smoothstep(0.5f, 2.0f, normalizedThickness);
    float edgeFoam = 1.0f - coreInterior;
    float foam = saturate(max(thinFoam, edgeFoam) - _ApicFoamIntensity);

    float foamLightness = 1.0f;
    // 画面への寄与がほぼない泡では、フラクタルノイズの評価を省く。
    if (foam > 0.001f && (_FoamNoiseStrength > 0.0f || _FoamInteriorContrast > 0.0f)) {
        // SWEと同じノイズを一度だけ評価し、泡の境界と内部の明暗に使う
        float noise = FractalRidgeNoise2D(noisePosition, noiseFootprint);
        float detail = (noise - 0.5f) * _FoamNoiseStrength;
        foam = saturate(foam + detail * (4.0f * foam * (1.0f - foam)));
        foamLightness = GetFoamLightness(noise);
    }

    // 接触面のちらつきを抑える帯。小粒子でも最低5cmの終了位置を保つ。
    float surfaceVisibility = smoothstep(0.02f, max(particleRadius * 0.5f, 0.05f),
        sceneEyeDepth - surface.x);

    // 泡は水の薄さに引きずられないようにし、飛沫の白さを保つ
    // ぼかした被覆率は輪郭にのみ使い、粒子中心を二重に薄くしない
    float foamOpacity = lerp(waterOpacity, max(waterOpacity, 0.75f), foam);
    float alpha = saturate(foamOpacity * coverage * surfaceVisibility);
    float3 waterBackground = background.rgb;

    // 裏面がSWE深度を横切るところで、描画方式を二値で切り替えない
    float exitBlendWidth = max(particleRadius * 0.5f, 0.05f);
    float airExitWeight = smoothstep(0.02f, 0.02f + exitBlendWidth, sceneEyeDepth - backEyeDepth);

    // 厚み1mm以下や面積がほぼ0の裏面では、出射面の位置・法線を安定して求められない。
    if (backEyeDepth <= surface.x + 0.001f || dot(backCross, backCross) <= 5e-13f)
        airExitWeight = 0.0f;
    bool hasAirExit = airExitWeight > 0.0f;
    // ほぼ泡で覆われる画素では、高価な背景探索を省く。
    if (foam < 0.999f) {
        float3 connectedWater = 0.0f;
        if (airExitWeight < 1.0f)
            connectedWater = SampleWaterBackground(uv, worldPos, normal, viewDirection);
        float3 airWater = 0.0f;
        if (hasAirExit)
            airWater = SampleWaterVolumeBackground(uv, worldPos, normal, backPosition, viewDirection);
        waterBackground = lerp(connectedWater, airWater, airExitWeight);
        data.transmittance = EvaluateWaterTransmittance(waterDistance);
    }
    
    data.waterBackground = waterBackground;
    data.foamCoverage = foam;
    data.foamLightness = foamLightness;
    data.foamLighting = 1.0f;
    // 泡の色にほぼ寄与しない画素では、泡用の照明を省く。
    if (foam > 0.001f)
        data.foamLighting = EvaluateOceanFoamLighting(normal, _SSFRFoamLightingStrength);
    data.coverage = coverage;
    data.visibility = surfaceVisibility;
    data.opacity = alpha;
    data.reflectionWeight = WaterReflectionAmount(dot(normal, viewDirection))
        * saturate(_SSFRReflectionScale) * (1.0f - foam) * coverage * surfaceVisibility;
    data.seamVisibility = seamVisibility;
    return true;
}

#endif
