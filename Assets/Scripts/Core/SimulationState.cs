using System;
using UnityEngine;
namespace FluidSimulation
{
    internal sealed class SimulationState : IDisposable
    {
        internal const float MaxInitialWaterDepth = 5f;

        public readonly OceanSimulationSettings settings;
        public readonly ComputeShader sweCS, apicCS;
        public readonly SweKernels sweKernels;
        public readonly ApicKernels apicKernels;
        public readonly SimulationBuffers buffers;
        public readonly SimulationTextures textures;
        public readonly GpuGridWork apicWork;
        public readonly float dxSwe, dxApic;
        public readonly Vector2Int sweGridRes;
        public readonly Vector3Int apicGridRes;
        public readonly IOceanWaveField fftOcean;
        public readonly SimulationGpuTimings gpuTimings;
        public readonly LayerMask terrainLayer;
        public Vector2 worldOffset;
        public Texture2D terrainHeightMap;
        public RenderTexture pressureResidual; // 線形ソルバから借りる; ここでは解放しない
        private bool disposed;

        public SimulationState(OceanSimulationSettings settings, ComputeShader swe, ComputeShader apic,
        IOceanWaveField fft, LayerMask terrain)
        {
            this.settings = settings;
            fftOcean = fft;
            gpuTimings = new SimulationGpuTimings(fft);
            terrainLayer = terrain;
            dxSwe = 1f / settings.Domain.SweCellsPerMeter;
            dxApic = 1f / settings.Domain.ApicCellsPerMeter;
            sweGridRes = new Vector2Int(settings.Domain.Length.x, settings.Domain.Length.z) * settings.Domain.SweCellsPerMeter;
            apicGridRes = settings.Domain.Length * settings.Domain.ApicCellsPerMeter;
            try
            {
                sweCS = UnityEngine.Object.Instantiate(swe);
                apicCS = UnityEngine.Object.Instantiate(apic);
                sweKernels = new SweKernels(sweCS);
                apicKernels = new ApicKernels(apicCS);
                textures = new SimulationTextures(apicGridRes, sweGridRes, settings.Domain.ParticleCapacity);
                buffers = new SimulationBuffers(settings.Domain.ParticleCapacity);
                apicWork = new GpuGridWork(new Vector3Int(apicGridRes.x, apicGridRes.z, apicGridRes.y));
                BindGridConstants();
            }
            catch { Dispose(); throw; }
        }

        private void BindGridConstants()
        {
            foreach (var shader in new[] { sweCS, apicCS })
            {
                shader.SetInts("_SweGridRes", sweGridRes.x, sweGridRes.y);
                shader.SetInts("_ApicGridRes", apicGridRes.x, apicGridRes.z, apicGridRes.y);
                shader.SetFloat("_dxSwe", dxSwe);
                shader.SetFloat("_dxApic", dxApic);
            }
        }

        public void SwapSweBuffers() => (textures.sweStateRead, textures.sweStateWrite) = (textures.sweStateWrite, textures.sweStateRead);
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            gpuTimings?.Dispose();
            textures?.Dispose();
            buffers?.Dispose();
            apicWork?.Dispose();
            UnityEngine.Object.Destroy(sweCS);
            UnityEngine.Object.Destroy(apicCS);
        }
    }
}
