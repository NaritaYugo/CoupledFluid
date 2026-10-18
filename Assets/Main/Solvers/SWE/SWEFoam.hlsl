#ifndef SWE_FOAM_INCLUDED
#define SWE_FOAM_INCLUDED

float ComputeSweFoam(uint2 id, float4 neighborEta, float etaCenter,
    float new_h, float speed, float2 vel, float alpha) {
    float safe_dx_foam = max(_dxSwe, 0.001f);
    float laplacian_Eta_foam = (neighborEta.x + neighborEta.y + neighborEta.z + neighborEta.w - 4.0f * etaCenter)
        / (safe_dx_foam * safe_dx_foam);
    float foam_gen_mask = smoothstep(0.01f, 0.05f, new_h);

    float crest_foam = (laplacian_Eta_foam < -1.5f) ? (-laplacian_Eta_foam * _dtSwe * 0.5f) : 0;
    float shore_foam = (new_h > 0.02f && new_h < 0.3f && speed > 0.8f) ? (speed * _dtSwe * 1.5f) : 0;
    crest_foam *= pow(alpha, 4.0f) * foam_gen_mask;
    shore_foam *= alpha * foam_gen_mask;

    float2 back_pos = float2(id.x, id.y) - vel * (_dtSwe / _dxSwe);
    int bx = clamp(round(back_pos.x), 0, _SweGridRes.x - 1);
    int by = clamp(round(back_pos.y), 0, _SweGridRes.y - 1);
    float advected_foam = LoadSwe(int2(bx, by)).foam;

    float new_foam = advected_foam + crest_foam + shore_foam;
    float foam_decay = exp(-(0.5f + smoothstep(0.05f, 0, new_h) * 20) * _dtSwe);
    new_foam *= foam_decay;

    if (new_h < 0.01f) {
        new_foam = max(0, new_foam - _dtSwe * 5.0f);
    }
    return min(new_foam, 5.0f);
}

#endif
