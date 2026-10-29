using System;
using Unity.Profiling;
using UnityEngine;
namespace FluidSimulation
{
    /// <summary>一つのシミュレーションを管理する。時刻、追従位置、操作入力は呼び出し側から渡す。</summary>
    public sealed class OceanSimulation : IDisposable
    {
        // CPU側の準備・命令発行の区間。GPUの実行時間はこれらの値とは別に測る。
        private static readonly ProfilerMarker TerrainMarker = new("REIMU.Terrain");
        private static readonly ProfilerMarker AdvectMarker = new("REIMU.APIC.Advect");
        private static readonly ProfilerMarker CondenseMarker = new("REIMU.Coupling.Condense");
        private static readonly ProfilerMarker SweMarker = new("REIMU.SWE.Advance");
        private static readonly ProfilerMarker SublimateMarker = new("REIMU.Coupling.Sublimate");
        private static readonly ProfilerMarker P2GMarker = new("REIMU.APIC.P2GAndDivergence");
        private static readonly ProfilerMarker PressureMarker = new("REIMU.APIC.Pressure");
        private static readonly ProfilerMarker G2PMarker = new("REIMU.APIC.G2P");
        private static readonly ProfilerMarker RenderingMarker = new("REIMU.Rendering.Prepare");
        private static readonly ProfilerMarker DiagnosticsMarker = new("REIMU.Diagnostics.Capture");
        private readonly SimulationState state;
        private readonly TerrainCapture terrain;
        private readonly SimulationDiagnostics diagnostics;
        private readonly OceanSurfaceRenderer renderer;
        private readonly ApicPressureSolver pressure;
        private readonly SweSolver swe;
        private readonly ApicSolver apic;
        private readonly FluidCoupling coupling;
        private bool disposed;
        public Vector2 WorldOffset => state.worldOffset;
        public bool IsRecording => diagnostics.IsRecording;
        public double RecordingSeconds => diagnostics.RecordingSeconds;
        public string LastRecordingArchive => diagnostics.LastRecordingArchive;

        public OceanSimulation(OceanSimulationSettings settings, OceanComputeShaders shaders,
        IOceanWaveField fft, LayerMask terrainMask, Vector3 initialPosition,
        Material surface, Material ocean, OceanGridGenerator grid)
        {
            settings.Validate();
            if (shaders == null) throw new ArgumentNullException(nameof(shaders));
            shaders.Validate();
            if (!SystemInfo.supportsComputeShaders) throw new NotSupportedException("Compute shaders are required.");
            state = new SimulationState(settings.Copy(), shaders.Swe, shaders.Apic, fft, terrainMask);
            try
            {
                state.worldOffset = new Vector2(initialPosition.x - state.sweGridRes.x * state.dxSwe * 0.5f,
                initialPosition.z - state.sweGridRes.y * state.dxSwe * 0.5f);
                terrain = new TerrainCapture(state);
                diagnostics = new SimulationDiagnostics(state, shaders.Diagnostics);
                pressure = new ApicPressureSolver(state, shaders.StencilMatrix, shaders.Pcg, shaders.DotProduct);
                this.swe = new SweSolver(state);
                this.apic = new ApicSolver(state);
                coupling = new FluidCoupling(state);
                renderer = new OceanSurfaceRenderer(state, surface, ocean, grid);
                terrain.Initialize();
                diagnostics.Initialize();
            }
            catch { Dispose(); throw; }
        }

        public void Tick(float deltaTime, float wallDeltaTime, Vector3 targetPosition, WaterInteraction interaction)
        {

            if (disposed) throw new ObjectDisposedException(nameof(OceanSimulation));
            if (deltaTime <= 0)
            {
                diagnostics.RecordFrame(wallDeltaTime, 0, 0, swe.TimeStep);
                diagnostics.FinishWorkload(true);
                renderer.Render(false);
                diagnostics.Capture();
                return;
            }

            // APICと連成の進行時間。SWEは波速に応じてさらに分割する。
            float dtApic = Mathf.Min(deltaTime, 0.0333f);
            // 追従後の領域で入力を判定し、その入力と同じ条件で刻みを決める。
            using (TerrainMarker.Auto()) terrain.Update(targetPosition);
            interaction = swe.FilterInteraction(interaction);
            int subSteps = swe.PrepareTimeStep(dtApic, interaction);
            diagnostics.RecordFrame(wallDeltaTime, dtApic, subSteps, swe.TimeStep, interaction);

            ComputeShader[] shaders = { state.sweCS, state.apicCS };
            foreach (var cs in shaders)
            {
                cs.SetFloat("_dtApic", dtApic);
                cs.SetVector("_WorldOffset", state.worldOffset);
            }

            Vector2 mousePosSwe = interaction.Position;
            Vector2 mouseDirSwe = interaction.Velocity * Mathf.Sign(state.settings.Interaction.Force);
            int mouseActive = interaction.Active ? 1 : 0;

            state.sweCS.SetVector("_MousePos", mousePosSwe);
            state.sweCS.SetVector("_MouseDir", mouseDirSwe);
            state.sweCS.SetFloat("_MouseRadius", state.settings.Interaction.Radius);
            state.sweCS.SetInt("_MouseActive", mouseActive);

            // --- スレッドグループ数の計算 ---
            Vector2Int tgSwe = (state.sweGridRes + new Vector2Int(7, 7)) / 8;
            Vector3Int tgApic = (new Vector3Int(state.apicGridRes.x, state.apicGridRes.z, state.apicGridRes.y) + new Vector3Int(7, 7, 7)) / 8;
            int tgParticles = (state.settings.Domain.ParticleCapacity + 63) / 64;

            // 連成の実行順には意味がある。新しい粒子は次のフレームで活動リストに入る。
            // 元のCompute Shaderの前提を保つため、このタイミングの変更は別のアルゴリズム変更として扱う。
            apic.BindWaves();
            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.Coupling)) swe.ClearTransfers(tgSwe);
            diagnostics.BeginWorkload(!apic.GridInitialized);
            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.ApicClear))
            {
                pressure.ClearGrid();
                apic.ClearGrid(tgApic);
            }
            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.ApicAdvect))
            using (AdvectMarker.Auto()) apic.Advect(tgParticles);
            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.Coupling))
            using (CondenseMarker.Auto()) coupling.Condense();
            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.Coupling))
                swe.ApplyTransfersAndInteraction(tgSwe, mouseActive);
            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.Swe))
            using (SweMarker.Auto()) swe.Advance(tgSwe, subSteps);
            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.Coupling))
            using (SublimateMarker.Auto()) coupling.Sublimate(tgSwe);
            diagnostics.CountWorkloadParticles();
            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.ApicP2G))
            using (P2GMarker.Auto()) apic.BuildVelocityAndDivergence(tgApic);
            diagnostics.FinishWorkload();
            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.ApicPressure))
            using (PressureMarker.Auto()) pressure.Solve();
            using (state.gpuTimings.Measure(SimulationGpuTimings.Stage.ApicG2P))
            using (G2PMarker.Auto()) apic.TransferToParticles();

            using (RenderingMarker.Auto()) renderer.Render();
            using (DiagnosticsMarker.Auto()) diagnostics.Capture();
        }

        public void ApplyAppearance(Material surface, Material ocean)
        {
            if (disposed) throw new ObjectDisposedException(nameof(OceanSimulation));
            renderer.ApplyAppearance(surface, ocean);
        }

        public void StartRecording()
        {
            if (disposed) throw new ObjectDisposedException(nameof(OceanSimulation));
            diagnostics.StartRecording();
        }

        public void StopRecording()
        {
            if (disposed) throw new ObjectDisposedException(nameof(OceanSimulation));
            diagnostics.StopRecording();
        }

        public void RecordDiagnosticsContext(SimulationRecordingContext context)
        {
            if (disposed) throw new ObjectDisposedException(nameof(OceanSimulation));
            diagnostics.RecordContext(context);
        }

        public void SetWaterVisibility(bool apicVisible, bool oceanVisible)
        {
            if (disposed) throw new ObjectDisposedException(nameof(OceanSimulation));
            renderer.SetVisibility(apicVisible, oceanVisible);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            // 参照先のバッファを解放する前に、保留中の読み戻しを完了する。
            try { diagnostics?.Dispose(); }
            finally
            {
                pressure?.Dispose();
                swe?.Dispose();
                renderer?.Dispose();
                terrain?.Dispose();
                state.Dispose();
            }
        }
    }
}
