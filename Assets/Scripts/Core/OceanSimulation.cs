using System;
using UnityEngine;
namespace FluidSimulation
{
    /// <summary>一つのシミュレーションを管理する。時刻、追従位置、操作入力は呼び出し側から渡す。</summary>
    public sealed class OceanSimulation : IDisposable
    {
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
                renderer.Render(false);
                return;
            }

            // APICと連成の進行時間。SWEは波速に応じてさらに分割する。
            float dtApic = Mathf.Min(deltaTime, 0.0333f);
            // 追従後の領域で入力を判定し、その入力と同じ条件で刻みを決める。
            terrain.Update(targetPosition);
            interaction = swe.FilterInteraction(interaction);
            int subSteps = swe.PrepareTimeStep(dtApic, interaction);
            diagnostics.RecordFrame(wallDeltaTime, dtApic, subSteps, swe.TimeStep);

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
            swe.ClearTransfers(tgSwe);
            pressure.ClearGrid();
            apic.ClearGrid(tgApic);
            apic.Advect(tgParticles);
            coupling.Condense();
            swe.ApplyTransfersAndInteraction(tgSwe, mouseActive);
            swe.Advance(tgSwe, subSteps);
            coupling.Sublimate(tgSwe);
            apic.BuildVelocityAndDivergence(tgApic);
            pressure.Solve();
            apic.TransferToParticles();

            renderer.Render();
            diagnostics.Capture();
        }

        public void ApplyAppearance(Material surface, Material ocean)
        {
            if (disposed) throw new ObjectDisposedException(nameof(OceanSimulation));
            renderer.ApplyAppearance(surface, ocean);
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
