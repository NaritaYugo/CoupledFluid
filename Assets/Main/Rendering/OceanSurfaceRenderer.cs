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
        internal bool HasScreenSpaceParticles => hasScreenSpaceParticles;

        private readonly SimulationState state;
        private readonly OceanGridGenerator grid;
        private readonly Material surfaceMaterial, oceanMaterial;
        private Material pendingSurface, pendingOcean;
        private bool appearancePending;
        private AsyncGPUReadbackRequest activeCountRequest;
        private bool activeCountRequestPending;
        private bool hasScreenSpaceParticles = true;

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

        public void Render()
        {
            // 実行中のGPUバインドを保ったまま、外観の設定だけを更新する。
            if (appearancePending)
            {
                CopyAppearance(pendingSurface, surfaceMaterial);
                CopyAppearance(pendingOcean, oceanMaterial);
                appearancePending = false;
            }

            UpdateScreenSpaceActivity();
            BindOceanMaterial();
            ActiveScreenSpace = this;
        }

        private static void CopyAppearance(Material source, Material destination)
        {
            if (source == null || destination == null) return;
            destination.shader = source.shader;
            destination.CopyPropertiesFromMaterial(source);
        }

        private void UpdateScreenSpaceActivity()
        {
            // GPUカウンタを非同期で読み、粒子ゼロのときは全画面パスを発行しない。
            if (activeCountRequestPending)
            {
                if (!activeCountRequest.done) return;
                if (!activeCountRequest.hasError)
                    hasScreenSpaceParticles = activeCountRequest.GetData<uint>()[0] > 0;
                activeCountRequestPending = false;
            }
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
