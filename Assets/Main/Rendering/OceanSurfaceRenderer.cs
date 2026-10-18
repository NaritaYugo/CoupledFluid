using System;
using UnityEngine;
namespace FluidSimulation
{
    internal sealed class OceanSurfaceRenderer : IDisposable
    {
        private readonly SimulationState state;
        private readonly OceanGridGenerator grid;
        private readonly Material fluidMeshMaterial, splashMaterial, fftOceanMaterial;
        private Material pendingFluid, pendingSplash, pendingOcean;
        private bool appearancePending;

        public void ApplyAppearance(Material fluid, Material splash, Material ocean)
        {
            pendingFluid = fluid;
            pendingSplash = splash;
            pendingOcean = ocean;
            appearancePending = true;
        }

        private static void CopyAppearance(Material source, Material destination)
        {
            if (source == null || destination == null) return;
            destination.shader = source.shader;
            destination.CopyPropertiesFromMaterial(source);
        }
        public OceanSurfaceRenderer(SimulationState state, Material fluid, Material splash, Material ocean, OceanGridGenerator grid)
        {
            this.state = state;
            this.grid = grid;
            try
            {
                if (fluid != null) fluidMeshMaterial = new Material(fluid);
                if (splash != null) splashMaterial = new Material(splash);
                if (ocean != null) fftOceanMaterial = new Material(ocean);
                if (grid != null) grid.AcquireSurface(this, fftOceanMaterial);
            }
            catch { Dispose(); throw; }
        }
        public void Initialize()
        {


            state.buffers.edgeTable = new ComputeBuffer(256, sizeof(int));
            state.buffers.edgeTable.SetData(MarchingCubesTables.EdgeTable);
            state.buffers.triTable = new ComputeBuffer(4096, sizeof(int));
            state.buffers.triTable.SetData(MarchingCubesTables.TriTable);

            Vector3Int voxelGridRes = state.apicGridRes * state.settings.Surface.CellsPerApicCell;
            int totalVoxels = voxelGridRes.x * voxelGridRes.y * voxelGridRes.z;

            state.buffers.voxelGrid = new ComputeBuffer(totalVoxels, sizeof(int));
            state.buffers.voxelMomX = new ComputeBuffer(totalVoxels, sizeof(int));
            state.buffers.voxelMomY = new ComputeBuffer(totalVoxels, sizeof(int));
            state.buffers.voxelMomZ = new ComputeBuffer(totalVoxels, sizeof(int));
            state.buffers.triangle = new ComputeBuffer(totalVoxels * 5, 60, ComputeBufferType.Append);
            state.buffers.drawArgs = new ComputeBuffer(4, sizeof(uint), ComputeBufferType.IndirectArguments);
            state.buffers.drawArgs.SetData(new uint[] { 3, 0, 0, 0 });
            state.buffers.voxelDispatchArgs = new ComputeBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
            state.buffers.marchingDispatchArgs = new ComputeBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
            state.buffers.splashDrawArgs = new ComputeBuffer(4, sizeof(uint), ComputeBufferType.IndirectArguments);
            state.buffers.voxelDispatchArgs.SetData(new uint[] { 0, 0, 0 });
            state.buffers.marchingDispatchArgs.SetData(new uint[] { 0, 0, 0 });
            state.buffers.splashDrawArgs.SetData(new uint[] { 0, 1, 0, 0 });
            state.buffers.voxelBlurA = new ComputeBuffer(totalVoxels, sizeof(float));
            state.buffers.voxelBlurB = new ComputeBuffer(totalVoxels, sizeof(float));
            state.buffers.voxelFinalDensity = new ComputeBuffer(totalVoxels, sizeof(float));

            state.buffers.edgeToVertexTable = new ComputeBuffer(12, sizeof(int) * 2);
            // エッジ番号から頂点番号を引くLUT
            Vector2Int[] edgeToVertexData = new Vector2Int[12]
            {
                new(0, 1), new(1, 2), new(2, 3), new(3, 0),
                new(4, 5), new(5, 6), new(6, 7), new(7, 4),
                new(0, 4), new(1, 5), new(2, 6), new(3, 7)
            };
            state.buffers.edgeToVertexTable.SetData(edgeToVertexData);
        }

        public void Render()
        {
            // Apply before binding GPU resources, so asset properties cannot overwrite live bindings.
            if (appearancePending)
            {
                CopyAppearance(pendingFluid, fluidMeshMaterial);
                CopyAppearance(pendingSplash, splashMaterial);
                CopyAppearance(pendingOcean, fftOceanMaterial);
                appearancePending = false;
            }
            Vector3Int voxelGridRes = state.apicGridRes * state.settings.Surface.CellsPerApicCell;
            float currentCellSize = state.dxApic / state.settings.Surface.CellsPerApicCell;

            if (state.voxelizerCS != null)
            {
                state.voxelizerCS.SetVector("_WorldOffset", state.worldOffset);
                state.voxelizerCS.SetInts("_GridSize", voxelGridRes.x, voxelGridRes.y, voxelGridRes.z);
                state.voxelizerCS.SetFloat("_CellSize", currentCellSize);
                state.voxelizerCS.SetFloat("_ParticleRadius", state.settings.Surface.ParticleRadius);
                state.voxelizerCS.SetFloat("_IsoLevel", state.settings.Surface.IsoLevel);
                state.voxelizerCS.SetFloat("_SplashSpeedThreshold", state.settings.Surface.SplashSpeedThreshold);

                // GPU particle count gates all full-grid voxel work without a CPU readback.
                state.voxelizerCS.SetBuffer(state.voxKernels.SetupSurfaceDispatchArgs, "_ActiveParticleCount", state.buffers.activeParticleCount);
                state.voxelizerCS.SetBuffer(state.voxKernels.SetupSurfaceDispatchArgs, "_VoxelDispatchArgs", state.buffers.voxelDispatchArgs);
                state.voxelizerCS.SetBuffer(state.voxKernels.SetupSurfaceDispatchArgs, "_MarchingDispatchArgs", state.buffers.marchingDispatchArgs);
                state.voxelizerCS.SetBuffer(state.voxKernels.SetupSurfaceDispatchArgs, "_SplashDrawArgs", state.buffers.splashDrawArgs);
                state.voxelizerCS.Dispatch(state.voxKernels.SetupSurfaceDispatchArgs, 1, 1, 1);

                // =========================================================
                // Step 13-1: ボクセルグリッドの初期化
                // =========================================================
                state.voxelizerCS.SetBuffer(state.voxKernels.ClearVoxelGrid, "_VoxelDensity", state.buffers.voxelGrid);
                state.voxelizerCS.SetBuffer(state.voxKernels.ClearVoxelGrid, "_VoxelMomX", state.buffers.voxelMomX);
                state.voxelizerCS.SetBuffer(state.voxKernels.ClearVoxelGrid, "_VoxelMomY", state.buffers.voxelMomY);
                state.voxelizerCS.SetBuffer(state.voxKernels.ClearVoxelGrid, "_VoxelMomZ", state.buffers.voxelMomZ);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.ClearVoxelGrid, state.buffers.voxelDispatchArgs);

                // =========================================================
                // Step 13-2: APICのスプラッテング
                // =========================================================
                state.voxelizerCS.SetBuffer(state.voxKernels.SplatParticles, "_ActiveParticleList_R", state.buffers.activeParticleList);
                state.voxelizerCS.SetBuffer(state.voxKernels.SplatParticles, "_ActiveParticleCount", state.buffers.activeParticleCount);
                state.voxelizerCS.SetBuffer(state.voxKernels.SplatParticles, "_VoxelDensity", state.buffers.voxelGrid);
                state.voxelizerCS.SetBuffer(state.voxKernels.SplatParticles, "_VoxelMomX", state.buffers.voxelMomX);
                state.voxelizerCS.SetBuffer(state.voxKernels.SplatParticles, "_VoxelMomY", state.buffers.voxelMomY);
                state.voxelizerCS.SetBuffer(state.voxKernels.SplatParticles, "_VoxelMomZ", state.buffers.voxelMomZ);
                state.voxelizerCS.SetBuffer(state.voxKernels.SplatParticles, "_ParticleBuffer", state.buffers.apicParticle);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.SplatParticles, state.buffers.particleDispatchArgs);

                if (state.fftOcean != null && state.fftOcean.IsReady)
                {
                    state.voxelizerCS.SetTexture(state.voxKernels.SplatSWE, "FFT_DispLOD0", state.fftOcean.GetDisplacement(0));
                    state.voxelizerCS.SetTexture(state.voxKernels.SplatSWE, "FFT_DispLOD1", state.fftOcean.GetDisplacement(1));
                    state.voxelizerCS.SetTexture(state.voxKernels.SplatSWE, "FFT_DispLOD2", state.fftOcean.GetDisplacement(2));
                    state.voxelizerCS.SetFloat("FFT_Size0", state.fftOcean.GetDomainSize(0));
                    state.voxelizerCS.SetFloat("FFT_Size1", state.fftOcean.GetDomainSize(1));
                    state.voxelizerCS.SetFloat("FFT_Size2", state.fftOcean.GetDomainSize(2));
                }

                // =========================================================
                // Step 13-3: SWEのスプラッティング
                // =========================================================
                state.voxelizerCS.SetTexture(state.voxKernels.SplatSWE, "TerrainHeightMap", state.terrainHeightMap);
                state.voxelizerCS.SetBuffer(state.voxKernels.SplatSWE, "_VoxelDensity", state.buffers.voxelGrid);
                state.voxelizerCS.SetTexture(state.voxKernels.SplatSWE, "_SweState_R", state.textures.sweStateRead);
                state.voxelizerCS.SetInts("_SweGridRes", new int[] { state.sweGridRes.x, state.sweGridRes.y });
                state.voxelizerCS.SetFloat("_dxSwe", state.dxSwe);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.SplatSWE, state.buffers.voxelDispatchArgs);

                // =========================================================
                // Step 13-4: 密度のブラー処理
                // =========================================================
                state.voxelizerCS.SetBuffer(state.voxKernels.BlurX, "_VoxelDensity", state.buffers.voxelGrid);
                state.voxelizerCS.SetBuffer(state.voxKernels.BlurX, "_VoxelBlurA", state.buffers.voxelBlurA);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.BlurX, state.buffers.voxelDispatchArgs);

                state.voxelizerCS.SetBuffer(state.voxKernels.BlurY, "_VoxelBlurA", state.buffers.voxelBlurA);
                state.voxelizerCS.SetBuffer(state.voxKernels.BlurY, "_VoxelBlurB", state.buffers.voxelBlurB);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.BlurY, state.buffers.voxelDispatchArgs);

                state.voxelizerCS.SetBuffer(state.voxKernels.BlurZ, "_VoxelBlurB", state.buffers.voxelBlurB);
                state.voxelizerCS.SetBuffer(state.voxKernels.BlurZ, "_VoxelFinalDensity", state.buffers.voxelFinalDensity);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.BlurZ, state.buffers.voxelDispatchArgs);

                // =========================================================
                // Step 13-5: マーチングキューブ
                // =========================================================
                state.buffers.triangle.SetCounterValue(0);
                state.voxelizerCS.SetTexture(state.voxKernels.MarchingCubes, "TerrainHeightMap", state.terrainHeightMap);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_VoxelDensity", state.buffers.voxelGrid);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_VoxelMomX", state.buffers.voxelMomX);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_VoxelMomY", state.buffers.voxelMomY);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_VoxelMomZ", state.buffers.voxelMomZ);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_VoxelFinalDensity", state.buffers.voxelFinalDensity);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_TriangleBuffer", state.buffers.triangle);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_EdgeTable", state.buffers.edgeTable);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_TriTable", state.buffers.triTable);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_EdgeToVertexTable", state.buffers.edgeToVertexTable);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.MarchingCubes, state.buffers.marchingDispatchArgs);

                ComputeBuffer.CopyCount(state.buffers.triangle, state.buffers.drawArgs, 4);
            }

            // =========================================================
            // Step 14: プロシージャル描画
            // =========================================================

            // APIC流体本体のメッシュ描画
            if (fluidMeshMaterial != null)
            {
                fluidMeshMaterial.SetBuffer("TriangleBuffer", state.buffers.triangle);
                Graphics.DrawProceduralIndirect(fluidMeshMaterial, new Bounds(new Vector3(state.worldOffset.x, 0, state.worldOffset.y), Vector3.one * 1000), MeshTopology.Triangles, state.buffers.drawArgs, 0);
            }

            // 飛沫（スプラッシュ）のビルボード描画
            if (splashMaterial != null && state.buffers.apicParticle != null)
            {
                splashMaterial.SetVector("_GridSize", new Vector4(voxelGridRes.x, voxelGridRes.y, voxelGridRes.z, 0));
                splashMaterial.SetFloat("_CellSize", currentCellSize);
                splashMaterial.SetFloat("_SpeedThreshold", state.settings.Surface.SplashSpeedThreshold);
                splashMaterial.SetBuffer("_ApicParticle", state.buffers.apicParticle);
                splashMaterial.SetBuffer("_ActiveParticleList_R", state.buffers.activeParticleList);
                splashMaterial.SetVector("_WorldOffset", state.worldOffset);

                if (state.buffers.voxelFinalDensity != null)
                {
                    splashMaterial.SetBuffer("_VoxelFinalDensity", state.buffers.voxelFinalDensity);
                    splashMaterial.SetFloat("_IsoLevel", state.settings.Surface.IsoLevel);
                }
                Graphics.DrawProceduralIndirect(splashMaterial, new Bounds(new Vector3(state.worldOffset.x, 0, state.worldOffset.y), Vector3.one * 1000), MeshTopology.Triangles, state.buffers.splashDrawArgs, 0);
            }

            // SWEとFFTの描画
            if (fftOceanMaterial != null)
            {
                if (state.fftOcean != null && state.fftOcean.IsReady)
                {
                    fftOceanMaterial.SetTexture("FFT_DispLOD0", state.fftOcean.GetDisplacement(0));
                    fftOceanMaterial.SetTexture("FFT_DispLOD1", state.fftOcean.GetDisplacement(1));
                    fftOceanMaterial.SetTexture("FFT_DispLOD2", state.fftOcean.GetDisplacement(2));
                    fftOceanMaterial.SetFloat("FFT_Size0", state.fftOcean.GetDomainSize(0));
                    fftOceanMaterial.SetFloat("FFT_Size1", state.fftOcean.GetDomainSize(1));
                    fftOceanMaterial.SetFloat("FFT_Size2", state.fftOcean.GetDomainSize(2));
                }
                if (state.textures.sweStateRead != null)
                {
                    fftOceanMaterial.SetTexture("_SweState_R", state.textures.sweStateRead);
                    fftOceanMaterial.SetFloat("_IsoLevel", state.settings.Surface.IsoLevel);
                    fftOceanMaterial.SetFloat("_SweWidth", state.sweGridRes.x);
                    fftOceanMaterial.SetFloat("_dxSwe", state.dxSwe);
                    fftOceanMaterial.SetVector("_WorldOffset", state.worldOffset);
                }
                if (state.terrainHeightMap != null)
                {
                    fftOceanMaterial.SetTexture("TerrainHeightMap", state.terrainHeightMap);
                }
            }
        }
        public void Dispose()
        {
            if (grid != null) grid.ReleaseSurface(this);
            UnityEngine.Object.Destroy(fluidMeshMaterial);
            UnityEngine.Object.Destroy(splashMaterial);
            UnityEngine.Object.Destroy(fftOceanMaterial);
        }
    }
}
