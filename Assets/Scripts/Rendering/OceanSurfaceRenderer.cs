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
        private Material pendingSurface, pendingOcean;
        private bool appearancePending;
        private AsyncGPUReadbackRequest activeCountRequest;
        private bool activeCountRequestPending;
        private bool hasScreenSpaceParticles = true;
        private bool apicVisible = true;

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
                appearancePending = false;
            }

            UpdateScreenSpaceActivity(simulationAdvanced);
            if (HasScreenSpaceParticles) PrepareSurfaceDensity();
            BindOceanMaterial();
            ActiveScreenSpace = this;
        }

        private void PrepareSurfaceDensity()
        {
            // 頂点6個×深度・厚みの2パスで繰り返していた質量の補間を、粒子ごとに一度だけ行う。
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
            if (state.fftOcean != null && state.fftOcean.IsReady)
            {
                oceanMaterial.SetTexture("FFT_DispLOD0", state.fftOcean.GetDisplacement(0));
                oceanMaterial.SetTexture("FFT_DispLOD1", state.fftOcean.GetDisplacement(1));
                oceanMaterial.SetTexture("FFT_DispLOD2", state.fftOcean.GetDisplacement(2));
                oceanMaterial.SetFloat("FFT_Size0", state.fftOcean.GetDomainSize(0));
                oceanMaterial.SetFloat("FFT_Size1", state.fftOcean.GetDomainSize(1));
                oceanMaterial.SetFloat("FFT_Size2", state.fftOcean.GetDomainSize(2));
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
