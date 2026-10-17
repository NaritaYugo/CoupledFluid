#ifndef FLUID_SURFACE_INCLUDED
#define FLUID_SURFACE_INCLUDED

// Shared fluid surface calculation. Positions and normals are world space.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"

TEXTURE2D(_FoamTexure);
SAMPLER(sampler_FoamTexure);
TEXTURE2D(_CausticsTexture);
SAMPLER(sampler_CausticsTexture);

float4 _WaterColor;
float _FoamIntensity;
float _FoamTexSize;
float _CausticsIntensity;
float _CausticsTexSize;
float _Density;
float _ReflectionStrength;

struct FluidSurfaceData
{
    float3 color;
    float3 emission;
    float smoothness;
    float alpha;
    float foamCoverage;
};

float2 RotateAroundCenter(float2 uv, float radians)
{
    float s, c;
    sincos(radians, s, c);
    uv -= 0.5;
    return float2(c * uv.x - s * uv.y, s * uv.x + c * uv.y) + 0.5;
}

FluidSurfaceData EvaluateFluidSurface(float3 worldPos, float3 worldNormal, float4 positionCS, float surfaceEyeDepth, float foamMask, bool isAPIC)
{
    FluidSurfaceData result;
    float2 screenUV = GetNormalizedScreenSpaceUV(positionCS.xy);
    float2 worldUV = worldPos.xz;
    float t = _Time.y;

    // Two moving foam samples, matching the two branches of the former Sub Graph.
    float2 foamUV0 = worldUV * (_FoamTexSize * 0.5) + t * 0.1;
    float2 foamUV1 = worldUV * (_FoamTexSize * 0.707) - t * 0.1;
    float foamTexture = max(
        SAMPLE_TEXTURE2D(_FoamTexure, sampler_FoamTexure, foamUV0).r,
        SAMPLE_TEXTURE2D(_FoamTexure, sampler_FoamTexure, foamUV1).r);
    float foam = smoothstep(_FoamIntensity * 0.5, _FoamIntensity * 0.5 + 0.2, foamMask * foamTexture);

    float rawDepth = SampleSceneDepth(screenUV);
    float3 seabedPos;
    float waterDepth;
    GetSeabedData_float(screenUV, rawDepth, worldPos, seabedPos, waterDepth);

    float2 causticsUV;
    float causticsMask;
    GetCausticsUVAndMask_float(seabedPos, waterDepth, worldNormal, 0.0, causticsUV, causticsMask);
    causticsUV *= 0.01;
    float2 causticsUV0 = causticsUV * _CausticsTexSize + t * float2(-0.05, 0.1);
    float2 causticsUV1 = RotateAroundCenter(causticsUV, 0.8) * _CausticsTexSize - t * float2(0.1, 0.05);
    float causticsSample = max(0.0, max(
        SAMPLE_TEXTURE2D(_CausticsTexture, sampler_CausticsTexture, causticsUV0).r,
        SAMPLE_TEXTURE2D(_CausticsTexture, sampler_CausticsTexture, causticsUV1).r));
    float caustics = pow(causticsSample, 1.5)
        * _CausticsIntensity * causticsMask;

    float3 background = SampleSceneColor(screenUV + worldNormal.xz * 0.05);
    // The old graph used Scene Depth in eye space for this exponential extinction.
    float sceneEyeDepth = LinearEyeDepth(rawDepth, _ZBufferParams);
    float transmittance = (1.0 - foamMask) * exp(-_Density * (sceneEyeDepth - surfaceEyeDepth));

    result.color = isAPIC ? lerp(_WaterColor.rgb, float3(1.0, 1.0, 1.0), foam) : float3(foam, foam, foam);
    result.emission = lerp(_WaterColor.rgb, background + float3(caustics, caustics, caustics), transmittance);
    result.smoothness = lerp(0.3, 0.9, 1.0 - foam);
    result.alpha = isAPIC ? _Density : 1.0;
    result.foamCoverage = isAPIC ? foamMask : foam;
    return result;
}

half4 ShadeFluidSurface(FluidSurfaceData fluid, float3 worldPos, float3 worldNormal, float4 positionCS, bool useProbeReflection)
{
    float3 viewDir = GetWorldSpaceNormalizeViewDir(worldPos);
    float3 normalWS = normalize(worldNormal);
    // Procedural and two-sided triangles may face either way. Light the visible side.
    if (dot(normalWS, viewDir) < 0.0)
        normalWS = -normalWS;

    // Both original graphs used URP Lit with Metallic 0.1 and the smoothness above.
    SurfaceData surface = (SurfaceData)0;
    surface.albedo = fluid.color;
    surface.specular = half3(0.5, 0.5, 0.5);
    surface.metallic = 0.1;
    surface.smoothness = fluid.smoothness;
    surface.normalTS = half3(0, 0, 1);
    surface.emission = fluid.emission;
    surface.occlusion = 1.0;
    surface.alpha = fluid.alpha;

    InputData input = (InputData)0;
    input.positionWS = worldPos;
    input.positionCS = positionCS;
    input.normalWS = normalWS;
    input.viewDirectionWS = viewDir;
    input.shadowCoord = TransformWorldToShadowCoord(worldPos);
    input.bakedGI = SampleSH(input.normalWS);
    input.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(positionCS.xy);
    input.shadowMask = half4(1, 1, 1, 1);
    half4 color = UniversalFragmentPBR(input, surface);

    if (useProbeReflection)
    {
        float NoV = saturate(dot(normalWS, viewDir));
        float3 reflectDir = reflect(-viewDir, normalWS);
        float3 reflection = GlossyEnvironmentReflection(reflectDir, worldPos,
            1.0 - fluid.smoothness, 1.0, input.normalizedScreenSpaceUV);
        float fresnel = pow(1.0 - NoV, 3.0);
        color.rgb += reflection * (0.1 + 0.8 * fresnel) * _ReflectionStrength
            * (1.0 - saturate(fluid.foamCoverage));
    }

    // Foam is white light rather than a surface tinted by the water color.
    color.rgb = lerp(color.rgb, half3(1, 1, 1), saturate(fluid.foamCoverage));
    return color;
}

#endif
