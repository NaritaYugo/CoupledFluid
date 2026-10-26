#ifndef APIC_PARTICLE_RENDERING_INCLUDED
#define APIC_PARTICLE_RENDERING_INCLUDED

Texture2D<float2> _ApicSurfaceDensityRead;
uint _ApicSurfaceDensityWidth;
float _SSFRParticleRadius;
float _SSFRDensityThreshold;
float _SSFRSprayRadiusScale;
float _SSFRFoamConnectionScale;

// 密度0.5の輪郭が指定半径付近になるよう、滑らかな重みの支持範囲を広げる。
static const float FOAM_SUPPORT_SCALE = 1.85f;

float ParticleDensity(uint particleIndex) {
    uint2 texel = uint2(particleIndex % _ApicSurfaceDensityWidth,
        particleIndex / _ApicSurfaceDensityWidth);
    float2 cached = _ApicSurfaceDensityRead.Load(int3(texel, 0));
    return cached.x * cached.y;
}

// 描画と画面外判定で同じ半径を使い、端に掛かる泡もリストへ残す。
float ParticleRadius(float density, bool spray) {
    float radiusScale = 1.0f;
    if (spray) {
        // 閾値0でもsmoothstepの両端を一致させない。
        float grouped = smoothstep(0.0f, max(_SSFRDensityThreshold, 0.001f), density);
        radiusScale = lerp(_SSFRSprayRadiusScale,
            max(_SSFRSprayRadiusScale, _SSFRFoamConnectionScale), grouped) * FOAM_SUPPORT_SCALE;
    }
    return max(_SSFRParticleRadius * radiusScale, 0.001f);
}

#endif
