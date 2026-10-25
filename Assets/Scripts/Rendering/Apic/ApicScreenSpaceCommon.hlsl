#ifndef APIC_SCREEN_SPACE_COMMON_INCLUDED
#define APIC_SCREEN_SPACE_COMMON_INCLUDED

#define USE_FULL_PRECISION_BLIT_TEXTURE
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
#include "Assets/Scripts/Rendering/Shared/WaterOptics.hlsl"
#include "Assets/Scripts/Math/LinearSampler.hlsl"
#include "Assets/Scripts/Math/Noise.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
Texture2D<float4> _SweStateRead;
float _SweFftBlendWidth;
float _FoamIntensity;
// 屈折先の参照は画素ごとに分岐するため、コースティクスのLODを明示する。
#define CAUSTICS_EXPLICIT_LOD
#include "Assets/Scripts/Rendering/Shared/Caustics.hlsl"

struct ApicParticle
{
    float3 position; float mass;
    float3 velocity; float age;
    float3 c1; float padC1;
    float3 c2; float padC2;
    float3 c3; float padC3;
};

StructuredBuffer<ApicParticle> _ApicParticle;
StructuredBuffer<uint> _ActiveParticleListRead;
float _SSFRParticleRadius;
float _SSFRBlurRadius;
float _SSFRDepthEdgeScale;
float _SSFRSprayRadiusScale;
float _SSFRFoamConnectionScale;
float _SSFRDensityThreshold;
Texture2D<float2> _ApicSurfaceDensityRead;
uint _ApicSurfaceDensityWidth;
float _SSFROpacity;
float _SSFRReflectionScale;
float4 _SSFRReflectionColor;
float _SSFRSweFullAngle, _SSFRSweZeroAngle;
float _SSFRSeamBlendWidth;
float4 _SSFRInvSize;
float4 _FoamColor;
float _FoamBrightness;
float _FoamNoiseScale, _FoamNoiseStrength, _FoamInteriorContrast;
float _SSFRFoamLightingStrength;
float _ApicFoamIntensity;
TEXTURE2D_X_FLOAT(_SSFRFilteredDepth);
TEXTURE2D_X_FLOAT(_SSFRParticleDepth);
TEXTURE2D_X_FLOAT(_SSFRThickness);
TEXTURE2D_X_FLOAT(_SSFROpticalThickness);
TEXTURE2D_X_FLOAT(_SSFRBackDepth);
TEXTURE2D_X_FLOAT(_SSFRSceneDepth);
Texture2D<uint2> _SSFRScreenTiles;
Texture2D<uint> _SSFRScreenTileMask;
float _SSFRUseTiles;
float4 _SSFROutputTexelSize;
// 密度0.5の輪郭が指定半径付近になるよう、滑らかな重みの支持範囲を広げる。
static const float FOAM_SUPPORT_SCALE = 1.85f;

float SampleOpaqueDepth(float2 uv)
{
    uv = ClampAndScaleUVForBilinear(UnityStereoTransformScreenSpaceTex(uv),
        _CameraDepthTexture_TexelSize.xy);
    return SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_PointClamp, uv, 0).r;
}

float3 SampleOpaqueColor(float2 uv)
{
    uv = ClampAndScaleUVForBilinear(UnityStereoTransformScreenSpaceTex(uv),
        _CameraOpaqueTexture_TexelSize.xy);
    return SAMPLE_TEXTURE2D_X_LOD(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, uv, 0).rgb;
}

float2 ScreenUV(Varyings input)
{
    // 三角形の大きさによるUV補間の丸め差を、法線の微分へ持ち込まない。
    // 動的解像度などの従来経路ではBlitterのスケール・バイアスを保つ。
    if (_SSFROutputTexelSize.x <= 0.0f) return input.texcoord;
    return input.positionCS.xy * _SSFROutputTexelSize.xy;
}

Varyings ScreenVert(Attributes input, uint instanceID : SV_InstanceID)
{
    if (_SSFRUseTiles == 0.0f) return Vert(input);
    Varyings output = (Varyings)0;
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    uint columns = ((uint)_SSFRInvSize.z + 15) / 16;
    uint2 origin = _SSFRScreenTiles.Load(int3(instanceID % columns, instanceID / columns, 0));
    float2 corners[6] = {
        float2(0, 0), float2(1, 0), float2(0, 1),
        float2(0, 1), float2(1, 0), float2(1, 1)
    };
    float2 uv = min(origin + corners[input.vertexID] * 16.0f, _SSFRInvSize.zw) * _SSFRInvSize.xy;
    output.positionCS = float4(uv * 2.0f - 1.0f, 0, 1);
    #if UNITY_UV_STARTS_AT_TOP
        output.positionCS.y = -output.positionCS.y;
    #endif
    output.texcoord = uv;
    return output;
}

float GetFoamVisibility(float2 uv, float eyeDepth)
{
    float sceneDepth = LinearEyeDepth(SAMPLE_TEXTURE2D_X_LOD(
        _SSFRSceneDepth, sampler_PointClamp, uv, 0).r, _ZBufferParams);
    float visibility = step(_ProjectionParams.y, eyeDepth) * step(eyeDepth + 0.02f, sceneDepth);
    float2 surface = SAMPLE_TEXTURE2D_X_LOD(
        _SSFRFilteredDepth, sampler_LinearClamp, uv, 0).rg;
    float surfaceDepth = surface.x / max(surface.y, 1e-5f);
    float waterCoverage = smoothstep(0.015f, 0.15f, surface.y);
    return visibility * (1.0f - waterCoverage * step(surfaceDepth, eyeDepth));
}

#endif
