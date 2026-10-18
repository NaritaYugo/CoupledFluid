using System;
using UnityEngine;
namespace FluidSimulation
{
    internal sealed class SimulationState : IDisposable
    {
        public readonly OceanSimulationSettings settings;
        public readonly ComputeShader sweCS, apicCS, voxelizerCS;
        public readonly SweKernels sweKernels;
        public readonly ApicKernels apicKernels;
        public readonly VoxelizerKernels voxKernels;
        public readonly SimulationBuffers buffers = new();
        public SimulationTextures textures;
        public readonly float dxSwe, dxApic;
        public readonly Vector2Int sweGridRes;
        public readonly Vector3Int apicGridRes;
        public readonly IOceanWaveField fftOcean;
        public readonly LayerMask terrainLayer;
        public Vector2 worldOffset;
        public Texture2D terrainHeightMap;
        public RenderTexture pressureResidual; // borrowed from the linear solver; not released here

        public SimulationState(OceanSimulationSettings settings, ComputeShader swe, ComputeShader apic,
        ComputeShader voxelizer, IOceanWaveField fft, LayerMask terrain)
        {
            this.settings = settings;
            fftOcean = fft;
            terrainLayer = terrain;
            dxSwe = 1f / settings.Domain.SweCellsPerMeter;
            dxApic = 1f / settings.Domain.ApicCellsPerMeter;
            sweGridRes = new Vector2Int(settings.Domain.Length.x, settings.Domain.Length.z) * settings.Domain.SweCellsPerMeter;
            apicGridRes = settings.Domain.Length * settings.Domain.ApicCellsPerMeter;
            try
            {
                sweCS = UnityEngine.Object.Instantiate(swe);
                apicCS = UnityEngine.Object.Instantiate(apic);
                voxelizerCS = UnityEngine.Object.Instantiate(voxelizer);
                sweKernels = new SweKernels(sweCS);
                apicKernels = new ApicKernels(apicCS);
                voxKernels = new VoxelizerKernels(voxelizerCS);
            }
            catch { Dispose(); throw; }
        }
        public void SwapSweBuffers() => (textures.sweStateRead, textures.sweStateWrite) = (textures.sweStateWrite, textures.sweStateRead);
        public void Dispose()
        {
            textures?.Dispose();
            textures = null;
            buffers.Dispose();
            UnityEngine.Object.Destroy(sweCS);
            UnityEngine.Object.Destroy(apicCS);
            UnityEngine.Object.Destroy(voxelizerCS);
        }
    }
}
