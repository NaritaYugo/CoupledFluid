using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace FluidSimulation
{
    internal sealed class OceanSurfaceRenderer : IDisposable
    {
        internal static OceanSurfaceRenderer ActiveScreenSpace { get; private set; }
        internal SimulationState State => state;
        internal Material SurfaceMaterial => surfaceMaterial;
        internal Material OceanMaterial => oceanMaterial;
        internal bool HasScreenSpaceParticles => apicVisible && hasScreenSpaceParticles;

        private readonly SimulationState state;
        private readonly OceanGridGenerator grid;
        private readonly Material surfaceMaterial, oceanMaterial;
        private readonly WaterOpticsParameters waterOptics = new WaterOpticsParameters();
        private Material pendingSurface, pendingOcean;
        private bool appearancePending;
        private AsyncGPUReadbackRequest activeCountRequest;
        private bool activeCountRequestPending;
        private bool hasScreenSpaceParticles = true;
        private bool apicVisible = true;
        private static readonly Vector4[] ambientSH = new Vector4[7];

        public OceanSurfaceRenderer(SimulationState state, Material surface, Material ocean,
            OceanGridGenerator grid)
        {
            this.state = state;
            this.grid = grid;
            try
            {
                if (surface != null) surfaceMaterial = new Material(surface);
                if (ocean != null) oceanMaterial = new Material(ocean);
                if (grid != null) grid.AcquireSurface(this, oceanMaterial);
            }
            catch { Dispose(); throw; }
        }

        public void ApplyAppearance(Material surface, Material ocean)
        {
            pendingSurface = surface;
            pendingOcean = ocean;
            appearancePending = true;
        }

        public void SetVisibility(bool apicVisible, bool oceanVisible)
        {
            this.apicVisible = apicVisible;
            if (grid != null) grid.SetSurfaceVisible(this, oceanVisible);
        }

        public void Render(bool simulationAdvanced = true)
        {
            // 実行中のGPUバインドを保ったまま、外観の設定だけを更新する。
            if (appearancePending)
            {
                CopyAppearance(pendingSurface, surfaceMaterial);
                CopyAppearance(pendingOcean, oceanMaterial);
                waterOptics.Invalidate();
                appearancePending = false;
            }

            UpdateScreenSpaceActivity(simulationAdvanced);
            if (HasScreenSpaceParticles) PrepareSurfaceDensity();
            BindOceanMaterial();
            ActiveScreenSpace = this;
        }

        private void PrepareSurfaceDensity()
        {
            using var timing = state.gpuTimings.Measure(SimulationGpuTimings.Stage.SurfaceDensity);
            // 水面・飛沫の描画で共用する密集度を、粒子ごとに一度だけ求める。
            int kernel = state.apicKernels.PrepareSurfaceDensity;
            var shader = state.apicCS;
            shader.SetBuffer(kernel, "_ApicParticleRead", state.buffers.apicParticle);
            shader.SetBuffer(kernel, "_ActiveParticleListRead", state.buffers.activeParticleList);
            shader.SetBuffer(kernel, "_ActiveParticleCount", state.buffers.activeParticleCount);
            shader.SetTexture(kernel, "_ApicCellMassRead", state.textures.cellMass);
            shader.SetTexture(kernel, "_ApicSurfaceDensity", state.textures.apicSurfaceDensity);
            shader.SetInt("_ApicSurfaceDensityWidth", state.textures.apicSurfaceDensity.width);
            shader.DispatchIndirect(kernel, state.buffers.particleDispatchArgs);
        }

        private static void CopyAppearance(Material source, Material destination)
        {
            if (source == null || destination == null) return;
            destination.shader = source.shader;
            destination.CopyPropertiesFromMaterial(source);
        }

        private void UpdateScreenSpaceActivity(bool requestNewCount)
        {
            // GPUカウンタを非同期で読み、粒子ゼロのときは全画面パスを発行しない。
            if (activeCountRequestPending)
            {
                if (!activeCountRequest.done) return;
                if (!activeCountRequest.hasError)
                    hasScreenSpaceParticles = activeCountRequest.GetData<uint>()[0] > 0;
                activeCountRequestPending = false;
            }
            if (!requestNewCount) return;
            activeCountRequest = AsyncGPUReadback.Request(state.buffers.activeParticleCount);
            activeCountRequestPending = true;
        }

        private void BindOceanMaterial()
        {
            if (oceanMaterial == null) return;
            waterOptics.Update(oceanMaterial);
            BindEnvironment(oceanMaterial);
            if (state.fftOcean != null && state.fftOcean.IsReady)
            {
                oceanMaterial.SetTexture("FFT_DispLOD0", state.fftOcean.GetDisplacement(0));
                oceanMaterial.SetTexture("FFT_DispLOD1", state.fftOcean.GetDisplacement(1));
                oceanMaterial.SetTexture("FFT_DispLOD2", state.fftOcean.GetDisplacement(2));
                oceanMaterial.SetFloat("_Size0", state.fftOcean.GetDomainSize(0));
                oceanMaterial.SetFloat("_Size1", state.fftOcean.GetDomainSize(1));
                oceanMaterial.SetFloat("_Size2", state.fftOcean.GetDomainSize(2));
            }
            if (state.textures.sweStateRead != null)
            {
                oceanMaterial.SetTexture("_SweStateRead", state.textures.sweStateRead);
                oceanMaterial.SetTexture("_SweOptics", state.textures.sweOptics);
                oceanMaterial.SetVector("_SweOpticsDomain", new Vector4(state.worldOffset.x, state.worldOffset.y,
                    state.sweGridRes.x * state.dxSwe, state.sweGridRes.y * state.dxSwe));
                oceanMaterial.SetFloat("_SweOpticsCellSize", state.dxSwe);
                oceanMaterial.SetFloat("_SweWidth", state.sweGridRes.x);
                oceanMaterial.SetFloat("_dxSwe", state.dxSwe);
                oceanMaterial.SetVector("_WorldOffset", state.worldOffset);
            }
            if (state.terrainHeightMap != null)
                oceanMaterial.SetTexture("TerrainHeightMap", state.terrainHeightMap);
        }

        internal void BindWaterOptics(Material target) => waterOptics.Apply(target);

        internal static void BindEnvironment(Material target)
        {
            // 全画面のSSFRではRenderer固有のSHが設定されないため、両方式へ明示的に渡す。
            SphericalHarmonicsL2 probe = RenderSettings.ambientProbe;
            for (int channel = 0; channel < 3; channel++)
            {
                ambientSH[channel] = new Vector4(probe[channel, 3], probe[channel, 1],
                    probe[channel, 2], probe[channel, 0] - probe[channel, 6]);
                ambientSH[channel + 3] = new Vector4(probe[channel, 4], probe[channel, 5],
                    3f * probe[channel, 6], probe[channel, 7]);
            }
            ambientSH[6] = new Vector4(probe[0, 8], probe[1, 8], probe[2, 8], 1f);
            target.SetVectorArray("_WaterAmbientSH", ambientSH);
            target.SetVector("_WaterEnvironmentRotation", Vector4.zero);
            target.SetVector("_WaterEnvironmentScale", Vector4.one);
            Material sky = RenderSettings.skybox;
            // 現在のシーンの360度・経緯度・非ステレオのPanoramicに対応する。
            // 別形式の空では、水面マテリアルの反射用パノラマへ戻す。
            if (sky == null || sky.shader.name != "Skybox/Panoramic" ||
                sky.GetFloat("_Mapping") != 1f || sky.GetFloat("_ImageType") != 0f ||
                sky.GetFloat("_Layout") != 0f || sky.GetTexture("_MainTex") == null)
                return;
            Color tint = sky.GetColor("_Tint");
            float exposure = sky.GetFloat("_Exposure");
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            if (linear)
            {
                tint = tint.linear;
                exposure = Mathf.GammaToLinearSpace(exposure);
            }
            float colorSpaceDouble = linear ? Mathf.GammaToLinearSpace(2f) : 2f;
            Color scale = tint * (exposure * colorSpaceDouble);
            Texture panorama = sky.GetTexture("_MainTex");
            target.SetTexture("_WaterEnvironmentTex", panorama);
            target.SetVector("_WaterEnvironmentTex_TexelSize", new Vector4(1f / panorama.width,
                1f / panorama.height, panorama.width, panorama.height));
            target.SetVector("_WaterEnvironmentScale", new Vector4(scale.r, scale.g, scale.b, 1f));
            target.SetVector("_WaterEnvironmentRotation", new Vector4(sky.GetFloat("_Rotation"), 1f, 0, 0));
        }

        public void Dispose()
        {
            if (ReferenceEquals(ActiveScreenSpace, this)) ActiveScreenSpace = null;
            if (activeCountRequestPending) activeCountRequest.WaitForCompletion();
            if (grid != null) grid.ReleaseSurface(this);
            UnityEngine.Object.Destroy(surfaceMaterial);
            UnityEngine.Object.Destroy(oceanMaterial);
        }
    }
}
