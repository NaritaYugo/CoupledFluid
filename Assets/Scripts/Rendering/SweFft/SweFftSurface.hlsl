#ifndef SWE_FFT_SURFACE_INCLUDED
#define SWE_FFT_SURFACE_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Assets/Scripts/Rendering/SweFft/SweFftFunctions.hlsl"
#include "Assets/Scripts/Rendering/SweFft/SweFftSurfaceData.hlsl"

float _Size0, _Size1, _Size2;
float _MeshSize, _CurrentGridSize, _CoarseGridSize, _ClipmapBaseGridSize;
float _SweWidth, _dxSwe;
float4 _WorldOffset;
float _FullQualityDistance, _LodBlendDistance;
float _NormalSampleDistance;
float _WaveFadeStart, _WaveFadeEnd, _StaticHorizon;
float _HorizonFogStart, _HorizonFogEnd, _HorizonFogStrength;
float4 _HorizonFogColor;

struct Attributes {
    float3 positionOS : POSITION;
};

struct Varyings {
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float eyeDepth : TEXCOORD1;
    float3 normalWS : TEXCOORD2;
};

float3 GetSurfacePosition(float3 samplePos, float3 gridCenter) {
    float3 displacedPos;
    GetUnifiedOcean_float(samplePos, _Size0, _Size1, _Size2,
        _SweWidth, _dxSwe, _WorldOffset.xy, displacedPos);

    if (_WaveFadeEnd > _WaveFadeStart) {
        float2 relativePos = samplePos.xz - gridCenter.xz;
        float radius = max(abs(relativePos.x), abs(relativePos.y));
        // 外周は格子スナップで最大2セル内側へ動く。その手前で波を消し、水平線リングと高さを揃える。
        float fadeEnd = _WaveFadeEnd - 2.0f * _CurrentGridSize;
        // 内周側には隣のFFTリングの波を残す。内周もスナップで1セル分ずれる。
        float fadeStart = max(_WaveFadeStart, _WaveFadeEnd * 0.5f + _CurrentGridSize);
        float fade = smoothstep(fadeStart, fadeEnd, radius);
        displacedPos = lerp(displacedPos, samplePos, fade);
    }
    return displacedPos;
}

Varyings Vert(Attributes input) {
    Varyings output;
    float3 worldPos = TransformObjectToWorld(input.positionOS);
    float3 gridCenter = TransformObjectToWorld(float3(0, 0, 0));
    float3 morphedPos;
    GetClipmapMorph_float(worldPos, gridCenter, _MeshSize, _CurrentGridSize,
        _CoarseGridSize, _ClipmapBaseGridSize, morphedPos);
        
    [branch]
    if (_StaticHorizon > 0.5f) {
        output.positionWS = morphedPos;
        output.normalWS = float3(0, 1, 0);
    } else {
        output.positionWS = GetSurfacePosition(morphedPos, gridCenter);

        // 同じ連続した波面の傾きを各頂点で求め、面内ではGPUに補間させる
        // 差分間隔が0だと外積も0になる。極端に狭い差分で法線が揺れるのも避ける
        float sampleDistance = max(_NormalSampleDistance, 0.05);
        float3 positionX = GetSurfacePosition(morphedPos + float3(sampleDistance, 0, 0), gridCenter);
        float3 positionZ = GetSurfacePosition(morphedPos + float3(0, 0, sampleDistance), gridCenter);
        output.normalWS = normalize(cross(positionZ - output.positionWS,
            positionX - output.positionWS));
    }
    output.positionCS = TransformWorldToHClip(output.positionWS);
    output.eyeDepth = -TransformWorldToView(output.positionWS).z;
    return output;
}

struct SkyReflection {
    float3 color;
    float weight;
};

SkyReflection GetSkyReflection(float3 worldPos, float3 normalWS, float foamCoverage) {
    SkyReflection result = (SkyReflection)0;
    [branch]
    if (foamCoverage < 1.0f && _ReflectionStrength > 0.0f) {
        float3 viewDir = GetWorldSpaceNormalizeViewDir(worldPos);
        if (dot(normalWS, viewDir) < 0.0f) normalWS = -normalWS;
        result.color = SampleWaterSky(reflect(-viewDir, normalWS));
        result.weight = WaterReflectionAmount(dot(normalWS, viewDir))
            * (1.0f - saturate(foamCoverage));
    }
    return result;
}

struct DistantSurfaceData {
    float3 scattering;
    SkyReflection reflection;
};

DistantSurfaceData GetDistantSurfaceData(float3 worldPos, float3 normalWS) {
    DistantSurfaceData result = (DistantSurfaceData)0;
    result.scattering = EvaluateDistantWaterScattering();
    result.reflection = GetSkyReflection(worldPos, normalWS, 0.0f);
    return result;
}

float GetOceanFogWeight(float cameraDistance) {
    // 同距離をsmoothstepへ渡すと分母が0になる。開始・終了が逆の場合も霧を無効にする。
    if (_HorizonFogEnd <= _HorizonFogStart || _HorizonFogStrength <= 0.0f) return 0.0f;
    return smoothstep(_HorizonFogStart, _HorizonFogEnd, cameraDistance) * saturate(_HorizonFogStrength);
}

float GetDistantWeight(float cameraDistance) {
    // ブレンド距離0でも、LODの割合の計算で0除算を起こさない
    float blendWidth = max(_LodBlendDistance, 0.001);
    return saturate((cameraDistance - _FullQualityDistance) / blendWidth);
}

FluidSurfaceData GetSweFftSurfaceData(Varyings input, float3 normalWS) {
    float foamMask;
    GetUnifiedFoam_float(input.positionWS, _Size0, _Size1, _Size2,
        _SweWidth, _dxSwe, _WorldOffset.xy, foamMask);
    return GetFluidSurfaceData(input.positionWS, normalWS, input.positionCS, input.eyeDepth, foamMask);
}

#endif
