#ifndef SWE_FOAM_INCLUDED
#define SWE_FOAM_INCLUDED

#include "Assets/Scripts/Math/LinearSampler.hlsl"

Texture2D<float4> _SweFoamSourceRead;
float _dtSweFoam;

float SweFoamTarget(float2 gradient, float crestCurvature,
    float rising, float newH, float speed, float alpha)
{
    float dx = max(_dxSwe, 0.001f);
    
    // 傾き / 曲率から尾根までの距離を近似する; 波高が増えても比は変わりにくい
    // 局所最大の1セルだけを選ばず、尾根の両側へメートル単位の幅を持たせる
    float crestDistance = length(gradient) / max(crestCurvature, 0.001f);
    float crestWidth = max(1.5f, 2.0f * dx);
    float crestBand = 1.0f - smoothstep(crestWidth * 0.5f, crestWidth, crestDistance);

    float wet = smoothstep(0.01f, 0.05f, newH);
    float crestForm = smoothstep(0.02f, 0.1f, crestCurvature)
        * crestBand
        * smoothstep(0.15f, 0.7f, speed);

    // 浅く速い水を常時泡立てず、進んでいる波打ち際だけを発生源にする
    float shoreForm = smoothstep(0.02f, 0.08f, newH)
        * (1.0f - smoothstep(0.18f, 0.4f, newH))
        * smoothstep(0.3f, 0.9f, speed)
        * smoothstep(0.02f, 0.15f, rising);

    float sponge = alpha * alpha;
    crestForm *= sponge * sponge * wet;
    shoreForm *= alpha * wet;

    float formation = max(crestForm, shoreForm);
    return 1.2f * smoothstep(0.1f, 0.55f, formation);
}

float ComputeSweFoam(uint2 id, float2 vel, float target, float shallowDecay, float newH, float dt)
{
    float dx = max(_dxSwe, 0.001f);
    float2 texelPos = float2(id) - vel * (dt / dx);
    float advected = SampleBilinear(_SweStateRead, texelPos, _SweGridRes).w;

    // 時間積算した発生量を使い、波打ち際の短い変化も取りこぼさない。
    float responseRate = 4.0f;
    if (target > advected) responseRate = 12.0f;

    // 薄い泡を先に消して、尾を引いた灰色の領域が広がらないようにする
    float decayRate = 0.65f + 1.2f * (1.0f - saturate(advected))
        + shallowDecay;

    // dfoam/dt = responseRate * (target - foam) - decayRate * foam を解く
    float totalRate = responseRate + decayRate;
    float equilibrium = responseRate * target / totalRate;
    float foam = lerp(equilibrium, advected, exp(-totalRate * dt));
    if (newH < 0.01f) foam = max(0.0f, foam - dt * 5.0f);
    return foam;
}

// 流体本体とは別の刻みで更新する。水深と運動量はそのまま次の状態へ渡す。
[numthreads(8, 8, 1)]
void UpdateSweFoam(uint3 id : SV_DispatchThreadID) {
    if (any(id.xy >= (uint2)_SweGridRes)) return;
    SweCell cell = LoadSwe(id.xy);
    // xy: 速度、z: 発生目標、w: 薄い水の減衰係数。それぞれの時間平均を使う。
    float4 source = _SweFoamSourceRead.Load(int3(id.xy, 0)) / max(_dtSweFoam, 1e-6f);
    cell.foam = ComputeSweFoam(id.xy, source.xy, source.z, source.w, cell.U.h, _dtSweFoam);
    StoreSwe(id.xy, cell);
}

#endif
