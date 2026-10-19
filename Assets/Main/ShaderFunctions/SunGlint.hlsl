#ifndef REIMU_SUN_GLINT_INCLUDED
#define REIMU_SUN_GLINT_INCLUDED

// 太陽と視線の中間方向に法線が向いたときだけ、細い鏡面ハイライトを返す。
float3 EvaluateSunGlint(float3 normalWS, float3 viewDirectionWS,
    float3 lightDirectionWS, float3 lightColor, float strength, float sharpness,
    float foamCoverage)
{
    float3 viewDirection = normalize(viewDirectionWS);
    float3 normal = normalize(normalWS);
    if (dot(normal, viewDirection) < 0.0f) normal = -normal;

    float3 lightDirection = normalize(lightDirectionWS);
    float facing = saturate(dot(normal, lightDirection));
    float3 halfVector = viewDirection + lightDirection;
    halfVector *= rsqrt(max(dot(halfVector, halfVector), 1e-6f));
    float alignment = saturate(dot(normal, halfVector));
    float highlight = pow(alignment, max(sharpness, 1.0f));
    return lightColor * (strength * highlight * facing
        * (1.0f - saturate(foamCoverage)));
}

#endif
