using System;
using System.Runtime.InteropServices;
using UnityEngine;
namespace FluidSimulation
{
    /// <summary>Owns one simulation session. Caller supplies time, tracking position and interaction.</summary>
    public sealed class OceanSimulation : IDisposable
    {
        private readonly SimulationState state;
        private readonly TerrainCapture terrain;
        private readonly SimulationDiagnostics diagnostics;
        private readonly OceanSurfaceRenderer renderer;
        private readonly PcgPressureSolver pressure;
        private readonly SweSolver swe;
        private readonly ApicSolver apic;
        private readonly FluidCoupling coupling;
        private bool disposed;
        public Vector2 WorldOffset => state.worldOffset;

        public OceanSimulation(OceanSimulationSettings settings, ComputeShader swe, ComputeShader apic,
        ComputeShader voxelizer, IOceanWaveField fft, LayerMask terrainMask, Vector3 initialPosition,
        Material fluid, Material splash, Material ocean, OceanGridGenerator grid)
        {
            settings.Validate();
            if (swe == null || apic == null || voxelizer == null)
                throw new ArgumentException("SWE, APIC and voxelizer compute shaders are required.");
            if (!SystemInfo.supportsComputeShaders) throw new NotSupportedException("Compute shaders are required.");
            state = new SimulationState(settings.Copy(), swe, apic, voxelizer, fft, terrainMask);
            try
            {
                state.worldOffset = new Vector2(initialPosition.x - state.sweGridRes.x * state.dxSwe * 0.5f,
                initialPosition.z - state.sweGridRes.y * state.dxSwe * 0.5f);
                terrain = new TerrainCapture(state);
                diagnostics = new SimulationDiagnostics(state);
                pressure = new PcgPressureSolver(state);
                this.swe = new SweSolver(state);
                this.apic = new ApicSolver(state);
                coupling = new FluidCoupling(state);
                renderer = new OceanSurfaceRenderer(state, fluid, splash, ocean, grid);
                InitializeBuffers();
                terrain.Initialize();
                renderer.Initialize();
                BindBuffers();
                diagnostics.Initialize();
            }
            catch { Dispose(); throw; }
        }

        public void Tick(float deltaTime, float wallDeltaTime, Vector3 targetPosition, WaterInteraction interaction)
        {

            if (disposed) throw new ObjectDisposedException(nameof(OceanSimulation));
            if (deltaTime <= 0) return;

            // 動的タイムステップの計算
            float dtApic = Mathf.Min(deltaTime, 0.0333f);
            float expected_max_depth = 50.0f;
            float expected_wave_speed = Mathf.Sqrt(9.81f * expected_max_depth);
            float expected_max_velocity = 15.0f;

            // 波の速度がセルを飛び越えない安全なSWEの最大タイムステップを算出
            float dtSwe_max = 0.20f * state.dxSwe / (expected_wave_speed + expected_max_velocity);
            int subSteps = Mathf.CeilToInt(dtApic / dtSwe_max);
            float dtSwe = dtApic / subSteps;
            diagnostics.RecordFrame(wallDeltaTime, dtApic, subSteps);

            // 追従・地形処理
            terrain.Update(targetPosition);

            ComputeShader[] shaders = { state.sweCS, state.apicCS };
            foreach (var cs in shaders)
            {
                cs.SetFloat("_dtSwe", dtSwe);
                cs.SetFloat("_dtApic", dtApic);
                cs.SetVector("_WorldOffset", state.worldOffset);
            }

            Vector2 mousePosSWE = interaction.Position;
            Vector2 mouseDirSWE = interaction.Velocity;
            int mouseActive = interaction.Active ? 1 : 0;

            state.sweCS.SetVector("_MousePos", mousePosSWE);
            state.sweCS.SetVector("_MouseDir", mouseDirSWE);
            state.sweCS.SetFloat("_MouseRadius", state.settings.Interaction.Radius);
            state.sweCS.SetFloat("_MouseForce", state.settings.Interaction.Force);
            state.sweCS.SetInt("_MouseActive", mouseActive);

            // --- スレッドグループ数の計算 ---
            Vector2Int tgSwe = (state.sweGridRes + new Vector2Int(7, 7)) / 8;
            Vector3Int tgApic = (new Vector3Int(state.apicGridRes.x, state.apicGridRes.z, state.apicGridRes.y) + new Vector3Int(7, 7, 7)) / 8;
            int tgParticles = (state.settings.Domain.ParticleCapacity + 63) / 64;

            // Coupling order is intentional. New particles enter the active list next frame,
            // matching the original compute contract; changing that is a separate algorithm change.
            apic.BindWaves();
            swe.ClearTransfers(tgSwe);
            apic.ClearGrid(tgApic);
            apic.Advect(tgParticles);
            coupling.Condense();
            swe.ApplyTransfersAndInteraction(tgSwe, mouseActive);
            swe.Advance(tgSwe, subSteps);
            coupling.Sublimate(tgSwe);
            apic.BuildVelocityAndDivergence(tgApic);
            pressure.Solve(tgApic);
            apic.TransferToParticles();

            renderer.Render();
            diagnostics.Capture(dtApic);
        }

        private void InitializeBuffers()
        {
            int sweTotalCells = state.sweGridRes.x * state.sweGridRes.y;
            state.buffers.sweStateRead = new ComputeBuffer(sweTotalCells, Marshal.SizeOf(typeof(SWECell)));
            state.buffers.sweStateWrite = new ComputeBuffer(sweTotalCells, Marshal.SizeOf(typeof(SWECell)));
            state.buffers.apicParticle = new ComputeBuffer(state.settings.Domain.ParticleCapacity, Marshal.SizeOf(typeof(APICParticle)), ComputeBufferType.Default);
            state.buffers.deltaH = new ComputeBuffer(sweTotalCells, sizeof(uint));
            state.buffers.deltaHu = new ComputeBuffer(sweTotalCells, sizeof(uint));
            state.buffers.deltaHv = new ComputeBuffer(sweTotalCells, sizeof(uint));

            int apicTotalCells = state.apicGridRes.x * state.apicGridRes.y * state.apicGridRes.z;
            state.buffers.apicGridMass = new ComputeBuffer(apicTotalCells, sizeof(uint));
            state.buffers.apicGridVelX = new ComputeBuffer(apicTotalCells, sizeof(uint));
            state.buffers.apicGridVelY = new ComputeBuffer(apicTotalCells, sizeof(uint));
            state.buffers.apicGridVelZ = new ComputeBuffer(apicTotalCells, sizeof(uint));
            state.buffers.apicDivergence = new ComputeBuffer(apicTotalCells, sizeof(float));
            state.buffers.apicPressureWrite = new ComputeBuffer(apicTotalCells, sizeof(float));
            state.buffers.particleCounter = new ComputeBuffer(1, sizeof(uint));
            state.buffers.particleCounter.SetData(new uint[] { 0 });

            APICParticle[] emptyParticles = new APICParticle[state.settings.Domain.ParticleCapacity];
            state.buffers.apicParticle.SetData(emptyParticles);

            SWECell[] initialSWE = new SWECell[sweTotalCells];
            for (int i = 0; i < sweTotalCells; i++)
            {
                initialSWE[i] = new SWECell { h = 0f, hu = 0f, hv = 0f, padding = 0f };
            }
            state.buffers.sweStateRead.SetData(initialSWE);
            state.buffers.sweStateWrite.SetData(initialSWE);

            state.buffers.pcgR = new ComputeBuffer(apicTotalCells, sizeof(float));
            state.buffers.pcgP = new ComputeBuffer(apicTotalCells, sizeof(float));
            state.buffers.pcgQ = new ComputeBuffer(apicTotalCells, sizeof(float));
            state.buffers.pcgPrecon = new ComputeBuffer(apicTotalCells, sizeof(float));
            state.buffers.pcgDotResult = new ComputeBuffer(1, sizeof(uint));
            state.buffers.pcgScalars = new ComputeBuffer(5, sizeof(float));

            state.buffers.activeParticleList = new ComputeBuffer(state.settings.Domain.ParticleCapacity, sizeof(uint), ComputeBufferType.Append);
            state.buffers.activeParticleCount = new ComputeBuffer(1, sizeof(uint), ComputeBufferType.Raw);
            state.buffers.particleDispatchArgs = new ComputeBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
        }
        private void BindBuffers()
        {
            ComputeShader[] shaders = { state.sweCS, state.apicCS };
            foreach (var cs in shaders)
            {
                cs.SetInts("_SweGridRes", new int[] { state.sweGridRes.x, state.sweGridRes.y });
                cs.SetInts("_ApicGridRes", new int[] { state.apicGridRes.x, state.apicGridRes.z, state.apicGridRes.y });
                cs.SetFloat("_dxSwe", state.dxSwe);
                cs.SetFloat("_dxApic", state.dxApic);
            }

            state.sweCS.SetBuffer(state.sweKernels.ClearIntermediates, "_DeltaHInt", state.buffers.deltaH);
            state.sweCS.SetBuffer(state.sweKernels.ClearIntermediates, "_DeltaHuInt", state.buffers.deltaHu);
            state.sweCS.SetBuffer(state.sweKernels.ClearIntermediates, "_DeltaHvInt", state.buffers.deltaHv);
        }
        public void ApplyAppearance(Material fluid, Material splash, Material ocean)
        {
            if (disposed) throw new ObjectDisposedException(nameof(OceanSimulation));
            renderer.ApplyAppearance(fluid, splash, ocean);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            // Complete pending readbacks before releasing the buffers they reference.
            try { diagnostics?.Dispose(); }
            finally
            {
                renderer?.Dispose();
                terrain?.Dispose();
                state.Dispose();
            }
        }
    }
}
