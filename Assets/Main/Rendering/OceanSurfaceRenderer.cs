using System;
using UnityEngine;
using UnityEngine.Rendering;
namespace FluidSimulation
{
    internal sealed class OceanSurfaceRenderer : IDisposable
    {
        internal static OceanSurfaceRenderer ActiveScreenSpace { get; private set; }
        internal SimulationState State => state;
        internal Material FluidMaterial => fluidMeshMaterial;
        internal Material SplashMaterial => splashMaterial;
        internal Material OceanMaterial => fftOceanMaterial;
        internal bool HasScreenSpaceParticles => hasScreenSpaceParticles;

        private readonly SimulationState state;
        private readonly OceanGridGenerator grid;
        private readonly Material fluidMeshMaterial, splashMaterial, fftOceanMaterial;
        private Material pendingFluid, pendingSplash, pendingOcean;
        private bool appearancePending;
        private AsyncGPUReadbackRequest activeCountRequest;
        private bool activeCountRequestPending;
        private bool hasScreenSpaceParticles = true;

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

        private void KeepSplashInFront()
        {
            if (splashMaterial == null) return;
            // 透明な水面は深度を書かない。飛沫を後に描いて水面による上書きを防ぐ。
            int meshQueue = fluidMeshMaterial != null ? fluidMeshMaterial.renderQueue : 3000;
            int oceanQueue = fftOceanMaterial != null ? fftOceanMaterial.renderQueue : 3000;
            splashMaterial.renderQueue = Mathf.Max(splashMaterial.renderQueue, Mathf.Max(meshQueue, oceanQueue) + 1);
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
                KeepSplashInFront();
                if (grid != null) grid.AcquireSurface(this, fftOceanMaterial);
            }
            catch { Dispose(); throw; }
        }
        public void Initialize()
        {
            bool marchingCubes = state.settings.Surface.Mode == SurfaceSettings.RenderMode.MarchingCubes;
            state.buffers.splashDrawArgs = new ComputeBuffer(4, sizeof(uint), ComputeBufferType.IndirectArguments);
            state.buffers.splashDrawArgs.SetData(new uint[] { 0, 1, 0, 0 });
            state.buffers.surfaceBounds = new ComputeBuffer(12, sizeof(int));
            if (!marchingCubes) return;

            state.buffers.edgeTable = new ComputeBuffer(256, sizeof(int));
            state.buffers.edgeTable.SetData(MarchingCubesTables.EdgeTable);
            state.buffers.triTable = new ComputeBuffer(4096, sizeof(int));
            state.buffers.triTable.SetData(MarchingCubesTables.TriTable);

            Vector3Int voxelGridRes = state.apicGridRes * state.settings.Surface.CellsPerApicCell;
            // MarchingCubes は最終行・列・層を処理しないため、実際のセル数で確保する。
            int marchingCells = (voxelGridRes.x - 1) * (voxelGridRes.y - 1) * (voxelGridRes.z - 1);
            state.buffers.triangle = new ComputeBuffer(Math.Max(1, marchingCells * 5), 60, ComputeBufferType.Append);
            state.buffers.drawArgs = new ComputeBuffer(4, sizeof(uint), ComputeBufferType.IndirectArguments);
            state.buffers.drawArgs.SetData(new uint[] { 3, 0, 0, 0 });
            state.buffers.voxelDispatchArgs = new ComputeBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
            state.buffers.sweColumnDispatchArgs = new ComputeBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
            state.buffers.marchingDispatchArgs = new ComputeBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
            state.buffers.voxelDispatchArgs.SetData(new uint[] { 0, 0, 0 });
            state.buffers.sweColumnDispatchArgs.SetData(new uint[] { 0, 0, 0 });
            state.buffers.marchingDispatchArgs.SetData(new uint[] { 0, 0, 0 });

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
            // アセットの設定で実行中のバインドが上書きされないよう、GPUリソースを設定する前に外観を反映する。
            if (appearancePending)
            {
                CopyAppearance(pendingFluid, fluidMeshMaterial);
                CopyAppearance(pendingSplash, splashMaterial);
                CopyAppearance(pendingOcean, fftOceanMaterial);
                KeepSplashInFront();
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

                // 粒子範囲からGPU上で描画領域と密度計算領域を決める
                state.voxelizerCS.SetBuffer(state.voxKernels.SetupSurfaceDispatchArgs, "_ActiveParticleCount", state.buffers.activeParticleCount);
                state.voxelizerCS.SetBuffer(state.voxKernels.SetupSurfaceDispatchArgs, "_SplashDrawArgs", state.buffers.splashDrawArgs);
                state.voxelizerCS.SetBuffer(state.voxKernels.SetupSurfaceDispatchArgs, "_SurfaceBounds", state.buffers.surfaceBounds);
                state.voxelizerCS.Dispatch(state.voxKernels.SetupSurfaceDispatchArgs, 1, 1, 1);

                if (state.settings.Surface.Mode == SurfaceSettings.RenderMode.ScreenSpace)
                {
                    UpdateScreenSpaceActivity();
                    BindOceanMaterial();
                    BindSplashMaterial(false, voxelGridRes, currentCellSize);
                    ActiveScreenSpace = this;
                    return;
                }

                if (ReferenceEquals(ActiveScreenSpace, this)) ActiveScreenSpace = null;

                state.voxelizerCS.SetBuffer(state.voxKernels.AccumulateSurfaceBounds, "_ActiveParticleCount", state.buffers.activeParticleCount);
                state.voxelizerCS.SetBuffer(state.voxKernels.AccumulateSurfaceBounds, "_ActiveParticleListRead", state.buffers.activeParticleList);
                state.voxelizerCS.SetBuffer(state.voxKernels.AccumulateSurfaceBounds, "_ParticleBuffer", state.buffers.apicParticle);
                state.voxelizerCS.SetBuffer(state.voxKernels.AccumulateSurfaceBounds, "_SurfaceBounds", state.buffers.surfaceBounds);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.AccumulateSurfaceBounds, state.buffers.particleDispatchArgs);

                state.voxelizerCS.SetBuffer(state.voxKernels.FinalizeSurfaceDispatchArgs, "_SurfaceBounds", state.buffers.surfaceBounds);
                state.voxelizerCS.SetBuffer(state.voxKernels.FinalizeSurfaceDispatchArgs, "_VoxelDispatchArgs", state.buffers.voxelDispatchArgs);
                state.voxelizerCS.SetBuffer(state.voxKernels.FinalizeSurfaceDispatchArgs, "_SweColumnDispatchArgs", state.buffers.sweColumnDispatchArgs);
                state.voxelizerCS.SetBuffer(state.voxKernels.FinalizeSurfaceDispatchArgs, "_MarchingDispatchArgs", state.buffers.marchingDispatchArgs);
                state.voxelizerCS.Dispatch(state.voxKernels.FinalizeSurfaceDispatchArgs, 1, 1, 1);

                // =========================================================
                // 手順13-1: ボクセルグリッドの初期化
                // =========================================================
                state.voxelizerCS.SetTexture(state.voxKernels.ClearVoxelGrid, "_VoxelDensity", state.textures.voxelDensity);
                state.voxelizerCS.SetBuffer(state.voxKernels.ClearVoxelGrid, "_SurfaceBounds", state.buffers.surfaceBounds);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.ClearVoxelGrid, state.buffers.voxelDispatchArgs);

                // =========================================================
                // 手順13-2: APICのスプラッティング
                // =========================================================
                state.voxelizerCS.SetBuffer(state.voxKernels.SplatParticles, "_ActiveParticleListRead", state.buffers.activeParticleList);
                state.voxelizerCS.SetBuffer(state.voxKernels.SplatParticles, "_ActiveParticleCount", state.buffers.activeParticleCount);
                state.voxelizerCS.SetTexture(state.voxKernels.SplatParticles, "_VoxelDensity", state.textures.voxelDensity);
                state.voxelizerCS.SetBuffer(state.voxKernels.SplatParticles, "_ParticleBuffer", state.buffers.apicParticle);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.SplatParticles, state.buffers.particleDispatchArgs);

                if (state.fftOcean != null && state.fftOcean.IsReady)
                {
                    state.voxelizerCS.SetTexture(state.voxKernels.BuildSWEColumnHeights, "FFT_DispLOD0", state.fftOcean.GetDisplacement(0));
                    state.voxelizerCS.SetTexture(state.voxKernels.BuildSWEColumnHeights, "FFT_DispLOD1", state.fftOcean.GetDisplacement(1));
                    state.voxelizerCS.SetTexture(state.voxKernels.BuildSWEColumnHeights, "FFT_DispLOD2", state.fftOcean.GetDisplacement(2));
                    state.voxelizerCS.SetFloat("FFT_Size0", state.fftOcean.GetDomainSize(0));
                    state.voxelizerCS.SetFloat("FFT_Size1", state.fftOcean.GetDomainSize(1));
                    state.voxelizerCS.SetFloat("FFT_Size2", state.fftOcean.GetDomainSize(2));
                }

                // =========================================================
                // 手順13-3: SWEの列ごとの高さを計算してからスプラッティング
                // =========================================================
                state.voxelizerCS.SetTexture(state.voxKernels.BuildSWEColumnHeights, "TerrainHeightMap", state.terrainHeightMap);
                state.voxelizerCS.SetTexture(state.voxKernels.BuildSWEColumnHeights, "_SweStateRead", state.textures.sweStateRead);
                state.voxelizerCS.SetTexture(state.voxKernels.BuildSWEColumnHeights, "_SweColumnHeight", state.textures.sweColumnHeight);
                state.voxelizerCS.SetBuffer(state.voxKernels.BuildSWEColumnHeights, "_SurfaceBounds", state.buffers.surfaceBounds);
                state.voxelizerCS.SetInts("_SweGridRes", new int[] { state.sweGridRes.x, state.sweGridRes.y });
                state.voxelizerCS.SetFloat("_dxSwe", state.dxSwe);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.BuildSWEColumnHeights, state.buffers.sweColumnDispatchArgs);

                state.voxelizerCS.SetTexture(state.voxKernels.SplatSWE, "_VoxelDensity", state.textures.voxelDensity);
                state.voxelizerCS.SetBuffer(state.voxKernels.SplatSWE, "_SurfaceBounds", state.buffers.surfaceBounds);
                state.voxelizerCS.SetTexture(state.voxKernels.SplatSWE, "_SweColumnHeightRead", state.textures.sweColumnHeight);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.SplatSWE, state.buffers.voxelDispatchArgs);

                // =========================================================
                // 手順13-4: 密度のブラー処理
                // =========================================================
                state.voxelizerCS.SetTexture(state.voxKernels.BlurSevenPoint, "_VoxelDensity", state.textures.voxelDensity);
                state.voxelizerCS.SetBuffer(state.voxKernels.BlurSevenPoint, "_SurfaceBounds", state.buffers.surfaceBounds);
                state.voxelizerCS.SetTexture(state.voxKernels.BlurSevenPoint, "_VoxelFinalDensity", state.textures.voxelFinalDensity);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.BlurSevenPoint, state.buffers.voxelDispatchArgs);

                // =========================================================
                // 手順13-5: マーチングキューブ
                // =========================================================
                state.buffers.triangle.SetCounterValue(0);
                state.voxelizerCS.SetTexture(state.voxKernels.MarchingCubes, "TerrainHeightMap", state.terrainHeightMap);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_SurfaceBounds", state.buffers.surfaceBounds);
                state.voxelizerCS.SetTexture(state.voxKernels.MarchingCubes, "_VoxelFinalDensity", state.textures.voxelFinalDensity);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_TriangleBuffer", state.buffers.triangle);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_EdgeTable", state.buffers.edgeTable);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_TriTable", state.buffers.triTable);
                state.voxelizerCS.SetBuffer(state.voxKernels.MarchingCubes, "_EdgeToVertexTable", state.buffers.edgeToVertexTable);
                state.voxelizerCS.DispatchIndirect(state.voxKernels.MarchingCubes, state.buffers.marchingDispatchArgs);

                ComputeBuffer.CopyCount(state.buffers.triangle, state.buffers.drawArgs, 4);
            }

            // =========================================================
            // 手順14: プロシージャル描画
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
                BindSplashMaterial(true, voxelGridRes, currentCellSize);
                Graphics.DrawProceduralIndirect(splashMaterial, new Bounds(new Vector3(state.worldOffset.x, 0, state.worldOffset.y), Vector3.one * 1000), MeshTopology.Triangles, state.buffers.splashDrawArgs, 0);
            }

            // SWEとFFTの描画
            BindOceanMaterial();
        }

        private void BindSplashMaterial(bool useVoxelDensity, Vector3Int voxelGridRes, float currentCellSize)
        {
            if (splashMaterial == null) return;
            splashMaterial.SetVector("_GridSize", new Vector4(voxelGridRes.x, voxelGridRes.y, voxelGridRes.z, 0));
            splashMaterial.SetFloat("_CellSize", currentCellSize);
            splashMaterial.SetFloat("_SpeedThreshold", state.settings.Surface.SplashSpeedThreshold);
            splashMaterial.SetFloat("_UseVoxelDensity", useVoxelDensity ? 1f : 0f);
            splashMaterial.SetFloat("_dxSwe", state.dxSwe);
            splashMaterial.SetVector("_SweGridRes", new Vector4(state.sweGridRes.x, state.sweGridRes.y, 0, 0));
            splashMaterial.SetBuffer("_ApicParticle", state.buffers.apicParticle);
            splashMaterial.SetBuffer("_ActiveParticleListRead", state.buffers.activeParticleList);
            splashMaterial.SetVector("_WorldOffset", state.worldOffset);
            if (state.textures.voxelFinalDensity != null)
                splashMaterial.SetTexture("_VoxelFinalDensity", state.textures.voxelFinalDensity);
            if (state.textures.sweStateRead != null)
                splashMaterial.SetTexture("_SweStateRead", state.textures.sweStateRead);
            if (state.terrainHeightMap != null)
                splashMaterial.SetTexture("TerrainHeightMap", state.terrainHeightMap);
            splashMaterial.SetFloat("_IsoLevel", state.settings.Surface.IsoLevel);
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
                    fftOceanMaterial.SetTexture("_SweStateRead", state.textures.sweStateRead);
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
            if (ReferenceEquals(ActiveScreenSpace, this)) ActiveScreenSpace = null;
            if (activeCountRequestPending) activeCountRequest.WaitForCompletion();
            if (grid != null) grid.ReleaseSurface(this);
            UnityEngine.Object.Destroy(fluidMeshMaterial);
            UnityEngine.Object.Destroy(splashMaterial);
            UnityEngine.Object.Destroy(fftOceanMaterial);
        }
    }
}
