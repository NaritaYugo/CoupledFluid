#ifndef SWE_FFT_FUNCTIONS_INCLUDED
#define SWE_FFT_FUNCTIONS_INCLUDED

#include "Assets/Scripts/Math/LinearSampler.hlsl"

Texture2D<float4> FFT_DispLOD0; SamplerState samplerFFT_DispLOD0;
Texture2D<float4> FFT_DispLOD1; SamplerState samplerFFT_DispLOD1;
Texture2D<float4> FFT_DispLOD2; SamplerState samplerFFT_DispLOD2;

Texture2D<float> TerrainHeightMap; SamplerState samplerTerrainHeightMap;

Texture2D<float4> _SweStateRead;
float _SweFftBlendWidth;

// 深度計算
void GetSeabedData_float(float2 ScreenUV, float RawDepth, float3 WaterSurfaceWorldPos, 
    out float3 SeabedWorldPos, out float TrueWaterDepth) 
{
    SeabedWorldPos = ComputeWorldSpacePosition(ScreenUV, RawDepth, UNITY_MATRIX_I_VP);
    TrueWaterDepth = max(0.0, WaterSurfaceWorldPos.y - SeabedWorldPos.y);
}

// FFT・SWEの結合処理
void GetFFTDisplacement_float(
    float3 WorldPos, 
    float Size0, float Size1, float Size2, 
    out float3 OutDisplacement)
{
    float2 uv0 = WorldPos.xz / Size0;
    float2 uv1 = WorldPos.xz / Size1;
    float2 uv2 = WorldPos.xz / Size2;

    float dist = distance(_WorldSpaceCameraPos, WorldPos);

    float4 d2 = FFT_DispLOD2.SampleLevel(samplerFFT_DispLOD2, uv2, 0);
    float3 totalDisp = float3(d2.x, d2.y, d2.z);

    float blend1 = 1.0 - saturate((dist - 400.0) / 100.0); 
    if (blend1 > 0.0) {
        float4 d1 = FFT_DispLOD1.SampleLevel(samplerFFT_DispLOD1, uv1, 0);
        totalDisp += float3(d1.x, d1.y, d1.z) * blend1;
    }

    float blend0 = 1.0 - saturate((dist - 100.0) / 50.0);
    if (blend0 > 0.0) {
        float4 d0 = FFT_DispLOD0.SampleLevel(samplerFFT_DispLOD0, uv0, 0);
        totalDisp += float3(d0.x, d0.y, d0.z) * blend0;
    }

    OutDisplacement = totalDisp;
}

void GetClipmapMorph_float(float3 WorldPos, float3 ObjectPos, float MeshSize, float CurrentGridSize, out float3 MorphedPos) {
    float2 localXZ = WorldPos.xz - ObjectPos.xz;
    // 頂点の整数格子番号と中心の移動を分ける。roundはメッシュ生成時の小数誤差だけを除く。
    // ワールド原点に格子を固定し、同じ地点のFFTを移動のたびに別の位相で読み直さない。
    float2 gridIndex = floor(ObjectPos.xz / CurrentGridSize) + round(localXZ / CurrentGridSize);
    float2 gridPos = gridIndex * CurrentGridSize;

    // 隣のLODは2倍の格子。floorを揃えると、中心が正負どちらへ動いても境界が一致する。
    float2 coarsePos = floor(gridIndex * 0.5f) * (CurrentGridSize * 2.0f);
    float2 relativePos = gridPos - ObjectPos.xz;
    float radius = max(abs(relativePos.x), abs(relativePos.y));
    // スナップで内側へ寄った境界頂点も、外周1セルでは必ず粗い格子へ接続する。
    float morphEnd = MeshSize * 0.5f - CurrentGridSize;
    float morphStart = min(MeshSize * 0.4f, morphEnd - CurrentGridSize);
    float morphAlpha = saturate((radius - morphStart) / (morphEnd - morphStart));
    float2 morphedXZ = lerp(gridPos, coarsePos, morphAlpha);
    MorphedPos = float3(morphedXZ.x, WorldPos.y, morphedXZ.y);
}

float GetSweFftBlendWeight(float2 localPos, float domainSize, float cellSize) {
    // 矩形の内側を正とした符号付き距離。混合帯を境界の両側へ広げる
    float2 edge = abs(localPos - domainSize * 0.5f) - domainSize * 0.5f;
    float insideDistance = -(length(max(edge, 0.0f)) + min(max(edge.x, edge.y), 0.0f));
    // 最低1セル分を混ぜ、境界の段差とsmoothstepの幅0を避ける。
    float width = max(_SweFftBlendWidth, cellSize);
    return smoothstep(-width, width, insideDistance);
}

float2 ClampSweSamplePosition(float2 localPos, float domainSize, float cellSize) {
    // 端のセル中心で止め、領域外へSWE値を外挿しない
    return clamp(localPos, cellSize * 0.5f, domainSize - cellSize * 0.5f);
}

// 統合海洋の頂点位置を決定
void GetUnifiedOcean_float(
    float3 WorldPos, float Size0, float Size1, float Size2,
    float sweWidth_In, float dx_swe_In, float2 swe_world_offset_In, 
    out float3 OutPosition)
{
    // FFT領域の波高
    float3 fftDisp = float3(0.0f, 0.0f, 0.0f);
    GetFFTDisplacement_float(WorldPos, Size0, Size1, Size2, fftDisp);
    
    float2 localPos = WorldPos.xz - swe_world_offset_In;
    float sweTotalSize = sweWidth_In * dx_swe_In;
    float3 fftPos = WorldPos + fftDisp;
    float blendWeight = GetSweFftBlendWeight(localPos, sweTotalSize, dx_swe_In);
    if (blendWeight <= 0.0f)
    {
        OutPosition = fftPos;
        return;
    }

    float2 gridPos = ClampSweSamplePosition(localPos, sweTotalSize, dx_swe_In) / dx_swe_In;
    float2 texelPos = gridPos - 0.5;
    
    float sweDepth = SampleBilinear(_SweStateRead, texelPos, sweWidth_In).x;
    float terrainY = SampleBilinear(TerrainHeightMap, texelPos, sweWidth_In).r;

    float absoluteSweHeight = terrainY + sweDepth;

    // 陸地との境界で水が不自然に盛り上がるのを防ぐため、浅瀬では地形を少し沈み込ませてごまかす
    float sink_offset = smoothstep(0.01f, 0.00f, sweDepth) * 0.05f;
    absoluteSweHeight -= sink_offset;

    float altitude_fade = 1.0f - smoothstep(0.0f, 1.0f, terrainY);
    float fft_blend = smoothstep(0.01f, 0.1f, sweDepth) * altitude_fade;
    absoluteSweHeight += fftDisp.y * fft_blend;

    float3 swePos = float3(WorldPos.x + fftDisp.x * fft_blend,
        absoluteSweHeight, WorldPos.z + fftDisp.z * fft_blend);
    OutPosition = lerp(fftPos, swePos, blendWeight);
}

// 統合海洋の泡の量を決定
void GetUnifiedFoam_float(
    float3 WorldPos, 
    float Size0, float Size1, float Size2,
    float sweWidth_In, float dx_swe_In, float2 swe_world_offset_In, 
    out float OutFoam)
{
    float2 localPos = WorldPos.xz - swe_world_offset_In;
    float sweTotalSize = sweWidth_In * dx_swe_In;
    float blendWeight = GetSweFftBlendWeight(localPos, sweTotalSize, dx_swe_In);

    // SWEの内側ではFFTの泡を重ねない。不要なFFTサンプルも省く
    float fft_foam = 0.0f;
    if (blendWeight < 1.0f) {
        float delta = 0.5f;
        float3 dispX, dispZ, dispCenter;
        GetFFTDisplacement_float(WorldPos + float3(delta, 0.0f, 0.0f), Size0, Size1, Size2, dispX);
        GetFFTDisplacement_float(WorldPos + float3(0.0f, 0.0f, delta), Size0, Size1, Size2, dispZ);
        GetFFTDisplacement_float(WorldPos, Size0, Size1, Size2, dispCenter);
        float jacobian = (dispX.x - dispCenter.x + dispZ.z - dispCenter.z) / delta;
        fft_foam = 1.0f - smoothstep(-0.8f, -0.3f, jacobian);
    }

    // SWE領域の泡
    float terrainY = 0;
    float sweFoam = 0;
    float sweDepth = 0;

    if (blendWeight > 0) {
        float2 gridPos = ClampSweSamplePosition(localPos, sweTotalSize, dx_swe_In) / dx_swe_In;
        float2 texelPos = gridPos - 0.5;
        
        float4 sweState = SampleBilinear(_SweStateRead, texelPos, sweWidth_In);
        terrainY = SampleBilinear(TerrainHeightMap, texelPos, sweWidth_In).r;

        sweDepth = sweState.x;
        sweFoam = sweState.w;
    }

    float base_foam = saturate(lerp(fft_foam, sweFoam, blendWeight));
    float intersection_foam = 0;
    if (blendWeight > 0) {
        // 描画済みの水面位置を使い、FFT変位を二重に足さない
        // 岸の白い帯は浅い水深のごく狭い範囲に留める。
        float waterDepth = WorldPos.y - terrainY;
        // 岸の泡は水深1.5cmから立ち上げ、25cmまでに消す。薄膜全体を白くしないための形状設定
        float foamIn = smoothstep(0.015f, 0.04f, waterDepth);
        float foamOut = 1.0f - smoothstep(0.06f, 0.25f, waterDepth);
        intersection_foam = 0.65f * foamIn * foamOut * blendWeight;
    }

    float final_foam = max(base_foam, intersection_foam);

    if (blendWeight > 0) {
        // 1mm～5mmの乾湿境界では泡も消し、乾いた地形に泡だけが残るのを防ぐ。
        float dry_cutoff = smoothstep(0.001f, 0.005f, sweDepth);
        final_foam *= lerp(1.0f, dry_cutoff, blendWeight);
    }

    OutFoam = final_foam;
}

#endif
