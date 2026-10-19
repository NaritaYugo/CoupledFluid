#ifndef SWE_FOAM_INCLUDED
#define SWE_FOAM_INCLUDED

float AdvectSweFoam(uint2 id, float2 vel, float dx)
{
    float2 backPos = clamp(float2(id) - vel * (_dtSwe / dx), 0.0f,
        float2(_SweGridRes - 1));
    int2 p0 = int2(floor(backPos));
    int2 p1 = min(p0 + 1, _SweGridRes - 1);
    float2 t = frac(backPos);

    float f00 = LoadSwe(p0).foam;
    float f10 = LoadSwe(int2(p1.x, p0.y)).foam;
    float f01 = LoadSwe(int2(p0.x, p1.y)).foam;
    float f11 = LoadSwe(p1).foam;
    float advected = lerp(lerp(f00, f10, t.x), lerp(f01, f11, t.x), t.y);

    // 双線形移流で薄まる境界だけを局所的に立て直す。値は四隅の範囲内に保つ
    float lowest = min(min(f00, f10), min(f01, f11));
    float highest = max(max(f00, f10), max(f01, f11));
    float range = highest - lowest;
    if (range > 1e-4f)
    {
        float blend = (advected - lowest) / range;
        float sharpened = lerp(lowest, highest, smoothstep(0.2f, 0.8f, blend));
        float subcellMix = saturate(4.0f * max(t.x * (1.0f - t.x), t.y * (1.0f - t.y)));
        advected = lerp(advected, sharpened, 0.4f * subcellMix);
    }
    return advected;
}

float ComputeSweFoam(uint2 id, float4 neighborEta, float etaCenter,
    float oldH, float newH, float speed, float2 vel, float alpha)
{
    float dx = max(_dxSwe, 0.001f);
    float2 gradient = float2(neighborEta.y - neighborEta.x,
        neighborEta.z - neighborEta.w) / (2.0f * dx);
    float crestCurvature = (4.0f * etaCenter - dot(neighborEta, float4(1, 1, 1, 1)))
        / (dx * dx);
    // 傾き / 曲率から尾根までの距離を近似する。波高が増えても比は変わりにくい。
    // 局所最大の1セルだけを選ばず、尾根の両側へメートル単位の幅を持たせる。
    float crestDistance = length(gradient) / max(crestCurvature, 0.001f);
    float crestWidth = max(1.5f, 2.0f * dx);
    float crestBand = 1.0f - smoothstep(crestWidth * 0.5f, crestWidth, crestDistance);

    float wet = smoothstep(0.01f, 0.05f, newH);
    float crestForm = smoothstep(0.02f, 0.1f, crestCurvature)
        * crestBand
        * smoothstep(0.15f, 0.7f, speed);

    // 浅く速い水を常時泡立てず、進んでいる波打ち際だけを発生源にする
    float rising = max(0.0f, (newH - oldH) / max(_dtSwe, 1e-5f));
    float shoreForm = smoothstep(0.02f, 0.08f, newH)
        * (1.0f - smoothstep(0.18f, 0.4f, newH))
        * smoothstep(0.3f, 0.9f, speed)
        * smoothstep(0.02f, 0.15f, rising);

    float sponge = alpha * alpha;
    crestForm *= sponge * sponge * wet;
    shoreForm *= alpha * wet;

    float advected = AdvectSweFoam(id, vel, dx);
    float formation = max(crestForm, shoreForm);
    float coverage = smoothstep(0.1f, 0.55f, formation);
    // 発生源から離れても即座に切らず、移流した泡を目標量へ徐々に近づける。
    // 目標量は加算しないので、波が続いても泡が無制限に積み上がらない。
    float target = 1.2f * coverage;
    float responseRate = 4.0f;
    if (target > advected) responseRate = 12.0f;
    // 薄い泡を先に消して、尾を引いた灰色の領域が広がらないようにする
    float decayRate = 0.65f + 1.2f * (1.0f - saturate(advected))
        + 20.0f * (1.0f - smoothstep(0.0f, 0.05f, newH));
    // dfoam/dt = responseRate * (target - foam) - decayRate * foam を解く。
    float totalRate = responseRate + decayRate;
    float equilibrium = responseRate * target / totalRate;
    float foam = lerp(equilibrium, advected, exp(-totalRate * _dtSwe));
    if (newH < 0.01f) foam = max(0.0f, foam - _dtSwe * 5.0f);
    return foam;
}

#endif
