#ifndef SWE_TIME_STEP_INCLUDED
#define SWE_TIME_STEP_INCLUDED

RWTexture2D<float> _SweSignalSpeedPartials;
Texture2D<float> _SweSignalSpeedPartialsRead;
RWStructuredBuffer<float> _SweSignalSpeed;
groupshared float sweSignalSpeeds[64];

void ReduceSweSignalSpeedGroup(uint lane) {
    GroupMemoryBarrierWithGroupSync();
    [unroll] for (uint stride = 32; stride > 0; stride >>= 1) {
        if (lane < stride)
            sweSignalSpeeds[lane] = max(sweSignalSpeeds[lane], sweSignalSpeeds[lane + stride]);
        GroupMemoryBarrierWithGroupSync();
    }
}

[numthreads(8, 8, 1)]
void MeasureSweSignalSpeed(uint3 id : SV_DispatchThreadID, uint lane : SV_GroupIndex, uint3 group : SV_GroupID) {
    float signalSpeed = 0;
    if (all(id.xy < (uint2)_SweGridRes)) {
        float4 state = _SweStateRead.Load(int3(id.xy, 0));
        float h = max(state.x, 0);
        float2 velocity = h > H_MIN ? state.yz / h : float2(0, 0);
        // 乾湿境界で使う2cも含めて、HLLの波速を安全側に見積もる。
        signalSpeed = max(abs(velocity.x), abs(velocity.y)) + 2.0f * sqrt(GRAVITY * h);
        if (!all(isfinite(state.xyz))) signalSpeed = asfloat(0x7f800000);
    }
    sweSignalSpeeds[lane] = signalSpeed;
    ReduceSweSignalSpeedGroup(lane);
    if (lane == 0) _SweSignalSpeedPartials[group.xy] = sweSignalSpeeds[0];
}

[numthreads(8, 8, 1)]
void ReduceSweSignalSpeed(uint3 thread : SV_GroupThreadID, uint lane : SV_GroupIndex) {
    uint width, height;
    _SweSignalSpeedPartialsRead.GetDimensions(width, height);
    float signalSpeed = 0;
    for (uint y = thread.y; y < height; y += 8)
    for (uint x = thread.x; x < width; x += 8)
        signalSpeed = max(signalSpeed, _SweSignalSpeedPartialsRead.Load(int3(x, y, 0)));

    sweSignalSpeeds[lane] = signalSpeed;
    ReduceSweSignalSpeedGroup(lane);
    if (lane == 0) _SweSignalSpeed[0] = sweSignalSpeeds[0];
}

#endif
