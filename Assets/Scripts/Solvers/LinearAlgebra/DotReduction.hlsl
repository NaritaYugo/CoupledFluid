#ifndef DOT_REDUCTION_INCLUDED
#define DOT_REDUCTION_INCLUDED

RWStructuredBuffer<float2> _PartialOutput;
groupshared float2 sums[256];

// dot(a,b) と dot(a,a) の部分和をまとめる
// 範囲外や収束済みのスレッドも0を渡し、256スレッドすべてで同期する
void WriteDotPartial(float2 value, uint lane, uint group) {
    sums[lane] = value;
    GroupMemoryBarrierWithGroupSync(); //メモリ同期

    // 順に範囲を狭めてリダクション
    for (uint stride = 128; stride > 0; stride >>= 1) {
        if (lane < stride) sums[lane] += sums[lane + stride];
        GroupMemoryBarrierWithGroupSync();
    }
    if (lane == 0) _PartialOutput[group] = sums[0];
}

#endif
