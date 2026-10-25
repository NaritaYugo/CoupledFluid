#ifndef APIC_REFRACTION_INCLUDED
#define APIC_REFRACTION_INCLUDED

#include "Assets/Scripts/Rendering/Apic/ApicScreenSpaceCommon.hlsl"

// SWEとの接続、屈折先の背景と裏面の取得。
float GetSweBackgroundWeight(float3 viewDirectionWS)
{
    // 面の法線やカメラの向きではなく、水面からカメラへの視線で俯角を測る。
    // asinを画素ごとに計算せず、角度のsinと視線の鉛直成分を比較する。
    // 角度の大小が逆でも扱い、同じ角度でもsmoothstepの幅を0にしない。
    float fullAngle = clamp(min(_SSFRSweFullAngle, _SSFRSweZeroAngle), 0.0f, 89.9f);
    float zeroAngle = clamp(max(_SSFRSweFullAngle, _SSFRSweZeroAngle), fullAngle + 0.1f, 90.0f);
    float2 limits = sin(radians(float2(fullAngle, zeroAngle)));
    return saturate(1.0f - smoothstep(limits.x, limits.y, saturate(viewDirectionWS.y)));
}

float GetSweSeamVisibility(float2 uv, float3 worldPosition, float sceneEyeDepth)
{
    if (_SSFRSeamBlendWidth <= 0.0f) return 1.0f;
    float2 localPosition = worldPosition.xz - _SweOpticsDomain.xy;
    if (any(localPosition < 0.0f) || any(localPosition >= _SweOpticsDomain.zw)) return 1.0f;

    // SWEが非表示のときや背景が陸地のときは、APICを薄くしない。
    // シーン深度だけが不透明物より手前なら、描画済みの水面がある。
    float opaqueEyeDepth = LinearEyeDepth(SampleOpaqueDepth(uv), _ZBufferParams);
    // 同じ面の深度の丸め差を水面と誤認しないよう、1mmの比較幅を設ける。
    if (sceneEyeDepth >= _ProjectionParams.z - 0.1f
        || sceneEyeDepth + 0.001f >= opaqueEyeDepth) return 1.0f;

    float2 sweUV = GetCausticsSweUV(worldPosition.xz);
    float depth = _SweStateRead.SampleLevel(sampler_SweOptics, sweUV, 0).x;
    // 1mm～1cmの薄膜では接続ブレンドを弱め、乾いた岸までAPICを消さない。
    float wet = smoothstep(0.001f, 0.01f, depth);
    float4 optics = SAMPLE_TEXTURE2D_LOD(_SweOptics, sampler_SweOptics, sweUV, 0);
    // zにはFFT追従分を含む水面高さが入る。勾配で補正し、斜面でも
    // 水面の法線方向に同じ幅を持つ接続帯として近似する。
    float surfaceDistance = (worldPosition.y - optics.z)
        * rsqrt(1.0f + dot(optics.xy, optics.xy));
    float visibility = smoothstep(0.0f, _SSFRSeamBlendWidth, surfaceDistance);
    return lerp(1.0f, visibility, wet);
}

float3 SampleOpaqueWaterBackground(float2 sampleUV, float3 normalWS)
{
    float3 background = SampleOpaqueColor(sampleUV);
    float opaqueDeviceDepth = SampleOpaqueDepth(sampleUV);
    float opaqueEyeDepth = LinearEyeDepth(opaqueDeviceDepth, _ZBufferParams);
    float sceneDeviceDepth = SAMPLE_TEXTURE2D_X_LOD(
        _SSFRSceneDepth, sampler_PointClamp, sampleUV, 0).r;
    float sceneEyeDepth = LinearEyeDepth(sceneDeviceDepth, _ZBufferParams);
    // SWEが不透明物より手前にある場合、その下の水中区間も一度だけ吸収させる。
    // SWEの表面色・反射・泡は参照せず、深度から水中の経路だけを求める。
    // 水面と背景が接触する場所の深度誤差を水中区間として数えない。
    bool hasUnderlyingWater = sceneEyeDepth + 0.02f < opaqueEyeDepth;
    bool hasReceiver = opaqueEyeDepth < _ProjectionParams.z - 0.1f;

    float waterDistance = 0.0f;
    float waterDepth = 0.0f;
    float3 receiverWS = 0.0f;
    float3 waterEntryWS = 0.0f;
    if (hasUnderlyingWater && hasReceiver) {
        receiverWS = ComputeWorldSpacePosition(sampleUV, opaqueDeviceDepth, UNITY_MATRIX_I_VP);
        waterEntryWS = ComputeWorldSpacePosition(sampleUV, sceneDeviceDepth, UNITY_MATRIX_I_VP);
        waterDistance = distance(waterEntryWS, receiverWS);
        waterDepth = max(waterEntryWS.y - receiverWS.y, 0.0f);
    }

    float3 result = background;
    if (hasUnderlyingWater) {
        // ここでは背景側のSWEだけを評価する。APIC区間は背景選択後に共通で掛ける
        float totalDistance = hasReceiver ? waterDistance : 100000.0f;
        float totalDepth = hasReceiver ? waterDepth : 100000.0f;
        OceanWaterOptics optics = EvaluateOceanWaterOptics(totalDistance, totalDepth);
        float maxTransmittance = max(optics.bottomTransmission.r,
            max(optics.bottomTransmission.g, optics.bottomTransmission.b));
        // 透過光が0.5%以下なら、最終色への寄与が小さいコースティクスの取得を省く。
        if (hasReceiver && maxTransmittance > 0.005f)
            background = ApplyWaterCaustics(background, receiverWS, waterEntryWS, normalWS, _FoamIntensity);
        if (!hasReceiver) background = 0.0f;
        result = ApplyOceanWaterOptics(background, optics);
    }
    return result;
}

float InternalWaterFresnel(float cosine)
{
    // 水から空気へ出る界面。臨界角を超える場合は全反射する
    const float eta = 1.333f;
    float ci = saturate(cosine);
    float sinSquared = eta * eta * (1.0f - ci * ci);
    if (sinSquared >= 1.0f) return 1.0f;
    float ct = sqrt(1.0f - sinSquared);
    // 全反射は上で処理済み。残る角度ではciが正なので、分母の下限は不要。
    float rs = (eta * ci - ct) / (eta * ci + ct);
    float rp = (ci - eta * ct) / (ci + eta * ct);
    return 0.5f * (rs * rs + rp * rp);
}

bool TrySampleExitBackground(float2 originalUV, float3 exitPosition,
    float3 direction, float3 frontNormal, float sweWeight, out float3 background)
{
    background = 0.0f;
    float3 exitVS = TransformWorldToView(exitPosition);
    float3 directionVS = TransformWorldToViewDir(direction, true);
    // 画面に平行に近い光線ではZ深度からの交点推定が不安定になるため、空の参照へ戻す。
    if (directionVS.z >= -0.01f) return false;

    // 出射後の光線と背景深度の交点を2回更新する
    // 元の画素が空でも、屈折後の方向には海がある場合がある
    // まず遠クリップ面まで投影し、その位置の背景を次の反復で読む
    float2 sampleUV = originalUV;
    float rayDistance = 0.0f;
    float3 pointVS = exitVS;
    [unroll]
    for (int i = 0; i < 2; i++) {
        float opaqueDepth = LinearEyeDepth(SampleOpaqueDepth(sampleUV), _ZBufferParams);
        float sceneDeviceDepth = SAMPLE_TEXTURE2D_X_LOD(
            _SSFRSceneDepth, sampler_PointClamp, sampleUV, 0).r;
        float sceneDepth = LinearEyeDepth(sceneDeviceDepth, _ZBufferParams);
        float receiverDepth = lerp(opaqueDepth, sceneDepth, sweWeight);
        rayDistance = (-receiverDepth - exitVS.z) / directionVS.z;

        if (sweWeight > 0.0f && sceneDepth < _ProjectionParams.z - 0.1f
            && sceneDepth + 0.02f < opaqueDepth && abs(direction.y) > 0.001f)
        {
            // 水平面にほぼ平行な光線では、高さ差/鉛直成分による補正を使わない。
            // 水平に近い視線ではZ深度だけの反復が振動しやすい
            // 描画済みの水面の高さで局所的な水平面を作り、交点を補正する
            float3 receiverWS = ComputeWorldSpacePosition(sampleUV, sceneDeviceDepth, UNITY_MATRIX_I_VP);
            float waterDistance = (receiverWS.y - exitPosition.y) / direction.y;
            if (waterDistance > 0.0f)
                rayDistance = lerp(rayDistance, waterDistance, sweWeight);
        }

        if (rayDistance <= 0.0f) return false;
        pointVS = exitVS + rayDistance * directionVS;
        sampleUV = ComputeNormalizedDeviceCoordinates(pointVS, UNITY_MATRIX_P);
        if (any(sampleUV <= 0.0f) || any(sampleUV >= 1.0f))
            return false;
    }
    float opaqueDepth = LinearEyeDepth(SampleOpaqueDepth(sampleUV), _ZBufferParams);
    float sceneDepth = LinearEyeDepth(SAMPLE_TEXTURE2D_X_LOD(
        _SSFRSceneDepth, sampler_PointClamp, sampleUV, 0).r, _ZBufferParams);
    float depth = lerp(opaqueDepth, sceneDepth, sweWeight);

    // 2回の反復で波面との交点が完全に一致するとは限らない
    // 深度誤差だけを理由に、取得できた海面を空の色へ置き換えない
    // 水塊より手前の物体と、実際に背景が空である場合は除外する
    if (depth >= _ProjectionParams.z - 0.1f || depth <= -exitVS.z + 0.02f)
        return false;

    float3 direct = 0.0f;
    if (sweWeight < 1.0f)
        direct = SampleOpaqueWaterBackground(sampleUV, frontNormal);
    float3 swe = 0.0f;
    if (sweWeight > 0.0f)
        swe = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, sampleUV, 0).rgb;
    background = lerp(direct, swe, sweWeight);
    return true;
}

float3 SampleExitBackground(float2 originalUV, float3 exitPosition,
    float3 direction, float3 frontNormal, float sweWeight)
{
    float3 background = 0.0f;
    [branch]
    if (!TrySampleExitBackground(originalUV, exitPosition, direction, frontNormal, sweWeight, background))
        background = SampleWaterEnvironment(direction);
    return background;
}

float3 SampleWaterBackground(float2 uv, float3 surfaceWS, float3 normalWS,
    float3 viewDirectionWS)
{
    // 海へつながる水には、空気へ戻る裏面を仮定しない
    // 前面で屈折した光線を背景深度まで進める。厚み分だけの横ずれでは、
    // 遠くの背景で歪みが消え、水平線がそのまま見えてしまう
    float3 direction = normalize(refract(-viewDirectionWS, normalWS, 1.0f / 1.333f));
    return SampleExitBackground(uv, surfaceWS, direction, normalWS,
        GetSweBackgroundWeight(viewDirectionWS));
}

bool ReadBackPosition(float2 uv, out float3 position) {
    position = 0.0f;
    if (any(uv <= 0.0f) || any(uv >= 1.0f)) return false;
    float coverage = SAMPLE_TEXTURE2D_X_LOD(
        _SSFRFilteredDepth, sampler_LinearClamp, uv, 0).y;
    // 輪郭の薄い裾では裏面位置を安定して復元できないため、交点探索に使わない。
    if (coverage < 0.15f) return false;
    float eyeDepth = SAMPLE_TEXTURE2D_X_LOD(
        _SSFROpticalThickness, sampler_LinearClamp, uv, 0).g / coverage;
    if (eyeDepth <= 0.0f) return false;
    float4 clip = mul(UNITY_MATRIX_P, float4(0, 0, -eyeDepth, 1));
    position = ComputeWorldSpacePosition(uv, clip.z / clip.w, UNITY_MATRIX_I_VP);
    return true;
}

bool FindWaterExit(float3 frontPosition, float3 insideDirection, float3 backPosition,
    out float3 exitPosition, out float3 exitNormal)
{
    exitPosition = frontPosition;
    exitNormal = 0.0f;
    float3 originVS = TransformWorldToView(frontPosition);
    float3 directionVS = TransformWorldToViewDir(insideDirection, true);
    // 画面にほぼ平行だと、裏面の深度差の誤差が交点距離へ大きく増幅される。
    if (abs(directionVS.z) < 0.03f) return false;
    float2 uv = 0.0f;
    float rayDistance = (TransformWorldToView(backPosition).z - originVS.z) / directionVS.z;

    if (rayDistance <= 0.0f) return false;

    // 最初の出射面だけを探索する。曲面の縁で全反射を誤判定しないよう最大5回補正する
    [loop]
    for (int i = 0; i < 5; i++)
    {
        uv = ComputeNormalizedDeviceCoordinates(originVS + directionVS * rayDistance, UNITY_MATRIX_P);
        if (!ReadBackPosition(uv, backPosition)) return false;
        float previousDistance = rayDistance;
        rayDistance = (TransformWorldToView(backPosition).z - originVS.z) / directionVS.z;
        if (rayDistance <= 0.0f) return false;
        // 0.1mmまたは距離の0.1%まで収束したら、残りの裏面読み取りを省く。
        if (i > 0 && abs(rayDistance - previousDistance) < max(1e-4f, rayDistance * 0.001f)) break;
    }

    // 元の画素の法線ではなく、屈折先の裏面法線を使う
    float3 adjacentX, adjacentY;
    if (!ReadBackPosition(uv + float2(_SSFRInvSize.x, 0), adjacentX)
        || !ReadBackPosition(uv + float2(0, _SSFRInvSize.y), adjacentY)) return false;
    float3 crossNormal = cross(adjacentY - backPosition, adjacentX - backPosition);
    float lengthSquared = dot(crossNormal, crossNormal);
    // 近傍の裏面位置がほぼ一致すると、外積から法線を正規化できない。
    if (lengthSquared < 1e-12f) return false;
    exitNormal = crossNormal * rsqrt(lengthSquared);
    if (dot(exitNormal, GetWorldSpaceNormalizeViewDir(backPosition)) > 0.0f)
        exitNormal = -exitNormal;
    exitPosition = frontPosition + insideDirection * rayDistance;
    return true;
}

float3 SampleWaterVolumeBackground(float2 uv, float3 frontPosition, float3 frontNormal,
    float3 backPosition, float3 viewDirection)
{
    float3 insideDirection = normalize(refract(-viewDirection, frontNormal, 1.0f / 1.333f));
    float3 backgroundPosition = frontPosition;
    float3 backgroundDirection = insideDirection;
    float internalReflection = 0.0f;
    float3 exitPosition, exitNormal;
    if (FindWaterExit(frontPosition, insideDirection, backPosition, exitPosition, exitNormal)) {
        float cosine = dot(insideDirection, exitNormal);
        if (cosine > 0.0f) {
            internalReflection = InternalWaterFresnel(cosine);
            float3 exitDirection = refract(insideDirection, -exitNormal, 1.333f);
            // refractは全反射時に0、それ以外は単位ベクトルを返す。
            if (dot(exitDirection, exitDirection) > 0.0f) {
                backgroundPosition = exitPosition;
                backgroundDirection = normalize(exitDirection);
            }
        }
    }

    // 裏面が欠けた場合や全反射時にも、前面で屈折した方向から背景を読む
    // 元の視線へ戻さず、水平線や背景の波に歪みを残す
    float3 background = SampleExitBackground(uv, backgroundPosition, backgroundDirection,
        frontNormal, GetSweBackgroundWeight(viewDirection));

    // 内部反射の往復追跡は省き、既存の平均反射色で代表させる
    // 吸収は粒子体積から求めた光路を使い、合成時に一度だけ適用する
    return lerp(background, _SSFRReflectionColor.rgb,
        internalReflection * saturate(_SSFRReflectionScale));
}

#endif
