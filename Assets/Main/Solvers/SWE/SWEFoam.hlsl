#ifndef SWE_FOAM_INCLUDED
#define SWE_FOAM_INCLUDED

float ComputeSweFoam(uint2 id, float4 neighborEta, float etaCenter,
    float newH, float speed, float2 vel, float alpha) 
{
    _dxSwe = max(_dxSwe, 0.001);
    float laplacianEta = (neighborEta.x + neighborEta.y + neighborEta.z + neighborEta.w - 4 * etaCenter)
        / (_dxSwe * _dxSwe);

    float foamMask = smoothstep(0.01, 0.05, newH);

    float crestForm = (laplacianEta < -1.5) ? (-laplacianEta * _dtSwe * 0.5) : 0;
    float shoreForm = (newH > 0.02 && newH < 0.3 && speed > 0.8) ? (speed * _dtSwe * 1.5) : 0;

    crestForm *= pow(alpha, 4.0f) * foamMask;
    shoreForm *= alpha * foamMask;

    float2 backPos = float2(id.xy) - vel * (_dtSwe / _dxSwe);
    backPos = clamp(round(backPos), 0, _SweGridRes - 1);
    float advectedFoam = LoadSwe(backPos).foam;

    float foam = advectedFoam + crestForm + shoreForm;
    float foamDecay = exp(-(0.5f + smoothstep(0.05, 0, newH) * 20) * _dtSwe);
    foam *= foamDecay;

    if (newH < 0.01f) {
        foam = max(0, foam - _dtSwe * 5.0);
    }
    return min(foam, 5.0);
}

#endif
