#ifndef SWE_TIME_STEP_INCLUDED
#define SWE_TIME_STEP_INCLUDED

RWTexture2D<float2> _SweSignalSpeedPartials;
Texture2D<float2> _SweSignalSpeedPartialsRead;
RWStructuredBuffer<float2> _SweSignalSpeed;
groupshared float2 sweSignalSpeeds[64];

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
    float2 signalSpeed = float2(0, 0);
    if (all(id.xy < (uint2)_SweGridRes)) {
        float4 state = _SweStateRead.Load(int3(id.xy, 0));
        float h = max(state.x, 0);
        float2 velocity = h > H_MIN ? state.yz / h : float2(0, 0);
        // 通常のHLLは|u|+c。隣が乾いている軸だけ、乾湿境界で使う2cを見積もる。
        int2 cell = (int2)id.xy;
        bool dryX = GetSWEState(cell - I2x).h <= H_MIN || GetSWEState(cell + I2x).h <= H_MIN;
        bool dryY = GetSWEState(cell - I2y).h <= H_MIN || GetSWEState(cell + I2y).h <= H_MIN;
        float c = sqrt(GRAVITY * h);
        float2 waveSpeed = float2(dryX ? 2.0f : 1.0f, dryY ? 2.0f : 1.0f) * c;
        signalSpeed.x = max(abs(velocity.x) + waveSpeed.x, abs(velocity.y) + waveSpeed.y);
        signalSpeed.y = max(waveSpeed.x, waveSpeed.y);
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
    float2 signalSpeed = float2(0, 0);
    for (uint y = thread.y; y < height; y += 8)
    for (uint x = thread.x; x < width; x += 8)
        signalSpeed = max(signalSpeed, _SweSignalSpeedPartialsRead.Load(int3(x, y, 0)));

    sweSignalSpeeds[lane] = signalSpeed;
    ReduceSweSignalSpeedGroup(lane);
    if (lane == 0) _SweSignalSpeed[0] = sweSignalSpeeds[0];
}

#endif
