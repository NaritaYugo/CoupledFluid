#ifndef SWE_FFT_TRACKING_INCLUDED
#define SWE_FFT_TRACKING_INCLUDED

Texture2D<float4> FFT_DispLOD0;
Texture2D<float4> FFT_DispLOD1;
Texture2D<float4> FFT_DispLOD2;
float FFT_Size0, FFT_Size1, FFT_Size2;


int2 shift_amount;
SamplerState sampler_LinearRepeat {
    Filter = MIN_MAG_MIP_LINEAR;
    AddressU = Wrap;
    AddressV = Wrap;
};

float3 GetFFTState(float2 worldPos, float bed_elevation) {
    float2 uv0 = worldPos / FFT_Size0;
    float2 uv1 = worldPos / FFT_Size1;
    float2 uv2 = worldPos / FFT_Size2;

    float4 d0 = FFT_DispLOD0.SampleLevel(sampler_LinearRepeat, uv0, 0);
    float4 d1 = FFT_DispLOD1.SampleLevel(sampler_LinearRepeat, uv1, 0);
    float4 d2 = FFT_DispLOD2.SampleLevel(sampler_LinearRepeat, uv2, 0);

    float2 disp = float2(d0.x + d1.x + d2.x, d0.z + d1.z + d2.z);
    float2 samplePos = worldPos - disp;
    
    uv0 = samplePos / FFT_Size0;
    uv1 = samplePos / FFT_Size1;
    uv2 = samplePos / FFT_Size2;

    d0 = FFT_DispLOD0.SampleLevel(sampler_LinearRepeat, uv0, 0);
    d1 = FFT_DispLOD1.SampleLevel(sampler_LinearRepeat, uv1, 0);
    d2 = FFT_DispLOD2.SampleLevel(sampler_LinearRepeat, uv2, 0);

    float surface_y = d0.y + d1.y + d2.y;
    float h_fft = max(0, surface_y - bed_elevation);
    return float3(h_fft, 0, 0);
}

[numthreads(8, 8, 1)]
void ShiftSweGrid(uint3 id : SV_DispatchThreadID) {
    if (any(id.xy >= (uint2)_SweGridRes)) return;

    int src_x = id.x + shift_amount.x;
    int src_y = id.y + shift_amount.y;
    SWECell nextState;

    if (src_x >= 0 && src_x < _SweGridRes.x && src_y >= 0 && src_y < _SweGridRes.y) {
        nextState = LoadSwe(int2(src_x, src_y));
    } else {
        float new_B = GetBedElevation(id.xy);
        float2 cellWorldPos = _WorldOffset + float2(id.x, id.y) * _dxSwe;
        float3 fft = GetFFTState(cellWorldPos, new_B);
        
        // 陸地に入った場合は H_MIN ではなく 0 にする
        nextState.h = max(fft.x, 0); 
        nextState.hu = 0;
        nextState.hv = 0;
        nextState.foam = 0;
    }
    StoreSwe(id.xy, nextState);
}

#endif
